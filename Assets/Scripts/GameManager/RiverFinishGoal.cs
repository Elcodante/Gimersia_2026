using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Titik tujuan akhir (Finish Goal) di ujung hulu sungai.
/// Diletakkan di Scene Root (/) agar NetworkObject aman di multiplayer Netcode &amp; WebGL.
/// Server memverifikasi kedatangan kapal lalu menyinkronkan status selesai ke seluruh pemain.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(SphereCollider))]
public class RiverFinishGoal : NetworkBehaviour
{
    public static RiverFinishGoal Instance { get; private set; }

    /// <summary>True jika kapal sudah mencapai garis akhir pada sesi ini.</summary>
    public static bool HasFinished => Instance != null && Instance.IsGoalReached.Value;

    /// <summary>Dipicu di semua client (termasuk Host) saat garis akhir tercapai. Parameter = total waktu tempuh (detik).</summary>
    public static event Action<float> OnGoalReached;

    /// <summary>Dipicu jika waktu penyelesaian baru tiba/diperbarui setelah event finis terpicu di client.</summary>
    public static event Action<float> OnCompletionTimeUpdated;

    /// <summary>Waktu penyelesaian terbaru yang sudah tersinkronisasi dari server (detik).</summary>
    public static float CurrentCompletionSeconds => Instance != null ? Instance.LatestCompletionSeconds : 0f;

    [Header("Pengaturan Deteksi Finis")]
    [Tooltip("Radius area finis di sekitar titik tujuan (meter).")]
    [SerializeField] private float goalRadius = 14f;
    [Tooltip("Interval pengecekan jarak cadangan di server (detik) agar deteksi tetap andal di WebGL.")]
    [SerializeField] private float fallbackCheckInterval = 0.25f;

    [Header("Audio Kemenangan")]
    [Tooltip("ID SFX kemenangan di AudioManager (pastikan ID ini terdaftar di AudioManager -> Sfx List).")]
    [SerializeField] private string victorySfxId = "victory";
    [Tooltip("Kecilkan BGM sementara saat SFX kemenangan berbunyi, lalu kembalikan ke volume normal.")]
    [SerializeField] private bool duckBgmOnVictory = true;
    [Tooltip("Skala volume BGM saat dikecilkan (0.2 = 20% dari volume normal).")]
    [SerializeField, Range(0f, 1f)] private float bgmDuckScale = 0.2f;
    [Tooltip("Lama BGM ditahan kecil (detik). Isi 0 agar otomatis mengikuti durasi klip SFX kemenangan.")]
    [SerializeField, Min(0f)] private float bgmDuckHoldSeconds = 0f;
    [SerializeField, Min(0.05f)] private float bgmFadeOutSeconds = 0.2f;
    [SerializeField, Min(0.1f)] private float bgmFadeInSeconds = 0.9f;
    [Tooltip("Centang jika ingin menghentikan BGM sepenuhnya saat menang.")]
    [SerializeField] private bool stopBgmOnVictory = false;

    public NetworkVariable<bool> IsGoalReached = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public NetworkVariable<float> CompletionTimeSeconds = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public Vector3 GoalWorldPosition => transform.position;
    public float GoalRadius => goalRadius;

    private SphereCollider triggerCollider;
    private BoatController cachedBoat;
    private float elapsedMatchSeconds;
    private float syncedCompletionSeconds;
    private float fallbackCheckTimer;
    private bool notifiedLocally;
    private bool hasPlayedVictorySfx;

