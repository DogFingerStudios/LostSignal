using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

#if UNITY_EDITOR
    using UnityEditor;
#endif

public class SceneLoader : MonoBehaviour
{
    [SerializeField] private GameObject menuButtons;
    [SerializeField] private GameObject loadingLabel;

    public bool IsLoadingGameplay { get; private set; }

    public void LoadGameplay()
    {
        const string sceneName = "KeepDriving";
        if (IsLoadingGameplay) return;
        if (!Application.CanStreamedLevelBeLoaded(sceneName) || !menuButtons || !loadingLabel)
        {
            Debug.LogError("Gameplay scene or loading UI is missing.", this);
            return;
        }

        IsLoadingGameplay = true;
        menuButtons.SetActive(false);
        loadingLabel.SetActive(true);
        StartCoroutine(LoadAfterMenuRenders(sceneName));
    }

    private IEnumerator LoadAfterMenuRenders(string sceneName)
    {
        // Give the menu time to present the loading state before scene activation can block rendering.
        yield return null;
        yield return null;

        var operation = SceneManager.LoadSceneAsync(sceneName);
        if (operation != null)
        {
            yield return operation;
            yield break;
        }

        Debug.LogError($"Could not start loading {sceneName}.", this);
        loadingLabel.SetActive(false);
        menuButtons.SetActive(true);
        IsLoadingGameplay = false;
    }

    public void LoadScene(string sceneName)
    {
        SceneManager.LoadScene(sceneName);
    }

    public void QuitGame()
    {
#if UNITY_EDITOR
        EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    public void ReloadScene()
    {
        SceneManager.LoadScene(SceneManager.GetActiveScene().name);
    }
}
