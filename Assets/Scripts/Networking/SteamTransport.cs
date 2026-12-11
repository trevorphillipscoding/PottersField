using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Netcode;
using Unity.Steamworks.Interop;
using UnityEngine;

namespace PottersField.Networking
{
    /// <summary>
    /// Netcode for GameObjects transport over Steam Networking Sockets: peer-to-peer connections routed
    /// through Valve's relay network, addressed by SteamID, with no ports to open.
    /// </summary>
    /// <remarks>
    /// The host listens on a P2P virtual port; a client connects to <see cref="HostSteamId"/> on the same port.
    /// On the host, each remote client's transport id is its SteamID64. On a client, the host is always
    /// <see cref="ServerClientId"/>. Steam must be initialized first (see <see cref="SteamBootstrap"/>).
    /// </remarks>
    [DisallowMultipleComponent]
    public sealed class SteamTransport : NetworkTransport
    {
        [Tooltip("SteamID64 of the host to join. Set this before starting a client.")]
        public ulong HostSteamId;

        [Tooltip("Steam P2P virtual port. The host and its clients must use the same value.")]
        public int VirtualPort;

        private const int k_MaxMessagesPerReceive = 64;

        private static readonly SteamNetworkingConfigValue_t[] k_NoOptions = Array.Empty<SteamNetworkingConfigValue_t>();

        private struct PendingEvent
        {
            public NetworkEvent Type;
            public ulong ClientId;
        }

        // Host side: one connection per remote client, keyed both ways.
        private readonly Dictionary<ulong, HSteamNetConnection> m_ClientToConnection = new Dictionary<ulong, HSteamNetConnection>();
        private readonly Dictionary<HSteamNetConnection, ulong> m_ConnectionToClient = new Dictionary<HSteamNetConnection, ulong>();

        private readonly Queue<PendingEvent> m_PendingEvents = new Queue<PendingEvent>();
        private readonly IntPtr[] m_ReceivedMessages = new IntPtr[k_MaxMessagesPerReceive];
        private int m_ReceivedCount;
        private int m_ReceivedIndex;
        private byte[] m_ReceiveBuffer = new byte[2048];

        private NetworkManager m_NetworkManager;
        private HSteamListenSocket m_ListenSocket = HSteamListenSocket.Invalid;
        private HSteamNetPollGroup m_PollGroup = HSteamNetPollGroup.Invalid;
        private HSteamNetConnection m_ServerConnection = HSteamNetConnection.Invalid;
        private bool m_IsServer;
        private bool m_ServerConnected;
        private bool m_Subscribed;

        public override ulong ServerClientId => 0;

