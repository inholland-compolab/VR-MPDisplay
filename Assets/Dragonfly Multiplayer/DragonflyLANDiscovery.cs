using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Meta.XR.MultiplayerBlocks.NGO;
using Meta.XR.MultiplayerBlocks.Shared;
using Unity.Netcode;
using UnityEngine;

public class DragonflyLANDiscovery : MonoBehaviour
{
    private const int DiscoveryPort = 7778;
    private const string MessagePrefix = "DRAGONFLY_LAN_V2";

    private const float BroadcastInterval = 0.5f;
    private const float InitialElectionWait = 2.5f;
    private const float PeerTimeout = 5f;
    private const float ConnectionTimeout = 12f;
    private const float RetryDelay = 2f;
    private const float OwnershipScanInterval = 0.5f;
    private const float ShutdownTimeout = 5f;

    private DragonflyLANMatchmaking lanMatchmaking;
    private CustomMatchmaking customMatchmaking;

    private UdpClient listener;
    private UdpClient broadcaster;
    private Thread receiveThread;

    private volatile bool isRunning;

    private readonly ConcurrentQueue<DiscoveryPacket> incomingPackets =
        new ConcurrentQueue<DiscoveryPacket>();

    private readonly Dictionary<string, PeerInfo> peers =
        new Dictionary<string, PeerInfo>();

    private readonly Dictionary<string, PeerInfo> hosts =
        new Dictionary<string, PeerInfo>();

    private readonly Dictionary<string, float> failedHosts =
        new Dictionary<string, float>();

    private readonly Dictionary<TransferOwnershipOnSelect, bool>
        ownershipComponents =
            new Dictionary<TransferOwnershipOnSelect, bool>();

    private string deviceID;

    private bool isJoining;
    private bool isStartingHost;
    private bool isResolvingHostConflict;
    private bool sessionDecisionMade;
    private bool wasConnected;
    private bool ownershipEnabled;

    private float nextBroadcastTime;
    private float nextElectionTime;
    private float joinStartedTime;
    private float nextOwnershipScanTime;

    private struct DiscoveryPacket
    {
        public string type;
        public string id;
        public string ip;

        public DiscoveryPacket(string type, string id, string ip)
        {
            this.type = type;
            this.id = id;
            this.ip = ip;
        }
    }

    private class PeerInfo
    {
        public string ip;
        public float lastSeen;
    }

    private void Awake()
    {
        lanMatchmaking = GetComponent<DragonflyLANMatchmaking>();
        customMatchmaking = GetComponent<CustomMatchmaking>();

        if (lanMatchmaking == null)
        {
            Debug.LogError(
                "[Dragonfly Discovery] DragonflyLANMatchmaking was not found."
            );

            enabled = false;
            return;
        }

        if (customMatchmaking == null)
        {
            Debug.LogError(
                "[Dragonfly Discovery] Meta CustomMatchmaking component was not found on this GameObject."
            );

            enabled = false;
            return;
        }

        deviceID = GetDeviceID();

        nextElectionTime =
            Time.realtimeSinceStartup + InitialElectionWait;

        ownershipEnabled = false;

        ScanOwnershipComponents();

        StartListening();

        Debug.Log(
            $"[Dragonfly Discovery] Started. Device ID: {deviceID}"
        );

        Debug.Log(
            "[Dragonfly Ownership] Transfer disabled. Waiting for network connection."
        );
    }

    private string GetDeviceID()
    {
        if (Application.isEditor)
            return Guid.NewGuid().ToString("N");

        const string key = "DragonflyLANDeviceID";

        string id = PlayerPrefs.GetString(key, "");

        if (string.IsNullOrEmpty(id))
        {
            id = Guid.NewGuid().ToString("N");

            PlayerPrefs.SetString(key, id);
            PlayerPrefs.Save();
        }

        return id;
    }

