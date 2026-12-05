using TMPro;
using UnityEngine;

public sealed class LoadingScreen : MonoBehaviour
{
    [SerializeField] private GameObject panel;
    [SerializeField] private TMP_Text loadingLabel;
    private const float CatchUpStepSeconds = .035f;
    private const float FirstSimulatedStepSeconds = .10f;
    private const float LastSimulatedStepSeconds = .45f;

    private int displayedPercent = -1;
    private int confirmedPercent = -1;
    private float nextStepTime;

    public void ShowProgress(bool visible, int loadedTiles, int requiredTiles)
    {
        if (visible && loadingLabel)
        {
            AnimateProgress(loadedTiles, requiredTiles);
        }
        else if (!visible)
        {
            displayedPercent = -1;
            confirmedPercent = -1;
        }

        if (panel && panel.activeSelf != visible)
        {
            panel.SetActive(visible);
        }
    }

    private void AnimateProgress(int loadedTiles, int requiredTiles)
    {
        int actual = ToPercent(loadedTiles, requiredTiles);
        int nextMilestone = ToPercent(loadedTiles + 1, requiredTiles);
        int simulatedLimit = Mathf.Max(actual, nextMilestone - 1);
        float now = Time.unscaledTime;

        if (displayedPercent < 0)
        {
            confirmedPercent = actual;
            SetPercent(actual);
            nextStepTime = now + FirstSimulatedStepSeconds;
            return;
        }

        // A real tile completion interrupts the slower simulated steps.
        if (actual != confirmedPercent)
        {
            confirmedPercent = actual;
            nextStepTime = now + CatchUpStepSeconds;
        }

        bool catchingUp = displayedPercent < actual;
        int target = catchingUp ? actual : simulatedLimit;
        if (displayedPercent >= target || now < nextStepTime) return;

        SetPercent(displayedPercent + 1);
        float progress = Mathf.InverseLerp(actual, simulatedLimit, displayedPercent);
        nextStepTime = now + (displayedPercent < actual ? CatchUpStepSeconds
            : Mathf.Lerp(FirstSimulatedStepSeconds, LastSimulatedStepSeconds, progress));
    }

    private static int ToPercent(int tiles, int requiredTiles) =>
        requiredTiles > 0 ? Mathf.Clamp(100 * tiles / requiredTiles, 0, 100) : 0;

    private void SetPercent(int percent)
    {
        displayedPercent = percent;
        loadingLabel.SetText("Loading...{0:0}%", percent);
    }
}
