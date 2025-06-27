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
using System.Text;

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
            _currentLobby = null;
        }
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
            LogDebug("Starting matchmaking process");
            List<Lobby> lobbies = await QueryLobbies();
            bool joined = false;

            if (lobbies != null && lobbies.Count > 0)
            {
                LogDebug($"Found {lobbies.Count} lobbies");
                foreach (Lobby lobby in lobbies)
                {
                    if (ValidateJoinCode(lobby))
                    {
                        if (await TryJoinLobby(lobby))
                        {
                            joined = true;
                            break;
                        }
                    }
                    else
                    {
                        LogDebug($"Skipping lobby {lobby.Id} - invalid join code");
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

    private bool ValidateJoinCode(Lobby lobby)
    {
        if (lobby.Data != null &&
            lobby.Data.TryGetValue("joinCode", out var codeData) &&
            !string.IsNullOrEmpty(codeData.Value))
        {
            LogDebug($"Valid join code found: {codeData.Value.Substring(0, 4)}...");
            return true;
        }
        LogDebug("Invalid join code in lobby data");
        return false;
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

    private async Task HeartbeatLobbyAsync()
    {
        while (_currentLobby != null)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(LOBBY_HEARTBEAT_INTERVAL));
                await LobbyService.Instance.SendHeartbeatPingAsync(_currentLobby.Id);
                LogDebug("Lobby heartbeat successful");
            }
            catch (LobbyServiceException ex)
            {
                LogDebug($"Heartbeat failed: {ex.Reason} - {ex.Message}");
                m_LastError = $"Heartbeat: {ex.Reason}";

                if (ex.Reason == LobbyExceptionReason.LobbyNotFound &&
                    NetworkManager.Singleton.IsHost)
                {
                    LogDebug("Attempting to recreate lobby...");
                    await RecreateLobbyAsync();
                }
                else
                {
                    _currentLobby = null;
                }
            }
            catch (Exception ex)
            {
                LogDebug($"Heartbeat exception: {ex.Message}");
                m_LastError = $"Heartbeat: {ex.Message}";
                _currentLobby = null;
            }
        }
    }

    private async Task RecreateLobbyAsync()
    {
        try
        {
            LogDebug("Attempting to recreate lobby");
            string joinCode = await CreateRelayAllocation();

            _currentLobby = await LobbyService.Instance.CreateLobbyAsync(
                "RecoveryLobby_" + UnityEngine.Random.Range(100, 999),
                2,
                new CreateLobbyOptions
                {
                    IsPrivate = false,
                    Data = new Dictionary<string, DataObject>
                    {
                    { "joinCode", new DataObject(DataObject.VisibilityOptions.Public, joinCode) }
                    }
                });

            LogDebug($"Lobby recreated: {_currentLobby.Id}");
        }
        catch (Exception ex)
        {
            LogDebug($"Lobby recreation failed: {ex.Message}");
            _currentLobby = null;
        }
    }

    #endregion

    #region Connection Methods

    public async Task<bool> StartClient(Lobby targetLobby)
    {
        try
        {
            string joinCode = targetLobby.Data["joinCode"].Value;
            LogDebug($"Joining relay with code: {joinCode.Substring(0, 4)}...");

            // Set connection payload
            ConfigureConnectionPayload(joinCode);

            // Join relay allocation with timeout
            var joinTask = RelayService.Instance.JoinAllocationAsync(joinCode);
            var completedTask = await Task.WhenAny(joinTask, Task.Delay(TimeSpan.FromSeconds(CONNECTION_TIMEOUT)));

            if (completedTask != joinTask)
            {
                LogDebug("Relay join timed out");
                return false;
            }

            JoinAllocation allocation = await joinTask;
            LogDebug($"Relay joined in {(DateTime.Now - m_StartTime).TotalMilliseconds}ms");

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
            LogDebug($"Relay join failed: {e.Reason} - {e.Message}");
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
            LogDebug($"Client connection failed: {e.Message}");
            m_LastError = $"ClientConn: {e.Message}";
            return false;
        }
    }

    private void ConfigureConnectionPayload(string joinCode)
    {
        NetworkManager.Singleton.NetworkConfig.ConnectionData =
            Encoding.ASCII.GetBytes(joinCode);
        LogDebug($"Connection payload set: {joinCode.Substring(0, 4)}...");
    }

    public async Task<bool> StartHost()
    {
        try
        {
            string joinCode = await CreateRelayAllocation();

            // Create lobby with join code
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

            //await HeartbeatLobbyAsync();

            // Set connection payload
            ConfigureConnectionPayload(joinCode);

            // Disable auto-spawning
            NetworkManager.Singleton.NetworkConfig.AutoSpawnPlayerPrefabClientSide = false;

            // Enable connection approval
            NetworkManager.Singleton.NetworkConfig.ConnectionApproval = true;
            NetworkManager.Singleton.ConnectionApprovalCallback = ApprovalCheck;

            // Add scene change handler
            NetworkManager.Singleton.SceneManager.OnLoadComplete += OnSceneLoaded;

            // Synchronized scene loading
            NetworkManager.Singleton.SceneManager.LoadScene(
                "GamePlay",
                LoadSceneMode.Additive
            );

            if (!NetworkManager.Singleton.StartHost())
            {
                Debug.LogError("Netcode failed to start host");
                await CleanupLobby();
                return false;
            }

            m_MenuObject.SetActive(false);
            StopStatusAnimation();
            return true;
        }
        catch (RelayServiceException e)
        {
            LogDebug($"Relay creation failed: {e.Reason} - {e.Message}");
            m_LastError = $"RelayCreate: {e.Reason}";
            await CleanupLobby();
            return false;
        }
        catch (Exception e)
        {
            LogDebug($"Host setup failed: {e.Message}");
            m_LastError = $"HostSetup: {e.Message}";
            await CleanupLobby();
            return false;
        }
    }

    private async Task<string> CreateRelayAllocation()
    {
        try
        {
            LogDebug("Creating relay allocation...");
            m_RelayCreateTime = DateTime.Now;

            // Create relay allocation with timeout
            var allocationTask = RelayService.Instance.CreateAllocationAsync(2);
            var completedTask = await Task.WhenAny(allocationTask, Task.Delay(TimeSpan.FromSeconds(CONNECTION_TIMEOUT)));

            if (completedTask != allocationTask)
            {
                throw new TimeoutException("Relay creation timed out");
            }

            Allocation allocation = await allocationTask;
            string joinCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);

            LogDebug($"Relay created in {(DateTime.Now - m_RelayCreateTime).TotalMilliseconds}ms");
            LogDebug($"Join code: {joinCode.Substring(0, 4)}...");

            ConfigureHostTransport(allocation);
            return joinCode;
        }
        catch (Exception ex)
        {
            LogDebug($"Relay allocation failed: {ex.Message}");
            throw;
        }
    }

    private async void OnSceneLoaded(ulong clientId, string sceneName, LoadSceneMode loadSceneMode)
    {
        if (sceneName != "GamePlay") return;

        try
        {
            // Wait for scene to fully load
            var scene = SceneManager.GetSceneByName("GamePlay");
            if (!scene.isLoaded)
            {
                await Task.Delay(100);
            }

            SceneManager.SetActiveScene(scene);
            LogDebug($"Scene loaded and set active: {scene.name}");

            // Wait for LevelGenerator to be ready
            await WaitForLevelGenAndSpawn(clientId);

            if (clientId == NetworkManager.Singleton.LocalClientId)
            {
                m_MenuObject.SetActive(false);
                LogDebug("Menu hidden for local player");
            }
        }
        catch (Exception ex)
        {
            LogDebug($"Scene load error: {ex.Message}");
        }
    }

    private async Task WaitForLevelGenAndSpawn(ulong clientId)
    {
        int attempts = 0;
        LevelGenerator levelGen = null;

        while (attempts < 30) // 3 second timeout (30 * 100ms)
        {
            levelGen = FindFirstObjectByType<LevelGenerator>();
            if (levelGen != null && levelGen.levelGenerated)
            {
                LogDebug("LevelGenerator found and level generated");
                SpawnPlayerForClient(clientId);
                return;
            }

            await Task.Delay(100);
            attempts++;
            LogDebug($"Waiting for LevelGenerator... Attempt {attempts}");
        }

        LogDebug("Timeout waiting for LevelGenerator");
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

        // Only activate controls for local player
        if (clientId == NetworkManager.Singleton.LocalClientId)
        {
            m_PlayerControls.SetActive(true);
        }
    }

    private void ApprovalCheck(
    NetworkManager.ConnectionApprovalRequest request,
    NetworkManager.ConnectionApprovalResponse response)
    {
        try
        {
            LogDebug($"Approval request from client: {request.ClientNetworkId}");

            // Validate lobby exists
            if (_currentLobby == null)
            {
                response.Approved = false;
                response.Reason = "No active lobby";
                LogDebug("Rejected: No active lobby");
                return;
            }

            // Get tokens
            string clientToken = Encoding.ASCII.GetString(request.Payload);
            string serverToken = _currentLobby.Data["joinCode"].Value;

            LogDebug($"ClientToken: {clientToken.Substring(0, 4)}... | ServerToken: {serverToken.Substring(0, 4)}...");

            // Validate tokens
            if (clientToken == serverToken)
            {
                response.Approved = true;
                response.CreatePlayerObject = false;
                LogDebug($"Approved client: {request.ClientNetworkId}");
            }
            else
            {
                response.Approved = false;
                response.Reason = "Token mismatch";
                LogDebug($"Rejected: Token mismatch");
            }
        }
        catch (Exception ex)
        {
            LogDebug($"Approval exception: {ex.Message}");
            response.Approved = false;
            response.Reason = "Internal error";
        }
        finally
        {
            response.Pending = false;
        }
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
        string timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        string logEntry = $"[{timestamp}] {message}";

        // Always log to console
        Debug.Log(logEntry);

        // UI logging for editor
#if UNITY_EDITOR
        m_DebugText.text = logEntry + "\n" + m_DebugText.text;
        if (m_DebugText.text.Length > 10000)
        {
            m_DebugText.text = m_DebugText.text.Substring(0, 8000);
        }
#endif
    }

    void UpdateAnalytics()
    {
        TimeSpan uptime = DateTime.Now - m_StartTime;
        string successRate = m_ConnectionAttempts > 0 ?
            $"{100 - (m_FailedConnections * 100 / m_ConnectionAttempts)}%" :
            "N/A";

        m_AnalyticsText.text =
            $"Connections: {m_ConnectionAttempts}\n" +
            $"Failed: {m_FailedConnections}\n" +
            $"Success: {successRate}\n" +
            $"Uptime: {uptime:mm\\:ss}\n" +
            $"Last Error: {m_LastError ?? "None"}\n" +
            $"Current Lobby: {(_currentLobby?.Id.Substring(0, 8) ?? "None")}";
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