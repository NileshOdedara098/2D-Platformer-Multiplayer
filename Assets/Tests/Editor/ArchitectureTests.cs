using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game2DPlatformerMultiplayer.Tests.EditMode
{
    public class ArchitectureTests
    {
        private readonly List<Object> createdObjects = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = createdObjects.Count - 1; i >= 0; i--)
            {
                if (createdObjects[i] != null) Object.DestroyImmediate(createdObjects[i]);
            }
            createdObjects.Clear();
        }

        [Test]
        public void RuntimeScripts_HaveAtMostOneMonoBehaviourPerFile_MatchingFileName()
        {
            string scriptsDir = Path.Combine(Application.dataPath, "Scripts");
            if (!Directory.Exists(scriptsDir))
            {
                scriptsDir = Path.Combine(Application.dataPath, "scripts");
            }
            if (!Directory.Exists(scriptsDir)) Assert.Inconclusive("No Assets/Scripts or Assets/scripts directory found.");

            var mbRegex = new Regex(@"\bclass\s+(\w+)\s*:\s*[^{]*\bMonoBehaviour\b", RegexOptions.Compiled);
            foreach (string file in Directory.GetFiles(scriptsDir, "*.cs", SearchOption.AllDirectories))
            {
                MatchCollection matches = mbRegex.Matches(File.ReadAllText(file));
                Assert.LessOrEqual(matches.Count, 1, $"{Path.GetFileName(file)} declares multiple MonoBehaviours.");
                if (matches.Count == 1)
                {
                    Assert.AreEqual(Path.GetFileNameWithoutExtension(file), matches[0].Groups[1].Value);
                }
            }
        }

        [Test]
        public void Prefabs_HaveZeroMissingScripts()
        {
            string[] prefabGuids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" });
            foreach (string guid in prefabGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsNotNull(prefab, $"Failed to load prefab at {path}");
                foreach (Transform node in prefab.GetComponentsInChildren<Transform>(true))
                {
                    Assert.AreEqual(0, GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(node.gameObject),
                        $"Prefab '{path}' object '{node.name}' has missing script(s).");
                }
            }
        }
    }
}
