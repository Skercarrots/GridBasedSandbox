using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.Profiling;

/// <summary>
/// Modular, prefab-driven Minecraft-style (F3) in-game debug screen.
/// Throttles text rebuilds to refreshInterval (5 Hz default) and caches per-column
/// biome/zone lookups so idle frames incur near-zero CPU and zero GC allocations.
/// </summary>
public class VoxelDebugHUD : UIWindow
{
    public static VoxelDebugHUD Instance { get; private set; }

    [Header("HUD References")]
    [SerializeField] private TMP_Text leftText;
    [SerializeField] private TMP_Text rightText;

    [Header("Performance")]
    [Tooltip("Seconds between HUD text updates (FPS is still sampled every frame).")]
    [Range(0.05f, 1.0f)]
    [SerializeField] private float refreshInterval = 0.2f;

    private Transform _playerTransform;
    private Camera _playerCamera;
    private Rigidbody _playerRb;

    // Smoothed FPS accumulators
    private float _fpsAccumulator;
    private int _fpsFrames;
    private float _fpsTimer = 0.2f;
    private float _currentFps = 60f;
    private float _currentMs = 16.6f;
    private float _nextRefreshTime;

    // Cached column biome/zone lookup to avoid re-sampling Perlin noise when standing in the same block
    private int _cachedBx = int.MinValue;
    private int _cachedBz = int.MinValue;
    private int _cachedSeed = int.MinValue;
    private string _cachedDimId;
    private BiomeDefinition _cachedBiome;
    private ClimatePoint _cachedClimate;
    private int _cachedSurfaceY;
    private BackroomsContinentProfile _cachedContinent;
    private BackroomsZoneProfile _cachedZone;

    // Reusable StringBuilders (zero GC allocation per refresh)
    private readonly StringBuilder _leftSb = new StringBuilder(1024);
    private readonly StringBuilder _rightSb = new StringBuilder(1024);

