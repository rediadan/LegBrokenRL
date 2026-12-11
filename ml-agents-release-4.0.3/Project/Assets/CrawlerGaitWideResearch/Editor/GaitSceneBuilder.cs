using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using Unity.MLAgentsExamples;

namespace CrawlerGaitWideResearch.Editor
{
    public static class GaitSceneBuilder
    {
        const string Root = "Assets/CrawlerGaitWideResearch";
        const string Scenes = Root + "/Scenes";
        const string Prefab = "Assets/ML-Agents/Examples/Crawler/Prefabs/Crawler.prefab";
        const string Materials = "Assets/ML-Agents/Examples/SharedAssets/Materials/";

        [MenuItem("Crawler Wide Gait Research/Create 2 arenas")]
        public static void BuildTwo() { Build(2); }
        [MenuItem("Crawler Wide Gait Research/Create 9 arenas")]
        public static void BuildNine() { Build(9); }

        private static void Build(int count)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode before creating a scene.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("An open scene has unsaved changes.");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefab);
            if (prefab == null || prefab.GetComponent<CrawlerAgent>() == null)
                throw new InvalidOperationException("The original Crawler prefab is unavailable.");
            if (!AssetDatabase.IsValidFolder(Scenes)) AssetDatabase.CreateFolder(Root, "Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var reward = new GameObject("RewardObject").AddComponent<CrawlerWalkReward>();
            var light = new GameObject("Directional Light").AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1.2f;
            light.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
            for (int i = 0; i < count; i++) CreateArena(prefab, reward, i, count);
            string path = AssetDatabase.GenerateUniqueAssetPath(Scenes + "/CrawlerGaitWalk_" + count + "_arenas.unity");
            if (!EditorSceneManager.SaveScene(scene, path)) throw new InvalidOperationException("Could not save scene: " + path);
            AssetDatabase.SaveAssets();
            Debug.Log("CRAWLER_GAIT_SCENE_READY count=" + count + " path=" + path + " rewardObject=shared model=untrained");
        }
        private static Material Mat(string name)
        {
            var value = AssetDatabase.LoadAssetAtPath<Material>(Materials + name + ".mat");
            if (value == null) throw new InvalidOperationException("Original material not found: " + name);
            return value;
        }
        private static GameObject Cube(string name, Transform parent, Vector3 position, Vector3 scale, Material material)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube); go.name = name;
            go.transform.SetParent(parent, false); go.transform.localPosition = position; go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = material; return go;
        }
        private static void CreateArena(GameObject prefab, CrawlerWalkReward reward, int index, int count)
        {
            var root = new GameObject("GaitArena_" + index);
            root.transform.position = new Vector3((index % 3) * 120f, 0f, (index / 3) * 120f);
            var arena = root.AddComponent<WalkArena>();
            var floor = Cube("Ground", root.transform, new Vector3(0f, -0.25f, 0f), new Vector3(100f, 0.5f, 100f), Mat("GrayMiddle"));
            floor.AddComponent<WalkGround>().Arena = arena;
            Cube("Wall_PosX", root.transform, new Vector3(50f, 2.5f, 0f), new Vector3(1f, 5f, 101f), Mat("GrayMiddle"));
            Cube("Wall_NegX", root.transform, new Vector3(-50f, 2.5f, 0f), new Vector3(1f, 5f, 101f), Mat("GrayMiddle"));
            Cube("Wall_PosZ", root.transform, new Vector3(0f, 2.5f, 50f), new Vector3(100f, 5f, 1f), Mat("GrayMiddle"));
            Cube("Wall_NegZ", root.transform, new Vector3(0f, 2.5f, -50f), new Vector3(100f, 5f, 1f), Mat("GrayMiddle"));
            arena.Steps = new Transform[3];
            for (int i = 0; i < 3; i++)
            {
                var block = Cube("Step_" + (i + 1), root.transform, new Vector3(0f, 0.1f * (i + 1), 1.2f + i * 1.2f),
                    new Vector3(100f, 0.2f * (i + 1), 1.2f), Mat("GridMatFloor"));
                block.AddComponent<WalkGround>().Arena = arena; arena.Steps[i] = block.transform;
            }
            var target = GameObject.CreatePrimitive(PrimitiveType.Sphere); target.name = "WalkingTarget";
            target.transform.SetParent(root.transform, false); target.transform.localScale = Vector3.one * 0.5f;
            target.transform.localPosition = new Vector3(0f, 0.25f, 4f);
            target.GetComponent<Renderer>().sharedMaterial = Mat("Green");
            UnityEngine.Object.DestroyImmediate(target.GetComponent<Collider>());
            arena.Target = target.transform;

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            instance.name = "GaitCrawler_" + index; instance.transform.SetParent(root.transform, false);
            instance.transform.localPosition = new Vector3(0f, 2f, 0f);
            var original = instance.GetComponent<CrawlerAgent>(); var drive = instance.GetComponent<JointDriveController>();
            var behavior = instance.GetComponent<BehaviorParameters>();
            if (original == null || drive == null || behavior == null) throw new InvalidOperationException("Crawler prefab components are missing.");
            var body = original.body;
            var upper = new[] { original.leg0Upper, original.leg1Upper, original.leg2Upper, original.leg3Upper };
            var lower = new[] { original.leg0Lower, original.leg1Lower, original.leg2Lower, original.leg3Lower };
            float spring = drive.maxJointSpring, damper = drive.jointDampen, maxForce = drive.maxJointForceLimit;
            foreach (var c in instance.GetComponentsInChildren<GroundContact>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in instance.GetComponentsInChildren<TargetContact>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in instance.GetComponentsInChildren<ModelOverrider>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in instance.GetComponentsInChildren<Unity.MLAgents.Sensors.SensorComponent>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in instance.GetComponentsInChildren<DirectionIndicator>(true)) c.enabled = false;
            var oldRequester = instance.GetComponent<DecisionRequester>();
            if (oldRequester != null) UnityEngine.Object.DestroyImmediate(oldRequester);
            UnityEngine.Object.DestroyImmediate(original);
            behavior.BehaviorName = GaitCrawlerAgent.Behavior;
            behavior.Model = null; behavior.BehaviorType = BehaviorType.Default;
            behavior.BrainParameters.VectorObservationSize = GaitCrawlerAgent.Observations;
            behavior.BrainParameters.NumStackedVectorObservations = 1;
            behavior.BrainParameters.ActionSpec = new ActionSpec(GaitCrawlerAgent.Actions, Array.Empty<int>());
            behavior.UseChildSensors = false; behavior.UseChildActuators = false;
            var agent = instance.AddComponent<GaitCrawlerAgent>();
            agent.Body = body; agent.Upper = upper; agent.Lower = lower; agent.Arena = arena; agent.RewardObject = reward;
            agent.Seed = 104729 + 1009 * index; agent.MaxSpring = spring; agent.JointDamper = damper; agent.MaxForce = maxForce;
            agent.MaxStep = 0; arena.Agent = agent;
            var bodyContact = body.gameObject.AddComponent<WalkBodyContact>(); bodyContact.Agent = agent;
            for (int leg = 0; leg < GaitCrawlerAgent.LegCount; leg++)
            {
                var foot = GameObject.CreatePrimitive(PrimitiveType.Capsule); foot.name = "DistalLeg" + leg;
                foot.transform.SetParent(lower[leg], false); foot.transform.localPosition = new Vector3(0f, 1.02f, 0f);
                foot.transform.localRotation = Quaternion.identity; foot.transform.localScale = new Vector3(0.16f, 0.3f, 0.16f);
                foot.GetComponent<Renderer>().sharedMaterial = Mat("AgentBlue");
                var rb = foot.AddComponent<Rigidbody>(); rb.mass = 0.5f; rb.maxAngularVelocity = 50f;
                var joint = foot.AddComponent<ConfigurableJoint>(); joint.connectedBody = lower[leg].GetComponent<Rigidbody>();
                joint.autoConfigureConnectedAnchor = false; joint.anchor = new Vector3(0f, -1f, 0f);
                joint.connectedAnchor = new Vector3(0f, 0.72f, 0f);
                joint.xMotion = ConfigurableJointMotion.Locked; joint.yMotion = ConfigurableJointMotion.Locked; joint.zMotion = ConfigurableJointMotion.Locked;
                joint.angularXMotion = ConfigurableJointMotion.Limited;
                joint.angularYMotion = ConfigurableJointMotion.Locked; joint.angularZMotion = ConfigurableJointMotion.Locked;
                joint.axis = Vector3.right; joint.secondaryAxis = Vector3.back;
                joint.lowAngularXLimit = new SoftJointLimit { limit = -70f };
                joint.highAngularXLimit = new SoftJointLimit { limit = 70f };
                joint.rotationDriveMode = RotationDriveMode.Slerp; joint.enableCollision = false;
                var contact = foot.AddComponent<WalkFoot>(); contact.Arena = arena; contact.LegIndex = leg;
                agent.Distal[leg] = foot.transform;
                var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere); marker.name = "GaitReference_" + leg;
                marker.transform.SetParent(root.transform, false); marker.transform.localScale = Vector3.one * 0.16f;
                marker.GetComponent<Renderer>().sharedMaterial = Mat("Yellow");
                UnityEngine.Object.DestroyImmediate(marker.GetComponent<Collider>());
                agent.ReferenceMarkers[leg] = marker.transform;
            }
            var requester = instance.AddComponent<DecisionRequester>();
            requester.DecisionPeriod = 5; requester.DecisionStep = 0; requester.TakeActionsBetweenDecisions = true;
            arena.Configure(0f);
            var camera = new GameObject("GaitCamera_" + index).AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false); camera.transform.localPosition = new Vector3(0f, 10f, -9f);
            camera.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, 0.5f, 0f) - camera.transform.localPosition, Vector3.up);
            var follow = camera.gameObject.AddComponent<WalkCameraFollow>(); follow.Target = agent.Body;
            camera.orthographic = true; camera.orthographicSize = 7f; camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.09f, 0.1f, 0.13f);
            camera.rect = count == 2 ? new Rect(index * 0.5f, 0f, 0.5f, 1f) :
                new Rect((index % 3) / 3f, 1f - (index / 3 + 1) / 3f, 1f / 3f, 1f / 3f);
        }
    }
}
