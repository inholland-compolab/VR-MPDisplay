/*using System.Collections;
using UnityEngine;

public class DetachablePart : MonoBehaviour
{
    [Header("Socket")]
    public string socketId;
    public PartSocket targetSocket;
    public Transform detachedParent;

    [Header("Snap Alignment")]
    public Transform partSnapPoint;

    [Header("Components")]
    public Rigidbody rb;

    [Header("State")]
    public bool isAttached = true;
    public bool isGrabbed = false;

    private bool snapQueued = false;

    private void Reset()
    {
        rb = GetComponent<Rigidbody>();
    }

    private void Awake()
    {
        if (rb != null)
        {
            rb.useGravity = false;
            rb.isKinematic = true;
        }
    }

    public void OnGrabStarted()
    {
        isGrabbed = true;
        Debug.Log($"{name}: OnGrabStarted called");

        if (isAttached)
        {
            Detach();
        }
    }

    public void OnGrabEnded()
    {
        isGrabbed = false;
        Debug.Log($"{name}: OnGrabEnded called");

        if (targetSocket == null)
        {
            Debug.LogWarning($"{name}: targetSocket is NULL");
            return;
        }

        float dist = Vector3.Distance(transform.position, targetSocket.SnapTransform.position);
        Debug.Log($"{name}: release dist={dist:F3}");

        if (dist <= targetSocket.snapDistance)
        {
            Debug.Log($"{name}: Snap condition met, queueing snap");
            snapQueued = true;
            StartCoroutine(SnapAtEndOfFrame());
        }
        else
        {
            Debug.Log($"{name}: Not snapping, staying detached");

            if (rb != null)
            {
                rb.useGravity = false;
                rb.isKinematic = true;
            }
        }
    }

    private IEnumerator SnapAtEndOfFrame()
    {
        yield return new WaitForEndOfFrame();

        if (snapQueued && !isGrabbed)
        {
            AttachToSocketImmediate();
            snapQueued = false;
        }
    }

    public void Detach()
    {
        isAttached = false;

        if (detachedParent != null)
            transform.SetParent(detachedParent, true);
        else
            transform.SetParent(null, true);

        if (rb != null)
        {
            rb.useGravity = false;
            rb.isKinematic = true;
        }

        Debug.Log($"{name}: Detached. Parent = {(transform.parent ? transform.parent.name : "null")}");
    }

    public void AttachToSocketImmediate()
    {
        if (targetSocket == null) return;

        Transform socketT = targetSocket.SnapTransform;
        Transform partT = partSnapPoint != null ? partSnapPoint : transform;

        if (rb != null)
        {
            rb.useGravity = false;
            rb.isKinematic = true;
        }

        isAttached = true;

        Debug.Log($"{name}: BEFORE snap | objPos={transform.position} objRot={transform.rotation.eulerAngles}");
        Debug.Log($"{name}: socketPos={socketT.position} socketRot={socketT.rotation.eulerAngles}");
        Debug.Log($"{name}: partSnapPos={partT.position} partSnapRot={partT.rotation.eulerAngles}");

        // Rotate whole object so part snap point matches socket rotation
        Quaternion deltaRot = socketT.rotation * Quaternion.Inverse(partT.rotation);
        transform.rotation = deltaRot * transform.rotation;

        // Re-read part anchor after rotation
        partT = partSnapPoint != null ? partSnapPoint : transform;

        // Move whole object so part snap point matches socket position
        Vector3 deltaPos = socketT.position - partT.position;
        transform.position += deltaPos;

        // Parent after alignment, keeping world pose
        transform.SetParent(socketT, true);

        Debug.Log($"{name}: AFTER snap | objPos={transform.position} objRot={transform.rotation.eulerAngles}");
        Debug.Log($"{name}: Attached to {targetSocket.name}");
    }
}*/