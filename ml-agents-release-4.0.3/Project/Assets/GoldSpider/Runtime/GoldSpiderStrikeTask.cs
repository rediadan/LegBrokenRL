using System;
using System.IO;
using Newtonsoft.Json.Linq;
using Unity.MLAgents;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderStrikeTask : MonoBehaviour
    {
        // Frozen gait still receives exactly 393 values on the physics worker.
        public const int ObservationCount = 393 + 3 + 6 * 3 + 6 + 1;
        [SerializeField] GoldSpiderStrikeReward rewards;
        [SerializeField, HideInInspector] GoldSpiderStandingReward standing;
        [SerializeField, HideInInspector] GoldSpiderSmallPlayerSettings player;
        public int ExpectedObservations => ObservationCount + (standing ? 8 : 0) + (player ? 2 : 0);
        static readonly string[] StepMetrics = { "targetDistance", "approachProgress", "hit", "hasHit", "hitLeg", "hitSpeed", "hitLift",
            "recoveryFraction", "bodyTravel", "recovered", "upright", "targetSide", "targetRadius", "touchLeg", "touchSpeed", "touchLift", "touches" };
        static readonly string[] EpisodeMetrics = { "hasHit", "hitLeg", "hitSpeed", "hitLift", "recovered", "targetSide" };
        static readonly string[] StandingMetrics = { "standingHeight", "referenceClearance", "standingHeightRatio", "heightDeficit",
            "supportCount", "supportMask", "stanceReady", "liftedFootCount", "hitSupportCount", "hitSupportMask",
            "hitStandingHeightRatio", "hitLiftedFootCount", "hitStanceReady", "strikingFootReplanted", "lowPosture", "touchStandingRejected", "bodyWorldZ" };
        [SerializeField] bool stompTraining;
        [SerializeField] bool nearFootSpawn;
        Transform marker;
        Material markerMaterial;
        bool mixed, sharedTarget, reportSteps, markerHit;
        int side, hitLeg = -1;
        string statsPrefix;
        JObject current;
        readonly GoldSpiderMotionImitation motion = new GoldSpiderMotionImitation();
        GoldSpiderSmallPlayerView playerView;
        Vector2 playerVelocity;
        bool hitAfterLoss, opportunityAfterLoss;
        int plannedLeg, plannedRemovalDecision;
        bool focused;
        string cutReason;
        readonly int[] spawnLegs = { 0, 1, 2, 3, 4, 5 };
        int nextSpawnSlot, spawnBagIndex = -1, spawnLeg = -1;

        public void Configure(GoldSpiderStrikeReward shared, GoldSpiderStandingReward posture = null,
                              GoldSpiderSmallPlayerSettings smallPlayer = null)
        {
            rewards = shared;
            standing = posture;
            player = smallPlayer;
        }
        public void StartArena(int index)
        {
            if (!rewards) throw new InvalidOperationException("A strike agent needs its shared StrikeRewardObject.");
            statsPrefix = "GoldSpiderStrike/Arena" + index;
            if (player && !standing) throw new InvalidOperationException("Small-player pursuit requires standing posture checks.");
            nextSpawnSlot = spawnLegs.Length;
            for (int i = 0; i < spawnLegs.Length; i++) spawnLegs[i] = i;
            var target = player ? new GameObject("Small player") : GameObject.CreatePrimitive(PrimitiveType.Sphere);
            if (!player) target.name = "Foot target";
            marker = target.transform;
            marker.SetParent(transform, false);
            var renderer = target.GetComponent<MeshRenderer>();
            var shader = GraphicsSettings.currentRenderPipeline == null ? Shader.Find("Unlit/Color")
                : Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("HDRP/Unlit");
            if (!shader) shader = renderer ? renderer.sharedMaterial.shader : Shader.Find("Sprites/Default");
            markerMaterial = new Material(shader) { name = player ? "Small player" : "Strike target" };
            if (player)
            {
                playerView = target.AddComponent<GoldSpiderSmallPlayerView>();
                playerView.Build(markerMaterial);
            }
            else
            {
                var collider = target.GetComponent<Collider>();
                collider.enabled = false;
                Destroy(collider);
                renderer.sharedMaterial = markerMaterial;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
            }
            SetMarkerColor(false);
            target.SetActive(false);
        }

        public JObject ResetRequest(int episode, System.Random rng, Func<string, float, float> parameter)
        {
            if ((parameter("gold_stomp_mode", stompTraining ? 1f : 0f) > .5f) != stompTraining)
                throw new InvalidOperationException("The trainer and scene must agree on stomp mode. Open the Gold Spider stomp scene specified by the trainer.");
            if (stompTraining && (!standing || !player))
                throw new InvalidOperationException("Stomp training requires a standing agent and a target.");
            float imitationWeight = stompTraining ? parameter("gold_imitation_weight", .5f)
                : player && player.GetComponent<GoldSpiderRecomposition>() ? parameter("gold_imitation_weight", 0f) : 0f;
            float minimumLift = Mathf.Max(.001f, parameter("gold_strike_min_lift", rewards.minimumLift));
            motion.Reset(imitationWeight, stompTraining, minimumLift);
            int layout = Mathf.Clamp(Mathf.RoundToInt(parameter("gold_strike_side", rewards.DefaultSide)), -1, 1);
            mixed = layout == 0;
            if (player)
            {
                int forcedLeg = Mathf.RoundToInt(parameter("gold_player_spawn_leg", -1));
                var curriculum = player.GetComponent<GoldSpiderRecomposition>();
                focused = !stompTraining && curriculum && curriculum.Focus(rng, parameter, forcedLeg);
                spawnLeg = focused ? 4 : SelectSpawnLeg(rng, layout, forcedLeg);
                if (focused) spawnBagIndex = -1;
                cutReason = "none";
                side = spawnLeg < 3 ? 1 : -1;
            }
            else side = mixed ? (rng.Next(2) == 0 ? 1 : -1) : layout;
            sharedTarget = parameter("gold_strike_shared_target", rewards.sharedTarget ? 1 : 0) >= .5f;
            reportSteps = parameter("gold_strike_diagnostics", 0) >= .5f;
            // Environment parameters are transmitted as float, so use exactly representable seed values.
            int seed = Mathf.RoundToInt(parameter("gold_strike_seed", rng.Next(1 << 23)));
            var request = new JObject {
                ["type"] = "trainReset", ["episode"] = episode, ["seed"] = seed, ["leg"] = -1, ["removeDecision"] = 0,
                ["maxDecisions"] = Mathf.Max(1, Mathf.RoundToInt(parameter("gold_max_decisions", rewards.episodeDecisions))),
                ["strike"] = true, ["strikeSide"] = side, ["strikeVariation"] = Mathf.Clamp01(parameter("gold_strike_variation", rewards.targetVariation)),
                ["strikeSharedTarget"] = sharedTarget,
                ["strikeWalkingControl"] = parameter("gold_strike_walking_control", 0) >= .5f,
                ["strikeBaseWeight"] = Mathf.Clamp01(parameter("gold_strike_base_weight", rewards.publishedGaitWeight)),
                ["residualScale"] = Mathf.Clamp01(parameter("gold_strike_residual_scale", rewards.actionScale)),
                ["strikeMinSpeed"] = Mathf.Max(.001f, parameter("gold_strike_min_speed", rewards.minimumHitSpeed)),
                ["strikeMinLift"] = minimumLift
            };
            if (standing) standing.AddResetParameters(request, parameter);
            if (player)
            {
                request["playerSpawnLeg"] = spawnLeg;
                player.AddResetParameters(request, rng, parameter);
                if (stompTraining)
                {
                    request["stomp"] = true;
                    request["stompNearFootSpawn"] = parameter("gold_stomp_near_foot_spawn", nearFootSpawn ? 1f : 0f) > .5f;
                    request["stompMinDownSpeed"] = parameter("gold_stomp_min_down_speed", .35f);
                    request["stompGroundWindow"] = parameter("gold_stomp_ground_window", .04f);
                    request["leg"] = -1;
                    request["removeDecision"] = 0;
                    request["playerTravel"] = 0f;
                    request["playerSpeed"] = 0f;
                    request["recoilSpeed"] = 0f;
                }
                else if (focused)
                {
                    request["leg"] = 3;
                    request["removeDecision"] = Mathf.Min(12, (int)request["maxDecisions"] - 1);
                    request["cutOnRearSwing"] = true;
                    request["playerDistance"] = 0f;
                    request["middleFootOffset"] = new JArray(0.405000000, -0.045000000);
                }
                plannedLeg = (int)request["leg"];
                plannedRemovalDecision = (int)request["removeDecision"];
                sharedTarget = false;
                hitAfterLoss = opportunityAfterLoss = false;
                playerView.BeginEpisode();
            }
            return request;
        }

        int SelectSpawnLeg(System.Random rng, int layout, int forcedLeg)
        {
            spawnBagIndex = -1;
            if (forcedLeg < -1 || forcedLeg >= spawnLegs.Length) throw new ArgumentOutOfRangeException("gold_player_spawn_leg");
            if (forcedLeg >= 0) return forcedLeg;
            // Explicit fixed-side experiments use their original front pad. The standard mixed scene covers all six.
            if (layout != 0) return layout > 0 ? 0 : 5;
            if (nextSpawnSlot == spawnLegs.Length)
            {
                for (int i = spawnLegs.Length - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (spawnLegs[i], spawnLegs[j]) = (spawnLegs[j], spawnLegs[i]);
                }
                nextSpawnSlot = 0;
            }
            spawnBagIndex = nextSpawnSlot++;
            return spawnLegs[spawnBagIndex];
        }

        public void ReadState(JObject state)
        {
            int leg = (int)state["removedLeg"];
            if (stompTraining && leg != -1) throw new InvalidDataException("Stomp training requires six intact legs.");
            if (!player && leg != -1) throw new InvalidDataException("Day 1 requires six healthy legs.");
            current = (JObject)state["metrics"];
            var coords = (JArray)current["targetPosition"];
            var local = new Vector3((float)coords[0], (float)coords[2], (float)coords[1]);
            float diameter = 2f * (float)current["targetRadius"];
            if (coords.Count != 3 || !float.IsFinite(local.sqrMagnitude) || !float.IsFinite(diameter) || diameter <= 0)
                throw new InvalidDataException("Invalid physical target position or diameter.");
            marker.localPosition = local;
            if (!marker.gameObject.activeSelf) marker.gameObject.SetActive(true);
            if (player)
            {
                playerView.SetDimensions(.5f * diameter, (float)current["playerHeight"]);
                var values = (JArray)state["observation"];
                motion.Observe(values, current);
                playerVelocity = new Vector2((float)values[ExpectedObservations-2], (float)values[ExpectedObservations-1]);
                var cut = state["removalEvent"] as JObject;
                if (cut != null)
                {
                    playerView.ShowRemoval(cut, (int)state["episode"], (int)state["decision"], leg);
                    opportunityAfterLoss = !(bool)current["hasHit"];
                    cutReason = (string)cut["curriculumTrigger"] ?? "scheduled";
                }
                else if (leg >= 0 && (bool)current["hit"]) hitAfterLoss = true;
            }
            else marker.localScale = Vector3.one * diameter;
            bool hit = (bool)current["hasHit"];
            if (markerHit != hit) SetMarkerColor(hit);
            hitLeg = (int)current["hitLeg"];
        }

        void SetMarkerColor(bool hit)
        {
            markerHit = hit;
            Color color = hit ? new Color32(66, 236, 137, 255) : new Color32(255, 79, 23, 255);
            foreach (var prop in new[] { "_Color", "_BaseColor", "_UnlitColor" })
                if (markerMaterial.HasProperty(prop)) markerMaterial.SetColor(prop, color);
        }

        public float Evaluate(string reason) =>
            rewards.Evaluate(current, reason, player) - (standing ? standing.Cost(current, reason, rewards.fallOrExit) : 0f) + motion.Bonus;

        public void RecordStep(StatsRecorder stats, int decision)
        {
            if (standing)
            {
                stats.Add("GoldSpiderStrike/StandingHeightRatio", (float)current["standingHeightRatio"]);
                stats.Add("GoldSpiderStrike/HeightDeficit", (float)current["heightDeficit"]);
            }
            if (!reportSteps) return;
            string prefix = statsPrefix + "/Step/";
            stats.Add(prefix + "imitationBonus", motion.Bonus, StatAggregationMethod.MostRecent);
            if (player)
            {
                var burst = playerView.LastBurst;
                Report(stats, prefix, "playerSpawnLeg");
                Report(stats, prefix, "playerSpawnNearestLeg");
                Report(stats, prefix, "playerSpawnRobotClearance");
                stats.Add(prefix + "playerSpawnBagIndex", spawnBagIndex, StatAggregationMethod.MostRecent);
                var spawn = (JArray)current["playerSpawnLocalPosition"];
                stats.Add(prefix + "spawnLocalX", (float)spawn[0], StatAggregationMethod.MostRecent);
                stats.Add(prefix + "spawnLocalY", (float)spawn[1], StatAggregationMethod.MostRecent);
                stats.Add(prefix + "spawnLocalZ", (float)spawn[2], StatAggregationMethod.MostRecent);
                stats.Add(prefix + "episodeBurstCount", playerView.EpisodeBursts, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "lastBurstDecision", (int?)burst?["decision"] ?? -1, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "lastBurstLeg", (int?)burst?["leg"] ?? -1, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "lastBurstDx", (float?)burst?["direction"]?[0] ?? 0f, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "lastBurstDy", (float?)burst?["direction"]?[1] ?? 0f, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "playerVelocityForward", playerVelocity.x, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "playerVelocityLeft", playerVelocity.y, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "playerHeight", (float)current["playerHeight"], StatAggregationMethod.MostRecent);
                var size = playerView.RenderedSize;
                stats.Add(prefix + "renderedPlayerHeight", size.y, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "renderedPlayerWidth", size.x, StatAggregationMethod.MostRecent);
            }
            foreach (var field in StepMetrics) Report(stats, prefix, field);
            if (stompTraining)
            {
                Report(stats, prefix, "postHitDecisions");
                Report(stats, prefix, "recoveryAchievedThisStep");
            }
            if (standing)
            {
                foreach (var field in StandingMetrics) Report(stats, prefix, field);
                Report(stats, prefix, "targetGroundHeight");
                Report(stats, prefix, "targetBottomClearance");
                Report(stats, prefix, "initialTargetSurfaceGap");
                float height = player ? playerView.RenderedSize.y : marker.localScale.y;
                stats.Add(prefix + "renderedTargetBottom", marker.localPosition.y - height * .5f, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "mixedLayout", mixed ? 1f : 0f, StatAggregationMethod.MostRecent);
            }
            stats.Add(prefix + "decision", decision, StatAggregationMethod.MostRecent);
            var p = (JArray)current["targetPosition"];
            stats.Add(prefix + "targetX", (float)p[0], StatAggregationMethod.MostRecent);
            stats.Add(prefix + "targetY", (float)p[1], StatAggregationMethod.MostRecent);
            stats.Add(prefix + "targetZ", (float)p[2], StatAggregationMethod.MostRecent);
        }

        public void RecordEnd(StatsRecorder stats, string reason, int decision, float totalReward)
        {
            if (motion.Weight > 0f) stats.Add("GoldSpiderImitation/EpisodeBonus", motion.Total);
            if (stompTraining && (bool)current["hasHit"])
            {
                stats.Add("GoldSpiderStomp/ImpactDownSpeed", (float)current["hitSpeed"]);
                stats.Add("GoldSpiderStomp/PeakPadLift", (float)current["hitLift"]);
                stats.Add("GoldSpiderStomp/ImpactGroundGap", (float)current["stompHitGap"]);
                stats.Add("GoldSpiderStomp/PostHitSeconds", (int)current["postHitDecisions"] / 30f);
            }
            if (player)
            {
                bool hit = (bool)current["hasHit"];
                if (player.GetComponent<GoldSpiderRecomposition>())
                {
                    stats.Add("GoldSpiderTransfer/FocusedEpisode", focused ? 1f : 0f);
                    if (focused)
                    {
                        stats.Add("GoldSpiderTransfer/SwingTriggered", cutReason == "swing" ? 1f : 0f);
                        stats.Add("GoldSpiderTransfer/AlternateHitPerEpisode", hitAfterLoss && hitLeg != 3 ? 1f : 0f);
                        stats.Add("GoldSpiderTransfer/AlternateHitAndRecovery", hitAfterLoss && hitLeg != 3 && (bool)current["recovered"] ? 1f : 0f);
                    }
                }
                var sidePrefix = "GoldSpiderSmallPlayer/" + (side > 0 ? "Left/" : "Right/");
                stats.Add("GoldSpiderSmallPlayer/SpawnLeg" + spawnLeg + "/HitRate", hit ? 1f : 0f);
                stats.Add(sidePrefix + "HitRate", hit ? 1f : 0f);
                stats.Add(sidePrefix + "RecoveryRate", (bool)current["recovered"] ? 1f : 0f);
                if (opportunityAfterLoss) stats.Add(sidePrefix + "PostLossHitRate", hitAfterLoss ? 1f : 0f);
                stats.Add("GoldSpiderSmallPlayer/LossRate", playerView.EpisodeBursts > 0 ? 1f : 0f);
                if (hit)
                    for (int leg = 0; leg < 6; leg++)
                        stats.Add(sidePrefix + "HitFootShare/" + leg, hitLeg == leg ? 1f : 0f);
            }
            stats.Add("GoldSpiderStrike/HitRate", (bool)current["hasHit"] ? 1f : 0f);
            stats.Add("GoldSpiderStrike/RecoveryRate", (bool)current["recovered"] ? 1f : 0f);
            stats.Add("GoldSpiderStrike/FallRate", reason == "fell" ? 1f : 0f);
            if (standing)
            {
                stats.Add("GoldSpiderStrike/LowPostureRate", reason == "lowPosture" ? 1f : 0f);
                if ((bool)current["hasHit"])
                {
                    stats.Add("GoldSpiderStrike/HitHeightRatio", (float)current["hitStandingHeightRatio"]);
                    stats.Add("GoldSpiderStrike/HitSupportingFeet", (float)current["hitSupportCount"]);
                }
            }
            if ((bool)current["hasHit"]) stats.Add("GoldSpiderStrike/HitSpeed", (float)current["hitSpeed"]);
            if (!reportSteps) return;
            string prefix = statsPrefix + "/Episode/";
            if (player)
            {
                stats.Add(prefix + "playerSpawnLeg", spawnLeg, StatAggregationMethod.MostRecent);
                stats.Add(prefix + "playerSpawnBagIndex", spawnBagIndex, StatAggregationMethod.MostRecent);
            }
            foreach (var field in EpisodeMetrics) Report(stats, prefix, field);
            if (stompTraining)
            {
                Report(stats, prefix, "postHitDecisions");
                Report(stats, prefix, "everRecovered");
                stats.Add(prefix + "postHitLimit", reason == "postHitLimit" ? 1f : 0f, StatAggregationMethod.MostRecent);
            }
            if (standing) foreach (var field in StandingMetrics) Report(stats, prefix, field);
            stats.Add(prefix + "decision", decision, StatAggregationMethod.MostRecent);
            stats.Add(prefix + "return", totalReward, StatAggregationMethod.MostRecent);
            stats.Add(prefix + "fell", reason == "fell" ? 1f : 0f, StatAggregationMethod.MostRecent);
            stats.Add(prefix + "timeout", reason == "timeout" ? 1f : 0f, StatAggregationMethod.MostRecent);
        }

        void Report(StatsRecorder stats, string prefix, string field)
        {
            var value = current[field];
            float number = value.Type == JTokenType.Boolean ? ((bool)value ? 1f : 0f) : (float)value;
            stats.Add(prefix + field, number, StatAggregationMethod.MostRecent);
        }

        static readonly string[] SpawnLegNames = { "front left", "middle left", "rear left", "rear right", "middle right", "front right" };
        public string Status => (player && spawnLeg >= 0 ? "Player start: " + SpawnLegNames[spawnLeg] :
            (mixed ? "Mixed " : "Fixed ") + (side > 0 ? "left" : "right")) +
            (sharedTarget ? " · Wide" : "") + (markerHit ? " · Foot " + hitLeg + " hit" : " · Reach") +
            (standing && current != null ? " · Height " + ((float)current["standingHeightRatio"]).ToString("P0")
                + " · Support " + (int)current["supportCount"] : "");

        public JObject Diagnostics() => new JObject {
            ["side"] = side, ["mixed"] = mixed, ["sharedTarget"] = sharedTarget, ["marker"] = marker && marker.gameObject.activeSelf,
            ["hasHit"] = markerHit, ["hitLeg"] = hitLeg, ["metrics"] = current?.DeepClone(),
            ["imitationWeight"] = motion.Weight, ["imitationTotal"] = motion.Total,
            ["smallPlayer"] = (bool)player, ["focusedRecomposition"] = focused, ["cutReason"] = cutReason,
            ["playerSpawnLeg"] = spawnLeg, ["playerSpawnBagIndex"] = spawnBagIndex,
            ["plannedLeg"] = plannedLeg, ["plannedRemovalDecision"] = plannedRemovalDecision,
            ["playerView"] = playerView ? playerView.Diagnostics(playerVelocity) : null
        };

        void OnDestroy()
        {
            if (markerMaterial) Destroy(markerMaterial);
        }
    }
}
