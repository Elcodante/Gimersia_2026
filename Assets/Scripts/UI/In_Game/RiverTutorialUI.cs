using System.Collections;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Pre-warmed in-game Tutorial panel displayed after the intro camera arrives at the boat.
/// - Solo mode pauses gameplay (Time.timeScale = 0) until Play (Group 5) is pressed.
/// - Multiplayer mode keeps gameplay running and docks cleanly without blocking aim or movement.
/// </summary>
[DisallowMultipleComponent]
public class RiverTutorialUI : MonoBehaviour
{
    public static bool IsSoloPauseActive { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        IsSoloPauseActive = false;
    }

    [Header("Assets UI")]
    [SerializeField] private TMP_FontAsset fontAsset;
    [SerializeField] private Sprite playButtonSprite;
    [SerializeField] private Sprite aimPhotoSprite;
    [SerializeField] private Sprite pullPhotoSprite;
    [SerializeField] private Sprite hookablePhotoSprite;

    [Header("Card Style (Plain Box)")]
    [SerializeField] private Color panelBackgroundColor = new Color(0.95f, 0.93f, 0.87f, 0.96f);
    [SerializeField] private Color panelOutlineColor = new Color(0.29f, 0.21f, 0.14f, 1f);
    [SerializeField] private float panelOutlineThickness = 5f;

    [Header("Tutorial Content")]
    [SerializeField] private string tutorialTitle = "TUTORIAL";
    [SerializeField, TextArea(2, 3)] private string aimDescription = "Hold LMB to aim\nPress RMB to release hook";
    [SerializeField, TextArea(2, 3)] private string pullDescription = "Hold F to pull the rope\nHold G to loosen the rope";
    [SerializeField, TextArea(2, 3)] private string hookableDescription = "Only highlighted objects\ncan be hooked!";

    [Header("Mode & Animation")]
    [SerializeField] private bool pauseSoloGame = true;
    [SerializeField, Min(0f)] private float showDelayAfterIntro = 0.08f;
    [SerializeField, Min(0.05f)] private float popDuration = 0.28f;

    private GameObject panelRoot;
    private RectTransform cardRt;
    private CanvasGroup cardCanvasGroup;
    private Image backdropImage;
    private Button playButton;

    private Coroutine animRoutine;
    private bool hasShownThisMatch;
    private bool isOpen;
    private bool pausedTimeScale;

    private void Awake()
    {
        BuildTutorialPanel();
    }

    private void Start()
    {
        if (!hasShownThisMatch &&
            GameSpawner.Instance != null &&
            GameSpawner.IsMatchReady &&
            !RiverFinishGoal.HasFinished)
        {
            HandleIntroFinished();
        }
    }

    private void OnEnable()
    {
        GameSpawner.OnIntroFinished += HandleIntroFinished;
        RiverFinishGoal.OnGoalReached += HandleGoalReached;
    }

    private void OnDisable()
    {
        GameSpawner.OnIntroFinished -= HandleIntroFinished;
        RiverFinishGoal.OnGoalReached -= HandleGoalReached;

        if (animRoutine != null)
        {
            StopCoroutine(animRoutine);
            animRoutine = null;
        }

        ResumeIfPaused();
    }

    private void OnDestroy()
    {
        if (playButton != null)
        {
            playButton.onClick.RemoveListener(HandlePlayClicked);
        }

        ResumeIfPaused();
    }

    private void HandleIntroFinished()
    {
        if (hasShownThisMatch || RiverFinishGoal.HasFinished || panelRoot == null) return;
        hasShownThisMatch = true;

        if (animRoutine != null) StopCoroutine(animRoutine);
        animRoutine = StartCoroutine(ShowRoutine());
    }

    private void HandleGoalReached(float _)
    {
        HideImmediate();
    }

    private void HandlePlayClicked()
    {
        if (!isOpen) return;
        isOpen = false;

        if (playButton != null) playButton.interactable = false;
        ResumeIfPaused();

        if (animRoutine != null) StopCoroutine(animRoutine);
        animRoutine = StartCoroutine(HideRoutine());
    }

