using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        // Customize these folder candidates to match the project's pure-domain layout.
        private static readonly string[] DomainFolderCandidates =
        {
            "Core",
            "Domain",
            "Model",
            "Rules",
        };

        private static readonly string[] ForbiddenDomainUsingPatterns =
        {
            @"^\s*using\s+UnityEngine\.UI\s*;",
            @"^\s*using\s+UnityEngine\.UIElements\s*;",
            @"^\s*using\s+TMPro\s*;",
        };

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
            string scriptsDir = ResolveScriptsDirectory();
            if (scriptsDir == null) Assert.Inconclusive("No Assets/Scripts or Assets/scripts directory found.");

            var mbRegex = new Regex(@"\bclass\s+(\w+)\s*:\s*[^{]*\bMonoBehaviour\b", RegexOptions.Compiled);
            foreach (string file in Directory.GetFiles(scriptsDir, "*.cs", SearchOption.AllDirectories))
            {
                string source = StripCommentsAndStrings(File.ReadAllText(file));
                MatchCollection matches = mbRegex.Matches(source);
                Assert.LessOrEqual(matches.Count, 1, $"{Path.GetFileName(file)} declares multiple MonoBehaviours.");
                if (matches.Count == 1)
                {
                    Assert.AreEqual(Path.GetFileNameWithoutExtension(file), matches[0].Groups[1].Value,
                        $"MonoBehaviour class in '{Path.GetFileName(file)}' must match its filename.");
                }
            }
        }

        [Test]
        public void DomainTypes_DoNotReferencePresentationNamespacesOrSingletons()
        {
            string scriptsDir = ResolveScriptsDirectory();
            if (scriptsDir == null) Assert.Inconclusive("No Assets/Scripts or Assets/scripts directory found.");

            var domainDirs = DomainFolderCandidates
                .Select(name => Path.Combine(scriptsDir, name))
                .Where(Directory.Exists)
                .ToList();

            // Also support nested subdirectories with matching names (e.g., Assets/Scripts/Game/Model).
            if (domainDirs.Count == 0)
            {
                domainDirs = Directory.GetDirectories(scriptsDir, "*", SearchOption.AllDirectories)
                    .Where(d => DomainFolderCandidates.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                    .ToList();
            }

            if (domainDirs.Count == 0)
            {
                Assert.Inconclusive("No pure-domain script folder found matching DomainFolderCandidates.");
            }

            var mbRegex = new Regex(@"\bclass\s+\w+\s*:\s*[^{]*\bMonoBehaviour\b", RegexOptions.Compiled);
            var instanceRegex = new Regex(@"\b[A-Z]\w*\.Instance\b", RegexOptions.Compiled);
            var usingRegexes = ForbiddenDomainUsingPatterns
                .Select(p => new Regex(p, RegexOptions.Compiled | RegexOptions.Multiline))
                .ToList();

            var violations = new List<string>();
            foreach (string dir in domainDirs)
            {
                foreach (string file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
                {
                    string stripped = StripCommentsAndStrings(File.ReadAllText(file));
                    if (mbRegex.IsMatch(stripped)) continue; // MonoBehaviours belong to presentation/glue layer.

                    foreach (Regex rx in usingRegexes)
                    {
                        if (rx.IsMatch(stripped))
                        {
                            violations.Add($"{file}: references forbidden UI/presentation namespace ({rx})");
                        }
                    }

                    if (instanceRegex.IsMatch(stripped))
                    {
                        violations.Add($"{file}: pure domain type accesses singleton '.Instance'");
                    }
                }
            }

            Assert.IsEmpty(violations, "Domain purity violations:\n" + string.Join("\n", violations));
        }

        [Test]
        public void SingletonBehaviours_DeclareAwakeAndOnDestroyCleanup()
        {
            string scriptsDir = ResolveScriptsDirectory();
            if (scriptsDir == null) Assert.Inconclusive("No Assets/Scripts or Assets/scripts directory found.");

            var mbRegex = new Regex(@"\bclass\s+(\w+)\s*:\s*[^{]*\bMonoBehaviour\b", RegexOptions.Compiled);
            var staticInstanceRegex = new Regex(@"\bpublic\s+static\s+\w+\s+Instance\b", RegexOptions.Compiled);
            var awakeRegex = new Regex(@"\bvoid\s+Awake\s*\(", RegexOptions.Compiled);
            var onDestroyRegex = new Regex(@"\bvoid\s+OnDestroy\s*\(", RegexOptions.Compiled);

            var checkedCount = 0;
            var violations = new List<string>();
            foreach (string file in Directory.GetFiles(scriptsDir, "*.cs", SearchOption.AllDirectories))
            {
                string stripped = StripCommentsAndStrings(File.ReadAllText(file));
                if (!mbRegex.IsMatch(stripped) || !staticInstanceRegex.IsMatch(stripped)) continue;

                checkedCount++;
                if (!awakeRegex.IsMatch(stripped))
                    violations.Add($"{Path.GetFileName(file)}: declares static Instance without Awake() duplicate guard.");
                if (!onDestroyRegex.IsMatch(stripped))
                    violations.Add($"{Path.GetFileName(file)}: declares static Instance without OnDestroy() cleanup.");
            }

            if (checkedCount == 0) Assert.Inconclusive("No MonoBehaviour static Instance singletons found.");
            Assert.IsEmpty(violations, "Singleton lifecycle violations:\n" + string.Join("\n", violations));
        }

        [Test]
        public void Prefabs_HaveZeroMissingScripts()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Prefabs"))
            {
                Assert.Inconclusive("No Assets/Prefabs folder found.");
            }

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

        [Test]
        public void Scenes_HaveZeroMissingScripts()
        {
            var scenePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
            {
                if (!string.IsNullOrEmpty(s.path) && File.Exists(s.path)) scenePaths.Add(s.path);
            }

            if (AssetDatabase.IsValidFolder("Assets/Scenes"))
            {
                foreach (string guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Scenes" }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) scenePaths.Add(path);
                }
            }

            if (scenePaths.Count == 0) Assert.Inconclusive("No scene files found in EditorBuildSettings or Assets/Scenes.");

            // Inspect YAML m_Script references directly so open/dirty Editor scenes are never disturbed.
            var nullScriptRegex = new Regex(@"^\s*m_Script:\s*\{fileID:\s*0\s*\}", RegexOptions.Compiled);
            var guidScriptRegex = new Regex(@"^\s*m_Script:\s*\{[^}]*\bguid:\s*([0-9a-fA-F]{32})", RegexOptions.Compiled);
            var violations = new List<string>();

            foreach (string scenePath in scenePaths.OrderBy(p => p))
            {
                string[] lines = File.ReadAllLines(scenePath);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (nullScriptRegex.IsMatch(lines[i]))
                    {
                        violations.Add($"{scenePath}:{i + 1}: null m_Script reference ({{fileID: 0}})");
                        continue;
                    }

                    Match m = guidScriptRegex.Match(lines[i]);
                    if (m.Success)
                    {
                        string scriptGuid = m.Groups[1].Value;
                        if (string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(scriptGuid)))
                        {
                            violations.Add($"{scenePath}:{i + 1}: missing script asset for GUID {scriptGuid}");
                        }
                    }
                }
            }

            Assert.IsEmpty(violations, "Scene missing-script violations:\n" + string.Join("\n", violations));
        }

        [Test]
        public void SpecTestRefs_ResolveToExistingNUnitTests()
        {
            string packDir = ResolveExternalProjectPackDir();
            if (string.IsNullOrEmpty(packDir))
            {
                Assert.Inconclusive("No external unity-project-* pack matched (set UNITY_PROJECT_PACK_DIR to enforce).");
            }

            string specsDir = Path.Combine(packDir, "designs", "specs");
            if (!Directory.Exists(specsDir))
            {
                Assert.Inconclusive($"No designs/specs directory found in pack '{packDir}'.");
            }

            var referencedTests = new List<(string specName, string testRef)>();
            foreach (string specFile in Directory.GetFiles(specsDir, "*.md"))
            {
                if (Path.GetFileName(specFile).StartsWith("_TEMPLATE", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string testRef in ParseSpecTestRefs(File.ReadAllText(specFile)))
                {
                    referencedTests.Add((Path.GetFileName(specFile), testRef));
                }
            }

            if (referencedTests.Count == 0)
            {
                Assert.Inconclusive("No editmode_tests/playmode_tests entries declared in specs.");
            }

            var discoveredTests = CollectLoadedNUnitTestNames();
            var missing = new List<string>();
            foreach (var item in referencedTests)
            {
                if (!discoveredTests.Contains(item.testRef))
                {
                    missing.Add($"{item.specName}: referenced test '{item.testRef}' not found in loaded NUnit assemblies.");
                }
            }

            Assert.IsEmpty(missing, "Unresolved spec test_ref entries:\n" + string.Join("\n", missing));
        }

        private static string ResolveScriptsDirectory()
        {
            string scriptsDir = Path.Combine(Application.dataPath, "Scripts");
            if (Directory.Exists(scriptsDir)) return scriptsDir;
            scriptsDir = Path.Combine(Application.dataPath, "scripts");
            return Directory.Exists(scriptsDir) ? scriptsDir : null;
        }

        private static string StripCommentsAndStrings(string code)
        {
            var pattern = @"(@""(?:""""|[^""])*""|""(?:\\.|[^""\\])*""|//[^\n]*|/\*[\s\S]*?\*/)";
            return Regex.Replace(code, pattern, m => m.Value.StartsWith("/") ? " " : "\"\"");
        }

        private static string ResolveExternalProjectPackDir()
        {
            string envDir = Environment.GetEnvironmentVariable("UNITY_PROJECT_PACK_DIR");
            if (!string.IsNullOrEmpty(envDir) && Directory.Exists(envDir)) return envDir;

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string pluginsRoot = Path.Combine(home, ".gemini", "config", "plugins");
            if (!Directory.Exists(pluginsRoot)) return null;

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var wsRegex = new Regex(@"""workspacePath""\s*:\s*""([^""]+)""", RegexOptions.Compiled);

            foreach (string pack in Directory.GetDirectories(pluginsRoot, "unity-project-*"))
            {
                string metaPath = Path.Combine(pack, "project.json");
                if (!File.Exists(metaPath)) continue;
                Match m = wsRegex.Match(File.ReadAllText(metaPath));
                if (!m.Success) continue;
                string ws = m.Groups[1].Value.Replace(@"\\", @"\");
                try
                {
                    string normalized = Path.GetFullPath(ws)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (string.Equals(normalized, projectRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return pack;
                    }
                }
                catch (Exception)
                {
                    // Ignore malformed workspace paths in unrelated packs.
                }
            }

            return null;
        }

        private static IEnumerable<string> ParseSpecTestRefs(string mdText)
        {
            if (!mdText.StartsWith("---")) yield break;
            string[] parts = mdText.Split(new[] { "---" }, 3, StringSplitOptions.None);
            if (parts.Length < 3) yield break;

            string activeKey = null;
            foreach (string rawLine in parts[1].Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                string trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#")) continue;

                if (trimmed.StartsWith("- ") && (activeKey == "editmode_tests" || activeKey == "playmode_tests"))
                {
                    string item = trimmed.Substring(2).Trim().Trim('"', '\'');
                    if (!string.IsNullOrEmpty(item)) yield return item;
                    continue;
                }

                if (line.StartsWith(" ") || line.StartsWith("\t") || !line.Contains(":")) continue;

                int idx = line.IndexOf(':');
                string key = line.Substring(0, idx).Trim();
                string val = line.Substring(idx + 1).Split(new[] { " #" }, StringSplitOptions.None)[0].Trim();
                activeKey = key;

                if ((key == "editmode_tests" || key == "playmode_tests") && val.StartsWith("[") && val.EndsWith("]"))
                {
                    string inner = val.Substring(1, val.Length - 2).Trim();
                    if (!string.IsNullOrEmpty(inner))
                    {
                        foreach (string entry in inner.Split(','))
                        {
                            string clean = entry.Trim().Trim('"', '\'');
                            if (!string.IsNullOrEmpty(clean)) yield return clean;
                        }
                    }
                }
            }
        }

        private static HashSet<string> CollectLoadedNUnitTestNames()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types.Where(t => t != null).ToArray();
                }

                foreach (Type t in types)
                {
                    foreach (MethodInfo method in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        bool isTest = method.GetCustomAttributes(true).Any(a =>
                        {
                            string attrName = a.GetType().Name;
                            return attrName == "TestAttribute" || attrName == "UnityTestAttribute" || attrName == "TestCaseAttribute";
                        });
                        if (!isTest) continue;

                        names.Add(method.Name);
                        names.Add($"{t.Name}.{method.Name}");
                        if (!string.IsNullOrEmpty(t.FullName)) names.Add($"{t.FullName}.{method.Name}");
                    }
                }
            }
            return names;
        }
    }
}
