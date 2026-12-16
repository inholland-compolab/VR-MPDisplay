
using System;
using System.Collections;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using UnityEngine;

public class DragonflyBoundaryRecovery : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private DragonflyRoomAlignment roomAlignment;
    [SerializeField] private Transform trackingSpace;
    [SerializeField] private Transform headTransform;

    [Header("Guardian Detection")]
    [SerializeField] private float boundaryPollInterval = 0.2f;
    [SerializeField] private float outsideConfirmationTime = 0.5f;
    [SerializeField] private float reentryStableTime = 2.0f;

    [Header("Anchor Matching")]
    [SerializeField] private int minimumMatchedAnchors = 3;
    [SerializeField] private float minimumAnchorSeparation = 0.25f;
    [SerializeField] private float maximumAnchorError = 0.35f;
    [SerializeField] private float maximumRmsError = 0.20f;

    [Header("Correction")]
    [SerializeField] private float minimumCorrectionDistance = 0.01f;
    [SerializeField] private float minimumCorrectionAngle = 0.25f;

    [Header("Recovery Attempts")]
    [SerializeField] private int maximumRecoveryAttempts = 5;
    [SerializeField] private float recoveryRetryInterval = 2.0f;
    [SerializeField] private float roomDataTimeout = 20.0f;

    private readonly List<DragonflyAnchorSnapshot> referenceAnchors =
        new List<DragonflyAnchorSnapshot>();

    private Transform alignmentTarget;

    private bool initialized;
    private bool currentlyOutside;
    private bool recoveryInProgress;

    private float outsideTimer;
    private float insideTimer;

    // Absolute mapping from current room coordinates
    // to the original saved room coordinates.
    private Quaternion previousMappingRotation = Quaternion.identity;
    private Vector3 previousMappingTranslation = Vector3.zero;

    private struct AnchorPair
    {
        public Vector3 referencePosition;
        public Vector3 currentPosition;
    }

    private struct TransformResult
    {
        public Quaternion rotation;
        public Vector3 translation;
        public int inlierCount;
        public float rmsError;
        public float maximumError;
    }

    private void Start()
    {
        if (roomAlignment == null)
            roomAlignment = GetComponent<DragonflyRoomAlignment>();

        if (roomAlignment == null || trackingSpace == null)
        {
            Debug.LogError(
                "[BoundaryRecovery] Missing Room Alignment or Tracking Space.");

            enabled = false;
            return;
        }

        if (headTransform == null && Camera.main != null)
            headTransform = Camera.main.transform;

        if (headTransform == null)
        {
            Debug.LogError(
                "[BoundaryRecovery] Head Transform is missing.");

            enabled = false;
            return;
        }

        alignmentTarget = roomAlignment.AlignmentTarget;

        if (alignmentTarget == null)
        {
            Debug.LogError(
                "[BoundaryRecovery] Alignment Target is missing.");

            enabled = false;
            return;
        }

        StartCoroutine(InitializeRecovery());
        StartCoroutine(BoundaryPolling());
    }

    private IEnumerator InitializeRecovery()
    {
        Debug.Log(
            "[BoundaryRecovery] Waiting for initial alignment.");

        float elapsed = 0f;

        while (enabled && !roomAlignment.AlignmentApplied)
        {
            if (elapsed >= 60f)
            {
                Debug.LogError(
                    "[BoundaryRecovery] Initial alignment did not complete.");

                enabled = false;
                yield break;
            }

            elapsed += 0.5f;
            yield return new WaitForSeconds(0.5f);
        }

        if (!enabled)
            yield break;

        elapsed = 0f;

        while (elapsed < roomDataTimeout)
        {
            if (TryCaptureAnchors(
                    out List<DragonflyAnchorSnapshot> anchors))
            {
                referenceAnchors.Clear();
                referenceAnchors.AddRange(anchors);

                previousMappingRotation = Quaternion.identity;
                previousMappingTranslation = Vector3.zero;

                initialized = true;

                Debug.Log(
                    "[BoundaryRecovery] Original room reference saved. " +
                    "Anchors: " + referenceAnchors.Count);

                yield break;
            }

            elapsed += 1f;
            yield return new WaitForSeconds(1f);
        }

        Debug.LogError(
            "[BoundaryRecovery] Could not save the original room reference. " +
            "Recovery disabled.");

        enabled = false;
    }

    private IEnumerator BoundaryPolling()
    {
        while (enabled)
        {
            if (initialized && !recoveryInProgress)
                CheckBoundaryState();

            yield return new WaitForSeconds(boundaryPollInterval);
        }
    }

    private void CheckBoundaryState()
    {
        if (!OVRManager.boundary.GetConfigured())
            return;

        Vector3[] boundaryPoints =
            OVRManager.boundary.GetGeometry(
                OVRBoundary.BoundaryType.PlayArea);

        if (boundaryPoints == null || boundaryPoints.Length < 3)
            return;

        Vector3 headLocal =
            trackingSpace.InverseTransformPoint(headTransform.position);

        Vector2 headPoint =
            new Vector2(headLocal.x, headLocal.z);

        bool inside =
            IsPointInsidePolygon(headPoint, boundaryPoints);

        if (!inside)
        {
            insideTimer = 0f;
            outsideTimer += boundaryPollInterval;

            if (!currentlyOutside &&
                outsideTimer >= outsideConfirmationTime)
            {
                currentlyOutside = true;

                Debug.Log(
                    "[BoundaryRecovery] Guardian exit detected.");
            }
        }
        else
        {
            outsideTimer = 0f;

            if (currentlyOutside)
            {
                insideTimer += boundaryPollInterval;

                if (insideTimer >= reentryStableTime)
                {
                    currentlyOutside = false;
                    insideTimer = 0f;

                    Debug.Log(
                        "[BoundaryRecovery] Re-entry confirmed.");

                    StartCoroutine(RecoverAfterReentry());
                }
            }
        }
    }

    private IEnumerator RecoverAfterReentry()
    {
        if (recoveryInProgress)
            yield break;

        recoveryInProgress = true;

        for (int attempt = 1;
             attempt <= maximumRecoveryAttempts;
             attempt++)
        {
            Debug.Log(
                "[BoundaryRecovery] Recovery attempt " + attempt +
                " of " + maximumRecoveryAttempts + ".");

            float elapsed = 0f;
            List<DragonflyAnchorSnapshot> currentAnchors = null;

            while (elapsed < roomDataTimeout)
            {
                if (TryCaptureAnchors(out currentAnchors))
                    break;

                elapsed += 1f;
                yield return new WaitForSeconds(1f);
            }

            if (currentAnchors == null)
            {
                Debug.LogWarning(
                    "[BoundaryRecovery] Current MRUK room data unavailable.");

                yield return new WaitForSeconds(recoveryRetryInterval);
                continue;
            }

            if (!TryCalculateMapping(
                    currentAnchors,
                    out TransformResult mapping))
            {
                Debug.LogWarning(
                    "[BoundaryRecovery] Reliable anchor matching failed.");

                yield return new WaitForSeconds(recoveryRetryInterval);
                continue;
            }

            ApplyIncrementalCorrection(mapping);

            recoveryInProgress = false;

            Debug.Log(
                "[BoundaryRecovery] Recovery check completed. " +
                "Matched anchors: " + mapping.inlierCount +
                ", RMS: " + mapping.rmsError.ToString("F3") + " m.");

            yield break;
        }

        recoveryInProgress = false;

        Debug.LogError(
            "[BoundaryRecovery] Recovery failed validation. " +
            "No correction applied.");
    }

    // IMPORTANT:
    // This reads the loaded MRUK room directly.
    // It does not call roomAlignment.TryGetAlignmentData(),
    // because that method also checks whether the headset is
    // physically inside the room's original world bounds.
    private bool TryCaptureAnchors(
        out List<DragonflyAnchorSnapshot> snapshots)
    {
        snapshots = null;

        if (MRUK.Instance == null ||
            MRUK.Instance.Rooms == null ||
            MRUK.Instance.Rooms.Count == 0)
        {
            return false;
        }

        MRUKRoom selectedRoom = null;

        MRUKRoom currentRoom = MRUK.Instance.GetCurrentRoom();

        if (IsSuitableRoom(currentRoom))
        {
            selectedRoom = currentRoom;
        }
        else
        {
            MRUKRoom onlySuitableRoom = null;
            int suitableCount = 0;

            foreach (MRUKRoom candidate in MRUK.Instance.Rooms)
            {
                if (!IsSuitableRoom(candidate))
                    continue;

                suitableCount++;
                onlySuitableRoom = candidate;
            }

            if (suitableCount == 1)
                selectedRoom = onlySuitableRoom;
        }

        if (selectedRoom == null)
            return false;

        List<DragonflyAnchorSnapshot> result =
            new List<DragonflyAnchorSnapshot>();

        HashSet<string> seen = new HashSet<string>();
        bool hasFloor = false;

        foreach (MRUKAnchor anchor in selectedRoom.Anchors)
        {
            if (anchor == null)
                continue;

            string uuid = anchor.Anchor.Uuid.ToString();

            if (string.IsNullOrEmpty(uuid) || seen.Contains(uuid))
                continue;

            seen.Add(uuid);

            string label = anchor.Label.ToString();

            if (label.IndexOf(
                    "FLOOR",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                hasFloor = true;
            }

            Rect? planeRect = anchor.PlaneRect;

            Vector3 position = anchor.transform.position;
            Quaternion rotation = anchor.transform.rotation;

            if (!IsFinite(position))
                continue;

            result.Add(new DragonflyAnchorSnapshot
            {
                uuid = uuid,
                label = label,
                position = position,
                rotation = rotation,
                width = planeRect.HasValue
                    ? planeRect.Value.width
                    : 0f,
                height = planeRect.HasValue
                    ? planeRect.Value.height
                    : 0f
            });
        }

        if (!hasFloor || result.Count < minimumMatchedAnchors)
            return false;

        snapshots = result;

        return true;
    }

    private bool IsSuitableRoom(MRUKRoom room)
    {
        if (room == null || room.Anchors == null)
            return false;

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

    private bool TryCalculateMapping(
        List<DragonflyAnchorSnapshot> currentAnchors,
        out TransformResult bestResult)
    {
        bestResult = new TransformResult();

        List<AnchorPair> pairs = new List<AnchorPair>();

        foreach (DragonflyAnchorSnapshot current in currentAnchors)
        {
            DragonflyAnchorSnapshot reference = null;

            foreach (DragonflyAnchorSnapshot saved in referenceAnchors)
            {
                if (saved.uuid == current.uuid)
                {
                    reference = saved;
                    break;
                }
            }

            if (reference == null)
                continue;

            if (!string.IsNullOrEmpty(reference.label) &&
                !string.IsNullOrEmpty(current.label) &&
                reference.label != current.label)
            {
                continue;
            }

            pairs.Add(new AnchorPair
            {
                referencePosition = reference.position,
                currentPosition = current.position
            });
        }

        if (pairs.Count < minimumMatchedAnchors)
        {
            Debug.LogWarning(
                "[BoundaryRecovery] Matching anchors: " + pairs.Count +
                ". Required: " + minimumMatchedAnchors);

            return false;
        }

        int bestInlierCount = 0;
        float bestRms = float.MaxValue;
        TransformResult candidateBest = new TransformResult();

        // Test possible yaw + translation transforms from
        // every pair of corresponding anchors.
        for (int i = 0; i < pairs.Count; i++)
        {
            for (int j = i + 1; j < pairs.Count; j++)
            {
                Vector3 currentVector =
                    pairs[j].currentPosition - pairs[i].currentPosition;

                Vector3 referenceVector =
                    pairs[j].referencePosition - pairs[i].referencePosition;

                Vector2 currentHorizontal =
                    new Vector2(currentVector.x, currentVector.z);

                Vector2 referenceHorizontal =
                    new Vector2(referenceVector.x, referenceVector.z);

                if (currentHorizontal.magnitude < minimumAnchorSeparation ||
                    referenceHorizontal.magnitude < minimumAnchorSeparation)
                {
                    continue;
                }

                Vector3 currentDirection =
                    new Vector3(
                        currentHorizontal.x,
                        0f,
                        currentHorizontal.y);

                Vector3 referenceDirection =
                    new Vector3(
                        referenceHorizontal.x,
                        0f,
                        referenceHorizontal.y);

                float angle = Vector3.SignedAngle(
                    currentDirection,
                    referenceDirection,
                    Vector3.up);

                Quaternion rotation =
                    Quaternion.AngleAxis(angle, Vector3.up);

                Vector3 translation =
                    pairs[i].referencePosition -
                    rotation * pairs[i].currentPosition;

                TransformResult scored =
                    ScoreTransform(pairs, rotation, translation);

                if (scored.inlierCount > bestInlierCount ||
                    (scored.inlierCount == bestInlierCount &&
                     scored.rmsError < bestRms))
                {
                    bestInlierCount = scored.inlierCount;
                    bestRms = scored.rmsError;
                    candidateBest = scored;
                }
            }
        }

        if (bestInlierCount < minimumMatchedAnchors)
            return false;

        List<AnchorPair> inliers = new List<AnchorPair>();

        foreach (AnchorPair pair in pairs)
        {
            Vector3 predicted =
                candidateBest.rotation * pair.currentPosition +
                candidateBest.translation;

            if (Vector3.Distance(
                    predicted,
                    pair.referencePosition) <= maximumAnchorError)
            {
                inliers.Add(pair);
            }
        }

        if (inliers.Count < minimumMatchedAnchors)
            return false;

        if (!TryFitTransform(
                inliers,
                out Quaternion fittedRotation,
                out Vector3 fittedTranslation))
        {
            return false;
        }

        bestResult = ScoreTransform(
            pairs,
            fittedRotation,
            fittedTranslation);

        if (bestResult.inlierCount < minimumMatchedAnchors ||
            bestResult.rmsError > maximumRmsError)
        {
            return false;
        }

        return true;
    }

    private bool TryFitTransform(
        List<AnchorPair> pairs,
        out Quaternion rotation,
        out Vector3 translation)
    {
        rotation = Quaternion.identity;
        translation = Vector3.zero;

        if (pairs.Count < 2)
            return false;

        Vector3 currentCentre = Vector3.zero;
        Vector3 referenceCentre = Vector3.zero;

        foreach (AnchorPair pair in pairs)
        {
            currentCentre += pair.currentPosition;
            referenceCentre += pair.referencePosition;
        }

        currentCentre /= pairs.Count;
        referenceCentre /= pairs.Count;

        float dot = 0f;
        float cross = 0f;

        foreach (AnchorPair pair in pairs)
        {
            Vector3 current =
                pair.currentPosition - currentCentre;

            Vector3 reference =
                pair.referencePosition - referenceCentre;

            dot += current.x * reference.x +
                   current.z * reference.z;

            cross += current.z * reference.x -
                     current.x * reference.z;
        }

        if (Mathf.Abs(dot) < 0.0001f &&
            Mathf.Abs(cross) < 0.0001f)
        {
            return false;
        }

        float angle =
            Mathf.Atan2(cross, dot) * Mathf.Rad2Deg;

        rotation = Quaternion.AngleAxis(angle, Vector3.up);

        translation =
            referenceCentre - rotation * currentCentre;

        return true;
    }

    private TransformResult ScoreTransform(
        List<AnchorPair> pairs,
        Quaternion rotation,
        Vector3 translation)
    {
        TransformResult result = new TransformResult
        {
            rotation = rotation,
            translation = translation
        };

        float squaredError = 0f;
        float maximumError = 0f;
        int inlierCount = 0;

        foreach (AnchorPair pair in pairs)
        {
            Vector3 predicted =
                rotation * pair.currentPosition + translation;

            float error =
                Vector3.Distance(
                    predicted,
                    pair.referencePosition);

            if (error <= maximumAnchorError)
            {
                inlierCount++;
                squaredError += error * error;
                maximumError = Mathf.Max(maximumError, error);
            }
        }

        result.inlierCount = inlierCount;
        result.maximumError = maximumError;

        result.rmsError = inlierCount > 0
            ? Mathf.Sqrt(squaredError / inlierCount)
            : float.MaxValue;

        return result;
    }

    private void ApplyIncrementalCorrection(TransformResult mapping)
    {
        Quaternion incrementalRotation =
            mapping.rotation *
            Quaternion.Inverse(previousMappingRotation);

        Vector3 incrementalTranslation =
            mapping.translation -
            incrementalRotation * previousMappingTranslation;

        float angle = Quaternion.Angle(
            Quaternion.identity,
            incrementalRotation);

        float distance = incrementalTranslation.magnitude;

        if (distance < minimumCorrectionDistance &&
            angle < minimumCorrectionAngle)
        {
            Debug.Log(
                "[BoundaryRecovery] No meaningful tracking shift detected. " +
                "No correction needed.");

            previousMappingRotation = mapping.rotation;
            previousMappingTranslation = mapping.translation;

            return;
        }

        Vector3 correctedPosition =
            incrementalRotation * alignmentTarget.position +
            incrementalTranslation;

        Quaternion correctedRotation =
            incrementalRotation * alignmentTarget.rotation;

        alignmentTarget.SetPositionAndRotation(
            correctedPosition,
            correctedRotation);

        previousMappingRotation = mapping.rotation;
        previousMappingTranslation = mapping.translation;

        Debug.Log(
            "[BoundaryRecovery] Local rig correction applied. " +
            "Translation: " + distance.ToString("F3") +
            " m; rotation: " + angle.ToString("F2") + " degrees.");
    }

    private static bool IsPointInsidePolygon(
        Vector2 point,
        Vector3[] polygon)
    {
        bool inside = false;

        for (int i = 0, j = polygon.Length - 1;
             i < polygon.Length;
             j = i++)
        {
            Vector2 a =
                new Vector2(polygon[i].x, polygon[i].z);

            Vector2 b =
                new Vector2(polygon[j].x, polygon[j].z);

            bool intersects =
                ((a.y > point.y) != (b.y > point.y)) &&
                (point.x <
                 (b.x - a.x) * (point.y - a.y) /
                 (b.y - a.y + 0.000001f) + a.x);

            if (intersects)
                inside = !inside;
        }

        return inside;
    }

    private static bool IsFinite(Vector3 point)
    {
        return
            !float.IsNaN(point.x) && !float.IsInfinity(point.x) &&
            !float.IsNaN(point.y) && !float.IsInfinity(point.y) &&
            !float.IsNaN(point.z) && !float.IsInfinity(point.z);
    }
}
