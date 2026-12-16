
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using UnityEngine.Rendering;

[DisallowMultipleComponent]
public class DragonflyPartReattachment : MonoBehaviour
{
    [Header("Snap Settings")]
    [SerializeField] private float snapDistance = 0.20f;
    [SerializeField] private float ownershipWaitTime = 2f;

    [Header("Ghost Appearance")]
    [SerializeField]
    private Color ghostColor =
        new Color(0.42f, 0.44f, 0.47f, 0.15f);

    [SerializeField] private float outlineWidth = 0.005f;

    private const string SurfaceShaderName =
        "Dragonfly/GhostSurfaceURP";

    private const string OutlineShaderName =
        "Dragonfly/GhostOutlineURP";

    private static readonly Color OutsideSnapColor =
        new Color(1f, 0.12f, 0.12f, 1f);

    private static readonly Color InsideSnapColor =
        new Color(0.12f, 0.9f, 0.25f, 1f);

    private class GhostMeshEntry
    {
        public Mesh mesh;
        public Matrix4x4 relativeMatrix;
        public int subMeshCount;
        public SkinnedMeshRenderer skinnedSource;
        public bool ownsMesh;
    }

    private readonly List<GhostMeshEntry> ghostMeshes =
        new List<GhostMeshEntry>();

    private Transform originalParent;

    private Vector3 originalLocalPosition;
    private Quaternion originalLocalRotation;
    private Vector3 originalLocalScale;

    private Matrix4x4 originalWorldMatrix;

    private DragonflySelectionHandler selectionHandler;
    private NetworkObject networkObject;

    private Material ghostSurfaceMaterial;
    private Material ghostOutlineMaterial;

    private bool initialized;
    private bool ghostVisible;

    private int selectionVersion;

    private void Awake()
    {
        Initialize();
    }

    private void OnEnable()
    {
        SubscribeToSelection();
    }

    private void OnDisable()
    {
        UnsubscribeFromSelection();
        HideGhost();
    }

    private void OnDestroy()
    {
        UnsubscribeFromSelection();
        DestroyGhostMaterials();
        DestroyBakedMeshes();
    }

    public void Initialize()
    {
        if (initialized)
            return;

        selectionHandler =
            GetComponent<DragonflySelectionHandler>();

        networkObject =
            GetComponent<NetworkObject>();

        if (selectionHandler == null)
        {
            Debug.LogError(
                $"DragonflyPartReattachment on {name}: " +
                "DragonflySelectionHandler is missing.");

            return;
        }

        if (networkObject == null)
        {
            Debug.LogError(
                $"DragonflyPartReattachment on {name}: " +
                "NetworkObject is missing.");

            return;
        }

        originalParent = transform.parent;

        originalLocalPosition = transform.localPosition;
        originalLocalRotation = transform.localRotation;
        originalLocalScale = transform.localScale;

        originalWorldMatrix = transform.localToWorldMatrix;

        CacheGhostMeshes();

        if (ghostMeshes.Count == 0)
        {
            Debug.LogWarning(
                $"DragonflyPartReattachment on {name}: " +
                "No renderable meshes were found.");
        }

        initialized = true;

        SubscribeToSelection();

        if (selectionHandler.IsSelected)
            HandleSelectionChanged(true);

        Debug.Log(
            $"DragonflyPartReattachment initialized on {name}. " +
            $"Cached meshes: {ghostMeshes.Count}");
    }

    private void SubscribeToSelection()
    {
        if (selectionHandler == null)
            selectionHandler =
                GetComponent<DragonflySelectionHandler>();

        if (selectionHandler == null)
            return;

        selectionHandler.SelectionChanged -=
            HandleSelectionChanged;

        selectionHandler.SelectionChanged +=
            HandleSelectionChanged;
    }

    private void UnsubscribeFromSelection()
    {
        if (selectionHandler != null)
        {
            selectionHandler.SelectionChanged -=
                HandleSelectionChanged;
        }
    }