    private IEnumerator ShowRoutine()
    {
        if (showDelayAfterIntro > 0f)
        {
            yield return new WaitForSecondsRealtime(showDelayAfterIntro);
        }

        if (RiverFinishGoal.HasFinished || panelRoot == null)
        {
            animRoutine = null;
            yield break;
        }

        bool isSolo = IsSoloSession();
        ConfigureLayoutForMode(isSolo);

        if (isSolo && pauseSoloGame)
        {
            Time.timeScale = 0f;
            pausedTimeScale = true;
            IsSoloPauseActive = true;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        isOpen = true;
        panelRoot.SetActive(true);
        PositionBelowOverlayMenus();

        if (playButton != null) playButton.interactable = true;

        float dur = Mathf.Max(0.08f, popDuration);
        float elapsed = 0f;
        Vector2 endPos = cardRt.anchoredPosition;
        Vector2 startPos = endPos + new Vector2(0f, -34f);

        while (elapsed < dur)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / dur);
            float bounce = EaseOutBack(t, 1.35f);

            cardRt.anchoredPosition = Vector2.LerpUnclamped(startPos, endPos, bounce);
            cardRt.localScale = Vector3.LerpUnclamped(Vector3.one * 0.86f, Vector3.one, bounce);
            cardCanvasGroup.alpha = EaseOutCubic(t);
            yield return null;
        }

