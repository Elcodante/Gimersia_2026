using System;
using UnityEngine;

/// <summary>
/// Representasi 1 unit sampah hanyut di dalam Object Pool.
/// Siklus hidup: Emerging (muncul dari dasar sungai) -> Drifting (mengalir mengikuti arus + tabrakan kapal)
/// -> Sinking (tenggelam kembali ke dasar setelah menempuh jarak N meter) -> Inactive (kembali ke pool).
/// </summary>
[DisallowMultipleComponent]
public sealed class DriftingTrashItem : MonoBehaviour
{
    public enum TrashState : byte
    {
        Inactive = 0,
        Emerging = 1,
        Drifting = 2,
        Sinking = 3
    }

    [Header("Fase Muncul & Tenggelam")]
    [SerializeField, Min(0.5f)] private float emergeStartDepth = 2.2f;
    [SerializeField, Min(0.2f)] private float emergeDuration = 0.85f;
    [SerializeField, Min(0.5f)] private float sinkEndDepth = 2.4f;
    [SerializeField, Min(0.2f)] private float sinkDuration = 1.15f;

    [Header("Mengapung & Arus Sungai")]
    [SerializeField] private float floatHeight = 0.08f;
    [SerializeField, Range(0.1f, 1.5f)] private float flowInfluence = 0.90f;
    [SerializeField] private float waterDrag = 2.4f;
    [SerializeField] private float buoyancySpring = 26f;
    [SerializeField] private float buoyancyDamping = 8.5f;
    [SerializeField] private float bobAmplitude = 0.04f;
    [SerializeField] private float bobSpeed = 1.8f;

    [Header("Sinkronisasi Client")]
    [SerializeField] private float clientSmoothTime = 0.11f;

    [Header("VFX & Audio (Opsional)")]
    [SerializeField] private bool playWaterVfx = true;
    [SerializeField, Min(0.1f)] private float emergeRippleScale = 0.95f;
    [SerializeField, Min(0.1f)] private float surfaceSplashScale = 0.85f;
    [SerializeField] private string emergeSfxId = "";
    [SerializeField] private string sinkSfxId = "";

    public int SlotIndex { get; private set; } = -1;
    public TrashState State { get; private set; } = TrashState.Inactive;
    public bool IsActive => State != TrashState.Inactive;
    public bool IsDrifting => State == TrashState.Drifting;
    public float DriftedMeters { get; private set; }
    public float TargetDriftMeters { get; private set; }
    public float ActiveElapsed { get; private set; }

    private Rigidbody rb;
    private Collider[] cachedColliders = new Collider[0];
    private Transform visualRoot;
    private Vector3 visualBaseLocalScale = Vector3.one;

    private RiverPath cachedRiver;
    private bool isServerAuthority;

    private Vector3 emergeSurfacePos;
    private float stateElapsed;
    private float targetYaw;
    private float bobPhase;
    private bool playedSurfaceBreakVfx;

    // Sink state
    private Vector3 sinkStartPos;
    private Quaternion sinkStartRot;
    private float sinkWaterY;

    // Client interpolation
    private Vector3 serverTargetPos;
    private float serverTargetYaw;
    private bool hasServerSync;
    private Vector3 clientVel;
    private float clientYawVel;

    private Action<DriftingTrashItem> onCompleted;

    public void Configure(int slotIndex, Rigidbody rigidbodyRef, Collider[] collidersRef, Transform visualTransform)
    {
        SlotIndex = slotIndex;
        rb = rigidbodyRef;
        cachedColliders = collidersRef ?? new Collider[0];
        visualRoot = visualTransform;
        if (visualRoot != null)
        {
            visualBaseLocalScale = visualRoot.localScale;
        }
        bobPhase = (slotIndex * 1.37f) % (Mathf.PI * 2f);
    }

