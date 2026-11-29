using UnityEngine;

/// <summary>
/// Memastikan build Windows Standalone (.exe) selalu dibuka pada resolusi target 1920x1080
/// (mengatasi cache resolusi lama di Registry/PlayerPrefs) serta tetap berjalan aktif di background
/// agar koneksi multiplayer WebSocket Relay tidak terhenti saat jendela berpindah fokus.
/// </summary>
public static class StandaloneDisplaySetup
{
#if UNITY_STANDALONE && !UNITY_EDITOR
    private const int TargetWidth = 1920;
    private const int TargetHeight = 1080;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void ApplyStandaloneDisplay()
    {
        Application.runInBackground = true;
        Screen.SetResolution(TargetWidth, TargetHeight, FullScreenMode.FullScreenWindow);
    }
#endif
}