    private void Update()
    {
        if (Time.unscaledTime >= nextOwnershipScanTime)
        {
            ScanOwnershipComponents();

            nextOwnershipScanTime =
                Time.unscaledTime + OwnershipScanInterval;
        }

        UpdateOwnershipState();

        ProcessIncomingPackets();

        if (!isRunning)
            return;

        NetworkManager manager = NetworkManager.Singleton;

        if (manager == null)
            return;

        // HOST: announce the session and check for another host.
        if (manager.IsHost)
        {
            sessionDecisionMade = true;
            isStartingHost = false;
            isJoining = false;
            wasConnected = true;

            RemoveInactivePeers();

            if (Time.realtimeSinceStartup >= nextBroadcastTime)
            {
                SendDiscoveryMessage("HOST");

                nextBroadcastTime =
                    Time.realtimeSinceStartup + BroadcastInterval;
            }

            CheckForCompetingHost();

            return;
        }

        // CLIENT: the connection is established.
        if (manager.IsConnectedClient)
        {
            sessionDecisionMade = true;
            isJoining = false;
            wasConnected = true;

            return;
        }

        // A previously connected client has disconnected.
        if (wasConnected && !manager.IsConnectedClient)
        {
            Debug.LogWarning(
                "[Dragonfly Discovery] Connection lost. Returning to discovery."
            );

            wasConnected = false;
            sessionDecisionMade = false;
            isJoining = false;

            if (manager.IsListening)
                manager.Shutdown();

            nextElectionTime =
                Time.realtimeSinceStartup + RetryDelay;
        }

        // A join attempt has taken too long.
        if (isJoining &&
            Time.realtimeSinceStartup - joinStartedTime >
            ConnectionTimeout)
        {
            Debug.LogWarning(
                "[Dragonfly Discovery] Connection timed out. Retrying discovery."
            );

            if (manager.IsListening)
                manager.Shutdown();

            isJoining = false;
            sessionDecisionMade = false;

            nextElectionTime =
                Time.realtimeSinceStartup + RetryDelay;
        }

        // Do not start another operation while one is in progress.
        if (manager.IsListening ||
            isJoining ||
            isStartingHost ||
            isResolvingHostConflict ||
            sessionDecisionMade)
        {
            return;
        }

        // Keep announcing that this headset is present.
        if (Time.realtimeSinceStartup >= nextBroadcastTime)
        {
            SendDiscoveryMessage("HELLO");

            nextBroadcastTime =
                Time.realtimeSinceStartup + BroadcastInterval;
        }

        // If a host already exists, join it.
        if (TryJoinAvailableHost())
            return;

        // No host has been discovered. The first headset to
        // complete this waiting period starts the host.
        if (Time.realtimeSinceStartup < nextElectionTime)
            return;

        nextElectionTime =
            Time.realtimeSinceStartup + RetryDelay;

        RemoveInactivePeers();

        Debug.Log(
            "[Dragonfly Discovery] No active host found. This headset will start the host session."
        );

        StartHosting();
    }

    private void CheckForCompetingHost()
    {
        if (isResolvingHostConflict || !NetworkManager.Singleton.IsHost)
            return;

        string preferredHostID = null;
        PeerInfo preferredHost = null;

        foreach (KeyValuePair<string, PeerInfo> host in hosts)
        {
            // Only a host with a lower ID can take over.
            // This comparison is used ONLY after both devices
            // have already started hosting.
            if (string.CompareOrdinal(host.Key, deviceID) >= 0)
                continue;

            if (preferredHostID == null ||
                string.CompareOrdinal(host.Key, preferredHostID) < 0)
            {
                preferredHostID = host.Key;
                preferredHost = host.Value;
            }
        }

        if (preferredHost == null)
            return;

        Debug.LogWarning(
            $"[Dragonfly Discovery] Competing host detected. " +
            $"This headset ({deviceID}) will step down for host " +
            $"{preferredHostID} at {preferredHost.ip}."
        );

        StepDownAndJoin(preferredHostID, preferredHost.ip);
    }