    private float LatestCompletionSeconds =>
        syncedCompletionSeconds > 0f ? syncedCompletionSeconds : CompletionTimeSeconds.Value;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Instance = null;
        OnGoalReached = null;
        OnCompletionTimeUpdated = null;
    }

    private void Awake()
    {
        Instance = this;
        triggerCollider = GetComponent<SphereCollider>();
        if (triggerCollider != null)
        {
            triggerCollider.isTrigger = true;
            triggerCollider.radius = goalRadius;
        }
    }

    public override void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }
        base.OnDestroy();
    }

    public override void OnNetworkSpawn()
    {
        notifiedLocally = false;
        hasPlayedVictorySfx = false;
        syncedCompletionSeconds = 0f;
        IsGoalReached.OnValueChanged += HandleGoalReachedChanged;
        CompletionTimeSeconds.OnValueChanged += HandleCompletionTimeChanged;

        if (IsServer)
        {
            elapsedMatchSeconds = 0f;
            fallbackCheckTimer = 0f;
            IsGoalReached.Value = false;
            CompletionTimeSeconds.Value = 0f;
        }
        else if (IsGoalReached.Value)
        {
            TriggerLocalGoalCallbacks(LatestCompletionSeconds);
        }
    }

    public override void OnNetworkDespawn()
    {
        IsGoalReached.OnValueChanged -= HandleGoalReachedChanged;
        CompletionTimeSeconds.OnValueChanged -= HandleCompletionTimeChanged;
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || IsGoalReached.Value) return;
        if (!GameSpawner.IsMatchReady) return;

        float dt = Time.deltaTime;
        elapsedMatchSeconds += dt;

        fallbackCheckTimer -= dt;
        if (fallbackCheckTimer <= 0f)
        {
            fallbackCheckTimer = fallbackCheckInterval;
            if (cachedBoat == null)
            {
                cachedBoat = FindFirstObjectByType<BoatController>();
            }

            if (cachedBoat != null)
            {
                Vector3 delta = cachedBoat.transform.position - transform.position;
                delta.y = 0f;
                if (delta.sqrMagnitude <= goalRadius * goalRadius)
                {
                    CompleteGoalOnServer();
                }
            }
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!IsServer || !IsSpawned || IsGoalReached.Value) return;
        if (!GameSpawner.IsMatchReady) return;

        if (other.GetComponentInParent<BoatController>() != null)
        {
            CompleteGoalOnServer();
        }
    }

    private void CompleteGoalOnServer()
    {
        if (!IsServer || IsGoalReached.Value) return;

        syncedCompletionSeconds = elapsedMatchSeconds;
        CompletionTimeSeconds.Value = elapsedMatchSeconds;
        IsGoalReached.Value = true;
        NotifyGoalReachedClientRpc(elapsedMatchSeconds);
        Debug.Log($"[RiverFinishGoal] Kapal mencapai tujuan akhir dalam {elapsedMatchSeconds:F1} detik!");
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void NotifyGoalReachedClientRpc(float completionSeconds)
    {
        if (completionSeconds > 0f)
        {
            syncedCompletionSeconds = completionSeconds;
        }

        TriggerLocalGoalCallbacks(LatestCompletionSeconds);
        if (LatestCompletionSeconds > 0f)
        {
            OnCompletionTimeUpdated?.Invoke(LatestCompletionSeconds);
        }
    }

    private void HandleGoalReachedChanged(bool previousValue, bool newValue)
    {
        if (newValue)
        {
            TriggerLocalGoalCallbacks(LatestCompletionSeconds);
        }
    }

    private void HandleCompletionTimeChanged(float previousValue, float newValue)
    {
        if (newValue > syncedCompletionSeconds)
        {
            syncedCompletionSeconds = newValue;
        }

        if (IsGoalReached.Value && LatestCompletionSeconds > 0f)
        {
            OnCompletionTimeUpdated?.Invoke(LatestCompletionSeconds);
        }
    }

    private void TriggerLocalGoalCallbacks(float completionSeconds)
    {
        if (notifiedLocally) return;
        notifiedLocally = true;

        PlayVictorySfxOnce();

        OnGoalReached?.Invoke(completionSeconds);
    }

    private void PlayVictorySfxOnce()
    {
        if (hasPlayedVictorySfx) return;
        hasPlayedVictorySfx = true;

        if (AudioManager.Instance == null) return;

        if (stopBgmOnVictory)
        {
            AudioManager.Instance.StopBGM();
        }
        else if (duckBgmOnVictory)
        {
            if (bgmDuckHoldSeconds > 0.01f)
            {
                AudioManager.Instance.DuckBGM(bgmDuckScale, bgmDuckHoldSeconds, bgmFadeOutSeconds, bgmFadeInSeconds);
            }
            else
            {
                AudioManager.Instance.DuckBGMForSFX(victorySfxId, bgmDuckScale, bgmFadeOutSeconds, bgmFadeInSeconds);
            }
        }

        if (!string.IsNullOrWhiteSpace(victorySfxId))
        {
            AudioManager.Instance.PlaySFX(victorySfxId, 0f);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.2f, 0.95f, 0.45f, 0.85f);
        Gizmos.DrawWireSphere(transform.position, goalRadius);
    }
}