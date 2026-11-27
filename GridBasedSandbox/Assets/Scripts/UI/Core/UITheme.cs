using TMPro;
using UnityEngine;

/// <summary>
/// Centralized theme asset for all modular non-inventory UI windows and widgets.
/// Restyle colors, typography, and 9-sliced sprites in one place.
/// </summary>
[CreateAssetMenu(fileName = "DefaultUITheme", menuName = "VoxelWorld/UI Theme")]
public class UITheme : ScriptableObject
{
    [Header("Surfaces")]
    public Color windowBg = new Color(0.067f, 0.078f, 0.110f, 0.96f);     // #11141CF5
    public Color headerBg = new Color(0.043f, 0.055f, 0.078f, 1.0f);      // #0B0E14FF
    public Color cardBg = new Color(0.090f, 0.110f, 0.149f, 0.90f);       // #171C26E6
    public Color inputBg = new Color(0.051f, 0.063f, 0.090f, 1.0f);       // #0D1017FF
    public Color borderSubtle = new Color(0.169f, 0.208f, 0.282f, 0.75f); // #2B3548BF

    [Header("Interactive Controls")]
    public Color buttonBg = new Color(0.122f, 0.153f, 0.212f, 1.0f);      // #1F2736FF
    public Color buttonHover = new Color(0.169f, 0.212f, 0.290f, 1.0f);   // #2B364AFF
    public Color tabActive = new Color(0.137f, 0.188f, 0.275f, 1.0f);     // #233046FF
    public Color tabInactive = new Color(0.071f, 0.086f, 0.122f, 0.75f);  // #12161FBF

    [Header("Accents")]
    public Color primaryAccent = new Color(0.220f, 0.741f, 0.973f, 1.0f); // #38BDF8FF
    public Color actionAccent = new Color(0.961f, 0.620f, 0.043f, 1.0f);  // #F59E0BFF
    public Color actionTextDark = new Color(0.059f, 0.090f, 0.165f, 1.0f);// #0F172AFF
    public Color successAccent = new Color(0.133f, 0.773f, 0.369f, 1.0f); // #22C55EFF
    public Color dangerAccent = new Color(0.937f, 0.267f, 0.267f, 1.0f);  // #EF4444FF

    [Header("Text")]
    public Color textPrimary = new Color(0.945f, 0.961f, 0.976f, 1.0f);   // #F1F5F9FF
    public Color textSecondary = new Color(0.796f, 0.835f, 0.882f, 1.0f); // #CBD5E1FF
    public Color textMuted = new Color(0.392f, 0.455f, 0.545f, 1.0f);     // #64748BFF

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
