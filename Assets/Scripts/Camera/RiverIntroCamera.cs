using TMPro;
using Unity.Cinemachine;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;
using UnityEngine.UI;

/// <summary>
/// Kamera intro sinematik ringan (WebGL / itch.io friendly) di awal permainan:
/// 1. Saat menunggu pemain bergabung, kamera sudah diparkir menghadap tujuan akhir (FinishGoal).
/// 2. Begitu semua pemain siap (GameSpawner.IsIntroPlaying == true), kamera menampilkan
///    tujuan akhir sejenak, lalu meluncur halus menelusuri lekukan sungai (RiverPath spline)
///    menuju kapal pemain dan menyatu mulus ke kamera gameplay.
/// 3. Selama kamera belum tiba di kapal, IsMatchStarted masih false sehingga pemain, laso,
///    kapal, dan timer match otomatis terkunci tanpa mengubah aturan game.
/// 4. Setelah selesai, virtual camera intro dan overlay dimatikan penuh (0 ms CPU saat gameplay).
/// </summary>
[DisallowMultipleComponent]
public class RiverIntroCamera : MonoBehaviour
{
    public static RiverIntroCamera Instance { get; private set; }

    /// <summary>True jika scene ini memiliki RiverPath dan FinishGoal untuk menjalankan intro flyover.</summary>
    public static bool CanPlayIntro => Instance != null && Instance.HasValidRoute();

    [Header("Durasi Intro (Detik)")]
    [Tooltip("Lama kamera bertahan menampilkan gerbang tujuan akhir sebelum mulai meluncur.")]
    [SerializeField, Min(0.5f)] private float holdAtGoalDuration = 1.8f;
    [Tooltip("Lama perjalanan kamera meluncur menelusuri lekukan sungai dari tujuan akhir ke kapal.")]
    [SerializeField, Min(1.5f)] private float riverGlideDuration = 5.2f;
    [Tooltip("Jeda singkat setelah kamera mendarat mulus di posisi kapal sebelum kendali dibuka.")]
    [SerializeField, Min(0f)] private float settleAtBoatDuration = 0.4f;

    [Header("Transisi ke Gameplay")]
    [Tooltip("Waktu penyesuaian (detik) kamera intro mengejar kamera gameplay saat server membuka kendali sebelum glide selesai. Makin besar makin lembut. Jika glide sudah selesai, kamera sudah menyatu dan transisi ini dilewati.")]
    [SerializeField, Range(0.1f, 2f)] private float handoffSmoothTime = 0.55f;


    [Header("Framing & Ketinggian (Ringan & Nyaman Dilihat)")]
    [Tooltip("Jarak kamera di depan tujuan akhir saat fase pembukaan (meter).")]
    [SerializeField, Range(8f, 45f)] private float goalFramingDistance = 24f;
    [Tooltip("Ketinggian kamera saat menampilkan tujuan akhir (meter di atas permukaan air).")]
    [SerializeField, Range(6f, 35f)] private float goalFramingHeight = 14f;
    [Tooltip("Ketinggian puncak kamera saat meluncur di tengah sungai agar pemandangan tikungan jelas & tidak bikin pusing.")]
    [SerializeField, Range(14f, 60f)] private float midRiverCruiseHeight = 32f;
    [Tooltip("Jarak pandang ke depan sepanjang arus sungai saat meluncur (meter).")]
    [SerializeField, Range(15f, 80f)] private float glideLookAheadMeters = 42f;
    [Tooltip("Amplitudo gerak menyamping halus saat menyorot tujuan akhir (meter).")]
    [SerializeField, Range(0f, 8f)] private float goalSubtleOrbitAmplitude = 3.2f;
    [Tooltip("Kecepatan smoothing rotasi kamera selama meluncur.")]
    [SerializeField, Range(2f, 14f)] private float rotationSmoothSpeed = 6.5f;

    [Header("Efisiensi Spline LUT (WebGL)")]
    [Tooltip("Jumlah titik sampel spline (192 titik = ~3 KB RAM, nol alokasi GC per frame).")]
    [SerializeField, Range(64, 384)] private int lutSampleCount = 192;

    [Header("Teks Keterangan Singkat (Opsional)")]
    [SerializeField] private bool showIntroCaption = true;
    [SerializeField] private string goalCaptionTitle = "FINAL GOAL";
    [SerializeField] private string goalCaptionSubtitle = "Reach the Duck upstream!";
    [SerializeField] private string glideCaptionSubtitle = "Heading to the boat...";

    /// <summary>Total durasi intro yang disinkronkan dengan GameSpawner di Server.</summary>
    public float TotalDuration => holdAtGoalDuration + riverGlideDuration + settleAtBoatDuration;

