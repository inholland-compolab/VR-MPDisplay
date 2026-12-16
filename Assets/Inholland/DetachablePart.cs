using UnityEngine;

public class DetachablePart : MonoBehaviour
{
    [Header("Socket")]
    public string socketId;
    public PartSocket targetSocket;
    public Transform detachedParent;

    [Header("Snap Alignment")]
    [Tooltip("Optional child transform on the part that represents the exact mating point.")]
    public Transform partSnapPoint;

    [Header("Components")]
    public Rigidbody rb;

    [Header("State")]
    public bool isAttached = true;
    public bool isGrabbed = false;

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
            Debug.Log($"{name}: targetSocket is NULL");
            return;
        }

        float dist = Vector3.Distance(transform.position, targetSocket.SnapTransform.position);
        Debug.Log($"{name}: release dist={dist:F3}");

        if (dist <= targetSocket.snapDistance)
        {
            Debug.Log($"{name}: Snap condition met");
            AttachToSocketImmediate();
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

        isAttached = true;

        if (rb != null)
        {
            rb.useGravity = false;
            rb.isKinematic = true;
        }

        Transform socketT = targetSocket.SnapTransform;
        Transform partT = (partSnapPoint != null) ? partSnapPoint : transform;

        // Rotate whole object so the part snap point matches socket rotation
        Quaternion deltaRot = socketT.rotation * Quaternion.Inverse(partT.rotation);
        transform.rotation = deltaRot * transform.rotation;

        // Move whole object so the part snap point matches socket position
        Vector3 deltaPos = socketT.position - partT.position;
        transform.position += deltaPos;

        // Keep the aligned world pose, then parent it
        transform.SetParent(socketT, true);

        Debug.Log($"{name}: Attached to {targetSocket.name}");
    }
}