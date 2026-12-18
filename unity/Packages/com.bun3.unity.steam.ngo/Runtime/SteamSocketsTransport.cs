using System;
using System.Collections.Generic;
using Steamworks;
using Unity.Netcode;
using UnityEngine;

namespace Bun3.Unity.Steam.Ngo
{
    /// <summary>
    /// NGO transport over Steam Datagram Relay peer-to-peer sockets. The host listens on <see cref="VirtualPort"/>;
    /// clients connect to <see cref="TargetSteamId"/>. Requires <see cref="SteamRuntime.IsInitialized"/>.
    /// Receiving reuses one buffer and allocates nothing per frame. Reliable deliveries map to Steam reliable,
    /// unreliable ones to Steam unreliable, both without Nagle delay.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SteamSocketsTransport : NetworkTransport
    {
        private const ulong HostTransportId = 0;
        private const double RttRefreshSeconds = 1;
        private readonly Queue<PendingEvent> _events = new Queue<PendingEvent>();
        private readonly Dictionary<ulong, ulong> _steamIds = new Dictionary<ulong, ulong>();
        private readonly Dictionary<uint, (double At, ulong Rtt)> _rtts = new();
        private byte[] _buffer = new byte[1200];
        private ISteamSockets _sockets;
        private uint _listenSocket;
        private uint _pollGroup;
        private uint _hostConnection;
        private uint _pendingConnection;
        private int _pendingSize;
        private bool _hosting;
        private bool _joined;

        /// <summary>SteamID of the host a client connects to.</summary>
        public ulong TargetSteamId
        {
            get;
            set;
        }

        /// <summary>Steam virtual port shared by host and clients.</summary>
        public int VirtualPort
        {
            get;
            set;
        }

        /// <summary>Decides whether the host accepts a connecting SteamID. Null accepts everyone.</summary>
        public Func<ulong, bool> AcceptFilter
        {
            get;
            set;
        }

        /// <summary>A client's transport id for its host.</summary>
        public override ulong ServerClientId => HostTransportId;

        internal ISteamSockets Sockets
        {
            get => _sockets ??= new SteamSockets();
            set => _sockets = value;
        }

        internal Func<double> Clock
        {
            get;
            set;
        } = () => Time.realtimeSinceStartupAsDouble;

        /// <summary>SteamID behind a transport id: a host's clients, or the host from a client.</summary>
        public bool TryGetSteamId(ulong transportId, out ulong steamId) =>
            _steamIds.TryGetValue(transportId, out steamId);

        /// <inheritdoc/>
        public override void Initialize(NetworkManager networkManager = null)
        {
            if (networkManager != null)
            {
                networkManager.MaximumFragmentedMessageSize = Math.Min(
                    networkManager.MaximumFragmentedMessageSize,
                    Constants.k_cbMaxSteamNetworkingSocketsMessageSizeSend
                );
            }
        }

        /// <inheritdoc/>
        public override bool StartServer()
        {
            if (_hosting || _joined || !Sockets.IsAvailable)
            {
                return false;
            }

            Sockets.StatusChanged += OnStatusChanged;
            Sockets.InitRelayNetworkAccess();
            _hosting = true;
            _listenSocket = Sockets.CreateListenSocket(VirtualPort);
            _pollGroup = Sockets.CreatePollGroup();
            if (_listenSocket != 0 && _pollGroup != 0)
            {
                return true;
            }

            Shutdown();
            return false;
        }

        /// <inheritdoc/>
        public override bool StartClient()
        {
            if (_hosting || _joined || TargetSteamId == 0 || !Sockets.IsAvailable)
            {
                return false;
            }

            Sockets.StatusChanged += OnStatusChanged;
            Sockets.InitRelayNetworkAccess();
            _joined = true;
            _hostConnection = Sockets.Connect(TargetSteamId, VirtualPort);
            if (_hostConnection == 0)
            {
                Shutdown();
                return false;
            }

            _steamIds[HostTransportId] = TargetSteamId;
            return true;
        }

        /// <inheritdoc/>
        public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery networkDelivery)
        {
            uint connection = _joined ? _hostConnection : (uint)clientId;
            // A connection closed by the peer stays in NGO until its queued disconnect is polled; its handle is gone.
            if (connection == 0 || !_joined && !_steamIds.ContainsKey(clientId))
            {
                return;
            }

            var result = Sockets.Send(connection, payload, SendFlags(networkDelivery));
            if (
                result == EResult.k_EResultOK
                || result == EResult.k_EResultNoConnection
                || result == EResult.k_EResultInvalidState
            )
            {
                return;
            }

            if (networkDelivery == NetworkDelivery.Unreliable || networkDelivery == NetworkDelivery.UnreliableSequenced)
            {
                return;
            }

            // A dropped reliable message would desync NGO silently, so the peer is dropped instead.
            Debug.LogError($"Steam rejected a reliable send ({result}); closing the connection.");
            ulong transportId = _joined ? HostTransportId : clientId;
            Sockets.Close(connection, false);
            _rtts.Remove(connection);
            if (_joined)
            {
                _hostConnection = 0;
            }
            else if (!_steamIds.Remove(clientId))
            {
                return;
            }

            SetDisconnectEvent(DisconnectEvents.ProtocolTimeout);
            _events.Enqueue(new PendingEvent(NetworkEvent.Disconnect, transportId));
        }

