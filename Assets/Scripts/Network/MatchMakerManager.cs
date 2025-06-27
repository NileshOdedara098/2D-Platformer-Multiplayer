using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using System.Collections.Generic;
using Unity.Services.Core;
using Unity.Services.Authentication;
using System.Threading.Tasks;
using System.Collections;
using UnityEngine.SceneManagement;
using Platformer.Mechanics;
using UnityEngine.InputSystem.UI;

public class MatchMakerManager : MonoBehaviour
{
    #region Variables

    [SerializeField] private GameObject m_PlayerPrefab;
    [SerializeField] private GameObject m_PlayerControls;
    [SerializeField] GameObject m_MenuObject;
    [SerializeField] Button m_StartButton;
    [SerializeField] Text m_matchFindingStatusText;

    // Analytics
    [SerializeField] private Text m_AnalyticsText;
    private DateTime m_StartTime;
    private DateTime m_RelayCreateTime;
    private DateTime m_LobbyCreateTime;
    private int m_ConnectionAttempts;
    private int m_FailedConnections;
    private string m_LastError;

    // Debug panel
    [SerializeField] private GameObject m_DebugPanel;
    [SerializeField] private Text m_DebugText;

    private Lobby _currentLobby;
    private Coroutine _statusCoroutine;
    private Coroutine _heartbeatCoroutine;
    private const float LOBBY_HEARTBEAT_INTERVAL = 15f;
    private const float CONNECTION_TIMEOUT = 10f;
    private const int MAX_JOIN_ATTEMPTS = 2;

    #endregion

    #region Unity Default Methods

    async void Awake()
    {
        // Initialize analytics
        m_StartTime = DateTime.Now;
        m_ConnectionAttempts = 0;
        m_FailedConnections = 0;

        // Debug panel
#if UNITY_EDITOR
        m_DebugPanel.SetActive(true);
#else
        m_DebugPanel.SetActive(false);
#endif

        // Event system setup
        if (!FindAnyObjectByType<EventSystem>())
        {
            var inputType = typeof(InputSystemUIInputModule);
            var eventSystem = new GameObject("EventSystem", typeof(EventSystem), inputType);
            eventSystem.transform.SetParent(transform);
        }

        // Services initialization
        if (!UnityServices.State.Equals(ServicesInitializationState.Initialized))
        {
            try
            {
                await UnityServices.InitializeAsync();
                LogDebug("Services initialized");
            }
            catch (Exception e)
            {
                Debug.LogError($"Services initialization failed: {e.Message}");
                UpdateStatusText("Connection error. Restart app.");
                m_LastError = $"Init: {e.Message}";
                return;
            }
        }

        // Authentication
        if (!AuthenticationService.Instance.IsSignedIn)
        {
            try
            {
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
                LogDebug($"Logged in Player ID: {AuthenticationService.Instance.PlayerId}");
            }
            catch (Exception e)
            {
                Debug.LogError($"Login failed: {e.Message}");
                UpdateStatusText("Login failed. Restart app.");
                m_LastError = $"Auth: {e.Message}";
            }
        }

        UpdateAnalytics();
    }

    void Start()
    {
        m_StartButton.onClick.AddListener(() => Play());
        NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;
    }

    async void OnApplicationQuit()
    {
        await CleanupLobby();
    }

