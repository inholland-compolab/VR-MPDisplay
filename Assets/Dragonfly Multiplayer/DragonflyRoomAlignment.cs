
using System;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using UnityEngine;

[Serializable]
public class DragonflyAnchorSnapshot
{
    public string uuid;
    public string label;
    public Vector3 position;
    public Quaternion rotation;
    public float width;
    public float height;
}

public class DragonflyRoomAlignment : MonoBehaviour
{
    [Header("Tracking Space")]
    [SerializeField] private Transform trackingSpace;

    [Header("Room Selection")]
    [SerializeField] private bool requireGlobalMesh = false;

    [Header("Global Mesh Sampling")]
    [SerializeField, Range(100, 600)]
    private int maximumMeshPoints = 300;

    [SerializeField, Min(0.05f)]
    private float meshVoxelSize = 0.20f;

    private bool alignmentApplied;

    public bool IsRoomLoaded
    {
        get
        {
            MRUKRoom room;
            string reason;
            return TrySelectRoom(out room, out reason);
        }
    }

    public Transform AlignmentTarget
    {
        get
        {
            if (trackingSpace != null && trackingSpace.parent != null)
                return trackingSpace.parent;

            return trackingSpace;
        }
    }

    public bool AlignmentApplied => alignmentApplied;

    public Transform TrackingSpace => trackingSpace;

