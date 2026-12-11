using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using Unity.MLAgentsExamples;

namespace ArcCrawlerResearch.Editor
{
    public static class ArcCrawlerBuilder
    {
        const string PrefabPath = "Assets/ML-Agents/Examples/Crawler/Prefabs/Crawler.prefab";
        const string Root = "Assets/ArcCrawlerResearch";
        const string Scenes = Root + "/Scenes";
        const string Materials = "Assets/ML-Agents/Examples/SharedAssets/Materials/";

        [MenuItem("ARC Crawler Research/Create 2 arenas")]
        public static void BuildTwo() { Build(2); }
        [MenuItem("ARC Crawler Research/Create 4 arenas")]
        public static void BuildFour() { Build(4); }

        private static void Build(int count)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode first.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save unsaved scenes before creating a research scene.");
            var original = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (original == null || original.GetComponent<CrawlerAgent>() == null)
                throw new InvalidOperationException("Official Crawler prefab was not found.");
            if (!AssetDatabase.IsValidFolder(Scenes)) AssetDatabase.CreateFolder(Root, "Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var light = new GameObject("Directional Light").AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1.2f;
            light.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
            for (int i = 0; i < count; i++) CreateArena(original, i, count);
            string path = AssetDatabase.GenerateUniqueAssetPath(Scenes + "/ArcCrawler_" + count + "_arenas.unity");
            if (!EditorSceneManager.SaveScene(scene, path)) throw new InvalidOperationException("Could not save scene: " + path);
            AssetDatabase.SaveAssets();
            Debug.Log("ARC_CRAWLER_SCENE_READY count=" + count + " path=" + path + " model=untrained");
        }
        private static Material Mat(string name)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(Materials + name + ".mat");
            if (material == null) throw new InvalidOperationException("Official material missing: " + name);
            return material;
        }
        private static GameObject Cube(string name, Transform parent, Vector3 position, Vector3 scale, Material material)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube); go.name = name;
            go.transform.SetParent(parent, false); go.transform.localPosition = position; go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = material; return go;
        }

        private static void CreateArena(GameObject prefab, int index, int count)
        {
            var root = new GameObject("ArcCrawlerArena_" + index);
            root.transform.position = new Vector3((index % 2) * 30f, 0f, (index / 2) * 30f);
            var arena = root.AddComponent<ArcArena>();
            var floor = Cube("Ground", root.transform, new Vector3(0f, -0.25f, 0f), new Vector3(12f, 0.5f, 12f), Mat("GrayMiddle"));
            var grounds = new ArcGround[4]; grounds[0] = floor.AddComponent<ArcGround>();
            arena.Steps = new Transform[3];
            for (int i = 0; i < 3; i++)
            {
                var block = Cube("Step_" + (i + 1), root.transform,
                    new Vector3(0f, 0.1f * (i + 1), 1.2f + i * 1.2f), new Vector3(10f, 0.2f * (i + 1), 1.2f), Mat("GridMatFloor"));
                arena.Steps[i] = block.transform; grounds[1 + i] = block.AddComponent<ArcGround>();
            }
            var target = Cube("StrikeTarget", root.transform, new Vector3(0f, 1f, 3.6f), new Vector3(0.65f, 1.5f, 0.65f), Mat("Orange"));
            arena.Target = target.AddComponent<ArcTarget>();

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            instance.name = "Crawler_ThreeJoint_" + index;
            instance.transform.SetParent(root.transform, false);
            instance.transform.localPosition = new Vector3(0f, 2f, -0.8f);
            var sourceAgent = instance.GetComponent<CrawlerAgent>();
            var sourceDrive = instance.GetComponent<JointDriveController>();
            if (sourceDrive == null) throw new InvalidOperationException("Official Crawler drive is missing.");
            var body = sourceAgent.body;
            var upper = new[] { sourceAgent.leg0Upper, sourceAgent.leg1Upper, sourceAgent.leg2Upper, sourceAgent.leg3Upper };
            var lower = new[] { sourceAgent.leg0Lower, sourceAgent.leg1Lower, sourceAgent.leg2Lower, sourceAgent.leg3Lower };
            float spring = sourceDrive.maxJointSpring, damper = sourceDrive.jointDampen, force = sourceDrive.maxJointForceLimit;
            var behavior = instance.GetComponent<BehaviorParameters>();
            if (behavior == null) throw new InvalidOperationException("Official Crawler behavior is missing.");
            foreach (var component in instance.GetComponentsInChildren<GroundContact>(true)) UnityEngine.Object.DestroyImmediate(component);
            foreach (var component in instance.GetComponentsInChildren<TargetContact>(true)) UnityEngine.Object.DestroyImmediate(component);
            foreach (var component in instance.GetComponentsInChildren<ModelOverrider>(true)) UnityEngine.Object.DestroyImmediate(component);
            // UseChildSensors=false does not suppress sensors on the root itself.
            // Remove the source Crawler's RigidBodySensorComponent as well.
            foreach (var component in instance.GetComponentsInChildren<Unity.MLAgents.Sensors.SensorComponent>(true))
                UnityEngine.Object.DestroyImmediate(component);
            foreach (var component in instance.GetComponentsInChildren<DirectionIndicator>(true)) component.enabled = false;
            var requester = instance.GetComponent<DecisionRequester>();
            if (requester != null) UnityEngine.Object.DestroyImmediate(requester);
            UnityEngine.Object.DestroyImmediate(sourceAgent);

            behavior.BehaviorName = ArcCrawlerAgent.BehaviorName;
            behavior.Model = null;
            behavior.BehaviorType = BehaviorType.Default;
            behavior.BrainParameters.VectorObservationSize = ArcCrawlerAgent.ObservationCount;
            behavior.BrainParameters.NumStackedVectorObservations = 1;
            behavior.BrainParameters.ActionSpec = new ActionSpec(ArcCrawlerAgent.ActionCount, Array.Empty<int>());
            behavior.UseChildSensors = false; behavior.UseChildActuators = false;
            var agent = instance.AddComponent<ArcCrawlerAgent>();
            agent.Body = body; agent.Upper = upper; agent.Lower = lower; agent.Arena = arena;
            agent.Seed = 104729 + index * 1009; agent.MaxSpring = spring; agent.JointDamper = damper; agent.MaxForce = force;
            agent.MaxStep = 0; arena.Owner = agent; arena.Target.Owner = agent;
            foreach (var ground in grounds) ground.Owner = agent;
            for (int leg = 0; leg < ArcCrawlerAgent.Legs; leg++)
            {
                var foot = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                foot.name = "DistalLeg" + leg;
                foot.transform.SetParent(lower[leg], false);
                foot.transform.localPosition = new Vector3(0f, 1.02f, 0f);
                foot.transform.localRotation = Quaternion.identity;
                foot.transform.localScale = new Vector3(0.16f, 0.3f, 0.16f);
                foot.GetComponent<Renderer>().sharedMaterial = Mat("AgentBlue");
                var rb = foot.AddComponent<Rigidbody>(); rb.mass = 0.5f; rb.maxAngularVelocity = 50f;
                var joint = foot.AddComponent<ConfigurableJoint>();
                joint.connectedBody = lower[leg].GetComponent<Rigidbody>();
                joint.autoConfigureConnectedAnchor = false;
                joint.anchor = new Vector3(0f, -1f, 0f); joint.connectedAnchor = new Vector3(0f, 0.72f, 0f);
                joint.xMotion = ConfigurableJointMotion.Locked; joint.yMotion = ConfigurableJointMotion.Locked;
                joint.zMotion = ConfigurableJointMotion.Locked;
                joint.angularXMotion = ConfigurableJointMotion.Limited;
                joint.angularYMotion = ConfigurableJointMotion.Locked; joint.angularZMotion = ConfigurableJointMotion.Locked;
                joint.axis = Vector3.right; joint.secondaryAxis = Vector3.back;
                joint.lowAngularXLimit = new SoftJointLimit { limit = -70f };
                joint.highAngularXLimit = new SoftJointLimit { limit = 70f };
                joint.rotationDriveMode = RotationDriveMode.Slerp; joint.enableCollision = false;
                var contact = foot.AddComponent<ArcFoot>(); contact.Owner = agent; contact.LegIndex = leg;
                agent.Distal[leg] = foot.transform;
            }
            requester = instance.AddComponent<DecisionRequester>();
            requester.DecisionPeriod = 5; requester.DecisionStep = 0; requester.TakeActionsBetweenDecisions = true;
            arena.Configure(0.6f);

            var camera = new GameObject("ArenaCamera_" + index).AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.transform.localPosition = new Vector3(0f, 10f, -9f);
            camera.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, 0.5f, 1f) - camera.transform.localPosition, Vector3.up);
            camera.orthographic = true; camera.orthographicSize = 7f;
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(0.09f, 0.1f, 0.13f);
            camera.rect = count == 2 ? new Rect(index * 0.5f, 0f, 0.5f, 1f) :
                new Rect((index % 2) * 0.5f, 0.5f - (index / 2) * 0.5f, 0.5f, 0.5f);
        }
    }
}
