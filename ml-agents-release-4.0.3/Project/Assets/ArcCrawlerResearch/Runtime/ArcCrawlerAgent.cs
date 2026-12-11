using System;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace ArcCrawlerResearch
{
    /// <summary>New policy; the original Crawler and its trained model remain unchanged.</summary>
    public sealed class ArcCrawlerAgent : Agent
    {
        public const string BehaviorName = "ArcCrawlerThreeJoint";
        public const int Legs = 4;
        public const int JointsPerLeg = 3;
        public const int BodyCount = 1 + Legs * JointsPerLeg;
        public const int ActionCount = 28; // 16 target rotations + 12 drive strengths
        public const int ObservationCount = BodyCount * 13 + 3 + 3 + 1 + 25 + 12 + 4 + 1;

        public Transform Body;
        public Transform[] Upper = new Transform[Legs];
        public Transform[] Lower = new Transform[Legs];
        public Transform[] Distal = new Transform[Legs];
        public ArcArena Arena;
        public int Seed = 1234;
        // -1 uses the training parameter; 0 is healthy; other values are 12-bit failure masks.
        public int ForcedFaultMask = -1;
        public float EpisodeSeconds = 30f;
        public float MaxSpring = 40000f;
        public float JointDamper = 5000f;
        public float MaxForce = 20000f;
        public float MinimumStrikeSpeed = 0.5f;
        public float MinimumStrikeImpulse = 0.02f;

        public int CurrentFaultMask { get; private set; }
        public int EpisodesCompleted { get; private set; }
        public int StrikesCompleted { get; private set; }
        public string LastOutcome { get; private set; } = "none";
        public int LastFaultMask { get; private set; }
        public int LastStrikeLeg { get; private set; } = -1;

        private readonly Rigidbody[] bodies = new Rigidbody[BodyCount];
        // Index = joint type * 4 + leg, joint types are upper, lower, distal.
        private readonly ConfigurableJoint[] joints = new ConfigurableJoint[Legs * JointsPerLeg];
        private readonly ArcFoot[] feet = new ArcFoot[Legs];
        private readonly Vector3[] startPositions = new Vector3[BodyCount];
        private readonly Quaternion[] startRotations = new Quaternion[BodyCount];
        private readonly Quaternion[] jointTargets = new Quaternion[Legs * JointsPerLeg];
        private readonly JointDrive[] xDrives = new JointDrive[Legs * JointsPerLeg];
        private readonly JointDrive[] yzDrives = new JointDrive[Legs * JointsPerLeg];
        private System.Random random;
        private bool initialized, activeEpisode, pendingHit;
        private int pendingLeg;
        private float elapsed, tiltTime, lastDistance, totalReward;

        public override void Initialize()
        {
            if (initialized) return;
            if (Body == null || Arena == null || Arena.Owner != this || Arena.Target == null || Arena.Target.Owner != this ||
                Upper == null || Lower == null || Distal == null ||
                Upper.Length != Legs || Lower.Length != Legs || Distal.Length != Legs)
                throw new InvalidOperationException("ArcCrawler arena/body/legs are not configured.");
            if (ForcedFaultMask < -1 || ForcedFaultMask >= (1 << joints.Length) || EpisodeSeconds <= 0f)
                throw new InvalidOperationException("Invalid ArcCrawler failure mask or duration.");
            var behavior = GetComponent<BehaviorParameters>();
            if (behavior == null || behavior.BrainParameters.VectorObservationSize != ObservationCount ||
                behavior.BrainParameters.ActionSpec.NumContinuousActions != ActionCount || behavior.UseChildSensors ||
                GetComponentsInChildren<SensorComponent>(true).Length != 0)
                throw new InvalidOperationException("ArcCrawler requires exactly 218 vector observations, 28 continuous actions, and no component sensors.");
            bodies[0] = RequireBody(Body);
            for (int i = 0; i < Legs; i++)
            {
                bodies[1 + i * 3] = RequireBody(Upper[i]);
                bodies[2 + i * 3] = RequireBody(Lower[i]);
                bodies[3 + i * 3] = RequireBody(Distal[i]);
                joints[i] = RequireJoint(Upper[i]);
                joints[Legs + i] = RequireJoint(Lower[i]);
                joints[Legs * 2 + i] = RequireJoint(Distal[i]);
                feet[i] = Distal[i].GetComponent<ArcFoot>();
                if (feet[i] == null || feet[i].Owner != this || feet[i].LegIndex != i)
                    throw new InvalidOperationException("Incorrect distal foot contact " + i);
            }
            for (int i = 0; i < bodies.Length; i++)
            {
                startPositions[i] = bodies[i].position; startRotations[i] = bodies[i].rotation;
                bodies[i].maxAngularVelocity = 50f;
            }
            for (int i = 0; i < joints.Length; i++)
            {
                jointTargets[i] = joints[i].targetRotation;
                xDrives[i] = joints[i].angularXDrive; yzDrives[i] = joints[i].angularYZDrive;
            }
            random = new System.Random(Seed);
            initialized = true;
        }

        private static Rigidbody RequireBody(Transform part)
        {
            if (part == null || part.GetComponent<Rigidbody>() == null)
                throw new InvalidOperationException("Crawler body part is missing a Rigidbody.");
            return part.GetComponent<Rigidbody>();
        }
        private static ConfigurableJoint RequireJoint(Transform part)
        {
            if (part == null || part.GetComponent<ConfigurableJoint>() == null)
                throw new InvalidOperationException("Crawler limb is missing a ConfigurableJoint.");
            return part.GetComponent<ConfigurableJoint>();
        }
        public bool IsFailed(int jointIndex) { return (CurrentFaultMask & (1 << jointIndex)) != 0; }
        public bool IsUsableLeg(int leg)
        {
            return !IsFailed(leg) && !IsFailed(Legs + leg) && !IsFailed(2 * Legs + leg);
        }

        public override void OnEpisodeBegin()
        {
            if (!initialized) throw new InvalidOperationException("Agent initialized out of order.");
            activeEpisode = false; pendingHit = false; elapsed = tiltTime = totalReward = 0f;
            var environment = Academy.Instance.EnvironmentParameters;
            float difficulty = Mathf.Clamp01(environment.GetWithDefault("terrain_difficulty", 0.6f));
            float failureProbability = Mathf.Clamp01(environment.GetWithDefault("fault_probability", 0f));
            CurrentFaultMask = ForcedFaultMask >= 0 ? ForcedFaultMask :
                (random.NextDouble() < failureProbability ? 1 << random.Next(joints.Length) : 0);
            Arena.Configure(difficulty);
            for (int i = 0; i < bodies.Length; i++)
            {
                bodies[i].position = startPositions[i]; bodies[i].rotation = startRotations[i];
                bodies[i].linearVelocity = Vector3.zero; bodies[i].angularVelocity = Vector3.zero; bodies[i].WakeUp();
            }
            for (int i = 0; i < joints.Length; i++)
            {
                joints[i].angularXDrive = xDrives[i]; joints[i].angularYZDrive = yzDrives[i];
                joints[i].targetRotation = jointTargets[i]; SetStrength(i, 0f);
            }
            foreach (var foot in feet) foot.ResetContact();
            Physics.SyncTransforms();
            lastDistance = GroundDistance(); activeEpisode = true;
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            Quaternion inverse = Quaternion.Inverse(Body.rotation);
            foreach (var rb in bodies)
            {
                sensor.AddObservation(Body.InverseTransformPoint(rb.position) / 5f);
                sensor.AddObservation(inverse * rb.rotation);
                sensor.AddObservation(Body.InverseTransformDirection(rb.linearVelocity) / 10f);
                sensor.AddObservation(Body.InverseTransformDirection(rb.angularVelocity) / 50f);
            }
            sensor.AddObservation(Body.InverseTransformPoint(Arena.Target.transform.position) / 6f);
            sensor.AddObservation(Body.up);
            sensor.AddObservation((Body.position.y - Arena.transform.position.y) / 4f);
            var forward = Vector3.ProjectOnPlane(Body.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            var right = Vector3.Cross(Vector3.up, forward);
            for (int z = -2; z <= 2; z++)
                for (int x = -2; x <= 2; x++)
                    sensor.AddObservation(Arena.RelativeGroundHeight(Body.position + right * x * 0.75f + forward * z * 0.75f, Body.position.y));
            for (int i = 0; i < joints.Length; i++) sensor.AddObservation(IsFailed(i) ? 1f : 0f);
            for (int i = 0; i < feet.Length; i++) sensor.AddObservation(feet[i].Grounded ? 1f : 0f);
            sensor.AddObservation(Mathf.Clamp01(1f - elapsed / EpisodeSeconds));
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (!activeEpisode || pendingHit) return;
            var a = actions.ContinuousActions;
            if (a.Length != ActionCount) throw new InvalidOperationException("Expected 28 continuous actions.");
            int k = 0;
            for (int i = 0; i < Legs; i++) SetRotation(joints[i], a[k++], a[k++]);
            for (int i = 0; i < Legs; i++) SetRotation(joints[Legs + i], a[k++], 0f);
            for (int i = 0; i < Legs; i++) SetRotation(joints[2 * Legs + i], a[k++], 0f);
            for (int i = 0; i < joints.Length; i++) SetStrength(i, a[k++]);
        }
        private static void SetRotation(ConfigurableJoint joint, float x, float y)
        {
            x = Mathf.Clamp01((x + 1f) * 0.5f); y = Mathf.Clamp01((y + 1f) * 0.5f);
            float xr = Mathf.Lerp(joint.lowAngularXLimit.limit, joint.highAngularXLimit.limit, x);
            float yr = Mathf.Lerp(-joint.angularYLimit.limit, joint.angularYLimit.limit, y);
            joint.targetRotation = Quaternion.Euler(xr, yr, 0f);
        }
        private void SetStrength(int i, float action)
        {
            bool failed = IsFailed(i);
            var drive = new JointDrive
            {
                positionSpring = failed ? 0f : MaxSpring,
                positionDamper = failed ? 0f : JointDamper,
                maximumForce = failed ? 0f : Mathf.Clamp01((action + 1f) * 0.5f) * MaxForce
            };
            joints[i].slerpDrive = drive;
            if (failed) { joints[i].angularXDrive = drive; joints[i].angularYZDrive = drive; }
        }
        private float GroundDistance()
        {
            var delta = Arena.Target.transform.position - Body.position;
            delta.y = 0f; return delta.magnitude;
        }
        public void RecordHit(int leg, ArcTarget target, float speed, float impulse)
        {
            if (!activeEpisode || pendingHit || target != Arena.Target || leg < 0 || leg >= Legs || !IsUsableLeg(leg)) return;
            if (float.IsNaN(speed) || float.IsInfinity(speed) || float.IsNaN(impulse) || float.IsInfinity(impulse)) return;
            if (speed < MinimumStrikeSpeed || impulse < MinimumStrikeImpulse) return;
            pendingHit = true; pendingLeg = leg;
        }
        private void FixedUpdate()
        {
            if (!activeEpisode) return;
            if (pendingHit) { Finish(1f, "strike", pendingLeg); return; }
            elapsed += Time.fixedDeltaTime;
            float distance = GroundDistance();
            Reward(Mathf.Clamp(lastDistance - distance, -0.1f, 0.1f) * 0.1f - 0.001f * Time.fixedDeltaTime);
            lastDistance = distance;
            if (Vector3.Dot(Body.up, Vector3.up) < 0.2f) tiltTime += Time.fixedDeltaTime; else tiltTime = 0f;
            var delta = Body.position - Arena.transform.position;
            if (tiltTime >= 0.75f || Mathf.Abs(delta.x) > 6f || Mathf.Abs(delta.z) > 6f || delta.y < -0.5f)
            { Finish(-0.5f, "fall_or_out", -1); return; }
            if (elapsed >= EpisodeSeconds) Finish(0f, "timeout", -1);
        }
        private void Reward(float value) { totalReward += value; AddReward(value); }
        private void Finish(float terminal, string outcome, int leg)
        {
            if (!activeEpisode) return;
            activeEpisode = false; Reward(terminal);
            EpisodesCompleted++; if (outcome == "strike") StrikesCompleted++;
            LastOutcome = outcome; LastFaultMask = CurrentFaultMask; LastStrikeLeg = leg;
            var stats = Academy.Instance.StatsRecorder;
            stats.Add("ArcCrawler/Strike", outcome == "strike" ? 1f : 0f);
            stats.Add("ArcCrawler/FallOrOut", outcome == "fall_or_out" ? 1f : 0f);
            stats.Add("ArcCrawler/Timeout", outcome == "timeout" ? 1f : 0f);
            stats.Add("ArcCrawler/EpisodeReward", totalReward);
            stats.Add("ArcCrawler/TerrainDifficulty", Arena.CurrentDifficulty);
            stats.Add("ArcCrawler/HasFault", CurrentFaultMask == 0 ? 0f : 1f);
            EndEpisode();
        }
        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var a = actionsOut.ContinuousActions;
            for (int i = 0; i < a.Length; i++) a[i] = (float)(random.NextDouble() * 2.0 - 1.0);
        }
    }
}
