using NUnit.Framework;
using Platformer.Networking;
using UnityEngine;

namespace Game2DPlatformerMultiplayer.Tests.EditMode
{
    public class ServerTelemetryTests
    {
        [Test]
        public void ComputeRoomStatus_ClassifiesAllStatesCorrectly()
        {
            Assert.AreEqual("IDLE", MultiRoomManager.ComputeRoomStatus(isPrivate: false, matchEnded: false, occupancy: 0, maxPlayers: 4, hasLevel: false));
            Assert.AreEqual("PUBLIC", MultiRoomManager.ComputeRoomStatus(isPrivate: false, matchEnded: false, occupancy: 2, maxPlayers: 4, hasLevel: true));
            Assert.AreEqual("PRIVATE", MultiRoomManager.ComputeRoomStatus(isPrivate: true, matchEnded: false, occupancy: 1, maxPlayers: 4, hasLevel: true));
            Assert.AreEqual("PRIVATE", MultiRoomManager.ComputeRoomStatus(isPrivate: true, matchEnded: false, occupancy: 0, maxPlayers: 4, hasLevel: false));
            Assert.AreEqual("FULL", MultiRoomManager.ComputeRoomStatus(isPrivate: false, matchEnded: false, occupancy: 4, maxPlayers: 4, hasLevel: true));
            Assert.AreEqual("FULL", MultiRoomManager.ComputeRoomStatus(isPrivate: true, matchEnded: false, occupancy: 4, maxPlayers: 4, hasLevel: true));
            Assert.AreEqual("ENDED", MultiRoomManager.ComputeRoomStatus(isPrivate: false, matchEnded: true, occupancy: 2, maxPlayers: 4, hasLevel: true));
            Assert.AreEqual("ENDED", MultiRoomManager.ComputeRoomStatus(isPrivate: true, matchEnded: true, occupancy: 4, maxPlayers: 4, hasLevel: true));
        }

        [Test]
        public void ServerTelemetrySnapshot_RoundTripsJsonForAllRoomStates()
        {
            var snapshot = new ServerTelemetrySnapshot
            {
                schemaVersion = "1.0",
                capturedAtUtc = "2026-12-21T10:00:00.0000000Z",
                isListening = true,
                uptimeSeconds = 123.5f,
                currentFps = 29.8f,
                targetFrameRate = 30,
                activeRoomCount = 4,
                maxRooms = 10,
                maxPlayersPerRoom = 4,
                totalConnectedClients = 9,
                totalPendingClients = 1,
                managedMemoryMb = 42.25f,
                listeningEndpoint = "ws://127.0.0.1:7777/",
                telemetryPort = 7778,
                rooms = new[]
                {
                    new RoomTelemetrySnapshot
                    {
                        roomId = 0, status = "IDLE", roomCode = "", isPrivate = false, matchEnded = false,
                        worldOriginX = 0f, maxPlayers = 4, spawnedObjectCount = 0, hasLevel = false,
                        clientIds = new ulong[0], pendingClientIds = new ulong[0]
                    },
                    new RoomTelemetrySnapshot
                    {
                        roomId = 1, status = "PUBLIC", roomCode = "", isPrivate = false, matchEnded = false,
                        worldOriginX = 1000f, maxPlayers = 4, spawnedObjectCount = 12, hasLevel = true,
                        clientIds = new ulong[] { 1, 2 }, pendingClientIds = new ulong[] { 3 }
                    },
                    new RoomTelemetrySnapshot
                    {
                        roomId = 2, status = "PRIVATE", roomCode = "X7K9", isPrivate = true, matchEnded = false,
                        worldOriginX = 2000f, maxPlayers = 4, spawnedObjectCount = 8, hasLevel = true,
                        clientIds = new ulong[] { 4 }, pendingClientIds = new ulong[0]
                    },
                    new RoomTelemetrySnapshot
                    {
                        roomId = 3, status = "FULL", roomCode = "", isPrivate = false, matchEnded = false,
                        worldOriginX = 3000f, maxPlayers = 4, spawnedObjectCount = 20, hasLevel = true,
                        clientIds = new ulong[] { 5, 6, 7, 8 }, pendingClientIds = new ulong[0]
                    },
                    new RoomTelemetrySnapshot
                    {
                        roomId = 4, status = "ENDED", roomCode = "AB12", isPrivate = true, matchEnded = true,
                        worldOriginX = 4000f, maxPlayers = 4, spawnedObjectCount = 15, hasLevel = true,
                        clientIds = new ulong[] { 9, 10 }, pendingClientIds = new ulong[0]
                    }
                },
                recentEvents = new[]
                {
                    new ServerEventEntry
                    {
                        timestampUtc = "2026-12-21T09:59:59.0000000Z",
                        severity = "INFO",
                        category = "Auth",
                        message = "Approved client 1 -> Room 1 (QUICK) [1/4]."
                    }
                }
            };

            string json = JsonUtility.ToJson(snapshot);
            Assert.IsNotEmpty(json);

            var restored = JsonUtility.FromJson<ServerTelemetrySnapshot>(json);
            Assert.IsNotNull(restored);
            Assert.AreEqual("1.0", restored.schemaVersion);
            Assert.IsTrue(restored.isListening);
            Assert.AreEqual(4, restored.activeRoomCount);
            Assert.AreEqual(10, restored.maxRooms);
            Assert.AreEqual(9, restored.totalConnectedClients);
            Assert.AreEqual(1, restored.totalPendingClients);
            Assert.AreEqual("ws://127.0.0.1:7777/", restored.listeningEndpoint);
            Assert.AreEqual(5, restored.rooms.Length);

            Assert.AreEqual("IDLE", restored.rooms[0].status);
            Assert.AreEqual("PUBLIC", restored.rooms[1].status);
            Assert.AreEqual(2, restored.rooms[1].clientIds.Length);
            Assert.AreEqual(1, restored.rooms[1].pendingClientIds.Length);
            Assert.AreEqual("PRIVATE", restored.rooms[2].status);
            Assert.AreEqual("X7K9", restored.rooms[2].roomCode);
            Assert.AreEqual("FULL", restored.rooms[3].status);
            Assert.AreEqual(4, restored.rooms[3].clientIds.Length);
            Assert.AreEqual("ENDED", restored.rooms[4].status);
            Assert.IsTrue(restored.rooms[4].matchEnded);
            Assert.AreEqual(1, restored.recentEvents.Length);
            Assert.AreEqual("Auth", restored.recentEvents[0].category);
        }

