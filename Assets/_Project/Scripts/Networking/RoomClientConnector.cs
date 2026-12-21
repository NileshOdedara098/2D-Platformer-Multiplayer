using System;
using System.Text;
using System.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

namespace Platformer.Networking
{
    /// <summary>
    /// Client-side handshake and room connection manager.
    /// Encodes <c>"QUICK"</c> or <c>"CODE:XXXX"</c> into <see cref="NetworkConfig.ConnectionData"/> before calling
    /// <see cref="NetworkManager.StartClient"/>, and surfaces server rejection reasons from
    /// <see cref="NetworkManager.DisconnectReason"/> to the UI.
    /// </summary>
    [DisallowMultipleComponent]
    public class RoomClientConnector : MonoBehaviour
    {
        private const string RoomCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        public static RoomClientConnector Instance { get; private set; }

        [Header("Config Loader (Optional — auto-resolved)")]
        [SerializeField] private NetworkConfigLoader configLoader;

        [Header("URL Invite Handling")]
        [Tooltip("When true and the WebGL URL contains ?room=XXXX (with ?server=... or configured serverUrl), automatically join that private room on startup.")]
        [SerializeField] private bool autoJoinInviteRoomFromUrl = true;

        [Header("Optional UI Bindings")]
        [SerializeField] private Text statusText;
        [SerializeField] private InputField roomCodeInput;
        [SerializeField] private Button quickMatchButton;
        [SerializeField] private Button joinPrivateButton;
        [SerializeField] private Button createPrivateButton;

        public event Action<string> OnStatusChanged;
        public event Action<string> OnConnectionRejected;
        public event Action OnConnected;
        public event Action<string> OnDisconnected;
        public event Action<string> OnRoomCodeChanged;

        public bool IsConnecting { get; private set; }
        public string ActiveRoomCode { get; private set; }
        public string PendingInviteRoomCode { get; private set; }
        public string LastDisconnectReason { get; private set; }

        private bool _callbacksRegistered;
        private bool _intentionalDisconnect;

        private void Awake()
        {
#if UNITY_SERVER
            enabled = false;
            return;
#else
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
                if (configLoader == null)
                {
                    configLoader = FindAnyObjectByType<NetworkConfigLoader>();
                }
            }
#endif
        }

        private async void Start()
        {
#if !UNITY_SERVER
            if (quickMatchButton != null) quickMatchButton.onClick.AddListener(QuickMatch);
            if (joinPrivateButton != null) joinPrivateButton.onClick.AddListener(JoinPrivateFromInput);
            if (createPrivateButton != null) createPrivateButton.onClick.AddListener(CreateAndJoinPrivateRoom);

            await ApplyInviteRoomFromUrlAsync();
#endif
        }

        private async Task ApplyInviteRoomFromUrlAsync()
        {
#if UNITY_SERVER
            await Task.CompletedTask;
#else
            string inviteCode = null;
            bool endpointConfigured = false;

            if (configLoader != null)
            {
                endpointConfigured = await configLoader.EnsureLoadedAndApplyAsync(isServer: false);
                inviteCode = configLoader.InviteRoomCodeFromUrl;
            }
            else if (!string.IsNullOrWhiteSpace(Application.absoluteURL))
            {
                var dummyEndpoint = new NetworkConfigLoader.ResolvedEndpoint();
                NetworkConfigLoader.ApplyUrlQueryOverrides(Application.absoluteURL, ref dummyEndpoint, out inviteCode);
            }

            if (string.IsNullOrWhiteSpace(inviteCode))
            {
                return;
            }

            string normalized = NormalizeRoomCode(inviteCode);
            if (normalized.Length != 4)
            {
                return;
            }

            PendingInviteRoomCode = normalized;
            if (roomCodeInput != null)
            {
                roomCodeInput.text = normalized;
            }

            SetActiveRoomCode(normalized);
            SetStatus($"Invite link loaded for room {normalized}.");
            Debug.Log($"[RoomClientConnector] Detected invite room code from URL: {normalized}");

            if (autoJoinInviteRoomFromUrl && endpointConfigured && !IsConnecting)
            {
                await ConnectPrivateRoomAsync(normalized);
            }
#endif
        }

