using System;
using Unity.Netcode;
using UnityEngine;

namespace Platformer.Networking
{
    /// <summary>
    /// Attached to every networked prefab in the multi-room architecture.
    /// Stores the owning room index (<see cref="RoomId"/>) and enforces NGO network visibility
    /// via <see cref="NetworkObject.CheckObjectVisibility"/> so clients only receive state for their room.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkObject))]
    public class RoomEntity : NetworkBehaviour
    {
        /// <summary>Sentinel value indicating this object has not yet been assigned to a room.</summary>
        public const int UnassignedRoomId = -1;

        /// <summary>
        /// Server-write, everyone-read room slot identifier (0 .. maxRooms - 1).
        /// </summary>
        public readonly NetworkVariable<int> RoomId = new NetworkVariable<int>(
            UnassignedRoomId,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        /// <summary>Fired on server and clients whenever <see cref="RoomId"/> changes.</summary>
        public event Action<int, int> OnRoomIdChanged;

        private int _pendingRoomId = UnassignedRoomId;
        private NetworkObject _cachedNetworkObject;
        private NetworkObject.VisibilityDelegate _visibilityDelegate;

        /// <summary>
        /// Returns the active room identifier, preferring the synced <see cref="RoomId"/> when spawned
        /// and falling back to the pre-spawn room assignment used during initial visibility checks.
        /// </summary>
        public int EffectiveRoomId
        {
            get
            {
                if (IsSpawned && RoomId.Value != UnassignedRoomId)
                {
                    return RoomId.Value;
                }
                return _pendingRoomId != UnassignedRoomId ? _pendingRoomId : RoomId.Value;
            }
        }

        private void Awake()
        {
            _cachedNetworkObject = GetComponent<NetworkObject>();
            _visibilityDelegate = IsVisibleToClient;
            // Register early so CheckObjectVisibility is active before NetworkObject.SetupObservers() runs during Spawn().
            if (_cachedNetworkObject != null)
            {
                _cachedNetworkObject.CheckObjectVisibility = _visibilityDelegate;
            }
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (_cachedNetworkObject == null)
            {
                _cachedNetworkObject = NetworkObject;
            }

            RoomId.OnValueChanged += HandleRoomIdChanged;

            if (IsServer)
            {
                if (_cachedNetworkObject != null)
                {
                    _cachedNetworkObject.CheckObjectVisibility = _visibilityDelegate;
                }

                if (_pendingRoomId != UnassignedRoomId && RoomId.Value != _pendingRoomId)
                {
                    RoomId.Value = _pendingRoomId;
                }
            }
        }

        public override void OnNetworkDespawn()
        {
            RoomId.OnValueChanged -= HandleRoomIdChanged;

            if (IsServer && _cachedNetworkObject != null && _cachedNetworkObject.CheckObjectVisibility == _visibilityDelegate)
            {
                _cachedNetworkObject.CheckObjectVisibility = null;
            }

            if (MultiRoomManager.Instance != null && _cachedNetworkObject != null)
            {
                MultiRoomManager.Instance.UnregisterRoomObject(EffectiveRoomId, _cachedNetworkObject);
            }

            base.OnNetworkDespawn();
        }

        /// <summary>
        /// Pre-assigns a room slot on the server <em>before</em> <see cref="NetworkObject.Spawn"/> is called
        /// so initial observer evaluation isolates this object from tick 0.
        /// </summary>
        public void PreAssignRoom(int roomId)
        {
            _pendingRoomId = roomId;
        }

        /// <summary>
        /// Updates <see cref="RoomId"/> on the server and reconciles observer visibility across all connected clients
        /// via <see cref="NetworkObject.NetworkShow(ulong)"/> and <see cref="NetworkObject.NetworkHide(ulong)"/>.
        /// </summary>
        public void SetRoom(int roomId)
        {
            if (IsSpawned && !IsServer)
            {
                Debug.LogWarning($"[RoomEntity] Ignored SetRoom({roomId}) on '{name}' because caller is not the server.");
                return;
            }

            _pendingRoomId = roomId;

            if (!IsSpawned)
            {
                return;
            }

            if (RoomId.Value != roomId)
            {
                RoomId.Value = roomId;
            }

            RefreshVisibilityForAllClients();
        }

        /// <summary>
        /// Re-evaluates <see cref="NetworkObject.NetworkShow(ulong)"/> / <see cref="NetworkObject.NetworkHide(ulong)"/>
        /// for every currently connected client against this entity's <see cref="EffectiveRoomId"/>.
        /// </summary>
        public void RefreshVisibilityForAllClients()
        {
            if (!IsSpawned || !IsServer || NetworkManager.Singleton == null || _cachedNetworkObject == null)
            {
                return;
            }

            if (!NetworkManager.Singleton.IsListening || NetworkManager.Singleton.ShutdownInProgress)
            {
                return;
            }

            foreach (ulong clientId in NetworkManager.Singleton.ConnectedClientsIds)
            {
                RefreshVisibilityForClient(clientId);
            }
        }

        /// <summary>
        /// Re-evaluates visibility for a single client. Safe to call when a late-joining client enters a room.
        /// </summary>
        public void RefreshVisibilityForClient(ulong clientId)
        {
            if (!IsSpawned || !IsServer || _cachedNetworkObject == null || NetworkManager.Singleton == null)
            {
                return;
            }

            // Dedicated server itself is always an observer internally; never hide server-owned objects from ServerClientId in non-host mode.
            if (!NetworkManager.Singleton.IsHost && clientId == NetworkManager.ServerClientId)
            {
                return;
            }

            bool shouldBeVisible = IsVisibleToClient(clientId);
            bool isCurrentlyVisible = _cachedNetworkObject.IsNetworkVisibleTo(clientId);

            if (shouldBeVisible && !isCurrentlyVisible)
            {
                _cachedNetworkObject.NetworkShow(clientId);
            }
            else if (!shouldBeVisible && isCurrentlyVisible)
            {
                _cachedNetworkObject.NetworkHide(clientId);
            }
        }

        /// <summary>
        /// Returns the world-space origin for this entity's assigned room (<c>RoomId * roomSpacingX</c> on X).
        /// </summary>
        public Vector3 GetRoomOrigin()
        {
            return MultiRoomManager.GetRoomOrigin(EffectiveRoomId);
        }

        /// <summary>Converts a world-space position into this entity's room-local coordinate frame.</summary>
        public Vector3 WorldToRoomLocal(Vector3 worldPosition)
        {
            return worldPosition - GetRoomOrigin();
        }

        /// <summary>Converts a room-local coordinate into world space using this entity's room origin.</summary>
        public Vector3 RoomLocalToWorld(Vector3 localPosition)
        {
            return localPosition + GetRoomOrigin();
        }

        private bool IsVisibleToClient(ulong clientId)
        {
            // When MultiRoomManager is inactive (legacy Relay / single-room / offline play), allow full visibility.
            if (MultiRoomManager.Instance == null)
            {
                return true;
            }

            if (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsHost && clientId == NetworkManager.ServerClientId)
            {
                return true;
            }

            int entityRoomId = EffectiveRoomId;
            if (entityRoomId == UnassignedRoomId)
            {
                return false;
            }

            return MultiRoomManager.Instance.TryGetClientRoom(clientId, out int clientRoomId) &&
                   clientRoomId == entityRoomId;
        }

        private void HandleRoomIdChanged(int previousRoomId, int newRoomId)
        {
            _pendingRoomId = newRoomId;
            OnRoomIdChanged?.Invoke(previousRoomId, newRoomId);

            if (IsSpawned && IsServer)
            {
                RefreshVisibilityForAllClients();
            }
        }
    }
}
