using Unity.Netcode;
using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// Marks a trigger as a VictoryZone, ending the multiplayer match on server authority.
    /// </summary>
    public class VictoryZone : NetworkBehaviour
    {
        private bool _matchEnded;

        void OnTriggerEnter2D(Collider2D collider)
        {
            if (!IsServer || _matchEnded) return;

            var player = collider.GetComponent<PlayerController>();
            if (player != null)
            {
                _matchEnded = true;

                // Disable control server-authoritatively for all connected players.
                if (GameController.Instance != null)
                {
                    GameController.Instance.HandleGameCompletion(player.OwnerClientId);
                }
                else
                {
                    DisableAllPlayersControlServer();
                    VictoryClientRpc(player.OwnerClientId);
                }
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
        private void VictoryClientRpc(ulong winnerId)
        {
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
        }
    }
}
