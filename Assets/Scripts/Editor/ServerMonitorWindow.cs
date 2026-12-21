using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Platformer.Networking;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

/// <summary>
/// Live visual dashboard inside the Unity Editor for monitoring the local Windows
/// Dedicated Server (<c>GameServer.exe</c>) and Cloudflare Quick Tunnel via loopback-only
/// telemetry (<c>http://127.0.0.1:7778/snapshot</c>) with graceful <c>server.log</c> fallback.
/// </summary>
public sealed class ServerMonitorWindow : EditorWindow
{
    private const string UssPath = "Assets/Scripts/Editor/ServerMonitor/ServerMonitor.uss";
    private const string TunnelStatusRelativePath = "Builds/WindowsServer/tunnel-status.json";
    private const string ServerLogRelativePath = "Builds/WindowsServer/server.log";
    private const string ServerDirRelativePath = "Builds/WindowsServer";
    private const int DefaultTelemetryPort = 7778;
    private const int RoomCardCount = 10;
    private const int MaxFallbackLogLines = 120;

    private static readonly string[] FilterCategories = { "All", "Rooms", "Auth", "Transport", "Errors" };
    private static readonly float[] RefreshIntervals = { 0.5f, 1.0f, 2.0f };
    private static readonly string[] RefreshLabels = { "0.5s", "1s", "2s" };

    [Serializable]
    private sealed class TunnelStatusData
    {
        public string tunnelHost;
        public string quickMatchUrl;
        public string privateExampleUrl;
        public int serverPid;
        public int tunnelPid;
        public int serverPort;
        public int telemetryPort;
        public string startedAtUtc;
    }

    private sealed class RoomCardElements
    {
        public int RoomId;
        public VisualElement Root;
        public Label Badge;
        public Label Pips;
        public Label Meta;
    }

    // Shared HTTP client with short loopback timeout so polling never hangs the Editor.
    private static readonly HttpClient SharedHttpClient = new HttpClient
    {
        Timeout = TimeSpan.FromMilliseconds(750)
    };

    // UI elements
    private Label _serverPill;
    private Label _tunnelPill;
    private Label _pidLabel;
    private Label _uptimeLabel;
    private Label _endpointLabel;
    private TextField _tunnelUrlField;
    private Button _copyQuickBtn;
    private Button _copyInviteBtn;
    private Button _openBrowserBtn;
    private Toggle _autoRefreshToggle;
    private PopupField<string> _intervalPopup;

    private Label _metricFpsValue;
    private Label _metricFpsSub;
    private Label _metricRoomsValue;
    private Label _metricPlayersValue;
    private Label _metricPendingValue;
    private Label _metricMemoryValue;

    private readonly RoomCardElements[] _roomCards = new RoomCardElements[RoomCardCount];
    private Label _inspectorTitle;
    private Label _inspectorDetails;
    private Button _inspectorCopyInviteBtn;

    private Label _fallbackBanner;
    private ScrollView _eventScroll;
    private TextField _searchField;
    private Button _pauseBtn;
    private readonly Dictionary<string, Button> _categoryButtons = new Dictionary<string, Button>();

    // Runtime state
    private bool _autoRefresh = true;
    private float _refreshInterval = 1.0f;
    private double _nextPollTime;
    private bool _pollInFlight;
    private bool _eventsPaused;
    private bool _eventsCleared;
    private string _selectedCategory = "All";
    private string _searchQuery = string.Empty;
    private int _selectedRoomId;
    private bool _telemetryReachable;
    private bool _serverProcessRunning;

    private TunnelStatusData _tunnelStatus;
    private ServerTelemetrySnapshot _latestSnapshot;
    private readonly List<ServerEventEntry> _fallbackLogEvents = new List<ServerEventEntry>();
    private string _lastFallbackLogFingerprint = string.Empty;

    [MenuItem("Build/Open Live Server Monitor", priority = 45)]
    public static void ShowWindow()
    {
        var window = GetWindow<ServerMonitorWindow>("Live Server Monitor");
        window.minSize = new Vector2(860f, 640f);
        window.Show();
    }

    private void OnEnable()
    {
        EditorApplication.update += OnEditorUpdate;
        _nextPollTime = 0d;
    }

    private void OnDisable()
    {
        EditorApplication.update -= OnEditorUpdate;
    }

    private void CreateGUI()
    {
        VisualElement root = rootVisualElement;
        root.Clear();
        root.AddToClassList("sm-root");

        StyleSheet uss = AssetDatabase.LoadAssetAtPath<StyleSheet>(UssPath);
        if (uss != null)
        {
            root.styleSheets.Add(uss);
        }

        BuildTopBar(root);
        BuildMetricsStrip(root);
        BuildRoomGridSection(root);
        BuildEventFeedSection(root);

        RefreshAllVisuals();
        _nextPollTime = 0d;
    }