    public bool TryGetAlignmentData(
        out List<DragonflyAnchorSnapshot> snapshots,
        out Vector3[] meshPoints)
    {
        snapshots = new List<DragonflyAnchorSnapshot>();
        meshPoints = Array.Empty<Vector3>();

        MRUKRoom room;
        string selectionReason;

        if (!TrySelectRoom(out room, out selectionReason))
        {
            Debug.LogWarning(
                "[Dragonfly Alignment] Cannot select the headset's current room: " +
                selectionReason,
                this);

            return false;
        }

        MRUKRoom currentRoom = MRUK.Instance.GetCurrentRoom();
        Transform headTransform = FindHeadTransform();
        Debug.Log(
            "[Dragonfly Alignment] Selected MRUK room: " + room.name +
            ", isCurrentRoom=" + (room == currentRoom) +
            ", loadedRoomCount=" + MRUK.Instance.Rooms.Count +
            ", anchorCount=" + (room.Anchors != null ? room.Anchors.Count : 0) +
            ", roomWorldPosition=" + room.transform.position +
            ", roomWorldRotation=" + room.transform.rotation.eulerAngles +
            ", headsetCamera=" + (headTransform != null ? headTransform.name : "NULL") +
            ", headsetWorldPosition=" + (headTransform != null ? headTransform.position.ToString() : "unavailable"),
            this);

        Dictionary<Vector3Int, Vector3> voxelPoints =
            new Dictionary<Vector3Int, Vector3>();

        bool hasFloor = false;
        int globalMeshCount = 0;
        int validVertexCount = 0;
        int meshTriangleCount = 0;

        foreach (MRUKAnchor anchor in room.Anchors)
        {
            if (anchor == null)
                continue;

            string label = anchor.Label.ToString();
            Rect? planeRect = anchor.PlaneRect;

            snapshots.Add(new DragonflyAnchorSnapshot
            {
                uuid = anchor.Anchor.Uuid.ToString(),
                label = label,
                position = anchor.transform.position,
                rotation = anchor.transform.rotation,
                width = planeRect.HasValue
                    ? planeRect.Value.width
                    : 0f,
                height = planeRect.HasValue
                    ? planeRect.Value.height
                    : 0f
            });

            if (label.IndexOf(
                    "FLOOR",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                hasFloor = true;
            }

            if (label.IndexOf(
                    "GLOBAL_MESH",
                    StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            globalMeshCount++;

            Mesh mesh = anchor.GlobalMesh;

            if (mesh == null || mesh.vertexCount == 0)
                continue;

            if (mesh.subMeshCount == 0 ||
                mesh.GetIndexCount(0) < 3)
            {
                continue;
            }

            Vector3[] vertices = mesh.vertices;
            meshTriangleCount += (int)(mesh.GetIndexCount(0) / 3);

            // Global Mesh sampling is optional.
            // It is not required for floor/anchor alignment.
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 worldPoint =
                    anchor.transform.TransformPoint(vertices[i]);

                if (!IsFinite(worldPoint))
                    continue;

                validVertexCount++;

                Vector3Int voxel = new Vector3Int(
                    Mathf.FloorToInt(worldPoint.x / meshVoxelSize),
                    Mathf.FloorToInt(worldPoint.y / meshVoxelSize),
                    Mathf.FloorToInt(worldPoint.z / meshVoxelSize));

                if (!voxelPoints.ContainsKey(voxel))
                    voxelPoints.Add(voxel, worldPoint);
            }
        }

        if (!hasFloor)
        {
            Debug.LogError(
                "[Dragonfly Alignment] The selected room has no FLOOR anchor.",
                this);

            return false;
        }

        List<Vector3> uniquePoints =
            new List<Vector3>(voxelPoints.Values);

        meshPoints = SamplePoints(
            uniquePoints,
            maximumMeshPoints);

        Debug.Log(
            "[Dragonfly Alignment] Selected MRUK room data captured. " +
            "Floor: yes, anchors: " + snapshots.Count +
            ", Global Mesh anchors: " + globalMeshCount +
            ", mesh triangles: " + meshTriangleCount +
            ", valid vertices: " + validVertexCount +
            ", unique spatial samples: " + uniquePoints.Count +
            ", transmitted samples: " + meshPoints.Length +
            ".",
            this);

        // Only require Global Mesh if explicitly enabled in the Inspector.
        if (requireGlobalMesh && meshPoints.Length < 30)
        {
            Debug.LogError(
                "[Dragonfly Alignment] Global Mesh was explicitly required " +
                "but did not provide enough samples.",
                this);

            return false;
        }

        // Floor and anchor data are sufficient for the revised
        // floor-first alignment implementation.
        return snapshots.Count > 0;
    }

    private bool TrySelectRoom(
        out MRUKRoom room,
        out string reason)
    {
        room = null;
        reason = string.Empty;

        if (MRUK.Instance == null ||
            MRUK.Instance.Rooms == null ||
            MRUK.Instance.Rooms.Count == 0)
        {
            reason = "MRUK has no loaded rooms.";
            return false;
        }

        Transform head = FindHeadTransform();

        if (head == null)
        {
            reason =
                "Could not find the headset camera under Tracking Space. " +
                "Check that the XR camera is enabled and tagged MainCamera.";

            return false;
        }

        MRUKRoom currentRoom = MRUK.Instance.GetCurrentRoom();

        if (IsSuitableRoom(currentRoom) &&
            currentRoom.IsPositionInRoom(head.position, false))
        {
            room = currentRoom;
            return true;
        }

        // If the current room is unavailable, only accept a fallback
        // when exactly one suitable room contains the headset.
        MRUKRoom onlyContainingRoom = null;
        int containingRoomCount = 0;

        foreach (MRUKRoom candidate in MRUK.Instance.Rooms)
        {
            if (!IsSuitableRoom(candidate))
                continue;

            if (!candidate.IsPositionInRoom(head.position, false))
                continue;

            onlyContainingRoom = candidate;
            containingRoomCount++;
        }

        if (containingRoomCount == 1)
        {
            room = onlyContainingRoom;
            return true;
        }

        if (containingRoomCount > 1)
        {
            reason =
                "More than one saved room contains the headset position, " +
                "and MRUK did not provide a valid current room. " +
                "The room selection is ambiguous.";

            return false;
        }

        reason =
            "The headset position is not inside any loaded room " +
            "with a FLOOR anchor.";

        return false;
    }

    private bool IsSuitableRoom(MRUKRoom room)
    {
        if (room == null || room.Anchors == null)
            return false;

        // A FLOOR anchor is the only mandatory room feature.
        // Global Mesh is deliberately optional.
        foreach (MRUKAnchor anchor in room.Anchors)
        {
            if (anchor == null)
                continue;

            string label = anchor.Label.ToString();

            if (label.IndexOf(
                    "FLOOR",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private Transform FindHeadTransform()
    {
        if (trackingSpace == null)
            return null;

        Camera mainCamera = Camera.main;

        if (mainCamera != null &&
            mainCamera.transform.IsChildOf(trackingSpace))
        {
            return mainCamera.transform;
        }

        Camera[] cameras =
            trackingSpace.GetComponentsInChildren<Camera>(true);

        foreach (Camera camera in cameras)
        {
            if (camera != null && camera.enabled)
                return camera.transform;
        }

        return null;
    }

    private Vector3[] SamplePoints(
        List<Vector3> points,
        int maximumCount)
    {
        if (points == null || points.Count == 0)
            return Array.Empty<Vector3>();

        if (points.Count <= maximumCount)
            return points.ToArray();

        List<Vector3> result =
            new List<Vector3>(maximumCount);

        System.Random random = new System.Random(12345);

        for (int i = 0; i < points.Count; i++)
        {
            if (result.Count < maximumCount)
            {
                result.Add(points[i]);
            }
            else
            {
                int replacement = random.Next(i + 1);

                if (replacement < maximumCount)
                    result[replacement] = points[i];
            }
        }

        return result.ToArray();
    }

    private bool IsFinite(Vector3 point)
    {
        return
            !float.IsNaN(point.x) && !float.IsInfinity(point.x) &&
            !float.IsNaN(point.y) && !float.IsInfinity(point.y) &&
            !float.IsNaN(point.z) && !float.IsInfinity(point.z);
    }

    public void ApplyAlignment(
        Quaternion deltaRotation,
        Vector3 translation)
    {
        Transform target = AlignmentTarget;

        if (target == null)
        {
            Debug.LogError(
                "[Dragonfly Alignment] Alignment target is missing.",
                this);

            return;
        }

        if (alignmentApplied)
        {
            Debug.LogWarning(
                "[Dragonfly Alignment] Alignment was already applied.",
                this);

            return;
        }

        float rotationMagnitude =
            deltaRotation.x * deltaRotation.x +
            deltaRotation.y * deltaRotation.y +
            deltaRotation.z * deltaRotation.z +
            deltaRotation.w * deltaRotation.w;

        if (!IsFinite(translation) ||
            float.IsNaN(rotationMagnitude) ||
            float.IsInfinity(rotationMagnitude) ||
            rotationMagnitude < 0.9f ||
            rotationMagnitude > 1.1f)
        {
            Debug.LogError(
                "[Dragonfly Alignment] Invalid transform rejected.",
                this);

            return;
        }

        deltaRotation.Normalize();

        Vector3 newPosition =
            deltaRotation * target.position + translation;

        Quaternion newRotation =
            deltaRotation * target.rotation;

        if (!IsFinite(newPosition))
        {
            Debug.LogError(
                "[Dragonfly Alignment] Calculated position is invalid.",
                this);

            return;
        }

        target.SetPositionAndRotation(newPosition, newRotation);

        alignmentApplied = true;

        Debug.Log(
            "[Dragonfly Alignment] Applied alignment. Position: " +
            newPosition + ", rotation: " + newRotation.eulerAngles,
            this);
    }
}
