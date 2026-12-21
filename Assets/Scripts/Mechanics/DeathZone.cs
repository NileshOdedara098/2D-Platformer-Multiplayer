using Platformer.Networking;
using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// DeathZone components mark a collider which kills and respawns the local player within its own room.
    /// </summary>
    public class DeathZone : MonoBehaviour
    {
        private RoomEntity _roomEntity;

        private void Awake()
        {
            _roomEntity = GetComponentInParent<RoomEntity>();
        }

        void OnTriggerEnter2D(Collider2D collider)
        {
            PlayerController player = collider.GetComponent<PlayerController>();
            if (player == null || (player.IsSpawned && !player.IsLocalPlayer)) return;

            if (_roomEntity == null) _roomEntity = GetComponentInParent<RoomEntity>();
            if (_roomEntity != null && _roomEntity.EffectiveRoomId != RoomEntity.UnassignedRoomId)
            {
                var playerRoom = player.GetComponent<RoomEntity>();
                if (playerRoom != null && playerRoom.EffectiveRoomId != _roomEntity.EffectiveRoomId)
                {
                    return;
                }
            }

            player.HandleDeath();
        }
    }
}
