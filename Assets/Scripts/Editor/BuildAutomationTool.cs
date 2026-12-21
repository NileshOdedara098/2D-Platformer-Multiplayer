using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Platformer.Networking;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Automated build, pre-build verification, and post-build artifact verification
/// for WebGL (GitHub Pages) and Linux Dedicated Server targets.
/// Supports one-button Unity Editor menu items, BuildReleaseWindow UI, and -executeMethod CI builds.
/// </summary>
public static class BuildAutomationTool
{
    public enum BuildTargetKind
    {
        WebGL,
        LinuxServer,
        WindowsServer
    }

    [Serializable]
    public class VerificationReport
    {
        public string target;
        public string stage;
        public string timestampUtc;
        public bool passed;
        public long totalBytes;
        public int fileCount;
        public List<string> checks = new List<string>();
        public List<string> warnings = new List<string>();
        public List<string> errors = new List<string>();

        public string FormatSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{stage}] {target}: {(passed ? "PASSED" : "FAILED")}");
            if (fileCount > 0 || totalBytes > 0)
            {
                sb.AppendLine($"Files: {fileCount}, Total Size: {FormatBytes(totalBytes)}");
            }
            if (errors.Count > 0)
            {
                sb.AppendLine($"Errors ({errors.Count}):");
                foreach (string error in errors) sb.AppendLine($"  - {error}");
            }
            if (warnings.Count > 0)
            {
                sb.AppendLine($"Warnings ({warnings.Count}):");
                foreach (string warning in warnings) sb.AppendLine($"  - {warning}");
            }
            if (checks.Count > 0)
            {
                sb.AppendLine($"Checks ({checks.Count}):");
                foreach (string check in checks) sb.AppendLine($"  - {check}");
            }
            return sb.ToString();
        }
    }

    [Serializable]
    public class BuildExecutionResult
    {
        public bool succeeded;
        public string target;
        public string outputPath;
        public long totalBytes;
        public double durationSeconds;
        public VerificationReport preBuildReport;
        public VerificationReport postBuildReport;
        public string summary;
    }

    public const string WebGLProfilePath = "Assets/Settings/Build Profiles/WebGL.asset";
    public const string LinuxServerProfilePath = "Assets/Settings/Build Profiles/LinuxDedicatedServer.asset";
    public const string DefaultWebGLOutputDir = "WebGLBuild";
    public const string DefaultLinuxServerOutputPath = "Builds/LinuxServer/GameServer.x86_64";
    public const string DefaultWindowsServerOutputPath = "Builds/WindowsServer/GameServer.exe";
    public const string WindowsTunnelLauncherPath = "ServerDeploy/Start-Playtest-Tunnel.bat";
    public const string ServerConfigAssetPath = "Assets/StreamingAssets/server-config.json";
    public const string VerificationReportDir = "Logs";
    public const long WebGLRecommendedMaxBytes = 150L * 1024L * 1024L;

    public static readonly string[] ExpectedScenes =
    {
        "Assets/Scenes/MainMenu.unity",
        "Assets/Scenes/GamePlay.unity"
    };

    public static readonly string[] NetworkPrefabListPaths =
    {
        "Assets/DefaultNetworkPrefabs.asset",
        "Assets/_Project/Network/NetworkPrefabsList.asset"
    };

    #region Editor Menu Items

    [MenuItem("Build/Build WebGL (GitHub Pages)", priority = 10)]
    public static void BuildWebGLMenu()
    {
        BuildExecutionResult result = BuildWebGL(DefaultWebGLOutputDir, development: false, cleanOutput: true, revealInFinder: true);
        ShowInteractiveResultDialog("WebGL Build", result);
    }

    [MenuItem("Build/Build Linux Dedicated Server", priority = 20)]
    public static void BuildLinuxServerMenu()
    {
        BuildExecutionResult result = BuildLinuxServer(DefaultLinuxServerOutputPath, development: false, cleanOutput: true, revealInFinder: true);
        ShowInteractiveResultDialog("Linux Dedicated Server Build", result);
    }

    [MenuItem("Build/Build Windows Dedicated Server (Local Test)", priority = 25)]
    public static void BuildWindowsServerMenu()
    {
        BuildExecutionResult result = BuildWindowsServer(DefaultWindowsServerOutputPath, development: false, cleanOutput: true, revealInFinder: true);
        ShowInteractiveResultDialog("Windows Dedicated Server Build", result);
    }

    [MenuItem("Build/Launch Local Server + Cloudflare Tunnel", priority = 40)]
    public static void LaunchWindowsTunnelMenu()
    {
        if (!LaunchWindowsTunnelLauncher(out string error))
        {
            Debug.LogError(error);
            if (!Application.isBatchMode)
            {
                EditorUtility.DisplayDialog("Launch Tunnel Failed", error, "OK");
            }
        }
    }

    [MenuItem("Build/Build All (WebGL + Linux Server)", priority = 30)]
    public static void BuildAllMenu()
    {
        BuildExecutionResult webgl = BuildWebGL(DefaultWebGLOutputDir, development: false, cleanOutput: true, revealInFinder: false);
        BuildExecutionResult server = BuildLinuxServer(DefaultLinuxServerOutputPath, development: false, cleanOutput: true, revealInFinder: false);

        if (!Application.isBatchMode)
        {
            string title = (webgl.succeeded && server.succeeded) ? "Build All Succeeded" : "Build All Completed With Errors";
            EditorUtility.DisplayDialog(title, $"{webgl.summary}\n---\n{server.summary}", "OK");
        }
    }

    [MenuItem("Build/Verify Build Setup (Pre-Build Checks)", priority = 100)]
    public static void VerifyBuildSetupMenu()
    {
        VerificationReport webgl = RunPreBuildChecks(BuildTargetKind.WebGL);
        VerificationReport linuxServer = RunPreBuildChecks(BuildTargetKind.LinuxServer);
        VerificationReport winServer = RunPreBuildChecks(BuildTargetKind.WindowsServer);
        LogReport(webgl);
        LogReport(linuxServer);
        LogReport(winServer);

        if (!Application.isBatchMode)
        {
            bool allOk = webgl.passed && linuxServer.passed && winServer.passed;
            string title = allOk ? "Pre-Build Checks Passed" : "Pre-Build Checks Failed";
            EditorUtility.DisplayDialog(title, $"{webgl.FormatSummary()}\n{linuxServer.FormatSummary()}\n{winServer.FormatSummary()}", "OK");
        }
    }

    [MenuItem("Build/Verify Existing Build Artifacts", priority = 101)]
    public static void VerifyExistingArtifactsMenu()
    {
        VerificationReport webgl = VerifyWebGLArtifacts(DefaultWebGLOutputDir);
        VerificationReport linuxServer = VerifyLinuxServerArtifacts(DefaultLinuxServerOutputPath);
        VerificationReport winServer = VerifyWindowsServerArtifacts(DefaultWindowsServerOutputPath);
        LogReport(webgl);
        LogReport(linuxServer);
        LogReport(winServer);

        if (!Application.isBatchMode)
        {
            bool allOk = webgl.passed && linuxServer.passed && winServer.passed;
            string title = allOk ? "Artifact Verification Passed" : "Artifact Verification Issues";
            EditorUtility.DisplayDialog(title, $"{webgl.FormatSummary()}\n{linuxServer.FormatSummary()}\n{winServer.FormatSummary()}", "OK");
        }
    }

    #endregion

    #region CI / Batchmode Entry Points

    public static void BuildWebGLFromCI()
    {
        string outputDir = GetCliArgValue("-outputPath") ?? GetCliArgValue("-customBuildPath") ?? DefaultWebGLOutputDir;
        bool development = HasCliFlag("-development");
        BuildExecutionResult result = BuildWebGL(outputDir, development, cleanOutput: true, revealInFinder: false);
        ExitForBatchMode(result.succeeded);
    }

    public static void BuildLinuxServerFromCI()
    {
        string outputPath = GetCliArgValue("-outputPath") ?? GetCliArgValue("-customBuildPath") ?? DefaultLinuxServerOutputPath;
        if (!outputPath.EndsWith(".x86_64", StringComparison.OrdinalIgnoreCase))
        {
            outputPath = Path.Combine(outputPath, "GameServer.x86_64");
        }
        bool development = HasCliFlag("-development");
        BuildExecutionResult result = BuildLinuxServer(outputPath, development, cleanOutput: true, revealInFinder: false);
        ExitForBatchMode(result.succeeded);
    }

    public static void BuildWindowsServerFromCI()
    {
        string outputPath = GetCliArgValue("-outputPath") ?? GetCliArgValue("-customBuildPath") ?? DefaultWindowsServerOutputPath;
        if (!outputPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            outputPath = Path.Combine(outputPath, "GameServer.exe");
        }
        bool development = HasCliFlag("-development");
        BuildExecutionResult result = BuildWindowsServer(outputPath, development, cleanOutput: true, revealInFinder: false);
        ExitForBatchMode(result.succeeded);
    }

    public static void BuildAllFromCI()
    {
        bool development = HasCliFlag("-development");
        BuildExecutionResult webgl = BuildWebGL(DefaultWebGLOutputDir, development, cleanOutput: true, revealInFinder: false);
        BuildExecutionResult server = BuildLinuxServer(DefaultLinuxServerOutputPath, development, cleanOutput: true, revealInFinder: false);
        ExitForBatchMode(webgl.succeeded && server.succeeded);
    }

    public static void VerifyAllFromCI()
    {
        VerificationReport webgl = RunPreBuildChecks(BuildTargetKind.WebGL);
        VerificationReport server = RunPreBuildChecks(BuildTargetKind.LinuxServer);
        LogReport(webgl);
        LogReport(server);
        WriteReportToDisk(webgl, "prebuild-webgl");
        WriteReportToDisk(server, "prebuild-linuxserver");
        ExitForBatchMode(webgl.passed && server.passed);
    }

    #endregion

    #region Core Build Execution

    public static BuildExecutionResult BuildWebGL(string outputDir, bool development, bool cleanOutput, bool revealInFinder)
    {
        string resolvedOutput = ResolveProjectPath(string.IsNullOrWhiteSpace(outputDir) ? DefaultWebGLOutputDir : outputDir);
        var result = new BuildExecutionResult
        {
            target = BuildTargetKind.WebGL.ToString(),
            outputPath = resolvedOutput
        };

        result.preBuildReport = RunPreBuildChecks(BuildTargetKind.WebGL);
        LogReport(result.preBuildReport);
        if (!result.preBuildReport.passed)
        {
            result.succeeded = false;
            result.summary = $"WebGL pre-build verification FAILED.\n{result.preBuildReport.FormatSummary()}";
            WriteReportToDisk(result.preBuildReport, "build-verification-webgl");
            return result;
        }

        BuildProfile profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(WebGLProfilePath);
        if (cleanOutput)
        {
            SafeCleanDirectory(resolvedOutput);
        }
        Directory.CreateDirectory(resolvedOutput);

        BuildOptions options = development ? BuildOptions.Development : BuildOptions.None;
        var profileOptions = new BuildPlayerWithProfileOptions
        {
            buildProfile = profile,
            locationPathName = resolvedOutput,
            options = options
        };

        Stopwatch stopwatch = Stopwatch.StartNew();
        BuildReport buildReport = BuildPipeline.BuildPlayer(profileOptions);
        stopwatch.Stop();
        result.durationSeconds = stopwatch.Elapsed.TotalSeconds;

        if (buildReport.summary.result != BuildResult.Succeeded)
        {
            result.succeeded = false;
            result.summary = $"WebGL build FAILED ({buildReport.summary.result}) after {result.durationSeconds:F1}s with {buildReport.summary.totalErrors} error(s).";
            Debug.LogError(result.summary);
            return result;
        }

        // Required so GitHub Pages serves Build/ and TemplateData/ without Jekyll processing.
        EnsureNoJekyllFile(resolvedOutput);

        result.postBuildReport = VerifyWebGLArtifacts(resolvedOutput);
        result.totalBytes = result.postBuildReport.totalBytes;
        result.succeeded = result.postBuildReport.passed;
        LogReport(result.postBuildReport);
        WriteReportToDisk(result.postBuildReport, "build-verification-webgl");

        result.summary =
            $"WebGL build {(result.succeeded ? "SUCCEEDED" : "FAILED VERIFICATION")} in {result.durationSeconds:F1}s.\n" +
            $"Output: {resolvedOutput}\n" +
            $"Size: {FormatBytes(result.totalBytes)} ({result.postBuildReport.fileCount} files)\n" +
            $"Errors: {result.postBuildReport.errors.Count}, Warnings: {result.postBuildReport.warnings.Count}";

        if (result.succeeded)
        {
            Debug.Log(result.summary);
            if (revealInFinder && !Application.isBatchMode)
            {
                EditorUtility.RevealInFinder(Path.Combine(resolvedOutput, "index.html"));
            }
        }
        else
        {
            Debug.LogError(result.summary);
        }

        return result;
    }

    public static BuildExecutionResult BuildLinuxServer(string executablePath, bool development, bool cleanOutput, bool revealInFinder)
    {
        string resolvedExe = ResolveProjectPath(string.IsNullOrWhiteSpace(executablePath) ? DefaultLinuxServerOutputPath : executablePath);
        string outputDir = Path.GetDirectoryName(resolvedExe);
        var result = new BuildExecutionResult
        {
            target = BuildTargetKind.LinuxServer.ToString(),
            outputPath = resolvedExe
        };

        result.preBuildReport = RunPreBuildChecks(BuildTargetKind.LinuxServer);
        LogReport(result.preBuildReport);
        if (!result.preBuildReport.passed)
        {
            result.succeeded = false;
            result.summary = $"Linux Server pre-build verification FAILED.\n{result.preBuildReport.FormatSummary()}";
            WriteReportToDisk(result.preBuildReport, "build-verification-linuxserver");
            return result;
        }

        BuildProfile profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(LinuxServerProfilePath);
        if (cleanOutput && !string.IsNullOrEmpty(outputDir))
        {
            SafeCleanDirectory(outputDir);
        }
        if (!string.IsNullOrEmpty(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        BuildOptions options = development ? BuildOptions.Development : BuildOptions.None;
        var profileOptions = new BuildPlayerWithProfileOptions
        {
            buildProfile = profile,
            locationPathName = resolvedExe,
            options = options
        };

        Stopwatch stopwatch = Stopwatch.StartNew();
        BuildReport buildReport = BuildPipeline.BuildPlayer(profileOptions);
        stopwatch.Stop();
        result.durationSeconds = stopwatch.Elapsed.TotalSeconds;

        if (buildReport.summary.result != BuildResult.Succeeded)
        {
            result.succeeded = false;
            result.summary = $"Linux Server build FAILED ({buildReport.summary.result}) after {result.durationSeconds:F1}s with {buildReport.summary.totalErrors} error(s).";
            Debug.LogError(result.summary);
            return result;
        }

        result.postBuildReport = VerifyLinuxServerArtifacts(resolvedExe);
        result.totalBytes = result.postBuildReport.totalBytes;
        result.succeeded = result.postBuildReport.passed;
        LogReport(result.postBuildReport);
        WriteReportToDisk(result.postBuildReport, "build-verification-linuxserver");

        result.summary =
            $"Linux Server build {(result.succeeded ? "SUCCEEDED" : "FAILED VERIFICATION")} in {result.durationSeconds:F1}s.\n" +
            $"Output: {resolvedExe}\n" +
            $"Size: {FormatBytes(result.totalBytes)} ({result.postBuildReport.fileCount} files)\n" +
            $"Errors: {result.postBuildReport.errors.Count}, Warnings: {result.postBuildReport.warnings.Count}";

        if (result.succeeded)
        {
            Debug.Log(result.summary);
            if (revealInFinder && !Application.isBatchMode)
            {
                EditorUtility.RevealInFinder(resolvedExe);
            }
        }
        else
        {
            Debug.LogError(result.summary);
        }

        return result;
    }

    public static BuildExecutionResult BuildWindowsServer(string executablePath, bool development, bool cleanOutput, bool revealInFinder)
    {
        string resolvedExe = ResolveProjectPath(string.IsNullOrWhiteSpace(executablePath) ? DefaultWindowsServerOutputPath : executablePath);
        string outputDir = Path.GetDirectoryName(resolvedExe);
        var result = new BuildExecutionResult
        {
            target = BuildTargetKind.WindowsServer.ToString(),
            outputPath = resolvedExe
        };

        result.preBuildReport = RunPreBuildChecks(BuildTargetKind.WindowsServer);
        LogReport(result.preBuildReport);
        if (!result.preBuildReport.passed)
        {
            result.succeeded = false;
            result.summary = $"Windows Server pre-build verification FAILED.\n{result.preBuildReport.FormatSummary()}";
            WriteReportToDisk(result.preBuildReport, "build-verification-windowsserver");
            return result;
        }

        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64))
        {
            result.succeeded = false;
            result.summary = "Windows Dedicated Server build support is not installed in this Unity Editor. Install 'Windows Dedicated Server Build Support' via Unity Hub > Installs > Add modules.";
            Debug.LogError(result.summary);
            return result;
        }

        if (cleanOutput && !string.IsNullOrEmpty(outputDir))
        {
            SafeCleanDirectory(outputDir);
        }
        if (!string.IsNullOrEmpty(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        BuildOptions options = development ? BuildOptions.Development : BuildOptions.None;
        var playerOptions = new BuildPlayerOptions
        {
            scenes = ExpectedScenes,
            locationPathName = resolvedExe,
            target = BuildTarget.StandaloneWindows64,
            subtarget = (int)StandaloneBuildSubtarget.Server,
            options = options
        };

        Stopwatch stopwatch = Stopwatch.StartNew();
        BuildReport buildReport = BuildPipeline.BuildPlayer(playerOptions);
        stopwatch.Stop();
        result.durationSeconds = stopwatch.Elapsed.TotalSeconds;

        if (buildReport.summary.result != BuildResult.Succeeded)
        {
            result.succeeded = false;
            result.summary = $"Windows Server build FAILED ({buildReport.summary.result}) after {result.durationSeconds:F1}s with {buildReport.summary.totalErrors} error(s).";
            Debug.LogError(result.summary);
            return result;
        }

        result.postBuildReport = VerifyWindowsServerArtifacts(resolvedExe);
        result.totalBytes = result.postBuildReport.totalBytes;
        result.succeeded = result.postBuildReport.passed;
        LogReport(result.postBuildReport);
        WriteReportToDisk(result.postBuildReport, "build-verification-windowsserver");

        result.summary =
            $"Windows Server build {(result.succeeded ? "SUCCEEDED" : "FAILED VERIFICATION")} in {result.durationSeconds:F1}s.\n" +
            $"Output: {resolvedExe}\n" +
            $"Size: {FormatBytes(result.totalBytes)} ({result.postBuildReport.fileCount} files)\n" +
            $"Errors: {result.postBuildReport.errors.Count}, Warnings: {result.postBuildReport.warnings.Count}";

        if (result.succeeded)
        {
            Debug.Log(result.summary);
            if (revealInFinder && !Application.isBatchMode)
            {
                EditorUtility.RevealInFinder(resolvedExe);
            }
        }
        else
        {
            Debug.LogError(result.summary);
        }

        return result;
    }

    public static bool LaunchWindowsTunnelLauncher(out string error)
    {
        error = null;
        string batPath = ResolveProjectPath(WindowsTunnelLauncherPath);
        if (!File.Exists(batPath))
        {
            error = $"Tunnel launcher not found at '{batPath}'.";
            return false;
        }

        if (Application.platform != RuntimePlatform.WindowsEditor)
        {
            error = "Start-Playtest-Tunnel.bat is a Windows launcher and can only be started on Windows.";
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = batPath,
                WorkingDirectory = Path.GetDirectoryName(batPath),
                UseShellExecute = true
            };
            Process.Start(startInfo);
            Debug.Log($"[BuildAutomationTool] Launched {batPath}");
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to launch '{batPath}': {ex.Message}";
            return false;
        }
    }

    #endregion

    #region Pre-Build Verification

    public static VerificationReport RunPreBuildChecks(BuildTargetKind targetKind)
    {
        var report = new VerificationReport
        {
            target = targetKind.ToString(),
            stage = "Pre-Build Verification",
            timestampUtc = DateTime.UtcNow.ToString("o")
        };

        if (targetKind == BuildTargetKind.WindowsServer)
        {
            // Windows Dedicated Server uses BuildPlayerOptions directly with StandaloneWindows64 + Server subtarget.
            VerifyScenes(EditorBuildSettings.scenes, "EditorBuildSettings (WindowsServer)", report);
            bool winSupported = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
            if (winSupported)
            {
                report.checks.Add("StandaloneWindows64 build target support is installed.");
            }
            else
            {
                report.warnings.Add("Windows Standalone/Server build support is not installed in this Unity Editor.");
            }
        }
        else
        {
            string profilePath = targetKind == BuildTargetKind.WebGL ? WebGLProfilePath : LinuxServerProfilePath;
            int expectedTarget = targetKind == BuildTargetKind.WebGL ? (int)BuildTarget.WebGL : (int)BuildTarget.StandaloneLinux64;
            int expectedSubtarget = targetKind == BuildTargetKind.WebGL ? 0 : (int)StandaloneBuildSubtarget.Server;

            // 1. Build Profile asset check
            BuildProfile profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(profilePath);
            if (profile == null)
            {
                report.errors.Add($"Missing BuildProfile asset at '{profilePath}'.");
            }
            else
            {
                var so = new SerializedObject(profile);
                SerializedProperty targetProp = so.FindProperty("m_BuildTarget");
                SerializedProperty subtargetProp = so.FindProperty("m_Subtarget");

                if (targetProp == null || targetProp.intValue != expectedTarget)
                {
                    report.errors.Add($"BuildProfile '{profilePath}' has unexpected m_BuildTarget ({targetProp?.intValue}); expected {expectedTarget}.");
                }
                if (subtargetProp == null || subtargetProp.intValue != expectedSubtarget)
                {
                    report.errors.Add($"BuildProfile '{profilePath}' has unexpected m_Subtarget ({subtargetProp?.intValue}); expected {expectedSubtarget}.");
                }

                // 2. Scenes check
                EditorBuildSettingsScene[] scenes = profile.GetScenesForBuild();
                VerifyScenes(scenes, profilePath, report);
                report.checks.Add($"Verified BuildProfile '{profilePath}' target, subtarget, and scenes.");
            }
        }

        // 3. Target-specific PlayerSettings checks
        if (targetKind == BuildTargetKind.WebGL)
        {
            if (PlayerSettings.WebGL.compressionFormat == WebGLCompressionFormat.Disabled)
            {
                report.warnings.Add("PlayerSettings.WebGL.compressionFormat is Disabled; Brotli is recommended for GitHub Pages.");
            }
            else if (PlayerSettings.WebGL.compressionFormat != WebGLCompressionFormat.Brotli)
            {
                report.warnings.Add($"PlayerSettings.WebGL.compressionFormat is {PlayerSettings.WebGL.compressionFormat}; Brotli gives smallest downloads.");
            }
            report.checks.Add($"WebGL compressionFormat = {PlayerSettings.WebGL.compressionFormat}.");

            if (!PlayerSettings.WebGL.decompressionFallback)
            {
                report.errors.Add("PlayerSettings.WebGL.decompressionFallback MUST be enabled for GitHub Pages static hosting.");
            }
            else
            {
                report.checks.Add("WebGL decompressionFallback = true.");
            }

            if (PlayerSettings.WebGL.threadsSupport)
            {
                report.errors.Add("PlayerSettings.WebGL.threadsSupport must be disabled for GitHub Pages (COOP/COEP headers unavailable).");
            }
            else
            {
                report.checks.Add("WebGL threadsSupport = false.");
            }

            if (!PlayerSettings.stripEngineCode)
            {
                report.warnings.Add("PlayerSettings.stripEngineCode is disabled; enabling it reduces WebGL size.");
            }

            ManagedStrippingLevel stripping = PlayerSettings.GetManagedStrippingLevel(NamedBuildTarget.WebGL);
            if ((int)stripping < (int)ManagedStrippingLevel.Medium)
            {
                report.warnings.Add($"WebGL managed stripping level is {stripping}; Medium or higher is recommended.");
            }
            report.checks.Add($"WebGL stripEngineCode = {PlayerSettings.stripEngineCode}, stripping = {stripping}.");
        }
        else
        {
            if (!PlayerSettings.dedicatedServerOptimizations)
            {
                report.errors.Add("PlayerSettings.dedicatedServerOptimizations should be enabled for Linux Dedicated Server builds.");
            }
            else
            {
                report.checks.Add("dedicatedServerOptimizations = true.");
            }
        }

        // 4. StreamingAssets server-config.json security & validity check
        VerifyServerConfigFile(ResolveProjectPath(ServerConfigAssetPath), report, required: true);

        // 5. Shared NetworkPrefabsList integrity check
        VerifyNetworkPrefabLists(report);

        // 6. Missing script check on prefabs
        VerifyNoMissingScriptsInPrefabs("Assets/Prefabs", report);

        report.passed = report.errors.Count == 0;
        return report;
    }

    private static void VerifyScenes(EditorBuildSettingsScene[] scenes, string profileLabel, VerificationReport report)
    {
        if (scenes == null || scenes.Length == 0)
        {
            report.errors.Add($"No scenes configured in '{profileLabel}'.");
            return;
        }

        string[] enabledPaths = scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        for (int i = 0; i < ExpectedScenes.Length; i++)
        {
            string expected = ExpectedScenes[i];
            if (i >= enabledPaths.Length || !string.Equals(enabledPaths[i], expected, StringComparison.OrdinalIgnoreCase))
            {
                report.errors.Add($"Scene index {i} in '{profileLabel}' must be '{expected}' (found '{(i < enabledPaths.Length ? enabledPaths[i] : "<none>")}').");
            }
            else if (!File.Exists(ResolveProjectPath(expected)))
            {
                report.errors.Add($"Scene file missing on disk: '{expected}'.");
            }
        }
    }

    private static void VerifyNetworkPrefabLists(VerificationReport report)
    {
        foreach (string listPath in NetworkPrefabListPaths)
        {
            var listAsset = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(listPath);
            if (listAsset == null)
            {
                report.errors.Add($"Missing NetworkPrefabsList at '{listPath}'.");
                continue;
            }
            if (listAsset.PrefabList.Count < 4)
            {
                report.errors.Add($"NetworkPrefabsList '{listPath}' has {listAsset.PrefabList.Count} entries; expected at least 4 (Player, Enemy, Alien, LevelRoom).");
            }

            foreach (NetworkPrefab entry in listAsset.PrefabList)
            {
                if (entry.Prefab == null)
                {
                    report.errors.Add($"Null prefab entry inside '{listPath}'.");
                    continue;
                }
                if (entry.Prefab.GetComponent<NetworkObject>() == null)
                {
                    report.errors.Add($"Prefab '{entry.Prefab.name}' in '{listPath}' is missing NetworkObject.");
                }
                if (entry.Prefab.GetComponent<RoomEntity>() == null)
                {
                    report.errors.Add($"Prefab '{entry.Prefab.name}' in '{listPath}' is missing RoomEntity.");
                }
            }
        }
        report.checks.Add("Verified NetworkPrefabsList entries have NetworkObject and RoomEntity.");
    }

    private static void VerifyNoMissingScriptsInPrefabs(string folderPath, VerificationReport report)
    {
        if (!AssetDatabase.IsValidFolder(folderPath))
        {
            report.warnings.Add($"Prefab folder '{folderPath}' not found.");
            return;
        }

        string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { folderPath });
        int checkedCount = 0;
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                report.errors.Add($"Failed to load prefab '{path}'.");
                continue;
            }
            checkedCount++;
            foreach (Transform node in prefab.GetComponentsInChildren<Transform>(true))
            {
                int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(node.gameObject);
                if (missing > 0)
                {
                    report.errors.Add($"Prefab '{path}' object '{node.name}' has {missing} missing script(s).");
                }
            }
        }
        report.checks.Add($"Scanned {checkedCount} prefab(s) in '{folderPath}' for missing scripts.");
    }

    #endregion

    #region Post-Build Artifact Verification

    public static VerificationReport VerifyWebGLArtifacts(string outputDir)
    {
        string resolvedDir = ResolveProjectPath(string.IsNullOrWhiteSpace(outputDir) ? DefaultWebGLOutputDir : outputDir);
        var report = new VerificationReport
        {
            target = BuildTargetKind.WebGL.ToString(),
            stage = "Post-Build Artifact Verification",
            timestampUtc = DateTime.UtcNow.ToString("o")
        };

        if (!Directory.Exists(resolvedDir))
        {
            report.errors.Add($"WebGL output directory not found: '{resolvedDir}'.");
            report.passed = false;
            return report;
        }

        RequireNonEmptyFile(Path.Combine(resolvedDir, "index.html"), "index.html", report);

        string noJekyllPath = Path.Combine(resolvedDir, ".nojekyll");
        if (!File.Exists(noJekyllPath))
        {
            report.errors.Add("Missing '.nojekyll' file in WebGL output root (required for GitHub Pages).");
        }
        else
        {
            report.checks.Add("Found '.nojekyll'.");
        }

        string templateDir = Path.Combine(resolvedDir, "TemplateData");
        if (!Directory.Exists(templateDir) || !Directory.EnumerateFileSystemEntries(templateDir).Any())
        {
            report.errors.Add("Missing or empty 'TemplateData/' directory.");
        }
        else
        {
            report.checks.Add("Found non-empty 'TemplateData/'.");
        }

        string buildDir = Path.Combine(resolvedDir, "Build");
        if (!Directory.Exists(buildDir))
        {
            report.errors.Add("Missing 'Build/' directory.");
        }
        else
        {
            string[] buildFiles = Directory.GetFiles(buildDir).Select(Path.GetFileName).ToArray();
            RequireMatchingBuildFile(buildFiles, name => name.EndsWith(".loader.js", StringComparison.OrdinalIgnoreCase), "*.loader.js", report);
            RequireMatchingBuildFile(buildFiles, name => name.Contains(".framework.js", StringComparison.OrdinalIgnoreCase), "*.framework.js(.br/.gz)", report);
            RequireMatchingBuildFile(buildFiles, name => name.Contains(".wasm", StringComparison.OrdinalIgnoreCase), "*.wasm(.br/.gz)", report);
            RequireMatchingBuildFile(buildFiles, name => name.Contains(".data", StringComparison.OrdinalIgnoreCase), "*.data(.br/.gz)", report);
        }

        VerifyServerConfigFile(Path.Combine(resolvedDir, "StreamingAssets", NetworkConfigLoader.ConfigFileName), report, required: false);
        ComputeDirectoryStats(resolvedDir, out report.fileCount, out report.totalBytes);

        if (report.totalBytes > WebGLRecommendedMaxBytes)
        {
            report.warnings.Add($"WebGL build is {FormatBytes(report.totalBytes)}, exceeding recommended {FormatBytes(WebGLRecommendedMaxBytes)} for GitHub Pages.");
        }

        report.passed = report.errors.Count == 0;
        return report;
    }

    public static VerificationReport VerifyLinuxServerArtifacts(string executablePath)
    {
        string resolvedExe = ResolveProjectPath(string.IsNullOrWhiteSpace(executablePath) ? DefaultLinuxServerOutputPath : executablePath);
        string outputDir = Path.GetDirectoryName(resolvedExe);
        var report = new VerificationReport
        {
            target = BuildTargetKind.LinuxServer.ToString(),
            stage = "Post-Build Artifact Verification",
            timestampUtc = DateTime.UtcNow.ToString("o")
        };

        if (string.IsNullOrEmpty(outputDir) || !Directory.Exists(outputDir))
        {
            report.errors.Add($"Linux Server output directory not found: '{outputDir}'.");
            report.passed = false;
            return report;
        }

        RequireNonEmptyFile(resolvedExe, Path.GetFileName(resolvedExe), report);

        string exeBaseName = Path.GetFileNameWithoutExtension(resolvedExe);
        string dataDir = Path.Combine(outputDir, $"{exeBaseName}_Data");
        if (!Directory.Exists(dataDir) || !Directory.EnumerateFileSystemEntries(dataDir).Any())
        {
            report.errors.Add($"Missing or empty server data folder '{exeBaseName}_Data/'.");
        }
        else
        {
            report.checks.Add($"Found non-empty '{exeBaseName}_Data/'.");
            bool hasUnityPlayer = File.Exists(Path.Combine(outputDir, "UnityPlayer.so"));
            bool hasGameAssembly = File.Exists(Path.Combine(outputDir, "GameAssembly.so"));
            bool hasManaged = Directory.Exists(Path.Combine(dataDir, "Managed"));
            if (!hasUnityPlayer && !hasGameAssembly && !hasManaged)
            {
                report.errors.Add("Linux Server runtime missing expected UnityPlayer.so / GameAssembly.so / _Data/Managed/.");
            }
            else
            {
                report.checks.Add($"Runtime payload verified (UnityPlayer.so={hasUnityPlayer}, GameAssembly.so={hasGameAssembly}, Managed={hasManaged}).");
            }

            VerifyServerConfigFile(Path.Combine(dataDir, "StreamingAssets", NetworkConfigLoader.ConfigFileName), report, required: true);
        }

        ComputeDirectoryStats(outputDir, out report.fileCount, out report.totalBytes);
        report.passed = report.errors.Count == 0;
        return report;
    }

    public static VerificationReport VerifyWindowsServerArtifacts(string executablePath)
    {
        string resolvedExe = ResolveProjectPath(string.IsNullOrWhiteSpace(executablePath) ? DefaultWindowsServerOutputPath : executablePath);
        string outputDir = Path.GetDirectoryName(resolvedExe);
        var report = new VerificationReport
        {
            target = BuildTargetKind.WindowsServer.ToString(),
            stage = "Post-Build Artifact Verification",
            timestampUtc = DateTime.UtcNow.ToString("o")
        };

        if (string.IsNullOrEmpty(outputDir) || !Directory.Exists(outputDir))
        {
            report.errors.Add($"Windows Server output directory not found: '{outputDir}'.");
            report.passed = false;
            return report;
        }

        RequireNonEmptyFile(resolvedExe, Path.GetFileName(resolvedExe), report);

        string exeBaseName = Path.GetFileNameWithoutExtension(resolvedExe);
        string dataDir = Path.Combine(outputDir, $"{exeBaseName}_Data");
        if (!Directory.Exists(dataDir) || !Directory.EnumerateFileSystemEntries(dataDir).Any())
        {
            report.errors.Add($"Missing or empty server data folder '{exeBaseName}_Data/'.");
        }
        else
        {
            report.checks.Add($"Found non-empty '{exeBaseName}_Data/'.");
            bool hasUnityPlayer = File.Exists(Path.Combine(outputDir, "UnityPlayer.dll"));
            bool hasGameAssembly = File.Exists(Path.Combine(outputDir, "GameAssembly.dll"));
            bool hasManaged = Directory.Exists(Path.Combine(dataDir, "Managed"));
            if (!hasUnityPlayer && !hasGameAssembly && !hasManaged)
            {
                report.errors.Add("Windows Server runtime missing expected UnityPlayer.dll / GameAssembly.dll / _Data/Managed/.");
            }
            else
            {
                report.checks.Add($"Runtime payload verified (UnityPlayer.dll={hasUnityPlayer}, GameAssembly.dll={hasGameAssembly}, Managed={hasManaged}).");
            }

            VerifyServerConfigFile(Path.Combine(dataDir, "StreamingAssets", NetworkConfigLoader.ConfigFileName), report, required: true);
        }

        ComputeDirectoryStats(outputDir, out report.fileCount, out report.totalBytes);
        report.passed = report.errors.Count == 0;
        return report;
    }

    private static void VerifyServerConfigFile(string path, VerificationReport report, bool required)
    {
        if (!File.Exists(path))
        {
            if (required)
            {
                report.errors.Add($"Missing server config file: '{path}'.");
            }
            return;
        }

        string json = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(json))
        {
            report.errors.Add($"Server config file is empty: '{path}'.");
            return;
        }
        if (json.Contains("127.0.0.1"))
        {
            report.errors.Add($"Server config '{path}' must not hardcode 127.0.0.1.");
        }
        if (json.Contains("192.168."))
        {
            report.errors.Add($"Server config '{path}' must not contain private LAN IPs (192.168.*).");
        }
        if (json.Contains("BEGIN PRIVATE KEY"))
        {
            report.errors.Add($"Server config '{path}' must never contain TLS private keys.");
        }
        report.checks.Add($"Security-checked '{Path.GetFileName(path)}'.");
    }

    private static void RequireNonEmptyFile(string fullPath, string label, VerificationReport report)
    {
        if (!File.Exists(fullPath))
        {
            report.errors.Add($"Missing required file: '{label}' ({fullPath}).");
            return;
        }
        long len = new FileInfo(fullPath).Length;
        if (len <= 0)
        {
            report.errors.Add($"Required file is empty: '{label}'.");
            return;
        }
        report.checks.Add($"Found '{label}' ({FormatBytes(len)}).");
    }

    private static void RequireMatchingBuildFile(string[] files, Func<string, bool> predicate, string label, VerificationReport report)
    {
        string match = files.FirstOrDefault(predicate);
        if (string.IsNullOrEmpty(match))
        {
            report.errors.Add($"Missing required WebGL file matching '{label}' inside Build/.");
        }
        else
        {
            report.checks.Add($"Found 'Build/{match}'.");
        }
    }

    #endregion

    #region Helpers

    public static string GetProjectRoot()
    {
        return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
    }

    public static string ResolveProjectPath(string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(GetProjectRoot(), path));
    }

    public static void EnsureNoJekyllFile(string outputDir)
    {
        string path = Path.Combine(outputDir, ".nojekyll");
        if (!File.Exists(path))
        {
            File.WriteAllText(path, string.Empty);
        }
    }

    private static void SafeCleanDirectory(string absolutePath)
    {
        if (!Directory.Exists(absolutePath)) return;

        string projectRoot = GetProjectRoot();
        string normalizedTarget = Path.GetFullPath(absolutePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedRoot = projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(normalizedTarget, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to clean project root directory.");
        }

        Directory.Delete(normalizedTarget, recursive: true);
    }

    private static void ComputeDirectoryStats(string directory, out int fileCount, out long totalBytes)
    {
        fileCount = 0;
        totalBytes = 0;
        if (!Directory.Exists(directory)) return;

        foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
        {
            fileCount++;
            totalBytes += new FileInfo(file).Length;
        }
    }

    private static void WriteReportToDisk(VerificationReport report, string baseFileName)
    {
        try
        {
            string logDir = ResolveProjectPath(VerificationReportDir);
            Directory.CreateDirectory(logDir);
            string reportPath = Path.Combine(logDir, $"{baseFileName}.json");
            File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Failed to write verification report '{baseFileName}.json': {e.Message}");
        }
    }

    private static void LogReport(VerificationReport report)
    {
        string text = report.FormatSummary();
        if (report.passed)
        {
            Debug.Log(text);
        }
        else
        {
            Debug.LogError(text);
        }
    }

    private static void ShowInteractiveResultDialog(string title, BuildExecutionResult result)
    {
        if (Application.isBatchMode) return;
        EditorUtility.DisplayDialog(
            result.succeeded ? $"{title} Succeeded" : $"{title} Failed",
            result.summary,
            "OK");
    }

    private static void ExitForBatchMode(bool success)
    {
        if (Application.isBatchMode)
        {
            EditorApplication.Exit(success ? 0 : 1);
        }
    }

    private static string GetCliArgValue(string flag)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static bool HasCliFlag(string flag)
    {
        string[] args = Environment.GetCommandLineArgs();
        return args.Any(arg => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase));
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024f:F1} KB";
        return $"{bytes / (1024f * 1024f):F2} MB";
    }

    #endregion
}