    protected override void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        base.Awake();
    }

    protected override void OnAfterOpen()
    {
        _nextRefreshTime = 0f;
        _cachedBx = int.MinValue;
        RefreshHUDText();
    }

    private void Update()
    {
        if (!IsOpen) return;

        UpdateFpsCounters();

        if (Time.unscaledTime < _nextRefreshTime) return;
        _nextRefreshTime = Time.unscaledTime + refreshInterval;

        ResolvePlayerReferences();
        RefreshHUDText();
    }

    private void UpdateFpsCounters()
    {
        float dt = Time.unscaledDeltaTime;
        _fpsAccumulator += dt;
        _fpsFrames++;
        _fpsTimer -= dt;

        if (_fpsTimer <= 0f)
        {
            _currentFps = _fpsFrames / Mathf.Max(_fpsAccumulator, 0.0001f);
            _currentMs = (_fpsAccumulator / Mathf.Max(_fpsFrames, 1)) * 1000f;
            _fpsAccumulator = 0f;
            _fpsFrames = 0;
            _fpsTimer = 0.2f;
        }
    }

    private void ResolvePlayerReferences()
    {
        var worldManager = VoxelWorldManager.Instance;

        if (_playerTransform == null)
        {
            if (worldManager != null && worldManager.PlayerTransform != null)
                _playerTransform = worldManager.PlayerTransform;
            else if (Camera.main != null)
                _playerTransform = Camera.main.transform;
            else
            {
                var playerObj = GameObject.FindWithTag("Player");
                if (playerObj != null) _playerTransform = playerObj.transform;
            }

            if (_playerTransform != null)
                _playerRb = _playerTransform.GetComponent<Rigidbody>();
        }

        if (_playerCamera == null)
        {
            var raycaster = WorldRaycaster.Instance;
            if (raycaster != null && raycaster.PlayerCamera != null)
                _playerCamera = raycaster.PlayerCamera;
            else if (Camera.main != null)
                _playerCamera = Camera.main;
            else if (_playerTransform != null)
                _playerCamera = _playerTransform.GetComponentInChildren<Camera>();
        }
    }

    private void RefreshHUDText()
    {
        var worldManager = VoxelWorldManager.Instance;
        var settings = worldManager != null ? worldManager.Settings : null;
        var overworldGen = worldManager != null ? worldManager.WorldGenerator as OverworldGenerator : null;
        var backroomsGen = worldManager != null ? worldManager.WorldGenerator as BackroomsGenerator : null;
        int seed = worldManager != null ? worldManager.Seed : 0;
        int chunkWidth = settings != null ? settings.chunkWidth : 16;
        string dimId = DimensionManager.Instance != null ? DimensionManager.Instance.CurrentDimensionId : "overworld";

        // ── LEFT PANEL ────────────────────────────────────────────────────────
        _leftSb.Clear();
        _leftSb.Append("<color=#38BDF8><b>Voxel World Debug (F3)</b></color> <color=#64748B>(Unity ").Append(Application.unityVersion).AppendLine(")</color>");
        _leftSb.Append("<color=#94A3B8>FPS:</color> <color=#22C55E>").Append(Mathf.RoundToInt(_currentFps)).Append("</color>")
               .Append(" <color=#94A3B8>(").Append(_currentMs.ToString("F1")).AppendLine(" ms)</color>");

        if (worldManager != null)
        {
            string dimName = worldManager.CurrentDimensionProfile != null
                ? worldManager.CurrentDimensionProfile.dimensionName
                : dimId;
            _leftSb.Append("<color=#94A3B8>Dimension:</color> <color=#FBBF24><b>").Append(dimName).AppendLine("</b></color>");
            _leftSb.Append("<color=#94A3B8>Seed:</color> <color=#F1F5F9>").Append(seed).AppendLine("</color>");
            _leftSb.Append("<color=#94A3B8>Chunks:</color> <color=#22C55E>").Append(worldManager.ActiveChunkCount).Append("</color> active, ")
                   .Append("<color=#F1F5F9>").Append(worldManager.CachedChunkCount).Append("</color> cached, ")
                   .Append("<color=#FBBF24>").Append(worldManager.RebuildQueueCount).AppendLine("</color> queued");
        }
        else
        {
            _leftSb.AppendLine("<color=#64748B>WorldManager: Not loaded in scene</color>");
        }

        _leftSb.AppendLine();

        if (_playerTransform != null)
        {
            Vector3 pos = _playerTransform.position;
            int bx = Mathf.FloorToInt(pos.x);
            int by = Mathf.FloorToInt(pos.y);
            int bz = Mathf.FloorToInt(pos.z);

            int cx = Mathf.FloorToInt((float)bx / chunkWidth);
            int cz = Mathf.FloorToInt((float)bz / chunkWidth);
            int lx = bx - cx * chunkWidth;
            int ly = settings != null ? settings.WorldYToLocal(by) : by;
            int lz = bz - cz * chunkWidth;

            _leftSb.Append("<color=#94A3B8>XYZ:</color> <color=#F1F5F9>")
                   .Append(pos.x.ToString("F2")).Append(" / ")
                   .Append(pos.y.ToString("F2")).Append(" / ")
                   .Append(pos.z.ToString("F2")).AppendLine("</color>");

            _leftSb.Append("<color=#94A3B8>Block:</color> <color=#22C55E>")
                   .Append(bx).Append(' ').Append(by).Append(' ').Append(bz).AppendLine("</color>");

            _leftSb.Append("<color=#94A3B8>Chunk:</color> [").Append(cx).Append(", ").Append(cz).Append("] <color=#94A3B8>local:</color> [")
                   .Append(lx).Append(", ").Append(ly).Append(", ").Append(lz).AppendLine("]");

            if (_playerRb != null)
            {
                Vector3 vel = _playerRb.linearVelocity;
                float hSpeed = new Vector2(vel.x, vel.z).magnitude;
                _leftSb.Append("<color=#94A3B8>Speed:</color> <color=#F1F5F9>")
                       .Append(hSpeed.ToString("F1")).Append(" m/s</color> <color=#64748B>(vert: ")
                       .Append(vel.y.ToString("F1")).AppendLine(" m/s)</color>");
            }

            Transform lookTr = _playerCamera != null ? _playerCamera.transform : _playerTransform;
            float yaw = (lookTr.eulerAngles.y % 360f + 360f) % 360f;
            float pitch = lookTr.eulerAngles.x;
            if (pitch > 180f) pitch -= 360f;

            _leftSb.Append("<color=#94A3B8>Facing:</color> <color=#F1F5F9>").Append(GetCardinalFacing(yaw)).Append("</color>")
                   .Append(" <color=#64748B>(Yaw: ").Append(yaw.ToString("F1")).Append(" / Pitch: ").Append(pitch.ToString("F1")).AppendLine(")</color>");

            _leftSb.AppendLine();

            bool columnChanged = bx != _cachedBx || bz != _cachedBz || seed != _cachedSeed || dimId != _cachedDimId;
            if (columnChanged)
            {
                _cachedBx = bx;
                _cachedBz = bz;
                _cachedSeed = seed;
                _cachedDimId = dimId;

                if (overworldGen != null)
                {
                    _cachedBiome = overworldGen.GetBiome(bx, bz, seed);
                    _cachedClimate = overworldGen.SampleClimate(bx, bz, seed);
                    _cachedSurfaceY = overworldGen.GetSurfaceY(bx, bz, seed, settings);
                    _cachedContinent = null;
                    _cachedZone = null;
                }
                else if (backroomsGen != null)
                {
                    _cachedContinent = backroomsGen.GetContinentAt(bx, bz, seed);
                    _cachedZone = backroomsGen.GetZoneAt(bx, bz, seed);
                    _cachedBiome = null;
                }
            }

            if (overworldGen != null)
            {
                string biomeName = _cachedBiome != null ? _cachedBiome.biomeName : "Default";
                int yOffset = _cachedSurfaceY - by;

                _leftSb.Append("<color=#94A3B8>Biome:</color> <color=#FBBF24><b>").Append(biomeName).AppendLine("</b></color>");
                _leftSb.Append("<color=#94A3B8>Climate:</color> ")
                       .Append("<color=#64748B>C:</color><b>").Append(_cachedClimate.Continentalness.ToString("F2")).Append("</b> ")
                       .Append("<color=#64748B>E:</color><b>").Append(_cachedClimate.Erosion.ToString("F2")).Append("</b> ")
                       .Append("<color=#64748B>T:</color><b>").Append(_cachedClimate.Temperature.ToString("F2")).Append("</b> ")
                       .Append("<color=#64748B>H:</color><b>").Append(_cachedClimate.Humidity.ToString("F2")).Append("</b> ")
                       .Append("<color=#64748B>W:</color><b>").Append(_cachedClimate.Weirdness.ToString("F2")).AppendLine("</b>");

                _leftSb.Append("<color=#94A3B8>Surface Y:</color> <color=#22C55E>").Append(_cachedSurfaceY).Append("</color>")
                       .Append(" <color=#64748B>(delta: ").Append(yOffset >= 0 ? "+" : "").Append(yOffset).AppendLine(")</color>");
            }
            else if (backroomsGen != null)
            {
                string contName = _cachedContinent != null ? _cachedContinent.continentName : "Starting Sector";
                string zoneName = _cachedZone != null ? _cachedZone.zoneName : "Standard Modular Lobby";
                var dimProf = worldManager != null ? worldManager.CurrentDimensionProfile : null;
                bool canBreak = dimProf == null || dimProf.allowBlockBreaking;

                _leftSb.Append("<color=#94A3B8>Continent:</color> <color=#38BDF8><b>").Append(contName).AppendLine("</b></color>");
                _leftSb.Append("<color=#94A3B8>Sub-Zone:</color> <color=#FBBF24><b>").Append(zoneName).AppendLine("</b></color>");
                if (_cachedZone != null)
                {
                    string layoutName = _cachedZone.layout != null ? _cachedZone.layout.GetType().Name : "Default";
                    _leftSb.Append("<color=#94A3B8>Layout:</color> <color=#F1F5F9>").Append(layoutName).Append("</color>");
                    _leftSb.Append(" | Breaking: ").Append(canBreak ? "<color=#22C55E>ON</color>" : "<color=#EF4444>LOCKED</color>").AppendLine();
                }
            }
        }
        else
        {
            _leftSb.AppendLine("<color=#EF4444>Player: Spawning / Not found</color>");
        }

        _leftSb.AppendLine();
        _leftSb.Append("<color=#64748B>[F3] HUD  |  [F1/F4] Dev Menu  |  [M] Map  |  [`] IDE</color>");

        if (leftText != null)
            leftText.SetText(_leftSb);

        // ── RIGHT PANEL ───────────────────────────────────────────────────────
        _rightSb.Clear();
        PopulateTargetedBlockInfo(_rightSb, worldManager, settings, overworldGen, seed, chunkWidth);

        _rightSb.AppendLine();
        _rightSb.Append("<color=#38BDF8><b>System / Hardware</b></color>").AppendLine();
        long allocatedMem = Profiler.GetTotalAllocatedMemoryLong() / (1024 * 1024);
        long reservedMem = Profiler.GetTotalReservedMemoryLong() / (1024 * 1024);
        _rightSb.Append("<color=#94A3B8>Resolution:</color> ").Append(Screen.width).Append('x').Append(Screen.height).AppendLine();
        _rightSb.Append("<color=#94A3B8>Memory:</color> ").Append(allocatedMem).Append("MB alloc / ").Append(reservedMem).AppendLine("MB reserved");

        if (rightText != null)
            rightText.SetText(_rightSb);
    }

    private void PopulateTargetedBlockInfo(StringBuilder sb, VoxelWorldManager worldManager, VoxelWorldSettings settings, OverworldGenerator overworldGen, int seed, int chunkWidth)
    {
        var raycaster = WorldRaycaster.Instance;
        bool hasHit = false;
        Vector3 hitPoint = Vector3.zero;
        Vector3 hitNormal = Vector3.up;
        Collider hitCollider = null;
        PlacedItem hoveredEntity = null;

        if (raycaster != null && raycaster.HasHit)
        {
            hasHit = true;
            hitPoint = raycaster.Point;
            hitNormal = raycaster.Normal;
            hitCollider = raycaster.Collider;
            hoveredEntity = raycaster.HoveredEntity;
        }
        else if (_playerCamera != null)
        {
            Vector3 fallbackOrigin = _playerCamera.transform.position + _playerCamera.transform.forward * 0.35f;
            Ray ray = new Ray(fallbackOrigin, _playerCamera.transform.forward);
            if (Physics.Raycast(ray, out RaycastHit hit, 8f, ~0, QueryTriggerInteraction.Ignore))
            {
                hasHit = true;
                hitPoint = hit.point;
                hitNormal = hit.normal;
                hitCollider = hit.collider;
                hoveredEntity = hitCollider.GetComponentInParent<PlacedItem>();
            }
        }

        if (!hasHit)
        {
            sb.Append("<color=#64748B><b>Targeted Block:</b> None (Air / Out of range)</color>").AppendLine();
            return;
        }

        if (hoveredEntity != null)
        {
            string entityName = hoveredEntity.ItemData != null ? hoveredEntity.ItemData.itemName : hoveredEntity.gameObject.name;
            float dist = _playerCamera != null ? Vector3.Distance(_playerCamera.transform.position, hitPoint) : 0f;

            sb.Append("<color=#38BDF8><b>Targeted Entity</b></color>").AppendLine();
            sb.Append("  <color=#94A3B8>Name:</color> <color=#FBBF24><b>").Append(entityName).AppendLine("</b></color>");
            sb.Append("  <color=#94A3B8>Type:</color> <color=#F1F5F9>").Append(hoveredEntity.GetType().Name).AppendLine("</color>");
            sb.Append("  <color=#94A3B8>Distance:</color> <color=#F1F5F9>").Append(dist.ToString("F2")).AppendLine("m</color>");
            sb.Append("  <color=#94A3B8>Interactable:</color> <color=#F1F5F9>").Append(hoveredEntity.IsInteractable).AppendLine("</color>");
            return;
        }

        Vector3 blockCenter = hitPoint - hitNormal * WorldRaycaster.HitBias;
        Vector3Int targetPos = VoxelBlockPlacer.WorldPointToBlockCoord(blockCenter);
        float distance = _playerCamera != null ? Vector3.Distance(_playerCamera.transform.position, hitPoint) : 0f;

        byte blockId = 0;
        string blockName = "Air";
        bool isBreakable = false;

        if (worldManager != null)
        {
            blockId = worldManager.GetBlockAt(targetPos.x, targetPos.y, targetPos.z);
            if (blockId == 0)
            {
                Vector3 deeperCenter = hitPoint - hitNormal * (WorldRaycaster.HitBias * 1.5f);
                Vector3Int deeperPos = VoxelBlockPlacer.WorldPointToBlockCoord(deeperCenter);
                byte deeperId = worldManager.GetBlockAt(deeperPos.x, deeperPos.y, deeperPos.z);
                if (deeperId != 0)
                {
                    targetPos = deeperPos;
                    blockId = deeperId;
                }
            }

            if (settings != null && settings.blockRegistry != null)
            {
                var blockDef = settings.blockRegistry.GetBlock(blockId);
                if (blockDef != null)
                {
                    blockName = blockDef.blockName;
                    isBreakable = !blockDef.isUnbreakable;
                }
                else if (blockId != 0)
                {
                    blockName = "Unknown Block";
                }
            }
        }

        int tcx = Mathf.FloorToInt((float)targetPos.x / chunkWidth);
        int tcz = Mathf.FloorToInt((float)targetPos.z / chunkWidth);
        int tlx = targetPos.x - tcx * chunkWidth;
        int tly = settings != null ? settings.WorldYToLocal(targetPos.y) : targetPos.y;
        int tlz = targetPos.z - tcz * chunkWidth;
        bool dimLocked = worldManager != null && worldManager.CurrentDimensionProfile != null && !worldManager.CurrentDimensionProfile.allowBlockBreaking;

        sb.Append("<color=#38BDF8><b>Targeted Block</b></color>").AppendLine();
        sb.Append("  <color=#94A3B8>Name:</color> <color=#FBBF24><b>").Append(blockName).Append("</b></color>")
          .Append(" <color=#64748B>(ID: ").Append(blockId).AppendLine(")</color>");
        sb.Append("  <color=#94A3B8>Pos:</color> <color=#F1F5F9>").Append(targetPos.x).Append(", ").Append(targetPos.y).Append(", ").Append(targetPos.z).AppendLine("</color>");
        sb.Append("  <color=#94A3B8>Chunk:</color> [").Append(tcx).Append(", ").Append(tcz).Append("] <color=#94A3B8>local:</color> [")
          .Append(tlx).Append(", ").Append(tly).Append(", ").Append(tlz).AppendLine("]");
        sb.Append("  <color=#94A3B8>Face:</color> <color=#22C55E>").Append(GetFaceName(hitNormal)).AppendLine("</color>");
        sb.Append("  <color=#94A3B8>Distance:</color> <color=#F1F5F9>").Append(distance.ToString("F2")).AppendLine("m</color>");

        if (dimLocked)
            sb.AppendLine("  <color=#94A3B8>Breakable:</color> <color=#EF4444>False (Dimension Locked)</color>");
        else
            sb.Append("  <color=#94A3B8>Breakable:</color> ").Append(isBreakable ? "<color=#22C55E>True</color>" : "<color=#EF4444>False (Unbreakable)</color>").AppendLine();

        if (overworldGen != null)
        {
            var targetBiome = overworldGen.GetBiome(targetPos.x, targetPos.z, seed);
            if (targetBiome != null)
                sb.Append("  <color=#94A3B8>Target Biome:</color> <color=#F1F5F9>").Append(targetBiome.biomeName).AppendLine("</color>");
        }
    }

    private static string GetCardinalFacing(float yaw)
    {
        if (yaw >= 315f || yaw < 45f) return "North (+Z)";
        if (yaw >= 45f && yaw < 135f) return "East (+X)";
        if (yaw >= 135f && yaw < 225f) return "South (-Z)";
        return "West (-X)";
    }

    private static string GetFaceName(Vector3 normal)
    {
        if (normal.y > 0.5f) return "Top (+Y)";
        if (normal.y < -0.5f) return "Bottom (-Y)";
        if (normal.z > 0.5f) return "North (+Z)";
        if (normal.z < -0.5f) return "South (-Z)";
        if (normal.x > 0.5f) return "East (+X)";
        if (normal.x < -0.5f) return "West (-X)";
        return "Angled";
    }
}
