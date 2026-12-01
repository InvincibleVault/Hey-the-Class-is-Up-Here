using UnityEngine;

/// Draws the 2D game's texture full-screen on the monitor, with black bars if the
/// monitor isn't 16:9. OnGUI draws onto the game window, never into the headset.
public class MonitorDisplay : MonoBehaviour
{
    [Tooltip("The texture the 2D game renders into (2D_Screen_RT).")]
    public Texture screenTexture;

    void OnGUI()
    {
        if (screenTexture == null || Event.current.type != EventType.Repaint) return;

        Rect full = new Rect(0, 0, Screen.width, Screen.height);

        // Black background, for the bars.
        GUI.color = Color.black;
        GUI.DrawTexture(full, Texture2D.whiteTexture);
        GUI.color = Color.white;

        // The 2D game, as large as fits without stretching.
        GUI.DrawTexture(full, screenTexture, ScaleMode.ScaleToFit, false);
    }
}