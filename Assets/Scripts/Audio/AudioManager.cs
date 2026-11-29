using System;
using System.Collections.Generic;
using UnityEngine;

public class AudioManager : MonoBehaviour
{
    private enum BgmDuckPhase
    {
        None,
        FadingDown,
        Holding,
        FadingUp
    }

    [Serializable]
    public class SoundEntry
    {
        public string id;
        public AudioClip clip;
        [Range(0f, 1f)] public float baseVolume = 1f;
        [Range(0.5f, 1.5f)] public float pitch = 1f;
    }

    public static AudioManager Instance { get; private set; }

    [Header("Audio Sources (Opsional - otomatis dibuat jika kosong)")]
    [SerializeField] private AudioSource bgmSource;
    [SerializeField] private AudioSource sfxSource;

    [Header("Daftar Audio (Array dengan ID)")]
    [SerializeField] private SoundEntry[] bgmList;
    [SerializeField] private SoundEntry[] sfxList;

    [Header("BGM Awal (Opsional)")]
    [SerializeField] private string defaultBgmId;

    private const string MASTER_KEY = "Audio_MasterVolume";
    private const string BGM_KEY = "Audio_BgmVolume";
    private const string SFX_KEY = "Audio_SfxVolume";

    private AudioSource sustainedSfxSource;

    private Dictionary<string, SoundEntry> bgmLookup;
    private Dictionary<string, SoundEntry> sfxLookup;

    private string currentBgmId = string.Empty;
    private float currentBgmBaseVolume = 1f;

    private string currentSustainedSfxId = string.Empty;
    private float currentSustainedBaseVolume = 1f;
    private float sustainedFadeOutRemaining = 0f;
    private float sustainedFadeOutDuration = 0f;
    private float sustainedFadeStartVolume = 0f;

    // BGM Ducking (mengecil sementara saat event penting, lalu kembali normal)
    private BgmDuckPhase bgmDuckPhase = BgmDuckPhase.None;
    private float bgmDuckMultiplier = 1f;
    private float bgmDuckTargetScale = 0.2f;
    private float bgmDuckFadeOutDuration = 0.2f;
    private float bgmDuckHoldRemaining = 0f;
    private float bgmDuckFadeInDuration = 0.9f;

    public float MasterVolume { get; private set; } = 1f;
    public float BgmVolume { get; private set; } = 0.8f;
    public float SfxVolume { get; private set; } = 1f;

    // Event untuk memberi tahu semua UI slider yang aktif saat volume berubah
    public event Action OnVolumeChanged;

    private void Awake()
    {
        // Singleton Guard: pastikan hanya ada 1 AudioManager di seluruh scene
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        SetupAudioSources();
        BuildLookups();
        LoadSavedVolumes();
    }

    private void Start()
    {
        if (!string.IsNullOrWhiteSpace(defaultBgmId))
        {
            PlayBGM(defaultBgmId);
        }
    }

    private void SetupAudioSources()
    {
        if (bgmSource == null)
        {
            bgmSource = gameObject.AddComponent<AudioSource>();
        }
        bgmSource.loop = true;
        bgmSource.playOnAwake = false;
        bgmSource.spatialBlend = 0f; // 2D Audio

        if (sfxSource == null)
        {
            sfxSource = gameObject.AddComponent<AudioSource>();
        }
        sfxSource.loop = false;
        sfxSource.playOnAwake = false;
        sfxSource.spatialBlend = 0f; // 2D Audio

        if (sustainedSfxSource == null)
        {
            sustainedSfxSource = gameObject.AddComponent<AudioSource>();
        }
        sustainedSfxSource.loop = false;
        sustainedSfxSource.playOnAwake = false;
        sustainedSfxSource.spatialBlend = 0f; // 2D Audio
    }

