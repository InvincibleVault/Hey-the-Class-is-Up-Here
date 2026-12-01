using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using UnityEngine;

namespace SliceGame.Networking
{
    /// <summary>
    /// Lightweight UDP LAN discovery so the Quest 3S can find the MacBook Pro host
    /// automatically on Wi-Fi without typing an IP address in VR.
    /// All callbacks are polled from Unity's main thread.
    /// </summary>
    public sealed class SliceLanDiscovery : IDisposable
    {
        const string BeaconPrefix = "SLICEGAME_HOST:";

        UdpClient broadcaster;
        UdpClient listener;
        IPEndPoint broadcastEndpoint;
        byte[] beaconPayload;
        float nextBroadcastTime;
        bool isBroadcasting;
        bool isListening;

        public bool IsBroadcasting => isBroadcasting;
        public bool IsListening => isListening;

        public void StartBroadcasting(ushort gamePort, ushort discoveryPort)
        {
            Stop();
            try
            {
                broadcaster = new UdpClient { EnableBroadcast = true };
                broadcastEndpoint = new IPEndPoint(IPAddress.Broadcast, discoveryPort);
                beaconPayload = Encoding.UTF8.GetBytes(BeaconPrefix + gamePort);
                nextBroadcastTime = 0f;
                isBroadcasting = true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SliceLanDiscovery] Could not start UDP broadcast: {ex.Message}");
                Stop();
            }
        }

        public void StartListening(ushort discoveryPort)
        {
            Stop();
            try
            {
                listener = new UdpClient();
                listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
                listener.EnableBroadcast = true;
                isListening = true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SliceLanDiscovery] Could not start UDP listener on port {discoveryPort}: {ex.Message}");
                Stop();
            }
        }

        public void TickBroadcast()
        {
            if (!isBroadcasting || broadcaster == null) return;
            if (Time.unscaledTime < nextBroadcastTime) return;
            nextBroadcastTime = Time.unscaledTime + 0.75f;

            try
            {
                broadcaster.Send(beaconPayload, beaconPayload.Length, broadcastEndpoint);
            }
            catch
            {
                // Ignore transient network errors when Wi-Fi switches.
            }
        }

        public bool TryPollDiscoveredHost(out string hostIp, out ushort gamePort)
        {
            hostIp = null;
            gamePort = 0;
            if (!isListening || listener == null) return false;

            try
            {
                while (listener.Available > 0)
                {
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = listener.Receive(ref remote);
                    string msg = Encoding.UTF8.GetString(data);
                    if (msg.StartsWith(BeaconPrefix, StringComparison.Ordinal) &&
                        ushort.TryParse(msg.Substring(BeaconPrefix.Length), out ushort parsedPort))
                    {
                        hostIp = remote.Address.ToString();
                        gamePort = parsedPort;
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore transient receive errors.
            }

            return false;
        }

        public void Stop()
        {
            isBroadcasting = false;
            isListening = false;

            if (broadcaster != null)
            {
                try { broadcaster.Close(); } catch { }
                broadcaster = null;
            }

            if (listener != null)
            {
                try { listener.Close(); } catch { }
                listener = null;
            }
        }

        public void Dispose() => Stop();

        public static string GetLocalIPv4()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    foreach (UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(addr.Address))
                        {
                            // Skip CLAT46 / point-to-point /32 addresses like 192.0.0.2 on IPv6-only hotspots.
                            byte[] maskBytes = addr.IPv4Mask?.GetAddressBytes();
                            if (maskBytes != null && maskBytes[0] == 255 && maskBytes[1] == 255 &&
                                maskBytes[2] == 255 && maskBytes[3] == 255)
                            {
                                continue;
                            }
                            return addr.Address.ToString();
                        }
                    }
                }
            }
            catch
            {
                // Fall back below.
            }
            return "127.0.0.1";
        }
    }
}
