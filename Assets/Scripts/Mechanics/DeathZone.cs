using UnityEngine;

namespace Platformer.Mechanics
{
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