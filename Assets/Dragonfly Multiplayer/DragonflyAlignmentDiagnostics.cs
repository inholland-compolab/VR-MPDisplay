
using System.Collections;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.SceneManagement;

[DisallowMultipleComponent]
[RequireComponent(typeof(DragonflyRoomAlignment))]
public class DragonflyAlignmentDiagnostics : MonoBehaviour
{
    [Header("Diagnostic Output")]
    [SerializeField] private bool logRoomAnchors = true;
    [SerializeField, Min(1)] private int maximumAnchorsPerRoom = 250;
    [SerializeField] private bool logXRDevices = true;

    private DragonflyRoomAlignment roomAlignment;
    private bool initialReportStarted;

    private void Awake()
    {
        roomAlignment = GetComponent<DragonflyRoomAlignment>();
        Debug.Log("[ALIGNMENT-DIAG] Diagnostics component initialised.", this);
    }

    private IEnumerator Start()
    {
        if (initialReportStarted)
            yield break;

        initialReportStarted = true;
        LogDiagnosticReport("APPLICATION START");

        float start = Time.realtimeSinceStartup;

        while (MRUK.Instance == null ||
               MRUK.Instance.Rooms == null ||
               MRUK.Instance.Rooms.Count == 0)
        {
            if (Time.realtimeSinceStartup - start >= 60f)
            {
                Debug.LogError(
                    "[ALIGNMENT-DIAG] MRUK did not load a room within 60 seconds.",
                    this);
                yield break;
            }

            yield return null;
        }

        LogDiagnosticReport("MRUK ROOM DATA AVAILABLE");
    }

    public void LogDiagnosticReport(string stage)
    {
        Debug.Log("========== [ALIGNMENT-DIAG] " + stage + " ==========");

        LogDeviceAndApplication();
        LogNetworkState();
        LogTrackingHierarchy();
        LogXRDevices();
        LogMRUKRooms();

        Debug.Log("========== [ALIGNMENT-DIAG] END " + stage + " ==========");
    }

    private void LogDeviceAndApplication()
    {
        Debug.Log(
            "[ALIGNMENT-DIAG] APP version=" + Application.version +
            ", Unity=" + Application.unityVersion +
            ", platform=" + Application.platform +
            ", scene=" + SceneManager.GetActiveScene().name +
            ", deviceType=" + SystemInfo.deviceType +
            ", device=" + SystemInfo.deviceModel +
            ", OS=" + SystemInfo.operatingSystem +
            ", processor=" + SystemInfo.processorType +
            ", processorCount=" + SystemInfo.processorCount +
            ", RAM_MB=" + SystemInfo.systemMemorySize +
            ", GPU=" + SystemInfo.graphicsDeviceName +
            ", GPU_memory_MB=" + SystemInfo.graphicsMemorySize,
            this);
    }

    private void LogNetworkState()
    {
        NetworkManager manager = NetworkManager.Singleton;

        if (manager == null)
        {
            Debug.Log(
                "[ALIGNMENT-DIAG] NGO NetworkManager.Singleton is NULL.",
                this);
            return;
        }

        string connected = "none";

        if (manager.ConnectedClients != null)
            connected = string.Join(",", manager.ConnectedClients.Keys);

        Debug.Log(
            "[ALIGNMENT-DIAG] NGO listening=" + manager.IsListening +
            ", IsServer=" + manager.IsServer +
            ", IsClient=" + manager.IsClient +
            ", IsHost=" + manager.IsHost +
            ", LocalClientId=" + manager.LocalClientId +
            ", ServerClientId=" +
            Unity.Netcode.NetworkManager.ServerClientId +
            ", ConnectedClientIds=" + connected,
            this);
    }

