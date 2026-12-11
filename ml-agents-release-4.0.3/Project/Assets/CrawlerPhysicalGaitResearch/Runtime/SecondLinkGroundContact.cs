using System.Collections.Generic;
using CrawlerGaitWideResearch;
using UnityEngine;

namespace CrawlerPhysicalGaitResearch
{
    // One sensor is attached to the physical collider of each second segment (Lower).
    public sealed class SecondLinkGroundContact : MonoBehaviour
    {
        public GaitCrawlerAgent Agent;
        public int LegIndex;
        private readonly HashSet<int> contacts = new HashSet<int>();
        public bool Grounded { get { return contacts.Count > 0; } }
        public int GroundColliderCount { get { return contacts.Count; } }
        public void ResetContacts() { contacts.Clear(); }
        private void OnDisable() { ResetContacts(); }
        private void OnCollisionEnter(Collision collision) { Add(collision); }
        private void OnCollisionStay(Collision collision) { Add(collision); }
        private void OnCollisionExit(Collision collision)
        {
            if (collision != null && collision.collider != null)
                contacts.Remove(collision.collider.GetInstanceID());
        }
        private void Add(Collision collision)
        {
            if (Agent == null || Agent.Arena == null || collision == null || collision.collider == null) return;
            var ground = collision.collider.GetComponentInParent<WalkGround>();
            if (ground != null && ground.Arena == Agent.Arena)
                contacts.Add(collision.collider.GetInstanceID());
        }
    }
}
