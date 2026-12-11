using System;
using UnityEngine;

namespace GoldSpider
{
    /// <summary>
    /// Procedural in-place body turning and leg-repositioning kinematics built directly
    /// from GoldSpider/NativeRig.json. Supports both 6-leg intact tripod turning and
    /// 5-leg damaged pentapod turning with static support-polygon stability checks.
    /// Outputs exact 25-link poses, 36 joint angles, 24 motor targets, and 6 foot states
    /// for both visual preview and TurnBrain motion-imitation rewards.
    /// </summary>
    public sealed class GoldSpiderProceduralTurn
    {
        [Serializable] sealed class BodyData
        {
            public string name;
            public int parent;
            public Vector3 local, initialPos;
            public Quaternion rotation, initialRot;
        }
        [Serializable] sealed class JointData
        {
            public string name;
            public int link, motor;
            public Vector3 axis, anchor;
            public float low, high, initial, hold;
        }
        [Serializable] sealed class ShapeData
        {
            public int body, pad;
            public Vector3 local, size;
        }
        [Serializable] sealed class TerrainGrid
        {
            public int nx, ny;
            public float x0, z0, pitch;
            public float[] heights;
            public float Top(int x, int z) => x >= 0 && z >= 0 && x < nx && z < ny ? heights[z * nx + x] : 0f;
        }
        [Serializable] sealed class RigData
        {
            public BodyData[] bodies;
            public JointData[] joints;
            public ShapeData[] shapes;
            public TerrainGrid terrain;
        }

        const int Legs = 6;
        const int Bodies = 25;
        const int Joints = 36;
        const int Motors = 24;

        static RigData source;
        static Vector3[] padLocalOnFoot;
        static float[] padRadii;
        static int[] footBodyIndex;
        static int[,] legJoints;   // [leg, 0..5]
        static int[,] legMotors;   // [leg, 0..3] -> joint index (yaw, pitch, knee, ankle_pitch)

        readonly float[] jointAngles = new float[Joints];
        readonly float[] motorAngles = new float[Motors];
        readonly float[] normalizedMotors = new float[Motors];
        readonly Vector3[] bodyPos = new Vector3[Bodies];
        readonly Quaternion[] bodyRot = new Quaternion[Bodies];
        readonly Vector3[] homeLocal = new Vector3[Legs];
        readonly Vector3[] plantedWorld = new Vector3[Legs];
        readonly Vector3[] stepStartWorld = new Vector3[Legs];
        readonly Vector3[] stepTargetWorld = new Vector3[Legs];
        readonly Vector3[] footTargets = new Vector3[Legs];
        readonly Vector3[] footPos = new Vector3[Legs];
        readonly Vector3[] footVel = new Vector3[Legs];
        readonly bool[] stepping = new bool[Legs];
        readonly float[] stepPhase = new float[Legs];
        readonly float[] ikError = new float[Legs];
        readonly Vector2[] hullWork = new Vector2[Legs];

        Vector3 arenaOrigin;
        Vector3 torsoPos;
        Quaternion torsoBaseRot;
        float torsoYawRad;
        int missingLeg = -1;
        int preferredTripod = 0;

        // Tunable procedural turning parameters (kept safely inside ±0.65 rad hip yaw limit).
        public float TriggerAngleDeg { get; set; } = 12f;
        public float SyncAngleDeg { get; set; } = 4f;
        public float LeadAngleDeg { get; set; } = 11f;
        public float StepDuration { get; set; } = 0.28f;
        public float StepHeight { get; set; } = 0.22f;
        public float SupportMarginMetres { get; set; } = 0.08f;

