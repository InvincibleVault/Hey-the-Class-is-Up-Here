using UnityEngine;
using UnityEngine.SceneManagement;

public class Load2DScene : MonoBehaviour
{
    public string sceneName = "Game_2D";

    void Start()
    {
        if (!SceneManager.GetSceneByName(sceneName).isLoaded)
            SceneManager.LoadScene(sceneName, LoadSceneMode.Additive);
    }
}
