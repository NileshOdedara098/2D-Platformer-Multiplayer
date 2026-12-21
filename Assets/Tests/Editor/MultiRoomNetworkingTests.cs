using System.IO;
using System.Text;
using NUnit.Framework;
using Platformer.Networking;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Game2DPlatformerMultiplayer.Tests.EditMode
{
    public class MultiRoomNetworkingTests
    {
        [Test]
        public void ParseConnectionRequest_HandlesQuickMatchAndEmptyPayload()
        {
            Assert.IsTrue(MultiRoomManager.ParseConnectionRequest(null, out bool isPriv1, out string code1, out string err1));
            Assert.IsFalse(isPriv1);
            Assert.IsNull(code1);
            Assert.IsNull(err1);

            Assert.IsTrue(MultiRoomManager.ParseConnectionRequest(Encoding.UTF8.GetBytes("QUICK"), out bool isPriv2, out string code2, out string err2));
            Assert.IsFalse(isPriv2);
            Assert.IsNull(code2);
            Assert.IsNull(err2);
        }

        [Test]
        public void ParseConnectionRequest_HandlesPrivateCodesAndRejectsInvalidPayloads()
        {
            Assert.IsTrue(MultiRoomManager.ParseConnectionRequest(Encoding.UTF8.GetBytes("code:a9b2"), out bool isPriv, out string code, out string err));
            Assert.IsTrue(isPriv);
            Assert.AreEqual("A9B2", code);
            Assert.IsNull(err);

            Assert.IsFalse(MultiRoomManager.ParseConnectionRequest(Encoding.UTF8.GetBytes("CODE:12"), out _, out _, out string shortErr));
            Assert.IsNotEmpty(shortErr);

            Assert.IsFalse(MultiRoomManager.ParseConnectionRequest(Encoding.UTF8.GetBytes("CODE:AB$D"), out _, out _, out string badCharErr));
            Assert.IsNotEmpty(badCharErr);

            Assert.IsFalse(MultiRoomManager.ParseConnectionRequest(Encoding.UTF8.GetBytes("FOO:BAR"), out _, out _, out string modeErr));
            Assert.IsNotEmpty(modeErr);

            Assert.IsFalse(MultiRoomManager.ParseConnectionRequest(new byte[128], out _, out _, out string sizeErr));
            Assert.IsNotEmpty(sizeErr);
        }

        [Test]
        public void GetRoomOrigin_UsesSpatialGridSpacingAlongX()
        {
            Assert.AreEqual(Vector3.zero, MultiRoomManager.GetRoomOrigin(RoomEntity.UnassignedRoomId, 1000f));
            Assert.AreEqual(new Vector3(0f, 0f, 0f), MultiRoomManager.GetRoomOrigin(0, 1000f));
            Assert.AreEqual(new Vector3(3000f, 0f, 0f), MultiRoomManager.GetRoomOrigin(3, 1000f));
            Assert.AreEqual(new Vector3(9000f, 0f, 0f), MultiRoomManager.GetRoomOrigin(9, 1000f));
        }

        [Test]
        public void RoomClientConnector_EncodesPayloadsAndGeneratesValidCodes()
        {
            Assert.AreEqual("QUICK", RoomClientConnector.EncodeQuickMatchPayload());
            Assert.AreEqual("CODE:X7K9", RoomClientConnector.EncodePrivateRoomPayload(" x7k9 "));

            for (int i = 0; i < 20; i++)
            {
                string code = RoomClientConnector.GenerateRoomCode();
                Assert.AreEqual(4, code.Length);
                Assert.IsTrue(MultiRoomManager.ParseConnectionRequest(
                    Encoding.UTF8.GetBytes(RoomClientConnector.EncodePrivateRoomPayload(code)),
                    out bool isPriv,
                    out string parsed,
                    out _));
                Assert.IsTrue(isPriv);
                Assert.AreEqual(code, parsed);
            }
        }

        [Test]
        public void NetworkConfigLoader_ParsesJsonUrlQueriesAndWssUrls()
        {
            var ep = new NetworkConfigLoader.ResolvedEndpoint
            {
                host = "",
                port = 443,
                listenAddress = "0.0.0.0",
                webSocketPath = "/",
                useWebSockets = true,
                useEncryption = true
            };

            NetworkConfigLoader.ApplyJsonOverrides(
                "{\"serverUrl\":\"wss://play.example.com/game\",\"port\":443,\"useWebSockets\":true,\"useEncryption\":true}",
                ref ep,
                isServer: false);
            NetworkConfigLoader.NormalizeServerUrl(ref ep, isServer: false);

            Assert.AreEqual("play.example.com", ep.host);
            Assert.AreEqual((ushort)443, ep.port);
            Assert.AreEqual("/game", ep.webSocketPath);
            Assert.IsTrue(ep.useWebSockets);
            Assert.IsTrue(ep.useEncryption);

            NetworkConfigLoader.ApplyUrlQueryOverrides(
                "https://user.github.io/game/?server=alt.example.com&port=8443&path=/ws&room=ab12",
                ref ep,
                out string inviteRoom);

            Assert.AreEqual("alt.example.com", ep.host);
            Assert.AreEqual((ushort)8443, ep.port);
            Assert.AreEqual("/ws", ep.webSocketPath);
            Assert.AreEqual("AB12", inviteRoom);
        }

        [Test]
        public void NetworkConfigLoader_ParsesCloudflareTunnelUrlAndInviteRoom()
        {
            var ep = new NetworkConfigLoader.ResolvedEndpoint
            {
                host = "",
                port = 0,
                listenAddress = "0.0.0.0",
                webSocketPath = "/",
                useWebSockets = true,
                useEncryption = true
            };

            NetworkConfigLoader.ApplyUrlQueryOverrides(
                "https://user.github.io/game/?server=demo-words.trycloudflare.com&port=443&room=ABCD",
                ref ep,
                out string inviteRoom);
            NetworkConfigLoader.NormalizeServerUrl(ref ep, isServer: false);

            Assert.AreEqual("demo-words.trycloudflare.com", ep.host);
            Assert.AreEqual((ushort)443, ep.port);
            Assert.IsTrue(ep.useWebSockets);
            Assert.IsTrue(ep.useEncryption);
            Assert.AreEqual("ABCD", inviteRoom);
        }

        [Test]
        public void NetworkPrefabLists_AllEntriesHaveNetworkObjectAndRoomEntity()
        {
            string[] listPaths =
            {
                "Assets/DefaultNetworkPrefabs.asset",
                "Assets/_Project/Network/NetworkPrefabsList.asset"
            };

            foreach (string listPath in listPaths)
            {
                var listAsset = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(listPath);
                Assert.IsNotNull(listAsset, $"Missing NetworkPrefabsList at {listPath}");
                Assert.GreaterOrEqual(listAsset.PrefabList.Count, 4, $"Expected Player, Enemy, Alien, and LevelRoom in {listPath}");

                foreach (NetworkPrefab entry in listAsset.PrefabList)
                {
                    Assert.IsNotNull(entry.Prefab, $"Null prefab entry in {listPath}");
                    Assert.IsNotNull(entry.Prefab.GetComponent<NetworkObject>(), $"{entry.Prefab.name} missing NetworkObject");
                    Assert.IsNotNull(entry.Prefab.GetComponent<RoomEntity>(), $"{entry.Prefab.name} missing RoomEntity");
                }
            }
        }

        [Test]
        public void StreamingAssetsServerConfig_ContainsNoHardcodedPrivateIp()
        {
            string configPath = Path.Combine(Application.streamingAssetsPath, NetworkConfigLoader.ConfigFileName);
            Assert.IsTrue(File.Exists(configPath), $"Missing {configPath}");
            string json = File.ReadAllText(configPath);
            Assert.IsFalse(json.Contains("127.0.0.1"), "server-config.json should not hardcode 127.0.0.1");
            Assert.IsFalse(json.Contains("192.168."), "server-config.json should not contain private LAN IPs");
            Assert.IsFalse(json.Contains("BEGIN PRIVATE KEY"), "server-config.json must never contain TLS private keys");
        }

        [Test]
        public void PlayerSettings_WebGLAndServerBuildSettingsConfigured()
        {
            Assert.AreEqual(WebGLCompressionFormat.Brotli, PlayerSettings.WebGL.compressionFormat);
            Assert.IsTrue(PlayerSettings.WebGL.decompressionFallback);
            Assert.IsTrue(PlayerSettings.stripEngineCode);
            Assert.GreaterOrEqual((int)PlayerSettings.GetManagedStrippingLevel(NamedBuildTarget.WebGL), (int)ManagedStrippingLevel.Medium);
            Assert.IsTrue(PlayerSettings.dedicatedServerOptimizations);
        }
    }
}