        private void OnDestroy()
        {
#if !UNITY_SERVER
            if (quickMatchButton != null) quickMatchButton.onClick.RemoveListener(QuickMatch);
            if (joinPrivateButton != null) joinPrivateButton.onClick.RemoveListener(JoinPrivateFromInput);
            if (createPrivateButton != null) createPrivateButton.onClick.RemoveListener(CreateAndJoinPrivateRoom);
#endif
            UnregisterCallbacks();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        public static string EncodeQuickMatchPayload()
        {
            return MultiRoomManager.QuickMatchPayload;
        }

        public static string EncodePrivateRoomPayload(string roomCode)
        {
            string normalized = NormalizeRoomCode(roomCode);
            return $"{MultiRoomManager.PrivateRoomPrefix}{normalized}";
        }

        public static string NormalizeRoomCode(string roomCode)
        {
            return string.IsNullOrWhiteSpace(roomCode) ? string.Empty : roomCode.Trim().ToUpperInvariant();
        }

        public static string GenerateRoomCode()
        {
            var rng = new System.Random();
            var chars = new char[4];
            for (int i = 0; i < chars.Length; i++)
            {
                chars[i] = RoomCodeAlphabet[rng.Next(RoomCodeAlphabet.Length)];
            }
            return new string(chars);
        }

        public async void QuickMatch()
        {
            await ConnectQuickMatchAsync();
        }

        public async void JoinPrivateFromInput()
        {
            string code = roomCodeInput != null ? roomCodeInput.text : string.Empty;
            await ConnectPrivateRoomAsync(code);
        }

        public async void CreateAndJoinPrivateRoom()
        {
            string code = GenerateRoomCode();
            if (roomCodeInput != null) roomCodeInput.text = code;
            await ConnectPrivateRoomAsync(code);
        }

        public Task<bool> ConnectQuickMatchAsync()
        {
            SetActiveRoomCode(null);
            return ConnectWithPayloadAsync(EncodeQuickMatchPayload(), "Joining quick match...");
        }

        public Task<bool> ConnectPrivateRoomAsync(string roomCode)
        {
            string normalized = NormalizeRoomCode(roomCode);
            if (normalized.Length != 4)
            {
                const string err = "Enter a 4-character room code.";
                SetStatus(err);
                OnConnectionRejected?.Invoke(err);
                return Task.FromResult(false);
            }

            SetActiveRoomCode(normalized);
            return ConnectWithPayloadAsync(EncodePrivateRoomPayload(normalized), $"Joining room {normalized}...");
        }

        private void SetActiveRoomCode(string roomCode)
        {
            ActiveRoomCode = roomCode;
            OnRoomCodeChanged?.Invoke(ActiveRoomCode);
        }

        public void Disconnect(string statusMessage = "Disconnected.")
        {
            _intentionalDisconnect = true;
            IsConnecting = false;

            if (NetworkManager.Singleton != null &&
                (NetworkManager.Singleton.IsClient || NetworkManager.Singleton.IsHost || NetworkManager.Singleton.IsListening))
            {
                NetworkManager.Singleton.Shutdown();
            }

            SetButtonsInteractable(true);
            SetStatus(statusMessage);
        }

        private async Task<bool> ConnectWithPayloadAsync(string payload, string connectingMessage)
        {
#if UNITY_SERVER
            await Task.CompletedTask;
            return false;
#else
            if (IsConnecting)
            {
                return false;
            }

            if (NetworkManager.Singleton == null)
            {
                const string err = "NetworkManager is missing in scene.";
                SetStatus(err);
                OnConnectionRejected?.Invoke(err);
                return false;
            }

            IsConnecting = true;
            _intentionalDisconnect = false;
            LastDisconnectReason = null;
            SetButtonsInteractable(false);
            SetStatus(connectingMessage);

            try
            {
                if (configLoader != null)
                {
                    bool configured = await configLoader.EnsureLoadedAndApplyAsync(isServer: false);
                    if (!configured)
                    {
                        const string err = "No server URL configured. Open with ?server=<tunnel-host>&port=443.";
                        IsConnecting = false;
                        SetButtonsInteractable(true);
                        SetStatus(err);
                        OnConnectionRejected?.Invoke(err);
                        return false;
                    }
                }

                NetworkManager nm = NetworkManager.Singleton;
                nm.NetworkConfig.ConnectionApproval = true;
                nm.NetworkConfig.AutoSpawnPlayerPrefabClientSide = false;
                nm.NetworkConfig.ConnectionData = Encoding.UTF8.GetBytes(payload);

                RegisterCallbacks();

                bool started = nm.StartClient();
                if (!started)
                {
                    const string err = "Failed to start client transport.";
                    IsConnecting = false;
                    SetButtonsInteractable(true);
                    SetStatus(err);
                    OnConnectionRejected?.Invoke(err);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                string err = $"Connection error: {ex.Message}";
                Debug.LogError($"[RoomClientConnector] {err}");
                IsConnecting = false;
                SetButtonsInteractable(true);
                SetStatus(err);
                OnConnectionRejected?.Invoke(err);
                return false;
            }
#endif
        }

        private void RegisterCallbacks()
        {
            if (_callbacksRegistered || NetworkManager.Singleton == null) return;
            NetworkManager.Singleton.OnClientConnectedCallback += HandleClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback += HandleClientDisconnected;
            _callbacksRegistered = true;
        }

        private void UnregisterCallbacks()
        {
            if (!_callbacksRegistered || NetworkManager.Singleton == null) return;
            NetworkManager.Singleton.OnClientConnectedCallback -= HandleClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback -= HandleClientDisconnected;
            _callbacksRegistered = false;
        }

        private void HandleClientConnected(ulong clientId)
        {
            if (NetworkManager.Singleton == null || clientId != NetworkManager.Singleton.LocalClientId)
            {
                return;
            }

            IsConnecting = false;
            SetStatus(string.IsNullOrEmpty(ActiveRoomCode)
                ? "Connected to match!"
                : $"Connected to room {ActiveRoomCode}!");
            OnConnected?.Invoke();
        }

        private void HandleClientDisconnected(ulong clientId)
        {
            if (NetworkManager.Singleton == null)
            {
                return;
            }

            // Local client rejection arrives with LocalClientId or while not connected.
            if (clientId != NetworkManager.Singleton.LocalClientId && NetworkManager.Singleton.IsConnectedClient)
            {
                return;
            }

            IsConnecting = false;
            SetButtonsInteractable(true);

            string reason = NetworkManager.Singleton.DisconnectReason;
            LastDisconnectReason = reason;

            if (_intentionalDisconnect)
            {
                _intentionalDisconnect = false;
                return;
            }

            if (!string.IsNullOrEmpty(reason))
            {
                SetStatus(reason);
                OnConnectionRejected?.Invoke(reason);
                Debug.LogWarning($"[RoomClientConnector] Connection rejected by server: {reason}");
            }
            else
            {
                const string msg = "Disconnected from server. The host or tunnel may have gone offline.";
                SetStatus(msg);
                OnDisconnected?.Invoke(msg);
                Debug.Log($"[RoomClientConnector] {msg}");
            }
        }

        private void SetStatus(string message)
        {
            if (statusText != null)
            {
                statusText.text = message;
                statusText.gameObject.SetActive(!string.IsNullOrEmpty(message));
            }
            OnStatusChanged?.Invoke(message);
        }

        private void SetButtonsInteractable(bool interactable)
        {
            if (quickMatchButton != null) quickMatchButton.interactable = interactable;
            if (joinPrivateButton != null) joinPrivateButton.interactable = interactable;
            if (createPrivateButton != null) createPrivateButton.interactable = interactable;
        }
    }
}