    private CinemachineCamera gameplayCamera;
    private CinemachineCamera introVirtualCamera;
    private GameObject introCamObject;

    private RiverPath river;
    private Transform goalTransform;
    private Transform boatTransform;

    // Flat arrays: nol alokasi GC saat runtime
    private float[] lutX;
    private float[] lutY;
    private float[] lutZ;
    private float[] lutArc;
    private bool lutReady;

    private float goalArcDist;
    private float boatArcDist;
    private Vector3 goalWorldPos;
    private Vector3 goalDirTowardBoat;

    private bool introStarted;
    private bool introCompleted;
    private float introElapsed;
    private float smoothedYaw;
    private float smoothedPitch;
    private bool rotationInitialized;

    // Caption UI ringan (dimatikan penuh setelah intro)
    private GameObject captionCanvasObj;
    private CanvasGroup captionCanvasGroup;
    private TMP_Text captionTitleText;
    private TMP_Text captionSubtitleText;

    private const int IntroCameraPriority = 100;
    private const int InactiveCameraPriority = -10;

    // Serah-terima mulus ke kamera gameplay
    private const float MaxHandoffBlendDistance = 100f;
    private bool isHandingOff;
    private float handoffElapsed;
    private Vector3 handoffVelocity;
    private Vector3 trackedVelocity;
    private Vector3 lastIntroPos;
    private bool hasLastIntroPos;

    // Pelepasan ke kamera gameplay lewat blend Cinemachine (bukan cut)
    private bool isReleasing;
    private float releaseTimer;
    private float releaseDuration;
    private bool loggedFallbackPose;

    // Awal glide: fraksi progres glide untuk meluruhkan koreksi posisi/arah pandang dari pose akhir hold
    private const float GlideStartBlendU = 0.30f;



    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Instance = null;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }

        Instance = this;
        gameplayCamera = GetComponent<CinemachineCamera>();
        if (gameplayCamera == null)
        {
            gameplayCamera = FindFirstObjectByType<CinemachineCamera>();
        }

        ResolveReferences();
        BuildSplineLut();

        if (HasValidRoute())
        {
            CreateIntroVirtualCamera();
            ParkCameraAtGoal(0f);
            if (showIntroCaption)
            {
                BuildCaptionUI();
            }
        }
    }

    private void OnEnable()
    {
        GameSpawner.OnIntroStarted += HandleIntroStarted;
        GameSpawner.OnIntroFinished += HandleIntroFinished;
    }

    private void OnDisable()
    {
        GameSpawner.OnIntroStarted -= HandleIntroStarted;
        GameSpawner.OnIntroFinished -= HandleIntroFinished;
    }

    private void Start()
    {
        if (!lutReady)
        {
            ResolveReferences();
            BuildSplineLut();
            if (HasValidRoute() && introVirtualCamera == null)
            {
                CreateIntroVirtualCamera();
                if (showIntroCaption && captionCanvasObj == null)
                {
                    BuildCaptionUI();
                }
            }
        }

        if (HasValidRoute() && introVirtualCamera != null && !introCompleted)
        {
            // Pastikan posisi awal di Tujuan Akhir sudah akurat setelah semua scene object aktif
            ParkCameraAtGoal(0f);

            // Jika GameSpawner sudah lebih dulu memicu intro atau match sebelum Start()
            if (GameSpawner.Instance != null)
            {
                if (GameSpawner.Instance.IsMatchStarted.Value)
                {
                    FinishIntroImmediately();
                }
                else if (GameSpawner.Instance.IsIntroPlaying.Value)
                {
                    HandleIntroStarted();
                }
            }
        }
        else
        {
            FinishIntroImmediately();
        }
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }

        if (introCamObject != null)
        {
            Destroy(introCamObject);
            introCamObject = null;
        }

        if (captionCanvasObj != null)
        {
            Destroy(captionCanvasObj);
            captionCanvasObj = null;
        }
    }

    private bool HasValidRoute()
    {
        return lutReady && goalTransform != null && boatTransform != null && gameplayCamera != null;
    }

    private void HandleIntroStarted()
    {
        if (introCompleted) return;

        if (!HasValidRoute())
        {
            ResolveReferences();
            BuildSplineLut();
            if (!HasValidRoute())
            {
                FinishIntroImmediately();
                return;
            }
        }

        if (introVirtualCamera == null)
        {
            CreateIntroVirtualCamera();
        }

        introStarted = true;
        introElapsed = 0f;
        rotationInitialized = false;

        if (introCamObject != null) introCamObject.SetActive(true);
        if (introVirtualCamera != null) introVirtualCamera.Priority = IntroCameraPriority;

        ParkCameraAtGoal(0f);
    }