        /// <inheritdoc/>
        public override NetworkEvent PollEvent(
            out ulong clientId,
            out ArraySegment<byte> payload,
            out float receiveTime
        )
        {
            receiveTime = Time.realtimeSinceStartup;
            payload = default;
            clientId = 0;
            if (_events.Count > 0)
            {
                var next = _events.Dequeue();
                clientId = next.TransportId;
                return next.Kind;
            }

            if (_pendingConnection != 0)
            {
                clientId = _pendingConnection;
                payload = new ArraySegment<byte>(_buffer, 0, _pendingSize);
                _pendingConnection = 0;
                return NetworkEvent.Data;
            }

            uint source = _hosting ? _pollGroup : _hostConnection;
            if (source == 0 || !Sockets.TryReceive(source, _hosting, ref _buffer, out int size, out uint connection))
            {
                return NetworkEvent.Nothing;
            }

            if (!_hosting)
            {
                clientId = HostTransportId;
                payload = new ArraySegment<byte>(_buffer, 0, size);
                return NetworkEvent.Data;
            }

            clientId = connection;
            // Steam can deliver a connection's first message before its Connected callback runs.
            if (!_steamIds.ContainsKey(connection))
            {
                _steamIds[connection] = Sockets.GetRemoteSteamId(connection);
                _pendingConnection = connection;
                _pendingSize = size;
                return NetworkEvent.Connect;
            }

            payload = new ArraySegment<byte>(_buffer, 0, size);
            return NetworkEvent.Data;
        }

        /// <inheritdoc/>
        public override void DisconnectRemoteClient(ulong clientId)
        {
            if (_steamIds.Remove(clientId))
            {
                Sockets.Close((uint)clientId, true);
            }

            _rtts.Remove((uint)clientId);
        }

        /// <inheritdoc/>
        public override void DisconnectLocalClient()
        {
            if (_hostConnection != 0)
            {
                Sockets.Close(_hostConnection, true);
            }

            _rtts.Remove(_hostConnection);
            _hostConnection = 0;
        }

        /// <inheritdoc/>
        public override ulong GetCurrentRtt(ulong clientId)
        {
            uint connection = _joined ? _hostConnection : (uint)clientId;
            if (connection == 0)
            {
                return 0;
            }

            // Steam's status query allocates managed arrays, and NGO asks every frame.
            double now = Clock();
            if (_rtts.TryGetValue(connection, out var cached) && now - cached.At < RttRefreshSeconds)
            {
                return cached.Rtt;
            }

            ulong rtt = (ulong)Math.Max(0, Sockets.GetPing(connection));
            _rtts[connection] = (now, rtt);
            return rtt;
        }