    private void CacheGhostMeshes()
    {
        ghostMeshes.Clear();

        Matrix4x4 rootMatrix =
            transform.localToWorldMatrix;

        Matrix4x4 inverseRootMatrix =
            rootMatrix.inverse;

        MeshFilter[] meshFilters =
            GetComponentsInChildren<MeshFilter>(true);

        foreach (MeshFilter meshFilter in meshFilters)
        {
            if (meshFilter == null ||
                meshFilter.sharedMesh == null)
                continue;

            MeshRenderer meshRenderer =
                meshFilter.GetComponent<MeshRenderer>();

            if (meshRenderer == null ||
                !meshRenderer.enabled)
                continue;

            ghostMeshes.Add(new GhostMeshEntry
            {
                mesh = meshFilter.sharedMesh,

                relativeMatrix =
                    inverseRootMatrix *
                    meshFilter.transform.localToWorldMatrix,

                subMeshCount =
                    meshFilter.sharedMesh.subMeshCount,

                ownsMesh = false
            });
        }

        SkinnedMeshRenderer[] skinnedRenderers =
            GetComponentsInChildren<SkinnedMeshRenderer>(true);

        foreach (SkinnedMeshRenderer skinnedRenderer
                 in skinnedRenderers)
        {
            if (skinnedRenderer == null ||
                !skinnedRenderer.enabled ||
                skinnedRenderer.sharedMesh == null)
                continue;

            Mesh bakedMesh = new Mesh();

            skinnedRenderer.BakeMesh(bakedMesh);

            ghostMeshes.Add(new GhostMeshEntry
            {
                mesh = bakedMesh,

                relativeMatrix =
                    inverseRootMatrix *
                    skinnedRenderer.transform.localToWorldMatrix,

                subMeshCount = bakedMesh.subMeshCount,

                skinnedSource = skinnedRenderer,
                ownsMesh = true
            });
        }
    }

    private void HandleSelectionChanged(bool selected)
    {
        selectionVersion++;

        if (selected)
        {
            ShowGhost();
        }
        else
        {
            HideGhost();

            if (networkObject != null &&
                networkObject.IsSpawned)
            {
                StartCoroutine(
                    TrySnapAfterRelease(selectionVersion));
            }
        }
    }

    private void ShowGhost()
    {
        if (!initialized || ghostMeshes.Count == 0)
            return;

        if (!CreateGhostMaterials())
            return;

        RefreshSkinnedMeshes();

        ghostSurfaceMaterial.SetColor(
            "_SurfaceColor",
            ghostColor);

        ghostOutlineMaterial.SetFloat(
            "_OutlineWidth",
            outlineWidth);

        ghostVisible = true;

        UpdateOutlineColour();
    }

    private void HideGhost()
    {
        ghostVisible = false;
    }

    private void LateUpdate()
    {
        if (!ghostVisible)
            return;

        UpdateOutlineColour();

        DrawGhostMeshes();
    }

    private void UpdateOutlineColour()
    {
        if (ghostOutlineMaterial == null)
            return;

        float distance = Vector3.Distance(
            transform.position,
            GetOriginalWorldPosition());

        Color colour =
            distance <= snapDistance
                ? InsideSnapColor
                : OutsideSnapColor;

        ghostOutlineMaterial.SetColor(
            "_OutlineColor",
            colour);
    }

    private Vector3 GetOriginalWorldPosition()
    {
        if (originalParent != null)
        {
            return originalParent.TransformPoint(
                originalLocalPosition);
        }

        return originalWorldMatrix.GetColumn(3);
    }

    private Matrix4x4 GetOriginalRootMatrix()
    {
        if (originalParent != null)
        {
            return originalParent.localToWorldMatrix *
                   Matrix4x4.TRS(
                       originalLocalPosition,
                       originalLocalRotation,
                       originalLocalScale);
        }

        return originalWorldMatrix;
    }

