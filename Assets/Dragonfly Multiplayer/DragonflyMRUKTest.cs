
using System;
using System.Text;
using System.Threading.Tasks;
using System.Globalization;
using Meta.XR.MRUtilityKit;
using UnityEngine;
using UnityEngine.Android;

public class DragonflyMRUKTest : MonoBehaviour
{
    private const int MaxVertexSamples = 30;

    private async void Start()
    {
        Debug.Log("[MRUK TEST] Starting room scan test.");

        MRUK mruk = MRUK.Instance;

        if (mruk == null)
        {
            Debug.LogError("[MRUK TEST] No MRUK instance found.");
            return;
        }

        Debug.Log("[MRUK TEST] MRUK instance found.");

        if (!Permission.HasUserAuthorizedPermission(
                OVRPermissionsRequester.ScenePermission))
        {
            Debug.Log("[MRUK TEST] Requesting scene permission.");

            var callbacks = new PermissionCallbacks();

            callbacks.PermissionGranted += async permission =>
            {
                await LoadRoomData(mruk);
            };

            callbacks.PermissionDenied += permission =>
            {
                Debug.LogError("[MRUK TEST] Scene permission denied.");
            };

            Permission.RequestUserPermission(
                OVRPermissionsRequester.ScenePermission,
                callbacks
            );

            return;
        }

        Debug.Log("[MRUK TEST] Scene permission already granted.");

        await LoadRoomData(mruk);
    }

    private async Task LoadRoomData(MRUK mruk)
    {
        Debug.Log("[MRUK TEST] Loading room data from device.");

        MRUK.LoadDeviceResult result =
            await mruk.LoadSceneFromDevice(
                requestSceneCaptureIfNoDataFound: false,
                removeMissingRooms: true,
                sceneModel: MRUK.SceneModel.V1
            );

        Debug.Log($"[MRUK TEST] Load result: {result}");

        if (result != MRUK.LoadDeviceResult.Success)
        {
            Debug.LogError(
                $"[MRUK TEST] Room loading failed: {result}"
            );
            return;
        }

        Debug.Log($"[MRUK TEST] Rooms loaded: {mruk.Rooms.Count}");

        LogCameraCoordinateData();

        int totalAnchors = 0;
        int globalMeshCount = 0;
        int floorCount = 0;

        foreach (MRUKRoom room in mruk.Rooms)
        {
            totalAnchors += room.Anchors.Count;

            Debug.Log(
                $"[MRUK DATA] ROOM: {room.name} | " +
                $"Position: {FormatVector(room.transform.position)} | " +
                $"Rotation: {FormatVector(room.transform.rotation.eulerAngles)} | " +
                $"Anchors: {room.Anchors.Count}"
            );

            MRUKAnchor floorAnchor = null;

            foreach (MRUKAnchor anchor in room.Anchors)
            {
                if (anchor.HasAnyLabel(MRUKAnchor.SceneLabels.FLOOR))
                {
                    floorAnchor = anchor;
                    break;
                }
            }

            if (floorAnchor != null)
            {
                floorCount++;
                LogFloorAnchor(floorAnchor);
            }
            else
            {
                Debug.LogWarning(
                    $"[MRUK TEST] No FLOOR anchor found in room {room.name}."
                );
            }

            foreach (MRUKAnchor anchor in room.Anchors)
            {
                LogAnchorData(anchor);

                if (anchor.HasAnyLabel(
                        MRUKAnchor.SceneLabels.GLOBAL_MESH))
                {
                    globalMeshCount++;
                    LogGlobalMesh(anchor, floorAnchor);
                }
            }
        }

        Debug.Log(
            $"[MRUK TEST] SUCCESS. Total rooms: {mruk.Rooms.Count}, " +
            $"total anchors: {totalAnchors}, " +
            $"FLOOR anchors: {floorCount}, " +
            $"GlobalMesh anchors: {globalMeshCount}"
        );

        Debug.Log("[MRUK TEST] Finished collecting room geometry.");
    }

