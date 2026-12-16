
using System.Collections;
using UnityEngine;
using Unity.Netcode;

public class DragonflyRemoteHandSync : NetworkBehaviour
{
    [Header("Remote hand prefabs")]
    [SerializeField] private GameObject leftRemoteHandPrefab;
    [SerializeField] private GameObject rightRemoteHandPrefab;

    [Header("Network settings")]
    [SerializeField] private float sendInterval = 0.05f;

    [Header("Hand initialisation")]
    [SerializeField] private float handSearchInterval = 0.25f;
    [SerializeField] private float handSearchTimeout = 15f;

    private OVRSkeleton localLeftHand;
    private OVRSkeleton localRightHand;

    private DragonflyRemoteHandDataProvider remoteLeftProvider;
    private DragonflyRemoteHandDataProvider remoteRightProvider;

    private GameObject remoteLeftHand;
    private GameObject remoteRightHand;

    private OVRCameraRig cameraRig;
    private float sendTimer;

    private Coroutine handSearchCoroutine;
    private bool leftHandFoundLogged;
    private bool rightHandFoundLogged;

    public override void OnNetworkSpawn()
    {
        cameraRig = FindAnyObjectByType<OVRCameraRig>();

        if (cameraRig == null)
        {
            Debug.LogError(
                "DragonflyRemoteHandSync: OVRCameraRig not found."
            );
            return;
        }

        if (IsOwner)
        {
            handSearchCoroutine =
                StartCoroutine(FindLocalHandsWhenReady());
        }
        else
        {
            CreateRemoteHands();
        }
    }

    private IEnumerator FindLocalHandsWhenReady()
    {
        float elapsed = 0f;

        while (elapsed < handSearchTimeout)
        {
            FindLocalHands();

            if (localLeftHand != null && localRightHand != null)
            {
                Debug.Log(
                    "DragonflyRemoteHandSync: Both local hand skeletons found."
                );
                yield break;
            }

            yield return new WaitForSeconds(handSearchInterval);
            elapsed += handSearchInterval;
        }

        if (localLeftHand == null)
        {
            Debug.LogWarning(
                "DragonflyRemoteHandSync: Local left hand was not found after waiting."
            );
        }

        if (localRightHand == null)
        {
            Debug.LogWarning(
                "DragonflyRemoteHandSync: Local right hand was not found after waiting."
            );
        }
    }

    private void FindLocalHands()
    {
        if (cameraRig == null)
            return;

        OVRSkeleton[] skeletons =
            cameraRig.GetComponentsInChildren<OVRSkeleton>(true);

        foreach (OVRSkeleton skeleton in skeletons)
        {
            if (skeleton == null)
                continue;

            OVRSkeleton.SkeletonType type =
                skeleton.GetSkeletonType();

            if (type == OVRSkeleton.SkeletonType.XRHandLeft)
            {
                localLeftHand = skeleton;

                if (!leftHandFoundLogged)
                {
                    Debug.Log(
                        "DragonflyRemoteHandSync: Local left hand found."
                    );
                    leftHandFoundLogged = true;
                }
            }

            if (type == OVRSkeleton.SkeletonType.XRHandRight)
            {
                localRightHand = skeleton;

                if (!rightHandFoundLogged)
                {
                    Debug.Log(
                        "DragonflyRemoteHandSync: Local right hand found."
                    );
                    rightHandFoundLogged = true;
                }
            }
        }
    }

    private void CreateRemoteHands()
    {
        if (leftRemoteHandPrefab != null)
        {
            remoteLeftHand = Instantiate(leftRemoteHandPrefab);

            remoteLeftProvider =
                remoteLeftHand.GetComponent<DragonflyRemoteHandDataProvider>();
        }

        if (rightRemoteHandPrefab != null)
        {
            remoteRightHand = Instantiate(rightRemoteHandPrefab);

            remoteRightProvider =
                remoteRightHand.GetComponent<DragonflyRemoteHandDataProvider>();
        }

        if (remoteLeftHand != null && remoteLeftProvider == null)
        {
            Debug.LogError(
                "Remote left hand prefab has no DragonflyRemoteHandDataProvider."
            );
        }

        if (remoteRightHand != null && remoteRightProvider == null)
        {
            Debug.LogError(
                "Remote right hand prefab has no DragonflyRemoteHandDataProvider."
            );
        }
    }

    private void Update()
    {
        if (!IsSpawned || !IsOwner || !IsClient || cameraRig == null)
            return;

        sendTimer += Time.deltaTime;

        if (sendTimer < sendInterval)
            return;

        sendTimer = 0f;

        if (localLeftHand != null)
            SendHandPose(localLeftHand, 0);

        if (localRightHand != null)
            SendHandPose(localRightHand, 1);
    }

    private void SendHandPose(OVRSkeleton source, byte handId)
    {
        if (source == null ||
            !source.IsDataValid ||
            source.Bones == null ||
            cameraRig.trackingSpace == null)
        {
            return;
        }

        Transform trackingSpace = cameraRig.trackingSpace;

        Vector3 rootPosition =
            trackingSpace.InverseTransformPoint(source.transform.position);

        Quaternion rootRotation =
            Quaternion.Inverse(trackingSpace.rotation) *
            source.transform.rotation;

        int boneCount = source.Bones.Count;

        Vector3[] positions = new Vector3[boneCount];
        Quaternion[] rotations = new Quaternion[boneCount];

        for (int i = 0; i < boneCount; i++)
        {
            Transform bone = source.Bones[i].Transform;

            if (bone == null)
            {
                positions[i] = Vector3.zero;
                rotations[i] = Quaternion.identity;
                continue;
            }

            positions[i] =
                trackingSpace.InverseTransformPoint(bone.position);

            rotations[i] =
                Quaternion.Inverse(trackingSpace.rotation) *
                bone.rotation;
        }

        SubmitHandPoseRpc(
            handId,
            rootPosition,
            rootRotation,
            positions,
            rotations,
            true
        );
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void SubmitHandPoseRpc(
        byte handId,
        Vector3 rootPosition,
        Quaternion rootRotation,
        Vector3[] positions,
        Quaternion[] rotations,
        bool valid)
    {
        RelayHandPoseRpc(
            handId,
            rootPosition,
            rootRotation,
            positions,
            rotations,
            valid
        );
    }

    [Rpc(SendTo.Everyone)]
    private void RelayHandPoseRpc(
        byte handId,
        Vector3 rootPosition,
        Quaternion rootRotation,
        Vector3[] positions,
        Quaternion[] rotations,
        bool valid)
    {
        if (IsOwner || cameraRig == null)
            return;

        DragonflyRemoteHandDataProvider provider;
        GameObject handObject;

        if (handId == 0)
        {
            provider = remoteLeftProvider;
            handObject = remoteLeftHand;
        }
        else
        {
            provider = remoteRightProvider;
            handObject = remoteRightHand;
        }

        if (provider == null || handObject == null)
            return;

        Transform trackingSpace = cameraRig.trackingSpace;

        handObject.transform.SetPositionAndRotation(
            trackingSpace.TransformPoint(rootPosition),
            trackingSpace.rotation * rootRotation
        );

        provider.SetHandPose(
            rootPosition,
            rootRotation,
            1f,
            positions,
            rotations,
            valid
        );
    }

    public override void OnNetworkDespawn()
    {
        if (handSearchCoroutine != null)
        {
            StopCoroutine(handSearchCoroutine);
            handSearchCoroutine = null;
        }

        if (remoteLeftHand != null)
            Destroy(remoteLeftHand);

        if (remoteRightHand != null)
            Destroy(remoteRightHand);
    }
}
