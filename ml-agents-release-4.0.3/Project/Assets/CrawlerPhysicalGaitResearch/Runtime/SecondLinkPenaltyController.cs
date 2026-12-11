using System;
using CrawlerGaitWideResearch;
using Unity.MLAgents;
using UnityEngine;

namespace CrawlerPhysicalGaitResearch
{
    // Hooks into the existing agent's episode and reward lifecycle; no action or observation changes.
    [DefaultExecutionOrder(-10000)]
    [RequireComponent(typeof(GaitCrawlerAgent))]
    public sealed class SecondLinkPenaltyController : MonoBehaviour
    {
        public SecondLinkPenaltySettings Settings;
        public SecondLinkGroundContact[] Contacts = new SecondLinkGroundContact[GaitCrawlerAgent.LegCount];
        public float EpisodeLegSeconds { get; private set; }
        public float EpisodePenalty { get; private set; }
        public float TotalLegSeconds { get; private set; }
        public float TotalPenalty { get; private set; }
        public int AppliedTicks { get; private set; }
        public int GroundedLegCount { get; private set; }

        private GaitCrawlerAgent agent;
        private void OnEnable()
        {
            if (!Application.isPlaying) return;
            agent = GetComponent<GaitCrawlerAgent>();
            if (Settings == null || agent.RewardObject == null || Settings.gameObject != agent.RewardObject.gameObject ||
                Contacts == null || Contacts.Length != GaitCrawlerAgent.LegCount)
                throw new InvalidOperationException("Second-link penalty requires settings on RewardObject and four contacts.");
            for (int i = 0; i < Contacts.Length; ++i)
                if (Contacts[i] == null || Contacts[i].Agent != agent || Contacts[i].LegIndex != i ||
                    Contacts[i].transform != agent.Lower[i])
                    throw new InvalidOperationException("Second-link contact configuration invalid for leg " + i);
            agent.EpisodeResetting += ResetEpisode;
            agent.BeforeStepReward += Apply;
            agent.EpisodeFinishing += RecordEpisode;
        }
        private void OnDisable()
        {
            if (agent == null) return;
            agent.EpisodeResetting -= ResetEpisode;
            agent.BeforeStepReward -= Apply;
            agent.EpisodeFinishing -= RecordEpisode;
        }
        private void ResetEpisode()
        {
            EpisodeLegSeconds = EpisodePenalty = 0f;
            GroundedLegCount = 0;
            foreach (var contact in Contacts) contact.ResetContacts();
        }
        private void Apply(float dt)
        {
            GroundedLegCount = 0;
            foreach (var contact in Contacts) if (contact.Grounded) ++GroundedLegCount;
            if (GroundedLegCount == 0 || !Settings.isActiveAndEnabled) return;
            float rate = Settings.PenaltyPerSecondPerLeg;
            if (float.IsNaN(rate) || float.IsInfinity(rate) || rate < 0f)
                throw new InvalidOperationException("Second-link penalty rate must be finite and non-negative.");
            float legSeconds = GroundedLegCount * dt;
            float reward = -rate * legSeconds;
            if (!agent.AddAuxiliaryReward(reward)) return;
            EpisodeLegSeconds += legSeconds;
            TotalLegSeconds += legSeconds;
            EpisodePenalty += reward;
            TotalPenalty += reward;
            ++AppliedTicks;
        }
        private void RecordEpisode()
        {
            var stats = Academy.Instance.StatsRecorder;
            stats.Add("CrawlerGait/SecondLinkLegSeconds", EpisodeLegSeconds);
            stats.Add("CrawlerGait/SecondLinkPenalty", EpisodePenalty);
        }
    }
}