private void HandleIntroFinished()
    {
        BeginHandoffOrFinish();
    }

/// <summary>
    /// Dipanggil saat server membuka kendali. Jika kamera intro sudah menyatu dengan kamera gameplay,
    /// langsung selesai. Jika belum (mis. sinyal server datang lebih awal), kamera mengejar kamera
    /// gameplay dengan halus alih-alih cut mendadak.
    /// </summary>
private void BeginHandoffOrFinish()
    {
        if (introCompleted || isHandingOff) return;

        if (!introStarted || introVirtualCamera == null)
        {
            FinishIntroImmediately();
            return;
        }

        GetGameplayTargetPose(out Vector3 gameplayPos, out Quaternion gameplayRot);
        Transform camT = introVirtualCamera.transform;
        float sqrDist = (camT.position - gameplayPos).sqrMagnitude;
        float angle = Quaternion.Angle(camT.rotation, gameplayRot);

        bool aligned = sqrDist < 0.0025f && angle < 0.5f;
        bool tooFar = sqrDist > MaxHandoffBlendDistance * MaxHandoffBlendDistance;

        string mode = aligned ? "sudah menyatu" : (tooFar ? "terlalu jauh, diserahkan ke blend Cinemachine" : "SmoothDamp lalu blend Cinemachine");
        Debug.Log("[RiverIntroCamera] Server membuka kendali: elapsed=" + introElapsed.ToString("F2") + "s dari " + TotalDuration.ToString("F2") + "s, jarak ke pose gameplay=" + Mathf.Sqrt(sqrDist).ToString("F1") + " m, sudut=" + angle.ToString("F1") + " derajat, mode: " + mode);

        if (aligned || tooFar)
        {
            FinishIntroImmediately();
            return;
        }

        isHandingOff = true;
        handoffElapsed = 0f;
        handoffVelocity = trackedVelocity;
    }

private void UpdateHandoff(float dt)
    {
        handoffElapsed += dt;

        GetGameplayTargetPose(out Vector3 gameplayPos, out Quaternion gameplayRot);

        if (gameplayCamera != null)
        {
            introVirtualCamera.Lens = gameplayCamera.Lens;
        }

        Transform camT = introVirtualCamera.transform;
        float smoothTime = Mathf.Max(0.05f, handoffSmoothTime);

        // Posisi: SmoothDamp melanjutkan kecepatan glide sehingga tidak ada berhenti mendadak
        Vector3 newPos = Vector3.SmoothDamp(camT.position, gameplayPos, ref handoffVelocity, smoothTime, Mathf.Infinity, dt);

        // Rotasi: smoothing eksponensial
        float rotLerp = 1f - Mathf.Exp(-(3f / smoothTime) * dt);
        Quaternion newRot = Quaternion.Slerp(camT.rotation, gameplayRot, rotLerp);

        camT.SetPositionAndRotation(newPos, newRot);

        if (captionCanvasGroup != null)
        {
            captionCanvasGroup.alpha = Mathf.MoveTowards(captionCanvasGroup.alpha, 0f, dt / smoothTime);
        }

        // Sisa selisih kecil dihaluskan oleh blend Cinemachine saat vcam dilepas (tanpa snap manual)
        bool close = (newPos - gameplayPos).sqrMagnitude < 0.04f && Quaternion.Angle(newRot, gameplayRot) < 1f;
        if (close || handoffElapsed > smoothTime * 6f)
        {
            FinishIntroImmediately();
        }
    }


