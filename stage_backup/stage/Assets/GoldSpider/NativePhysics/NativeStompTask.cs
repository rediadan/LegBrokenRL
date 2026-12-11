using System;
using UnityEngine;

namespace GoldSpider
{
    // Pose and loaded contacts come from the preceding PhysX tick. A qualified strike is
    // a swept pre-ground event and can occur between two sampled pad positions.
    internal sealed class NativeStompTask
    {
        const int Feet = 6;
        const int MinimumSupports = 3;
        const float RaisedGap = .06f;
        const float MaxStanceBreakPenalty = .85f;
        const float MaxTurnPostureBonus = .45f;
        const float MaxSupportPolishBonus = .30f;
        const float MaxExcessLiftPenalty = .50f;
        readonly Vector3[] previous = new Vector3[Feet];
        readonly Vector3[] current = new Vector3[Feet];
        readonly float[] plantedHeight = new float[Feet];
        readonly float[] peak = new float[Feet];
        readonly float[] footGap = new float[Feet];
        readonly bool[] planted = new bool[Feet];
        readonly Collider[] overlap = new Collider[64];
        public StompSupportStability SupportStability { get; } = new StompSupportStability();
        GoldSpiderNativeRig rig;
        NativeStompDamageSettings damage;
        int targetLeg;
        float breakTime, balanceTime;
        Vector3 targetAnchor, targetTrack, previousTarget;
        float targetSpeed;
        float referenceHeight, minHeight, preferredHeight, collapseHeight, minLift, minSpeed, band;
        float age, readyTime, unstableTime, lowTime, bestGap, approachPaid, approachCap, deficitSum;
        bool yawAlignMode, denseStompMode, posturePolishMode, everReplanted;
        float stanceBreakPenaltyTotal, turnPostureBonusTotal, supportPolishBonusTotal, excessLiftPenaltyTotal;
        float maxFootLiftObserved, uprightSum, postureTurnSimSum;
        int postureTurnSimCount;
        int alignedTicks, alignedReadyTicks, bestRecoveryStableDecisions;
        float yawAlignRewardPerRad, idleCostPerSecond;
        float initialYawErrorRad, bestYawErrorRad, currentYawErrorRad;
        bool turnOnlyMode, willBreakThisEpisode;
        float breakProbability, turnImitationWeight, turnMaxYawRateRad;
        uint turnRngState;
        float firstTurnBestErrRad, currentTurnBestErrRad, turnHoldTime, totalYawTurnedDeg;
        float turnJointSimSum, turnFootSimSum, turnContactSimSum;
        float turnTaskRewardTotal, turnImitationRewardTotal;
        int turnImitationDecisions;
        GoldSpiderProceduralTurn proceduralTurn;
        Vector3 startTorso;
        bool recoveryTickStable;
        int samples;

        public Vector3 Target { get; private set; }
        public Vector3 TargetVelocity { get; private set; }
        public float TargetSpeed => targetSpeed;
        public bool CanStrike => !turnOnlyMode && (!damage || !willBreakThisEpisode || rig.MissingLeg >= 0);
        public bool BalanceAfterBreak { get; private set; }
        public bool BalanceBonusThisDecision { get; private set; }
        public int Lesson { get; private set; }
        public int PlacementFoot { get; private set; }
        public float StrikeProgress { get; private set; }
        public float StrikeProgressThisDecision { get; private set; }
        public bool DenseStompMode => denseStompMode;
        public bool PosturePolishMode => posturePolishMode;
        public float PosturePolishRewardThisDecision { get; private set; }
        public float MaxFootLiftObserved => maxFootLiftObserved;
        public float MeanUpright => samples > 0 ? uprightSum / samples : 1f;
        public float MeanPostureTurnSim => postureTurnSimCount > 0 ? postureTurnSimSum / postureTurnSimCount : 0f;
        public bool AlignedStanceReady { get; private set; }
        public bool AlignedStanceReadyBonusThisDecision { get; private set; }
        public bool ReplantBonusThisDecision { get; private set; }
        public float StanceBreakPenaltyThisDecision { get; private set; }
        public float StanceBreakPenaltyTotal => stanceBreakPenaltyTotal;
        public int StanceReadyDrops { get; private set; }
        public int DropsByHeight { get; private set; }
        public int DropsByUpright { get; private set; }
        public int DropsByNonFoot { get; private set; }
        public int DropsBySupports { get; private set; }
        public int DropsByMultiRaised { get; private set; }
        public float AlignedStanceReadyFraction => alignedTicks > 0 ? (float)alignedReadyTicks / alignedTicks : 0f;
        public float RecoveryProgressThisDecision { get; private set; }
        public float StompStage1 { get; private set; }
        public float StompStage2 { get; private set; }
        public float StompStage3 { get; private set; }
        public bool YawAlignMode => yawAlignMode;
        public bool YawAligned { get; private set; }
        public bool YawAlignedBonusThisDecision { get; private set; }
        public float YawAlignRewardThisDecision { get; private set; }
        public float IdleCostThisDecision { get; private set; }
        public float InitialYawErrorDeg => initialYawErrorRad * Mathf.Rad2Deg;
        public float BestYawErrorDeg => bestYawErrorRad * Mathf.Rad2Deg;
        public float CurrentYawErrorDeg => currentYawErrorRad * Mathf.Rad2Deg;
        public bool TurnOnlyMode => turnOnlyMode;
        public bool WillBreakThisEpisode => willBreakThisEpisode;
        public int TurnsCompleted { get; private set; }
        public float TurnRewardThisDecision { get; private set; }
        public float TurnImitationRewardThisDecision { get; private set; }
        public float TurnDriftCostThisDecision { get; private set; }
        public float FirstTurnBestYawErrorDeg => firstTurnBestErrRad * Mathf.Rad2Deg;
        public float TotalYawTurnedDeg => totalYawTurnedDeg;
        public float MeanTurnJointImitation => turnImitationDecisions > 0 ? turnJointSimSum / turnImitationDecisions : 0f;
        public float MeanTurnFootImitation => turnImitationDecisions > 0 ? turnFootSimSum / turnImitationDecisions : 0f;
        public float MeanTurnContactImitation => turnImitationDecisions > 0 ? turnContactSimSum / turnImitationDecisions : 0f;
        public float TurnTaskRewardTotal => turnTaskRewardTotal;
        public float TurnImitationRewardTotal => turnImitationRewardTotal;
        public float BestApproachGap => bestGap;
        public float Radius { get; private set; }
        public float Height { get; private set; }
        public float HeightRatio { get; private set; }
        public float Upright { get; private set; }
        public int SupportMask { get; private set; }
        public bool StanceReady { get; private set; }
        public bool Low { get; private set; }
        public bool NonFootThisDecision { get; private set; }
        public bool HitThisDecision { get; private set; }
        public int HitLeg { get; private set; }
        public float HitLift { get; private set; }
        public float HitSpeed { get; private set; }
        public bool Replanted { get; private set; }
        public int PostHitDecisions { get; private set; }
        public int StableDecisions { get; private set; }
        public bool RecoveryBonus { get; private set; }
        public bool EverRecovered { get; private set; }
        public float Approach { get; private set; }
        public float Deficit => samples == 0 ? 0f : deficitSum / samples;
        public float BodyTravel => Horizontal(rig.Torso.transform.position - startTorso).magnitude;
        public float LastCheckedDownSpeed { get; private set; }
        public int RaisedMask { get; private set; }
        public bool Posture { get; private set; }
        public static Vector2 Horizontal(Vector3 v) => new Vector2(v.x, v.z);

