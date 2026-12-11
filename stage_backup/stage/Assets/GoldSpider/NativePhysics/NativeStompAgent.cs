using System;
using Newtonsoft.Json.Linq;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class NativeStompAgent : Agent
    {
        [SerializeField] int arenaIndex;
        [SerializeField] GoldSpiderStrikeReward strikeReward;
        [SerializeField] GoldSpiderStandingReward standingReward;
        [SerializeField] NativeStompDamageSettings damage;
        readonly NativeStompTask task = new NativeStompTask();
        readonly GoldSpiderNativeObservations observations = new GoldSpiderNativeObservations();
        readonly GoldSpiderMotionImitation imitation = new GoldSpiderMotionImitation();
        readonly float[] action = new float[24];
        readonly float[] neutral = new float[24];
        readonly float[] previousApplied = new float[24];
        float[] current = new float[GoldSpiderNativeObservations.Size];
        readonly int[] legs = {0, 1, 2, 3, 4, 5};
        readonly JObject metrics = new JObject();
        readonly JArray imitationInput = new JArray();
        System.Random rng;
        Academy academy;
        int nextLeg = 6, ticks, limit;
        int sceneArenaCount;
        bool running, actionInFlight;
        bool automaticDamageLesson;
        float actionChange, jointLimitExcess, actionChangeSum, postHitNeutralSimSum, residualScale, yawAlignedBonus;
        int postHitPolishCount;
        float[][] nextProbe, activeProbe;
        int probeLeg, probeSeed;
        int probeLesson = -1;
        Vector2? probeOffset;

        public GoldSpiderNativeRig Rig { get; private set; }
        public int ArenaIndex => arenaIndex;
        public Vector3 TargetPosition => task.Target;
        public float TargetRadius => task.Radius;
        public float TargetHeight => task.Height;
        public int MissingLeg => Rig ? Rig.MissingLeg : -1;
        public Vector3 TargetVelocity => task.TargetVelocity;
        public float TargetSpeed => task.TargetSpeed;
        public int StanceReadyDrops => task.StanceReadyDrops;
        public int DropsByHeight => task.DropsByHeight;
        public int DropsByUpright => task.DropsByUpright;
        public int DropsByNonFoot => task.DropsByNonFoot;
        public int DropsBySupports => task.DropsBySupports;
        public int DropsByMultiRaised => task.DropsByMultiRaised;
        public bool BalanceAfterBreak => task.BalanceAfterBreak;
        public bool DamageExperiment => damage != null;
        public int DamageLesson => task.Lesson;
        public int PlacementFoot => task.PlacementFoot;
        public float StompProgress => task.StrikeProgress;
        public bool YawAlignMode => task.YawAlignMode;
        public bool YawAligned => task.YawAligned;
        public float InitialYawErrorDeg => task.InitialYawErrorDeg;
        public float BestYawErrorDeg => task.BestYawErrorDeg;
        public float CurrentYawErrorDeg => task.CurrentYawErrorDeg;
        public float BestApproachGap => task.BestApproachGap;
        public bool TurnOnlyMode => task.TurnOnlyMode;
        public int TurnsCompleted => task.TurnsCompleted;
        public float TotalYawTurnedDeg => task.TotalYawTurnedDeg;
        public float MeanTurnJointImitation => task.MeanTurnJointImitation;
        public float MeanTurnFootImitation => task.MeanTurnFootImitation;
        public float MeanTurnContactImitation => task.MeanTurnContactImitation;
        public bool HasHit => task.HitLeg >= 0;
        public int HitLeg => task.HitLeg;
        public int SpawnLeg { get; private set; }
        public int Seed { get; private set; }
        public int PhysicsTicks { get; private set; }
        public int Decisions { get; private set; }
        public int TotalDecisions { get; private set; }
        public int TotalHits { get; private set; }
        public int TotalRecoveries { get; private set; }
        public int MaxRecoveryDecisions { get; private set; }
        public int LastEpisodeHitLeg { get; private set; } = -1;
        public bool LastEpisodeRecovered { get; private set; }
        public string LastEnd { get; private set; } = "";
        public float StandingHeightRatio => task.HeightRatio;
        public int SupportMask => task.SupportMask;
        public int RaisedMask => task.RaisedMask;
        public bool StanceReady => task.StanceReady;
        public bool Replanted => task.Replanted;
        public int PostHitDecisions => task.PostHitDecisions;
        public int StableDecisions => task.StableDecisions;
        public bool Recovered => StableDecisions >= 15;
        public float LastHitSpeed { get; private set; }
        public float LastHitLift { get; private set; }
        public float OtherFeetStability => task.SupportStability.Score;
        public float SupportBonusThisEpisode { get; private set; }
        public bool HasEpisode => running;
        // Raised after each true PhysX result, before termination/reset, for local replay tests.
        public event Action<NativeStompAgent> AfterPhysicsSample;
        public event Action<NativeStompAgent> AfterDecision;

        public void Configure(int index, GoldSpiderStrikeReward sharedStrike, GoldSpiderStandingReward sharedStanding)
        {
            arenaIndex = index;
            strikeReward = sharedStrike;
            standingReward = sharedStanding;
        }

        public void ConfigureDamage(NativeStompDamageSettings settings) => damage = settings;

        public override void Initialize()
        {
            if (!strikeReward || !standingReward)
                throw new InvalidOperationException("Native Gold Spider requires the shared strike and standing RewardObject components.");
            Rig = GetComponent<GoldSpiderNativeRig>();
            if (!Rig) Rig = gameObject.AddComponent<GoldSpiderNativeRig>();
            Rig.Build();
            for (int i = imitationInput.Count; i < GoldSpiderNativeObservations.Size; ++i) imitationInput.Add(0f);
            rng = new System.Random(unchecked(4001 + 104729 * arenaIndex));
            MaxStep = 0; // Use the task's real action count; the Academy also steps the physics substeps.
            academy = Academy.Instance;
            sceneArenaCount = FindObjectsByType<NativeStompAgent>(FindObjectsSortMode.None).Length;
            academy.AgentPreStep += BeforePhysics;
        }

        protected override void OnDisable()
        {
            if (academy != null) academy.AgentPreStep -= BeforePhysics;
            running = false;
            base.OnDisable();
        }

        float Param(string name, float fallback)
        {
            var env = academy.EnvironmentParameters;
            return env.GetWithDefault(name + "_" + arenaIndex, env.GetWithDefault(name, fallback));
        }

        int SelectLeg()
        {
            int forced = Mathf.RoundToInt(Param("gold_player_spawn_leg", -1));
            if (forced != -1)
            {
                if (forced < 0 || forced >= legs.Length) throw new ArgumentOutOfRangeException("gold_player_spawn_leg");
                return forced;
            }
            int side = Mathf.RoundToInt(Param("gold_strike_side", strikeReward.DefaultSide));
            if (side != 0) return side > 0 ? 0 : 5;
            int focusLeg = Mathf.RoundToInt(Param("gold_focus_leg", -1));
            float focusProb = Mathf.Clamp01(Param("gold_focus_leg_prob", 0f));
            if (focusLeg >= 0 && focusLeg < legs.Length && focusProb > 0f)
            {
                if (rng.NextDouble() < focusProb) return focusLeg;
                int other = rng.Next(legs.Length - 1);
                return other >= focusLeg ? other + 1 : other;
            }
            if (nextLeg >= legs.Length)
            {
                for (int i = legs.Length - 1; i > 0; --i)
                {
                    int j = rng.Next(i + 1);
                    (legs[i], legs[j]) = (legs[j], legs[i]);
                }
                nextLeg = 0;
            }
            return legs[nextLeg++];
        }

        public override void OnEpisodeBegin()
        {
            if (academy.IsCommunicatorOn)
            {
                int expected = Mathf.RoundToInt(Param("gold_expected_arenas", sceneArenaCount));
                if (expected != sceneArenaCount)
                    throw new InvalidOperationException($"Trainer expects {expected} arenas; this native stomp scene has {sceneArenaCount}.");
                if ((Param("gold_native_stomp_damage", damage ? 1f : 0f) > .5f) != DamageExperiment)
                    throw new InvalidOperationException("The trainer selected a different native stomp scene.");
            }
            activeProbe = nextProbe;
            nextProbe = null;
            Rig.ResetPose();
            for (int i = 0; i < neutral.Length; i++) neutral[i] = Rig.NormalizedTarget(i);
            Array.Clear(previousApplied, 0, previousApplied.Length);
            residualScale = Mathf.Clamp01(Param("gold_strike_residual_scale", strikeReward.actionScale));
            if (Param("gold_stomp_mode",1f) < .5f || Param("gold_stomp_near_foot_spawn",1f) < .5f ||
                Param("gold_loss_leg",-1f) != -1f || Param("gold_player_loss_probability",0f) != 0f ||
                Param("gold_player_travel",0f) != 0f || Param("gold_player_speed",0f) != 0f)
                throw new InvalidOperationException("Legacy damage and target movement parameters are unavailable in native stomp.");
            limit = Mathf.Max(1, Mathf.RoundToInt(Param("gold_max_decisions", strikeReward.episodeDecisions)));
            SpawnLeg = activeProbe == null ? SelectLeg() : probeLeg;
            Seed = activeProbe == null ? Mathf.RoundToInt(Param("gold_strike_seed", rng.Next(1 << 23))) : probeSeed;
            float lift = Mathf.Max(.001f, Param("gold_strike_min_lift", strikeReward.minimumLift));
            bool turnOnlyMode = damage && activeProbe == null && Param("gold_turn_only", 0f) > .5f;
            imitation.Reset(turnOnlyMode ? 0f : Param("gold_imitation_weight", .5f), true, lift);
            float minHeight = Param("gold_strike_min_height_ratio", standingReward.minimumHitHeightRatio);
            float preferred = Param("gold_strike_target_height_ratio", standingReward.targetHeightRatio);
            float low = Param("gold_strike_low_height_ratio", standingReward.collapseHeightRatio);
            if (!(low > 0f && low < minHeight && minHeight <= preferred && preferred <= 1f))
                throw new InvalidOperationException("Invalid standing height parameters.");
            int fixedLesson = Mathf.RoundToInt(Param("gold_damage_fixed_lesson", -1f));
            bool yawAlignMode = damage && !turnOnlyMode && activeProbe == null && Param("gold_damage_yaw_align", 0f) > .5f;
            automaticDamageLesson = damage && activeProbe == null && !yawAlignMode && !turnOnlyMode &&
                Param("gold_damage_curriculum", 0f) > .5f && fixedLesson < 0;
            int lesson = !damage || yawAlignMode || turnOnlyMode ? -1 : activeProbe != null ? probeLesson :
                automaticDamageLesson ? damage.CurriculumLesson : Mathf.Clamp(fixedLesson, -1, NativeStompDamageSettings.LastLesson);
            float yawRewardPerRad = Mathf.Max(0f, Param("gold_damage_yaw_reward_per_rad", 1.2f));
            yawAlignedBonus = yawAlignMode ? Mathf.Max(0f, Param("gold_damage_yaw_aligned_bonus", .6f)) : 0f;
            float idleCostPerSec = yawAlignMode ? Mathf.Max(0f, Param("gold_damage_idle_cost_per_sec", .08f)) : 0f;
            float approachCap = yawAlignMode ? Mathf.Max(.5f, Param("gold_damage_approach_cap", 1.5f)) : .5f;
            float breakProb = Mathf.Clamp01(Param("gold_damage_break_probability", turnOnlyMode ? .45f : 1f));
            float turnImitationWt = turnOnlyMode ? Mathf.Max(0f, Param("gold_turn_imitation_weight", .5f)) : 0f;
            float turnMaxYawRateDeg = turnOnlyMode ? Mathf.Max(5f, Param("gold_turn_max_yaw_rate_deg", 35f)) : 35f;
            bool denseStomp = !turnOnlyMode && Param("gold_damage_dense_stomp", 0f) > .5f;
            bool posturePolish = !turnOnlyMode && Param("gold_posture_polish", 0f) > .5f;
            float targetSpeedOverride = damage && !turnOnlyMode && activeProbe == null ? Param("gold_damage_target_speed", -1f) : -1f;
            task.Reset(Rig, SpawnLeg, Seed, activeProbe == null ? null : probeOffset,
                .09f, .32f, lift, Param("gold_stomp_min_down_speed", .35f), Param("gold_stomp_ground_window", .04f),
                minHeight, preferred, low, damage, lesson, yawAlignMode, yawRewardPerRad, idleCostPerSec, approachCap,
                turnOnlyMode, breakProb, turnImitationWt, turnMaxYawRateDeg, denseStomp, targetSpeedOverride, posturePolish);
            Decisions = ticks = 0;
            SupportBonusThisEpisode = 0f;
            actionChange = jointLimitExcess = actionChangeSum = postHitNeutralSimSum = 0f;
            postHitPolishCount = 0;
            Array.Clear(action, 0, action.Length);
            actionInFlight = false;
            running = true;
            ReadState();
            ReadImitation();
        }

        void BeforePhysics(int academyStep)
        {
            if (!running) return;
            if (actionInFlight)
            {
                task.Sample(Time.fixedDeltaTime);
                PhysicsTicks++;
                ticks++;
                AfterPhysicsSample?.Invoke(this);
                if (ticks < NativeStompClock.PhysicsStepsPerDecision) return;
                ++Decisions;
                ++TotalDecisions;
                string reason = task.FinishDecision(Decisions, limit);
                ReadState(); // Terminal observations must describe the completed transition.
                ReadImitation();
                float reward = strikeReward.Evaluate(metrics, reason, true)
                    - standingReward.Cost(metrics, reason, strikeReward.fallOrExit) + imitation.Bonus + task.StrikeProgressThisDecision
                    + task.YawAlignRewardThisDecision - task.IdleCostThisDecision
                    + task.TurnRewardThisDecision + task.TurnImitationRewardThisDecision - task.TurnDriftCostThisDecision;
                if (task.BalanceBonusThisDecision) reward += damage.regainBalanceBonus;
                if (task.YawAlignedBonusThisDecision) reward += yawAlignedBonus;
                if (task.AlignedStanceReadyBonusThisDecision) reward += .25f;
                if (task.ReplantBonusThisDecision) reward += .35f;
                reward += task.RecoveryProgressThisDecision - task.StanceBreakPenaltyThisDecision + task.PosturePolishRewardThisDecision;
                if (task.PosturePolishMode)
                {
                    reward -= 0.025f * jointLimitExcess + 0.015f * actionChange;
                    if (HasHit && !task.HitThisDecision)
                    {
                        float sqErr = 0f;
                        int activeMotors = 0;
                        for (int i = 0; i < neutral.Length; ++i)
                        {
                            if (!Rig.HasMotor(i)) continue;
                            float d = Rig.NormalizedTarget(i) - neutral[i];
                            sqErr += d * d;
                            activeMotors++;
                        }
                        float neutralSim = activeMotors > 0 ? Mathf.Exp(-(sqErr / activeMotors) / (0.25f * 0.25f)) : 0f;
                        float linV = NativeStompTask.Horizontal(Rig.Torso.linearVelocity).magnitude;
                        float angV = Rig.Torso.angularVelocity.magnitude;
                        float calm = Mathf.Exp(-(linV * linV) / (0.25f * 0.25f)) * Mathf.Exp(-(angV * angV) / (0.60f * 0.60f));
                        int supCnt = 0;
                        for (int l = 0; l < 6; ++l) if (Rig.HasLeg(l) && (task.SupportMask & (1 << l)) != 0) supCnt++;
                        float stanceOk = task.Upright >= .95f && supCnt >= 4 ? 1f : .3f;
                        reward += .04f * calm * stanceOk * (.5f + .5f * neutralSim);
                        postHitNeutralSimSum += neutralSim;
                        postHitPolishCount++;
                    }
                }
                if (task.HitThisDecision)
                {
                    float cap = Mathf.Clamp(Param("gold_support_stability_bonus", strikeReward.supportStabilityBonus), 0f, .1f);
                    SupportBonusThisEpisode = cap * OtherFeetStability;
                    reward += SupportBonusThisEpisode;
                    ++TotalHits;
                    LastHitLift = task.HitLift;
                    LastHitSpeed = task.HitSpeed;
                }
                if (!float.IsFinite(reward)) throw new InvalidOperationException("Non-finite native task reward.");
                AddReward(reward);
                MaxRecoveryDecisions = Mathf.Max(MaxRecoveryDecisions, task.StableDecisions);
                if (task.RecoveryBonus) ++TotalRecoveries;
                AfterDecision?.Invoke(this);
                if (reason.Length > 0)
                {
                    LastEnd = reason;
                    LastEpisodeHitLeg = HitLeg;
                    LastEpisodeRecovered = Recovered;
                    if (automaticDamageLesson) damage.RecordCurriculumEpisode(task.Lesson, HasHit && HitLeg != MissingLeg);
                    if (academy.IsCommunicatorOn) RecordEpisode(reason);
                    if (reason == "timeout") EpisodeInterrupted(); else EndEpisode();
                }
            }
            ticks = 0;
            task.BeginDecision();
            RequestDecision();
        }

        void ReadState()
        {
            current = observations.Read(Rig, TargetPosition, task.HeightRatio, task.StanceReady, HitLeg, task.SupportMask, task.TargetVelocity);
            metrics["upright"] = task.Upright;
            metrics["standingHeightRatio"] = task.HeightRatio;
            metrics["heightDeficit"] = task.Deficit;
            metrics["bodyTravel"] = task.BodyTravel;
            metrics["actionChange"] = actionChange;
            metrics["nonFootContact"] = task.NonFootThisDecision;
            metrics["approachProgress"] = task.Approach;
            metrics["hit"] = task.HitThisDecision;
            metrics["hasHit"] = HasHit;
            metrics["hitLeg"] = HitLeg;
            metrics["strikingFootReplanted"] = task.Replanted;
            metrics["recoveryAchievedThisStep"] = task.RecoveryBonus;
            metrics["recovered"] = Recovered;
        }

        void ReadImitation()
        {
            if (imitation.Weight <= 0f || !task.CanStrike) return;
            // Only the 38 task channels are used by the existing target-relative motion reward.
            for (int i = 393; i < current.Length; ++i) ((JValue)imitationInput[i]).Value = current[i];
            imitation.Observe(imitationInput, metrics);
        }

        public override void CollectObservations(VectorSensor sensor) => sensor.AddObservation(current);

        public override void OnActionReceived(ActionBuffers buffers)
        {
            if (!running) return;
            if (buffers.ContinuousActions.Length != action.Length) throw new InvalidOperationException("Expected 24 native joint controls.");
            actionChange = 0f;
            jointLimitExcess = 0f;
            int activeMotors = 0;
            for (int i = 0; i < action.Length; ++i)
            {
                if (!Rig.HasMotor(i)) continue;
                float next = activeProbe == null ? buffers.ContinuousActions[i]
                    : Decisions < activeProbe.Length ? activeProbe[Decisions][i] : 0f;
                if (!float.IsFinite(next)) throw new InvalidOperationException("Non-finite action.");
                next = residualScale * Mathf.Clamp(next, -1f, 1f);
                float applied = neutral[i] + next * (next < 0f ? 1f + neutral[i] : 1f - neutral[i]);
                float delta = applied - previousApplied[i];
                actionChange += delta * delta;
                jointLimitExcess += Mathf.Max(0f, Mathf.Abs(applied) - 0.88f);
                activeMotors++;
                previousApplied[i] = applied;
                action[i] = next;
            }
            actionChange /= action.Length;
            actionChangeSum += actionChange;
            if (activeMotors > 0) jointLimitExcess /= activeMotors;
            Rig.SetActions(action);
            actionInFlight = true;
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var commands = actionsOut.ContinuousActions;
            for (int i = 0; i < commands.Length; ++i) commands[i] = 0f;
        }

        void RecordEpisode(string reason)
        {
            var stats = academy.StatsRecorder;
            stats.Add("GoldSpiderStrike/HitRate", HasHit ? 1f : 0f);
            stats.Add("GoldSpiderStrike/RecoveryRate", Recovered ? 1f : 0f);
            stats.Add("GoldSpiderStrike/FallRate", reason == "fell" ? 1f : 0f);
            stats.Add("GoldSpiderStrike/LowPostureRate", reason == "lowPosture" ? 1f : 0f);
            stats.Add("GoldSpiderSmallPlayer/SpawnLeg" + SpawnLeg + "/HitRate", HasHit ? 1f : 0f);
            stats.Add("GoldSpiderImitation/EpisodeBonus", imitation.Total);
            stats.Add("GoldSpiderStomp/SupportBonusPerEpisode", SupportBonusThisEpisode);
            if (damage)
            {
                stats.Add("GoldSpiderDamage/BreakOccurred", MissingLeg >= 0 ? 1f : 0f);
                if (task.WillBreakThisEpisode)
                {
                    stats.Add("GoldSpiderDamage/RecoveredFromBreak", BalanceAfterBreak ? 1f : 0f);
                    stats.Add("GoldSpiderDamage/AlternateFootHit", HasHit && MissingLeg >= 0 && HitLeg != MissingLeg ? 1f : 0f);
                    stats.Add("GoldSpiderDamage/AlternateHitAndRecovery", HasHit && MissingLeg >= 0 && HitLeg != MissingLeg && Recovered ? 1f : 0f);
                    stats.Add("GoldSpiderDamage/ClosestFootGapMetres", task.BestApproachGap);
                    if (task.YawAlignMode)
                    {
                        stats.Add("GoldSpiderDamage/InitialYawErrorDeg", task.InitialYawErrorDeg);
                        stats.Add("GoldSpiderDamage/BestYawErrorDeg", task.BestYawErrorDeg);
                        stats.Add("GoldSpiderDamage/FinalYawErrorDeg", task.CurrentYawErrorDeg);
                        stats.Add("GoldSpiderDamage/YawAlignedRate", task.YawAligned ? 1f : 0f);
                        stats.Add("GoldSpiderDamage/StrikeProgressBonus", task.StrikeProgress);
                    }
                    if (task.DenseStompMode)
                    {
                        stats.Add("GoldSpiderDamage/TargetSpeed", task.TargetSpeed);
                        stats.Add("GoldSpiderStomp/AlignedStanceReadyRate", task.AlignedStanceReady ? 1f : 0f);
                        stats.Add("GoldSpiderStomp/AlignedStanceReadyFraction", task.AlignedStanceReadyFraction);
                        stats.Add("GoldSpiderStomp/StanceReadyDrops", task.StanceReadyDrops);
                        stats.Add("GoldSpiderStomp/DropsByHeight", task.DropsByHeight);
                        stats.Add("GoldSpiderStomp/DropsByUpright", task.DropsByUpright);
                        stats.Add("GoldSpiderStomp/DropsByNonFoot", task.DropsByNonFoot);
                        stats.Add("GoldSpiderStomp/DropsBySupports", task.DropsBySupports);
                        stats.Add("GoldSpiderStomp/DropsByMultiRaised", task.DropsByMultiRaised);
                        stats.Add("GoldSpiderStomp/StanceBreakPenalty", task.StanceBreakPenaltyTotal);
                    }
                }
                else if (!task.TurnOnlyMode)
                {
                    stats.Add("GoldSpiderIntact/HitRate", HasHit ? 1f : 0f);
                    stats.Add("GoldSpiderIntact/SameLegHitRate", HasHit && HitLeg == SpawnLeg ? 1f : 0f);
                    stats.Add("GoldSpiderIntact/RecoveryRate", HasHit && Recovered ? 1f : 0f);
                    stats.Add("GoldSpiderIntact/FallRate", reason == "fell" ? 1f : 0f);
                }
                if (task.DenseStompMode)
                {
                    stats.Add("GoldSpiderStomp/Stage1Lift", task.StompStage1);
                    stats.Add("GoldSpiderStomp/Stage2Aim", task.StompStage2);
                    stats.Add("GoldSpiderStomp/Stage3Descent", task.StompStage3);
                    stats.Add("GoldSpiderStomp/DenseStompBonus", task.StrikeProgress);
                }
                if (task.PosturePolishMode)
                {
                    stats.Add("GoldSpiderPosture/MaxFootLiftMetres", task.MaxFootLiftObserved);
                    stats.Add("GoldSpiderPosture/MeanUpright", task.MeanUpright);
                    stats.Add("GoldSpiderPosture/MeanActionChange", Decisions > 0 ? actionChangeSum / Decisions : 0f);
                    stats.Add("GoldSpiderPosture/TurnGaitSim", task.MeanPostureTurnSim);
                    if (postHitPolishCount > 0)
                        stats.Add("GoldSpiderPosture/PostHitNeutralSim", postHitNeutralSimSum / postHitPolishCount);
                }
                if (task.TurnOnlyMode)
                {
                    float firstReached = task.TurnsCompleted > 0 ? 1f : 0f;
                    stats.Add("GoldSpiderTurn/TurnsCompleted", task.TurnsCompleted);
                    stats.Add("GoldSpiderTurn/FirstTurnReachedRate", firstReached);
                    stats.Add("GoldSpiderTurn/FirstTurnBestYawErrorDeg", task.FirstTurnBestYawErrorDeg);
                    stats.Add("GoldSpiderTurn/TotalYawTurnedDeg", task.TotalYawTurnedDeg);
                    stats.Add("GoldSpiderTurn/JointImitation", task.MeanTurnJointImitation);
                    stats.Add("GoldSpiderTurn/FootImitation", task.MeanTurnFootImitation);
                    stats.Add("GoldSpiderTurn/ContactImitation", task.MeanTurnContactImitation);
                    stats.Add("GoldSpiderTurn/TaskRewardEpisode", task.TurnTaskRewardTotal);
                    stats.Add("GoldSpiderTurn/ImitationRewardEpisode", task.TurnImitationRewardTotal);
                    float denom = task.TurnTaskRewardTotal + task.TurnImitationRewardTotal;
                    stats.Add("GoldSpiderTurn/ImitationRewardShare", denom > 1e-4f ? task.TurnImitationRewardTotal / denom : 0f);
                    stats.Add("GoldSpiderTurn/BreakOccurred", MissingLeg >= 0 ? 1f : 0f);
                    if (MissingLeg >= 0)
                    {
                        stats.Add("GoldSpiderTurn/DamagedTurnsCompleted", task.TurnsCompleted);
                        stats.Add("GoldSpiderTurn/DamagedFirstTurnRate", firstReached);
                    }
                    else
                    {
                        stats.Add("GoldSpiderTurn/IntactTurnsCompleted", task.TurnsCompleted);
                        stats.Add("GoldSpiderTurn/IntactFirstTurnRate", firstReached);
                    }
                }
                if (task.Lesson >= 0)
                {
                    stats.Add("GoldSpiderCurriculum/Lesson", task.Lesson, StatAggregationMethod.MostRecent);
                    stats.Add("GoldSpiderCurriculum/Lesson" + task.Lesson + "/HitRate", HasHit ? 1f : 0f);
                    stats.Add("GoldSpiderCurriculum/StrikeProgressBonus", task.StrikeProgress);
                    stats.Add("GoldSpiderCurriculum/ClosestFootGapMetres", task.BestApproachGap);
                    if (task.Lesson < NativeStompDamageSettings.LastLesson)
                        stats.Add("GoldSpiderCurriculum/NearPlacementRate", task.PlacementFoot >= 0 ? 1f : 0f);
                }
            }
            if (HasHit)
            {
                stats.Add("GoldSpiderStomp/PostHitSeconds", task.PostHitDecisions / 30f);
                stats.Add("GoldSpiderStomp/OtherFeetStabilityOnHit", OtherFeetStability);
                stats.Add("GoldSpiderStomp/OtherFeetPathOnHitMetres", task.SupportStability.MeanPath);
                stats.Add("GoldSpiderStomp/OtherFeetAirTimeOnHitSeconds", task.SupportStability.MeanAirTime);
            }
        }

        // For a recorded-action playback in a disconnected editor. Every probe still goes through
        // the same drives, loaded contacts, pre-ground band, reward and termination as a live policy.
        public void BeginPhysicalProbe(int leg, int seed, float[][] commands, Vector2? footOffset = null, int damageLesson = -1)
        {
            if (!running || academy.IsCommunicatorOn) throw new InvalidOperationException("Physical replay requires a disconnected running arena.");
            if (leg < 0 || leg > 5 || commands == null) throw new ArgumentException("Invalid native probe.");
            foreach (var row in commands)
                if (row == null || row.Length != 24) throw new ArgumentException("A physical probe requires 24 joint controls per decision.");
            nextProbe = commands;
            probeLeg = leg;
            probeSeed = seed;
            probeOffset = footOffset;
            probeLesson = damageLesson;
            EpisodeInterrupted();
        }
    }
}
