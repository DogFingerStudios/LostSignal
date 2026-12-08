using System.Collections.Generic;
using UnityEngine;

namespace KeepDriving
{
    /// <summary>
    /// Common base for the player and other characters.
    /// </summary>
    public abstract class CharacterEntity : GameEntity
    {
        private readonly ItemEntity[] inventory = new ItemEntity[10];
        public IReadOnlyList<ItemEntity> Inventory => inventory;

        internal bool TryPickUp(ItemEntity item)
        {
            if (!item || !item.CanCarry || item.Owner || !item.Definition)
            {
                return false;
            }

            for (int slot = 0; slot < inventory.Length; slot++)
            {
                if (!inventory[slot])
                {
                    item.Store(this);
                    inventory[slot] = item;
                    return true;
                }
            }

            return false;
        }

        internal bool TryDrop(int slot, Vector3 position, Quaternion rotation)
        {
            if (slot < 0 || slot >= inventory.Length || !inventory[slot])
            {
                return false;
            }

            ItemEntity item = inventory[slot];
            inventory[slot] = null;
            item.Place(position, rotation);
            return true;
        }
    }
}