        public void Reset(GoldSpiderNativeRig robot, int leg, int seed, Vector2? targetOffset,
            float radius, float height, float minimumLift, float downwardSpeed, float groundWindow,
            float minimumHeight, float preferred, float collapse, NativeStompDamageSettings damageSettings = null,
            int lesson = -1, bool enableYawAlign = false, float yawRewardPerRad = 1.2f,
            float idleCostPerSec = .08f, float maxApproachMetres = .5f,
            bool enableTurnOnly = false, float legBreakProbability = 1f,
            float turnImitationWt = .5f, float turnMaxYawRateDeg = 35f, bool enableDenseStomp = false,
            float targetSpeedOverride = -1f, bool enablePosturePolish = false)
        {
            rig = robot;
            damage = damageSettings;
            turnOnlyMode = enableTurnOnly;
            denseStompMode = !turnOnlyMode && enableDenseStomp;
            posturePolishMode = !turnOnlyMode && enablePosturePolish;
            yawAlignRewardPerRad = Mathf.Max(0f, yawRewardPerRad);
            approachCap = Mathf.Max(.5f, maxApproachMetres);
            breakProbability = damage != null ? Mathf.Clamp01(legBreakProbability) : 0f;
            turnImitationWeight = Mathf.Max(0f, turnImitationWt);
            turnMaxYawRateRad = Mathf.Max(5f, turnMaxYawRateDeg) * Mathf.Deg2Rad;
            turnRngState = unchecked((uint)seed * 747796405u + 2891336453u);
            float breakRoll = NextTurnUnit();
            willBreakThisEpisode = damage != null && (breakProbability >= 1f || (breakProbability > 0f && breakRoll < breakProbability));
            yawAlignMode = !turnOnlyMode && damage != null && willBreakThisEpisode && enableYawAlign;
            idleCostPerSecond = (yawAlignMode || (damage != null && !willBreakThisEpisode && enableYawAlign)) ? Mathf.Max(0f, idleCostPerSec) : 0f;
            Lesson = (yawAlignMode || turnOnlyMode || !willBreakThisEpisode) ? -1 : lesson;
            PlacementFoot = -1;
            StrikeProgress = 0f;
            StompStage1 = StompStage2 = StompStage3 = 0f;
            YawAligned = AlignedStanceReady = everReplanted = false;
            stanceBreakPenaltyTotal = turnPostureBonusTotal = supportPolishBonusTotal = excessLiftPenaltyTotal = 0f;
            maxFootLiftObserved = uprightSum = postureTurnSimSum = 0f;
            postureTurnSimCount = 0;
            StanceReadyDrops = DropsByHeight = DropsByUpright = DropsByNonFoot = DropsBySupports = DropsByMultiRaised = 0;
            alignedTicks = alignedReadyTicks = bestRecoveryStableDecisions = 0;
            initialYawErrorRad = bestYawErrorRad = currentYawErrorRad = 0f;
            TurnsCompleted = turnImitationDecisions = 0;
            firstTurnBestErrRad = currentTurnBestErrRad = turnHoldTime = totalYawTurnedDeg = 0f;
            turnJointSimSum = turnFootSimSum = turnContactSimSum = 0f;
            turnTaskRewardTotal = turnImitationRewardTotal = 0f;
            targetSpeed = damage && willBreakThisEpisode && !turnOnlyMode
                ? (targetSpeedOverride >= 0f
                    ? targetSpeedOverride
                    : (!yawAlignMode && (Lesson < 0 || Lesson >= 2)
                        ? damage.targetMaxSpeed * (Lesson == 2 ? .5f : 1f) : 0f))
                : 0f;
            targetLeg = leg;
            breakTime = damage ? damage.earliestBreakSeconds + damage.extraBreakDelaySeconds *
                (unchecked((uint)seed * 2654435761u) & 0xffff) / 65535f : 0f;
            balanceTime = 0f;
            BalanceAfterBreak = false;
            Radius = radius;
            Height = height;
            minLift = minimumLift;
            minSpeed = downwardSpeed;
            band = groundWindow;
            minHeight = minimumHeight;
            preferredHeight = preferred;
            collapseHeight = collapse;
            startTorso = rig.Torso.transform.position;
            referenceHeight = startTorso.y - rig.GroundHeight(startTorso);
            if (!(referenceHeight > 0f)) throw new InvalidOperationException("Invalid native torso height at reset.");
            HitLeg = PostHitDecisions = -1;
            SupportStability.Reset();
            StableDecisions = SupportMask = RaisedMask = 0;
            StanceReady = Low = Replanted = EverRecovered = RecoveryBonus = false;
            age = lowTime = readyTime = unstableTime = approachPaid = HitSpeed = HitLift = 0f;
            Upright = Vector3.Dot(rig.Torso.transform.up, Vector3.up);
            HeightRatio = 1f;
            Array.Clear(planted, 0, Feet);
            Array.Clear(peak, 0, Feet);
            for (int i = 0; i < Feet; ++i) previous[i] = current[i] = rig.PadPosition(i);
            if (turnOnlyMode)
            {
                Vector3 fwd = TorsoForward();
                Target = SpawnTurnTarget(startTorso, fwd);
                targetAnchor = previousTarget = Target;
                TargetVelocity = Vector3.zero;
                proceduralTurn ??= new GoldSpiderProceduralTurn();
                float initYawRad = Vector3.SignedAngle(Vector3.right, fwd, Vector3.up) * Mathf.Deg2Rad;
                proceduralTurn.Reset(rig.transform.position, initYawRad, -1);
                firstTurnBestErrRad = currentTurnBestErrRad = Mathf.Abs(SignedTurnErrorRad(startTorso, fwd));
            }
            else
            {
                Target = ChooseTarget(leg, seed, targetOffset);
                targetAnchor = previousTarget = Target;
                TargetVelocity = Vector3.zero;
                if (targetSpeed > 0f && (Lesson < 0 || Lesson == NativeStompDamageSettings.LastLesson))
                    ChooseTargetTrack(startTorso);
            }
            bestGap = float.PositiveInfinity;
            for (int i = 0; i < Feet; ++i) bestGap = Mathf.Min(bestGap, ApproachGap(previous[i], i));
            BeginDecision();
        }