    public void SpawnFromBottom(
        Vector3 surfacePos,
        float yawDegrees,
        float driftMetersLimit,
        float scaleMultiplier,
        bool asServer,
        Action<DriftingTrashItem> completedCallback)
    {
        cachedRiver = RiverPath.Main;
        isServerAuthority = asServer;
        onCompleted = completedCallback;

        emergeSurfacePos = surfacePos;
        targetYaw = yawDegrees;
        TargetDriftMeters = Mathf.Max(4f, driftMetersLimit);
        DriftedMeters = 0f;
        ActiveElapsed = 0f;
        stateElapsed = 0f;
        playedSurfaceBreakVfx = false;
        hasServerSync = false;
        clientVel = Vector3.zero;
        clientYawVel = 0f;

        if (visualRoot != null)
        {
            visualRoot.localScale = visualBaseLocalScale * Mathf.Max(0.2f, scaleMultiplier);
            visualRoot.localRotation = Quaternion.identity;
        }

        Vector3 startPos = new Vector3(surfacePos.x, surfacePos.y - emergeStartDepth, surfacePos.z);
        Quaternion startRot = Quaternion.Euler(0f, yawDegrees, 0f);

        transform.SetPositionAndRotation(startPos, startRot);
        serverTargetPos = surfacePos + Vector3.up * floatHeight;
        serverTargetYaw = yawDegrees;

        if (rb != null)
        {
            rb.isKinematic = true;
            rb.position = startPos;
            rb.rotation = startRot;
        }

        // Collider baru aktif saat sudah hampir menembus permukaan agar tidak nyangkut dari dasar
        SetCollidersEnabled(false);

        State = TrashState.Emerging;
        gameObject.SetActive(true);

        if (playWaterVfx)
        {
            WaterSplashVFX.PlayRipple(surfacePos + Vector3.up * 0.03f, emergeRippleScale);
        }

        if (!string.IsNullOrEmpty(emergeSfxId) && AudioManager.Instance != null)
        {
            AudioManager.Instance.PlaySFX(emergeSfxId, 0.08f);
        }
    }

    public void ReceiveServerDriftState(Vector3 pos, float yaw)
    {
        if (isServerAuthority || State == TrashState.Inactive || State == TrashState.Sinking) return;
        serverTargetPos = pos;
        serverTargetYaw = yaw;
        hasServerSync = true;
    }

    public void BeginSink()
    {
        if (State == TrashState.Inactive || State == TrashState.Sinking) return;

        State = TrashState.Sinking;
        stateElapsed = 0f;
        sinkStartPos = rb != null && !rb.isKinematic ? rb.position : transform.position;
        sinkStartRot = transform.rotation;
        sinkWaterY = SampleWaterY(sinkStartPos);

        if (rb != null)
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.isKinematic = true;
        }

        SetCollidersEnabled(false);

        if (playWaterVfx)
        {
            WaterSplashVFX.PlayRipple(new Vector3(sinkStartPos.x, sinkWaterY + 0.03f, sinkStartPos.z), emergeRippleScale);
        }

