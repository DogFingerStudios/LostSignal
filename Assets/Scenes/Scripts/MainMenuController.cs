using UnityEngine;
#if UNITY_EDITOR
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
#endif

public class MainMenuController : MonoBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }


    void Update()
    {
#if UNITY_EDITOR
        if (Mouse.current?.rightButton.wasPressedThisFrame == true
            && FindFirstObjectByType<SceneLoader>()?.IsLoadingGameplay != true)
        {
            SceneManager.LoadScene("SplashScreen");
        }
#endif
    }
}
