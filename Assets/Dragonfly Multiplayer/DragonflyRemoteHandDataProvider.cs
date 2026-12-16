
using UnityEngine;

public class DragonflyRemoteHandDataProvider : MonoBehaviour,
    OVRSkeleton.IOVRSkeletonDataProvider,
    OVRMesh.IOVRMeshDataProvider,
    OVRMeshRenderer.IOVRMeshRendererDataProvider
{
    [SerializeField] private bool isLeftHand = true;

    private const int JointCount = 26;

    private Vector3[] bonePositions = new Vector3[JointCount];
    private Quaternion[] boneRotations = new Quaternion[JointCount];

    private Vector3 rootPosition;
    private Quaternion rootRotation = Quaternion.identity;
    private float rootScale = 1f;
    private bool dataValid;

    public void SetHandPose(
        Vector3 rootPos,
        Quaternion rootRot,
        float handScale,
        Vector3[] positions,
        Quaternion[] rotations,
        bool valid)
    {
        if (positions == null ||
            rotations == null ||
            positions.Length != JointCount ||
            rotations.Length != JointCount)
        {
            dataValid = false;
            return;
        }

        rootPosition = rootPos;
        rootRotation = rootRot;
        rootScale = Mathf.Max(0.01f, handScale);

        System.Array.Copy(
            positions, bonePositions, JointCount);

        System.Array.Copy(
            rotations, boneRotations, JointCount);

        dataValid = valid;
    }

    public OVRSkeleton.SkeletonType GetSkeletonType()
    {
        return isLeftHand
            ? OVRSkeleton.SkeletonType.XRHandLeft
            : OVRSkeleton.SkeletonType.XRHandRight;
    }

    public OVRSkeleton.SkeletonPoseData GetSkeletonPoseData()
    {
        var pose = new OVRSkeleton.SkeletonPoseData();

        pose.RootPose = new OVRPlugin.Posef
        {
            Position = ToPluginVector(rootPosition),
            Orientation = ToPluginQuaternion(rootRotation)
        };

        pose.RootScale = rootScale;
        pose.IsDataValid = dataValid;
        pose.IsDataHighConfidence = dataValid;
        pose.SkeletonChangedCount = 0;

        pose.BoneTranslations =
            new OVRPlugin.Vector3f[JointCount];

        pose.BoneRotations =
            new OVRPlugin.Quatf[JointCount];

        for (int i = 0; i < JointCount; i++)
        {
            pose.BoneTranslations[i] =
                ToPluginVector(bonePositions[i]);

            pose.BoneRotations[i] =
                ToPluginQuaternion(boneRotations[i]);
        }

        return pose;
    }

    public OVRMesh.MeshType GetMeshType()
    {
        return isLeftHand
            ? OVRMesh.MeshType.XRHandLeft
            : OVRMesh.MeshType.XRHandRight;
    }

    public OVRMeshRenderer.MeshRendererData GetMeshRendererData()
    {
        return new OVRMeshRenderer.MeshRendererData
        {
            IsDataValid = dataValid,
            IsDataHighConfidence = dataValid,
            ShouldUseSystemGestureMaterial = false
        };
    }

    private static OVRPlugin.Vector3f ToPluginVector(Vector3 value)
    {
        return new OVRPlugin.Vector3f
        {
            x = value.x,
            y = value.y,
            z = -value.z
        };
    }

    private static OVRPlugin.Quatf ToPluginQuaternion(Quaternion value)
    {
        return new OVRPlugin.Quatf
        {
            x = value.x,
            y = value.y,
            z = -value.z,
            w = -value.w
        };
    }
}
