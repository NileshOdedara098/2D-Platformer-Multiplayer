using System;
using System.IO;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.Networking;

namespace Platformer.Networking
{
    /// <summary>
    /// Loads network endpoint settings dynamically at runtime without hardcoding private server IPs or secrets
    /// into the public repository.
    /// Priority (highest to lowest):
    /// 1. WebGL URL query parameters (<c>?server=...&amp;port=...&amp;ws=...&amp;tls=...&amp;path=...</c>)
    /// 2. Environment variables / CLI flags (Dedicated Server &amp; standalone dev builds)
    /// 3. <c>StreamingAssets/server-config.json</c>
    /// 4. <see cref="NetworkEndpointConfig"/> ScriptableObject defaults
    /// 5. Loopback fallback strictly inside the Unity Editor
    /// </summary>
    [DisallowMultipleComponent]
    public class NetworkConfigLoader : MonoBehaviour
    {
        public const string ConfigFileName = "server-config.json";

        [Serializable]
        public class ServerConfigData
        {
            public string serverUrl = "";
            public int port = 0;
            public string serverListenAddress = "";
            public int serverListenPort = 0;
            public string webSocketPath = "";
            public bool useWebSockets = true;
            public bool useEncryption = true;
        }

        public struct ResolvedEndpoint
        {
            public string host;
            public ushort port;
            public string listenAddress;
            public string webSocketPath;
            public bool useWebSockets;
            public bool useEncryption;
            public string tlsCertPath;
            public string tlsKeyPath;
        }

        [Header("Default Config Asset (Keep serverUrl blank in public repos)")]
        [SerializeField] private NetworkEndpointConfig defaultConfig;

        [Header("Transport Reference (Optional — auto-found on NetworkManager)")]
        [SerializeField] private UnityTransport targetTransport;

        public ResolvedEndpoint CurrentEndpoint { get; private set; }
        public bool IsLoaded { get; private set; }
        public string InviteRoomCodeFromUrl { get; private set; }

        /// <summary>
        /// Loads config sources asynchronously (WebGL-safe via <see cref="UnityWebRequest"/>) and applies
        /// the resolved endpoint to <see cref="UnityTransport"/>.
        /// </summary>
        public async Task<bool> EnsureLoadedAndApplyAsync(bool isServer)
        {
            ResolvedEndpoint endpoint = BuildBaseEndpoint(isServer);

            // Layer 3: StreamingAssets/server-config.json
            string json = await ReadStreamingAssetsConfigAsync();
            if (!string.IsNullOrWhiteSpace(json))
            {
                ApplyJsonOverrides(json, ref endpoint, isServer);
            }

            // Layer 2: Environment variables & command-line flags (primary for Linux dedicated server containers)
            ApplyEnvironmentAndCliOverrides(ref endpoint, isServer);

            // Layer 1: WebGL / URL query parameters (?server=host&port=443&room=ABCD)
            string roomFromUrl;
            ApplyUrlQueryOverrides(Application.absoluteURL, ref endpoint, out roomFromUrl);
            if (!string.IsNullOrEmpty(roomFromUrl))
            {
                InviteRoomCodeFromUrl = roomFromUrl;
            }

            // Normalize URLs like "wss://play.example.com:443/ws" into bare host + port + path.
            NormalizeServerUrl(ref endpoint, isServer);

#if UNITY_WEBGL && !UNITY_EDITOR
            if (!isServer)
            {
                // WebGL browsers require WebSockets and HTTPS/WSS when served from GitHub Pages / itch.io.
                endpoint.useWebSockets = true;
                endpoint.useEncryption = true;
                if (endpoint.port == 0)
                {
                    endpoint.port = 443;
                }
            }
#endif

            // Safe loopback default strictly inside the Unity Editor for rapid local testing.
#if UNITY_EDITOR
            if (!isServer && string.IsNullOrWhiteSpace(endpoint.host))
            {
                endpoint.host = "127.0.0.1";
                if (endpoint.port == 0 || endpoint.port == 443)
                {
                    endpoint.port = defaultConfig != null && defaultConfig.serverListenPort > 0
                        ? defaultConfig.serverListenPort
                        : (ushort)7777;
                }
                endpoint.useEncryption = false;
                Debug.Log("[NetworkConfigLoader] No serverUrl configured; defaulting to local Editor loopback (ws://127.0.0.1:" + endpoint.port + ").");
            }
#endif

            if (endpoint.port == 0)
            {
                endpoint.port = isServer ? (ushort)7777 : (endpoint.useEncryption ? (ushort)443 : (ushort)7777);
            }

            if (string.IsNullOrWhiteSpace(endpoint.webSocketPath))
            {
                endpoint.webSocketPath = "/";
            }
            else if (!endpoint.webSocketPath.StartsWith("/"))
            {
                endpoint.webSocketPath = "/" + endpoint.webSocketPath;
            }

            CurrentEndpoint = endpoint;
            IsLoaded = true;

            return ApplyToTransport(endpoint, isServer);
        }

