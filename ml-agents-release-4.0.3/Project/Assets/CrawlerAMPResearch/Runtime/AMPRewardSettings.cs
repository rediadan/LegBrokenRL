using UnityEngine;

namespace CrawlerAMPResearch
{
    /// <summary>
    /// Trainer reads this value from the saved AMP scene before starting.
    /// Save the scene after editing; changes during Play are not exported.
    /// Task rewards remain on CrawlerWalkReward on the same RewardObject.
    /// </summary>
    public sealed class AMPRewardSettings : MonoBehaviour
    {
        [Header("Adversarial motion style reward")]
        [Tooltip("Save the scene before starting Python. The trainer reads this strength from RewardObject.")]
        [Range(0f, 1f)] public float MotionStyleStrength = 0.02f;
    }
}
