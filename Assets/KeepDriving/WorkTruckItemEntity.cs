using UnityEngine;

namespace KeepDriving
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody))]
    public sealed class WorkTruckItemEntity : ItemEntity
    {
        public override bool CanCarry => false;
    }
}
