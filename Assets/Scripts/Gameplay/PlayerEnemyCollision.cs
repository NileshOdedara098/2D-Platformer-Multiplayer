using Platformer.Core;
using Platformer.Mechanics;
using Platformer.Model;
using UnityEngine;
using static Platformer.Core.Simulation;

namespace Platformer.Gameplay
{

    /// <summary>
    /// Fired when a Player collides with an Enemy.
    /// </summary>
    /// <typeparam name="EnemyCollision"></typeparam>
    public class PlayerEnemyCollision : Simulation.Event<PlayerEnemyCollision>
    {
        public EnemyController enemy;
        public PlayerController player;

        PlatformerModel model = Simulation.GetModel<PlatformerModel>();

        public override void Execute()
        {
            if (enemy == null || player == null || enemy.IsDead || player.IsDead || player.IsInvulnerable) return;
            if (player.IsSpawned && !player.IsLocalPlayer) return;

            // Responsive stomp detection: player approaching from above enemy center while descending.
            bool willHurtEnemy =
                player.Bounds.center.y >= enemy.Bounds.max.y ||
                (player.Bounds.min.y >= enemy.Bounds.center.y - 0.10f && player.velocity.y <= 0.15f);

            if (willHurtEnemy)
            {
                var enemyHealth = enemy.GetComponent<Health>();
                if (enemyHealth != null)
                {
                    enemyHealth.Decrement();
                    if (!enemyHealth.IsAlive)
                    {
                        Schedule<EnemyDeath>().enemy = enemy;
                        player.Bounce(6.5f);
                    }
                    else
                    {
                        player.Bounce(7f);
                    }
                }
                else
                {
                    Schedule<EnemyDeath>().enemy = enemy;
                    player.Bounce(6.5f);
                }
            }
            else
            {
                Schedule<PlayerDeath>();
            }
        }
    }
}