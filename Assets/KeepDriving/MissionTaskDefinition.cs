using UnityEngine;

namespace KeepDriving
{
    [CreateAssetMenu(menuName = "Lost Signal/Missions/Task")]
    public sealed class MissionTaskDefinition : ScriptableObject
    {
        public enum TaskKind
        {
            Arrive,
            TimedArrival,
            CollectItem
        }

        public string title;
        public TaskKind kind;
        [Tooltip("For arrival tasks, a Sites layer ID overrides the map position.")]
        public string siteId;
        public Vector2 mapPosition;
        [Min(0.1f)] public float arrivalRadius = 10f;
        [Min(1f)] public float timeLimit = 60f;
        public ItemDefinition item;
        [Min(1)] public int quantity = 1;
    }
}