    private void BuildLookups()
    {
        // StringComparer.OrdinalIgnoreCase agar pencarian ID tidak sensitif huruf besar/kecil
        bgmLookup = new Dictionary<string, SoundEntry>(StringComparer.OrdinalIgnoreCase);
        if (bgmList != null)
        {
            foreach (SoundEntry entry in bgmList)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.id) || entry.clip == null) continue;
                bgmLookup[entry.id.Trim()] = entry;
            }
        }

        sfxLookup = new Dictionary<string, SoundEntry>(StringComparer.OrdinalIgnoreCase);
        if (sfxList != null)
        {
            foreach (SoundEntry entry in sfxList)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.id) || entry.clip == null) continue;
                sfxLookup[entry.id.Trim()] = entry;
            }
        }
    }

    private void LoadSavedVolumes()
    {
        MasterVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(MASTER_KEY, 1f));
        BgmVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(BGM_KEY, 0.8f));
        SfxVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(SFX_KEY, 1f));

        ApplyBgmVolume();
    }

    // --- KONTROL VOLUME DARI SLIDER ---

    public void SetMasterVolume(float value)
    {
        MasterVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat(MASTER_KEY, MasterVolume);
        ApplyBgmVolume();
        ApplySustainedSfxVolume();
        OnVolumeChanged?.Invoke();
    }

    public void SetBgmVolume(float value)
    {
        BgmVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat(BGM_KEY, BgmVolume);
        ApplyBgmVolume();
        OnVolumeChanged?.Invoke();
    }

    public void SetSfxVolume(float value)
    {
        SfxVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat(SFX_KEY, SfxVolume);
        ApplySustainedSfxVolume();
        OnVolumeChanged?.Invoke();
    }

    private void ApplyBgmVolume()
    {
        if (bgmSource != null)
        {
            bgmSource.volume = currentBgmBaseVolume * BgmVolume * MasterVolume * bgmDuckMultiplier;
        }
    }

    private void ApplySustainedSfxVolume()
    {
        if (sustainedSfxSource != null && sustainedSfxSource.isPlaying && sustainedFadeOutRemaining <= 0f)
        {
            sustainedSfxSource.volume = currentSustainedBaseVolume * SfxVolume * MasterVolume;
        }
    }

    // --- PEMANGGILAN AUDIO BERBASIS ID ---

    public void PlayBGM(string id, bool restartIfSame = false)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        string key = id.Trim();
        if (!bgmLookup.TryGetValue(key, out SoundEntry entry))
        {
            Debug.LogWarning($"[AudioManager] BGM dengan ID '{id}' tidak ditemukan di bgmList.");
            return;
        }

        // Hindari BGM terulang dari awal jika lagu yang sama sudah berputar saat pindah scene
        if (!restartIfSame && currentBgmId.Equals(key, StringComparison.OrdinalIgnoreCase) && bgmSource.isPlaying)
        {
            return;
        }

        ResetBgmDuck();
        currentBgmId = key;
        currentBgmBaseVolume = entry.baseVolume;

        bgmSource.clip = entry.clip;
        bgmSource.pitch = entry.pitch;
        ApplyBgmVolume();
        bgmSource.Play();
    }

    public void StopBGM()
    {
        ResetBgmDuck();
        if (bgmSource != null)
        {
            bgmSource.Stop();
        }
        currentBgmId = string.Empty;
    }

    /// <summary>
    /// Mengecilkan volume BGM sementara lalu mengembalikannya ke normal secara halus.
    /// </summary>
    public void DuckBGM(float targetScale = 0.2f, float holdDuration = 2.5f, float fadeOutDuration = 0.2f, float fadeInDuration = 0.9f)
    {
        if (bgmSource == null || !bgmSource.isPlaying) return;

        bgmDuckTargetScale = Mathf.Clamp01(targetScale);
        bgmDuckHoldRemaining = Mathf.Max(0f, holdDuration);
        bgmDuckFadeOutDuration = Mathf.Max(0f, fadeOutDuration);
        bgmDuckFadeInDuration = Mathf.Max(0f, fadeInDuration);

        if (bgmDuckFadeOutDuration <= 0.001f)
        {
            bgmDuckMultiplier = bgmDuckTargetScale;
            bgmDuckPhase = BgmDuckPhase.Holding;
            ApplyBgmVolume();
        }
        else
        {
            bgmDuckPhase = BgmDuckPhase.FadingDown;
        }
    }

    /// <summary>
    /// Mengecilkan BGM menyesuaikan panjang klip SFX tertentu, lalu mengembalikannya ke normal.
    /// </summary>
    public void DuckBGMForSFX(
        string sfxId,
        float targetScale = 0.2f,
        float fadeOutDuration = 0.2f,
        float fadeInDuration = 0.9f,
        float extraHoldSeconds = 0.2f,
        float fallbackHoldSeconds = 2.5f)
    {
        float clipDuration = GetSFXDuration(sfxId);
        float hold = clipDuration > 0f
            ? Mathf.Max(0.4f, clipDuration - fadeOutDuration + extraHoldSeconds)
            : fallbackHoldSeconds;

        DuckBGM(targetScale, hold, fadeOutDuration, fadeInDuration);
    }

    public float GetSFXDuration(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || sfxLookup == null) return 0f;

        if (sfxLookup.TryGetValue(id.Trim(), out SoundEntry entry) && entry.clip != null)
        {
            return entry.clip.length / Mathf.Max(0.1f, Mathf.Abs(entry.pitch));
        }

        return 0f;
    }

    public void ResetBgmDuck()
    {
        bgmDuckPhase = BgmDuckPhase.None;
        bgmDuckMultiplier = 1f;
        bgmDuckHoldRemaining = 0f;
        ApplyBgmVolume();
    }

    public void PlaySFX(string id, float randomPitchRange = 0f)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        string key = id.Trim();
        if (!sfxLookup.TryGetValue(key, out SoundEntry entry))
        {
            Debug.LogWarning($"[AudioManager] SFX dengan ID '{id}' tidak ditemukan di sfxList.");
            return;
        }

        float finalVolume = entry.baseVolume * SfxVolume * MasterVolume;
        if (finalVolume <= 0.001f) return;

        sfxSource.pitch = entry.pitch + UnityEngine.Random.Range(-randomPitchRange, randomPitchRange);
        sfxSource.PlayOneShot(entry.clip, finalVolume);
    }

    /// <summary>
    /// Plays an SFX on a dedicated stoppable channel (useful for hold/aim sounds that must stop when the action ends).
    /// </summary>
    public void PlaySustainedSFX(string id, float randomPitchRange = 0f, bool loop = false)
    {
        if (string.IsNullOrWhiteSpace(id) || sustainedSfxSource == null) return;

        string key = id.Trim();
        if (!sfxLookup.TryGetValue(key, out SoundEntry entry))
        {
            Debug.LogWarning($"[AudioManager] SFX dengan ID '{id}' tidak ditemukan di sfxList.");
            return;
        }

        float finalVolume = entry.baseVolume * SfxVolume * MasterVolume;
        if (finalVolume <= 0.001f) return;

        sustainedFadeOutRemaining = 0f;
        currentSustainedSfxId = key;
        currentSustainedBaseVolume = entry.baseVolume;

        sustainedSfxSource.Stop();
        sustainedSfxSource.clip = entry.clip;
        sustainedSfxSource.loop = loop;
        sustainedSfxSource.pitch = entry.pitch + UnityEngine.Random.Range(-randomPitchRange, randomPitchRange);
        sustainedSfxSource.volume = finalVolume;
        sustainedSfxSource.Play();
    }

    /// <summary>
    /// Stops or fades out the sustained SFX channel when its owning action finishes or cancels.
    /// </summary>
    public void StopSustainedSFX(string id = null, float fadeOutDuration = 0.06f)
    {
        if (sustainedSfxSource == null || !sustainedSfxSource.isPlaying)
        {
            currentSustainedSfxId = string.Empty;
            sustainedFadeOutRemaining = 0f;
            return;
        }

        if (!string.IsNullOrWhiteSpace(id) && !currentSustainedSfxId.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (fadeOutDuration <= 0.001f)
        {
            sustainedSfxSource.Stop();
            sustainedSfxSource.volume = 0f;
            currentSustainedSfxId = string.Empty;
            sustainedFadeOutRemaining = 0f;
            return;
        }

        if (sustainedFadeOutRemaining > 0f) return;

        sustainedFadeOutDuration = fadeOutDuration;
        sustainedFadeOutRemaining = fadeOutDuration;
        sustainedFadeStartVolume = sustainedSfxSource.volume;
    }

    private void Update()
    {
        UpdateSustainedSfxFade();
        UpdateBgmDuck();
    }

    private void UpdateSustainedSfxFade()
    {
        if (sustainedFadeOutRemaining <= 0f || sustainedSfxSource == null) return;

        sustainedFadeOutRemaining -= Time.unscaledDeltaTime;
        if (sustainedFadeOutRemaining <= 0f)
        {
            sustainedSfxSource.Stop();
            sustainedSfxSource.volume = 0f;
            currentSustainedSfxId = string.Empty;
            sustainedFadeOutRemaining = 0f;
            return;
        }

        sustainedSfxSource.volume = sustainedFadeStartVolume * Mathf.Clamp01(sustainedFadeOutRemaining / sustainedFadeOutDuration);
    }

    private void UpdateBgmDuck()
    {
        if (bgmDuckPhase == BgmDuckPhase.None) return;

        float dt = Time.unscaledDeltaTime;
        if (dt <= 0f) return;

        switch (bgmDuckPhase)
        {
            case BgmDuckPhase.FadingDown:
            {
                float speed = Mathf.Max(0.1f, (1f - bgmDuckTargetScale) / Mathf.Max(0.01f, bgmDuckFadeOutDuration));
                bgmDuckMultiplier = Mathf.MoveTowards(bgmDuckMultiplier, bgmDuckTargetScale, speed * dt);
                ApplyBgmVolume();

                if (bgmDuckMultiplier <= bgmDuckTargetScale + 0.001f)
                {
                    bgmDuckMultiplier = bgmDuckTargetScale;
                    ApplyBgmVolume();
                    bgmDuckPhase = BgmDuckPhase.Holding;
                }
                break;
            }

            case BgmDuckPhase.Holding:
            {
                bgmDuckHoldRemaining -= dt;
                if (bgmDuckHoldRemaining <= 0f)
                {
                    if (bgmDuckFadeInDuration <= 0.001f)
                    {
                        ResetBgmDuck();
                    }
                    else
                    {
                        bgmDuckPhase = BgmDuckPhase.FadingUp;
                    }
                }
                break;
            }

            case BgmDuckPhase.FadingUp:
            {
                float speed = Mathf.Max(0.1f, (1f - bgmDuckTargetScale) / Mathf.Max(0.01f, bgmDuckFadeInDuration));
                bgmDuckMultiplier = Mathf.MoveTowards(bgmDuckMultiplier, 1f, speed * dt);
                ApplyBgmVolume();

                if (bgmDuckMultiplier >= 0.999f)
                {
                    ResetBgmDuck();
                }
                break;
            }
        }
    }

    private void OnApplicationQuit()
    {
        PlayerPrefs.Save();
    }
}