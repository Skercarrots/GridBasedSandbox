// RobotDebugCamera.cs
// Runtime debug camera switcher allowing the player to switch between the normal
// Player Camera and a Third-Person Follow or First-Person POV camera on any active
// RobotController in the scene. Accessible from Dev Menu > World > Camera or F6.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

public class RobotDebugCamera : MonoBehaviour
{
    public enum ViewMode
    {
        Player      = 0,
        RobotFollow = 1,
        RobotPOV    = 2
    }

    public static RobotDebugCamera Instance { get; private set; }
    public static bool IsRobotCamActive => Instance != null && Instance.CurrentMode != ViewMode.Player && Instance.TargetRobot != null;

    public ViewMode        CurrentMode { get; private set; } = ViewMode.Player;
    public RobotController TargetRobot { get; private set; }

    private Camera        _debugCam;
    private Camera        _playerCam;
    private AudioListener _debugAudioListener;
    private AudioListener _playerAudioListener;
    private float         _orbitYawOffset;
    private float         _orbitPitch = 24f;
    private float         _followDistance = 3.6f;

    private readonly List<RobotController> _robotsScratch = new(8);
    private GUIStyle _bannerStyle;

    public static RobotDebugCamera EnsureInstance()
    {
        if (Instance != null) return Instance;
        var go = new GameObject("RobotDebugCamera");
        Instance = go.AddComponent<RobotDebugCamera>();
        if (Application.isPlaying)
            DontDestroyOnLoad(go);
        return Instance;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        _debugCam = gameObject.AddComponent<Camera>();
        _debugCam.enabled = false;
        _debugCam.fieldOfView = 62f;
        _debugCam.nearClipPlane = 0.15f;
        _debugCam.farClipPlane = 1000f;

        var urpData = gameObject.AddComponent<UniversalAdditionalCameraData>();
        urpData.renderPostProcessing = true;
        urpData.antialiasing = AntialiasingMode.FastApproximateAntialiasing;

        _debugAudioListener = gameObject.AddComponent<AudioListener>();
        _debugAudioListener.enabled = false;

        if (DimensionManager.Instance != null)
            DimensionManager.Instance.OnDimensionChanging += HandleDimensionChanging;
    }

    private void OnDestroy()
    {
        if (DimensionManager.Instance != null)
            DimensionManager.Instance.OnDimensionChanging -= HandleDimensionChanging;
        RestorePlayerCamera();
        if (Instance == this) Instance = null;
    }

    private void HandleDimensionChanging(DimensionProfile _)
    {
        SetPlayerCamera();
    }

    public string GetDisplayLabel()
    {
        if (CurrentMode == ViewMode.Player || TargetRobot == null)
            return "Player";
        string suffix = CurrentMode == ViewMode.RobotFollow ? "3P" : "1P";
        return $"{TargetRobot.DeviceName} ({suffix})";
    }

    /// <summary>Cycles Player -> Robot1(3P) -> Robot1(1P) -> Robot2(3P) -> ... -> Player.</summary>
    public string CycleCamera(int direction = 1)
    {
        CollectActiveRobots(_robotsScratch);
        if (_robotsScratch.Count == 0)
        {
            SetPlayerCamera();
            return "Player (no robots)";
        }

        // Flatten options: index 0 = Player; for each robot r: 1+r*2 = Follow, 2+r*2 = POV
        int totalSlots = 1 + _robotsScratch.Count * 2;
        int curSlot = 0;
        if (CurrentMode != ViewMode.Player && TargetRobot != null)
        {
            int idx = _robotsScratch.IndexOf(TargetRobot);
            if (idx >= 0)
                curSlot = 1 + idx * 2 + (CurrentMode == ViewMode.RobotPOV ? 1 : 0);
        }

        int nextSlot = (curSlot + (direction >= 0 ? 1 : -1) + totalSlots) % totalSlots;
        if (nextSlot == 0)
        {
            SetPlayerCamera();
            return GetDisplayLabel();
        }

        int robotIdx = (nextSlot - 1) / 2;
        ViewMode mode = ((nextSlot - 1) % 2 == 0) ? ViewMode.RobotFollow : ViewMode.RobotPOV;
        SetRobotCamera(_robotsScratch[robotIdx], mode);
        return GetDisplayLabel();
    }

    public void SetPlayerCamera()
    {
        CurrentMode = ViewMode.Player;
        TargetRobot = null;
        RestorePlayerCamera();
    }

    public void SetRobotCamera(RobotController robot, ViewMode mode = ViewMode.RobotFollow)
    {
        if (robot == null || mode == ViewMode.Player)
        {
            SetPlayerCamera();
            return;
        }

        ResolvePlayerCamera();
        TargetRobot = robot;
        CurrentMode = mode;
        _orbitYawOffset = 0f;

        if (_playerCam != null)
        {
            _debugCam.clearFlags      = _playerCam.clearFlags;
            _debugCam.backgroundColor = _playerCam.backgroundColor;
            _debugCam.cullingMask     = _playerCam.cullingMask;
            _debugCam.farClipPlane    = _playerCam.farClipPlane;
            _debugCam.fieldOfView     = _playerCam.fieldOfView;

            _playerCam.enabled = false;
            if (_playerAudioListener != null)
                _playerAudioListener.enabled = false;
        }

        _debugCam.enabled = true;
        if (_debugAudioListener != null)
            _debugAudioListener.enabled = true;

        SnapCameraImmediate();
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
    }