    private void LogCameraCoordinateData()
    {
        Debug.Log("[CAMERA DATA] ==================================");
        Debug.Log("[CAMERA DATA] Logging camera and parent hierarchy.");

        Camera mainCamera = Camera.main;

        if (mainCamera == null)
        {
            Debug.LogWarning(
                "[CAMERA DATA] Camera.main not found. " +
                "Check whether the headset camera has the MainCamera tag."
            );

            Debug.Log("[CAMERA DATA] ==================================");
            return;
        }

        Transform current = mainCamera.transform;
        int level = 0;

        while (current != null)
        {
            Debug.Log(
                $"[CAMERA DATA] Level {level} | Name: {current.name} | " +
                $"World Position: {FormatVector(current.position)} | " +
                $"World Rotation: {FormatVector(current.rotation.eulerAngles)} | " +
                $"Local Position: {FormatVector(current.localPosition)} | " +
                $"Local Rotation: {FormatVector(current.localRotation.eulerAngles)}"
            );

            current = current.parent;
            level++;
        }

        Debug.Log("[CAMERA DATA] ==================================");
    }

    private void LogFloorAnchor(MRUKAnchor anchor)
    {
        Debug.Log("[FLOOR DATA] ==================================");
        Debug.Log($"[FLOOR DATA] Floor anchor: {anchor.name}");
        Debug.Log($"[FLOOR DATA] UUID: {anchor.Anchor.Uuid}");

        Debug.Log(
            $"[FLOOR DATA] World Position: " +
            $"{FormatVector(anchor.transform.position)}"
        );

        Debug.Log(
            $"[FLOOR DATA] World Rotation: " +
            $"{FormatVector(anchor.transform.rotation.eulerAngles)}"
        );

        Debug.Log(
            $"[FLOOR DATA] Local Position: " +
            $"{FormatVector(anchor.transform.localPosition)}"
        );

        Debug.Log(
            $"[FLOOR DATA] Local Rotation: " +
            $"{FormatVector(anchor.transform.localRotation.eulerAngles)}"
        );

        if (anchor.PlaneRect.HasValue)
        {
            Rect plane = anchor.PlaneRect.Value;

            Debug.Log(
                $"[FLOOR DATA] Plane Rect: " +
                $"X={plane.x:F4}, Y={plane.y:F4}, " +
                $"Width={plane.width:F4}, Height={plane.height:F4}"
            );
        }
        else
        {
            Debug.Log("[FLOOR DATA] Plane Rect: None");
        }

        if (anchor.VolumeBounds.HasValue)
        {
            Bounds volume = anchor.VolumeBounds.Value;

            Debug.Log(
                $"[FLOOR DATA] Volume Centre: " +
                $"{FormatVector(volume.center)} | " +
                $"Volume Size: {FormatVector(volume.size)}"
            );
        }

        Debug.Log("[FLOOR DATA] ==================================");
    }

