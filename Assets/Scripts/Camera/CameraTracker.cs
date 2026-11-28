using System.Collections.Generic;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Menjaga CinemachineTargetGroup tetap stabil berjangkar di kapal dan pemain yang aktif di atas dek.
/// Pemain yang terkena hempasan ikan, jatuh ke air, atau sedang interpolasi respawn langsung
/// dikeluarkan dari target grup sebelum Cinemachine membaca posisi sehingga kamera tidak pernah terpental.
/// </summary>
[DefaultExecutionOrder(-100)]
[DisallowMultipleComponent]
public class CameraTracker : MonoBehaviour
{
    private CinemachineTargetGroup targetGroup;

    [Header("Pengaturan Target Pemain")]
    [SerializeField] private float playerRadius = 1.5f;
    [SerializeField] private float boatFallbackRadius = 4.5f;
    [Tooltip("Bobot jangkar kapal agar kamera tetap tenang saat salah satu pemain terlempar di multiplayer.")]
    [SerializeField, Min(0.2f)] private float boatAnchorWeight = 2.0f;
    [Tooltip("Bobot kontribusi tiap pemain yang sedang berdiri aman di atas kapal.")]
    [SerializeField, Range(0.05f, 1.5f)] private float playerOnBoatWeight = 0.45f;
    [Tooltip("Kecepatan masuk halus bobot pemain saat respawn kembali di atas kapal.")]
    [SerializeField, Min(0.5f)] private float weightBlendSpeed = 4f;
    [Tooltip("Jeda refresh daftar pemain secara berkala (detik) agar pemain baru otomatis masuk.")]
    [SerializeField, Min(0.1f)] private float rescanInterval = 0.5f;

    [Header("Batas Aman Dek Kapal (Anti-Race Network Multiplayer)")]
    [Tooltip("Batas jarak horizontal maksimum dari pusat kapal agar pemain dianggap masih di atas dek.")]
    [SerializeField, Min(2f)] private float maxHorizontalBoatOffset = 6.5f;
    [Tooltip("Batas selisih vertikal maksimum dari pusat kapal agar pemain yang terpental/tenggelam langsung diabaikan.")]
    [SerializeField, Min(1f)] private float maxVerticalBoatOffset = 3.2f;

    private readonly List<PlayerMovement> trackedPlayers = new List<PlayerMovement>(8);
    private readonly Dictionary<Transform, float> smoothedWeights = new Dictionary<Transform, float>(8);
    private readonly List<CinemachineTargetGroup.Target> targetBuffer = new List<CinemachineTargetGroup.Target>(8);
    private readonly List<Transform> staleWeightKeys = new List<Transform>(8);

    private Transform boatTransform;
    private float rescanTimer;

    private void Awake()
    {
        targetGroup = GetComponent<CinemachineTargetGroup>();
        if (targetGroup != null)
        {
            // Wajib GroupAverage (bukan GroupCenter/BoundingBox) agar perubahan bobot selalu halus
            // dan tidak menyebabkan kotak batas melompat saat pemain keluar-masuk target grup.
            targetGroup.PositionMode = CinemachineTargetGroup.PositionModes.GroupAverage;
        }
    }

    private void Start()
    {
        FindBoat();

        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientConnectedCallback += OnClientChanged;
            NetworkManager.Singleton.OnClientDisconnectCallback += OnClientChanged;
        }