        [Test]
        public void ServerEventRingBuffer_CapsCapacityAndEvictsOldest()
        {
            var ring = new ServerEventRingBuffer(capacity: 5);
            Assert.AreEqual(5, ring.Capacity);
            Assert.AreEqual(0, ring.Count);

            for (int i = 0; i < 8; i++)
            {
                ring.Add("INFO", "Rooms", $"event-{i}");
            }

            Assert.AreEqual(5, ring.Count);
            ServerEventEntry[] items = ring.ToArray();
            Assert.AreEqual(5, items.Length);
            Assert.AreEqual("event-3", items[0].message);
            Assert.AreEqual("event-7", items[4].message);

            ring.Clear();
            Assert.AreEqual(0, ring.Count);
            Assert.AreEqual(0, ring.ToArray().Length);
        }

        [Test]
        public void ServerTelemetryBridge_ShouldEnableTelemetry_RespectsOptInAndPorts()
        {
            Assert.IsFalse(ServerTelemetryBridge.ShouldEnableTelemetry(null, null, null, out int defaultPort));
            Assert.AreEqual(ServerTelemetryBridge.DefaultTelemetryPort, defaultPort);

            Assert.IsTrue(ServerTelemetryBridge.ShouldEnableTelemetry("true", "7799", null, out int envPort));
            Assert.AreEqual(7799, envPort);

            Assert.IsFalse(ServerTelemetryBridge.ShouldEnableTelemetry("false", "7799", null, out int disabledPort));
            Assert.AreEqual(7799, disabledPort);

            Assert.IsTrue(ServerTelemetryBridge.ShouldEnableTelemetry(null, null, new[] { "--telemetry-port=8888" }, out int cliPortEq));
            Assert.AreEqual(8888, cliPortEq);

            Assert.IsTrue(ServerTelemetryBridge.ShouldEnableTelemetry(null, null, new[] { "--telemetry-port", "8890" }, out int cliPortSep));
            Assert.AreEqual(8890, cliPortSep);

            // Reject privileged or out-of-range ports (falls back to default port).
            Assert.IsFalse(ServerTelemetryBridge.ShouldEnableTelemetry(null, "80", new[] { "--telemetry-port=99999" }, out int fallbackPort));
            Assert.AreEqual(ServerTelemetryBridge.DefaultTelemetryPort, fallbackPort);
        }
    }
}
