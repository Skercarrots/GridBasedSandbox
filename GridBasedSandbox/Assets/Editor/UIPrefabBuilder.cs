#if UNITY_EDITOR
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Generates minimalist UI sprites, UITheme asset, reusable widget prefabs,
/// window prefabs (QuickMenu, DebugHUD, Minimap, DevMenu, PythonIDE), and Resources/UI/UIRoot.prefab,
/// wires Main.unity without touching Inventory, and verifies prefab/performance integrity.
/// </summary>
[InitializeOnLoad]
public static class UIPrefabBuilder
{
    private const string SpritesDir = "Assets/Sprites/UI";
    private const string ResourcesUIDir = "Assets/Resources/UI";
    private const string ComponentsDir = "Assets/Prefabs/UI/Components";
    private const string WindowsDir = "Assets/Prefabs/UI/Windows";

    private const string ThemePath = ResourcesUIDir + "/DefaultUITheme.asset";
    private const string UIRootPath = ResourcesUIDir + "/UIRoot.prefab";

    private const string CardPrefabPath = ComponentsDir + "/UI_Card.prefab";
    private const string ButtonPrefabPath = ComponentsDir + "/UI_Button.prefab";
    private const string RowPrefabPath = ComponentsDir + "/UI_Row.prefab";
    private const string TabButtonPrefabPath = ComponentsDir + "/UI_TabButton.prefab";
    private const string ItemTilePrefabPath = ComponentsDir + "/UI_ItemTile.prefab";

    private const string QuickMenuPrefabPath = WindowsDir + "/UI_QuickMenu.prefab";
    private const string DebugHudPrefabPath = WindowsDir + "/UI_DebugHUD.prefab";
    private const string WorldMapPrefabPath = WindowsDir + "/UI_WorldMap.prefab";
    private const string DevMenuPrefabPath = WindowsDir + "/UI_DevMenu.prefab";
    private const string PythonIdePrefabPath = WindowsDir + "/UI_PythonIDE.prefab";

    private const string MainScenePath = "Assets/Scenes/Main.unity";
    private const string DefaultFontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";

    static UIPrefabBuilder()
    {
        EditorApplication.delayCall += () =>
        {
            if (Application.isBatchMode) return;
            if (SessionState.GetBool("UIPrefabBuilder_AutoChecked", false)) return;
            SessionState.SetBool("UIPrefabBuilder_AutoChecked", true);

            if (AssetDatabase.LoadAssetAtPath<GameObject>(UIRootPath) == null)
                BuildAll(wireMainScene: true);
        };
    }

    [MenuItem("Tools/UI/Build Modular UI Assets & Prefabs")]
    public static void BuildFromMenu()
    {
        BuildAll(wireMainScene: true);
        EditorUtility.DisplayDialog("Modular UI Builder", "All minimalist UI assets, prefabs, and Main.unity wiring completed.", "OK");
    }

    [MenuItem("Tools/UI/Verify Modular UI Setup")]
    public static void VerifyFromMenu()
    {
        bool ok = VerifyAll(out string report);
        if (ok) Debug.Log(report);
        else Debug.LogError(report);
        EditorUtility.DisplayDialog(ok ? "Modular UI Verification PASSED" : "Modular UI Verification FAILED", report, "OK");
    }

    public static void BuildAllHeadless()
    {
        BuildAll(wireMainScene: true);
        bool ok = VerifyAll(out string report);
        Debug.Log(report);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    public static void VerifyAllHeadless()
    {
        bool ok = VerifyAll(out string report);
        Debug.Log(report);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    public static void BuildAll(bool wireMainScene)
    {
        EnsureFolder(SpritesDir);
        EnsureFolder(ResourcesUIDir);
        EnsureFolder("Assets/Prefabs/UI");
        EnsureFolder(ComponentsDir);
        EnsureFolder(WindowsDir);

        // 1. Minimalist crisp 9-sliced PNG sprites
        Sprite panelSprite = CreateRoundedSprite("UI_PanelRounded", 64, 6f, 10, filled: true, borderPx: 0f);
        Sprite outlineSprite = CreateRoundedSprite("UI_PanelOutline", 64, 6f, 10, filled: false, borderPx: 1.0f);
        Sprite pillSprite = CreateRoundedSprite("UI_Pill", 48, 4f, 8, filled: true, borderPx: 0f);
        Sprite circleSprite = CreateCircleSprite("UI_Circle", 32);
        Sprite arrowSprite = CreateArrowSprite("UI_PlayerArrow", 64);

        // 2. Create or update UITheme asset
        TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(DefaultFontPath);
        if (font == null)
            font = TMP_Settings.defaultFontAsset;

        UITheme theme = CreateOrUpdateTheme(font, panelSprite, outlineSprite, pillSprite, circleSprite, arrowSprite);

        // 3. Build reusable Component Prefabs
        GameObject cardPrefab = BuildCardPrefab(theme);
        GameObject buttonPrefab = BuildButtonPrefab(theme);
        GameObject rowPrefab = BuildRowPrefab(theme);
        GameObject tabBtnPrefab = BuildTabButtonPrefab(theme);
        GameObject itemTilePrefab = BuildItemTilePrefab(theme);

        // 4. Build Feature Window Prefabs
        GameObject quickMenuPrefab = BuildQuickMenuPrefab(theme, rowPrefab);
        GameObject debugHudPrefab = BuildDebugHudPrefab(theme, cardPrefab);
        GameObject worldMapPrefab = BuildWorldMapPrefab(theme);
        GameObject devMenuPrefab = BuildDevMenuPrefab(theme, buttonPrefab, rowPrefab, tabBtnPrefab, itemTilePrefab);
        GameObject pythonIdePrefab = BuildPythonIdePrefab(theme, buttonPrefab);

        // 5. Build Master UIRoot Prefab
        GameObject uiRootPrefab = BuildUIRootPrefab(theme, quickMenuPrefab, debugHudPrefab, worldMapPrefab, devMenuPrefab, pythonIdePrefab);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        if (wireMainScene)
            WireMainScene(uiRootPrefab);

        Debug.Log("[UIPrefabBuilder] Minimalist UI assets, prefabs, and Main.unity wiring completed.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  1. Procedural Crisp PNG Sprite Generation
    // ─────────────────────────────────────────────────────────────────────────

    private static Sprite CreateRoundedSprite(string name, int size, float radius, int border, bool filled, float borderPx)
    {
        string path = $"{SpritesDir}/{name}.png";
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float half = size * 0.5f;
        float innerHalf = half - 1f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float px = Mathf.Abs((x + 0.5f) - half);
                float py = Mathf.Abs((y + 0.5f) - half);
                float qx = Mathf.Max(px - (innerHalf - radius), 0f);
                float qy = Mathf.Max(py - (innerHalf - radius), 0f);
                float dist = Mathf.Sqrt(qx * qx + qy * qy) - radius;

                float alpha;
                if (filled)
                {
                    alpha = Mathf.Clamp01(0.5f - dist);
                }
                else
                {
                    float outer = Mathf.Clamp01(0.5f - dist);
                    float inner = Mathf.Clamp01(0.5f - (dist + borderPx));
                    alpha = Mathf.Clamp01(outer - inner);
                }

                tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }

        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spriteBorder = new Vector4(border, border, border, border);
            importer.spritePixelsPerUnit = 100f;
            importer.filterMode = FilterMode.Bilinear;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    private static Sprite CreateCircleSprite(string name, int size)
    {
        string path = $"{SpritesDir}/{name}.png";
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float center = size * 0.5f;
        float r = center - 1.5f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) - center;
                float dy = (y + 0.5f) - center;
                float dist = Mathf.Sqrt(dx * dx + dy * dy) - r;
                float alpha = Mathf.Clamp01(0.5f - dist);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }

        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.filterMode = FilterMode.Bilinear;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    private static Sprite CreateArrowSprite(string name, int size)
    {
        string path = $"{SpritesDir}/{name}.png";
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);

        Vector2 tip = new Vector2(size * 0.5f, size * 0.86f);
        Vector2 left = new Vector2(size * 0.20f, size * 0.18f);
        Vector2 right = new Vector2(size * 0.80f, size * 0.18f);
        Vector2 notch = new Vector2(size * 0.5f, size * 0.36f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                bool inside = PointInTriangle(p, tip, left, notch) || PointInTriangle(p, tip, notch, right);
                float distEdge = Mathf.Min(
                    DistToSegment(p, tip, left),
                    Mathf.Min(DistToSegment(p, left, notch),
                    Mathf.Min(DistToSegment(p, notch, right), DistToSegment(p, right, tip))));

                Color c = Color.clear;
                if (inside)
                    c = distEdge < 2.2f ? new Color(0.05f, 0.06f, 0.08f, 0.95f) : new Color(0.97f, 0.98f, 1.0f, 1.0f);
                else if (distEdge < 2.2f)
                    c = new Color(0.05f, 0.06f, 0.08f, Mathf.Clamp01((2.2f - distEdge) * 0.65f));

                tex.SetPixel(x, y, c);
            }
        }

        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.filterMode = FilterMode.Bilinear;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Sign(p, a, b);
        float d2 = Sign(p, b, c);
        float d3 = Sign(p, c, a);
        bool hasNeg = (d1 < 0) || (d2 < 0) || (d3 < 0);
        bool hasPos = (d1 > 0) || (d2 > 0) || (d3 > 0);
        return !(hasNeg && hasPos);
    }

    private static float Sign(Vector2 p1, Vector2 p2, Vector2 p3) =>
        (p1.x - p3.x) * (p2.y - p3.y) - (p2.x - p3.x) * (p1.y - p3.y);

    private static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(0.0001f, ab.sqrMagnitude));
        return Vector2.Distance(p, a + ab * t);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  2. UITheme ScriptableObject
    // ─────────────────────────────────────────────────────────────────────────

