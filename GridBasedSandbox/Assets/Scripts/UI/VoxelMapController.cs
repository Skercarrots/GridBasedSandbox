using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// High-performance, prefab-driven real-time in-game map for Overworld and Backrooms.
/// Uses dirty-gated off-thread pixel rendering with double-buffered Color32 arrays
/// so standing still costs 0 ms and moving never stalls the main thread.
/// </summary>
public class VoxelMapController : UIWindow
{
    public static VoxelMapController Instance { get; private set; }

    [Header("Map Settings")]
    [Range(96, 256)]
    [SerializeField] private int mapResolution = 128;

    [SerializeField] private int viewRadius = 48;

    [Tooltip("Minimum seconds between async texture rebuilds while moving.")]
    [Range(0.05f, 0.5f)]
    [SerializeField] private float minRefreshInterval = 0.12f;

    [Header("Prefab UI References")]
    [SerializeField] private RawImage mapImage;
    [SerializeField] private RectTransform playerArrow;
    [SerializeField] private TMP_Text titleText;
    [SerializeField] private TMP_Text continentText;
    [SerializeField] private TMP_Text zoneText;
    [SerializeField] private TMP_Text coordsText;
    [SerializeField] private TMP_Text zoomText;
    [SerializeField] private UIButtonWidget zoomInButton;
    [SerializeField] private UIButtonWidget zoomOutButton;
    [SerializeField] private UIButtonWidget closeButton;

    // Double-buffered textures & async state
    private Texture2D _mapTexture;
    private Color32[] _frontBuffer;
    private Color32[] _backBuffer;
    private volatile bool _isRendering;
    private volatile bool _uploadReady;
    private volatile bool _disposed;
    private bool _dirty = true;
    private bool _pendingRebuild;
    private float _nextRebuildTime;

    // Dirty-tracking state
    private int _lastPlayerX = int.MinValue;
    private int _lastPlayerY = int.MinValue;
    private int _lastPlayerZ = int.MinValue;
    private int _lastViewRadius = -1;
    private int _lastSeed = int.MinValue;
    private string _lastDimId;
    private float _lastArrowYaw = -999f;

    private Transform _playerTransform;
    private readonly StringBuilder _coordsSb = new StringBuilder(48);

    // Reusable scratch buffers owned by the single in-flight background worker
    private readonly List<BackroomsGenerator.MapSpecialRoomEntry> _specialRoomsScratch = new(16);
    private BackroomsZoneProfile[] _zoneGridScratch;
    private BackroomsContinentProfile[] _contGridScratch;
    private bool[] _isoGridScratch;

    private static readonly BackroomsGenerator.BackroomsMapPalette BackroomsPalette = new()
    {
        corridorFloor = new Color32(215, 198, 115, 255),
        roomFloor = new Color32(195, 180, 105, 255),
        solidWall = new Color32(48, 42, 28, 255),
        halfWall = new Color32(165, 130, 65, 255),
        doorway = new Color32(255, 160, 40, 255),
        specialRoom = new Color32(130, 195, 210, 255),
        poolDeck = new Color32(210, 232, 232, 255),
        poolShallow = new Color32(95, 190, 205, 255),
        poolDeep = new Color32(38, 122, 152, 255),
        drainGrate = new Color32(140, 155, 165, 255),
        light = new Color32(255, 255, 240, 255)
    };

    private static readonly Color32 ColWater = new Color32(40, 100, 200, 255);
    private static readonly Color32 ColGrass = new Color32(80, 160, 60, 255);
    private static readonly Color32 ColSand = new Color32(220, 200, 120, 255);
    private static readonly Color32 ColStone = new Color32(140, 140, 140, 255);
    private static readonly Color32 ColEmpty = new Color32(20, 24, 32, 255);

    protected override void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        base.Awake();

