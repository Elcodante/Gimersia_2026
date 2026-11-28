using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Spawner server-authoritative untuk sampah hanyut menggunakan DriftingTrashObjectPool.
/// Sampah muncul dari dasar di bagian tengah sungai di depan kapal, langsung mengalir mengikuti arus,
/// bertabrakan dengan kapal, lalu tenggelam kembali ke dasar sungai setelah menempuh jarak beberapa meter.
/// </summary>
[DisallowMultipleComponent]
public sealed class DriftingTrashSpawner : NetworkBehaviour
{
    [Header("Prefab & Object Pool")]
    [Tooltip("Daftar prefab model sampah yang dipakai bergantian oleh pool (mis. KalengBekas, Kayu, dll).")]
    [SerializeField] private GameObject[] trashPrefabs;
    [Tooltip("Skala visual sampah.")]
    [SerializeField, Range(0.3f, 4f)] private float trashScale = 1f;
    [Tooltip("Massa sampah saat menabrak kapal (kapal bermassa ~10).")]
    [SerializeField, Min(0.5f)] private float trashMass = 3.5f;
    [Tooltip("Kapasitas maksimal slot di Object Pool (pre-warmed).")]
    [SerializeField, Range(2, 24)] private int poolCapacity = 10;

    [Header("Pengaturan Jadwal Spawn")]
    [Tooltip("Jeda awal setelah permainan mulai sebelum sampah hanyut pertama muncul (detik).")]
    [SerializeField, Min(0f)] private float initialGraceSeconds = 5f;
    [SerializeField, Min(1f)] private float minSpawnInterval = 3.5f;
    [SerializeField, Min(1f)] private float maxSpawnInterval = 6.5f;
    [Tooltip("Jumlah maksimal sampah yang aktif bersamaan di sungai.")]
    [SerializeField, Range(1, 16)] private int maxActiveTrash = 5;

    [Header("Area Spawn Tengah Sungai & Jarak Hanyut (Meter)")]
    [Tooltip("Jarak minimum di depan kapal (arah hulu) tempat sampah muncul dari dasar sungai.")]
    [SerializeField, Min(8f)] private float spawnAheadMinMeters = 22f;
    [Tooltip("Jarak maksimum di depan kapal (arah hulu) tempat sampah muncul.")]
    [SerializeField, Min(12f)] private float spawnAheadMaxMeters = 38f;
    [Tooltip("Porsi lebar sungai dari tengah yang dipakai untuk spawn (0.45 = hanya 45% area tengah sungai).")]
    [SerializeField, Range(0.1f, 0.9f)] private float maxCenterSpawnRatio = 0.45f;
    [Tooltip("Jarak aman minimum dari tepi sungai agar menjauhi tumpukan terrain pinggiran (meter).")]
    [SerializeField, Min(0.5f)] private float bankClearanceMeters = 2.5f;
    [Tooltip("Kedalaman air minimum di atas Terrain agar tidak spawn di atas/dalam gundukan terrain pinggir sungai.")]
    [SerializeField, Min(0f)] private float minWaterDepthAtSpawn = 0.8f;
    [Tooltip("Jarak minimum hanyut mengikuti arus sebelum sampah mulai tenggelam kembali (meter).")]
    [SerializeField, Min(5f)] private float minDriftDistanceMeters = 24f;
    [Tooltip("Jarak maksimum hanyut mengikuti arus sebelum sampah mulai tenggelam kembali (meter).")]
    [SerializeField, Min(8f)] private float maxDriftDistanceMeters = 36f;
    [Tooltip("Batas waktu aman maksimal (detik) agar slot pool tetap kembali bila sampah tersangkut batu.")]
    [SerializeField, Min(8f)] private float maxActiveLifetimeSeconds = 26f;
    [Tooltip("Hentikan spawn jika kapal sudah dekat dengan titik finis (meter).")]
    [SerializeField, Min(5f)] private float stopSpawnNearGoalMeters = 28f;

    [Header("Sinkronisasi Jaringan (WebGL)")]
    [Tooltip("Frekuensi pengiriman posisi sampah yang sedang hanyut dari Server ke Client (Hz).")]
    [SerializeField, Range(5f, 25f)] private float syncRateHz = 12f;

    private DriftingTrashObjectPool pool;
    private Transform poolContainer;

    private RiverPath cachedRiver;
    private Transform cachedBoat;
    private Transform cachedGoal;
    private Terrain[] cachedTerrains = new Terrain[0];

    private float spawnTimer;
    private float syncTimer;
    private float refScanTimer;
    private bool timerInitialized;

    private readonly Collider[] overlapCheckBuffer = new Collider[8];

    private void Awake()
    {
        GameObject container = new GameObject("DriftingTrashPoolContainer");
        container.transform.SetParent(transform, false);
        poolContainer = container.transform;

        pool = new DriftingTrashObjectPool(trashPrefabs, trashScale, trashMass, poolCapacity, poolContainer);
        WaterSplashVFX.Prewarm();
    }

