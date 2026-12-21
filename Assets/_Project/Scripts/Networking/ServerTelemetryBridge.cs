using System;
using UnityEngine;

#if UNITY_SERVER
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
#endif

namespace Platformer.Networking
{
    /// <summary>
    /// Loopback-only local HTTP telemetry bridge for the Unity Editor Live Server Monitor.
    /// Compiled strictly under <c>UNITY_SERVER</c> so WebGL and client builds never reference
    /// <c>System.Net.HttpListener</c> or socket APIs.
    /// Opt-in at runtime via <c>ENABLE_LOCAL_TELEMETRY=true</c> or <c>--telemetry-port=&lt;port&gt;</c>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ServerTelemetryBridge : MonoBehaviour
    {
        public const int DefaultTelemetryPort = 7778;
        public const float SnapshotRefreshIntervalSeconds = 0.5f;

        /// <summary>
        /// Pure helper parsing opt-in telemetry settings from environment/CLI values.
        /// Kept outside <c>#if UNITY_SERVER</c> with zero networking imports for EditMode testing.
        /// </summary>
        public static bool ShouldEnableTelemetry(string envEnableFlag, string envPort, string[] cliArgs, out int port)
        {
            port = DefaultTelemetryPort;
            bool enabled = ParseBool(envEnableFlag);

            if (TryParsePort(envPort, out int parsedEnvPort))
            {
                port = parsedEnvPort;
            }

            if (cliArgs != null)
            {
                for (int i = 0; i < cliArgs.Length; i++)
                {
                    string arg = cliArgs[i];
                    if (string.IsNullOrEmpty(arg)) continue;

                    const string prefix = "--telemetry-port=";
                    if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string rawPort = arg.Substring(prefix.Length).Trim();
                        if (TryParsePort(rawPort, out int cliPort))
                        {
                            port = cliPort;
                            enabled = true;
                        }
                    }
                    else if (string.Equals(arg, "--telemetry-port", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
                    {
                        if (TryParsePort(cliArgs[++i].Trim(), out int cliPort))
                        {
                            port = cliPort;
                            enabled = true;
                        }
                    }
                }
            }

            return enabled;
        }

        private static bool ParseBool(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            return string.Equals(s, "1", StringComparison.Ordinal) ||
                   string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParsePort(string raw, out int port)
        {
            port = DefaultTelemetryPort;
            if (int.TryParse(raw, out int candidate) && candidate >= 1024 && candidate <= 65535)
            {
                port = candidate;
                return true;
            }
            return false;
        }

#if UNITY_SERVER
        private HttpListener _listener;
        private Thread _listenerThread;
        private volatile bool _running;
        private volatile string _cachedSnapshotJson = "{}";
        private float _nextRefreshRealtime;
        private int _activePort = DefaultTelemetryPort;
        private MultiRoomManager _roomManager;

        private void Awake()
        {
            _roomManager = GetComponent<MultiRoomManager>();
            if (_roomManager == null)
            {
                _roomManager = MultiRoomManager.Instance;
            }

            string envEnable = Environment.GetEnvironmentVariable("ENABLE_LOCAL_TELEMETRY");
            string envPort = Environment.GetEnvironmentVariable("TELEMETRY_PORT");
            string[] cliArgs = Environment.GetCommandLineArgs();

            if (!ShouldEnableTelemetry(envEnable, envPort, cliArgs, out int port))
            {
                enabled = false;
                return;
            }

            _activePort = port;
            RefreshSnapshotJson();
            StartListener();
        }

        private void Update()
        {
            if (!_running) return;

            float now = Time.realtimeSinceStartup;
            if (now >= _nextRefreshRealtime)
            {
                _nextRefreshRealtime = now + SnapshotRefreshIntervalSeconds;
                RefreshSnapshotJson();
            }
        }

        private void OnApplicationQuit()
        {
            StopListener();
        }

        private void OnDestroy()
        {
            StopListener();
        }

        private void RefreshSnapshotJson()
        {
            if (_roomManager == null)
            {
                _roomManager = MultiRoomManager.Instance;
            }

            if (_roomManager == null)
            {
                return;
            }

            ServerTelemetrySnapshot snapshot = _roomManager.BuildTelemetrySnapshot(_activePort);
            _cachedSnapshotJson = JsonUtility.ToJson(snapshot);
        }

        private void StartListener()
        {
            try
            {
                string prefix = $"http://127.0.0.1:{_activePort}/";
                _listener = new HttpListener();
                // Strictly bind to IPv4 loopback only — never 0.0.0.0 or wildcard hosts.
                _listener.Prefixes.Add(prefix);
                _listener.Start();

                _running = true;
                _nextRefreshRealtime = Time.realtimeSinceStartup + SnapshotRefreshIntervalSeconds;

                _listenerThread = new Thread(ListenLoop)
                {
                    IsBackground = true,
                    Name = "ServerTelemetryBridge"
                };
                _listenerThread.Start();

                Debug.Log($"[ServerTelemetryBridge] Local loopback telemetry listening on {prefix} (endpoints: /snapshot, /health).");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ServerTelemetryBridge] Failed to start loopback telemetry on port {_activePort}: {ex.Message}");
                StopListener();
            }
        }

        private void ListenLoop()
        {
            while (_running && _listener != null && _listener.IsListening)
            {
                HttpListenerContext context = null;
                try
                {
                    context = _listener.GetContext();
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception)
                {
                    if (!_running) break;
                    continue;
                }

                try
                {
                    HandleRequest(context);
                }
                catch (Exception)
                {
                    try
                    {
                        context?.Response.Abort();
                    }
                    catch
                    {
                        // Ignore response abort errors during shutdown.
                    }
                }
            }
        }

        private void HandleRequest(HttpListenerContext context)
        {
            string path = context.Request.Url != null ? context.Request.Url.AbsolutePath : "/";
            HttpListenerResponse response = context.Response;

            if (string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJsonResponse(response, 200, "{\"status\":\"ok\"}");
                    return;
                }

                if (string.Equals(path, "/snapshot", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJsonResponse(response, 200, _cachedSnapshotJson ?? "{}");
                    return;
                }
            }

            WriteJsonResponse(response, 404, "{\"error\":\"not_found\"}");
        }

        private static void WriteJsonResponse(HttpListenerResponse response, int statusCode, string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = payload.Length;
            response.KeepAlive = false;
            using (Stream output = response.OutputStream)
            {
                output.Write(payload, 0, payload.Length);
            }
        }

        private void StopListener()
        {
            _running = false;

            if (_listener != null)
            {
                try
                {
                    if (_listener.IsListening)
                    {
                        _listener.Stop();
                    }
                    _listener.Close();
                }
                catch
                {
                    // Ignore listener teardown exceptions.
                }
                _listener = null;
            }

            if (_listenerThread != null)
            {
                try
                {
                    if (_listenerThread.IsAlive)
                    {
                        _listenerThread.Join(250);
                    }
                }
                catch
                {
                    // Ignore thread join exceptions on quit.
                }
                _listenerThread = null;
            }
        }
#endif
    }
}