private void LateUpdate()
    {
        // Tail pelepasan: vcam intro mengikuti kamera gameplay selama Brain melakukan blend
        if (isReleasing)
        {
            UpdateReleaseTail();
            return;
        }

        if (introCompleted || introVirtualCamera == null) return;

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

        // Lacak kecepatan kamera intro agar serah-terima ke gameplay tidak menyentak
        Vector3 currentCamPos = introVirtualCamera.transform.position;
        if (hasLastIntroPos && dt > 0.0001f)
        {
            trackedVelocity = (currentCamPos - lastIntroPos) / dt;
        }
        lastIntroPos = currentCamPos;
        hasLastIntroPos = true;

        // Server sudah membuka kendali: serahkan ke kamera gameplay dengan transisi mulus (bukan cut)
        if (!isHandingOff && GameSpawner.Instance != null && GameSpawner.Instance.IsMatchStarted.Value)
        {
            BeginHandoffOrFinish();
        }

        if (introCompleted) return;

        if (isHandingOff)
        {
            UpdateHandoff(dt);
            return;
        }

        // Sebelum semua pemain siap, tetap parkir kamera dengan tenang di Tujuan Akhir
        if (!introStarted)
        {
            if (GameSpawner.Instance != null && GameSpawner.Instance.IsIntroPlaying.Value)
            {
                HandleIntroStarted();
            }
            else
            {
                ParkCameraAtGoal(0f);
                UpdateCaptionVisual(0f, false);
                return;
            }
        }

        introElapsed += dt;

        // Update referensi kapal jika baru selesai di-spawn/diposisikan
        if (boatTransform == null)
        {
            ResolveReferences();
            if (boatTransform != null && lutReady)
            {
                boatArcDist = ProjectToArcDist(boatTransform.position);
            }
        }

        // Sinkronkan FOV lensa dengan kamera gameplay
        if (gameplayCamera != null)
        {
            introVirtualCamera.Lens = gameplayCamera.Lens;
        }

        // Fase 1: Menyorot tujuan akhir (Finish Goal)
        if (introElapsed <= holdAtGoalDuration)
        {
            float holdT = holdAtGoalDuration > 0.001f ? Mathf.Clamp01(introElapsed / holdAtGoalDuration) : 1f;
            ParkCameraAtGoal(holdT);
            UpdateCaptionVisual(introElapsed, true);
            return;
        }

        // Fase 2: Meluncur halus menelusuri lekukan sungai dari Tujuan Akhir -> Kapal
        float glideElapsed = introElapsed - holdAtGoalDuration;
        float glideU = riverGlideDuration > 0.001f ? Mathf.Clamp01(glideElapsed / riverGlideDuration) : 1f;

        UpdateRiverGlidePose(glideU, dt);
        UpdateCaptionVisual(introElapsed, true);

        // Fase 3: Sudah tiba mulus di pose kamera gameplay kapal -> tunggu sinyal unlock dari server
        if (introElapsed >= TotalDuration && GameSpawner.Instance == null)
        {
            // Fallback offline/editor tanpa GameSpawner
            FinishIntroImmediately();
        }
    }

private void ParkCameraAtGoal(float holdProgress01)
    {
        if (introVirtualCamera == null || !lutReady) return;
        if (!ComputeGoalHoldPose(holdProgress01, out Vector3 camPos, out Quaternion camRot)) return;

        introVirtualCamera.transform.SetPositionAndRotation(camPos, camRot);
        RotationToYawPitch(camRot, out smoothedYaw, out smoothedPitch);
        rotationInitialized = true;
    }

/// <summary>Pose kamera saat menyorot tujuan akhir. Dipakai juga untuk mengetahui pose akhir fase hold (progress = 1) sebagai titik awal glide.</summary>
    private bool ComputeGoalHoldPose(float holdProgress01, out Vector3 camPos, out Quaternion camRot)
    {
        camPos = Vector3.zero;
        camRot = Quaternion.identity;
        if (!lutReady) return false;

        Vector3 right = Vector3.Cross(Vector3.up, goalDirTowardBoat);
        if (right.sqrMagnitude < 0.0001f) right = Vector3.right;
        else right.Normalize();

        // Gerak menyamping halus agar tampilan tujuan akhir terasa hidup (kecepatan 0 di awal & akhir hold)
        float orbitOffset = Mathf.Sin((holdProgress01 - 0.5f) * Mathf.PI) * goalSubtleOrbitAmplitude;

        camPos = goalWorldPos
            + goalDirTowardBoat * goalFramingDistance
            + right * orbitOffset
            + Vector3.up * goalFramingHeight;

        Vector3 lookDir = (goalWorldPos + Vector3.up * 3.2f) - camPos;
        if (lookDir.sqrMagnitude > 0.001f)
        {
            DirectionToYawPitch(lookDir, out float yaw, out float pitch);
            camRot = Quaternion.Euler(pitch, yaw, 0f);
        }
        return true;
    }


