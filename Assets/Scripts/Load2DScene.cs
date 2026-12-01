using SliceGame.Networking;
using UnityEngine;
using UnityEngine.SceneManagement;

public class Load2DScene : MonoBehaviour
{
    public string sceneName = "Game_2D";

    void Start()
    {
        if (SliceNetworkSession.Instance != null &&
            SliceNetworkSession.Instance.Role == SessionRole.Desktop2D)
        {
            return;
        }

        if (!SceneManager.GetSceneByName(sceneName).isLoaded)
            SceneManager.LoadScene(sceneName, LoadSceneMode.Additive);
    }
}