    private static UITheme CreateOrUpdateTheme(
        TMP_FontAsset font,
        Sprite panelSprite,
        Sprite outlineSprite,
        Sprite pillSprite,
        Sprite circleSprite,
        Sprite arrowSprite)
    {
        UITheme theme = AssetDatabase.LoadAssetAtPath<UITheme>(ThemePath);
        if (theme == null)
        {
            theme = ScriptableObject.CreateInstance<UITheme>();
            AssetDatabase.CreateAsset(theme, ThemePath);
        }

        theme.windowBg = new Color(0.051f, 0.063f, 0.082f, 0.92f);
        theme.headerBg = new Color(0.035f, 0.043f, 0.059f, 0.96f);
        theme.cardBg = new Color(0.078f, 0.098f, 0.133f, 0.85f);
        theme.inputBg = new Color(0.039f, 0.051f, 0.071f, 1.0f);
        theme.borderSubtle = new Color(1.0f, 1.0f, 1.0f, 0.10f);
        theme.scrimBg = new Color(0.020f, 0.027f, 0.039f, 0.45f);

        theme.buttonBg = new Color(0.086f, 0.110f, 0.149f, 1.0f);
        theme.buttonHover = new Color(0.118f, 0.153f, 0.212f, 1.0f);
        theme.rowNormal = new Color(0.0f, 0.0f, 0.0f, 0.0f);
        theme.rowFocused = new Color(0.106f, 0.141f, 0.196f, 0.92f);
        theme.tabActive = new Color(0.086f, 0.118f, 0.169f, 1.0f);
        theme.tabInactive = new Color(0.0f, 0.0f, 0.0f, 0.0f);

        theme.primaryAccent = new Color(0.220f, 0.741f, 0.973f, 1.0f);
        theme.actionAccent = new Color(0.984f, 0.749f, 0.141f, 1.0f);
        theme.actionTextDark = new Color(0.043f, 0.059f, 0.090f, 1.0f);
        theme.successAccent = new Color(0.204f, 0.827f, 0.600f, 1.0f);
        theme.dangerAccent = new Color(0.973f, 0.443f, 0.443f, 1.0f);

        theme.textPrimary = new Color(0.953f, 0.957f, 0.965f, 1.0f);
        theme.textSecondary = new Color(0.612f, 0.639f, 0.686f, 1.0f);
        theme.textMuted = new Color(0.420f, 0.447f, 0.502f, 1.0f);

        theme.primaryFont = font;
        theme.monoFont = font;
        theme.panelSprite = panelSprite;
        theme.panelOutlineSprite = outlineSprite;
        theme.pillSprite = pillSprite;
        theme.circleSprite = circleSprite;
        theme.playerArrowSprite = arrowSprite;
        EditorUtility.SetDirty(theme);
        return theme;
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  3. Reusable Component Prefabs
    // ─────────────────────────────────────────────────────────────────────────

    private static GameObject BuildCardPrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_Card", typeof(RectTransform), typeof(Image));
        var img = root.GetComponent<Image>();
        img.sprite = theme.panelSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.cardBg;
        img.raycastTarget = false;

        GameObject border = CreateChildImage(root.transform, "Outline", theme.panelOutlineSprite, Image.Type.Sliced, theme.borderSubtle, raycast: false);
        Stretch(border.GetComponent<RectTransform>());

        return SavePrefab(root, CardPrefabPath);
    }

    private static GameObject BuildButtonPrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_Button", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UIFocusableItem), typeof(UIButtonWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(100f, 28f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.buttonBg;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;
        btn.navigation = new Navigation { mode = Navigation.Mode.None };

