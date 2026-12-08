using System;
using UnityEngine;

namespace KeepDriving
{
    internal sealed class InventoryPanel
    {
        private int selected = -1;
        private Vector2 scroll;
        public bool IsOpen { get; private set; }

        public void Toggle()
        {
            IsOpen = !IsOpen;
        }

        public void Draw(PlayerEntity character, Func<int, bool> drop, Action close)
        {
            float width = Mathf.Min(640f, Screen.width - 24f);
            float height = Mathf.Min(400f, Screen.height - 24f);
            var bounds = new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height);
            Color oldColor = GUI.color;
            GUI.color = new Color(.065f, .14f, .12f, .97f);
            GUI.DrawTexture(bounds, Texture2D.whiteTexture);
            GUI.color = oldColor;
            GUILayout.BeginArea(new Rect(bounds.x + 16f, bounds.y + 14f, width - 32f, height - 28f));
            GUILayout.Label("INVENTORY", GUI.skin.box);
            GUILayout.BeginHorizontal();
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Width(Mathf.Min(245f, width * .42f)));
            for (int i = 0; i < character.Inventory.Count; i++)
            {
                ItemEntity item = character.Inventory[i];
                GUI.color = i == selected ? new Color(.63f, 1f, .77f) : oldColor;
                string name = item ? item.Definition.ItemName : "Empty";
                if (GUILayout.Button($"{i + 1:00}  {name}", GUILayout.Height(28f)))
                {
                    selected = i;
                }
            }
            GUI.color = oldColor;
            GUILayout.EndScrollView();
            GUILayout.BeginVertical();
            ItemEntity current = selected >= 0 ? character.Inventory[selected] : null;
            if (current)
            {
                GUILayout.Label(current.Definition.ItemName);
                if (current.Definition.Icon)
                {
                    var iconRect = GUILayoutUtility.GetRect(48f, 48f, GUILayout.ExpandWidth(false));
                    GUI.DrawTexture(iconRect, current.Definition.Icon, ScaleMode.ScaleToFit);
                }
                GUILayout.Label(current.Details);
            }
            else
            {
                GUILayout.Label("Select an occupied slot to see item details.");
            }

            GUILayout.FlexibleSpace();
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && current && !character.IsDriving;
            if (GUILayout.Button("Drop") && drop(selected))
            {
                selected = -1;
            }
            GUI.enabled = wasEnabled;
            if (GUILayout.Button("Close"))
            {
                close();
            }

            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
    }
}
