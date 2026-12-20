using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// DeathZone components mark a collider which kills and respawns the local player.
    /// </summary>
    public class DeathZone : MonoBehaviour
    {
        void OnTriggerEnter2D(Collider2D collider)
        {
            PlayerController player = collider.GetComponent<PlayerController>();
            if (player != null && player.IsLocalPlayer)
            {
                player.HandleDeath();
            }
        }
    }
}