    public override void OnNetworkSpawn()
    {
        timerInitialized = false;
        RiverFinishGoal.OnGoalReached += HandleGoalReached;

        if (IsServer)
        {
            RefreshReferences();
            spawnTimer = initialGraceSeconds;
            timerInitialized = true;
        }

        if (RiverFinishGoal.HasFinished)
        {
            HandleGoalReached(0f);
        }
    }

    public override void OnNetworkDespawn()
    {
        RiverFinishGoal.OnGoalReached -= HandleGoalReached;
        pool?.ReleaseAll();
    }

    private void HandleGoalReached(float _)
    {
        if (pool == null) return;

        for (int i = 0; i < pool.Capacity; i++)
        {
            DriftingTrashItem item = pool.GetSlot(i);
            if (item != null && item.IsActive && item.State != DriftingTrashItem.TrashState.Sinking)
            {
                item.BeginSink();
            }
        }
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || pool == null) return;
        if (!GameSpawner.IsMatchReady) return;

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        refScanTimer -= dt;
        if (refScanTimer <= 0f)
        {
            refScanTimer = 1f;
            RefreshReferences();
        }

        if (!RiverFinishGoal.HasFinished)
        {
            if (!timerInitialized)
            {
                spawnTimer = initialGraceSeconds;
                timerInitialized = true;
            }

            spawnTimer -= dt;
            if (spawnTimer <= 0f)
            {
                spawnTimer = Random.Range(minSpawnInterval, Mathf.Max(minSpawnInterval, maxSpawnInterval));
                if (pool.ActiveCount < maxActiveTrash)
                {
                    TrySpawnDriftingTrash();
                }
            }
        }