    private void LogGlobalMesh(
        MRUKAnchor anchor,
        MRUKAnchor floorAnchor)
    {
        Debug.Log("[GLOBAL MESH] ==================================");
        Debug.Log($"[GLOBAL MESH] Found on anchor: {anchor.name}");
        Debug.Log("[GLOBAL MESH] Starting geometry inspection.");

        try
        {
            Mesh mesh = anchor.GlobalMesh;

            if (mesh == null)
            {
                Debug.LogError("[GLOBAL MESH] Mesh is NULL.");
                return;
            }

            Vector3[] vertices = mesh.vertices;

            ulong totalIndexCount = 0;

            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                totalIndexCount += mesh.GetIndexCount(i);
            }

            ulong triangleCount = totalIndexCount / 3;
            int vertexCount = vertices.Length;

            Debug.Log($"[GLOBAL MESH] Mesh name: {mesh.name}");
            Debug.Log($"[GLOBAL MESH] Vertices: {vertexCount}");
            Debug.Log($"[GLOBAL MESH] Triangle indices: {totalIndexCount}");
            Debug.Log($"[GLOBAL MESH] Triangles: {triangleCount}");
            Debug.Log($"[GLOBAL MESH] Submeshes: {mesh.subMeshCount}");

            Debug.Log(
                $"[GLOBAL MESH] Mesh local bounds centre: " +
                $"{FormatVector(mesh.bounds.center)}"
            );

            Debug.Log(
                $"[GLOBAL MESH] Mesh local bounds size: " +
                $"{FormatVector(mesh.bounds.size)}"
            );

            Debug.Log(
                $"[GLOBAL MESH] Anchor world position: " +
                $"{FormatVector(anchor.transform.position)}"
            );

            Debug.Log(
                $"[GLOBAL MESH] Anchor world rotation: " +
                $"{FormatVector(anchor.transform.rotation.eulerAngles)}"
            );

            Debug.Log(
                $"[GLOBAL MESH] Anchor lossy scale: " +
                $"{FormatVector(anchor.transform.lossyScale)}"
            );

            if (floorAnchor != null)
            {
                Debug.Log(
                    $"[GLOBAL MESH] FLOOR world position: " +
                    $"{FormatVector(floorAnchor.transform.position)}"
                );

                Debug.Log(
                    $"[GLOBAL MESH] FLOOR world rotation: " +
                    $"{FormatVector(floorAnchor.transform.rotation.eulerAngles)}"
                );
            }
            else
            {
                Debug.LogWarning(
                    "[GLOBAL MESH] No FLOOR anchor available. " +
                    "Floor-relative measurements cannot be calculated."
                );
            }

            if (vertexCount == 0 || triangleCount == 0)
            {
                Debug.LogWarning(
                    "[GLOBAL MESH] RESULT: No usable geometry. " +
                    "Mesh is empty or has no triangles."
                );
                return;
            }

            // Inspect local-space vertex coordinates.
            Vector3 localMin = Vector3.one * float.MaxValue;
            Vector3 localMax = Vector3.one * float.MinValue;
            Vector3 localSum = Vector3.zero;

            int validVertexCount = 0;
            int invalidVertexCount = 0;

            foreach (Vector3 vertex in vertices)
            {
                if (!IsFinite(vertex))
                {
                    invalidVertexCount++;
                    continue;
                }

                validVertexCount++;
                localMin = Vector3.Min(localMin, vertex);
                localMax = Vector3.Max(localMax, vertex);
                localSum += vertex;
            }

            Debug.Log(
                $"[GLOBAL MESH] Valid vertices: {validVertexCount}"
            );

            Debug.Log(
                $"[GLOBAL MESH] Invalid vertices: {invalidVertexCount}"
            );

            if (validVertexCount == 0)
            {
                Debug.LogError(
                    "[GLOBAL MESH] No finite vertex coordinates found."
                );
                return;
            }

            Vector3 localCentre = localSum / validVertexCount;
            Vector3 localSize = localMax - localMin;

            Debug.Log(
                $"[GLOBAL MESH LOCAL] Minimum: {FormatVector(localMin)}"
            );

            Debug.Log(
                $"[GLOBAL MESH LOCAL] Maximum: {FormatVector(localMax)}"
            );

            Debug.Log(
                $"[GLOBAL MESH LOCAL] Centre: {FormatVector(localCentre)}"
            );

            Debug.Log(
                $"[GLOBAL MESH LOCAL] Dimensions: {FormatVector(localSize)}"
            );

            // Candidate conversion: mesh-local vertices to Unity world space.
            Vector3 worldMin = Vector3.one * float.MaxValue;
            Vector3 worldMax = Vector3.one * float.MinValue;
            Vector3 worldSum = Vector3.zero;

            int validWorldCount = 0;

            // Calculate positions relative to the FLOOR anchor.
            Vector3 floorMin = Vector3.one * float.MaxValue;
            Vector3 floorMax = Vector3.one * float.MinValue;
            Vector3 floorSum = Vector3.zero;

            int validFloorCount = 0;

            foreach (Vector3 vertex in vertices)
            {
                if (!IsFinite(vertex))
                    continue;

                Vector3 worldVertex =
                    anchor.transform.TransformPoint(vertex);

                if (!IsFinite(worldVertex))
                    continue;

                validWorldCount++;

                worldMin = Vector3.Min(worldMin, worldVertex);
                worldMax = Vector3.Max(worldMax, worldVertex);
                worldSum += worldVertex;

                if (floorAnchor != null)
                {
                    Vector3 floorRelativeVertex =
                        floorAnchor.transform.InverseTransformPoint(worldVertex);

                    if (!IsFinite(floorRelativeVertex))
                        continue;

                    validFloorCount++;
                    floorMin = Vector3.Min(floorMin, floorRelativeVertex);
                    floorMax = Vector3.Max(floorMax, floorRelativeVertex);
                    floorSum += floorRelativeVertex;
                }
            }

            if (validWorldCount > 0)
            {
                Vector3 worldCentre = worldSum / validWorldCount;
                Vector3 worldSize = worldMax - worldMin;

                Debug.Log(
                    "[GLOBAL MESH WORLD CANDIDATE] " +
                    "Using anchor.transform.TransformPoint(vertex)"
                );

                Debug.Log(
                    $"[GLOBAL MESH WORLD CANDIDATE] Minimum: " +
                    $"{FormatVector(worldMin)}"
                );

                Debug.Log(
                    $"[GLOBAL MESH WORLD CANDIDATE] Maximum: " +
                    $"{FormatVector(worldMax)}"
                );

                Debug.Log(
                    $"[GLOBAL MESH WORLD CANDIDATE] Centre: " +
                    $"{FormatVector(worldCentre)}"
                );

                Debug.Log(
                    $"[GLOBAL MESH WORLD CANDIDATE] Dimensions: " +
                    $"{FormatVector(worldSize)}"
                );
            }

            if (validFloorCount > 0)
            {
                Vector3 floorCentre = floorSum / validFloorCount;
                Vector3 floorSize = floorMax - floorMin;

                Debug.Log(
                    "[GLOBAL MESH FLOOR RELATIVE] " +
                    "Coordinates after candidate world conversion " +
                    "and FLOOR InverseTransformPoint."
                );

                Debug.Log(
                    $"[GLOBAL MESH FLOOR RELATIVE] Minimum: " +
                    $"{FormatVector(floorMin)}"
                );

                Debug.Log(
                    $"[GLOBAL MESH FLOOR RELATIVE] Maximum: " +
                    $"{FormatVector(floorMax)}"
                );

                Debug.Log(
                    $"[GLOBAL MESH FLOOR RELATIVE] Centre: " +
                    $"{FormatVector(floorCentre)}"
                );

                Debug.Log(
                    $"[GLOBAL MESH FLOOR RELATIVE] Dimensions: " +
                    $"{FormatVector(floorSize)}"
                );
            }

            // Height distribution in local coordinates.
            int belowCentre = 0;
            int aboveCentre = 0;

            foreach (Vector3 vertex in vertices)
            {
                if (!IsFinite(vertex))
                    continue;

                if (vertex.y < localCentre.y)
                    belowCentre++;
                else
                    aboveCentre++;
            }

            Debug.Log(
                $"[GLOBAL MESH] Vertices below local centre height: " +
                $"{belowCentre} " +
                $"({belowCentre * 100f / validVertexCount:F1}%)"
            );

            Debug.Log(
                $"[GLOBAL MESH] Vertices above local centre height: " +
                $"{aboveCentre} " +
                $"({aboveCentre * 100f / validVertexCount:F1}%)"
            );

            // Sample vertices across the complete vertex array.
            int sampleCount = Mathf.Min(
                MaxVertexSamples,
                vertexCount
            );

            StringBuilder samples = new StringBuilder();
            int loggedSamples = 0;

            for (int i = 0; i < sampleCount; i++)
            {
                int index = sampleCount == 1
                    ? 0
                    : Mathf.RoundToInt(
                        i * (vertexCount - 1f) / (sampleCount - 1f)
                    );

                Vector3 localVertex = vertices[index];

                if (!IsFinite(localVertex))
                {
                    samples.AppendLine(
                        $"[GLOBAL MESH SAMPLE] Index {index} | INVALID LOCAL VERTEX"
                    );
                    continue;
                }

                Vector3 worldVertex =
                    anchor.transform.TransformPoint(localVertex);

                Vector3 floorRelativeVertex = Vector3.zero;
                bool hasFloorSampleCoordinates = false;

                if (floorAnchor != null && IsFinite(worldVertex))
                {
                    floorRelativeVertex =
                        floorAnchor.transform.InverseTransformPoint(worldVertex);

                    hasFloorSampleCoordinates =
                        IsFinite(floorRelativeVertex);
                }

                samples.Append(
                    $"[GLOBAL MESH SAMPLE] Index {index} | " +
                    $"Local: {FormatVector(localVertex)} | " +
                    $"World candidate: {FormatVector(worldVertex)}"
                );

                if (hasFloorSampleCoordinates)
                {
                    samples.Append(
                        $" | FLOOR relative: {FormatVector(floorRelativeVertex)}"
                    );
                }

                samples.AppendLine();
                loggedSamples++;
            }

            Debug.Log(
                $"[GLOBAL MESH] Sampled vertices: {sampleCount}, " +
                $"valid samples: {loggedSamples}\n{samples}"
            );

            // Final diagnostic assessment.
            bool hasEnoughVertices = validVertexCount >= 30;
            bool hasTriangles = triangleCount > 0;
            bool hasNoInvalidVertices = invalidVertexCount == 0;
            bool hasWorldCoordinates = validWorldCount == validVertexCount;
            bool hasFloorCoordinates =
                floorAnchor != null &&
                validFloorCount == validVertexCount;

            Debug.Log("[GLOBAL MESH CHECK] --------------------------");

            Debug.Log(
                $"[GLOBAL MESH CHECK] At least 30 vertices: {hasEnoughVertices}"
            );

            Debug.Log(
                $"[GLOBAL MESH CHECK] Triangle geometry exists: {hasTriangles}"
            );

            Debug.Log(
                $"[GLOBAL MESH CHECK] All local vertices finite: {hasNoInvalidVertices}"
            );

            Debug.Log(
                $"[GLOBAL MESH CHECK] World conversion succeeded: {hasWorldCoordinates}"
            );

            Debug.Log(
                $"[GLOBAL MESH CHECK] FLOOR-relative conversion available: {hasFloorCoordinates}"
            );

            if (hasEnoughVertices &&
                hasTriangles &&
                hasNoInvalidVertices &&
                hasWorldCoordinates)
            {
                Debug.Log(
                    "[GLOBAL MESH] RESULT: GEOMETRY EXTRACTED. " +
                    "Coordinate-frame correctness still needs validation."
                );
            }
            else
            {
                Debug.LogWarning(
                    "[GLOBAL MESH] RESULT: GEOMETRY NEEDS INVESTIGATION."
                );
            }
        }
        catch (Exception exception)
        {
            Debug.LogError(
                $"[GLOBAL MESH] ERROR while retrieving mesh: {exception}"
            );
        }

