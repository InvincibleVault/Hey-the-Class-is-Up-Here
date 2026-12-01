using UnityEngine;

namespace SliceGame.Networking
{
    public enum SessionRole
    {
        Offline,
        Desktop2D,
        VR3D
    }

    /// <summary>
    /// Optional settings asset placed at Assets/Resources/SliceNetworkSettings.asset.
    /// Stores port, LAN discovery, and an optional fallback host IP (useful on Wi-Fi
    /// networks that block UDP broadcast).
    /// </summary>
    [CreateAssetMenu(fileName = "SliceNetworkSettings", menuName = "SliceGame/Network Settings")]
    public class SliceNetworkSettings : ScriptableObject
    {
        public ushort gamePort = 7777;
        public ushort discoveryPort = 47777;

        [Tooltip("Optional fallback IP of the MacBook Pro host if UDP LAN broadcast is blocked.")]
        public string defaultHostIp = "";

        [Tooltip("Automatically listen for the Mac host (and fall back to Default Host IP) on Quest Android builds.")]
        public bool autoConnectOnQuest = true;

        public bool enableLanDiscovery = true;
    }
}
