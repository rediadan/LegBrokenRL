using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ArcCrawlerResearch.Editor
{
    public static class ArcCrawlerDiagnostics
    {
        [Serializable] private sealed class Item
        {
            public string name, outcome;
            public int joints, bodies, sensorComponents, completed, strikes, failureMask, lastFailureMask, lastStrikeLeg;
            public bool distalConnectionsValid, failedMotorsOff, ownGroundAndTarget;
            public float terrainDifficulty;
            public float[] stepHeights;
            public Vector3 bodyPosition;
        }
        [Serializable] private sealed class Data { public string scene; public bool playing; public Item[] agents; }
        public static string Snapshot()
        {
            var agents = UnityEngine.Object.FindObjectsByType<ArcCrawlerAgent>(FindObjectsSortMode.InstanceID);
            var rows = new Item[agents.Length];
            for (int n = 0; n < agents.Length; n++)
            {
                var a = agents[n];
                bool connected = true, disabled = true, ownership = a.Arena != null && a.Arena.Owner == a &&
                    a.Arena.Target != null && a.Arena.Target.Owner == a;
                int count = 0;
                for (int leg = 0; leg < ArcCrawlerAgent.Legs; leg++)
                {
                    var parts = new[] { a.Upper[leg], a.Lower[leg], a.Distal[leg] };
                    for (int type = 0; type < parts.Length; type++)
                    {
                        var joint = parts[type] != null ? parts[type].GetComponent<ConfigurableJoint>() : null;
                        if (joint != null) count++;
                        if (joint == null) { connected = disabled = false; continue; }
                        int id = type * ArcCrawlerAgent.Legs + leg;
                        if (a.IsFailed(id) && (joint.slerpDrive.maximumForce != 0f ||
                            joint.slerpDrive.positionSpring != 0f || joint.slerpDrive.positionDamper != 0f)) disabled = false;
                        if (type == 2 && joint.connectedBody != a.Lower[leg].GetComponent<Rigidbody>()) connected = false;
                    }
                }
                var heights = new float[a.Arena.Steps.Length];
                for (int i = 0; i < heights.Length; i++)
                {
                    var ground = a.Arena.Steps[i].GetComponent<ArcGround>();
                    ownership &= ground != null && ground.Owner == a;
                    heights[i] = a.Arena.Steps[i].localScale.y;
                }
                rows[n] = new Item
                {
                    name = a.name, outcome = a.LastOutcome, joints = count, bodies = a.GetComponentsInChildren<Rigidbody>().Length,
                    sensorComponents = a.GetComponentsInChildren<Unity.MLAgents.Sensors.SensorComponent>(true).Length,
                    completed = a.EpisodesCompleted, strikes = a.StrikesCompleted, failureMask = a.CurrentFaultMask,
                    lastFailureMask = a.LastFaultMask, lastStrikeLeg = a.LastStrikeLeg,
                    distalConnectionsValid = connected, failedMotorsOff = disabled, ownGroundAndTarget = ownership,
                    terrainDifficulty = a.Arena.CurrentDifficulty, stepHeights = heights, bodyPosition = a.Body.position
                };
            }
            return JsonUtility.ToJson(new Data { scene = SceneManager.GetActiveScene().path,
                playing = EditorApplication.isPlaying, agents = rows }, true);
        }
    }
}
