using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

public static class BubbaDanceBake
{
    const string Output = "Assets/KeepDriving/BubbaReferenceDance";
    const float Duration = 16.25f;

    enum Gesture { Rest, Chest, Ear, Cheek, Point, Open, Overhead, Brow }

    // Times are measured from the reference. Repeated poses hold while the body keeps moving.
    static readonly (float Time, Gesture Gesture)[] Gestures =
    {
        (0, Gesture.Chest), (1.13f, Gesture.Chest), (1.56f, Gesture.Ear),
        (2.10f, Gesture.Cheek), (5.42f, Gesture.Cheek), (5.98f, Gesture.Ear),
        (6.48f, Gesture.Point), (9.93f, Gesture.Point), (10.34f, Gesture.Ear),
        (10.86f, Gesture.Rest), (11.85f, Gesture.Open), (12.38f, Gesture.Point),
        (14.64f, Gesture.Point), (15.02f, Gesture.Open), (15.48f, Gesture.Overhead),
        (15.98f, Gesture.Brow), (16.25f, Gesture.Brow)
    };

    [MenuItem("Keep Driving/Create Bubba Dance Preview")]
    static void BuildFromEditor()
    {
        const string preview = "Assets/Scenes/BubbaReferenceDancePreview.unity";
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(preview))
        {
            EditorSceneManager.OpenScene(preview);
            return;
        }
        Build();
    }

    public static void Build()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        const string bubbaAssets = "Assets/Bubba_The_Handyman/URP/";
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(bubbaAssets + "Prefabs/Handyman_ver_5.prefab");
        var bubba = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        bubba.name = "Bubba";
        bubba.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        var animator = bubba.GetComponent<Animator>();
        animator.applyRootMotion = false;
        var idle = AssetDatabase.LoadAllAssetsAtPath(bubbaAssets + "Animations/Handyman_idle_1_animation.fbx")
            .OfType<AnimationClip>().First(clip => !clip.name.StartsWith("__preview__"));
        var graph = PlayableGraph.Create();
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        var target = AnimationPlayableOutput.Create(graph, "Idle reference", animator);
        target.SetSourcePlayable(AnimationClipPlayable.Create(graph, idle));
        graph.Play();
        graph.Evaluate(0);

        Transform Bone(HumanBodyBones bone) => animator.GetBoneTransform(bone);
        var bones = bubba.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .SelectMany(renderer => renderer.bones).Where(bone => bone && bone != bubba.transform).Distinct().ToArray();
        var rest = bones.Select(bone => bone.localRotation).ToArray();
        Transform hips = Bone(HumanBodyBones.Hips), spine = Bone(HumanBodyBones.Spine), head = Bone(HumanBodyBones.Head);
        var hipsRest = hips.localPosition;
        var hipsWorld = hips.position;
        Transform leftFoot = Bone(HumanBodyBones.LeftFoot), rightFoot = Bone(HumanBodyBones.RightFoot);
        Vector3 leftFootRest = leftFoot.position, rightFootRest = rightFoot.position;
        Quaternion leftFootRotation = leftFoot.rotation, rightFootRotation = rightFoot.rotation;
        Transform leftArm = Bone(HumanBodyBones.LeftUpperArm), leftElbow = Bone(HumanBodyBones.LeftLowerArm), leftHand = Bone(HumanBodyBones.LeftHand);
        Transform rightArm = Bone(HumanBodyBones.RightUpperArm), rightElbow = Bone(HumanBodyBones.RightLowerArm), rightHand = Bone(HumanBodyBones.RightHand);
        graph.Destroy();

        var clip = new AnimationClip { name = "Bubba Reference Dance", frameRate = 30f };
        var rotations = bones.Select(_ => NewCurves(4)).ToArray();
        var translation = NewCurves(3);
        int gesture = 0;
        int sampleCount = Mathf.CeilToInt(Duration * 30);
        for (int frame = 0; frame <= sampleCount; frame++)
        {
            float time = Mathf.Min(Duration, frame / 30f);
            for (int i = 0; i < bones.Length; i++) bones[i].localRotation = rest[i];
            hips.localPosition = hipsRest;
            while (gesture + 1 < Gestures.Length - 1 && time > Gestures[gesture + 1].Time) gesture++;
            var from = Gestures[gesture];
            var to = Gestures[gesture + 1];
            float blend = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(from.Time, to.Time, time));

            float beat = time * Mathf.PI * 2f / .98f;
            float sway = Mathf.Sin(beat * .51f + .35f);
            float bounce = .5f + .5f * Mathf.Sin(beat - .6f);
            float point = Mathf.Lerp(from.Gesture == Gesture.Point ? 1 : 0, to.Gesture == Gesture.Point ? 1 : 0, blend);
            hips.position = hipsWorld + new Vector3(.075f * sway, -.04f - .035f * bounce, .014f * Mathf.Sin(beat));
            hips.rotation = Quaternion.Euler(0, -17f * point + sway * 8f, -sway * 3f) * hips.rotation;
            spine.rotation = Quaternion.Euler(3f * Mathf.Cos(beat), 9f * sway, -8f * sway) * spine.rotation;
            head.rotation = Quaternion.Euler(-3f * Mathf.Sin(beat), -8f * sway + 10f * point, -9f * sway) * head.rotation;

            SolveLimb(Bone(HumanBodyBones.LeftUpperLeg), Bone(HumanBodyBones.LeftLowerLeg), leftFoot,
                leftFootRest + Vector3.left * .085f, Vector3.forward);
            SolveLimb(Bone(HumanBodyBones.RightUpperLeg), Bone(HumanBodyBones.RightLowerLeg), rightFoot,
                rightFootRest + Vector3.right * .085f + Vector3.back * .08f, Vector3.forward);
            leftFoot.rotation = leftFootRotation;
            rightFoot.rotation = rightFootRotation;

            var start = LeftArmPose(from.Gesture);
            var end = LeftArmPose(to.Gesture);
            Vector3 shoulderToHand = Vector3.Lerp(start.Target, end.Target, blend);
            Vector3 elbowDirection = Vector3.Lerp(start.Elbow, end.Elbow, blend);
            SolveLimb(leftArm, leftElbow, leftHand, leftArm.position + shoulderToHand +
                new Vector3(.018f * sway, .018f * Mathf.Sin(beat), 0), elbowDirection);
            SolveLimb(rightArm, rightElbow, rightHand, rightArm.position +
                new Vector3(.20f + .13f * bounce, -.51f + .10f * bounce, .13f * Mathf.Sin(beat * .5f)), Vector3.forward);

            for (int i = 0; i < bones.Length; i++)
            {
                Quaternion q = bones[i].localRotation;
                for (int axis = 0; axis < 4; axis++) rotations[i][axis].AddKey(time, q[axis]);
            }
            for (int axis = 0; axis < 3; axis++) translation[axis].AddKey(time, hips.localPosition[axis]);
        }

        for (int i = 0; i < bones.Length; i++)
        {
            string path = AnimationUtility.CalculateTransformPath(bones[i], bubba.transform);
            for (int axis = 0; axis < 4; axis++)
                clip.SetCurve(path, typeof(Transform), "localRotation." + "xyzw"[axis], rotations[i][axis]);
        }
        string hipsPath = AnimationUtility.CalculateTransformPath(hips, bubba.transform);
        for (int axis = 0; axis < 3; axis++)
            clip.SetCurve(hipsPath, typeof(Transform), "localPosition." + "xyz"[axis], translation[axis]);
        clip.EnsureQuaternionContinuity();
        AssetDatabase.CreateAsset(clip, Output + ".anim");

        animator.avatar = null;
        animator.runtimeAnimatorController = AnimatorController.CreateAnimatorControllerAtPathWithClip(Output + "Preview.controller", clip);
        clip.SampleAnimation(bubba, 0);
        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Preview Floor";
        floor.transform.localScale = Vector3.one * .7f;
        floor.GetComponent<Renderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/KeepDriving/Ground.mat");
        var camera = new GameObject("Preview Camera").AddComponent<Camera>();
        camera.tag = "MainCamera";
        camera.transform.position = new Vector3(1.45f, 1.52f, 4.55f);
        camera.transform.LookAt(new Vector3(0, .96f, 0));
        camera.fieldOfView = 32f;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(.13f, .18f, .23f);
        AddLight("Key Light", new Vector3(38, -35, 0), 1.6f);
        AddLight("Fill Light", new Vector3(25, 120, 0), .7f);
        EditorSceneManager.SaveScene(scene, "Assets/Scenes/BubbaReferenceDancePreview.unity");
        AssetDatabase.SaveAssets();

        var bindings = AnimationUtility.GetCurveBindings(clip);
        if (bindings.Length < 100 || !Mathf.Approximately(clip.length, Duration))
            throw new System.InvalidOperationException("Incomplete dance clip");
        clip.SampleAnimation(bubba, 6.8f);
        Vector3 reach = leftHand.position;
        clip.SampleAnimation(bubba, 3f);
        if (Vector3.Distance(reach, leftHand.position) < .15f)
            throw new System.InvalidOperationException("The point and cheek poses did not sample distinctly");
        Debug.Log($"BUBBA_DANCE_READY duration={clip.length} curves={bindings.Length}");
    }

    static AnimationCurve[] NewCurves(int count) => Enumerable.Range(0, count).Select(_ => new AnimationCurve()).ToArray();

    static (Vector3 Target, Vector3 Elbow) LeftArmPose(Gesture gesture) => gesture switch
    {
        Gesture.Chest => (new Vector3(.13f, -.12f, .21f), new Vector3(-1, -1, 0)),
        Gesture.Ear => (new Vector3(-.02f, .20f, .075f), Vector3.left),
        Gesture.Cheek => (new Vector3(.075f, .16f, .145f), new Vector3(-.65f, -1, .1f)),
        Gesture.Point => (new Vector3(.045f, .035f, .63f), Vector3.down),
        Gesture.Open => (new Vector3(-.41f, -.31f, .30f), Vector3.down),
        Gesture.Overhead => (new Vector3(-.27f, .58f, .03f), Vector3.left),
        Gesture.Brow => (new Vector3(.12f, .26f, .16f), Vector3.left),
        _ => (new Vector3(-.18f, -.50f, .04f), Vector3.forward)
    };

    static void SolveLimb(Transform upper, Transform lower, Transform end, Vector3 target, Vector3 bend)
    {
        Vector3 offset = target - upper.position;
        Vector3 axis = offset.normalized;
        float a = Vector3.Distance(upper.position, lower.position);
        float b = Vector3.Distance(lower.position, end.position);
        float length = Mathf.Clamp(offset.magnitude, Mathf.Abs(a - b) + .0001f, a + b - .0001f);
        float along = (a * a - b * b + length * length) / (2f * length);
        Vector3 joint = upper.position + axis * along + Vector3.ProjectOnPlane(bend, axis).normalized *
            Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
        upper.rotation = Quaternion.FromToRotation(lower.position - upper.position, joint - upper.position) * upper.rotation;
        lower.rotation = Quaternion.FromToRotation(end.position - lower.position,
            upper.position + axis * length - lower.position) * lower.rotation;
    }

    static void AddLight(string name, Vector3 angles, float intensity)
    {
        var light = new GameObject(name).AddComponent<Light>();
        light.type = LightType.Directional;
        light.intensity = intensity;
        light.transform.rotation = Quaternion.Euler(angles);
    }
}
