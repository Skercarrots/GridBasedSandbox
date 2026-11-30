using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.Profiling;

/// <summary>
/// Minimalist, zero-GC Minecraft-style (F3) in-game debug screen.
/// Starts hidden; right panel is anchored Bottom-Right so it never collides with the Minimap or Inventory.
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

    private float _fpsAccumulator;
    private int _fpsFrames;
    private float _fpsTimer = 0.2f;
    private float _currentFps = 60f;
    private float _currentMs = 16.6f;
    private float _nextRefreshTime;

    private int _cachedBx = int.MinValue;
    private int _cachedBz = int.MinValue;
    private int _cachedSeed = int.MinValue;
    private string _cachedDimId;
    private BiomeDefinition _cachedBiome;
    private ClimatePoint _cachedClimate;
    private int _cachedSurfaceY;
    private BackroomsContinentProfile _cachedContinent;
    private BackroomsZoneProfile _cachedZone;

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

        if (canvasGroup != null)
        {
            canvasGroup.interactable = false;
            canvasGroup.blocksRaycasts = false;
        }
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

        // ── LEFT PANEL (Top-Left) ─────────────────────────────────────────────
        _leftSb.Clear();
        _leftSb.Append("<color=#F3F4F6><b>DEBUG</b></color>   <color=#34D399>").Append(Mathf.RoundToInt(_currentFps)).Append(" fps</color>")
               .Append(" <color=#6B7280>(");
        UIStringFormat.AppendFixed1(_leftSb, _currentMs);
        _leftSb.AppendLine(" ms)</color>");

        if (worldManager != null)
        {
            string dimName = worldManager.CurrentDimensionProfile != null
                ? worldManager.CurrentDimensionProfile.dimensionName
                : dimId;
            _leftSb.Append("<color=#9CA3AF>Dimension</color>  <color=#F3F4F6>").Append(dimName).AppendLine("</color>");
            _leftSb.Append("<color=#9CA3AF>Seed</color>       <color=#F3F4F6>").Append(seed).AppendLine("</color>");
            _leftSb.Append("<color=#9CA3AF>Chunks</color>     <color=#F3F4F6>").Append(worldManager.ActiveChunkCount)
                   .Append("</color> <color=#6B7280>LOD0 · ").Append(worldManager.Lod1ColumnCount)
                   .Append(" LOD1 · ").Append(worldManager.Lod2ColumnCount)
                   .Append(" LOD2 · ").Append(worldManager.GenQueueCount).Append(" gen · ")
                   .Append(worldManager.RebuildQueueCount).AppendLine(" mesh</color>");
            if (worldManager.IsBrgActive)
            {
                _leftSb.Append("<color=#9CA3AF>BRG</color>        <color=#F3F4F6>").Append(worldManager.BrgSubchunkCount)
                       .Append("</color> <color=#6B7280>subchunks · ").Append(worldManager.VisibleLod0Subchunks)
                       .Append(" vis · ").Append(worldManager.ActiveColliderCount).AppendLine(" col</color>");
            }
        }
        else
        {
            _leftSb.AppendLine("<color=#6B7280>WorldManager unavailable</color>");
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

            _leftSb.Append("<color=#9CA3AF>XYZ</color>        <color=#F3F4F6>");
            UIStringFormat.AppendFixed2(_leftSb, pos.x);
            _leftSb.Append(" / ");
            UIStringFormat.AppendFixed2(_leftSb, pos.y);
            _leftSb.Append(" / ");
            UIStringFormat.AppendFixed2(_leftSb, pos.z);
            _leftSb.AppendLine("</color>");

            _leftSb.Append("<color=#9CA3AF>Block</color>      <color=#F3F4F6>")
                   .Append(bx).Append(' ').Append(by).Append(' ').Append(bz)
                   .Append("   <color=#6B7280>chunk [").Append(cx).Append(", ").Append(cz)
                   .Append("] local [").Append(lx).Append(", ").Append(ly).Append(", ").Append(lz).AppendLine("]</color>");

            if (_playerRb != null)
            {
                Vector3 vel = _playerRb.linearVelocity;
                float hSpeed = new Vector2(vel.x, vel.z).magnitude;
                _leftSb.Append("<color=#9CA3AF>Speed</color>      <color=#F3F4F6>");
                UIStringFormat.AppendFixed1(_leftSb, hSpeed);
                _leftSb.Append(" m/s</color> <color=#6B7280>(v ");
                UIStringFormat.AppendFixed1(_leftSb, vel.y);
                _leftSb.AppendLine(")</color>");
            }

            Transform lookTr = _playerCamera != null ? _playerCamera.transform : _playerTransform;
            float yaw = (lookTr.eulerAngles.y % 360f + 360f) % 360f;
            float pitch = lookTr.eulerAngles.x;
            if (pitch > 180f) pitch -= 360f;

            _leftSb.Append("<color=#9CA3AF>Facing</color>     <color=#F3F4F6>").Append(GetCardinalFacing(yaw)).Append("</color>")
                   .Append(" <color=#6B7280>(");
            UIStringFormat.AppendFixed1(_leftSb, yaw);
            _leftSb.Append(" / ");
            UIStringFormat.AppendFixed1(_leftSb, pitch);
            _leftSb.AppendLine(")</color>");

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

                _leftSb.Append("<color=#9CA3AF>Biome</color>      <color=#F3F4F6>").Append(biomeName).AppendLine("</color>");
                _leftSb.Append("<color=#9CA3AF>Surface Y</color>  <color=#F3F4F6>").Append(_cachedSurfaceY)
                       .Append("</color> <color=#6B7280>(").Append(yOffset >= 0 ? "+" : "").Append(yOffset).AppendLine(")</color>");
            }
            else if (backroomsGen != null)
            {
                string contName = _cachedContinent != null ? _cachedContinent.continentName : "Starting Sector";
                string zoneName = _cachedZone != null ? _cachedZone.zoneName : "Standard Lobby";
                var dimProf = worldManager != null ? worldManager.CurrentDimensionProfile : null;
                bool canBreak = dimProf == null || dimProf.allowBlockBreaking;

                _leftSb.Append("<color=#9CA3AF>Sector</color>     <color=#F3F4F6>").Append(contName).AppendLine("</color>");
                _leftSb.Append("<color=#9CA3AF>Zone</color>       <color=#F3F4F6>").Append(zoneName).AppendLine("</color>");
                _leftSb.Append("<color=#9CA3AF>Breaking</color>   ").Append(canBreak ? "<color=#34D399>On</color>" : "<color=#F87171>Locked</color>").AppendLine();
            }
        }
        else
        {
            _leftSb.AppendLine("<color=#F87171>Player unavailable</color>");
        }

        _leftSb.AppendLine();
        _leftSb.Append("<color=#6B7280>F3 HUD · M Minimap · F1 Dev · ` IDE · Esc Menu</color>");

        if (leftText != null)
            leftText.SetText(_leftSb);

        // ── RIGHT PANEL (Bottom-Right) ────────────────────────────────────────
        _rightSb.Clear();
        PopulateTargetedBlockInfo(_rightSb, worldManager, settings, overworldGen, seed, chunkWidth);
        PopulateActiveRobotTelemetry(_rightSb);

        _rightSb.AppendLine();
        long allocatedMem = Profiler.GetTotalAllocatedMemoryLong() / (1024 * 1024);
        long reservedMem = Profiler.GetTotalReservedMemoryLong() / (1024 * 1024);
        _rightSb.Append("<color=#6B7280>").Append(Screen.width).Append('x').Append(Screen.height)
                .Append("  ·  ").Append(allocatedMem).Append('/').Append(reservedMem).Append(" MB</color>");

        if (rightText != null)
            rightText.SetText(_rightSb);
    }

    private void PopulateActiveRobotTelemetry(StringBuilder sb)
    {
        var motors = VoxelGridMotor.ActiveMotors;
        if (motors.Count == 0) return;

        VoxelGridMotor nearest = null;
        float bestDistSq = float.MaxValue;
        Vector3 refPos = _playerTransform != null ? _playerTransform.position : Vector3.zero;

        for (int i = 0; i < motors.Count; i++)
        {
            var m = motors[i];
            if (m == null) continue;
            float d2 = (m.transform.position - refPos).sqrMagnitude;
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                nearest = m;
            }
        }

        if (nearest == null) return;

        sb.AppendLine();
        sb.Append("<color=#F3F4F6><b>ROBOT</b></color>   <color=#38BDF8>").Append(nearest.gameObject.name)
          .Append("</color> <color=#6B7280>(").Append(motors.Count).Append(" active · Gizmos ")
          .Append(RobotDebugOverlay.GlobalOverlayEnabled ? "On" : "Off").AppendLine(")</color>");

        var sensor = nearest.GetComponent<VoxelBodySensor>();
        Vector3Int cell = sensor != null ? sensor.OccupiedBlock() : Vector3Int.FloorToInt(nearest.transform.position);
        sb.Append("<color=#9CA3AF>State</color>   <color=#F3F4F6>").Append(nearest.State)
          .Append("</color> <color=#6B7280>@ (").Append(cell.x).Append(", ").Append(cell.y).Append(", ").Append(cell.z).AppendLine(")</color>");

        if (nearest.LastDiagnostic.HasFailure)
        {
            sb.Append("<color=#9CA3AF>Fail</color>    <color=#F87171>").Append(nearest.LastDiagnostic.FormatSummary()).AppendLine("</color>");
        }
    }

    private void PopulateTargetedBlockInfo(StringBuilder sb, VoxelWorldManager worldManager, VoxelWorldSettings settings, OverworldGenerator overworldGen, int seed, int chunkWidth)
    {
        var raycaster = WorldRaycaster.Instance;
        bool hasHit = false;
        Vector3 hitPoint = Vector3.zero;
        Vector3 hitNormal = Vector3.up;
        PlacedItem hoveredEntity = null;

        if (raycaster != null && raycaster.HasHit)
        {
            hasHit = true;
            hitPoint = raycaster.Point;
            hitNormal = raycaster.Normal;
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
                hoveredEntity = hit.collider.GetComponentInParent<PlacedItem>();
            }
        }

        if (!hasHit)
        {
            sb.AppendLine("<color=#6B7280>TARGET  None</color>");
            return;
        }

        if (hoveredEntity != null)
        {
            string entityName = hoveredEntity.ItemData != null ? hoveredEntity.ItemData.itemName : hoveredEntity.gameObject.name;
            float dist = _playerCamera != null ? Vector3.Distance(_playerCamera.transform.position, hitPoint) : 0f;

            sb.AppendLine("<color=#F3F4F6><b>TARGET ENTITY</b></color>");
            sb.Append("<color=#9CA3AF>Name</color>      <color=#F3F4F6>").Append(entityName).AppendLine("</color>");
            sb.Append("<color=#9CA3AF>Distance</color>  <color=#F3F4F6>");
            UIStringFormat.AppendFixed2(sb, dist);
            sb.AppendLine("m</color>");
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
                    blockName = "Unknown";
                }
            }
        }

        bool dimLocked = worldManager != null && worldManager.CurrentDimensionProfile != null && !worldManager.CurrentDimensionProfile.allowBlockBreaking;

        sb.Append("<color=#F3F4F6><b>TARGET</b></color>  <color=#F3F4F6>").Append(blockName)
          .Append("</color> <color=#6B7280>#").Append(blockId).AppendLine("</color>");
        sb.Append("<color=#9CA3AF>Pos</color>     <color=#F3F4F6>")
          .Append(targetPos.x).Append(", ").Append(targetPos.y).Append(", ").Append(targetPos.z).AppendLine("</color>");
        sb.Append("<color=#9CA3AF>Face</color>    <color=#F3F4F6>").Append(GetFaceName(hitNormal))
          .Append("</color> <color=#6B7280>(");
        UIStringFormat.AppendFixed2(sb, distance);
        sb.AppendLine("m)</color>");

        if (dimLocked)
            sb.AppendLine("<color=#9CA3AF>Break</color>   <color=#F87171>Locked</color>");
        else
            sb.Append("<color=#9CA3AF>Break</color>   ").Append(isBreakable ? "<color=#34D399>Yes</color>" : "<color=#F87171>No</color>").AppendLine();

        if (overworldGen != null)
        {
            var targetBiome = overworldGen.GetBiome(targetPos.x, targetPos.z, seed);
            if (targetBiome != null)
                sb.Append("<color=#9CA3AF>Biome</color>   <color=#F3F4F6>").Append(targetBiome.biomeName).AppendLine("</color>");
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
