using System;
using System.IO;
using Unity.InferenceEngine;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GoldSpider.Editor
{
    /// <summary>
    /// Builds and saves Assets/GoldSpider/Scenes/GoldSpiderOnnxShowcase.unity
    /// pre-wired with GoldSpiderStompPPO-DistilledPostureV3.onnx (BehaviorType = InferenceOnly)
    /// so anyone can simply open the scene and press Play.
    /// </summary>
    public static class OnnxShowcaseSceneBuilder
    {
        public const string ScenePath = "Assets/GoldSpider/Scenes/GoldSpiderOnnxShowcase.unity";
        public const string ModelPath = "Assets/GoldSpider/NativePhysics/Models/GoldSpiderStompPPO-DistilledPostureV3.onnx";

        [MenuItem("Tools/Gold Spider/Open ONNX Showcase (DistilledPostureV3)")]
        public static void MenuOpenShowcase() => BuildAndOpen();

        public static void BatchBuildScene()
        {
            string msg = BuildAndOpen();
            Debug.Log("[OnnxShowcaseSceneBuilder] " + msg);
        }

        public static string BuildAndOpen()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play Mode before building the ONNX Showcase scene.");

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var model = AssetDatabase.LoadAssetAtPath<ModelAsset>(ModelPath);
            if (!model)
                throw new FileNotFoundException("Could not load DistilledPostureV3 ONNX ModelAsset.", ModelPath);
            string modelName = model.name;

            // Configure clean main camera for elevated 3/4 view of the Gold Spider
            Camera mainCam = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                var c = root.GetComponent<Camera>();
                if (c != null)
                {
                    mainCam = c;
                    break;
                }
            }
            if (!mainCam)
            {
                var camGo = new GameObject("Main Camera");
                camGo.tag = "MainCamera";
                mainCam = camGo.AddComponent<Camera>();
                camGo.AddComponent<AudioListener>();
            }
            mainCam.transform.position = new Vector3(2.2f, 2.7f, 3.2f);
            mainCam.transform.LookAt(new Vector3(0f, 0.55f, 0f));
            mainCam.clearFlags = CameraClearFlags.SolidColor;
            mainCam.backgroundColor = new Color(0.11f, 0.13f, 0.17f);
            mainCam.nearClipPlane = 0.05f;
            mainCam.farClipPlane = 80f;
            mainCam.fieldOfView = 45f;

            // Clean studio-style directional lighting
            var sun = UnityEngine.Object.FindAnyObjectByType<Light>();
            if (sun)
            {
                sun.transform.rotation = Quaternion.Euler(48f, -35f, 0f);
                sun.intensity = 1.0f;
                sun.color = new Color(1.0f, 0.96f, 0.90f);
            }
            var fillGo = new GameObject("Fill Rim Light");
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.transform.rotation = Quaternion.Euler(28f, 145f, 0f);
            fill.intensity = 0.35f;
            fill.color = new Color(0.74f, 0.85f, 1.0f);

            // 1. 480Hz PhysX clock (exact match to training & evaluation)
            var clockGo = new GameObject("Unity Physics Clock");
            clockGo.AddComponent<NativeStompClock>();

            // 2. Autonomous Gold Spider ONNX Agent (InferenceOnly — press Play and watch!)
            var spiderGo = new GameObject("GoldSpider_ONNX_Showcase");
            spiderGo.transform.position = Vector3.zero;
            spiderGo.AddComponent<GoldSpiderNativeRig>();

            var bp = spiderGo.AddComponent<BehaviorParameters>();
            bp.BehaviorName = "GoldSpiderStompPPO";
            bp.BrainParameters.VectorObservationSize = GoldSpiderNativeObservations.Size;
            bp.BrainParameters.NumStackedVectorObservations = 1;
            bp.BrainParameters.ActionSpec = ActionSpec.MakeContinuous(24);
            bp.Model = model;
            bp.BehaviorType = BehaviorType.InferenceOnly;
            bp.InferenceDevice = InferenceDevice.Default;
            bp.DeterministicInference = true;

            var agent = spiderGo.AddComponent<OnnxShowcaseAgent>();
            agent.ConfigureCamera(mainCam);

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new IOException("Failed to save ONNX Showcase scene: " + ScenePath);

            AssetDatabase.Refresh();
            return $"Built & opened ONNX Showcase scene: {ScenePath} (Model={modelName}, BehaviorType=InferenceOnly)";
        }
    }
}