        Debug.Log("[GLOBAL MESH] ==================================");
    }

    private void LogAnchorData(MRUKAnchor anchor)
    {
        Debug.Log(
            $"[MRUK DATA] ANCHOR: {anchor.name} | " +
            $"Label: {anchor.Label}"
        );

        Debug.Log(
            $"[MRUK DATA] UUID: {anchor.Anchor.Uuid} | " +
            $"Valid Handle: {anchor.HasValidHandle}"
        );

        Debug.Log(
            $"[MRUK DATA] World Position: {FormatVector(anchor.transform.position)} | " +
            $"World Rotation: {FormatVector(anchor.transform.rotation.eulerAngles)}"
        );

        Debug.Log(
            $"[MRUK DATA] Local Position: {FormatVector(anchor.transform.localPosition)} | " +
            $"Local Rotation: {FormatVector(anchor.transform.localRotation.eulerAngles)}"
        );

        string parentName = anchor.ParentAnchor != null
            ? anchor.ParentAnchor.name
            : "None";

        Debug.Log(
            $"[MRUK DATA] Parent Anchor: {parentName} | " +
            $"Child Anchors: {anchor.ChildAnchors.Count}"
        );

        if (anchor.PlaneRect.HasValue)
        {
            Rect plane = anchor.PlaneRect.Value;

            Debug.Log(
                $"[MRUK DATA] Plane Rect: " +
                $"X={plane.x:F4}, Y={plane.y:F4}, " +
                $"Width={plane.width:F4}, Height={plane.height:F4}"
            );
        }
        else
        {
            Debug.Log("[MRUK DATA] Plane Rect: None");
        }

        if (anchor.PlaneBoundary2D != null &&
            anchor.PlaneBoundary2D.Count > 0)
        {
            StringBuilder points = new StringBuilder();

            foreach (Vector2 point in anchor.PlaneBoundary2D)
            {
                if (points.Length > 0)
                    points.Append("; ");

                points.Append(
                    $"({point.x.ToString("F4", CultureInfo.InvariantCulture)}, " +
                    $"{point.y.ToString("F4", CultureInfo.InvariantCulture)})"
                );
            }

            Debug.Log(
                $"[MRUK DATA] Plane Boundary Points: {points}"
            );
        }
        else
        {
            Debug.Log("[MRUK DATA] Plane Boundary Points: None");
        }

        if (anchor.VolumeBounds.HasValue)
        {
            Bounds volume = anchor.VolumeBounds.Value;

            Debug.Log(
                $"[MRUK DATA] Volume Centre: {FormatVector(volume.center)} | " +
                $"Volume Size: {FormatVector(volume.size)}"
            );
        }
        else
        {
            Debug.Log("[MRUK DATA] Volume Bounds: None");
        }
    }

    private bool IsFinite(Vector3 value)
    {
        return
            !float.IsNaN(value.x) &&
            !float.IsNaN(value.y) &&
            !float.IsNaN(value.z) &&
            !float.IsInfinity(value.x) &&
            !float.IsInfinity(value.y) &&
            !float.IsInfinity(value.z);
    }

    private string FormatVector(Vector3 value)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "({0:F4}, {1:F4}, {2:F4})",
            value.x,
            value.y,
            value.z
        );
    }
}
