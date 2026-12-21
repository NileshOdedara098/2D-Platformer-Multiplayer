using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Platformer.Mechanics;
using Unity.Netcode;
using UnityEngine;

namespace Platformer.Networking
{
    /// <summary>
    /// Server-side multi-room orchestrator hosting up to <see cref="maxRooms"/> concurrent 2–4 player matches
    /// inside a single headless Linux Dedicated Server process using spatial grid offsets along X
    /// (<c>roomId * roomSpacingX</c>) and NGO <see cref="NetworkObject.CheckObjectVisibility"/> filtering.
    /// </summary>
    [DisallowMultipleComponent]
    public class MultiRoomManager : MonoBehaviour
    {
        public const float DefaultRoomSpacingX = 1000f;
        public const string QuickMatchPayload = "QUICK";
        public const string PrivateRoomPrefix = "CODE:";
        private const int MaxPayloadBytes = 64;
        private const float PendingApprovalTimeoutSeconds = 20f;

        private static readonly Regex RoomCodeRegex = new Regex("^[A-Z0-9]{4}$", RegexOptions.Compiled);

        public static MultiRoomManager Instance { get; private set; }

        [Header("Room Capacity & Spatial Grid")]
        [Min(1)] public int maxRooms = 10;
        [Min(1)] public int maxPlayersPerRoom = 4;
        [Min(100f)] public float roomSpacingX = DefaultRoomSpacingX;
        [Tooltip("Target simulation frame rate applied in dedicated server builds (UNITY_SERVER).")]
        [Range(10, 60)] public int serverTargetFrameRate = 30;

        [Header("Prefabs (Must carry NetworkObject + RoomEntity)")]
        [Tooltip("Spawned at (roomId * roomSpacingX, 0, 0) when the first player joins a room.")]
        public GameObject levelPrefab;
        [Tooltip("Spawned per connected client inside their assigned room.")]
        public GameObject playerPrefab;

        [Header("Dedicated Server Startup")]
        public bool autoStartServerInServerBuild = true;
        [SerializeField] private NetworkConfigLoader configLoader;

        [Header("Room Fallback Spawn Offset")]
        public Vector3 fallbackSpawnLocalOffset = new Vector3(1.2f, 1.5f, 0f);

        private sealed class RoomSlot
        {
            public readonly int RoomId;
            public string RoomCode;
            public bool IsPrivate;
            public bool MatchEnded;
            public readonly HashSet<ulong> ClientIds = new HashSet<ulong>();
            public readonly HashSet<ulong> PendingClientIds = new HashSet<ulong>();
            public readonly List<NetworkObject> SpawnedObjects = new List<NetworkObject>();
            public NetworkObject LevelNetworkObject;
            public LevelGenerator LevelGenerator;

            public int Occupancy => ClientIds.Count + PendingClientIds.Count;
            public bool IsIdle => ClientIds.Count == 0 && PendingClientIds.Count == 0 && LevelNetworkObject == null && !IsPrivate;

            public RoomSlot(int roomId)
            {
                RoomId = roomId;
            }

            public void ResetMetadata()
            {
                RoomCode = null;
                IsPrivate = false;
                MatchEnded = false;
                LevelNetworkObject = null;
                LevelGenerator = null;
                SpawnedObjects.Clear();
            }
        }

        private struct PendingAssignment
        {
            public int RoomId;
            public float ExpireAtRealtime;
        }

        private RoomSlot[] _rooms;
        private readonly Dictionary<string, int> _privateCodeToRoomId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, int> _clientToRoomId = new Dictionary<ulong, int>();
        private readonly Dictionary<ulong, PendingAssignment> _pendingAssignments = new Dictionary<ulong, PendingAssignment>();
        private readonly List<ulong> _staleClientBuffer = new List<ulong>(8);
        private readonly ServerEventRingBuffer _eventLog = new ServerEventRingBuffer(ServerEventRingBuffer.DefaultCapacity);
        private float _serverStartRealtime;
        private float _fpsSampleStartRealtime;
        private int _fpsFrameCount;
        private float _lastMeasuredFps;
        private bool _callbacksRegistered;
        private bool _serverStarted;

