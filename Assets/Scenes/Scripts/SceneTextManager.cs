using UnityEngine;

public class SceneTextManager : MonoBehaviour
{
    [SerializeField] private TMPro.TextMeshProUGUI titleText;
    [SerializeField] private TMPro.TextMeshProUGUI copyrightText;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        titleText.text = LostSignal.GameGlobals.Title;
        copyrightText.text = LostSignal.GameGlobals.CopyrightText;
    }

    // Update is called once per frame
    void Update()
    {
        
    }
}
