using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace GoldSpider.Editor
{
    public static class GoldSpiderScene
    {
        public const string ScenePath = "Assets/GoldSpider/Scenes/GoldSpiderArena.unity";
        public const string LegLossPath = "Assets/GoldSpider/Scenes/GoldSpiderLegLoss.unity";
        public const string TrainingPath = "Assets/GoldSpider/Scenes/GoldSpiderPPOTraining.unity";
        public const string TrainingFourPath = "Assets/GoldSpider/Scenes/GoldSpiderPPOTraining4.unity";
        public const string StrikeDayOnePath = "Assets/GoldSpider/Scenes/GoldSpiderStrikeDay1Training4.unity";
        public const string StandingStrikePath = "Assets/GoldSpider/Scenes/GoldSpiderStandingStrikeTraining4.unity";
        public const string SmallPlayerPath = "Assets/GoldSpider/Scenes/GoldSpiderSmallPlayerTraining4.unity";

        [MenuItem("Tools/Gold Spider/Open Arena")]
        public static void Open() => OpenScene(ScenePath, false);

        [MenuItem("Tools/Gold Spider/Open Leg Loss Experiment")]
        public static void OpenLegLoss() => OpenScene(LegLossPath, true);

        [MenuItem("Tools/Gold Spider/Open PPO Training")]
        public static void OpenTraining() => OpenScene(TrainingPath, true);

        [MenuItem("Tools/Gold Spider/Open 4-Arena PPO Training")]
        public static void OpenTrainingFour() => OpenScene(TrainingFourPath, true);

        [MenuItem("Tools/Gold Spider/Open Day 1 Strike Training (4 Arenas)")]
        public static void OpenStrikeDayOneFour() => OpenScene(StrikeDayOnePath, true);

        [MenuItem("Tools/Gold Spider/Open Standing Strike Training (4 Arenas)")]
        public static void OpenStandingStrikeFour() => OpenScene(StandingStrikePath, true);

        [MenuItem("Tools/Gold Spider/Open Small Player Training (4 Arenas)")]
        public static void OpenSmallPlayerFour() => OpenScene(SmallPlayerPath, true);

        static void OpenScene(string path, bool legLoss)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (File.Exists(path))
            {
                EditorSceneManager.OpenScene(path);
                return;
            }
            Directory.CreateDirectory("Assets/GoldSpider/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            bool pursuit = path == SmallPlayerPath;
            bool standing = path == StandingStrikePath || pursuit;
            bool strike = path == StrikeDayOnePath || standing;
            if (path == TrainingPath || path == TrainingFourPath || strike)
            {
                int arenaCount = path == TrainingPath ? 1 : 4;
                if (arenaCount == 4)
                    new GameObject("Training Coordinator").AddComponent<GoldSpiderTrainingCoordinator>();
                var reward = strike ? null : new GameObject("RewardObject").AddComponent<GoldSpiderReward>();
                var strikeReward = strike ? new GameObject("StrikeRewardObject").AddComponent<GoldSpiderStrikeReward>() : null;
                var stance = standing ? strikeReward.gameObject.AddComponent<GoldSpiderStandingReward>() : null;
                var player = pursuit ? strikeReward.gameObject.AddComponent<GoldSpiderSmallPlayerSettings>() : null;
                if (standing)
                {
                    strikeReward.publishedGaitWeight = 0f;
                    strikeReward.targetLayout = GoldSpiderStrikeReward.TargetLayout.MixedSides;
                }
                if (pursuit)
                {
                    strikeReward.episodeDecisions = 360;
                    strikeReward.displacementCostPerSecond = 0f;
                }
                for (int index = 0; index < arenaCount; index++)
                    CreateTrainingArena(index, arenaCount, reward, strikeReward, stance, player);
            }
            else
            {
                var arena = new GameObject("Gold Spider Arena").AddComponent<GoldSpiderArena>();
                arena.ConfigureLegLossExperiment(legLoss);
                CreateCamera(null, 0, false);
            }
            var light = new GameObject("Sun").AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color32(253, 251, 246, 255);
            light.intensity = 1.15f;
            light.shadows = LightShadows.Soft;
            light.transform.rotation = Quaternion.LookRotation(-new Vector3(3.9f, 4.1f, 8f));
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color32(174, 195, 227, 255);
            RenderSettings.ambientEquatorColor = new Color32(174, 179, 184, 255);
            RenderSettings.ambientGroundColor = new Color32(184, 171, 152, 255);
            RenderSettings.sun = light;
            if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException("Could not save " + path);
        }

        static void CreateTrainingArena(int index, int arenaCount, GoldSpiderReward reward, GoldSpiderStrikeReward strikeReward,
                                       GoldSpiderStandingReward stance, GoldSpiderSmallPlayerSettings player)
        {
            bool splitView = arenaCount > 1;
            Transform root = null;
            if (splitView)
            {
                root = new GameObject("Arena " + (index + 1)).transform;
                // The course is 72 x 44 m. Other courses sit beyond this camera's far clip.
                root.position = new Vector3(256 * (index % 2), 0, 256 * (index / 2));
            }
            var camera = CreateCamera(root, index, splitView);
            var go = new GameObject("Gold Spider PPO Agent");
            go.transform.SetParent(root, false);
            var policy = go.AddComponent<BehaviorParameters>();
            policy.BehaviorName = player ? "GoldSpiderSmallPlayerPPO" :
                stance ? "GoldSpiderStandingStrikePPO" : strikeReward ? "GoldSpiderStrikeDay1PPO" : "GoldSpiderLegLossPPO";
            policy.BehaviorType = BehaviorType.Default;
            policy.BrainParameters.NumStackedVectorObservations = 1;
            policy.BrainParameters.ActionSpec = ActionSpec.MakeContinuous(24);
            var agent = go.AddComponent<GoldSpiderTrainingAgent>();
            if (strikeReward)
            {
                var task = go.AddComponent<GoldSpiderStrikeTask>();
                task.Configure(strikeReward, stance, player);
                policy.BrainParameters.VectorObservationSize = task.ExpectedObservations;
            }
            else
            {
                agent.SetRewardObject(reward);
                policy.BrainParameters.VectorObservationSize = 393;
            }
            agent.ConfigureArena(index, camera);
        }

        static Camera CreateCamera(Transform arenaRoot, int index, bool splitView)
        {
            var camera = new GameObject("Game Camera").AddComponent<Camera>();
            camera.transform.SetParent(arenaRoot, false);
            if (index == 0) camera.tag = "MainCamera";
            if (splitView)
                camera.rect = new Rect((index % 2) * .5f, (1 - index / 2) * .5f, .5f, .5f);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color32(227, 234, 238, 255);
            camera.fieldOfView = 42;
            camera.nearClipPlane = .05f;
            camera.farClipPlane = splitView ? 100 : 160;
            camera.transform.localPosition = new Vector3(2.16f, 3.16f, -6.24f);
            camera.transform.LookAt((arenaRoot ? arenaRoot.position : Vector3.zero) + Vector3.up);
            return camera;
        }
    }
}