        void ChooseTargetTrack(Vector3 torso)
        {
            Vector3 tangent = Vector3.Cross(Vector3.up, targetAnchor - torso).normalized;
            float ground = rig.GroundHeight(targetAnchor);
            for (int length = 3; length >= 1; length--)
            {
                for (int direction = 0; direction < 4; direction++)
                {
                    Vector3 track = Quaternion.AngleAxis(direction * 45f, Vector3.up) * tangent *
                        (damage.targetTravelRadius * length / 3f);
                    bool level = true;
                    for (int sample = -8; sample <= 8; sample++)
                        if (Mathf.Abs(rig.GroundHeight(targetAnchor + track * (sample / 8f)) - ground) > .002f)
                            level = false;
                    if (!level || track.sqrMagnitude < 1e-6f) continue;
                    targetTrack = track;
                    return;
                }
            }
            // A tiny local path keeps rare spawns on the edge of a height cell usable.
            targetTrack = tangent * .02f;
        }

        void UpdateDamageAndTarget()
        {
            previousTarget = Target;
            if (!damage || !willBreakThisEpisode || age < breakTime) return;
            if (rig.MissingLeg < 0)
            {
                rig.BreakLeg(targetLeg, damage.impulsePerKilogram);
                if (turnOnlyMode && proceduralTurn != null) proceduralTurn.NotifyLegBroken(targetLeg);
                else if (posturePolishMode && yawAlignMode)
                {
                    proceduralTurn ??= new GoldSpiderProceduralTurn();
                    Vector3 fwd = TorsoForward();
                    float initYawRad = Vector3.SignedAngle(Vector3.right, fwd, Vector3.up) * Mathf.Deg2Rad;
                    proceduralTurn.Reset(rig.transform.position, initYawRad, targetLeg);
                }
                readyTime = unstableTime = 0f;
                StanceReady = false;
                SupportStability.Reset();
                Array.Clear(planted, 0, Feet);
                Array.Clear(peak, 0, Feet);
                bestGap = float.PositiveInfinity;
                for (int i = 0; i < Feet; i++) previous[i] = rig.PadPosition(i);
                if (!yawAlignMode && !turnOnlyMode && Lesson >= 0 && Lesson < NativeStompDamageSettings.LastLesson) PlaceCurriculumTarget();
                for (int i = 0; i < Feet; i++)
                    if (rig.HasLeg(i)) bestGap = Mathf.Min(bestGap, ApproachGap(previous[i], i));
                initialYawErrorRad = bestYawErrorRad = currentYawErrorRad = ComputeMinYawErrorRad(rig.Torso.transform.position);
            }
            if (targetSpeed <= 0f) return;
            float phase = (age - breakTime) * targetSpeed / targetTrack.magnitude;
            Vector3 position = targetAnchor + targetTrack * Mathf.Sin(phase);
            position.y = rig.GroundHeight(position) + Height * .5f;
            Target = position;
            TargetVelocity = targetTrack.normalized * (targetSpeed * Mathf.Cos(phase));
        }

        void PlaceCurriculumTarget()
        {
            Vector3 original = targetAnchor;
            Vector3 chosen = original;
            float best = float.PositiveInfinity;
            for (int pass = 0; pass < 2 && PlacementFoot < 0; pass++)
            {
                bool preferLandingArc = pass == 0;
                for (int i = 0; i < Feet; i++)
                {
                    if (!rig.HasLeg(i)) continue;
                    Vector3 away = Vector3.ProjectOnPlane(previous[i] - rig.Torso.transform.position, Vector3.up).normalized;
                    Vector3 lateral = Vector3.Cross(Vector3.up, away);
                    float distance = Radius + rig.PadRadius(i) + .025f;
                    for (int j = 0; j < (preferLandingArc ? 2 : 8); j++)
                    {
                        // A real stomp reaches outward as the foot descends.
                        Vector3 offset = preferLandingArc ? .18f * away + (j == 0 ? .15f : -.15f) * lateral :
                            Quaternion.AngleAxis(j * 45f, Vector3.up) * away * distance;
                        Vector3 nearby = previous[i] + offset;
                        float ground = rig.GroundHeight(nearby);
                        nearby.y = ground + Height * .5f;
                        if (ground < rig.transform.position.y - 1f || !ValidPlacement(i, nearby)) continue;
                        float score = Horizontal(nearby - original).sqrMagnitude;
                        if (score >= best) continue;
                        best = score;
                        chosen = nearby;
                        PlacementFoot = i;
                    }
                }
            }
            float blend = Lesson == 0 ? 0f : Lesson == 1 ? .4f : .7f;
            Vector3 advanced = Vector3.Lerp(chosen, original, blend);
            advanced.y = rig.GroundHeight(advanced) + Height * .5f;
            if (rig.GroundHeight(advanced) >= rig.transform.position.y - 1f && ClearTarget(advanced))
                chosen = advanced;
            Target = targetAnchor = previousTarget = chosen;
            if (targetSpeed > 0f) ChooseTargetTrack(rig.Torso.transform.position);
        }