        public string[] BodyNames { get; private set; }
        public Vector3[] BodyPositions => bodyPos;
        public Quaternion[] BodyRotations => bodyRot;
        public float[] JointAngles => jointAngles;
        public float[] MotorAngles => motorAngles;
        public float[] NormalizedMotorTargets => normalizedMotors;
        public Vector3[] FootTargets => footTargets;
        public Vector3[] FootPositions => footPos;
        public Vector3[] FootVelocities => footVel;
        public Vector3[] StepTargetPositions => stepTargetWorld;
        public bool[] IsStepping => stepping;
        public float[] StepProgress => stepPhase;
        public float[] LastIkErrors => ikError;
        public Vector3 TorsoPosition => torsoPos;
        public Quaternion TorsoRotation => Quaternion.AngleAxis(torsoYawRad * Mathf.Rad2Deg, Vector3.up) * torsoBaseRot;
        public float TorsoYawRad => torsoYawRad;
        public float TorsoYawDeg => torsoYawRad * Mathf.Rad2Deg;
        public int MissingLeg => missingLeg;
        public int SupportMask { get; private set; }
        public int SupportCount { get; private set; }
        public bool HasLeg(int leg) => leg >= 0 && leg < Legs && leg != missingLeg;

        static void EnsureLoaded()
        {
            if (source != null) return;
            var asset = Resources.Load<TextAsset>("GoldSpider/NativeRig");
            if (!asset) throw new InvalidOperationException("Missing Resources/GoldSpider/NativeRig.");
            source = JsonUtility.FromJson<RigData>(asset.text);
            if (source?.bodies?.Length != Bodies || source.joints?.Length != Joints)
                throw new InvalidOperationException("Unexpected NativeRig.json structure.");

            padLocalOnFoot = new Vector3[Legs];
            padRadii = new float[Legs];
            footBodyIndex = new int[Legs];
            foreach (var s in source.shapes)
            {
                if (s.pad >= 0 && s.pad < Legs)
                {
                    footBodyIndex[s.pad] = s.body;
                    padLocalOnFoot[s.pad] = s.local;
                    padRadii[s.pad] = s.size.x;
                }
            }

            legJoints = new int[Legs, 6];
            legMotors = new int[Legs, 4];
            for (int leg = 0; leg < Legs; leg++)
            {
                int baseJoint = leg * 6;
                for (int k = 0; k < 6; k++) legJoints[leg, k] = baseJoint + k;
                // Each leg has 4 motorized joints: yaw (0), pitch (1), knee (2), ankle_pitch (4).
                legMotors[leg, 0] = baseJoint + 0;
                legMotors[leg, 1] = baseJoint + 1;
                legMotors[leg, 2] = baseJoint + 2;
                legMotors[leg, 3] = baseJoint + 4;
            }
        }

        public GoldSpiderProceduralTurn()
        {
            EnsureLoaded();
            BodyNames = new string[Bodies];
            for (int i = 0; i < Bodies; i++) BodyNames[i] = source.bodies[i].name;
            Reset(Vector3.zero, 0f, -1);
        }

        public float GroundHeight(Vector3 worldPos)
        {
            var p = worldPos - arenaOrigin;
            var g = source.terrain;
            float h = g.Top(
                Mathf.FloorToInt((p.x - g.x0) / g.pitch + 0.5f),
                Mathf.FloorToInt((g.z0 - p.z) / g.pitch + 0.5f));
            return arenaOrigin.y + h;
        }

        public void Reset(Vector3 origin, float initialYawRad = 0f, int brokenLeg = -1)
        {
            if (brokenLeg < -1 || brokenLeg >= Legs) throw new ArgumentOutOfRangeException(nameof(brokenLeg));
            arenaOrigin = origin;
            missingLeg = brokenLeg;
            torsoYawRad = initialYawRad;
            torsoPos = origin + source.bodies[0].initialPos;
            torsoBaseRot = Quaternion.identity;
            preferredTripod = 0;

            for (int j = 0; j < Joints; j++) jointAngles[j] = source.joints[j].initial;

            // Compute exact resting foot offsets in torso-local frame at initial pose.
            ComputeForwardKinematics(Vector3.zero, Quaternion.identity);
            for (int leg = 0; leg < Legs; leg++)
            {
                homeLocal[leg] = footPos[leg];
                stepping[leg] = false;
                stepPhase[leg] = 0f;
                footVel[leg] = Vector3.zero;
                ikError[leg] = 0f;
            }

            // Place initial planted feet on the terrain at the requested initial yaw.
            Quaternion yawRot = Quaternion.AngleAxis(torsoYawRad * Mathf.Rad2Deg, Vector3.up);
            for (int leg = 0; leg < Legs; leg++)
            {
                Vector3 w = torsoPos + yawRot * homeLocal[leg];
                w.y = GroundHeight(w) + padRadii[leg];
                plantedWorld[leg] = stepStartWorld[leg] = stepTargetWorld[leg] = footTargets[leg] = w;
            }

            SolveAllLegsIK();
            ComputeForwardKinematics(torsoPos, TorsoRotation);
            UpdateSupportStats();
        }

