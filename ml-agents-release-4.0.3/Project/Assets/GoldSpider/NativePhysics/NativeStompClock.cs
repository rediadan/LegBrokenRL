using UnityEngine;

namespace GoldSpider
{
    [DefaultExecutionOrder(-11000)]
    public sealed class NativeStompClock : MonoBehaviour
    {
        public const int DecisionsPerSecond = 30;
        public const int PhysicsStepsPerDecision = 16;
        float oldStep;
        void Awake()
        {
            oldStep = Time.fixedDeltaTime;
            Time.fixedDeltaTime = 1f / (DecisionsPerSecond * PhysicsStepsPerDecision);
        }

        void OnDestroy() => Time.fixedDeltaTime = oldStep;
    }
}