private void UpdateRiverGlidePose(float u, float dt)
    {
        // SmootherStep: akselerasi awal lembut, meluncur menyusuri lekukan sungai, lalu melambat halus di sekitar kapal
        float easedU = SmootherStep(u);

        float totalSignedDelta = boatArcDist - goalArcDist;
        float travelSign = totalSignedDelta >= 0f ? 1f : -1f;
        float maxArc = lutArc[lutArc.Length - 1];
        float startArc = Mathf.Clamp(goalArcDist + travelSign * goalFramingDistance, 0f, maxArc);

        // Berhenti sedikit di hulu kapal agar kamera tidak menabrak kapal sebelum mengorbit ke belakangnya
        float boatApproachMargin = Mathf.Min(26f, Mathf.Abs(boatArcDist - startArc) * 0.25f);
        float endArc = Mathf.Clamp(boatArcDist - travelSign * boatApproachMargin, 0f, maxArc);

        float currentArc = Mathf.Lerp(startArc, endArc, easedU);
        Vector3 splinePos = SampleSplineByArc(currentArc);

        GetGameplayTargetPose(out Vector3 gameplayPos, out Quaternion gameplayRot);

        float baseHeight = Mathf.Lerp(goalFramingHeight, Mathf.Max(8f, gameplayPos.y - splinePos.y), easedU);
        float cruiseExtra = Mathf.Max(0f, midRiverCruiseHeight - baseHeight) * Mathf.Sin(Mathf.PI * u);
        Vector3 glidePos = new Vector3(splinePos.x, splinePos.y + baseHeight + cruiseExtra, splinePos.z);

        // Awal glide harus berangkat tepat dari pose akhir hold agar transisi bebas sentakan
        if (ComputeGoalHoldPose(1f, out Vector3 holdEndPos, out _))
        {
            Vector3 startSpline = SampleSplineByArc(startArc);
            Vector3 startBase = new Vector3(startSpline.x, startSpline.y + goalFramingHeight, startSpline.z);
            float startCorrection = 1f - SmootherStep(u / GlideStartBlendU);
            glidePos += (holdEndPos - startBase) * startCorrection;
        }

        // 1) Awal glide: putar horizontal mulus dari bebek ke arah arus sungai (bebas roll/terbalik)
        Vector3 goalLookPoint = goalWorldPos + Vector3.up * 3.2f;
        DirectionToYawPitch(goalLookPoint - glidePos, out float goalYaw, out float goalPitch);

        float lookAheadTargetArc = currentArc + travelSign * glideLookAheadMeters;
        lookAheadTargetArc = travelSign > 0f
            ? Mathf.Min(lookAheadTargetArc, boatArcDist)
            : Mathf.Max(lookAheadTargetArc, boatArcDist);
        Vector3 riverAheadPoint = SampleSplineByArc(Mathf.Clamp(lookAheadTargetArc, 0f, maxArc)) + Vector3.up * 1.5f;
        DirectionToYawPitch(riverAheadPoint - glidePos, out float riverYaw, out float riverPitch);

        const float turnToRiverEndU = 0.18f;
        float turnBlend = SmootherStep(u / turnToRiverEndU);
        float targetYaw = Mathf.LerpAngle(goalYaw, riverYaw, turnBlend);
        float targetPitch = Mathf.Lerp(goalPitch, riverPitch, turnBlend);

        if (!rotationInitialized)
        {
            smoothedYaw = targetYaw;
            smoothedPitch = targetPitch;
            rotationInitialized = true;
        }
        else
        {
            float rotLerp = 1f - Mathf.Exp(-rotationSmoothSpeed * Mathf.Max(dt, 0.0001f));
            smoothedYaw = Mathf.LerpAngle(smoothedYaw, targetYaw, rotLerp);
            smoothedPitch = Mathf.Lerp(smoothedPitch, targetPitch, rotLerp);
        }

        // 2) Akhir glide (settleStartU..1.0): mengorbit mulus lewat sisi kanan kapal ke pose kamera gameplay
        const float settleStartU = 0.72f;
        float settleBlend = u > settleStartU
            ? SmootherStep((u - settleStartU) / (1f - settleStartU))
            : 0f;

        Vector3 boatPos = boatTransform != null ? boatTransform.position : SampleSplineByArc(boatArcDist);
        Vector3 gameplayForward = gameplayRot * Vector3.forward;
        gameplayForward.y = 0f;
        Vector3 boatRight = gameplayForward.sqrMagnitude > 0.0001f
            ? Vector3.Cross(Vector3.up, gameplayForward.normalized).normalized
            : Vector3.right;

        float orbitClearance = Mathf.Sin(Mathf.PI * settleBlend) * 18f;
        Vector3 finalPos = Vector3.Lerp(glidePos, gameplayPos, settleBlend) + boatRight * orbitClearance;

        RotationToYawPitch(gameplayRot, out float gameplayYaw, out float gameplayPitch);
        float finalYaw = smoothedYaw;
        float finalPitch = Mathf.Lerp(smoothedPitch, gameplayPitch, settleBlend);

        if (u > settleStartU)
        {
            DirectionToYawPitch((boatPos + Vector3.up * 1.5f) - finalPos, out float boatLookYaw, out float _);
            float focusBoatBlend = SmootherStep((u - settleStartU) / 0.14f);
            float sweepYaw = Mathf.LerpAngle(smoothedYaw, boatLookYaw, focusBoatBlend);

            const float endAlignStartU = 0.84f;
            float endAlignBlend = u > endAlignStartU
                ? SmootherStep((u - endAlignStartU) / (1f - endAlignStartU))
                : 0f;
            finalYaw = Mathf.LerpAngle(sweepYaw, gameplayYaw, endAlignBlend);
        }

        Quaternion finalRot = Quaternion.Euler(finalPitch, finalYaw, 0f);
        introVirtualCamera.transform.SetPositionAndRotation(finalPos, finalRot);
    }

    private static void DirectionToYawPitch(Vector3 dir, out float yaw, out float pitch)
    {
        float horizontal = Mathf.Sqrt(dir.x * dir.x + dir.z * dir.z);
        yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        pitch = -Mathf.Atan2(dir.y, Mathf.Max(horizontal, 0.001f)) * Mathf.Rad2Deg;
        pitch = Mathf.Clamp(pitch, -65f, 75f);
    }

    private static void RotationToYawPitch(Quaternion rot, out float yaw, out float pitch)
    {
        DirectionToYawPitch(rot * Vector3.forward, out yaw, out pitch);
    }

