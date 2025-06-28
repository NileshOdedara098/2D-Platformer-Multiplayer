// VictoryZone.cs
using UnityEngine;
using Unity.Netcode;
using Platformer.Mechanics;

public class VictoryZone : NetworkBehaviour
{
    void OnTriggerEnter2D(Collider2D collider)
    {
        if (!IsServer) return;

        var player = collider.GetComponent<PlayerController>();
        if (player != null)
        {
            // Notify all clients about victory
            VictoryClientRpc(player.OwnerClientId);

            // Notify MatchMakerManager to handle game end
            MatchMakerManager.Instance.HandleGameEndClientRpc(player.OwnerClientId);
        }
    }

    [ClientRpc]
    private void VictoryClientRpc(ulong winnerId)
    {
        PlayerController localPlayer = NetworkManager.Singleton.LocalClient?.PlayerObject?.GetComponent<PlayerController>();
        if (localPlayer != null)
        {
            localPlayer.netControlEnabled.Value = false;            
            if (localPlayer.OwnerClientId == winnerId)
            {
                localPlayer.animator.SetTrigger("victory");
            }
        }
    }
}