        /// <summary>
        /// Switches to 5-leg pentapod turning mid-episode without resetting the surviving legs.
        /// </summary>
        public void NotifyLegBroken(int brokenLeg)
        {
            if (brokenLeg < 0 || brokenLeg >= Legs) throw new ArgumentOutOfRangeException(nameof(brokenLeg));
            missingLeg = brokenLeg;
            stepping[brokenLeg] = false;
            stepPhase[brokenLeg] = 0f;
            footVel[brokenLeg] = Vector3.zero;
            UpdateSupportStats();
        }

        /// <summary>
        /// Keeps the procedural reference horizontally centered on the live PhysX torso while
        /// preserving planted foot world offsets relative to the torso.
        /// </summary>
        public void SyncTorsoHorizontal(Vector3 liveTorsoWorld)
        {
            Vector3 delta = new Vector3(liveTorsoWorld.x - torsoPos.x, 0f, liveTorsoWorld.z - torsoPos.z);
            if (delta.sqrMagnitude < 1e-10f) return;
            torsoPos += delta;
            for (int leg = 0; leg < Legs; leg++)
            {
                plantedWorld[leg] += delta;
                stepStartWorld[leg] += delta;
                stepTargetWorld[leg] += delta;
                footTargets[leg] += delta;
                footPos[leg] += delta;
            }
        }

        /// <summary>
        /// Returns foot position in the procedural torso frame (forward=+X, left=-Z, up=+Y),
        /// matching GoldSpiderNativeObservations' torso-relative coordinate convention.
        /// </summary>
        public Vector3 FootInTorsoFrame(int leg)
        {
            Vector3 d = footPos[leg] - torsoPos;
            Vector3 fwd = TorsoRotation * Vector3.right;
            Vector3 left = Vector3.Cross(fwd, Vector3.up);
            return new Vector3(Vector3.Dot(d, fwd), Vector3.Dot(d, left), d.y);
        }

        public static int MotorJointIndex(int leg, int localMotor) => legMotors[leg, localMotor];

