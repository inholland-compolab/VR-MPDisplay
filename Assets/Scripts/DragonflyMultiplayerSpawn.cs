
using System.Collections;
using UnityEngine;
using Unity.Netcode;

public class DragonflyMultiplayerSpawn : MonoBehaviour
{
    [Header("Connection")]
    [SerializeField] private float connectionTimeout = 30f;

    public bool HasSpawned { get; private set; }

    private IEnumerator Start()
    {
        float waitStarted = Time.realtimeSinceStartup;

        // Wait until NetworkManager exists.
        while (NetworkManager.Singleton == null)
        {
            if (Time.realtimeSinceStartup - waitStarted > connectionTimeout)
            {
                Debug.LogError(
                    "[Dragonfly Spawn] NetworkManager was not found.");
                yield break;
            }

            yield return null;
        }

        NetworkManager networkManager = NetworkManager.Singleton;

        // Wait until the Host or connected Client is ready.
        while (!networkManager.IsListening ||
               (!networkManager.IsHost &&
                !networkManager.IsConnectedClient))
        {
            if (Time.realtimeSinceStartup - waitStarted > connectionTimeout)
            {
                Debug.LogError(
                    "[Dragonfly Spawn] Timed out waiting for connection. " +
                    "IsListening: " + networkManager.IsListening +
                    ", IsHost: " + networkManager.IsHost +
                    ", IsConnectedClient: " + networkManager.IsConnectedClient);

                yield break;
            }

            yield return null;
        }

        // Do not move or rotate the Camera Rig.
        // Each headset keeps its own physical tracking position.
        HasSpawned = true;

        Debug.Log(
            "[Dragonfly Spawn] Network connected. " +
            "Camera Rig left in its tracked position. " +
            "Client ID: " + networkManager.LocalClientId);
    }
}