    private async void StepDownAndJoin(string hostID, string hostIP)
    {
        if (isResolvingHostConflict)
            return;

        NetworkManager manager = NetworkManager.Singleton;

        if (manager == null || !manager.IsHost)
            return;

        isResolvingHostConflict = true;
        sessionDecisionMade = false;
        wasConnected = false;
        isStartingHost = false;

        try
        {
            Debug.Log(
                "[Dragonfly Discovery] Shutting down this host session before joining the other host."
            );

            manager.Shutdown();

            float shutdownStart = Time.realtimeSinceStartup;

            // Wait until Netcode has actually stopped listening.
            while (manager != null &&
                   manager.IsListening &&
                   Time.realtimeSinceStartup - shutdownStart <
                   ShutdownTimeout)
            {
                await Task.Delay(50);
            }

            if (manager == null)
            {
                Debug.LogError(
                    "[Dragonfly Discovery] NetworkManager disappeared during host conflict recovery."
                );

                isResolvingHostConflict = false;
                return;
            }

            if (manager.IsListening)
            {
                Debug.LogError(
                    "[Dragonfly Discovery] Host shutdown timed out. Cannot safely join the other host."
                );

                isResolvingHostConflict = false;
                return;
            }

            Debug.Log(
                $"[Dragonfly Discovery] Previous host stopped. Joining host {hostID} at {hostIP}."
            );

            isJoining = true;
            joinStartedTime = Time.realtimeSinceStartup;

            var result = await customMatchmaking.JoinRoom(
                hostIP,
                null
            );

            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                Debug.LogError(
                    $"[Dragonfly Discovery] Conflict recovery join failed: {result.ErrorMessage}"
                );

                failedHosts[hostID] = Time.realtimeSinceStartup;
                isJoining = false;
                isResolvingHostConflict = false;

                nextElectionTime =
                    Time.realtimeSinceStartup + RetryDelay;

                return;
            }

            Debug.Log(
                "[Dragonfly Discovery] Conflict recovery join started."
            );

            // isJoining remains true until Netcode confirms connection.
            isResolvingHostConflict = false;
        }
        catch (Exception exception)
        {
            Debug.LogError(
                $"[Dragonfly Discovery] Host conflict recovery error: {exception}"
            );

            isJoining = false;
            isResolvingHostConflict = false;

            nextElectionTime =
                Time.realtimeSinceStartup + RetryDelay;
        }
    }

    private void ScanOwnershipComponents()
    {
        TransferOwnershipOnSelect[] foundComponents =
            FindObjectsByType<TransferOwnershipOnSelect>(
                FindObjectsInactive.Include
            );

        foreach (TransferOwnershipOnSelect component in foundComponents)
        {
            if (component == null ||
                !component.gameObject.scene.IsValid())
            {
                continue;
            }

            if (!ownershipComponents.ContainsKey(component))
            {
                bool originallyEnabled = component.enabled;

                ownershipComponents.Add(
                    component,
                    originallyEnabled
                );

                component.enabled =
                    originallyEnabled && ownershipEnabled;

                Debug.Log(
                    $"[Dragonfly Ownership] Found component on '{component.gameObject.name}'. Enabled: {component.enabled}",
                    component.gameObject
                );
            }
        }
    }

    private void UpdateOwnershipState()
    {
        NetworkManager manager = NetworkManager.Singleton;

        bool shouldEnable =
            manager != null &&
            manager.IsListening &&
            (manager.IsHost || manager.IsConnectedClient);

        if (shouldEnable == ownershipEnabled)
            return;

        ownershipEnabled = shouldEnable;

        foreach (KeyValuePair<TransferOwnershipOnSelect, bool> entry
                 in ownershipComponents)
        {
            TransferOwnershipOnSelect component = entry.Key;

            if (component != null)
            {
                component.enabled =
                    entry.Value && ownershipEnabled;
            }
        }

        Debug.Log(
            ownershipEnabled
                ? "[Dragonfly Ownership] Transfer enabled. Network session is ready."
                : "[Dragonfly Ownership] Transfer disabled. Waiting for network connection."
        );
    }

    private void StartListening()
    {
        try
        {
            listener = new UdpClient();

            listener.Client.SetSocketOption(
                SocketOptionLevel.Socket,
                SocketOptionName.ReuseAddress,
                true
            );

            listener.Client.Bind(
                new IPEndPoint(IPAddress.Any, DiscoveryPort)
            );

            isRunning = true;

            receiveThread = new Thread(ReceiveBroadcasts);
            receiveThread.IsBackground = true;
            receiveThread.Start();

            broadcaster = new UdpClient();
            broadcaster.EnableBroadcast = true;

            Debug.Log(
                $"[Dragonfly Discovery] Listening on UDP port {DiscoveryPort}."
            );
        }
        catch (Exception exception)
        {
            isRunning = false;

            Debug.LogError(
                $"[Dragonfly Discovery] Could not start listener: {exception}"
            );
        }
    }

    private void ReceiveBroadcasts()
    {
        IPEndPoint remoteEndpoint =
            new IPEndPoint(IPAddress.Any, 0);

        while (isRunning)
        {
            try
            {
                byte[] data = listener.Receive(ref remoteEndpoint);

                string message = Encoding.UTF8.GetString(data);

                string[] parts = message.Split('|');

                if (parts.Length != 3)
                    continue;

                if (parts[0] != MessagePrefix)
                    continue;

                string type = parts[1];
                string remoteID = parts[2];
                string remoteIP = remoteEndpoint.Address.ToString();

                if (remoteID == deviceID)
                    continue;

                if (IPAddress.IsLoopback(remoteEndpoint.Address))
                    continue;

                if (type != "HELLO" && type != "HOST")
                    continue;

                incomingPackets.Enqueue(
                    new DiscoveryPacket(type, remoteID, remoteIP)
                );
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (!isRunning)
                    break;
            }
            catch (Exception exception)
            {
                if (isRunning)
                {
                    Debug.LogWarning(
                        $"[Dragonfly Discovery] Receive warning: {exception.Message}"
                    );
                }
            }
        }
    }

    private void ProcessIncomingPackets()
    {
        while (incomingPackets.TryDequeue(out DiscoveryPacket packet))
        {
            PeerInfo info = new PeerInfo
            {
                ip = packet.ip,
                lastSeen = Time.realtimeSinceStartup
            };

            if (packet.type == "HELLO")
            {
                bool isNewPeer = !peers.ContainsKey(packet.id);

                peers[packet.id] = info;

                if (isNewPeer)
                {
                    Debug.Log(
                        $"[Dragonfly Discovery] Detected another headset: {packet.id} at {packet.ip}."
                    );
                }
            }
            else if (packet.type == "HOST")
            {
                bool isNewHost = !hosts.ContainsKey(packet.id);

                bool ipChanged =
                    !isNewHost &&
                    hosts[packet.id].ip != packet.ip;

                hosts[packet.id] = info;

                if (isNewHost || ipChanged)
                {
                    Debug.Log(
                        $"[Dragonfly Discovery] Detected active host {packet.id} at {packet.ip}."
                    );
                }
            }
        }
    }

    private void RemoveInactivePeers()
    {
        float now = Time.realtimeSinceStartup;

        List<string> removePeers = new List<string>();

        foreach (KeyValuePair<string, PeerInfo> peer in peers)
        {
            if (now - peer.Value.lastSeen > PeerTimeout)
                removePeers.Add(peer.Key);
        }

        foreach (string id in removePeers)
            peers.Remove(id);

        List<string> removeHosts = new List<string>();

        foreach (KeyValuePair<string, PeerInfo> host in hosts)
        {
            if (now - host.Value.lastSeen > PeerTimeout)
                removeHosts.Add(host.Key);
        }

        foreach (string id in removeHosts)
            hosts.Remove(id);

        List<string> removeFailed = new List<string>();

        foreach (KeyValuePair<string, float> failed in failedHosts)
        {
            if (now - failed.Value > ConnectionTimeout)
                removeFailed.Add(failed.Key);
        }

        foreach (string id in removeFailed)
            failedHosts.Remove(id);
    }

    private bool TryJoinAvailableHost()
    {
        RemoveInactivePeers();

        string selectedID = null;
        PeerInfo selectedHost = null;

        foreach (KeyValuePair<string, PeerInfo> host in hosts)
        {
            if (failedHosts.ContainsKey(host.Key))
                continue;

            if (selectedID == null ||
                string.CompareOrdinal(host.Key, selectedID) < 0)
            {
                selectedID = host.Key;
                selectedHost = host.Value;
            }
        }

        if (selectedHost == null)
            return false;

        JoinHost(selectedID, selectedHost.ip);

        return true;
    }

    private void SendDiscoveryMessage(string type)
    {
        if (broadcaster == null)
            return;

        try
        {
            string message =
                $"{MessagePrefix}|{type}|{deviceID}";

            byte[] data = Encoding.UTF8.GetBytes(message);

            broadcaster.Send(
                data,
                data.Length,
                new IPEndPoint(IPAddress.Broadcast, DiscoveryPort)
            );
        }
        catch (Exception exception)
        {
            Debug.LogWarning(
                $"[Dragonfly Discovery] Broadcast warning: {exception.Message}"
            );
        }
    }

    private async void StartHosting()
    {
        if (isStartingHost ||
            isJoining ||
            isResolvingHostConflict ||
            sessionDecisionMade)
        {
            return;
        }

        isStartingHost = true;

        Debug.Log(
            "[Dragonfly Discovery] No existing host found. Starting this headset as host."
        );

        try
        {
            var result = await customMatchmaking.CreateRoom(
                new CustomMatchmaking.RoomCreationOptions()
            );

            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                Debug.LogError(
                    $"[Dragonfly Discovery] Host creation failed: {result.ErrorMessage}"
                );

                isStartingHost = false;

                nextElectionTime =
                    Time.realtimeSinceStartup + RetryDelay;

                return;
            }

            NetworkManager manager = NetworkManager.Singleton;

            if (manager == null || !manager.IsHost)
            {
                Debug.LogError(
                    "[Dragonfly Discovery] Host creation did not produce an active Netcode host."
                );

                isStartingHost = false;

                nextElectionTime =
                    Time.realtimeSinceStartup + RetryDelay;

                return;
            }

            sessionDecisionMade = true;
            wasConnected = true;
            isStartingHost = false;

            UpdateOwnershipState();

            // Announce immediately instead of waiting for the next interval.
            SendDiscoveryMessage("HOST");

            nextBroadcastTime =
                Time.realtimeSinceStartup + BroadcastInterval;

            Debug.Log(
                "[Dragonfly Discovery] Host is ready. Waiting for other headsets."
            );
        }
        catch (Exception exception)
        {
            Debug.LogError(
                $"[Dragonfly Discovery] Host startup error: {exception}"
            );

            isStartingHost = false;

            nextElectionTime =
                Time.realtimeSinceStartup + RetryDelay;
        }
    }

    private async void JoinHost(string hostID, string hostIP)
    {
        if (isJoining ||
            isStartingHost ||
            isResolvingHostConflict ||
            sessionDecisionMade)
        {
            return;
        }

        isJoining = true;
        joinStartedTime = Time.realtimeSinceStartup;

        Debug.Log(
            $"[Dragonfly Discovery] Joining existing host {hostID} at {hostIP}."
        );

        try
        {
            var result = await customMatchmaking.JoinRoom(
                hostIP,
                null
            );

            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                Debug.LogError(
                    $"[Dragonfly Discovery] Join failed: {result.ErrorMessage}"
                );

                failedHosts[hostID] = Time.realtimeSinceStartup;
                isJoining = false;

                nextElectionTime =
                    Time.realtimeSinceStartup + RetryDelay;

                return;
            }

            Debug.Log(
                "[Dragonfly Discovery] Connection attempt started. Waiting for Netcode connection."
            );
        }
        catch (Exception exception)
        {
            Debug.LogError(
                $"[Dragonfly Discovery] Join error: {exception}"
            );

            failedHosts[hostID] = Time.realtimeSinceStartup;
            isJoining = false;

            nextElectionTime =
                Time.realtimeSinceStartup + RetryDelay;
        }
    }

    private void OnDestroy()
    {
        isRunning = false;

        try
        {
            listener?.Close();
            broadcaster?.Close();

            if (receiveThread != null && receiveThread.IsAlive)
                receiveThread.Join(500);
        }
        catch (Exception exception)
        {
            Debug.LogWarning(
                $"[Dragonfly Discovery] Shutdown warning: {exception.Message}"
            );
        }
    }
}