        public void Step(float dt, float yawRateRadPerSec)
        {
            if (dt <= 0f) return;
            Vector3[] prevFootPos = new Vector3[Legs];
            Array.Copy(footPos, prevFootPos, Legs);

            // 1. Advance torso yaw smoothly in place.
            torsoYawRad += yawRateRadPerSec * dt;
            Quaternion yawRot = Quaternion.AngleAxis(torsoYawRad * Mathf.Rad2Deg, Vector3.up);

            // 2. Advance active swing steps.
            for (int leg = 0; leg < Legs; leg++)
            {
                if (!HasLeg(leg) || !stepping[leg]) continue;
                stepPhase[leg] += dt / Mathf.Max(0.05f, StepDuration);
                if (stepPhase[leg] >= 1f)
                {
                    stepPhase[leg] = 0f;
                    stepping[leg] = false;
                    plantedWorld[leg] = stepTargetWorld[leg];
                }
            }

            // 3. Evaluate foot repositioning triggers for planted legs.
            if (Mathf.Abs(yawRateRadPerSec) > 1e-4f)
            {
                if (missingLeg < 0) TriggerTripodSteps(yawRot, yawRateRadPerSec);
                else TriggerPentapodSteps(yawRot, yawRateRadPerSec);
            }

            // 4. Compute instantaneous 3D foot targets (pinned in stance, smooth arc in swing).
            for (int leg = 0; leg < Legs; leg++)
            {
                if (!HasLeg(leg)) continue;
                if (!stepping[leg])
                {
                    footTargets[leg] = plantedWorld[leg];
                }
                else
                {
                    float s = Mathf.Clamp01(stepPhase[leg]);
                    float smooth = s * s * (3f - 2f * s);
                    Vector3 p = Vector3.Lerp(stepStartWorld[leg], stepTargetWorld[leg], smooth);
                    float ground = GroundHeight(p);
                    float lift = StepHeight * Mathf.Sin(Mathf.PI * s);
                    p.y = Mathf.Max(p.y, ground + padRadii[leg]) + lift;
                    footTargets[leg] = p;
                }
            }

            // 5. Solve IK for all surviving legs and update full 25-body transforms & velocities.
            SolveAllLegsIK();
            ComputeForwardKinematics(torsoPos, TorsoRotation);
            for (int leg = 0; leg < Legs; leg++)
                footVel[leg] = HasLeg(leg) ? (footPos[leg] - prevFootPos[leg]) / dt : Vector3.zero;
            UpdateSupportStats();
        }

        float AngularLagDeg(int leg, Quaternion yawRot)
        {
            Vector3 homeW = torsoPos + yawRot * homeLocal[leg];
            Vector2 a = new Vector2(plantedWorld[leg].x - torsoPos.x, plantedWorld[leg].z - torsoPos.z);
            Vector2 b = new Vector2(homeW.x - torsoPos.x, homeW.z - torsoPos.z);
            if (a.sqrMagnitude < 1e-6f || b.sqrMagnitude < 1e-6f) return 0f;
            return Vector2.Angle(a, b);
        }

        Vector3 ComputeLeadLandingWorld(int leg, float yawRateRadPerSec)
        {
            float predictedYaw = torsoYawRad + yawRateRadPerSec * StepDuration;
            float lead = Mathf.Sign(yawRateRadPerSec) * LeadAngleDeg * Mathf.Deg2Rad;
            Quaternion landingRot = Quaternion.AngleAxis((predictedYaw + lead) * Mathf.Rad2Deg, Vector3.up);
            Vector3 target = torsoPos + landingRot * homeLocal[leg];
            target.y = GroundHeight(target) + padRadii[leg];
            return target;
        }

        void StartStep(int leg, float yawRateRadPerSec)
        {
            stepping[leg] = true;
            stepPhase[leg] = 0f;
            stepStartWorld[leg] = plantedWorld[leg];
            stepTargetWorld[leg] = ComputeLeadLandingWorld(leg, yawRateRadPerSec);
        }

        void TriggerTripodSteps(Quaternion yawRot, float yawRateRadPerSec)
        {
            bool groupAStepping = stepping[0] || stepping[2] || stepping[4];
            bool groupBStepping = stepping[1] || stepping[3] || stepping[5];
            if (groupAStepping && groupBStepping) return;

            // Check if the currently active tripod group has a late leg to sync, or if idle, pick the group with max lag.
            if (!groupAStepping && !groupBStepping)
            {
                float maxA = Mathf.Max(AngularLagDeg(0, yawRot), Mathf.Max(AngularLagDeg(2, yawRot), AngularLagDeg(4, yawRot)));
                float maxB = Mathf.Max(AngularLagDeg(1, yawRot), Mathf.Max(AngularLagDeg(3, yawRot), AngularLagDeg(5, yawRot)));
                int group = -1;
                if (maxA >= TriggerAngleDeg && maxB >= TriggerAngleDeg)
                    group = preferredTripod;
                else if (maxA >= TriggerAngleDeg)
                    group = 0;
                else if (maxB >= TriggerAngleDeg)
                    group = 1;

                if (group >= 0)
                {
                    for (int leg = group; leg < Legs; leg += 2)
                        if (AngularLagDeg(leg, yawRot) >= SyncAngleDeg)
                            StartStep(leg, yawRateRadPerSec);
                    preferredTripod = 1 - group;
                }
            }
        }

