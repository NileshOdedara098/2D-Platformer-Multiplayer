using Platformer.Gameplay;
using Unity.Netcode;
using UnityEngine;
using static Platformer.Core.Simulation;

namespace Platformer.Mechanics
{
    public class VictoryZone : NetworkBehaviour
    {
        void OnTriggerEnter2D(Collider2D collider)
        {
            // Only process on the server
            if (!IsServer) return;

            var player = collider.gameObject.GetComponent<PlayerController>();
            if (player != null)
            {
                // Notify all clients about victory
                VictoryClientRpc(player.OwnerClientId);
            }
        }

        [ClientRpc]
        private void VictoryClientRpc(ulong winnerId)
        {
            // Find local player to determine if we're the winner
            PlayerController localPlayer = NetworkManager.Singleton.LocalClient?.PlayerObject?.GetComponent<PlayerController>();
            bool isWinner = localPlayer != null && localPlayer.OwnerClientId == winnerId;

            var ev = Schedule<PlayerEnteredVictoryZone>();
            ev.victoryZone = this;
            ev.isWinner = isWinner;
            ev.winnerId = winnerId;
        }
    }
}