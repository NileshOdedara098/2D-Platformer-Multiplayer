using Platformer.Mechanics;
using Platformer.Networking;
using Platformer.UI;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

[Serializable]
public class CustomMatchProperties
{
    public bool IsHost;
    public string JoinCode;
}

public class MatchMakerManager : MonoBehaviour
{
    public static MatchMakerManager Instance = null;

    #region Variables

    [Header("Multi-Room Dedicated Server Mode")]
    [Tooltip("When enabled and a RoomClientConnector is present, Play() connects to the multi-room dedicated server instead of UGS Relay/Lobby.")]
    [SerializeField] private bool useDedicatedServerMultiRoom = true;

    [SerializeField] private GameObject m_PlayerPrefab;
    [SerializeField] private DebugPanelUI m_DebugPrefab;
    [SerializeField] private GameObject m_PlayerControlsPrefab;

    [HideInInspector] public GameObject m_PlayerControls;
    [SerializeField] Canvas m_MenuObject;
    [SerializeField] Button m_StartButton;
    [SerializeField] Text m_matchFindingStatusText;

    // Analytics   
    private DateTime m_StartTime;
    private DateTime m_RelayCreateTime;
    private int m_ConnectionAttempts;
    private int m_FailedConnections;
    private string m_LastError;

    // Debug panel
    private DebugPanelUI m_DebugPanel;

    // Matchmaking    
    private CancellationTokenSource _pollingCts;
    private Coroutine _statusCoroutine;
    private string _joinCode;

    // Add this variable to track player spawning
    private bool _playersSpawned = false;
    // Add new variable
    public bool _gameEnded = false;

    #endregion

    #region Unity Default Methods

    async void Awake()
    {
#if UNITY_SERVER
        // Headless dedicated servers use MultiRoomManager directly (no client UI, controls, or anonymous auth).
        gameObject.SetActive(false);
        return;
#else
        if (Instance == null)
        {
            Instance = this;
            DontDestroyOnLoad(gameObject);

            // Spawn and assign prefabs
            m_PlayerControls = Instantiate(m_PlayerControlsPrefab);
            m_DebugPanel = Instantiate(m_DebugPrefab);
            DontDestroyOnLoad(m_PlayerControls);
            DontDestroyOnLoad(m_DebugPanel);
        }
        else
        {
            Destroy(gameObject);
            return;
        }

        // Initialize analytics
        m_StartTime = DateTime.Now;
        m_ConnectionAttempts = 0;
        m_FailedConnections = 0;

        // Debug panel (hidden by default so gameplay is unobstructed; toggle with backtick ` in Editor).
        if (m_DebugPanel != null)
        {
            m_DebugPanel.gameObject.SetActive(false);
        }

        // Event system setup
        if (!FindAnyObjectByType<EventSystem>())
        {
            var inputType = typeof(InputSystemUIInputModule);
            var eventSystem = new GameObject("EventSystem", typeof(EventSystem), inputType);
            eventSystem.transform.SetParent(transform);
        }

        // Services initialization (only needed for legacy Relay/Lobby mode)
        if (useDedicatedServerMultiRoom && (RoomClientConnector.Instance != null || FindAnyObjectByType<RoomClientConnector>() != null))
        {
            UpdateAnalytics();
            return;
        }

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
#endif
    }