    private void BuildTopBar(VisualElement root)
    {
        var card = new VisualElement();
        card.AddToClassList("sm-card");

        // Row 1: Status pills + metadata + quick refresh controls
        var statusRow = new VisualElement();
        statusRow.AddToClassList("sm-row-wrap");
        statusRow.style.marginBottom = 6;

        _serverPill = CreatePill("SERVER: OFFLINE", "sm-pill-offline");
        _tunnelPill = CreatePill("TUNNEL: OFFLINE", "sm-pill-offline");
        statusRow.Add(_serverPill);
        statusRow.Add(_tunnelPill);

        _pidLabel = new Label("PID: -");
        _pidLabel.AddToClassList("sm-meta-text");
        _uptimeLabel = new Label("Uptime: --:--");
        _uptimeLabel.AddToClassList("sm-meta-text");
        _endpointLabel = new Label("Endpoint: ws://127.0.0.1:7777/");
        _endpointLabel.AddToClassList("sm-meta-text");
        statusRow.Add(_pidLabel);
        statusRow.Add(_uptimeLabel);
        statusRow.Add(_endpointLabel);

        var spacer = new VisualElement();
        spacer.style.flexGrow = 1;
        statusRow.Add(spacer);

        _autoRefreshToggle = new Toggle("Auto-Refresh") { value = _autoRefresh };
        _autoRefreshToggle.style.marginRight = 6;
        _autoRefreshToggle.RegisterValueChangedCallback(evt => _autoRefresh = evt.newValue);
        statusRow.Add(_autoRefreshToggle);

        _intervalPopup = new PopupField<string>(new List<string>(RefreshLabels), 1);
        _intervalPopup.style.width = 58;
        _intervalPopup.RegisterValueChangedCallback(evt =>
        {
            int idx = Array.IndexOf(RefreshLabels, evt.newValue);
            _refreshInterval = idx >= 0 ? RefreshIntervals[idx] : 1.0f;
            _nextPollTime = EditorApplication.timeSinceStartup + _refreshInterval;
        });
        statusRow.Add(_intervalPopup);

        card.Add(statusRow);

        // Row 2: Live Cloudflare Tunnel URL + Copy/Open actions
        var urlRow = new VisualElement();
        urlRow.AddToClassList("sm-row-wrap");
        urlRow.style.marginBottom = 6;

        var urlLabel = new Label("Tunnel URL:");
        urlLabel.style.fontSize = 11;
        urlLabel.style.marginRight = 6;
        urlRow.Add(urlLabel);

        _tunnelUrlField = new TextField { isReadOnly = true, value = "Offline — start Server + Tunnel to generate URL" };
        _tunnelUrlField.AddToClassList("sm-url-field");
        urlRow.Add(_tunnelUrlField);

        _copyQuickBtn = CreateButton("Copy Quick Match", () => CopyToClipboard(_tunnelStatus?.quickMatchUrl), "sm-btn-primary");
        _copyInviteBtn = CreateButton("Copy Invite (&room=ABCD)", () => CopyToClipboard(_tunnelStatus?.privateExampleUrl));
        _openBrowserBtn = CreateButton("Open in Browser", OpenQuickMatchInBrowser);
        urlRow.Add(_copyQuickBtn);
        urlRow.Add(_copyInviteBtn);
        urlRow.Add(_openBrowserBtn);

        card.Add(urlRow);

        // Row 3: Lifecycle & folder actions
        var actionRow = new VisualElement();
        actionRow.AddToClassList("sm-row-wrap");
        actionRow.Add(CreateButton("Start Server + Tunnel", StartServerAndTunnel, "sm-btn-primary"));
        actionRow.Add(CreateButton("Stop", StopServerAndTunnel, "sm-btn-danger"));
        actionRow.Add(CreateButton("Refresh Now", () => TriggerPoll(force: true)));
        actionRow.Add(CreateButton("Open Builds/WindowsServer/", () => RevealPath(ServerDirRelativePath)));
        actionRow.Add(CreateButton("Open server.log", OpenServerLogFile));
        card.Add(actionRow);

        root.Add(card);
    }

    private void BuildMetricsStrip(VisualElement root)
    {
        var strip = new VisualElement();
        strip.AddToClassList("sm-metrics-strip");

        strip.Add(CreateMetricCard("SERVER TICK / FPS", out _metricFpsValue, out _metricFpsSub, isLast: false));
        strip.Add(CreateMetricCard("ACTIVE ROOMS", out _metricRoomsValue, out _, isLast: false));
        strip.Add(CreateMetricCard("CONNECTED PLAYERS", out _metricPlayersValue, out _, isLast: false));
        strip.Add(CreateMetricCard("PENDING APPROVALS", out _metricPendingValue, out _, isLast: false));
        strip.Add(CreateMetricCard("MANAGED MEMORY", out _metricMemoryValue, out _, isLast: true));

        root.Add(strip);
    }

