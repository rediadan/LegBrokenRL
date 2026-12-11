using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.MLAgents.Policies;
using CrawlerGaitWideResearch;

namespace CrawlerAMPResearch.Editor
{
    public static class AmpSceneBuilder
    {
        const string SourcePath = "Assets/CrawlerGaitWideResearch/Scenes/CrawlerGaitWalk_16_arenas_spread075_stride080.unity";
        const string Folder = "Assets/CrawlerAMPResearch/Scenes";
        public const string TargetPath = Folder + "/CrawlerAMPWalk_16.unity";
        public const string Behavior = "CrawlerAMPWalkV1";

        [MenuItem("Crawler AMP Research/Create 16-area walking scene")]
        public static void Build()
        {
            var source=SceneManager.GetActiveScene();
            if(EditorApplication.isPlayingOrWillChangePlaymode || SceneManager.sceneCount!=1 ||
                source.isDirty || source.path!=SourcePath)
                throw new InvalidOperationException("Open the clean 16-area source scene before creating the AMP scene.");
            var agents=UnityEngine.Object.FindObjectsByType<GaitCrawlerAgent>(FindObjectsInactive.Include,FindObjectsSortMode.None);
            var rewards=UnityEngine.Object.FindObjectsByType<CrawlerWalkReward>(FindObjectsInactive.Include,FindObjectsSortMode.None);
            if(agents.Length!=16 || rewards.Length!=1) throw new InvalidOperationException("Unexpected source arena setup.");
            if(File.Exists(TargetPath)) throw new InvalidOperationException("AMP scene already exists; refusing to overwrite.");
            if(!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/CrawlerAMPResearch","Scenes");
            if(!EditorSceneManager.SaveScene(source,TargetPath,true)) throw new InvalidOperationException("Could not save scene copy.");
            var copy=EditorSceneManager.OpenScene(TargetPath,OpenSceneMode.Single);
            agents=UnityEngine.Object.FindObjectsByType<GaitCrawlerAgent>(FindObjectsInactive.Include,FindObjectsSortMode.None);
            rewards=UnityEngine.Object.FindObjectsByType<CrawlerWalkReward>(FindObjectsInactive.Include,FindObjectsSortMode.None);
            if(agents.Length!=16 || rewards.Length!=1) throw new InvalidOperationException("Unexpected copied scene setup.");
            var reward=rewards[0];
            reward.ProceduralGaitWeight=0f; // No hand-coded gait bonus in the adversarial experiment.
            reward.CycleSeconds=1.35f; reward.StrideLength=1f; reward.ShowReferenceMarkers=false;
            var styleSettings=reward.GetComponent<AMPRewardSettings>();
            if(styleSettings==null) styleSettings=reward.gameObject.AddComponent<AMPRewardSettings>();
            styleSettings.MotionStyleStrength=0.02f;
            foreach(var a in agents)
            {
                var p=a.GetComponent<BehaviorParameters>();
                if(p==null || p.BrainParameters.VectorObservationSize!=221 || p.BrainParameters.ActionSpec.NumContinuousActions!=28 || a.RewardObject!=reward)
                    throw new InvalidOperationException("Copied agent contract mismatch.");
                a.EpisodeSeconds=120f; a.MaxStep=0;
                p.BehaviorName=Behavior; p.Model=null; p.BehaviorType=BehaviorType.Default;
                EditorUtility.SetDirty(a);
                EditorUtility.SetDirty(p);
            }
            EditorUtility.SetDirty(reward);
            EditorUtility.SetDirty(styleSettings);
            EditorSceneManager.MarkSceneDirty(copy);
            if(!EditorSceneManager.SaveScene(copy)) throw new InvalidOperationException("Could not save AMP scene changes.");
            AssetDatabase.SaveAssets();
            Debug.Log("AMP_SCENE_READY path="+TargetPath+" agents="+agents.Length+" observation=221 actions=28 proceduralWeight="+reward.ProceduralGaitWeight);
        }
    }
}