    private void ResolvePlayerCamera()
    {
        if (_playerCam != null) return;

        if (PlayerController.Instance != null)
        {
            _playerCam = PlayerController.Instance.GetComponentInChildren<Camera>(true);
        }
        if (_playerCam == null)
        {
            Camera main = Camera.main;
            if (main != null && main != _debugCam)
                _playerCam = main;
        }
        if (_playerCam != null)
            _playerAudioListener = _playerCam.GetComponent<AudioListener>();
    }

    private void RestorePlayerCamera()
    {
        if (_debugCam != null)
            _debugCam.enabled = false;
        if (_debugAudioListener != null)
            _debugAudioListener.enabled = false;

        if (_playerCam != null)
        {
            _playerCam.enabled = true;
            if (_playerAudioListener != null)
                _playerAudioListener.enabled = true;
        }
    }

    private void Update()
    {
        if (!Application.isPlaying) return;

        // Quick toggle hotkey F6 when no modal UI is open
        if (!GameState.IsAnyUIOpen && Input.GetKeyDown(KeyCode.F6))
        {
            CycleCamera(+1);
        }

        if (CurrentMode == ViewMode.Player) return;

        if (TargetRobot == null)
        {
            SetPlayerCamera();
            return;
        }

        // Orbit controls in 3P Follow mode when cursor is locked (mouse look or Q/E + scroll zoom)
        if (CurrentMode == ViewMode.RobotFollow && !GameState.IsAnyUIOpen)
        {
            if (Cursor.lockState == CursorLockMode.Locked)
            {
                _orbitYawOffset += Input.GetAxis("Mouse X") * 2.5f;
                _orbitPitch = Mathf.Clamp(_orbitPitch - Input.GetAxis("Mouse Y") * 2.0f, 5f, 75f);
            }
            if (Input.GetKey(KeyCode.Q)) _orbitYawOffset -= 90f * Time.deltaTime;
            if (Input.GetKey(KeyCode.E)) _orbitYawOffset += 90f * Time.deltaTime;
            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.001f)
                _followDistance = Mathf.Clamp(_followDistance - scroll * 3.0f, 1.5f, 8.0f);
        }
    }

    private void LateUpdate()
    {
        if (CurrentMode == ViewMode.Player || TargetRobot == null || _debugCam == null) return;

        // Keep fog background color synced with active dimension
        if (RenderSettings.skybox == null && _debugCam.clearFlags == CameraClearFlags.SolidColor)
            _debugCam.backgroundColor = RenderSettings.fogColor;

        ComputeDesiredPose(out Vector3 desiredPos, out Quaternion desiredRot);

        if (CurrentMode == ViewMode.RobotPOV)
        {
            transform.SetPositionAndRotation(desiredPos, desiredRot);
        }
        else
        {
            float t = 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime);
            transform.position = Vector3.Lerp(transform.position, desiredPos, t);
            transform.rotation = Quaternion.Slerp(transform.rotation, desiredRot, t);
        }
    }

    private void SnapCameraImmediate()
    {
        if (TargetRobot == null) return;
        ComputeDesiredPose(out Vector3 pos, out Quaternion rot);
        transform.SetPositionAndRotation(pos, rot);
    }

    private void ComputeDesiredPose(out Vector3 pos, out Quaternion rot)
    {
        Transform rt = TargetRobot.transform;
        Vector3 pivot = rt.position + new Vector3(0f, 0.72f, 0f);

        if (CurrentMode == ViewMode.RobotPOV)
        {
            pos = pivot + rt.forward * 0.28f;
            rot = Quaternion.LookRotation(rt.forward, Vector3.up);
            return;
        }

        float baseYaw = rt.eulerAngles.y + _orbitYawOffset;
        Quaternion orbitRot = Quaternion.Euler(_orbitPitch, baseYaw, 0f);
        Vector3 dirBack = orbitRot * Vector3.back;
        float dist = _followDistance;

        // Pull camera closer if a Backrooms wall or ceiling sits behind the robot
        if (Physics.SphereCast(pivot, 0.18f, dirBack, out RaycastHit hit, dist, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.transform != rt && !hit.transform.IsChildOf(rt))
                dist = Mathf.Max(0.85f, hit.distance - 0.15f);
        }

        pos = pivot + dirBack * dist;
        rot = Quaternion.LookRotation((pivot - pos).normalized, Vector3.up);
    }

    private void OnGUI()
    {
        if (!IsRobotCamActive) return;

        if (_bannerStyle == null)
        {
            _bannerStyle = new GUIStyle(GUI.skin.box)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            _bannerStyle.normal.textColor = new Color(0.85f, 0.98f, 1f, 1f);
        }

        string modeLabel = CurrentMode == ViewMode.RobotFollow ? "3P Follow" : "1P POV";
        string text = $"ROBOT CAM: {TargetRobot.DeviceName} [{modeLabel}]  ·  Cell {TargetRobot.CurrentGridCell}  ·  State {TargetRobot.Motor.State}  ·  F6 or DevMenu to switch";
        float w = Mathf.Min(Screen.width - 40f, 680f);
        Rect rect = new Rect((Screen.width - w) * 0.5f, 12f, w, 28f);
        GUI.Box(rect, text, _bannerStyle);
    }

    private static void CollectActiveRobots(List<RobotController> output)
    {
        output.Clear();
        var all = DeviceRegistry.GetAll();
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] is RobotController rc && rc != null)
                output.Add(rc);
        }
        output.Sort((a, b) => string.CompareOrdinal(a.DeviceName, b.DeviceName));
    }
}
