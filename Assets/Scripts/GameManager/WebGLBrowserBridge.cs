using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Jembatan platform khusus WebGL untuk menyalin teks ke clipboard browser
/// dan menghentikan game WebGL dengan memunculkan tombol Play web.
/// Pada platform non-WebGL (Windows .exe / Editor), tetap memakai perilaku native.
/// </summary>
public static class WebGLBrowserBridge
{
#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void WebGLBridge_SetArmedCopyText(string text);

    [DllImport("__Internal")]
    private static extern void WebGLBridge_CopyToClipboard(string text);

    [DllImport("__Internal")]
    private static extern void WebGLBridge_QuitToPlayOverlay();
#endif

    public static void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        GUIUtility.systemCopyBuffer = text;

#if UNITY_WEBGL && !UNITY_EDITOR
        WebGLBridge_CopyToClipboard(text);
#endif
    }

    public static void SetArmedClipboardText(string text)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        WebGLBridge_SetArmedCopyText(text ?? string.Empty);
#endif
    }

    public static void QuitToWebPlayScreen()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        WebGLBridge_QuitToPlayOverlay();
#endif
    }
}

