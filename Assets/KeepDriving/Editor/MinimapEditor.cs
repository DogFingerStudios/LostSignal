using UnityEditor;
using UnityEngine;

namespace KeepDriving
{
    [CustomEditor(typeof(Minimap))]
    internal sealed class MinimapEditor : UnityEditor.Editor
    {
        private void OnSceneGUI()
        {
            var view = SceneView.currentDrawingSceneView;
            if (!view || Event.current.type != EventType.Repaint) return;

            Handles.BeginGUI();
            try
            {
                ((Minimap)target).DrawScenePreview(new Rect(0, 0, view.position.width, view.position.height));
            }
            finally
            {
                Handles.EndGUI();
            }
        }
    }
}
