using UnityEngine;

public class PartSocket : MonoBehaviour
{
    public string socketId;
    public float snapDistance = 0.35f;

    [Tooltip("Optional child transform that defines the exact snap pose.")]
    public Transform snapPoint;

    public Transform SnapTransform => snapPoint != null ? snapPoint : transform;
}