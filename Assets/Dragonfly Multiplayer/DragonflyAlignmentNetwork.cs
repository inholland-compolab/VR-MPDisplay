
using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class DragonflyAlignmentNetwork : NetworkBehaviour
{
    [Header("Room Alignment")]
    [SerializeField] private DragonflyRoomAlignment roomAlignment;

    [Header("Player Spawn")]
    [SerializeField] private DragonflyMultiplayerSpawn multiplayerSpawn;

    [Header("Startup")]
    [SerializeField] private float alignmentStartDelay = 3f;
    [SerializeField] private float roomLoadTimeout = 60f;
    [SerializeField] private float requestRetryInterval = 5f;

    [Header("Anchor Selection")]
    [SerializeField] private int maximumAnchorsForMatching = 20;
    [SerializeField] private float minimumAnchorSeparation = 0.25f;

    [Header("Geometric Anchor Matching")]
    [SerializeField] private float maximumAnchorDimensionDifference = 1.0f;
    [SerializeField] private float maximumAnchorOrientationDifference = 35f;
    [SerializeField] private int minimumAnchorMatches = 3;

    [Header("Pairwise Distance Matching")]
    private const int RansacIterations = 10000;
    [SerializeField] private float pairwiseDistanceTolerance = 0.35f;
    [SerializeField] private float relativeDistanceTolerance = 0.08f;
    [SerializeField] private float maximumAnchorResidual = 0.35f;

    [Header("Geometric Spread")]
    [SerializeField] private float minimumHorizontalAnchorSpread = 1.0f;
    [SerializeField] private float minimumSecondarySpread = 0.35f;

    [Serializable]
    private class AlignmentPacket
    {
        public DragonflyAnchorSnapshot[] anchors;
        public Vector3[] meshPoints;
    }

    private class AnchorMatch
    {
        public int clientIndex;
        public int hostIndex;
        public float dimensionDifference;
        public bool sameLabel;
    }

    private class ScoredMatch
    {
        public AnchorMatch match;
        public float residual;
    }

    private class TransformScore
    {
        public Quaternion rotation;
        public Vector3 translation;
        public List<AnchorMatch> inliers = new List<AnchorMatch>();
        public float rms = float.MaxValue;
        public int orientationRejected;
        public int residualRejected;
        public int candidatesEvaluated;
    }

    private AlignmentPacket localPacket;
    private string cachedHostPacketJson;

    private readonly HashSet<ulong> pendingClientRequests =
        new HashSet<ulong>();

    private bool alignmentCompleted;
    private bool alignmentFailed;
    private bool alignmentProcessing;
    private bool hostResponseInProgress;
    private DragonflyAlignmentDiagnostics diagnostics;

    // ---------------------------------------------------------------------
    // NETWORK LIFECYCLE
    // ---------------------------------------------------------------------

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (roomAlignment == null || multiplayerSpawn == null)
        {
            Debug.LogError(
                "[ALIGNMENT] Room Alignment or Multiplayer Spawn reference is missing.",
                this);
            return;
        }

        diagnostics = roomAlignment.GetComponent<DragonflyAlignmentDiagnostics>();
        Debug.Log(
            "[ALIGNMENT-DIAG] Network alignment spawned. Role=" +
            (IsServer ? "HOST" : "CLIENT") +
            ", LocalClientId=" + (NetworkManager != null ? NetworkManager.LocalClientId.ToString() : "unavailable") +
            ", NetworkObjectId=" + NetworkObjectId +
            ", RoomAlignment=" + roomAlignment.name +
            ", MultiplayerSpawn=" + multiplayerSpawn.name +
            ", Diagnostics=" + (diagnostics != null ? "attached" : "MISSING"),
            this);

        if (diagnostics != null)
            diagnostics.LogDiagnosticReport(IsServer ? "NETWORK HOST SPAWN" : "NETWORK CLIENT SPAWN");
        else
            Debug.LogError(
                "[ALIGNMENT-DIAG] DragonflyAlignmentDiagnostics is missing. Attach it to the same GameObject as DragonflyRoomAlignment.",
                this);

        if (IsServer)
        {
            Debug.Log(
                "[ALIGNMENT] Host is the reference coordinate system.",
                this);
        }

        if (IsClient && !IsServer)
            StartCoroutine(PrepareClientAlignment());
    }

    public override void OnNetworkDespawn()
    {
        StopAllCoroutines();

        pendingClientRequests.Clear();
        hostResponseInProgress = false;
        alignmentProcessing = false;
        alignmentFailed = false;

        base.OnNetworkDespawn();
    }

    // ---------------------------------------------------------------------
    // CLIENT STARTUP
    // ---------------------------------------------------------------------

    private IEnumerator PrepareClientAlignment()
    {
        float startTime = Time.realtimeSinceStartup;

        while (!roomAlignment.IsRoomLoaded ||
               !multiplayerSpawn.HasSpawned)
        {
            if (Time.realtimeSinceStartup - startTime > roomLoadTimeout)
            {
                Debug.LogError(
                    "[ALIGNMENT] Client startup timeout. Room: " +
                    roomAlignment.IsRoomLoaded +
                    ", spawn ready: " + multiplayerSpawn.HasSpawned,
                    this);
                yield break;
            }

            yield return null;
        }

        yield return new WaitForSecondsRealtime(alignmentStartDelay);

        localPacket = BuildLocalPacket();
        LogPacket("CLIENT LOCAL PACKET", localPacket);

        if (diagnostics != null)
            diagnostics.LogDiagnosticReport("CLIENT PACKET CAPTURED");

        if (!IsUsablePacket(localPacket))
        {
            Debug.LogError(
                "[ALIGNMENT] Client room does not contain a valid floor anchor.",
                this);
            yield break;
        }

        Debug.Log(
            "[ALIGNMENT] Client room data ready. Selected anchors: " +
            CountMatchingAnchors(localPacket.anchors) +
            ". Requesting host reference data.",
            this);

        while (!alignmentCompleted &&
               !alignmentFailed &&
               IsSpawned &&
               IsClient &&
               !IsServer)
        {
            RequestHostAlignmentDataRpc();

            float waitStarted = Time.realtimeSinceStartup;

            while (!alignmentCompleted &&
                   Time.realtimeSinceStartup - waitStarted <
                   requestRetryInterval)
            {
                yield return null;
            }
        }
    }

    // ---------------------------------------------------------------------
    // PACKET CREATION AND ANCHOR SELECTION
    // ---------------------------------------------------------------------

    private AlignmentPacket BuildLocalPacket()
    {
        List<DragonflyAnchorSnapshot> snapshots;
        Vector3[] meshPoints;

        if (!roomAlignment.TryGetAlignmentData(
                out snapshots,
                out meshPoints))
            return null;

        if (snapshots == null)
            return null;

        DragonflyAnchorSnapshot floor =
            FindFloor(snapshots.ToArray());

        List<DragonflyAnchorSnapshot> selected =
            SelectDistributedAnchors(snapshots);

        if (floor != null && !selected.Contains(floor))
            selected.Insert(0, floor);

        AlignmentPacket packet = new AlignmentPacket
        {
            anchors = selected.ToArray(),
            meshPoints = meshPoints ?? Array.Empty<Vector3>()
        };

        Debug.Log(
            "[ALIGNMENT-DIAG] Local packet built. Raw MRUK anchors=" + snapshots.Count +
            ", selected packet anchors=" + packet.anchors.Length +
            ", non-floor matching anchors=" + CountMatchingAnchors(packet.anchors) +
            ", mesh samples=" + packet.meshPoints.Length +
            ", floor present=" + (FindFloor(packet.anchors) != null),
            this);

        return packet;
    }

    private List<DragonflyAnchorSnapshot> SelectDistributedAnchors(
        List<DragonflyAnchorSnapshot> allAnchors)
    {
        List<DragonflyAnchorSnapshot> candidates =
            new List<DragonflyAnchorSnapshot>();

        foreach (DragonflyAnchorSnapshot anchor in allAnchors)
        {
            if (!IsUsableAnchorForMatching(anchor))
                continue;

            candidates.Add(anchor);
        }

        List<DragonflyAnchorSnapshot> selected =
            new List<DragonflyAnchorSnapshot>();

        if (candidates.Count == 0)
            return selected;

        int targetCount = Mathf.Min(
            maximumAnchorsForMatching,
            candidates.Count);

        if (targetCount <= 0)
            return selected;

        Vector3 centre = Vector3.zero;

        foreach (DragonflyAnchorSnapshot anchor in candidates)
            centre += anchor.position;

        centre /= candidates.Count;

        DragonflyAnchorSnapshot first = candidates[0];
        float greatestDistance = -1f;

        foreach (DragonflyAnchorSnapshot anchor in candidates)
        {
            float distance =
                (anchor.position - centre).sqrMagnitude;

            if (distance > greatestDistance)
            {
                greatestDistance = distance;
                first = anchor;
            }
        }

        selected.Add(first);

        while (selected.Count < targetCount)
        {
            DragonflyAnchorSnapshot bestCandidate = null;
            float bestMinimumDistance = -1f;

            foreach (DragonflyAnchorSnapshot candidate in candidates)
            {
                if (selected.Contains(candidate))
                    continue;

                float minimumDistance = float.MaxValue;

                foreach (DragonflyAnchorSnapshot existing in selected)
                {
                    float distance =
                        Vector3.Distance(
                            candidate.position,
                            existing.position);

                    minimumDistance = Mathf.Min(
                        minimumDistance,
                        distance);
                }

                if (minimumDistance > bestMinimumDistance)
                {
                    bestMinimumDistance = minimumDistance;
                    bestCandidate = candidate;
                }
            }

            if (bestCandidate == null)
                break;

            if (bestMinimumDistance < minimumAnchorSeparation)
                break;

            selected.Add(bestCandidate);
        }

        return selected;
    }

    private int CountMatchingAnchors(
        DragonflyAnchorSnapshot[] anchors)
    {
        if (anchors == null)
            return 0;

        int count = 0;

        foreach (DragonflyAnchorSnapshot anchor in anchors)
        {
            if (IsUsableAnchorForMatching(anchor))
                count++;
        }

        return count;
    }

    private bool IsUsablePacket(AlignmentPacket packet)
    {
        return packet != null &&
               packet.anchors != null &&
               FindFloor(packet.anchors) != null;
    }

    // ---------------------------------------------------------------------
    // HOST REQUEST QUEUE AND CLIENT-SPECIFIC RESPONSES
    // ---------------------------------------------------------------------

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestHostAlignmentDataRpc(
        RpcParams rpcParams = default)
    {
        if (!IsServer || NetworkManager == null)
            return;

        ulong requestingClient =
            rpcParams.Receive.SenderClientId;

        if (requestingClient == NetworkManager.ServerClientId)
            return;

        if (!NetworkManager.ConnectedClients.ContainsKey(
                requestingClient))
            return;

        if (!string.IsNullOrEmpty(cachedHostPacketJson))
        {
            SendHostAlignmentDataRpc(
                cachedHostPacketJson,
                RpcTarget.Single(
                    requestingClient,
                    RpcTargetUse.Temp));

            Debug.Log(
                "[ALIGNMENT] Sent cached host alignment data to client " +
                requestingClient + ".",
                this);

            return;
        }

        pendingClientRequests.Add(requestingClient);

        if (!hostResponseInProgress)
            StartCoroutine(PrepareHostAlignmentData());
    }

    private IEnumerator PrepareHostAlignmentData()
    {
        hostResponseInProgress = true;

        float startTime = Time.realtimeSinceStartup;

        while (!roomAlignment.IsRoomLoaded)
        {
            if (Time.realtimeSinceStartup - startTime > roomLoadTimeout)
            {
                Debug.LogError(
                    "[ALIGNMENT] Host timed out waiting for its room.",
                    this);

                hostResponseInProgress = false;
                pendingClientRequests.Clear();
                yield break;
            }

            yield return null;
        }

        AlignmentPacket hostPacket = BuildLocalPacket();
        LogPacket("HOST REFERENCE PACKET", hostPacket);

        if (diagnostics != null)
            diagnostics.LogDiagnosticReport("HOST REFERENCE PACKET CAPTURED");

        if (!IsUsablePacket(hostPacket))
        {
            Debug.LogError(
                "[ALIGNMENT] Host room does not contain a valid floor anchor.",
                this);

            hostResponseInProgress = false;
            pendingClientRequests.Clear();
            yield break;
        }

        cachedHostPacketJson = JsonUtility.ToJson(hostPacket);

        if (string.IsNullOrEmpty(cachedHostPacketJson))
        {
            Debug.LogError(
                "[ALIGNMENT] Could not serialize host room data.",
                this);

            hostResponseInProgress = false;
            pendingClientRequests.Clear();
            yield break;
        }

        List<ulong> clientsToRespondTo =
            new List<ulong>(pendingClientRequests);

        pendingClientRequests.Clear();

        foreach (ulong clientId in clientsToRespondTo)
        {
            if (NetworkManager == null ||
                !NetworkManager.ConnectedClients.ContainsKey(clientId))
                continue;

            SendHostAlignmentDataRpc(
                cachedHostPacketJson,
                RpcTarget.Single(clientId, RpcTargetUse.Temp));

            Debug.Log(
                "[ALIGNMENT] Sent host reference data to client " +
                clientId + ".",
                this);
        }

        Debug.Log(
            "[ALIGNMENT] Host reference packet cached. Anchors: " +
            CountMatchingAnchors(hostPacket.anchors) +
            ", JSON characters: " + cachedHostPacketJson.Length,
            this);

        hostResponseInProgress = false;
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void SendHostAlignmentDataRpc(
        string json,
        RpcParams rpcParams = default)
    {
        if (alignmentCompleted ||
            alignmentFailed ||
            alignmentProcessing ||
            roomAlignment == null ||
            localPacket == null)
            return;

        if (string.IsNullOrEmpty(json))
        {
            Debug.LogError(
                "[ALIGNMENT] Received empty host data.",
                this);
            return;
        }

        Debug.Log(
            "[ALIGNMENT-DIAG] Host alignment JSON received. Characters=" + json.Length +
            ", sender-targeted RPC accepted, localPacketAnchors=" +
            (localPacket.anchors != null ? localPacket.anchors.Length : 0),
            this);
        StartCoroutine(ProcessHostAlignmentData(json));
    }

    // ---------------------------------------------------------------------
    // CLIENT DATA PROCESSING
    // ---------------------------------------------------------------------

    private IEnumerator ProcessHostAlignmentData(string json)
    {
        alignmentProcessing = true;

        float startTime = Time.realtimeSinceStartup;

        while (!roomAlignment.IsRoomLoaded ||
               !multiplayerSpawn.HasSpawned)
        {
            if (Time.realtimeSinceStartup - startTime > roomLoadTimeout)
            {
                Debug.LogError(
                    "[ALIGNMENT] Client timed out waiting for room or connection.",
                    this);

                alignmentProcessing = false;
                yield break;
            }

            yield return null;
        }

        AlignmentPacket hostPacket;

        if (!TryDeserializePacket(json, out hostPacket))
        {
            Debug.LogError(
                "[ALIGNMENT] Could not deserialize host alignment data.",
                this);

            alignmentProcessing = false;
            yield break;
        }

        LogPacket("RECEIVED HOST PACKET", hostPacket);
        LogPacket("CLIENT PACKET USED FOR MATCHING", localPacket);

        if (!IsUsablePacket(hostPacket) ||
            !IsUsablePacket(localPacket))
        {
            Debug.LogError(
                "[ALIGNMENT] Host or client room data failed validation.",
                this);

            alignmentProcessing = false;
            yield break;
        }

        CalculateAndApplyAlignment(hostPacket, localPacket);

        alignmentProcessing = false;
    }

    private bool TryDeserializePacket(
        string json,
        out AlignmentPacket packet)
    {
        packet = null;

        try
        {
            packet = JsonUtility.FromJson<AlignmentPacket>(json);
            return packet != null;
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "[ALIGNMENT] Packet deserialization exception: " +
                exception.Message,
                this);
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // FLOOR-BASED INITIAL TRANSFORMATION
    // ---------------------------------------------------------------------

    private void CalculateAndApplyAlignment(
        AlignmentPacket hostPacket,
        AlignmentPacket clientPacket)
    {
        DragonflyAnchorSnapshot hostFloor =
            FindFloor(hostPacket.anchors);

        DragonflyAnchorSnapshot clientFloor =
            FindFloor(clientPacket.anchors);

        Debug.Log(
            "[ALIGNMENT-DIAG] FLOOR comparison. HostFloor=" +
            (hostFloor != null ? "pos=" + hostFloor.position + ", rot=" + hostFloor.rotation.eulerAngles : "MISSING") +
            "; ClientFloor=" +
            (clientFloor != null ? "pos=" + clientFloor.position + ", rot=" + clientFloor.rotation.eulerAngles : "MISSING"),
            this);

        if (hostFloor == null || clientFloor == null)
        {
            Debug.LogError(
                "[ALIGNMENT] Floor anchor missing.",
                this);
            alignmentFailed = true;
            return;
        }

        // Keep the FLOOR estimate as a fallback and diagnostic reference.
        // It is no longer used to restrict which additional anchors can match.
        Vector3 hostAxis = Vector3.ProjectOnPlane(
            hostFloor.rotation * Vector3.right,
            Vector3.up);

        Vector3 clientAxis = Vector3.ProjectOnPlane(
            clientFloor.rotation * Vector3.right,
            Vector3.up);

        Quaternion floorRotation = Quaternion.identity;
        Vector3 floorTranslation = Vector3.zero;
        bool floorEstimateValid =
            hostAxis.sqrMagnitude >= 0.0001f &&
            clientAxis.sqrMagnitude >= 0.0001f;

        Debug.Log(
            "[ALIGNMENT-DIAG] FLOOR axis magnitudes. host=" + hostAxis.magnitude.ToString("F5") +
            ", client=" + clientAxis.magnitude.ToString("F5") +
            ", floorEstimateInitiallyValid=" + floorEstimateValid,
            this);

        if (floorEstimateValid)
        {
            hostAxis.Normalize();
            clientAxis.Normalize();

            float yaw = Vector3.SignedAngle(
                clientAxis,
                hostAxis,
                Vector3.up);

            floorRotation = Quaternion.AngleAxis(yaw, Vector3.up);

            floorTranslation =
                hostFloor.position -
                floorRotation * clientFloor.position;

            floorEstimateValid = IsFinite(floorTranslation);

            Debug.Log(
                "[ALIGNMENT-DIAG] FLOOR estimate calculation. yaw=" + yaw.ToString("F4") +
                ", translation=" + floorTranslation +
                ", valid=" + floorEstimateValid,
                this);

            if (floorEstimateValid)
            {
                Debug.Log(
                    "[ALIGNMENT] FLOOR reference estimate: yaw=" +
                    yaw.ToString("F3") +
                    " degrees, translation=" + floorTranslation,
                    this);
            }
        }

        Quaternion finalRotation;
        Vector3 finalTranslation;
        int matchCount;
        float geometricRms;

        bool geometricAlignmentFound = TryFindGeometricAlignment(
            hostPacket.anchors,
            clientPacket.anchors,
            out finalRotation,
            out finalTranslation,
            out matchCount,
            out geometricRms);

        if (geometricAlignmentFound)
        {
            Debug.Log(
                "[ALIGNMENT] INDEPENDENT GEOMETRIC ALIGNMENT ACCEPTED. " +
                "Matches: " + matchCount +
                ", RMS: " + geometricRms.ToString("F3") + "m.",
                this);
        }
        else
        {
            if (diagnostics != null)
                diagnostics.LogDiagnosticReport("INDEPENDENT GEOMETRIC MATCHING FAILED");

            // The FLOOR estimate is only accepted if it independently agrees
            // with enough additional anchors distributed across the room.
            bool validatedFloorFallback = false;
            TransformScore floorScore = null;

            List<AnchorMatch> candidates =
                BuildCandidateMatches(
                    hostPacket.anchors,
                    clientPacket.anchors);

            if (floorEstimateValid && candidates.Count >= minimumAnchorMatches)
            {
                floorScore = ScoreTransform(
                    candidates,
                    clientPacket.anchors,
                    hostPacket.anchors,
                    floorRotation,
                    floorTranslation);

                List<Vector3> floorClientPoints = new List<Vector3>();
                List<Vector3> floorHostPoints = new List<Vector3>();

                foreach (AnchorMatch match in floorScore.inliers)
                {
                    floorClientPoints.Add(
                        clientPacket.anchors[match.clientIndex].position);

                    floorHostPoints.Add(
                        hostPacket.anchors[match.hostIndex].position);
                }

                bool floorClientSpread = HasUsefulHorizontalSpread(floorClientPoints);
                bool floorHostSpread = HasUsefulHorizontalSpread(floorHostPoints);
                validatedFloorFallback =
                    floorScore.inliers.Count >= minimumAnchorMatches &&
                    floorScore.rms <= maximumAnchorResidual &&
                    floorClientSpread &&
                    floorHostSpread;

                Debug.Log(
                    "[ALIGNMENT-DIAG] FLOOR FALLBACK VALIDATION. candidates=" + candidates.Count +
                    ", inliers=" + floorScore.inliers.Count +
                    ", minimumInliers=" + minimumAnchorMatches +
                    ", RMS=" + floorScore.rms.ToString("F4") +
                    ", maximumRMS=" + maximumAnchorResidual.ToString("F3") +
                    ", clientSpreadValid=" + floorClientSpread +
                    ", hostSpreadValid=" + floorHostSpread +
                    ", accepted=" + validatedFloorFallback,
                    this);

                foreach (AnchorMatch floorMatch in floorScore.inliers)
                {
                    DragonflyAnchorSnapshot clientAnchor = clientPacket.anchors[floorMatch.clientIndex];
                    DragonflyAnchorSnapshot hostAnchor = hostPacket.anchors[floorMatch.hostIndex];
                    Vector3 predicted = floorRotation * clientAnchor.position + floorTranslation;
                    float residual = Vector3.Distance(predicted, hostAnchor.position);
                    Debug.Log(
                        "[ALIGNMENT-DIAG] FLOOR FALLBACK MATCH CLIENT[" + floorMatch.clientIndex + "] " +
                        clientAnchor.label + " -> HOST[" + floorMatch.hostIndex + "] " +
                        hostAnchor.label + ", residual=" + residual.ToString("F4") + "m" +
                        ", clientUUID=" + clientAnchor.uuid + ", hostUUID=" + hostAnchor.uuid,
                        this);
                }
            }
            else
            {
                Debug.LogWarning(
                    "[ALIGNMENT-DIAG] FLOOR fallback could not be evaluated. floorEstimateValid=" +
                    floorEstimateValid + ", candidateCorrespondences=" + candidates.Count +
                    ", required=" + minimumAnchorMatches + ".",
                    this);
            }

            if (validatedFloorFallback)
            {
                finalRotation = floorRotation;
                finalTranslation = floorTranslation;
                matchCount = floorScore.inliers.Count;
                geometricRms = floorScore.rms;

                Debug.LogWarning(
                    "[ALIGNMENT] Independent geometric matching did not find " +
                    "a better solution. A FLOOR estimate was accepted only " +
                    "because it matched " + matchCount +
                    " additional anchors. RMS: " +
                    floorScore.rms.ToString("F3") + "m.",
                    this);
            }
            else
            {
                alignmentFailed = true;

                Debug.LogError(
                    "[ALIGNMENT] ALIGNMENT REJECTED. The independent anchor " +
                    "matching did not find a reliable transformation, and " +
                    "the FLOOR estimate could not be validated. No alignment " +
                    "was applied. Check the room scans and anchor data.",
                    this);

                return;
            }
        }

        float floorToFinalAngle = floorEstimateValid
            ? Quaternion.Angle(floorRotation, finalRotation)
            : -1f;
        float floorToFinalDistance = floorEstimateValid
            ? Vector3.Distance(floorTranslation, finalTranslation)
            : -1f;

        Debug.Log(
            "[ALIGNMENT-DIAG] FINAL SOLUTION. Method=" +
            (geometricAlignmentFound ? "INDEPENDENT GEOMETRIC" : "VALIDATED FLOOR FALLBACK") +
            ", matches=" + matchCount +
            ", RMS=" + geometricRms.ToString("F4") +
            ", rotation=" + finalRotation.eulerAngles +
            ", translation=" + finalTranslation +
            ", differenceFromFloorYawDeg=" + floorToFinalAngle.ToString("F3") +
            ", differenceFromFloorTranslationM=" + floorToFinalDistance.ToString("F3"),
            this);

        Transform alignmentTarget = roomAlignment.AlignmentTarget;

        Debug.Log(
            "[ALIGNMENT] Applying transformation to target: " +
            (alignmentTarget != null ? alignmentTarget.name : "NULL") +
            ", parent: " +
            (alignmentTarget != null && alignmentTarget.parent != null
                ? alignmentTarget.parent.name
                : "none") +
            ", current position: " +
            (alignmentTarget != null
                ? alignmentTarget.position.ToString()
                : "unavailable"),
            this);

        Vector3 targetBeforePosition = alignmentTarget != null ? alignmentTarget.position : Vector3.zero;
        Quaternion targetBeforeRotation = alignmentTarget != null ? alignmentTarget.rotation : Quaternion.identity;

        roomAlignment.ApplyAlignment(
            finalRotation,
            finalTranslation);

        alignmentCompleted = roomAlignment.AlignmentApplied;

        Transform targetAfter = roomAlignment.AlignmentTarget;
        Debug.Log(
            "[ALIGNMENT-DIAG] TARGET APPLY RESULT. Applied=" + alignmentCompleted +
            ", beforePos=" + targetBeforePosition +
            ", beforeRot=" + targetBeforeRotation.eulerAngles +
            ", afterPos=" + (targetAfter != null ? targetAfter.position.ToString() : "NULL") +
            ", afterRot=" + (targetAfter != null ? targetAfter.rotation.eulerAngles.ToString() : "NULL"),
            this);

        if (!alignmentCompleted)
        {
            alignmentFailed = true;

            Debug.LogError(
                "[ALIGNMENT] The calculated transformation was not applied.",
                this);
            if (diagnostics != null)
                diagnostics.LogDiagnosticReport("ALIGNMENT APPLICATION FAILED");
        }
        else
        {
            Debug.Log(
                "[ALIGNMENT] Alignment successfully applied using " +
                (geometricAlignmentFound
                    ? "independent geometric anchor matching."
                    : "validated FLOOR fallback."),
                this);
            if (diagnostics != null)
                diagnostics.LogDiagnosticReport("ALIGNMENT APPLICATION SUCCEEDED");
        }
    }

    private string FormatError(float value)
    {
        return float.IsInfinity(value) ||
               float.IsNaN(value) ||
               value == float.MaxValue
            ? "unavailable"
            : value.ToString("F3") + "m";
    }

    private DragonflyAnchorSnapshot FindFloor(
        DragonflyAnchorSnapshot[] anchors)
    {
        if (anchors == null)
            return null;

        foreach (DragonflyAnchorSnapshot anchor in anchors)
        {
            if (anchor != null &&
                !string.IsNullOrEmpty(anchor.label) &&
                anchor.label.IndexOf(
                    "FLOOR",
                    StringComparison.OrdinalIgnoreCase) >= 0 &&
                IsFinite(anchor.position) &&
                IsFinite(anchor.rotation))
                return anchor;
        }

        return null;
    }

    // ---------------------------------------------------------------------
    // INDEPENDENT GEOMETRIC MATCHING
    // ---------------------------------------------------------------------

    private bool TryFindGeometricAlignment(
        DragonflyAnchorSnapshot[] hostAnchors,
        DragonflyAnchorSnapshot[] clientAnchors,
        out Quaternion refinedRotation,
        out Vector3 refinedTranslation,
        out int matchCount,
        out float refinedRms)
    {
        refinedRotation = Quaternion.identity;
        refinedTranslation = Vector3.zero;
        matchCount = 0;
        refinedRms = float.MaxValue;

        // Candidate correspondences are generated from semantic labels and
        // dimensions, not from a FLOOR-derived position estimate.
        List<AnchorMatch> candidates =
            BuildCandidateMatches(hostAnchors, clientAnchors);

        if (candidates.Count < minimumAnchorMatches)
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] GEOMETRIC MATCHING FAILED: candidate correspondence count " +
                candidates.Count + " is below minimumAnchorMatches=" + minimumAnchorMatches +
                ". Check whether both scans contain comparable non-floor anchor labels and dimensions.",
                this);
            return false;
        }

        Debug.Log(
            "[ALIGNMENT-DIAG] Matching settings: RANSAC=" + RansacIterations +
            ", minimumMatches=" + minimumAnchorMatches +
            ", maximumResidual=" + maximumAnchorResidual +
            ", pairwiseAbsoluteTolerance=" + pairwiseDistanceTolerance +
            ", pairwiseRelativeTolerance=" + relativeDistanceTolerance +
            ", majorSpread=" + minimumHorizontalAnchorSpread +
            ", minorSpread=" + minimumSecondarySpread +
            ", maxDimensionDifference=" + maximumAnchorDimensionDifference +
            ", maxOrientationDifference=" + maximumAnchorOrientationDifference +
            " degrees. The fit assumes yaw rotation plus translation; pitch/roll are not estimated.",
            this);

        Debug.Log(
            "[ALIGNMENT] Independent pairwise matching: " +
            CountMatchingAnchors(hostAnchors) +
            " host anchors, " +
            CountMatchingAnchors(clientAnchors) +
            " client anchors, " +
            candidates.Count + " possible correspondences.",
            this);

        System.Random random = new System.Random(
            173 + hostAnchors.Length * 31 +
            clientAnchors.Length * 17);

        TransformScore bestScore = null;
        int iterations = RansacIterations;
        int tripletSelectionFailures = 0;
        int pairwiseDistanceRejections = 0;
        int triangleSpreadRejections = 0;
        int transformFitFailures = 0;
        int insufficientInlierHypotheses = 0;
        int bestScoreUpdates = 0;
        int totalCandidateEvaluations = 0;
        int totalOrientationRejections = 0;
        int totalResidualRejections = 0;

        for (int iteration = 0; iteration < iterations; iteration++)
        {
            AnchorMatch first;
            AnchorMatch second;
            AnchorMatch third;

            if (!TrySelectThreeMatches(
                candidates,
                random,
                out first,
                out second,
                out third))
            {
                tripletSelectionFailures++;
                continue;
            }

            if (!PairwiseDistancesAgree(
                first,
                second,
                third,
                clientAnchors,
                hostAnchors))
            {
                pairwiseDistanceRejections++;
                continue;
            }

            if (!ThreePointsHaveUsefulSpread(
                first,
                second,
                third,
                clientAnchors,
                hostAnchors))
            {
                triangleSpreadRejections++;
                continue;
            }

            List<Vector3> sampleSource = new List<Vector3>
            {
                clientAnchors[first.clientIndex].position,
                clientAnchors[second.clientIndex].position,
                clientAnchors[third.clientIndex].position
            };

            List<Vector3> sampleTarget = new List<Vector3>
            {
                hostAnchors[first.hostIndex].position,
                hostAnchors[second.hostIndex].position,
                hostAnchors[third.hostIndex].position
            };

            Quaternion sampleRotation;
            Vector3 sampleTranslation;

            if (!FitYawTransform(
                sampleSource,
                sampleTarget,
                out sampleRotation,
                out sampleTranslation))
            {
                transformFitFailures++;
                continue;
            }

            TransformScore score = ScoreTransform(
                candidates,
                clientAnchors,
                hostAnchors,
                sampleRotation,
                sampleTranslation);

            totalCandidateEvaluations += score.candidatesEvaluated;
            totalOrientationRejections += score.orientationRejected;
            totalResidualRejections += score.residualRejected;

            if (score.inliers.Count < minimumAnchorMatches)
            {
                insufficientInlierHypotheses++;
                continue;
            }

            if (bestScore == null ||
                IsBetterScore(score, bestScore))
            {
                bestScore = score;
                bestScoreUpdates++;
            }
        }

        Debug.Log(
            "[ALIGNMENT-DIAG] RANSAC SUMMARY. iterations=" + iterations +
            ", candidateCorrespondences=" + candidates.Count +
            ", tripletSelectionFailures=" + tripletSelectionFailures +
            ", pairwiseDistanceRejections=" + pairwiseDistanceRejections +
            ", triangleSpreadRejections=" + triangleSpreadRejections +
            ", transformFitFailures=" + transformFitFailures +
            ", insufficientInlierHypotheses=" + insufficientInlierHypotheses +
            ", totalCandidateEvaluations=" + totalCandidateEvaluations +
            ", totalOrientationRejections=" + totalOrientationRejections +
            ", totalResidualRejections=" + totalResidualRejections +
            ", bestScoreUpdates=" + bestScoreUpdates +
            ", bestInliers=" + (bestScore != null ? bestScore.inliers.Count : 0) +
            ", bestRMS=" + (bestScore != null ? bestScore.rms.ToString("F4") : "unavailable"),
            this);

        if (bestScore == null)
        {
            Debug.LogWarning(
                "[ALIGNMENT] RANSAC could not find a reliable geometric " +
                "transformation from the independent anchor data. See RANSAC SUMMARY above.",
                this);
            return false;
        }

        // Refit the transformation using the inliers found by RANSAC.
        TransformScore current = bestScore;

        for (int pass = 0; pass < 4; pass++)
        {
            if (current.inliers.Count < minimumAnchorMatches)
            {
                Debug.LogWarning(
                    "[ALIGNMENT-DIAG] Refinement pass " + pass +
                    " rejected: inliers=" + current.inliers.Count +
                    ", required=" + minimumAnchorMatches + ".",
                    this);
                return false;
            }

            List<Vector3> source = new List<Vector3>();
            List<Vector3> target = new List<Vector3>();

            foreach (AnchorMatch match in current.inliers)
            {
                source.Add(
                    clientAnchors[match.clientIndex].position);

                target.Add(
                    hostAnchors[match.hostIndex].position);
            }

            Quaternion fittedRotation;
            Vector3 fittedTranslation;

            if (!FitYawTransform(
                source,
                target,
                out fittedRotation,
                out fittedTranslation))
            {
                Debug.LogWarning(
                    "[ALIGNMENT-DIAG] Refinement pass " + pass +
                    " rejected: FitYawTransform failed for the current inliers.",
                    this);
                return false;
            }

            current = ScoreTransform(
                candidates,
                clientAnchors,
                hostAnchors,
                fittedRotation,
                fittedTranslation);
        }

        if (current.inliers.Count < minimumAnchorMatches)
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] Final refinement rejected: inliers=" +
                current.inliers.Count + ", required=" + minimumAnchorMatches + ".",
                this);
            return false;
        }

        List<Vector3> finalSource = new List<Vector3>();
        List<Vector3> finalTarget = new List<Vector3>();

        foreach (AnchorMatch match in current.inliers)
        {
            finalSource.Add(
                clientAnchors[match.clientIndex].position);

            finalTarget.Add(
                hostAnchors[match.hostIndex].position);
        }

        bool sourceSpreadValid = HasUsefulHorizontalSpread(finalSource);
        bool targetSpreadValid = HasUsefulHorizontalSpread(finalTarget);
        if (!sourceSpreadValid || !targetSpreadValid)
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] Geometric solution rejected: insufficient horizontal anchor spread. " +
                "clientSpreadValid=" + sourceSpreadValid +
                ", hostSpreadValid=" + targetSpreadValid +
                ", matchedAnchors=" + finalSource.Count +
                ", requiredMajorSpread=" + minimumHorizontalAnchorSpread +
                "m, requiredMinorSpread=" + minimumSecondarySpread + "m.",
                this);
            return false;
        }

        Quaternion finalFitRotation;
        Vector3 finalFitTranslation;

        if (!FitYawTransform(
            finalSource,
            finalTarget,
            out finalFitRotation,
            out finalFitTranslation))
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] Final FitYawTransform failed for the validated inliers.",
                this);
            return false;
        }

        // Re-score after the final fit to ensure the inlier set still agrees.
        TransformScore finalScore = ScoreTransform(
            candidates,
            clientAnchors,
            hostAnchors,
            finalFitRotation,
            finalFitTranslation);

        if (finalScore.inliers.Count < minimumAnchorMatches)
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] Final re-scoring rejected the fit: inliers=" +
                finalScore.inliers.Count + ", required=" + minimumAnchorMatches + ".",
                this);
            return false;
        }

        finalSource.Clear();
        finalTarget.Clear();

        foreach (AnchorMatch match in finalScore.inliers)
        {
            finalSource.Add(
                clientAnchors[match.clientIndex].position);

            finalTarget.Add(
                hostAnchors[match.hostIndex].position);
        }

        sourceSpreadValid = HasUsefulHorizontalSpread(finalSource);
        targetSpreadValid = HasUsefulHorizontalSpread(finalTarget);
        if (!sourceSpreadValid || !targetSpreadValid)
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] Final inlier set rejected after re-scoring: " +
                "clientSpreadValid=" + sourceSpreadValid +
                ", hostSpreadValid=" + targetSpreadValid + ".",
                this);
            return false;
        }

        if (!FitYawTransform(
            finalSource,
            finalTarget,
            out finalFitRotation,
            out finalFitTranslation))
        {
            Debug.LogWarning(
                "[ALIGNMENT-DIAG] Final refit failed after re-scoring.",
                this);
            return false;
        }

        refinedRms = CalculateRmsError(
            finalSource,
            finalTarget,
            finalFitRotation,
            finalFitTranslation);

        Debug.Log(
            "[ALIGNMENT-DIAG] FINAL GEOMETRIC FIT. rotation=" +
            finalFitRotation.eulerAngles + ", translation=" + finalFitTranslation +
            ", RMS=" + refinedRms.ToString("F4") +
            ", inliers=" + finalScore.inliers.Count,
            this);

        foreach (AnchorMatch match in finalScore.inliers)
        {
            DragonflyAnchorSnapshot clientAnchor = clientAnchors[match.clientIndex];
            DragonflyAnchorSnapshot hostAnchor = hostAnchors[match.hostIndex];
            Vector3 predicted = finalFitRotation * clientAnchor.position + finalFitTranslation;
            float residual = Vector3.Distance(predicted, hostAnchor.position);
            Debug.Log(
                "[ALIGNMENT-DIAG] FINAL MATCH CLIENT[" + match.clientIndex + "] " +
                clientAnchor.label + " -> HOST[" + match.hostIndex + "] " +
                hostAnchor.label + ", residual=" + residual.ToString("F4") + "m" +
                ", clientPos=" + clientAnchor.position +
                ", hostPos=" + hostAnchor.position,
                this);
        }

        matchCount = finalScore.inliers.Count;

        if (refinedRms > maximumAnchorResidual)
        {
            Debug.LogWarning(
                "[ALIGNMENT] Geometric transformation rejected. RMS error: " +
                refinedRms.ToString("F3") +
                "m; maximum allowed: " +
                maximumAnchorResidual.ToString("F3") + "m.",
                this);
            return false;
        }

        refinedRotation = finalFitRotation;
        refinedTranslation = finalFitTranslation;
        return true;
    }

    // ---------------------------------------------------------------------
    // RANSAC HYPOTHESIS SELECTION
    // ---------------------------------------------------------------------

    private bool TrySelectThreeMatches(
        List<AnchorMatch> candidates,
        System.Random random,
        out AnchorMatch first,
        out AnchorMatch second,
        out AnchorMatch third)
    {
        first = null;
        second = null;
        third = null;

        if (candidates == null || candidates.Count < 3)
            return false;

        List<int> clientIndices = new List<int>();

        foreach (AnchorMatch candidate in candidates)
        {
            if (!clientIndices.Contains(candidate.clientIndex))
                clientIndices.Add(candidate.clientIndex);
        }

        if (clientIndices.Count < 3)
            return false;

        for (int attempt = 0; attempt < 100; attempt++)
        {
            int clientA = clientIndices[random.Next(clientIndices.Count)];
            int clientB = clientIndices[random.Next(clientIndices.Count)];
            int clientC = clientIndices[random.Next(clientIndices.Count)];

            if (clientA == clientB ||
                clientA == clientC ||
                clientB == clientC)
                continue;

            List<AnchorMatch> optionsA = new List<AnchorMatch>();
            List<AnchorMatch> optionsB = new List<AnchorMatch>();
            List<AnchorMatch> optionsC = new List<AnchorMatch>();

            foreach (AnchorMatch candidate in candidates)
            {
                if (candidate.clientIndex == clientA)
                    optionsA.Add(candidate);
                else if (candidate.clientIndex == clientB)
                    optionsB.Add(candidate);
                else if (candidate.clientIndex == clientC)
                    optionsC.Add(candidate);
            }

            if (optionsA.Count == 0 ||
                optionsB.Count == 0 ||
                optionsC.Count == 0)
                continue;

            AnchorMatch a = optionsA[random.Next(optionsA.Count)];
            AnchorMatch b = optionsB[random.Next(optionsB.Count)];
            AnchorMatch c = optionsC[random.Next(optionsC.Count)];

            if (a.hostIndex == b.hostIndex ||
                a.hostIndex == c.hostIndex ||
                b.hostIndex == c.hostIndex)
                continue;

            first = a;
            second = b;
            third = c;
            return true;
        }

        return false;
    }

    private bool PairwiseDistancesAgree(
        AnchorMatch a,
        AnchorMatch b,
        AnchorMatch c,
        DragonflyAnchorSnapshot[] clientAnchors,
        DragonflyAnchorSnapshot[] hostAnchors)
    {
        return
            PairDistanceAgrees(a, b, clientAnchors, hostAnchors) &&
            PairDistanceAgrees(a, c, clientAnchors, hostAnchors) &&
            PairDistanceAgrees(b, c, clientAnchors, hostAnchors);
    }

    private bool PairDistanceAgrees(
        AnchorMatch a,
        AnchorMatch b,
        DragonflyAnchorSnapshot[] clientAnchors,
        DragonflyAnchorSnapshot[] hostAnchors)
    {
        Vector3 clientA =
            clientAnchors[a.clientIndex].position;

        Vector3 clientB =
            clientAnchors[b.clientIndex].position;

        Vector3 hostA =
            hostAnchors[a.hostIndex].position;

        Vector3 hostB =
            hostAnchors[b.hostIndex].position;

        float clientDistance =
            Vector3.Distance(clientA, clientB);

        float hostDistance =
            Vector3.Distance(hostA, hostB);

        float difference =
            Mathf.Abs(clientDistance - hostDistance);

        float allowedDifference =
            Mathf.Max(
                pairwiseDistanceTolerance,
                Mathf.Max(clientDistance, hostDistance) *
                relativeDistanceTolerance);

        return difference <= allowedDifference;
    }

    private bool ThreePointsHaveUsefulSpread(
        AnchorMatch a,
        AnchorMatch b,
        AnchorMatch c,
        DragonflyAnchorSnapshot[] clientAnchors,
        DragonflyAnchorSnapshot[] hostAnchors)
    {
        Vector3 client1 =
            clientAnchors[a.clientIndex].position;

        Vector3 client2 =
            clientAnchors[b.clientIndex].position;

        Vector3 client3 =
            clientAnchors[c.clientIndex].position;

        Vector3 host1 =
            hostAnchors[a.hostIndex].position;

        Vector3 host2 =
            hostAnchors[b.hostIndex].position;

        Vector3 host3 =
            hostAnchors[c.hostIndex].position;

        float clientArea = HorizontalTriangleArea(
            client1, client2, client3);

        float hostArea = HorizontalTriangleArea(
            host1, host2, host3);

        return clientArea > 0.1f &&
               hostArea > 0.1f;
    }

    private float HorizontalTriangleArea(
        Vector3 a,
        Vector3 b,
        Vector3 c)
    {
        Vector3 ab = Vector3.ProjectOnPlane(
            b - a, Vector3.up);

        Vector3 ac = Vector3.ProjectOnPlane(
            c - a, Vector3.up);

        return Mathf.Abs(
            Vector3.Cross(ab, ac).y) * 0.5f;
    }

    // ---------------------------------------------------------------------
    // CANDIDATE CORRESPONDENCES
    // ---------------------------------------------------------------------

    private List<AnchorMatch> BuildCandidateMatches(
        DragonflyAnchorSnapshot[] hostAnchors,
        DragonflyAnchorSnapshot[] clientAnchors)
    {
        List<AnchorMatch> candidates =
            new List<AnchorMatch>();

        for (int clientIndex = 0;
             clientIndex < clientAnchors.Length;
             clientIndex++)
        {
            DragonflyAnchorSnapshot client =
                clientAnchors[clientIndex];

            if (!IsUsableAnchorForMatching(client))
                continue;

            List<AnchorMatch> localCandidates =
                new List<AnchorMatch>();

            for (int hostIndex = 0;
                 hostIndex < hostAnchors.Length;
                 hostIndex++)
            {
                DragonflyAnchorSnapshot host =
                    hostAnchors[hostIndex];

                if (!IsUsableAnchorForMatching(host))
                    continue;

                if (!DimensionsAreCompatible(client, host))
                    continue;

                bool sameLabel = string.Equals(
                    client.label,
                    host.label,
                    StringComparison.OrdinalIgnoreCase);

                localCandidates.Add(new AnchorMatch
                {
                    clientIndex = clientIndex,
                    hostIndex = hostIndex,
                    dimensionDifference = CalculateDimensionDifference(client, host),
                    sameLabel = sameLabel
                });
            }

            // Prefer anchors with the same MRUK semantic label. If a client
            // anchor has no same-label counterpart, retain dimension-compatible
            // alternatives rather than discarding it completely.
            bool hasSameLabelCandidate = false;

            foreach (AnchorMatch candidate in localCandidates)
            {
                if (candidate.sameLabel)
                {
                    hasSameLabelCandidate = true;
                    break;
                }
            }

            int compatibleBeforeLabelFilter = localCandidates.Count;
            int sameLabelCount = 0;
            foreach (AnchorMatch candidate in localCandidates)
                if (candidate.sameLabel)
                    sameLabelCount++;

            if (hasSameLabelCandidate)
                localCandidates.RemoveAll(candidate => !candidate.sameLabel);

            localCandidates.Sort((a, b) =>
                a.dimensionDifference.CompareTo(b.dimensionDifference));

            candidates.AddRange(localCandidates);

            Debug.Log(
                "[ALIGNMENT-DIAG] Candidate map CLIENT[" + clientIndex + "] " +
                client.label + " uuid=" + client.uuid +
                " dims=" + client.width.ToString("F2") + "x" + client.height.ToString("F2") +
                ": dimensionCompatible=" + compatibleBeforeLabelFilter +
                ", sameLabelCandidates=" + sameLabelCount +
                ", retainedAfterLabelPreference=" + localCandidates.Count,
                this);

            foreach (AnchorMatch match in localCandidates)
            {
                DragonflyAnchorSnapshot host = hostAnchors[match.hostIndex];
                Debug.Log(
                    "[ALIGNMENT-DIAG] Candidate pair CLIENT[" + match.clientIndex + "] " +
                    client.label + " -> HOST[" + match.hostIndex + "] " + host.label +
                    ", sameLabel=" + match.sameLabel +
                    ", dimensionDifference=" + match.dimensionDifference.ToString("F3") +
                    ", clientUUID=" + client.uuid +
                    ", hostUUID=" + host.uuid,
                    this);
            }
        }

        Debug.Log("[ALIGNMENT-DIAG] Total candidate correspondences=" + candidates.Count, this);
        return candidates;
    }

    private float CalculateDimensionDifference(
        DragonflyAnchorSnapshot a,
        DragonflyAnchorSnapshot b)
    {
        if (a.width <= 0f || a.height <= 0f ||
            b.width <= 0f || b.height <= 0f)
            return 0f;

        float direct =
            Mathf.Abs(a.width - b.width) +
            Mathf.Abs(a.height - b.height);

        float swapped =
            Mathf.Abs(a.width - b.height) +
            Mathf.Abs(a.height - b.width);

        return Mathf.Min(direct, swapped);
    }

    private TransformScore ScoreTransform(
        List<AnchorMatch> candidates,
        DragonflyAnchorSnapshot[] clientAnchors,
        DragonflyAnchorSnapshot[] hostAnchors,
        Quaternion rotation,
        Vector3 translation)
    {
        List<ScoredMatch> scored =
            new List<ScoredMatch>();

        TransformScore result = new TransformScore
        {
            rotation = rotation,
            translation = translation
        };

        foreach (AnchorMatch match in candidates)
        {
            result.candidatesEvaluated++;
            Vector3 predicted =
                rotation *
                clientAnchors[match.clientIndex].position +
                translation;

            Quaternion predictedRotation =
                rotation * clientAnchors[match.clientIndex].rotation;

            if (!OrientationsAreCompatible(
                predictedRotation,
                hostAnchors[match.hostIndex].rotation))
            {
                result.orientationRejected++;
                continue;
            }

            float residual = Vector3.Distance(
                predicted,
                hostAnchors[match.hostIndex].position);

            if (residual <= maximumAnchorResidual)
            {
                scored.Add(new ScoredMatch
                {
                    match = match,
                    residual = residual
                });
            }
            else
            {
                result.residualRejected++;
            }
        }

        scored.Sort((a, b) =>
        {
            int comparison =
                a.residual.CompareTo(b.residual);

            if (comparison != 0)
                return comparison;

            if (a.match.sameLabel != b.match.sameLabel)
                return a.match.sameLabel ? -1 : 1;

            return 0;
        });

        HashSet<int> usedClient = new HashSet<int>();
        HashSet<int> usedHost = new HashSet<int>();

        float squaredError = 0f;

        foreach (ScoredMatch scoredMatch in scored)
        {
            AnchorMatch match = scoredMatch.match;

            if (usedClient.Contains(match.clientIndex) ||
                usedHost.Contains(match.hostIndex))
                continue;

            usedClient.Add(match.clientIndex);
            usedHost.Add(match.hostIndex);

            result.inliers.Add(match);

            squaredError +=
                scoredMatch.residual * scoredMatch.residual;
        }

        if (result.inliers.Count > 0)
        {
            result.rms = Mathf.Sqrt(
                squaredError / result.inliers.Count);
        }

        return result;
    }

    private bool IsBetterScore(
        TransformScore candidate,
        TransformScore current)
    {
        if (candidate.inliers.Count != current.inliers.Count)
            return candidate.inliers.Count > current.inliers.Count;

        return candidate.rms < current.rms;
    }

    // ---------------------------------------------------------------------
    // ANCHOR VALIDATION
    // ---------------------------------------------------------------------

    private bool IsUsableAnchorForMatching(
        DragonflyAnchorSnapshot anchor)
    {
        if (anchor == null ||
            string.IsNullOrEmpty(anchor.label) ||
            !IsFinite(anchor.position) ||
            !IsFinite(anchor.rotation))
            return false;

        string label = anchor.label.ToUpperInvariant();

        return !label.Contains("FLOOR") &&
               !label.Contains("GLOBAL_MESH");
    }

    private bool DimensionsAreCompatible(
        DragonflyAnchorSnapshot a,
        DragonflyAnchorSnapshot b)
    {
        if (a.width <= 0f || a.height <= 0f ||
            b.width <= 0f || b.height <= 0f)
            return true;

        float direct =
            Mathf.Abs(a.width - b.width) +
            Mathf.Abs(a.height - b.height);

        float swapped =
            Mathf.Abs(a.width - b.height) +
            Mathf.Abs(a.height - b.width);

        return Mathf.Min(direct, swapped) <=
               maximumAnchorDimensionDifference * 2f;
    }

    private bool OrientationsAreCompatible(
        Quaternion a,
        Quaternion b)
    {
        Vector3 forwardA = Vector3.ProjectOnPlane(
            a * Vector3.forward,
            Vector3.up);

        Vector3 forwardB = Vector3.ProjectOnPlane(
            b * Vector3.forward,
            Vector3.up);

        if (forwardA.sqrMagnitude < 0.001f ||
            forwardB.sqrMagnitude < 0.001f)
            return true;

        float angle = Vector3.Angle(
            forwardA,
            forwardB);

        angle = Mathf.Min(angle, 180f - angle);

        return angle <= maximumAnchorOrientationDifference;
    }

    // ---------------------------------------------------------------------
    // TRANSFORMATION FITTING
    // ---------------------------------------------------------------------

    private bool FitYawTransform(
        List<Vector3> source,
        List<Vector3> target,
        out Quaternion rotation,
        out Vector3 translation)
    {
        rotation = Quaternion.identity;
        translation = Vector3.zero;

        if (source == null ||
            target == null ||
            source.Count != target.Count ||
            source.Count < 2)
            return false;

        Vector3 sourceCentre = CalculateCentre(source);
        Vector3 targetCentre = CalculateCentre(target);

        float sinSum = 0f;
        float cosSum = 0f;

        for (int i = 0; i < source.Count; i++)
        {
            Vector3 a = source[i] - sourceCentre;
            Vector3 b = target[i] - targetCentre;

            sinSum += a.z * b.x - a.x * b.z;
            cosSum += a.x * b.x + a.z * b.z;
        }

        if (Mathf.Abs(sinSum) +
            Mathf.Abs(cosSum) < 0.0001f)
            return false;

        float angle =
            Mathf.Atan2(sinSum, cosSum) *
            Mathf.Rad2Deg;

        rotation = Quaternion.AngleAxis(
            angle,
            Vector3.up);

        translation =
            targetCentre - rotation * sourceCentre;

        return IsFinite(translation);
    }

    private float CalculateRmsError(
        List<Vector3> source,
        List<Vector3> target,
        Quaternion rotation,
        Vector3 translation)
    {
        if (source == null ||
            target == null ||
            source.Count == 0 ||
            source.Count != target.Count)
            return float.MaxValue;

        float sum = 0f;

        for (int i = 0; i < source.Count; i++)
        {
            Vector3 predicted =
                rotation * source[i] + translation;

            sum += (predicted - target[i]).sqrMagnitude;
        }

        return Mathf.Sqrt(sum / source.Count);
    }

    private Vector3 CalculateCentre(List<Vector3> points)
    {
        Vector3 centre = Vector3.zero;

        foreach (Vector3 point in points)
            centre += point;

        return centre / points.Count;
    }

    // Checks spread in both horizontal directions using
    // the eigenvalues of the horizontal covariance matrix.
    private bool HasUsefulHorizontalSpread(List<Vector3> points)
    {
        if (points == null || points.Count < 3)
            return false;

        Vector2 centre = Vector2.zero;

        foreach (Vector3 point in points)
            centre += new Vector2(point.x, point.z);

        centre /= points.Count;

        float xx = 0f;
        float zz = 0f;
        float xz = 0f;

        foreach (Vector3 point in points)
        {
            float x = point.x - centre.x;
            float z = point.z - centre.y;

            xx += x * x;
            zz += z * z;
            xz += x * z;
        }

        xx /= points.Count;
        zz /= points.Count;
        xz /= points.Count;

        float trace = xx + zz;
        float determinant = xx * zz - xz * xz;

        float discriminant = Mathf.Max(
            0f,
            trace * trace - 4f * determinant);

        float root = Mathf.Sqrt(discriminant);

        float largestEigenvalue =
            (trace + root) * 0.5f;

        float smallestEigenvalue =
            (trace - root) * 0.5f;

        // Convert standard deviation to an approximate full spread.
        float majorSpread =
            2f * Mathf.Sqrt(Mathf.Max(0f, largestEigenvalue));

        float minorSpread =
            2f * Mathf.Sqrt(Mathf.Max(0f, smallestEigenvalue));

        bool spreadValid =
            majorSpread >= minimumHorizontalAnchorSpread &&
            minorSpread >= minimumSecondarySpread;

        Debug.Log(
            "[ALIGNMENT-DIAG] HORIZONTAL SPREAD. points=" + points.Count +
            ", major=" + majorSpread.ToString("F3") + "m (required " + minimumHorizontalAnchorSpread +
            "m), minor=" + minorSpread.ToString("F3") + "m (required " + minimumSecondarySpread +
            "m), valid=" + spreadValid,
            this);

        return spreadValid;
    }

    // ---------------------------------------------------------------------
    // NUMERIC VALIDATION
    // ---------------------------------------------------------------------

    private void LogPacket(string label, AlignmentPacket packet)
    {
        if (packet == null)
        {
            Debug.LogError("[ALIGNMENT-DIAG] " + label + " is NULL.", this);
            return;
        }

        Debug.Log(
            "[ALIGNMENT-DIAG] " + label + ": anchors=" +
            (packet.anchors != null ? packet.anchors.Length : 0) +
            ", matchingAnchors=" + CountMatchingAnchors(packet.anchors) +
            ", meshPoints=" + (packet.meshPoints != null ? packet.meshPoints.Length : 0) +
            " (transmitted for diagnostics; not used by geometric anchor matching)" +
            ", floor=" + (FindFloor(packet.anchors) != null),
            this);

        if (packet.anchors == null)
            return;

        for (int i = 0; i < packet.anchors.Length; i++)
        {
            DragonflyAnchorSnapshot anchor = packet.anchors[i];
            if (anchor == null)
            {
                Debug.LogWarning("[ALIGNMENT-DIAG] " + label + " anchor[" + i + "] is NULL.", this);
                continue;
            }

            Debug.Log(
                "[ALIGNMENT-DIAG] " + label + " anchor[" + i + "] label=" + anchor.label +
                ", uuid=" + anchor.uuid +
                ", position=" + anchor.position +
                ", rotation=" + anchor.rotation.eulerAngles +
                ", dimensions=" + anchor.width.ToString("F3") + "x" + anchor.height.ToString("F3") +
                ", usableForMatching=" + IsUsableAnchorForMatching(anchor),
                this);
        }
    }

    private bool IsFinite(Vector3 value)
    {
        return
            IsFinite(value.x) &&
            IsFinite(value.y) &&
            IsFinite(value.z);
    }

    private bool IsFinite(Quaternion value)
    {
        float magnitude =
            value.x * value.x +
            value.y * value.y +
            value.z * value.z +
            value.w * value.w;

        return
            IsFinite(value.x) &&
            IsFinite(value.y) &&
            IsFinite(value.z) &&
            IsFinite(value.w) &&
            IsFinite(magnitude) &&
            magnitude > 0.0001f;
    }

    private bool IsFinite(float value)
    {
        return !float.IsNaN(value) &&
               !float.IsInfinity(value);
    }
}
