using System;

namespace Platformer.Networking
{
    /// <summary>
    /// Structured server event entry included in local telemetry snapshots.
    /// Safe across all build targets (pure serializable DTO, no networking APIs).
    /// </summary>
    [Serializable]
    public struct ServerEventEntry
    {
        public string timestampUtc;
        public string severity;
        public string category;
        public string message;
    }

    /// <summary>
    /// Read-only telemetry snapshot for a single multi-room slot on the dedicated server.
    /// </summary>
    [Serializable]
    public class RoomTelemetrySnapshot
    {
        public int roomId;
        public string status;
        public string roomCode;
        public bool isPrivate;
        public bool matchEnded;
        public float worldOriginX;
        public int maxPlayers;
        public int spawnedObjectCount;
        public bool hasLevel;
        public ulong[] clientIds;
        public ulong[] pendingClientIds;
    }

    /// <summary>
    /// Read-only top-level snapshot serialized to JSON for the loopback-only Editor Server Monitor.
    /// </summary>
    [Serializable]
    public class ServerTelemetrySnapshot
    {
        public string schemaVersion = "1.0";
        public string capturedAtUtc;
        public bool isListening;
        public float uptimeSeconds;
        public float currentFps;
        public int targetFrameRate;
        public int activeRoomCount;
        public int maxRooms;
        public int maxPlayersPerRoom;
        public int totalConnectedClients;
        public int totalPendingClients;
        public float managedMemoryMb;
        public string listeningEndpoint;
        public int telemetryPort;
        public RoomTelemetrySnapshot[] rooms;
        public ServerEventEntry[] recentEvents;
    }

    /// <summary>
    /// Fixed-capacity ring buffer for structured server events.
    /// Keeps memory bounded without growing unboundedly during long server sessions.
    /// </summary>
    public sealed class ServerEventRingBuffer
    {
        public const int DefaultCapacity = 100;

        private readonly ServerEventEntry[] _buffer;
        private readonly object _lock = new object();
        private int _head;
        private int _count;

        public int Capacity => _buffer.Length;

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _count;
                }
            }
        }

        public ServerEventRingBuffer(int capacity = DefaultCapacity)
        {
            int safeCapacity = capacity < 1 ? 1 : capacity;
            _buffer = new ServerEventEntry[safeCapacity];
        }

        public void Add(string severity, string category, string message, string timestampUtc = null)
        {
            var entry = new ServerEventEntry
            {
                timestampUtc = string.IsNullOrEmpty(timestampUtc)
                    ? DateTime.UtcNow.ToString("o")
                    : timestampUtc,
                severity = string.IsNullOrEmpty(severity) ? "INFO" : severity,
                category = string.IsNullOrEmpty(category) ? "Server" : category,
                message = message ?? string.Empty
            };

            lock (_lock)
            {
                _buffer[_head] = entry;
                _head = (_head + 1) % _buffer.Length;
                if (_count < _buffer.Length)
                {
                    _count++;
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                Array.Clear(_buffer, 0, _buffer.Length);
                _head = 0;
                _count = 0;
            }
        }

        /// <summary>Returns buffered events ordered oldest-to-newest.</summary>
        public ServerEventEntry[] ToArray()
        {
            lock (_lock)
            {
                if (_count == 0)
                {
                    return Array.Empty<ServerEventEntry>();
                }

                var result = new ServerEventEntry[_count];
                int start = (_head - _count + _buffer.Length) % _buffer.Length;
                for (int i = 0; i < _count; i++)
                {
                    result[i] = _buffer[(start + i) % _buffer.Length];
                }
                return result;
            }
        }
    }
}
