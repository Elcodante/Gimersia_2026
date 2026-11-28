using UnityEngine;
using UnityEngine.Video;

public class WebGLMenuVideo : MonoBehaviour
{
    [SerializeField] private VideoPlayer videoPlayer;
    [SerializeField] private string videoFileName = "mainmenu.mp4";

    private void Awake()
    {
        if (videoPlayer == null)
        {
            videoPlayer = GetComponent<VideoPlayer>();
        }
    }

    private void Start()
    {
        if (videoPlayer == null || string.IsNullOrWhiteSpace(videoFileName)) return;

        videoPlayer.source = VideoSource.Url;
        videoPlayer.url = Application.streamingAssetsPath.TrimEnd('/') + "/" + videoFileName.TrimStart('/');

        videoPlayer.playOnAwake = false;
        videoPlayer.isLooping = true;
        videoPlayer.waitForFirstFrame = false;
        videoPlayer.skipOnDrop = true;
        videoPlayer.audioOutputMode = VideoAudioOutputMode.None;

        videoPlayer.prepareCompleted += OnVideoPrepared;
        videoPlayer.errorReceived += OnVideoError;

        videoPlayer.Prepare();
    }

    private void OnDestroy()
    {
        if (videoPlayer == null) return;
        videoPlayer.prepareCompleted -= OnVideoPrepared;
        videoPlayer.errorReceived -= OnVideoError;
    }

    private void OnVideoPrepared(VideoPlayer player)
    {
        player.Play();
        Debug.Log("Main menu video started!");
    }

    private void OnVideoError(VideoPlayer player, string message)
    {
        Debug.LogError("Video Error: " + message);
    }
}