        cardRt.anchoredPosition = endPos;
        cardRt.localScale = Vector3.one;
        cardCanvasGroup.alpha = 1f;
        animRoutine = null;
    }

    private IEnumerator HideRoutine()
    {
        const float closeDur = 0.16f;
        float elapsed = 0f;
        Vector2 startPos = cardRt.anchoredPosition;
        Vector2 endPos = startPos + new Vector2(0f, -24f);

        while (elapsed < closeDur)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / closeDur);
            float ease = t * t;

            cardRt.anchoredPosition = Vector2.LerpUnclamped(startPos, endPos, ease);
            cardRt.localScale = Vector3.LerpUnclamped(Vector3.one, Vector3.one * 0.9f, ease);
            cardCanvasGroup.alpha = Mathf.Lerp(1f, 0f, ease);
            yield return null;
        }

        if (panelRoot != null) panelRoot.SetActive(false);
        cardRt.anchoredPosition = startPos;
        cardRt.localScale = Vector3.one;
        animRoutine = null;
    }

    private void HideImmediate()
    {
        isOpen = false;
        if (animRoutine != null)
        {
            StopCoroutine(animRoutine);
            animRoutine = null;
        }

        ResumeIfPaused();
        if (panelRoot != null) panelRoot.SetActive(false);
    }

    private void ResumeIfPaused()
    {
        IsSoloPauseActive = false;
        if (!pausedTimeScale) return;
        pausedTimeScale = false;
        Time.timeScale = 1f;
    }

    private void ConfigureLayoutForMode(bool isSolo)
    {
        if (backdropImage != null)
        {
            backdropImage.enabled = isSolo;
            backdropImage.raycastTarget = isSolo;
            backdropImage.color = new Color(0.04f, 0.06f, 0.10f, isSolo ? 0.34f : 0f);
        }

        if (cardRt == null) return;

        // Seperempat layar (0.5 lebar x 0.5 tinggi = 0.25 luas layar), tepat di tengah layar
        cardRt.anchorMin = new Vector2(0.20f, 0.20f);
        cardRt.anchorMax = new Vector2(0.80f, 0.80f);
        cardRt.pivot = new Vector2(0.5f, 0.5f);
        cardRt.offsetMin = Vector2.zero;
        cardRt.offsetMax = Vector2.zero;
        cardRt.anchoredPosition = Vector2.zero;
    }

    private void PositionBelowOverlayMenus()
    {
        if (panelRoot == null || panelRoot.transform.parent == null) return;

        Transform parent = panelRoot.transform.parent;
        int targetIndex = parent.childCount - 1;

        for (int i = 0; i < parent.childCount; i++)
        {
            Transform child = parent.GetChild(i);
            if (child == panelRoot.transform) continue;
            if (child.name == "Panel_Settings" || child.name == "RiverVictory_Panel")
            {
                targetIndex = Mathf.Min(targetIndex, i);
            }
        }

        panelRoot.transform.SetSiblingIndex(targetIndex);
    }

    private static bool IsSoloSession()
    {
        if (MainMenuController.IsSoloMode) return true;
        if (NetworkManager.Singleton != null &&
            NetworkManager.Singleton.NetworkConfig != null &&
            NetworkManager.Singleton.NetworkConfig.NetworkTransport is OfflineSoloTransport)
        {
            return true;
        }
        return NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening;
    }

    private void BuildTutorialPanel()
    {
        Transform parentCanvas = transform;
        if (GetComponent<Canvas>() == null)
        {
            Canvas foundCanvas = GetComponentInParent<Canvas>();
            if (foundCanvas != null) parentCanvas = foundCanvas.transform;
        }

        panelRoot = new GameObject("RiverTutorial_Panel", typeof(RectTransform), typeof(Image));
        panelRoot.transform.SetParent(parentCanvas, false);

        RectTransform rootRt = panelRoot.GetComponent<RectTransform>();
        rootRt.anchorMin = Vector2.zero;
        rootRt.anchorMax = Vector2.one;
        rootRt.offsetMin = Vector2.zero;
        rootRt.offsetMax = Vector2.zero;

        backdropImage = panelRoot.GetComponent<Image>();
        backdropImage.color = new Color(0.04f, 0.06f, 0.10f, 0f);
        backdropImage.raycastTarget = false;
        backdropImage.enabled = false;

        GameObject cardObj = new GameObject("TutorialCard", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
        cardObj.transform.SetParent(panelRoot.transform, false);
        cardRt = cardObj.GetComponent<RectTransform>();
        cardRt.anchorMin = new Vector2(0.20f, 0.20f);
        cardRt.anchorMax = new Vector2(0.80f, 0.80f);
        cardRt.pivot = new Vector2(0.5f, 0.5f);
        cardRt.offsetMin = Vector2.zero;
        cardRt.offsetMax = Vector2.zero;
        cardCanvasGroup = cardObj.GetComponent<CanvasGroup>();
        cardCanvasGroup.alpha = 0f;

        // Kotak bingkai polos (bukan dari aset UI) + isi kotak di dalamnya
        Image outerBorder = cardObj.GetComponent<Image>();
        outerBorder.raycastTarget = false;
        outerBorder.color = panelOutlineColor;

        GameObject innerBoxObj = new GameObject("BoxBackground", typeof(RectTransform), typeof(Image));
        innerBoxObj.transform.SetParent(cardObj.transform, false);
        RectTransform innerRt = innerBoxObj.GetComponent<RectTransform>();
        innerRt.anchorMin = Vector2.zero;
        innerRt.anchorMax = Vector2.one;
        innerRt.offsetMin = new Vector2(panelOutlineThickness, panelOutlineThickness);
        innerRt.offsetMax = new Vector2(-panelOutlineThickness, -panelOutlineThickness);

        Image cardBg = innerBoxObj.GetComponent<Image>();
        cardBg.raycastTarget = false;
        cardBg.color = panelBackgroundColor;

        Color inkDark = new Color(0.20f, 0.14f, 0.10f, 1f);
        Color borderBrown = new Color(0.30f, 0.22f, 0.16f, 1f);

        // 1. Judul TUTORIAL
        TMP_Text titleTxt = CreateText("TutorialTitle", innerBoxObj.transform, tutorialTitle, 44f, FontStyles.Bold, inkDark);
        RectTransform titleRt = titleTxt.rectTransform;
        titleRt.anchorMin = new Vector2(0.06f, 0.83f);
        titleRt.anchorMax = new Vector2(0.94f, 0.96f);
        titleRt.offsetMin = Vector2.zero;
        titleRt.offsetMax = Vector2.zero;

        // 2. Kolom Aim
        CreateTutorialColumn(
            "AimStep",
            innerBoxObj.transform,
            aimPhotoSprite,
            aimDescription,
            new Vector2(0.025f, 0.23f),
            new Vector2(0.325f, 0.81f),
            borderBrown,
            inkDark);

        // 3. Kolom Pull / Loosen
        CreateTutorialColumn(
            "PullStep",
            innerBoxObj.transform,
            pullPhotoSprite,
            pullDescription,
            new Vector2(0.35f, 0.23f),
            new Vector2(0.65f, 0.81f),
            borderBrown,
            inkDark);

        // 4. Kolom Hookable Objects
        CreateTutorialColumn(
            "HookableStep",
            innerBoxObj.transform,
            hookablePhotoSprite,
            hookableDescription,
            new Vector2(0.675f, 0.23f),
            new Vector2(0.975f, 0.81f),
            borderBrown,
            inkDark);

        // 5. Tombol Play (Group 5)
        GameObject btnObj = new GameObject("Button_PlayTutorial", typeof(RectTransform), typeof(Image), typeof(Button));
        btnObj.transform.SetParent(innerBoxObj.transform, false);
        RectTransform btnRt = btnObj.GetComponent<RectTransform>();
        btnRt.anchorMin = new Vector2(0.34f, 0.045f);
        btnRt.anchorMax = new Vector2(0.66f, 0.21f);
        btnRt.offsetMin = Vector2.zero;
        btnRt.offsetMax = Vector2.zero;

        Image btnImg = btnObj.GetComponent<Image>();
        btnImg.raycastTarget = true;
        if (playButtonSprite != null)
        {
            btnImg.sprite = playButtonSprite;
            btnImg.preserveAspect = true;
            btnImg.color = Color.white;
        }
        else
        {
            btnImg.color = new Color(0.35f, 0.56f, 0.36f, 1f);
            TMP_Text fallbackLbl = CreateText("Label", btnObj.transform, "START", 22f, FontStyles.Bold, Color.white);
            RectTransform lblRt = fallbackLbl.rectTransform;
            lblRt.anchorMin = Vector2.zero;
            lblRt.anchorMax = Vector2.one;
            lblRt.offsetMin = Vector2.zero;
            lblRt.offsetMax = Vector2.zero;
        }

        playButton = btnObj.GetComponent<Button>();
        playButton.onClick.AddListener(HandlePlayClicked);

        UIButtonJuice juice = btnObj.AddComponent<UIButtonJuice>();
        juice.GetType(); // ensure referenced cleanly without unused variable warnings

        panelRoot.SetActive(false);
    }

    private void CreateTutorialColumn(
        string name,
        Transform parent,
        Sprite photoSprite,
        string caption,
        Vector2 anchorMin,
        Vector2 anchorMax,
        Color frameColor,
        Color textColor)
    {
        GameObject colObj = new GameObject(name, typeof(RectTransform));
        colObj.transform.SetParent(parent, false);
        RectTransform colRt = colObj.GetComponent<RectTransform>();
        colRt.anchorMin = anchorMin;
        colRt.anchorMax = anchorMax;
        colRt.offsetMin = Vector2.zero;
        colRt.offsetMax = Vector2.zero;

        // Bingkai foto tipis
        GameObject frameObj = new GameObject("PhotoFrame", typeof(RectTransform), typeof(Image));
        frameObj.transform.SetParent(colObj.transform, false);
        RectTransform frameRt = frameObj.GetComponent<RectTransform>();
        frameRt.anchorMin = new Vector2(0.02f, 0.30f);
        frameRt.anchorMax = new Vector2(0.98f, 0.99f);
        frameRt.offsetMin = Vector2.zero;
        frameRt.offsetMax = Vector2.zero;

        Image frameImg = frameObj.GetComponent<Image>();
        frameImg.color = frameColor;
        frameImg.raycastTarget = false;

        GameObject photoObj = new GameObject("Photo", typeof(RectTransform), typeof(Image));
        photoObj.transform.SetParent(frameObj.transform, false);
        RectTransform photoRt = photoObj.GetComponent<RectTransform>();
        photoRt.anchorMin = Vector2.zero;
        photoRt.anchorMax = Vector2.one;
        photoRt.offsetMin = new Vector2(4f, 4f);
        photoRt.offsetMax = new Vector2(-4f, -4f);

        Image photoImg = photoObj.GetComponent<Image>();
        photoImg.raycastTarget = false;
        if (photoSprite != null)
        {
            photoImg.sprite = photoSprite;
            photoImg.preserveAspect = true;
            photoImg.color = Color.white;
        }
        else
        {
            photoImg.color = new Color(0.25f, 0.45f, 0.55f, 1f);
        }

        TMP_Text captionTxt = CreateText("Caption", colObj.transform, caption, 22f, FontStyles.Bold, textColor);
        captionTxt.enableAutoSizing = true;
        captionTxt.fontSizeMin = 15f;
        captionTxt.fontSizeMax = 24f;
        RectTransform capRt = captionTxt.rectTransform;
        capRt.anchorMin = new Vector2(0f, 0f);
        capRt.anchorMax = new Vector2(1f, 0.28f);
        capRt.offsetMin = Vector2.zero;
        capRt.offsetMax = Vector2.zero;
    }

    private TMP_Text CreateText(string name, Transform parent, string content, float fontSize, FontStyles style, Color color)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        TMP_Text txt = go.AddComponent<TextMeshProUGUI>();
        if (fontAsset != null) txt.font = fontAsset;
        txt.text = content;
        txt.fontSize = fontSize;
        txt.fontStyle = style;
        txt.alignment = TextAlignmentOptions.Center;
        txt.color = color;
        txt.raycastTarget = false;
        return txt;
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
}
