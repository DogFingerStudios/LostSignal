using UnityEngine;

namespace KeepDriving
{
    [CreateAssetMenu(menuName = "Lost Signal/Missions/Mission")]
    public sealed class MissionDefinition : ScriptableObject
    {
        public string title;
        [TextArea] public string description;
        [TextArea] public string startMessage;
        [TextArea] public string successMessage;
        [TextArea] public string failureMessage;
        public bool concurrentTasks;
        public MissionTaskDefinition[] tasks;
    }
}
