using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace GoldSpider.Editor
{
    /// <summary>
    /// Domain-reload-safe PlayMode diagnostic collector for deterministic evaluation of
    /// damaged-stomp policies across all 8 arenas. Logs per-episode hit/recovery/balance/yaw
    /// plus exact 480Hz failure-mode attribution (StanceReady, MultiRaised, Lift, Speed, XY miss),
    /// and saves 3D PhysX poses of the best AlternateFootHit episode for GIF replay.
    /// </summary>
    [InitializeOnLoad]
    public static class DenseStompEvaluator
    {
        const string PrefOutKey = "GoldSpider_DenseEvalOut";
        const string PrefPoseOutKey = "GoldSpider_DenseEvalPoseOut";
        const string PrefPerLegDirKey = "GoldSpider_DenseEvalPerLegDir";

        [Serializable] sealed class EpisodeDiag
        {
            public int seqIndex;
            public int arena;
            public int seed;
            public int spawnLeg;
            public int brokenLeg;
            public int hitLeg;
            public bool hit;
            public bool alternateHit;
            public bool recovered;
            public bool balanceAfterBreak;
            public bool yawAligned;
            public float bestYawErrDeg;
            public float closestGapM;
            public float stompProgress;
            public string endReason;
            public int decisions;
            // Fine-grained 480Hz bottleneck telemetry
            public float maxFootLiftNearTargetM;
            public float minXyDistWhileLiftedM;
            public float maxDownSpeedOverTargetMps;
            public int bandCrossWithSpeedCount;
            public int blockedByStanceReady;
            public int blockedByMultiRaised;
            public int blockedByLift;
            public int blockedBySupportOrPosture;
            public float stanceReadyFractionAfterAlign;
            public float targetSpeed;
            public int stanceReadyDrops;
            public int dropsByHeight;
            public int dropsByUpright;
            public int dropsByNonFoot;
            public int dropsBySupports;
            public int dropsByMultiRaised;
        }

        [Serializable] sealed class EvalReport
        {
            public List<EpisodeDiag> episodes = new List<EpisodeDiag>();
        }

        [Serializable] sealed class SavedFrame
        {
            public int episode;
            public int decision;
            public int missingLeg;
            public int supportMask;
            public int turnsCompleted;
            public float totalYawTurnedDeg;
            public float[] targetPos;
            public float[] bodyPos;
            public float[] bodyRot;
            public float[] footPos;
            public float[] footLift;
            public float groundY;
        }

        [Serializable] sealed class SavedClip
        {
            public string[] bodyNames;
            public List<SavedFrame> frames = new List<SavedFrame>();
        }

        sealed class ArenaTracker
        {
            public readonly Vector3[] prevPad = new Vector3[6];
            public readonly float[] plantedY = new float[6];
            public readonly float[] peakLift = new float[6];
            public readonly bool[] wasPlanted = new bool[6];
            public bool initialized;
            public int lastDecision;
            public float maxLiftNear;
            public float minXyWhenLifted = 99f;
            public float maxDownOverTarget;
            public int bandCrossSpeed;
            public int blkStanceReady;
            public int blkMultiRaised;
            public int blkLift;
            public int blkSupport;
            public int alignedTicks;
            public int alignedReadyTicks;
            public readonly List<SavedFrame> poseBuffer = new List<SavedFrame>();

            public void Reset()
            {
                initialized = false;
                lastDecision = 0;
                Array.Clear(wasPlanted, 0, 6);
                Array.Clear(peakLift, 0, 6);
                Array.Clear(plantedY, 0, 6);
                maxLiftNear = 0f;
                minXyWhenLifted = 99f;
                maxDownOverTarget = 0f;
                bandCrossSpeed = blkStanceReady = blkMultiRaised = blkLift = blkSupport = 0;
                alignedTicks = alignedReadyTicks = 0;
                poseBuffer.Clear();
            }
        }

        static readonly Dictionary<int, ArenaTracker> trackers = new Dictionary<int, ArenaTracker>();
        static readonly List<NativeStompAgent> hooked = new List<NativeStompAgent>();
        static EvalReport report;
        static SavedClip bestHitClip;
        static int bestClipScore = -1;
        static readonly SavedClip[] bestPerLegClips = new SavedClip[6];
        static readonly int[] bestPerLegScores = { -1, -1, -1, -1, -1, -1 };
        static int seqCounter = 0;

        static DenseStompEvaluator()
        {
            if (!string.IsNullOrEmpty(EditorPrefs.GetString(PrefOutKey, "")))
            {
                ResetState();
                EditorApplication.update += PollHook;
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
            }
        }

        static void ResetState()
        {
            trackers.Clear();
            hooked.Clear();
            report = new EvalReport();
            bestHitClip = null;
            bestClipScore = -1;
            for (int i = 0; i < 6; i++) { bestPerLegClips[i] = null; bestPerLegScores[i] = -1; }
            seqCounter = 0;
        }

        public static string Arm(string reportJsonPath, string bestPoseJsonPath)
        {
            return ArmWithPerLeg(reportJsonPath, bestPoseJsonPath, "");
        }

        public static string ArmWithPerLeg(string reportJsonPath, string bestPoseJsonPath, string perLegDir)
        {
            Disarm();
            EditorPrefs.SetString(PrefOutKey, reportJsonPath);
            EditorPrefs.SetString(PrefPoseOutKey, bestPoseJsonPath);
            EditorPrefs.SetString(PrefPerLegDirKey, perLegDir ?? "");
            ResetState();
            EditorApplication.update += PollHook;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            return $"Armed DenseStompEvaluator -> {reportJsonPath} (perLeg={perLegDir})";
        }

        public static string Disarm()
        {
            EditorApplication.update -= PollHook;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            foreach (var a in hooked)
            {
                if (a != null)
                {
                    a.AfterPhysicsSample -= OnPhysicsSample;
                    a.AfterDecision -= OnDecision;
                }
            }
            hooked.Clear();
            Flush();
            int count = report?.episodes?.Count ?? 0;
            report = null;
            bestHitClip = null;
            EditorPrefs.DeleteKey(PrefOutKey);
            EditorPrefs.DeleteKey(PrefPoseOutKey);
            EditorPrefs.DeleteKey(PrefPerLegDirKey);
            return $"Disarmed DenseStompEvaluator ({count} episodes flushed)";
        }

        static void Flush()
        {
            string outPath = EditorPrefs.GetString(PrefOutKey, "");
            if (report != null && report.episodes.Count > 0 && !string.IsNullOrEmpty(outPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                File.WriteAllText(outPath, JsonUtility.ToJson(report, true), new UTF8Encoding(false));
            }
            string posePath = EditorPrefs.GetString(PrefPoseOutKey, "");
            if (bestHitClip != null && bestHitClip.frames.Count > 0 && !string.IsNullOrEmpty(posePath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(posePath));
                File.WriteAllText(posePath, JsonUtility.ToJson(bestHitClip), new UTF8Encoding(false));
            }
            string perLegDir = EditorPrefs.GetString(PrefPerLegDirKey, "");
            if (!string.IsNullOrEmpty(perLegDir))
            {
                Directory.CreateDirectory(perLegDir);
                for (int leg = 0; leg < 6; leg++)
                {
                    if (bestPerLegClips[leg] != null && bestPerLegClips[leg].frames.Count > 0)
                    {
                        string p = Path.Combine(perLegDir, $"broken_L{leg}_pose.json");
                        File.WriteAllText(p, JsonUtility.ToJson(bestPerLegClips[leg]), new UTF8Encoding(false));
                    }
                }
            }
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode) Disarm();
        }

        static void PollHook()
        {
            if (!EditorApplication.isPlaying || hooked.Count > 0) return;
            var agents = UnityEngine.Object.FindObjectsByType<NativeStompAgent>(FindObjectsSortMode.None);
            if (agents.Length == 0) return;
            foreach (var a in agents)
            {
                if (a.Rig == null || a.Rig.BodyTransforms == null) return;
            }
            foreach (var a in agents)
            {
                trackers[a.ArenaIndex] = new ArenaTracker();
                a.AfterPhysicsSample += OnPhysicsSample;
                a.AfterDecision += OnDecision;
                hooked.Add(a);
            }
        }

        static void OnPhysicsSample(NativeStompAgent agent)
        {
            if (!trackers.TryGetValue(agent.ArenaIndex, out var tr)) return;
            var rig = agent.Rig;
            if (agent.Decisions < tr.lastDecision) tr.Reset();

            if (!tr.initialized)
            {
                for (int i = 0; i < 6; i++) tr.prevPad[i] = rig.PadPosition(i);
                tr.initialized = true;
                return;
            }

            bool broken = rig.MissingLeg >= 0;
            if (broken && agent.YawAligned && !agent.HasHit)
            {
                tr.alignedTicks++;
                if (agent.StanceReady) tr.alignedReadyTicks++;
            }

            float dt = Time.fixedDeltaTime;
            int supMask = agent.SupportMask;
            int supCount = 0;
            for (int i = 0; i < 6; i++) if (rig.HasLeg(i) && (supMask & (1 << i)) != 0) supCount++;

            for (int i = 0; i < 6; i++)
            {
                if (!rig.HasLeg(i)) continue;
                Vector3 from = tr.prevPad[i];
                Vector3 to = rig.PadPosition(i);
                tr.prevPad[i] = to;

                float r = rig.PadRadius(i);
                float g0 = from.y - r - rig.GroundHeight(from);
                float g1 = to.y - r - rig.GroundHeight(to);
                bool down = (supMask & (1 << i)) != 0;
                bool wasP = tr.wasPlanted[i];
                float swingLift = Mathf.Max(tr.peakLift[i], Mathf.Min(g0, from.y - tr.plantedY[i]));
                if (down || g1 <= 0f) { tr.wasPlanted[i] = true; tr.plantedY[i] = to.y; tr.peakLift[i] = 0f; }
                else if (wasP) tr.peakLift[i] = Mathf.Max(swingLift, Mathf.Min(g1, to.y - tr.plantedY[i]));

                if (agent.HasHit) continue;

                float xyRadius = agent.TargetRadius + 2f * r;
                Vector2 dxy = new Vector2(to.x - agent.TargetPosition.x, to.z - agent.TargetPosition.z);
                float xyDist = dxy.magnitude;
                float speed = (from.y - to.y) / dt;

                if (xyDist <= xyRadius + 0.30f && g1 > tr.maxLiftNear) tr.maxLiftNear = g1;
                if (wasP && swingLift >= 0.07f && xyDist < tr.minXyWhenLifted) tr.minXyWhenLifted = xyDist;
                if (wasP && swingLift >= 0.07f && xyDist <= xyRadius && speed > tr.maxDownOverTarget)
                    tr.maxDownOverTarget = speed;

                // Check if foot physically crossed the 0..4cm vertical hit band inside xyRadius at >= 0.35 m/s!
                bool inBand = g0 > 0f && g1 <= 0.04f && g0 >= 0.001f && xyDist <= xyRadius && speed >= 0.35f;
                if (inBand)
                {
                    tr.bandCrossSpeed++;
                    bool liftOk = wasP && swingLift >= 0.07f;
                    bool readyOk = agent.StanceReady;
                    bool multiOk = (agent.RaisedMask & ~(1 << i)) == 0;
                    bool supOk = (supCount - (down ? 1 : 0)) >= 3 && agent.StandingHeightRatio >= 0.75f;
                    if (!liftOk) tr.blkLift++;
                    else if (!readyOk) tr.blkStanceReady++;
                    else if (!multiOk) tr.blkMultiRaised++;
                    else if (!supOk) tr.blkSupport++;
                }
            }
        }

        static void OnDecision(NativeStompAgent agent)
        {
            if (report == null || !trackers.TryGetValue(agent.ArenaIndex, out var tr)) return;
            if (agent.Decisions <= tr.lastDecision) tr.Reset();
            tr.lastDecision = agent.Decisions;

            // Record every 2nd decision (15 fps) into arena ring buffer for potential GIF export.
            if ((agent.Decisions - 1) % 2 == 0)
            {
                var rig = agent.Rig;
                var bodies = rig.BodyTransforms;
                var bp = new float[bodies.Length * 3];
                var br = new float[bodies.Length * 4];
                for (int i = 0; i < bodies.Length; i++)
                {
                    Vector3 p = bodies[i].position;
                    Quaternion q = bodies[i].rotation;
                    bp[i * 3] = p.x; bp[i * 3 + 1] = p.y; bp[i * 3 + 2] = p.z;
                    br[i * 4] = q.x; br[i * 4 + 1] = q.y; br[i * 4 + 2] = q.z; br[i * 4 + 3] = q.w;
                }
                var fp = new float[18];
                var fl = new float[6];
                for (int leg = 0; leg < 6; leg++)
                {
                    Vector3 pad = rig.PadPosition(leg);
                    fp[leg * 3] = pad.x; fp[leg * 3 + 1] = pad.y; fp[leg * 3 + 2] = pad.z;
                    fl[leg] = rig.HasLeg(leg) ? Mathf.Max(0f, pad.y - rig.PadRadius(leg) - rig.GroundHeight(pad)) : 0f;
                }
                Vector3 tp = agent.TargetPosition;
                tr.poseBuffer.Add(new SavedFrame
                {
                    episode = seqCounter,
                    decision = agent.Decisions,
                    missingLeg = agent.MissingLeg,
                    supportMask = agent.SupportMask,
                    turnsCompleted = agent.HasHit ? 1 : 0,
                    totalYawTurnedDeg = agent.BestYawErrorDeg,
                    targetPos = new[] { tp.x, tp.y, tp.z },
                    bodyPos = bp,
                    bodyRot = br,
                    footPos = fp,
                    footLift = fl,
                    groundY = rig.GroundHeight(rig.Torso.transform.position)
                });
            }

            // Detect terminal decision (agent finishes right after AfterDecision when reason != "").
            bool isTerminal = agent.Decisions >= 360 || agent.StandingHeightRatio < 0.25f ||
                              (agent.HasHit && ((agent.PostHitDecisions >= 30 && agent.StableDecisions >= 15) || agent.PostHitDecisions >= 45));
            // Also check Next OnEpisodeBegin fallback? Better: record snapshot whenever terminal condition hits!
            if (isTerminal)
            {
                bool altHit = agent.HasHit && agent.MissingLeg >= 0 && agent.HitLeg != agent.MissingLeg;
                var diag = new EpisodeDiag
                {
                    seqIndex = seqCounter++,
                    arena = agent.ArenaIndex,
                    seed = agent.Seed,
                    spawnLeg = agent.SpawnLeg,
                    brokenLeg = agent.MissingLeg,
                    hitLeg = agent.HitLeg,
                    hit = agent.HasHit,
                    alternateHit = altHit,
                    recovered = agent.Recovered,
                    balanceAfterBreak = agent.BalanceAfterBreak,
                    yawAligned = agent.YawAligned,
                    bestYawErrDeg = agent.BestYawErrorDeg,
                    closestGapM = agent.BestApproachGap,
                    stompProgress = agent.StompProgress,
                    endReason = agent.HasHit ? (agent.Recovered ? "recovered" : "postHitLimit") : "timeout",
                    decisions = agent.Decisions,
                    maxFootLiftNearTargetM = tr.maxLiftNear,
                    minXyDistWhileLiftedM = tr.minXyWhenLifted < 90f ? tr.minXyWhenLifted : -1f,
                    maxDownSpeedOverTargetMps = tr.maxDownOverTarget,
                    bandCrossWithSpeedCount = tr.bandCrossSpeed,
                    blockedByStanceReady = tr.blkStanceReady,
                    blockedByMultiRaised = tr.blkMultiRaised,
                    blockedByLift = tr.blkLift,
                    blockedBySupportOrPosture = tr.blkSupport,
                    stanceReadyFractionAfterAlign = tr.alignedTicks > 0 ? (float)tr.alignedReadyTicks / tr.alignedTicks : -1f,
                    targetSpeed = agent.TargetSpeed,
                    stanceReadyDrops = agent.StanceReadyDrops,
                    dropsByHeight = agent.DropsByHeight,
                    dropsByUpright = agent.DropsByUpright,
                    dropsByNonFoot = agent.DropsByNonFoot,
                    dropsBySupports = agent.DropsBySupports,
                    dropsByMultiRaised = agent.DropsByMultiRaised
                };
                report.episodes.Add(diag);

                bool goodHit = (agent.DamageExperiment && agent.MissingLeg >= 0) ? altHit : agent.HasHit;
                int clipScore = (goodHit && agent.Recovered ? 1000 : goodHit ? 500 : 0)
                                + Mathf.RoundToInt(agent.StompProgress * 100f)
                                + (agent.YawAligned ? 50 : 0);
                if (clipScore > bestClipScore && tr.poseBuffer.Count > 10)
                {
                    bestClipScore = clipScore;
                    bestHitClip = new SavedClip
                    {
                        bodyNames = agent.Rig.BodyNames,
                        frames = new List<SavedFrame>(tr.poseBuffer)
                    };
                }
                int legSlot = agent.MissingLeg >= 0 ? agent.MissingLeg : agent.SpawnLeg;
                if (legSlot >= 0 && legSlot < 6 && clipScore > bestPerLegScores[legSlot] && tr.poseBuffer.Count > 10)
                {
                    bestPerLegScores[legSlot] = clipScore;
                    bestPerLegClips[legSlot] = new SavedClip
                    {
                        bodyNames = agent.Rig.BodyNames,
                        frames = new List<SavedFrame>(tr.poseBuffer)
                    };
                }
                if (report.episodes.Count % 8 == 0) Flush();
                tr.Reset();
            }
        }
    }
}