        EnsureTextureBuffers();
        BindButtons();
        UpdateZoomLabel();
    }

    private void OnDestroy()
    {
        _disposed = true;
        if (_mapTexture != null)
        {
            Destroy(_mapTexture);
            _mapTexture = null;
        }
    }

    protected override void OnAfterOpen()
    {
        _dirty = true;
        _nextRebuildTime = 0f;
        _lastArrowYaw = -999f;
        UpdatePlayerMarker();
        TryScheduleMapRebuild();
    }

    private void Update()
    {
        if (!IsOpen) return;

        // Upload completed off-thread texture buffer on main thread
        if (_uploadReady)
        {
            _uploadReady = false;
            SwapAndUploadTexture();
            if (_pendingRebuild)
            {
                _pendingRebuild = false;
                _dirty = true;
            }
        }

        // Zoom shortcuts
        if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.KeypadPlus))
            AdjustZoom(-16);
        if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus))
            AdjustZoom(+16);

        UpdatePlayerMarker();
        TryScheduleMapRebuild();
    }

    public void ToggleMap() => Toggle();

    public void SetMapVisible(bool visible) => SetOpen(visible);

    public void AdjustZoom(int delta)
    {
        int clamped = Mathf.Clamp(viewRadius + delta, 16, 160);
        if (clamped == viewRadius) return;
        viewRadius = clamped;
        _dirty = true;
        UpdateZoomLabel();
        if (IsOpen)
            TryScheduleMapRebuild();
    }

    private void EnsureTextureBuffers()
    {
        int len = mapResolution * mapResolution;
        if (_frontBuffer == null || _frontBuffer.Length != len)
            _frontBuffer = new Color32[len];
        if (_backBuffer == null || _backBuffer.Length != len)
            _backBuffer = new Color32[len];

        if (_mapTexture == null)
        {
            _mapTexture = new Texture2D(mapResolution, mapResolution, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        if (mapImage != null)
            mapImage.texture = _mapTexture;
    }

    private void BindButtons()
    {
        zoomInButton?.BindClick(() => AdjustZoom(-16));
        zoomOutButton?.BindClick(() => AdjustZoom(+16));
        closeButton?.BindClick(Close);
    }

    private void UpdateZoomLabel()
    {
        if (zoomText != null)
            zoomText.SetText("Radius: {0}m  [+/-]", viewRadius);
    }

    private Transform GetPlayer()
    {
        if (_playerTransform != null) return _playerTransform;

        var vwm = VoxelWorldManager.Instance;
        if (vwm != null && vwm.PlayerTransform != null)
        {
            _playerTransform = vwm.PlayerTransform;
            return _playerTransform;
        }

        var playerObj = GameObject.FindWithTag("Player");
        if (playerObj != null)
        {
            _playerTransform = playerObj.transform;
            return _playerTransform;
        }

        var cam = Camera.main;
        if (cam != null)
        {
            _playerTransform = cam.transform;
            return _playerTransform;
        }

        return null;
    }

    private void UpdatePlayerMarker()
    {
        var player = GetPlayer();
        if (player == null) return;

        if (playerArrow != null)
        {
            Transform lookTr = null;
            if (WorldRaycaster.Instance != null && WorldRaycaster.Instance.PlayerCamera != null)
                lookTr = WorldRaycaster.Instance.PlayerCamera.transform;
            else
            {
                var cam = player.GetComponentInChildren<Camera>();
                lookTr = cam != null ? cam.transform : (Camera.main != null ? Camera.main.transform : player);
            }

            float yaw = lookTr.eulerAngles.y;
            if (Mathf.Abs(Mathf.DeltaAngle(_lastArrowYaw, yaw)) > 0.25f)
            {
                _lastArrowYaw = yaw;
                playerArrow.localRotation = Quaternion.Euler(0f, 0f, -yaw);
            }
        }

        int px = Mathf.RoundToInt(player.position.x);
        int py = Mathf.RoundToInt(player.position.y);
        int pz = Mathf.RoundToInt(player.position.z);

        if (px != _lastPlayerX || py != _lastPlayerY || pz != _lastPlayerZ)
        {
            if (px != _lastPlayerX || pz != _lastPlayerZ)
                _dirty = true;

            _lastPlayerX = px;
            _lastPlayerY = py;
            _lastPlayerZ = pz;

            if (coordsText != null)
            {
                _coordsSb.Clear();
                _coordsSb.Append("POS: <color=#F1F5F9>").Append(px).Append(", ").Append(py).Append(", ").Append(pz).Append("</color>");
                coordsText.SetText(_coordsSb);
            }
        }
    }

    private void TryScheduleMapRebuild()
    {
        var player = GetPlayer();
        if (player == null) return;

        var vwm = VoxelWorldManager.Instance;
        var dimMgr = DimensionManager.Instance;
        int seed = vwm != null ? vwm.Seed : 0;
        string dimId = dimMgr != null ? dimMgr.CurrentDimensionId : "overworld";

        if (seed != _lastSeed || dimId != _lastDimId || viewRadius != _lastViewRadius)
            _dirty = true;

        if (!_dirty) return;
        if (Time.unscaledTime < _nextRebuildTime) return;

        if (_isRendering)
        {
            _pendingRebuild = true;
            return;
        }

        _dirty = false;
        _lastSeed = seed;
        _lastDimId = dimId;
        _lastViewRadius = viewRadius;
        _nextRebuildTime = Time.unscaledTime + minRefreshInterval;

        int playerX = Mathf.RoundToInt(player.position.x);
        int playerZ = Mathf.RoundToInt(player.position.z);

        var backroomsGen = vwm != null ? vwm.WorldGenerator as BackroomsGenerator : null;
        var overworldGen = vwm != null ? vwm.WorldGenerator as OverworldGenerator : null;
        var settings = vwm != null ? vwm.Settings : null;

        // Ensure generators have baked thread-safe lookup tables on the main thread
        backroomsGen?.Prepare();
        overworldGen?.Prepare();

        UpdateHeaderLabels(playerX, playerZ, seed, dimMgr, backroomsGen);

        EnsureTextureBuffers();
        int res = mapResolution;
        int radius = viewRadius;
        float step = (radius * 2f) / res;
        float startX = playerX - radius;
        float startZ = playerZ - radius;
        Color32[] targetBuffer = _backBuffer;

        _isRendering = true;
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed) return;

                if (backroomsGen != null)
                {
                    backroomsGen.FillMapBuffer(
                        targetBuffer, res, startX, startZ, step, seed,
                        in BackroomsPalette, _specialRoomsScratch,
                        ref _zoneGridScratch, ref _contGridScratch, ref _isoGridScratch);
                }
                else if (overworldGen != null && settings != null)
                {
                    FillOverworldBuffer(targetBuffer, res, startX, startZ, step, seed, overworldGen, settings);
                }
                else
                {
                    for (int i = 0; i < targetBuffer.Length; i++)
                        targetBuffer[i] = ColEmpty;
                }

                if (!_disposed)
                    _uploadReady = true;
            }
            finally
            {
                _isRendering = false;
            }
        });
    }

    private void UpdateHeaderLabels(int playerX, int playerZ, int seed, DimensionManager dimMgr, BackroomsGenerator backroomsGen)
    {
        string dimTitle = dimMgr != null && dimMgr.CurrentDimension != null
            ? dimMgr.CurrentDimension.dimensionName
            : "World Map";

        if (titleText != null)
            titleText.text = dimTitle.ToUpperInvariant();

        if (backroomsGen != null)
        {
            var cont = backroomsGen.GetContinentAt(playerX, playerZ, seed);
            var zone = backroomsGen.GetZoneAt(playerX, playerZ, seed);

            if (continentText != null)
                continentText.text = cont != null ? $"<color=#38BDF8>CONTINENT:</color> {cont.continentName}" : string.Empty;
            if (zoneText != null)
                zoneText.text = zone != null ? $"<color=#FBBF24>SUB-ZONE:</color> {zone.zoneName}" : string.Empty;
        }
        else
        {
            if (continentText != null) continentText.text = "<color=#38BDF8>SURFACE EXPEDITION</color>";
            if (zoneText != null) zoneText.text = string.Empty;
        }
    }

    private static void FillOverworldBuffer(
        Color32[] buffer,
        int res,
        float startX,
        float startZ,
        float step,
        int seed,
        OverworldGenerator gen,
        VoxelWorldSettings settings)
    {
        for (int py = 0; py < res; py++)
        {
            int wz = Mathf.RoundToInt(startZ + py * step);
            int rowOffset = py * res;

            for (int px = 0; px < res; px++)
            {
                int wx = Mathf.RoundToInt(startX + px * step);
                int surfaceY = gen.GetSurfaceY(wx, wz, seed, settings);
                if (surfaceY < 0) buffer[rowOffset + px] = ColWater;
                else if (surfaceY < 4) buffer[rowOffset + px] = ColSand;
                else if (surfaceY > 60) buffer[rowOffset + px] = ColStone;
                else buffer[rowOffset + px] = ColGrass;
            }
        }
    }

    private void SwapAndUploadTexture()
    {
        if (_mapTexture == null || _backBuffer == null) return;

        var temp = _frontBuffer;
        _frontBuffer = _backBuffer;
        _backBuffer = temp;

        _mapTexture.SetPixels32(_frontBuffer);
        _mapTexture.Apply(false);
    }
}
