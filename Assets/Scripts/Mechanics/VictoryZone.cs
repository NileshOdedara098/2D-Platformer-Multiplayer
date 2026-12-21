using System.Collections.Generic;
using Platformer.Networking;
using Unity.Netcode;
using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// Marks a trigger as a VictoryZone, ending only the owning room's match on server authority
    /// without interrupting any other concurrent rooms on the dedicated server.
    /// </summary>
    public class VictoryZone : NetworkBehaviour
    {
        private bool _matchEnded;
        private RoomEntity _roomEntity;
        private readonly List<ulong> _roomClientIds = new List<ulong>(4);

        private void Awake()
        {
            _roomEntity = GetComponent<RoomEntity>();
        }

        void OnTriggerEnter2D(Collider2D collider)
        {
            if (!IsServer || _matchEnded) return;

            var player = collider.GetComponent<PlayerController>();
            if (player == null) return;

            if (_roomEntity == null) _roomEntity = GetComponent<RoomEntity>();
            int roomId = _roomEntity != null ? _roomEntity.EffectiveRoomId : RoomEntity.UnassignedRoomId;

            if (roomId != RoomEntity.UnassignedRoomId)
            {
                var playerRoom = player.GetComponent<RoomEntity>();
                if (playerRoom != null && playerRoom.EffectiveRoomId != roomId)
                {
                    return;
                }
            }

            _matchEnded = true;

            if (GameController.Instance != null)
            {
                GameController.Instance.HandleGameCompletion(player.OwnerClientId, roomId);
            }
            else if (MultiRoomManager.Instance != null && roomId != RoomEntity.UnassignedRoomId)
            {
                MultiRoomManager.Instance.MarkRoomMatchEnded(roomId);
                MultiRoomManager.Instance.GetClientsInRoom(roomId, _roomClientIds);
                var rpcParams = new ClientRpcParams
                {
                    Send = new ClientRpcSendParams { TargetClientIds = _roomClientIds.ToArray() }
                };
                VictoryClientRpc(player.OwnerClientId, rpcParams);
            }
            else
            {
                DisableAllPlayersControlServer();
                VictoryClientRpc(player.OwnerClientId);
            }
        }

        private void DisableAllPlayersControlServer()
        {
            if (!IsServer || NetworkManager.Singleton == null) return;
            foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
            {
                var pc = client.PlayerObject != null ? client.PlayerObject.GetComponent<PlayerController>() : null;
                if (pc != null)
                {
                    pc.netControlEnabled.Value = false;
                }
            }
        }

        [ClientRpc]
        private void VictoryClientRpc(ulong winnerId, ClientRpcParams clientRpcParams = default)
        {
#if !UNITY_SERVER
            PlayerController localPlayer = NetworkManager.Singleton != null
                ? NetworkManager.Singleton.LocalClient?.PlayerObject?.GetComponent<PlayerController>()
                : null;
            if (localPlayer != null && localPlayer.OwnerClientId == winnerId && localPlayer.animator != null)
            {
                localPlayer.animator.SetTrigger("victory");
            }

            if (MatchMakerManager.Instance != null)
            {
                MatchMakerManager.Instance.HandleGameEnd(winnerId);
            }
#endif
        }
    }
}