        private ResolvedEndpoint BuildBaseEndpoint(bool isServer)
        {
            return new ResolvedEndpoint
            {
                host = defaultConfig != null ? defaultConfig.serverUrl : string.Empty,
                port = isServer
                    ? (defaultConfig != null && defaultConfig.serverListenPort > 0 ? defaultConfig.serverListenPort : (ushort)7777)
                    : (defaultConfig != null && defaultConfig.port > 0 ? defaultConfig.port : (ushort)443),
                listenAddress = defaultConfig != null && !string.IsNullOrWhiteSpace(defaultConfig.serverListenAddress)
                    ? defaultConfig.serverListenAddress
                    : "0.0.0.0",
                webSocketPath = defaultConfig != null && !string.IsNullOrWhiteSpace(defaultConfig.webSocketPath)
                    ? defaultConfig.webSocketPath
                    : "/",
                useWebSockets = defaultConfig == null || defaultConfig.useWebSockets,
                useEncryption = isServer ? false : (defaultConfig == null || defaultConfig.useEncryption),
                tlsCertPath = string.Empty,
                tlsKeyPath = string.Empty
            };
        }

        private async Task<string> ReadStreamingAssetsConfigAsync()
        {
            string streamingPath = Path.Combine(Application.streamingAssetsPath, ConfigFileName);
            if (string.IsNullOrEmpty(streamingPath))
            {
                return null;
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            using (UnityWebRequest request = UnityWebRequest.Get(streamingPath))
            {
                var op = request.SendWebRequest();
                while (!op.isDone)
                {
                    await Task.Yield();
                }

                if (request.result == UnityWebRequest.Result.Success)
                {
                    return request.downloadHandler.text;
                }

                Debug.LogWarning($"[NetworkConfigLoader] Could not fetch {ConfigFileName}: {request.error}");
                return null;
            }
#else
            await Task.CompletedTask;
            try
            {
                if (File.Exists(streamingPath))
                {
                    return File.ReadAllText(streamingPath);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[NetworkConfigLoader] Failed reading {streamingPath}: {ex.Message}");
            }
            return null;
#endif
        }

        /// <summary>Parses JSON overrides into <paramref name="endpoint"/>. Public for EditMode unit tests.</summary>
        public static void ApplyJsonOverrides(string json, ref ResolvedEndpoint endpoint, bool isServer)
        {
            if (string.IsNullOrWhiteSpace(json)) return;

            ServerConfigData data;
            try
            {
                data = JsonUtility.FromJson<ServerConfigData>(json);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[NetworkConfigLoader] Invalid JSON in {ConfigFileName}: {ex.Message}");
                return;
            }

            if (data == null) return;

            if (!string.IsNullOrWhiteSpace(data.serverUrl))
            {
                endpoint.host = data.serverUrl.Trim();
            }

            if (isServer)
            {
                if (!string.IsNullOrWhiteSpace(data.serverListenAddress))
                    endpoint.listenAddress = data.serverListenAddress.Trim();
                if (data.serverListenPort > 0 && data.serverListenPort <= ushort.MaxValue)
                    endpoint.port = (ushort)data.serverListenPort;
            }
            else if (data.port > 0 && data.port <= ushort.MaxValue)
            {
                endpoint.port = (ushort)data.port;
            }

            if (!string.IsNullOrWhiteSpace(data.webSocketPath))
            {
                endpoint.webSocketPath = data.webSocketPath.Trim();
            }

            if (json.Contains("\"useWebSockets\""))
            {
                endpoint.useWebSockets = data.useWebSockets;
            }

            if (!isServer && json.Contains("\"useEncryption\""))
            {
                endpoint.useEncryption = data.useEncryption;
            }
        }

        private static void ApplyEnvironmentAndCliOverrides(ref ResolvedEndpoint endpoint, bool isServer)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            string envHost = Environment.GetEnvironmentVariable("SERVER_HOST");
            if (!string.IsNullOrWhiteSpace(envHost)) endpoint.host = envHost.Trim();

            string envPort = Environment.GetEnvironmentVariable("SERVER_PORT");
            if (ushort.TryParse(envPort, out ushort parsedPort) && parsedPort > 0) endpoint.port = parsedPort;

            string envListen = Environment.GetEnvironmentVariable("SERVER_LISTEN_ADDRESS");
            if (isServer && !string.IsNullOrWhiteSpace(envListen)) endpoint.listenAddress = envListen.Trim();

            string envWs = Environment.GetEnvironmentVariable("USE_WEBSOCKETS");
            if (TryParseBool(envWs, out bool wsBool)) endpoint.useWebSockets = wsBool;

            string envPath = Environment.GetEnvironmentVariable("WS_PATH");
            if (!string.IsNullOrWhiteSpace(envPath)) endpoint.webSocketPath = envPath.Trim();

            string envTls = Environment.GetEnvironmentVariable("USE_ENCRYPTION");
            if (TryParseBool(envTls, out bool tlsBool)) endpoint.useEncryption = tlsBool;

            string envCert = Environment.GetEnvironmentVariable("TLS_CERT_PATH");
            if (!string.IsNullOrWhiteSpace(envCert)) endpoint.tlsCertPath = envCert.Trim();

            string envKey = Environment.GetEnvironmentVariable("TLS_KEY_PATH");
            if (!string.IsNullOrWhiteSpace(envKey)) endpoint.tlsKeyPath = envKey.Trim();

            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (TryReadArgValue(args, ref i, "--server", out string argHost)) endpoint.host = argHost;
                else if (TryReadArgValue(args, ref i, "--port", out string argPort) && ushort.TryParse(argPort, out ushort cliPort)) endpoint.port = cliPort;
                else if (isServer && TryReadArgValue(args, ref i, "--listen", out string argListen)) endpoint.listenAddress = argListen;
                else if (TryReadArgValue(args, ref i, "--ws", out string argWs) && TryParseBool(argWs, out bool cliWs)) endpoint.useWebSockets = cliWs;
                else if (TryReadArgValue(args, ref i, "--ws-path", out string argPath)) endpoint.webSocketPath = argPath;
                else if (TryReadArgValue(args, ref i, "--tls", out string argTls) && TryParseBool(argTls, out bool cliTls)) endpoint.useEncryption = cliTls;
                else if (TryReadArgValue(args, ref i, "--tls-cert", out string argCert)) endpoint.tlsCertPath = argCert;
                else if (TryReadArgValue(args, ref i, "--tls-key", out string argKey)) endpoint.tlsKeyPath = argKey;
            }
#endif
        }