        /// <inheritdoc/>
        public override void Shutdown()
        {
            if (_sockets == null)
            {
                return;
            }

            _sockets.StatusChanged -= OnStatusChanged;
            foreach (var pair in _steamIds)
            {
                if (pair.Key != HostTransportId)
                {
                    _sockets.Close((uint)pair.Key, true);
                }
            }

            if (_hostConnection != 0)
            {
                _sockets.Close(_hostConnection, true);
            }

            if (_listenSocket != 0)
            {
                _sockets.CloseListenSocket(_listenSocket);
            }

            if (_pollGroup != 0)
            {
                _sockets.DestroyPollGroup(_pollGroup);
            }

            _sockets.DiscardReceived();
            _steamIds.Clear();
            _rtts.Clear();
            _events.Clear();
            _listenSocket = 0;
            _pollGroup = 0;
            _hostConnection = 0;
            _pendingConnection = 0;
            _hosting = false;
            _joined = false;
        }

        internal static int SendFlags(NetworkDelivery delivery) =>
            (
                delivery == NetworkDelivery.Unreliable || delivery == NetworkDelivery.UnreliableSequenced
                    ? Constants.k_nSteamNetworkingSend_Unreliable
                    : Constants.k_nSteamNetworkingSend_Reliable
            ) | Constants.k_nSteamNetworkingSend_NoNagle;

        internal void OnDestroy()
        {
            Shutdown();
            (_sockets as IDisposable)?.Dispose();
        }

        private void OnStatusChanged(SteamConnectionStatus status)
        {
            switch (status.State)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                    if (!_hosting || status.ListenSocket != _listenSocket)
                    {
                        return;
                    }

                    if (
                        (AcceptFilter == null || AcceptFilter(status.RemoteSteamId))
                        && Sockets.Accept(status.Connection)
                    )
                    {
                        Sockets.SetPollGroup(status.Connection, _pollGroup);
                    }
                    else
                    {
                        Sockets.Close(status.Connection, false);
                    }

                    return;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    if (_hosting && status.ListenSocket == _listenSocket)
                    {
                        if (_steamIds.ContainsKey(status.Connection))
                        {
                            return;
                        }

                        _steamIds[status.Connection] = status.RemoteSteamId;
                        _events.Enqueue(new PendingEvent(NetworkEvent.Connect, status.Connection));
                    }
                    else if (_joined && status.Connection == _hostConnection)
                    {
                        _events.Enqueue(new PendingEvent(NetworkEvent.Connect, HostTransportId));
                    }

                    return;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    Sockets.Close(status.Connection, false);
                    _rtts.Remove(status.Connection);
                    var reason =
                        status.State == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer
                            ? DisconnectEvents.ClosedByRemote
                            : DisconnectEvents.ProtocolTimeout;
                    if (_hosting && _steamIds.Remove(status.Connection))
                    {
                        SetDisconnectEvent(reason);
                        _events.Enqueue(new PendingEvent(NetworkEvent.Disconnect, status.Connection));
                    }
                    else if (_joined && status.Connection == _hostConnection)
                    {
                        _hostConnection = 0;
                        SetDisconnectEvent(reason);
                        _events.Enqueue(new PendingEvent(NetworkEvent.Disconnect, HostTransportId));
                    }

                    return;
            }
        }

        private readonly struct PendingEvent
        {
            public PendingEvent(NetworkEvent kind, ulong transportId)
            {
                Kind = kind;
                TransportId = transportId;
            }

            public NetworkEvent Kind
            {
                get;
            }

            public ulong TransportId
            {
                get;
            }
        }
    }
}