    private void LogTrackingHierarchy()
    {
        if (roomAlignment == null)
        {
            Debug.LogError(
                "[ALIGNMENT-DIAG] DragonflyRoomAlignment reference is NULL.",
                this);
            return;
        }

        Transform tracking = roomAlignment.TrackingSpace;
        Transform target = roomAlignment.AlignmentTarget;

        Debug.Log(
            "[ALIGNMENT-DIAG] RoomAlignment object=" + GetPath(transform) +
            ", TrackingSpace=" +
            (tracking != null ? GetPath(tracking) : "NULL") +
            ", AlignmentTarget=" +
            (target != null ? GetPath(target) : "NULL") +
            ", AlignmentApplied=" + roomAlignment.AlignmentApplied,
            this);

        LogTransformChain("TRACKING SPACE", tracking);
        LogTransformChain("ALIGNMENT TARGET", target);

        Camera main = Camera.main;

        Debug.Log(
            "[ALIGNMENT-DIAG] Camera.main=" +
            (main != null ? GetPath(main.transform) : "NULL") +
            (main != null
                ? ", enabled=" + main.enabled + ", tag=" + main.tag
                : ""),
            this);

        if (tracking != null)
        {
            Camera[] cameras =
                tracking.GetComponentsInChildren<Camera>(true);

            Debug.Log(
                "[ALIGNMENT-DIAG] Cameras under TrackingSpace=" +
                cameras.Length,
                this);

            foreach (Camera camera in cameras)
            {
                if (camera != null)
                {
                    Debug.Log(
                        "[ALIGNMENT-DIAG] Camera path=" +
                        GetPath(camera.transform) +
                        ", enabled=" + camera.enabled +
                        ", active=" + camera.gameObject.activeInHierarchy +
                        ", worldPos=" + camera.transform.position +
                        ", worldRot=" +
                        camera.transform.rotation.eulerAngles,
                        this);
                }
            }
        }
    }

    private void LogTransformChain(string label, Transform value)
    {
        if (value == null)
        {
            Debug.Log(
                "[ALIGNMENT-DIAG] " + label + " transform is NULL.",
                this);
            return;
        }

        Transform current = value;
        int depth = 0;

        while (current != null && depth < 12)
        {
            Debug.Log(
                "[ALIGNMENT-DIAG] " + label +
                " chain[" + depth + "]=" + current.name +
                ", localPos=" + current.localPosition +
                ", localRot=" + current.localRotation.eulerAngles +
                ", localScale=" + current.localScale +
                ", worldPos=" + current.position +
                ", worldRot=" + current.rotation.eulerAngles +
                ", lossyScale=" + current.lossyScale,
                this);

            current = current.parent;
            depth++;
        }
    }

    private void LogXRDevices()
    {
        if (!logXRDevices)
            return;

        List<InputDevice> devices = new List<InputDevice>();
        InputDevices.GetDevices(devices);

        Debug.Log(
            "[ALIGNMENT-DIAG] XR input devices found=" +
            devices.Count,
            this);

        foreach (InputDevice device in devices)
        {
            Vector3 position;
            Quaternion rotation;

            bool hasPosition = device.TryGetFeatureValue(
                CommonUsages.devicePosition,
                out position);

            bool hasRotation = device.TryGetFeatureValue(
                CommonUsages.deviceRotation,
                out rotation);

            Debug.Log(
                "[ALIGNMENT-DIAG] XR device name=" + device.name +
                ", manufacturer=" + device.manufacturer +
                ", characteristics=" + device.characteristics +
                ", valid=" + device.isValid +
                ", hasPosition=" + hasPosition +
                (hasPosition ? ", position=" + position : "") +
                ", hasRotation=" + hasRotation +
                (hasRotation ? ", rotation=" + rotation.eulerAngles : ""),
                this);
        }
    }