    private void BuildRoomGridSection(VisualElement root)
    {
        var card = new VisualElement();
        card.AddToClassList("sm-card");

        var title = new Label("ROOMS (0–9)  —  CLICK A ROOM CARD TO INSPECT");
        title.AddToClassList("sm-section-title");
        card.Add(title);

        for (int row = 0; row < 2; row++)
        {
            var rowEl = new VisualElement();
            rowEl.AddToClassList("sm-rooms-row");
            for (int col = 0; col < 5; col++)
            {
                int roomId = row * 5 + col;
                RoomCardElements cardEl = CreateRoomCard(roomId, isLast: col == 4);
                _roomCards[roomId] = cardEl;
                rowEl.Add(cardEl.Root);
            }
            card.Add(rowEl);
        }

        // Bottom Room Inspector
        var inspector = new VisualElement();
        inspector.AddToClassList("sm-inspector");
        var inspectorHeader = new VisualElement();
        inspectorHeader.AddToClassList("sm-row");
        inspectorHeader.style.justifyContent = Justify.SpaceBetween;
        inspectorHeader.style.marginBottom = 3;

        _inspectorTitle = new Label("Room 0 Inspector — IDLE");
        _inspectorTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
        _inspectorTitle.style.fontSize = 11;
        inspectorHeader.Add(_inspectorTitle);

        _inspectorCopyInviteBtn = CreateButton("Copy Room Invite Link", CopySelectedRoomInviteLink);
        inspectorHeader.Add(_inspectorCopyInviteBtn);
        inspector.Add(inspectorHeader);

        _inspectorDetails = new Label("Connected Clients: none  |  Pending: none  |  Origin X: 0");
        _inspectorDetails.style.fontSize = 11;
        _inspectorDetails.style.color = new Color(0.75f, 0.78f, 0.85f);
        _inspectorDetails.style.whiteSpace = WhiteSpace.Normal;
        inspector.Add(_inspectorDetails);

        card.Add(inspector);
        root.Add(card);
    }

    private RoomCardElements CreateRoomCard(int roomId, bool isLast)
    {
        var el = new VisualElement();
        el.AddToClassList("sm-room-card");
        if (isLast) el.AddToClassList("sm-room-card-last");
        if (roomId == _selectedRoomId) el.AddToClassList("sm-room-card-selected");

        var header = new VisualElement();
        header.AddToClassList("sm-room-header");

        var title = new Label($"ROOM {roomId}");
        title.AddToClassList("sm-room-title");
        header.Add(title);

        var badge = new Label("IDLE");
        badge.AddToClassList("sm-room-badge");
        badge.AddToClassList("sm-badge-idle");
        header.Add(badge);

        el.Add(header);

        var pips = new Label("○○○○");
        pips.AddToClassList("sm-room-pips");
        el.Add(pips);

        var meta = new Label($"0/4  |  0 obj  |  X:{roomId * 1000}");
        meta.AddToClassList("sm-room-meta");
        el.Add(meta);

        el.RegisterCallback<ClickEvent>(_ =>
        {
            _selectedRoomId = roomId;
            UpdateRoomSelectionStyling();
            RefreshRoomInspector();
        });

        return new RoomCardElements
        {
            RoomId = roomId,
            Root = el,
            Badge = badge,
            Pips = pips,
            Meta = meta
        };
    }

    private void BuildEventFeedSection(VisualElement root)
    {
        var card = new VisualElement();
        card.AddToClassList("sm-card");
        card.AddToClassList("sm-feed-card");

        var title = new Label("LIVE EVENT FEED & LOG STREAM");
        title.AddToClassList("sm-section-title");
        card.Add(title);

        _fallbackBanner = new Label();
        _fallbackBanner.AddToClassList("sm-banner");
        _fallbackBanner.style.display = DisplayStyle.None;
        card.Add(_fallbackBanner);

        var toolbar = new VisualElement();
        toolbar.AddToClassList("sm-row-wrap");
        toolbar.style.marginBottom = 6;
        toolbar.style.flexShrink = 0;

        _categoryButtons.Clear();
        foreach (string category in FilterCategories)
        {
            string cat = category;
            Button btn = CreateButton(cat, () =>
            {
                _selectedCategory = cat;
                UpdateCategoryButtonStyles();
                RefreshEventFeed();
            });
            _categoryButtons[cat] = btn;
            toolbar.Add(btn);
        }
        UpdateCategoryButtonStyles();

        _searchField = new TextField();
        _searchField.style.flexGrow = 1;
        _searchField.style.minWidth = 140;
        _searchField.style.marginRight = 6;
        _searchField.RegisterValueChangedCallback(evt =>
        {
            _searchQuery = evt.newValue ?? string.Empty;
            RefreshEventFeed();
        });
        toolbar.Add(_searchField);

        _pauseBtn = CreateButton("Pause", () =>
        {
            _eventsPaused = !_eventsPaused;
            _pauseBtn.text = _eventsPaused ? "Resume" : "Pause";
        });
        toolbar.Add(_pauseBtn);

        toolbar.Add(CreateButton("Clear", () =>
        {
            _eventsCleared = true;
            _fallbackLogEvents.Clear();
            _eventScroll?.Clear();
        }));

        card.Add(toolbar);

        _eventScroll = new ScrollView(ScrollViewMode.Vertical);
        _eventScroll.AddToClassList("sm-event-scroll");
        card.Add(_eventScroll);

        root.Add(card);
    }

