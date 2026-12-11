using System;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace CrawlerGaitWideResearch
{
    public sealed class GaitCrawlerAgent : Agent
    {
        public const string Behavior = "CrawlerGaitWideWalkV1";
        public const int LegCount = 4;
        public const int JointCount = 12;
        public const int BodyCount = 13;
        public const int Actions = 28;
        public const int Observations = 221;

        public Transform Body;
        public Transform[] Upper = new Transform[LegCount];
        public Transform[] Lower = new Transform[LegCount];
        public Transform[] Distal = new Transform[LegCount];
        public Transform[] ReferenceMarkers = new Transform[LegCount];
        public WalkArena Arena;
        public CrawlerWalkReward RewardObject;
        public int Seed = 104729;
        public float MinimumGoalSpeed = 0.6f;
        public float MaximumGoalSpeed = 1.5f;
        [Tooltip("Episode time limit in simulation seconds. Set to 0 to disable the time limit.")]
        public float EpisodeSeconds = 60f;
        public float GoalRadius = 1.0f;
        // -1 samples the optional environment parameter; initial walking uses probability 0.
        public int ForcedFaultMask = -1;
        public float MaxSpring = 40000f;
        public float JointDamper = 5000f;
        public float MaxForce = 20000f;

        public int CurrentFaultMask { get; private set; }
        public float DesiredSpeed { get; private set; }
        public float GaitPhase { get; private set; }
        public float LastActionChange { get; private set; }
        public int EpisodesCompleted { get; private set; }
        public int GoalsReached { get; private set; }
        public string LastOutcome { get; private set; } = "none";
        public CrawlerWalkReward.Breakdown LastBreakdown { get; private set; }
        // Optional extensions can participate without changing the existing reward when absent.
        public event Action EpisodeResetting;
        public event Action<float> BeforeStepReward;
        public event Action EpisodeFinishing;
        public WalkFoot[] Feet { get { return feet; } }
        public Vector3[] ReferenceOffsets { get { return referenceOffsets; } }
        public Vector3 GoalDirection
        {
            get
            {
                var direction = Arena.Target.position - Body.position; direction.y = 0f;
                return direction.sqrMagnitude < 0.0001f ? Vector3.forward : direction.normalized;
            }
        }
        public Vector3 AverageBodyVelocity
        {
            get { Vector3 sum = Vector3.zero; foreach (var rb in bodies) sum += rb.linearVelocity; return sum / bodies.Length; }
        }

        private readonly Rigidbody[] bodies = new Rigidbody[BodyCount];
        // 0..3 upper, 4..7 lower, 8..11 distal.
        private readonly ConfigurableJoint[] joints = new ConfigurableJoint[JointCount];
        private readonly WalkFoot[] feet = new WalkFoot[LegCount];
        private readonly Vector3[] referenceOffsets = new Vector3[LegCount];
        private readonly Vector3[] referencePoints = new Vector3[LegCount];
        private readonly Vector3[] initialPositions = new Vector3[BodyCount];
        private readonly Quaternion[] initialRotations = new Quaternion[BodyCount];
        private readonly Quaternion[] initialTargets = new Quaternion[JointCount];
        private readonly JointDrive[] initialX = new JointDrive[JointCount];
        private readonly JointDrive[] initialYZ = new JointDrive[JointCount];
        private readonly float[] previousActions = new float[Actions];
        private System.Random random;
        private bool initialized, activeEpisode, pendingBodyGround;
        private float elapsed, tiltSeconds, totalReward, distanceWalked, gaitSum, speedSum;
        private int tickCount, episodeGoals;
        private Vector3 previousBodyPosition;

        public override void Initialize()
        {
            if (initialized) return;
            if (Body == null || Arena == null || Arena.Agent != this || Arena.Target == null || RewardObject == null ||
                Upper == null || Lower == null || Distal == null ||
                Upper.Length != LegCount || Lower.Length != LegCount || Distal.Length != LegCount)
                throw new InvalidOperationException("Crawler gait body, arena, RewardObject or limbs are not configured.");
            var behavior = GetComponent<BehaviorParameters>();
            if (behavior == null || behavior.BrainParameters.VectorObservationSize != Observations ||
                behavior.BrainParameters.ActionSpec.NumContinuousActions != Actions || behavior.UseChildSensors ||
                GetComponentsInChildren<SensorComponent>(true).Length != 0)
                throw new InvalidOperationException("Crawler gait requires 221 observations, 28 actions and no extra component sensors.");
            if (ForcedFaultMask < -1 || ForcedFaultMask >= 1 << JointCount || EpisodeSeconds < 0f ||
                MinimumGoalSpeed <= 0f || MaximumGoalSpeed < MinimumGoalSpeed)
                throw new InvalidOperationException("Invalid gait episode parameters.");
            bodies[0] = RequireBody(Body);
            for (int i = 0; i < LegCount; i++)
            {
                bodies[1 + i * 3] = RequireBody(Upper[i]); bodies[2 + i * 3] = RequireBody(Lower[i]);
                bodies[3 + i * 3] = RequireBody(Distal[i]);
                joints[i] = RequireJoint(Upper[i]); joints[4 + i] = RequireJoint(Lower[i]);
                joints[8 + i] = RequireJoint(Distal[i]);
                feet[i] = Distal[i].GetComponent<WalkFoot>();
                if (feet[i] == null || feet[i].Arena != Arena || feet[i].LegIndex != i)
                    throw new InvalidOperationException("Wrong foot contact configuration: " + i);
                referenceOffsets[i] = Body.InverseTransformPoint(Distal[i].TransformPoint(Vector3.up));
            }
            for (int i = 0; i < BodyCount; i++)
            {
                initialPositions[i] = bodies[i].position; initialRotations[i] = bodies[i].rotation;
                bodies[i].maxAngularVelocity = 50f;
            }
            for (int i = 0; i < JointCount; i++)
            {
                initialTargets[i] = joints[i].targetRotation; initialX[i] = joints[i].angularXDrive;
                initialYZ[i] = joints[i].angularYZDrive;
            }
            random = new System.Random(Seed); initialized = true;
        }
        private static Rigidbody RequireBody(Transform p)
        {
            if (p == null || p.GetComponent<Rigidbody>() == null) throw new InvalidOperationException("Missing Crawler Rigidbody.");
            return p.GetComponent<Rigidbody>();
        }
        private static ConfigurableJoint RequireJoint(Transform p)
        {
            if (p == null || p.GetComponent<ConfigurableJoint>() == null) throw new InvalidOperationException("Missing Crawler joint.");
            return p.GetComponent<ConfigurableJoint>();
        }
        public bool IsFailed(int i) { return (CurrentFaultMask & (1 << i)) != 0; }
        public bool IsUsableLeg(int leg) { return !IsFailed(leg) && !IsFailed(leg + 4) && !IsFailed(leg + 8); }
        public void SetReferencePoint(int leg, Vector3 point) { referencePoints[leg] = point; }
        public void MarkBodyGrounded() { if (activeEpisode) pendingBodyGround = true; }

        public override void OnEpisodeBegin()
        {
            if (!initialized) throw new InvalidOperationException("Crawler gait initialized out of order.");
            activeEpisode = false; pendingBodyGround = false;
            elapsed = tiltSeconds = totalReward = distanceWalked = gaitSum = speedSum = 0f;
            tickCount = episodeGoals = 0; LastActionChange = 0f; Array.Clear(previousActions, 0, previousActions.Length);
            var environment = Academy.Instance.EnvironmentParameters;
            Arena.Configure(Mathf.Clamp01(environment.GetWithDefault("terrain_difficulty", 0f)));
            float faultProbability = Mathf.Clamp01(environment.GetWithDefault("fault_probability", 0f));
            CurrentFaultMask = ForcedFaultMask >= 0 ? ForcedFaultMask :
                (random.NextDouble() < faultProbability ? 1 << random.Next(JointCount) : 0);
            DesiredSpeed = Mathf.Lerp(MinimumGoalSpeed, MaximumGoalSpeed, (float)random.NextDouble());
            GaitPhase = (float)random.NextDouble();
            for (int i = 0; i < BodyCount; i++)
            {
                bodies[i].position = initialPositions[i]; bodies[i].rotation = initialRotations[i];
                bodies[i].linearVelocity = Vector3.zero; bodies[i].angularVelocity = Vector3.zero; bodies[i].WakeUp();
            }
            for (int i = 0; i < JointCount; i++)
            {
                joints[i].angularXDrive = initialX[i]; joints[i].angularYZDrive = initialYZ[i];
                joints[i].targetRotation = initialTargets[i]; SetStrength(i, 0f);
            }
            foreach (var foot in feet) foot.ResetContacts();
            EpisodeResetting?.Invoke();
            Physics.SyncTransforms();
            MoveGoal(); previousBodyPosition = Body.position; activeEpisode = true;
        }
        private void MoveGoal()
        {
            Vector3 center = Arena.transform.position;
            Vector3 p = center;
            bool found = false;
            for (int attempt = 0; attempt < 16; attempt++)
            {
                double angle = random.NextDouble() * Math.PI * 2.0;
                // Sample throughout a radius-40 disc, like the original example's target range.
                float radius = 40f * Mathf.Sqrt((float)random.NextDouble());
                p = center + new Vector3((float)Math.Cos(angle) * radius, 0f, (float)Math.Sin(angle) * radius);
                Vector3 delta = p - Body.position; delta.y = 0f;
                if (delta.sqrMagnitude >= 6.25f) { found = true; break; }
            }
            if (!found)
            {
                Vector3 away = center - Body.position; away.y = 0f;
                p = center + (away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward) * 35f;
            }
            if (!Arena.TryGroundHeight(p, out float y)) y = center.y;
            p.y = y + 0.25f;
            Arena.Target.position = p;
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            var inv = Quaternion.Inverse(Body.rotation);
            foreach (var rb in bodies)
            {
                sensor.AddObservation(Body.InverseTransformPoint(rb.position) / 5f);
                sensor.AddObservation(inv * rb.rotation);
                sensor.AddObservation(Body.InverseTransformDirection(rb.linearVelocity) / 10f);
                sensor.AddObservation(Body.InverseTransformDirection(rb.angularVelocity) / 50f);
            }
            sensor.AddObservation(Body.InverseTransformPoint(Arena.Target.position) / 50f);
            sensor.AddObservation(Body.up);
            sensor.AddObservation((Body.position.y - Arena.transform.position.y) / 4f);
            var forward = Vector3.ProjectOnPlane(Body.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            var right = Vector3.Cross(Vector3.up, forward);
            for (int z = -2; z <= 2; z++) for (int x = -2; x <= 2; x++)
            {
                Vector3 sample = Body.position + right * x * 0.75f + forward * z * 0.75f;
                sensor.AddObservation(Arena.TryGroundHeight(sample, out float y) ? Mathf.Clamp((y - Body.position.y) / 4f, -1f, 1f) : -1f);
            }
            for (int i = 0; i < JointCount; i++) sensor.AddObservation(IsFailed(i) ? 1f : 0f);
            for (int i = 0; i < LegCount; i++) sensor.AddObservation(feet[i].Grounded ? 1f : 0f);
            sensor.AddObservation(Mathf.Sin(GaitPhase * Mathf.PI * 2f));
            sensor.AddObservation(Mathf.Cos(GaitPhase * Mathf.PI * 2f));
            sensor.AddObservation(DesiredSpeed / Mathf.Max(0.1f, MaximumGoalSpeed));
            // Keep the 221-observation contract; a disabled timer has full remaining time.
            sensor.AddObservation(EpisodeSeconds > 0f ? Mathf.Clamp01(1f - elapsed / EpisodeSeconds) : 1f);
        }
        public override void OnActionReceived(ActionBuffers actions)
        {
            if (!activeEpisode) return;
            var a = actions.ContinuousActions;
            if (a.Length != Actions) throw new InvalidOperationException("Crawler gait requires 28 actions.");
            float change = 0f;
            for (int i = 0; i < a.Length; i++) { change += Mathf.Abs(a[i] - previousActions[i]); previousActions[i] = a[i]; }
            LastActionChange = change / Actions;
            int k = 0;
            for (int i = 0; i < LegCount; i++) SetRotation(joints[i], a[k++], a[k++]);
            for (int i = 0; i < LegCount; i++) SetRotation(joints[4 + i], a[k++], 0f);
            for (int i = 0; i < LegCount; i++) SetRotation(joints[8 + i], a[k++], 0f);
            for (int i = 0; i < JointCount; i++) SetStrength(i, a[k++]);
        }
        private static void SetRotation(ConfigurableJoint j, float x, float y)
        {
            x = Mathf.Clamp01((x + 1f) * 0.5f); y = Mathf.Clamp01((y + 1f) * 0.5f);
            j.targetRotation = Quaternion.Euler(Mathf.Lerp(j.lowAngularXLimit.limit, j.highAngularXLimit.limit, x),
                Mathf.Lerp(-j.angularYLimit.limit, j.angularYLimit.limit, y), 0f);
        }
        private void SetStrength(int i, float action)
        {
            bool failed = IsFailed(i);
            var drive = new JointDrive { positionSpring = failed ? 0f : MaxSpring,
                positionDamper = failed ? 0f : JointDamper,
                maximumForce = failed ? 0f : Mathf.Clamp01((action + 1f) * 0.5f) * MaxForce };
            joints[i].slerpDrive = drive;
            if (failed) { joints[i].angularXDrive = drive; joints[i].angularYZDrive = drive; }
        }
        private void FixedUpdate()
        {
            if (!activeEpisode) return;
            BeforeStepReward?.Invoke(Time.fixedDeltaTime);
            if (pendingBodyGround) { Finish(RewardObject.FallPenalty, "body_ground", false); return; }
            float dt = Time.fixedDeltaTime; elapsed += dt;
            GaitPhase = Mathf.Repeat(GaitPhase + dt / Mathf.Max(0.1f, RewardObject.CycleSeconds), 1f);
            LastBreakdown = RewardObject.CalculateStep(this); AddTrackedReward(LastBreakdown.Total);
            if (ReferenceMarkers != null)
                for (int i = 0; i < Mathf.Min(ReferenceMarkers.Length, LegCount); i++)
                {
                    var marker = ReferenceMarkers[i];
                    if (marker == null) continue;
                    bool show = RewardObject.ShowReferenceMarkers && IsUsableLeg(i);
                    if (marker.gameObject.activeSelf != show) marker.gameObject.SetActive(show);
                    if (show) marker.position = referencePoints[i];
                }
            tickCount++; gaitSum += LastBreakdown.Gait; speedSum += LastBreakdown.VelocityMatch;
            Vector3 difference = Body.position - previousBodyPosition; difference.y = 0f;
            distanceWalked += difference.magnitude; previousBodyPosition = Body.position;
            if (Vector3.Dot(Body.up, Vector3.up) < 0.2f) tiltSeconds += dt; else tiltSeconds = 0f;
            Vector3 fromCenter = Body.position - Arena.transform.position;
            if (tiltSeconds >= 0.75f || Mathf.Abs(fromCenter.x) > 49f || Mathf.Abs(fromCenter.z) > 49f || fromCenter.y < -0.5f)
            { Finish(RewardObject.FallPenalty, "fall_or_out", false); return; }
            Vector3 targetDelta = Arena.Target.position - Body.position; targetDelta.y = 0f;
            if (targetDelta.sqrMagnitude < GoalRadius * GoalRadius)
            {
                episodeGoals++; GoalsReached++; AddTrackedReward(RewardObject.TargetReachedBonus); MoveGoal();
            }
            if (EpisodeSeconds > 0f && elapsed >= EpisodeSeconds) Finish(RewardObject.TimeOutReward, "timeout", true);
        }
        private void AddTrackedReward(float value) { totalReward += value; AddReward(value); }
        public bool AddAuxiliaryReward(float value)
        {
            if (!activeEpisode) return false;
            if (float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            AddTrackedReward(value);
            return true;
        }
        private void Finish(float terminal, string outcome, bool interrupted)
        {
            if (!activeEpisode) return;
            EpisodeFinishing?.Invoke();
            activeEpisode = false; AddTrackedReward(terminal); EpisodesCompleted++; LastOutcome = outcome;
            var stats = Academy.Instance.StatsRecorder;
            stats.Add("CrawlerGait/EpisodeReward", totalReward);
            stats.Add("CrawlerGait/GoalsPerEpisode", episodeGoals);
            stats.Add("CrawlerGait/Distance", distanceWalked);
            stats.Add("CrawlerGait/Fall", interrupted ? 0f : 1f);
            stats.Add("CrawlerGait/MeanGaitSimilarity", gaitSum / Mathf.Max(1, tickCount));
            stats.Add("CrawlerGait/MeanVelocityMatch", speedSum / Mathf.Max(1, tickCount));
            stats.Add("CrawlerGait/TerrainDifficulty", Arena.Difficulty);
            stats.Add("CrawlerGait/HasFault", CurrentFaultMask == 0 ? 0f : 1f);
            if (interrupted) EpisodeInterrupted(); else EndEpisode();
        }
        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var a = actionsOut.ContinuousActions;
            for (int i = 0; i < a.Length; i++) a[i] = (float)(random.NextDouble() * 2.0 - 1.0);
        }
    }
}
