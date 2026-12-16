
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using Unity.Netcode.Components;

public class DragonflyResetManager : NetworkBehaviour
{
    private class SavedPartState
    {
        public Transform part;
        public Vector3 localPosition;
        public Quaternion localRotation;
        public Vector3 localScale;
        public Vector3 worldPosition;
        public Quaternion worldRotation;
        public bool useWorldTransform;
        public Rigidbody rb;
        public NetworkObject networkObject;
        public NetworkTransform networkTransform;
    }

    private readonly List<SavedPartState> savedParts =
        new List<SavedPartState>();

    private SavedPartState aircraftState;
    private bool originalStateSaved;
    private bool resetInProgress;

    // Shared visual state of the reset button.
    public NetworkVariable<bool> ResetButtonPressed =
        new NetworkVariable<bool>(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

    private void Awake()
    {
        SaveOriginalState();
    }

    private void SaveOriginalState()
    {
        if (originalStateSaved)
            return;

        if (!CompareTag("DragonflyWholePlane"))
        {
            Debug.LogError(
                "Reset Manager must be attached to the DragonflyWholePlane object.",
                this);
            return;
        }

        aircraftState = CreateSavedState(transform, true);

        Debug.Log(
            "[RESET DEBUG] Original saved world Y: " +
            aircraftState.worldPosition.y, this);

        savedParts.Clear();

        Transform[] allTransforms =
            GetComponentsInChildren<Transform>(true);

        foreach (Transform part in allTransforms)
        {
            if (part == transform)
                continue;

            if (!part.CompareTag("DragonflyInteractable"))
                continue;

            savedParts.Add(CreateSavedState(part, false));
        }

        originalStateSaved = true;

        Debug.Log(
            "Reset Manager saved the aircraft and " +
            savedParts.Count + " components.", this);

        if (savedParts.Count != 12)
        {
            Debug.LogWarning(
                "Reset Manager expected 12 components but saved " +
                savedParts.Count + ". Check the DragonflyInteractable tags.",
                this);
        }
    }

    private SavedPartState CreateSavedState(
        Transform target, bool useWorldTransform)
    {
        return new SavedPartState
        {
            part = target,
            localPosition = target.localPosition,
            localRotation = target.localRotation,
            localScale = target.localScale,
            worldPosition = target.position,
            worldRotation = target.rotation,
            useWorldTransform = useWorldTransform,
            rb = target.GetComponent<Rigidbody>(),
            networkObject = target.GetComponent<NetworkObject>(),
            networkTransform = target.GetComponent<NetworkTransform>()
        };
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (IsServer)
        {
            ProtectAgainstOwnerDisconnect(aircraftState);

            foreach (SavedPartState state in savedParts)
                ProtectAgainstOwnerDisconnect(state);
        }
    }

    private void ProtectAgainstOwnerDisconnect(SavedPartState state)
    {
        if (state == null || state.networkObject == null)
            return;

        if (state.networkObject.IsSpawned)
            state.networkObject.DontDestroyWithOwner = true;
    }

    // Called by the button animation script.
    public void SetResetButtonPressed(bool pressed)
    {
        if (!IsSpawned)
        {
            Debug.LogWarning(
                "[BUTTON NETWORK] Reset Manager is not spawned.",
                this);
            return;
        }

        if (IsServer)
        {
            ResetButtonPressed.Value = pressed;
        }
        else
        {
            SetResetButtonPressedServerRpc(pressed);
        }
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void SetResetButtonPressedServerRpc(bool pressed)
    {
        if (!IsServer)
            return;

        ResetButtonPressed.Value = pressed;
    }

    public void ResetAircraft()
    {
        if (!originalStateSaved)
        {
            Debug.LogError(
                "Reset failed: original aircraft state was not saved.",
                this);
            return;
        }

        if (resetInProgress)
            return;

        NetworkManager network = NetworkManager.Singleton;

        if (network == null || !network.IsListening)
        {
            ApplyLocalReset();
            return;
        }

        if (!IsSpawned)
        {
            Debug.LogError(
                "Reset failed: Reset Manager is not network spawned.",
                this);
            return;
        }

        if (IsServer)
            PerformNetworkReset();
        else
            RequestResetServerRpc();
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestResetServerRpc()
    {
        if (!IsServer)
            return;

        PerformNetworkReset();
    }

    private void PerformNetworkReset()
    {
        if (!IsServer || resetInProgress)
            return;

        resetInProgress = true;

        LogRendererBounds("BEFORE RESET");

        ResetNetworkedState(aircraftState);

        foreach (SavedPartState state in savedParts)
            ResetNetworkedState(state);

        Physics.SyncTransforms();

        LogRendererBounds("IMMEDIATELY AFTER RESET");

        StartCoroutine(CheckPositionAfterReset());

        resetInProgress = false;

        Debug.Log(
            "Network reset completed. Components restored: " +
            savedParts.Count, this);
    }

    private void ResetNetworkedState(SavedPartState state)
    {
        if (state == null || state.part == null)
            return;

        NetworkObject netObject = state.networkObject;

        if (netObject != null && netObject.IsSpawned)
        {
            if (netObject.OwnerClientId != NetworkManager.ServerClientId)
                netObject.ChangeOwnership(NetworkManager.ServerClientId);
        }

        RestoreTransform(state);

        if (netObject != null && netObject.IsSpawned)
        {
            if (state.networkTransform != null)
            {
                if (state.useWorldTransform)
                {
                    // Aircraft root: NetworkTransform uses world space.
                    state.networkTransform.Teleport(
                        state.part.position,
                        state.part.rotation,
                        state.part.localScale);
                }
                else
                {
                    // Individual components: NetworkTransform uses local space.
                    state.networkTransform.Teleport(
                        state.part.localPosition,
                        state.part.localRotation,
                        state.part.localScale);
                }
            }
            else
            {
                Debug.LogWarning(
                    "No NetworkTransform found on " +
                    state.part.name +
                    ". Its reset may not replicate to other players.",
                    state.part);
            }
        }
    }

    private void ApplyLocalReset()
    {
        LogRendererBounds("BEFORE LOCAL RESET");

        RestoreTransform(aircraftState);

        foreach (SavedPartState state in savedParts)
            RestoreTransform(state);

        Physics.SyncTransforms();

        LogRendererBounds("IMMEDIATELY AFTER LOCAL RESET");

        StartCoroutine(CheckPositionAfterReset());

        Debug.Log(
            "Local reset completed. Components restored: " +
            savedParts.Count, this);
    }

    private void RestoreTransform(SavedPartState state)
    {
        if (state == null || state.part == null)
            return;

        if (state == aircraftState)
        {
            Debug.Log(
                "[RESET DEBUG] Saved Y: " +
                state.worldPosition.y +
                " | Current Y before reset: " +
                state.part.position.y, this);
        }

        StopRigidbody(state.rb);

        if (state.useWorldTransform)
        {
            state.part.SetPositionAndRotation(
                state.worldPosition,
                state.worldRotation);
        }
        else
        {
            state.part.localPosition = state.localPosition;
            state.part.localRotation = state.localRotation;
        }

        state.part.localScale = state.localScale;

        if (state == aircraftState)
        {
            Debug.Log(
                "[RESET DEBUG] World Y after reset: " +
                state.part.position.y, this);

            Debug.Log(
                "[RESET DEBUG] Transform Y: " +
                transform.position.y +
                " | Rigidbody Y: " +
                (state.rb != null
                    ? state.rb.position.y.ToString()
                    : "No Rigidbody"), this);
        }
    }

    private void LogRendererBounds(string stage)
    {
        Renderer[] renderers =
            GetComponentsInChildren<Renderer>(true);

        bool foundRenderer = false;
        Bounds combinedBounds = new Bounds();

        foreach (Renderer renderer in renderers)
        {
            if (renderer == null || !renderer.enabled ||
                !renderer.gameObject.activeInHierarchy)
                continue;

            if (!foundRenderer)
            {
                combinedBounds = renderer.bounds;
                foundRenderer = true;
            }
            else
            {
                combinedBounds.Encapsulate(renderer.bounds);
            }
        }

        if (!foundRenderer)
        {
            Debug.LogWarning(
                "[RENDERER DEBUG] " + stage +
                " | No active renderers found.", this);
            return;
        }

        Debug.Log(
            "[RENDERER DEBUG] " + stage +
            " | Center Y: " + combinedBounds.center.y +
            " | Bottom Y: " + combinedBounds.min.y +
            " | Top Y: " + combinedBounds.max.y +
            " | Height: " + combinedBounds.size.y,
            this);
    }

    private IEnumerator CheckPositionAfterReset()
    {
        for (int i = 1; i <= 10; i++)
        {
            yield return new WaitForSeconds(0.1f);

            Rigidbody body = GetComponent<Rigidbody>();

            LogRendererBounds("DELAYED CHECK " + i);

            Debug.Log(
                "[RESET DELAYED DEBUG] Check " + i +
                " | Transform Y: " + transform.position.y +
                " | Rigidbody Y: " +
                (body != null
                    ? body.position.y.ToString()
                    : "No Rigidbody"),
                this);
        }
    }

    private static void StopRigidbody(Rigidbody body)
    {
        if (body == null || body.isKinematic)
            return;

        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
    }

    [ContextMenu("Reset Aircraft")]
    private void ResetAircraftFromContextMenu()
    {
        ResetAircraft();
    }
}