        /// <summary>Parses query parameters from a URL (WebGL deep links &amp; invite codes). Public for EditMode unit tests.</summary>
        public static void ApplyUrlQueryOverrides(string absoluteUrl, ref ResolvedEndpoint endpoint, out string roomCode)
        {
            roomCode = null;
            if (string.IsNullOrWhiteSpace(absoluteUrl)) return;

            int qIndex = absoluteUrl.IndexOf('?');
            if (qIndex < 0 || qIndex >= absoluteUrl.Length - 1) return;

            string query = absoluteUrl.Substring(qIndex + 1);
            int hashIndex = query.IndexOf('#');
            if (hashIndex >= 0) query = query.Substring(0, hashIndex);

            string[] pairs = query.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                string pair = pairs[i];
                if (string.IsNullOrEmpty(pair)) continue;

                int eqIndex = pair.IndexOf('=');
                if (eqIndex <= 0) continue;

                string key = Uri.UnescapeDataString(pair.Substring(0, eqIndex)).Trim().ToLowerInvariant();
                string value = Uri.UnescapeDataString(pair.Substring(eqIndex + 1)).Trim();
                if (string.IsNullOrEmpty(value)) continue;

                switch (key)
                {
                    case "server":
                    case "host":
                        endpoint.host = value;
                        break;
                    case "port":
                        if (ushort.TryParse(value, out ushort qPort) && qPort > 0)
                            endpoint.port = qPort;
                        break;
                    case "ws":
                        if (TryParseBool(value, out bool qWs))
                            endpoint.useWebSockets = qWs;
                        break;
                    case "tls":
                        if (TryParseBool(value, out bool qTls))
                            endpoint.useEncryption = qTls;
                        break;
                    case "path":
                        endpoint.webSocketPath = value;
                        break;
                    case "room":
                    case "code":
                        roomCode = value.ToUpperInvariant();
                        break;
                }
            }
        }

