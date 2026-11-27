#if UNITY_EDITOR
using System;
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
/// Generates real Unity UI assets (9-sliced PNG sprites, UITheme asset, reusable widget prefabs,
/// feature window prefabs, and Resources/UI/UIRoot.prefab), wires Main.unity, and verifies
/// both prefab integrity and Backrooms map performance.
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

    private const string ButtonPrefabPath = ComponentsDir + "/UI_Button.prefab";
    private const string TogglePrefabPath = ComponentsDir + "/UI_Toggle.prefab";
    private const string SliderPrefabPath = ComponentsDir + "/UI_Slider.prefab";
    private const string TabButtonPrefabPath = ComponentsDir + "/UI_TabButton.prefab";
    private const string CardPrefabPath = ComponentsDir + "/UI_Card.prefab";
    private const string ItemTilePrefabPath = ComponentsDir + "/UI_ItemTile.prefab";
    private const string ListItemPrefabPath = ComponentsDir + "/UI_ListItem.prefab";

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
            {
                BuildAll(wireMainScene: true);
            }
        };
    }

    [MenuItem("Tools/UI/Build Modular UI Assets & Prefabs")]
    public static void BuildFromMenu()
    {
        BuildAll(wireMainScene: true);
        EditorUtility.DisplayDialog("Modular UI Builder", "All UI sprites, theme, component prefabs, window prefabs, and UIRoot.prefab were built and wired into Main.unity.", "OK");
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

        // 1. Generate 9-sliced PNG sprites
        Sprite panelSprite = CreateRoundedSprite("UI_PanelRounded", 64, 10f, 14, filled: true, borderPx: 0f);
        Sprite outlineSprite = CreateRoundedSprite("UI_PanelOutline", 64, 10f, 14, filled: false, borderPx: 1.5f);
        Sprite pillSprite = CreateRoundedSprite("UI_Pill", 48, 6f, 10, filled: true, borderPx: 0f);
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
        GameObject togglePrefab = BuildTogglePrefab(theme);
        GameObject sliderPrefab = BuildSliderPrefab(theme);
        GameObject tabBtnPrefab = BuildTabButtonPrefab(theme);
        GameObject itemTilePrefab = BuildItemTilePrefab(theme);
        GameObject listItemPrefab = BuildListItemPrefab(theme);

        // 4. Build Feature Window Prefabs
        GameObject debugHudPrefab = BuildDebugHudPrefab(theme, cardPrefab);
        GameObject worldMapPrefab = BuildWorldMapPrefab(theme, buttonPrefab);
        GameObject devMenuPrefab = BuildDevMenuPrefab(theme, cardPrefab, buttonPrefab, togglePrefab, sliderPrefab, tabBtnPrefab, itemTilePrefab);
        GameObject pythonIdePrefab = BuildPythonIdePrefab(theme, buttonPrefab, tabBtnPrefab, listItemPrefab);

        // 5. Build Master UIRoot Prefab
        GameObject uiRootPrefab = BuildUIRootPrefab(theme, debugHudPrefab, worldMapPrefab, devMenuPrefab, pythonIdePrefab);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        if (wireMainScene)
            WireMainScene(uiRootPrefab);

        Debug.Log("[UIPrefabBuilder] Modular UI assets, prefabs, and Main.unity wiring completed.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  1. Procedural Crisp PNG Sprite Generation (Imported as Real Unity Sprites)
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
                    c = distEdge < 2.2f ? new Color(0.08f, 0.08f, 0.10f, 1f) : new Color(0.98f, 0.25f, 0.25f, 1f);
                else if (distEdge < 2.0f)
                    c = new Color(0.08f, 0.08f, 0.10f, Mathf.Clamp01(2.0f - distEdge));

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
        GameObject root = new GameObject("UI_Button", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UIButtonWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(120f, 28f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.buttonBg;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;

        GameObject accent = CreateChildImage(root.transform, "AccentBar", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        var accRt = accent.GetComponent<RectTransform>();
        accRt.anchorMin = new Vector2(0f, 0f);
        accRt.anchorMax = new Vector2(0f, 1f);
        accRt.pivot = new Vector2(0f, 0.5f);
        accRt.sizeDelta = new Vector2(3f, 0f);
        accent.SetActive(false);

        var label = CreateTMP(root.transform, "Label", theme, 11.5f, TextAlignmentOptions.Center, theme.textPrimary);
        Stretch(label.rectTransform, 6f, 2f, 6f, 2f);
        label.text = "Button";

        var widget = root.GetComponent<UIButtonWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("label").objectReferenceValue = label;
        so.FindProperty("accentBar").objectReferenceValue = accent.GetComponent<Image>();
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, ButtonPrefabPath);
    }

    private static GameObject BuildTogglePrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_Toggle", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UIToggleWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(180f, 32f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.buttonBg;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;

        GameObject dot = CreateChildImage(root.transform, "IndicatorDot", theme.circleSprite, Image.Type.Simple, theme.textMuted, raycast: false);
        var dotRt = dot.GetComponent<RectTransform>();
        dotRt.anchorMin = new Vector2(0f, 0.5f);
        dotRt.anchorMax = new Vector2(0f, 0.5f);
        dotRt.pivot = new Vector2(0f, 0.5f);
        dotRt.anchoredPosition = new Vector2(10f, 0f);
        dotRt.sizeDelta = new Vector2(8f, 8f);

        var label = CreateTMP(root.transform, "Label", theme, 11.5f, TextAlignmentOptions.Center, theme.textPrimary);
        Stretch(label.rectTransform, 22f, 2f, 10f, 2f);
        label.text = "Toggle";

        var widget = root.GetComponent<UIToggleWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("indicatorDot").objectReferenceValue = dot.GetComponent<Image>();
        so.FindProperty("label").objectReferenceValue = label;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, TogglePrefabPath);
    }

    private static GameObject BuildSliderPrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_Slider", typeof(RectTransform), typeof(UISliderWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(360f, 44f);

        var title = CreateTMP(root.transform, "Title", theme, 11.5f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        var titleRt = title.rectTransform;
        titleRt.anchorMin = new Vector2(0f, 1f);
        titleRt.anchorMax = new Vector2(0.5f, 1f);
        titleRt.pivot = new Vector2(0f, 1f);
        titleRt.sizeDelta = new Vector2(0f, 18f);
        title.text = "Value";

        var valueTxt = CreateTMP(root.transform, "Value", theme, 11.5f, TextAlignmentOptions.MidlineRight, theme.successAccent);
        var valRt = valueTxt.rectTransform;
        valRt.anchorMin = new Vector2(0.45f, 1f);
        valRt.anchorMax = new Vector2(1f, 1f);
        valRt.pivot = new Vector2(1f, 1f);
        valRt.sizeDelta = new Vector2(0f, 18f);
        valueTxt.text = "16.0";

        GameObject sliderGo = new GameObject("Slider", typeof(RectTransform), typeof(Slider));
        sliderGo.transform.SetParent(root.transform, false);
        var sliderRt = sliderGo.GetComponent<RectTransform>();
        sliderRt.anchorMin = new Vector2(0f, 0f);
        sliderRt.anchorMax = new Vector2(1f, 0f);
        sliderRt.pivot = new Vector2(0.5f, 0f);
        sliderRt.sizeDelta = new Vector2(0f, 20f);

        GameObject track = CreateChildImage(sliderGo.transform, "Background", theme.pillSprite, Image.Type.Sliced, theme.inputBg, raycast: true);
        var trackRt = track.GetComponent<RectTransform>();
        trackRt.anchorMin = new Vector2(0f, 0.5f);
        trackRt.anchorMax = new Vector2(1f, 0.5f);
        trackRt.sizeDelta = new Vector2(0f, 6f);

        GameObject fillArea = new GameObject("Fill Area", typeof(RectTransform));
        fillArea.transform.SetParent(sliderGo.transform, false);
        var fillAreaRt = fillArea.GetComponent<RectTransform>();
        fillAreaRt.anchorMin = new Vector2(0f, 0.5f);
        fillAreaRt.anchorMax = new Vector2(1f, 0.5f);
        fillAreaRt.sizeDelta = new Vector2(-12f, 6f);

        GameObject fill = CreateChildImage(fillArea.transform, "Fill", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        Stretch(fill.GetComponent<RectTransform>());

        GameObject handleArea = new GameObject("Handle Slide Area", typeof(RectTransform));
        handleArea.transform.SetParent(sliderGo.transform, false);
        Stretch(handleArea.GetComponent<RectTransform>(), 8f, 0f, 8f, 0f);

        GameObject handle = CreateChildImage(handleArea.transform, "Handle", theme.circleSprite, Image.Type.Simple, theme.textPrimary, raycast: true);
        handle.GetComponent<RectTransform>().sizeDelta = new Vector2(16f, 16f);

        Slider slider = sliderGo.GetComponent<Slider>();
        slider.fillRect = fill.GetComponent<RectTransform>();
        slider.handleRect = handle.GetComponent<RectTransform>();
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.direction = Slider.Direction.LeftToRight;

        var widget = root.GetComponent<UISliderWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("slider").objectReferenceValue = slider;
        so.FindProperty("titleText").objectReferenceValue = title;
        so.FindProperty("valueText").objectReferenceValue = valueTxt;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, SliderPrefabPath);
    }

    private static GameObject BuildTabButtonPrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_TabButton", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UITabButtonWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(110f, 26f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.tabInactive;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;

        GameObject indicator = CreateChildImage(root.transform, "ActiveIndicator", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        var indRt = indicator.GetComponent<RectTransform>();
        indRt.anchorMin = new Vector2(0f, 0f);
        indRt.anchorMax = new Vector2(1f, 0f);
        indRt.pivot = new Vector2(0.5f, 0f);
        indRt.sizeDelta = new Vector2(-8f, 2f);

        var label = CreateTMP(root.transform, "Label", theme, 11f, TextAlignmentOptions.Center, theme.textMuted);
        Stretch(label.rectTransform, 8f, 2f, 20f, 2f);
        label.text = "Tab";

        GameObject closeGo = new GameObject("CloseBtn", typeof(RectTransform), typeof(Image), typeof(UIButton));
        closeGo.transform.SetParent(root.transform, false);
        var closeRt = closeGo.GetComponent<RectTransform>();
        closeRt.anchorMin = new Vector2(1f, 0.5f);
        closeRt.anchorMax = new Vector2(1f, 0.5f);
        closeRt.pivot = new Vector2(1f, 0.5f);
        closeRt.anchoredPosition = new Vector2(-4f, 0f);
        closeRt.sizeDelta = new Vector2(14f, 14f);
        closeGo.GetComponent<Image>().color = Color.clear;

        var closeTxt = CreateTMP(closeGo.transform, "X", theme, 10f, TextAlignmentOptions.Center, theme.textMuted);
        Stretch(closeTxt.rectTransform);
        closeTxt.text = "x";
        closeGo.SetActive(false);

        var widget = root.GetComponent<UITabButtonWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("activeIndicator").objectReferenceValue = indicator.GetComponent<Image>();
        so.FindProperty("label").objectReferenceValue = label;
        so.FindProperty("closeButton").objectReferenceValue = closeGo.GetComponent<UIButton>();
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, TabButtonPrefabPath);
    }

    private static GameObject BuildItemTilePrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_ItemTile", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UIItemTileWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(166f, 30f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.buttonBg;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;

        GameObject accent = CreateChildImage(root.transform, "AccentBar", theme.pillSprite, Image.Type.Sliced, theme.primaryAccent, raycast: false);
        var accRt = accent.GetComponent<RectTransform>();
        accRt.anchorMin = new Vector2(0f, 0f);
        accRt.anchorMax = new Vector2(0f, 1f);
        accRt.pivot = new Vector2(0f, 0.5f);
        accRt.sizeDelta = new Vector2(3f, -4f);

        var badge = CreateTMP(root.transform, "BadgeText", theme, 9.5f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        var bRt = badge.rectTransform;
        bRt.anchorMin = new Vector2(0f, 0f);
        bRt.anchorMax = new Vector2(0f, 1f);
        bRt.pivot = new Vector2(0f, 0.5f);
        bRt.anchoredPosition = new Vector2(8f, 0f);
        bRt.sizeDelta = new Vector2(32f, 0f);
        badge.text = "#1";

        var nameTxt = CreateTMP(root.transform, "NameText", theme, 10.5f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        Stretch(nameTxt.rectTransform, 40f, 2f, 6f, 2f);
        nameTxt.text = "Stone";

        var widget = root.GetComponent<UIItemTileWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("accentBar").objectReferenceValue = accent.GetComponent<Image>();
        so.FindProperty("badgeText").objectReferenceValue = badge;
        so.FindProperty("nameText").objectReferenceValue = nameTxt;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, ItemTilePrefabPath);
    }

    private static GameObject BuildListItemPrefab(UITheme theme)
    {
        GameObject root = new GameObject("UI_ListItem", typeof(RectTransform), typeof(Image), typeof(UIButton), typeof(UIButtonWidget));
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(150f, 24f);

        var img = root.GetComponent<Image>();
        img.sprite = theme.pillSprite;
        img.type = Image.Type.Sliced;
        img.color = theme.buttonBg;

        var btn = root.GetComponent<UIButton>();
        btn.targetGraphic = img;

        var label = CreateTMP(root.transform, "Label", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        Stretch(label.rectTransform, 8f, 2f, 8f, 2f);
        label.text = "main.py";

        var widget = root.GetComponent<UIButtonWidget>();
        var so = new SerializedObject(widget);
        so.FindProperty("button").objectReferenceValue = btn;
        so.FindProperty("background").objectReferenceValue = img;
        so.FindProperty("label").objectReferenceValue = label;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, ListItemPrefabPath);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  4. Feature Window Prefabs
    // ─────────────────────────────────────────────────────────────────────────

    private static GameObject BuildDebugHudPrefab(UITheme theme, GameObject cardPrefab)
    {
        GameObject root = CreateWindowRootObject("UI_DebugHUD", 30000, needsRaycaster: false, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        Stretch(winRoot);

        // Left Card (Fixed width, zero ContentSizeFitter layout thrash)
        GameObject leftCard = (GameObject)PrefabUtility.InstantiatePrefab(cardPrefab, winRoot);
        leftCard.name = "LeftDebugCard";
        var lRt = leftCard.GetComponent<RectTransform>();
        lRt.anchorMin = new Vector2(0f, 1f);
        lRt.anchorMax = new Vector2(0f, 1f);
        lRt.pivot = new Vector2(0f, 1f);
        lRt.anchoredPosition = new Vector2(14f, -14f);
        lRt.sizeDelta = new Vector2(440f, 275f);
        leftCard.GetComponent<Image>().color = new Color(0.05f, 0.06f, 0.09f, 0.72f);

        var leftTmp = CreateTMP(leftCard.transform, "LeftText", theme, 13.5f, TextAlignmentOptions.TopLeft, theme.textPrimary);
        leftTmp.textWrappingMode = TextWrappingModes.Normal;
        Stretch(leftTmp.rectTransform, 14f, 12f, 14f, 12f);
        leftTmp.text = "Voxel World Debug (F3)";

        // Right Card
        GameObject rightCard = (GameObject)PrefabUtility.InstantiatePrefab(cardPrefab, winRoot);
        rightCard.name = "RightDebugCard";
        var rRt = rightCard.GetComponent<RectTransform>();
        rRt.anchorMin = new Vector2(1f, 1f);
        rRt.anchorMax = new Vector2(1f, 1f);
        rRt.pivot = new Vector2(1f, 1f);
        rRt.anchoredPosition = new Vector2(-14f, -14f);
        rRt.sizeDelta = new Vector2(360f, 220f);
        rightCard.GetComponent<Image>().color = new Color(0.05f, 0.06f, 0.09f, 0.72f);

        var rightTmp = CreateTMP(rightCard.transform, "RightText", theme, 13.5f, TextAlignmentOptions.TopLeft, theme.textPrimary);
        rightTmp.textWrappingMode = TextWrappingModes.Normal;
        Stretch(rightTmp.rectTransform, 14f, 12f, 14f, 12f);
        rightTmp.text = "Targeted Block";

        var hud = root.AddComponent<VoxelDebugHUD>();
        var so = new SerializedObject(hud);
        WireWindowBaseProperties(so, "DebugHUD", startsOpen: true, blocksGameplay: false, requiresCursor: false, closeOnEscape: false, sortingOrder: 30000, canvas, group, winRoot);
        so.FindProperty("leftText").objectReferenceValue = leftTmp;
        so.FindProperty("rightText").objectReferenceValue = rightTmp;
        so.FindProperty("refreshInterval").floatValue = 0.2f;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, DebugHudPrefabPath);
    }

    private static GameObject BuildWorldMapPrefab(UITheme theme, GameObject buttonPrefab)
    {
        GameObject root = CreateWindowRootObject("UI_WorldMap", 950, needsRaycaster: true, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        winRoot.anchorMin = new Vector2(0.5f, 0.5f);
        winRoot.anchorMax = new Vector2(0.5f, 0.5f);
        winRoot.pivot = new Vector2(0.5f, 0.5f);
        winRoot.sizeDelta = new Vector2(460f, 575f);
        winRoot.anchoredPosition = Vector2.zero;

        var winImg = winRoot.gameObject.AddComponent<Image>();
        winImg.sprite = theme.panelSprite;
        winImg.type = Image.Type.Sliced;
        winImg.color = theme.windowBg;

        var outline = CreateChildImage(winRoot, "BorderOutline", theme.panelOutlineSprite, Image.Type.Sliced, theme.primaryAccent * new Color(1f, 1f, 1f, 0.55f), raycast: false);
        Stretch(outline.GetComponent<RectTransform>());

        // Header Bar (Draggable)
        GameObject header = CreateChildImage(winRoot, "HeaderBar", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: true);
        var hRt = header.GetComponent<RectTransform>();
        hRt.anchorMin = new Vector2(0f, 1f);
        hRt.anchorMax = new Vector2(1f, 1f);
        hRt.pivot = new Vector2(0.5f, 1f);
        hRt.sizeDelta = new Vector2(0f, 38f);

        var drag = header.AddComponent<UIDraggableWindow>();
        WireDraggable(drag, winRoot, null);

        var titleTxt = CreateTMP(header.transform, "Title", theme, 14f, TextAlignmentOptions.MidlineLeft, theme.primaryAccent);
        Stretch(titleTxt.rectTransform, 14f, 0f, 44f, 0f);
        titleTxt.text = "<b>WORLD MAP</b>";

        var closeBtn = SpawnButton(buttonPrefab, header.transform, "CloseBtn", "X", new Vector2(24f, 24f), theme.buttonBg, theme.textMuted);
        var cRt = closeBtn.GetComponent<RectTransform>();
        cRt.anchorMin = new Vector2(1f, 0.5f);
        cRt.anchorMax = new Vector2(1f, 0.5f);
        cRt.pivot = new Vector2(1f, 0.5f);
        cRt.anchoredPosition = new Vector2(-10f, 0f);

        // Info Subheaders
        var contTxt = CreateTMP(winRoot, "ContinentLabel", theme, 12f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        var contRt = contTxt.rectTransform;
        contRt.anchorMin = new Vector2(0f, 1f);
        contRt.anchorMax = new Vector2(1f, 1f);
        contRt.pivot = new Vector2(0.5f, 1f);
        contRt.anchoredPosition = new Vector2(0f, -44f);
        contRt.sizeDelta = new Vector2(-28f, 20f);

        var zoneTxt = CreateTMP(winRoot, "ZoneLabel", theme, 11.5f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        var zoneRt = zoneTxt.rectTransform;
        zoneRt.anchorMin = new Vector2(0f, 1f);
        zoneRt.anchorMax = new Vector2(1f, 1f);
        zoneRt.pivot = new Vector2(0.5f, 1f);
        zoneRt.anchoredPosition = new Vector2(0f, -64f);
        zoneRt.sizeDelta = new Vector2(-28f, 20f);

        // Map Viewport Frame
        GameObject frame = CreateChildImage(winRoot, "MapFrame", theme.panelSprite, Image.Type.Sliced, theme.inputBg, raycast: false);
        var fRt = frame.GetComponent<RectTransform>();
        fRt.anchorMin = new Vector2(0.5f, 0.5f);
        fRt.anchorMax = new Vector2(0.5f, 0.5f);
        fRt.pivot = new Vector2(0.5f, 0.5f);
        fRt.anchoredPosition = new Vector2(0f, -6f);
        fRt.sizeDelta = new Vector2(400f, 400f);

        GameObject mapRawGo = new GameObject("MapRawImage", typeof(RectTransform), typeof(RawImage));
        mapRawGo.transform.SetParent(frame.transform, false);
        Stretch(mapRawGo.GetComponent<RectTransform>(), 4f, 4f, 4f, 4f);
        var rawImg = mapRawGo.GetComponent<RawImage>();
        rawImg.raycastTarget = false;

        GameObject arrowGo = CreateChildImage(frame.transform, "PlayerArrow", theme.playerArrowSprite, Image.Type.Simple, Color.white, raycast: false);
        var arrowRt = arrowGo.GetComponent<RectTransform>();
        arrowRt.anchorMin = new Vector2(0.5f, 0.5f);
        arrowRt.anchorMax = new Vector2(0.5f, 0.5f);
        arrowRt.sizeDelta = new Vector2(18f, 18f);

        // Compact Legend Strip
        GameObject legendRow = new GameObject("LegendRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
        legendRow.transform.SetParent(winRoot, false);
        var legRt = legendRow.GetComponent<RectTransform>();
        legRt.anchorMin = new Vector2(0f, 0f);
        legRt.anchorMax = new Vector2(1f, 0f);
        legRt.pivot = new Vector2(0.5f, 0f);
        legRt.anchoredPosition = new Vector2(0f, 44f);
        legRt.sizeDelta = new Vector2(-28f, 18f);
        var legHlg = legendRow.GetComponent<HorizontalLayoutGroup>();
        legHlg.spacing = 10f;
        legHlg.childControlWidth = false;
        legHlg.childControlHeight = true;
        legHlg.childAlignment = TextAnchor.MiddleCenter;

        AddLegendChip(legendRow.transform, theme, new Color32(215, 198, 115, 255), "Floor");
        AddLegendChip(legendRow.transform, theme, new Color32(48, 42, 28, 255), "Wall");
        AddLegendChip(legendRow.transform, theme, new Color32(255, 160, 40, 255), "Door");
        AddLegendChip(legendRow.transform, theme, new Color32(255, 255, 240, 255), "Light");
        AddLegendChip(legendRow.transform, theme, new Color32(95, 190, 205, 255), "Pool/Water");

        // Bottom Footer (Coords + Zoom +/-)
        GameObject footer = new GameObject("Footer", typeof(RectTransform));
        footer.transform.SetParent(winRoot, false);
        var footRt = footer.GetComponent<RectTransform>();
        footRt.anchorMin = new Vector2(0f, 0f);
        footRt.anchorMax = new Vector2(1f, 0f);
        footRt.pivot = new Vector2(0.5f, 0f);
        footRt.anchoredPosition = new Vector2(0f, 10f);
        footRt.sizeDelta = new Vector2(-28f, 28f);

        var coordsTxt = CreateTMP(footer.transform, "CoordsLabel", theme, 11.5f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        Stretch(coordsTxt.rectTransform, 0f, 0f, 200f, 0f);
        coordsTxt.text = "POS: 0, 0, 0";

        var zoomTxt = CreateTMP(footer.transform, "ZoomLabel", theme, 11f, TextAlignmentOptions.MidlineRight, theme.primaryAccent);
        var zRt = zoomTxt.rectTransform;
        zRt.anchorMin = new Vector2(1f, 0f);
        zRt.anchorMax = new Vector2(1f, 1f);
        zRt.pivot = new Vector2(1f, 0.5f);
        zRt.anchoredPosition = new Vector2(-58f, 0f);
        zRt.sizeDelta = new Vector2(130f, 0f);

        var zoomOutBtn = SpawnButton(buttonPrefab, footer.transform, "ZoomOutBtn", "-", new Vector2(24f, 24f), theme.buttonBg, theme.textPrimary);
        var zoRt = zoomOutBtn.GetComponent<RectTransform>();
        zoRt.anchorMin = new Vector2(1f, 0.5f); zoRt.anchorMax = new Vector2(1f, 0.5f); zoRt.pivot = new Vector2(1f, 0.5f);
        zoRt.anchoredPosition = new Vector2(-28f, 0f);

        var zoomInBtn = SpawnButton(buttonPrefab, footer.transform, "ZoomInBtn", "+", new Vector2(24f, 24f), theme.buttonBg, theme.textPrimary);
        var ziRt = zoomInBtn.GetComponent<RectTransform>();
        ziRt.anchorMin = new Vector2(1f, 0.5f); ziRt.anchorMax = new Vector2(1f, 0.5f); ziRt.pivot = new Vector2(1f, 0.5f);
        ziRt.anchoredPosition = new Vector2(0f, 0f);

        var mapCtrl = root.AddComponent<VoxelMapController>();
        WireDraggable(drag, winRoot, mapCtrl);

        var so = new SerializedObject(mapCtrl);
        WireWindowBaseProperties(so, "WorldMap", startsOpen: false, blocksGameplay: false, requiresCursor: false, closeOnEscape: true, sortingOrder: 950, canvas, group, winRoot);
        so.FindProperty("mapResolution").intValue = 128;
        so.FindProperty("viewRadius").intValue = 48;
        so.FindProperty("minRefreshInterval").floatValue = 0.12f;
        so.FindProperty("mapImage").objectReferenceValue = rawImg;
        so.FindProperty("playerArrow").objectReferenceValue = arrowRt;
        so.FindProperty("titleText").objectReferenceValue = titleTxt;
        so.FindProperty("continentText").objectReferenceValue = contTxt;
        so.FindProperty("zoneText").objectReferenceValue = zoneTxt;
        so.FindProperty("coordsText").objectReferenceValue = coordsTxt;
        so.FindProperty("zoomText").objectReferenceValue = zoomTxt;
        so.FindProperty("zoomInButton").objectReferenceValue = zoomInBtn;
        so.FindProperty("zoomOutButton").objectReferenceValue = zoomOutBtn;
        so.FindProperty("closeButton").objectReferenceValue = closeBtn;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, WorldMapPrefabPath);
    }

    private static GameObject BuildDevMenuPrefab(
        UITheme theme,
        GameObject cardPrefab,
        GameObject buttonPrefab,
        GameObject togglePrefab,
        GameObject sliderPrefab,
        GameObject tabBtnPrefab,
        GameObject itemTilePrefab)
    {
        GameObject root = CreateWindowRootObject("UI_DevMenu", 27000, needsRaycaster: true, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        winRoot.anchorMin = new Vector2(0.5f, 0.5f);
        winRoot.anchorMax = new Vector2(0.5f, 0.5f);
        winRoot.pivot = new Vector2(0.5f, 0.5f);
        winRoot.sizeDelta = new Vector2(580f, 540f);
        winRoot.anchoredPosition = new Vector2(0f, 30f);

        var winImg = winRoot.gameObject.AddComponent<Image>();
        winImg.sprite = theme.panelSprite;
        winImg.type = Image.Type.Sliced;
        winImg.color = theme.windowBg;

        var outline = CreateChildImage(winRoot, "BorderOutline", theme.panelOutlineSprite, Image.Type.Sliced, theme.borderSubtle, raycast: false);
        Stretch(outline.GetComponent<RectTransform>());

        // Header Bar
        GameObject topBar = CreateChildImage(winRoot, "TopBar", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: true);
        var topRt = topBar.GetComponent<RectTransform>();
        topRt.anchorMin = new Vector2(0f, 1f); topRt.anchorMax = new Vector2(1f, 1f); topRt.pivot = new Vector2(0.5f, 1f);
        topRt.sizeDelta = new Vector2(0f, 40f);
        var drag = topBar.AddComponent<UIDraggableWindow>();

        var titleTmp = CreateTMP(topBar.transform, "Title", theme, 12.5f, TextAlignmentOptions.MidlineLeft, theme.primaryAccent);
        var tRt = titleTmp.rectTransform;
        tRt.anchorMin = new Vector2(0f, 0f); tRt.anchorMax = new Vector2(0f, 1f); tRt.pivot = new Vector2(0f, 0.5f);
        tRt.anchoredPosition = new Vector2(14f, 0f); tRt.sizeDelta = new Vector2(140f, 0f);
        titleTmp.text = "<b>DEV TOOLS</b>";

        var flyBadge = CreateTMP(topBar.transform, "HeaderFlyBadge", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        var fbRt = flyBadge.rectTransform;
        fbRt.anchorMin = new Vector2(0f, 0f); fbRt.anchorMax = new Vector2(0f, 1f); fbRt.pivot = new Vector2(0f, 0.5f);
        fbRt.anchoredPosition = new Vector2(118f, 0f); fbRt.sizeDelta = new Vector2(90f, 0f);
        flyBadge.text = "[FLY OFF]";

        // Minimized Bar Container (inside TopBar)
        GameObject miniBar = new GameObject("MinimizedBar", typeof(RectTransform));
        miniBar.transform.SetParent(topBar.transform, false);
        Stretch(miniBar.GetComponent<RectTransform>(), 12f, 0f, 64f, 0f);
        miniBar.SetActive(false);

        var miniLabel = CreateTMP(miniBar.transform, "MiniLabel", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        Stretch(miniLabel.rectTransform, 0f, 0f, 60f, 0f);

        var miniFlyBtn = SpawnButton(buttonPrefab, miniBar.transform, "MiniFlyBtn", "FLY", new Vector2(52f, 24f), theme.buttonBg, theme.textMuted);
        var mfRt = miniFlyBtn.GetComponent<RectTransform>();
        mfRt.anchorMin = new Vector2(1f, 0.5f); mfRt.anchorMax = new Vector2(1f, 0.5f); mfRt.pivot = new Vector2(1f, 0.5f);
        mfRt.anchoredPosition = Vector2.zero;

        // Top-right window buttons
        GameObject rightGrp = CreateHGroup(topBar.transform, "WindowButtons", 4f);
        var rgRt = rightGrp.GetComponent<RectTransform>();
        rgRt.anchorMin = new Vector2(1f, 0.5f); rgRt.anchorMax = new Vector2(1f, 0.5f); rgRt.pivot = new Vector2(1f, 0.5f);
        rgRt.anchoredPosition = new Vector2(-10f, 0f); rgRt.sizeDelta = new Vector2(54f, 24f);
        var minBtn = SpawnButton(buttonPrefab, rightGrp.transform, "MinBtn", "_", new Vector2(24f, 24f), theme.buttonBg, theme.textMuted);
        var closeBtn = SpawnButton(buttonPrefab, rightGrp.transform, "CloseBtn", "X", new Vector2(24f, 24f), theme.buttonBg, theme.textMuted);

        // Tab Bar
        GameObject tabsBar = CreateHGroup(winRoot, "TabsBar", 6f);
        var tabsRt = tabsBar.GetComponent<RectTransform>();
        tabsRt.anchorMin = new Vector2(0f, 1f); tabsRt.anchorMax = new Vector2(1f, 1f); tabsRt.pivot = new Vector2(0.5f, 1f);
        tabsRt.anchoredPosition = new Vector2(0f, -42f); tabsRt.sizeDelta = new Vector2(-20f, 30f);

        var tabFlightBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_Flight", "<b>FLIGHT</b>", 118f);
        var tabTeleBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_Teleport", "<b>TELEPORT</b>", 118f);
        var tabWorldBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_World", "<b>WORLD</b>", 118f);
        var tabItemsBtn = SpawnTabButton(tabBtnPrefab, tabsBar.transform, "Tab_Items", "<b>ITEMS</b>", 118f);

        // Body Area
        GameObject body = new GameObject("BodyArea", typeof(RectTransform));
        body.transform.SetParent(winRoot, false);
        Stretch(body.GetComponent<RectTransform>(), 12f, 78f, 12f, 32f);

        // Build 4 Tab Panels
        GameObject flightPanel = BuildDevFlightPanel(body.transform, theme, cardPrefab, buttonPrefab, togglePrefab, sliderPrefab, out DevFlightTabView flightView);
        GameObject telePanel = BuildDevTeleportPanel(body.transform, theme, cardPrefab, buttonPrefab, out DevTeleportTabView teleView);
        GameObject worldPanel = BuildDevWorldPanel(body.transform, theme, cardPrefab, buttonPrefab, togglePrefab, out DevWorldTabView worldView);
        GameObject itemsPanel = BuildDevItemsPanel(body.transform, theme, cardPrefab, buttonPrefab, tabBtnPrefab, itemTilePrefab, out DevItemsTabView itemsView);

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

        // Bottom Status Bar
        GameObject statusBar = CreateChildImage(winRoot, "StatusBar", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: false);
        var sbRt = statusBar.GetComponent<RectTransform>();
        sbRt.anchorMin = new Vector2(0f, 0f); sbRt.anchorMax = new Vector2(1f, 0f); sbRt.pivot = new Vector2(0.5f, 0f);
        sbRt.sizeDelta = new Vector2(0f, 26f);
        var statusTxt = CreateTMP(statusBar.transform, "StatusText", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        Stretch(statusTxt.rectTransform, 12f, 0f, 12f, 0f);
        statusTxt.text = "Ready";

        var devCtrl = root.AddComponent<DevMenuController>();
        WireDraggable(drag, winRoot, devCtrl);

        var so = new SerializedObject(devCtrl);
        WireWindowBaseProperties(so, "DevMenu", startsOpen: false, blocksGameplay: true, requiresCursor: true, closeOnEscape: true, sortingOrder: 27000, canvas, group, winRoot);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("tabGroup").objectReferenceValue = tabGroup;
        so.FindProperty("flightTab").objectReferenceValue = flightView;
        so.FindProperty("teleportTab").objectReferenceValue = teleView;
        so.FindProperty("worldTab").objectReferenceValue = worldView;
        so.FindProperty("itemsTab").objectReferenceValue = itemsView;
        so.FindProperty("tabsContainer").objectReferenceValue = tabsBar;
        so.FindProperty("bodyContainer").objectReferenceValue = body;
        so.FindProperty("statusBar").objectReferenceValue = statusBar;
        so.FindProperty("minimizedBar").objectReferenceValue = miniBar;
        so.FindProperty("headerFlyBadge").objectReferenceValue = flyBadge;
        so.FindProperty("statusBarText").objectReferenceValue = statusTxt;
        so.FindProperty("miniBarLabel").objectReferenceValue = miniLabel;
        so.FindProperty("miniFlyBtn").objectReferenceValue = miniFlyBtn;
        so.FindProperty("minimizeBtn").objectReferenceValue = minBtn;
        so.FindProperty("closeBtn").objectReferenceValue = closeBtn;
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, DevMenuPrefabPath);
    }

    private static GameObject BuildDevFlightPanel(
        Transform parent, UITheme theme, GameObject cardPrefab, GameObject buttonPrefab, GameObject togglePrefab, GameObject sliderPrefab,
        out DevFlightTabView view)
    {
        GameObject panel = CreateVPanel(parent, "FlightPanel", 8f);
        view = panel.AddComponent<DevFlightTabView>();

        // Card 1: Master Toggle
        GameObject c1 = SpawnCard(cardPrefab, panel.transform, "FlightToggleCard", 82f);
        var flyToggle = SpawnToggle(togglePrefab, c1.transform, "FlyToggle", "FLY MODE: DISABLED");
        var ftRt = flyToggle.GetComponent<RectTransform>();
        ftRt.anchorMin = new Vector2(0f, 1f); ftRt.anchorMax = new Vector2(1f, 1f); ftRt.pivot = new Vector2(0.5f, 1f);
        ftRt.anchoredPosition = new Vector2(0f, -10f); ftRt.sizeDelta = new Vector2(-20f, 34f);

        var subTxt = CreateTMP(c1.transform, "Subtext", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        var sRt = subTxt.rectTransform;
        sRt.anchorMin = new Vector2(0f, 0f); sRt.anchorMax = new Vector2(1f, 0f); sRt.pivot = new Vector2(0.5f, 0f);
        sRt.anchoredPosition = new Vector2(0f, 8f); sRt.sizeDelta = new Vector2(-24f, 24f);

        // Card 2: Velocity & Presets
        GameObject c2 = SpawnCard(cardPrefab, panel.transform, "VelocityCard", 146f);
        var sliderRow = CreateHGroup(c2.transform, "SliderRow", 6f);
        var srRt = sliderRow.GetComponent<RectTransform>();
        srRt.anchorMin = new Vector2(0f, 1f); srRt.anchorMax = new Vector2(1f, 1f); srRt.pivot = new Vector2(0.5f, 1f);
        srRt.anchoredPosition = new Vector2(0f, -10f); srRt.sizeDelta = new Vector2(-24f, 46f);

        var m5 = SpawnButton(buttonPrefab, sliderRow.transform, "M5", "-5", new Vector2(34f, 24f), theme.buttonBg, theme.textSecondary);
        var m1 = SpawnButton(buttonPrefab, sliderRow.transform, "M1", "-1", new Vector2(30f, 24f), theme.buttonBg, theme.textSecondary);
        var sliderGo = (GameObject)PrefabUtility.InstantiatePrefab(sliderPrefab, sliderRow.transform);
        sliderGo.GetComponent<RectTransform>().sizeDelta = new Vector2(360f, 44f);
        var sliderWidget = sliderGo.GetComponent<UISliderWidget>();
        sliderWidget.SetTitle("Fly Velocity");
        var p1 = SpawnButton(buttonPrefab, sliderRow.transform, "P1", "+1", new Vector2(30f, 24f), theme.buttonBg, theme.textSecondary);
        var p5 = SpawnButton(buttonPrefab, sliderRow.transform, "P5", "+5", new Vector2(34f, 24f), theme.buttonBg, theme.textSecondary);

        var presetRow = CreateHGroup(c2.transform, "PresetRow", 6f);
        var prRt = presetRow.GetComponent<RectTransform>();
        prRt.anchorMin = new Vector2(0f, 1f); prRt.anchorMax = new Vector2(1f, 1f); prRt.pivot = new Vector2(0.5f, 1f);
        prRt.anchoredPosition = new Vector2(0f, -66f); prRt.sizeDelta = new Vector2(-24f, 28f);
        var pLbl = CreateTMP(presetRow.transform, "Lbl", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        pLbl.rectTransform.sizeDelta = new Vector2(54f, 24f); pLbl.text = "Presets:";
        var sp1 = SpawnButton(buttonPrefab, presetRow.transform, "S5", "Walk (5)", new Vector2(76f, 24f), theme.buttonBg, theme.textSecondary);
        var sp2 = SpawnButton(buttonPrefab, presetRow.transform, "S15", "Normal (15)", new Vector2(88f, 24f), theme.buttonBg, theme.textSecondary);
        var sp3 = SpawnButton(buttonPrefab, presetRow.transform, "S30", "Fast (30)", new Vector2(78f, 24f), theme.buttonBg, theme.textSecondary);
        var sp4 = SpawnButton(buttonPrefab, presetRow.transform, "S50", "Sonic (50)", new Vector2(82f, 24f), theme.buttonBg, theme.textSecondary);
        var sp5 = SpawnButton(buttonPrefab, presetRow.transform, "S80", "Max (80)", new Vector2(76f, 24f), theme.buttonBg, theme.textSecondary);

        var boostRow = CreateHGroup(c2.transform, "BoostRow", 6f);
        var brRt = boostRow.GetComponent<RectTransform>();
        brRt.anchorMin = new Vector2(0f, 1f); brRt.anchorMax = new Vector2(1f, 1f); brRt.pivot = new Vector2(0.5f, 1f);
        brRt.anchoredPosition = new Vector2(0f, -104f); brRt.sizeDelta = new Vector2(-24f, 28f);
        var boostTxt = CreateTMP(boostRow.transform, "BoostTxt", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        boostTxt.rectTransform.sizeDelta = new Vector2(145f, 24f);
        var bp1 = SpawnButton(buttonPrefab, boostRow.transform, "B15", "1.5x", new Vector2(48f, 24f), theme.buttonBg, theme.textSecondary);
        var bp2 = SpawnButton(buttonPrefab, boostRow.transform, "B20", "2.0x", new Vector2(48f, 24f), theme.buttonBg, theme.textSecondary);
        var bp3 = SpawnButton(buttonPrefab, boostRow.transform, "B30", "3.0x", new Vector2(48f, 24f), theme.buttonBg, theme.textSecondary);
        var bp4 = SpawnButton(buttonPrefab, boostRow.transform, "B40", "4.0x", new Vector2(48f, 24f), theme.buttonBg, theme.textSecondary);

        // Card 3: Toggles
        GameObject c3 = SpawnCard(cardPrefab, panel.transform, "ModesCard", 54f);
        var modeRow = CreateHGroup(c3.transform, "ModeRow", 10f, expandChildWidth: true);
        Stretch(modeRow.GetComponent<RectTransform>(), 12f, 10f, 12f, 10f);
        var noClipToggle = SpawnToggle(togglePrefab, modeRow.transform, "NoClipToggle", "NO-CLIP: OFF");
        var camRelToggle = SpawnToggle(togglePrefab, modeRow.transform, "CamRelToggle", "PLANAR FLY: ON");

        // Card 4: Keybindings
        GameObject c4 = SpawnCard(cardPrefab, panel.transform, "ControlsCard", 96f);
        var cheat = CreateTMP(c4.transform, "Cheatsheet", theme, 11f, TextAlignmentOptions.TopLeft, theme.textSecondary);
        cheat.textWrappingMode = TextWrappingModes.Normal;
        Stretch(cheat.rectTransform, 14f, 10f, 14f, 10f);
        cheat.text = "<color=#38BDF8><b>Locomotion Controls</b></color>\n" +
                     "• <b>W/A/S/D</b>: Move  |  <b>Space</b>: Ascend  |  <b>Ctrl/C</b>: Descend\n" +
                     "• <b>Shift</b>: Sprint Boost  |  <color=#FBBF24><b>Double-Tap Space</b>: Toggle Flight</color>";

        var so = new SerializedObject(view);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("flyToggle").objectReferenceValue = flyToggle;
        so.FindProperty("flyStatusSubtext").objectReferenceValue = subTxt;
        so.FindProperty("speedSlider").objectReferenceValue = sliderWidget;
        so.FindProperty("speedMinus5Btn").objectReferenceValue = m5;
        so.FindProperty("speedMinus1Btn").objectReferenceValue = m1;
        so.FindProperty("speedPlus1Btn").objectReferenceValue = p1;
        so.FindProperty("speedPlus5Btn").objectReferenceValue = p5;
        SetWidgetArray(so.FindProperty("speedPresetButtons"), sp1, sp2, sp3, sp4, sp5);
        SetWidgetArray(so.FindProperty("boostPresetButtons"), bp1, bp2, bp3, bp4);
        so.FindProperty("boostReadoutText").objectReferenceValue = boostTxt;
        so.FindProperty("noClipToggle").objectReferenceValue = noClipToggle;
        so.FindProperty("camRelativeToggle").objectReferenceValue = camRelToggle;
        so.ApplyModifiedPropertiesWithoutUndo();

        return panel;
    }

    private static GameObject BuildDevTeleportPanel(Transform parent, UITheme theme, GameObject cardPrefab, GameObject buttonPrefab, out DevTeleportTabView view)
    {
        GameObject panel = CreateVPanel(parent, "TeleportPanel", 8f);
        view = panel.AddComponent<DevTeleportTabView>();

        GameObject c1 = SpawnCard(cardPrefab, panel.transform, "CoordsCard", 64f);
        var coordsTxt = CreateTMP(c1.transform, "CoordsTxt", theme, 11.5f, TextAlignmentOptions.MidlineLeft, theme.textSecondary);
        coordsTxt.textWrappingMode = TextWrappingModes.Normal;
        Stretch(coordsTxt.rectTransform, 14f, 8f, 14f, 8f);

        GameObject c2 = SpawnCard(cardPrefab, panel.transform, "ActionsCard", 116f);
        var lbl2 = CreateCardTitle(c2.transform, theme, "<b>Teleport & Respawn</b>", theme.primaryAccent);
        var r1 = CreateCardRow(c2.transform, "Row1", -36f, 28f);
        var safeBtn = SpawnButton(buttonPrefab, r1.transform, "SafeSurfaceBtn", "Teleport to Safe Surface", new Vector2(240f, 26f), theme.buttonBg, theme.textPrimary);
        var origBtn = SpawnButton(buttonPrefab, r1.transform, "OriginBtn", "Teleport to Origin (0,0)", new Vector2(200f, 26f), theme.buttonBg, theme.textPrimary);

        var r2 = CreateCardRow(c2.transform, "Row2", -72f, 28f);
        var n10Btn = SpawnButton(buttonPrefab, r2.transform, "Nudge10Btn", "Nudge +10m", new Vector2(120f, 26f), theme.buttonBg, theme.textSecondary);
        var n50Btn = SpawnButton(buttonPrefab, r2.transform, "Nudge50Btn", "Nudge +50m", new Vector2(120f, 26f), theme.buttonBg, theme.textSecondary);
        var stopBtn = SpawnButton(buttonPrefab, r2.transform, "StopVelBtn", "Reset Velocity", new Vector2(150f, 26f), theme.buttonBg, theme.textSecondary);

        GameObject c3 = SpawnCard(cardPrefab, panel.transform, "DimensionCard", 84f);
        CreateCardTitle(c3.transform, theme, "<b>Interdimensional Travel</b>", theme.actionAccent);
        var r3 = CreateCardRow(c3.transform, "DimRow", -38f, 28f);
        var owBtn = SpawnButton(buttonPrefab, r3.transform, "OverworldBtn", "Overworld Base", new Vector2(160f, 26f), theme.buttonBg, theme.textPrimary);
        var brBtn = SpawnButton(buttonPrefab, r3.transform, "BackroomsBtn", "Backrooms (L0)", new Vector2(160f, 26f), theme.buttonBg, theme.textPrimary);
        var mapBtn = SpawnButton(buttonPrefab, r3.transform, "MapBtn", "Toggle Map (M)", new Vector2(150f, 26f), theme.buttonBg, theme.primaryAccent);

        var so = new SerializedObject(view);
        so.FindProperty("coordsReadoutText").objectReferenceValue = coordsTxt;
        so.FindProperty("safeSurfaceBtn").objectReferenceValue = safeBtn;
        so.FindProperty("originBtn").objectReferenceValue = origBtn;
        so.FindProperty("nudge10Btn").objectReferenceValue = n10Btn;
        so.FindProperty("nudge50Btn").objectReferenceValue = n50Btn;
        so.FindProperty("resetVelocityBtn").objectReferenceValue = stopBtn;
        so.FindProperty("overworldBtn").objectReferenceValue = owBtn;
        so.FindProperty("backroomsBtn").objectReferenceValue = brBtn;
        so.FindProperty("toggleMapBtn").objectReferenceValue = mapBtn;
        so.ApplyModifiedPropertiesWithoutUndo();

        panel.SetActive(false);
        return panel;
    }

    private static GameObject BuildDevWorldPanel(Transform parent, UITheme theme, GameObject cardPrefab, GameObject buttonPrefab, GameObject togglePrefab, out DevWorldTabView view)
    {
        GameObject panel = CreateVPanel(parent, "WorldPanel", 8f);
        view = panel.AddComponent<DevWorldTabView>();

        GameObject c1 = SpawnCard(cardPrefab, panel.transform, "DiagCard", 118f);
        var diagTxt = CreateTMP(c1.transform, "DiagText", theme, 11f, TextAlignmentOptions.TopLeft, theme.textSecondary);
        diagTxt.textWrappingMode = TextWrappingModes.Normal;
        Stretch(diagTxt.rectTransform, 14f, 8f, 14f, 8f);

        GameObject c2 = SpawnCard(cardPrefab, panel.transform, "CommandsCard", 142f);
        CreateCardTitle(c2.transform, theme, "<b>World & Rendering Commands</b>", theme.primaryAccent);
        var r1 = CreateCardRow(c2.transform, "Row1", -34f, 26f);
        var rebuildBtn = SpawnButton(buttonPrefab, r1.transform, "RebuildBtn", "Rebuild Chunks", new Vector2(160f, 24f), theme.buttonBg, theme.textPrimary);
        var oresBtn = SpawnButton(buttonPrefab, r1.transform, "OresBtn", "Toggle Debug Ores", new Vector2(160f, 24f), theme.buttonBg, theme.textPrimary);
        var vdMinusBtn = SpawnButton(buttonPrefab, r1.transform, "VdMinus", "View -1", new Vector2(85f, 24f), theme.buttonBg, theme.textSecondary);
        var vdPlusBtn = SpawnButton(buttonPrefab, r1.transform, "VdPlus", "View +1", new Vector2(85f, 24f), theme.buttonBg, theme.textSecondary);

        var r2 = CreateCardRow(c2.transform, "Row2", -66f, 26f);
        var hudBtn = SpawnButton(buttonPrefab, r2.transform, "HudBtn", "Toggle F3 HUD", new Vector2(140f, 24f), theme.buttonBg, theme.textSecondary);
        var ideBtn = SpawnButton(buttonPrefab, r2.transform, "IdeBtn", "Toggle Python IDE", new Vector2(150f, 24f), theme.buttonBg, theme.textSecondary);

        var r3 = CreateCardRow(c2.transform, "Row3", -98f, 28f);
        var breakToggle = SpawnToggle(togglePrefab, r3.transform, "BreakToggle", "Block Breaking: ON");
        breakToggle.GetComponent<RectTransform>().sizeDelta = new Vector2(220f, 26f);

        GameObject c3 = SpawnCard(cardPrefab, panel.transform, "AtmosphereCard", 132f);
        var atmosTxt = CreateTMP(c3.transform, "AtmosTxt", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        var atRt = atmosTxt.rectTransform;
        atRt.anchorMin = new Vector2(0f, 1f); atRt.anchorMax = new Vector2(1f, 1f); atRt.pivot = new Vector2(0.5f, 1f);
        atRt.anchoredPosition = new Vector2(0f, -8f); atRt.sizeDelta = new Vector2(-24f, 20f);

        var ar1 = CreateCardRow(c3.transform, "ARow1", -34f, 26f);
        var tCool = SpawnButton(buttonPrefab, ar1.transform, "TCool", "Cool", new Vector2(68f, 24f), theme.buttonBg, theme.textSecondary);
        var tNeut = SpawnButton(buttonPrefab, ar1.transform, "TNeut", "Neutral", new Vector2(74f, 24f), theme.buttonBg, theme.textSecondary);
        var tWarm = SpawnButton(buttonPrefab, ar1.transform, "TWarm", "Warm", new Vector2(68f, 24f), theme.buttonBg, theme.textSecondary);
        var tAmb = SpawnButton(buttonPrefab, ar1.transform, "TAmber", "Amber", new Vector2(68f, 24f), theme.buttonBg, theme.textSecondary);
        var tMin = SpawnButton(buttonPrefab, ar1.transform, "TMin", "Temp -", new Vector2(72f, 24f), theme.buttonBg, theme.textSecondary);
        var tPls = SpawnButton(buttonPrefab, ar1.transform, "TPls", "Temp +", new Vector2(72f, 24f), theme.buttonBg, theme.textSecondary);

        var ar2 = CreateCardRow(c3.transform, "ARow2", -66f, 26f);
        var lMin = SpawnButton(buttonPrefab, ar2.transform, "LMin", "Light -", new Vector2(110f, 24f), theme.buttonBg, theme.textSecondary);
        var lPls = SpawnButton(buttonPrefab, ar2.transform, "LPls", "Light +", new Vector2(110f, 24f), theme.buttonBg, theme.textSecondary);
        var aMin = SpawnButton(buttonPrefab, ar2.transform, "AMin", "Amb -", new Vector2(110f, 24f), theme.buttonBg, theme.textSecondary);
        var aPls = SpawnButton(buttonPrefab, ar2.transform, "APls", "Amb +", new Vector2(110f, 24f), theme.buttonBg, theme.textSecondary);

        var ar3 = CreateCardRow(c3.transform, "ARow3", -98f, 26f);
        var fCls = SpawnButton(buttonPrefab, ar3.transform, "FCls", "Fog Closer", new Vector2(130f, 24f), theme.buttonBg, theme.textSecondary);
        var fFar = SpawnButton(buttonPrefab, ar3.transform, "FFar", "Fog Farther", new Vector2(130f, 24f), theme.buttonBg, theme.textSecondary);
        var rstBtn = SpawnButton(buttonPrefab, ar3.transform, "ResetAtmos", "Reset Defaults", new Vector2(130f, 24f), theme.buttonBg, theme.primaryAccent);

        var so = new SerializedObject(view);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("diagnosticsText").objectReferenceValue = diagTxt;
        so.FindProperty("rebuildChunksBtn").objectReferenceValue = rebuildBtn;
        so.FindProperty("debugOresBtn").objectReferenceValue = oresBtn;
        so.FindProperty("viewDistMinusBtn").objectReferenceValue = vdMinusBtn;
        so.FindProperty("viewDistPlusBtn").objectReferenceValue = vdPlusBtn;
        so.FindProperty("toggleHudBtn").objectReferenceValue = hudBtn;
        so.FindProperty("toggleIdeBtn").objectReferenceValue = ideBtn;
        so.FindProperty("blockBreakingToggle").objectReferenceValue = breakToggle;
        so.FindProperty("atmosphereReadoutText").objectReferenceValue = atmosTxt;
        so.FindProperty("tempCoolBtn").objectReferenceValue = tCool;
        so.FindProperty("tempNeutralBtn").objectReferenceValue = tNeut;
        so.FindProperty("tempWarmBtn").objectReferenceValue = tWarm;
        so.FindProperty("tempAmberBtn").objectReferenceValue = tAmb;
        so.FindProperty("tempMinusBtn").objectReferenceValue = tMin;
        so.FindProperty("tempPlusBtn").objectReferenceValue = tPls;
        so.FindProperty("lightMinusBtn").objectReferenceValue = lMin;
        so.FindProperty("lightPlusBtn").objectReferenceValue = lPls;
        so.FindProperty("ambMinusBtn").objectReferenceValue = aMin;
        so.FindProperty("ambPlusBtn").objectReferenceValue = aPls;
        so.FindProperty("fogCloserBtn").objectReferenceValue = fCls;
        so.FindProperty("fogFartherBtn").objectReferenceValue = fFar;
        so.FindProperty("resetAtmosBtn").objectReferenceValue = rstBtn;
        so.ApplyModifiedPropertiesWithoutUndo();

        panel.SetActive(false);
        return panel;
    }

    private static GameObject BuildDevItemsPanel(
        Transform parent, UITheme theme, GameObject cardPrefab, GameObject buttonPrefab, GameObject tabBtnPrefab, GameObject itemTilePrefab,
        out DevItemsTabView view)
    {
        GameObject panel = CreateVPanel(parent, "ItemsPanel", 8f);
        view = panel.AddComponent<DevItemsTabView>();

        GameObject c1 = SpawnCard(cardPrefab, panel.transform, "ItemsControlsCard", 90f);
        CreateCardTitle(c1.transform, theme, "<b>Item & Block Catalog</b>", theme.primaryAccent);

        var qtyRow = CreateHGroup(c1.transform, "QtyRow", 4f);
        var qrRt = qtyRow.GetComponent<RectTransform>();
        qrRt.anchorMin = new Vector2(1f, 1f); qrRt.anchorMax = new Vector2(1f, 1f); qrRt.pivot = new Vector2(1f, 1f);
        qrRt.anchoredPosition = new Vector2(-12f, -8f); qrRt.sizeDelta = new Vector2(210f, 24f);
        var qLbl = CreateTMP(qtyRow.transform, "QtyLbl", theme, 10.5f, TextAlignmentOptions.MidlineRight, theme.textMuted);
        qLbl.rectTransform.sizeDelta = new Vector2(32f, 22f); qLbl.text = "Qty:";
        var q1 = SpawnButton(buttonPrefab, qtyRow.transform, "Q1", "x1", new Vector2(38f, 22f), theme.buttonBg, theme.textMuted);
        var q16 = SpawnButton(buttonPrefab, qtyRow.transform, "Q16", "x16", new Vector2(38f, 22f), theme.buttonBg, theme.textMuted);
        var q32 = SpawnButton(buttonPrefab, qtyRow.transform, "Q32", "x32", new Vector2(38f, 22f), theme.buttonBg, theme.textMuted);
        var q64 = SpawnButton(buttonPrefab, qtyRow.transform, "Q64", "x64", new Vector2(38f, 22f), theme.buttonBg, theme.textMuted);

        var catRow = CreateCardRow(c1.transform, "CategoryBar", -36f, 24f);
        var feedback = CreateTMP(c1.transform, "Feedback", theme, 10f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        var fRt = feedback.rectTransform;
        fRt.anchorMin = new Vector2(0f, 0f); fRt.anchorMax = new Vector2(1f, 0f); fRt.pivot = new Vector2(0.5f, 0f);
        fRt.anchoredPosition = new Vector2(0f, 6f); fRt.sizeDelta = new Vector2(-24f, 18f);
        feedback.text = "Click an item to grant to inventory.";

        // Scrollable Grid Card
        GameObject c2 = SpawnCard(cardPrefab, panel.transform, "ItemsGridCard", 316f);
        GameObject scrollGo = new GameObject("ItemsScrollView", typeof(RectTransform), typeof(ScrollRect));
        scrollGo.transform.SetParent(c2.transform, false);
        Stretch(scrollGo.GetComponent<RectTransform>(), 8f, 8f, 8f, 8f);
        var scroll = scrollGo.GetComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 25f;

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
        grid.cellSize = new Vector2(168f, 30f);
        grid.spacing = new Vector2(8f, 6f);
        grid.padding = new RectOffset(2, 2, 4, 4);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 3;
        var csf = content.GetComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scroll.content = contentRt;

        var so = new SerializedObject(view);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("categoryContainer").objectReferenceValue = catRow.transform;
        so.FindProperty("categoryButtonPrefab").objectReferenceValue = tabBtnPrefab.GetComponent<UITabButtonWidget>();
        so.FindProperty("itemsGridContainer").objectReferenceValue = content.transform;
        so.FindProperty("itemTilePrefab").objectReferenceValue = itemTilePrefab.GetComponent<UIItemTileWidget>();
        SetWidgetArray(so.FindProperty("qtyButtons"), q1, q16, q32, q64);
        so.FindProperty("feedbackText").objectReferenceValue = feedback;
        so.ApplyModifiedPropertiesWithoutUndo();

        panel.SetActive(false);
        return panel;
    }

    private static GameObject BuildPythonIdePrefab(UITheme theme, GameObject buttonPrefab, GameObject tabBtnPrefab, GameObject listItemPrefab)
    {
        GameObject root = CreateWindowRootObject("UI_PythonIDE", 25000, needsRaycaster: true, out Canvas canvas, out CanvasGroup group, out RectTransform winRoot);
        winRoot.anchorMin = new Vector2(0.5f, 0.5f);
        winRoot.anchorMax = new Vector2(0.5f, 0.5f);
        winRoot.pivot = new Vector2(0.5f, 0.5f);
        winRoot.sizeDelta = new Vector2(560f, 650f);
        winRoot.anchoredPosition = new Vector2(320f, 0f);

        var winImg = winRoot.gameObject.AddComponent<Image>();
        winImg.sprite = theme.panelSprite;
        winImg.type = Image.Type.Sliced;
        winImg.color = theme.windowBg;

        var outline = CreateChildImage(winRoot, "BorderOutline", theme.panelOutlineSprite, Image.Type.Sliced, theme.borderSubtle, raycast: false);
        Stretch(outline.GetComponent<RectTransform>());

        // Header Bar
        GameObject topBar = CreateChildImage(winRoot, "TopBar", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: true);
        var topRt = topBar.GetComponent<RectTransform>();
        topRt.anchorMin = new Vector2(0f, 1f); topRt.anchorMax = new Vector2(1f, 1f); topRt.pivot = new Vector2(0.5f, 1f);
        topRt.sizeDelta = new Vector2(0f, 40f);
        var drag = topBar.AddComponent<UIDraggableWindow>();

        var runBtn = SpawnButton(buttonPrefab, topBar.transform, "RunBtn", "<b>RUN</b>", new Vector2(46f, 26f), theme.actionAccent, theme.actionTextDark);
        var runRt = runBtn.GetComponent<RectTransform>();
        runRt.anchorMin = new Vector2(0f, 0.5f); runRt.anchorMax = new Vector2(0f, 0.5f); runRt.pivot = new Vector2(0f, 0.5f);
        runRt.anchoredPosition = new Vector2(8f, 0f);

        var stopBtn = SpawnButton(buttonPrefab, topBar.transform, "StopBtn", "<b>STOP</b>", new Vector2(46f, 26f), theme.buttonBg, theme.textMuted);
        var stRt = stopBtn.GetComponent<RectTransform>();
        stRt.anchorMin = new Vector2(0f, 0.5f); stRt.anchorMax = new Vector2(0f, 0.5f); stRt.pivot = new Vector2(0f, 0.5f);
        stRt.anchoredPosition = new Vector2(58f, 0f);

        // Tab Bar
        GameObject tabBar = CreateHGroup(topBar.transform, "TabBar", 4f);
        Stretch(tabBar.GetComponent<RectTransform>(), 112f, 4f, 146f, 4f);
        var addTabBtn = SpawnButton(buttonPrefab, tabBar.transform, "AddTabBtn", "+", new Vector2(24f, 24f), theme.buttonBg, theme.textMuted);

        var miniLabel = CreateTMP(topBar.transform, "MiniBarTitle", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textPrimary);
        Stretch(miniLabel.rectTransform, 112f, 0f, 60f, 0f);
        miniLabel.gameObject.SetActive(false);

        // Top-right buttons
        GameObject rightGrp = CreateHGroup(topBar.transform, "RightGroup", 4f);
        var rRt = rightGrp.GetComponent<RectTransform>();
        rRt.anchorMin = new Vector2(1f, 0.5f); rRt.anchorMax = new Vector2(1f, 0.5f); rRt.pivot = new Vector2(1f, 0.5f);
        rRt.anchoredPosition = new Vector2(-8f, 0f); rRt.sizeDelta = new Vector2(134f, 24f);
        var filesBtn = SpawnButton(buttonPrefab, rightGrp.transform, "FilesBtn", "FILES", new Vector2(42f, 24f), theme.buttonBg, theme.textMuted);
        var logBtn = SpawnButton(buttonPrefab, rightGrp.transform, "LogBtn", "LOG", new Vector2(36f, 24f), theme.buttonBg, theme.textMuted);
        var minBtn = SpawnButton(buttonPrefab, rightGrp.transform, "MinBtn", "_", new Vector2(22f, 24f), theme.buttonBg, theme.textMuted);
        var closeBtn = SpawnButton(buttonPrefab, rightGrp.transform, "CloseBtn", "X", new Vector2(22f, 24f), theme.buttonBg, theme.textMuted);

        // Editor Body
        GameObject editorBody = new GameObject("EditorBody", typeof(RectTransform));
        editorBody.transform.SetParent(winRoot, false);
        var ebRt = editorBody.GetComponent<RectTransform>();
        Stretch(ebRt, 0f, 40f, 0f, 28f);

        GameObject gutter = CreateChildImage(editorBody.transform, "LineNumbersGutter", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: false);
        var gutRt = gutter.GetComponent<RectTransform>();
        gutRt.anchorMin = new Vector2(0f, 0f); gutRt.anchorMax = new Vector2(0f, 1f); gutRt.pivot = new Vector2(0f, 0.5f);
        gutRt.sizeDelta = new Vector2(40f, 0f);

        var lineNums = CreateTMP(gutter.transform, "LineNumbersText", theme, 13f, TextAlignmentOptions.TopRight, theme.textMuted);
        Stretch(lineNums.rectTransform, 0f, 8f, 6f, 8f);

        GameObject codeInputGo = new GameObject("CodeInputField", typeof(RectTransform), typeof(TMP_InputField), typeof(IDECodeEditor));
        codeInputGo.transform.SetParent(editorBody.transform, false);
        Stretch(codeInputGo.GetComponent<RectTransform>(), 42f, 0f, 4f, 0f);

        GameObject vp = new GameObject("TextArea", typeof(RectTransform), typeof(RectMask2D));
        vp.transform.SetParent(codeInputGo.transform, false);
        var vpRt = vp.GetComponent<RectTransform>();
        Stretch(vpRt, 6f, 8f, 6f, 8f);

        var codeText = CreateTMP(vp.transform, "Text", theme, 13f, TextAlignmentOptions.TopLeft, theme.textPrimary);
        codeText.textWrappingMode = TextWrappingModes.NoWrap;
        Stretch(codeText.rectTransform);

        var inputField = codeInputGo.GetComponent<TMP_InputField>();
        inputField.textViewport = vpRt;
        inputField.textComponent = codeText;
        inputField.lineType = TMP_InputField.LineType.MultiLineNewline;
        inputField.caretColor = theme.actionAccent;
        inputField.selectionColor = new Color(0.24f, 0.50f, 0.85f, 0.35f);

        var codeEditor = codeInputGo.GetComponent<IDECodeEditor>();
        var ceSo = new SerializedObject(codeEditor);
        ceSo.FindProperty("inputField").objectReferenceValue = inputField;
        ceSo.FindProperty("lineNumbersText").objectReferenceValue = lineNums;
        ceSo.FindProperty("textViewport").objectReferenceValue = vpRt;
        ceSo.ApplyModifiedPropertiesWithoutUndo();

        // Bottom Console Drawer
        GameObject bottomDrawer = CreateChildImage(winRoot, "BottomDrawer", theme.pillSprite, Image.Type.Sliced, theme.headerBg, raycast: true);
        var bdRt = bottomDrawer.GetComponent<RectTransform>();
        bdRt.anchorMin = new Vector2(0f, 0f); bdRt.anchorMax = new Vector2(1f, 0f); bdRt.pivot = new Vector2(0.5f, 0f);
        bdRt.sizeDelta = new Vector2(0f, 28f);

        GameObject previewBar = new GameObject("PreviewBar", typeof(RectTransform), typeof(Image), typeof(UIButton));
        previewBar.transform.SetParent(bottomDrawer.transform, false);
        Stretch(previewBar.GetComponent<RectTransform>());
        previewBar.GetComponent<Image>().color = Color.clear;
        var previewBtn = previewBar.GetComponent<UIButton>();

        var previewTxt = CreateTMP(previewBar.transform, "PreviewText", theme, 11f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        Stretch(previewTxt.rectTransform, 12f, 0f, 28f, 0f);
        previewTxt.text = "<color=#64748B>> Ready</color>";

        var chevronTxt = CreateTMP(previewBar.transform, "Chevron", theme, 10f, TextAlignmentOptions.Center, theme.textMuted);
        var chRt = chevronTxt.rectTransform;
        chRt.anchorMin = new Vector2(1f, 0.5f); chRt.anchorMax = new Vector2(1f, 0.5f); chRt.pivot = new Vector2(1f, 0.5f);
        chRt.anchoredPosition = new Vector2(-10f, 0f); chRt.sizeDelta = new Vector2(16f, 16f);
        chevronTxt.text = "^";

        GameObject consoleContent = new GameObject("ConsoleContent", typeof(RectTransform));
        consoleContent.transform.SetParent(bottomDrawer.transform, false);
        Stretch(consoleContent.GetComponent<RectTransform>());
        consoleContent.SetActive(false);

        var outLbl = CreateTMP(consoleContent.transform, "OutputLabel", theme, 10f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        var olRt = outLbl.rectTransform;
        olRt.anchorMin = new Vector2(0f, 1f); olRt.anchorMax = new Vector2(0f, 1f); olRt.pivot = new Vector2(0f, 1f);
        olRt.anchoredPosition = new Vector2(12f, -4f); olRt.sizeDelta = new Vector2(80f, 18f);
        outLbl.text = "<b>OUTPUT</b>";

        var clearBtn = SpawnButton(buttonPrefab, consoleContent.transform, "ClearBtn", "CLEAR", new Vector2(46f, 18f), theme.buttonBg, theme.textMuted);
        var clRt = clearBtn.GetComponent<RectTransform>();
        clRt.anchorMin = new Vector2(1f, 1f); clRt.anchorMax = new Vector2(1f, 1f); clRt.pivot = new Vector2(1f, 1f);
        clRt.anchoredPosition = new Vector2(-10f, -4f);

        GameObject conScrollGo = new GameObject("ScrollRect", typeof(RectTransform), typeof(ScrollRect), typeof(RectMask2D));
        conScrollGo.transform.SetParent(consoleContent.transform, false);
        Stretch(conScrollGo.GetComponent<RectTransform>(), 12f, 24f, 12f, 4f);
        var conText = CreateTMP(conScrollGo.transform, "ConsoleText", theme, 11f, TextAlignmentOptions.TopLeft, theme.textSecondary);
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

        // Files Popover Drawer
        GameObject filesDrawer = CreateChildImage(winRoot, "FilesDrawer", theme.panelSprite, Image.Type.Sliced, theme.headerBg, raycast: true);
        var fdRt = filesDrawer.GetComponent<RectTransform>();
        fdRt.anchorMin = new Vector2(1f, 1f); fdRt.anchorMax = new Vector2(1f, 1f); fdRt.pivot = new Vector2(1f, 1f);
        fdRt.anchoredPosition = new Vector2(-8f, -44f); fdRt.sizeDelta = new Vector2(170f, 210f);
        var fdOutline = CreateChildImage(filesDrawer.transform, "Border", theme.panelOutlineSprite, Image.Type.Sliced, theme.borderSubtle, raycast: false);
        Stretch(fdOutline.GetComponent<RectTransform>());
        var fdTitle = CreateTMP(filesDrawer.transform, "Title", theme, 10f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        var fdtRt = fdTitle.rectTransform;
        fdtRt.anchorMin = new Vector2(0f, 1f); fdtRt.anchorMax = new Vector2(1f, 1f); fdtRt.pivot = new Vector2(0.5f, 1f);
        fdtRt.anchoredPosition = new Vector2(0f, -6f); fdtRt.sizeDelta = new Vector2(-16f, 18f);
        fdTitle.text = "SAVED SCRIPTS";

        GameObject filesList = CreateVPanel(filesDrawer.transform, "FilesList", 4f);
        Stretch(filesList.GetComponent<RectTransform>(), 8f, 26f, 8f, 8f);
        filesDrawer.SetActive(false);

        var ideCtrl = root.AddComponent<InGameIDEController>();
        WireDraggable(drag, winRoot, ideCtrl);

        var so = new SerializedObject(ideCtrl);
        WireWindowBaseProperties(so, "PythonIDE", startsOpen: false, blocksGameplay: true, requiresCursor: true, closeOnEscape: true, sortingOrder: 25000, canvas, group, winRoot);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("draggableHeader").objectReferenceValue = drag;
        so.FindProperty("runButton").objectReferenceValue = runBtn;
        so.FindProperty("stopButton").objectReferenceValue = stopBtn;
        so.FindProperty("filesButton").objectReferenceValue = filesBtn;
        so.FindProperty("logButton").objectReferenceValue = logBtn;
        so.FindProperty("minimizeButton").objectReferenceValue = minBtn;
        so.FindProperty("closeButton").objectReferenceValue = closeBtn;
        so.FindProperty("addTabButton").objectReferenceValue = addTabBtn;
        so.FindProperty("tabBarContainer").objectReferenceValue = tabBar.transform;
        so.FindProperty("tabButtonPrefab").objectReferenceValue = tabBtnPrefab.GetComponent<UITabButtonWidget>();
        so.FindProperty("miniBarLabel").objectReferenceValue = miniLabel;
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
        so.FindProperty("filesDrawerPanel").objectReferenceValue = filesDrawer;
        so.FindProperty("filesListContainer").objectReferenceValue = filesList.transform;
        so.FindProperty("fileItemPrefab").objectReferenceValue = listItemPrefab.GetComponent<UIButtonWidget>();
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, PythonIdePrefabPath);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  5. Master UIRoot Prefab & Scene Wiring
    // ─────────────────────────────────────────────────────────────────────────

    private static GameObject BuildUIRootPrefab(
        UITheme theme,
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

        var debugInst = (GameObject)PrefabUtility.InstantiatePrefab(debugHudPrefab, root.transform);
        var mapInst = (GameObject)PrefabUtility.InstantiatePrefab(worldMapPrefab, root.transform);
        var devInst = (GameObject)PrefabUtility.InstantiatePrefab(devMenuPrefab, root.transform);
        var ideInst = (GameObject)PrefabUtility.InstantiatePrefab(pythonIdePrefab, root.transform);

        var mgr = root.GetComponent<UIManager>();
        var so = new SerializedObject(mgr);
        so.FindProperty("theme").objectReferenceValue = theme;
        so.FindProperty("debugHud").objectReferenceValue = debugInst.GetComponent<VoxelDebugHUD>();
        so.FindProperty("worldMap").objectReferenceValue = mapInst.GetComponent<VoxelMapController>();
        so.FindProperty("devMenu").objectReferenceValue = devInst.GetComponent<DevMenuController>();
        so.FindProperty("pythonIde").objectReferenceValue = ideInst.GetComponent<InGameIDEController>();

        var winsProp = so.FindProperty("windows");
        winsProp.arraySize = 4;
        winsProp.GetArrayElementAtIndex(0).objectReferenceValue = debugInst.GetComponent<UIWindow>();
        winsProp.GetArrayElementAtIndex(1).objectReferenceValue = mapInst.GetComponent<UIWindow>();
        winsProp.GetArrayElementAtIndex(2).objectReferenceValue = devInst.GetComponent<UIWindow>();
        winsProp.GetArrayElementAtIndex(3).objectReferenceValue = ideInst.GetComponent<UIWindow>();
        so.ApplyModifiedPropertiesWithoutUndo();

        return SavePrefab(root, UIRootPath);
    }

    private static void WireMainScene(GameObject uiRootPrefab)
    {
        if (!File.Exists(MainScenePath)) return;

        Scene previousScene = SceneManager.GetActiveScene();
        bool wasMainLoaded = previousScene.path == MainScenePath;
        Scene scene = wasMainLoaded ? previousScene : EditorSceneManager.OpenScene(MainScenePath, OpenSceneMode.Single);

        // Remove obsolete hardcoded IDE scene objects without touching Inventory or LoadingCanvas
        RemoveRootObjectsByName(scene, "IDECanvas");
        RemoveRootObjectsByName(scene, "InGameIDEController");

        bool hasUIRoot = false;
        bool hasEventSystem = false;
        foreach (GameObject go in scene.GetRootGameObjects())
        {
            if (go.GetComponentInChildren<UIManager>(true) != null) hasUIRoot = true;
            if (go.GetComponentInChildren<EventSystem>(true) != null) hasEventSystem = true;
        }

        if (!hasUIRoot && uiRootPrefab != null)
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
            CardPrefabPath, ButtonPrefabPath, TogglePrefabPath, SliderPrefabPath, TabButtonPrefabPath, ItemTilePrefabPath, ListItemPrefabPath,
            DebugHudPrefabPath, WorldMapPrefabPath, DevMenuPrefabPath, PythonIdePrefabPath,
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
            ok &= CheckSerializedNotNull(mgr, "debugHud", "UIManager.debugHud", sb);
            ok &= CheckSerializedNotNull(mgr, "worldMap", "UIManager.worldMap", sb);
            ok &= CheckSerializedNotNull(mgr, "devMenu", "UIManager.devMenu", sb);
            ok &= CheckSerializedNotNull(mgr, "pythonIde", "UIManager.pythonIde", sb);

            var hud = uiRoot.GetComponentInChildren<VoxelDebugHUD>(true);
            ok &= CheckSerializedNotNull(hud, "leftText", "VoxelDebugHUD.leftText", sb);
            ok &= CheckSerializedNotNull(hud, "rightText", "VoxelDebugHUD.rightText", sb);

            var map = uiRoot.GetComponentInChildren<VoxelMapController>(true);
            ok &= CheckSerializedNotNull(map, "mapImage", "VoxelMapController.mapImage", sb);
            ok &= CheckSerializedNotNull(map, "playerArrow", "VoxelMapController.playerArrow", sb);

            var dev = uiRoot.GetComponentInChildren<DevMenuController>(true);
            ok &= CheckSerializedNotNull(dev, "tabGroup", "DevMenuController.tabGroup", sb);
            ok &= CheckSerializedNotNull(dev, "flightTab", "DevMenuController.flightTab", sb);
            ok &= CheckSerializedNotNull(dev, "itemsTab", "DevMenuController.itemsTab", sb);

            var ide = uiRoot.GetComponentInChildren<InGameIDEController>(true);
            ok &= CheckSerializedNotNull(ide, "codeEditor", "InGameIDEController.codeEditor", sb);
            ok &= CheckSerializedNotNull(ide, "console", "InGameIDEController.console", sb);
            ok &= CheckSerializedNotNull(ide, "tabButtonPrefab", "InGameIDEController.tabButtonPrefab", sb);
        }

        // Benchmark BackroomsGenerator.FillMapBuffer on 128x128
        var backGen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        if (backGen != null)
        {
            backGen.Prepare();
            var buf = new Color32[128 * 128];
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
            backGen.FillMapBuffer(buf, 128, -48f, -48f, 96f / 128f, 12345, in palette, rooms, ref zGrid, ref cGrid, ref iGrid);
            sw.Stop();
            sb.AppendLine($"[PERF] BackroomsGenerator.FillMapBuffer(128x128): {sw.Elapsed.TotalMilliseconds:F2} ms (special rooms in view: {rooms.Count})");
            if (sw.Elapsed.TotalMilliseconds > 80.0)
            {
                ok = false;
                sb.AppendLine("[FAIL] FillMapBuffer exceeded 80 ms budget.");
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

    private static void WireDraggable(UIDraggableWindow drag, RectTransform target, UIWindow owner)
    {
        var so = new SerializedObject(drag);
        so.FindProperty("targetWindow").objectReferenceValue = target;
        so.FindProperty("ownerWindow").objectReferenceValue = owner;
        so.FindProperty("clampToParent").boolValue = true;
        so.ApplyModifiedPropertiesWithoutUndo();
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

    private static UIToggleWidget SpawnToggle(GameObject prefab, Transform parent, string name, string label)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.name = name;
        var widget = go.GetComponent<UIToggleWidget>();
        var so = new SerializedObject(widget);
        var lbl = so.FindProperty("label").objectReferenceValue as TMP_Text;
        if (lbl != null) lbl.text = label;
        return widget;
    }

    private static UITabButtonWidget SpawnTabButton(GameObject prefab, Transform parent, string name, string label, float width)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.name = name;
        go.GetComponent<RectTransform>().sizeDelta = new Vector2(width, 26f);
        var widget = go.GetComponent<UITabButtonWidget>();
        widget.SetLabel(label);
        return widget;
    }

    private static GameObject SpawnCard(GameObject prefab, Transform parent, string name, float height)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.name = name;
        go.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, height);
        return go;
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
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = expandChildWidth;
        hlg.childForceExpandHeight = false;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        return go;
    }

    private static TMP_Text CreateCardTitle(Transform parent, UITheme theme, string text, Color color)
    {
        var tmp = CreateTMP(parent, "Title", theme, 12f, TextAlignmentOptions.MidlineLeft, color);
        var rt = tmp.rectTransform;
        rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(1f, 1f); rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -8f); rt.sizeDelta = new Vector2(-24f, 20f);
        tmp.text = text;
        return tmp;
    }

    private static GameObject CreateCardRow(Transform parent, string name, float yOffset, float height)
    {
        GameObject row = CreateHGroup(parent, name, 8f);
        var rt = row.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(1f, 1f); rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, yOffset); rt.sizeDelta = new Vector2(-24f, height);
        return row;
    }

    private static void AddLegendChip(Transform parent, UITheme theme, Color swatchCol, string text)
    {
        GameObject chip = CreateHGroup(parent, "Legend_" + text, 4f);
        chip.GetComponent<RectTransform>().sizeDelta = new Vector2(68f, 18f);
        var swatch = CreateChildImage(chip.transform, "Swatch", theme.pillSprite, Image.Type.Sliced, swatchCol, raycast: false);
        swatch.GetComponent<RectTransform>().sizeDelta = new Vector2(10f, 10f);
        var lbl = CreateTMP(chip.transform, "Lbl", theme, 10f, TextAlignmentOptions.MidlineLeft, theme.textMuted);
        lbl.rectTransform.sizeDelta = new Vector2(54f, 16f);
        lbl.text = text;
    }

    private static void SetWidgetArray(SerializedProperty prop, params UIButtonWidget[] items)
    {
        prop.arraySize = items.Length;
        for (int i = 0; i < items.Length; i++)
            prop.GetArrayElementAtIndex(i).objectReferenceValue = items[i];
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
