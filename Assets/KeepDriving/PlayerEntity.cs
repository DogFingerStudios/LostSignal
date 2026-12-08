using UnityEngine;

namespace KeepDriving
{
    /// <summary>
    /// Exposes the player's position on foot and in the currently driven truck.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterController))]
    public sealed class PlayerEntity : CharacterEntity
    {
        [SerializeField] private PrototypeController controller;

        private Rigidbody DrivenTruck => controller ? controller.DrivenTruck : null;

        public bool IsDriving => DrivenTruck != null;

        public Vector3 WorldPosition
        {
            get
            {
                Rigidbody truck = DrivenTruck;
                return truck ? truck.position : transform.position;
            }
        }

        public bool TryGetMapPosition(out Vector2 position)
        {
            position = default;
            TerrainStream terrain = controller ? controller.terrainStream : null;
            if (!terrain || !terrain.HasSource || !terrain.InitialWindowReady)
            {
                return false;
            }

            position = terrain.ToMapPosition(WorldPosition);
            return true;
        }
    }
}