    void Start()
    {
#if UNITY_SERVER
        return;
#else
        if (m_StartButton != null)
            m_StartButton.onClick.AddListener(OnPlayButtonClicked);

        if (RoomClientConnector.Instance != null && useDedicatedServerMultiRoom)
        {
            RoomClientConnector.Instance.OnConnected += HandleMultiRoomConnected;
            RoomClientConnector.Instance.OnConnectionRejected += HandleMultiRoomRejected;
            RoomClientConnector.Instance.OnDisconnected += HandleMultiRoomDisconnected;
        }

        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;
        }
#endif
    }

    void OnDestroy()
    {
        if (m_StartButton != null)
            m_StartButton.onClick.RemoveListener(OnPlayButtonClicked);

        if (RoomClientConnector.Instance != null)
        {
            RoomClientConnector.Instance.OnConnected -= HandleMultiRoomConnected;
            RoomClientConnector.Instance.OnConnectionRejected -= HandleMultiRoomRejected;
            RoomClientConnector.Instance.OnDisconnected -= HandleMultiRoomDisconnected;
        }

        // Cancel any ongoing polling
        if (_pollingCts != null)
        {
            _pollingCts.Cancel();
            _pollingCts.Dispose();
        }

        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
            NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnectedForHost;
        }
    }

    private void OnPlayButtonClicked()
    {
        Play();
    }

    private void HandleMultiRoomConnected()
    {
        StopStatusAnimation();
        if (GameUIStateMachine.Instance != null)
        {
            string roomCode = RoomClientConnector.Instance != null ? RoomClientConnector.Instance.ActiveRoomCode : null;
            int count = NetworkManager.Singleton != null ? NetworkManager.Singleton.ConnectedClientsIds.Count : 1;
            GameUIStateMachine.Instance.ShowLobby(roomCode, count, 4);
        }
        else if (m_MenuObject != null)
        {
            m_MenuObject.enabled = false;
        }
    }

    private void HandleMultiRoomRejected(string reason)
    {
        m_FailedConnections++;
        m_LastError = reason;
        ReturnToMenuWithError(string.IsNullOrEmpty(reason) ? "Connection rejected." : reason);
        UpdateAnalytics();
    }

    private void HandleMultiRoomDisconnected(string reason)
    {
        if (_gameEnded) return;
        m_FailedConnections++;
        m_LastError = reason;
        ReturnToMenuWithError(string.IsNullOrEmpty(reason) ? "Connection lost. Try again." : reason);
        UpdateAnalytics();
    }

    void Update()
    {
#if UNITY_EDITOR
        // Toggle debug panel with backtick (`) using Input System.
        if (m_DebugPanel != null && Keyboard.current != null && Keyboard.current.backquoteKey.wasPressedThisFrame)
        {
            m_DebugPanel.gameObject.SetActive(!m_DebugPanel.gameObject.activeSelf);
        }
#endif
    }

    #endregion

    #region Connection Management

    private void OnClientDisconnected(ulong clientId)
    {
        if (_gameEnded) return; // Skip if game already ended
        if (clientId != NetworkManager.Singleton.LocalClientId) return;

        Debug.Log("Disconnected from server");
        NetworkManager.Singleton.Shutdown();

        // Return to menu
        if (GameUIStateMachine.Instance != null)
        {
            GameUIStateMachine.Instance.ShowDisconnected("Connection lost. Try again.");
        }
        else
        {
            m_MenuObject.enabled = (true);
            ManageButtons(true);
            UpdateStatusText("Connection lost. Try again.");
        }
        m_FailedConnections++;
        m_LastError = "Disconnected";
        UpdateAnalytics();
    }

    #endregion

    #region Matchmaking

    public async void Play()
    {
        m_ConnectionAttempts++;
        UpdateAnalytics();

        if (useDedicatedServerMultiRoom && RoomClientConnector.Instance != null)
        {
            ManageButtons(false);
            if (GameUIStateMachine.Instance != null)
            {
                GameUIStateMachine.Instance.ShowMatchmaking("Joining Room...");
            }
            StartStatusAnimation();
            bool started = await RoomClientConnector.Instance.ConnectQuickMatchAsync();
            if (!started)
            {
                ManageButtons(true);
            }
            return;
        }

        ManageButtons(false);
        if (GameUIStateMachine.Instance != null)
        {
            GameUIStateMachine.Instance.ShowMatchmaking("Finding Match...");
        }
        StartStatusAnimation();

        try
        {
            LogDebug("Starting matchmaking process");
            _pollingCts = new CancellationTokenSource();

            // First, try to find existing matches to join
            bool joined = await TryJoinExistingMatch();

            if (!joined)
            {
                // If no matches found, become host
                LogDebug("No existing matches found, becoming host");
                await BecomeHostAndCreateTicket();
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"Matchmaking failed: {e.Message}");
            ReturnToMenuWithError("Matchmaking failed. Try again.");
            m_LastError = $"Matchmaking: {e.Message}";
            m_FailedConnections++;
            UpdateAnalytics();
        }
    }

    private async Task<bool> TryJoinExistingMatch()
    {
        try
        {
            LogDebug("Looking for existing matches...");

            // Query for available lobbies/tickets
            var lobbies = await QueryAvailableMatches();

            if (lobbies != null && lobbies.Count > 0)
            {
                LogDebug($"Found {lobbies.Count} potential matches");

                // Try to join each available match
                foreach (var lobby in lobbies)
                {
                    if (await TryJoinMatch(lobby))
                    {
                        LogDebug("Successfully joined existing match");
                        return true;
                    }
                }
            }

            LogDebug("No joinable matches found");
            return false;
        }
        catch (Exception e)
        {
            Debug.LogError($"Match search failed: {e.Message}");
            return false;
        }
    }

    private async Task<List<Lobby>> QueryAvailableMatches()
    {
        try
        {
            // Query for public lobbies that have available slots
            QueryResponse response = await LobbyService.Instance.QueryLobbiesAsync(new QueryLobbiesOptions
            {
                Count = 5, // Get up to 5 lobbies
                Filters = new List<QueryFilter>
                {
                    new QueryFilter(
                        field: QueryFilter.FieldOptions.AvailableSlots,
                        op: QueryFilter.OpOptions.GT,
                        value: "0"),
                    new QueryFilter(
                        field: QueryFilter.FieldOptions.IsLocked,
                        op: QueryFilter.OpOptions.EQ,
                        value: "0")
                }
            });

            return response.Results;
        }
        catch (Exception e)
        {
            Debug.LogError($"Lobby query failed: {e.Message}");
            return null;
        }
    }

    private async Task<bool> TryJoinMatch(Lobby lobby)
    {
        try
        {
            LogDebug($"Attempting to join match: {lobby.Name}");

            // Get join code from lobby data
            if (lobby.Data != null && lobby.Data.TryGetValue("joinCode", out var joinCodeData))
            {
                string joinCode = joinCodeData.Value;

                // Join as client
                JoinAllocation allocation = await RelayService.Instance.JoinAllocationAsync(joinCode);

                // Configure transport
                NetworkManager.Singleton.GetComponent<UnityTransport>().SetClientRelayData(
                    allocation.RelayServer.IpV4,
                    (ushort)allocation.RelayServer.Port,
                    allocation.AllocationIdBytes,
                    allocation.Key,
                    allocation.ConnectionData,
                    allocation.HostConnectionData
                );

                // Start client
                StartClient();

                return true;
            }
            return false;
        }
        catch (Exception e)
        {
            Debug.LogError($"Failed to join match: {e.Message}");
            return false;
        }
    }

    private async Task BecomeHostAndCreateTicket()
    {
        try
        {
            // First, create relay allocation
            Allocation allocation = await RelayService.Instance.CreateAllocationAsync(3);
            _joinCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
            LogDebug($"Created relay allocation. Join code: {_joinCode}");

            // Add null check for NetworkManager.Singleton
            if (NetworkManager.Singleton == null)
            {
                Debug.LogError("NetworkManager.Singleton is null! Cannot configure transport.");
                return;
            }

            // Configure host transport
            NetworkManager.Singleton.GetComponent<UnityTransport>().SetHostRelayData(
                allocation.RelayServer.IpV4,
                (ushort)allocation.RelayServer.Port,
                allocation.AllocationIdBytes,
                allocation.Key,
                allocation.ConnectionData
            );

            // Create lobby to advertise the match
            await CreateMatchLobby();

            // Start host WITHOUT loading scene
            StartHostOnly();

            // Register for client connections
            NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnectedForHost;
            if (GameUIStateMachine.Instance != null)
            {
                GameUIStateMachine.Instance.ShowLobby(_joinCode, 1, 2);
            }
            LogDebug("Host waiting for client connection...");
        }
        catch (Exception e)
        {
            Debug.LogError($"Host setup failed: {e.Message}");
            throw;
        }
    }

    private void OnClientConnectedForHost(ulong clientId)
    {
        // Skip host's own connection
        if (clientId == NetworkManager.Singleton.LocalClientId) return;

        LogDebug($"Client connected: {clientId}. Loading game scene...");

        // Unregister callback to prevent multiple triggers
        NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnectedForHost;

        // Load scene for all connected clients
        NetworkManager.Singleton.SceneManager.LoadScene(
            "GamePlay",
            LoadSceneMode.Additive
        );
    }

    private async Task CreateMatchLobby()
    {
        try
        {
            LogDebug("Creating match lobby...");

            // Create lobby with join code
            CreateLobbyOptions options = new CreateLobbyOptions
            {
                IsLocked = false,
                IsPrivate = false,
                Data = new Dictionary<string, DataObject>
                {
                    { "joinCode", new DataObject(DataObject.VisibilityOptions.Public, _joinCode) }
                }
            };

            var lobby = await LobbyService.Instance.CreateLobbyAsync(
                $"Match_{UnityEngine.Random.Range(1000, 9999)}",
                2,
                options
            );

            LogDebug($"Created lobby: {lobby.Name} with join code: {_joinCode}");
        }
        catch (Exception e)
        {
            Debug.LogError($"Lobby creation failed: {e.Message}");
        }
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

    #endregion

    #region Host and Client Setup

    private void StartHostOnly()
    {
        try
        {
            LogDebug("[StartHostOnly] Starting host setup without scene load");

            // 1. Check NetworkManager singleton
            if (NetworkManager.Singleton == null)
            {
                LogDebugError("NetworkManager.Singleton is null! Cannot start host.");
                return;
            }
            LogDebug("[NetworkManager] Singleton reference is valid");

            // 2. Access NetworkConfig
            if (NetworkManager.Singleton.NetworkConfig == null)
            {
                LogDebugError("NetworkManager.NetworkConfig is null!");
                return;
            }
            LogDebug("[NetworkConfig] Reference is valid");

            // 3. Configure auto-spawning
            NetworkManager.Singleton.NetworkConfig.AutoSpawnPlayerPrefabClientSide = false;
            LogDebug("[NetworkConfig] AutoSpawnPlayerPrefabClientSide set to false");

            // 4. Configure connection approval
            NetworkManager.Singleton.NetworkConfig.ConnectionApproval = true;
            LogDebug("[NetworkConfig] ConnectionApproval enabled");

            NetworkManager.Singleton.ConnectionApprovalCallback = ApprovalCheck;
            LogDebug("[NetworkManager] ConnectionApprovalCallback set");

            // 6. Start host
            LogDebug("[NetworkManager] Starting host...");
            if (!NetworkManager.Singleton.StartHost())
            {
                throw new Exception("Netcode failed to start host");
            }
            LogDebug("[NetworkManager] Host started successfully");

            // 5. Register scene load handler
            NetworkManager.Singleton.SceneManager.OnLoadComplete += OnSceneLoaded;
            LogDebug("[SceneManager] OnLoadComplete handler added");
            LogDebug("[HostSetup] Host started waiting for client");
        }
        catch (Exception e)
        {
            LogDebugError($"Host setup failed: {e.Message}");
            LogDebugError($"Stack trace: {e.StackTrace}");

            if (e is NullReferenceException nre)
            {
                LogDebugError($"Null reference: {nre.Message}");
            }

            throw;
        }
    }

    private void StartClient()
    {
        try
        {
            // Disable auto-spawning
            NetworkManager.Singleton.NetworkConfig.AutoSpawnPlayerPrefabClientSide = false;

            if (!NetworkManager.Singleton.StartClient())
            {
                throw new Exception("Netcode failed to start client");
            }

            // Register scene load handler
            NetworkManager.Singleton.SceneManager.OnLoadComplete += OnSceneLoaded;
        }
        catch (Exception e)
        {
            Debug.LogError($"Client setup failed: {e.Message}");
            throw;
        }
    }

    #endregion

    #region Scene and Player Management

    private async void OnSceneLoaded(ulong clientId, string sceneName, LoadSceneMode loadSceneMode)
    {
        // Update UI for local player
        if (clientId == NetworkManager.Singleton.LocalClientId)
        {
            if (GameUIStateMachine.Instance != null)
            {
                string activeCode = RoomClientConnector.Instance != null ? RoomClientConnector.Instance.ActiveRoomCode : _joinCode;
                int count = NetworkManager.Singleton != null ? NetworkManager.Singleton.ConnectedClientsIds.Count : 1;
                GameUIStateMachine.Instance.UpdateLobbyInfo(activeCode, count, 4);
                GameUIStateMachine.Instance.StartCountdown(3);
            }
            else if (m_MenuObject != null)
            {
                LogDebug("[UI] Hiding menu object");
                m_MenuObject.enabled = (false);
            }
            else
            {
                LogDebugWarning("[UI] m_MenuObject is null - cannot hide menu");
            }
            StopStatusAnimation();
        }

        if (sceneName != "GamePlay") return;

        try
        {
            // Set active scene for local client
            if (clientId == NetworkManager.Singleton.LocalClientId)
            {
                var scene = SceneManager.GetSceneByName("GamePlay");
                if (!scene.isLoaded)
                {
                    await Task.Delay(100);
                }

                SceneManager.SetActiveScene(scene);
                LogDebug($"Scene set active for client: {clientId}");
            }

            // Server: Spawn players only once when server loads the scene
            if (NetworkManager.Singleton.IsServer &&
                clientId == NetworkManager.Singleton.LocalClientId &&
                !_playersSpawned)
            {
                LogDebug("Server loading scene - spawning players");
                await WaitForLevelGenAndSpawnAll();
                _playersSpawned = true; // Mark players as spawned
            }
        }
        catch (Exception ex)
        {
            LogDebug($"Scene load error: {ex.Message}");
        }
    }

    private async Task WaitForLevelGenAndSpawnAll()
    {
        LogDebug("Host: Waiting for level generation...");
        LevelGenerator levelGen = null;
        int attempts = 0;

        while (attempts < 30)
        {
            levelGen = FindAnyObjectByType<LevelGenerator>();
            if (levelGen != null && levelGen.levelGenerated)
            {
                LogDebug("Level generation complete. Spawning players...");
                break;
            }

            await Task.Delay(100);
            attempts++;
            LogDebug($"Waiting for LevelGenerator... Attempt {attempts}");
        }

        if (levelGen == null || !levelGen.levelGenerated)
        {
            LogDebugError("Level generation failed or timed out");
            return;
        }

        // Spawn players for all connected clients
        foreach (ulong client in NetworkManager.Singleton.ConnectedClientsIds)
        {
            SpawnPlayerForClient(client);
        }
    }

    private void SpawnPlayerForClient(ulong clientId)
    {
        if (!NetworkManager.Singleton.IsServer) return;

        Vector3 spawnPosition = GameController.Instance.model.spawnPoint.position;

        GameObject player = Instantiate(
            m_PlayerPrefab,
            spawnPosition,
            Quaternion.identity
        );

        NetworkObject playerNetworkObject = player.GetComponent<NetworkObject>();
        playerNetworkObject.SpawnAsPlayerObject(clientId, true);

        LogDebug($"Spawned player for client: {clientId}");
    }

    private void ApprovalCheck(
        NetworkManager.ConnectionApprovalRequest request,
        NetworkManager.ConnectionApprovalResponse response)
    {
        try
        {
            LogDebug($"Approval request from client: {request.ClientNetworkId}");
            response.Approved = true;
            response.CreatePlayerObject = false;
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

    #endregion

    #region UI Methods

    /// <summary>
    /// Triggers the end-of-match UI and delayed return to menu on this client.
    /// Invoked from networked <see cref="VictoryZone"/> / <see cref="GameController"/> RPCs
    /// (because <see cref="MatchMakerManager"/> is a MonoBehaviour, NGO RPC attributes do not fire on it).
    /// </summary>
    public void HandleGameEnd(ulong winnerId)
    {
        if (_gameEnded) return;
        _gameEnded = true;

        bool isWinner = (NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClientId == winnerId);
        StartCoroutine(ShowGameResult(isWinner, 3f));
        StartCoroutine(ReturnToMenuAfterDelay(10f));
    }

    private IEnumerator ShowGameResult(bool isWinner, float delay)
    {
        yield return new WaitForSeconds(delay);

        if (GameUIStateMachine.Instance != null)
        {
            GameUIStateMachine.Instance.ShowRoundOver(isWinner, "Returning to menu...");
        }
        else
        {
            // Show menu with result text
            m_MenuObject.enabled = (true);

            UpdateStatusText(isWinner ? "You Win!!!" : "You Lose!!!");

            // Disable play button
            ManageButtons(false);
        }
    }

    private IEnumerator ReturnToMenuAfterDelay(float delay)
    {
        yield return new WaitForSeconds(delay);

        // Shutdown network cleanly without triggering an error banner
        if (RoomClientConnector.Instance != null)
        {
            RoomClientConnector.Instance.Disconnect(string.Empty);
        }
        else if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.Shutdown();
        }

        // Reload main menu
        SceneManager.LoadScene(0);

        // Reset state
        ResetAfterGameEnd();
    }

    private void ResetAfterGameEnd()
    {
        _gameEnded = false;
        _playersSpawned = false;
        ManageButtons(true);
        if (m_matchFindingStatusText != null)
            m_matchFindingStatusText.gameObject.SetActive(false);
    }

    void ManageButtons(bool state)
    {
        m_StartButton.gameObject.SetActive(state);
    }

    void UpdateStatusText(string message)
    {
        StopStatusAnimation();
        if (m_matchFindingStatusText != null)
        {
            m_matchFindingStatusText.text = message;
            m_matchFindingStatusText.gameObject.SetActive(true);
        }
    }

    void ReturnToMenuWithError(string error)
    {
        StopStatusAnimation();

        if (GameUIStateMachine.Instance != null)
        {
            GameUIStateMachine.Instance.ShowDisconnected(error);
            ManageButtons(true);
            return;
        }

        if (m_matchFindingStatusText != null)
        {
            m_matchFindingStatusText.text = error;
            m_matchFindingStatusText.gameObject.SetActive(true);
        }

        if (m_MenuObject != null)
        {
            m_MenuObject.enabled = (true);
        }

        ManageButtons(true);
    }

    void LogDebug(string message)
    {
        string timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        string logEntry = $"[{timestamp}] {message}";
        Debug.Log(logEntry);

#if UNITY_EDITOR
        // Add null check for destroyed UI objects
        if (m_DebugPanel != null && m_DebugPanel.m_DebugText != null)
        {
            m_DebugPanel.m_DebugText.text = logEntry + "\n" + m_DebugPanel.m_DebugText.text;
            if (m_DebugPanel.m_DebugText.text.Length > 10000)
            {
                m_DebugPanel.m_DebugText.text = m_DebugPanel.m_DebugText.text.Substring(0, 8000);
            }
        }
#endif
    }

    private void LogDebugError(string message)
    {
        Debug.LogError(message);
        LogDebug($"[ERROR] {message}");
    }

    private void LogDebugWarning(string message)
    {
        Debug.LogWarning(message);
        LogDebug($"[WARNING] {message}");
    }

    void UpdateAnalytics()
    {
        if (m_DebugPanel == null || m_DebugPanel.m_AnalyticsText == null) return;

        TimeSpan uptime = DateTime.Now - m_StartTime;
        string successRate = m_ConnectionAttempts > 0 ?
            $"{100 - (m_FailedConnections * 100 / m_ConnectionAttempts)}%" :
            "N/A";

        m_DebugPanel.m_AnalyticsText.text =
            $"Connections: {m_ConnectionAttempts}\n" +
            $"Failed: {m_FailedConnections}\n" +
            $"Success: {successRate}\n" +
            $"Uptime: {uptime:mm\\:ss}\n" +
            $"Last Error: {m_LastError ?? "None"}";
    }

    #endregion

    #region Admin Commands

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