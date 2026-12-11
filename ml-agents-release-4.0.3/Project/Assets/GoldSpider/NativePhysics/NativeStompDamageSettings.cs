using UnityEngine;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class NativeStompDamageSettings : MonoBehaviour
    {
        [Min(.05f)] public float earliestBreakSeconds = .40f;
        [Min(0f)] public float extraBreakDelaySeconds = .25f;
        [Min(.01f)] public float impulsePerKilogram = .16f;
        [Min(.02f)] public float targetTravelRadius = .18f;
        [Min(.01f)] public float targetMaxSpeed = .12f;
        [Min(0f)] public float regainBalanceBonus = .35f;

        public const int LastLesson = 3;
        public const int EpisodesPerReview = 128;
        int windowEpisodes, windowHits;
        public int CurriculumLesson { get; private set; }

        public void RecordCurriculumEpisode(int lesson, bool hit)
        {
            if (lesson != CurriculumLesson || lesson == LastLesson) return;
            windowEpisodes++;
            if (hit) windowHits++;
            if (windowEpisodes < EpisodesPerReview) return;
            float hitRate = (float)windowHits / windowEpisodes;
            if (hitRate >= (lesson == 2 ? .35f : .40f))
            {
                CurriculumLesson++;
                Debug.Log($"Gold Spider curriculum advanced to lesson {CurriculumLesson} at hit rate {hitRate:P1}.");
            }
            windowEpisodes = windowHits = 0;
        }
    }
}
