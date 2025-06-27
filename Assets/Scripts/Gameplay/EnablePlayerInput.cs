using Platformer.Core;
using Platformer.Mechanics;
using Platformer.Model;

namespace Platformer.Gameplay
{
    /// <summary>
    /// This event is fired when user input should be enabled.
    /// </summary>
    public class EnablePlayerInput : Simulation.Event<EnablePlayerInput>
    {       
        public override bool ShouldExecuteLocally()
        {
            return this.IsOwnerClient(GameController.Instance.model.player.OwnerClientId); // Use extension method
        }

        public override void Execute()
        {
            var player = GameController.Instance.model.player;
            player.controlEnabled = true;
        }
    }
}