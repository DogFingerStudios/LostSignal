using System;
using System.Collections.Generic;
using UnityEngine;

namespace KeepDriving
{
    [DisallowMultipleComponent]
    public sealed class MissionManager : MonoBehaviour
    {
        private enum State
        {
            Pending,
            Active,
            Completed,
            Failed,
            Cancelled
        }

        private sealed class Objective
        {
            public MissionTaskDefinition Definition;
            public State Status;
            public Vector2 Destination;
            public float Remaining;
            public int Collected;
            public MissionWorldMarker WorldMarker;
        }

        [SerializeField] private PlayerEntity player;
        [SerializeField] private TerrainStream terrain;
        [SerializeField] private MissionDefinition initialMission;

        private readonly List<Objective> objectives = new();
        private MissionDefinition mission;
        private bool initialized;
        private bool finished;
        private string message;
        private float messageUntil;
        private GUIStyle titleStyle, bodyStyle;
        private Material markerMaterial;
        private bool markerShaderMissing;
        private static readonly Color MarkerColor = new(.36f, .96f, .75f);

        public event Action<MissionDefinition> MissionStarted;
        public event Action<MissionDefinition, bool> MissionCompleted;

        private void Update()
        {
            if (!player || !player.TryGetMapPosition(out Vector2 position))
            {
                return;
            }

            if (!initialized)
            {
                initialized = true;
                if (initialMission)
                {
                    StartMission(initialMission);
                }
            }

            if (finished || !mission)
            {
                return;
            }

            for (int index = 0; index < objectives.Count; index++)
            {
                Objective task = objectives[index];
                if (task.Status != State.Active)
                {
                    continue;
                }

                if (task.Definition.kind == MissionTaskDefinition.TaskKind.CollectItem)
                {
                    task.Collected = 0;
                    foreach (ItemEntity item in player.Inventory)
                    {
                        if (item && item.Definition == task.Definition.item)
                        {
                            task.Collected++;
                        }
                    }

                    if (task.Collected >= Mathf.Max(1, task.Definition.quantity))
                    {
                        task.Status = State.Completed;
                    }
                }
                else
                {
                    float radius = Mathf.Max(.1f, task.Definition.arrivalRadius);
                    if ((position - task.Destination).sqrMagnitude <= radius * radius)
                    {
                        task.Status = State.Completed;
                    }
                    else if (task.Definition.kind == MissionTaskDefinition.TaskKind.TimedArrival)
                    {
                        task.Remaining = Mathf.Max(0f, task.Remaining - Time.deltaTime);
                        if (task.Remaining <= 0f)
                        {
                            task.Status = State.Failed;
                            Finish(false);
                            return;
                        }
                    }
                }

                if (task.Status == State.Completed && !mission.concurrentTasks && index + 1 < objectives.Count)
                {
                    objectives[index + 1].Status = State.Active;
                    return;
                }
            }

            if (objectives.TrueForAll(task => task.Status == State.Completed))
            {
                Finish(true);
            }
        }

        public bool StartMission(MissionDefinition definition)
        {
            if (!definition || (mission && !finished) || definition.tasks == null || definition.tasks.Length == 0)
            {
                return false;
            }

            var newObjectives = new List<Objective>(definition.tasks.Length);
            foreach (MissionTaskDefinition task in definition.tasks)
            {
                if (!task || (definition.concurrentTasks && task.kind == MissionTaskDefinition.TaskKind.TimedArrival)
                    || (task.kind == MissionTaskDefinition.TaskKind.CollectItem && !task.item))
                {
                    Debug.LogWarning($"Invalid task configuration in mission '{definition.name}'.", this);
                    return false;
                }

                Vector2 destination = task.mapPosition;
                if (task.kind != MissionTaskDefinition.TaskKind.CollectItem && !string.IsNullOrWhiteSpace(task.siteId)
                    && (!terrain || !terrain.TryGetMissionSite(task.siteId, out destination)))
                {
                    Debug.LogWarning($"Mission destination site '{task.siteId}' could not be resolved.", this);
                    return false;
                }

                newObjectives.Add(new Objective
                {
                    Definition = task,
                    Destination = destination,
                    Remaining = Mathf.Max(1f, task.timeLimit),
                    Status = definition.concurrentTasks || newObjectives.Count == 0 ? State.Active : State.Pending
                });
            }

            initialized = true;
            mission = definition;
            finished = false;
            ClearWorldMarkers();
            objectives.Clear();
            objectives.AddRange(newObjectives);
            SetMessage(mission.startMessage);
            MissionStarted?.Invoke(mission);
            return true;
        }

