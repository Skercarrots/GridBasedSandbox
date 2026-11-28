using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  ChunkMeshScheduler — Off-thread parallel worker pool that runs
//  VoxelMeshBuilder.Build() on read-only 3×3 chunk data neighborhoods using
//  pooled scratch buffers (zero steady-state List<T> GC allocations).
//
//  • High-priority queue for immediate player block place/break edits so local
//    edits rebuild in < 1 frame even when hundreds of distant chunks are queued.
//  • Distance + camera-frustum priority for streaming chunks.
//  • Version-checked results so superseded builds are safely recycled.
// ─────────────────────────────────────────────────────────────────────────────

public readonly struct MeshBuildRequest
{
    public readonly Vector2Int            Coord;
    public readonly VoxelChunkData        Center;
    public readonly ChunkNeighborhood3x3  Neighbors;
    public readonly int                   Version;
    public readonly bool                  BuildCollider;
    public readonly bool                  HighPriority;

    public MeshBuildRequest(
        Vector2Int coord,
        VoxelChunkData center,
        in ChunkNeighborhood3x3 neighbors,
        int version,
        bool buildCollider,
        bool highPriority)
    {
        Coord         = coord;
        Center        = center;
        Neighbors     = neighbors;
        Version       = version;
        BuildCollider = buildCollider;
        HighPriority  = highPriority;
    }
}

public readonly struct CompletedMeshResult
{
    public readonly Vector2Int Coord;
    public readonly int        Version;
    public readonly bool       HasColliderData;
    public readonly bool       HighPriority;
    public readonly MeshData   MeshData;

    public CompletedMeshResult(
        Vector2Int coord,
        int version,
        bool hasColliderData,
        bool highPriority,
        in MeshData meshData)
    {
        Coord           = coord;
        Version         = version;
        HasColliderData = hasColliderData;
        HighPriority    = highPriority;
        MeshData        = meshData;
    }
}

public class ChunkMeshScheduler
{
    private readonly VoxelWorldSettings _settings;
    private readonly int                _workerCount;

    private readonly object                          _queueLock   = new();
    private readonly Queue<MeshBuildRequest>         _priorityQueue = new(16);
    private readonly List<MeshBuildRequest>          _normalList    = new(256);
    private readonly Dictionary<Vector2Int, int>     _latestQueuedVersion = new();
    private readonly SemaphoreSlim                   _workSignal    = new(0);

    private Vector2Int _focusCoord;
    private float      _lookDirX;
    private float      _lookDirZ;
    private bool       _hasLookDir;

    private readonly ConcurrentQueue<CompletedMeshResult> _completed = new();
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _disposed;
    private int _inFlightCount;

    public int PendingCount
    {
        get
        {
            lock (_queueLock)
                return _priorityQueue.Count + _normalList.Count + Volatile.Read(ref _inFlightCount) + _completed.Count;
        }
    }

