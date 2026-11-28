using System;
using System.Buffers;
using System.Collections.Generic;
using Mirror;
using Unity.Collections;
using Unity.Networking.Transport;
using Unity.Networking.Transport.Relay;
using Unity.Networking.Transport.Utilities;
using UtpConnection = Unity.Networking.Transport.NetworkConnection;

namespace Tomorin
{
    public sealed class RelayTransport : Transport
    {
        private const int PacketSize = 1000;
        private const int PendingLimit = 160;

        private sealed class Link
        {
            public UtpConnection Connection;
            public readonly Queue<ArraySegment<byte>> Pending = new();
        }

        private readonly Dictionary<int, Link> peers = new();
        private readonly Dictionary<UtpConnection, int> peerIds = new();
        private readonly byte[] receive = new byte[PacketSize];
        private NetworkDriver driver;
        private NetworkPipeline reliable;
        private Link client;
        private RelayServerData relay;
        private int nextConnection = 1;
        private bool useRelay, listening, connected;
        private ushort port = 7878;

        public bool IsBound => driver.IsCreated && (!useRelay || driver.GetRelayConnectionStatus() == RelayConnectionStatus.Established);
        public bool AllocationLost => driver.IsCreated && useRelay && driver.GetRelayConnectionStatus() == RelayConnectionStatus.AllocationInvalid;

        public void SetupLocal(ushort localPort = 7878)
        {
            useRelay = false;
            port = localPort;
        }

        public void SetupRelay(RelayServerData data)
        {
            relay = data;
            useRelay = true;
        }

        public void OpenRelay(RelayServerData data)
        {
            if (peers.Count != 0 || client != null)
                throw new InvalidOperationException("工坊已有远程连接。");
            Shutdown();
            try
            {
                SetupRelay(data);
                ServerStart();
            }
            catch
            {
                CloseRelay();
                throw;
            }
        }

        public void CloseRelay()
        {
            Shutdown();
            SetupLocal(port);
            ServerStart();
        }

        public override bool Available() => true;
        public override bool ClientConnected() => connected;
        public override bool ServerActive() => listening;
        public override Uri ServerUri() => useRelay ? new Uri("relay://workshop") : new Uri($"utp://127.0.0.1:{port}");
        public override string ServerGetClientAddress(int id) => peers.ContainsKey(id) ? (useRelay ? "Unity Relay" : "127.0.0.1") : "";
        public override int GetMaxPacketSize(int channelId = Channels.Reliable) => PacketSize;

        private void OpenDriver()
        {
            var settings = new NetworkSettings(Allocator.Temp);
            settings.WithNetworkConfigParameters(connectTimeoutMS: 1000, maxConnectAttempts: 12, disconnectTimeoutMS: 10000);
            settings.WithReliableStageParameters(windowSize: 64);
            if (useRelay)
                settings.WithRelayParameters(ref relay);
            driver = NetworkDriver.Create(settings);
            settings.Dispose();
            reliable = driver.CreatePipeline(typeof(ReliableSequencedPipelineStage));
        }

        public override void ServerStart()
        {
            OpenDriver();
            NetworkEndpoint endpoint = useRelay ? NetworkEndpoint.AnyIpv4 : NetworkEndpoint.LoopbackIpv4.WithPort(port);
            if (driver.Bind(endpoint) != 0 || driver.Listen() != 0)
            {
                Shutdown();
                throw new InvalidOperationException("无法启动工坊网络监听。");
            }
            listening = true;
        }

        public override void ClientConnect(string address)
        {
            OpenDriver();
            var endpoint = useRelay ? relay.Endpoint : NetworkEndpoint.LoopbackIpv4.WithPort(port);
            client = new Link { Connection = driver.Connect(endpoint) };
        }

        public override void ServerEarlyUpdate()
        {
            if (!listening)
                return;
            driver.ScheduleUpdate().Complete();
            UtpConnection connection;
            while (listening && (connection = driver.Accept()).IsCreated)
            {
                int id = nextConnection++;
                peers.Add(id, new Link { Connection = connection });
                peerIds.Add(connection, id);
                OnServerConnectedWithAddress?.Invoke(id, ServerGetClientAddress(id));
            }

            while (listening)
            {
                var ev = driver.PopEvent(out connection, out var reader, out var pipeline);
                if (ev == NetworkEvent.Type.Empty)
                    break;
                if (!peerIds.TryGetValue(connection, out int id))
                    continue;
                if (ev == NetworkEvent.Type.Data && reader.Length <= PacketSize)
                    OnServerDataReceived?.Invoke(id, Read(ref reader), pipeline == reliable ? Channels.Reliable : Channels.Unreliable);
                else if (ev == NetworkEvent.Type.Disconnect)
                {
                    Release(peers[id]);
                    peers.Remove(id);
                    peerIds.Remove(connection);
                    OnServerDisconnected?.Invoke(id);
                }
            }
        }

