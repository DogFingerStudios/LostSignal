using UnityEngine;

namespace KeepDriving
{
    /// <summary>
    /// Provides an authored identity and display name for a gameplay entity.
    /// </summary>
    public abstract class GameEntity : MonoBehaviour
    {
        [SerializeField] private string entityId;
        [SerializeField] private string displayName;

        public virtual string EntityId => entityId;
        public string DisplayName => displayName;
    }
}