    private void DrawGhostMeshes()
    {
        Matrix4x4 originalRoot =
            GetOriginalRootMatrix();

        // PASS 1: Draw all grey ghost surfaces first.
        foreach (GhostMeshEntry entry in ghostMeshes)
        {
            if (entry.mesh == null)
                continue;

            Matrix4x4 ghostMatrix =
                originalRoot * entry.relativeMatrix;

            for (int subMesh = 0;
                 subMesh < entry.subMeshCount;
                 subMesh++)
            {
                Graphics.DrawMesh(
                    entry.mesh,
                    ghostMatrix,
                    ghostSurfaceMaterial,
                    gameObject.layer,
                    null,
                    subMesh,
                    null,
                    ShadowCastingMode.Off,
                    false,
                    null,
                    LightProbeUsage.Off,
                    null);
            }
        }

        // PASS 2: Draw all coloured outlines afterwards.
        foreach (GhostMeshEntry entry in ghostMeshes)
        {
            if (entry.mesh == null)
                continue;

            Matrix4x4 ghostMatrix =
                originalRoot * entry.relativeMatrix;

            for (int subMesh = 0;
                 subMesh < entry.subMeshCount;
                 subMesh++)
            {
                Graphics.DrawMesh(
                    entry.mesh,
                    ghostMatrix,
                    ghostOutlineMaterial,
                    gameObject.layer,
                    null,
                    subMesh,
                    null,
                    ShadowCastingMode.Off,
                    false,
                    null,
                    LightProbeUsage.Off,
                    null);
            }
        }
    }

    private bool CreateGhostMaterials()
    {
        if (ghostSurfaceMaterial != null &&
            ghostOutlineMaterial != null)
            return true;

        Shader surfaceShader =
            Shader.Find(SurfaceShaderName);

        Shader outlineShader =
            Shader.Find(OutlineShaderName);

        if (surfaceShader == null)
        {
            Debug.LogError(
                $"Could not find shader: {SurfaceShaderName}");

            return false;
        }

        if (outlineShader == null)
        {
            Debug.LogError(
                $"Could not find shader: {OutlineShaderName}");

            return false;
        }

        ghostSurfaceMaterial =
            new Material(surfaceShader);

        ghostOutlineMaterial =
            new Material(outlineShader);

        // Surface renders before outline.
        ghostSurfaceMaterial.renderQueue = 3000;
        ghostOutlineMaterial.renderQueue = 3001;

        ghostSurfaceMaterial.SetColor(
            "_SurfaceColor",
            ghostColor);

        ghostOutlineMaterial.SetFloat(
            "_OutlineWidth",
            outlineWidth);

        return true;
    }

    private void RefreshSkinnedMeshes()
    {
        foreach (GhostMeshEntry entry in ghostMeshes)
        {
            if (!entry.ownsMesh ||
                entry.skinnedSource == null)
                continue;

            if (entry.mesh != null)
                Destroy(entry.mesh);

            entry.mesh = new Mesh();

            entry.skinnedSource.BakeMesh(entry.mesh);

            entry.subMeshCount =
                entry.mesh.subMeshCount;
        }
    }

    private IEnumerator TrySnapAfterRelease(
        int releaseVersion)
    {
        float elapsed = 0f;

        while (elapsed < ownershipWaitTime)
        {
            if (releaseVersion != selectionVersion)
                yield break;

            if (networkObject != null &&
                networkObject.IsSpawned &&
                networkObject.IsOwner)
                break;

            elapsed += Time.deltaTime;

            yield return null;
        }

        if (releaseVersion != selectionVersion)
            yield break;

        if (networkObject == null ||
            !networkObject.IsSpawned ||
            !networkObject.IsOwner)
            yield break;

        if (transform.parent != originalParent)
            yield break;

        float distance = Vector3.Distance(
            transform.position,
            GetOriginalWorldPosition());

        if (distance > snapDistance)
            yield break;

        transform.localPosition =
            originalLocalPosition;

        transform.localRotation =
            originalLocalRotation;

        transform.localScale =
            originalLocalScale;

        Debug.Log(
            $"DragonflyPartReattachment: {name} snapped " +
            $"back to its original position.");
    }

    private void DestroyGhostMaterials()
    {
        if (ghostSurfaceMaterial != null)
            Destroy(ghostSurfaceMaterial);

        if (ghostOutlineMaterial != null)
            Destroy(ghostOutlineMaterial);

        ghostSurfaceMaterial = null;
        ghostOutlineMaterial = null;
    }

    private void DestroyBakedMeshes()
    {
        foreach (GhostMeshEntry entry in ghostMeshes)
        {
            if (entry.ownsMesh && entry.mesh != null)
                Destroy(entry.mesh);
        }

        ghostMeshes.Clear();
    }
}
