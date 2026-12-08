using UnityEngine;

namespace KeepDriving
{
    [CreateAssetMenu(menuName = "Lost Signal/Item Definition")]
    public sealed class ItemDefinition : ScriptableObject
    {
        [SerializeField] private string itemName;
        [SerializeField, TextArea] private string description;
        [SerializeField] private Texture2D icon;
        [SerializeField, Min(0f)] private float capacityWattHours;

        public string ItemName => itemName;
        public string Description => description;
        public Texture2D Icon => icon;
        public float CapacityWattHours => capacityWattHours;
    }
}