        void TriggerPentapodSteps(Quaternion yawRot, float yawRateRadPerSec)
        {
            // Keep at least 3 surviving legs planted (max 2 stepping) and ensure planted legs
            // form a stable support polygon enclosing the torso with safety margin.
            while (CountStepping() < 2)
            {
                int bestLeg = -1;
                float bestLag = TriggerAngleDeg;
                for (int leg = 0; leg < Legs; leg++)
                {
                    if (!HasLeg(leg) || stepping[leg]) continue;
                    if (!CanSafelyLiftInPentapod(leg)) continue;
                    float lag = AngularLagDeg(leg, yawRot);
                    if (lag >= bestLag)
                    {
                        bestLag = lag;
                        bestLeg = leg;
                    }
                }
                if (bestLeg < 0) break;
                StartStep(bestLeg, yawRateRadPerSec);
            }
        }

        int CountStepping()
        {
            int c = 0;
            for (int i = 0; i < Legs; i++) if (HasLeg(i) && stepping[i]) c++;
            return c;
        }

        bool CanSafelyLiftInPentapod(int candidate)
        {
            int prev = (candidate + Legs - 1) % Legs;
            int next = (candidate + 1) % Legs;
            if ((HasLeg(prev) && stepping[prev]) || (HasLeg(next) && stepping[next])) return false;

            // Collect remaining planted feet in torso-centered XZ.
            int count = 0;
            for (int i = 0; i < Legs; i++)
            {
                if (!HasLeg(i) || i == candidate || stepping[i]) continue;
                hullWork[count++] = new Vector2(plantedWorld[i].x - torsoPos.x, plantedWorld[i].z - torsoPos.z);
            }
            if (count < 3) return false;
            return OriginInsidePolygonWithMargin(hullWork, count, SupportMarginMetres);
        }

        static bool OriginInsidePolygonWithMargin(Vector2[] pts, int n, float margin)
        {
            // Points are already ordered around the spider (leg 0..5 are CCW in XZ).
            // Sort explicitly by angle just in case of large foot displacements.
            for (int i = 1; i < n; i++)
            {
                Vector2 key = pts[i];
                float keyAng = Mathf.Atan2(key.y, key.x);
                int j = i - 1;
                while (j >= 0 && Mathf.Atan2(pts[j].y, pts[j].x) > keyAng)
                {
                    pts[j + 1] = pts[j];
                    j--;
                }
                pts[j + 1] = key;
            }
            // For CCW-ordered vertices, origin is strictly inside with margin if signed distance to every edge >= margin.
            for (int i = 0; i < n; i++)
            {
                Vector2 a = pts[i];
                Vector2 b = pts[(i + 1) % n];
                Vector2 e = b - a;
                float len = e.magnitude;
                if (len < 1e-5f) return false;
                // Left-hand normal pointing inward for CCW polygon: (-e.y, e.x) / len; dot with (0 - a) = (a.x*e.y - a.y*e.x)/len?
                // Cross(e, -a) = e.x * (-a.y) - e.y * (-a.x) = a.x * e.y - a.y * e.x
                float signedDist = (a.x * e.y - a.y * e.x) / len;
                if (signedDist < margin) return false;
            }
            return true;
        }

        void SolveAllLegsIK()
        {
            Quaternion tRot = TorsoRotation;
            Quaternion invTRot = Quaternion.Inverse(tRot);
            for (int leg = 0; leg < Legs; leg++)
            {
                if (!HasLeg(leg)) continue;
                Vector3 targetLocal = invTRot * (footTargets[leg] - torsoPos);
                SolveLegIK(leg, targetLocal);
            }
            for (int j = 0; j < Joints; j++)
            {
                int m = source.joints[j].motor;
                if (m >= 0)
                {
                    motorAngles[m] = jointAngles[j];
                    var cfg = source.joints[j];
                    normalizedMotors[m] = 2f * (jointAngles[j] - cfg.low) / (cfg.high - cfg.low) - 1f;
                }
            }
        }

