using UnityEngine;

namespace CrawlerPhysicalGaitResearch
{
    // Place on the same RewardObject as CrawlerWalkReward.
    public sealed class SecondLinkPenaltySettings : MonoBehaviour
    {
        [Tooltip("Positive penalty per simulation second for each second leg segment touching this arena's ground or steps. Set to 0 to disable the penalty.")]
        [Min(0f)] public float PenaltyPerSecondPerLeg = 0.05f;
    }
}