        public int ActiveRoomCount
        {
            get
            {
                if (_rooms == null) return 0;
                int count = 0;
                for (int i = 0; i < _rooms.Length; i++)
                {
                    if (_rooms[i] != null && (_rooms[i].Occupancy > 0 || _rooms[i].LevelNetworkObject != null))
                        count++;
                }
                return count;
            }
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            if (configLoader == null)
            {
                configLoader = GetComponent<NetworkConfigLoader>();
            }

            InitializeRooms();
            _fpsSampleStartRealtime = Time.realtimeSinceStartup;

#if UNITY_SERVER
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = serverTargetFrameRate;
            AudioListener.volume = 0f;
            if (GetComponent<ServerTelemetryBridge>() == null)
            {
                gameObject.AddComponent<ServerTelemetryBridge>();
            }
            string initMsg = $"Dedicated Server initialized (targetFrameRate={serverTargetFrameRate}, maxRooms={maxRooms}, maxPlayersPerRoom={maxPlayersPerRoom}, spacingX={roomSpacingX}).";
            _eventLog.Add("INFO", "Server", initMsg);
            Debug.Log($"[MultiRoomManager] {initMsg}");
#endif
        }

#if UNITY_SERVER
        private async void Start()
        {
            if (autoStartServerInServerBuild)
            {
                await StartDedicatedServerAsync();
            }
        }
#endif

        private void Update()
        {
            float now = Time.realtimeSinceStartup;
            _fpsFrameCount++;
            float sampleElapsed = now - _fpsSampleStartRealtime;
            if (sampleElapsed >= 0.5f)
            {
                _lastMeasuredFps = _fpsFrameCount / sampleElapsed;
                _fpsFrameCount = 0;
                _fpsSampleStartRealtime = now;
            }

            if (_pendingAssignments.Count == 0 || !IsServerListening())
            {
                return;
            }

            _staleClientBuffer.Clear();
            foreach (var kvp in _pendingAssignments)
            {
                if (now >= kvp.Value.ExpireAtRealtime)
                {
                    _staleClientBuffer.Add(kvp.Key);
                }
            }

            for (int i = 0; i < _staleClientBuffer.Count; i++)
            {
                ReleasePendingAssignment(_staleClientBuffer[i]);
            }
        }

        private void OnDestroy()
        {
            UnregisterNetworkCallbacks();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void InitializeRooms()
        {
            _rooms = new RoomSlot[Mathf.Max(1, maxRooms)];
            for (int i = 0; i < _rooms.Length; i++)
            {
                _rooms[i] = new RoomSlot(i);
            }
            _privateCodeToRoomId.Clear();
            _clientToRoomId.Clear();
            _pendingAssignments.Clear();
        }

        /// <summary>
        /// Configures transport from <see cref="NetworkConfigLoader"/>, binds connection approval &amp; room lifecycle callbacks,
        /// and starts NGO as a headless server.
        /// </summary>
        public async System.Threading.Tasks.Task<bool> StartDedicatedServerAsync()
        {
            if (_serverStarted)
            {
                return true;
            }

            if (NetworkManager.Singleton == null)
            {
                Debug.LogError("[MultiRoomManager] NetworkManager.Singleton is missing. Cannot start server.");
                return false;
            }

            if (configLoader != null)
            {
                bool configured = await configLoader.EnsureLoadedAndApplyAsync(isServer: true);
                if (!configured)
                {
                    Debug.LogError("[MultiRoomManager] Server transport configuration failed. Aborting dedicated server startup.");
                    return false;
                }
            }

            ConfigureNetworkManagerForMultiRoom();
            RegisterNetworkCallbacks();

            bool started = NetworkManager.Singleton.StartServer();
            if (!started)
            {
                ushort listenPort = configLoader != null ? configLoader.CurrentEndpoint.port : (ushort)7777;
                string err = $"NetworkManager.StartServer() returned false. Check if TCP port {listenPort} is already in use by another GameServer.exe process.";
                _eventLog.Add("ERR", "Transport", err);
                Debug.LogError($"[MultiRoomManager] {err}");
                UnregisterNetworkCallbacks();
                return false;
            }

            _serverStarted = true;
            _serverStartRealtime = Time.realtimeSinceStartup;
            string epText = FormatListeningEndpoint();
            _eventLog.Add("INFO", "Transport", $"Dedicated server listening on {epText}.");
            Debug.Log("[MultiRoomManager] Multi-room dedicated server started and awaiting connections.");
            return true;
        }

        /// <summary>
        /// Registers multi-room approval and lifecycle callbacks so Editor Host testing can also exercise room isolation.
        /// </summary>
        public void ConfigureNetworkManagerForMultiRoom()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null) return;

            nm.NetworkConfig.ConnectionApproval = true;
            nm.NetworkConfig.AutoSpawnPlayerPrefabClientSide = false;
            nm.NetworkConfig.ForceSamePrefabs = false;
            if (nm.NetworkConfig.TickRate != (uint)serverTargetFrameRate)
            {
                nm.NetworkConfig.TickRate = (uint)Mathf.Max(10, serverTargetFrameRate);
            }
            nm.ConnectionApprovalCallback = ApprovalCheck;
        }

