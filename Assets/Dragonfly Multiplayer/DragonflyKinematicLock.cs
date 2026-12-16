
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody))]
public class DragonflyKinematicLock : MonoBehaviour
{
    private Rigidbody planeBody;

    private void Awake()
    {
        planeBody = GetComponent<Rigidbody>();
        KeepKinematic();
    }

    private void OnEnable()
    {
        if (planeBody == null)
            planeBody = GetComponent<Rigidbody>();

        KeepKinematic();
    }

    private void FixedUpdate()
    {
        KeepKinematic();
    }

    private void LateUpdate()
    {
        KeepKinematic();
    }

    private void KeepKinematic()
    {
        if (planeBody != null && !planeBody.isKinematic)
        {
            planeBody.isKinematic = true;
            Debug.Log(
                "[Dragonfly Kinematic Lock] Aircraft Rigidbody restored to Kinematic."
            );
        }
    }
}
