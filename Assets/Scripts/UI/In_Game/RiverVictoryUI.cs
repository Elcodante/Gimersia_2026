using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// View UI murni untuk layar kemenangan saat kapal mencapai RiverFinishGoal.
/// Jika panel kustom tidak diisi di Inspector, panel kemenangan rapi akan dibuat otomatis pada Canvas.
/// </summary>
[DisallowMultipleComponent]
public class RiverVictoryUI : MonoBehaviour
{
    [Header("Referensi UI Kustom (Opsional — kosong = buat otomatis)")]
    [SerializeField] private GameObject victoryPanel;
    [SerializeField] private TMP_Text titleText;
    [SerializeField] private TMP_Text timeText;
    [SerializeField] private Button returnMenuButton;
    [SerializeField] private ReturnToMenuController returnToMenuController;

    [Header("Jeda Tampilan Panel")]
    [Tooltip("Jeda sebelum panel UI kemenangan muncul agar kamera orbit kemenangan terlihat jelas lebih dulu.")]
    [SerializeField, Min(0f)] private float showDelaySeconds = 2.2f;

    [Header("Gaya & Font (Saat Auto-Create)")]
    [SerializeField] private TMP_FontAsset fontAsset;
    [SerializeField] private string victoryTitle = "SHEESH!! WE ACTUALLY MADE IT!!";
    [SerializeField] private string returnButtonLabel = "Back 2 Lobby";

    [Header("Victory Juicing")]
    [SerializeField, Range(0f, 1f)] private float backdropTargetAlpha = 0.56f;
    [SerializeField] private float entranceDuration = 0.48f;
    [SerializeField] private float idlePulseSpeed = 2.6f;
    [SerializeField] private float idlePulseScale = 0.035f;
    [SerializeField] private float idleFloatAmplitude = 6f;

    private CanvasGroup panelCanvasGroup;
    private Image backdropImage;
    private Coroutine fadeRoutine;

    private Vector2 titleRestPos;
    private Vector3 titleRestScale = Vector3.one;
    private Vector2 timeRestPos;
    private Vector3 timeRestScale = Vector3.one;
    private Vector2 buttonRestPos;
    private Vector3 buttonRestScale = Vector3.one;
    private bool cachedRestLayout;
    private bool entranceCompleted;
    private float idlePulseTime;

    private void Awake()
    {
        if (returnToMenuController == null)
        {
            returnToMenuController = GetComponent<ReturnToMenuController>();
            if (returnToMenuController == null)
            {
                returnToMenuController = FindFirstObjectByType<ReturnToMenuController>();
            }
        }

        if (victoryPanel == null)
        {
            BuildDefaultVictoryPanel();
        }
        else
        {
            panelCanvasGroup = victoryPanel.GetComponent<CanvasGroup>();
            backdropImage = victoryPanel.GetComponent<Image>();
            victoryPanel.SetActive(false);
        }

        if (returnMenuButton != null)
        {
            if (returnMenuButton.GetComponent<UIButtonJuice>() == null)
            {
                returnMenuButton.gameObject.AddComponent<UIButtonJuice>();
            }
            returnMenuButton.onClick.AddListener(HandleReturnToMenuClicked);
        }
    }

    private void OnEnable()
    {
        RiverFinishGoal.OnGoalReached += HandleGoalReached;
        RiverFinishGoal.OnCompletionTimeUpdated += HandleCompletionTimeUpdated;
    }

    private void OnDisable()
    {
        RiverFinishGoal.OnGoalReached -= HandleGoalReached;
        RiverFinishGoal.OnCompletionTimeUpdated -= HandleCompletionTimeUpdated;
        entranceCompleted = false;
        if (fadeRoutine != null)
        {
            StopCoroutine(fadeRoutine);
            fadeRoutine = null;
        }
    }

    private void OnDestroy()
    {
        if (returnMenuButton != null)
        {
            returnMenuButton.onClick.RemoveListener(HandleReturnToMenuClicked);
        }
    }

    private void Update()
    {
        if (!entranceCompleted || victoryPanel == null || !victoryPanel.activeSelf || titleText == null) return;

        idlePulseTime += Time.unscaledDeltaTime;
        float bob = Mathf.Sin(idlePulseTime * idlePulseSpeed) * idleFloatAmplitude;
        float scaleBoost = 1f + Mathf.Sin(idlePulseTime * idlePulseSpeed * 1.15f) * idlePulseScale;
        float tilt = Mathf.Sin(idlePulseTime * idlePulseSpeed * 0.7f) * 1.4f;

        RectTransform titleRt = titleText.rectTransform;
        titleRt.anchoredPosition = titleRestPos + new Vector2(0f, bob);
        titleRt.localScale = titleRestScale * scaleBoost;
        titleRt.localRotation = Quaternion.Euler(0f, 0f, tilt);
    }

