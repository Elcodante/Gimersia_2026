using Unity.Cinemachine;
using UnityEngine;

/// <summary>
/// Kamera kemenangan sinematik (WebGL-friendly):
/// Aktif hanya ketika RiverFinishGoal.OnGoalReached terpanggil.
/// Memulai posisi tepat dari kamera gameplay terakhir (tanpa patah/cut kasar),
/// lalu mengorbit halus 360 derajat membingkai Bebek (tujuan akhir) dan Player di atas kapal.
/// </summary>
[DisallowMultipleComponent]
public class RiverVictoryCamera : MonoBehaviour
{
    public static RiverVictoryCamera Instance { get; private set; }

    [Header("Referensi Target (Opsional — dicari otomatis)")]
    [Tooltip("Transform objek Bebek / Tujuan Akhir. Kosong = otomatis memakai RiverFinishGoal.")]
    [SerializeField] private Transform duckTarget;
    [Tooltip("Transform Kapal / titik Player berkumpul. Kosong = otomatis memakai BoatController.")]
    [SerializeField] private Transform boatTarget;

    [Header("Pengaturan Orbit Kemenangan")]
    [Tooltip("Kecepatan putar kamera mengelilingi bebek & player (derajat/detik). Negatif = putar berlawanan arah.")]
    [SerializeField] private float orbitSpeed = 22f;
    [Tooltip("Ketinggian kamera saat mengorbit (meter di atas titik fokus).")]
    [SerializeField, Range(3f, 25f)] private float orbitHeight = 8.5f;
    [Tooltip("Jarak orbit minimum agar bebek & kapal tidak terpotong.")]
    [SerializeField, Min(5f)] private float minOrbitRadius = 11f;
    [Tooltip("Jarak orbit maksimum agar bebek & player tetap terlihat jelas.")]
    [SerializeField, Min(8f)] private float maxOrbitRadius = 22f;
    [Tooltip("Tambahan jarak ekstra di luar rentang bebek-kapal.")]
    [SerializeField, Min(2f)] private float orbitRadiusPadding = 6.5f;
    [Tooltip("Titik fokus kamera antara Kapal (0) dan Bebek (1). 0.45 = seimbang di tengah keduanya.")]
    [SerializeField, Range(0f, 1f)] private float duckFocusWeight = 0.45f;
    [Tooltip("Tinggi titik pandang di atas permukaan air/dek (meter).")]
    [SerializeField] private float focusHeightOffset = 1.4f;

    [Header("Kehalusan Transisi")]
    [Tooltip("Lama transisi halus dari sudut kamera gameplay menuju orbit kemenangan (detik).")]
    [SerializeField, Min(0.2f)] private float transitionDuration = 1.6f;

    private CinemachineCamera gameplayCamera;
    private CinemachineCamera victoryVirtualCamera;
    private GameObject victoryCamObject;

    private bool victoryStarted;
    private float elapsed;

    private Vector3 initialCamPos;
    private Quaternion initialCamRot;
    private float startYaw;
    private float startRadius;
    private float startHeight;
    private float targetOrbitRadius;
    private float currentYaw;
    private Vector3 smoothedFocus;