private void GetGameplayTargetPose(out Vector3 pos, out Quaternion rot)
    {
        Vector3 boatPos = boatTransform != null ? boatTransform.position : Vector3.zero;

        if (gameplayCamera != null)
        {
            CameraState state = gameplayCamera.State;
            pos = state.GetFinalPosition();
            rot = state.GetFinalOrientation();

            // Pastikan pose Cinemachine valid & berada di sekitar area kapal (bukan default origin 0,0,0)
            if (IsFinite(pos) && (pos - boatPos).sqrMagnitude < 10000f)
            {
                return;
            }
        }

        if (!loggedFallbackPose)
        {
            loggedFallbackPose = true;
            Debug.LogWarning("[RiverIntroCamera] Pose kamera gameplay dari Cinemachine tidak valid, memakai pose cadangan. Intro mungkin tidak menyatu persis dengan kamera gameplay.");
        }

        // Fallback aman: menghadap hulu ke arah Bebek (Tujuan Akhir) agar tidak membalik kamera
        Vector3 toGoal = goalWorldPos - boatPos;
        toGoal.y = 0f;
        Vector3 upstream = toGoal.sqrMagnitude > 0.001f ? toGoal.normalized : Vector3.forward;
        pos = boatPos - upstream * 15f + Vector3.up * 14f;
        rot = Quaternion.LookRotation((boatPos - pos).normalized, Vector3.up);
    }

private void FinishIntroImmediately()
    {
        if (introCompleted) return;
        introCompleted = true;
        isHandingOff = false;
        introStarted = false;

        if (captionCanvasObj != null)
        {
            captionCanvasObj.SetActive(false);
        }

        if (introVirtualCamera == null || introCamObject == null || !introCamObject.activeInHierarchy)
        {
            enabled = false;
            return;
        }

        // JANGAN mematikan vcam intro di sini: Cinemachine Brain hanya bisa blend dari kamera yang masih aktif.
        // Mematikannya membuat Brain langsung CUT ke kamera gameplay. Cukup turunkan prioritas, lalu
        // biarkan vcam intro mengikuti pose kamera gameplay selama blend berlangsung (lihat UpdateReleaseTail).
        introVirtualCamera.Priority = InactiveCameraPriority;
        isReleasing = true;
        releaseTimer = 0f;
        releaseDuration = ResolveBrainBlendDuration() + 0.25f;
        // Komponen tetap enabled sampai tail selesai, lalu dimatikan agar 0 ms CPU saat gameplay.
    }

