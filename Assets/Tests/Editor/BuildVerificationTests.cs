using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Profile;

namespace Game2DPlatformerMultiplayer.Tests.EditMode
{
    public class BuildVerificationTests
    {
        [Test]
        public void PreBuildChecks_WebGL_Pass()
        {
            BuildAutomationTool.VerificationReport report =
                BuildAutomationTool.RunPreBuildChecks(BuildAutomationTool.BuildTargetKind.WebGL);
            Assert.IsTrue(report.passed, report.FormatSummary());
        }

        [Test]
        public void PreBuildChecks_LinuxServer_Pass()
        {
            BuildAutomationTool.VerificationReport report =
                BuildAutomationTool.RunPreBuildChecks(BuildAutomationTool.BuildTargetKind.LinuxServer);
            Assert.IsTrue(report.passed, report.FormatSummary());
        }

        [Test]
        public void PreBuildChecks_WindowsServer_Pass()
        {
            BuildAutomationTool.VerificationReport report =
                BuildAutomationTool.RunPreBuildChecks(BuildAutomationTool.BuildTargetKind.WindowsServer);
            Assert.IsTrue(report.passed, report.FormatSummary());
        }

        [Test]
        public void BuildProfiles_ExistAndMatchExpectedTargetsAndScenes()
        {
            var webgl = AssetDatabase.LoadAssetAtPath<BuildProfile>(BuildAutomationTool.WebGLProfilePath);
            Assert.IsNotNull(webgl, $"Missing BuildProfile at {BuildAutomationTool.WebGLProfilePath}");
            Assert.GreaterOrEqual(webgl.GetScenesForBuild().Length, BuildAutomationTool.ExpectedScenes.Length);

            var server = AssetDatabase.LoadAssetAtPath<BuildProfile>(BuildAutomationTool.LinuxServerProfilePath);
            Assert.IsNotNull(server, $"Missing BuildProfile at {BuildAutomationTool.LinuxServerProfilePath}");
            Assert.GreaterOrEqual(server.GetScenesForBuild().Length, BuildAutomationTool.ExpectedScenes.Length);
        }

        [Test]
        public void WebGLArtifacts_VerifyWhenPresent()
        {
            string indexPath = Path.Combine(
                BuildAutomationTool.ResolveProjectPath(BuildAutomationTool.DefaultWebGLOutputDir),
                "index.html");
            if (!File.Exists(indexPath))
            {
                Assert.Inconclusive("WebGLBuild/index.html not present yet. Export a WebGL build to run artifact checks.");
            }

            BuildAutomationTool.VerificationReport report =
                BuildAutomationTool.VerifyWebGLArtifacts(BuildAutomationTool.DefaultWebGLOutputDir);
            Assert.IsTrue(report.passed, report.FormatSummary());
        }

        [Test]
        public void LinuxServerArtifacts_VerifyWhenPresent()
        {
            string exePath = BuildAutomationTool.ResolveProjectPath(BuildAutomationTool.DefaultLinuxServerOutputPath);
            if (!File.Exists(exePath))
            {
                Assert.Inconclusive("Linux server binary not present yet. Build the Linux Dedicated Server to run artifact checks.");
            }

            BuildAutomationTool.VerificationReport report =
                BuildAutomationTool.VerifyLinuxServerArtifacts(BuildAutomationTool.DefaultLinuxServerOutputPath);
            Assert.IsTrue(report.passed, report.FormatSummary());
        }

        [Test]
        public void WindowsServerArtifacts_VerifyWhenPresent()
        {
            string exePath = BuildAutomationTool.ResolveProjectPath(BuildAutomationTool.DefaultWindowsServerOutputPath);
            if (!File.Exists(exePath))
            {
                Assert.Inconclusive("Windows server binary not present yet. Build the Windows Dedicated Server to run artifact checks.");
            }

            BuildAutomationTool.VerificationReport report =
                BuildAutomationTool.VerifyWindowsServerArtifacts(BuildAutomationTool.DefaultWindowsServerOutputPath);
            Assert.IsTrue(report.passed, report.FormatSummary());
        }

        [Test]
        public void Workflows_ExistAndRequireNoUnitySecrets()
        {
            string workflowDir = BuildAutomationTool.ResolveProjectPath(".github/workflows");
            string deployWorkflow = Path.Combine(workflowDir, "deploy-webgl.yml");
            string verifyWorkflow = Path.Combine(workflowDir, "build-and-verify.yml");

            Assert.IsTrue(File.Exists(deployWorkflow), $"Missing {deployWorkflow}");
            Assert.IsTrue(File.Exists(verifyWorkflow), $"Missing {verifyWorkflow}");

            var secretRegex = new Regex(@"secrets\s*\.\s*UNITY_[A-Z0-9_]+", RegexOptions.Compiled);
            var methodRegex = new Regex(@"BuildAutomationTool\.(\w+)", RegexOptions.Compiled);

            foreach (string file in Directory.GetFiles(workflowDir, "*.yml"))
            {
                string yaml = File.ReadAllText(file);
                Match secretMatch = secretRegex.Match(yaml);
                Assert.IsFalse(secretMatch.Success, $"Workflow '{Path.GetFileName(file)}' must not reference '{secretMatch.Value}'.");

                foreach (Match match in methodRegex.Matches(yaml))
                {
                    string methodName = match.Groups[1].Value;
                    MethodInfo method = typeof(BuildAutomationTool).GetMethod(
                        methodName,
                        BindingFlags.Public | BindingFlags.Static);
                    Assert.IsNotNull(method, $"Workflow references missing static method BuildAutomationTool.{methodName}.");
                }
            }
        }
    }
}