        Vector3 ChooseTarget(int leg, int seed, Vector2? offset)
        {
            Vector3 anchor = previous[leg];
            Vector3 forward = Vector3.ProjectOnPlane(rig.Torso.transform.right, Vector3.up).normalized;
            Vector3 left = Vector3.Cross(forward, Vector3.up);
            float fore = leg == 0 || leg == 5 ? 1f : leg == 1 || leg == 4 ? 0f : -1f;
            float side = leg < 3 ? 1f : -1f;
            float bearing = Mathf.Atan2((fore == 0f ? .2816f : .08f) * side, .27f * fore);
            uint state = unchecked((uint)seed);
            float Next() { state = unchecked(state * 1664525u + 1013904223u); return (float)(state / 4294967296.0); }
            Vector3 SampleOffset(Vector3 shift)
            {
                Vector3 pos = anchor + shift;
                pos.y = rig.GroundHeight(pos) + Height * .5f;
                return pos;
            }
            if (offset.HasValue)
                return SampleOffset(new Vector3(offset.Value.x, 0, offset.Value.y));
            for (int n = 0; n <= 32; ++n)
            {
                float angle = bearing + (n == 32 ? 0f : (2f * Next() - 1f) * 65f * Mathf.Deg2Rad);
                float dist = n == 32 ? .40f : .27f + .13f * Next();
                Vector3 pos = SampleOffset(dist * (forward * Mathf.Cos(angle) + left * Mathf.Sin(angle)));
                if (ValidPlacement(leg, pos)) return pos;
            }
            throw new InvalidOperationException($"No clear native target placement near leg {leg}, seed {seed}.");
        }

        bool ValidPlacement(int chosen, Vector3 pos)
        {
            float nearest = float.PositiveInfinity;
            int nearestLeg = -1;
            for (int i = 0; i < Feet; ++i)
            {
                if (!rig.HasLeg(i)) continue;
                Vector3 d = previous[i] - pos;
                d.y -= Mathf.Clamp(d.y, -Height * .5f + Radius, Height * .5f - Radius);
                float gap = d.magnitude - rig.PadRadius(i) - Radius;
                if (gap < nearest) { nearest = gap; nearestLeg = i; }
            }
            return nearestLeg == chosen && nearest > .005f && ClearTarget(pos);
        }