        MonitorActiveTrashLifecycle(dt);
    }

    private void RefreshReferences()
    {
        if (cachedRiver == null) cachedRiver = RiverPath.Main;

        if (cachedBoat == null)
        {
            BoatController boat = FindFirstObjectByType<BoatController>();
            if (boat != null) cachedBoat = boat.transform;
        }

        if (cachedGoal == null && RiverFinishGoal.Instance != null)
        {
            cachedGoal = RiverFinishGoal.Instance.transform;
        }

        if (cachedTerrains == null || cachedTerrains.Length == 0)
        {
            cachedTerrains = Terrain.activeTerrains;
        }
    }

    private void TrySpawnDriftingTrash()
    {
        if (cachedRiver == null || !cachedRiver.IsValid || cachedBoat == null) return;

        if (cachedGoal != null)
        {
            float distToGoal = FlatDistance(cachedBoat.position, cachedGoal.position);
            if (distToGoal <= stopSpawnNearGoalMeters) return;
        }

        if (!TryPickSpawnSurfacePoint(out Vector3 spawnSurfacePos)) return;
        if (!pool.TryAcquire(out int slotIndex, out byte variantIndex, out _)) return;

        float yaw = Random.Range(0f, 360f);
        float targetDriftMeters = Random.Range(minDriftDistanceMeters, Mathf.Max(minDriftDistanceMeters, maxDriftDistanceMeters));
        float scaleMult = Random.Range(0.9f, 1.15f);

        SpawnTrashClientRpc((byte)slotIndex, variantIndex, spawnSurfacePos, yaw, targetDriftMeters, scaleMult);
    }

    private bool TryPickSpawnSurfacePoint(out Vector3 surfacePos)
    {
        surfacePos = Vector3.zero;

        float aheadDist = Random.Range(spawnAheadMinMeters, Mathf.Max(spawnAheadMinMeters + 1f, spawnAheadMaxMeters));
        Vector3 cursor = cachedBoat.position;
        RiverPath.Sample sample = cachedRiver.SampleAt(cursor);

        // Telusuri 3 segmen ke arah hulu (-flowVelocity) agar mengikuti tikungan sungai
        const int steps = 3;
        float stepLen = aheadDist / steps;
        Vector3 upstreamDir = Vector3.forward;

        for (int s = 0; s < steps; s++)
        {
            Vector3 dir = -sample.flowVelocity;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) break;
            upstreamDir = dir.normalized;

            cursor = sample.center + upstreamDir * stepLen;
            sample = cachedRiver.SampleAt(cursor);
        }

        Vector3 right = Vector3.Cross(Vector3.up, upstreamDir);
        if (right.sqrMagnitude < 0.0001f) right = Vector3.right;
        else right.Normalize();

        // Batasi agar hanya spawn di zona tengah sungai (jauh dari gundukan terrain tepi)
        float ratioHalf = sample.halfWidth * maxCenterSpawnRatio;
        float clearanceHalf = Mathf.Max(0.4f, sample.halfWidth - bankClearanceMeters);
        float safeHalfWidth = Mathf.Max(0.35f, Mathf.Min(ratioHalf, clearanceHalf));

        float initialLateral = Random.Range(-safeHalfWidth, safeHalfWidth);

        // Uji dari posisi acak -> lebih dekat ke tengah -> tepat di tengah jika pinggiran tertutup terrain
        float[] candidateScales = { 1f, 0.35f, 0f };
        for (int c = 0; c < candidateScales.Length; c++)
        {
            Vector3 candidate = sample.center + right * (initialLateral * candidateScales[c]);

            if (IsBeyondFinishGoal(candidate)) return false;

            RiverPath.Sample finalSample = cachedRiver.SampleAt(candidate);
            candidate.y = finalSample.center.y;

            if (!HasEnoughWaterDepthAboveTerrain(candidate)) continue;
            if (HasBlockingObstacleAt(candidate)) continue;

            surfacePos = candidate;
            return true;
        }

        return false;
    }

    private bool IsBeyondFinishGoal(Vector3 candidate)
    {
        if (cachedGoal == null) return false;

        Vector3 boatToGoal = cachedGoal.position - cachedBoat.position;
        boatToGoal.y = 0f;
        Vector3 boatToCand = candidate - cachedBoat.position;
        boatToCand.y = 0f;

        return boatToGoal.sqrMagnitude > 1f &&
               Vector3.Dot(boatToCand, boatToGoal.normalized) > boatToGoal.magnitude - 4f;
    }

    private bool HasEnoughWaterDepthAboveTerrain(Vector3 waterPoint)
    {
        if (minWaterDepthAtSpawn <= 0.01f || cachedTerrains == null) return true;

        for (int i = 0; i < cachedTerrains.Length; i++)
        {
            Terrain t = cachedTerrains[i];
            if (t == null || t.terrainData == null) continue;

            Vector3 tp = t.transform.position;
            Vector3 size = t.terrainData.size;

            if (waterPoint.x < tp.x || waterPoint.x > tp.x + size.x ||
                waterPoint.z < tp.z || waterPoint.z > tp.z + size.z)
            {
                continue;
            }

            float terrainY = t.SampleHeight(waterPoint) + tp.y;
            if (terrainY > waterPoint.y - minWaterDepthAtSpawn)
            {
                return false;
            }
        }

        return true;
    }

    private bool HasBlockingObstacleAt(Vector3 waterPoint)
    {
        int hitCount = Physics.OverlapSphereNonAlloc(
            waterPoint + Vector3.up * 0.4f,
            1.35f,
            overlapCheckBuffer,
            ~0,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < hitCount; i++)
        {
            Collider col = overlapCheckBuffer[i];
            if (col == null || col is TerrainCollider) continue;
            if (col.GetComponentInParent<RiverPath>() != null) continue;
            return true;
        }

        return false;
    }

    private void MonitorActiveTrashLifecycle(float dt)
    {
        if (pool.ActiveCount == 0) return;

        syncTimer += dt;
        bool shouldSyncThisFrame = syncTimer >= (1f / Mathf.Max(1f, syncRateHz));
        if (shouldSyncThisFrame) syncTimer = 0f;

        for (int i = 0; i < pool.Capacity; i++)
        {
            DriftingTrashItem item = pool.GetSlot(i);
            if (item == null || !item.IsActive) continue;

            if (item.IsDrifting)
            {
                bool reachedDriftLimit = item.DriftedMeters >= item.TargetDriftMeters;
                bool timedOut = item.ActiveElapsed >= maxActiveLifetimeSeconds;
                bool outOfRiver = false;

                if (cachedRiver != null && cachedRiver.IsValid)
                {
                    RiverPath.Sample s = cachedRiver.SampleAt(item.transform.position);
                    if (s.lateral > s.halfWidth + 2f)
                    {
                        outOfRiver = true;
                    }
                }

                if (reachedDriftLimit || timedOut || outOfRiver)
                {
                    SinkTrashClientRpc((byte)item.SlotIndex);
                    continue;
                }

                if (shouldSyncThisFrame)
                {
                    SyncTrashStateClientRpc((byte)item.SlotIndex, item.transform.position, item.transform.eulerAngles.y);
                }
            }
        }
    }

    [ClientRpc]
    private void SpawnTrashClientRpc(
        byte slotIndex,
        byte variantIndex,
        Vector3 surfacePos,
        float yawDegrees,
        float targetDriftMeters,
        float scaleMultiplier)
    {
        if (pool == null) return;

        DriftingTrashItem item = pool.MarkSlotActive(slotIndex);
        if (item == null) return;

        item.SpawnFromBottom(
            surfacePos,
            yawDegrees,
            targetDriftMeters,
            scaleMultiplier,
            IsServer,
            HandleTrashCompleted);
    }

    [ClientRpc]
    private void SyncTrashStateClientRpc(byte slotIndex, Vector3 pos, float yawDegrees)
    {
        if (IsServer || pool == null) return;

        DriftingTrashItem item = pool.GetSlot(slotIndex);
        if (item != null && item.IsActive)
        {
            item.ReceiveServerDriftState(pos, yawDegrees);
        }
    }

    [ClientRpc]
    private void SinkTrashClientRpc(byte slotIndex)
    {
        if (pool == null) return;

        DriftingTrashItem item = pool.GetSlot(slotIndex);
        if (item != null && item.IsActive)
        {
            item.BeginSink();
        }
    }

    private void HandleTrashCompleted(DriftingTrashItem item)
    {
        pool?.Release(item);
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }
}