using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// One-button Unity Editor release window for building and verifying
/// WebGL (GitHub Pages) and Linux Dedicated Server exports.
/// </summary>
public class BuildReleaseWindow : EditorWindow
{
    private const string PrefWebGLOutput = "BuildReleaseWindow.WebGLOutputDir";
    private const string PrefServerOutput = "BuildReleaseWindow.LinuxServerOutputPath";
    private const string PrefDevBuild = "BuildReleaseWindow.DevelopmentBuild";
    private const string PrefCleanOutput = "BuildReleaseWindow.CleanOutput";
    private const string PrefRevealOutput = "BuildReleaseWindow.RevealOutput";

    private string webGLOutputDir;
    private string linuxServerOutputPath;
    private bool developmentBuild;
    private bool cleanOutput = true;
    private bool revealAfterBuild = true;

    private string lastSummary = "No build or verification run yet in this session.";
    private MessageType lastMessageType = MessageType.Info;
    private Vector2 scrollPos;

    [MenuItem("Build/Open Build Release Window", priority = 0)]
    public static void ShowWindow()
    {
        BuildReleaseWindow window = GetWindow<BuildReleaseWindow>("Build & Release");
        window.minSize = new Vector2(440f, 460f);
    }

    private void OnEnable()
    {
        webGLOutputDir = EditorPrefs.GetString(PrefWebGLOutput, BuildAutomationTool.DefaultWebGLOutputDir);
        linuxServerOutputPath = EditorPrefs.GetString(PrefServerOutput, BuildAutomationTool.DefaultLinuxServerOutputPath);
        developmentBuild = EditorPrefs.GetBool(PrefDevBuild, false);
        cleanOutput = EditorPrefs.GetBool(PrefCleanOutput, true);
        revealAfterBuild = EditorPrefs.GetBool(PrefRevealOutput, true);
    }

    private void OnDisable()
    {
        EditorPrefs.SetString(PrefWebGLOutput, webGLOutputDir);
        EditorPrefs.SetString(PrefServerOutput, linuxServerOutputPath);
        EditorPrefs.SetBool(PrefDevBuild, developmentBuild);
        EditorPrefs.SetBool(PrefCleanOutput, cleanOutput);
        EditorPrefs.SetBool(PrefRevealOutput, revealAfterBuild);
    }

    private void OnGUI()
    {
        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("WebGL & Dedicated Server Release Tool", EditorStyles.boldLabel);
        EditorGUILayout.LabelField($"Unity {Application.unityVersion}  |  Active Target: {EditorUserBuildSettings.activeBuildTarget}", EditorStyles.miniLabel);
        EditorGUILayout.Space(8);

        // Output Paths & Build Options
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField("Output Paths & Options", EditorStyles.boldLabel);
        webGLOutputDir = EditorGUILayout.TextField("WebGL Folder", webGLOutputDir);
        linuxServerOutputPath = EditorGUILayout.TextField("Linux Server Binary", linuxServerOutputPath);

        EditorGUILayout.BeginHorizontal();
        developmentBuild = EditorGUILayout.ToggleLeft("Development Build", developmentBuild, GUILayout.Width(140));
        cleanOutput = EditorGUILayout.ToggleLeft("Clean Output", cleanOutput, GUILayout.Width(110));
        revealAfterBuild = EditorGUILayout.ToggleLeft("Reveal Folder", revealAfterBuild);
        EditorGUILayout.EndHorizontal();
        EditorGUILayout.EndVertical();

        EditorGUILayout.Space(8);

        // One-Button Primary Builds
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField("One-Button Builds", EditorStyles.boldLabel);

        Color previousBg = GUI.backgroundColor;
        GUI.backgroundColor = new Color(0.32f, 0.78f, 0.45f);
        if (GUILayout.Button("Build WebGL  ->  WebGLBuild/ (GitHub Pages)", GUILayout.Height(36)))
        {
            BuildAutomationTool.BuildExecutionResult res = BuildAutomationTool.BuildWebGL(webGLOutputDir, developmentBuild, cleanOutput, revealAfterBuild);
            SetResult(res.summary, res.succeeded);
        }

        GUI.backgroundColor = new Color(0.38f, 0.65f, 0.95f);
        if (GUILayout.Button("Build Linux Dedicated Server", GUILayout.Height(32)))
        {
            BuildAutomationTool.BuildExecutionResult res = BuildAutomationTool.BuildLinuxServer(linuxServerOutputPath, developmentBuild, cleanOutput, revealAfterBuild);
            SetResult(res.summary, res.succeeded);
        }

        GUI.backgroundColor = previousBg;
        if (GUILayout.Button("Build All (WebGL + Linux Server)", GUILayout.Height(28)))
        {
            BuildAutomationTool.BuildExecutionResult webgl = BuildAutomationTool.BuildWebGL(webGLOutputDir, developmentBuild, cleanOutput, revealInFinder: false);
            BuildAutomationTool.BuildExecutionResult server = BuildAutomationTool.BuildLinuxServer(linuxServerOutputPath, developmentBuild, cleanOutput, revealInFinder: false);
            SetResult($"{webgl.summary}\n\n{server.summary}", webgl.succeeded && server.succeeded);
        }
        EditorGUILayout.EndVertical();

        EditorGUILayout.Space(8);

        // Verification & Quick Actions
        EditorGUILayout.BeginVertical("box");
        EditorGUILayout.LabelField("Verification & Folders", EditorStyles.boldLabel);
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Run Pre-Build Checks"))
        {
            var webgl = BuildAutomationTool.RunPreBuildChecks(BuildAutomationTool.BuildTargetKind.WebGL);
            var server = BuildAutomationTool.RunPreBuildChecks(BuildAutomationTool.BuildTargetKind.LinuxServer);
            SetResult($"{webgl.FormatSummary()}\n{server.FormatSummary()}", webgl.passed && server.passed);
        }
        if (GUILayout.Button("Verify Existing Artifacts"))
        {
            var webgl = BuildAutomationTool.VerifyWebGLArtifacts(webGLOutputDir);
            var server = BuildAutomationTool.VerifyLinuxServerArtifacts(linuxServerOutputPath);
            SetResult($"{webgl.FormatSummary()}\n{server.FormatSummary()}", webgl.passed && server.passed);
        }
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Reveal WebGL Folder"))
        {
            RevealIfExists(BuildAutomationTool.ResolveProjectPath(webGLOutputDir));
        }
        if (GUILayout.Button("Reveal Server Folder"))
        {
            string exeDir = Path.GetDirectoryName(BuildAutomationTool.ResolveProjectPath(linuxServerOutputPath));
            RevealIfExists(exeDir);
        }
        EditorGUILayout.EndHorizontal();
        EditorGUILayout.EndVertical();

        EditorGUILayout.Space(8);

        // Last Output Summary
        EditorGUILayout.LabelField("Last Check / Build Report", EditorStyles.boldLabel);
        scrollPos = EditorGUILayout.BeginScrollView(scrollPos, GUILayout.ExpandHeight(true));
        EditorGUILayout.HelpBox(lastSummary, lastMessageType);
        EditorGUILayout.EndScrollView();
    }

    private void SetResult(string summary, bool success)
    {
        lastSummary = summary;
        lastMessageType = success ? MessageType.Info : MessageType.Error;
        Repaint();
    }

    private void RevealIfExists(string directory)
    {
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            EditorUtility.RevealInFinder(directory);
        }
        else
        {
            SetResult($"Folder does not exist yet: '{directory}'", success: false);
        }
    }
}
