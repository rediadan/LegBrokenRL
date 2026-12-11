using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CrawlerGaitWideResearch.Editor
{
    public static class GaitDiagnostics
    {
        [Serializable] private sealed class Item
        {
            public string name, outcome;
            public int joints, bodies, extraSensors, episodes, goals, faultMask;
            public bool sharedReward, arenaOwner, distalConnections;
            public float phase, requestedSpeed, velocityMatch, gaitSimilarity, gaitGate, totalStepReward;
            public Vector3 bodyPosition;
        }
        [Serializable] private sealed class Data
        {
            public string scene;
            public bool playing;
            public int rewardObjects;
            public float velocityWeight, gaitWeight, fallPenalty;
            public Item[] agents;
        }
        public static string Snapshot()
        {
            var agents = UnityEngine.Object.FindObjectsByType<GaitCrawlerAgent>(FindObjectsSortMode.InstanceID);
            var rewards = UnityEngine.Object.FindObjectsByType<CrawlerWalkReward>(FindObjectsSortMode.None);
            var rows = new Item[agents.Length];
            for (int n = 0; n < agents.Length; n++)
            {
                var a = agents[n]; bool connected = true;
                for (int i = 0; i < GaitCrawlerAgent.LegCount; i++)
                {
                    var j = a.Distal[i] != null ? a.Distal[i].GetComponent<ConfigurableJoint>() : null;
                    connected &= j != null && a.Lower[i] != null && j.connectedBody == a.Lower[i].GetComponent<Rigidbody>();
                }
                var b = a.LastBreakdown;
                rows[n] = new Item { name = a.name, outcome = a.LastOutcome,
                    joints = a.GetComponentsInChildren<ConfigurableJoint>().Length,
                    bodies = a.GetComponentsInChildren<Rigidbody>().Length,
                    extraSensors = a.GetComponentsInChildren<Unity.MLAgents.Sensors.SensorComponent>(true).Length,
                    episodes = a.EpisodesCompleted, goals = a.GoalsReached, faultMask = a.CurrentFaultMask,
                    sharedReward = rewards.Length == 1 && a.RewardObject == rewards[0],
                    arenaOwner = a.Arena != null && a.Arena.Agent == a, distalConnections = connected,
                    phase = a.GaitPhase, requestedSpeed = a.DesiredSpeed,
                    velocityMatch = b.VelocityMatch, gaitSimilarity = b.Gait, gaitGate = b.GaitGate,
                    totalStepReward = b.Total, bodyPosition = a.Body != null ? a.Body.position : Vector3.zero };
            }
            return JsonUtility.ToJson(new Data { scene = SceneManager.GetActiveScene().path,
                playing = EditorApplication.isPlaying, rewardObjects = rewards.Length,
                velocityWeight = rewards.Length == 1 ? rewards[0].VelocityFacingWeight : 0f,
                gaitWeight = rewards.Length == 1 ? rewards[0].ProceduralGaitWeight : 0f,
                fallPenalty = rewards.Length == 1 ? rewards[0].FallPenalty : 0f, agents = rows }, true);
        }
    }
}
