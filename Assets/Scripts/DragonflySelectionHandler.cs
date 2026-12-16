
using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using Oculus.Interaction;

public class DragonflySelectionHandler : NetworkBehaviour
{
    private static readonly Color WholePlaneSelectedColor =
        new Color(1f, 0.45f, 0f);

    private static readonly Color PartSelectedColor = Color.cyan;

    private const float HighlightStrength = 0.45f;

    public event Action<bool> SelectionChanged;

    public bool IsSelected => isHighlighted;

    private class MaterialState
    {
        public Material material;
        public string colorProperty;
        public Color originalColor;
    }

    private class RendererState
    {
        public Renderer renderer;

        public readonly List<MaterialState> materials =
            new List<MaterialState>();
    }

    private readonly List<RendererState> rendererStates =
        new List<RendererState>();

    private readonly NetworkList<ulong> selectingClients =
        new NetworkList<ulong>();

    private static readonly HashSet<DragonflySelectionHandler> AllHandlers =
        new HashSet<DragonflySelectionHandler>();

    private static readonly HashSet<DragonflySelectionHandler>
        SelectedIndividualParts =
            new HashSet<DragonflySelectionHandler>();

    private Grabbable grabbable;

    private bool isWholePlane;
    private bool isHighlighted;
    private bool isSubscribed;

    private int localSelectionCount;

    private void Awake()
    {
        grabbable = GetComponent<Grabbable>();
        isWholePlane = CompareTag("DragonflyWholePlane");

        CacheMaterials();
    }

    private void OnEnable()
    {
        AllHandlers.Add(this);

        if (grabbable == null)
            grabbable = GetComponent<Grabbable>();

        SubscribeToGrabbable();
        RefreshVisualState();
    }

    private void OnDisable()
    {
        UnsubscribeFromGrabbable();

        if (localSelectionCount > 0)
        {
            ReleaseLocalSelection();
            localSelectionCount = 0;
        }

        if (isHighlighted)
        {
            isHighlighted = false;
            SelectedIndividualParts.Remove(this);
            SelectionChanged?.Invoke(false);
        }

        AllHandlers.Remove(this);
        SelectedIndividualParts.Remove(this);

        RestoreOwnMaterials();
        RefreshAllVisuals();
    }

    public override void OnDestroy()
    {
        AllHandlers.Remove(this);
        SelectedIndividualParts.Remove(this);
        RefreshAllVisuals();

        base.OnDestroy();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        selectingClients.OnListChanged +=
            HandleSelectionListChanged;

        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback +=
                HandleClientDisconnected;
        }

