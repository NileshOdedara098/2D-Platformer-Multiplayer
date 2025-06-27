using Platformer.Core;
using Platformer.Mechanics;
using Unity.Netcode;

namespace Platformer.Gameplay
{
    public class PlayerEnteredVictoryZone : Simulation.Event<PlayerEnteredVictoryZone>
    {
        public VictoryZone victoryZone;
        public bool isWinner;      // Added for multiplayer
        public ulong winnerId;     // Added for multiplayer

        public override void Execute()
        {
            // Find the local player
            PlayerController localPlayer = null;
            if (NetworkManager.Singleton != null)
            {
                localPlayer = NetworkManager.Singleton.LocalClient?.PlayerObject?.GetComponent<PlayerController>();
            }

            // Fallback to singleton player reference if needed
            if (localPlayer == null && GameController.Instance != null)
            {
                localPlayer = GameController.Instance.model.player;
            }

            if (localPlayer != null)
            {
                // Only disable controls for this player
                localPlayer.controlEnabled = false;

                // Only play animation for the winner
                if (isWinner && localPlayer.OwnerClientId == winnerId)
                {
                    localPlayer.animator.SetTrigger("victory");
                }
            }

            // Additional game completion logic could go here
        }
    }
}