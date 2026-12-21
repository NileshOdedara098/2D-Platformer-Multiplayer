using System.Collections.Generic;
using Platformer.Core;
using Platformer.Model;
using Platformer.Networking;
using Unity.Netcode;
using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// This class exposes the the game model in the inspector, and ticks the
    /// simulation.
    /// </summary> 
    public class GameController : NetworkBehaviour
    {
        public static GameController Instance { get; private set; }

        //This model field is public and can be therefore be modified in the 
        //inspector.
        //The reference actually comes from the InstanceRegister, and is shared
        //through the simulation and events. Unity will deserialize over this
        //shared reference when the scene loads, allowing the model to be
        //conveniently configured inside the inspector.
        public PlatformerModel model = Simulation.GetModel<PlatformerModel>();

        private readonly List<ulong> _roomClientBuffer = new List<ulong>(4);

        void OnEnable()
        {
            if (Instance == null)
            {
                Instance = this;
                // Only persist if we're in a networked session
                if (NetworkManager.Singleton != null)
                {
                    DontDestroyOnLoad(gameObject);
                }
            }
            else
            {
                Destroy(gameObject);
            }
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
        }

        void Update()
        {
            if (Instance == this) Simulation.Tick();
        }

        public void HandleGameCompletion(ulong winnerId, int roomId = RoomEntity.UnassignedRoomId)
        {
            if (!IsServer) return;

            if (MultiRoomManager.Instance != null && roomId != RoomEntity.UnassignedRoomId)
            {
                MultiRoomManager.Instance.MarkRoomMatchEnded(roomId);
                MultiRoomManager.Instance.GetClientsInRoom(roomId, _roomClientBuffer);

                if (_roomClientBuffer.Count == 0) return;

                var rpcParams = new ClientRpcParams
                {
                    Send = new ClientRpcSendParams { TargetClientIds = _roomClientBuffer.ToArray() }
                };
                PlayerWonClientRpc(winnerId, rpcParams);
                return;
            }

            if (NetworkManager.Singleton != null)
            {
                foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
                {
                    var playerController = client.PlayerObject != null
                        ? client.PlayerObject.GetComponent<PlayerController>()
                        : null;
                    if (playerController != null)
                    {
                        playerController.netControlEnabled.Value = false;
                    }
                }
            }

            PlayerWonClientRpc(winnerId);
        }

        [ClientRpc]
        private void PlayerWonClientRpc(ulong winnerId, ClientRpcParams clientRpcParams = default)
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