
using UnityEngine;
using UnityEngine.Video;

public class WebGLMenuVideo : MonoBehaviour
{
    [SerializeField] private VideoPlayer videoPlayer;
    [SerializeField] private string videoFileName = "mainmenu.mp4";

    private void Start()
    {
        videoPlayer.source = VideoSource.Url;

        videoPlayer.url =
            Application.streamingAssetsPath + "/" + videoFileName;

        videoPlayer.playOnAwake = false;
        videoPlayer.isLooping = true;
        videoPlayer.audioOutputMode = VideoAudioOutputMode.None;

        videoPlayer.prepareCompleted += OnVideoPrepared;
        videoPlayer.errorReceived += OnVideoError;

        videoPlayer.Prepare();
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