        SubscribeToGrabbable();
        RefreshVisualState();
    }

    public override void OnNetworkDespawn()
    {
        selectingClients.OnListChanged -=
            HandleSelectionListChanged;

        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback -=
                HandleClientDisconnected;

            selectingClients.Clear();
        }

        localSelectionCount = 0;
        SetVisualHighlight(false);

        base.OnNetworkDespawn();
    }

    private void SubscribeToGrabbable()
    {
        if (grabbable == null || isSubscribed)
            return;

        grabbable.WhenPointerEventRaised += HandlePointerEvent;
        isSubscribed = true;
    }

    private void UnsubscribeFromGrabbable()
    {
        if (grabbable == null || !isSubscribed)
            return;

        grabbable.WhenPointerEventRaised -= HandlePointerEvent;
        isSubscribed = false;
    }

    private void CacheMaterials()
    {
        rendererStates.Clear();

        Renderer[] renderers =
            GetComponentsInChildren<Renderer>(true);

        foreach (Renderer renderer in renderers)
        {
            if (renderer == null)
                continue;

            RendererState rendererState = new RendererState
            {
                renderer = renderer
            };

            Material[] materials = renderer.materials;

            foreach (Material material in materials)
            {
                if (material == null)
                    continue;

                string property = null;

                if (material.HasProperty("_BaseColor"))
                    property = "_BaseColor";
                else if (material.HasProperty("_Color"))
                    property = "_Color";

                if (property == null)
                    continue;

                rendererState.materials.Add(new MaterialState
                {
                    material = material,
                    colorProperty = property,
                    originalColor = material.GetColor(property)
                });
            }

            rendererStates.Add(rendererState);
        }
    }

    private void HandlePointerEvent(PointerEvent pointerEvent)
    {
        if (pointerEvent.Type == PointerEventType.Select)
        {
            localSelectionCount++;

            if (localSelectionCount == 1)
                RequestSelection(true);
        }
        else if (pointerEvent.Type == PointerEventType.Unselect)
        {
            if (localSelectionCount <= 0)
                return;

            localSelectionCount--;

            if (localSelectionCount == 0)
                RequestSelection(false);
        }
    }

    private void RequestSelection(bool selected)
    {
        RefreshVisualState();

        if (!IsSpawned ||
            NetworkManager.Singleton == null ||
            !NetworkManager.Singleton.IsListening)
        {
            return;
        }

        if (IsServer)
        {
            UpdateSelection(
                NetworkManager.Singleton.LocalClientId,
                selected);
        }
        else
        {
            SetSelectionServerRpc(selected);
        }
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void SetSelectionServerRpc(
        bool selected,
        RpcParams rpcParams = default)
    {
        ulong senderId = rpcParams.Receive.SenderClientId;
        UpdateSelection(senderId, selected);
    }

    private void UpdateSelection(ulong clientId, bool selected)
    {
        bool alreadySelected = false;

        for (int i = 0; i < selectingClients.Count; i++)
        {
            if (selectingClients[i] == clientId)
            {
                alreadySelected = true;
                break;
            }
        }

        if (selected && !alreadySelected)
            selectingClients.Add(clientId);
        else if (!selected && alreadySelected)
            selectingClients.Remove(clientId);

        RefreshVisualState();
    }

    private void ReleaseLocalSelection()
    {
        if (!IsSpawned ||
            NetworkManager.Singleton == null ||
            !NetworkManager.Singleton.IsListening)
        {
            return;
        }

        if (IsServer)
        {
            UpdateSelection(
                NetworkManager.Singleton.LocalClientId,
                false);
        }
        else
        {
            SetSelectionServerRpc(false);
        }
    }

    private void HandleSelectionListChanged(
        NetworkListEvent<ulong> changeEvent)
    {
        RefreshVisualState();
    }

    private void HandleClientDisconnected(ulong clientId)
    {
        if (!IsServer)
            return;

        for (int i = selectingClients.Count - 1; i >= 0; i--)
        {
            if (selectingClients[i] == clientId)
                selectingClients.RemoveAt(i);
        }

        RefreshVisualState();
    }

    private void RefreshVisualState()
    {
        bool shouldHighlight =
            localSelectionCount > 0 ||
            selectingClients.Count > 0;

        SetVisualHighlight(shouldHighlight);
    }

    private void SetVisualHighlight(bool highlighted)
    {
        if (isHighlighted == highlighted)
            return;

        isHighlighted = highlighted;

        if (!isWholePlane)
        {
            if (highlighted)
                SelectedIndividualParts.Add(this);
            else
                SelectedIndividualParts.Remove(this);
        }

        RefreshAllVisuals();

        SelectionChanged?.Invoke(highlighted);
    }

    private static void RefreshAllVisuals()
    {
        AllHandlers.RemoveWhere(handler => handler == null);
        SelectedIndividualParts.RemoveWhere(handler => handler == null);

        foreach (DragonflySelectionHandler handler in AllHandlers)
        {
            if (handler != null && handler.isActiveAndEnabled)
                handler.ApplyCurrentColors();
        }
    }

    private void ApplyCurrentColors()
    {
        if (isWholePlane)
        {
            foreach (RendererState state in rendererStates)
            {
                if (state.renderer == null)
                    continue;

                if (BelongsToSelectedIndividualPart(state.renderer))
                    continue;

                if (isHighlighted)
                    ApplyBlendedColor(state, WholePlaneSelectedColor);
                else
                    RestoreColor(state);
            }

            return;
        }

        bool wholePlaneSelected = IsWholePlaneSelected();

        if (isHighlighted)
            ApplyColorToAllOwnRenderers(PartSelectedColor);
        else if (wholePlaneSelected)
            ApplyBlendedColorToAllOwnRenderers(WholePlaneSelectedColor);
        else
            RestoreAllOwnRenderers();
    }

    private bool BelongsToSelectedIndividualPart(Renderer renderer)
    {
        foreach (DragonflySelectionHandler part in SelectedIndividualParts)
        {
            if (part == null || part == this)
                continue;

            Transform rendererTransform = renderer.transform;
            Transform partTransform = part.transform;

            if (rendererTransform == partTransform ||
                rendererTransform.IsChildOf(partTransform))
                return true;
        }

        return false;
    }

    private bool IsWholePlaneSelected()
    {
        foreach (DragonflySelectionHandler handler in AllHandlers)
        {
            if (handler != null &&
                handler.isWholePlane &&
                handler.isHighlighted)
                return true;
        }

        return false;
    }

    private void ApplyColorToAllOwnRenderers(Color color)
    {
        foreach (RendererState state in rendererStates)
            ApplyBlendedColor(state, color);
    }

    private void ApplyBlendedColorToAllOwnRenderers(Color color)
    {
        foreach (RendererState state in rendererStates)
            ApplyBlendedColor(state, color);
    }

    private static void ApplyBlendedColor(
        RendererState state,
        Color highlightColor)
    {
        if (state == null || state.renderer == null)
            return;

        foreach (MaterialState materialState in state.materials)
        {
            if (materialState.material == null)
                continue;

            Color blendedColor = Color.Lerp(
                materialState.originalColor,
                highlightColor,
                HighlightStrength);

            materialState.material.SetColor(
                materialState.colorProperty,
                blendedColor);
        }
    }

    private static void RestoreColor(RendererState state)
    {
        if (state == null || state.renderer == null)
            return;

        foreach (MaterialState materialState in state.materials)
        {
            if (materialState.material == null)
                continue;

            materialState.material.SetColor(
                materialState.colorProperty,
                materialState.originalColor);
        }
    }

    private void RestoreAllOwnRenderers()
    {
        foreach (RendererState state in rendererStates)
            RestoreColor(state);
    }

    private void RestoreOwnMaterials()
    {
        RestoreAllOwnRenderers();
    }
}
