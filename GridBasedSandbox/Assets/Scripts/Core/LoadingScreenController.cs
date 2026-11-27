using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// ─────────────────────────────────────────────────────────────────────────────
//  LoadingScreenController — Minimal loading-screen UI, driven entirely by
//  WorldBootstrapper (Show / SetProgress / Hide). No game logic lives here —
//  just visuals — so you can restyle or replace this freely without touching
//  the bootstrap flow.
// ─────────────────────────────────────────────────────────────────────────────

public class LoadingScreenController : MonoBehaviour
{
    [Header("UI References")]
    [SerializeField] private CanvasGroup canvasGroup;
    [SerializeField] private Image progressFillImage;
    [SerializeField] private TMP_Text progressLabel;

    private int _lastPercent = -1;
    private readonly StringBuilder _labelSb = new StringBuilder(32);

    public void Show()
    {
        gameObject.SetActive(true);
        canvasGroup.alpha = 1f;
        canvasGroup.blocksRaycasts = true;
        _lastPercent = -1;
        SetProgress(0f);
    }

    public void SetProgress(float t)
    {
        t = Mathf.Clamp01(t);

        if (progressFillImage != null)
            progressFillImage.fillAmount = t;

        if (progressLabel != null)
        {
            int pct = Mathf.RoundToInt(t * 100f);
            if (pct != _lastPercent)
            {
                _lastPercent = pct;
                _labelSb.Clear();
                _labelSb.Append("Generating world… ").Append(pct).Append('%');
                progressLabel.SetText(_labelSb);
            }
        }
    }

    public void Hide()
    {
        canvasGroup.alpha = 0f;
        canvasGroup.blocksRaycasts = false;
        gameObject.SetActive(false);
    }
}