    private void HandleGoalReached(float completionSeconds)
    {
        if (victoryPanel == null) return;

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        entranceCompleted = false;
        idlePulseTime = 0f;

        if (titleText != null)
        {
            titleText.text = victoryTitle;
        }

        UpdateTimeLabel(Mathf.Max(completionSeconds, RiverFinishGoal.CurrentCompletionSeconds));

        if (fadeRoutine != null) StopCoroutine(fadeRoutine);
        fadeRoutine = StartCoroutine(ShowPanelAfterDelayRoutine());
    }

    private void HandleCompletionTimeUpdated(float completionSeconds)
    {
        UpdateTimeLabel(completionSeconds);
    }

    private void UpdateTimeLabel(float completionSeconds)
    {
        if (timeText == null) return;

        int totalSec = Mathf.Max(0, Mathf.FloorToInt(completionSeconds));
        int minutes = totalSec / 60;
        int seconds = totalSec % 60;
        timeText.text = $"Squad Clear Time: {minutes:00}:{seconds:00} (no cap)";
    }

    private void HandleReturnToMenuClicked()
    {
        if ((returnMenuButton == null || returnMenuButton.GetComponent<UIButtonJuice>() == null) && AudioManager.Instance != null)
        {
            AudioManager.Instance.PlaySFX("ui_click", 0.05f);
        }

        if (returnToMenuController == null)
        {
            returnToMenuController = FindFirstObjectByType<ReturnToMenuController>();
        }

        if (returnToMenuController != null)
        {
            returnToMenuController.ReturnToMainMenu();
        }
    }

    private IEnumerator ShowPanelAfterDelayRoutine()
    {
        if (showDelaySeconds > 0f)
        {
            yield return new WaitForSecondsRealtime(showDelaySeconds);
        }

        if (victoryPanel == null) yield break;

        if (RiverFinishGoal.CurrentCompletionSeconds > 0f)
        {
            UpdateTimeLabel(RiverFinishGoal.CurrentCompletionSeconds);
        }

        victoryPanel.SetActive(true);
        victoryPanel.transform.SetAsLastSibling();

        CacheRestLayout();
        if (panelCanvasGroup != null)
        {
            panelCanvasGroup.alpha = 1f;
            panelCanvasGroup.interactable = true;
            panelCanvasGroup.blocksRaycasts = true;
        }

        if (returnMenuButton != null)
        {
            returnMenuButton.interactable = false;
        }

        float dur = Mathf.Max(0.15f, entranceDuration);
        float totalTime = dur + 0.26f;
        float elapsed = 0f;

        Color overlayColor = backdropImage != null ? backdropImage.color : Color.black;
        if (backdropImage != null)
        {
            overlayColor.a = 0f;
            backdropImage.color = overlayColor;
        }

        PrepareInitialElementState();

        while (elapsed < totalTime)
        {
            elapsed += Time.unscaledDeltaTime;

            if (backdropImage != null)
            {
                float bgT = Mathf.Clamp01(elapsed / (dur * 0.75f));
                overlayColor.a = Mathf.Lerp(0f, backdropTargetAlpha, EaseOutCubic(bgT));
                backdropImage.color = overlayColor;
            }

            if (titleText != null)
            {
                float tTitle = Mathf.Clamp01(elapsed / dur);
                float bounce = EaseOutBack(tTitle, 1.45f);
                RectTransform titleRt = titleText.rectTransform;
                titleRt.anchoredPosition = Vector2.LerpUnclamped(titleRestPos + new Vector2(0f, -38f), titleRestPos, bounce);
                titleRt.localScale = titleRestScale * Mathf.LerpUnclamped(0.35f, 1f, bounce);
                titleRt.localRotation = Quaternion.Euler(0f, 0f, Mathf.LerpUnclamped(-5f, 0f, bounce));
                SetGraphicAlpha(titleText, EaseOutCubic(tTitle));
            }

            if (timeText != null)
            {
                float tTime = Mathf.Clamp01((elapsed - 0.12f) / (dur * 0.85f));
                float ease = EaseOutCubic(tTime);
                RectTransform timeRt = timeText.rectTransform;
                timeRt.anchoredPosition = Vector2.LerpUnclamped(timeRestPos + new Vector2(0f, -30f), timeRestPos, ease);
                timeRt.localScale = timeRestScale * Mathf.LerpUnclamped(0.86f, 1f, ease);
                SetGraphicAlpha(timeText, ease);
            }

            if (returnMenuButton != null)
            {
                float tBtn = Mathf.Clamp01((elapsed - 0.22f) / (dur * 0.85f));
                float bounce = EaseOutBack(tBtn, 1.25f);
                RectTransform btnRt = returnMenuButton.GetComponent<RectTransform>();
                if (btnRt != null)
                {
                    btnRt.anchoredPosition = Vector2.LerpUnclamped(buttonRestPos + new Vector2(0f, -36f), buttonRestPos, bounce);
                    btnRt.localScale = buttonRestScale * Mathf.LerpUnclamped(0.7f, 1f, bounce);
                }
            }

            yield return null;
        }

        ApplyRestLayout();
        if (returnMenuButton != null)
        {
            returnMenuButton.interactable = true;
        }

        entranceCompleted = true;
        fadeRoutine = null;
    }