        public void RegisterNetworkCallbacks()
        {
            if (_callbacksRegistered || NetworkManager.Singleton == null) return;

            NetworkManager.Singleton.ConnectionApprovalCallback = ApprovalCheck;
            NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;
            _callbacksRegistered = true;
        }

        public void UnregisterNetworkCallbacks()
        {
            if (!_callbacksRegistered || NetworkManager.Singleton == null) return;

            if (NetworkManager.Singleton.ConnectionApprovalCallback == ApprovalCheck)
            {
                NetworkManager.Singleton.ConnectionApprovalCallback = null;
            }
            NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
            _callbacksRegistered = false;
            _serverStarted = false;
        }

        #region Connection Approval & Parsing

        /// <summary>
        /// Parses incoming UTF-8 <see cref="NetworkManager.ConnectionApprovalRequest.Payload"/> into quick-match
        /// (<c>"QUICK"</c>) or private room (<c>"CODE:XXXX"</c>) parameters. Pure helper for EditMode unit tests.
        /// </summary>
        public static bool ParseConnectionRequest(byte[] payload, out bool isPrivate, out string roomCode, out string error)
        {
            isPrivate = false;
            roomCode = null;
            error = null;

            if (payload == null || payload.Length == 0)
            {
                // Empty payload defaults to QUICK so basic probes/legacy tools remain ergonomic.
                return true;
            }

            if (payload.Length > MaxPayloadBytes)
            {
                error = "Connection payload too large.";
                return false;
            }

            string raw = Encoding.UTF8.GetString(payload).Trim();
            if (string.IsNullOrEmpty(raw) || string.Equals(raw, QuickMatchPayload, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (raw.StartsWith(PrivateRoomPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string code = raw.Substring(PrivateRoomPrefix.Length).Trim().ToUpperInvariant();
                if (!RoomCodeRegex.IsMatch(code))
                {
                    error = "Invalid room code. Expected 4 letters or digits (CODE:XXXX).";
                    return false;
                }

                isPrivate = true;
                roomCode = code;
                return true;
            }

            error = "Invalid connection mode. Expected QUICK or CODE:XXXX.";
            return false;
        }

        private void ApprovalCheck(
            NetworkManager.ConnectionApprovalRequest request,
            NetworkManager.ConnectionApprovalResponse response)
        {
            try
            {
                if (!ParseConnectionRequest(request.Payload, out bool isPrivate, out string roomCode, out string parseError))
                {
                    response.Approved = false;
                    response.Reason = parseError;
                    response.CreatePlayerObject = false;
                    _eventLog.Add("WARN", "Auth", $"Rejected client {request.ClientNetworkId}: {parseError}");
                    return;
                }

                int assignedRoomId = isPrivate
                    ? ReservePrivateRoomSlot(roomCode, out string rejectReason)
                    : ReserveQuickMatchSlot(out rejectReason);

                if (assignedRoomId == RoomEntity.UnassignedRoomId)
                {
                    response.Approved = false;
                    response.Reason = rejectReason;
                    response.CreatePlayerObject = false;
                    _eventLog.Add("WARN", "Auth", $"Rejected client {request.ClientNetworkId}: {rejectReason}");
                    Debug.Log($"[MultiRoomManager] Rejected client {request.ClientNetworkId}: {rejectReason}");
                    return;
                }

                // Track pending reservation so concurrent handshakes cannot overfill a room past 4/4.
                RoomSlot slot = _rooms[assignedRoomId];
                slot.PendingClientIds.Add(request.ClientNetworkId);
                _pendingAssignments[request.ClientNetworkId] = new PendingAssignment
                {
                    RoomId = assignedRoomId,
                    ExpireAtRealtime = Time.realtimeSinceStartup + PendingApprovalTimeoutSeconds
                };

                response.Approved = true;
                response.CreatePlayerObject = false;
                string approveMsg = $"Approved client {request.ClientNetworkId} -> Room {assignedRoomId}" +
                                    (isPrivate ? $" (CODE:{roomCode})" : " (QUICK)") +
                                    $" [{slot.Occupancy}/{maxPlayersPerRoom}].";
                _eventLog.Add("INFO", "Auth", approveMsg);
                Debug.Log($"[MultiRoomManager] {approveMsg}");
            }
            catch (Exception ex)
            {
                _eventLog.Add("ERR", "Errors", $"ApprovalCheck exception: {ex.Message}");
                Debug.LogError($"[MultiRoomManager] ApprovalCheck exception: {ex.Message}");
                response.Approved = false;
                response.Reason = "Internal server error.";
                response.CreatePlayerObject = false;
            }
            finally
            {
                response.Pending = false;
            }
        }

        private int ReserveQuickMatchSlot(out string rejectReason)
        {
            rejectReason = null;

            // 1. Prefer filling an existing public room that is still open and has not ended.
            for (int i = 0; i < _rooms.Length; i++)
            {
                RoomSlot slot = _rooms[i];
                if (!slot.IsPrivate && !slot.MatchEnded && slot.Occupancy > 0 && slot.Occupancy < maxPlayersPerRoom)
                {
                    return i;
                }
            }

            // 2. Otherwise allocate the first completely idle room slot.
            for (int i = 0; i < _rooms.Length; i++)
            {
                RoomSlot slot = _rooms[i];
                if (slot.IsIdle && slot.Occupancy == 0)
                {
                    slot.IsPrivate = false;
                    slot.RoomCode = null;
                    slot.MatchEnded = false;
                    return i;
                }
            }

            rejectReason = $"All rooms are currently occupied ({maxRooms}/{maxRooms}). Please try again shortly.";
            return RoomEntity.UnassignedRoomId;
        }

        private int ReservePrivateRoomSlot(string roomCode, out string rejectReason)
        {
            rejectReason = null;

            if (_privateCodeToRoomId.TryGetValue(roomCode, out int existingRoomId))
            {
                RoomSlot existing = _rooms[existingRoomId];
                if (existing.Occupancy >= maxPlayersPerRoom)
                {
                    rejectReason = $"Room {roomCode} is full ({existing.Occupancy}/{maxPlayersPerRoom}).";
                    return RoomEntity.UnassignedRoomId;
                }
                if (existing.MatchEnded)
                {
                    rejectReason = $"Match in room {roomCode} has ended. Please create a new room.";
                    return RoomEntity.UnassignedRoomId;
                }
                return existingRoomId;
            }

            for (int i = 0; i < _rooms.Length; i++)
            {
                RoomSlot slot = _rooms[i];
                if (slot.IsIdle && slot.Occupancy == 0)
                {
                    slot.IsPrivate = true;
                    slot.RoomCode = roomCode;
                    slot.MatchEnded = false;
                    _privateCodeToRoomId[roomCode] = i;
                    return i;
                }
            }

            rejectReason = $"All rooms are currently occupied ({maxRooms}/{maxRooms}). Cannot create private room {roomCode}.";
            return RoomEntity.UnassignedRoomId;
        }

        #endregion

        #region Room Lifecycle (Zero-Idle Instantiation & Teardown)

        private void OnClientConnected(ulong clientId)
        {
            if (!IsServerListening()) return;

            int roomId;
            if (_pendingAssignments.TryGetValue(clientId, out PendingAssignment pending))
            {
                roomId = pending.RoomId;
                _pendingAssignments.Remove(clientId);
                _rooms[roomId].PendingClientIds.Remove(clientId);
            }
            else if (NetworkManager.Singleton.IsHost && clientId == NetworkManager.Singleton.LocalClientId)
            {
                // Host local client bypasses ConnectionApprovalCallback in NGO; assign a quick-match room.
                roomId = ReserveQuickMatchSlot(out string hostErr);
                if (roomId == RoomEntity.UnassignedRoomId)
                {
                    Debug.LogError($"[MultiRoomManager] Host could not acquire a room: {hostErr}");
                    return;
                }
            }
            else
            {
                _eventLog.Add("WARN", "Auth", $"Client {clientId} connected without a pending room assignment.");
                Debug.LogWarning($"[MultiRoomManager] Client {clientId} connected without a pending room assignment.");
                NetworkManager.Singleton.DisconnectClient(clientId, "Missing room assignment.");
                return;
            }

            RoomSlot slot = _rooms[roomId];
            slot.ClientIds.Add(clientId);
            _clientToRoomId[clientId] = roomId;

            // Zero-idle instantiation: spawn the level strictly when the first player enters this room.
            if (slot.LevelNetworkObject == null)
            {
                SpawnLevelForRoom(slot);
            }

            // Ensure late-joining client sees existing objects inside this room (and nothing from other rooms).
            RefreshRoomVisibilityForClient(slot, clientId);

            // Spawn the client's player avatar at the room's spawn position.
            SpawnPlayerInRoom(slot, clientId);

            string joinMsg = $"Client {clientId} joined Room {roomId} ({slot.ClientIds.Count}/{maxPlayersPerRoom}). Active rooms: {ActiveRoomCount}/{maxRooms}.";
            _eventLog.Add("INFO", "Rooms", joinMsg);
            Debug.Log($"[MultiRoomManager] {joinMsg}");
        }

        private void OnClientDisconnected(ulong clientId)
        {
            if (!IsServerListening()) return;

            ReleasePendingAssignment(clientId);

            if (!_clientToRoomId.TryGetValue(clientId, out int roomId))
            {
                return;
            }

            _clientToRoomId.Remove(clientId);
            RoomSlot slot = _rooms[roomId];
            slot.ClientIds.Remove(clientId);

            // Explicitly despawn the disconnecting player's avatar if NGO hasn't already destroyed it.
            if (NetworkManager.Singleton.ConnectedClients.TryGetValue(clientId, out NetworkClient client) &&
                client.PlayerObject != null)
            {
                slot.SpawnedObjects.Remove(client.PlayerObject);
                if (client.PlayerObject.IsSpawned)
                {
                    client.PlayerObject.Despawn(destroy: true);
                }
            }

            string leaveMsg = $"Client {clientId} left Room {roomId} ({slot.ClientIds.Count}/{maxPlayersPerRoom} remaining).";
            _eventLog.Add("INFO", "Rooms", leaveMsg);
            Debug.Log($"[MultiRoomManager] {leaveMsg}");

            // Zero-idle teardown: destroy level and release room slot immediately when empty.
            if (slot.ClientIds.Count == 0 && slot.PendingClientIds.Count == 0)
            {
                DestroyRoom(slot);
            }
        }

        private void ReleasePendingAssignment(ulong clientId)
        {
            if (!_pendingAssignments.TryGetValue(clientId, out PendingAssignment pending))
            {
                return;
            }

            _pendingAssignments.Remove(clientId);
            if (!IsValidRoomId(pending.RoomId)) return;

            RoomSlot slot = _rooms[pending.RoomId];
            slot.PendingClientIds.Remove(clientId);

            if (slot.ClientIds.Count == 0 && slot.PendingClientIds.Count == 0 && slot.LevelNetworkObject == null)
            {
                ReleaseSlotMetadata(slot);
            }
        }

        private void SpawnLevelForRoom(RoomSlot slot)
        {
            if (levelPrefab == null)
            {
                Debug.LogError("[MultiRoomManager] levelPrefab is unassigned! Cannot instantiate room level.");
                return;
            }

            Vector3 origin = GetRoomOrigin(slot.RoomId, roomSpacingX);
            GameObject levelInstance = Instantiate(levelPrefab, origin, Quaternion.identity);
            levelInstance.name = $"LevelRoom_{slot.RoomId}";

            var netObj = levelInstance.GetComponent<NetworkObject>();
            if (netObj == null)
            {
                Debug.LogError($"[MultiRoomManager] levelPrefab '{levelPrefab.name}' is missing NetworkObject!");
                Destroy(levelInstance);
                return;
            }

            var roomEntity = levelInstance.GetComponent<RoomEntity>();
            if (roomEntity == null)
            {
                Debug.LogError($"[MultiRoomManager] levelPrefab '{levelPrefab.name}' is missing RoomEntity!");
            }
            else
            {
                roomEntity.PreAssignRoom(slot.RoomId);
            }

            // Assign references BEFORE Spawn() so LevelGenerator.OnNetworkSpawn() can register spawned enemies & goal into this slot.
            slot.LevelNetworkObject = netObj;
            slot.LevelGenerator = levelInstance.GetComponent<LevelGenerator>();

            netObj.Spawn(destroyWithScene: false);

            if (roomEntity != null)
            {
                roomEntity.SetRoom(slot.RoomId);
            }

            string spawnMsg = $"Spawned LevelRoom_{slot.RoomId} at {origin}.";
            _eventLog.Add("INFO", "Rooms", spawnMsg);
            Debug.Log($"[MultiRoomManager] {spawnMsg}");
        }

        private void SpawnPlayerInRoom(RoomSlot slot, ulong clientId)
        {
            if (playerPrefab == null)
            {
                Debug.LogError("[MultiRoomManager] playerPrefab is unassigned! Cannot spawn player.");
                return;
            }

            Vector3 spawnPos = GetRoomSpawnPosition(slot.RoomId);
            GameObject playerInstance = Instantiate(playerPrefab, spawnPos, Quaternion.identity);
            playerInstance.name = $"Player_R{slot.RoomId}_C{clientId}";

            var netObj = playerInstance.GetComponent<NetworkObject>();
            if (netObj == null)
            {
                Debug.LogError($"[MultiRoomManager] playerPrefab '{playerPrefab.name}' is missing NetworkObject!");
                Destroy(playerInstance);
                return;
            }

            var roomEntity = playerInstance.GetComponent<RoomEntity>();
            if (roomEntity == null)
            {
                Debug.LogError($"[MultiRoomManager] playerPrefab '{playerPrefab.name}' is missing RoomEntity!");
            }
            else
            {
                roomEntity.PreAssignRoom(slot.RoomId);
            }

            netObj.SpawnAsPlayerObject(clientId, destroyWithScene: false);

            if (roomEntity != null)
            {
                roomEntity.SetRoom(slot.RoomId);
            }

            RegisterRoomObject(slot.RoomId, netObj);
        }

        private void DestroyRoom(RoomSlot slot)
        {
            for (int i = slot.SpawnedObjects.Count - 1; i >= 0; i--)
            {
                NetworkObject obj = slot.SpawnedObjects[i];
                if (obj == null) continue;
                if (obj.IsSpawned && IsServerListening())
                {
                    obj.Despawn(destroy: true);
                }
                else
                {
                    Destroy(obj.gameObject);
                }
            }
            slot.SpawnedObjects.Clear();

            if (slot.LevelNetworkObject != null)
            {
                NetworkObject levelNetObj = slot.LevelNetworkObject;
                slot.LevelNetworkObject = null;
                slot.LevelGenerator = null;

                if (levelNetObj.IsSpawned && IsServerListening())
                {
                    levelNetObj.Despawn(destroy: true);
                }
                else
                {
                    Destroy(levelNetObj.gameObject);
                }
            }

            ReleaseSlotMetadata(slot);
            string destroyMsg = $"Destroyed empty Room {slot.RoomId} and freed slot. Active rooms: {ActiveRoomCount}/{maxRooms}.";
            _eventLog.Add("INFO", "Rooms", destroyMsg);
            Debug.Log($"[MultiRoomManager] {destroyMsg}");
        }

        private void ReleaseSlotMetadata(RoomSlot slot)
        {
            if (!string.IsNullOrEmpty(slot.RoomCode))
            {
                _privateCodeToRoomId.Remove(slot.RoomCode);
            }
            slot.ResetMetadata();
        }

        private void RefreshRoomVisibilityForClient(RoomSlot slot, ulong clientId)
        {
            if (slot.LevelNetworkObject != null)
            {
                var levelEntity = slot.LevelNetworkObject.GetComponent<RoomEntity>();
                if (levelEntity != null) levelEntity.RefreshVisibilityForClient(clientId);
            }

            for (int i = 0; i < slot.SpawnedObjects.Count; i++)
            {
                NetworkObject obj = slot.SpawnedObjects[i];
                if (obj == null || !obj.IsSpawned) continue;
                var entity = obj.GetComponent<RoomEntity>();
                if (entity != null) entity.RefreshVisibilityForClient(clientId);
            }
        }

        #endregion

        #region Public Multi-Room Helpers

        /// <summary>
        /// Spawns a networked prefab inside the specified room so it automatically inherits <see cref="RoomEntity.RoomId"/>,
        /// NGO visibility isolation, and zero-idle room teardown cleanup.
        /// </summary>
        public static NetworkObject SpawnInRoom(
            NetworkObject prefab,
            int roomId,
            Vector3 worldPos,
            Quaternion rot,
            ulong? ownerClientId = null,
            bool destroyWithScene = false)
        {
            if (prefab == null)
            {
                Debug.LogError("[MultiRoomManager] SpawnInRoom called with null prefab.");
                return null;
            }

            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer || !NetworkManager.Singleton.IsListening)
            {
                Debug.LogError($"[MultiRoomManager] SpawnInRoom('{prefab.name}') must be called on a listening server.");
                return null;
            }

            if (Instance != null && !Instance.IsValidRoomId(roomId))
            {
                Debug.LogError($"[MultiRoomManager] SpawnInRoom('{prefab.name}') received invalid roomId {roomId}.");
                return null;
            }

            NetworkObject instance = Instantiate(prefab, worldPos, rot);
            var roomEntity = instance.GetComponent<RoomEntity>();
            if (roomEntity == null)
            {
                Debug.LogError($"[MultiRoomManager] Prefab '{prefab.name}' is missing RoomEntity! Visibility filtering will not apply.");
            }
            else
            {
                roomEntity.PreAssignRoom(roomId);
            }

            if (ownerClientId.HasValue)
            {
                instance.SpawnWithOwnership(ownerClientId.Value, destroyWithScene);
            }
            else
            {
                instance.Spawn(destroyWithScene);
            }

            if (roomEntity != null)
            {
                roomEntity.SetRoom(roomId);
            }

            if (Instance != null)
            {
                Instance.RegisterRoomObject(roomId, instance);
            }

            return instance;
        }

        /// <summary>Returns the world origin offset for a room along the X axis.</summary>
        public static Vector3 GetRoomOrigin(int roomId)
        {
            float spacing = Instance != null ? Instance.roomSpacingX : DefaultRoomSpacingX;
            return GetRoomOrigin(roomId, spacing);
        }

        /// <summary>Pure helper computing <c>(roomId * spacingX, 0, 0)</c> for valid room IDs.</summary>
        public static Vector3 GetRoomOrigin(int roomId, float spacingX)
        {
            if (roomId < 0) return Vector3.zero;
            return new Vector3(roomId * spacingX, 0f, 0f);
        }

        public bool IsValidRoomId(int roomId)
        {
            return _rooms != null && roomId >= 0 && roomId < _rooms.Length;
        }

        public bool TryGetClientRoom(ulong clientId, out int roomId)
        {
            if (_clientToRoomId.TryGetValue(clientId, out roomId))
            {
                return true;
            }

            if (_pendingAssignments.TryGetValue(clientId, out PendingAssignment pending))
            {
                roomId = pending.RoomId;
                return true;
            }

            roomId = RoomEntity.UnassignedRoomId;
            return false;
        }

        public void RegisterRoomObject(int roomId, NetworkObject netObj)
        {
            if (netObj == null || !IsValidRoomId(roomId)) return;
            RoomSlot slot = _rooms[roomId];
            if (slot.LevelNetworkObject == netObj) return;
            if (!slot.SpawnedObjects.Contains(netObj))
            {
                slot.SpawnedObjects.Add(netObj);
            }
        }

        public void UnregisterRoomObject(int roomId, NetworkObject netObj)
        {
            if (netObj == null || !IsValidRoomId(roomId)) return;
            _rooms[roomId].SpawnedObjects.Remove(netObj);
        }

        /// <summary>
        /// Computes the authoritative world spawn position for a room from its <see cref="LevelGenerator"/>.
        /// Falls back to <c>GetRoomOrigin(roomId) + fallbackSpawnLocalOffset</c>.
        /// </summary>
        public Vector3 GetRoomSpawnPosition(int roomId)
        {
            Vector3 origin = GetRoomOrigin(roomId, roomSpacingX);
            if (IsValidRoomId(roomId) && _rooms[roomId].LevelGenerator != null)
            {
                return _rooms[roomId].LevelGenerator.GetRoomSpawnWorldPosition();
            }
            return origin + fallbackSpawnLocalOffset;
        }

        /// <summary>Populates <paramref name="results"/> with all connected client IDs currently assigned to <paramref name="roomId"/>.</summary>
        public void GetClientsInRoom(int roomId, List<ulong> results)
        {
            results.Clear();
            if (!IsValidRoomId(roomId)) return;
            foreach (ulong clientId in _rooms[roomId].ClientIds)
            {
                results.Add(clientId);
            }
        }

        /// <summary>Returns the <see cref="LevelGenerator"/> instance owned by <paramref name="roomId"/>, if active.</summary>
        public LevelGenerator GetLevelGeneratorForRoom(int roomId)
        {
            return IsValidRoomId(roomId) ? _rooms[roomId].LevelGenerator : null;
        }

        /// <summary>
        /// Marks a room's match as finished and disables control exclusively for players inside that room.
        /// Does not affect any other concurrent room on the server.
        /// </summary>
        public void MarkRoomMatchEnded(int roomId)
        {
            if (!IsValidRoomId(roomId)) return;

            RoomSlot slot = _rooms[roomId];
            slot.MatchEnded = true;
            _eventLog.Add("INFO", "Rooms", $"Match ended in Room {roomId}.");

            if (!IsServerListening()) return;

            foreach (ulong clientId in slot.ClientIds)
            {
                if (NetworkManager.Singleton.ConnectedClients.TryGetValue(clientId, out NetworkClient client) &&
                    client.PlayerObject != null)
                {
                    var pc = client.PlayerObject.GetComponent<PlayerController>();
                    if (pc != null)
                    {
                        pc.netControlEnabled.Value = false;
                    }
                }
            }
        }

        /// <summary>Returns the active room's player count (0 if idle or invalid).</summary>
        public int GetRoomPlayerCount(int roomId)
        {
            return IsValidRoomId(roomId) ? _rooms[roomId].ClientIds.Count : 0;
        }

        /// <summary>Pure helper classifying a room slot's display status badge.</summary>
        public static string ComputeRoomStatus(bool isPrivate, bool matchEnded, int occupancy, int maxPlayers, bool hasLevel)
        {
            if (matchEnded) return "ENDED";
            if (occupancy <= 0 && !hasLevel && !isPrivate) return "IDLE";
            if (maxPlayers > 0 && occupancy >= maxPlayers) return "FULL";
            if (isPrivate) return "PRIVATE";
            return "PUBLIC";
        }

        /// <summary>
        /// Produces a read-only point-in-time telemetry snapshot for the loopback-only Editor Server Monitor.
        /// Call strictly on the Unity main thread on a low cadence (e.g., 1–2 Hz).
        /// </summary>
        public ServerTelemetrySnapshot BuildTelemetrySnapshot(int telemetryPort = 0)
        {
            int roomCount = _rooms != null ? _rooms.Length : 0;
            var roomSnapshots = new RoomTelemetrySnapshot[roomCount];
            int totalConnected = 0;
            int totalPending = 0;

            for (int i = 0; i < roomCount; i++)
            {
                RoomSlot slot = _rooms[i];
                ulong[] clientIds = CopyUlongSet(slot.ClientIds);
                ulong[] pendingIds = CopyUlongSet(slot.PendingClientIds);
                totalConnected += clientIds.Length;
                totalPending += pendingIds.Length;

                int occupancy = clientIds.Length + pendingIds.Length;
                bool hasLevel = slot.LevelNetworkObject != null;

                roomSnapshots[i] = new RoomTelemetrySnapshot
                {
                    roomId = slot.RoomId,
                    status = ComputeRoomStatus(slot.IsPrivate, slot.MatchEnded, occupancy, maxPlayersPerRoom, hasLevel),
                    roomCode = slot.RoomCode ?? string.Empty,
                    isPrivate = slot.IsPrivate,
                    matchEnded = slot.MatchEnded,
                    worldOriginX = slot.RoomId * roomSpacingX,
                    maxPlayers = maxPlayersPerRoom,
                    spawnedObjectCount = slot.SpawnedObjects.Count,
                    hasLevel = hasLevel,
                    clientIds = clientIds,
                    pendingClientIds = pendingIds
                };
            }

            bool listening = IsServerListening();
            float uptime = _serverStarted ? Mathf.Max(0f, Time.realtimeSinceStartup - _serverStartRealtime) : 0f;

            return new ServerTelemetrySnapshot
            {
                schemaVersion = "1.0",
                capturedAtUtc = DateTime.UtcNow.ToString("o"),
                isListening = listening,
                uptimeSeconds = uptime,
                currentFps = _lastMeasuredFps,
                targetFrameRate = serverTargetFrameRate,
                activeRoomCount = ActiveRoomCount,
                maxRooms = roomCount,
                maxPlayersPerRoom = maxPlayersPerRoom,
                totalConnectedClients = totalConnected,
                totalPendingClients = totalPending,
                managedMemoryMb = GC.GetTotalMemory(false) / (1024f * 1024f),
                listeningEndpoint = FormatListeningEndpoint(),
                telemetryPort = telemetryPort,
                rooms = roomSnapshots,
                recentEvents = _eventLog.ToArray()
            };
        }

        private string FormatListeningEndpoint()
        {
            if (configLoader == null)
            {
                return "ws://127.0.0.1:7777/";
            }

            NetworkConfigLoader.ResolvedEndpoint ep = configLoader.CurrentEndpoint;
            string host = string.IsNullOrWhiteSpace(ep.listenAddress) ? "127.0.0.1" : ep.listenAddress;
            ushort port = ep.port > 0 ? ep.port : (ushort)7777;
            string path = string.IsNullOrWhiteSpace(ep.webSocketPath) ? "/" : ep.webSocketPath;
            string scheme = ep.useWebSockets ? (ep.useEncryption ? "wss" : "ws") : "udp";
            return $"{scheme}://{host}:{port}{path}";
        }

        private static ulong[] CopyUlongSet(HashSet<ulong> source)
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<ulong>();
            }

            var arr = new ulong[source.Count];
            source.CopyTo(arr);
            return arr;
        }

        private bool IsServerListening()
        {
            return NetworkManager.Singleton != null &&
                   NetworkManager.Singleton.IsServer &&
                   NetworkManager.Singleton.IsListening &&
                   !NetworkManager.Singleton.ShutdownInProgress;
        }

        #endregion
    }
}
