using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelModelerWindow — Blockbench-inspired in-editor Micro-Voxel Block
//  & Entity Modeler for GridBasedSandbox.
//  Open via: GridBasedSandbox > Micro-Voxel Block Modeler
//
//  Phase 1 + Phase 2 Features:
//    • 3D interactive PreviewRenderUtility viewport (orbit/pan/zoom/ortho/snaps)
//    • Pure-math 3D DDA micro-voxel raycasting + hover highlights
//    • Sculpting: Voxel Add/Carve (N×N×N), 2-Stage Box Drag & Extrude (Add/Carve)
//    • Painting: Single-Face / Whole-Voxel Paint Brush, Bucket Fill, Eyedropper
//    • Modifiers: X/Y/Z Mirror Symmetry, Nudge, Rotate 90°, Hollow, Fill, Presets
//    • Parts & Rigging: Hierarchical parent→child tree, Solo/Visibility, Reorder,
//      Assign Part Box tool, interactive 3D Pivot Axis Handles (X/Y/Z), and live
//      hierarchical Hinge Rotation Preview Sliders
//    • Export: Multi-Part Entity Prefab (SimpleObjectPlacer aligned + compound
//      BoxColliders + crisp point-filtered atlas + thumbnail Sprite + ItemData
//      + optional PyBridge MicroVoxelPartRig / IScriptableDevice + DevMenu entry)
// ─────────────────────────────────────────────────────────────────────────────

public class MicroVoxelModelerWindow : EditorWindow
{
    private const string DefaultModelFolder = "Assets/ScriptableObjects/Voxel World/MicroVoxels";

    private enum ModelerTool
    {
        VoxelAdd      = 0,
        VoxelCarve    = 1,
        BoxAdd        = 2,
        BoxCarve      = 3,
        PaintBrush    = 4,
        BucketFill    = 5,
        Eyedropper    = 6,
        PivotGizmo    = 7,
        AssignPartBox = 8
    }

    private enum BoxDragStage
    {
        None    = 0,
        Sweep2D = 1,
        Extrude = 2
    }

    private enum BoxOperationKind
    {
        Add        = 0,
        Carve      = 1,
        AssignPart = 2
    }

    // ── Active Model & Selection State ────────────────────────────────────────
    [SerializeField] private MicroVoxelModelAsset _model;
    [SerializeField] private int _activePartIndex = 0;

    private ModelerTool _activeTool          = ModelerTool.VoxelAdd;
    private int         _brushSize           = 1;
    private bool        _paintSingleFaceOnly = true;
    private byte        _activeColorIndex    = 1;
    private Color       _pickerColor         = new Color32(150, 154, 160, 255);

    private bool _mirrorX = false;
    private bool _mirrorY = false;
    private bool _mirrorZ = false;
    private bool _showPivots = true;
    private bool _registerInDevMenu = true;
    private bool _blockSupports4WayRotation = true;

    // ── Viewport & Compiled Preview Cache ─────────────────────────────────────
    private MicroVoxelViewportRenderer      _viewport;
    private readonly List<Mesh>             _previewMeshes     = new();
    private readonly List<int>              _previewPartIds    = new();
    private readonly List<Matrix4x4>        _previewMatrices   = new();
    private readonly List<List<Bounds>>     _partColliderBoxes = new();
    private readonly Dictionary<int, Matrix4x4> _worldMatrixByPartId = new();
    private Texture2D                       _previewAtlasTex;
    private MicroVoxelCompiledModel         _lastCompiled;
    private int                             _totalColliderBoxCount;
    private bool                            _meshDirty = true;

    // ── Rigging: Live Hinge Preview, Solo State & Interactive 3D Pivot Drag ──
    private readonly Dictionary<int, Vector3> _previewEulersByPartId = new();
    private int                               _soloPartId = -1;
    private readonly Dictionary<int, bool>    _preSoloVisibility = new();

    private int     _hoveredPivotAxis = -1; // -1 none, 0=X, 1=Y, 2=Z
    private int     _draggingPivotAxis = -1;
    private Vector3 _pivotDragStartValue;
    private Vector3 _pivotDragAxisWorldOrigin;
    private Vector3 _pivotDragAxisWorldDir;
    private float   _pivotDragStartParam;

    // ── Interactive Tool State ────────────────────────────────────────────────
    private MicroVoxelHit _hoverHit;
    private bool          _hasHoverInViewport;

    // Continuous brush drag tracking
    private bool       _isBrushStrokeActive;
    private Vector3    _strokePlanePoint;
    private Vector3    _strokePlaneNormal;
    private Vector3Int _lastStrokeCell = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
    private int        _lastStrokeFace = -1;

    // 2-Stage Box Drag / Extrude state
    private BoxDragStage     _boxStage = BoxDragStage.None;
    private BoxOperationKind _boxOpKind;
    private Vector3Int       _boxAnchorCell;
    private Vector3Int       _boxCorner2D;
    private Vector3Int       _boxNormal;
    private int              _boxExtrudeDepth = 1;
    private Vector3          _boxPlanePoint;
    private Vector3          _boxExtrudeAxisOrigin;
    private float            _boxExtrudeStartParam;

    // UI Scrolls, Buffers & Status
    private Vector2 _leftScroll;
    private Vector2 _rightScroll;
    private Vector2 _paletteScroll;
    private string  _newPartName = "lid";
    private string  _lastExportStatus;
    private MessageType _lastExportStatusType = MessageType.Info;

    private readonly List<(Vector3Int pos, bool fx, bool fy, bool fz)> _symScratch = new(8);

    // ── Window Entry Points ───────────────────────────────────────────────────

    [MenuItem("GridBasedSandbox/Micro-Voxel Block Modeler")]
    public static void OpenWindow()
    {
        var window = GetWindow<MicroVoxelModelerWindow>("Micro-Voxel Modeler");
        window.minSize = new Vector2(1060f, 640f);
        window.Show();
    }

    public static void OpenModel(MicroVoxelModelAsset asset)
    {
        var window = GetWindow<MicroVoxelModelerWindow>("Micro-Voxel Modeler");
        window.minSize = new Vector2(1060f, 640f);
        window.SetModel(asset);
        window.Show();
    }

    [OnOpenAsset(1)]
    private static bool OnOpenMicroVoxelAsset(EntityId entityId, int line)
    {
        var obj = EditorUtility.EntityIdToObject(entityId) as MicroVoxelModelAsset;
        if (obj == null) return false;
        OpenModel(obj);
        return true;
    }

    private void OnEnable()
    {
        wantsMouseMove = true;
        _viewport = new MicroVoxelViewportRenderer();
        Undo.undoRedoPerformed += OnUndoRedoPerformed;

        if (_model == null)
            TryLoadExistingOrNull();

        SyncColorPickerFromActiveIndex();
        _meshDirty = true;
    }

    private void OnDisable()
    {
        Undo.undoRedoPerformed -= OnUndoRedoPerformed;
        ClearPreviewMeshes();
        _viewport?.Dispose();
        _viewport = null;
    }

    private void OnUndoRedoPerformed()
    {
        if (_model != null)
        {
            _model.EnsureValid();
            _model.InvalidateAllFaceCaches();
            _activePartIndex = Mathf.Clamp(_activePartIndex, 0, _model.parts.Count - 1);
            SyncColorPickerFromActiveIndex();
        }
        CancelBoxDrag();
        _draggingPivotAxis = -1;
        _meshDirty = true;
        Repaint();
    }

    private void SetModel(MicroVoxelModelAsset asset)
    {
        _model = asset;
        CancelBoxDrag();
        _draggingPivotAxis = -1;
        _previewEulersByPartId.Clear();
        _soloPartId = -1;
        _preSoloVisibility.Clear();
        _lastExportStatus = null;

        if (_model != null)
        {
            _model.EnsureValid();
            _activePartIndex = 0;
            _activeColorIndex = (byte)Mathf.Clamp(_activeColorIndex, 1, Mathf.Max(1, _model.palette.Count - 1));
            if (_model.linkedBlockType != null)
                _blockSupports4WayRotation = _model.linkedBlockType.supports4WayRotation;
            SyncColorPickerFromActiveIndex();
        }
        _meshDirty = true;
        Repaint();
    }

    private void TryLoadExistingOrNull()
    {
        string[] guids = AssetDatabase.FindAssets("t:MicroVoxelModelAsset");
        if (guids != null && guids.Length > 0)
        {
            string path = AssetDatabase.GUIDToAssetPath(guids[0]);
            var existing = AssetDatabase.LoadAssetAtPath<MicroVoxelModelAsset>(path);
            if (existing != null)
                SetModel(existing);
        }
    }

    private MicroVoxelPart ActivePart
    {
        get
        {
            if (_model == null || _model.parts == null || _model.parts.Count == 0) return null;
            _activePartIndex = Mathf.Clamp(_activePartIndex, 0, _model.parts.Count - 1);
            return _model.parts[_activePartIndex];
        }
    }

    private bool HasAnyPreviewPoseActive()
    {
        foreach (var kvp in _previewEulersByPartId)
            if (kvp.Value.sqrMagnitude > 0.0001f) return true;
        return false;
    }

    // ── Main OnGUI Layout ─────────────────────────────────────────────────────

    private void OnGUI()
    {
        if (_viewport == null) _viewport = new MicroVoxelViewportRenderer();

        HandleGlobalHotkeys(Event.current);
        DrawTopToolbar();

        if (_model == null)
        {
            DrawEmptyState();
            return;
        }

        _model.EnsureValid();
        if (_meshDirty)
            RebuildPreviewMeshes();
        else
            RefreshPreviewMatrices();

        EditorGUILayout.BeginHorizontal();
        DrawLeftToolsPanel();
        DrawCenterViewport();
        DrawRightInspectorPanel();
        EditorGUILayout.EndHorizontal();
    }

    // ── Top Toolbar ───────────────────────────────────────────────────────────

    private void DrawTopToolbar()
    {
        EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

        EditorGUI.BeginChangeCheck();
        var nextModel = (MicroVoxelModelAsset)EditorGUILayout.ObjectField(
            _model, typeof(MicroVoxelModelAsset), allowSceneObjects: false, GUILayout.Width(180));
        if (EditorGUI.EndChangeCheck())
            SetModel(nextModel);

        if (GUILayout.Button("New", EditorStyles.toolbarButton, GUILayout.Width(38)))
            CreateNewModelAsset();

        GUI.enabled = _model != null;
        if (GUILayout.Button("Dup", EditorStyles.toolbarButton, GUILayout.Width(34)))
            DuplicateModelAsset();

        if (GUILayout.Button("Save", EditorStyles.toolbarButton, GUILayout.Width(38)))
        {
            EditorUtility.SetDirty(_model);
            AssetDatabase.SaveAssets();
        }
        GUI.enabled = true;

        if (_model != null)
        {
            GUILayout.Space(4);

            int resIdx = _model.resolution == 8 ? 0 : (_model.resolution == 16 ? 1 : 2);
            string[] resLabels = { "8³", "16³", "32³" };
            int newResIdx = EditorGUILayout.Popup(resIdx, resLabels, EditorStyles.toolbarPopup, GUILayout.Width(42));
            if (newResIdx != resIdx)
            {
                int targetRes = newResIdx == 0 ? 8 : (newResIdx == 1 ? 16 : 32);
                Undo.RecordObject(_model, $"Resize Micro-Voxel Model to {targetRes}³");
                _model.ResizeResolution(targetRes);
                MarkModelModified();
            }

            EditorGUI.BeginChangeCheck();
            var newOutput = (MicroVoxelOutputMode)EditorGUILayout.EnumPopup(_model.outputMode, EditorStyles.toolbarPopup, GUILayout.Width(112));
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_model, "Change Micro-Voxel Output Mode");
                _model.outputMode = newOutput;
                _model.textureMode = newOutput == MicroVoxelOutputMode.StaticVoxelBlock
                    ? MicroVoxelTextureMode.VertexColors
                    : MicroVoxelTextureMode.BakedPointTexture;
                MarkModelModified();
            }

