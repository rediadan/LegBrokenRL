using System;
using System.IO;
using System.Linq;
using Unity.InferenceEngine;
using Unity.MLAgents.Policies;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GoldSpider.Editor
{
    public static class NativeStompScene
    {
        public const string ScenePath = "Assets/GoldSpider/Scenes/GoldSpiderStomp16Native.unity";
        public const string EightArenaScenePath = "Assets/GoldSpider/Scenes/GoldSpiderStomp8Native.unity";
        public const string DamageScenePath = "Assets/GoldSpider/Scenes/GoldSpiderStomp8DamageNative.unity";
        const string DamageModel = "Assets/GoldSpider/NativePhysics/Models/GoldSpiderStompPPO-SupportOn-2000011.onnx";
        const string LegacyPath = "Assets/GoldSpider/Scenes/GoldSpiderStomp16.unity";
        const string SourceModel = "Assets/GoldSpider/NativePhysics/Models/GoldSpiderStompPPO-2550849.onnx";

        static void RequireCleanEditMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
                throw new InvalidOperationException("Save the open scenes and stop Play before opening the native environment.");
        }

        [MenuItem("Tools/Gold Spider/Open Unity Physics Stomp (8 arenas)")]
        public static void OpenEight()
        {
            RequireCleanEditMode();
            if (File.Exists(EightArenaScenePath))
            {
                EditorSceneManager.OpenScene(EightArenaScenePath);
                return;
            }
            Open();
            var scene = SceneManager.GetActiveScene();
            var lanes = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<NativeStompAgent>(true))
                .OrderBy(a => a.ArenaIndex).ToArray();
            if (!lanes.Select(a => a.ArenaIndex).SequenceEqual(Enumerable.Range(0, 16)) ||
                lanes.Select(a => a.transform.root).Distinct().Count() != 16)
                throw new InvalidDataException("Expected a separate root for each of the 16 source arenas.");
            var cameras = lanes.Take(8).Select(a => a.transform.root.GetComponentsInChildren<Camera>(true).Single()).ToArray();
            // Save the edited in-memory scene under the new name. The 16-arena asset stays on disk.
            try
            {
                foreach (var lane in lanes.Skip(8)) UnityEngine.Object.DestroyImmediate(lane.transform.root.gameObject);
                for (int i = 0; i < cameras.Length; i++) cameras[i].enabled = i == 0;
                cameras[0].rect = new Rect(0f, 0f, 1f, 1f);
                if (!EditorSceneManager.SaveScene(scene, EightArenaScenePath))
                    throw new IOException("Could not save the eight-arena stomp scene.");
            }
            catch
            {
                EditorSceneManager.OpenScene(ScenePath);
                throw;
            }
        }

        [MenuItem("Tools/Gold Spider/Open Unity Physics Damage Stomp (8 arenas)")]
        public static void OpenDamage()
        {
            RequireCleanEditMode();
            if (File.Exists(DamageScenePath))
            {
                EditorSceneManager.OpenScene(DamageScenePath);
                return;
            }
            var model = AssetDatabase.LoadAssetAtPath<ModelAsset>(DamageModel);
            if (!model) throw new FileNotFoundException("Import the learned intact PPO model first.", DamageModel);
            OpenEight();
            var scene = SceneManager.GetActiveScene();
            try
            {
                var reward = UnityEngine.Object.FindObjectsByType<GoldSpiderStrikeReward>(FindObjectsSortMode.None).Single();
                var settings = reward.gameObject.AddComponent<NativeStompDamageSettings>();
                foreach (var agent in UnityEngine.Object.FindObjectsByType<NativeStompAgent>(FindObjectsSortMode.None))
                {
                    agent.ConfigureDamage(settings);
                    agent.GetComponent<BehaviorParameters>().Model = model;
                }
                if (!EditorSceneManager.SaveScene(scene, DamageScenePath))
                    throw new IOException("Could not save the damage stomp scene.");
            }
            catch
            {
                EditorSceneManager.OpenScene(EightArenaScenePath);
                throw;
            }
        }

        [MenuItem("Tools/Gold Spider/Open Unity Physics Stomp (16 arenas)")]
        public static void Open()
        {
            RequireCleanEditMode();
            if (File.Exists(ScenePath))
            {
                EditorSceneManager.OpenScene(ScenePath);
                return;
            }
            var model = AssetDatabase.LoadAssetAtPath<ModelAsset>(SourceModel);
            if (!model) throw new FileNotFoundException("Import the frozen PPO model before building the native scene.", SourceModel);
            // Save the converted scene under a new path; the instrumented legacy scene stays available for comparisons.
            var scene = EditorSceneManager.OpenScene(LegacyPath);
            var roots = scene.GetRootGameObjects();
            var lanes = roots.SelectMany(r => r.GetComponentsInChildren<GoldSpiderTrainingAgent>()).OrderBy(a => a.ArenaIndex).ToArray();
            if (lanes.Length != 16 || !lanes.Select(a => a.ArenaIndex).SequenceEqual(Enumerable.Range(0,16)))
                throw new InvalidDataException("The source scene must have 16 uniquely indexed agents.");
            var strike = roots.SelectMany(r => r.GetComponentsInChildren<GoldSpiderStrikeReward>()).Single();
            var standing = strike.GetComponent<GoldSpiderStandingReward>();
            if (!standing) throw new InvalidDataException("Missing standing reward object.");
            var coordinator = roots.SelectMany(r => r.GetComponentsInChildren<GoldSpiderTrainingCoordinator>()).Single();
            var clock = coordinator.gameObject;
            UnityEngine.Object.DestroyImmediate(coordinator);
            clock.AddComponent<NativeStompClock>();
            clock.name = "Unity Physics Clock";
            foreach (var old in lanes)
            {
                var go = old.gameObject;
                int index = old.ArenaIndex;
                var camera = go.transform.root.GetComponentInChildren<Camera>();
                var bp = go.GetComponent<BehaviorParameters>();
                if (!camera || !bp) throw new InvalidDataException("Incomplete lane " + index);
                UnityEngine.Object.DestroyImmediate(old);
                UnityEngine.Object.DestroyImmediate(go.GetComponent<GoldSpiderStrikeTask>());
                bp.Model = model;
                bp.BehaviorType = BehaviorType.Default;
                go.AddComponent<NativeStompAgent>().Configure(index, strike, standing);
                go.AddComponent<NativeStompView>().Configure(camera);
            }
            if (!EditorSceneManager.SaveScene(scene,ScenePath)) throw new IOException(ScenePath);
        }
    }
}
