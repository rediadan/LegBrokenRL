using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using CrawlerGaitWideResearch;

namespace CrawlerReferenceGait.Editor
{
    /// <summary>
    /// Builds an editable, kinematic reference clip from the existing three-link
    /// Crawler visual rig. This is a preview, not an AMP training implementation.
    /// </summary>
    public static class CrawlerFastLongStrideGaitBuilder
    {
        const string AssetRoot = "Assets/CrawlerReferenceGait";
        const string AnimationFolder = AssetRoot + "/Animations";
        const string SceneFolder = AssetRoot + "/Scenes";
        const string Materials = "Assets/ML-Agents/Examples/SharedAssets/Materials/";
        const float CycleSeconds = 1.35f;
        const float StanceFraction = 0.75f;
        const float StrideLength = 1.0f;
        const float SwingFootLift = 0.28f;
        const float FootSpread = 1.70f;
        const float FootHeight = 0.02f;
        const int Samples = 108;
        static readonly float[] PhaseOffsets = { 0f, 0.5f, 0.75f, 0.25f };
        static readonly Vector2[] Signs = {
            new Vector2(1f, -1f), new Vector2(-1f, -1f),
            new Vector2(-1f, 1f), new Vector2(1f, 1f)
        };

        sealed class Leg
        {
            public Transform upper, lower, distal;
            public Vector3 hipAnchor, kneeAnchor, ankleAnchor;
            public Vector3 hipBodyLocal;
            public float upperLength, lowerLength, distalLength;
        }

        sealed class Track
        {
            public Transform target;
            public readonly float[][] values = new float[7][];
            Quaternion previous;
            bool hasPrevious;

            public Track(Transform value)
            {
                target = value;
                for (int i = 0; i < values.Length; i++) values[i] = new float[Samples + 1];
            }

            public void Add(int index)
            {
                var p = target.localPosition;
                var q = target.localRotation;
                if (hasPrevious && Quaternion.Dot(previous, q) < 0f)
                    q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                previous = q; hasPrevious = true;
                values[0][index] = p.x; values[1][index] = p.y; values[2][index] = p.z;
                values[3][index] = q.x; values[4][index] = q.y;
                values[5][index] = q.z; values[6][index] = q.w;
            }

            public void Apply(AnimationClip clip, Transform root)
            {
                string path = AnimationUtility.CalculateTransformPath(target, root);
                string[] names = { "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z",
                    "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w" };
                float dt = CycleSeconds / Samples;
                for (int component = 0; component < names.Length; component++)
                {
                    var data = values[component];
                    var keys = new Keyframe[Samples + 1];
                    for (int i = 0; i <= Samples; i++)
                    {
                        int previousIndex = i == 0 || i == Samples ? Samples - 1 : i - 1;
                        int nextIndex = i == 0 || i == Samples ? 1 : i + 1;
                        float tangent = (data[nextIndex] - data[previousIndex]) / (2f * dt);
                        keys[i] = new Keyframe(i * dt, data[i], tangent, tangent);
                    }
                    AnimationUtility.SetEditorCurve(clip,
                        EditorCurveBinding.FloatCurve(path, typeof(Transform), names[component]),
                        new AnimationCurve(keys));
                }
            }
        }

        static Material Material(string name)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(Materials + name + ".mat");
            if (m == null) throw new InvalidOperationException("Missing original material: " + name);
            return m;
        }

        static void Folder(string parent, string child)
        {
            if (!AssetDatabase.IsValidFolder(parent + "/" + child)) AssetDatabase.CreateFolder(parent, child);
        }