    public ChunkMeshScheduler(VoxelWorldSettings settings, int maxWorkers = 0)
    {
        _settings = settings;
        int defaultWorkers = Mathf.Clamp(SystemInfo.processorCount / 2, 1, 6);
        _workerCount = maxWorkers > 0 ? maxWorkers : defaultWorkers;

        for (int i = 0; i < _workerCount; i++)
        {
            _ = Task.Factory.StartNew(
                WorkerLoop,
                _cts.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
    }

    public void UpdateFocusAndPrune(Vector2Int focusCoord, Vector3 cameraForward, HashSet<Vector2Int> desiredActiveCoords)
    {
        float fx = cameraForward.x;
        float fz = cameraForward.z;
        float magSq = fx * fx + fz * fz;
        bool hasLook = magSq > 0.001f;
        if (hasLook)
        {
            float inv = 1f / Mathf.Sqrt(magSq);
            fx *= inv;
            fz *= inv;
        }

        lock (_queueLock)
        {
            _focusCoord = focusCoord;
            _lookDirX   = fx;
            _lookDirZ   = fz;
            _hasLookDir = hasLook;

            if (desiredActiveCoords != null && _normalList.Count > 0)
            {
                int write = 0;
                for (int i = 0; i < _normalList.Count; i++)
                {
                    var req = _normalList[i];
                    if (desiredActiveCoords.Contains(req.Coord))
                    {
                        _normalList[write++] = req;
                    }
                    else
                    {
                        _latestQueuedVersion.Remove(req.Coord);
                    }
                }
                if (write < _normalList.Count)
                    _normalList.RemoveRange(write, _normalList.Count - write);
            }
        }
    }

    public void Enqueue(in MeshBuildRequest request)
    {
        if (_disposed || _cts.IsCancellationRequested || request.Center == null) return;

        bool signal = false;
        lock (_queueLock)
        {
            // Deduplicate / replace older pending normal request for the same coord
            _latestQueuedVersion[request.Coord] = request.Version;

            if (request.HighPriority)
            {
                _priorityQueue.Enqueue(request);
                signal = true;
            }
            else
            {
                // Replace in-place if already queued in _normalList
                bool replaced = false;
                for (int i = 0; i < _normalList.Count; i++)
                {
                    if (_normalList[i].Coord == request.Coord)
                    {
                        _normalList[i] = request;
                        replaced = true;
                        break;
                    }
                }

                if (!replaced)
                {
                    _normalList.Add(request);
                    signal = true;
                }
            }
        }

        if (signal)
            _workSignal.Release();
    }

    public void CancelAndClear()
    {
        _disposed = true;
        try { _cts.Cancel(); } catch { }

        lock (_queueLock)
        {
            _priorityQueue.Clear();
            _normalList.Clear();
            _latestQueuedVersion.Clear();
        }

        while (_completed.TryDequeue(out var stale))
        {
            MeshBuilderBufferPool.Return(stale.MeshData.Buffers);
        }
    }

    public int DrainCompleted(List<CompletedMeshResult> results, int maxCount)
    {
        int count = 0;
        while (count < maxCount && _completed.TryDequeue(out var result))
        {
            results.Add(result);
            count++;
        }
        return count;
    }

    private void WorkerLoop()
    {
        CancellationToken token = _cts.Token;

        while (!token.IsCancellationRequested)
        {
            try
            {
                _workSignal.Wait(token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (!TryPopNextRequest(out MeshBuildRequest req))
                continue;

            // Skip superseded versions before doing any work
            if (req.Center.Version != req.Version)
                continue;

            Interlocked.Increment(ref _inFlightCount);
            MeshBuilderBuffers buffers = null;
            try
            {
                if (token.IsCancellationRequested) break;

                buffers = MeshBuilderBufferPool.Rent();
                MeshData meshData = VoxelMeshBuilder.BuildFast(
                    req.Center,
                    in req.Neighbors,
                    _settings,
                    req.BuildCollider,
                    buffers);

                if (token.IsCancellationRequested || req.Center.Version != req.Version)
                {
                    MeshBuilderBufferPool.Return(buffers);
                    buffers = null;
                    continue;
                }

                _completed.Enqueue(new CompletedMeshResult(
                    req.Coord,
                    req.Version,
                    req.BuildCollider,
                    req.HighPriority,
                    in meshData));
                buffers = null; // ownership transferred to _completed
            }
            catch (Exception e)
            {
                if (buffers != null)
                    MeshBuilderBufferPool.Return(buffers);

                if (!token.IsCancellationRequested)
                    Debug.LogError($"[ChunkMeshScheduler] Failed meshing chunk {req.Coord}: {e}");
            }
            finally
            {
                Interlocked.Decrement(ref _inFlightCount);
            }
        }
    }

    private bool TryPopNextRequest(out MeshBuildRequest request)
    {
        lock (_queueLock)
        {
            if (_priorityQueue.Count > 0)
            {
                request = _priorityQueue.Dequeue();
                return true;
            }

            int count = _normalList.Count;
            if (count == 0)
            {
                request = default;
                return false;
            }

            int bestIdx = 0;
            Vector2Int focus = _focusCoord;
            bool hasLook = _hasLookDir;
            float lx = _lookDirX;
            float lz = _lookDirZ;
            float bestScore = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                Vector2Int c = _normalList[i].Coord;
                float dx = c.x - focus.x;
                float dz = c.y - focus.y;
                float distSq = dx * dx + dz * dz;

                float score = distSq;
                if (hasLook && distSq > 4f)
                {
                    float dot = (dx * lx + dz * lz) / Mathf.Sqrt(distSq);
                    score *= (1.0f - dot * 0.35f);
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }

            request = _normalList[bestIdx];
            int last = count - 1;
            _normalList[bestIdx] = _normalList[last];
            _normalList.RemoveAt(last);
            return true;
        }
    }
}