    private void OnEditorUpdate()
    {
        if (!_autoRefresh) return;

        double now = EditorApplication.timeSinceStartup;
        if (now >= _nextPollTime)
        {
            _nextPollTime = now + _refreshInterval;
            TriggerPoll(force: false);
        }
    }

    private void TriggerPoll(bool force)
    {
        if (_pollInFlight && !force) return;
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        if (_pollInFlight) return;
        _pollInFlight = true;

        try
        {
            _tunnelStatus = ReadTunnelStatus();
            int telemetryPort = (_tunnelStatus != null && _tunnelStatus.telemetryPort >= 1024)
                ? _tunnelStatus.telemetryPort
                : DefaultTelemetryPort;

            _serverProcessRunning = IsServerProcessRunning(_tunnelStatus);

            string snapshotJson = await FetchTelemetrySnapshotAsync(telemetryPort);
            if (!string.IsNullOrEmpty(snapshotJson))
            {
                ServerTelemetrySnapshot parsed = JsonUtility.FromJson<ServerTelemetrySnapshot>(snapshotJson);
                if (parsed != null && parsed.rooms != null)
                {
                    _latestSnapshot = parsed;
                    _telemetryReachable = true;
                    _eventsCleared = false;
                }
                else
                {
                    _telemetryReachable = false;
                }
            }
            else
            {
                _telemetryReachable = false;
            }

            if (!_telemetryReachable)
            {
                RefreshFallbackLogTail();
            }
        }
        catch
        {
            _telemetryReachable = false;
        }
        finally
        {
            _pollInFlight = false;
            EditorApplication.delayCall += RefreshAllVisuals;
        }
    }

    private static async Task<string> FetchTelemetrySnapshotAsync(int port)
    {
        try
        {
            string url = $"http://127.0.0.1:{port}/snapshot";
            using (HttpResponseMessage resp = await SharedHttpClient.GetAsync(url).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }
                return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Intentionally silent: offline server or older build without telemetry must never spam Console.
            return null;
        }
    }

    private TunnelStatusData ReadTunnelStatus()
    {
        try
        {
            string path = BuildAutomationTool.ResolveProjectPath(TunnelStatusRelativePath);
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonUtility.FromJson<TunnelStatusData>(json);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsServerProcessRunning(TunnelStatusData status)
    {
        if (status != null && status.serverPid > 0)
        {
            try
            {
                Process p = Process.GetProcessById(status.serverPid);
                if (p != null && !p.HasExited) return true;
            }
            catch
            {
                // Process no longer exists.
            }
        }

        try
        {
            Process[] procs = Process.GetProcessesByName("GameServer");
            bool anyRunning = procs != null && procs.Length > 0;
            if (procs != null)
            {
                for (int i = 0; i < procs.Length; i++) procs[i].Dispose();
            }
            return anyRunning;
        }
        catch
        {
            return false;
        }
    }

    private void RefreshFallbackLogTail()
    {
        try
        {
            string logPath = BuildAutomationTool.ResolveProjectPath(ServerLogRelativePath);
            if (!File.Exists(logPath))
            {
                _fallbackLogEvents.Clear();
                _lastFallbackLogFingerprint = string.Empty;
                return;
            }

            var info = new FileInfo(logPath);
            string fingerprint = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
            if (fingerprint == _lastFallbackLogFingerprint)
            {
                return;
            }
            _lastFallbackLogFingerprint = fingerprint;

            var tail = new List<string>(MaxFallbackLogLines);
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    tail.Add(line);
                    if (tail.Count > MaxFallbackLogLines)
                    {
                        tail.RemoveAt(0);
                    }
                }
            }

            _fallbackLogEvents.Clear();
            foreach (string raw in tail)
            {
                _fallbackLogEvents.Add(ClassifyLogLine(raw));
            }
        }
        catch
        {
            // Ignore transient file read locks from Unity logging.
        }
    }

