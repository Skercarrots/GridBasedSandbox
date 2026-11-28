using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  ChunkGenerationScheduler — Plain C# class that runs WorldGenerator.Generate()
//  on a bounded pool of long-lived worker loops (zero per-chunk Task fan-out).
//
//  PHASE 0 UPGRADES
//  • Bounded worker loop pool instead of spawning thousands of async state
//    machines upfront when viewDistanceInChunks is large (e.g. 32 = 4,225 chunks).
//  • Dynamic closest-first selection around the player's current chunk coord
//    with camera-forward bias so chunks in front of the player generate first.
//  • Stale chunk pruning via UpdateFocusAndPrune() so chunks that leave view
//    distance while queued are discarded before wasting worker CPU.
//  • Pre-computes each chunk's HasLightEmitters flag off-thread right after
//    Generate() so Overworld meshing skips block-light scans in O(1).
// ─────────────────────────────────────────────────────────────────────────────

public class ChunkGenerationScheduler
{
    private readonly WorldGenerator     _generator;
    private readonly VoxelWorldSettings _settings;
    private readonly int                _seed;
    private readonly int                _workerCount;

    // Synchronizes _pendingList, _tracked, and focus parameters.
    private readonly object                _queueLock   = new();
    private readonly List<Vector2Int>      _pendingList = new(512);
    private readonly HashSet<Vector2Int>   _tracked     = new();
    private readonly SemaphoreSlim         _workSignal  = new(0);

    // Current player chunk & horizontal look direction for priority scoring.
    private Vector2Int _focusCoord;
    private float      _lookDirX;
    private float      _lookDirZ;
    private bool       _hasLookDir;

    // Finished results waiting to be picked up by the main thread.
    private readonly ConcurrentQueue<(Vector2Int coord, VoxelChunkData data)> _completed = new();

    private readonly CancellationTokenSource _cts = new();
    private volatile bool _disposed;
    private int _inFlightCount;

    public int PendingCount
    {
        get
        {
            lock (_queueLock)
                return _pendingList.Count + Volatile.Read(ref _inFlightCount);
        }
    }

    public ChunkGenerationScheduler(WorldGenerator generator, VoxelWorldSettings settings, int seed, int maxConcurrency)
    {
        _generator = generator;
        _settings  = settings;
        _seed      = seed;

        // Leave cores for main thread, Unity jobs/render thread, and mesh workers.
        int defaultWorkers = Mathf.Clamp(SystemInfo.processorCount / 2, 1, 8);
        _workerCount = maxConcurrency > 0 ? maxConcurrency : defaultWorkers;

        for (int i = 0; i < _workerCount; i++)
        {
            _ = Task.Factory.StartNew(
                WorkerLoop,
                _cts.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
    }

    /// <summary>Updates player focus and drops any queued (not yet started) chunks outside desiredCoords.</summary>
    public void UpdateFocusAndPrune(Vector2Int focusCoord, Vector3 cameraForward, HashSet<Vector2Int> desiredCoords)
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

            if (desiredCoords != null && _pendingList.Count > 0)
            {
                int write = 0;
                for (int i = 0; i < _pendingList.Count; i++)
                {
                    Vector2Int c = _pendingList[i];
                    if (desiredCoords.Contains(c))
                    {
                        _pendingList[write++] = c;
                    }
                    else
                    {
                        _tracked.Remove(c);
                    }
                }
                if (write < _pendingList.Count)
                    _pendingList.RemoveRange(write, _pendingList.Count - write);
            }
        }
    }

    /// <summary>Cancels ongoing generation workers and discards pending/completed results.</summary>
    public void CancelAndClear()
    {
        _disposed = true;
        try { _cts.Cancel(); } catch { }

        lock (_queueLock)
        {
            _pendingList.Clear();
            _tracked.Clear();
        }
        while (_completed.TryDequeue(out _)) { }
    }

    /// <summary>True if coord is queued, generating, or generated-but-not-drained.</summary>
    public bool IsTracked(Vector2Int coord)
    {
        lock (_queueLock)
            return _tracked.Contains(coord);
    }

    /// <summary>Requests background generation of coord. No-op if already tracked.</summary>
    public void Enqueue(Vector2Int coord)
    {
        if (_disposed || _cts.IsCancellationRequested) return;

        bool added;
        lock (_queueLock)
        {
            added = _tracked.Add(coord);
            if (added)
                _pendingList.Add(coord);
        }

        if (added)
            _workSignal.Release();
    }

    /// <summary>Batch-enqueues multiple coordinates under a single lock acquisition.</summary>
    public void EnqueueBatch(List<Vector2Int> coords)
    {
        if (_disposed || _cts.IsCancellationRequested || coords == null || coords.Count == 0) return;

        int addedCount = 0;
        lock (_queueLock)
        {
            for (int i = 0; i < coords.Count; i++)
            {
                Vector2Int c = coords[i];
                if (_tracked.Add(c))
                {
                    _pendingList.Add(c);
                    addedCount++;
                }
            }
        }

        if (addedCount > 0)
            _workSignal.Release(addedCount);
    }

    private void WorkerLoop()
    {
        CancellationToken token = _cts.Token;
        int width = _settings.chunkWidth;
        int height = _settings.TotalWorldHeight;
        VoxelBlockRegistry registry = _settings.blockRegistry;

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

            if (!TryPopBestCoord(out Vector2Int coord))
                continue;

            Interlocked.Increment(ref _inFlightCount);
            try
            {
                if (token.IsCancellationRequested) break;

                var data = new VoxelChunkData(coord, width, height);
                _generator.Generate(data, _settings, _seed);

                // Pre-compute emissive presence off-thread so Overworld meshing skips
                // block-light volume scanning in O(1).
                data.PrecomputeLightEmitterFlag(registry);

                if (!token.IsCancellationRequested)
                    _completed.Enqueue((coord, data));
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                {
                    Debug.LogError($"[ChunkGenerationScheduler] Failed generating chunk {coord}: {e}");
                    lock (_queueLock)
                        _tracked.Remove(coord);
                }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlightCount);
            }
        }
    }

    /// <summary>Pops the highest-priority pending chunk (closest to focus, biased toward look direction).</summary>
    private bool TryPopBestCoord(out Vector2Int coord)
    {
        lock (_queueLock)
        {
            int count = _pendingList.Count;
            if (count == 0)
            {
                coord = default;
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
                Vector2Int c = _pendingList[i];
                float dx = c.x - focus.x;
                float dz = c.y - focus.y;
                float distSq = dx * dx + dz * dz;

                // Prioritize chunks in front of camera while always keeping immediate neighbors first
                float score = distSq;
                if (hasLook && distSq > 4f)
                {
                    float dot = (dx * lx + dz * lz) / Mathf.Sqrt(distSq); // [-1..1]
                    // Front chunks get ~30% priority discount; behind chunks get ~30% penalty
                    score *= (1.0f - dot * 0.30f);
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }

            coord = _pendingList[bestIdx];
            int last = count - 1;
            _pendingList[bestIdx] = _pendingList[last];
            _pendingList.RemoveAt(last);
            return true;
        }
    }

    /// <summary>Main thread only. Moves up to maxCount completed chunks into results.</summary>
    public int DrainCompleted(List<(Vector2Int coord, VoxelChunkData data)> results, int maxCount)
    {
        int count = 0;
        while (count < maxCount && _completed.TryDequeue(out var result))
        {
            lock (_queueLock)
                _tracked.Remove(result.coord);
            results.Add(result);
            count++;
        }
        return count;
    }
}