        if (!string.IsNullOrEmpty(sinkSfxId) && AudioManager.Instance != null)
        {
            AudioManager.Instance.PlaySFX(sinkSfxId, 0.08f);
        }
    }

    public void ForceDeactivate()
    {
        State = TrashState.Inactive;
        onCompleted = null;
        SetCollidersEnabled(false);

        if (rb != null)
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.isKinematic = true;
        }

        if (visualRoot != null)
        {
            visualRoot.localScale = visualBaseLocalScale;
            visualRoot.localRotation = Quaternion.identity;
        }

        if (gameObject.activeSelf)
        {
            gameObject.SetActive(false);
        }
    }

    private void Update()
    {
        if (State == TrashState.Inactive) return;

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        ActiveElapsed += dt;

        switch (State)
        {
            case TrashState.Emerging:
                UpdateEmerging(dt);
                break;

            case TrashState.Drifting:
                if (!isServerAuthority && hasServerSync)
                {
                    Vector3 smoothed = Vector3.SmoothDamp(transform.position, serverTargetPos, ref clientVel, clientSmoothTime);
                    float yaw = Mathf.SmoothDampAngle(transform.eulerAngles.y, serverTargetYaw, ref clientYawVel, clientSmoothTime);
                    transform.SetPositionAndRotation(smoothed, Quaternion.Euler(0f, yaw, 0f));
                }
                break;

            case TrashState.Sinking:
                UpdateSinking(dt);
                break;
        }
    }

    private void FixedUpdate()
    {
        if (!isServerAuthority || State != TrashState.Drifting || rb == null || rb.isKinematic) return;

        float dt = Time.fixedDeltaTime;
        Vector3 pos = rb.position;
        if (!IsFinite(pos))
        {
            rb.linearVelocity = Vector3.zero;
            return;
        }

        if (cachedRiver == null) cachedRiver = RiverPath.Main;

        Vector3 flow = Vector3.zero;
        if (cachedRiver != null && cachedRiver.IsValid)
        {
            RiverPath.Sample s = cachedRiver.SampleAt(pos);
            flow = s.flowVelocity * flowInfluence;
            flow.y = 0f;
            if (!IsFinite(flow)) flow = Vector3.zero;

            float bob = Mathf.Sin(Time.time * bobSpeed + bobPhase) * bobAmplitude;
            float targetY = s.center.y + floatHeight + bob;
            float spring = (targetY - pos.y) * buoyancySpring - rb.linearVelocity.y * buoyancyDamping;
            if (float.IsFinite(spring))
            {
                rb.AddForce(Vector3.up * spring, ForceMode.Acceleration);
            }
        }

        Vector3 vel = rb.linearVelocity;
        if (!IsFinite(vel))
        {
            vel = Vector3.zero;
            rb.linearVelocity = Vector3.zero;
        }

        Vector3 flatVel = new Vector3(vel.x, 0f, vel.z);
        rb.AddForce((flow - flatVel) * waterDrag, ForceMode.Acceleration);

        // Catat jarak tempuh horizontal aktual selama hanyut
        DriftedMeters += flatVel.magnitude * dt;
    }

    private void UpdateEmerging(float dt)
    {
        stateElapsed += dt;
        float dur = Mathf.Max(0.1f, emergeDuration);
        float t = Mathf.Clamp01(stateElapsed / dur);
        float ease = 1f - (1f - t) * (1f - t) * (1f - t); // EaseOutCubic

        // Sudah mulai bergerak mengikuti arus sejak muncul dari dasar
        Vector3 flow = SampleFlatFlow(emergeSurfacePos);
        emergeSurfacePos += flow * (dt * Mathf.Lerp(0.35f, 1f, t));

        float waterY = SampleWaterY(emergeSurfacePos);
        float startY = waterY - emergeStartDepth;
        float targetY = waterY + floatHeight;
        float curY = Mathf.Lerp(startY, targetY, ease);

        Vector3 nextPos = new Vector3(emergeSurfacePos.x, curY, emergeSurfacePos.z);
        Quaternion nextRot = Quaternion.Euler(0f, targetYaw, 0f);
        transform.SetPositionAndRotation(nextPos, nextRot);

        if (!playedSurfaceBreakVfx && curY >= waterY - 0.1f)
        {
            playedSurfaceBreakVfx = true;
            SetCollidersEnabled(true);

            if (playWaterVfx)
            {
                WaterSplashVFX.PlayEntrySplash(new Vector3(nextPos.x, waterY + 0.03f, nextPos.z), surfaceSplashScale);
            }
        }

        if (t >= 1f)
        {
            EnterDriftingState(flow);
        }
    }

    private void EnterDriftingState(Vector3 initialFlow)
    {
        State = TrashState.Drifting;
        stateElapsed = 0f;
        SetCollidersEnabled(true);

        if (isServerAuthority && rb != null)
        {
            rb.isKinematic = false;
            rb.linearVelocity = initialFlow;
            rb.angularVelocity = new Vector3(0f, UnityEngine.Random.Range(-0.6f, 0.6f), 0f);
        }
    }

    private void UpdateSinking(float dt)
    {
        stateElapsed += dt;
        float dur = Mathf.Max(0.1f, sinkDuration);
        float t = Mathf.Clamp01(stateElapsed / dur);
        float easeIn = t * t;

        Vector3 flow = SampleFlatFlow(transform.position);
        Vector3 curHoriz = new Vector3(transform.position.x, 0f, transform.position.z) + flow * (dt * (1f - t * 0.7f));
        float curY = Mathf.Lerp(sinkStartPos.y, sinkWaterY - sinkEndDepth, easeIn);

        transform.position = new Vector3(curHoriz.x, curY, curHoriz.z);
        transform.rotation = sinkStartRot * Quaternion.Euler(t * 24f, 0f, t * 18f);

        if (t >= 1f)
        {
            CompleteAndReturnToPool();
        }
    }

    private void CompleteAndReturnToPool()
    {
        State = TrashState.Inactive;
        SetCollidersEnabled(false);
        gameObject.SetActive(false);

        Action<DriftingTrashItem> cb = onCompleted;
        onCompleted = null;
        cb?.Invoke(this);
    }

    private void SetCollidersEnabled(bool enabledState)
    {
        for (int i = 0; i < cachedColliders.Length; i++)
        {
            if (cachedColliders[i] != null)
            {
                cachedColliders[i].enabled = enabledState;
            }
        }
    }

    private Vector3 SampleFlatFlow(Vector3 pos)
    {
        if (cachedRiver == null) cachedRiver = RiverPath.Main;
        if (cachedRiver != null && cachedRiver.IsValid)
        {
            Vector3 f = cachedRiver.SampleAt(pos).flowVelocity * flowInfluence;
            f.y = 0f;
            if (IsFinite(f)) return f;
        }
        return Vector3.zero;
    }

    private float SampleWaterY(Vector3 pos)
    {
        if (cachedRiver == null) cachedRiver = RiverPath.Main;
        if (cachedRiver != null && cachedRiver.IsValid)
        {
            float wy = cachedRiver.SampleAt(pos).center.y;
            if (float.IsFinite(wy)) return wy;
        }
        return emergeSurfacePos.y;
    }

    private static bool IsFinite(Vector3 v)
    {
        return float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}