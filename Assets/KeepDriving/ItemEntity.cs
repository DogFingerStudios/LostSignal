using UnityEngine;

namespace KeepDriving
{
    public abstract class ItemEntity : GameEntity
    {
        [SerializeField] private ItemDefinition definition;

        private string instanceId;
        public override string EntityId => string.IsNullOrWhiteSpace(base.EntityId)
            ? instanceId ??= System.Guid.NewGuid().ToString("N")
            : base.EntityId;

        internal void SetInstanceId(string id)
        {
            instanceId = id;
        }

        public ItemDefinition Definition => definition;
        public CharacterEntity Owner { get; private set; }
        public virtual string Details => definition ? definition.Description : string.Empty;

        internal void Store(CharacterEntity owner)
        {
            Owner = owner;
            gameObject.SetActive(false);
            transform.SetParent(owner.transform, false);
        }

        internal void Place(Vector3 position, Quaternion rotation)
        {
            Owner = null;
            transform.SetParent(null, false);
            transform.SetPositionAndRotation(position, rotation);
            gameObject.SetActive(true);
        }
    }
}
