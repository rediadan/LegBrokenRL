using System.Collections.Generic;
using UnityEngine;

namespace CrawlerGaitWideResearch
{
    public sealed class WalkFoot : MonoBehaviour
    {
        public WalkArena Arena;
        public int LegIndex;
        private readonly HashSet<int> contacts = new HashSet<int>();
        public bool Grounded { get { return contacts.Count > 0; } }
        public void ResetContacts() { contacts.Clear(); }
        private void OnCollisionEnter(Collision collision) { Add(collision); }
        private void OnCollisionStay(Collision collision) { Add(collision); }
        private void OnCollisionExit(Collision collision)
        {
            if (collision != null && collision.collider != null) contacts.Remove(collision.collider.GetInstanceID());
        }
        private void Add(Collision collision)
        {
            if (collision == null || collision.collider == null) return;
            var ground = collision.collider.GetComponentInParent<WalkGround>();
            if (ground != null && ground.Arena == Arena) contacts.Add(collision.collider.GetInstanceID());
        }
    }
}
