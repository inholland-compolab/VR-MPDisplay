using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Meta.XR.MultiplayerBlocks.Shared;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace Meta.XR.MultiplayerBlocks.NGO
{
    public class DragonflyLANMatchmaking : MonoBehaviour,
        CustomMatchmaking.ICustomMatchmakingBehaviour
    {
        private const ushort Port = 7777;

        private string connectedRoomToken;

        public bool SupportsRoomPassword => false;

        public bool IsConnected =>
            NetworkManager.Singleton != null &&
            NetworkManager.Singleton.IsListening;

        public string ConnectedRoomToken =>
            IsConnected ? connectedRoomToken : null;

        public Task<CustomMatchmaking.RoomOperationResult> CreateRoom(
            CustomMatchmaking.RoomCreationOptions options)
        {
            try
            {
                NetworkManager manager = NetworkManager.Singleton;

                if (manager == null)
                    return Failure("NetworkManager was not found.");

                if (manager.IsListening)
                    return Failure("A network session is already running.");

                UnityTransport transport =
                    manager.GetComponent<UnityTransport>();

                if (transport == null)
                    return Failure(
                        "UnityTransport was not found on the NetworkManager."
                    );

                // The host listens on all network interfaces.
                // Discovery provides the correct address to joining clients.
                transport.SetConnectionData(
                    "127.0.0.1",
                    Port,
                    "0.0.0.0"
                );

                if (!manager.StartHost())
                    return Failure("Netcode failed to start the LAN host.");

                connectedRoomToken = "LAN";

                Debug.Log(
                    $"[Dragonfly LAN] Host started on port {Port}."
                );

                return Task.FromResult(
                    new CustomMatchmaking.RoomOperationResult
                    {
                        ErrorMessage = null,
                        RoomToken = connectedRoomToken,
                        RoomPassword = null
                    }
                );
            }
            catch (Exception exception)
            {
                return Failure(
                    $"Host error: {exception.Message}"
                );
            }
        }

        public Task<CustomMatchmaking.RoomOperationResult> JoinRoom(
            string roomToken,
            string roomPassword = null)
        {
            try
            {
                NetworkManager manager = NetworkManager.Singleton;

                if (manager == null)
                    return Failure("NetworkManager was not found.");

                if (manager.IsListening)
                    return Failure("A network session is already running.");

                if (!IPAddress.TryParse(roomToken, out IPAddress hostIP))
                    return Failure(
                        $"Invalid host IP address: {roomToken}"
                    );

                if (hostIP.AddressFamily != AddressFamily.InterNetwork)
                    return Failure("Only IPv4 addresses are supported.");

                UnityTransport transport =
                    manager.GetComponent<UnityTransport>();

                if (transport == null)
                    return Failure(
                        "UnityTransport was not found on the NetworkManager."
                    );

                transport.SetConnectionData(
                    hostIP.ToString(),
                    Port
                );

                if (!manager.StartClient())
                    return Failure("Netcode failed to start the LAN client.");

                connectedRoomToken = hostIP.ToString();

                Debug.Log(
                    $"[Dragonfly LAN] Connecting to {hostIP}:{Port}."
                );

                return Task.FromResult(
                    new CustomMatchmaking.RoomOperationResult
                    {
                        ErrorMessage = null,
                        RoomToken = connectedRoomToken,
                        RoomPassword = null
                    }
                );
            }
            catch (Exception exception)
            {
                return Failure(
                    $"Join error: {exception.Message}"
                );
            }
        }

        public Task<CustomMatchmaking.RoomOperationResult> JoinOpenRoom(
            string lobbyName)
        {
            return Failure(
                "Dragonfly uses automatic LAN discovery instead of open-room matchmaking."
            );
        }

        public void LeaveRoom()
        {
            NetworkManager manager = NetworkManager.Singleton;

            if (manager != null && manager.IsListening)
                manager.Shutdown();

            connectedRoomToken = null;

            Debug.Log("[Dragonfly LAN] Session stopped.");
        }

        private static Task<CustomMatchmaking.RoomOperationResult> Failure(
            string message)
        {
            Debug.LogError($"[Dragonfly LAN] {message}");

            return Task.FromResult(
                new CustomMatchmaking.RoomOperationResult
                {
                    ErrorMessage = message,
                    RoomToken = null,
                    RoomPassword = null
                }
            );
        }
    }
}