        static GameObject Cube(string name, Transform parent, Vector3 pos, Vector3 scale, Material mat)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
            g.name = name; g.transform.SetParent(parent, false);
            g.transform.localPosition = pos; g.transform.localScale = scale;
            g.GetComponent<Renderer>().sharedMaterial = mat;
            UnityEngine.Object.DestroyImmediate(g.GetComponent<Collider>());
            return g;
        }

        static void Place(Transform bone, Vector3 anchor, Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            if (delta.sqrMagnitude < 1e-8f) throw new InvalidOperationException("Degenerate reference limb.");
            bone.rotation = Quaternion.FromToRotation(Vector3.up, delta.normalized);
            bone.position = from - bone.TransformVector(anchor);
        }

        static Vector3 Knee(Vector3 hip, Vector3 ankle, float upper, float lower, ref float maxReach)
        {
            Vector3 vector = ankle - hip;
            float distance = vector.magnitude;
            maxReach = Mathf.Max(maxReach, distance / (upper + lower));
            if (distance >= upper + lower - 0.0001f || distance <= Mathf.Abs(upper - lower) + 0.0001f)
                throw new InvalidOperationException("Reference ankle is outside the simple link-length range.");
            Vector3 direction = vector / distance;
            float projection = (upper * upper - lower * lower + distance * distance) / (2f * distance);
            float height = Mathf.Sqrt(Mathf.Max(0f, upper * upper - projection * projection));
            Vector3 bend = Vector3.ProjectOnPlane(Vector3.up, direction).normalized;
            if (bend.sqrMagnitude < 1e-6f) throw new InvalidOperationException("Reference bend direction is undefined.");
            return hip + direction * projection + bend * height;
        }

        [MenuItem("Crawler Reference Gait/Create Faster Long Stride Preview")]
        public static void CreatePreview()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play before building a reference scene.");
            if (SceneManager.sceneCount != 1) throw new InvalidOperationException("Open only one saved source scene before creating the preview.");
            var source = SceneManager.GetActiveScene();
            if (source.isDirty) throw new InvalidOperationException("The current scene has unsaved changes.");
            var candidates = UnityEngine.Object.FindObjectsByType<GaitCrawlerAgent>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            GaitCrawlerAgent original = null;
            foreach (var c in candidates) if (c.name == "GaitCrawler_0" && c.gameObject.scene == source) original = c;
            if (original == null) throw new InvalidOperationException("Open the 16-area Crawler scene first.");

            Folder("Assets", "CrawlerReferenceGait");
            Folder(AssetRoot, "Animations"); Folder(AssetRoot, "Scenes");
            var preview = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(preview);
            var stage = new GameObject("ReferenceGaitPreview");
            var robot = UnityEngine.Object.Instantiate(original.gameObject);
            robot.name = "ReferenceCrawler";
            robot.transform.SetParent(stage.transform, false);
            robot.transform.localPosition = new Vector3(0f, 1.2f, 0f);
            robot.transform.localRotation = Quaternion.identity;
            var agent = robot.GetComponent<GaitCrawlerAgent>();
            var body = agent.Body;
            var legs = new Leg[4];
            for (int i = 0; i < 4; i++)
            {
                var upper = agent.Upper[i]; var lower = agent.Lower[i]; var distal = agent.Distal[i];
                var hip = upper.GetComponent<ConfigurableJoint>();
                var knee = lower.GetComponent<ConfigurableJoint>();
                var ankle = distal.GetComponent<ConfigurableJoint>();
                if (hip == null || knee == null || ankle == null) throw new InvalidOperationException("Missing source joint.");
                Vector3 p0 = hip.connectedBody.transform.TransformPoint(hip.connectedAnchor);
                Vector3 p1 = lower.TransformPoint(knee.anchor);
                Vector3 p2 = distal.TransformPoint(ankle.anchor);
                Vector3 p3 = distal.TransformPoint(Vector3.up);
                legs[i] = new Leg { upper = upper, lower = lower, distal = distal,
                    hipAnchor = hip.anchor, kneeAnchor = knee.anchor, ankleAnchor = ankle.anchor,
                    hipBodyLocal = body.InverseTransformPoint(p0), upperLength = Vector3.Distance(p0, p1),
                    lowerLength = Vector3.Distance(p1, p2), distalLength = Vector3.Distance(p2, p3) };
            }
            var direction = robot.transform.Find("DirectionIndicator");
            if (direction != null) direction.gameObject.SetActive(false);
            foreach (var joint in robot.GetComponentsInChildren<Joint>(true)) UnityEngine.Object.DestroyImmediate(joint);
            foreach (var collider in robot.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(collider);
            foreach (var rigidbody in robot.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(rigidbody);
            // DecisionRequester and similar components can require Agent; Agent in
            // turn requires BehaviorParameters. Remove dependants before dependencies.
            foreach (var script in robot.GetComponentsInChildren<MonoBehaviour>(true))
                if (!(script is Unity.MLAgents.Agent) && !(script is Unity.MLAgents.Policies.BehaviorParameters))
                    UnityEngine.Object.DestroyImmediate(script);
            foreach (var agentComponent in robot.GetComponentsInChildren<Unity.MLAgents.Agent>(true))
                UnityEngine.Object.DestroyImmediate(agentComponent);
            foreach (var behavior in robot.GetComponentsInChildren<Unity.MLAgents.Policies.BehaviorParameters>(true))
                UnityEngine.Object.DestroyImmediate(behavior);
            if (robot.GetComponentsInChildren<MonoBehaviour>(true).Length != 0)
                throw new InvalidOperationException("Could not remove all training scripts from the preview clone.");
            foreach (var animator in robot.GetComponentsInChildren<Animator>(true)) UnityEngine.Object.DestroyImmediate(animator);

            Cube("Floor", stage.transform, new Vector3(0f, -0.15f, 0f), new Vector3(60f, 0.3f, 60f), Material("GrayMiddle"));
            var grid = new GameObject("MovingGroundGrid"); grid.transform.SetParent(stage.transform, false);
            float spacing = StrideLength / StanceFraction;
            for (int i = -20; i <= 20; i++)
            {
                Cube("GridX_" + i, grid.transform, new Vector3(i * spacing, 0.006f, 0f),
                    new Vector3(0.012f, 0.01f, 60f), Material("White"));
                Cube("GridZ_" + i, grid.transform, new Vector3(0f, 0.006f, i * spacing),
                    new Vector3(60f, 0.01f, 0.012f), Material("White"));
            }
            var camera = new GameObject("PreviewCamera").AddComponent<Camera>();
            camera.transform.position = new Vector3(7.5f, 6.5f, 9f);
            camera.transform.rotation = Quaternion.LookRotation(new Vector3(0f, 1f, 0f) - camera.transform.position, Vector3.up);
            camera.orthographic = true; camera.orthographicSize = 4.8f;
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
            camera.farClipPlane = 150f;
            var light = new GameObject("Preview Light").AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1.3f; light.transform.rotation = Quaternion.Euler(50f, -35f, 0f);

            var clip = new AnimationClip { name = "Crawler_WaveGait_FasterLongStride", legacy = true, frameRate = 60f, wrapMode = WrapMode.Loop };
            var tracks = new List<Track>();
            foreach (var leg in legs) { tracks.Add(new Track(leg.upper)); tracks.Add(new Track(leg.lower)); tracks.Add(new Track(leg.distal)); }
            float maxReach = 0f, maxAnchorError = 0f, maxTipError = 0f, maxLift = 0f;
            for (int sample = 0; sample <= Samples; sample++)
            {
                float t = CycleSeconds * sample / Samples;
                for (int i = 0; i < 4; i++)
                {
                    float phase = Mathf.Repeat(t / CycleSeconds + PhaseOffsets[i], 1f);
                    float step, lift;
                    if (phase < StanceFraction)
                    {
                        step = Mathf.Lerp(StrideLength * 0.5f, -StrideLength * 0.5f, phase / StanceFraction);
                        lift = 0f;
                    }
                    else
                    {
                        float p = (phase - StanceFraction) / (1f - StanceFraction);
                        step = Mathf.Lerp(-StrideLength * 0.5f, StrideLength * 0.5f, Mathf.SmoothStep(0f, 1f, p));
                        lift = SwingFootLift * Mathf.Sin(Mathf.PI * p);
                    }
                    maxLift = Mathf.Max(maxLift, lift);
                    var leg = legs[i]; var sign = Signs[i];
                    Vector3 hip = body.TransformPoint(leg.hipBodyLocal);
                    Vector3 foot = stage.transform.TransformPoint(new Vector3(sign.x * FootSpread, FootHeight + lift, sign.y * FootSpread + step));
                    Vector3 outward = new Vector3(sign.x, 0f, sign.y).normalized;
                    float inset = Mathf.Min(0.2f, leg.distalLength * 0.4f);
                    float height = Mathf.Sqrt(leg.distalLength * leg.distalLength - inset * inset);
                    Vector3 ankle = foot - outward * inset + Vector3.up * height;
                    Vector3 knee = Knee(hip, ankle, leg.upperLength, leg.lowerLength, ref maxReach);
                    Place(leg.upper, leg.hipAnchor, hip, knee);
                    Place(leg.lower, leg.kneeAnchor, knee, ankle);
                    Place(leg.distal, leg.ankleAnchor, ankle, foot);
                    maxAnchorError = Mathf.Max(maxAnchorError, Vector3.Distance(leg.upper.TransformPoint(leg.hipAnchor), hip));
                    maxAnchorError = Mathf.Max(maxAnchorError, Vector3.Distance(leg.lower.TransformPoint(leg.kneeAnchor), knee));
                    maxAnchorError = Mathf.Max(maxAnchorError, Vector3.Distance(leg.distal.TransformPoint(leg.ankleAnchor), ankle));
                    maxTipError = Mathf.Max(maxTipError, Vector3.Distance(leg.distal.TransformPoint(Vector3.up), foot));
                }
                foreach (var track in tracks) track.Add(sample);
            }
            foreach (var track in tracks) track.Apply(clip, stage.transform);
            AnimationUtility.SetEditorCurve(clip,
                EditorCurveBinding.FloatCurve("MovingGroundGrid", typeof(Transform), "m_LocalPosition.z"),
                AnimationCurve.Linear(0f, 0f, CycleSeconds, -spacing));
            clip.EnsureQuaternionContinuity();
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = true; AnimationUtility.SetAnimationClipSettings(clip, settings);
            string clipPath = AssetDatabase.GenerateUniqueAssetPath(AnimationFolder + "/Crawler_WaveGait_FasterLongStride.anim");
            AssetDatabase.CreateAsset(clip, clipPath);
            var animation = stage.AddComponent<Animation>();
            animation.AddClip(clip, clip.name); animation.clip = clip; animation.playAutomatically = true; animation.wrapMode = WrapMode.Loop;
            string scenePath = AssetDatabase.GenerateUniqueAssetPath(SceneFolder + "/CrawlerWalkingPreview_FasterLongStride.unity");
            EditorSceneManager.MarkSceneDirty(preview);
            if (!EditorSceneManager.SaveScene(preview, scenePath)) throw new InvalidOperationException("Could not save preview scene.");
            if (source.isDirty) throw new InvalidOperationException("Source scene unexpectedly became dirty; it was not closed.");
            EditorSceneManager.CloseScene(source, true);
            AssetDatabase.SaveAssets();
            Debug.Log("FAST_LONG_STRIDE_GAIT_READY scene=" + scenePath + " clip=" + clipPath + " sampleFrames=" + (Samples + 1) +
                " maxReach=" + maxReach.ToString("F4") + " maxAnchorError=" + maxAnchorError.ToString("F5") +
                " maxTipError=" + maxTipError.ToString("F5") + " maxLift=" + maxLift.ToString("F3"));
        }
    }
}