        bool ClearTarget(Vector3 pos)
        {
            Vector3 halfSegment = Vector3.up * (Height * .5f - Radius);
            int count = Physics.OverlapCapsuleNonAlloc(pos - halfSegment, pos + halfSegment,
                Radius + .005f, overlap, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            if (count == overlap.Length) return false;
            for (int i = 0; i < count; ++i)
                if (overlap[i].attachedArticulationBody && overlap[i].transform.IsChildOf(rig.transform)) return false;
            return true;
        }

        public void BeginDecision()
        {
            HitThisDecision = NonFootThisDecision = RecoveryBonus = false;
            BalanceBonusThisDecision = YawAlignedBonusThisDecision = false;
            AlignedStanceReadyBonusThisDecision = ReplantBonusThisDecision = false;
            StanceBreakPenaltyThisDecision = RecoveryProgressThisDecision = PosturePolishRewardThisDecision = 0f;
            StrikeProgressThisDecision = YawAlignRewardThisDecision = IdleCostThisDecision = 0f;
            TurnRewardThisDecision = TurnImitationRewardThisDecision = TurnDriftCostThisDecision = 0f;
            Approach = deficitSum = LastCheckedDownSpeed = 0f;
            samples = 0;
            recoveryTickStable = true;
        }

        float NextTurnUnit()
        {
            turnRngState = unchecked(turnRngState * 1664525u + 1013904223u);
            return (float)(turnRngState / 4294967296.0);
        }

        Vector3 TorsoForward()
        {
            Vector3 fwd = Vector3.ProjectOnPlane(rig.Torso.transform.right, Vector3.up);
            return fwd.sqrMagnitude < 0.25f ? rig.transform.right : fwd.normalized;
        }

        float SignedTurnErrorRad(Vector3 torso, Vector3 forward)
        {
            Vector3 toTarget = Vector3.ProjectOnPlane(Target - torso, Vector3.up);
            if (toTarget.sqrMagnitude < 1e-6f) return 0f;
            return Vector3.SignedAngle(forward, toTarget.normalized, Vector3.up) * Mathf.Deg2Rad;
        }

        Vector3 SpawnTurnTarget(Vector3 torso, Vector3 forward)
        {
            float sign = NextTurnUnit() < 0.5f ? 1f : -1f;
            float angleDeg = sign * (55f + 100f * NextTurnUnit());
            for (int attempt = 0; attempt < 4; attempt++)
            {
                float dist = attempt < 2 ? 2.0f : 1.3f;
                float ang = (attempt % 2 == 0 ? 1f : -1f) * angleDeg;
                Vector3 dir = Quaternion.AngleAxis(ang, Vector3.up) * forward;
                Vector3 pos = torso + dir * dist;
                float g = rig.GroundHeight(pos);
                if (g >= rig.transform.position.y - 1f)
                {
                    pos.y = g + Height * 0.5f;
                    return pos;
                }
            }
            Vector3 fallback = torso + Quaternion.AngleAxis(angleDeg, Vector3.up) * forward * 1.0f;
            fallback.y = rig.GroundHeight(torso) + Height * 0.5f;
            return fallback;
        }

        float ApproachGap(Vector3 pos, int i) =>
            Mathf.Max(0f, Horizontal(pos - Target).magnitude - (Radius + 2f * rig.PadRadius(i)));

        float ComputeMinYawErrorRad(Vector3 torso)
        {
            Vector2 toTarget = Horizontal(Target - torso);
            if (toTarget.sqrMagnitude < 1e-6f) return 0f;
            toTarget.Normalize();
            float best = Mathf.PI;
            for (int i = 0; i < Feet; ++i)
            {
                if (!rig.HasLeg(i)) continue;
                Vector2 hipDir = Horizontal(rig.HipPosition(i) - torso);
                if (hipDir.sqrMagnitude < 1e-6f) continue;
                hipDir.Normalize();
                float angle = Mathf.Acos(Mathf.Clamp(Vector2.Dot(hipDir, toTarget), -1f, 1f));
                if (angle < best) best = angle;
            }
            return best;
        }

        public void Sample(float dt)
        {
            UpdateDamageAndTarget();
            Vector3 torso = rig.Torso.transform.position;
            HeightRatio = (torso.y - rig.GroundHeight(torso)) / referenceHeight;
            Upright = Vector3.Dot(rig.Torso.transform.up, Vector3.up);
            SupportMask = rig.SupportMask;
            NonFootThisDecision |= rig.NonFootContact;
            RaisedMask = 0;
            int supports = 0;
            for (int i = 0; i < Feet; ++i)
            {
                if (!rig.HasLeg(i)) { footGap[i] = 0f; continue; }
                current[i] = rig.PadPosition(i);
                int bit = 1 << i;
                float gap = current[i].y - rig.PadRadius(i) - rig.GroundHeight(current[i]);
                footGap[i] = Mathf.Max(0f, gap);
                if (gap > RaisedGap) RaisedMask |= bit;
                if (HitLeg < 0)
                    SupportStability.SampleFoot(i, Horizontal(current[i] - previous[i]).magnitude,
                        gap, (SupportMask & bit) != 0, dt);
                if ((SupportMask & bit) != 0) supports++;
            }
            Posture = HeightRatio >= minHeight && Upright >= .90f && !rig.NonFootContact;
            bool supported = Posture && supports >= MinimumSupports;
            if (damage && rig.MissingLeg >= 0 && !BalanceAfterBreak && age - breakTime <= 1.5f)
            {
                bool steady = supported && RaisedMask == 0 &&
                    Horizontal(rig.Torso.linearVelocity).magnitude <= .35f && rig.Torso.angularVelocity.magnitude <= 1.2f;
                balanceTime = steady ? balanceTime + dt : 0f;
                if (balanceTime >= .35f) BalanceAfterBreak = BalanceBonusThisDecision = true;
            }
            if (HitLeg >= 0)
            {
                int striker = 1 << HitLeg;
                if ((RaisedMask & striker) != 0) Replanted = false;
                else if ((SupportMask & striker) != 0) Replanted = true;
                if (!everReplanted && Replanted && denseStompMode && supported)
                    everReplanted = ReplantBonusThisDecision = true;
            }
            recoveryTickStable &= supported && RaisedMask == 0 && Replanted;
            age += dt;
            deficitSum += Mathf.Clamp01((preferredHeight - HeightRatio) / preferredHeight);
            uprightSum += Upright;
            samples++;
            if (CanStrike && HitLeg < 0)
            {
                for (int i = 0; i < Feet; ++i)
                {
                    if (!rig.HasLeg(i)) continue;
                    if (footGap[i] > maxFootLiftObserved) maxFootLiftObserved = footGap[i];
                    if (posturePolishMode && footGap[i] > .25f && excessLiftPenaltyTotal < MaxExcessLiftPenalty)
                    {
                        float pen = Mathf.Min(.40f * (footGap[i] - .25f) * dt, MaxExcessLiftPenalty - excessLiftPenaltyTotal);
                        excessLiftPenaltyTotal += pen;
                        PosturePolishRewardThisDecision -= pen;
                    }
                }
            }
            bool wasStanceReady = StanceReady;
            readyTime = supported && RaisedMask == 0 ? readyTime + dt : 0f;
            unstableTime = supported && (RaisedMask & (RaisedMask - 1)) == 0 ? 0f : unstableTime + dt;
            if (readyTime >= .04f) StanceReady = true;
            if (!Posture || unstableTime >= .04f) StanceReady = false;
            if (denseStompMode && YawAligned && HitLeg < 0)
            {
                alignedTicks++;
                if (StanceReady) alignedReadyTicks++;
                float rawPen = 0f;
                if (wasStanceReady && !StanceReady)
                {
                    StanceReadyDrops++;
                    if (HeightRatio < minHeight) DropsByHeight++;
                    if (Upright < .90f) DropsByUpright++;
                    if (rig.NonFootContact) DropsByNonFoot++;
                    if (supports < MinimumSupports) DropsBySupports++;
                    if ((RaisedMask & (RaisedMask - 1)) != 0) DropsByMultiRaised++;
                    rawPen += .10f;
                }
                if (!StanceReady) rawPen += .12f * dt;
                if (rawPen > 0f && stanceBreakPenaltyTotal < MaxStanceBreakPenalty)
                {
                    float applied = Mathf.Min(rawPen, MaxStanceBreakPenalty - stanceBreakPenaltyTotal);
                    stanceBreakPenaltyTotal += applied;
                    StanceBreakPenaltyThisDecision += applied;
                }
                if (posturePolishMode && StanceReady && supports >= 4 && Upright >= .95f && supportPolishBonusTotal < MaxSupportPolishBonus)
                {
                    float bonus = Mathf.Min(.08f * dt, MaxSupportPolishBonus - supportPolishBonusTotal);
                    supportPolishBonusTotal += bonus;
                    PosturePolishRewardThisDecision += bonus;
                }
            }
            lowTime = age > .2f && HeightRatio < collapseHeight ? lowTime + dt : 0f;
            if (lowTime >= .2f) Low = true;

            if (turnOnlyMode)
            {
                for (int i = 0; i < Feet; ++i)
                    if (rig.HasLeg(i)) previous[i] = current[i];
                Vector3 fwd = TorsoForward();
                float signedErrRad = SignedTurnErrorRad(torso, fwd);
                float absErrRad = Mathf.Abs(signedErrRad);
                if (supported)
                {
                    if (absErrRad < currentTurnBestErrRad)
                    {
                        float gained = currentTurnBestErrRad - absErrRad;
                        currentTurnBestErrRad = absErrRad;
                        if (TurnsCompleted == 0) firstTurnBestErrRad = Mathf.Min(firstTurnBestErrRad, absErrRad);
                        TurnRewardThisDecision += 2.0f * gained;
                        totalYawTurnedDeg += gained * Mathf.Rad2Deg;
                    }
                    float desiredOmega = Mathf.Clamp(2.2f * signedErrRad, -turnMaxYawRateRad, turnMaxYawRateRad);
                    float actualOmega = rig.Torso.angularVelocity.y;
                    if (absErrRad > 6f * Mathf.Deg2Rad && actualOmega * signedErrRad > 0f)
                    {
                        float omegaErr = (actualOmega - desiredOmega) / 0.35f;
                        TurnRewardThisDecision += 0.45f * Mathf.Exp(-omegaErr * omegaErr) * dt;
                    }
                    int minHoldSupports = rig.MissingLeg >= 0 ? 4 : 5;
                    if (absErrRad <= 10f * Mathf.Deg2Rad && supports >= minHoldSupports)
                    {
                        turnHoldTime += dt;
                        TurnRewardThisDecision += 0.30f * dt;
                        if (turnHoldTime >= 0.30f)
                        {
                            TurnsCompleted++;
                            TurnRewardThisDecision += 2.0f;
                            turnHoldTime = 0f;
                            Target = targetAnchor = previousTarget = SpawnTurnTarget(torso, fwd);
                            currentTurnBestErrRad = Mathf.Abs(SignedTurnErrorRad(torso, fwd));
                        }
                    }
                    else turnHoldTime = 0f;
                }
                else turnHoldTime = 0f;

                float drift = Mathf.Max(0f, BodyTravel - 0.30f);
                if (drift > 0f) TurnDriftCostThisDecision += 0.35f * drift * dt;
                float directedOmegaNow = rig.Torso.angularVelocity.y * Mathf.Sign(signedErrRad);
                if (absErrRad > 10f * Mathf.Deg2Rad && directedOmegaNow < 0.05f)
                    TurnDriftCostThisDecision += 0.08f * dt;
                return;
            }

            float improvement = 0f, newGap = bestGap, minFootGap = float.PositiveInfinity;
            for (int i = 0; i < Feet; ++i)
            {
                Vector3 from = previous[i], to = current[i];
                if (!rig.HasLeg(i)) continue;
                float gap = ApproachGap(to, i);
                if (gap < minFootGap) minFootGap = gap;
                if (HitLeg < 0 && supported && CanStrike)
                {
                    float earned = Mathf.Min(ApproachGap(from, i) - gap, bestGap - gap);
                    if (earned > 0f) { newGap = Mathf.Min(newGap, gap); improvement = Mathf.Max(improvement, earned); }
                }
                SampleSwing(i, from, to, supports, dt);
                previous[i] = to;
            }
            if (HitLeg < 0)
            {
                SupportStability.FinishTick();
                bestGap = newGap;
                float credit = Mathf.Min(improvement, Mathf.Max(0f, approachCap - approachPaid));
                approachPaid += credit;
                Approach += credit;
                if (CanStrike)
                {
                    currentYawErrorRad = ComputeMinYawErrorRad(torso);
                    if (yawAlignMode)
                    {
                        if (supported)
                        {
                            if (currentYawErrorRad < bestYawErrorRad)
                            {
                                YawAlignRewardThisDecision += yawAlignRewardPerRad * (bestYawErrorRad - currentYawErrorRad);
                                bestYawErrorRad = currentYawErrorRad;
                            }
                            if (!YawAligned && currentYawErrorRad <= 15f * Mathf.Deg2Rad && minFootGap <= .30f)
                                YawAligned = YawAlignedBonusThisDecision = true;
                            if (denseStompMode && YawAligned && !AlignedStanceReady && StanceReady)
                                AlignedStanceReady = AlignedStanceReadyBonusThisDecision = true;
                        }
                        if (idleCostPerSecond > 0f && (BalanceAfterBreak || age - breakTime >= 1.5f))
                            IdleCostThisDecision += idleCostPerSecond * dt;
                    }
                    else if (idleCostPerSecond > 0f && !willBreakThisEpisode && age >= .30f)
                    {
                        IdleCostThisDecision += idleCostPerSecond * dt;
                    }
                }
            }
        }

        void SampleSwing(int i, Vector3 from, Vector3 to, int supportCount, float dt)
        {
            float radius = rig.PadRadius(i);
            float floor0 = rig.GroundHeight(from), floor1 = rig.GroundHeight(to);
            float gap0 = from.y - radius - floor0, gap1 = to.y - radius - floor1;
            bool wasPlanted = planted[i];
            float swingLift = Mathf.Max(peak[i], Mathf.Min(gap0, from.y - plantedHeight[i]));
            bool down = (SupportMask & (1 << i)) != 0;
            if (down || gap1 <= 0f) { planted[i] = true; plantedHeight[i] = to.y; peak[i] = 0f; }
            else if (wasPlanted) peak[i] = Mathf.Max(swingLift, Mathf.Min(gap1, to.y - plantedHeight[i]));
            float speed = (from.y - to.y) / dt;
            LastCheckedDownSpeed = Mathf.Max(LastCheckedDownSpeed, speed);
            if (!CanStrike || HitLeg >= 0 || !wasPlanted) return;
            if (denseStompMode && Posture && !Low)
                EvaluateDenseStomp(i, to, gap0, gap1, swingLift, speed, down, supportCount, radius);
            if (swingLift < minLift || gap0 <= 0f) return;
            if (!(StanceReady && Posture && !Low) || supportCount - (down ? 1 : 0) < MinimumSupports ||
                (RaisedMask & ~(1 << i)) != 0) return;
            float xyRadius = Radius + 2f * radius;
            if (!denseStompMode && (Lesson >= 0 || yawAlignMode))
            {
                float near = 1f - Mathf.InverseLerp(xyRadius, xyRadius + .20f, Horizontal(to - Target).magnitude);
                float descent = speed >= minSpeed ? Mathf.InverseLerp(.18f, band, gap1) : 0f;
                float progress = near * (.10f + .20f * descent);
                float improvement = Mathf.Max(0f, progress - StrikeProgress);
                StrikeProgress += improvement;
                StrikeProgressThisDecision += improvement;
            }
            if (speed < minSpeed) return;
            if (!IntersectsBand(from,to,floor0,radius,xyRadius,out float hitFraction) &&
                (Mathf.Approximately(floor0,floor1) || !IntersectsBand(from,to,floor1,radius,xyRadius,out hitFraction))) return;
            HitLeg = i;
            SupportStability.RecordHit(i, hitFraction, rig.MissingLeg);
            HitThisDecision = true;
            HitSpeed = speed;
            HitLift = swingLift;
        }

        void EvaluateDenseStomp(int i, Vector3 to, float gap0, float gap1, float swingLift, float speed, bool down, int supportCount, float radius)
        {
            if (!StanceReady) return;
            int otherSupports = supportCount - (down ? 1 : 0);
            if (otherSupports < MinimumSupports) return;
            float maxOtherLift = 0f;
            for (int j = 0; j < Feet; ++j)
                if (j != i && rig.HasLeg(j) && footGap[j] > maxOtherLift) maxOtherLift = footGap[j];
            float singleFootGate = Mathf.Clamp01(1f - maxOtherLift / RaisedGap);
            if (singleFootGate <= 0f) return;

            float xyRadius = Radius + 2f * radius;
            float xyDist = Horizontal(to - Target).magnitude;
            float liftNow = Mathf.Max(0f, gap1);
            float liftPeak = Mathf.Max(swingLift, liftNow);

            // Stage 1 (+0.35): Lift a surviving foot near the target past minLift (1.5cm -> 11cm),
            // strictly gated on StanceReady == true to match the exact PhysX hit prerequisites.
            float nearZone = 1f - Mathf.InverseLerp(xyRadius + .15f, xyRadius + .45f, xyDist);
            float liftFrac = Mathf.InverseLerp(.015f, minLift + .04f, liftPeak);
            float s1 = singleFootGate * nearZone * liftFrac;

            // Stage 2 (+0.40): Airborne horizontal aim over the target center — gated strictly on
            // StanceReady and qualified lift (>= 7cm) to prevent low-lift taps and unready swings.
            float s2 = 0f;
            if (StanceReady && liftPeak >= minLift)
            {
                float airGate = Mathf.InverseLerp(.01f, .04f, liftNow);
                float aimFrac = .75f * (1f - Mathf.InverseLerp(xyRadius, xyRadius + .30f, xyDist))
                              + .25f * (1f - Mathf.InverseLerp(0f, xyRadius, xyDist));
                s2 = singleFootGate * airGate * aimFrac;
            }

            // Stage 3 (+0.45): Committed fast descent over the target toward the 4cm hit band
            // — matches the exact PhysX hit prerequisites (StanceReady + lift >= 7cm).
            float s3 = 0f;
            if (StanceReady && liftPeak >= minLift && gap0 > 0f)
            {
                float overTarget = 1f - Mathf.InverseLerp(xyRadius, xyRadius + .08f, xyDist);
                float downVel = Mathf.InverseLerp(.10f, Mathf.Max(minSpeed + .10f, .45f), speed);
                float altDrop = Mathf.InverseLerp(.22f, band, Mathf.Max(band, liftNow));
                s3 = singleFootGate * overTarget * downVel * (.4f + .6f * altDrop);
            }

            float delta = 0f;
            if (s1 > StompStage1) { delta += .35f * (s1 - StompStage1); StompStage1 = s1; }
            if (s2 > StompStage2) { delta += .40f * (s2 - StompStage2); StompStage2 = s2; }
            if (s3 > StompStage3) { delta += .45f * (s3 - StompStage3); StompStage3 = s3; }
            if (delta > 0f)
            {
                StrikeProgress += delta;
                StrikeProgressThisDecision += delta;
            }
        }

        bool IntersectsBand(Vector3 from, Vector3 to, float floor, float pad, float xyRadius, out float fraction)
        {
            fraction = 0f;
            float drop = from.y - to.y;
            float start = from.y - pad - floor;
            float enter = Mathf.Max(0f, (start - band) / drop), leave = Mathf.Min(1f, (start - 1e-6f) / drop);
            if (enter > leave) return false;
            Vector2 path = Horizontal(to - from - (Target - previousTarget));
            float nearest = path.sqrMagnitude > 0f ? Vector2.Dot(Horizontal(previousTarget - from), path) / path.sqrMagnitude : 0f;
            fraction = Mathf.Clamp(nearest, enter, leave);
            Vector3 point = Vector3.LerpUnclamped(from, to, fraction);
            float gap = point.y - pad - rig.GroundHeight(point);
            Vector3 targetAtHit = Vector3.LerpUnclamped(previousTarget, Target, fraction);
            return gap > 0f && gap <= band + 1e-6f && Horizontal(point - targetAtHit).sqrMagnitude <= xyRadius * xyRadius;
        }

        public string FinishDecision(int decision, int limit)
        {
            if (HitLeg < 0 || HitThisDecision || !recoveryTickStable || NonFootThisDecision ||
                Horizontal(rig.Torso.linearVelocity).magnitude > .65f || rig.Torso.angularVelocity.magnitude > 1.5f)
                StableDecisions = 0;
            else StableDecisions++;
            if (HitLeg >= 0)
            {
                PostHitDecisions++;
                if (denseStompMode && StableDecisions > bestRecoveryStableDecisions)
                {
                    int capped = Mathf.Min(StableDecisions, 15);
                    if (capped > bestRecoveryStableDecisions)
                    {
                        RecoveryProgressThisDecision = .03f * (capped - bestRecoveryStableDecisions);
                        bestRecoveryStableDecisions = capped;
                    }
                }
                RecoveryBonus = !EverRecovered && StableDecisions >= 15;
                EverRecovered |= RecoveryBonus;
            }
            Vector3 torso = rig.Torso.transform.position;
            if (turnOnlyMode && proceduralTurn != null)
            {
                UpdateProceduralTurnImitation(torso);
            }
            else if (posturePolishMode && yawAlignMode && proceduralTurn != null && rig.MissingLeg >= 0 && !YawAligned && HitLeg < 0)
            {
                UpdatePosturePolishTurnPrior(torso);
            }
            if (Upright < .6f || torso.y - rig.transform.position.y < .28f) return "fell";
            if (Low) return "lowPosture";
            if (rig.GroundHeight(torso) < rig.transform.position.y - 1f) return "edge";
            if (HitLeg >= 0)
            {
                if (PostHitDecisions >= 30 && StableDecisions >= 15) return "recovered";
                if (PostHitDecisions >= 45) return "postHitLimit";
            }
            else if (decision >= limit) return "timeout";
            return "";
        }

        void UpdateProceduralTurnImitation(Vector3 torso)
        {
            proceduralTurn.SyncTorsoHorizontal(torso);
            Vector3 realFwd = TorsoForward();
            float realYawRad = Vector3.SignedAngle(Vector3.right, realFwd, Vector3.up) * Mathf.Deg2Rad;
            float realSignedErrRad = SignedTurnErrorRad(torso, realFwd);
            float absRealErrRad = Mathf.Abs(realSignedErrRad);
            Vector3 refFwd = proceduralTurn.TorsoRotation * Vector3.right;
            float refSignedErrRad = SignedTurnErrorRad(torso, refFwd);
            float leadGapDeg = Mathf.Abs(Mathf.DeltaAngle(realYawRad * Mathf.Rad2Deg, proceduralTurn.TorsoYawDeg));
            float phaseGate = Mathf.Clamp01(1f - Mathf.Max(0f, leadGapDeg - 8f) / 18f);
            float refOmega = Mathf.Clamp(2.2f * refSignedErrRad, -turnMaxYawRateRad, turnMaxYawRateRad) * phaseGate;
            const float subDt = 1f / 60f;
            proceduralTurn.Step(subDt, refOmega);
            proceduralTurn.Step(subDt, refOmega);

            Vector3 realLeft = Vector3.Cross(realFwd, Vector3.up);
            float jointSqSum = 0f, footSqSum = 0f;
            int jointCount = 0, footCount = 0, contactMatches = 0, supports = 0;

            for (int leg = 0; leg < Feet; leg++)
            {
                if (!rig.HasLeg(leg)) continue;
                footCount++;
                bool realGrounded = (SupportMask & (1 << leg)) != 0;
                if (realGrounded) supports++;
                bool refGrounded = !proceduralTurn.IsStepping[leg];
                if (realGrounded == refGrounded) contactMatches++;

                Vector3 d = rig.PadPosition(leg) - torso;
                Vector3 realLocal = new Vector3(Vector3.Dot(d, realFwd), Vector3.Dot(d, realLeft), d.y);
                Vector3 refLocal = proceduralTurn.FootInTorsoFrame(leg);
                footSqSum += (realLocal - refLocal).sqrMagnitude;

                for (int k = 0; k < 4; k++)
                {
                    int ji = GoldSpiderProceduralTurn.MotorJointIndex(leg, k);
                    float diff = rig.JointPosition(ji) - proceduralTurn.JointAngles[ji];
                    jointSqSum += diff * diff;
                    jointCount++;
                }
            }

            float jointSim = jointCount > 0 ? Mathf.Exp(-(jointSqSum / jointCount) / (0.28f * 0.28f)) : 0f;
            float footSim = footCount > 0 ? Mathf.Exp(-(footSqSum / footCount) / (0.14f * 0.14f)) : 0f;
            float contactSim = footCount > 0 ? (float)contactMatches / footCount : 0f;

            turnJointSimSum += jointSim;
            turnFootSimSum += footSim;
            turnContactSimSum += contactSim;
            turnImitationDecisions++;

            // Gate imitation by active rotation toward the target so standing still earns zero imitation reward.
            float turnGate;
            if (absRealErrRad <= 10f * Mathf.Deg2Rad)
            {
                turnGate = (TurnsCompleted > 0 || totalYawTurnedDeg >= 25f) ? 1f : 0f;
            }
            else
            {
                float desiredOmega = Mathf.Clamp(2.2f * realSignedErrRad, -turnMaxYawRateRad, turnMaxYawRateRad);
                float directedOmega = rig.Torso.angularVelocity.y * Mathf.Sign(realSignedErrRad);
                float targetSpeed = Mathf.Max(0.20f, 0.5f * Mathf.Abs(desiredOmega));
                turnGate = Mathf.Clamp01(directedOmega / targetSpeed);
            }

            if (Posture && supports >= MinimumSupports)
                TurnImitationRewardThisDecision = turnImitationWeight * turnGate * (0.45f * jointSim + 0.40f * footSim + 0.15f * contactSim) / 30f;

            turnTaskRewardTotal += TurnRewardThisDecision;
            turnImitationRewardTotal += TurnImitationRewardThisDecision;
        }

        void UpdatePosturePolishTurnPrior(Vector3 torso)
        {
            proceduralTurn.SyncTorsoHorizontal(torso);
            float actualOmega = Mathf.Clamp(rig.Torso.angularVelocity.y, -turnMaxYawRateRad, turnMaxYawRateRad);
            const float subDt = 1f / 60f;
            proceduralTurn.Step(subDt, actualOmega);
            proceduralTurn.Step(subDt, actualOmega);

            Vector3 realFwd = TorsoForward();
            Vector3 realLeft = Vector3.Cross(realFwd, Vector3.up);
            float jointSqSum = 0f, footSqSum = 0f;
            int jointCount = 0, footCount = 0, contactMatches = 0, supports = 0;

            for (int leg = 0; leg < Feet; leg++)
            {
                if (!rig.HasLeg(leg)) continue;
                footCount++;
                bool realGrounded = (SupportMask & (1 << leg)) != 0;
                if (realGrounded) supports++;
                bool refGrounded = !proceduralTurn.IsStepping[leg];
                if (realGrounded == refGrounded) contactMatches++;

                Vector3 d = rig.PadPosition(leg) - torso;
                Vector3 realLocal = new Vector3(Vector3.Dot(d, realFwd), Vector3.Dot(d, realLeft), d.y);
                Vector3 refLocal = proceduralTurn.FootInTorsoFrame(leg);
                footSqSum += (realLocal - refLocal).sqrMagnitude;

                for (int k = 0; k < 4; k++)
                {
                    int ji = GoldSpiderProceduralTurn.MotorJointIndex(leg, k);
                    float diff = rig.JointPosition(ji) - proceduralTurn.JointAngles[ji];
                    jointSqSum += diff * diff;
                    jointCount++;
                }
            }

            float jointSim = jointCount > 0 ? Mathf.Exp(-(jointSqSum / jointCount) / (0.30f * 0.30f)) : 0f;
            float footSim = footCount > 0 ? Mathf.Exp(-(footSqSum / footCount) / (0.16f * 0.16f)) : 0f;
            float contactSim = footCount > 0 ? (float)contactMatches / footCount : 0f;
            float sim = 0.45f * jointSim + 0.40f * footSim + 0.15f * contactSim;

            postureTurnSimSum += sim;
            postureTurnSimCount++;

            float speedGate = Mathf.Clamp01((Mathf.Abs(rig.Torso.angularVelocity.y) - 0.08f) / 0.25f);
            float progressGate = YawAlignRewardThisDecision > 0f ? 1f : 0.25f;
            if (Posture && supports >= MinimumSupports && turnPostureBonusTotal < MaxTurnPostureBonus)
            {
                float bonus = Mathf.Min(0.22f * speedGate * progressGate * sim / 30f, MaxTurnPostureBonus - turnPostureBonusTotal);
                turnPostureBonusTotal += bonus;
                PosturePolishRewardThisDecision += bonus;
            }
        }
    }
}
