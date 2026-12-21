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
#if !UNITY_SERVER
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
                // Only play animation for the winner; control disable is server-authoritative in VictoryZone/GameController.
                if (isWinner && localPlayer.OwnerClientId == winnerId && localPlayer.animator != null)
                {
                    localPlayer.animator.SetTrigger("victory");
                }
            }
#endif
        }
    }
}