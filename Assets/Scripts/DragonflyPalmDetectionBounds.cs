
using System.Collections;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody))]
public class DragonflyPalmDetectionBounds : MonoBehaviour
{
    [Header("Detection Volume")]
    [SerializeField]
    private float padding = 0.10f;

    private BoxCollider detectionVolume;
    private Rigidbody planeBody;

    private IEnumerator Start()
    {
        planeBody = GetComponent<Rigidbody>();

        // Allow Meta's HandGrabInteractable to cache its colliders first.
        yield return null;

        // Create a separate trigger after Meta's collider collection.
        detectionVolume = gameObject.AddComponent<BoxCollider>();
        detectionVolume.isTrigger = true;
        detectionVolume.enabled = true;

        UpdateDetectionBounds();

        Debug.Log(
            "[Dragonfly Palm Detection] Dynamic detection volume created.",
            this);
    }

    private void FixedUpdate()
    {
        if (detectionVolume == null)
            return;

        UpdateDetectionBounds();
    }

    private void UpdateDetectionBounds()
    {
        Collider[] aircraftColliders =
            GetComponentsInChildren<Collider>(true);

        bool initialized = false;
        Bounds localBounds = new Bounds();

        foreach (Collider col in aircraftColliders)
        {
            if (col == null ||
                col == detectionVolume ||
                !col.enabled ||
                !col.gameObject.activeInHierarchy)
            {
                continue;
            }

            Bounds worldBounds = col.bounds;

            Vector3 min = worldBounds.min;
            Vector3 max = worldBounds.max;

            Vector3[] corners =
            {
                new Vector3(min.x, min.y, min.z),
                new Vector3(min.x, min.y, max.z),
                new Vector3(min.x, max.y, min.z),
                new Vector3(min.x, max.y, max.z),
                new Vector3(max.x, min.y, min.z),
                new Vector3(max.x, min.y, max.z),
                new Vector3(max.x, max.y, min.z),
                new Vector3(max.x, max.y, max.z)
            };

            foreach (Vector3 corner in corners)
            {
                Vector3 local =
                    transform.InverseTransformPoint(corner);

                if (!initialized)
                {
                    localBounds = new Bounds(local, Vector3.zero);
                    initialized = true;
                }
                else
                {
                    localBounds.Encapsulate(local);
                }
            }
        }

        if (!initialized)
            return;

        localBounds.Expand(padding * 2f);

        detectionVolume.center = localBounds.center;
        detectionVolume.size = localBounds.size;
    }
}
