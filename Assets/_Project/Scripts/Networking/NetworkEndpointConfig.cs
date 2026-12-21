using UnityEngine;

namespace Platformer.Networking
{
    /// <summary>
    /// Optional ScriptableObject supplying non-secret default endpoint settings for <see cref="NetworkConfigLoader"/>.
    /// Leave <see cref="serverUrl"/> empty in public repositories and provide real endpoints via
    /// <c>StreamingAssets/server-config.json</c>, WebGL URL query parameters, or server environment variables.
    /// </summary>
    [CreateAssetMenu(fileName = "NetworkEndpointConfig", menuName = "Platformer/Network Endpoint Config")]
    public class NetworkEndpointConfig : ScriptableObject
    {
        [Tooltip("Public hostname or wss:// endpoint (leave blank in public repos; override via StreamingAssets or URL query).")]
        public string serverUrl = "";

        [Tooltip("Remote port for client connections (443 for wss:// WebGL production, 7777 for local dev).")]
        public ushort port = 443;

        [Tooltip("Local IP address the dedicated server binds to (must be an IP such as 0.0.0.0, never a hostname).")]
        public string serverListenAddress = "0.0.0.0";

        [Tooltip("Port the dedicated server listens on locally (behind a TLS reverse proxy or directly).")]
        public ushort serverListenPort = 7777;

        [Tooltip("WebSocket path used by UnityTransport when UseWebSockets is enabled.")]
        public string webSocketPath = "/";

        [Tooltip("Enable WebSockets on UnityTransport (required for WebGL builds).")]
        public bool useWebSockets = true;

        [Tooltip("Enable TLS encryption (wss://). Automatically forced on in WebGL release builds.")]
        public bool useEncryption = true;
    }
}