            EditorGUI.BeginChangeCheck();
            var newTexMode = (MicroVoxelTextureMode)EditorGUILayout.EnumPopup(_model.textureMode, EditorStyles.toolbarPopup, GUILayout.Width(116));
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_model, "Change Micro-Voxel Texture Mode");
                _model.textureMode = newTexMode;
                MarkModelModified();
            }

            EditorGUI.BeginChangeCheck();
            bool ao = GUILayout.Toggle(_model.enableMicroAO, "AO", EditorStyles.toolbarButton, GUILayout.Width(28));
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_model, "Toggle Micro-AO");
                _model.enableMicroAO = ao;
                MarkModelModified();
            }
        }

        GUILayout.FlexibleSpace();

        _viewport.ShowFloorGrid     = GUILayout.Toggle(_viewport.ShowFloorGrid,     "Grid",      EditorStyles.toolbarButton, GUILayout.Width(36));
        _viewport.ShowBoundsBox     = GUILayout.Toggle(_viewport.ShowBoundsBox,     "Bounds",    EditorStyles.toolbarButton, GUILayout.Width(48));
        _viewport.ShowGhostNeighbor = GUILayout.Toggle(_viewport.ShowGhostNeighbor, "Ghost",     EditorStyles.toolbarButton, GUILayout.Width(42));
        _viewport.ShowColliders     = GUILayout.Toggle(_viewport.ShowColliders,     "Colliders", EditorStyles.toolbarButton, GUILayout.Width(58));
        _showPivots                 = GUILayout.Toggle(_showPivots,                 "Pivots",    EditorStyles.toolbarButton, GUILayout.Width(46));
        _viewport.IsOrthographic    = GUILayout.Toggle(_viewport.IsOrthographic,    "Ortho",     EditorStyles.toolbarButton, GUILayout.Width(42));

        GUILayout.Space(4);
        if (GUILayout.Button("Iso", EditorStyles.toolbarButton, GUILayout.Width(28))) _viewport.ResetView();
        if (GUILayout.Button("F",   EditorStyles.toolbarButton, GUILayout.Width(20))) _viewport.SnapView(new Vector2(0f, 180f));
        if (GUILayout.Button("B",   EditorStyles.toolbarButton, GUILayout.Width(20))) _viewport.SnapView(new Vector2(0f, 0f));
        if (GUILayout.Button("L",   EditorStyles.toolbarButton, GUILayout.Width(20))) _viewport.SnapView(new Vector2(0f, 90f));
        if (GUILayout.Button("R",   EditorStyles.toolbarButton, GUILayout.Width(20))) _viewport.SnapView(new Vector2(0f, -90f));
        if (GUILayout.Button("T",   EditorStyles.toolbarButton, GUILayout.Width(20))) _viewport.SnapView(new Vector2(89f, 0f));

        EditorGUILayout.EndHorizontal();
    }

    private void DrawEmptyState()
    {
        GUILayout.FlexibleSpace();
        EditorGUILayout.BeginHorizontal();
        GUILayout.FlexibleSpace();
        EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(420));
        EditorGUILayout.LabelField("Micro-Voxel Block & Entity Modeler", EditorStyles.boldLabel);
        EditorGUILayout.Space(4);
        EditorGUILayout.LabelField(
            "Create a new MicroVoxelModelAsset or assign an existing one in the toolbar to sculpt custom sub-voxel blocks and rigged multi-part entities.",
            EditorStyles.wordWrappedLabel);
        EditorGUILayout.Space(10);
        if (GUILayout.Button("Create New Micro-Voxel Model (16³)", GUILayout.Height(32)))
            CreateNewModelAsset();
        EditorGUILayout.EndVertical();
        GUILayout.FlexibleSpace();
        EditorGUILayout.EndHorizontal();
        GUILayout.FlexibleSpace();
    }

    // ── Left Sidebar: Tools, Symmetry, Transforms & Starter Shapes ────────────

    private void DrawLeftToolsPanel()
    {
        EditorGUILayout.BeginVertical(GUILayout.Width(220));
        _leftScroll = EditorGUILayout.BeginScrollView(_leftScroll);

        EditorGUILayout.LabelField("Sculpt, Paint & Rig Tools", EditorStyles.boldLabel);
        DrawToolButton(ModelerTool.VoxelAdd,      "[1] Voxel Add");
        DrawToolButton(ModelerTool.VoxelCarve,    "[2] Voxel Carve");
        DrawToolButton(ModelerTool.BoxAdd,        "[3] Box Drag / Extrude +");
        DrawToolButton(ModelerTool.BoxCarve,      "[4] Box Carve -");
        DrawToolButton(ModelerTool.PaintBrush,    "[5] Paint Brush");
        DrawToolButton(ModelerTool.BucketFill,    "[6] Bucket Fill");
        DrawToolButton(ModelerTool.Eyedropper,    "[7] Eyedropper (Alt+Click)");
        DrawToolButton(ModelerTool.PivotGizmo,    "[8] Pivot Gizmo (3D Handle)");
        DrawToolButton(ModelerTool.AssignPartBox, "[9] Assign Voxels to Part");

        EditorGUILayout.Space(6);

        if (_activeTool == ModelerTool.VoxelAdd || _activeTool == ModelerTool.VoxelCarve || _activeTool == ModelerTool.PaintBrush)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            _brushSize = EditorGUILayout.IntSlider("Brush Size", _brushSize, 1, 5);
            if (_activeTool == ModelerTool.PaintBrush)
                _paintSingleFaceOnly = EditorGUILayout.Toggle("Single Face Only", _paintSingleFaceOnly);
            EditorGUILayout.EndVertical();
        }
        else if (_activeTool == ModelerTool.BucketFill)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            _paintSingleFaceOnly = EditorGUILayout.Toggle("Single Face Only", _paintSingleFaceOnly);
            EditorGUILayout.EndVertical();
        }
        else if (_activeTool == ModelerTool.BoxAdd || _activeTool == ModelerTool.BoxCarve || _activeTool == ModelerTool.AssignPartBox)
        {
            string desc = _activeTool == ModelerTool.AssignPartBox
                ? "1. Drag LMB over voxels to sweep a 2D selection.\n2. Pull depth & click LMB to move all voxels inside into the Active Part."
                : "1. Drag LMB on face/floor for 2D footprint.\n2. Move mouse to extrude along normal, LMB to commit (Esc/RMB cancels).";
            EditorGUILayout.HelpBox(desc, MessageType.None);
        }
        else if (_activeTool == ModelerTool.PivotGizmo)
        {
            EditorGUILayout.HelpBox(
                "Drag the Red (X), Green (Y), or Blue (Z) pivot arrows in the viewport.\n• Default snap: 0.5 voxel\n• Hold Ctrl: 1.0 voxel snap\n• Hold Shift: free smooth move",
                MessageType.None);
        }

        // Mirror Symmetry
        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("Mirror Symmetry", EditorStyles.boldLabel);
        EditorGUILayout.BeginHorizontal();
        _mirrorX = DrawAccentToggle(_mirrorX, "Mirror X", new Color(0.95f, 0.45f, 0.45f));
        _mirrorY = DrawAccentToggle(_mirrorY, "Mirror Y", new Color(0.45f, 0.95f, 0.50f));
        _mirrorZ = DrawAccentToggle(_mirrorZ, "Mirror Z", new Color(0.45f, 0.68f, 1.00f));
        EditorGUILayout.EndHorizontal();

        // Transform Active Part
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("Transform Active Part", EditorStyles.boldLabel);
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("-X")) ApplyNudge(Vector3Int.left);
        if (GUILayout.Button("+X")) ApplyNudge(Vector3Int.right);
        if (GUILayout.Button("-Y")) ApplyNudge(Vector3Int.down);
        if (GUILayout.Button("+Y")) ApplyNudge(Vector3Int.up);
        if (GUILayout.Button("-Z")) ApplyNudge(new Vector3Int(0, 0, -1));
        if (GUILayout.Button("+Z")) ApplyNudge(Vector3Int.forward);
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Rot X 90°")) ApplyRotate(0, true);
        if (GUILayout.Button("Rot Y 90°")) ApplyRotate(1, true);
        if (GUILayout.Button("Rot Z 90°")) ApplyRotate(2, true);
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Hollow"))
        {
            var part = ActivePart;
            if (part != null)
            {
                Undo.RecordObject(_model, "Hollow Micro-Voxel Part");
                if (MicroVoxelOperations.HollowPart(part, _model.resolution))
                    MarkModelModified();
            }
        }
        if (GUILayout.Button("Fill Inside"))
        {
            var part = ActivePart;
            if (part != null)
            {
                Undo.RecordObject(_model, "Fill Interior Cavities");
                if (MicroVoxelOperations.FillInteriorCavities(part, _model.resolution, _activeColorIndex))
                    MarkModelModified();
            }
        }
        EditorGUILayout.EndHorizontal();

        if (GUILayout.Button("Clear Active Part"))
        {
            var part = ActivePart;
            if (part != null && part.CountSolidVoxels() > 0)
            {
                Undo.RecordObject(_model, "Clear Micro-Voxel Part");
                part.Clear(_model.resolution);
                MarkModelModified();
            }
        }

        // Quick Starter Presets
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("Starter Shape Presets", EditorStyles.boldLabel);
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Cube"))   ApplyPreset(MicroVoxelOperations.StarterPreset.FullCube);
        if (GUILayout.Button("Slab"))   ApplyPreset(MicroVoxelOperations.StarterPreset.BottomSlab);
        if (GUILayout.Button("Stairs")) ApplyPreset(MicroVoxelOperations.StarterPreset.Stairs);
        EditorGUILayout.EndHorizontal();
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Anvil"))  ApplyPreset(MicroVoxelOperations.StarterPreset.Anvil);
        if (GUILayout.Button("Pillar")) ApplyPreset(MicroVoxelOperations.StarterPreset.Pillar);
        EditorGUILayout.EndHorizontal();
        if (GUILayout.Button("Rigged Chest (2-Part Hinge)"))
        {
            Undo.RecordObject(_model, "Apply Rigged Chest Preset");
            MicroVoxelOperations.ApplyRiggedChestPreset(_model);
            _previewEulersByPartId.Clear();
            _soloPartId = -1;
            _activePartIndex = Mathf.Min(1, _model.parts.Count - 1); // select 'lid' immediately
            MarkModelModified();
        }

        EditorGUILayout.Space(8);
        EditorGUILayout.HelpBox(
            "Controls:\n• RMB Drag: Orbit\n• MMB / Alt+RMB: Pan\n• Scroll: Zoom\n• LMB: Active Tool\n• Shift+LMB (Add): Quick Carve\n• Alt+LMB: Eyedropper\n• Ctrl+Z / Y: Undo / Redo",
            MessageType.None);

        EditorGUILayout.EndScrollView();
        EditorGUILayout.EndVertical();
    }

    private void DrawToolButton(ModelerTool tool, string label)
    {
        bool selected = _activeTool == tool;
        Color prev = GUI.backgroundColor;
        if (selected) GUI.backgroundColor = new Color(0.35f, 0.72f, 1.0f);
        if (GUILayout.Button(label, GUILayout.Height(23)))
        {
            if (_activeTool != tool)
            {
                _activeTool = tool;
                CancelBoxDrag();
                _draggingPivotAxis = -1;
            }
        }
        GUI.backgroundColor = prev;
    }

    private static bool DrawAccentToggle(bool value, string label, Color accent)
    {
        Color prev = GUI.backgroundColor;
        if (value) GUI.backgroundColor = accent;
        bool next = GUILayout.Toggle(value, label, "Button", GUILayout.Height(22));
        GUI.backgroundColor = prev;
        return next;
    }

    // ── Center Pane: Interactive 3D Viewport, Pivot Handles & Stats Bar ───────

    private void DrawCenterViewport()
    {
        EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));

        Rect vpRect = GUILayoutUtility.GetRect(240f, 320f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));

        // Handle interactive 3D pivot handles BEFORE general voxel sculpting when active
        bool consumedByPivot = HandlePivotGizmoInput(vpRect);
        if (!consumedByPivot)
            HandleViewportInput(vpRect);

        if (Event.current.type == EventType.Repaint)
        {
            BuildViewportOverlays();
            Texture2D activeTex = _model.textureMode == MicroVoxelTextureMode.BakedPointTexture
                ? _previewAtlasTex
                : Texture2D.whiteTexture;

            _viewport.RenderViewport(
                vpRect,
                _model.resolution,
                _previewMeshes,
                _previewMatrices,
                activeTex,
                colliderBoxes: null); // transformed per-part colliders already queued in BuildViewportOverlays()

            DrawPivotGizmoOverlay(vpRect);
            DrawViewportHUD(vpRect);
        }

        // Clickable "Reset Pose" overlay button when preview rotation is active
        if (HasAnyPreviewPoseActive())
        {
            Rect resetBtn = new Rect(vpRect.xMax - 118f, vpRect.y + 8f, 110f, 22f);
            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(1f, 0.65f, 0.25f);
            if (GUI.Button(resetBtn, "Reset Pose", EditorStyles.miniButton))
            {
                _previewEulersByPartId.Clear();
                RefreshPreviewMatrices();
                Repaint();
            }
            GUI.backgroundColor = prevBg;
        }

        DrawBottomStatsBar();
        EditorGUILayout.EndVertical();
    }

    private void BuildViewportOverlays()
    {
        _viewport.BeginOverlays();
        _viewport.AddSymmetryPlanes(_mirrorX, _mirrorY, _mirrorZ);

        // Per-part transformed collider box wireframes (rotate accurately with live hinge preview!)
        if (_viewport.ShowColliders)
        {
            Color colColor = new Color(0.25f, 1.0f, 0.45f, 0.9f);
            for (int p = 0; p < _partColliderBoxes.Count && p < _previewMatrices.Count; p++)
            {
                var boxes = _partColliderBoxes[p];
                Matrix4x4 trs = _previewMatrices[p];
                for (int b = 0; b < boxes.Count; b++)
                    _viewport.AddWireBoxTransformed(boxes[b], trs, colColor);
            }
        }

        if (_activeTool == ModelerTool.PivotGizmo)
            return;

        int res = _model.resolution;

        // 1. Active 2-Stage Box Drag / Extrude volume preview
        if (_boxStage != BoxDragStage.None)
        {
            ComputeBoxDragBounds(out Vector3Int bMin, out Vector3Int bMax);
            Color fill, edge;
            if (_boxOpKind == BoxOperationKind.Carve)
            {
                fill = new Color(1f, 0.25f, 0.25f, 0.22f);
                edge = new Color(1f, 0.35f, 0.35f, 0.95f);
            }
            else if (_boxOpKind == BoxOperationKind.AssignPart)
            {
                fill = new Color(0.75f, 0.35f, 1f, 0.24f);
                edge = new Color(0.85f, 0.50f, 1f, 0.98f);
            }
            else
            {
                fill = new Color(0.25f, 0.95f, 0.45f, 0.22f);
                edge = new Color(0.35f, 1.0f, 0.55f, 0.95f);
            }

            bool applyMirror = _boxOpKind != BoxOperationKind.AssignPart;
            DrawMirroredBoxPreview(bMin, bMax, res, fill, edge, applyMirror);
            return;
        }

        // 2. Hover cursor preview (rest pose only)
        if (!_hasHoverInViewport || !_hoverHit.Hit || HasAnyPreviewPoseActive()) return;

        bool quickCarve = _activeTool == ModelerTool.VoxelAdd && Event.current != null && Event.current.shift;
        ModelerTool effective = quickCarve ? ModelerTool.VoxelCarve : _activeTool;

        if (effective == ModelerTool.VoxelAdd || effective == ModelerTool.BoxAdd)
        {
            Vector3Int target = _hoverHit.AdjacentPlacementCoord;
            if (IsInBounds(target, res))
            {
                int size = effective == ModelerTool.VoxelAdd ? _brushSize : 1;
                DrawBrushCursorPreview(target, size, res, new Color(0.30f, 1.0f, 0.48f, 0.95f));
            }
        }
        else if (!_hoverHit.HitFloorPlane)
        {
            Vector3Int target = _hoverHit.VoxelCoord;
            if (effective == ModelerTool.VoxelCarve || effective == ModelerTool.BoxCarve)
            {
                int size = effective == ModelerTool.VoxelCarve ? _brushSize : 1;
                DrawBrushCursorPreview(target, size, res, new Color(1.0f, 0.32f, 0.32f, 0.95f));
            }
            else if (effective == ModelerTool.AssignPartBox)
            {
                DrawBrushCursorPreview(target, 1, res, new Color(0.85f, 0.50f, 1.0f, 0.95f), applyMirror: false);
            }
            else if (effective == ModelerTool.PaintBrush || effective == ModelerTool.BucketFill || effective == ModelerTool.Eyedropper)
            {
                Color edge = effective == ModelerTool.Eyedropper
                    ? new Color(0.25f, 0.92f, 1.0f, 0.95f)
                    : new Color(1.0f, 0.88f, 0.25f, 0.95f);
                Color fill = new Color(edge.r, edge.g, edge.b, 0.26f);

                _viewport.AddVoxelFaceHighlight(target, _hoverHit.FaceDir, res, fill, edge);

                if ((effective == ModelerTool.PaintBrush || effective == ModelerTool.BucketFill) && (_mirrorX || _mirrorY || _mirrorZ))
                {
                    MicroVoxelOperations.CollectSymmetryCoords(target, res, _mirrorX, _mirrorY, _mirrorZ, _symScratch);
                    for (int i = 1; i < _symScratch.Count; i++)
                    {
                        var (p, fx, fy, fz) = _symScratch[i];
                        int mf = MicroVoxelOperations.MirrorFaceDir(_hoverHit.FaceDir, fx, fy, fz);
                        _viewport.AddVoxelFaceHighlight(p, mf, res, fill * 0.65f, edge * 0.7f);
                    }
                }
            }
        }
    }

    // ── Interactive 3D Pivot Axis Handles (2D Projected in Viewport OnGUI) ───

    private bool TryGetActivePartWorldPivot(out Vector3 worldPivot, out Quaternion parentWorldRot)
    {
        worldPivot     = Vector3.zero;
        parentWorldRot = Quaternion.identity;
        var part = ActivePart;
        if (part == null) return false;

        if (_worldMatrixByPartId.TryGetValue(part.partId, out Matrix4x4 partMat))
            worldPivot = partMat.MultiplyPoint3x4(Vector3.zero);
        else
            worldPivot = part.pivot / _model.resolution;

        if (part.parentPartId >= 0 && _worldMatrixByPartId.TryGetValue(part.parentPartId, out Matrix4x4 parentMat))
            parentWorldRot = parentMat.rotation;

        return true;
    }

    private bool HandlePivotGizmoInput(Rect vpRect)
    {
        if (_activeTool != ModelerTool.PivotGizmo) return false;
        var part = ActivePart;
        if (part == null) return false;

        Event e = Event.current;
        if (e == null) return false;

        // Allow camera navigation with RMB/MMB/Scroll even in Pivot tool
        if (_draggingPivotAxis < 0 && _viewport.HandleCameraNavigation(vpRect, e))
        {
            Repaint();
            return true;
        }

        if (!TryGetActivePartWorldPivot(out Vector3 pivotPos, out Quaternion parentRot))
            return false;

        float axisLen = Mathf.Clamp(_viewport.Distance * 0.16f, 0.18f, 0.45f);
        Vector3[] worldAxes =
        {
            parentRot * Vector3.right,
            parentRot * Vector3.up,
            parentRot * Vector3.forward
        };

        if (_draggingPivotAxis >= 0)
        {
            if (e.type == EventType.MouseDrag && e.button == 0)
            {
                Ray ray = _viewport.ScreenPointToModelRay(vpRect, e.mousePosition);
                float curParam = MicroVoxelRaycaster.ClosestParamOnAxis(ray, _pivotDragAxisWorldOrigin, _pivotDragAxisWorldDir);
                float deltaSubVoxels = (curParam - _pivotDragStartParam) * _model.resolution;

                float snap = e.shift ? 0f : (e.control ? 1f : 0.5f);
                Vector3 nextPivot = _pivotDragStartValue;
                float raw = nextPivot[_draggingPivotAxis] + deltaSubVoxels;
                if (snap > 0f) raw = Mathf.Round(raw / snap) * snap;
                nextPivot[_draggingPivotAxis] = Mathf.Clamp(raw, -_model.resolution * 0.5f, _model.resolution * 1.5f);

                if ((nextPivot - part.pivot).sqrMagnitude > 1e-6f)
                {
                    Undo.RecordObject(_model, "Move Micro-Voxel Part Pivot");
                    part.pivot = nextPivot;
                    MarkModelModified();
                }

                e.Use();
                Repaint();
                return true;
            }
            if (e.type == EventType.MouseUp && e.button == 0)
            {
                _draggingPivotAxis = -1;
                e.Use();
                Repaint();
                return true;
            }
            return true;
        }

        if (!vpRect.Contains(e.mousePosition))
        {
            if (_hoveredPivotAxis != -1) { _hoveredPivotAxis = -1; Repaint(); }
            return false;
        }

        // Hit-test 2D projected X/Y/Z axis segments
        Vector2 origin2D = _viewport.ModelPointToViewportGUI(vpRect, pivotPos, out bool originInFront);
        int bestAxis = -1;
        float bestDist = 14f;

        if (originInFront)
        {
            for (int a = 0; a < 3; a++)
            {
                Vector2 tip2D = _viewport.ModelPointToViewportGUI(vpRect, pivotPos + worldAxes[a] * axisLen, out bool tipInFront);
                if (!tipInFront) continue;
                float dist = DistancePointToSegment2D(e.mousePosition, origin2D, tip2D);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestAxis = a;
                }
            }
        }

        if (bestAxis != _hoveredPivotAxis)
        {
            _hoveredPivotAxis = bestAxis;
            Repaint();
        }

        if (e.type == EventType.MouseDown && e.button == 0 && bestAxis >= 0)
        {
            Ray ray = _viewport.ScreenPointToModelRay(vpRect, e.mousePosition);
            _draggingPivotAxis        = bestAxis;
            _pivotDragStartValue      = part.pivot;
            _pivotDragAxisWorldOrigin = pivotPos;
            _pivotDragAxisWorldDir    = worldAxes[bestAxis];
            _pivotDragStartParam      = MicroVoxelRaycaster.ClosestParamOnAxis(ray, _pivotDragAxisWorldOrigin, _pivotDragAxisWorldDir);
            e.Use();
            Repaint();
            return true;
        }

        return false;
    }

    private void DrawPivotGizmoOverlay(Rect vpRect)
    {
        if (!_showPivots && _activeTool != ModelerTool.PivotGizmo) return;

        GUI.BeginClip(vpRect);
        Rect localRect = new Rect(0f, 0f, vpRect.width, vpRect.height);

        var active = ActivePart;

        // 1. Draw parent→child bone connectors & passive pivot dots for all visible parts
        for (int i = 0; i < _model.parts.Count; i++)
        {
            var p = _model.parts[i];
            if (p == null || !p.visible) continue;
            if (!_worldMatrixByPartId.TryGetValue(p.partId, out Matrix4x4 mat)) continue;

            Vector3 pWorld = mat.MultiplyPoint3x4(Vector3.zero);
            Vector2 p2D = _viewport.ModelPointToViewportGUI(localRect, pWorld, out bool inFront);
            if (!inFront) continue;

            // Bone link to parent pivot
            if (p.parentPartId >= 0 && _worldMatrixByPartId.TryGetValue(p.parentPartId, out Matrix4x4 parentMat))
            {
                Vector2 parent2D = _viewport.ModelPointToViewportGUI(localRect, parentMat.MultiplyPoint3x4(Vector3.zero), out bool pFront);
                if (pFront)
                {
                    Handles.color = new Color(1f, 0.85f, 0.35f, 0.55f);
                    Handles.DrawAAPolyLine(2f, parent2D, p2D);
                }
            }

            if (p != active)
            {
                Handles.color = new Color(0.85f, 0.90f, 1f, 0.7f);
                Handles.DrawSolidDisc(p2D, Vector3.forward, 3.5f);
            }
        }

        // 2. Draw active part's pivot origin + interactive X/Y/Z axis arrows
        if (active != null && TryGetActivePartWorldPivot(out Vector3 pivotPos, out Quaternion parentRot))
        {
            Vector2 origin2D = _viewport.ModelPointToViewportGUI(localRect, pivotPos, out bool originFront);
            if (originFront)
            {
                float axisLen = Mathf.Clamp(_viewport.Distance * 0.16f, 0.18f, 0.45f);
                Vector3[] worldAxes =
                {
                    parentRot * Vector3.right,
                    parentRot * Vector3.up,
                    parentRot * Vector3.forward
                };
                Color[] baseColors =
                {
                    new Color(0.96f, 0.30f, 0.30f, 1f),
                    new Color(0.32f, 0.94f, 0.38f, 1f),
                    new Color(0.30f, 0.60f, 1.00f, 1f)
                };
                string[] axisLabels = { "X", "Y", "Z" };

                bool interactive = _activeTool == ModelerTool.PivotGizmo;
                float drawScale = interactive ? 1f : 0.62f;

                for (int a = 0; a < 3; a++)
                {
                    Vector2 tip2D = _viewport.ModelPointToViewportGUI(localRect, pivotPos + worldAxes[a] * (axisLen * drawScale), out bool tipFront);
                    if (!tipFront) continue;

                    bool highlighted = interactive && (_draggingPivotAxis == a || (_draggingPivotAxis < 0 && _hoveredPivotAxis == a));
                    Color col = highlighted ? new Color(1f, 0.94f, 0.25f, 1f) : (interactive ? baseColors[a] : baseColors[a] * 0.85f);

                    Handles.color = col;
                    Handles.DrawAAPolyLine(highlighted ? 4.5f : (interactive ? 3.2f : 2f), origin2D, tip2D);
                    Handles.DrawSolidDisc(tip2D, Vector3.forward, highlighted ? 5.5f : (interactive ? 4.2f : 2.5f));

                    if (interactive)
                    {
                        Vector2 dir2D = (tip2D - origin2D).normalized;
                        Vector2 lblPos = tip2D + dir2D * 10f - new Vector2(6f, 7f);
                        var lblStyle = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = col } };
                        GUI.Label(new Rect(lblPos.x, lblPos.y, 18f, 16f), axisLabels[a], lblStyle);
                    }
                }

                // Pivot center ring
                Handles.color = new Color(0.1f, 0.1f, 0.1f, 0.95f);
                Handles.DrawSolidDisc(origin2D, Vector3.forward, 6f);
                Handles.color = new Color(1f, 0.86f, 0.28f, 1f);
                Handles.DrawSolidDisc(origin2D, Vector3.forward, 4.2f);
            }
        }

        GUI.EndClip();
    }

    private static float DistancePointToSegment2D(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 1e-5f) return Vector2.Distance(p, a);
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
        return Vector2.Distance(p, a + ab * t);
    }

    private void DrawBrushCursorPreview(Vector3Int center, int brushSize, int res, Color edgeColor, bool applyMirror = true)
    {
        int halfMin = -(brushSize - 1) / 2;
        int halfMax = brushSize / 2;

        Vector3Int bMin = new Vector3Int(
            Mathf.Clamp(center.x + halfMin, 0, res - 1),
            Mathf.Clamp(center.y + halfMin, 0, res - 1),
            Mathf.Clamp(center.z + halfMin, 0, res - 1));
        Vector3Int bMax = new Vector3Int(
            Mathf.Clamp(center.x + halfMax, 0, res - 1),
            Mathf.Clamp(center.y + halfMax, 0, res - 1),
            Mathf.Clamp(center.z + halfMax, 0, res - 1));

        DrawMirroredBoxPreview(bMin, bMax, res, new Color(edgeColor.r, edgeColor.g, edgeColor.b, 0.14f), edgeColor, applyMirror);
    }

    private void DrawMirroredBoxPreview(Vector3Int bMin, Vector3Int bMax, int res, Color fill, Color edge, bool applyMirror)
    {
        float inv = 1f / res;
        int max = res - 1;

        int mxMax = applyMirror && _mirrorX ? 1 : 0;
        int myMax = applyMirror && _mirrorY ? 1 : 0;
        int mzMax = applyMirror && _mirrorZ ? 1 : 0;

        for (int mx = 0; mx <= mxMax; mx++)
        for (int my = 0; my <= myMax; my++)
        for (int mz = 0; mz <= mzMax; mz++)
        {
            int x0 = mx == 1 ? (max - bMax.x) : bMin.x;
            int x1 = mx == 1 ? (max - bMin.x) : bMax.x;
            int y0 = my == 1 ? (max - bMax.y) : bMin.y;
            int y1 = my == 1 ? (max - bMin.y) : bMax.y;
            int z0 = mz == 1 ? (max - bMax.z) : bMin.z;
            int z1 = mz == 1 ? (max - bMin.z) : bMax.z;

            bool isGhost = (mx | my | mz) != 0;
            Color f = isGhost ? new Color(fill.r, fill.g, fill.b, fill.a * 0.55f) : fill;
            Color e = isGhost ? new Color(edge.r, edge.g, edge.b, edge.a * 0.65f) : edge;

            Vector3 wMin = new Vector3(x0 * inv, y0 * inv, z0 * inv);
            Vector3 wMax = new Vector3((x1 + 1) * inv, (y1 + 1) * inv, (z1 + 1) * inv);
            _viewport.AddTranslucentBox(wMin, wMax, f, e);
        }
    }

    private void DrawViewportHUD(Rect vpRect)
    {
        string partLabel = ActivePart != null ? ActivePart.partName : "-";
        string hudText;

        if (_activeTool == ModelerTool.PivotGizmo && ActivePart != null)
        {
            Vector3 pv = ActivePart.pivot;
            hudText = $"Pivot Gizmo | Part: {partLabel} | Pivot: ({pv.x:F1}, {pv.y:F1}, {pv.z:F1}) / {_model.resolution} | Drag X/Y/Z arrows";
        }
        else if (HasAnyPreviewPoseActive())
        {
            hudText = $"Pose Preview Active | Part: {partLabel} | Test hinge sliders or adjust Pivot Gizmo [8] (Reset Pose to sculpt)";
        }
        else if (_boxStage != BoxDragStage.None)
        {
            ComputeBoxDragBounds(out Vector3Int bMin, out Vector3Int bMax);
            Vector3Int dims = bMax - bMin + Vector3Int.one;
            int vol = dims.x * dims.y * dims.z;
            string verb = _boxOpKind == BoxOperationKind.Carve ? "Box Carve"
                        : _boxOpKind == BoxOperationKind.AssignPart ? $"Assign to '{partLabel}'"
                        : "Box Add";
            string hint = _boxStage == BoxDragStage.Sweep2D
                ? "Release LMB to extrude along normal (Esc/RMB cancels)"
                : "Move mouse to extrude depth • LMB/Enter to commit • Esc/RMB cancels";
            hudText = $"{verb}: {dims.x}×{dims.y}×{dims.z} ({vol} voxels) | {hint}";
        }
        else if (_hasHoverInViewport && _hoverHit.Hit)
        {
            string faceLabel = FaceName(_hoverHit.FaceDir);
            Vector3Int displayCoord = _hoverHit.HitFloorPlane ? _hoverHit.AdjacentPlacementCoord : _hoverHit.VoxelCoord;
            hudText = $"Part: {partLabel}  |  Tool: {_activeTool}  |  Cell: ({displayCoord.x}, {displayCoord.y}, {displayCoord.z})  Face: {faceLabel}";
        }
        else
        {
            hudText = $"Part: {partLabel}  |  Tool: {_activeTool}  |  Hover model or floor grid to sculpt";
        }

        float maxW = HasAnyPreviewPoseActive() ? (vpRect.width - 134f) : (vpRect.width - 16f);
        Rect pill = new Rect(vpRect.x + 8f, vpRect.y + 8f, Mathf.Min(Mathf.Max(120f, maxW), 660f), 22f);
        Color bg = HasAnyPreviewPoseActive() ? new Color(0.42f, 0.22f, 0.04f, 0.80f) : new Color(0f, 0f, 0f, 0.58f);
        EditorGUI.DrawRect(pill, bg);
        var style = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.95f, 0.97f, 1f) } };
        GUI.Label(new Rect(pill.x + 6f, pill.y + 3f, pill.width - 12f, 18f), hudText, style);
    }

    private void DrawBottomStatsBar()
    {
        EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

        int voxels   = _lastCompiled != null ? _lastCompiled.TotalSolidVoxels : 0;
        int quads    = _lastCompiled != null ? _lastCompiled.TotalQuads       : 0;
        int tris     = _lastCompiled != null ? _lastCompiled.TotalTriangles   : 0;
        byte occMask = _lastCompiled != null ? _lastCompiled.CombinedFaceOcclusionMask : (byte)0;

        GUILayout.Label(
            $"Parts: {_model.parts.Count}  |  Voxels: {voxels}  |  Quads: {quads}  |  Tris: {tris}  |  Colliders: {_totalColliderBoxCount}  |  Full Faces: {FormatOcclusionMask(occMask)}",
            EditorStyles.miniLabel);

        GUILayout.FlexibleSpace();
        if (_model.textureMode == MicroVoxelTextureMode.BakedPointTexture && _lastCompiled != null)
            GUILayout.Label($"Atlas: {_lastCompiled.BakedAtlasSize}×{_lastCompiled.BakedAtlasSize} (Point)", EditorStyles.miniLabel);
        else
            GUILayout.Label("Vertex Colors (BRG Shared)", EditorStyles.miniLabel);

        EditorGUILayout.EndHorizontal();
    }

    // ── Viewport Sculpt / Paint Input Handling ────────────────────────────────

    private void HandleViewportInput(Rect vpRect)
    {
        Event e = Event.current;
        if (e == null) return;

        bool inside = vpRect.Contains(e.mousePosition);

        if (_boxStage != BoxDragStage.None &&
            ((e.type == EventType.MouseDown && e.button == 1) ||
             (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)))
        {
            CancelBoxDrag();
            e.Use();
            Repaint();
            return;
        }

        if (_boxStage == BoxDragStage.Extrude && e.type == EventType.KeyDown &&
            (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
        {
            CommitBoxDrag();
            e.Use();
            Repaint();
            return;
        }

        if (_viewport.HandleCameraNavigation(vpRect, e))
        {
            Repaint();
            return;
        }

        if (!inside)
        {
            if (_hasHoverInViewport)
            {
                _hasHoverInViewport = false;
                Repaint();
            }
            if (e.type == EventType.MouseUp && e.button == 0 && _isBrushStrokeActive)
                _isBrushStrokeActive = false;
            return;
        }

        // Prevent off-axis sculpt edits while a hinge pose preview is active
        if (HasAnyPreviewPoseActive())
            return;

        Ray modelRay = _viewport.ScreenPointToModelRay(vpRect, e.mousePosition);

        if (_boxStage != BoxDragStage.None)
        {
            HandleActiveBoxDragInput(e, modelRay);
            return;
        }

        if (e.type == EventType.MouseMove || e.type == EventType.MouseDown || e.type == EventType.MouseDrag)
        {
            _hoverHit = MicroVoxelRaycaster.Raycast(_model, modelRay, restrictToPartIndex: -1, includeFloorFallback: true);
            _hasHoverInViewport = true;
            if (e.type == EventType.MouseMove)
                Repaint();
        }

        if (e.type == EventType.MouseDown && e.button == 0)
        {
            GUIUtility.hotControl = 0;
            HandlePrimaryClickDown(e, modelRay);
            e.Use();
            Repaint();
        }
        else if (e.type == EventType.MouseDrag && e.button == 0 && _isBrushStrokeActive)
        {
            HandleBrushStrokeDrag(e, modelRay);
            e.Use();
            Repaint();
        }
        else if (e.type == EventType.MouseUp && e.button == 0)
        {
            _isBrushStrokeActive = false;
            _lastStrokeCell = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
            _lastStrokeFace = -1;
        }
    }

    private void HandlePrimaryClickDown(Event e, Ray modelRay)
    {
        var part = ActivePart;
        if (part == null || !_hoverHit.Hit) return;

        int res = _model.resolution;

        if (e.alt || _activeTool == ModelerTool.Eyedropper)
        {
            if (!_hoverHit.HitFloorPlane && _hoverHit.PartIndex >= 0 && _hoverHit.PartIndex < _model.parts.Count)
            {
                var hitPart = _model.parts[_hoverHit.PartIndex];
                byte picked = hitPart.GetFaceColor(_hoverHit.VoxelCoord.x, _hoverHit.VoxelCoord.y, _hoverHit.VoxelCoord.z, _hoverHit.FaceDir, res);
                if (picked != 0)
                {
                    _activeColorIndex = picked;
                    SyncColorPickerFromActiveIndex();
                }
            }
            return;
        }

        ModelerTool tool = (_activeTool == ModelerTool.VoxelAdd && e.shift) ? ModelerTool.VoxelCarve : _activeTool;

        switch (tool)
        {
            case ModelerTool.VoxelAdd:
            {
                Vector3Int target = _hoverHit.AdjacentPlacementCoord;
                if (!IsInBounds(target, res)) return;

                Undo.RecordObject(_model, "Micro-Voxel Add");
                if (MicroVoxelOperations.ApplyVoxelBrush(part, res, target, _brushSize, _activeColorIndex, _mirrorX, _mirrorY, _mirrorZ))
                    MarkModelModified();

                float inv = 1f / res;
                _isBrushStrokeActive = true;
                _strokePlaneNormal   = (Vector3)_hoverHit.HitNormal;
                _strokePlanePoint    = ((Vector3)target + Vector3.one * 0.5f) * inv;
                _lastStrokeCell      = target;
                break;
            }

            case ModelerTool.VoxelCarve:
            {
                if (_hoverHit.HitFloorPlane) return;
                Vector3Int target = _hoverHit.VoxelCoord;
                Undo.RecordObject(_model, "Micro-Voxel Carve");
                if (MicroVoxelOperations.ApplyVoxelBrush(part, res, target, _brushSize, 0, _mirrorX, _mirrorY, _mirrorZ))
                    MarkModelModified();

                _isBrushStrokeActive = true;
                _lastStrokeCell      = target;
                break;
            }

            case ModelerTool.BoxAdd:
            {
                Vector3Int anchor = _hoverHit.AdjacentPlacementCoord;
                if (!IsInBounds(anchor, res)) return;
                BeginBoxDrag(anchor, _hoverHit.HitNormal, BoxOperationKind.Add);
                break;
            }

            case ModelerTool.BoxCarve:
            {
                if (_hoverHit.HitFloorPlane) return;
                BeginBoxDrag(_hoverHit.VoxelCoord, -_hoverHit.HitNormal, BoxOperationKind.Carve);
                break;
            }

            case ModelerTool.AssignPartBox:
            {
                if (_hoverHit.HitFloorPlane) return;
                BeginBoxDrag(_hoverHit.VoxelCoord, -_hoverHit.HitNormal, BoxOperationKind.AssignPart);
                break;
            }

            case ModelerTool.PaintBrush:
            {
                if (_hoverHit.HitFloorPlane) return;
                Undo.RecordObject(_model, "Micro-Voxel Paint");
                if (MicroVoxelOperations.ApplyPaintBrush(
                    part, res, _hoverHit.VoxelCoord, _hoverHit.FaceDir, _brushSize,
                    _activeColorIndex, _paintSingleFaceOnly, _mirrorX, _mirrorY, _mirrorZ))
                {
                    MarkModelModified();
                }

                _isBrushStrokeActive = true;
                _lastStrokeCell      = _hoverHit.VoxelCoord;
                _lastStrokeFace      = _hoverHit.FaceDir;
                break;
            }

            case ModelerTool.BucketFill:
            {
                if (_hoverHit.HitFloorPlane) return;
                Undo.RecordObject(_model, "Micro-Voxel Bucket Fill");
                if (MicroVoxelOperations.BucketFillCoplanar(
                    part, res, _hoverHit.VoxelCoord, _hoverHit.FaceDir,
                    _activeColorIndex, _paintSingleFaceOnly, _mirrorX, _mirrorY, _mirrorZ))
                {
                    MarkModelModified();
                }
                break;
            }
        }
    }

    private void HandleBrushStrokeDrag(Event e, Ray modelRay)
    {
        var part = ActivePart;
        if (part == null) return;
        int res = _model.resolution;

        ModelerTool tool = (_activeTool == ModelerTool.VoxelAdd && e.shift) ? ModelerTool.VoxelCarve : _activeTool;

        if (tool == ModelerTool.VoxelAdd)
        {
            if (!MicroVoxelRaycaster.TryIntersectPlane(modelRay, _strokePlanePoint, _strokePlaneNormal, out Vector3 hitPt))
                return;

            var cell = new Vector3Int(
                Mathf.FloorToInt(hitPt.x * res),
                Mathf.FloorToInt(hitPt.y * res),
                Mathf.FloorToInt(hitPt.z * res));

            if (cell == _lastStrokeCell || !IsInBounds(cell, res)) return;
            _lastStrokeCell = cell;

            Undo.RecordObject(_model, "Micro-Voxel Add");
            if (MicroVoxelOperations.ApplyVoxelBrush(part, res, cell, _brushSize, _activeColorIndex, _mirrorX, _mirrorY, _mirrorZ))
                MarkModelModified();
        }
        else if (tool == ModelerTool.VoxelCarve)
        {
            var hit = MicroVoxelRaycaster.Raycast(_model, modelRay, _activePartIndex, includeFloorFallback: false);
            if (!hit.Hit || hit.VoxelCoord == _lastStrokeCell) return;
            _lastStrokeCell = hit.VoxelCoord;

            Undo.RecordObject(_model, "Micro-Voxel Carve");
            if (MicroVoxelOperations.ApplyVoxelBrush(part, res, hit.VoxelCoord, _brushSize, 0, _mirrorX, _mirrorY, _mirrorZ))
                MarkModelModified();
        }
        else if (tool == ModelerTool.PaintBrush)
        {
            var hit = MicroVoxelRaycaster.Raycast(_model, modelRay, _activePartIndex, includeFloorFallback: false);
            if (!hit.Hit) return;
            if (hit.VoxelCoord == _lastStrokeCell && hit.FaceDir == _lastStrokeFace) return;
            _lastStrokeCell = hit.VoxelCoord;
            _lastStrokeFace = hit.FaceDir;

            Undo.RecordObject(_model, "Micro-Voxel Paint");
            if (MicroVoxelOperations.ApplyPaintBrush(
                part, res, hit.VoxelCoord, hit.FaceDir, _brushSize,
                _activeColorIndex, _paintSingleFaceOnly, _mirrorX, _mirrorY, _mirrorZ))
            {
                MarkModelModified();
            }
        }
    }

    // ── 2-Stage Box Drag / Extrude Logic ──────────────────────────────────────

    private void BeginBoxDrag(Vector3Int anchorCell, Vector3Int extrudeNormal, BoxOperationKind kind)
    {
        float inv = 1f / _model.resolution;
        _boxStage        = BoxDragStage.Sweep2D;
        _boxOpKind       = kind;
        _boxAnchorCell   = anchorCell;
        _boxCorner2D     = anchorCell;
        _boxNormal       = extrudeNormal == Vector3Int.zero ? Vector3Int.up : extrudeNormal;
        _boxExtrudeDepth = 1;
        _boxPlanePoint   = ((Vector3)anchorCell + Vector3.one * 0.5f) * inv;
    }

    private void HandleActiveBoxDragInput(Event e, Ray modelRay)
    {
        int res = _model.resolution;
        float inv = 1f / res;

        if (_boxStage == BoxDragStage.Sweep2D)
        {
            if (e.type == EventType.MouseDrag || e.type == EventType.MouseMove)
            {
                if (MicroVoxelRaycaster.TryIntersectPlane(modelRay, _boxPlanePoint, (Vector3)_boxNormal, out Vector3 pt))
                {
                    int x = Mathf.Clamp(Mathf.FloorToInt(pt.x * res), 0, res - 1);
                    int y = Mathf.Clamp(Mathf.FloorToInt(pt.y * res), 0, res - 1);
                    int z = Mathf.Clamp(Mathf.FloorToInt(pt.z * res), 0, res - 1);

                    if (_boxNormal.x != 0) x = _boxAnchorCell.x;
                    if (_boxNormal.y != 0) y = _boxAnchorCell.y;
                    if (_boxNormal.z != 0) z = _boxAnchorCell.z;

                    _boxCorner2D = new Vector3Int(x, y, z);
                    Repaint();
                }
                if (e.type == EventType.MouseDrag) e.Use();
            }
            else if (e.type == EventType.MouseUp && e.button == 0)
            {
                _boxStage = BoxDragStage.Extrude;
                Vector3 center2D = ((Vector3)(_boxAnchorCell + _boxCorner2D) * 0.5f + Vector3.one * 0.5f) * inv;
                _boxExtrudeAxisOrigin = center2D;
                _boxExtrudeStartParam = MicroVoxelRaycaster.ClosestParamOnAxis(modelRay, _boxExtrudeAxisOrigin, (Vector3)_boxNormal);
                _boxExtrudeDepth = 1;
                e.Use();
                Repaint();
            }
        }
        else if (_boxStage == BoxDragStage.Extrude)
        {
            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag)
            {
                float curParam = MicroVoxelRaycaster.ClosestParamOnAxis(modelRay, _boxExtrudeAxisOrigin, (Vector3)_boxNormal);
                float deltaVoxels = (curParam - _boxExtrudeStartParam) * res;
                int steps = Mathf.RoundToInt(deltaVoxels);
                _boxExtrudeDepth = steps >= 0 ? (steps + 1) : (steps - 1);
                Repaint();
            }
            else if (e.type == EventType.ScrollWheel)
            {
                int dir = e.delta.y < 0f ? 1 : -1;
                _boxExtrudeDepth += dir;
                if (_boxExtrudeDepth == 0) _boxExtrudeDepth = dir;
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.MouseDown && e.button == 0)
            {
                CommitBoxDrag();
                e.Use();
                Repaint();
            }
        }
    }

    private void ComputeBoxDragBounds(out Vector3Int bMin, out Vector3Int bMax)
    {
        int res = _model.resolution;
        int offsetSteps = _boxExtrudeDepth > 0 ? (_boxExtrudeDepth - 1) : (_boxExtrudeDepth + 1);
        Vector3Int extrudedCorner = _boxCorner2D + _boxNormal * offsetSteps;

        bMin = new Vector3Int(
            Mathf.Clamp(Mathf.Min(_boxAnchorCell.x, extrudedCorner.x), 0, res - 1),
            Mathf.Clamp(Mathf.Min(_boxAnchorCell.y, extrudedCorner.y), 0, res - 1),
            Mathf.Clamp(Mathf.Min(_boxAnchorCell.z, extrudedCorner.z), 0, res - 1));
        bMax = new Vector3Int(
            Mathf.Clamp(Mathf.Max(_boxAnchorCell.x, extrudedCorner.x), 0, res - 1),
            Mathf.Clamp(Mathf.Max(_boxAnchorCell.y, extrudedCorner.y), 0, res - 1),
            Mathf.Clamp(Mathf.Max(_boxAnchorCell.z, extrudedCorner.z), 0, res - 1));
    }

    private void CommitBoxDrag()
    {
        var part = ActivePart;
        if (part != null && _boxStage != BoxDragStage.None)
        {
            ComputeBoxDragBounds(out Vector3Int bMin, out Vector3Int bMax);

            if (_boxOpKind == BoxOperationKind.AssignPart)
            {
                Undo.RecordObject(_model, $"Assign Voxels to Part '{part.partName}'");
                if (_model.ReassignBoxToPart(part, bMin, bMax, visibleSourcesOnly: true))
                    MarkModelModified();
            }
            else
            {
                bool isCarve = _boxOpKind == BoxOperationKind.Carve;
                byte col = isCarve ? (byte)0 : _activeColorIndex;
                Undo.RecordObject(_model, isCarve ? "Micro-Voxel Box Carve" : "Micro-Voxel Box Add");
                if (MicroVoxelOperations.FillBox(part, _model.resolution, bMin, bMax, col, _mirrorX, _mirrorY, _mirrorZ))
                    MarkModelModified();
            }
        }
        CancelBoxDrag();
    }

    private void CancelBoxDrag()
    {
        _boxStage = BoxDragStage.None;
        _isBrushStrokeActive = false;
    }

    // ── Right Sidebar: Palette, Rigged Parts Hierarchy, Preview & Export ──────

    private void DrawRightInspectorPanel()
    {
        EditorGUILayout.BeginVertical(GUILayout.Width(284));
        _rightScroll = EditorGUILayout.BeginScrollView(_rightScroll);

        DrawPaletteSection();
        EditorGUILayout.Space(8);
        DrawPartsAndRiggingSection();
        EditorGUILayout.Space(8);
        DrawExportSection();

        if (_model.textureMode == MicroVoxelTextureMode.BakedPointTexture && _previewAtlasTex != null)
        {
            EditorGUILayout.Space(8);
            DrawBakedAtlasPreview();
        }

        EditorGUILayout.EndScrollView();
        EditorGUILayout.EndVertical();
    }

    private void DrawPaletteSection()
    {
        EditorGUILayout.LabelField($"Color Palette ({Mathf.Max(0, _model.palette.Count - 1)}/255)", EditorStyles.boldLabel);
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);

        EditorGUI.BeginChangeCheck();
        _pickerColor = EditorGUILayout.ColorField(new GUIContent("Active Color"), _pickerColor, showEyedropper: true, showAlpha: false, hdr: false);
        if (EditorGUI.EndChangeCheck() && _activeColorIndex > 0 && _activeColorIndex < _model.palette.Count)
        {
            Undo.RecordObject(_model, "Edit Palette Color");
            Color32 c32 = _pickerColor;
            c32.a = 255;
            _model.palette[_activeColorIndex] = c32;
            MarkModelModified();
        }

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Add Swatch") && _model.palette.Count < 256)
        {
            Undo.RecordObject(_model, "Add Palette Swatch");
            Color32 c32 = _pickerColor;
            c32.a = 255;
            _model.palette.Add(c32);
            _activeColorIndex = (byte)(_model.palette.Count - 1);
            EditorUtility.SetDirty(_model);
        }

        if (GUILayout.Button("Replace Hovered"))
        {
            var part = ActivePart;
            if (part != null && _hoverHit.Hit && !_hoverHit.HitFloorPlane)
            {
                byte oldIdx = part.GetFaceColor(_hoverHit.VoxelCoord.x, _hoverHit.VoxelCoord.y, _hoverHit.VoxelCoord.z, _hoverHit.FaceDir, _model.resolution);
                if (oldIdx != 0 && oldIdx != _activeColorIndex)
                {
                    Undo.RecordObject(_model, "Replace Color in Part");
                    if (MicroVoxelOperations.ReplaceColor(part, _model.resolution, oldIdx, _activeColorIndex))
                        MarkModelModified();
                }
            }
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.Space(4);

        const int cols = 8;
        const float swatchSize = 25f;
        const float pad = 3f;
        int colorCount = _model.palette.Count - 1;
        int rows = Mathf.CeilToInt(colorCount / (float)cols);
        float gridHeight = Mathf.Min(150f, rows * (swatchSize + pad) + 6f);

        _paletteScroll = EditorGUILayout.BeginScrollView(_paletteScroll, GUILayout.Height(gridHeight));
        Rect gridRect = GUILayoutUtility.GetRect(cols * (swatchSize + pad), rows * (swatchSize + pad));

        for (int i = 1; i < _model.palette.Count; i++)
        {
            int idx = i - 1;
            int r = idx / cols;
            int c = idx % cols;
            Rect cell = new Rect(
                gridRect.x + c * (swatchSize + pad),
                gridRect.y + r * (swatchSize + pad),
                swatchSize,
                swatchSize);

            if (i == _activeColorIndex)
                EditorGUI.DrawRect(new Rect(cell.x - 2f, cell.y - 2f, cell.width + 4f, cell.height + 4f), Color.white);

            EditorGUI.DrawRect(cell, _model.palette[i]);

            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && cell.Contains(Event.current.mousePosition))
            {
                _activeColorIndex = (byte)i;
                SyncColorPickerFromActiveIndex();
                Event.current.Use();
                Repaint();
            }
        }

        EditorGUILayout.EndScrollView();
        EditorGUILayout.EndVertical();
    }

    private void DrawPartsAndRiggingSection()
    {
        EditorGUILayout.LabelField($"Parts & Rigging ({_model.parts.Count})", EditorStyles.boldLabel);
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);

        // 1. Hierarchical tree list
        var visited = new HashSet<int>();
        bool modifiedList = false;

        void DrawPartNode(int partIdx, int depth)
        {
            if (modifiedList || partIdx < 0 || partIdx >= _model.parts.Count) return;
            var part = _model.parts[partIdx];
            if (part == null || !visited.Add(part.partId)) return;

            bool selected = partIdx == _activePartIndex;
            bool isSoloed = _soloPartId == part.partId;

            EditorGUILayout.BeginHorizontal();
            if (depth > 0) GUILayout.Space(depth * 12f);

            // Visibility eye toggle
            EditorGUI.BeginChangeCheck();
            bool vis = GUILayout.Toggle(part.visible, part.visible ? "●" : "○", EditorStyles.miniButton, GUILayout.Width(20));
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_model, "Toggle Part Visibility");
                part.visible = vis;
                _soloPartId = -1;
                MarkModelModified();
            }

            // Solo toggle
            Color prevBg = GUI.backgroundColor;
            if (isSoloed) GUI.backgroundColor = new Color(1f, 0.78f, 0.25f);
            if (GUILayout.Button("S", EditorStyles.miniButton, GUILayout.Width(19)))
                ToggleSoloPart(part.partId);
            GUI.backgroundColor = prevBg;

            // Select part button
            if (selected) GUI.backgroundColor = new Color(0.35f, 0.72f, 1.0f);
            string prefix = depth > 0 ? "└ " : "";
            if (GUILayout.Button($"{prefix}{part.partName} ({part.CountSolidVoxels()})", EditorStyles.miniButton))
            {
                _activePartIndex = partIdx;
                CancelBoxDrag();
            }
            GUI.backgroundColor = prevBg;

            // Reorder up / down
            GUI.enabled = partIdx > 0;
            if (GUILayout.Button("▲", EditorStyles.miniButton, GUILayout.Width(18)))
            {
                Undo.RecordObject(_model, "Reorder Part Up");
                if (_model.MovePartOrder(partIdx, -1))
                {
                    if (_activePartIndex == partIdx) _activePartIndex--;
                    else if (_activePartIndex == partIdx - 1) _activePartIndex++;
                    MarkModelModified();
                    modifiedList = true;
                }
            }
            GUI.enabled = partIdx < _model.parts.Count - 1;
            if (GUILayout.Button("▼", EditorStyles.miniButton, GUILayout.Width(18)))
            {
                Undo.RecordObject(_model, "Reorder Part Down");
                if (_model.MovePartOrder(partIdx, +1))
                {
                    if (_activePartIndex == partIdx) _activePartIndex++;
                    else if (_activePartIndex == partIdx + 1) _activePartIndex--;
                    MarkModelModified();
                    modifiedList = true;
                }
            }
            GUI.enabled = true;

            // Delete part
            GUI.enabled = _model.parts.Count > 1;
            if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(18)))
            {
                Undo.RecordObject(_model, "Delete Micro-Voxel Part");
                if (_model.RemovePart(part.partId))
                {
                    _previewEulersByPartId.Remove(part.partId);
                    if (_soloPartId == part.partId) _soloPartId = -1;
                    _activePartIndex = Mathf.Clamp(_activePartIndex, 0, _model.parts.Count - 1);
                    MarkModelModified();
                    modifiedList = true;
                }
            }
            GUI.enabled = true;
            EditorGUILayout.EndHorizontal();

            if (modifiedList) return;

            // Recurse children
            for (int c = 0; c < _model.parts.Count; c++)
            {
                if (_model.parts[c] != null && _model.parts[c].parentPartId == part.partId)
                    DrawPartNode(c, depth + 1);
            }
        }

        // Draw roots first
        for (int i = 0; i < _model.parts.Count && !modifiedList; i++)
        {
            var p = _model.parts[i];
            if (p != null && (p.parentPartId < 0 || _model.FindPartById(p.parentPartId) == null))
                DrawPartNode(i, 0);
        }
        // Fallback for any orphaned node
        for (int i = 0; i < _model.parts.Count && !modifiedList; i++)
            DrawPartNode(i, 0);

        // Add Root / Child / Duplicate Part
        EditorGUILayout.Space(4);
        EditorGUILayout.BeginHorizontal();
        _newPartName = EditorGUILayout.TextField(_newPartName);
        if (GUILayout.Button("+ Root", EditorStyles.miniButton, GUILayout.Width(48)))
        {
            Undo.RecordObject(_model, "Add Root Micro-Voxel Part");
            _model.AddPart(_newPartName, -1);
            _activePartIndex = _model.parts.Count - 1;
            _newPartName = $"part_{_model.nextPartId}";
            MarkModelModified();
        }
        if (GUILayout.Button("+ Child", EditorStyles.miniButton, GUILayout.Width(52)))
        {
            var parent = ActivePart;
            Undo.RecordObject(_model, "Add Child Micro-Voxel Part");
            var child = _model.AddPart(_newPartName, parent != null ? parent.partId : -1);
            if (parent != null) child.pivot = parent.pivot;
            _activePartIndex = _model.parts.Count - 1;
            _newPartName = $"part_{_model.nextPartId}";
            MarkModelModified();
        }
        EditorGUILayout.EndHorizontal();

        // 2. Active Part Properties: Name, Parent, Pivot & Live Hinge Preview
        var active = ActivePart;
        if (active != null)
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField($"Active Part: {active.partName}", EditorStyles.miniBoldLabel);

            // Rename
            EditorGUI.BeginChangeCheck();
            string renamed = EditorGUILayout.DelayedTextField("Name", active.partName);
            if (EditorGUI.EndChangeCheck() && !string.IsNullOrWhiteSpace(renamed))
            {
                Undo.RecordObject(_model, "Rename Micro-Voxel Part");
                active.partName = renamed.Trim();
                EditorUtility.SetDirty(_model);
            }

            // Parent Part dropdown (cycle-safe)
            var parentIds    = new List<int> { -1 };
            var parentLabels = new List<string> { "(Root)" };
            int currentParentChoice = 0;
            for (int i = 0; i < _model.parts.Count; i++)
            {
                var cand = _model.parts[i];
                if (cand == null || !_model.CanSetParent(active.partId, cand.partId)) continue;
                parentIds.Add(cand.partId);
                parentLabels.Add(cand.partName);
                if (cand.partId == active.parentPartId)
                    currentParentChoice = parentIds.Count - 1;
            }

            int nextParentChoice = EditorGUILayout.Popup("Parent", currentParentChoice, parentLabels.ToArray());
            if (nextParentChoice != currentParentChoice)
            {
                Undo.RecordObject(_model, "Reparent Micro-Voxel Part");
                _model.SetPartParent(active.partId, parentIds[nextParentChoice]);
                MarkModelModified();
            }

            // Pivot coordinates (in 0..resolution sub-voxel space)
            EditorGUILayout.Space(3);
            EditorGUI.BeginChangeCheck();
            Vector3 nextPivot = EditorGUILayout.Vector3Field($"Pivot (0..{_model.resolution})", active.pivot);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_model, "Edit Micro-Voxel Part Pivot");
                active.pivot = nextPivot;
                MarkModelModified();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Center", EditorStyles.miniButton))
                SnapPivotToBounds(active, 0.5f, 0.5f, 0.5f);
            if (GUILayout.Button("Bottom", EditorStyles.miniButton))
                SnapPivotToBounds(active, 0.5f, 0.0f, 0.5f);
            if (GUILayout.Button("Back Hinge", EditorStyles.miniButton))
                SnapPivotToBounds(active, 0.5f, 0.0f, 0.0f);
            if (GUILayout.Button("3D Gizmo", EditorStyles.miniButton))
            {
                _activeTool = ModelerTool.PivotGizmo;
                CancelBoxDrag();
            }
            EditorGUILayout.EndHorizontal();

            // Live Hinge / Animation Rotation Preview Sliders
            EditorGUILayout.Space(5);
            EditorGUILayout.LabelField("Live Hinge Preview (Test Only)", EditorStyles.miniBoldLabel);
            _previewEulersByPartId.TryGetValue(active.partId, out Vector3 euler);

            EditorGUI.BeginChangeCheck();
            euler.x = EditorGUILayout.Slider("Rot X", euler.x, -180f, 180f);
            euler.y = EditorGUILayout.Slider("Rot Y", euler.y, -180f, 180f);
            euler.z = EditorGUILayout.Slider("Rot Z", euler.z, -180f, 180f);
            if (EditorGUI.EndChangeCheck())
            {
                _previewEulersByPartId[active.partId] = euler;
                RefreshPreviewMatrices();
                Repaint();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset Part Pose", EditorStyles.miniButton))
            {
                _previewEulersByPartId.Remove(active.partId);
                RefreshPreviewMatrices();
                Repaint();
            }
            if (GUILayout.Button("Reset All Poses", EditorStyles.miniButton))
            {
                _previewEulersByPartId.Clear();
                RefreshPreviewMatrices();
                Repaint();
            }
            EditorGUILayout.EndHorizontal();
        }

        EditorGUILayout.EndVertical();
    }

    private void DrawExportSection()
    {
        EditorGUILayout.LabelField("Export Pipeline", EditorStyles.boldLabel);
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);

        if (_model.outputMode == MicroVoxelOutputMode.MultiPartEntity)
        {
            // PyBridge IScriptableDevice rig toggle
            EditorGUI.BeginChangeCheck();
            bool attachRig = EditorGUILayout.Toggle("Attach PyBridge Rig", _model.attachScriptableRig);
            string devType = _model.scriptableDeviceType;
            string varName = _model.scriptableVariableName;
            if (attachRig)
            {
                EditorGUI.indentLevel++;
                devType = EditorGUILayout.TextField("Device Type", devType);
                varName = EditorGUILayout.TextField("Python Var", varName);
                EditorGUI.indentLevel--;
            }
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_model, "Edit Micro-Voxel Rig Export Settings");
                _model.attachScriptableRig    = attachRig;
                _model.scriptableDeviceType   = devType;
                _model.scriptableVariableName = varName;
                EditorUtility.SetDirty(_model);
            }

            _registerInDevMenu = EditorGUILayout.Toggle("Register in Dev Menu", _registerInDevMenu);

            if (attachRig && ActivePart != null)
            {
                string v = string.IsNullOrWhiteSpace(_model.scriptableVariableName) ? "device" : _model.scriptableVariableName;
                EditorGUILayout.HelpBox($"Python API:\n{v}.rotate_part(\"{ActivePart.partName}\", -70, 0, 0, 0.5)", MessageType.None);
            }

            EditorGUILayout.Space(4);
            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.32f, 0.80f, 0.45f);
            string btnLabel = _model.linkedPrefab != null
                ? "Re-Export / Update Entity Prefab"
                : "Export Multi-Part Entity Prefab";
            if (GUILayout.Button(btnLabel, GUILayout.Height(28)))
            {
                RunEntityExport();
            }
            GUI.backgroundColor = prevBg;

            // Linked asset references
            if (_model.linkedPrefab != null || _model.linkedItemData != null)
            {
                EditorGUILayout.Space(4);
                GUI.enabled = false;
                if (_model.linkedPrefab != null)
                    EditorGUILayout.ObjectField("Prefab", _model.linkedPrefab, typeof(GameObject), false);
                if (_model.linkedItemData != null)
                    EditorGUILayout.ObjectField("ItemData", _model.linkedItemData, typeof(ItemData), false);
                GUI.enabled = true;
            }
        }
        else
        {
            // Static Custom Voxel Block Export (BRG + 4-Way Rotation + 6-Face Occlusion)
            byte occMask = _lastCompiled != null ? _lastCompiled.CombinedFaceOcclusionMask : (byte)0;
            string occInfo = occMask == 0x3F
                ? "All 6 outer faces are 100% solid (culls all 6 adjacent terrain faces)."
                : occMask == 0
                    ? "Non-full block (0 full outer faces — preserves all adjacent terrain faces, zero X-ray holes)."
                    : $"Partial occlusion: full faces [{FormatOcclusionMask(occMask)}] cull neighbors; open faces preserve adjacent terrain.";
            EditorGUILayout.HelpBox(occInfo, MessageType.None);

            _blockSupports4WayRotation = EditorGUILayout.Toggle("4-Way Cardinal Rotation", _blockSupports4WayRotation);
            _registerInDevMenu         = EditorGUILayout.Toggle("Register in Dev Menu", _registerInDevMenu);

            EditorGUILayout.Space(4);
            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.28f, 0.72f, 0.96f);
            string btnLabel = _model.linkedBlockType != null
                ? $"Re-Export / Update Block (ID {_model.linkedBlockType.blockId})"
                : "Export Custom Voxel Block";
            if (GUILayout.Button(btnLabel, GUILayout.Height(28)))
            {
                RunStaticBlockExport();
            }
            GUI.backgroundColor = prevBg;

            if (_model.linkedBlockType != null || _model.linkedItemData != null)
            {
                EditorGUILayout.Space(4);
                GUI.enabled = false;
                if (_model.linkedBlockType != null)
                    EditorGUILayout.ObjectField("BlockType", _model.linkedBlockType, typeof(VoxelBlockType), false);
                if (_model.linkedItemData != null)
                    EditorGUILayout.ObjectField("ItemData", _model.linkedItemData, typeof(ItemData), false);
                GUI.enabled = true;
            }
        }

        if (!string.IsNullOrEmpty(_lastExportStatus))
        {
            EditorGUILayout.Space(4);
            EditorGUILayout.HelpBox(_lastExportStatus, _lastExportStatusType);
        }

        EditorGUILayout.EndVertical();
    }

    private void RunStaticBlockExport()
    {
        MicroVoxelBlockExportReport report = MicroVoxelBlockExporter.ExportStaticBlock(
            _model, _blockSupports4WayRotation, _registerInDevMenu);

        if (report.Success)
        {
            _lastExportStatusType = MessageType.Info;
            _lastExportStatus =
                $"Exported Static Voxel Block '{_model.name}' (ID {report.BlockId})!\n" +
                $"• Tris: {report.TotalTriangles} | Collider Boxes: {report.ColliderBoxCount} | Full Faces: {FormatOcclusionMask(report.FaceOcclusionMask)}\n" +
                $"• Registry: {(report.RegisteredInRegistry ? "Registered" : "Not found")}\n" +
                $"• BlockType: {report.BlockTypePath}\n" +
                $"• ItemData: {report.ItemDataPath}";
            Debug.Log($"[MicroVoxelBlockExporter] {_lastExportStatus.Replace('\n', ' ')}");
            EditorGUIUtility.PingObject(report.BlockType);
        }
        else
        {
            _lastExportStatusType = MessageType.Error;
            _lastExportStatus = report.ErrorMessage;
            Debug.LogError($"[MicroVoxelBlockExporter] {report.ErrorMessage}");
        }
    }

    private void RunEntityExport()
    {
        MicroVoxelEntityExportReport report = MicroVoxelEntityExporter.ExportEntity(_model, _registerInDevMenu);
        if (report.Success)
        {
            _lastExportStatusType = MessageType.Info;
            _lastExportStatus =
                $"Exported Entity '{_model.name}'!\n" +
                $"• Parts: {report.PartCount} | Tris: {report.TotalTriangles} | BoxColliders: {report.TotalBoxColliders}\n" +
                $"• Prefab: {report.PrefabPath}\n" +
                $"• ItemData: {report.ItemDataPath}";
            Debug.Log($"[MicroVoxelEntityExporter] {_lastExportStatus.Replace('\n', ' ')}");
            EditorGUIUtility.PingObject(report.Prefab);
        }
        else
        {
            _lastExportStatusType = MessageType.Error;
            _lastExportStatus = report.ErrorMessage;
            Debug.LogError($"[MicroVoxelEntityExporter] {report.ErrorMessage}");
        }
    }

    private void DrawBakedAtlasPreview()
    {
        EditorGUILayout.LabelField($"Baked Point Atlas ({_previewAtlasTex.width}×{_previewAtlasTex.height})", EditorStyles.boldLabel);
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        Rect r = GUILayoutUtility.GetRect(160f, 160f, GUILayout.ExpandWidth(true));
        float side = Mathf.Min(r.width, 160f);
        Rect square = new Rect(r.x + (r.width - side) * 0.5f, r.y, side, side);
        EditorGUI.DrawRect(square, new Color(0.1f, 0.1f, 0.12f, 1f));
        GUI.DrawTexture(square, _previewAtlasTex, ScaleMode.ScaleToFit, alphaBlend: false);
        EditorGUILayout.EndVertical();
    }

    // ── Solo & Pivot Snap Helpers ─────────────────────────────────────────────

    private void ToggleSoloPart(int partId)
    {
        Undo.RecordObject(_model, "Solo Micro-Voxel Part");
        if (_soloPartId == partId)
        {
            // Restore cached visibilities
            for (int i = 0; i < _model.parts.Count; i++)
            {
                var p = _model.parts[i];
                if (p != null && _preSoloVisibility.TryGetValue(p.partId, out bool prev))
                    p.visible = prev;
                else if (p != null)
                    p.visible = true;
            }
            _soloPartId = -1;
            _preSoloVisibility.Clear();
        }
        else
        {
            if (_soloPartId < 0)
            {
                _preSoloVisibility.Clear();
                for (int i = 0; i < _model.parts.Count; i++)
                    if (_model.parts[i] != null) _preSoloVisibility[_model.parts[i].partId] = _model.parts[i].visible;
            }

            _soloPartId = partId;
            for (int i = 0; i < _model.parts.Count; i++)
                if (_model.parts[i] != null) _model.parts[i].visible = (_model.parts[i].partId == partId);
        }

        MarkModelModified();
    }

    private void SnapPivotToBounds(MicroVoxelPart part, float normX, float normY, float normZ)
    {
        Undo.RecordObject(_model, "Snap Part Pivot");
        if (_model.TryComputePartSubVoxelBounds(part, out Vector3 minSub, out Vector3 maxSub))
        {
            part.pivot = new Vector3(
                Mathf.Lerp(minSub.x, maxSub.x, normX),
                Mathf.Lerp(minSub.y, maxSub.y, normY),
                Mathf.Lerp(minSub.z, maxSub.z, normZ));
        }
        else
        {
            part.pivot = new Vector3(_model.resolution * normX, _model.resolution * normY, _model.resolution * normZ);
        }
        MarkModelModified();
    }

    // ── Hotkeys & Transform Commands ──────────────────────────────────────────

    private void HandleGlobalHotkeys(Event e)
    {
        if (e == null || e.type != EventType.KeyDown || EditorGUIUtility.editingTextField)
            return;
        if (e.control || e.command) return;

        switch (e.keyCode)
        {
            case KeyCode.Alpha1: _activeTool = ModelerTool.VoxelAdd;      CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha2: _activeTool = ModelerTool.VoxelCarve;    CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha3: _activeTool = ModelerTool.BoxAdd;        CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha4: _activeTool = ModelerTool.BoxCarve;      CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha5: _activeTool = ModelerTool.PaintBrush;    CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha6: _activeTool = ModelerTool.BucketFill;    CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha7: _activeTool = ModelerTool.Eyedropper;    CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha8: _activeTool = ModelerTool.PivotGizmo;    CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.Alpha9: _activeTool = ModelerTool.AssignPartBox; CancelBoxDrag(); _draggingPivotAxis = -1; e.Use(); Repaint(); break;
            case KeyCode.LeftBracket:  _brushSize = Mathf.Max(1, _brushSize - 1); e.Use(); Repaint(); break;
            case KeyCode.RightBracket: _brushSize = Mathf.Min(5, _brushSize + 1); e.Use(); Repaint(); break;
            case KeyCode.F: _viewport?.ResetView(); e.Use(); Repaint(); break;
        }
    }

    private void ApplyNudge(Vector3Int delta)
    {
        var part = ActivePart;
        if (part == null) return;
        Undo.RecordObject(_model, "Nudge Micro-Voxel Part");
        if (MicroVoxelOperations.NudgePart(part, _model.resolution, delta))
            MarkModelModified();
    }

    private void ApplyRotate(int axis, bool clockwise)
    {
        var part = ActivePart;
        if (part == null) return;
        Undo.RecordObject(_model, "Rotate Micro-Voxel Part 90°");
        if (MicroVoxelOperations.RotatePart90(part, _model.resolution, axis, clockwise))
            MarkModelModified();
    }

    private void ApplyPreset(MicroVoxelOperations.StarterPreset preset)
    {
        var part = ActivePart;
        if (part == null) return;
        Undo.RecordObject(_model, $"Apply Starter Preset ({preset})");
        MicroVoxelOperations.ApplyStarterPreset(part, _model.resolution, preset, _activeColorIndex, accentColor: 4);
        MarkModelModified();
    }

    // ── Preview Mesh Recompilation & Hierarchical Matrix Sync ─────────────────

    private void MarkModelModified()
    {
        if (_model != null)
            EditorUtility.SetDirty(_model);
        _meshDirty = true;
        Repaint();
    }

    private void RebuildPreviewMeshes()
    {
        _meshDirty = false;
        ClearPreviewMeshes();

        if (_model == null) return;

        // Always compile parts in PartPivotLocal space so preview hinge sliders update
        // via pure matrix math with zero mesh rebuilds and exact pivot accuracy!
        _lastCompiled = MicroVoxelMeshCompiler.CompileMultiPart(
            _model,
            MicroVoxelOriginMode.PartPivotLocal,
            visibleOnly: true);

        _previewAtlasTex = _lastCompiled.BakedAtlas;
        if (_previewAtlasTex != null)
            _previewAtlasTex.hideFlags = HideFlags.HideAndDontSave;

        _totalColliderBoxCount = 0;

        for (int i = 0; i < _lastCompiled.Parts.Count; i++)
        {
            var partData = _lastCompiled.Parts[i];
            Mesh m = partData.BuildUnityMesh($"MV_Preview_{partData.PartName}");
            m.hideFlags = HideFlags.HideAndDontSave;
            _previewMeshes.Add(m);
            _previewPartIds.Add(partData.PartId);
            _previewMatrices.Add(Matrix4x4.identity);

            var srcPart = _model.FindPartById(partData.PartId);
            var boxes = MicroVoxelColliderGenerator.GeneratePartBoxes(srcPart, _model.resolution, MicroVoxelOriginMode.PartPivotLocal);
            _partColliderBoxes.Add(boxes);
            _totalColliderBoxCount += boxes.Count;
        }

        RefreshPreviewMatrices();
    }

    private void RefreshPreviewMatrices()
    {
        if (_model == null) return;
        _model.ComputePartWorldMatrices(_previewEulersByPartId, _worldMatrixByPartId);

        for (int i = 0; i < _previewPartIds.Count && i < _previewMatrices.Count; i++)
        {
            if (_worldMatrixByPartId.TryGetValue(_previewPartIds[i], out Matrix4x4 mat))
                _previewMatrices[i] = mat;
            else
                _previewMatrices[i] = Matrix4x4.identity;
        }
    }

    private void ClearPreviewMeshes()
    {
        for (int i = 0; i < _previewMeshes.Count; i++)
            if (_previewMeshes[i] != null) DestroyImmediate(_previewMeshes[i]);
        _previewMeshes.Clear();
        _previewPartIds.Clear();
        _previewMatrices.Clear();
        _partColliderBoxes.Clear();

        if (_previewAtlasTex != null)
        {
            DestroyImmediate(_previewAtlasTex);
            _previewAtlasTex = null;
        }
    }

    private void CreateNewModelAsset()
    {
        if (!Directory.Exists(DefaultModelFolder))
            Directory.CreateDirectory(DefaultModelFolder);

        var asset = CreateInstance<MicroVoxelModelAsset>();
        asset.EnsureValid();
        MicroVoxelOperations.ApplyStarterPreset(asset.parts[0], asset.resolution, MicroVoxelOperations.StarterPreset.BottomSlab, primaryColor: 1);

        string path = AssetDatabase.GenerateUniqueAssetPath($"{DefaultModelFolder}/MicroVoxel_New.asset");
        AssetDatabase.CreateAsset(asset, path);
        AssetDatabase.SaveAssets();
        Selection.activeObject = asset;
        SetModel(asset);
    }

    private void DuplicateModelAsset()
    {
        if (_model == null) return;
        string srcPath = AssetDatabase.GetAssetPath(_model);
        if (string.IsNullOrEmpty(srcPath)) return;

        string dstPath = AssetDatabase.GenerateUniqueAssetPath(srcPath.Replace(".asset", "_Copy.asset"));
        AssetDatabase.CopyAsset(srcPath, dstPath);
        AssetDatabase.SaveAssets();
        var copy = AssetDatabase.LoadAssetAtPath<MicroVoxelModelAsset>(dstPath);
        if (copy != null)
            SetModel(copy);
    }

    private void SyncColorPickerFromActiveIndex()
    {
        if (_model == null || _model.palette == null || _model.palette.Count < 2) return;
        _activeColorIndex = (byte)Mathf.Clamp(_activeColorIndex, 1, _model.palette.Count - 1);
        _pickerColor = _model.palette[_activeColorIndex];
    }

    // ── Formatting Helpers ────────────────────────────────────────────────────

    private static bool IsInBounds(Vector3Int c, int res)
        => (uint)c.x < (uint)res && (uint)c.y < (uint)res && (uint)c.z < (uint)res;

    private static string FaceName(int faceDir)
    {
        return faceDir switch
        {
            0 => "+Y (Top)",
            1 => "-Y (Bottom)",
            2 => "+Z (Front)",
            3 => "-Z (Back)",
            4 => "-X (Left)",
            _ => "+X (Right)"
        };
    }

    private static string FormatOcclusionMask(byte mask)
    {
        if (mask == 0)    return "None";
        if (mask == 0x3F) return "All 6 (Full Cube)";

        string s = "";
        string[] labels = { "+Y", "-Y", "+Z", "-Z", "-X", "+X" };
        for (int i = 0; i < 6; i++)
        {
            if ((mask & (1 << i)) != 0)
                s = s.Length == 0 ? labels[i] : $"{s},{labels[i]}";
        }
        return s;
    }
}
