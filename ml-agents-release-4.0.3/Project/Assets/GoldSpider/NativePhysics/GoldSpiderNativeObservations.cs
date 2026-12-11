using System;
using UnityEngine;

namespace GoldSpider
{
    /// <summary>Observations in the channel order consumed by the existing stomp PPO.</summary>
    public sealed class GoldSpiderNativeObservations
    {
        public const int Size = 431;
        const int GaitSize = 393;
        const int FootCount = 6;
        const float TerrainPitch = .3f;
        readonly double[] gait = new double[GaitSize];
        readonly float[] values = new float[Size];

        // The first 393 channels use the published browser-t18/policy/policy.json running moments.
        // The project added its last 38 task channels AFTER that normalization.
        [Serializable]
        sealed class GaitMoments
        {
            public double[] mean = null, variance = null;
            [NonSerialized] public double[] inverseStd;
        }

        static GaitMoments moments;
        static GaitMoments LoadMoments()
        {
            if (moments != null) return moments;
            var asset = Resources.Load<TextAsset>("GoldSpiderNative/ObservationRms");
            if (!asset) throw new InvalidOperationException("Missing Gold Spider observation running moments.");
            var result = JsonUtility.FromJson<GaitMoments>(asset.text);
            if (result?.mean?.Length != GaitSize || result.variance?.Length != GaitSize)
                throw new InvalidOperationException("Invalid dimensions in Gold Spider observation running moments.");
            result.inverseStd = new double[GaitSize];
            for (int i = 0; i < GaitSize; i++)
                result.inverseStd[i] = 1.0 / Math.Sqrt(result.variance[i] + 1e-8);
            return moments = result;
        }

        void WriteRelative(int index, Vector3 point, Vector3 center, Vector3 forward, Vector3 left)
        {
            Vector3 delta = point - center;
            values[index] = Vector3.Dot(delta, forward);
            values[index + 1] = Vector3.Dot(delta, left);
            values[index + 2] = delta.y;
        }

        // Original XYZ is forward, left, up. Unity's corresponding axes are X, Z, Y.
        void WriteXzy(int index, Vector3 vector)
        {
            gait[index] = vector.x;
            gait[index + 1] = vector.z;
            gait[index + 2] = vector.y;
        }

        public float[] Read(GoldSpiderNativeRig rig, Vector3 targetWorld,
            float heightRatio, bool stanceReady, int hitLeg, int supportMask, Vector3 targetVelocity = default)
        {
            var torso = rig.Torso;
            var body = torso.transform;
            Vector3 center = body.position;
            Quaternion worldToBody = Quaternion.Inverse(body.rotation);
            Vector3 forward = Vector3.ProjectOnPlane(body.right, Vector3.up).normalized;
            if (forward.sqrMagnitude < .5f) forward = rig.transform.right;
            Vector3 left = Vector3.Cross(forward, Vector3.up);

            WriteXzy(0, worldToBody * Vector3.down);
            WriteXzy(3, worldToBody * torso.GetPointVelocity(center));
            // Angular velocity is axial, so swapping Y and Z also changes its sign.
            WriteXzy(6, (worldToBody * torso.angularVelocity) * -.25f);
            for (int i = 0; i < 36; i++)
            {
                gait[9 + i] = rig.JointPosition(i);
                gait[45 + i] = .05 * rig.JointVelocity(i);
            }
            for (int i = 0; i < 24; i++) gait[81 + i] = rig.NormalizedTarget(i);

            // Original loop is forward-major, left-minor, starting at (-2.1, -2.1) metres.
            int index = 105;
            for (int a = -7; a <= 9; a++)
            {
                Vector3 row = center + forward * (a * TerrainPitch);
                for (int b = -7; b <= 7; b++)
                {
                    float groundHeight = rig.GroundHeight(row + left * (b * TerrainPitch));
                    gait[index++] = Mathf.Clamp(center.y - groundHeight - .6f, -1.5f, 1.5f);
                }
            }
            gait[360] = .45; // Gait command is retained in the stationary stomp observation.
            Vector3 directionInArena = rig.transform.InverseTransformDirection(forward);
            float yaw = Mathf.Atan2(directionInArena.z, directionInArena.x);
            float lateralPosition = rig.transform.InverseTransformPoint(center).z;
            float courseYaw = Mathf.Clamp(Mathf.Atan2(-lateralPosition, 6f), -.35f, .35f);
            gait[361] = Mathf.Sin(yaw - courseYaw);
            gait[362] = Mathf.Cos(yaw - courseYaw);
            index = 363;
            for (int leg = 0; leg < FootCount; leg++)
            {
                Vector3 pad = rig.PadPosition(leg);
                float sole = pad.y - rig.PadRadius(leg);
                gait[index++] = Clearance(rig, sole, pad);
                gait[index++] = Clearance(rig, sole, pad + forward * .1f);
                gait[index++] = Clearance(rig, sole, pad - forward * .1f);
                gait[index++] = Clearance(rig, sole, pad + left * .1f);
                gait[index++] = Clearance(rig, sole, pad - left * .1f);
                WriteRelative(396 + 3 * leg, rig.HasLeg(leg) ? pad : center, center, forward, left);
                values[414 + leg] = rig.HasLeg(leg) ? 1f : 0f;
                values[422 + leg] = (supportMask & (1 << leg)) != 0 ? 1f : 0f;
            }
            WriteRelative(393, targetWorld, center, forward, left);
            values[420] = hitLeg < 0 ? 1f : 0f;
            values[421] = heightRatio;
            values[428] = stanceReady ? 1f : 0f;
            values[429] = Vector3.Dot(targetVelocity, forward);
            values[430] = Vector3.Dot(targetVelocity, left);

            var rms = LoadMoments();
            for (int i = 0; i < GaitSize; i++)
                values[i] = Mathf.Clamp((float)((gait[i] - rms.mean[i]) * rms.inverseStd[i]), -10f, 10f);
            if (rig.MissingLeg >= 0)
            {
                for (int i = 0; i < 36; i++)
                    if (!rig.HasJoint(i)) values[9+i] = values[45+i] = 0f;
                for (int i = 0; i < 24; i++)
                    if (!rig.HasMotor(i)) values[81+i] = 0f;
                Array.Clear(values, 363 + 5 * rig.MissingLeg, 5);
            }
            return values;
        }

        static float Clearance(GoldSpiderNativeRig rig, float sole, Vector3 sample) =>
            Mathf.Clamp(sole - rig.GroundHeight(sample), -1f, 1f);
    }
}