    private void CacheRestLayout()
    {
        if (cachedRestLayout) return;
        cachedRestLayout = true;

        if (titleText != null)
        {
            titleRestPos = titleText.rectTransform.anchoredPosition;
            titleRestScale = titleText.rectTransform.localScale;
        }
        if (timeText != null)
        {
            timeRestPos = timeText.rectTransform.anchoredPosition;
            timeRestScale = timeText.rectTransform.localScale;
        }
        if (returnMenuButton != null)
        {
            RectTransform btnRt = returnMenuButton.GetComponent<RectTransform>();
            if (btnRt != null)
            {
                buttonRestPos = btnRt.anchoredPosition;
                buttonRestScale = btnRt.localScale;
            }
        }
    }

    private void PrepareInitialElementState()
    {
        if (titleText != null)
        {
            titleText.rectTransform.anchoredPosition = titleRestPos + new Vector2(0f, -38f);
            titleText.rectTransform.localScale = titleRestScale * 0.35f;
            titleText.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -5f);
            SetGraphicAlpha(titleText, 0f);
        }
        if (timeText != null)
        {
            timeText.rectTransform.anchoredPosition = timeRestPos + new Vector2(0f, -30f);
            timeText.rectTransform.localScale = timeRestScale * 0.86f;
            SetGraphicAlpha(timeText, 0f);
        }
        if (returnMenuButton != null)
        {
            RectTransform btnRt = returnMenuButton.GetComponent<RectTransform>();
            if (btnRt != null)
            {
                btnRt.anchoredPosition = buttonRestPos + new Vector2(0f, -36f);
                btnRt.localScale = buttonRestScale * 0.7f;
            }
        }
    }

    private void ApplyRestLayout()
    {
        if (backdropImage != null)
        {
            Color c = backdropImage.color;
            c.a = backdropTargetAlpha;
            backdropImage.color = c;
        }
        if (titleText != null)
        {
            titleText.rectTransform.anchoredPosition = titleRestPos;
            titleText.rectTransform.localScale = titleRestScale;
            titleText.rectTransform.localRotation = Quaternion.identity;
            SetGraphicAlpha(titleText, 1f);
        }
        if (timeText != null)
        {
            timeText.rectTransform.anchoredPosition = timeRestPos;
            timeText.rectTransform.localScale = timeRestScale;
            SetGraphicAlpha(timeText, 1f);
        }
        if (returnMenuButton != null)
        {
            RectTransform btnRt = returnMenuButton.GetComponent<RectTransform>();
            if (btnRt != null)
            {
                btnRt.anchoredPosition = buttonRestPos;
                btnRt.localScale = buttonRestScale;
            }
        }
    }

    private static void SetGraphicAlpha(Graphic graphic, float alpha)
    {
        if (graphic == null) return;
        Color c = graphic.color;
        c.a = alpha;
        graphic.color = c;
    }

    private static float EaseOutBack(float t, float overshoot)
    {
        float c3 = overshoot + 1f;
        float inv = t - 1f;
        return 1f + c3 * inv * inv * inv + overshoot * inv * inv;
    }

    private static float EaseOutCubic(float t)
    {
        float inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    private void BuildDefaultVictoryPanel()
    {
        Transform parentCanvas = transform;
        if (GetComponent<Canvas>() == null)
        {
            Canvas foundCanvas = GetComponentInParent<Canvas>();
            if (foundCanvas != null) parentCanvas = foundCanvas.transform;
        }

        victoryPanel = new GameObject("RiverVictory_Panel", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
        victoryPanel.transform.SetParent(parentCanvas, false);

        RectTransform overlayRt = victoryPanel.GetComponent<RectTransform>();
        overlayRt.anchorMin = Vector2.zero;
        overlayRt.anchorMax = Vector2.one;
        overlayRt.offsetMin = Vector2.zero;
        overlayRt.offsetMax = Vector2.zero;

        backdropImage = victoryPanel.GetComponent<Image>();
        backdropImage.color = new Color(0.04f, 0.06f, 0.10f, backdropTargetAlpha);

        panelCanvasGroup = victoryPanel.GetComponent<CanvasGroup>();
        panelCanvasGroup.alpha = 0f;

        // Kontainer teks mengambang tanpa kotak latar belakang
        GameObject contentGo = new GameObject("VictoryContent", typeof(RectTransform));
        contentGo.transform.SetParent(victoryPanel.transform, false);
        RectTransform contentRt = contentGo.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0.5f, 0.5f);
        contentRt.anchorMax = new Vector2(0.5f, 0.5f);
        contentRt.sizeDelta = new Vector2(960f, 340f);
        contentRt.anchoredPosition = Vector2.zero;

        Color outlineDark = new Color(0.06f, 0.08f, 0.12f, 0.96f);

        GameObject titleGo = new GameObject("TitleText", typeof(RectTransform));
        titleGo.transform.SetParent(contentGo.transform, false);
        titleText = titleGo.AddComponent<TextMeshProUGUI>();
        if (fontAsset != null) titleText.font = fontAsset;
        titleText.text = victoryTitle;
        titleText.fontSize = 54f;
        titleText.fontStyle = FontStyles.Bold;
        titleText.alignment = TextAlignmentOptions.Center;
        titleText.color = new Color(1f, 0.90f, 0.42f, 1f);
        titleText.outlineWidth = 0.28f;
        titleText.outlineColor = outlineDark;
        titleText.raycastTarget = false;

        RectTransform titleRt = titleText.rectTransform;
        titleRt.anchorMin = new Vector2(0f, 1f);
        titleRt.anchorMax = new Vector2(1f, 1f);
        titleRt.pivot = new Vector2(0.5f, 1f);
        titleRt.sizeDelta = new Vector2(0f, 90f);
        titleRt.anchoredPosition = new Vector2(0f, -20f);

        GameObject timeGo = new GameObject("TimeText", typeof(RectTransform));
        timeGo.transform.SetParent(contentGo.transform, false);
        timeText = timeGo.AddComponent<TextMeshProUGUI>();
        if (fontAsset != null) timeText.font = fontAsset;
        timeText.text = "Squad Clear Time: 00:00 (no cap)";
        timeText.fontSize = 30f;
        timeText.fontStyle = FontStyles.Bold;
        timeText.alignment = TextAlignmentOptions.Center;
        timeText.color = new Color(0.94f, 0.97f, 1f, 1f);
        timeText.outlineWidth = 0.22f;
        timeText.outlineColor = outlineDark;
        timeText.raycastTarget = false;

        RectTransform timeRt = timeText.rectTransform;
        timeRt.anchorMin = new Vector2(0f, 0.5f);
        timeRt.anchorMax = new Vector2(1f, 0.5f);
        timeRt.pivot = new Vector2(0.5f, 0.5f);
        timeRt.sizeDelta = new Vector2(0f, 52f);
        timeRt.anchoredPosition = new Vector2(0f, 6f);

        GameObject btnGo = new GameObject("ReturnMenuButton", typeof(RectTransform), typeof(Image), typeof(Button));
        btnGo.transform.SetParent(contentGo.transform, false);
        RectTransform btnRt = btnGo.GetComponent<RectTransform>();
        btnRt.anchorMin = new Vector2(0.5f, 0f);
        btnRt.anchorMax = new Vector2(0.5f, 0f);
        btnRt.pivot = new Vector2(0.5f, 0f);
        btnRt.sizeDelta = new Vector2(320f, 64f);
        btnRt.anchoredPosition = new Vector2(0f, 24f);

        Image btnImg = btnGo.GetComponent<Image>();
        btnImg.color = new Color(0.18f, 0.72f, 0.54f, 1f);

        returnMenuButton = btnGo.GetComponent<Button>();
        if (btnGo.GetComponent<UIButtonJuice>() == null)
        {
            btnGo.AddComponent<UIButtonJuice>();
        }
        ColorBlock colors = returnMenuButton.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.1f, 1.1f, 1.1f, 1f);
        colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
        returnMenuButton.colors = colors;

        GameObject btnLabelGo = new GameObject("Label", typeof(RectTransform));
        btnLabelGo.transform.SetParent(btnGo.transform, false);
        TMP_Text btnLabel = btnLabelGo.AddComponent<TextMeshProUGUI>();
        if (fontAsset != null) btnLabel.font = fontAsset;
        btnLabel.text = returnButtonLabel;
        btnLabel.fontSize = 26f;
        btnLabel.fontStyle = FontStyles.Bold;
        btnLabel.alignment = TextAlignmentOptions.Center;
        btnLabel.color = Color.white;
        btnLabel.outlineWidth = 0.2f;
        btnLabel.outlineColor = outlineDark;

        RectTransform labelRt = btnLabel.rectTransform;
        labelRt.anchorMin = Vector2.zero;
        labelRt.anchorMax = Vector2.one;
        labelRt.offsetMin = Vector2.zero;
        labelRt.offsetMax = Vector2.zero;

        victoryPanel.SetActive(false);
    }
}