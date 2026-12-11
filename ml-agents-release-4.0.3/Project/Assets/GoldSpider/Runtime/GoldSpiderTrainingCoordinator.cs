using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.MLAgents;
using UnityEngine;

namespace GoldSpider
{
    public sealed class GoldSpiderTrainingCoordinator : MonoBehaviour
    {
        readonly List<GoldSpiderTrainingAgent> arenas = new List<GoldSpiderTrainingAgent>();
        Academy academy;
        bool previousStepping, failed;
        double nextPreview;

        public void Register(GoldSpiderTrainingAgent agent)
        {
            if (arenas.Count == 0)
            {
                academy = Academy.Instance;
                previousStepping = academy.AutomaticSteppingEnabled;
                academy.AutomaticSteppingEnabled = false;
                failed = false;
            }
            foreach (var existing in arenas)
                if (existing.ArenaIndex == agent.ArenaIndex) throw new InvalidOperationException("Duplicate Gold Spider arena index.");
            arenas.Add(agent);
            arenas.Sort((a, b) => a.ArenaIndex.CompareTo(b.ArenaIndex));
        }

        public void Unregister(GoldSpiderTrainingAgent agent)
        {
            if (arenas.Remove(agent) && arenas.Count == 0) RestoreStepping();
        }

        void RestoreStepping()
        {
            if (academy != null && Academy.IsInitialized) academy.AutomaticSteppingEnabled = previousStepping;
            academy = null;
        }

        void Update()
        {
            if (failed || arenas.Count == 0 || academy == null) return;
            try
            {
                bool allReady = true;
                foreach (var agent in arenas) allReady &= agent.PrepareHost();
                if (!allReady) return;
                bool training = academy.IsCommunicatorOn;
                if (training)
                {
                    int expected = Mathf.RoundToInt(academy.EnvironmentParameters.GetWithDefault("gold_expected_arenas", 0f));
                    if (expected > 0 && expected != arenas.Count)
                        throw new InvalidOperationException($"The trainer expects {expected} Gold Spider arenas, but the open scene has {arenas.Count}.");
                }
                if (!training && Time.realtimeSinceStartupAsDouble < nextPreview) return;
                var budget = Stopwatch.StartNew();
                for (int i = 0; i < 8; i++)
                {
                    // All OnActionReceived callbacks dispatch to independent physics workers before
                    // waiting for any one of them, so a single policy request advances every arena.
                    FinishOutstanding();
                    academy.EnvironmentStep();
                    FinishOutstanding();
                    if (!training || budget.ElapsedMilliseconds >= 14) break;
                }
                foreach (var agent in arenas) agent.DrawLatestPose();
                nextPreview = Time.realtimeSinceStartupAsDouble + 1.0 / 30;
            }
            catch (Exception ex)
            {
                failed = true;
                foreach (var agent in arenas) agent.Fail(ex);
            }
        }

        void FinishOutstanding()
        {
            bool resetPending;
            do
            {
                resetPending = false;
                foreach (var agent in arenas)
                {
                    agent.FinishStep();
                    // A terminal transition queues only this arena's reset. Its terminal observation
                    // and reward have already been handed to ML-Agents before loading the new state.
                    resetPending |= agent.HasPending;
                }
            } while (resetPending);
        }

        void OnDestroy() => RestoreStepping();
    }
}