        public override void ClientEarlyUpdate()
        {
            if (client == null || !driver.IsCreated)
                return;
            driver.ScheduleUpdate().Complete();
            while (client != null && driver.IsCreated)
            {
                var ev = driver.PopEventForConnection(client.Connection, out var reader, out var pipeline);
                switch (ev)
                {
                    case NetworkEvent.Type.Empty:
                        return;
                    case NetworkEvent.Type.Connect:
                        connected = true;
                        OnClientConnected?.Invoke();
                        break;
                    case NetworkEvent.Type.Data:
                        if (reader.Length <= PacketSize)
                            OnClientDataReceived?.Invoke(Read(ref reader), pipeline == reliable ? Channels.Reliable : Channels.Unreliable);
                        break;
                    case NetworkEvent.Type.Disconnect:
                        Shutdown();
                        OnClientDisconnected?.Invoke();
                        return;
                }
            }
        }

        private ArraySegment<byte> Read(ref DataStreamReader reader)
        {
            for (int i = 0; i < reader.Length; i++)
                receive[i] = reader.ReadByte();
            return new ArraySegment<byte>(receive, 0, reader.Length);
        }

        public override void ClientLateUpdate()
        {
            if (client != null && connected)
                Flush(client);
        }

        public override void ServerLateUpdate()
        {
            foreach (var peer in peers.Values)
                Flush(peer);
        }

        public override void ClientSend(ArraySegment<byte> segment, int channelId = Channels.Reliable)
        {
            if (client != null && !Send(client, segment, channelId))
            {
                OnClientError?.Invoke(TransportError.Congestion, "网络发送队列已满。");
                ClientDisconnect();
            }
        }

        public override void ServerSend(int id, ArraySegment<byte> segment, int channelId = Channels.Reliable)
        {
            if (peers.TryGetValue(id, out var peer) && !Send(peer, segment, channelId))
            {
                OnServerError?.Invoke(id, TransportError.Congestion, "网络发送队列已满。");
                ServerDisconnect(id);
            }
        }

        private bool Send(Link link, ArraySegment<byte> data, int channel)
        {
            if (!driver.IsCreated || data.Count > PacketSize)
                return false;
            if (channel != Channels.Reliable)
            {
                TrySend(link, data, NetworkPipeline.Null);
                return true;
            }
            if (link.Pending.Count == 0 && TrySend(link, data, reliable))
                return true;
            if (link.Pending.Count >= PendingLimit)
                return false;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(data.Count);
            Buffer.BlockCopy(data.Array, data.Offset, buffer, 0, data.Count);
            link.Pending.Enqueue(new ArraySegment<byte>(buffer, 0, data.Count));
            return true;
        }

        private bool TrySend(Link link, ArraySegment<byte> data, NetworkPipeline channel)
        {
            if (driver.BeginSend(channel, link.Connection, out var writer, data.Count) != 0)
                return false;
            for (int i = 0; i < data.Count; i++)
                writer.WriteByte(data.Array[data.Offset + i]);
            return driver.EndSend(writer) >= 0;
        }

        private void Flush(Link link)
        {
            while (link.Pending.TryPeek(out var data) && TrySend(link, data, reliable))
            {
                link.Pending.Dequeue();
                ArrayPool<byte>.Shared.Return(data.Array);
            }
        }

        private static void Release(Link link)
        {
            while (link.Pending.TryDequeue(out var data))
                ArrayPool<byte>.Shared.Return(data.Array);
        }

        public override void ServerDisconnect(int id)
        {
            if (!peers.Remove(id, out var peer))
                return;
            peerIds.Remove(peer.Connection);
            driver.Disconnect(peer.Connection);
            Release(peer);
            OnServerDisconnected?.Invoke(id);
        }

        public override void ClientDisconnect()
        {
            if (client == null || !driver.IsCreated)
                return;
            driver.Disconnect(client.Connection);
            driver.ScheduleUpdate().Complete();
            Shutdown();
            OnClientDisconnected?.Invoke();
        }

        public override void ServerStop()
        {
            if (listening)
            {
                foreach (var peer in peers.Values)
                    driver.Disconnect(peer.Connection);
                driver.ScheduleUpdate().Complete();
            }
            Shutdown();
        }

        public override void Shutdown()
        {
            if (driver.IsCreated)
                driver.Dispose();
            connected = false;
            listening = false;
            if (client != null)
                Release(client);
            client = null;
            foreach (var peer in peers.Values)
                Release(peer);
            peers.Clear();
            peerIds.Clear();
            nextConnection = 1;
        }
    }
}