        private void LateUpdate()
        {
            if (!terrain || !terrain.HasSource || !mission || finished)
            {
                ClearWorldMarkers();
                return;
            }

            foreach (Objective task in objectives)
            {
                if (task.Status != State.Active || task.Definition.kind == MissionTaskDefinition.TaskKind.CollectItem)
                {
                    RemoveWorldMarker(task);
                    continue;
                }

                if (!markerMaterial && !markerShaderMissing)
                {
                    Shader shader = Resources.Load<Shader>("MissionIndicator");
                    if (shader)
                    {
                        markerMaterial = new Material(shader);
                    }
                    else
                    {
                        markerShaderMissing = true;
                        Debug.LogWarning("Mission indicator shader could not be loaded.", this);
                    }
                }

                if (markerMaterial)
                {
                    task.WorldMarker ??= new MissionWorldMarker(transform, markerMaterial);
                    task.WorldMarker.Update(terrain, task.Destination, Mathf.Max(.1f, task.Definition.arrivalRadius));
                }
            }
        }

        private void ClearWorldMarkers()
        {
            foreach (Objective task in objectives)
            {
                RemoveWorldMarker(task);
            }
        }

        private static void RemoveWorldMarker(Objective task)
        {
            task.WorldMarker?.Destroy();
            task.WorldMarker = null;
        }

        private void OnDisable()
        {
            ClearWorldMarkers();
            if (markerMaterial)
            {
                Destroy(markerMaterial);
                markerMaterial = null;
            }
        }

        private void Finish(bool succeeded)
        {
            finished = true;
            foreach (Objective task in objectives)
            {
                if (task.Status == State.Active || task.Status == State.Pending)
                {
                    task.Status = State.Cancelled;
                }
            }

            SetMessage(succeeded ? mission.successMessage : mission.failureMessage);
            MissionCompleted?.Invoke(mission, succeeded);
        }

        private void SetMessage(string value)
        {
            message = value;
            messageUntil = Time.unscaledTime + 7f;
        }

        internal void DrawHud()
        {
            if (!mission || (finished && Time.unscaledTime >= messageUntil))
            {
                return;
            }

            titleStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, fontSize = 15, wordWrap = true };
            bodyStyle ??= new GUIStyle(GUI.skin.label) { wordWrap = true };
            float width = Mathf.Min(370f, Screen.width - 32f);
            GUILayout.BeginArea(new Rect(16f, 16f, width, Screen.height - 32f));
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(mission.title, titleStyle);
            if (!finished && !string.IsNullOrWhiteSpace(mission.description))
            {
                GUILayout.Label(mission.description, bodyStyle);
            }

            foreach (Objective task in objectives)
            {
                if (task.Status == State.Pending || task.Status == State.Cancelled)
                {
                    continue;
                }

                string label = task.Definition.title;
                if (task.Status == State.Active && task.Definition.kind == MissionTaskDefinition.TaskKind.TimedArrival)
                {
                    int seconds = Mathf.CeilToInt(task.Remaining);
                    label += $"   {seconds / 60:00}:{seconds % 60:00}";
                }
                else if (task.Status == State.Active && task.Definition.kind == MissionTaskDefinition.TaskKind.CollectItem)
                {
                    label += $"   {task.Collected}/{Mathf.Max(1, task.Definition.quantity)}";
                }

                Color old = GUI.contentColor;
                GUI.contentColor = MarkerColor;
                if (task.Status == State.Completed)
                {
                    GUI.contentColor = new Color(.72f, .85f, .78f);
                    label += "  (Complete)";
                }
                else if (task.Status == State.Failed)
                {
                    GUI.contentColor = new Color(1f, .55f, .49f);
                    label += "  (Failed)";
                }

                GUILayout.Label(label, bodyStyle);
                GUI.contentColor = old;
            }

            if (Time.unscaledTime < messageUntil && !string.IsNullOrWhiteSpace(message))
            {
                GUILayout.Label(message, bodyStyle);
            }

            GUILayout.EndVertical();
            GUILayout.EndArea();
        }

        internal void DrawMapObjectives(Rect map, Rect world, bool clampToEdge)
        {
            if (!mission || finished || world.width <= 0 || world.height <= 0)
            {
                return;
            }

            foreach (Objective task in objectives)
            {
                if (task.Status != State.Active || task.Definition.kind == MissionTaskDefinition.TaskKind.CollectItem)
                {
                    continue;
                }

                Vector2 destination = task.Destination;
                if (!clampToEdge && !world.Contains(destination))
                {
                    continue;
                }

                float x = map.x + (destination.x - world.x) * map.width / world.width;
                float y = map.yMax - (destination.y - world.y) * map.height / world.height;
                var position = new Vector2(Mathf.Clamp(x, map.x + 7f, map.xMax - 7f),
                    Mathf.Clamp(y, map.y + 7f, map.yMax - 7f));
                Color old = GUI.color;
                GUI.color = MarkerColor;
                GUI.DrawTexture(new Rect(position.x - 5f, position.y - 5f, 10f, 10f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, MarkerColor, 2f, 0f);
                GUI.color = old;
            }
        }
    }
}
