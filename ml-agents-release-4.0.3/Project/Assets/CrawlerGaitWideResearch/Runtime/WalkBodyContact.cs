using UnityEngine;

namespace CrawlerGaitWideResearch
{
    public sealed class WalkBodyContact : MonoBehaviour
    {
        public GaitCrawlerAgent Agent;
        private void OnCollisionEnter(Collision collision)
        {
            if (Agent == null || collision == null || collision.collider == null) return;
            var ground = collision.collider.GetComponentInParent<WalkGround>();
            if (ground != null && ground.Arena == Agent.Arena) Agent.MarkBodyGrounded();
        }
    }
}
