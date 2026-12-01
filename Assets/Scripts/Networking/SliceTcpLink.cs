using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SliceGame.Networking
{
    /// <summary>
    /// Simple length-prefixed TCP link for 2-peer co-op (MacBook Pro <-> Quest 3S).
    /// Using TCP allows the Quest 3S to connect directly over the USB-C Link cable
    /// via "adb reverse tcp:7778 tcp:7778" (connecting to 127.0.0.1:7778), bypassing
    /// Wi-Fi IPv6/NAT64/AP-isolation issues completely, while still working over Wi-Fi too.
    /// </summary>
    public sealed class SliceTcpLink : IDisposable
    {
        public struct ReceivedPacket
        {
            public byte type;
            public byte[] payload;
        }

        const int MaxPacketBytes = 4 * 1024 * 1024; // 4 MB safety cap

        TcpListener listener;
        TcpClient client;
        NetworkStream stream;
        CancellationTokenSource cts;
        readonly object sendLock = new object();
        readonly ConcurrentQueue<ReceivedPacket> inbox = new ConcurrentQueue<ReceivedPacket>();

        volatile bool isServer;
        volatile bool isListening;
        volatile bool isConnected;
        volatile bool isConnecting;
        string lastError;

        public bool IsListening => isListening;
        public bool IsConnected => isConnected;
        public bool IsConnecting => isConnecting;
        public string LastError => lastError;

        public bool StartServer(int port)
        {
            Stop();
            cts = new CancellationTokenSource();
            isServer = true;

            try
            {
                // DualMode IPv6Any accepts both IPv4 (127.0.0.1 via adb reverse) and IPv6.
                listener = new TcpListener(IPAddress.IPv6Any, port);
                listener.Server.DualMode = true;
                listener.Start();
            }
            catch
            {
                try
                {
                    listener = new TcpListener(IPAddress.Any, port);
                    listener.Start();
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    Debug.LogError($"[SliceTcpLink] Failed to listen on port {port}: {ex.Message}");
                    Stop();
                    return false;
                }
            }

            isListening = true;
            _ = AcceptLoopAsync(cts.Token);
            return true;
        }

        public void ConnectAsync(string host, int port)
        {
            if (isConnecting || isConnected) return;
            Stop();
            cts = new CancellationTokenSource();
            isServer = false;
            isConnecting = true;
            isListening = true;
            _ = ConnectLoopAsync(host, port, cts.Token);
        }

        async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested && listener != null)
            {
                try
                {
                    TcpClient incoming = await listener.AcceptTcpClientAsync();
                    if (token.IsCancellationRequested)
                    {
                        incoming.Close();
                        break;
                    }

                    CloseClientOnly();
                    AttachClient(incoming);
                    await ReadLoopAsync(incoming, token);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                    {
                        lastError = ex.Message;
                        CloseClientOnly();
                    }
                }
            }
        }

        async Task ConnectLoopAsync(string host, int port, CancellationToken token)
        {
            TcpClient pending = null;
            try
            {
                pending = new TcpClient();
                pending.NoDelay = true;
                var connectTask = pending.ConnectAsync(host, port);
                var timeoutTask = Task.Delay(1500, token);
                Task completed = await Task.WhenAny(connectTask, timeoutTask);

                if (completed != connectTask || !pending.Connected)
                {
                    pending.Close();
                    isConnecting = false;
                    isListening = false;
                    return;
                }

                await connectTask;
                AttachClient(pending);
                pending = null;
                isConnecting = false;
                await ReadLoopAsync(client, token);
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                try { pending?.Close(); } catch { }
                isConnecting = false;
                isListening = false;
                CloseClientOnly();
            }
        }

        void AttachClient(TcpClient tcp)
        {
            tcp.NoDelay = true;
            tcp.ReceiveBufferSize = 256 * 1024;
            tcp.SendBufferSize = 256 * 1024;
            client = tcp;
            stream = tcp.GetStream();
            isConnected = true;
            lastError = null;
        }

        async Task ReadLoopAsync(TcpClient activeClient, CancellationToken token)
        {
            NetworkStream s = activeClient.GetStream();
            byte[] header = new byte[5]; // 4-byte length + 1-byte message type

            try
            {
                while (!token.IsCancellationRequested && activeClient.Connected)
                {
                    if (!await ReadExactAsync(s, header, 5, token)) break;

                    int payloadLen = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
                    byte msgType = header[4];
                    if (payloadLen < 0 || payloadLen > MaxPacketBytes) break;

                    byte[] payload = payloadLen > 0 ? new byte[payloadLen] : Array.Empty<byte>();
                    if (payloadLen > 0 && !await ReadExactAsync(s, payload, payloadLen, token)) break;

                    inbox.Enqueue(new ReceivedPacket { type = msgType, payload = payload });
                }
            }
            catch
            {
                // Connection closed or reset.
            }
            finally
            {
                if (client == activeClient)
                {
                    CloseClientOnly();
                    if (!isServer) isListening = false;
                }
            }
        }

        static async Task<bool> ReadExactAsync(NetworkStream s, byte[] buffer, int count, CancellationToken token)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = await s.ReadAsync(buffer, offset, count - offset, token);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        public void Send(byte msgType, byte[] payload, int length)
        {
            if (!isConnected || stream == null) return;

            byte[] frame = new byte[5 + length];
            frame[0] = (byte)(length & 0xFF);
            frame[1] = (byte)((length >> 8) & 0xFF);
            frame[2] = (byte)((length >> 16) & 0xFF);
            frame[3] = (byte)((length >> 24) & 0xFF);
            frame[4] = msgType;
            if (length > 0) Buffer.BlockCopy(payload, 0, frame, 5, length);

            lock (sendLock)
            {
                if (!isConnected || stream == null) return;
                try
                {
                    stream.Write(frame, 0, frame.Length);
                }
                catch (IOException)
                {
                    CloseClientOnly();
                }
                catch (ObjectDisposedException)
                {
                    CloseClientOnly();
                }
            }
        }

        public bool TryDequeue(out ReceivedPacket packet) => inbox.TryDequeue(out packet);

        void CloseClientOnly()
        {
            isConnected = false;
            try { stream?.Close(); } catch { }
            try { client?.Close(); } catch { }
            stream = null;
            client = null;
        }

        public void Stop()
        {
            isListening = false;
            isConnecting = false;
            try { cts?.Cancel(); } catch { }
            CloseClientOnly();
            try { listener?.Stop(); } catch { }
            listener = null;
            try { cts?.Dispose(); } catch { }
            cts = null;
            while (inbox.TryDequeue(out _)) { }
        }

        public void Dispose() => Stop();
    }
}