private void UpdateReleaseTail()
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        releaseTimer += dt;

        if (introVirtualCamera != null)
        {
            // Vcam intro mengikuti kamera gameplay sehingga blend Brain tidak memunculkan selisih yang terlihat.
            // Jika ada selisih kecil (damping, dsb.) Brain yang menghaluskannya.
            GetGameplayTargetPose(out Vector3 pos, out Quaternion rot);
            introVirtualCamera.transform.SetPositionAndRotation(pos, rot);

            if (gameplayCamera != null)
            {
                introVirtualCamera.Lens = gameplayCamera.Lens;
            }
        }

        if (releaseTimer >= releaseDuration)
        {
            isReleasing = false;

            if (introVirtualCamera != null) introVirtualCamera.enabled = false;
            if (introCamObject != null) introCamObject.SetActive(false);

            enabled = false;
        }
    }

    private float ResolveBrainBlendDuration()
    {
        CinemachineBrain brain = FindFirstObjectByType<CinemachineBrain>();
        if (brain == null) return 2f;
        return Mathf.Clamp(brain.DefaultBlend.Time, 0.1f, 5f);
    }


    // ------------------------------------------------------------------ SPLINE LUT (Zero-GC)

    private void ResolveReferences()
    {
        if (river == null) river = RiverPath.Main;

        if (goalTransform == null)
        {
            if (RiverFinishGoal.Instance != null)
            {
                goalTransform = RiverFinishGoal.Instance.transform;
            }
            else
            {
                RiverFinishGoal foundGoal = FindFirstObjectByType<RiverFinishGoal>();
                if (foundGoal != null) goalTransform = foundGoal.transform;
            }
        }

        if (boatTransform == null)
        {
            BoatController boat = FindFirstObjectByType<BoatController>();
            if (boat != null) boatTransform = boat.transform;
        }
    }

    private void BuildSplineLut()
    {
        lutReady = false;
        if (river == null || !river.IsValid) return;

        SplineContainer container = river.GetComponent<SplineContainer>();
        if (container == null || container.Spline == null || container.Spline.Count < 2) return;

        int count = Mathf.Clamp(lutSampleCount, 64, 384);
        lutX = new float[count];
        lutY = new float[count];
        lutZ = new float[count];
        lutArc = new float[count];

        float accum = 0f;
        float prevX = 0f;
        float prevY = 0f;
        float prevZ = 0f;

        for (int i = 0; i < count; i++)
        {
            float t = (float)i / (count - 1);
            float3 pos = container.EvaluatePosition(t);
            lutX[i] = pos.x;
            lutY[i] = pos.y;
            lutZ[i] = pos.z;

            if (i > 0)
            {
                float dx = pos.x - prevX;
                float dy = pos.y - prevY;
                float dz = pos.z - prevZ;
                accum += Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
            }

            lutArc[i] = accum;
            prevX = pos.x;
            prevY = pos.y;
            prevZ = pos.z;
        }

        lutReady = accum > 1f;
        if (!lutReady) return;

        goalWorldPos = goalTransform != null
            ? goalTransform.position
            : new Vector3(lutX[0], lutY[0], lutZ[0]);

        goalArcDist = ProjectToArcDist(goalWorldPos);
        boatArcDist = boatTransform != null
            ? ProjectToArcDist(boatTransform.position)
            : (goalArcDist < accum * 0.5f ? accum : 0f);

        // Tentukan arah aliran sungai dari Tujuan Akhir menuju Kapal (untuk menaruh kamera di depan gerbang finis)
        float travelSign = (boatArcDist >= goalArcDist) ? 1f : -1f;
        float probeArc = Mathf.Clamp(goalArcDist + travelSign * 18f, 0f, accum);
        Vector3 probePos = SampleSplineByArc(probeArc);
        Vector3 dir = probePos - goalWorldPos;
        dir.y = 0f;
        goalDirTowardBoat = dir.sqrMagnitude > 0.001f ? dir.normalized : Vector3.back;
    }

    private float ProjectToArcDist(Vector3 worldPos)
    {
        int count = lutX.Length;
        int bestIdx = 0;
        float bestSqr = float.MaxValue;

        for (int i = 0; i < count; i++)
        {
            float dx = worldPos.x - lutX[i];
            float dz = worldPos.z - lutZ[i];
            float sqr = dx * dx + dz * dz;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                bestIdx = i;
            }
        }

        return lutArc[bestIdx];
    }

    private Vector3 SampleSplineByArc(float targetArc)
    {
        int last = lutArc.Length - 1;
        if (targetArc <= 0f) return new Vector3(lutX[0], lutY[0], lutZ[0]);
        if (targetArc >= lutArc[last]) return new Vector3(lutX[last], lutY[last], lutZ[last]);

        // Binary search O(log N), nol alokasi memori
        int lo = 0;
        int hi = last;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) >> 1;
            if (lutArc[mid] <= targetArc) lo = mid;
            else hi = mid;
        }

        float segLen = lutArc[hi] - lutArc[lo];
        float frac = segLen > 1e-5f ? (targetArc - lutArc[lo]) / segLen : 0f;

        return new Vector3(
            Mathf.Lerp(lutX[lo], lutX[hi], frac),
            Mathf.Lerp(lutY[lo], lutY[hi], frac),
            Mathf.Lerp(lutZ[lo], lutZ[hi], frac)
        );
    }

    // ------------------------------------------------------------------ VIRTUAL CAMERA & CAPTION

    private void CreateIntroVirtualCamera()
    {
        if (introCamObject != null) return;

        introCamObject = new GameObject("RiverIntroVirtualCamera");
        introVirtualCamera = introCamObject.AddComponent<CinemachineCamera>();
        introVirtualCamera.Priority = IntroCameraPriority;

        if (gameplayCamera != null)
        {
            gameplayCamera.StandbyUpdate = CinemachineVirtualCameraBase.StandbyUpdateMode.Always;
            introVirtualCamera.Lens = gameplayCamera.Lens;
            introVirtualCamera.OutputChannel = gameplayCamera.OutputChannel;
        }
    }

    private void BuildCaptionUI()
    {
        captionCanvasObj = new GameObject("RiverIntroCaptionCanvas");
        captionCanvasObj.transform.SetParent(transform, false);

        Canvas canvas = captionCanvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 450;

        CanvasScaler scaler = captionCanvasObj.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        captionCanvasGroup = captionCanvasObj.AddComponent<CanvasGroup>();
        captionCanvasGroup.interactable = false;
        captionCanvasGroup.blocksRaycasts = false;
        captionCanvasGroup.alpha = 0f;

        GameObject bannerObj = new GameObject("CaptionBanner", typeof(RectTransform), typeof(Image));
        bannerObj.transform.SetParent(captionCanvasObj.transform, false);
        RectTransform bannerRt = bannerObj.GetComponent<RectTransform>();
        bannerRt.anchorMin = new Vector2(0.5f, 0f);
        bannerRt.anchorMax = new Vector2(0.5f, 0f);
        bannerRt.pivot = new Vector2(0.5f, 0f);
        bannerRt.sizeDelta = new Vector2(680f, 92f);
        bannerRt.anchoredPosition = new Vector2(0f, 44f);

        Image bannerBg = bannerObj.GetComponent<Image>();
        bannerBg.color = new Color(0.07f, 0.10f, 0.14f, 0.78f);
        bannerBg.raycastTarget = false;

        GameObject titleObj = new GameObject("CaptionTitle", typeof(RectTransform));
        titleObj.transform.SetParent(bannerObj.transform, false);
        captionTitleText = titleObj.AddComponent<TextMeshProUGUI>();
        captionTitleText.text = goalCaptionTitle;
        captionTitleText.fontSize = 28f;
        captionTitleText.fontStyle = FontStyles.Bold;
        captionTitleText.alignment = TextAlignmentOptions.Center;
        captionTitleText.color = new Color(1f, 0.86f, 0.38f, 1f);
        captionTitleText.raycastTarget = false;

        RectTransform titleRt = captionTitleText.rectTransform;
        titleRt.anchorMin = new Vector2(0f, 0.48f);
        titleRt.anchorMax = new Vector2(1f, 0.96f);
        titleRt.offsetMin = new Vector2(16f, 0f);
        titleRt.offsetMax = new Vector2(-16f, 0f);

        GameObject subObj = new GameObject("CaptionSubtitle", typeof(RectTransform));
        subObj.transform.SetParent(bannerObj.transform, false);
        captionSubtitleText = subObj.AddComponent<TextMeshProUGUI>();
        captionSubtitleText.text = goalCaptionSubtitle;
        captionSubtitleText.fontSize = 21f;
        captionSubtitleText.fontStyle = FontStyles.Normal;
        captionSubtitleText.alignment = TextAlignmentOptions.Center;
        captionSubtitleText.color = Color.white;
        captionSubtitleText.raycastTarget = false;

        RectTransform subRt = captionSubtitleText.rectTransform;
        subRt.anchorMin = new Vector2(0f, 0.06f);
        subRt.anchorMax = new Vector2(1f, 0.50f);
        subRt.offsetMin = new Vector2(16f, 0f);
        subRt.offsetMax = new Vector2(-16f, 0f);
    }

    private void UpdateCaptionVisual(float elapsed, bool active)
    {
        if (captionCanvasGroup == null) return;

        if (!active)
        {
            captionCanvasGroup.alpha = 0f;
            return;
        }

        float fadeInEnd = 0.35f;
        float fadeOutStart = holdAtGoalDuration + riverGlideDuration * 0.68f;
        float fadeOutEnd = holdAtGoalDuration + riverGlideDuration * 0.88f;

        float alpha;
        if (elapsed < fadeInEnd)
        {
            alpha = Mathf.Clamp01(elapsed / fadeInEnd);
        }
        else if (elapsed > fadeOutStart)
        {
            float span = Mathf.Max(0.1f, fadeOutEnd - fadeOutStart);
            alpha = 1f - Mathf.Clamp01((elapsed - fadeOutStart) / span);
        }
        else
        {
            alpha = 1f;
        }

        captionCanvasGroup.alpha = alpha;

        if (captionSubtitleText != null)
        {
            string desired = elapsed <= holdAtGoalDuration + 0.35f ? goalCaptionSubtitle : glideCaptionSubtitle;
            if (captionSubtitleText.text != desired)
            {
                captionSubtitleText.text = desired;
            }
        }
    }

    private static float SmootherStep(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    private static bool IsFinite(Vector3 v)
    {
        return float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}
