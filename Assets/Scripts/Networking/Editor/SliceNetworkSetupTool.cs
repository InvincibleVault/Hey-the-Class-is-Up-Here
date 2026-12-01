using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SliceGame.Networking.Editor
{
    public static class SliceNetworkSetupTool
    {
        const string ResourcesDir = "Assets/Resources";
        const string SettingsAssetPath = "Assets/Resources/SliceNetworkSettings.asset";
        const ushort TcpPort = 7778;

        [MenuItem("Tools/Hey The Class Is Up Here/Prepare Quest + Mac Networking")]
        public static void PrepareNetworking()
        {
            // 1. Ensure Quest Android APK has INTERNET permission.
            PlayerSettings.Android.forceInternetPermission = true;

            // 2. Create or update Assets/Resources/SliceNetworkSettings.asset.
            if (!Directory.Exists(ResourcesDir))
                Directory.CreateDirectory(ResourcesDir);

            var settings = AssetDatabase.LoadAssetAtPath<SliceNetworkSettings>(SettingsAssetPath);
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<SliceNetworkSettings>();
                AssetDatabase.CreateAsset(settings, SettingsAssetPath);
            }

            settings.gamePort = TcpPort;
            string localIp = SliceLanDiscovery.GetLocalIPv4();
            settings.defaultHostIp = localIp != "127.0.0.1" ? localIp : "";

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            // 3. Forward USB Link port right away if Quest is plugged in.
            string adbResult = RunAdbReverse();

            Selection.activeObject = settings;
            EditorUtility.DisplayDialog(
                "Networking Prepared",
                $"1. Android Force Internet Permission enabled.\n" +
                $"2. Updated {SettingsAssetPath} (TCP port {TcpPort}).\n" +
                $"3. USB Link forward: {adbResult}\n\n" +
                $"Next:\n" +
                $"- Build & Run the Android APK to Quest 3S.\n" +
                $"- Press Play on Mac and click 'Host 2D Game (MacBook Pro)'.",
                "OK");
        }

        static string RunAdbReverse()
        {
            string adbPath = SliceNetworkSession.FindAdbExecutable();
            if (string.IsNullOrEmpty(adbPath)) return "adb not found";

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = adbPath,
                    Arguments = $"reverse tcp:{TcpPort} tcp:{TcpPort}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                if (proc != null && proc.WaitForExit(2000))
                {
                    string err = proc.StandardError.ReadToEnd().Trim();
                    return proc.ExitCode == 0 ? $"OK (tcp:{TcpPort})" : $"Failed ({err})";
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[SliceNetworkSetupTool] adb reverse failed: {ex.Message}");
                return ex.Message;
            }
            return "Timed out";
        }
    }
}
