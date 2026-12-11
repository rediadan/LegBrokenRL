using UnityEngine;
using CrawlerGaitWideResearch;

namespace CrawlerLong2Research
{
    /// <summary>
    /// The existing agent publishes action-dependent strengths to slerpDrive.
    /// PhysX ignores SLERP when any angular axis is locked, as in this rig.
    /// Copy the same force settings to the X/YZ drives, without changing the
    /// old agent, observations, action contract, or previously trained scenes.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    [RequireComponent(typeof(GaitCrawlerAgent))]
    public sealed class Long2JointDriveBridge : MonoBehaviour
    {
        private GaitCrawlerAgent agent;
        private ConfigurableJoint[] joints;

        private void Awake()
        {
            agent = GetComponent<GaitCrawlerAgent>();
            joints = new ConfigurableJoint[12];
            for (int i = 0; i < 4; i++)
            {
                joints[i] = agent.Upper[i].GetComponent<ConfigurableJoint>();
                joints[4 + i] = agent.Lower[i].GetComponent<ConfigurableJoint>();
                joints[8 + i] = agent.Distal[i].GetComponent<ConfigurableJoint>();
            }
            foreach (var joint in joints)
            {
                if (joint == null) throw new System.InvalidOperationException("Long2 joint missing.");
                joint.rotationDriveMode = RotationDriveMode.XYAndZ;
            }
        }

        private void FixedUpdate()
        {
            foreach (var joint in joints)
            {
                JointDrive drive = joint.slerpDrive;
                joint.angularXDrive = drive;
                joint.angularYZDrive = drive;
            }
        }
    }
}