        /// <summary>Extracts host, port, path, and WebSocket/TLS scheme from URLs like <c>wss://play.example.com/ws</c>.</summary>
        public static void NormalizeServerUrl(ref ResolvedEndpoint endpoint, bool isServer)
        {
            if (string.IsNullOrWhiteSpace(endpoint.host))
            {
                return;
            }

            string candidate = endpoint.host.Trim();
            if (candidate.Contains("://") && Uri.TryCreate(candidate, UriKind.Absolute, out Uri parsedUri))
            {
                endpoint.host = parsedUri.Host;
                if (!parsedUri.IsDefaultPort && parsedUri.Port > 0 && parsedUri.Port <= ushort.MaxValue)
                {
                    endpoint.port = (ushort)parsedUri.Port;
                }
                else if (string.Equals(parsedUri.Scheme, "wss", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(parsedUri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                {
                    if (!isServer)
                    {
                        endpoint.port = 443;
                        endpoint.useWebSockets = true;
                        endpoint.useEncryption = true;
                    }
                }
                else if (string.Equals(parsedUri.Scheme, "ws", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(parsedUri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
                {
                    if (!isServer)
                    {
                        endpoint.useWebSockets = true;
                        endpoint.useEncryption = false;
                        if (endpoint.port == 0) endpoint.port = 80;
                    }
                }

                if (!string.IsNullOrEmpty(parsedUri.AbsolutePath) && parsedUri.AbsolutePath != "/")
                {
                    endpoint.webSocketPath = parsedUri.AbsolutePath;
                }
            }
        }

        private bool ApplyToTransport(ResolvedEndpoint endpoint, bool isServer)
        {
            UnityTransport transport = targetTransport != null
                ? targetTransport
                : (NetworkManager.Singleton != null ? NetworkManager.Singleton.GetComponent<UnityTransport>() : null);

            if (transport == null)
            {
                Debug.LogError("[NetworkConfigLoader] UnityTransport component not found on NetworkManager.");
                return false;
            }

            transport.UseWebSockets = endpoint.useWebSockets;
            transport.UseEncryption = endpoint.useEncryption;

            if (isServer)
            {
                string bindIp = string.IsNullOrWhiteSpace(endpoint.listenAddress) ? "0.0.0.0" : endpoint.listenAddress;
                transport.SetConnectionData(true, "127.0.0.1", endpoint.port, bindIp);
                var serverConnectionData = transport.ConnectionData;
                serverConnectionData.WebSocketPath = endpoint.webSocketPath;
                transport.ConnectionData = serverConnectionData;

                // Optional direct TLS termination (when not fronted by Nginx/Caddy/Cloudflare TLS proxy).
                if (endpoint.useEncryption)
                {
                    if (TryLoadTlsPemPair(endpoint.tlsCertPath, endpoint.tlsKeyPath, out string certPem, out string keyPem))
                    {
                        transport.SetServerSecrets(certPem, keyPem);
                    }
                    else
                    {
                        Debug.LogError("[NetworkConfigLoader] useEncryption=true on server, but TLS_CERT_PATH / TLS_KEY_PATH could not be read.");
                        return false;
                    }
                }

                Debug.Log($"[NetworkConfigLoader] Server transport configured: bind={bindIp}:{endpoint.port}, ws={endpoint.useWebSockets}, tls={endpoint.useEncryption}, path={endpoint.webSocketPath}");
                return true;
            }

            if (string.IsNullOrWhiteSpace(endpoint.host))
            {
                Debug.LogError("[NetworkConfigLoader] No serverUrl configured. Set it in StreamingAssets/server-config.json or pass ?server=<host> in the WebGL URL.");
                return false;
            }

            transport.SetConnectionData(true, endpoint.host, endpoint.port);
            var clientConnectionData = transport.ConnectionData;
            clientConnectionData.WebSocketPath = endpoint.webSocketPath;
            transport.ConnectionData = clientConnectionData;

            if (endpoint.useEncryption)
            {
                // Passing null CA cert validates against the browser/OS trusted certificate store (Let's Encrypt, Cloudflare, etc.).
                transport.SetClientSecrets(endpoint.host, caCertificate: null);
            }

            string scheme = endpoint.useWebSockets ? (endpoint.useEncryption ? "wss" : "ws") : "udp";
            Debug.Log($"[NetworkConfigLoader] Client transport configured: {scheme}://{endpoint.host}:{endpoint.port}{endpoint.webSocketPath}");
            return true;
        }

        private static bool TryLoadTlsPemPair(string certPath, string keyPath, out string certPem, out string keyPem)
        {
            certPem = null;
            keyPem = null;
#if !UNITY_WEBGL || UNITY_EDITOR
            if (string.IsNullOrWhiteSpace(certPath) || string.IsNullOrWhiteSpace(keyPath))
                return false;
            if (!File.Exists(certPath) || !File.Exists(keyPath))
                return false;

            certPem = File.ReadAllText(certPath);
            keyPem = File.ReadAllText(keyPath);
            return !string.IsNullOrWhiteSpace(certPem) && !string.IsNullOrWhiteSpace(keyPem);
#else
            return false;
#endif
        }

        private static bool TryReadArgValue(string[] args, ref int index, string key, out string value)
        {
            value = null;
            string current = args[index];
            string prefix = key + "=";
            if (current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = current.Substring(prefix.Length).Trim();
                return !string.IsNullOrEmpty(value);
            }
            if (string.Equals(current, key, StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
            {
                index++;
                value = args[index].Trim();
                return !string.IsNullOrEmpty(value);
            }
            return false;
        }

        private static bool TryParseBool(string raw, out bool result)
        {
            result = false;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (string.Equals(s, "1", StringComparison.Ordinal) || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase))
            {
                result = true;
                return true;
            }
            if (string.Equals(s, "0", StringComparison.Ordinal) || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase))
            {
                result = false;
                return true;
            }
            return false;
        }
    }
}