        void SolveLegIK(int leg, Vector3 targetInTorso)
        {
            // Damped Least Squares on the 4 motorized joints (yaw, pitch, knee, ankle_pitch)
            // with gentle posture regularization toward hold angles so the spider silhouette stays natural.
            const float lambda = 0.04f;
            const float eps = 1e-4f;
            const float nullGain = 0.03f;
            int[] jIdx = { legMotors[leg, 0], legMotors[leg, 1], legMotors[leg, 2], legMotors[leg, 3] };

            float[] J0 = new float[4], J1 = new float[4], J2 = new float[4];

            for (int iter = 0; iter < 16; iter++)
            {
                Vector3 p = ComputeLegPadInTorso(leg);
                Vector3 err = targetInTorso - p;
                if (err.sqrMagnitude < 1e-7f) break;

                // Numerical 3x4 Jacobian on exact FK (fast: 4 evaluations per leg).
                for (int k = 0; k < 4; k++)
                {
                    int ji = jIdx[k];
                    float orig = jointAngles[ji];
                    jointAngles[ji] = orig + eps;
                    Vector3 dp = (ComputeLegPadInTorso(leg) - p) / eps;
                    jointAngles[ji] = orig;
                    J0[k] = dp.x; J1[k] = dp.y; J2[k] = dp.z;
                }

                // Compute A = J * J^T + lambda^2 * I (symmetric 3x3)
                float a00 = lambda * lambda, a01 = 0f, a02 = 0f;
                float a11 = lambda * lambda, a12 = 0f, a22 = lambda * lambda;
                for (int k = 0; k < 4; k++)
                {
                    a00 += J0[k] * J0[k]; a01 += J0[k] * J1[k]; a02 += J0[k] * J2[k];
                    a11 += J1[k] * J1[k]; a12 += J1[k] * J2[k]; a22 += J2[k] * J2[k];
                }

                Vector3 y = Solve3x3(a00, a01, a02, a11, a12, a22, err);

                // Apply dq = J^T * y + subtle pull toward hold pose on knee/ankle to preserve high-knee posture.
                for (int k = 0; k < 4; k++)
                {
                    int ji = jIdx[k];
                    var cfg = source.joints[ji];
                    float dq = J0[k] * y.x + J1[k] * y.y + J2[k] * y.z;
                    if (k >= 1) dq += nullGain * (cfg.hold - jointAngles[ji]);
                    jointAngles[ji] = Mathf.Clamp(jointAngles[ji] + Mathf.Clamp(dq, -0.25f, 0.25f), cfg.low, cfg.high);
                }
            }

            ikError[leg] = (targetInTorso - ComputeLegPadInTorso(leg)).magnitude;
        }

        static Vector3 Solve3x3(float a00, float a01, float a02, float a11, float a12, float a22, Vector3 b)
        {
            float c00 = a11 * a22 - a12 * a12;
            float c01 = -(a01 * a22 - a12 * a02);
            float c02 = a01 * a12 - a11 * a02;
            float c11 = a00 * a22 - a02 * a02;
            float c12 = -(a00 * a12 - a01 * a02);
            float c22 = a00 * a11 - a01 * a01;
            float det = a00 * c00 + a01 * c01 + a02 * c02;
            if (Mathf.Abs(det) < 1e-10f) return Vector3.zero;
            float inv = 1f / det;
            return new Vector3(
                (c00 * b.x + c01 * b.y + c02 * b.z) * inv,
                (c01 * b.x + c11 * b.y + c12 * b.z) * inv,
                (c02 * b.x + c12 * b.y + c22 * b.z) * inv);
        }

