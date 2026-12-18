using Platformer.Core;
using Platformer.Mechanics;
using Unity.Netcode;
using Platformer.Model;

namespace Platformer.Gameplay
{

    /// <summary>
    /// This event is triggered when the player character enters a trigger with a VictoryZone component.
    /// </summary>
    /// <typeparam name="PlayerEnteredVictoryZone"></typeparam>
    public class PlayerEnteredVictoryZone : Simulation.Event<PlayerEnteredVictoryZone>
    {
        public VictoryZone victoryZone;
        public bool isWinner;      // Added for multiplayer
        public ulong winnerId;     // Added for multiplayer

        PlatformerModel model = Simulation.GetModel<PlatformerModel>();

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
                // Only play animation for the winner
                if (isWinner && localPlayer.OwnerClientId == winnerId)
                {
                    // Additional game completion logic could go here
                    localPlayer.animator.SetTrigger("victory");
                    model.player.controlEnabled = false;
                }
            }
        }
    }
}