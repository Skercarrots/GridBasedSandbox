using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelViewportRenderer — Unity 6 URP-safe 3D studio viewport built on
//  PreviewRenderUtility. Renders compiled micro-voxel meshes alongside
//  procedural MeshTopology.Lines & translucent overlay meshes (zero GL.Lines),
//  supporting orbit/pan/zoom, orthographic/cardinal snaps, symmetry planes,
//  ghost neighbor blocks, collider box previews, and pixel-accurate raycasting.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class MicroVoxelViewportRenderer : IDisposable
{
    public Vector2 OrbitAngles    = new Vector2(28f, -38f);
    public float   Distance       = 2.35f;
    public Vector3 Target         = new Vector3(0.5f, 0.45f, 0.5f);
    public bool    IsOrthographic = false;

    public bool ShowFloorGrid     = true;
    public bool ShowBoundsBox     = true;
    public bool ShowGhostNeighbor = false;
    public bool ShowColliders     = false;

    private PreviewRenderUtility _preview;
    private Material             _voxelMat;
    private Material             _lineMatDepth;
    private Material             _lineMatAlways;
    private Material             _overlayQuadMat;

    private Mesh _gridBoundsMesh;
    private int  _cachedGridRes = -1;
    private bool _cachedGridFlag;
    private bool _cachedBoundsFlag;

    private Mesh _ghostCubeMesh;
    private Mesh _dynamicLineMesh;
    private Mesh _dynamicOverlayMesh;

    private readonly List<Vector3> _lineVerts  = new(512);
    private readonly List<Color>   _lineColors = new(512);
    private readonly List<int>     _lineIdx    = new(512);

    private readonly List<Vector3> _quadVerts  = new(256);
    private readonly List<Color>   _quadColors = new(256);
    private readonly List<int>     _quadIdx    = new(384);

    public Camera PreviewCamera => _preview?.camera;

    public MicroVoxelViewportRenderer()
    {
        InitResources();
    }

    private void InitResources()
    {
        _preview = new PreviewRenderUtility();
        _preview.cameraFieldOfView = 35f;
        _preview.camera.nearClipPlane = 0.05f;
        _preview.camera.farClipPlane  = 50f;
        _preview.camera.clearFlags    = CameraClearFlags.SolidColor;
        _preview.camera.backgroundColor = new Color(0.15f, 0.16f, 0.18f, 1f);
        _preview.ambientColor = new Color(0.45f, 0.46f, 0.50f, 1f);

        if (_preview.lights != null && _preview.lights.Length >= 2)
        {
            _preview.lights[0].type = LightType.Directional;
            _preview.lights[0].intensity = 1.25f;
            _preview.lights[0].color = new Color(1.0f, 0.98f, 0.94f);
            _preview.lights[0].transform.rotation = Quaternion.Euler(48f, 36f, 0f);

            _preview.lights[1].type = LightType.Directional;
            _preview.lights[1].intensity = 0.55f;
            _preview.lights[1].color = new Color(0.76f, 0.85f, 1.0f);
            _preview.lights[1].transform.rotation = Quaternion.Euler(330f, 215f, 0f);
        }

        Shader microShader = Shader.Find("Universal Render Pipeline/Voxel/MicroVoxel")
                          ?? Shader.Find("Universal Render Pipeline/Voxel/Chunk")
                          ?? Shader.Find("Universal Render Pipeline/Lit")
                          ?? Shader.Find("Standard");

        _voxelMat = new Material(microShader) { hideFlags = HideFlags.HideAndDontSave };
        if (_voxelMat.HasProperty("_BaseMap"))            _voxelMat.SetTexture("_BaseMap", Texture2D.whiteTexture);
        if (_voxelMat.HasProperty("_BaseColor"))          _voxelMat.SetColor("_BaseColor", Color.white);
        if (_voxelMat.HasProperty("_IgnoreVoxelGlobals")) _voxelMat.SetFloat("_IgnoreVoxelGlobals", 1f);

        Shader colored = Shader.Find("Hidden/Internal-Colored");
        _lineMatDepth = new Material(colored) { hideFlags = HideFlags.HideAndDontSave };
        _lineMatDepth.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        _lineMatDepth.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        _lineMatDepth.SetInt("_Cull",     (int)CullMode.Off);
        _lineMatDepth.SetInt("_ZWrite",   0);
        _lineMatDepth.SetInt("_ZTest",    (int)CompareFunction.LessEqual);

        _lineMatAlways = new Material(colored) { hideFlags = HideFlags.HideAndDontSave };
        _lineMatAlways.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        _lineMatAlways.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        _lineMatAlways.SetInt("_Cull",     (int)CullMode.Off);
        _lineMatAlways.SetInt("_ZWrite",   0);
        _lineMatAlways.SetInt("_ZTest",    (int)CompareFunction.Always);

        _overlayQuadMat = new Material(colored) { hideFlags = HideFlags.HideAndDontSave };
        _overlayQuadMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        _overlayQuadMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        _overlayQuadMat.SetInt("_Cull",     (int)CullMode.Off);
        _overlayQuadMat.SetInt("_ZWrite",   0);
        _overlayQuadMat.SetInt("_ZTest",    (int)CompareFunction.LessEqual);

        _dynamicLineMesh = new Mesh { name = "MV_DynamicLines", hideFlags = HideFlags.HideAndDontSave };
        _dynamicLineMesh.MarkDynamic();

        _dynamicOverlayMesh = new Mesh { name = "MV_DynamicOverlays", hideFlags = HideFlags.HideAndDontSave };
        _dynamicOverlayMesh.MarkDynamic();

        _ghostCubeMesh = BuildGhostNeighborCubeMesh();
    }

    public void Dispose()
    {
        _preview?.Cleanup();
        _preview = null;

        DestroySafe(ref _voxelMat);
        DestroySafe(ref _lineMatDepth);
        DestroySafe(ref _lineMatAlways);
        DestroySafe(ref _overlayQuadMat);
        DestroySafe(ref _gridBoundsMesh);
        DestroySafe(ref _ghostCubeMesh);
        DestroySafe(ref _dynamicLineMesh);
        DestroySafe(ref _dynamicOverlayMesh);
    }

    private static void DestroySafe<T>(ref T obj) where T : UnityEngine.Object
    {
        if (obj != null)
        {
            UnityEngine.Object.DestroyImmediate(obj);
            obj = null;
        }
    }

    // ── Camera Navigation & Raycasting ────────────────────────────────────────

    public void ResetView()
    {
        OrbitAngles    = new Vector2(28f, -38f);
        Distance       = 2.35f;
        Target         = new Vector3(0.5f, 0.45f, 0.5f);
        IsOrthographic = false;
    }

    public void SnapView(Vector2 angles, bool setOrtho = true)
    {
        OrbitAngles    = angles;
        Target         = new Vector3(0.5f, 0.5f, 0.5f);
        IsOrthographic = setOrtho;
    }

    public void ConfigureCamera(Rect viewportRect)
    {
        if (_preview == null || _preview.camera == null) return;

        Camera cam = _preview.camera;
        cam.aspect           = Mathf.Max(0.01f, viewportRect.width / Mathf.Max(1f, viewportRect.height));
        cam.orthographic     = IsOrthographic;
        cam.orthographicSize = Distance * 0.42f;
        cam.fieldOfView      = 35f;

        Quaternion rot = Quaternion.Euler(OrbitAngles.x, OrbitAngles.y, 0f);
        cam.transform.rotation = rot;
        cam.transform.position = Target - rot * Vector3.forward * Distance;
    }

    public Ray ScreenPointToModelRay(Rect viewportRect, Vector2 mousePos)
    {
        ConfigureCamera(viewportRect);
        float vx = (mousePos.x - viewportRect.x) / Mathf.Max(1f, viewportRect.width);
        float vy = 1f - (mousePos.y - viewportRect.y) / Mathf.Max(1f, viewportRect.height);
        return _preview.camera.ViewportPointToRay(new Vector3(vx, vy, 0f));
    }

    public Vector2 ModelPointToViewportGUI(Rect viewportRect, Vector3 modelPoint, out bool inFront)
    {
        ConfigureCamera(viewportRect);
        Vector3 vp = _preview.camera.WorldToViewportPoint(modelPoint);
        inFront = vp.z > 0f;
        return new Vector2(
            viewportRect.x + vp.x * viewportRect.width,
            viewportRect.y + (1f - vp.y) * viewportRect.height);
    }

    public bool HandleCameraNavigation(Rect viewportRect, Event e)
    {
        if (!viewportRect.Contains(e.mousePosition)) return false;

        // RMB drag = Orbit (Alt+RMB or MMB = Pan)
        if (e.type == EventType.MouseDrag && (e.button == 1 || e.button == 2))
        {
            bool pan = e.button == 2 || e.alt || e.shift;
            if (pan)
            {
                ConfigureCamera(viewportRect);
                Camera cam = _preview.camera;
                float scale = Distance * 0.0018f;
                Target -= cam.transform.right * (e.delta.x * scale);
                Target += cam.transform.up    * (e.delta.y * scale);
            }
            else
            {
                OrbitAngles.y += e.delta.x * 0.45f;
                OrbitAngles.x  = Mathf.Clamp(OrbitAngles.x + e.delta.y * 0.45f, -89f, 89f);
            }
            e.Use();
            return true;
        }

        if (e.type == EventType.ScrollWheel && !e.shift && !e.control)
        {
            Distance = Mathf.Clamp(Distance * (1f + e.delta.y * 0.06f), 0.65f, 8.0f);
            e.Use();
            return true;
        }

        return false;
    }

    // ── Dynamic Overlay Builder (Cleared & Populated Before Render) ───────────

    public void BeginOverlays()
    {
        _lineVerts.Clear();
        _lineColors.Clear();
        _lineIdx.Clear();

        _quadVerts.Clear();
        _quadColors.Clear();
        _quadIdx.Clear();
    }

    public void AddWireBox(Vector3 min, Vector3 max, Color color)
    {
        Vector3 p000 = new Vector3(min.x, min.y, min.z);
        Vector3 p100 = new Vector3(max.x, min.y, min.z);
        Vector3 p101 = new Vector3(max.x, min.y, max.z);
        Vector3 p001 = new Vector3(min.x, min.y, max.z);
        Vector3 p010 = new Vector3(min.x, max.y, min.z);
        Vector3 p110 = new Vector3(max.x, max.y, min.z);
        Vector3 p111 = new Vector3(max.x, max.y, max.z);
        Vector3 p011 = new Vector3(min.x, max.y, max.z);

        AddLine(p000, p100, color); AddLine(p100, p101, color); AddLine(p101, p001, color); AddLine(p001, p000, color);
        AddLine(p010, p110, color); AddLine(p110, p111, color); AddLine(p111, p011, color); AddLine(p011, p010, color);
        AddLine(p000, p010, color); AddLine(p100, p110, color); AddLine(p101, p111, color); AddLine(p001, p011, color);
    }

    public void AddWireBoxTransformed(Bounds localBounds, Matrix4x4 trs, Color color)
    {
        Vector3 min = localBounds.min;
        Vector3 max = localBounds.max;

        Vector3 p000 = trs.MultiplyPoint3x4(new Vector3(min.x, min.y, min.z));
        Vector3 p100 = trs.MultiplyPoint3x4(new Vector3(max.x, min.y, min.z));
        Vector3 p101 = trs.MultiplyPoint3x4(new Vector3(max.x, min.y, max.z));
        Vector3 p001 = trs.MultiplyPoint3x4(new Vector3(min.x, min.y, max.z));
        Vector3 p010 = trs.MultiplyPoint3x4(new Vector3(min.x, max.y, min.z));
        Vector3 p110 = trs.MultiplyPoint3x4(new Vector3(max.x, max.y, min.z));
        Vector3 p111 = trs.MultiplyPoint3x4(new Vector3(max.x, max.y, max.z));
        Vector3 p011 = trs.MultiplyPoint3x4(new Vector3(min.x, max.y, max.z));

        AddLine(p000, p100, color); AddLine(p100, p101, color); AddLine(p101, p001, color); AddLine(p001, p000, color);
        AddLine(p010, p110, color); AddLine(p110, p111, color); AddLine(p111, p011, color); AddLine(p011, p010, color);
        AddLine(p000, p010, color); AddLine(p100, p110, color); AddLine(p101, p111, color); AddLine(p001, p011, color);
    }

    public void AddTranslucentBox(Vector3 min, Vector3 max, Color fillColor, Color edgeColor)
    {
        AddWireBox(min, max, edgeColor);

        // 6 faces
        AddQuad(new Vector3(min.x, max.y, min.z), new Vector3(min.x, max.y, max.z), new Vector3(max.x, max.y, max.z), new Vector3(max.x, max.y, min.z), fillColor);
        AddQuad(new Vector3(min.x, min.y, min.z), new Vector3(max.x, min.y, min.z), new Vector3(max.x, min.y, max.z), new Vector3(min.x, min.y, max.z), fillColor);
        AddQuad(new Vector3(min.x, min.y, max.z), new Vector3(max.x, min.y, max.z), new Vector3(max.x, max.y, max.z), new Vector3(min.x, max.y, max.z), fillColor);
        AddQuad(new Vector3(max.x, min.y, min.z), new Vector3(min.x, min.y, min.z), new Vector3(min.x, max.y, min.z), new Vector3(max.x, max.y, min.z), fillColor);
        AddQuad(new Vector3(min.x, min.y, min.z), new Vector3(min.x, min.y, max.z), new Vector3(min.x, max.y, max.z), new Vector3(min.x, max.y, min.z), fillColor);
        AddQuad(new Vector3(max.x, min.y, max.z), new Vector3(max.x, min.y, min.z), new Vector3(max.x, max.y, min.z), new Vector3(max.x, max.y, max.z), fillColor);
    }

    public void AddVoxelFaceHighlight(Vector3Int voxelCoord, int faceDir, int res, Color fillColor, Color edgeColor)
    {
        float inv = 1f / res;
        float eps = 0.002f;
        Vector3 min = new Vector3(voxelCoord.x * inv, voxelCoord.y * inv, voxelCoord.z * inv);
        Vector3 max = min + new Vector3(inv, inv, inv);

        Vector3 a, b, c, d;
        switch (faceDir)
        {
            case 0: // +Y
            {
                float y = max.y + eps;
                a = new Vector3(min.x, y, min.z); b = new Vector3(min.x, y, max.z);
                c = new Vector3(max.x, y, max.z); d = new Vector3(max.x, y, min.z);
                break;
            }
            case 1: // -Y
            {
                float y = min.y - eps;
                a = new Vector3(min.x, y, min.z); b = new Vector3(max.x, y, min.z);
                c = new Vector3(max.x, y, max.z); d = new Vector3(min.x, y, max.z);
                break;
            }
            case 2: // +Z
            {
                float z = max.z + eps;
                a = new Vector3(min.x, min.y, z); b = new Vector3(max.x, min.y, z);
                c = new Vector3(max.x, max.y, z); d = new Vector3(min.x, max.y, z);
                break;
            }
            case 3: // -Z
            {
                float z = min.z - eps;
                a = new Vector3(max.x, min.y, z); b = new Vector3(min.x, min.y, z);
                c = new Vector3(min.x, max.y, z); d = new Vector3(max.x, max.y, z);
                break;
            }
            case 4: // -X
            {
                float x = min.x - eps;
                a = new Vector3(x, min.y, min.z); b = new Vector3(x, min.y, max.z);
                c = new Vector3(x, max.y, max.z); d = new Vector3(x, max.y, min.z);
                break;
            }
            default: // +X
            {
                float x = max.x + eps;
                a = new Vector3(x, min.y, max.z); b = new Vector3(x, min.y, min.z);
                c = new Vector3(x, max.y, min.z); d = new Vector3(x, max.y, max.z);
                break;
            }
        }

        AddQuad(a, b, c, d, fillColor);
        AddLine(a, b, edgeColor); AddLine(b, c, edgeColor);
        AddLine(c, d, edgeColor); AddLine(d, a, edgeColor);
    }

    public void AddSymmetryPlanes(bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (mirrorX)
        {
            Color fill = new Color(1f, 0.3f, 0.3f, 0.08f);
            Color edge = new Color(1f, 0.35f, 0.35f, 0.45f);
            AddQuad(new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 0f, 1f), new Vector3(0.5f, 1f, 1f), new Vector3(0.5f, 1f, 0f), fill);
            AddLine(new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 0f, 1f), edge);
            AddLine(new Vector3(0.5f, 0f, 1f), new Vector3(0.5f, 1f, 1f), edge);
            AddLine(new Vector3(0.5f, 1f, 1f), new Vector3(0.5f, 1f, 0f), edge);
            AddLine(new Vector3(0.5f, 1f, 0f), new Vector3(0.5f, 0f, 0f), edge);
        }
        if (mirrorY)
        {
            Color fill = new Color(0.3f, 1f, 0.35f, 0.08f);
            Color edge = new Color(0.35f, 1f, 0.4f, 0.45f);
            AddQuad(new Vector3(0f, 0.5f, 0f), new Vector3(0f, 0.5f, 1f), new Vector3(1f, 0.5f, 1f), new Vector3(1f, 0.5f, 0f), fill);
            AddLine(new Vector3(0f, 0.5f, 0f), new Vector3(0f, 0.5f, 1f), edge);
            AddLine(new Vector3(0f, 0.5f, 1f), new Vector3(1f, 0.5f, 1f), edge);
            AddLine(new Vector3(1f, 0.5f, 1f), new Vector3(1f, 0.5f, 0f), edge);
            AddLine(new Vector3(1f, 0.5f, 0f), new Vector3(0f, 0.5f, 0f), edge);
        }
        if (mirrorZ)
        {
            Color fill = new Color(0.3f, 0.55f, 1f, 0.08f);
            Color edge = new Color(0.35f, 0.6f, 1f, 0.45f);
            AddQuad(new Vector3(0f, 0f, 0.5f), new Vector3(1f, 0f, 0.5f), new Vector3(1f, 1f, 0.5f), new Vector3(0f, 1f, 0.5f), fill);
            AddLine(new Vector3(0f, 0f, 0.5f), new Vector3(1f, 0f, 0.5f), edge);
            AddLine(new Vector3(1f, 0f, 0.5f), new Vector3(1f, 1f, 0.5f), edge);
            AddLine(new Vector3(1f, 1f, 0.5f), new Vector3(0f, 1f, 0.5f), edge);
            AddLine(new Vector3(0f, 1f, 0.5f), new Vector3(0f, 0f, 0.5f), edge);
        }
    }

    public void AddLine(Vector3 a, Vector3 b, Color color)
    {
        int i = _lineVerts.Count;
        _lineVerts.Add(a);
        _lineVerts.Add(b);
        _lineColors.Add(color);
        _lineColors.Add(color);
        _lineIdx.Add(i);
        _lineIdx.Add(i + 1);
    }

    private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
    {
        int i = _quadVerts.Count;
        _quadVerts.Add(a); _quadVerts.Add(b); _quadVerts.Add(c); _quadVerts.Add(d);
        _quadColors.Add(color); _quadColors.Add(color); _quadColors.Add(color); _quadColors.Add(color);
        _quadIdx.Add(i); _quadIdx.Add(i + 1); _quadIdx.Add(i + 2);
        _quadIdx.Add(i); _quadIdx.Add(i + 2); _quadIdx.Add(i + 3);
    }

    // ── Render Pass ───────────────────────────────────────────────────────────

    public void RenderViewport(
        Rect viewportRect,
        int resolution,
        IReadOnlyList<Mesh> partMeshes,
        IReadOnlyList<Matrix4x4> partMatrices,
        Texture2D activeTexture,
        IReadOnlyList<Bounds> colliderBoxes)
    {
        if (_preview == null || viewportRect.width < 4f || viewportRect.height < 4f)
            return;

        if (ShowColliders && colliderBoxes != null)
        {
            Color colColor = new Color(0.25f, 1.0f, 0.45f, 0.9f);
            for (int i = 0; i < colliderBoxes.Count; i++)
                AddWireBox(colliderBoxes[i].min, colliderBoxes[i].max, colColor);
        }

        EnsureGridBoundsMesh(resolution);
        UploadDynamicOverlays();

        if (_voxelMat != null && _voxelMat.HasProperty("_BaseMap"))
            _voxelMat.SetTexture("_BaseMap", activeTexture != null ? activeTexture : Texture2D.whiteTexture);

        _preview.BeginPreview(viewportRect, GUIStyle.none);
        ConfigureCamera(viewportRect);
        Camera cam = _preview.camera;

        // 1. Static grid + 1×1×1 bounding box
        if (_gridBoundsMesh != null && _gridBoundsMesh.vertexCount > 0)
            Graphics.DrawMesh(_gridBoundsMesh, Matrix4x4.identity, _lineMatDepth, 0, cam);

        // 2. Micro-voxel part meshes
        if (partMeshes != null && _voxelMat != null)
        {
            for (int i = 0; i < partMeshes.Count; i++)
            {
                Mesh m = partMeshes[i];
                if (m == null || m.vertexCount == 0) continue;
                Matrix4x4 trs = (partMatrices != null && i < partMatrices.Count) ? partMatrices[i] : Matrix4x4.identity;
                Graphics.DrawMesh(m, trs, _voxelMat, 0, cam);
            }
        }

        // 3. Optional ghost neighbor full block (-X neighbor for scale/tiling reference)
        if (ShowGhostNeighbor && _ghostCubeMesh != null)
        {
            Graphics.DrawMesh(_ghostCubeMesh, Matrix4x4.Translate(new Vector3(-1f, 0f, 0f)), _overlayQuadMat, 0, cam);
        }

        // 4. Translucent overlays (symmetry planes, hovered face, box-drag volume)
        if (_dynamicOverlayMesh != null && _dynamicOverlayMesh.vertexCount > 0)
            Graphics.DrawMesh(_dynamicOverlayMesh, Matrix4x4.identity, _overlayQuadMat, 0, cam);

        // 5. Crisp wireframe highlights (brush cursor, box-drag outline, collider boxes)
        if (_dynamicLineMesh != null && _dynamicLineMesh.vertexCount > 0)
            Graphics.DrawMesh(_dynamicLineMesh, Matrix4x4.identity, _lineMatAlways, 0, cam);

        cam.Render();
        Texture tex = _preview.EndPreview();
        GUI.DrawTexture(viewportRect, tex, ScaleMode.StretchToFill, alphaBlend: false);
    }

    private void UploadDynamicOverlays()
    {
        _dynamicLineMesh.Clear();
        if (_lineVerts.Count > 0)
        {
            _dynamicLineMesh.SetVertices(_lineVerts);
            _dynamicLineMesh.SetColors(_lineColors);
            _dynamicLineMesh.SetIndices(_lineIdx, MeshTopology.Lines, 0);
            _dynamicLineMesh.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), Vector3.one * 4f);
        }

        _dynamicOverlayMesh.Clear();
        if (_quadVerts.Count > 0)
        {
            _dynamicOverlayMesh.SetVertices(_quadVerts);
            _dynamicOverlayMesh.SetColors(_quadColors);
            _dynamicOverlayMesh.SetTriangles(_quadIdx, 0);
            _dynamicOverlayMesh.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), Vector3.one * 4f);
        }
    }

    private void EnsureGridBoundsMesh(int res)
    {
        if (_gridBoundsMesh != null &&
            _cachedGridRes == res &&
            _cachedGridFlag == ShowFloorGrid &&
            _cachedBoundsFlag == ShowBoundsBox)
            return;

        _cachedGridRes    = res;
        _cachedGridFlag   = ShowFloorGrid;
        _cachedBoundsFlag = ShowBoundsBox;

        if (_gridBoundsMesh == null)
            _gridBoundsMesh = new Mesh { name = "MV_GridBounds", hideFlags = HideFlags.HideAndDontSave };
        _gridBoundsMesh.Clear();

        var verts  = new List<Vector3>(256);
        var colors = new List<Color>(256);
        var idx    = new List<int>(256);

        void PushLine(Vector3 a, Vector3 b, Color c)
        {
            int s = verts.Count;
            verts.Add(a); verts.Add(b);
            colors.Add(c); colors.Add(c);
            idx.Add(s); idx.Add(s + 1);
        }

        if (ShowFloorGrid)
        {
            float inv = 1f / res;
            Color minor = new Color(0.45f, 0.48f, 0.54f, 0.25f);
            Color mid   = new Color(0.60f, 0.65f, 0.72f, 0.45f);
            int half = res / 2;

            for (int i = 0; i <= res; i++)
            {
                float t = i * inv;
                Color c = (i == 0 || i == res || i == half) ? mid : minor;
                PushLine(new Vector3(t, 0f, 0f), new Vector3(t, 0f, 1f), c);
                PushLine(new Vector3(0f, 0f, t), new Vector3(1f, 0f, t), c);
            }

            // World origin axis indicators along (0,0,0) edges
            PushLine(Vector3.zero, new Vector3(1.12f, 0f, 0f), new Color(0.95f, 0.28f, 0.28f, 0.9f)); // +X Red
            PushLine(Vector3.zero, new Vector3(0f, 1.12f, 0f), new Color(0.32f, 0.92f, 0.35f, 0.9f)); // +Y Green
            PushLine(Vector3.zero, new Vector3(0f, 0f, 1.12f), new Color(0.30f, 0.58f, 1.00f, 0.9f)); // +Z Blue
        }

        if (ShowBoundsBox)
        {
            Color bc = new Color(0.65f, 0.80f, 0.95f, 0.42f);
            PushLine(new Vector3(0, 0, 0), new Vector3(1, 0, 0), bc);
            PushLine(new Vector3(1, 0, 0), new Vector3(1, 0, 1), bc);
            PushLine(new Vector3(1, 0, 1), new Vector3(0, 0, 1), bc);
            PushLine(new Vector3(0, 0, 1), new Vector3(0, 0, 0), bc);

            PushLine(new Vector3(0, 1, 0), new Vector3(1, 1, 0), bc);
            PushLine(new Vector3(1, 1, 0), new Vector3(1, 1, 1), bc);
            PushLine(new Vector3(1, 1, 1), new Vector3(0, 1, 1), bc);
            PushLine(new Vector3(0, 1, 1), new Vector3(0, 1, 0), bc);

            PushLine(new Vector3(0, 0, 0), new Vector3(0, 1, 0), bc);
            PushLine(new Vector3(1, 0, 0), new Vector3(1, 1, 0), bc);
            PushLine(new Vector3(1, 0, 1), new Vector3(1, 1, 1), bc);
            PushLine(new Vector3(0, 0, 1), new Vector3(0, 1, 1), bc);
        }

        if (verts.Count > 0)
        {
            _gridBoundsMesh.SetVertices(verts);
            _gridBoundsMesh.SetColors(colors);
            _gridBoundsMesh.SetIndices(idx, MeshTopology.Lines, 0);
            _gridBoundsMesh.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), Vector3.one * 3f);
        }
    }

    private static Mesh BuildGhostNeighborCubeMesh()
    {
        var mesh = new Mesh { name = "MV_GhostNeighborCube", hideFlags = HideFlags.HideAndDontSave };
        var verts  = new List<Vector3>(24);
        var colors = new List<Color>(24);
        var tris   = new List<int>(36);

        Color ghost = new Color(0.55f, 0.78f, 1.0f, 0.14f);

        void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
            colors.Add(ghost); colors.Add(ghost); colors.Add(ghost); colors.Add(ghost);
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
            tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
        }

        Face(new Vector3(0, 1, 0), new Vector3(0, 1, 1), new Vector3(1, 1, 1), new Vector3(1, 1, 0));
        Face(new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1));
        Face(new Vector3(0, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 1, 1), new Vector3(0, 1, 1));
        Face(new Vector3(1, 0, 0), new Vector3(0, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0));
        Face(new Vector3(0, 0, 0), new Vector3(0, 0, 1), new Vector3(0, 1, 1), new Vector3(0, 1, 0));
        Face(new Vector3(1, 0, 1), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(1, 1, 1));

        mesh.SetVertices(verts);
        mesh.SetColors(colors);
        mesh.SetTriangles(tris, 0);
        mesh.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), Vector3.one);
        return mesh;
    }
}