    private static ServerEventEntry ClassifyLogLine(string line)
    {
        string severity = "INFO";
        if (line.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            severity = "ERR";
        }
        else if (line.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("WARN", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            severity = "WARN";
        }

        string category = "Server";
        if (line.IndexOf("Approved", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("Rejected", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            category = "Auth";
        }
        else if (line.IndexOf("Room", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            category = "Rooms";
        }
        else if (line.IndexOf("NetworkConfigLoader", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("transport", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("listening", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            category = "Transport";
        }

        return new ServerEventEntry
        {
            timestampUtc = string.Empty,
            severity = severity,
            category = category,
            message = line
        };
    }

    private void RefreshAllVisuals()
    {
        if (_serverPill == null) return;

        bool isOnline = _telemetryReachable && _latestSnapshot != null && _latestSnapshot.isListening;
        bool isStarting = (_telemetryReachable && _latestSnapshot != null && !_latestSnapshot.isListening) ||
                          (!_telemetryReachable && _serverProcessRunning);

        if (isOnline)
        {
            SetPill(_serverPill, "SERVER: ONLINE", "sm-pill-online");
        }
        else if (isStarting)
        {
            SetPill(_serverPill, "SERVER: STARTING", "sm-pill-starting");
        }
        else
        {
            SetPill(_serverPill, "SERVER: OFFLINE", "sm-pill-offline");
        }

        bool tunnelLive = _tunnelStatus != null && !string.IsNullOrEmpty(_tunnelStatus.tunnelHost);
        SetPill(_tunnelPill, tunnelLive ? "TUNNEL: LIVE" : "TUNNEL: OFFLINE", tunnelLive ? "sm-pill-live" : "sm-pill-offline");

        _pidLabel.text = (_tunnelStatus != null && _tunnelStatus.serverPid > 0)
            ? $"PID: {_tunnelStatus.serverPid}"
            : "PID: -";

        _uptimeLabel.text = (_telemetryReachable && _latestSnapshot != null && _latestSnapshot.uptimeSeconds > 0f)
            ? $"Uptime: {FormatDuration(_latestSnapshot.uptimeSeconds)}"
            : "Uptime: --:--";

        string endpoint = (_telemetryReachable && _latestSnapshot != null && !string.IsNullOrEmpty(_latestSnapshot.listeningEndpoint))
            ? _latestSnapshot.listeningEndpoint
            : "ws://127.0.0.1:7777/";
        _endpointLabel.text = $"Endpoint: {endpoint}";

        if (tunnelLive)
        {
            _tunnelUrlField.value = _tunnelStatus.quickMatchUrl ?? $"https://{_tunnelStatus.tunnelHost}";
            _copyQuickBtn.SetEnabled(true);
            _copyInviteBtn.SetEnabled(true);
            _openBrowserBtn.SetEnabled(true);
        }
        else
        {
            _tunnelUrlField.value = "Offline — start Server + Tunnel to generate URL";
            _copyQuickBtn.SetEnabled(false);
            _copyInviteBtn.SetEnabled(false);
            _openBrowserBtn.SetEnabled(false);
        }

        // Metrics strip
        if (_telemetryReachable && _latestSnapshot != null)
        {
            int maxRooms = Mathf.Max(1, _latestSnapshot.maxRooms);
            int maxPerRoom = Mathf.Max(1, _latestSnapshot.maxPlayersPerRoom);
            _metricFpsValue.text = $"{_latestSnapshot.currentFps:F1}";
            _metricFpsSub.text = $"target {_latestSnapshot.targetFrameRate} Hz";
            _metricRoomsValue.text = $"{_latestSnapshot.activeRoomCount} / {maxRooms}";
            _metricPlayersValue.text = $"{_latestSnapshot.totalConnectedClients} / {maxRooms * maxPerRoom}";
            _metricPendingValue.text = $"{_latestSnapshot.totalPendingClients}";
            _metricMemoryValue.text = $"{_latestSnapshot.managedMemoryMb:F1} MB";
        }
        else
        {
            _metricFpsValue.text = "--";
            _metricFpsSub.text = "target 30 Hz";
            _metricRoomsValue.text = "-- / 10";
            _metricPlayersValue.text = "-- / 40";
            _metricPendingValue.text = "--";
            _metricMemoryValue.text = "-- MB";
        }

        // Room cards
        for (int i = 0; i < RoomCardCount; i++)
        {
            RoomTelemetrySnapshot room = FindRoomSnapshot(i);
            UpdateRoomCard(_roomCards[i], room);
        }
        RefreshRoomInspector();

        // Event feed banner
        if (_telemetryReachable)
        {
            _fallbackBanner.style.display = DisplayStyle.None;
        }
        else
        {
            _fallbackBanner.style.display = DisplayStyle.Flex;
            int port = (_tunnelStatus != null && _tunnelStatus.telemetryPort >= 1024)
                ? _tunnelStatus.telemetryPort
                : DefaultTelemetryPort;
            _fallbackBanner.text = _serverProcessRunning
                ? $"Telemetry endpoint http://127.0.0.1:{port}/snapshot is unreachable (older build or telemetry disabled). Showing tail of Builds/WindowsServer/server.log."
                : "Server offline — waiting for GameServer.exe telemetry on http://127.0.0.1:7778/snapshot. Showing last Builds/WindowsServer/server.log entries (if present).";
        }

        if (!_eventsPaused)
        {
            RefreshEventFeed();
        }
    }

    private RoomTelemetrySnapshot FindRoomSnapshot(int roomId)
    {
        if (!_telemetryReachable || _latestSnapshot == null || _latestSnapshot.rooms == null)
        {
            return null;
        }

        for (int i = 0; i < _latestSnapshot.rooms.Length; i++)
        {
            if (_latestSnapshot.rooms[i] != null && _latestSnapshot.rooms[i].roomId == roomId)
            {
                return _latestSnapshot.rooms[i];
            }
        }
        return null;
    }

    private static void UpdateRoomCard(RoomCardElements card, RoomTelemetrySnapshot room)
    {
        if (card == null) return;

        card.Badge.RemoveFromClassList("sm-badge-idle");
        card.Badge.RemoveFromClassList("sm-badge-public");
        card.Badge.RemoveFromClassList("sm-badge-private");
        card.Badge.RemoveFromClassList("sm-badge-full");
        card.Badge.RemoveFromClassList("sm-badge-ended");

        if (room == null)
        {
            card.Badge.text = "IDLE";
            card.Badge.AddToClassList("sm-badge-idle");
            card.Pips.text = "○○○○";
            card.Meta.text = $"0/4  |  0 obj  |  X:{card.RoomId * 1000}";
            return;
        }

        string status = string.IsNullOrEmpty(room.status) ? "IDLE" : room.status;
        switch (status)
        {
            case "PUBLIC":
                card.Badge.text = "PUBLIC";
                card.Badge.AddToClassList("sm-badge-public");
                break;
            case "PRIVATE":
                card.Badge.text = string.IsNullOrEmpty(room.roomCode) ? "PRIVATE" : $"PRIVATE:{room.roomCode}";
                card.Badge.AddToClassList("sm-badge-private");
                break;
            case "FULL":
                card.Badge.text = "FULL";
                card.Badge.AddToClassList("sm-badge-full");
                break;
            case "ENDED":
                card.Badge.text = "ENDED";
                card.Badge.AddToClassList("sm-badge-ended");
                break;
            default:
                card.Badge.text = "IDLE";
                card.Badge.AddToClassList("sm-badge-idle");
                break;
        }

        int connected = room.clientIds != null ? room.clientIds.Length : 0;
        int pending = room.pendingClientIds != null ? room.pendingClientIds.Length : 0;
        int maxPlayers = room.maxPlayers > 0 ? room.maxPlayers : 4;
        card.Pips.text = FormatPips(connected, maxPlayers);

        string pendingPart = pending > 0 ? $" (+{pending}p)" : string.Empty;
        card.Meta.text = $"{connected}/{maxPlayers}{pendingPart}  |  {room.spawnedObjectCount} obj  |  X:{room.worldOriginX:F0}";
    }

    private void UpdateRoomSelectionStyling()
    {
        for (int i = 0; i < _roomCards.Length; i++)
        {
            RoomCardElements card = _roomCards[i];
            if (card == null) continue;
            card.Root.EnableInClassList("sm-room-card-selected", card.RoomId == _selectedRoomId);
        }
    }

    private void RefreshRoomInspector()
    {
        RoomTelemetrySnapshot room = FindRoomSnapshot(_selectedRoomId);
        if (room == null)
        {
            _inspectorTitle.text = $"Room {_selectedRoomId} Inspector — IDLE";
            _inspectorDetails.text = $"Connected Clients: none  |  Pending: none  |  Origin X: {_selectedRoomId * 1000}";
            _inspectorCopyInviteBtn.SetEnabled(false);
            return;
        }

        string badgeText = room.status == "PRIVATE" && !string.IsNullOrEmpty(room.roomCode)
            ? $"PRIVATE:{room.roomCode}"
            : room.status;
        _inspectorTitle.text = $"Room {room.roomId} Inspector — {badgeText}";

        string clients = FormatClientIds(room.clientIds);
        string pending = FormatClientIds(room.pendingClientIds);
        string codeText = string.IsNullOrEmpty(room.roomCode) ? "none" : room.roomCode;
        _inspectorDetails.text =
            $"Connected Clients: {clients}  |  Pending: {pending}  |  Room Code: {codeText}  |  Objects: {room.spawnedObjectCount}  |  Origin X: {room.worldOriginX:F0}";

        bool canCopyInvite = _tunnelStatus != null &&
                             !string.IsNullOrEmpty(_tunnelStatus.quickMatchUrl) &&
                             !string.IsNullOrEmpty(room.roomCode);
        _inspectorCopyInviteBtn.SetEnabled(canCopyInvite);
    }

    private void RefreshEventFeed()
    {
        if (_eventScroll == null) return;
        _eventScroll.Clear();

        if (_eventsCleared)
        {
            return;
        }

        IReadOnlyList<ServerEventEntry> source = (_telemetryReachable && _latestSnapshot != null && _latestSnapshot.recentEvents != null)
            ? (IReadOnlyList<ServerEventEntry>)_latestSnapshot.recentEvents
            : _fallbackLogEvents;

        if (source == null || source.Count == 0)
        {
            var empty = new Label("No events yet.");
            empty.style.color = new Color(0.55f, 0.59f, 0.68f);
            empty.style.fontSize = 11;
            empty.style.paddingTop = 4;
            empty.style.paddingLeft = 6;
            _eventScroll.Add(empty);
            return;
        }

        string query = _searchQuery.Trim();
        // Show newest events at the top for instant scanning.
        for (int i = source.Count - 1; i >= 0; i--)
        {
            ServerEventEntry entry = source[i];
            if (!MatchesFilter(entry, _selectedCategory, query)) continue;

            var row = new VisualElement();
            row.AddToClassList("sm-event-row");

            var timeLbl = new Label(FormatTimestamp(entry.timestampUtc));
            timeLbl.AddToClassList("sm-event-time");
            row.Add(timeLbl);

            string sev = string.IsNullOrEmpty(entry.severity) ? "INFO" : entry.severity.ToUpperInvariant();
            var sevLbl = new Label(sev);
            sevLbl.AddToClassList("sm-event-sev");
            if (sev == "ERR") sevLbl.AddToClassList("sm-sev-err");
            else if (sev == "WARN") sevLbl.AddToClassList("sm-sev-warn");
            else sevLbl.AddToClassList("sm-sev-info");
            row.Add(sevLbl);

            var catLbl = new Label(string.IsNullOrEmpty(entry.category) ? "Server" : entry.category);
            catLbl.AddToClassList("sm-event-cat");
            row.Add(catLbl);

            var msgLbl = new Label(entry.message ?? string.Empty);
            msgLbl.AddToClassList("sm-event-msg");
            row.Add(msgLbl);

            _eventScroll.Add(row);
        }
    }

    private static bool MatchesFilter(ServerEventEntry entry, string category, string query)
    {
        if (category == "Errors")
        {
            if (!string.Equals(entry.severity, "ERR", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(entry.severity, "WARN", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(entry.category, "Errors", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        else if (category != "All" && !string.Equals(entry.category, category, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(query))
        {
            bool msgHit = !string.IsNullOrEmpty(entry.message) &&
                          entry.message.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            bool catHit = !string.IsNullOrEmpty(entry.category) &&
                          entry.category.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            if (!msgHit && !catHit) return false;
        }

        return true;
    }

    private void StartServerAndTunnel()
    {
        if (!BuildAutomationTool.LaunchWindowsTunnelLauncher(out string err))
        {
            EditorUtility.DisplayDialog("Start Server + Tunnel", err, "OK");
            return;
        }
        _nextPollTime = EditorApplication.timeSinceStartup + 0.5f;
    }

    private void StopServerAndTunnel()
    {
        int stopped = 0;
        if (_tunnelStatus != null)
        {
            stopped += TryKillPid(_tunnelStatus.tunnelPid);
            stopped += TryKillPid(_tunnelStatus.serverPid);
        }

        if (stopped == 0)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("GameServer"))
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            p.Kill();
                            stopped++;
                        }
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
                // Ignore enumeration errors.
            }
        }

        try
        {
            string statusPath = BuildAutomationTool.ResolveProjectPath(TunnelStatusRelativePath);
            if (File.Exists(statusPath))
            {
                File.Delete(statusPath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }

        _telemetryReachable = false;
        _tunnelStatus = null;
        _latestSnapshot = null;
        TriggerPoll(force: true);
        Debug.Log($"[ServerMonitorWindow] Stop requested (terminated {stopped} process(es)).");
    }

    private static int TryKillPid(int pid)
    {
        if (pid <= 0) return 0;
        try
        {
            using (Process p = Process.GetProcessById(pid))
            {
                if (!p.HasExited)
                {
                    p.Kill();
                    return 1;
                }
            }
        }
        catch
        {
            // Already exited.
        }
        return 0;
    }

    private void CopySelectedRoomInviteLink()
    {
        RoomTelemetrySnapshot room = FindRoomSnapshot(_selectedRoomId);
        if (_tunnelStatus == null || string.IsNullOrEmpty(_tunnelStatus.quickMatchUrl) || room == null || string.IsNullOrEmpty(room.roomCode))
        {
            return;
        }

        string url = $"{_tunnelStatus.quickMatchUrl}&room={room.roomCode}";
        CopyToClipboard(url);
    }

    private void OpenQuickMatchInBrowser()
    {
        if (_tunnelStatus != null && !string.IsNullOrEmpty(_tunnelStatus.quickMatchUrl))
        {
            Application.OpenURL(_tunnelStatus.quickMatchUrl);
        }
    }

    private static void CopyToClipboard(string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            EditorGUIUtility.systemCopyBuffer = value;
        }
    }

    private static void RevealPath(string relativePath)
    {
        string full = BuildAutomationTool.ResolveProjectPath(relativePath);
        if (Directory.Exists(full) || File.Exists(full))
        {
            EditorUtility.RevealInFinder(full);
        }
        else
        {
            EditorUtility.DisplayDialog("Path Not Found", $"'{full}' does not exist yet.", "OK");
        }
    }

    private static void OpenServerLogFile()
    {
        string full = BuildAutomationTool.ResolveProjectPath(ServerLogRelativePath);
        if (File.Exists(full))
        {
            Application.OpenURL("file:///" + full.Replace('\\', '/'));
        }
        else
        {
            EditorUtility.DisplayDialog("server.log Not Found", $"'{full}' does not exist yet.", "OK");
        }
    }

    private void UpdateCategoryButtonStyles()
    {
        foreach (var kvp in _categoryButtons)
        {
            kvp.Value.EnableInClassList("sm-btn-active", kvp.Key == _selectedCategory);
        }
    }

    private static Label CreatePill(string text, string styleClass)
    {
        var pill = new Label(text);
        pill.AddToClassList("sm-pill");
        pill.AddToClassList(styleClass);
        return pill;
    }

    private static void SetPill(Label pill, string text, string stateClass)
    {
        pill.text = text;
        pill.RemoveFromClassList("sm-pill-online");
        pill.RemoveFromClassList("sm-pill-starting");
        pill.RemoveFromClassList("sm-pill-offline");
        pill.RemoveFromClassList("sm-pill-live");
        pill.AddToClassList(stateClass);
    }

    private static Button CreateButton(string text, Action onClick, string extraClass = null)
    {
        var btn = new Button(onClick) { text = text };
        btn.AddToClassList("sm-btn");
        if (!string.IsNullOrEmpty(extraClass))
        {
            btn.AddToClassList(extraClass);
        }
        return btn;
    }

    private static VisualElement CreateMetricCard(string label, out Label valueLabel, out Label subLabel, bool isLast)
    {
        var card = new VisualElement();
        card.AddToClassList("sm-metric-card");
        if (isLast) card.AddToClassList("sm-metric-card-last");

        var title = new Label(label);
        title.AddToClassList("sm-metric-label");
        card.Add(title);

        valueLabel = new Label("--");
        valueLabel.AddToClassList("sm-metric-value");
        card.Add(valueLabel);

        subLabel = new Label(string.Empty);
        subLabel.AddToClassList("sm-metric-sub");
        card.Add(subLabel);

        return card;
    }

    private static string FormatPips(int connected, int maxPlayers)
    {
        var sb = new StringBuilder(maxPlayers);
        for (int i = 0; i < maxPlayers; i++)
        {
            sb.Append(i < connected ? '●' : '○');
        }
        return sb.ToString();
    }

    private static string FormatClientIds(ulong[] ids)
    {
        if (ids == null || ids.Length == 0) return "none";
        return string.Join(", ", ids);
    }

    private static string FormatDuration(float seconds)
    {
        TimeSpan ts = TimeSpan.FromSeconds(Mathf.Max(0f, seconds));
        return ts.TotalHours >= 1.0
            ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private static string FormatTimestamp(string isoUtc)
    {
        if (string.IsNullOrEmpty(isoUtc)) return "--:--:--";
        if (DateTime.TryParse(isoUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime dt))
        {
            return dt.ToLocalTime().ToString("HH:mm:ss");
        }
        return "--:--:--";
    }
}