        public override bool IsSupported
        {
            get
            {
                try
                {
                    // The Steamworks API throws InvalidOperationException until SteamAPI.Init succeeds.
                    return SteamUser.GetSteamID().ConvertToUint64() != 0;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        public override void Initialize(NetworkManager networkManager = null)
        {
            m_NetworkManager = networkManager;
            if (!IsSupported)
            {
                Debug.LogError("[SteamTransport] Steam isn't initialized. Initialize it (SteamBootstrap) before starting a host or client.");
            }
        }

        public override bool StartServer()
        {
            if (!IsSupported)
            {
                return false;
            }

            Subscribe();
            SteamNetworkingUtils.InitRelayNetworkAccess();

            m_ListenSocket = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort, 0, k_NoOptions);
            if (m_ListenSocket == HSteamListenSocket.Invalid)
            {
                Debug.LogError("[SteamTransport] Steam couldn't create a P2P listen socket.");
                Shutdown();
                return false;
            }

            m_PollGroup = SteamNetworkingSockets.CreatePollGroup();
            m_IsServer = true;
            return true;
        }

        public override bool StartClient()
        {
            if (!IsSupported)
            {
                return false;
            }
            if (HostSteamId == 0)
            {
                Debug.LogError("[SteamTransport] Set HostSteamId before starting a client.");
                return false;
            }
            if (HostSteamId == SteamUser.GetSteamID().ConvertToUint64())
            {
                Debug.LogError("[SteamTransport] Can't join a host signed in to the same Steam account. Steam doesn't connect an account to itself.");
                return false;
            }

            Subscribe();
            SteamNetworkingUtils.InitRelayNetworkAccess();

            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID(new CSteamID(HostSteamId));
            m_ServerConnection = SteamNetworkingSockets.ConnectP2P(ref identity, VirtualPort, 0, k_NoOptions);
            if (m_ServerConnection == HSteamNetConnection.Invalid)
            {
                Debug.LogError($"[SteamTransport] Steam refused to start a connection to {HostSteamId}.");
                Shutdown();
                return false;
            }

            m_IsServer = false;
            return true;
        }

        public override NetworkEvent PollEvent(out ulong clientId, out ArraySegment<byte> payload, out float receiveTime)
        {
            receiveTime = Time.realtimeSinceStartup;
            payload = default;

            if (m_PendingEvents.Count > 0)
            {
                var pending = m_PendingEvents.Dequeue();
                clientId = pending.ClientId;
                return pending.Type;
            }

            if (m_ReceivedIndex >= m_ReceivedCount)
            {
                m_ReceivedIndex = 0;
                m_ReceivedCount = ReceiveBatch();
            }

            while (m_ReceivedIndex < m_ReceivedCount)
            {
                IntPtr messagePtr = m_ReceivedMessages[m_ReceivedIndex++];
                var message = Marshal.PtrToStructure<SteamNetworkingMessage_t>(messagePtr);
                try
                {
                    if (!TryGetSender(message.m_conn, out clientId))
                    {
                        continue; // The sender disconnected while the message was queued.
                    }

                    if (m_ReceiveBuffer.Length < message.m_cbSize)
                    {
                        m_ReceiveBuffer = new byte[Mathf.NextPowerOfTwo(message.m_cbSize)];
                    }
                    Marshal.Copy(message.m_pData, m_ReceiveBuffer, 0, message.m_cbSize);
                    payload = new ArraySegment<byte>(m_ReceiveBuffer, 0, message.m_cbSize);
                    return NetworkEvent.Data;
                }
                finally
                {
                    SteamNetworkingMessage_t.Release(messagePtr);
                }
            }

            clientId = 0;
            return NetworkEvent.Nothing;
        }

        public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery networkDelivery)
        {
            if (!TryGetConnection(clientId, out var connection))
            {
                Debug.LogWarning($"[SteamTransport] Dropped a message to client {clientId}: no open connection.");
                return;
            }

            // Netcode batches messages each tick, so Nagle's extra buffering would only add latency.
            int flags = networkDelivery == NetworkDelivery.Unreliable || networkDelivery == NetworkDelivery.UnreliableSequenced
                ? Constants.k_nSteamNetworkingSend_UnreliableNoNagle
                : Constants.k_nSteamNetworkingSend_ReliableNoNagle;

            var pinned = GCHandle.Alloc(payload.Array, GCHandleType.Pinned);
            EResult result;
            try
            {
                IntPtr data = pinned.AddrOfPinnedObject() + payload.Offset;
                result = SteamNetworkingSockets.SendMessageToConnection(connection, data, (uint)payload.Count, flags, out _);
            }
            finally
            {
                pinned.Free();
            }

            if (result != EResult.k_EResultOK)
            {
                Debug.LogWarning($"[SteamTransport] Steam couldn't send {payload.Count} bytes to client {clientId}: {result}.");
            }
        }

        public override ulong GetCurrentRtt(ulong clientId)
        {
            if (!TryGetConnection(clientId, out var connection))
            {
                return 0;
            }

            var status = new SteamNetConnectionRealTimeStatus_t();
            var lanes = new SteamNetConnectionRealTimeLaneStatus_t();
            var result = SteamNetworkingSockets.GetConnectionRealTimeStatus(connection, ref status, 0, ref lanes);
            return result == EResult.k_EResultOK && status.m_nPing > 0 ? (ulong)status.m_nPing : 0;
        }

        public override void DisconnectRemoteClient(ulong clientId)
        {
            if (!m_ClientToConnection.TryGetValue(clientId, out var connection))
            {
                return;
            }
            m_ClientToConnection.Remove(clientId);
            m_ConnectionToClient.Remove(connection);
            // Linger so messages already queued (such as the disconnect reason) still reach the client.
            SteamNetworkingSockets.CloseConnection(connection, 0, "Disconnected by host", true);
        }

        public override void DisconnectLocalClient()
        {
            if (m_ServerConnection != HSteamNetConnection.Invalid)
            {
                SteamNetworkingSockets.CloseConnection(m_ServerConnection, 0, "Client left", true);
                m_ServerConnection = HSteamNetConnection.Invalid;
            }
            m_ServerConnected = false;
        }

        public override void Shutdown()
        {
            if (IsSupported)
            {
                // Release any messages received but not yet handed to Netcode.
                for (int i = m_ReceivedIndex; i < m_ReceivedCount; i++)
                {
                    SteamNetworkingMessage_t.Release(m_ReceivedMessages[i]);
                }

                foreach (var connection in m_ConnectionToClient.Keys)
                {
                    SteamNetworkingSockets.CloseConnection(connection, 0, "Host shut down", true);
                }
                if (m_ServerConnection != HSteamNetConnection.Invalid)
                {
                    SteamNetworkingSockets.CloseConnection(m_ServerConnection, 0, "Client shut down", true);
                }
                if (m_ListenSocket != HSteamListenSocket.Invalid)
                {
                    SteamNetworkingSockets.CloseListenSocket(m_ListenSocket);
                }
                if (m_PollGroup != HSteamNetPollGroup.Invalid)
                {
                    SteamNetworkingSockets.DestroyPollGroup(m_PollGroup);
                }
            }

            Unsubscribe();
            m_ClientToConnection.Clear();
            m_ConnectionToClient.Clear();
            m_PendingEvents.Clear();
            m_ReceivedCount = 0;
            m_ReceivedIndex = 0;
            m_ListenSocket = HSteamListenSocket.Invalid;
            m_PollGroup = HSteamNetPollGroup.Invalid;
            m_ServerConnection = HSteamNetConnection.Invalid;
            m_ServerConnected = false;
            m_IsServer = false;
        }

        private void OnDestroy()
        {
            Unsubscribe();
        }

        private int ReceiveBatch()
        {
            if (m_IsServer)
            {
                return m_PollGroup == HSteamNetPollGroup.Invalid
                    ? 0
                    : SteamNetworkingSockets.ReceiveMessagesOnPollGroup(m_PollGroup, m_ReceivedMessages, k_MaxMessagesPerReceive);
            }

            return m_ServerConnected
                ? SteamNetworkingSockets.ReceiveMessagesOnConnection(m_ServerConnection, m_ReceivedMessages, k_MaxMessagesPerReceive)
                : 0;
        }

        private bool TryGetSender(HSteamNetConnection connection, out ulong clientId)
        {
            if (m_IsServer)
            {
                return m_ConnectionToClient.TryGetValue(connection, out clientId);
            }

            clientId = ServerClientId;
            return m_ServerConnected && connection == m_ServerConnection;
        }

        private bool TryGetConnection(ulong clientId, out HSteamNetConnection connection)
        {
            if (m_IsServer)
            {
                return m_ClientToConnection.TryGetValue(clientId, out connection);
            }

            connection = m_ServerConnection;
            return m_ServerConnected && clientId == ServerClientId;
        }

        private void Subscribe()
        {
            if (!m_Subscribed)
            {
                SteamCallbacks.Subscribe<SteamNetConnectionStatusChangedCallback_t>(OnConnectionStatusChanged);
                m_Subscribed = true;
            }
        }

        private void Unsubscribe()
        {
            if (m_Subscribed)
            {
                SteamCallbacks.Unsubscribe<SteamNetConnectionStatusChangedCallback_t>(OnConnectionStatusChanged);
                m_Subscribed = false;
            }
        }

        private void OnConnectionStatusChanged(SteamNetConnectionStatusChangedCallback_t data)
        {
            if (m_IsServer)
            {
                OnServerConnectionStatusChanged(data);
            }
            else if (data.m_hConn == m_ServerConnection)
            {
                OnClientConnectionStatusChanged(data);
            }
        }

        private void OnServerConnectionStatusChanged(SteamNetConnectionStatusChangedCallback_t data)
        {
            var info = data.m_info;
            if (info.m_hListenSocket != m_ListenSocket)
            {
                return; // Not one of ours.
            }

            var connection = data.m_hConn;
            ulong steamId = info.m_identityRemote.GetSteamID64();

            switch (info.m_eState)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                    if (steamId == 0 || m_ClientToConnection.ContainsKey(steamId))
                    {
                        SteamNetworkingSockets.CloseConnection(connection, 0, "Already connected", false);
                        return;
                    }
                    var accepted = SteamNetworkingSockets.AcceptConnection(connection);
                    if (accepted != EResult.k_EResultOK)
                    {
                        Debug.LogWarning($"[SteamTransport] Couldn't accept a connection from {steamId}: {accepted}.");
                        SteamNetworkingSockets.CloseConnection(connection, 0, "Not accepted", false);
                    }
                    break;

                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    // Joining the poll group now also moves any messages that arrived first, so Netcode
                    // always sees this client's Connect before its data.
                    SteamNetworkingSockets.SetConnectionPollGroup(connection, m_PollGroup);
                    m_ClientToConnection[steamId] = connection;
                    m_ConnectionToClient[connection] = steamId;
                    m_PendingEvents.Enqueue(new PendingEvent { Type = NetworkEvent.Connect, ClientId = steamId });
                    break;

                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    SteamNetworkingSockets.CloseConnection(connection, 0, null, false);
                    if (m_ConnectionToClient.TryGetValue(connection, out ulong clientId))
                    {
                        m_ConnectionToClient.Remove(connection);
                        m_ClientToConnection.Remove(clientId);
                        m_PendingEvents.Enqueue(new PendingEvent { Type = NetworkEvent.Disconnect, ClientId = clientId });
                    }
                    break;
            }
        }

        private void OnClientConnectionStatusChanged(SteamNetConnectionStatusChangedCallback_t data)
        {
            switch (data.m_info.m_eState)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    m_ServerConnected = true;
                    m_PendingEvents.Enqueue(new PendingEvent { Type = NetworkEvent.Connect, ClientId = ServerClientId });
                    break;

                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    if (data.m_info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally
                        || !m_ServerConnected)
                    {
                        Debug.LogWarning($"[SteamTransport] Connection to host ended: {data.m_info.m_szEndDebug} (reason {data.m_info.m_eEndReason}).");
                    }
                    SteamNetworkingSockets.CloseConnection(data.m_hConn, 0, null, false);
                    m_ServerConnection = HSteamNetConnection.Invalid;
                    m_ServerConnected = false;
                    m_PendingEvents.Enqueue(new PendingEvent { Type = NetworkEvent.Disconnect, ClientId = ServerClientId });
                    break;
            }
        }
    }
}