        // Bottom 2px focus/active bar
        GameObject accent = CreateChildImage(root.transform, "AccentBar", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        var accRt = accent.GetComponent<RectTransform>();
        accRt.anchorMin = new Vector2(0f, 0f);
        accRt.anchorMax = new Vector2(1f, 0f);
        accRt.pivot = new Vector2(0.5f, 0f);
        accRt.sizeDelta = new Vector2(-8f, 2f);
        accent.SetActive(false);

        var label = CreateTMP(root.transform, "Label", theme, 12f, TextAlignmentOptions.Center, theme.textPrimary);
        Stretch(label.rectTransform, 6f, 2f, 6f, 2f);
        label.text = "Button";

        var focusable = root.GetComponent<UIFocusableItem>();
        var widget = root.GetComponent<UIButtonWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("label").objectReferenceValue = label;
        so.FindProperty("accentBar").objectReferenceValue = accent.GetComponent<Image>();
        so.FindProperty("focusable").objectReferenceValue = focusable;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, ButtonPrefabPath);
    }

    private static GameObject BuildRowPrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_Row", typeof(RectTransform), typeof(Image), typeof(UIFocusableItem), typeof(UIRowWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(460f, 38f);

        var bg = root.GetComponent<Image>();
        bg.sprite = theme.pillSprite;
        bg.type = Image.Type.Sliced;
        bg.color = theme.rowNormal;
        bg.raycastTarget = true;

        // Left 2.5px focus accent strip
        GameObject focusBarGo = CreateChildImage(root.transform, "FocusBar", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        var fbRt = focusBarGo.GetComponent<RectTransform>();
        fbRt.anchorMin = new Vector2(0f, 0f);
        fbRt.anchorMax = new Vector2(0f, 1f);
        fbRt.pivot = new Vector2(0f, 0.5f);
        fbRt.anchoredPosition = new Vector2(0f, 0f);
        fbRt.sizeDelta = new Vector2(2.5f, -8f);
        var focusBarImg = focusBarGo.GetComponent<Image>();
        focusBarImg.enabled = false;

        // Left label
        var label = CreateTMP(root.transform, "Label", theme, 13.5f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        Stretch(label.rectTransform, 14f, 0f, 190f, 0f);
        label.text = "Option";

        // Status dot (right-aligned for Toggle / Active badge)
        GameObject dotGo = CreateChildImage(root.transform, "StatusDot", theme.circleSprite, Image.Type.Simple, theme.textMuted, raycast: false);
        var dotRt = dotGo.GetComponent<RectTransform>();
        dotRt.anchorMin = new Vector2(1f, 0.5f);
        dotRt.anchorMax = new Vector2(1f, 0.5f);
        dotRt.pivot = new Vector2(1f, 0.5f);
        dotRt.anchoredPosition = new Vector2(-14f, 0f);
        dotRt.sizeDelta = new Vector2(7f, 7f);
        dotGo.SetActive(false);

        // Subtle right hint (keybind or Active badge)
        var hint = CreateTMP(root.transform, "Hint", theme, 11.5f, TextAlignmentOptions.MidlineRight, theme.textMuted);
        var hRt = hint.rectTransform;
        hRt.anchorMin = new Vector2(1f, 0f);
        hRt.anchorMax = new Vector2(1f, 1f);
        hRt.pivot = new Vector2(1f, 0.5f);
        hRt.anchoredPosition = new Vector2(-28f, 0f);
        hRt.sizeDelta = new Vector2(96f, 0f);
        hint.gameObject.SetActive(false);

        // Right value readout
        var valTxt = CreateTMP(root.transform, "Value", theme, 13f, TextAlignmentOptions.MidlineRight, theme.textPrimary);
        var vRt = valTxt.rectTransform;
        vRt.anchorMin = new Vector2(1f, 0f);
        vRt.anchorMax = new Vector2(1f, 1f);
        vRt.pivot = new Vector2(1f, 0.5f);
        vRt.anchoredPosition = new Vector2(-28f, 0f);
        vRt.sizeDelta = new Vector2(130f, 0f);
        valTxt.gameObject.SetActive(false);

        // Choice left/right stepper click targets
        var leftStep = CreateStepButton(root.transform, "LeftStep", theme, "<", new Vector2(-156f, 0f));
        var rightStep = CreateStepButton(root.transform, "RightStep", theme, ">", new Vector2(-8f, 0f));
        leftStep.gameObject.SetActive(false);
        rightStep.gameObject.SetActive(false);

        // Inline Slider Group
        GameObject sliderGroup = new GameObject("SliderGroup", typeof(RectTransform));
        sliderGroup.transform.SetParent(root.transform, false);
        var sgRt = sliderGroup.GetComponent<RectTransform>();
        sgRt.anchorMin = new Vector2(0.38f, 0.5f);
        sgRt.anchorMax = new Vector2(0.76f, 0.5f);
        sgRt.pivot = new Vector2(0.5f, 0.5f);
        sgRt.sizeDelta = new Vector2(0f, 22f);

        GameObject sliderGo = new GameObject("Slider", typeof(RectTransform), typeof(Slider));
        sliderGo.transform.SetParent(sliderGroup.transform, false);
        Stretch(sliderGo.GetComponent<RectTransform>());

        GameObject track = CreateChildImage(sliderGo.transform, "Background", theme.pillSprite, Image.Type.Sliced, theme.inputBg, raycast: true);
        var trackRt = track.GetComponent<RectTransform>();
        trackRt.anchorMin = new Vector2(0f, 0.5f);
        trackRt.anchorMax = new Vector2(1f, 0.5f);
        trackRt.sizeDelta = new Vector2(0f, 4f);

        GameObject fillArea = new GameObject("Fill Area", typeof(RectTransform));
        fillArea.transform.SetParent(sliderGo.transform, false);
        var fillAreaRt = fillArea.GetComponent<RectTransform>();
        fillAreaRt.anchorMin = new Vector2(0f, 0.5f);
        fillAreaRt.anchorMax = new Vector2(1f, 0.5f);
        fillAreaRt.sizeDelta = new Vector2(-10f, 4f);

        GameObject fill = CreateChildImage(fillArea.transform, "Fill", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        Stretch(fill.GetComponent<RectTransform>());

        GameObject handleArea = new GameObject("Handle Slide Area", typeof(RectTransform));
        handleArea.transform.SetParent(sliderGo.transform, false);
        Stretch(handleArea.GetComponent<RectTransform>(), 7f, 0f, 7f, 0f);

        GameObject handle = CreateChildImage(handleArea.transform, "Handle", theme.circleSprite, Image.Type.Simple, theme.textPrimary, raycast: true);
        handle.GetComponent<RectTransform>().sizeDelta = new Vector2(14f, -8f);

        Slider slider = sliderGo.GetComponent<Slider>();
        slider.fillRect = fill.GetComponent<RectTransform>();
        slider.handleRect = handle.GetComponent<RectTransform>();
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.direction = Slider.Direction.LeftToRight;
        slider.navigation = new Navigation { mode = Navigation.Mode.None };
        sliderGroup.SetActive(false);

        var focusable = root.GetComponent<UIFocusableItem>();
        var widget = root.GetComponent<UIRowWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("focusable").objectReferenceValue = focusable;
        so.FindProperty("background").objectReferenceValue = bg;
        so.FindProperty("focusBar").objectReferenceValue = focusBarImg;
        so.FindProperty("labelText").objectReferenceValue = label;
        so.FindProperty("valueText").objectReferenceValue = valTxt;
        so.FindProperty("hintText").objectReferenceValue = hint;
        so.FindProperty("statusDot").objectReferenceValue = dotGo.GetComponent<Image>();
        so.FindProperty("sliderGroup").objectReferenceValue = sliderGroup;
        so.FindProperty("slider").objectReferenceValue = slider;
        so.FindProperty("sliderFill").objectReferenceValue = fill.GetComponent<Image>();
        so.FindProperty("sliderHandle").objectReferenceValue = handle.GetComponent<Image>();
        so.FindProperty("leftStepBtn").objectReferenceValue = leftStep;
        so.FindProperty("rightStepBtn").objectReferenceValue = rightStep;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, RowPrefabPath);
    }

    private static UIButton CreateStepButton(Transform parent, string name, UITheme theme, string glyph, Vector2 pos)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(UIButton));
        go.transform.SetParent(parent, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(1f, 0.5f);
        rt.anchorMax = new Vector2(1f, 0.5f);
        rt.pivot = new Vector2(1f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = new Vector2(22f, 28f);

        var img = go.GetComponent<Image>();
        img.color = Color.clear;
        img.raycastTarget = true;

        var btn = go.GetComponent<UIButton>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        btn.navigation = new Navigation { mode = Navigation.Mode.None };

        var txt = CreateTMP(go.transform, "Glyph", theme, 12f, TextAlignmentOptions.Center, theme.textMuted);
        Stretch(txt.rectTransform);
        txt.text = glyph;

        return btn;
    }

    private static GameObject BuildTabButtonPrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_TabButton", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UITabButtonWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(115f, 32f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.tabInactive;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;
        btn.navigation = new Navigation { mode = Navigation.Mode.None };

        GameObject indicator = CreateChildImage(root.transform, "ActiveIndicator", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        var indRt = indicator.GetComponent<RectTransform>();
        indRt.anchorMin = new Vector2(0f, 0f);
        indRt.anchorMax = new Vector2(1f, 0f);
        indRt.pivot = new Vector2(0.5f, 0f);
        indRt.sizeDelta = new Vector2(-12f, 2f);

        var label = CreateTMP(root.transform, "Label", theme, 13f, TextAlignmentOptions.Center, theme.textMuted);
        Stretch(label.rectTransform, 8f, 2f, 8f, 2f);
        label.text = "Tab";

        var widget = root.GetComponent<UITabButtonWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("activeIndicator").objectReferenceValue = indicator.GetComponent<Image>();
        so.FindProperty("label").objectReferenceValue = label;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, TabButtonPrefabPath);
    }

    private static GameObject BuildItemTilePrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_ItemTile", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UIFocusableItem), typeof(UIItemTileWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(164f, 34f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.buttonBg;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;
        btn.navigation = new Navigation { mode = Navigation.Mode.None };

        GameObject focusOutGo = CreateChildImage(root.transform, "FocusOutline", theme.panelOutlineSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        Stretch(focusOutGo.GetComponent<RectTransform>());
        var focusOutline = focusOutGo.GetComponent<Image>();
        focusOutline.enabled = false;

        GameObject accent = CreateChildImage(root.transform, "AccentBar", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        var accRt = accent.GetComponent<RectTransform>();
        accRt.anchorMin = new Vector2(0f, 0f);
        accRt.anchorMax = new Vector2(0f, 1f);
        accRt.pivot = new Vector2(0f, 0.5f);
        accRt.sizeDelta = new Vector2(2.5f, -6f);

        var nameTxt = CreateTMP(root.transform, "NameText", theme, 12f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        Stretch(nameTxt.rectTransform, 10f, 2f, 38f, 2f);
        nameTxt.text = "Stone";

        var badge = CreateTMP(root.transform, "BadgeText", theme, 10.5f, TextAlignmentOptions.MidlineRight, theme.textMuted);
        var bRt = badge.rectTransform;
        bRt.anchorMin = new Vector2(1f, 0f);
        bRt.anchorMax = new Vector2(1f, 1f);
        bRt.pivot = new Vector2(1f, 0.5f);
        bRt.anchoredPosition = new Vector2(-8f, 0f);
        bRt.sizeDelta = new Vector2(32f, 0f);
        badge.text = "#1";

        var focusable = root.GetComponent<UIFocusableItem>();
        var widget = root.GetComponent<UIItemTileWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("accentBar").objectReferenceValue = accent.GetComponent<Image>();
        so.FindProperty("focusOutline").objectReferenceValue = focusOutline;
        so.FindProperty("badgeText").objectReferenceValue = badge;
        so.FindProperty("nameText").objectReferenceValue = nameTxt;
        so.FindProperty("focusable").objectReferenceValue = focusable;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, ItemTilePrefabPath);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  4. Feature Window Prefabs
    // ─────────────────────────────────────────────────────────────────────────

    private static GameObject BuildQuickMenuPrefab(UITheme theme, GameObject rowPrefab)
    {
        GameObject root = CreateWindowRootObject("UI_QuickMenu", 26000, needsRaycaster: true, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        Stretch(winRoot);

        UIButton scrimBtn = CreateScrimBackdrop(winRoot, theme);

        // Centered Panel
        GameObject panel = CreateModalPanel(winRoot, "QuickMenuPanel", theme, new Vector2(320f, 300f), Vector2.zero);

        var title = CreateTMP(panel.transform, "Title", theme, 15f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        var tRt = title.rectTransform;
        tRt.anchorMin = new Vector2(0f, 1f); tRt.anchorMax = new Vector2(1f, 1f); tRt.pivot = new Vector2(0.5f, 1f);
        tRt.anchoredPosition = new Vector2(0f, -12f); tRt.sizeDelta = new Vector2(-32f, 26f);
        title.text = "<b>MENU</b>";

        CreateHairline(panel.transform, theme, topAnchor: true, yOffset: -44f);

        GameObject rowsParent = CreateVPanel(panel.transform, "Rows", 2f);
        Stretch(rowsParent.GetComponent<RectTransform>(), 8f, 52f, 8f, 38f);

        var resumeRow = SpawnRow(rowPrefab, rowsParent.transform, "ResumeRow");
        var devToolsRow = SpawnRow(rowPrefab, rowsParent.transform, "DevToolsRow");
        var codeEditorRow = SpawnRow(rowPrefab, rowsParent.transform, "CodeEditorRow");
        var minimapRow = SpawnRow(rowPrefab, rowsParent.transform, "MinimapRow");
        var debugHudRow = SpawnRow(rowPrefab, rowsParent.transform, "DebugHudRow");

        CreateHairline(panel.transform, theme, topAnchor: false, yOffset: 30f);

        var footer = CreateTMP(panel.transform, "FooterHint", theme, 10.5f, TextAlignmentOptions.Center, theme.textMuted);
        var fRt = footer.rectTransform;
        fRt.anchorMin = new Vector2(0f, 0f); fRt.anchorMax = new Vector2(1f, 0f); fRt.pivot = new Vector2(0.5f, 0f);
        fRt.anchoredPosition = new Vector2(0f, 6f); fRt.sizeDelta = new Vector2(-24f, 20f);
        footer.text = "Up/Down Navigate   Enter Select   Esc Close";

        var ctrl = root.AddComponent<QuickMenuController>();
        var so = new SerializedObject(ctrl);
        WireWindowBaseProperties(so, "QuickMenu", startsOpen: false, blocksGameplay: true, requiresCursor: true, closeOnEscape: true, sortingOrder: 26000, canvas, group, winRoot);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("backdropCloseBtn").objectReferenceValue = scrimBtn;
        so.FindProperty("resumeRow").objectReferenceValue = resumeRow;
        so.FindProperty("devToolsRow").objectReferenceValue = devToolsRow;
        so.FindProperty("codeEditorRow").objectReferenceValue = codeEditorRow;
        so.FindProperty("minimapRow").objectReferenceValue = minimapRow;
        so.FindProperty("debugHudRow").objectReferenceValue = debugHudRow;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, QuickMenuPrefabPath);
    }

    private static GameObject BuildDebugHudPrefab(UITheme theme, GameObject cardPrefab)
    {
        GameObject root = CreateWindowRootObject("UI_DebugHUD", 30000, needsRaycaster: false, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        Stretch(winRoot);
        group.interactable = false;
        group.blocksRaycasts = false;

        // Top-Left Card
        GameObject leftCard = (GameObject)PrefabUtility.InstantiatePrefab(cardPrefab, winRoot);
        leftCard.name = "LeftDebugCard";
        var lRt = leftCard.GetComponent<RectTransform>();
        lRt.anchorMin = new Vector2(0f, 1f);
        lRt.anchorMax = new Vector2(0f, 1f);
        lRt.pivot = new Vector2(0f, 1f);
        lRt.anchoredPosition = new Vector2(16f, -16f);
        lRt.sizeDelta = new Vector2(390f, 224f);
        leftCard.GetComponent<Image>().color = new Color(0.051f, 0.063f, 0.082f, 0.78f);

        var leftTmp = CreateTMP(leftCard.transform, "LeftText", theme, 12.5f, TextAlignmentOptions.TopLeft, theme.textPrimary);
        leftTmp.textWrappingMode = TextWrappingModes.Normal;
        Stretch(leftTmp.rectTransform, 14f, 12f, 14f, 12f);
        leftTmp.text = "DEBUG";

        // Bottom-Right Card (avoids Top-Right Minimap and Bottom-Center Inventory)
        GameObject rightCard = (GameObject)PrefabUtility.InstantiatePrefab(cardPrefab, winRoot);
        rightCard.name = "RightDebugCard";
        var rRt = rightCard.GetComponent<RectTransform>();
        rRt.anchorMin = new Vector2(1f, 0f);
        rRt.anchorMax = new Vector2(1f, 0f);
        rRt.pivot = new Vector2(1f, 0f);
        rRt.anchoredPosition = new Vector2(-16f, 16f);
        rRt.sizeDelta = new Vector2(310f, 160f);
        rightCard.GetComponent<Image>().color = new Color(0.051f, 0.063f, 0.082f, 0.78f);

        var rightTmp = CreateTMP(rightCard.transform, "RightText", theme, 12.5f, TextAlignmentOptions.TopLeft, theme.textPrimary);
        rightTmp.textWrappingMode = TextWrappingModes.Normal;
        Stretch(rightTmp.rectTransform, 14f, 12f, 14f, 12f);
        rightTmp.text = "TARGET";

        var hud = root.AddComponent<VoxelDebugHUD>();
        var so = new SerializedObject(hud);
        WireWindowBaseProperties(so, "DebugHUD", startsOpen: false, blocksGameplay: false, requiresCursor: false, closeOnEscape: false, sortingOrder: 30000, canvas, group, winRoot);
        so.FindProperty("leftText").objectReferenceValue = leftTmp;
        so.FindProperty("rightText").objectReferenceValue = rightTmp;
        so.FindProperty("refreshInterval").floatValue = 0.2f;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, DebugHudPrefabPath);
    }

    private static GameObject BuildWorldMapPrefab(UITheme theme)
    {
        // Completely non-interactive HUD Minimap anchored Top-Right
        GameObject root = CreateWindowRootObject("UI_WorldMap", 950, needsRaycaster: false, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        group.interactable = false;
        group.blocksRaycasts = false;

        winRoot.anchorMin = new Vector2(1f, 1f);
        winRoot.anchorMax = new Vector2(1f, 1f);
        winRoot.pivot = new Vector2(1f, 1f);
        winRoot.anchoredPosition = new Vector2(-16f, -16f);
        winRoot.sizeDelta = new Vector2(184f, 208f);

        var winImg = winRoot.gameObject.AddComponent<Image>();
        winImg.sprite = theme.panelSprite;
        winImg.type = Image.Type.Sliced;
        winImg.color = theme.windowBg;
        winImg.raycastTarget = false;

        var outline = CreateChildImage(winRoot, "BorderOutline", theme.panelOutlineSprite, Image.Type.Sliced, theme.borderSubtle, raycast: false);
        Stretch(outline.GetComponent<RectTransform>());

        // Square Map Viewport
        GameObject mapFrame = CreateChildImage(winRoot, "MapFrame", theme.panelSprite, Image.Type.Sliced, theme.inputBg, raycast: false);
        var fRt = mapFrame.GetComponent<RectTransform>();
        fRt.anchorMin = new Vector2(0.5f, 1f);
        fRt.anchorMax = new Vector2(0.5f, 1f);
        fRt.pivot = new Vector2(0.5f, 1f);
        fRt.anchoredPosition = new Vector2(0f, -4f);
        fRt.sizeDelta = new Vector2(176f, 176f);

        GameObject mapRawGo = new GameObject("MapRawImage", typeof(RectTransform), typeof(RawImage));
        mapRawGo.transform.SetParent(mapFrame.transform, false);
        Stretch(mapRawGo.GetComponent<RectTransform>(), 2f, 2f, 2f, 2f);
        var rawImg = mapRawGo.GetComponent<RawImage>();
        rawImg.raycastTarget = false;

        // Subtle North Indicator
        var northTxt = CreateTMP(mapFrame.transform, "NorthBadge", theme, 9.5f, TextAlignmentOptions.Top, new Color(0.95f, 0.96f, 0.97f, 0.75f));
        var nRt = northTxt.rectTransform;
        nRt.anchorMin = new Vector2(0.5f, 1f); nRt.anchorMax = new Vector2(0.5f, 1f); nRt.pivot = new Vector2(0.5f, 1f);
        nRt.anchoredPosition = new Vector2(0f, -4f); nRt.sizeDelta = new Vector2(18f, 14f);
        northTxt.text = "<b>N</b>";

        // Player Direction Arrow
        GameObject arrowGo = CreateChildImage(mapFrame.transform, "PlayerArrow", theme.playerArrowSprite, Image.Type.Simple, Color.white, raycast: false);
        var arrowRt = arrowGo.GetComponent<RectTransform>();
        arrowRt.anchorMin = new Vector2(0.5f, 0.5f);
        arrowRt.anchorMax = new Vector2(0.5f, 0.5f);
        arrowRt.sizeDelta = new Vector2(14f, 14f);

        // Compact Footer Strip (Coords + Zone)
        GameObject footer = new GameObject("Footer", typeof(RectTransform));
        footer.transform.SetParent(winRoot, false);
        var footRt = footer.GetComponent<RectTransform>();
        footRt.anchorMin = new Vector2(0f, 0f);
        footRt.anchorMax = new Vector2(1f, 0f);
        footRt.pivot = new Vector2(0.5f, 0f);
        footRt.anchoredPosition = new Vector2(0f, 3f);
        footRt.sizeDelta = new Vector2(-12f, 22f);

        var coordsTxt = CreateTMP(footer.transform, "CoordsLabel", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        Stretch(coordsTxt.rectTransform, 0f, 0f, 92f, 0f);
        coordsTxt.text = "0, 0";

        var zoneTxt = CreateTMP(footer.transform, "ZoneLabel", theme, 10.5f, TextAlignmentOptions.MidlineRight, theme.textSecondary);
        var zRt = zoneTxt.rectTransform;
        zRt.anchorMin = new Vector2(0.45f, 0f);
        zRt.anchorMax = new Vector2(1f, 1f);
        zRt.offsetMin = Vector2.zero;
        zRt.offsetMax = Vector2.zero;
        zoneTxt.text = "Overworld";

        var mapCtrl = root.AddComponent<VoxelMapController>();
        var so = new SerializedObject(mapCtrl);
        WireWindowBaseProperties(so, "WorldMap", startsOpen: false, blocksGameplay: false, requiresCursor: false, closeOnEscape: false, sortingOrder: 950, canvas, group, winRoot);
        so.FindProperty("mapResolution").intValue = 96;
        so.FindProperty("viewRadius").intValue = 48;
        so.FindProperty("minRefreshInterval").floatValue = 0.15f;
        so.FindProperty("mapImage").objectReferenceValue = rawImg;
        so.FindProperty("playerArrow").objectReferenceValue = arrowRt;
        so.FindProperty("coordsText").objectReferenceValue = coordsTxt;
        so.FindProperty("zoneText").objectReferenceValue = zoneTxt;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, WorldMapPrefabPath);
    }

    private static GameObject BuildDevMenuPrefab(
        UITheme theme,
        GameObject buttonPrefab,
        GameObject rowPrefab,
        GameObject tabBtnPrefab,
        GameObject itemTilePrefab)
    {
        GameObject root = CreateWindowRootObject("UI_DevMenu", 27000, needsRaycaster: true, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        Stretch(winRoot);

        UIButton scrimBtn = CreateScrimBackdrop(winRoot, theme);

        // Centered Panel
        GameObject panel = CreateModalPanel(winRoot, "DevMenuPanel", theme, new Vector2(540f, 530f), Vector2.zero);

        // Header Bar (44px)
        GameObject topBar = new GameObject("TopBar", typeof(RectTransform));
        topBar.transform.SetParent(panel.transform, false);
        var topRt = topBar.GetComponent<RectTransform>();
        topRt.anchorMin = new Vector2(0f, 1f); topRt.anchorMax = new Vector2(1f, 1f); topRt.pivot = new Vector2(0.5f, 1f);
        topRt.sizeDelta = new Vector2(0f, 44f);

        var titleTmp = CreateTMP(topBar.transform, "Title", theme, 16f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        var tRt = titleTmp.rectTransform;
        tRt.anchorMin = new Vector2(0f, 0f); tRt.anchorMax = new Vector2(0f, 1f); tRt.pivot = new Vector2(0f, 0.5f);
        tRt.anchoredPosition = new Vector2(18f, 0f); tRt.sizeDelta = new Vector2(150f, 0f);
        titleTmp.text = "<b>Dev Tools</b>";

        // Subtle Fly Badge
        GameObject flyBadgeObj = CreateChildImage(topBar.transform, "FlyBadge", theme.pillSprite, Image.Type.Sliced, new Color(0.204f, 0.827f, 0.600f, 0.16f), raycast: false);
        var fbRt = flyBadgeObj.GetComponent<RectTransform>();
        fbRt.anchorMin = new Vector2(0f, 0.5f); fbRt.anchorMax = new Vector2(0f, 0.5f); fbRt.pivot = new Vector2(0f, 0.5f);
        fbRt.anchoredPosition = new Vector2(114f, 0f); fbRt.sizeDelta = new Vector2(62f, 22f);
        var flyBadgeTxt = CreateTMP(flyBadgeObj.transform, "Text", theme, 11f, TextAlignmentOptions.Center, theme.successAccent);
        Stretch(flyBadgeTxt.rectTransform);
        flyBadgeTxt.text = "Fly On";
        flyBadgeObj.SetActive(false);

        var closeBtn = SpawnButton(buttonPrefab, topBar.transform, "CloseBtn", "x", new Vector2(28f, 26f), theme.buttonBg, theme.textSecondary);
        var clRt = closeBtn.GetComponent<RectTransform>();
        clRt.anchorMin = new Vector2(1f, 0.5f); clRt.anchorMax = new Vector2(1f, 0.5f); clRt.pivot = new Vector2(1f, 0.5f);
        clRt.anchoredPosition = new Vector2(-12f, 0f);

        CreateHairline(panel.transform, theme, topAnchor: true, yOffset: -44f);

        // Tab Bar (40px)
        GameObject tabsBar = CreateHGroup(panel.transform, "TabsBar", 4f);
        var tabsRt = tabsBar.GetComponent<RectTransform>();
        tabsRt.anchorMin = new Vector2(0f, 1f); tabsRt.anchorMax = new Vector2(1f, 1f); tabsRt.pivot = new Vector2(0.5f, 1f);
        tabsRt.anchoredPosition = new Vector2(0f, -48f); tabsRt.sizeDelta = new Vector2(-24f, 34f);

        var tabFlightBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_Flight", "Flight", 126f);
        var tabTeleBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_Teleport", "Teleport", 126f);
        var tabWorldBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_World", "World", 126f);
        var tabItemsBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_Items", "Items", 126f);

        CreateHairline(panel.transform, theme, topAnchor: true, yOffset: -84f);

        // Body Area
        GameObject body = new GameObject("BodyArea", typeof(RectTransform));
        body.transform.SetParent(panel.transform, false);
        Stretch(body.GetComponent<RectTransform>(), 12f, 92f, 12f, 34f);

        GameObject flightPanel = BuildDevFlightPanel(body.transform, theme, rowPrefab, out DevFlightTabView flightView);
        GameObject telePanel = BuildDevTeleportPanel(body.transform, theme, rowPrefab, out DevTeleportTabView teleView);
        GameObject worldPanel = BuildDevWorldPanel(body.transform, theme, rowPrefab, out DevWorldTabView worldView);
        GameObject itemsPanel = BuildDevItemsPanel(body.transform, theme, rowPrefab, itemTilePrefab, out DevItemsTabView itemsView);

        var tabGroup = tabsBar.AddComponent<UITabGroup>();
        var tgSo = new SerializedObject(tabGroup);
        tgSo.FindProperty("theme").objectReferenceValue = theme;
        var btnsProp = tgSo.FindProperty("tabButtons");
        btnsProp.arraySize = 4;
        btnsProp.GetArrayElementAtIndex(0).objectReferenceValue = tabFlightBtn;
        btnsProp.GetArrayElementAtIndex(1).objectReferenceValue = tabTeleBtn;
        btnsProp.GetArrayElementAtIndex(2).objectReferenceValue = tabWorldBtn;
        btnsProp.GetArrayElementAtIndex(3).objectReferenceValue = tabItemsBtn;
        var panelsProp = tgSo.FindProperty("tabPanels");
        panelsProp.arraySize = 4;
        panelsProp.GetArrayElementAtIndex(0).objectReferenceValue = flightPanel;
        panelsProp.GetArrayElementAtIndex(1).objectReferenceValue = telePanel;
        panelsProp.GetArrayElementAtIndex(2).objectReferenceValue = worldPanel;
        panelsProp.GetArrayElementAtIndex(3).objectReferenceValue = itemsPanel;
        tgSo.ApplyModifiedPropertiesWithoutUndo();

        CreateHairline(panel.transform, theme, topAnchor: false, yOffset: 30f);

        // Footer Hint / Status
        var footerTxt = CreateTMP(panel.transform, "FooterText", theme, 11f, TextAlignmentOptions.Center, theme.textMuted);
        var fRt = footerTxt.rectTransform;
        fRt.anchorMin = new Vector2(0f, 0f); fRt.anchorMax = new Vector2(1f, 0f); fRt.pivot = new Vector2(0.5f, 0f);
        fRt.anchoredPosition = new Vector2(0f, 6f); fRt.sizeDelta = new Vector2(-24f, 20f);
        footerTxt.text = "Up/Down Navigate   Left/Right Adjust   Enter Select   Q/E Tabs   Esc Close";

        var devCtrl = root.AddComponent<DevMenuController>();
        var so = new SerializedObject(devCtrl);
        WireWindowBaseProperties(so, "DevMenu", startsOpen: false, blocksGameplay: true, requiresCursor: true, closeOnEscape: true, sortingOrder: 27000, canvas, group, winRoot);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("tabGroup").objectReferenceValue = tabGroup;
        so.FindProperty("backdropCloseBtn").objectReferenceValue = scrimBtn;
        so.FindProperty("flightTab").objectReferenceValue = flightView;
        so.FindProperty("teleportTab").objectReferenceValue = teleView;
        so.FindProperty("worldTab").objectReferenceValue = worldView;
        so.FindProperty("itemsTab").objectReferenceValue = itemsView;
        so.FindProperty("flyBadgeObj").objectReferenceValue = flyBadgeObj;
        so.FindProperty("flyBadgeText").objectReferenceValue = flyBadgeTxt;
        so.FindProperty("footerText").objectReferenceValue = footerTxt;
        so.FindProperty("closeBtn").objectReferenceValue = closeBtn;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, DevMenuPrefabPath);
    }

    private static GameObject BuildDevFlightPanel(Transform parent, UITheme theme, GameObject rowPrefab, out DevFlightTabView view)
    {
        GameObject panel = CreateVPanel(parent, "FlightPanel", 2f);
        view = panel.AddComponent<DevFlightTabView>();

        CreateSectionHeader(panel.transform, theme, "FLIGHT & MOVEMENT");

        var flightRow = SpawnRow(rowPrefab, panel.transform, "FlightRow");
        var speedRow = SpawnRow(rowPrefab, panel.transform, "SpeedRow");
        var boostRow = SpawnRow(rowPrefab, panel.transform, "BoostRow");
        var noClipRow = SpawnRow(rowPrefab, panel.transform, "NoClipRow");
        var flyModeRow = SpawnRow(rowPrefab, panel.transform, "FlyModeRow");

        var hintTxt = CreateTMP(panel.transform, "ControlsHint", theme, 11.5f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        hintTxt.rectTransform.sizeDelta = new Vector2(0f, 34f);
        hintTxt.text = "   Space ascend  ·  Ctrl/C descend  ·  Shift boost  ·  Double-tap Space toggle";

        var so = new SerializedObject(view);
        so.FindProperty("flightRow").objectReferenceValue = flightRow;
        so.FindProperty("speedRow").objectReferenceValue = speedRow;
        so.FindProperty("boostRow").objectReferenceValue = boostRow;
        so.FindProperty("noClipRow").objectReferenceValue = noClipRow;
        so.FindProperty("flyModeRow").objectReferenceValue = flyModeRow;
        so.ApplyModifiedPropertiesWithoutUndo();

        return panel;
    }

    private static GameObject BuildDevTeleportPanel(Transform parent, UITheme theme, GameObject rowPrefab, out DevTeleportTabView view)
    {
        GameObject panel = CreateVPanel(parent, "TeleportPanel", 2f);
        view = panel.AddComponent<DevTeleportTabView>();

        var coordsTxt = CreateTMP(panel.transform, "CoordsReadout", theme, 12.5f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        coordsTxt.rectTransform.sizeDelta = new Vector2(0f, 26f);
        coordsTxt.text = "Pos 0.0, 0.0, 0.0   ·   Chunk 0, 0";

        CreateSectionHeader(panel.transform, theme, "POSITION");
        var safeRow = SpawnRow(rowPrefab, panel.transform, "SafeSurfaceRow");
        var originRow = SpawnRow(rowPrefab, panel.transform, "OriginRow");
        var nudgeRow = SpawnRow(rowPrefab, panel.transform, "NudgeRow");
        var resetVelRow = SpawnRow(rowPrefab, panel.transform, "ResetVelocityRow");

        CreateSectionHeader(panel.transform, theme, "DIMENSIONS");
        var overworldRow = SpawnRow(rowPrefab, panel.transform, "OverworldRow");
        var backroomsRow = SpawnRow(rowPrefab, panel.transform, "BackroomsRow");

        var so = new SerializedObject(view);
        so.FindProperty("coordsReadoutText").objectReferenceValue = coordsTxt;
        so.FindProperty("safeSurfaceRow").objectReferenceValue = safeRow;
        so.FindProperty("originRow").objectReferenceValue = originRow;
        so.FindProperty("nudgeRow").objectReferenceValue = nudgeRow;
        so.FindProperty("resetVelocityRow").objectReferenceValue = resetVelRow;
        so.FindProperty("overworldRow").objectReferenceValue = overworldRow;
        so.FindProperty("backroomsRow").objectReferenceValue = backroomsRow;
        so.ApplyModifiedPropertiesWithoutUndo();

        panel.SetActive(false);
        return panel;
    }

    private static GameObject BuildDevWorldPanel(Transform parent, UITheme theme, GameObject rowPrefab, out DevWorldTabView view)
    {
        GameObject panel = CreateVPanel(parent, "WorldPanel", 1f);
        view = panel.AddComponent<DevWorldTabView>();

        var diagTxt = CreateTMP(panel.transform, "DiagnosticsReadout", theme, 12.5f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        diagTxt.rectTransform.sizeDelta = new Vector2(0f, 24f);
        diagTxt.text = "Seed 0   ·   0 active   ·   0 queued";

        CreateSectionHeader(panel.transform, theme, "WORLD");
        var viewDistRow = SpawnRow(rowPrefab, panel.transform, "ViewDistRow");
        var blockBreakRow = SpawnRow(rowPrefab, panel.transform, "BlockBreakingRow");
        var debugOresRow = SpawnRow(rowPrefab, panel.transform, "DebugOresRow");
        var robotDebugRow = SpawnRow(rowPrefab, panel.transform, "RobotDebugRow");
        var rebuildRow = SpawnRow(rowPrefab, panel.transform, "RebuildChunksRow");

        CreateSectionHeader(panel.transform, theme, "ATMOSPHERE");
        var tempRow = SpawnRow(rowPrefab, panel.transform, "ColorTempRow");
        var lightRow = SpawnRow(rowPrefab, panel.transform, "LightIntensityRow");
        var ambRow = SpawnRow(rowPrefab, panel.transform, "AmbientRow");
        var fogRow = SpawnRow(rowPrefab, panel.transform, "FogDistRow");
        var resetAtmosRow = SpawnRow(rowPrefab, panel.transform, "ResetAtmosRow");

        // Slightly more compact row height (30px) on World panel so all 10 rows + headers fit comfortably without scrolling
        float compactH = 30f;
        SetRowHeight(viewDistRow, compactH);
        SetRowHeight(blockBreakRow, compactH);
        SetRowHeight(debugOresRow, compactH);
        SetRowHeight(robotDebugRow, compactH);
        SetRowHeight(rebuildRow, compactH);
        SetRowHeight(tempRow, compactH);
        SetRowHeight(lightRow, compactH);
        SetRowHeight(ambRow, compactH);
        SetRowHeight(fogRow, compactH);
        SetRowHeight(resetAtmosRow, compactH);

        var so = new SerializedObject(view);
        so.FindProperty("diagnosticsText").objectReferenceValue = diagTxt;
        so.FindProperty("viewDistRow").objectReferenceValue = viewDistRow;
        so.FindProperty("blockBreakingRow").objectReferenceValue = blockBreakRow;
        so.FindProperty("debugOresRow").objectReferenceValue = debugOresRow;
        so.FindProperty("robotDebugRow").objectReferenceValue = robotDebugRow;
        so.FindProperty("rebuildChunksRow").objectReferenceValue = rebuildRow;
        so.FindProperty("colorTempRow").objectReferenceValue = tempRow;
        so.FindProperty("lightIntensityRow").objectReferenceValue = lightRow;
        so.FindProperty("ambientRow").objectReferenceValue = ambRow;
        so.FindProperty("fogDistRow").objectReferenceValue = fogRow;
        so.FindProperty("resetAtmosRow").objectReferenceValue = resetAtmosRow;
        so.ApplyModifiedPropertiesWithoutUndo();

        panel.SetActive(false);
        return panel;
    }

    private static GameObject BuildDevItemsPanel(Transform parent, UITheme theme, GameObject rowPrefab, GameObject itemTilePrefab, out DevItemsTabView view)
    {
        GameObject panel = new GameObject("ItemsPanel", typeof(RectTransform));
        panel.transform.SetParent(parent, false);
        Stretch(panel.GetComponent<RectTransform>());
        view = panel.AddComponent<DevItemsTabView>();

        var categoryRow = SpawnRow(rowPrefab, panel.transform, "CategoryRow");
        var catRt = categoryRow.GetComponent<RectTransform>();
        catRt.anchorMin = new Vector2(0f, 1f); catRt.anchorMax = new Vector2(1f, 1f); catRt.pivot = new Vector2(0.5f, 1f);
        catRt.anchoredPosition = new Vector2(0f, 0f); catRt.sizeDelta = new Vector2(0f, 36f);

        var qtyRow = SpawnRow(rowPrefab, panel.transform, "QtyRow");
        var qtyRt = qtyRow.GetComponent<RectTransform>();
        qtyRt.anchorMin = new Vector2(0f, 1f); qtyRt.anchorMax = new Vector2(1f, 1f); qtyRt.pivot = new Vector2(0.5f, 1f);
        qtyRt.anchoredPosition = new Vector2(0f, -38f); qtyRt.sizeDelta = new Vector2(0f, 36f);

        CreateHairline(panel.transform, theme, topAnchor: true, yOffset: -78f);

        // Scrollable 3-column Grid
        GameObject scrollGo = new GameObject("ItemsScrollView", typeof(RectTransform), typeof(ScrollRect));
        scrollGo.transform.SetParent(panel.transform, false);
        Stretch(scrollGo.GetComponent<RectTransform>(), 0f, 84f, 0f, 0f);
        var scroll = scrollGo.GetComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 28f;

        GameObject vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
        vp.transform.SetParent(scrollGo.transform, false);
        var vpRt = vp.GetComponent<RectTransform>();
        Stretch(vpRt);
        scroll.viewport = vpRt;

        GameObject content = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter));
        content.transform.SetParent(vp.transform, false);
        var contentRt = content.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0f, 1f); contentRt.anchorMax = new Vector2(1f, 1f); contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.sizeDelta = Vector2.zero;
        var grid = content.GetComponent<GridLayoutGroup>();
        grid.cellSize = new Vector2(164f, 34f);
        grid.spacing = new Vector2(6f, 6f);
        grid.padding = new RectOffset(2, 2, 4, 4);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 3;
        var csf = content.GetComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scroll.content = contentRt;

        var so = new SerializedObject(view);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("categoryRow").objectReferenceValue = categoryRow;
        so.FindProperty("qtyRow").objectReferenceValue = qtyRow;
        so.FindProperty("itemsScrollRect").objectReferenceValue = scroll;
        so.FindProperty("itemsGridContainer").objectReferenceValue = content.transform;
        so.FindProperty("itemTilePrefab").objectReferenceValue = itemTilePrefab.GetComponent<UIItemTileWidget>();
        so.ApplyModifiedPropertiesWithoutUndo();

        panel.SetActive(false);
        return panel;
    }

    private static GameObject BuildPythonIdePrefab(UITheme theme, GameObject buttonPrefab)
    {
        GameObject root = CreateWindowRootObject("UI_PythonIDE", 25000, needsRaycaster: true, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        Stretch(winRoot);

        UIButton scrimBtn = CreateScrimBackdrop(winRoot, theme);

        // Centered Panel
        GameObject panel = CreateModalPanel(winRoot, "PythonIDEPanel", theme, new Vector2(640f, 620f), Vector2.zero);

        // Header Bar (42px)
        GameObject topBar = new GameObject("TopBar", typeof(RectTransform));
        topBar.transform.SetParent(panel.transform, false);
        var topRt = topBar.GetComponent<RectTransform>();
        topRt.anchorMin = new Vector2(0f, 1f); topRt.anchorMax = new Vector2(1f, 1f); topRt.pivot = new Vector2(0.5f, 1f);
        topRt.sizeDelta = new Vector2(0f, 42f);

        GameObject dotGo = CreateChildImage(topBar.transform, "StatusDot", theme.circleSprite, Image.Type.Simple, theme.textMuted, raycast: false);
        var dotRt = dotGo.GetComponent<RectTransform>();
        dotRt.anchorMin = new Vector2(0f, 0.5f); dotRt.anchorMax = new Vector2(0f, 0.5f); dotRt.pivot = new Vector2(0f, 0.5f);
        dotRt.anchoredPosition = new Vector2(16f, 0f); dotRt.sizeDelta = new Vector2(8f, 8f);

        var headerTitle = CreateTMP(topBar.transform, "HeaderTitle", theme, 13.5f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        Stretch(headerTitle.rectTransform, 32f, 0f, 260f, 0f);
        headerTitle.text = "main.py  ·  <color=#6B7280>Robot</color>";

        GameObject rightGrp = CreateHGroup(topBar.transform, "ActionButtons", 6f);
        var rRt = rightGrp.GetComponent<RectTransform>();
        rRt.anchorMin = new Vector2(1f, 0.5f); rRt.anchorMax = new Vector2(1f, 0.5f); rRt.pivot = new Vector2(1f, 0.5f);
        rRt.anchoredPosition = new Vector2(-12f, 0f); rRt.sizeDelta = new Vector2(236f, 28f);

        var runBtn = SpawnButton(buttonPrefab, rightGrp.transform, "RunBtn", "<b>Run</b>", new Vector2(56f, 26f), theme.actionAccent, theme.actionTextDark);
        var stopBtn = SpawnButton(buttonPrefab, rightGrp.transform, "StopBtn", "Stop", new Vector2(56f, 26f), theme.buttonBg, theme.textMuted);
        var logBtn = SpawnButton(buttonPrefab, rightGrp.transform, "LogBtn", "Output", new Vector2(68f, 26f), theme.buttonBg, theme.textSecondary);
        var closeBtn = SpawnButton(buttonPrefab, rightGrp.transform, "CloseBtn", "x", new Vector2(28f, 26f), theme.buttonBg, theme.textSecondary);

        CreateHairline(panel.transform, theme, topAnchor: true, yOffset: -42f);

        // Editor Body (above BottomDrawer + 22px footer)
        GameObject editorBody = new GameObject("EditorBody", typeof(RectTransform));
        editorBody.transform.SetParent(panel.transform, false);
        var ebRt = editorBody.GetComponent<RectTransform>();
        Stretch(ebRt, 0f, 43f, 0f, 50f);

        GameObject gutter = CreateChildImage(editorBody.transform, "LineNumbersGutter", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: false);
        var gutRt = gutter.GetComponent<RectTransform>();
        gutRt.anchorMin = new Vector2(0f, 0f); gutRt.anchorMax = new Vector2(0f, 1f); gutRt.pivot = new Vector2(0f, 0.5f);
        gutRt.sizeDelta = new Vector2(42f, 0f);

        var lineNums = CreateTMP(gutter.transform, "LineNumbersText", theme, 14f, TextAlignmentOptions.TopRight, theme.textMuted);
        Stretch(lineNums.rectTransform, 0f, 10f, 8f, 10f);

        GameObject codeInputGo = new GameObject("CodeInputField", typeof(RectTransform), typeof(TMP_InputField), typeof(IDECodeEditor));
        codeInputGo.transform.SetParent(editorBody.transform, false);
        Stretch(codeInputGo.GetComponent<RectTransform>(), 44f, 0f, 6f, 0f);

        GameObject vp = new GameObject("TextArea", typeof(RectTransform), typeof(RectMask2D));
        vp.transform.SetParent(codeInputGo.transform, false);
        var vpRt = vp.GetComponent<RectTransform>();
        Stretch(vpRt, 8f, 10f, 8f, 10f);

        var codeText = CreateTMP(vp.transform, "Text", theme, 14f, TextAlignmentOptions.TopLeft, theme.textPrimary);
        codeText.textWrappingMode = TextWrappingModes.NoWrap;
        Stretch(codeText.rectTransform);

        var inputField = codeInputGo.GetComponent<TMP_InputField>();
        inputField.textViewport = vpRt;
        inputField.textComponent = codeText;
        inputField.lineType = TMP_InputField.LineType.MultiLineNewline;
        inputField.caretColor = theme.primaryAccent;
        inputField.selectionColor = new Color(0.220f, 0.741f, 0.973f, 0.28f);
        inputField.navigation = new Navigation { mode = Navigation.Mode.None };

        var codeEditor = codeInputGo.GetComponent<IDECodeEditor>();
        var ceSo = new SerializedObject(codeEditor);
        ceSo.FindProperty("inputField").objectReferenceValue = inputField;
        ceSo.FindProperty("lineNumbersText").objectReferenceValue = lineNums;
        ceSo.FindProperty("textViewport").objectReferenceValue = vpRt;
        ceSo.ApplyModifiedPropertiesWithoutUndo();

        // Bottom Console Drawer (anchored above 22px footer)
        GameObject bottomDrawer = CreateChildImage(panel.transform, "BottomDrawer", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: true);
        var bdRt = bottomDrawer.GetComponent<RectTransform>();
        bdRt.anchorMin = new Vector2(0f, 0f); bdRt.anchorMax = new Vector2(1f, 0f); bdRt.pivot = new Vector2(0.5f, 0f);
        bdRt.anchoredPosition = new Vector2(0f, 22f);
        bdRt.sizeDelta = new Vector2(0f, 28f);

        GameObject previewBar = new GameObject("PreviewBar", typeof(RectTransform), typeof(Image), typeof(UIButton));
        previewBar.transform.SetParent(bottomDrawer.transform, false);
        Stretch(previewBar.GetComponent<RectTransform>());
        previewBar.GetComponent<Image>().color = Color.clear;
        var previewBtn = previewBar.GetComponent<UIButton>();
        previewBtn.navigation = new Navigation { mode = Navigation.Mode.None };

        var previewTxt = CreateTMP(previewBar.transform, "PreviewText", theme, 11.5f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        Stretch(previewTxt.rectTransform, 14f, 0f, 28f, 0f);
        previewTxt.text = "<color=#6B7280>> Ready</color>";

        var chevronTxt = CreateTMP(previewBar.transform, "Chevron", theme, 10.5f, TextAlignmentOptions.Center, theme.textMuted);
        var chRt = chevronTxt.rectTransform;
        chRt.anchorMin = new Vector2(1f, 0.5f); chRt.anchorMax = new Vector2(1f, 0.5f); chRt.pivot = new Vector2(1f, 0.5f);
        chRt.anchoredPosition = new Vector2(-12f, 0f); chRt.sizeDelta = new Vector2(16f, 16f);
        chevronTxt.text = "^";

        GameObject consoleContent = new GameObject("ConsoleContent", typeof(RectTransform));
        consoleContent.transform.SetParent(bottomDrawer.transform, false);
        Stretch(consoleContent.GetComponent<RectTransform>());
        consoleContent.SetActive(false);

        var outLbl = CreateTMP(consoleContent.transform, "OutputLabel", theme, 10.5f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        var olRt = outLbl.rectTransform;
        olRt.anchorMin = new Vector2(0f, 1f); olRt.anchorMax = new Vector2(0f, 1f); olRt.pivot = new Vector2(0f, 1f);
        olRt.anchoredPosition = new Vector2(14f, -4f); olRt.sizeDelta = new Vector2(80f, 18f);
        outLbl.text = "<b>OUTPUT</b>";

        var clearBtn = SpawnButton(buttonPrefab, consoleContent.transform, "ClearBtn", "Clear", new Vector2(48f, 20f), theme.buttonBg, theme.textSecondary);
        var clRt = clearBtn.GetComponent<RectTransform>();
        clRt.anchorMin = new Vector2(1f, 1f); clRt.anchorMax = new Vector2(1f, 1f); clRt.pivot = new Vector2(1f, 1f);
        clRt.anchoredPosition = new Vector2(-10f, -4f);

        GameObject conScrollGo = new GameObject("ScrollRect", typeof(RectTransform), typeof(ScrollRect), typeof(RectMask2D));
        conScrollGo.transform.SetParent(consoleContent.transform, false);
        Stretch(conScrollGo.GetComponent<RectTransform>(), 14f, 26f, 14f, 4f);
        var conText = CreateTMP(conScrollGo.transform, "ConsoleText", theme, 11.5f, TextAlignmentOptions.TopLeft, theme.textSecondary);
        conText.textWrappingMode = TextWrappingModes.NoWrap;
        Stretch(conText.rectTransform);
        var conScroll = conScrollGo.GetComponent<ScrollRect>();
        conScroll.content = conText.rectTransform;
        conScroll.horizontal = false;
        conScroll.vertical = true;

        var ideConsole = bottomDrawer.AddComponent<IDEConsole>();
        var icSo = new SerializedObject(ideConsole);
        icSo.FindProperty("consolePanel").objectReferenceValue = bottomDrawer;
        icSo.FindProperty("logText").objectReferenceValue = conText;
        icSo.FindProperty("scrollRect").objectReferenceValue = conScroll;
        icSo.ApplyModifiedPropertiesWithoutUndo();

        // Footer Hint Strip (22px at bottom)
        var footerHint = CreateTMP(panel.transform, "FooterHint", theme, 10.5f, TextAlignmentOptions.Center, theme.textMuted);
        var fhRt = footerHint.rectTransform;
        fhRt.anchorMin = new Vector2(0f, 0f); fhRt.anchorMax = new Vector2(1f, 0f); fhRt.pivot = new Vector2(0.5f, 0f);
        fhRt.anchoredPosition = new Vector2(0f, 2f); fhRt.sizeDelta = new Vector2(-24f, 18f);
        footerHint.text = "F5 Run   F6 Stop   Ctrl+S Save   Ctrl+` Output   Esc Action Bar";

        var ideCtrl = root.AddComponent<InGameIDEController>();
        var so = new SerializedObject(ideCtrl);
        WireWindowBaseProperties(so, "PythonIDE", startsOpen: false, blocksGameplay: true, requiresCursor: true, closeOnEscape: true, sortingOrder: 25000, canvas, group, winRoot);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("backdropCloseBtn").objectReferenceValue = scrimBtn;
        so.FindProperty("statusDot").objectReferenceValue = dotGo.GetComponent<Image>();
        so.FindProperty("headerTitleText").objectReferenceValue = headerTitle;
        so.FindProperty("runButton").objectReferenceValue = runBtn;
        so.FindProperty("stopButton").objectReferenceValue = stopBtn;
        so.FindProperty("logButton").objectReferenceValue = logBtn;
        so.FindProperty("closeButton").objectReferenceValue = closeBtn;
        so.FindProperty("editorBodyRect").objectReferenceValue = ebRt;
        so.FindProperty("codeEditor").objectReferenceValue = codeEditor;
        so.FindProperty("console").objectReferenceValue = ideConsole;
        so.FindProperty("codeInputField").objectReferenceValue = inputField;
        so.FindProperty("bottomDrawerRect").objectReferenceValue = bdRt;
        so.FindProperty("previewBarButton").objectReferenceValue = previewBtn;
        so.FindProperty("bottomPreviewText").objectReferenceValue = previewTxt;
        so.FindProperty("drawerChevronText").objectReferenceValue = chevronTxt;
        so.FindProperty("consoleContentPanel").objectReferenceValue = consoleContent;
        so.FindProperty("clearConsoleButton").objectReferenceValue = clearBtn;
        so.FindProperty("footerHintText").objectReferenceValue = footerHint;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, PythonIdePrefabPath);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  5. Master UIRoot Prefab & Scene Wiring
    // ─────────────────────────────────────────────────────────────────────────

    private static GameObject BuildUIRootPrefab(
        UITheme theme,
        GameObject quickMenuPrefab,
        GameObject debugHudPrefab,
        GameObject worldMapPrefab,
        GameObject devMenuPrefab,
        GameObject pythonIdePrefab)
    {
        GameObject root = new GameObject("UIRoot", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(UIManager));
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;

        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        var quickInst = (GameObject)PrefabUtility.InstantiatePrefab(quickMenuPrefab, root.transform);
        var debugInst = (GameObject)PrefabUtility.InstantiatePrefab(debugHudPrefab, root.transform);
        var mapInst = (GameObject)PrefabUtility.InstantiatePrefab(worldMapPrefab, root.transform);
        var devInst = (GameObject)PrefabUtility.InstantiatePrefab(devMenuPrefab, root.transform);
        var ideInst = (GameObject)PrefabUtility.InstantiatePrefab(pythonIdePrefab, root.transform);

        var mgr = root.GetComponent<UIManager>();
        var so = new SerializedObject(mgr);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("quickMenu").objectReferenceValue = quickInst.GetComponent<QuickMenuController>();
        so.FindProperty("debugHud").objectReferenceValue = debugInst.GetComponent<VoxelDebugHUD>();
        so.FindProperty("worldMap").objectReferenceValue = mapInst.GetComponent<VoxelMapController>();
        so.FindProperty("devMenu").objectReferenceValue = devInst.GetComponent<DevMenuController>();
        so.FindProperty("pythonIde").objectReferenceValue = ideInst.GetComponent<InGameIDEController>();

        var winsProp = so.FindProperty("windows");
        winsProp.arraySize = 5;
        winsProp.GetArrayElementAtIndex(0).objectReferenceValue = quickInst.GetComponent<UIWindow>();
        winsProp.GetArrayElementAtIndex(1).objectReferenceValue = debugInst.GetComponent<UIWindow>();
        winsProp.GetArrayElementAtIndex(2).objectReferenceValue = mapInst.GetComponent<UIWindow>();
        winsProp.GetArrayElementAtIndex(3).objectReferenceValue = devInst.GetComponent<UIWindow>();
        winsProp.GetArrayElementAtIndex(4).objectReferenceValue = ideInst.GetComponent<UIWindow>();
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, UIRootPath);
    }

    private static void WireMainScene(GameObject uiRootPrefab)
    {
        if (!File.Exists(MainScenePath)) return;

        Scene previousScene = SceneManager.GetActiveScene();
        bool wasMainLoaded = previousScene.path == MainScenePath;
        Scene scene = wasMainLoaded ? previousScene : EditorSceneManager.OpenScene(MainScenePath, OpenSceneMode.Single);

        // Replace any existing UIRoot cleanly without touching Inventory, Canvas, Crosshair, or LoadingCanvas
        RemoveRootObjectsByName(scene, "IDECanvas");
        RemoveRootObjectsByName(scene, "InGameIDEController");
        RemoveRootObjectsByName(scene, "UIRoot");

        bool hasEventSystem = false;
        foreach (GameObject go in scene.GetRootGameObjects())
        {
            if (go.GetComponentInChildren<EventSystem>(true) != null)
            {
                hasEventSystem = true;
                break;
            }
        }

        if (uiRootPrefab != null)
            PrefabUtility.InstantiatePrefab(uiRootPrefab, scene);

        if (!hasEventSystem)
        {
            var es = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            SceneManager.MoveGameObjectToScene(es, scene);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        if (!wasMainLoaded && !Application.isBatchMode && !string.IsNullOrEmpty(previousScene.path))
            EditorSceneManager.OpenScene(previousScene.path, OpenSceneMode.Single);
    }

    private static void RemoveRootObjectsByName(Scene scene, string targetName)
    {
        var roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i] != null && roots[i].name == targetName)
                UnityEngine.Object.DestroyImmediate(roots[i]);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  6. Verification & Map Benchmark
    // ─────────────────────────────────────────────────────────────────────────

    public static bool VerifyAll(out string report)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== MODULAR UI VERIFICATION REPORT ===");
        bool ok = true;

        string[] requiredAssets =
        {
            SpritesDir + "/UI_PanelRounded.png",
            SpritesDir + "/UI_PanelOutline.png",
            SpritesDir + "/UI_Pill.png",
            SpritesDir + "/UI_Circle.png",
            SpritesDir + "/UI_PlayerArrow.png",
            ThemePath,
            CardPrefabPath, ButtonPrefabPath, RowPrefabPath, TabButtonPrefabPath, ItemTilePrefabPath,
            QuickMenuPrefabPath, DebugHudPrefabPath, WorldMapPrefabPath, DevMenuPrefabPath, PythonIdePrefabPath,
            UIRootPath
        };

        foreach (string path in requiredAssets)
        {
            bool exists = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null;
            if (!exists)
            {
                ok = false;
                sb.AppendLine($"[FAIL] Missing asset: {path}");
            }
        }

        GameObject uiRoot = AssetDatabase.LoadAssetAtPath<GameObject>(UIRootPath);
        if (uiRoot != null)
        {
            var mgr = uiRoot.GetComponent<UIManager>();
            ok &= CheckSerializedNotNull(mgr, "theme", "UIManager.theme", sb);
            ok &= CheckSerializedNotNull(mgr, "quickMenu", "UIManager.quickMenu", sb);
            ok &= CheckSerializedNotNull(mgr, "debugHud", "UIManager.debugHud", sb);
            ok &= CheckSerializedNotNull(mgr, "worldMap", "UIManager.worldMap", sb);
            ok &= CheckSerializedNotNull(mgr, "devMenu", "UIManager.devMenu", sb);
            ok &= CheckSerializedNotNull(mgr, "pythonIde", "UIManager.pythonIde", sb);

            var quick = uiRoot.GetComponentInChildren<QuickMenuController>(true);
            ok &= CheckSerializedNotNull(quick, "resumeRow", "QuickMenuController.resumeRow", sb);
            ok &= CheckSerializedNotNull(quick, "devToolsRow", "QuickMenuController.devToolsRow", sb);
            ok &= CheckSerializedNotNull(quick, "codeEditorRow", "QuickMenuController.codeEditorRow", sb);
            ok &= CheckSerializedNotNull(quick, "minimapRow", "QuickMenuController.minimapRow", sb);
            ok &= CheckSerializedNotNull(quick, "debugHudRow", "QuickMenuController.debugHudRow", sb);

            var hud = uiRoot.GetComponentInChildren<VoxelDebugHUD>(true);
            ok &= CheckSerializedNotNull(hud, "leftText", "VoxelDebugHUD.leftText", sb);
            ok &= CheckSerializedNotNull(hud, "rightText", "VoxelDebugHUD.rightText", sb);
            ok &= CheckNonInteractiveOverlay(hud, expectedStartsOpen: false, checkCloseOnEscape: false, label: "VoxelDebugHUD", sb);

            var map = uiRoot.GetComponentInChildren<VoxelMapController>(true);
            ok &= CheckSerializedNotNull(map, "mapImage", "VoxelMapController.mapImage", sb);
            ok &= CheckSerializedNotNull(map, "playerArrow", "VoxelMapController.playerArrow", sb);
            ok &= CheckSerializedNotNull(map, "coordsText", "VoxelMapController.coordsText", sb);
            ok &= CheckSerializedNotNull(map, "zoneText", "VoxelMapController.zoneText", sb);
            ok &= CheckNonInteractiveOverlay(map, expectedStartsOpen: false, checkCloseOnEscape: true, label: "VoxelMapController", sb);

            var dev = uiRoot.GetComponentInChildren<DevMenuController>(true);
            ok &= CheckSerializedNotNull(dev, "tabGroup", "DevMenuController.tabGroup", sb);
            ok &= CheckSerializedNotNull(dev, "flightTab", "DevMenuController.flightTab", sb);
            ok &= CheckSerializedNotNull(dev, "teleportTab", "DevMenuController.teleportTab", sb);
            ok &= CheckSerializedNotNull(dev, "worldTab", "DevMenuController.worldTab", sb);
            ok &= CheckSerializedNotNull(dev, "itemsTab", "DevMenuController.itemsTab", sb);

            var ide = uiRoot.GetComponentInChildren<InGameIDEController>(true);
            ok &= CheckSerializedNotNull(ide, "codeEditor", "InGameIDEController.codeEditor", sb);
            ok &= CheckSerializedNotNull(ide, "console", "InGameIDEController.console", sb);
            ok &= CheckSerializedNotNull(ide, "runButton", "InGameIDEController.runButton", sb);
            ok &= CheckSerializedNotNull(ide, "stopButton", "InGameIDEController.stopButton", sb);
            ok &= CheckSerializedNotNull(ide, "logButton", "InGameIDEController.logButton", sb);
            ok &= CheckSerializedNotNull(ide, "closeButton", "InGameIDEController.closeButton", sb);

            var hGroups = uiRoot.GetComponentsInChildren<HorizontalLayoutGroup>(true);
            for (int i = 0; i < hGroups.Length; i++)
            {
                if (hGroups[i] != null && hGroups[i].childControlHeight)
                {
                    ok = false;
                    sb.AppendLine($"[FAIL] HorizontalLayoutGroup '{hGroups[i].name}' controls child height (squashes children).");
                }
            }
        }

        // Benchmark BackroomsGenerator.FillMapBuffer on 96x96
        var backGen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        if (backGen != null)
        {
            backGen.Prepare();
            const int res = 96;
            var buf = new Color32[res * res];
            var rooms = new List<BackroomsGenerator.MapSpecialRoomEntry>(16);
            BackroomsZoneProfile[] zGrid = null;
            BackroomsContinentProfile[] cGrid = null;
            bool[] iGrid = null;
            var palette = new BackroomsGenerator.BackroomsMapPalette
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

            var sw = Stopwatch.StartNew();
            backGen.FillMapBuffer(buf, res, -48f, -48f, 96f / res, 12345, in palette, rooms, ref zGrid, ref cGrid, ref iGrid);
            sw.Stop();
            sb.AppendLine($"[PERF] BackroomsGenerator.FillMapBuffer(96x96): {sw.Elapsed.TotalMilliseconds:F2} ms (special rooms in view: {rooms.Count})");
            if (sw.Elapsed.TotalMilliseconds > 50.0)
            {
                ok = false;
                sb.AppendLine("[FAIL] FillMapBuffer(96x96) exceeded 50 ms budget.");
            }
        }

        sb.AppendLine(ok ? "RESULT: ALL UI CHECKS PASSED" : "RESULT: FAILED");
        report = sb.ToString();
        return ok;
    }

    private static bool CheckSerializedNotNull(UnityEngine.Object target, string propName, string label, System.Text.StringBuilder sb)
    {
        if (target == null)
        {
            sb.AppendLine($"[FAIL] Target null for {label}");
            return false;
        }
        var so = new SerializedObject(target);
        var prop = so.FindProperty(propName);
        if (prop == null || prop.objectReferenceValue == null)
        {
            sb.AppendLine($"[FAIL] Missing serialized reference: {label}");
            return false;
        }
        return true;
    }

    private static bool CheckNonInteractiveOverlay(UIWindow win, bool expectedStartsOpen, bool checkCloseOnEscape, string label, System.Text.StringBuilder sb)
    {
        if (win == null) return false;
        bool ok = true;

        if (win.GetComponent<GraphicRaycaster>() != null)
        {
            ok = false;
            sb.AppendLine($"[FAIL] {label} must not have a GraphicRaycaster.");
        }

        var so = new SerializedObject(win);
        if (so.FindProperty("startsOpen").boolValue != expectedStartsOpen)
        {
            ok = false;
            sb.AppendLine($"[FAIL] {label}.startsOpen expected {expectedStartsOpen}.");
        }
        if (so.FindProperty("requiresCursor").boolValue)
        {
            ok = false;
            sb.AppendLine($"[FAIL] {label}.requiresCursor must be false.");
        }
        if (checkCloseOnEscape && so.FindProperty("closeOnEscape").boolValue)
        {
            ok = false;
            sb.AppendLine($"[FAIL] {label}.closeOnEscape must be false.");
        }

        var graphics = win.GetComponentsInChildren<Graphic>(true);
        for (int i = 0; i < graphics.Length; i++)
        {
            if (graphics[i] != null && graphics[i].raycastTarget)
            {
                ok = false;
                sb.AppendLine($"[FAIL] {label} child '{graphics[i].name}' has raycastTarget=true.");
            }
        }

        return ok;
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Helper Builders
    // ─────────────────────────────────────────────────────────────────────────

    private static GameObject CreateWindowRootObject(
        string name, int sortingOrder, bool needsRaycaster,
        out Canvas canvas, out CanvasGroup group, out RectTransform winRoot)
    {
        GameObject root = new GameObject(name, typeof(RectTransform), typeof(Canvas));
        Stretch(root.GetComponent<RectTransform>());

        canvas = root.GetComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = sortingOrder;

        if (needsRaycaster)
            root.AddComponent<GraphicRaycaster>();

        GameObject winGo = new GameObject("WindowRoot", typeof(RectTransform), typeof(CanvasGroup));
        winGo.transform.SetParent(root.transform, false);
        winRoot = winGo.GetComponent<RectTransform>();
        group = winGo.GetComponent<CanvasGroup>();
        return root;
    }

    private static UIButton CreateScrimBackdrop(RectTransform winRoot, UITheme theme)
    {
        GameObject scrim = CreateChildImage(winRoot, "ScrimBackdrop", null, Image.Type.Simple, theme.scrimBg, raycast: true);
        Stretch(scrim.GetComponent<RectTransform>());
        var btn = scrim.AddComponent<UIButton>();
        btn.targetGraphic = scrim.GetComponent<Image>();
        btn.transition = Selectable.Transition.None;
        btn.navigation = new Navigation { mode = Navigation.Mode.None };
        return btn;
    }

    private static GameObject CreateModalPanel(RectTransform parent, string name, UITheme theme, Vector2 size, Vector2 pos)
    {
        GameObject panel = new GameObject(name, typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(parent, false);
        var rt = panel.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = size;
        rt.anchoredPosition = pos;

        var img = panel.GetComponent<Image>();
        img.sprite = theme.panelSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.windowBg;
        img.raycastTarget = true; // Blocks clicks from hitting scrim underneath panel

        var outline = CreateChildImage(panel.transform, "BorderOutline", theme.panelOutlineSprite, Image.Type.Sliced, theme.borderSubtle, raycast: false);
        Stretch(outline.GetComponent<RectTransform>());

        return panel;
    }

    private static void CreateHairline(Transform parent, UITheme theme, bool topAnchor, float yOffset)
    {
        GameObject line = CreateChildImage(parent, "Divider", null, Image.Type.Simple, theme.borderSubtle, raycast: false);
        var rt = line.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, topAnchor ? 1f : 0f);
        rt.anchorMax = new Vector2(1f, topAnchor ? 1f : 0f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(0f, yOffset);
        rt.sizeDelta = new Vector2(-24f, 1f);
    }

    private static void CreateSectionHeader(Transform parent, UITheme theme, string text)
    {
        var tmp = CreateTMP(parent, "Header_" + text, theme, 10.5f, TextAlignmentOptions.BottomLeft, theme.textMuted);
        tmp.rectTransform.sizeDelta = new Vector2(0f, 22f);
        tmp.text = "   " + text;
    }

    private static void SetRowHeight(UIRowWidget row, float height)
    {
        if (row == null) return;
        var rt = row.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(rt.sizeDelta.x, height);
    }

    private static void WireWindowBaseProperties(
        SerializedObject so, string id, bool startsOpen, bool blocksGameplay, bool requiresCursor,
        bool closeOnEscape, int sortingOrder, Canvas canvas, CanvasGroup group, RectTransform winRoot)
    {
        so.FindProperty("windowId").stringValue = id;
        so.FindProperty("startsOpen").boolValue = startsOpen;
        so.FindProperty("blocksGameplayInput").boolValue = blocksGameplay;
        so.FindProperty("requiresCursor").boolValue = requiresCursor;
        so.FindProperty("closeOnEscape").boolValue = closeOnEscape;
        so.FindProperty("baseSortingOrder").intValue = sortingOrder;
        so.FindProperty("windowCanvas").objectReferenceValue = canvas;
        so.FindProperty("canvasGroup").objectReferenceValue = group;
        so.FindProperty("windowRoot").objectReferenceValue = winRoot;
    }

    private static GameObject CreateChildImage(Transform parent, string name, Sprite sprite, Image.Type type, Color color, bool raycast)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
        img.sprite = sprite;
        img.type = type;
        img.color = color;
        img.raycastTarget = raycast;
        return go;
    }

    private static TextMeshProUGUI CreateTMP(Transform parent, string name, UITheme theme, float size, TextAlignmentOptions align, Color color)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        go.transform.SetParent(parent, false);
        var tmp = go.GetComponent<TextMeshProUGUI>();
        tmp.font = theme.primaryFont;
        tmp.fontSize = size;
        tmp.alignment = align;
        tmp.color = color;
        tmp.richText = true;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode = TextOverflowModes.Ellipsis;
        tmp.raycastTarget = false;
        return tmp;
    }

    private static UIButtonWidget SpawnButton(GameObject prefab, Transform parent, string name, string label, Vector2 size, Color bg, Color txtCol)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.name = name;
        go.GetComponent<RectTransform>().sizeDelta = size;
        var widget = go.GetComponent<UIButtonWidget>();
        widget.SetLabel(label);
        widget.SetColors(bg, txtCol);
        return widget;
    }

    private static UIRowWidget SpawnRow(GameObject prefab, Transform parent, string name)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.name = name;
        return go.GetComponent<UIRowWidget>();
    }

    private static UITabButtonWidget SpawnTabButton(GameObject prefab, Transform parent, string name, string label, float width)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.name = name;
        go.GetComponent<RectTransform>().sizeDelta = new Vector2(width, 32f);
        var widget = go.GetComponent<UITabButtonWidget>();
        widget.SetLabel(label);
        return widget;
    }

    private static GameObject CreateVPanel(Transform parent, string name, float spacing)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(VerticalLayoutGroup));
        go.transform.SetParent(parent, false);
        Stretch(go.GetComponent<RectTransform>());
        var vlg = go.GetComponent<VerticalLayoutGroup>();
        vlg.spacing = spacing;
        vlg.childControlWidth = true;
        vlg.childControlHeight = false;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;
        return go;
    }

    private static GameObject CreateHGroup(Transform parent, string name, float spacing, bool expandChildWidth = false)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup));
        go.transform.SetParent(parent, false);
        var hlg = go.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = spacing;
        hlg.childControlWidth = expandChildWidth;
        hlg.childControlHeight = false;
        hlg.childForceExpandWidth = expandChildWidth;
        hlg.childForceExpandHeight = false;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        return go;
    }

    private static GameObject SavePrefab(GameObject root, string path)
    {
        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        return saved;
    }

    private static void Stretch(RectTransform rt, float left = 0f, float top = 0f, float right = 0f, float bottom = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
    }

    private static void EnsureFolder(string assetPath)
    {
        string[] parts = assetPath.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
                AssetDatabase.CreateFolder(current, parts[i]);
            current = next;
        }
    }
}
#endif
