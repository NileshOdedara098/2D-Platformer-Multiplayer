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
        PlatformerModel model = Simulation.GetModel<PlatformerModel>();

        public override void Execute()
        {
            var player = model.player;
            if (player == null || !player.IsOwner) return;
            player.collider2d.enabled = true;
#if !UNITY_SERVER
            if (player.audioSource && player.respawnAudio)
                player.audioSource.PlayOneShot(player.respawnAudio);
#endif
            if (player.health != null)
                player.health.Increment();
            player.Teleport(player.ResolveRespawnPosition());
            player.jumpState = PlayerController.JumpState.Grounded;
#if !UNITY_SERVER
            if (player.animator != null)
                player.animator.SetBool("dead", false);
            if (model.virtualCamera != null)
            {
                model.virtualCamera.Follow = player.transform;
                model.virtualCamera.LookAt = player.transform;
            }
#endif
            Simulation.Schedule<EnablePlayerInput>(2f);
        }
    }
}