    void OnDestroy()
    {
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
        }
    }

    void Update()
    {
#if UNITY_EDITOR
        // Toggle debug panel with backtick
        if (Input.GetKeyDown(KeyCode.BackQuote))
        {
            m_DebugPanel.SetActive(!m_DebugPanel.activeSelf);
        }
#endif
    }

    #endregion

    #region Connection Management

    private async void OnClientDisconnected(ulong clientId)
    {
        if (clientId != NetworkManager.Singleton.LocalClientId) return;

        Debug.Log("Disconnected from server");
        NetworkManager.Singleton.Shutdown();
        await CleanupLobby();

        // Return to menu
        m_MenuObject.SetActive(true);
        ManageButtons(true);
        UpdateStatusText("Connection lost. Try again.");
        m_FailedConnections++;
        m_LastError = "Disconnected";
        UpdateAnalytics();
    }

    private async Task CleanupLobby()
    {
        if (_currentLobby != null && AuthenticationService.Instance.IsSignedIn)
        {
            try
            {
                await LobbyService.Instance.DeleteLobbyAsync(_currentLobby.Id);
                LogDebug("Lobby deleted successfully");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Failed to delete lobby: {e.Message}");
                m_LastError = $"Cleanup: {e.Message}";
            }
            finally
            {
                _currentLobby = null;
            }
        }

        StopHeartbeat();
    }

    #endregion

    #region Lobby Management

    public async void Play()
    {
        m_ConnectionAttempts++;
        UpdateAnalytics();

        ManageButtons(false);
        StartStatusAnimation();

        try
        {
            // Try to find and join existing lobby
            List<Lobby> lobbies = await QueryLobbies();
            bool joined = false;

            if (lobbies != null && lobbies.Count > 0)
            {
                LogDebug($"Found {lobbies.Count} lobbies");
                foreach (Lobby lobby in lobbies)
                {
                    if (await TryJoinLobby(lobby))
                    {
                        joined = true;
                        break;
                    }
                }
            }

            if (!joined)
            {
                LogDebug("No available lobbies or join failed, hosting new game");
                await StartHost();
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"Play failed: {e.Message}");
            ReturnToMenuWithError("Connection failed. Try again.");
            m_LastError = $"Play: {e.Message}";
            m_FailedConnections++;
            UpdateAnalytics();
        }
    }

    private async Task<bool> TryJoinLobby(Lobby lobby)
    {
        int attempts = 0;
        while (attempts < MAX_JOIN_ATTEMPTS)
        {
            attempts++;
            if (await StartClient(lobby))
            {
                return true;
            }
            await Task.Delay(1000); // Wait before retrying
        }
        return false;
    }

    private void StartStatusAnimation()
    {
        if (_statusCoroutine != null) StopCoroutine(_statusCoroutine);
        _statusCoroutine = StartCoroutine(StatusAnimation());
    }

    private IEnumerator StatusAnimation()
    {
        m_matchFindingStatusText.gameObject.SetActive(true);
        string[] statuses = { "Finding Match.", "Finding Match..", "Finding Match..." };
        int index = 0;

        while (true)
        {
            m_matchFindingStatusText.text = statuses[index];
            index = (index + 1) % statuses.Length;
            yield return new WaitForSeconds(0.5f);
        }
    }

    private void StopStatusAnimation()
    {
        if (_statusCoroutine != null)
        {
            StopCoroutine(_statusCoroutine);
            _statusCoroutine = null;
        }
        m_matchFindingStatusText.gameObject.SetActive(false);
    }

    public async Task<List<Lobby>> QueryLobbies()
    {
        try
        {
            QueryLobbiesOptions options = new QueryLobbiesOptions
            {
                Filters = new List<QueryFilter>
                {
                    new QueryFilter(
                        field: QueryFilter.FieldOptions.MaxPlayers,
                        op: QueryFilter.OpOptions.EQ,
                        value: "2"),
                    new QueryFilter(
                        field: QueryFilter.FieldOptions.LastUpdated,
                        op: QueryFilter.OpOptions.GE,
                        value: DateTime.UtcNow.AddMinutes(-5).ToString("O"))
                },
                Order = new List<QueryOrder>
                {
                    new QueryOrder(false, QueryOrder.FieldOptions.Created)
                }
            };

            QueryResponse response = await LobbyService.Instance.QueryLobbiesAsync(options);
            List<Lobby> validLobbies = new List<Lobby>();

            foreach (var lobby in response.Results)
            {
                LogDebug($"Found Lobby: {lobby.Name}, Slots: {lobby.AvailableSlots}/{lobby.MaxPlayers}");

                if (lobby.AvailableSlots > 0 &&
                    lobby.Data != null &&
                    lobby.Data.ContainsKey("joinCode") &&
                    lobby.Players != null)
                {
                    validLobbies.Add(lobby);
                }
            }
            return validLobbies;
        }
        catch (Exception e)
        {
            Debug.LogError($"Lobby query failed: {e.Message}");
            m_LastError = $"Query: {e.Message}";
            return null;
        }
    }

    private void StartHeartbeat()
    {
        if (_heartbeatCoroutine != null) StopCoroutine(_heartbeatCoroutine);
        _heartbeatCoroutine = StartCoroutine(HeartbeatLobby());
    }

    private IEnumerator HeartbeatLobby()
    {
        while (_currentLobby != null)
        {
            yield return new WaitForSeconds(LOBBY_HEARTBEAT_INTERVAL);
            try
            {
                LobbyService.Instance.SendHeartbeatPingAsync(_currentLobby.Id);
                LogDebug("Lobby heartbeat sent");
            }
            catch (LobbyServiceException e)
            {
                Debug.LogError($"Heartbeat failed: {e.Message}");
                m_LastError = $"Heartbeat: {e.Message}";
                _currentLobby = null;
            }
        }
    }

    private void StopHeartbeat()
    {
        if (_heartbeatCoroutine != null)
        {
            StopCoroutine(_heartbeatCoroutine);
            _heartbeatCoroutine = null;
        }
    }

    #endregion

    #region Connection Methods

    public async Task<bool> StartClient(Lobby targetLobby)
    {
        try
        {
            if (!targetLobby.Data.TryGetValue("joinCode", out var codeData))
            {
                Debug.LogError("Lobby missing join code");
                return false;
            }

            string joinCode = codeData.Value;
            LogDebug($"Joining relay with code: {joinCode}");

            // Timeout implementation
            var joinTask = RelayService.Instance.JoinAllocationAsync(joinCode);
            if (await Task.WhenAny(joinTask, Task.Delay(TimeSpan.FromSeconds(CONNECTION_TIMEOUT))) != joinTask)
            {
                Debug.LogError("Relay join timed out");
                return false;
            }

            JoinAllocation allocation = await joinTask;
            LogDebug($"Relay joined in {(DateTime.Now - m_StartTime).TotalMilliseconds}ms");

            // Add approval payload before connecting
            string joinToken = targetLobby.Data["joinCode"].Value;
            NetworkManager.Singleton.NetworkConfig.ConnectionData =
                System.Text.Encoding.ASCII.GetBytes(joinToken);

            // Disable auto-spawning
            NetworkManager.Singleton.NetworkConfig.AutoSpawnPlayerPrefabClientSide = false;

            // Add scene change handler
            NetworkManager.Singleton.SceneManager.OnLoadComplete += OnSceneLoaded;

            ConfigureClientTransport(allocation);

            if (!NetworkManager.Singleton.StartClient())
            {
                Debug.LogError("Netcode failed to start client");
                return false;
            }

            // Store joined lobby reference
            _currentLobby = targetLobby;
            m_MenuObject.SetActive(false);
            StopStatusAnimation();
            return true;
        }
        catch (RelayServiceException e)
        {
            Debug.LogError($"Relay join failed: {e.Reason} - {e.Message}");
            m_LastError = $"RelayJoin: {e.Reason}";

            // Remove stale lobby if we're the last player
            if (e.Reason == RelayExceptionReason.JoinCodeNotFound)
            {
                LogDebug("Removing stale lobby reference");
                _currentLobby = null;
            }
            return false;
        }
        catch (Exception e)
        {
            Debug.LogError($"Client connection failed: {e.Message}");
            m_LastError = $"ClientConn: {e.Message}";
            return false;
        }
    }

    public async Task<bool> StartHost()
    {
        try
        {
            LogDebug("Creating relay allocation...");
            m_RelayCreateTime = DateTime.Now;

            // Create relay allocation
            var allocationTask = RelayService.Instance.CreateAllocationAsync(2);
            if (await Task.WhenAny(allocationTask, Task.Delay(TimeSpan.FromSeconds(CONNECTION_TIMEOUT))) != allocationTask)
            {
                Debug.LogError("Relay creation timed out");
                return false;
            }

            Allocation allocation = await allocationTask;
            string joinCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);

            LogDebug($"Relay created in {(DateTime.Now - m_RelayCreateTime).TotalMilliseconds}ms");
            LogDebug($"Join code: {joinCode}");

            // Create lobby
            LogDebug("Creating lobby...");
            m_LobbyCreateTime = DateTime.Now;

            CreateLobbyOptions options = new CreateLobbyOptions
            {
                IsPrivate = false,
                Data = new Dictionary<string, DataObject>
                {
                    { "joinCode", new DataObject(DataObject.VisibilityOptions.Public, joinCode) }
                }
            };

            _currentLobby = await LobbyService.Instance.CreateLobbyAsync(
                "Lobby_" + UnityEngine.Random.Range(100, 999),
                2,
                options
            );

            LogDebug($"Lobby created in {(DateTime.Now - m_LobbyCreateTime).TotalMilliseconds}ms");

            StartHeartbeat();

            // Disable auto-spawning
            NetworkManager.Singleton.NetworkConfig.AutoSpawnPlayerPrefabClientSide = false;

            // Enable connection approval
            NetworkManager.Singleton.NetworkConfig.ConnectionApproval = true;
            NetworkManager.Singleton.ConnectionApprovalCallback = ApprovalCheck;

            ConfigureHostTransport(allocation);

            if (!NetworkManager.Singleton.StartHost())
            {
                Debug.LogError("Netcode failed to start host");
                await CleanupLobby();
                return false;
            }

            // Add scene change handler
            NetworkManager.Singleton.SceneManager.OnLoadComplete += OnSceneLoaded;

            // Synchronized scene loading
            NetworkManager.Singleton.SceneManager.LoadScene(
                "GamePlay",
                UnityEngine.SceneManagement.LoadSceneMode.Additive
            );

            m_MenuObject.SetActive(false);
            StopStatusAnimation();
            return true;
        }
        catch (RelayServiceException e)
        {
            Debug.LogError($"Relay creation failed: {e.Reason} - {e.Message}");
            m_LastError = $"RelayCreate: {e.Reason}";
            await CleanupLobby();
            return false;
        }
        catch (Exception e)
        {
            Debug.LogError($"Host setup failed: {e.Message}");
            m_LastError = $"HostSetup: {e.Message}";
            await CleanupLobby();
            return false;
        }
    }

    private void OnSceneLoaded(ulong clientId, string sceneName, LoadSceneMode loadSceneMode)
    {
        // Only handle the gameplay scene
        if (sceneName != "GamePlay") return;

        LogDebug($"Scene loaded for client: {clientId}");

        // Set the new scene as active for all clients
        var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByName("GamePlay");
        if (scene.IsValid())
        {
            UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);
            LogDebug($"Set active scene to: {scene.name}");
        }

        // Get LevelGenerator reference
        LevelGenerator levelGen = FindFirstObjectByType<LevelGenerator>();

        if (levelGen != null && levelGen.levelGenerated)
        {
            SpawnPlayerForClient(clientId);
        }
        else
        {
            // Wait for level generation
            StartCoroutine(WaitForLevelGen(clientId));
        }

        // Hide menu for local client
        if (clientId == NetworkManager.Singleton.LocalClientId)
        {
            m_MenuObject.SetActive(false);
        }
    }

    private IEnumerator WaitForLevelGen(ulong clientId)
    {
        LevelGenerator levelGen = FindFirstObjectByType<LevelGenerator>();
        while (levelGen == null || !levelGen.levelGenerated)
        {
            yield return new WaitForSeconds(0.1f);
            levelGen = FindFirstObjectByType<LevelGenerator>();
        }
        SpawnPlayerForClient(clientId);
    }

    private void SpawnPlayerForClient(ulong clientId)
    {
        if (!NetworkManager.Singleton.IsServer) return;

        // Get spawn position
        Vector3 spawnPosition = GameController.Instance.model.spawnPoint.position;

        // Spawn player prefab
        GameObject player = Instantiate(
            m_PlayerPrefab,
            spawnPosition,
            Quaternion.identity
        );

        NetworkObject playerNetworkObject = player.GetComponent<NetworkObject>();
        playerNetworkObject.SpawnAsPlayerObject(clientId, true);

        LogDebug($"Spawned player for client: {clientId}");

        m_PlayerControls.SetActive(true);
    }

    private void ApprovalCheck(
    NetworkManager.ConnectionApprovalRequest request,
    NetworkManager.ConnectionApprovalResponse response)
    {
        try
        {
            // 1. Get the join token from the client
            string clientJoinToken = System.Text.Encoding.ASCII.GetString(request.Payload);

            // 2. Get the expected token from lobby data
            string serverJoinToken = _currentLobby.Data["joinCode"].Value;

            LogDebug($"Approval check: ClientToken={clientJoinToken}, ServerToken={serverJoinToken}");

            // 3. Validate tokens match
            if (clientJoinToken == serverJoinToken)
            {
                response.Approved = true;
                response.CreatePlayerObject = false; // We'll spawn manually
                LogDebug($"Client approved: {request.ClientNetworkId}");
            }
            else
            {
                response.Approved = false;
                response.Reason = "Invalid connection token";
                LogDebug($"Rejected client: Invalid token {clientJoinToken}");
            }
        }
        catch (Exception e)
        {
            response.Approved = false;
            response.Reason = "Approval error";
            Debug.LogError($"Approval failed: {e.Message}");
        }

        response.Pending = false;
    }

    private void ConfigureHostTransport(Allocation allocation)
    {
        var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transport.SetRelayServerData(
            allocation.RelayServer.IpV4,
            (ushort)allocation.RelayServer.Port,
            allocation.AllocationIdBytes,
            allocation.Key,
            allocation.ConnectionData,
            isSecure: true
        );
    }

    private void ConfigureClientTransport(JoinAllocation allocation)
    {
        var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transport.SetRelayServerData(
            allocation.RelayServer.IpV4,
            (ushort)allocation.RelayServer.Port,
            allocation.AllocationIdBytes,
            allocation.Key,
            allocation.ConnectionData,
            isSecure: true
        );
    }

    #endregion

    #region UI Methods

    void ManageButtons(bool state)
    {
        m_StartButton.gameObject.SetActive(state);
    }

    void UpdateStatusText(string message)
    {
        StopStatusAnimation();
        m_matchFindingStatusText.text = message;
        m_matchFindingStatusText.gameObject.SetActive(true);
    }

    void ReturnToMenuWithError(string error)
    {
        StopStatusAnimation();
        m_matchFindingStatusText.text = error;
        m_matchFindingStatusText.gameObject.SetActive(true);
        m_MenuObject.SetActive(true);
        ManageButtons(true);
    }

    void LogDebug(string message)
    {
#if UNITY_EDITOR
        string timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        m_DebugText.text = $"[{timestamp}] {message}\n" + m_DebugText.text;

        // Keep debug log from growing too large
        if (m_DebugText.text.Length > 5000)
        {
            m_DebugText.text = m_DebugText.text.Substring(0, 4000);
        }
#endif
    }

    void UpdateAnalytics()
    {
        TimeSpan uptime = DateTime.Now - m_StartTime;
        string successRate = m_ConnectionAttempts > 0 ?
            $"{100 - (m_FailedConnections * 100 / m_ConnectionAttempts)}%" :
            "N/A";

        m_AnalyticsText.text = $"Connections: {m_ConnectionAttempts}\n" +
                               $"Failed: {m_FailedConnections}\n" +
                               $"Success: {successRate}\n" +
                               $"Uptime: {uptime:mm\\:ss}\n" +
                               $"Last Error: {m_LastError ?? "None"}";
    }

    #endregion

    #region Admin Commands

    // For testing in editor
    public void SimulateConnectionIssue()
    {
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.Shutdown();
            OnClientDisconnected(NetworkManager.Singleton.LocalClientId);
        }
    }

    public void ForceDisconnect()
    {
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.Shutdown();
            OnClientDisconnected(NetworkManager.Singleton.LocalClientId);
        }
    }

    #endregion
}