using TMPro;
using UnityEngine;

/// <summary>
/// Centralized theme asset for all modular non-inventory UI windows and widgets.
/// Tactical / Architectural Minimalist palette.
/// </summary>
[CreateAssetMenu(fileName = "DefaultUITheme", menuName = "VoxelWorld/UI Theme")]
public class UITheme : ScriptableObject
{
    [Header("Surfaces")]
    public Color windowBg = new Color(0.051f, 0.063f, 0.082f, 0.92f);     // #0D1015EB
    public Color headerBg = new Color(0.035f, 0.043f, 0.059f, 0.96f);     // #090B0FF5
    public Color cardBg = new Color(0.078f, 0.098f, 0.133f, 0.85f);       // #141922D9
    public Color inputBg = new Color(0.039f, 0.051f, 0.071f, 1.0f);       // #0A0D12FF
    public Color borderSubtle = new Color(1.0f, 1.0f, 1.0f, 0.10f);       // #FFFFFF1A
    public Color scrimBg = new Color(0.020f, 0.027f, 0.039f, 0.45f);      // #05070A73

    [Header("Interactive Controls")]
    public Color buttonBg = new Color(0.086f, 0.110f, 0.149f, 1.0f);      // #161C26FF
    public Color buttonHover = new Color(0.118f, 0.153f, 0.212f, 1.0f);   // #1E2736FF
    public Color rowNormal = new Color(0.0f, 0.0f, 0.0f, 0.0f);           // Transparent at rest
    public Color rowFocused = new Color(0.106f, 0.141f, 0.196f, 0.92f);   // #1B2432EB
    public Color tabActive = new Color(0.086f, 0.118f, 0.169f, 1.0f);     // #161E2BFF
    public Color tabInactive = new Color(0.0f, 0.0f, 0.0f, 0.0f);         // Transparent

    [Header("Accents")]
    public Color primaryAccent = new Color(0.220f, 0.741f, 0.973f, 1.0f); // #38BDF8FF
    public Color actionAccent = new Color(0.984f, 0.749f, 0.141f, 1.0f);  // #FBBF24FF
    public Color actionTextDark = new Color(0.043f, 0.059f, 0.090f, 1.0f);// #0B0F17FF
    public Color successAccent = new Color(0.204f, 0.827f, 0.600f, 1.0f); // #34D399FF
    public Color dangerAccent = new Color(0.973f, 0.443f, 0.443f, 1.0f);  // #F87171FF

    [Header("Text")]
    public Color textPrimary = new Color(0.953f, 0.957f, 0.965f, 1.0f);   // #F3F4F6FF
    public Color textSecondary = new Color(0.612f, 0.639f, 0.686f, 1.0f); // #9CA3AFFF
    public Color textMuted = new Color(0.420f, 0.447f, 0.502f, 1.0f);     // #6B7280FF

    [Header("Typography")]
    public TMP_FontAsset primaryFont;
    public TMP_FontAsset monoFont;

    [Header("9-Sliced & Icon Sprites")]
    public Sprite panelSprite;
    public Sprite panelOutlineSprite;
    public Sprite pillSprite;
    public Sprite circleSprite;
    public Sprite playerArrowSprite;
}