    private const int VictoryCameraPriority = 115;
    private const int InactiveCameraPriority = -20;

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
    }

    private void OnEnable()
    {
        RiverFinishGoal.OnGoalReached += HandleGoalReached;
    }

    private void Start()
    {
        if (RiverFinishGoal.HasFinished && !victoryStarted)
        {
            HandleGoalReached(0f);
        }
    }

    private void OnDisable()
    {
        RiverFinishGoal.OnGoalReached -= HandleGoalReached;
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }

        if (victoryCamObject != null)
        {
            Destroy(victoryCamObject);
            victoryCamObject = null;
        }
    }

    private void HandleGoalReached(float _)
    {
        if (victoryStarted) return;
        BeginVictoryOrbit();
    }

    private void BeginVictoryOrbit()
    {
        ResolveTargets();
        if (duckTarget == null && boatTarget == null) return;

        victoryStarted = true;
        elapsed = 0f;

        CreateVictoryVirtualCamera();
        CaptureGameplayStartPose();

        Vector3 focus = ComputeDesiredFocus();
        smoothedFocus = focus;

        Vector3 toCam = initialCamPos - focus;
        float horizDist = new Vector2(toCam.x, toCam.z).magnitude;
        startYaw = horizDist > 0.05f
            ? Mathf.Atan2(toCam.x, toCam.z) * Mathf.Rad2Deg
            : 180f;
        currentYaw = startYaw;
        startRadius = Mathf.Max(4f, horizDist);
        startHeight = Mathf.Max(2f, toCam.y);

        targetOrbitRadius = ComputeIdealOrbitRadius();

        victoryCamObject.SetActive(true);
        victoryVirtualCamera.Priority = VictoryCameraPriority;
        victoryVirtualCamera.transform.SetPositionAndRotation(initialCamPos, initialCamRot);
    }

    private void LateUpdate()
    {
        if (!victoryStarted || victoryVirtualCamera == null) return;

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        elapsed += dt;

        if (gameplayCamera != null)
        {
            victoryVirtualCamera.Lens = gameplayCamera.Lens;
        }

        Vector3 desiredFocus = ComputeDesiredFocus();
        smoothedFocus = Vector3.Lerp(smoothedFocus, desiredFocus, 1f - Mathf.Exp(-6f * dt));
        targetOrbitRadius = Mathf.Lerp(targetOrbitRadius, ComputeIdealOrbitRadius(), 1f - Mathf.Exp(-4f * dt));

        float blend = transitionDuration > 0.01f ? SmootherStep(elapsed / transitionDuration) : 1f;
        currentYaw += orbitSpeed * dt;

        float radius = Mathf.Lerp(startRadius, targetOrbitRadius, blend);
        float height = Mathf.Lerp(startHeight, orbitHeight, blend);

        Vector3 offset = Quaternion.Euler(0f, currentYaw, 0f) * new Vector3(0f, height, radius);
        Vector3 camPos = smoothedFocus + offset;

        Vector3 lookDir = smoothedFocus - camPos;
        Quaternion lookRot = lookDir.sqrMagnitude > 0.001f
            ? Quaternion.LookRotation(lookDir.normalized, Vector3.up)
            : initialCamRot;

        Quaternion finalRot = Quaternion.Slerp(initialCamRot, lookRot, blend);
        victoryVirtualCamera.transform.SetPositionAndRotation(camPos, finalRot);
    }

    private void ResolveTargets()
    {
        if (duckTarget == null)
        {
            if (RiverFinishGoal.Instance != null)
            {
                duckTarget = RiverFinishGoal.Instance.transform;
            }
            else
            {
                RiverFinishGoal foundGoal = FindFirstObjectByType<RiverFinishGoal>();
                if (foundGoal != null) duckTarget = foundGoal.transform;
            }
        }

        if (boatTarget == null)
        {
            BoatController boat = FindFirstObjectByType<BoatController>();
            if (boat != null) boatTarget = boat.transform;
        }
    }

    private Vector3 ComputeDesiredFocus()
    {
        Vector3 duckPos = duckTarget != null ? duckTarget.position : (boatTarget != null ? boatTarget.position : Vector3.zero);
        Vector3 boatPos = boatTarget != null ? boatTarget.position : duckPos;

        return Vector3.Lerp(boatPos, duckPos, duckFocusWeight) + Vector3.up * focusHeightOffset;
    }

    private float ComputeIdealOrbitRadius()
    {
        if (duckTarget == null || boatTarget == null) return minOrbitRadius;

        Vector3 a = duckTarget.position;
        Vector3 b = boatTarget.position;
        a.y = 0f;
        b.y = 0f;

        float separation = Vector3.Distance(a, b);
        return Mathf.Clamp(separation * 0.75f + orbitRadiusPadding, minOrbitRadius, Mathf.Max(minOrbitRadius, maxOrbitRadius));
    }

    private void CaptureGameplayStartPose()
    {
        if (gameplayCamera != null)
        {
            CameraState state = gameplayCamera.State;
            Vector3 pos = state.GetFinalPosition();
            Quaternion rot = state.GetFinalOrientation();
            if (float.IsFinite(pos.x) && float.IsFinite(pos.y) && float.IsFinite(pos.z))
            {
                initialCamPos = pos;
                initialCamRot = rot;
                return;
            }
        }

        if (Camera.main != null)
        {
            initialCamPos = Camera.main.transform.position;
            initialCamRot = Camera.main.transform.rotation;
            return;
        }

        Vector3 fallbackFocus = ComputeDesiredFocus();
        initialCamPos = fallbackFocus + new Vector3(0f, orbitHeight, -minOrbitRadius);
        initialCamRot = Quaternion.LookRotation((fallbackFocus - initialCamPos).normalized, Vector3.up);
    }

    private void CreateVictoryVirtualCamera()
    {
        if (victoryCamObject != null) return;

        victoryCamObject = new GameObject("RiverVictoryVirtualCamera");
        victoryVirtualCamera = victoryCamObject.AddComponent<CinemachineCamera>();
        victoryVirtualCamera.Priority = InactiveCameraPriority;

        if (gameplayCamera != null)
        {
            victoryVirtualCamera.Lens = gameplayCamera.Lens;
            victoryVirtualCamera.OutputChannel = gameplayCamera.OutputChannel;
        }
    }

    private static float SmootherStep(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }
}