        RefreshPlayersList();
        UpdateTargetsImmediate();
    }

    private void OnDestroy()
    {
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientConnectedCallback -= OnClientChanged;
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientChanged;
        }
    }

    private void OnClientChanged(ulong clientId)
    {
        rescanTimer = 0f;
    }

    private void FindBoat()
    {
        if (boatTransform != null) return;
        BoatController boat = FindFirstObjectByType<BoatController>();
        if (boat != null) boatTransform = boat.transform;
    }

    private void RefreshPlayersList()
    {
        trackedPlayers.Clear();
        PlayerMovement[] found = FindObjectsByType<PlayerMovement>(FindObjectsSortMode.None);
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] != null && found[i].gameObject.activeInHierarchy)
            {
                trackedPlayers.Add(found[i]);
            }
        }

        PruneStaleWeightEntries();
    }

    private void PruneStaleWeightEntries()
    {
        staleWeightKeys.Clear();
        foreach (KeyValuePair<Transform, float> pair in smoothedWeights)
        {
            if (pair.Key == null) staleWeightKeys.Add(pair.Key);
        }

        for (int i = 0; i < staleWeightKeys.Count; i++)
        {
            smoothedWeights.Remove(staleWeightKeys[i]);
        }
    }

    private void LateUpdate()
    {
        if (targetGroup == null) return;

        rescanTimer -= Time.deltaTime;
        if (rescanTimer <= 0f)
        {
            rescanTimer = rescanInterval;
            FindBoat();
            RefreshPlayersList();
        }

        UpdateTargets(Time.deltaTime);
    }

    private void UpdateTargetsImmediate()
    {
        if (targetGroup == null) return;
        UpdateTargets(10f);
    }

    private void UpdateTargets(float dt)
    {
        targetBuffer.Clear();

        float blendStep = weightBlendSpeed * Mathf.Max(0f, dt);

        // 1. Selalu masukkan Kapal sebagai jangkar utama agar kamera tidak terpental saat 1 atau semua pemain terlempar
        if (boatTransform != null)
        {
            targetBuffer.Add(new CinemachineTargetGroup.Target
            {
                Object = boatTransform,
                Weight = boatAnchorWeight,
                Radius = boatFallbackRadius
            });
        }

        // 2. Hanya sertakan pemain yang benar-benar aman berdiri di atas dek kapal
        for (int i = trackedPlayers.Count - 1; i >= 0; i--)
        {
            PlayerMovement pm = trackedPlayers[i];
            if (pm == null || !pm.gameObject.activeInHierarchy)
            {
                trackedPlayers.RemoveAt(i);
                continue;
            }

            Transform t = pm.transform;
            bool isSafelyOnBoat = IsPlayerSafelyOnBoat(pm);

            if (!isSafelyOnBoat)
            {
                // Keluarkan SEGERA (bobot = 0 pada frame yang sama) agar posisi pemain yang terlempar
                // atau sedang jatuh/interpolasi network tidak pernah sempat menarik kamera ke luar kapal.
                smoothedWeights[t] = 0f;
                continue;
            }

            if (!smoothedWeights.TryGetValue(t, out float currentWeight))
            {
                // Saat pertama kali muncul di atas kapal pada awal match, langsung pakai bobot penuh
                currentWeight = playerOnBoatWeight;
            }
            else
            {
                // Setelah respawn kembali ke dek, naikkan bobot secara halus agar tidak terjadi lonjakan
                currentWeight = Mathf.MoveTowards(currentWeight, playerOnBoatWeight, blendStep);
            }

            smoothedWeights[t] = currentWeight;

            if (currentWeight > 0.001f)
            {
                targetBuffer.Add(new CinemachineTargetGroup.Target
                {
                    Object = t,
                    Weight = currentWeight,
                    Radius = playerRadius
                });
            }
        }

        targetGroup.Targets = targetBuffer;
        targetGroup.DoUpdate();
    }

    private bool IsPlayerSafelyOnBoat(PlayerMovement pm)
    {
        if (pm.IsOffBoatOrRespawning) return false;

        if (boatTransform == null) return true;

        // Pastikan pemain benar-benar ter-parent ke kapal (bukan baru dilepas oleh server)
        if (!pm.transform.IsChildOf(boatTransform)) return false;

        // Pengaman spasial anti-latency: cegah pemain yang NetworkTransform-nya masih interpolasi
        // dari air/udara ikut menarik kamera sebelum posisinya benar-benar mendarat di dek kapal.
        Vector3 delta = pm.transform.position - boatTransform.position;
        if (Mathf.Abs(delta.y) > maxVerticalBoatOffset) return false;

        float flatDistSqr = delta.x * delta.x + delta.z * delta.z;
        if (flatDistSqr > maxHorizontalBoatOffset * maxHorizontalBoatOffset) return false;

        return true;
    }
}
