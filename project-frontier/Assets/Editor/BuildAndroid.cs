using UnityEditor;
using UnityEngine;

public static class BuildAndroid
{
    public static void Build()
    {
        PlayerSettings.companyName = "Frontier Studio";
        PlayerSettings.productName = "Project Frontier";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.frontier.project");
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel25;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel35;
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
        PlayerSettings.bundleVersion = "1.0.0";
        PlayerSettings.Android.bundleVersionCode = 10;
        EditorUserBuildSettings.exportAsGoogleAndroidProject = true;
        var report = BuildPipeline.BuildPlayer(
            new[] { "Assets/Scenes/FrontierCounty.unity" },
            "Builds/AndroidProject",
            BuildTarget.Android,
            BuildOptions.None);
        Debug.Log("FRONTIER_BUILD_" + report.summary.result + " size=" + report.summary.totalSize);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }
}
