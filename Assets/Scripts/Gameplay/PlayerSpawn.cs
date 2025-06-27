using Platformer.Core;
using Platformer.Mechanics;
using Platformer.Model;

namespace Platformer.Gameplay
{
    /// <summary>
    /// Fired when the player is spawned after dying.
    /// </summary>
    public class PlayerSpawn : Simulation.Event<PlayerSpawn>
    {       
        public override bool ShouldExecuteLocally()
        {
            return this.IsOwnerClient(GameController.Instance.model.player.OwnerClientId); // Use extension method
        }

        public override void Execute()
        {
            var player = GameController.Instance.model.player;
            player.collider2d.enabled = true;
            player.controlEnabled = false;
            if (player.audioSource && player.respawnAudio)
                player.audioSource.PlayOneShot(player.respawnAudio);
            player.health.Increment();
            player.Teleport(GameController.Instance.model.spawnPoint.transform.position);
            player.jumpState = PlayerController.JumpState.Grounded;
            player.animator.SetBool("dead", false);
            GameController.Instance.model.virtualCamera.Follow = player.transform;
            GameController.Instance.model.virtualCamera.LookAt = player.transform;
            var enableInputEvent = Simulation.Schedule<EnablePlayerInput>(2f);
            enableInputEvent.OwnerClientId = GameController.Instance.model.player.OwnerClientId; // Set ownership
        }
    }
}