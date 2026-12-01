using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SliceGame.Contract;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace SliceGame.Networking
{
    /// <summary>
    /// Coordinates co-op syncing between the MacBook Pro (2D player) and Meta Quest 3S (3D VR player).
    ///
    /// Uses a reliable framed TCP link (port 7778) so the Quest 3S can connect directly over
    /// the USB-C Link cable via "adb reverse tcp:7778 tcp:7778" (127.0.0.1:7778) — working even on
    /// IPv6-only hotspots (e.g. 192.0.0.2 CLAT46) or campus Wi-Fi — while also supporting Wi-Fi LAN.
    /// </summary>
    public class SliceNetworkSession : MonoBehaviour
    {
        const byte MsgTypeSlices = 1;
        const byte MsgTypePlayer2D = 2;
        const byte MsgTypeRequestSnapshot = 3;

        const ushort DefaultTcpPort = 7778;
        const ushort DefaultDiscoveryPort = 47777;
        const string PrefHostIpKey = "SliceGame.LastHostIp";
        const string Scene2DName = "2D_Game";
        const string Scene3DName = "VR Game";

        public static SliceNetworkSession Instance { get; private set; }

        [Header("Network Configuration")]
        [SerializeField] private ushort gamePort = DefaultTcpPort;
        [SerializeField] private ushort discoveryPort = DefaultDiscoveryPort;
        [SerializeField] private string targetHostIp = "";
        [SerializeField] private bool enableLanDiscovery = true;
        [SerializeField] private bool autoConnectOnQuest = true;

        public SessionRole Role { get; private set; } = SessionRole.Offline;
        public bool IsNetworkActive => tcpLink.IsListening || tcpLink.IsConnected;
        public bool IsConnectedToRemote => tcpLink.IsConnected;

        readonly SliceTcpLink tcpLink = new SliceTcpLink();
        readonly SliceLanDiscovery discovery = new SliceLanDiscovery();

        // 3D -> 2D slice delta cache
        readonly Dictionary<int, int> lastSentRevisions = new Dictionary<int, int>();
        readonly List<int> activeIdBuffer = new List<int>();
        readonly List<SliceShape> changedShapeBuffer = new List<SliceShape>();
        int[] lastSentActiveIds = Array.Empty<int>();

        // 2D side received slice state
        readonly Dictionary<int, SliceShape> remoteShapes = new Dictionary<int, SliceShape>();
        readonly List<SliceShape> remoteShapeList = new List<SliceShape>();

        // Scene references
        SliceReceiver2D cachedReceiver;
        Player cachedPlayer;

        // Player state sync
        Vector2 lastSentPos;
        bool lastSentFlip;
        byte lastSentAnim;
        float lastPlayerSendTime;

        bool wasConnected;
        string statusText = "Offline (Single Machine)";
        float nextQuestConnectTryTime;
        string discoveredWifiIp;

#if !(UNITY_ANDROID && !UNITY_EDITOR)
        string usbLinkStatus = "";
        float nextAdbRetryTime;
        bool showHud = true;
        bool hudDismissedOffline;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Bootstrap()
        {
            if (Instance != null) return;
            if (FindAnyObjectByType<SliceNetworkSession>() != null) return;

            var go = new GameObject("SliceNetworkSession");
            go.AddComponent<SliceNetworkSession>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            LoadSettingsAsset();
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (autoConnectOnQuest)
            {
                StartQuestAutoJoin();
            }
#else
            string lanIp = SliceLanDiscovery.GetLocalIPv4();
            statusText = lanIp != "127.0.0.1"
                ? $"Offline | Mac Wi-Fi IP: {lanIp}"
                : "Offline | Use USB Link Cable";
#endif
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            ShutdownNetwork();
        }

        void LoadSettingsAsset()
        {
            var settings = Resources.Load<SliceNetworkSettings>("SliceNetworkSettings");
            if (settings != null)
            {
                // Migrate legacy 7777 default to TCP port 7778 unless customized.
                gamePort = settings.gamePort == 7777 ? DefaultTcpPort : settings.gamePort;
                discoveryPort = settings.discoveryPort;
                enableLanDiscovery = settings.enableLanDiscovery;
                autoConnectOnQuest = settings.autoConnectOnQuest;

                string ip = settings.defaultHostIp?.Trim() ?? "";
                if (!IsLocalOnlyAddress(ip))
                    targetHostIp = ip;
            }

            string savedIp = PlayerPrefs.GetString(PrefHostIpKey, "");
            if (string.IsNullOrWhiteSpace(targetHostIp) && !IsLocalOnlyAddress(savedIp))
                targetHostIp = savedIp;
        }

        static bool IsLocalOnlyAddress(string ip)
        {
            return string.IsNullOrWhiteSpace(ip) ||
                   ip == "127.0.0.1" ||
                   ip.StartsWith("192.0.0.", StringComparison.Ordinal);
        }

        // ---------- Start / Stop ----------

        public void StartAs2DHost()
        {
            ShutdownNetwork();
            Role = SessionRole.Desktop2D;
#if !(UNITY_ANDROID && !UNITY_EDITOR)
            hudDismissedOffline = false;
#endif

            if (!tcpLink.StartServer(gamePort))
            {
                statusText = $"Failed to open port {gamePort}: {tcpLink.LastError}";
                Role = SessionRole.Offline;
                return;
            }

            string lanIp = SliceLanDiscovery.GetLocalIPv4();
            if (enableLanDiscovery && lanIp != "127.0.0.1")
                discovery.StartBroadcasting(gamePort, discoveryPort);

            TrySetupAdbReverse();
            EnsureRoleScenesLoaded();
            statusText = lanIp != "127.0.0.1"
                ? $"Hosting 2D on USB Link + {lanIp}:{gamePort}"
                : $"Hosting 2D on USB Link (port {gamePort})";
        }

        public void StartAs2DClient(string hostIp)
        {
            ShutdownNetwork();
            Role = SessionRole.Desktop2D;
            targetHostIp = string.IsNullOrWhiteSpace(hostIp) ? "127.0.0.1" : hostIp.Trim();
            tcpLink.ConnectAsync(targetHostIp, gamePort);
            EnsureRoleScenesLoaded();
            statusText = $"Connecting 2D to {targetHostIp}:{gamePort}...";
        }

        public void StartAs3DHost()
        {
            ShutdownNetwork();
            Role = SessionRole.VR3D;
            if (!tcpLink.StartServer(gamePort))
            {
                statusText = $"Failed to open port {gamePort}";
                Role = SessionRole.Offline;
                return;
            }

            string lanIp = SliceLanDiscovery.GetLocalIPv4();
            if (enableLanDiscovery && lanIp != "127.0.0.1")
                discovery.StartBroadcasting(gamePort, discoveryPort);

            EnsureRoleScenesLoaded();
            statusText = $"Hosting 3D VR on port {gamePort}";
        }

        public void StartAs3DClient(string hostIp)
        {
            ShutdownNetwork();
            Role = SessionRole.VR3D;
            targetHostIp = string.IsNullOrWhiteSpace(hostIp) ? "127.0.0.1" : hostIp.Trim();
            if (!IsLocalOnlyAddress(targetHostIp))
            {
                PlayerPrefs.SetString(PrefHostIpKey, targetHostIp);
                PlayerPrefs.Save();
            }

            tcpLink.ConnectAsync(targetHostIp, gamePort);
            EnsureRoleScenesLoaded();
            statusText = $"Connecting 3D to {targetHostIp}:{gamePort}...";
        }

        void StartQuestAutoJoin()
        {
            Role = SessionRole.VR3D;
            EnsureRoleScenesLoaded();
            if (enableLanDiscovery)
                discovery.StartListening(discoveryPort);

            nextQuestConnectTryTime = 0f;
            statusText = "Waiting for Mac Host (USB Link or Wi-Fi)...";
        }

        public void ShutdownNetwork()
        {
            discovery.Stop();
            tcpLink.Stop();
            wasConnected = false;
            lastSentRevisions.Clear();
            lastSentActiveIds = Array.Empty<int>();
            remoteShapes.Clear();
        }

        // ---------- USB Link ADB Reverse Helper (macOS / Editor) ----------

        public void TrySetupAdbReverse()
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            nextAdbRetryTime = Time.unscaledTime + 3f;
            string adbPath = FindAdbExecutable();
            if (string.IsNullOrEmpty(adbPath))
            {
                usbLinkStatus = "adb not found (Wi-Fi only)";
                return;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = adbPath,
                    Arguments = $"reverse tcp:{gamePort} tcp:{gamePort}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc != null && proc.WaitForExit(1500))
                {
                    string err = proc.StandardError.ReadToEnd().Trim();
                    usbLinkStatus = proc.ExitCode == 0
                        ? $"USB Link Ready (adb reverse :{gamePort})"
                        : $"USB Link waiting ({(string.IsNullOrEmpty(err) ? "plug in Quest" : err)})";
                }
            }
            catch (Exception ex)
            {
                usbLinkStatus = $"USB Link check skipped: {ex.Message}";
            }
#endif
        }

        public static string FindAdbExecutable()
        {
            var candidates = new List<string>();
#if UNITY_EDITOR
            string sdkRoot = UnityEditor.EditorPrefs.GetString("AndroidSdkRoot", "");
            if (!string.IsNullOrEmpty(sdkRoot))
                candidates.Add(Path.Combine(sdkRoot, "platform-tools", "adb"));
#endif
            if (Directory.Exists("/Applications/Unity/Hub/Editor"))
            {
                foreach (string dir in Directory.GetDirectories("/Applications/Unity/Hub/Editor"))
                {
                    candidates.Add(Path.Combine(dir, "PlaybackEngines", "AndroidPlayer", "SDK", "platform-tools", "adb"));
                }
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
                candidates.Add(Path.Combine(home, "Library", "Android", "sdk", "platform-tools", "adb"));

            candidates.Add("/opt/homebrew/bin/adb");
            candidates.Add("/usr/local/bin/adb");

            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return null;
        }

        // ---------- Scene & Mirror Configuration ----------

        void EnsureRoleScenesLoaded()
        {
            if (Role == SessionRole.Desktop2D)
            {
                Scene vrScene = SceneManager.GetSceneByName(Scene3DName);
                Scene twoDScene = SceneManager.GetSceneByName(Scene2DName);

                if (vrScene.isLoaded || !twoDScene.isLoaded)
                    SceneManager.LoadScene(Scene2DName, LoadSceneMode.Single);
                else
                    ApplyRoleToLoaded2DScene();
            }
            else if (Role == SessionRole.VR3D)
            {
                if (!SceneManager.GetSceneByName(Scene3DName).isLoaded)
                {
                    SceneManager.LoadScene(Scene3DName, LoadSceneMode.Single);
                }
                else
                {
                    if (!SceneManager.GetSceneByName(Scene2DName).isLoaded)
                        SceneManager.LoadScene(Scene2DName, LoadSceneMode.Additive);
                    else
                        ApplyRoleToLoaded2DScene();
                }
            }
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            cachedReceiver = null;
            cachedPlayer = null;
            if (scene.name == Scene2DName)
            {
                ApplyRoleToLoaded2DScene();
                if (IsConnectedToRemote && Role == SessionRole.Desktop2D)
                    SendSnapshotRequest();
            }
        }

        void ApplyRoleToLoaded2DScene()
        {
            Scene twoDScene = SceneManager.GetSceneByName(Scene2DName);
            if (!twoDScene.isLoaded) return;

            cachedReceiver = FindAnyObjectByType<SliceReceiver2D>();
            cachedPlayer = FindAnyObjectByType<Player>();

            if (Role == SessionRole.VR3D)
            {
                if (cachedPlayer != null) cachedPlayer.SetNetworkMirror(true);

                foreach (GameObject root in twoDScene.GetRootGameObjects())
                {
                    foreach (MonitorDisplay md in root.GetComponentsInChildren<MonitorDisplay>(true))
                        md.enabled = false;
                    foreach (Canvas c in root.GetComponentsInChildren<Canvas>(true))
                        if (c.renderMode == RenderMode.ScreenSpaceOverlay) c.gameObject.SetActive(false);
                }
            }
            else
            {
                if (cachedPlayer != null) cachedPlayer.SetNetworkMirror(false);

                foreach (GameObject root in twoDScene.GetRootGameObjects())
                {
                    foreach (MonitorDisplay md in root.GetComponentsInChildren<MonitorDisplay>(true))
                        md.enabled = true;
                    foreach (Canvas c in root.GetComponentsInChildren<Canvas>(true))
                        c.gameObject.SetActive(true);
                }
            }
        }

        // ---------- Update / FixedUpdate Loop ----------

        void Update()
        {
#if !(UNITY_ANDROID && !UNITY_EDITOR)
            if (UnityEngine.InputSystem.Keyboard.current != null &&
                UnityEngine.InputSystem.Keyboard.current.tabKey.wasPressedThisFrame)
            {
                showHud = !showHud;
            }
#endif

            // Track connect/disconnect transitions cleanly on the main thread.
            bool connectedNow = tcpLink.IsConnected;
            if (connectedNow && !wasConnected)
            {
                wasConnected = true;
                OnRemoteConnected();
            }
            else if (!connectedNow && wasConnected)
            {
                wasConnected = false;
                OnRemoteDisconnected();
            }

            if (discovery.IsBroadcasting)
                discovery.TickBroadcast();

            if (discovery.IsListening && discovery.TryPollDiscoveredHost(out string foundIp, out ushort foundPort))
            {
                if (!IsLocalOnlyAddress(foundIp))
                {
                    discoveredWifiIp = foundIp;
                    gamePort = foundPort;
                }
            }

#if !(UNITY_ANDROID && !UNITY_EDITOR)
            // On Mac host while waiting, periodically re-apply adb reverse in case Quest was plugged in late.
            if (Role == SessionRole.Desktop2D && tcpLink.IsListening && !connectedNow &&
                Time.unscaledTime >= nextAdbRetryTime)
            {
                TrySetupAdbReverse();
            }
#endif

            // On Quest 3S while disconnected, alternate trying USB Link (127.0.0.1) and Wi-Fi IP.
            if (Role == SessionRole.VR3D && !connectedNow && !tcpLink.IsConnecting &&
                Time.unscaledTime >= nextQuestConnectTryTime)
            {
                nextQuestConnectTryTime = Time.unscaledTime + 1.5f;
                string tryIp = PickQuestNextTargetIp();
                tcpLink.ConnectAsync(tryIp, gamePort);
            }

            // Drain incoming packets.
            while (tcpLink.TryDequeue(out SliceTcpLink.ReceivedPacket pkt))
            {
                HandleIncomingPacket(pkt);
            }
        }

        int questAttemptCounter;
        string PickQuestNextTargetIp()
        {
            questAttemptCounter++;
            // Always prioritize USB Link (127.0.0.1 via adb reverse); interleave Wi-Fi IP if available.
            string wifiCandidate = !string.IsNullOrWhiteSpace(discoveredWifiIp) ? discoveredWifiIp : targetHostIp;
            if (!IsLocalOnlyAddress(wifiCandidate) && (questAttemptCounter % 2 == 0))
                return wifiCandidate;
            return "127.0.0.1";
        }

        void FixedUpdate()
        {
            if (Role != SessionRole.Desktop2D || !IsConnectedToRemote) return;
            if (cachedPlayer == null) cachedPlayer = FindAnyObjectByType<Player>();
            if (cachedPlayer == null || cachedPlayer.IsNetworkMirror) return;

            cachedPlayer.GetNetworkState(out Vector2 pos, out bool flipX, out byte anim);
            bool changed = (pos - lastSentPos).sqrMagnitude > 0.00001f || flipX != lastSentFlip || anim != lastSentAnim;
            bool heartbeatDue = Time.unscaledTime - lastPlayerSendTime >= 0.1f;

            if (changed || heartbeatDue)
            {
                lastSentPos = pos;
                lastSentFlip = flipX;
                lastSentAnim = anim;
                lastPlayerSendTime = Time.unscaledTime;

                var state = new Player2DSyncState { position = pos, flipX = flipX, animState = anim };
                SendPlayer2DState(state);
            }
        }

        void OnRemoteConnected()
        {
            statusText = $"Connected ({Role})!";
            Debug.Log($"[SliceNetworkSession] Connected as {Role}.");

            if (Role == SessionRole.VR3D)
            {
                ResetSentSliceCache();
            }
            else if (Role == SessionRole.Desktop2D)
            {
                SendSnapshotRequest();
            }
        }

        void OnRemoteDisconnected()
        {
            statusText = Role == SessionRole.Desktop2D
                ? $"Quest disconnected. Waiting on port {gamePort}..."
                : "Disconnected. Reconnecting...";
        }

        // ---------- Packet Serialization & Handling ----------

        public void ResetSentSliceCache()
        {
            lastSentRevisions.Clear();
            lastSentActiveIds = Array.Empty<int>();
        }

        /// <summary>Called by SlicePanel on the 3D VR side every physics step.</summary>
        public void PublishSlices(List<SliceShape> shapes)
        {
            if (Role != SessionRole.VR3D || !IsConnectedToRemote || shapes == null) return;

            activeIdBuffer.Clear();
            changedShapeBuffer.Clear();

            for (int i = 0; i < shapes.Count; i++)
            {
                SliceShape s = shapes[i];
                activeIdBuffer.Add(s.id);
                if (!lastSentRevisions.TryGetValue(s.id, out int lastRev) || lastRev != s.revision)
                {
                    changedShapeBuffer.Add(s);
                    lastSentRevisions[s.id] = s.revision;
                }
            }

            bool activeListChanged = activeIdBuffer.Count != lastSentActiveIds.Length;
            if (!activeListChanged)
            {
                for (int i = 0; i < activeIdBuffer.Count; i++)
                {
                    if (activeIdBuffer[i] != lastSentActiveIds[i])
                    {
                        activeListChanged = true;
                        break;
                    }
                }
            }

            if (!activeListChanged && changedShapeBuffer.Count == 0) return;

            if (activeListChanged)
            {
                lastSentActiveIds = activeIdBuffer.ToArray();
                var toRemove = new List<int>();
                foreach (int id in lastSentRevisions.Keys)
                {
                    if (!activeIdBuffer.Contains(id)) toRemove.Add(id);
                }
                foreach (int id in toRemove) lastSentRevisions.Remove(id);
            }

            var packet = new SliceSyncPacket
            {
                activeIds = lastSentActiveIds,
                changedShapes = changedShapeBuffer.ToArray()
            };

            using var writer = new FastBufferWriter(1024, Allocator.Temp, 2 * 1024 * 1024);
            writer.WriteNetworkSerializable(in packet);
            tcpLink.Send(MsgTypeSlices, writer.ToArray(), writer.Length);
        }

        void SendPlayer2DState(Player2DSyncState state)
        {
            using var writer = new FastBufferWriter(64, Allocator.Temp);
            writer.WriteNetworkSerializable(in state);
            tcpLink.Send(MsgTypePlayer2D, writer.ToArray(), writer.Length);
        }

        void SendSnapshotRequest()
        {
            tcpLink.Send(MsgTypeRequestSnapshot, Array.Empty<byte>(), 0);
        }

        void HandleIncomingPacket(SliceTcpLink.ReceivedPacket pkt)
        {
            switch (pkt.type)
            {
                case MsgTypeRequestSnapshot:
                    if (Role == SessionRole.VR3D) ResetSentSliceCache();
                    break;

                case MsgTypeSlices:
                    if (Role != SessionRole.Desktop2D) break;
                    using (var reader = new FastBufferReader(pkt.payload, Allocator.Temp))
                    {
                        reader.ReadNetworkSerializable(out SliceSyncPacket slicePacket);
                        ApplyIncomingSlices(slicePacket);
                    }
                    break;

                case MsgTypePlayer2D:
                    if (Role != SessionRole.VR3D) break;
                    using (var reader = new FastBufferReader(pkt.payload, Allocator.Temp))
                    {
                        reader.ReadNetworkSerializable(out Player2DSyncState playerState);
                        ApplyIncomingPlayerState(playerState);
                    }
                    break;
            }
        }

        void ApplyIncomingSlices(SliceSyncPacket packet)
        {
            if (cachedReceiver == null) cachedReceiver = FindAnyObjectByType<SliceReceiver2D>();
            if (cachedReceiver == null) return;

            if (packet.changedShapes != null)
            {
                for (int i = 0; i < packet.changedShapes.Length; i++)
                {
                    SliceShape s = packet.changedShapes[i];
                    remoteShapes[s.id] = s;
                }
            }

            remoteShapeList.Clear();
            if (packet.activeIds != null)
            {
                var activeSet = new HashSet<int>(packet.activeIds);
                var removeIds = new List<int>();
                foreach (int id in remoteShapes.Keys)
                {
                    if (!activeSet.Contains(id)) removeIds.Add(id);
                }
                foreach (int id in removeIds) remoteShapes.Remove(id);

                for (int i = 0; i < packet.activeIds.Length; i++)
                {
                    if (remoteShapes.TryGetValue(packet.activeIds[i], out SliceShape s))
                        remoteShapeList.Add(s);
                }
            }

            cachedReceiver.ApplySlices(remoteShapeList);
        }

        void ApplyIncomingPlayerState(Player2DSyncState state)
        {
            if (cachedPlayer == null) cachedPlayer = FindAnyObjectByType<Player>();
            if (cachedPlayer == null) return;

            if (!cachedPlayer.IsNetworkMirror) cachedPlayer.SetNetworkMirror(true);
            cachedPlayer.ApplyNetworkMirrorState(state.position, state.flipX, state.animState);
        }

        // ---------- Desktop HUD ----------

        void OnGUI()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return;
#else
            if (Role == SessionRole.VR3D && IsNetworkActive) return;
            if (!showHud || hudDismissedOffline) return;

            GUI.depth = -10;
            GUILayout.BeginArea(new Rect(12, 12, 360, 195), GUI.skin.box);
            GUILayout.Label($"Co-op Network: {statusText}");
            if (!string.IsNullOrEmpty(usbLinkStatus))
                GUILayout.Label(usbLinkStatus);

            if (!IsNetworkActive)
            {
                if (GUILayout.Button("Host 2D Game (MacBook Pro)"))
                    StartAs2DHost();

                GUILayout.BeginHorizontal();
                GUILayout.Label("Host IP:", GUILayout.Width(55));
                targetHostIp = GUILayout.TextField(string.IsNullOrEmpty(targetHostIp) ? "127.0.0.1" : targetHostIp);
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Join as 2D")) StartAs2DClient(targetHostIp);
                if (GUILayout.Button("Join as 3D")) StartAs3DClient(targetHostIp);
                if (GUILayout.Button("Play Offline")) hudDismissedOffline = true;
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.Label(IsConnectedToRemote
                    ? "Quest 3S Connected!  [Tab] to hide HUD"
                    : "Waiting for Quest 3S...  [Tab] to hide HUD");

                GUILayout.BeginHorizontal();
                if (Role == SessionRole.Desktop2D && GUILayout.Button("Refresh USB Link"))
                    TrySetupAdbReverse();
                if (GUILayout.Button("Disconnect"))
                {
                    ShutdownNetwork();
                    Role = SessionRole.Offline;
                    usbLinkStatus = "";
                    statusText = "Offline (Single Machine)";
                }
                GUILayout.EndHorizontal();
            }

            GUILayout.EndArea();
#endif
        }
    }
}