        Vector3 ComputeLegPadInTorso(int leg)
        {
            // Chain: body(0) -> hip(1+4*leg) -> upper(2+4*leg) -> lower(3+4*leg) -> foot(4+4*leg) -> pad
            Vector3 p = Vector3.zero;
            Quaternion q = Quaternion.identity;
            int baseBody = 1 + leg * 4;
            int baseJoint = leg * 6;

            // Hip (joint 0)
            p += q * source.bodies[baseBody].local;
            q *= source.bodies[baseBody].rotation * Quaternion.AngleAxis(jointAngles[baseJoint] * Mathf.Rad2Deg, source.joints[baseJoint].axis);

            // Upper (joint 1)
            p += q * source.bodies[baseBody + 1].local;
            q *= source.bodies[baseBody + 1].rotation * Quaternion.AngleAxis(jointAngles[baseJoint + 1] * Mathf.Rad2Deg, source.joints[baseJoint + 1].axis);

            // Lower (joint 2)
            p += q * source.bodies[baseBody + 2].local;
            q *= source.bodies[baseBody + 2].rotation * Quaternion.AngleAxis(jointAngles[baseJoint + 2] * Mathf.Rad2Deg, source.joints[baseJoint + 2].axis);

            // Foot (serial 3 co-located ankle hinges: joints 3, 4, 5)
            p += q * source.bodies[baseBody + 3].local;
            q *= source.bodies[baseBody + 3].rotation;
            for (int k = 3; k <= 5; k++)
                q *= Quaternion.AngleAxis(jointAngles[baseJoint + k] * Mathf.Rad2Deg, source.joints[baseJoint + k].axis);

            return p + q * padLocalOnFoot[leg];
        }

        void ComputeForwardKinematics(Vector3 rootPos, Quaternion rootRot)
        {
            bodyPos[0] = rootPos;
            bodyRot[0] = rootRot;

            for (int leg = 0; leg < Legs; leg++)
            {
                Vector3 p = rootPos;
                Quaternion q = rootRot;
                int baseBody = 1 + leg * 4;
                int baseJoint = leg * 6;

                // Hip
                p += q * source.bodies[baseBody].local;
                q *= source.bodies[baseBody].rotation * Quaternion.AngleAxis(jointAngles[baseJoint] * Mathf.Rad2Deg, source.joints[baseJoint].axis);
                bodyPos[baseBody] = p; bodyRot[baseBody] = q;

                // Upper
                p += q * source.bodies[baseBody + 1].local;
                q *= source.bodies[baseBody + 1].rotation * Quaternion.AngleAxis(jointAngles[baseJoint + 1] * Mathf.Rad2Deg, source.joints[baseJoint + 1].axis);
                bodyPos[baseBody + 1] = p; bodyRot[baseBody + 1] = q;

                // Lower
                p += q * source.bodies[baseBody + 2].local;
                q *= source.bodies[baseBody + 2].rotation * Quaternion.AngleAxis(jointAngles[baseJoint + 2] * Mathf.Rad2Deg, source.joints[baseJoint + 2].axis);
                bodyPos[baseBody + 2] = p; bodyRot[baseBody + 2] = q;

                // Foot (3 serial ankle hinges)
                p += q * source.bodies[baseBody + 3].local;
                q *= source.bodies[baseBody + 3].rotation;
                for (int k = 3; k <= 5; k++)
                    q *= Quaternion.AngleAxis(jointAngles[baseJoint + k] * Mathf.Rad2Deg, source.joints[baseJoint + k].axis);
                bodyPos[baseBody + 3] = p; bodyRot[baseBody + 3] = q;

                footPos[leg] = p + q * padLocalOnFoot[leg];
            }
        }

        void UpdateSupportStats()
        {
            int mask = 0, count = 0;
            for (int i = 0; i < Legs; i++)
            {
                if (HasLeg(i) && !stepping[i])
                {
                    mask |= 1 << i;
                    count++;
                }
            }
            SupportMask = mask;
            SupportCount = count;
        }
    }
}