    private void LogMRUKRooms()
    {
        if (MRUK.Instance == null ||
            MRUK.Instance.Rooms == null)
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] MRUK instance or room list is NULL.",
                this);
            return;
        }

        MRUKRoom currentRoom = MRUK.Instance.GetCurrentRoom();

        Transform tracking =
            roomAlignment != null
                ? roomAlignment.TrackingSpace
                : null;

        Camera headCamera = Camera.main;

        if ((headCamera == null ||
             (tracking != null &&
              !headCamera.transform.IsChildOf(tracking))) &&
            tracking != null)
        {
            Camera[] cameras =
                tracking.GetComponentsInChildren<Camera>(true);

            foreach (Camera camera in cameras)
            {
                if (camera != null && camera.enabled)
                {
                    headCamera = camera;
                    break;
                }
            }
        }

        Vector3 headPosition =
            headCamera != null
                ? headCamera.transform.position
                : Vector3.zero;

        Debug.Log(
            "[ALIGNMENT-DIAG] MRUK rooms=" +
            MRUK.Instance.Rooms.Count +
            ", currentRoom=" +
            (currentRoom != null ? currentRoom.name : "NULL") +
            ", headCamera=" +
            (headCamera != null
                ? GetPath(headCamera.transform)
                : "NULL") +
            ", headWorldPosition=" + headPosition,
            this);

        for (int roomIndex = 0;
             roomIndex < MRUK.Instance.Rooms.Count;
             roomIndex++)
        {
            MRUKRoom room = MRUK.Instance.Rooms[roomIndex];

            if (room == null)
            {
                Debug.LogWarning(
                    "[ALIGNMENT-DIAG] Room[" + roomIndex + "] is NULL.",
                    this);
                continue;
            }

            bool hasFloor = false;
            bool containsHead = false;

            if (headCamera != null)
            {
                try
                {
                    containsHead =
                        room.IsPositionInRoom(headPosition, false);
                }
                catch (System.Exception exception)
                {
                    Debug.LogWarning(
                        "[ALIGNMENT-DIAG] IsPositionInRoom exception for " +
                        room.name + ": " + exception.Message,
                        this);
                }
            }

            if (room.Anchors != null)
            {
                foreach (MRUKAnchor anchor in room.Anchors)
                {
                    if (anchor != null &&
                        anchor.Label.ToString().IndexOf(
                            "FLOOR",
                            System.StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        hasFloor = true;
                    }
                }
            }

            Debug.Log(
                "[ALIGNMENT-DIAG] ROOM[" + roomIndex + "] name=" +
                room.name +
                ", current=" + (room == currentRoom) +
                ", hasFloor=" + hasFloor +
                ", containsHead=" + containsHead +
                ", anchorCount=" +
                (room.Anchors != null ? room.Anchors.Count : -1) +
                ", worldPos=" + room.transform.position +
                ", worldRot=" + room.transform.rotation.eulerAngles +
                ", parent=" +
                (room.transform.parent != null
                    ? room.transform.parent.name
                    : "NULL"),
                this);

            if (!logRoomAnchors || room.Anchors == null)
                continue;

            int limit = Mathf.Min(
                room.Anchors.Count,
                maximumAnchorsPerRoom);

            for (int anchorIndex = 0;
                 anchorIndex < limit;
                 anchorIndex++)
            {
                MRUKAnchor anchor = room.Anchors[anchorIndex];

                if (anchor == null)
                {
                    Debug.LogWarning(
                        "[ALIGNMENT-DIAG] ROOM[" + roomIndex +
                        "] anchor[" + anchorIndex + "] is NULL.",
                        this);
                    continue;
                }

                Rect? plane = anchor.PlaneRect;

                string dimensions = plane.HasValue
                    ? plane.Value.width.ToString("F3") +
                      " x " +
                      plane.Value.height.ToString("F3")
                    : "no plane rect";

                string uuid = anchor.Anchor.Uuid.ToString();
                Mesh mesh = anchor.GlobalMesh;

                Debug.Log(
                    "[ALIGNMENT-DIAG] ROOM[" + roomIndex +
                    "] ANCHOR[" + anchorIndex + "]" +
                    " label=" + anchor.Label +
                    ", uuid=" + uuid +
                    ", dimensions=" + dimensions +
                    ", worldPos=" + anchor.transform.position +
                    ", worldRot=" +
                    anchor.transform.rotation.eulerAngles +
                    ", localPos=" + anchor.transform.localPosition +
                    ", localRot=" +
                    anchor.transform.localRotation.eulerAngles +
                    ", path=" + GetPath(anchor.transform) +
                    ", meshVertices=" +
                    (mesh != null ? mesh.vertexCount : 0),
                    this);
            }

            if (room.Anchors.Count > limit)
            {
                Debug.LogWarning(
                    "[ALIGNMENT-DIAG] Room " + room.name +
                    " has " + (room.Anchors.Count - limit) +
                    " additional anchors not printed due to " +
                    "maximumAnchorsPerRoom.",
                    this);
            }
        }
    }

    private string GetPath(Transform value)
    {
        if (value == null)
            return "NULL";

        string path = value.name;
        Transform parent = value.parent;
        int depth = 0;

        while (parent != null && depth < 20)
        {
            path = parent.name + "/" + path;
            parent = parent.parent;
            depth++;
        }

        return path;
    }
}
