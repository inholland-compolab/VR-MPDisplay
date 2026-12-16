
using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.Netcode;
using Oculus.Interaction;
using Oculus.Interaction.HandGrab;
using Meta.XR.MultiplayerBlocks.NGO;
using Meta.XR.MultiplayerBlocks.Shared;
using Unity.Netcode.Components;

public static class DragonflyWholePlaneInstaller
{
    private const string PlaneTag = "DragonflyWholePlane";
    private const string WizardTypeName =
        "Oculus.Interaction.Editor.QuickActions.GrabWizard";

    [MenuItem("Tools/Dragonfly/Install Whole Plane Grab")]
    private static void InstallWholePlaneGrab()
    {
        if (EditorApplication.isPlaying)
        {
            Debug.LogError(
                "Dragonfly: Stop Play Mode before installing the whole-plane setup.");
            return;
        }

        GameObject[] targets =
            UnityEngine.Object.FindObjectsByType<GameObject>(
                FindObjectsInactive.Include)
            .Where(obj =>
                obj.scene.IsValid() &&
                obj.CompareTag(PlaneTag))
            .ToArray();

        if (targets.Length != 1)
        {
            Debug.LogError(
                $"Expected exactly one object tagged {PlaneTag}; " +
                $"found {targets.Length}. Nothing changed.");
            return;
        }

        GameObject plane = targets[0];

        Undo.IncrementCurrentGroup();
        int undoGroup = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName(
            "Install Whole Plane Grab and Networking");

        try
        {
            // 1. Reset manager.
            DragonflyResetManager resetManager =
                plane.GetComponent<DragonflyResetManager>();

            if (resetManager == null)
            {
                resetManager =
                    Undo.AddComponent<DragonflyResetManager>(plane);

                Debug.Log(
                    "Added DragonflyResetManager to the aircraft root.",
                    plane);
            }

            EditorUtility.SetDirty(resetManager);

            // 2. Rigidbody and Grabbable.
            Rigidbody body = plane.GetComponent<Rigidbody>();

            if (body == null)
                body = Undo.AddComponent<Rigidbody>(plane);

            Grabbable grabbable = plane.GetComponent<Grabbable>();

            if (grabbable == null)
                grabbable = Undo.AddComponent<Grabbable>(plane);

            // 2.1. Keep the whole-aircraft Rigidbody kinematic.
            DragonflyKinematicLock kinematicLock =
                plane.GetComponent<DragonflyKinematicLock>();

            if (kinematicLock == null)
            {
                kinematicLock =
                    Undo.AddComponent<DragonflyKinematicLock>(plane);

                Debug.Log(
                    "Added DragonflyKinematicLock to the aircraft root.",
                    plane);
            }

            EditorUtility.SetDirty(kinematicLock);

            // 2.2. Dynamic Palm detection bounds.
            DragonflyPalmDetectionBounds palmDetectionBounds =
                plane.GetComponent<DragonflyPalmDetectionBounds>();

            if (palmDetectionBounds == null)
            {
                palmDetectionBounds =
                    Undo.AddComponent<DragonflyPalmDetectionBounds>(plane);

                Debug.Log(
                    "Added DragonflyPalmDetectionBounds to the aircraft root.",
                    plane);
            }

            EditorUtility.SetDirty(palmDetectionBounds);

            // 3. Whole-plane selection handler.
            DragonflySelectionHandler selectionHandler =
                plane.GetComponent<DragonflySelectionHandler>();

            if (selectionHandler == null)
            {
                selectionHandler =
                    Undo.AddComponent<DragonflySelectionHandler>(plane);
            }

            EditorUtility.SetDirty(selectionHandler);

            // 4. Calculate aircraft bounds from child renderers.
            Renderer[] renderers =
                plane.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.transform != plane.transform)
                .ToArray();

            if (renderers.Length == 0)
            {
                throw new InvalidOperationException(
                    "No child renderers found to size the aircraft colliders.");
            }

            Bounds localBounds = CalculateLocalBounds(
                plane.transform, renderers);

            if (localBounds.size.sqrMagnitude < 0.0001f)
            {
                throw new InvalidOperationException(
                    "Calculated aircraft bounds are too small to use.");
            }

            // 5. Add or reuse two root Box Colliders.
            BoxCollider[] boxes = plane.GetComponents<BoxCollider>();

            BoxCollider first;
            BoxCollider second;

            if (boxes.Length == 0)
            {
                first = Undo.AddComponent<BoxCollider>(plane);
                second = Undo.AddComponent<BoxCollider>(plane);
            }
            else if (boxes.Length == 1)
            {
                first = boxes[0];
                second = Undo.AddComponent<BoxCollider>(plane);
            }
            else
            {
                first = boxes[0];
                second = boxes[1];

                if (boxes.Length > 2)
                {
                    Debug.LogWarning(
                        "More than two root Box Colliders already exist. " +
                        "Extra colliders were left untouched.", plane);
                }
            }

            Undo.RecordObject(first, "Configure First Plane Collider");
            Undo.RecordObject(second, "Configure Second Plane Collider");

            Vector3 size = localBounds.size;
            bool splitX = size.x >= size.z;

            Vector3 firstSize = size;
            Vector3 secondSize = size;
            Vector3 firstCenter = localBounds.center;
            Vector3 secondCenter = localBounds.center;

            if (splitX)
            {
                firstSize.x = size.x * 0.55f;
                secondSize.x = size.x * 0.55f;

                firstCenter.x =
                    localBounds.min.x + firstSize.x * 0.5f;

                secondCenter.x =
                    localBounds.max.x - secondSize.x * 0.5f;
            }
            else
            {
                firstSize.z = size.z * 0.55f;
                secondSize.z = size.z * 0.55f;

                firstCenter.z =
                    localBounds.min.z + firstSize.z * 0.5f;

                secondCenter.z =
                    localBounds.max.z - secondSize.z * 0.5f;
            }

            first.center = firstCenter;
            first.size = firstSize;
            first.isTrigger = false;

            second.center = secondCenter;
            second.size = secondSize;
            second.isTrigger = true;

            EditorUtility.SetDirty(body);
            EditorUtility.SetDirty(grabbable);
            EditorUtility.SetDirty(first);
            EditorUtility.SetDirty(second);

            // 6. Ensure whole-plane networking components on the root.
            int networkingAdded = 0;

            if (plane.GetComponent<NetworkObject>() == null)
            {
                Undo.AddComponent<NetworkObject>(plane);
                networkingAdded++;
            }

            if (plane.GetComponent<ClientNetworkTransform>() == null)
            {
                Undo.AddComponent<ClientNetworkTransform>(plane);
                networkingAdded++;
            }

            if (plane.GetComponent<TransferOwnershipOnSelect>() == null)
            {
                Undo.AddComponent<TransferOwnershipOnSelect>(plane);
                networkingAdded++;
            }

            if (plane.GetComponent<TransferOwnershipNGO>() == null)
            {
                Undo.AddComponent<TransferOwnershipNGO>(plane);
                networkingAdded++;
            }

            // 7. Install and configure room alignment.
            GameObject[] alignmentObjects =
                UnityEngine.Object.FindObjectsByType<GameObject>(
                    FindObjectsInactive.Include)
                .Where(obj =>
                    obj.scene == plane.scene &&
                    obj.name == "DragonflyRoomAlignment")
                .ToArray();

            if (alignmentObjects.Length > 1)
            {
                throw new InvalidOperationException(
                    "More than one DragonflyRoomAlignment GameObject exists.");
            }

            GameObject alignmentObject;

            if (alignmentObjects.Length == 1)
            {
                alignmentObject = alignmentObjects[0];
            }
            else
            {
                alignmentObject = new GameObject(
                    "DragonflyRoomAlignment");

                Undo.RegisterCreatedObjectUndo(
                    alignmentObject,
                    "Create Dragonfly Room Alignment");

                SceneManager.MoveGameObjectToScene(
                    alignmentObject,
                    plane.scene);
            }

            DragonflyRoomAlignment roomAlignment =
                alignmentObject.GetComponent<DragonflyRoomAlignment>();

            if (roomAlignment == null)
            {
                roomAlignment =
                    Undo.AddComponent<DragonflyRoomAlignment>(
                        alignmentObject);
            }

            GameObject[] trackingSpaceObjects =
                UnityEngine.Object.FindObjectsByType<GameObject>(
                    FindObjectsInactive.Include)
                .Where(obj =>
                    obj.scene == plane.scene &&
                    obj.name == "TrackingSpace")
                .ToArray();

            if (trackingSpaceObjects.Length != 1)
            {
                throw new InvalidOperationException(
                    "Expected exactly one TrackingSpace in the scene; found " +
                    trackingSpaceObjects.Length + ".");
            }

            // Find the existing Multiplayer Spawn component.
            DragonflyMultiplayerSpawn[] spawnObjects =
                UnityEngine.Object.FindObjectsByType<DragonflyMultiplayerSpawn>(
                    FindObjectsInactive.Include)
                .Where(spawn =>
                    spawn.gameObject.scene == plane.scene)
                .ToArray();

            if (spawnObjects.Length != 1)
            {
                throw new InvalidOperationException(
                    "Expected exactly one DragonflyMultiplayerSpawn in the scene; found " +
                    spawnObjects.Length + ".");
            }

            DragonflyMultiplayerSpawn multiplayerSpawn = spawnObjects[0];

            // Verify the expected Camera Rig hierarchy.
            if (trackingSpaceObjects[0].transform.parent !=
                multiplayerSpawn.transform)
            {
                throw new InvalidOperationException(
                    "TrackingSpace is not a direct child of the Camera Rig " +
                    "containing DragonflyMultiplayerSpawn.");
            }

            // Always refresh the TrackingSpace reference.
            SerializedObject roomAlignmentSerialized =
                new SerializedObject(roomAlignment);

            SerializedProperty trackingSpaceProperty =
                roomAlignmentSerialized.FindProperty("trackingSpace");

            if (trackingSpaceProperty == null)
            {
                throw new InvalidOperationException(
                    "Could not find the TrackingSpace reference field.");
            }

            Undo.RecordObject(
                roomAlignment,
                "Configure Dragonfly Tracking Space");

            trackingSpaceProperty.objectReferenceValue =
                trackingSpaceObjects[0].transform;

            roomAlignmentSerialized.ApplyModifiedProperties();

            EditorUtility.SetDirty(roomAlignment);

            // Add or reuse the network alignment component.
            DragonflyAlignmentNetwork alignmentNetwork =
                plane.GetComponent<DragonflyAlignmentNetwork>();

            if (alignmentNetwork == null)
            {
                alignmentNetwork =
                    Undo.AddComponent<DragonflyAlignmentNetwork>(plane);

                networkingAdded++;
            }

            // Configure only fields that exist in the current
            // DragonflyAlignmentNetwork script.
            SerializedObject alignmentNetworkSerialized =
                new SerializedObject(alignmentNetwork);

            SerializedProperty roomAlignmentProperty =
                alignmentNetworkSerialized.FindProperty("roomAlignment");

            SerializedProperty multiplayerSpawnProperty =
                alignmentNetworkSerialized.FindProperty("multiplayerSpawn");

            if (roomAlignmentProperty == null ||
                multiplayerSpawnProperty == null)
            {
                throw new InvalidOperationException(
                    "Could not find the required serialized fields on " +
                    "DragonflyAlignmentNetwork. Check the field names.");
            }

            Undo.RecordObject(
                alignmentNetwork,
                "Configure Dragonfly Network Alignment");

            roomAlignmentProperty.objectReferenceValue =
                roomAlignment;

            multiplayerSpawnProperty.objectReferenceValue =
                multiplayerSpawn;

            alignmentNetworkSerialized.ApplyModifiedProperties();

            EditorUtility.SetDirty(alignmentNetwork);

            Debug.Log(
                "Room alignment references configured successfully.",
                plane);

            // 8. Find the existing whole-plane Meta Grab Wizard setup.
            Transform interactionRoot = plane.transform
                .Cast<Transform>()
                .FirstOrDefault(t =>
                    t.name.StartsWith(
                        "ISDK_HandGrabInteraction",
                        StringComparison.Ordinal));

            HandGrabInteractable handGrab = interactionRoot != null
                ? interactionRoot.GetComponentInChildren
                    <HandGrabInteractable>(true)
                : null;

            GrabInteractable controllerGrab = interactionRoot != null
                ? interactionRoot.GetComponentInChildren
                    <GrabInteractable>(true)
                : null;

            // Create the Wizard setup if it doesn't already exist.
            if (interactionRoot == null)
            {
                Type wizardType =
                    AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType(WizardTypeName))
                    .FirstOrDefault(t => t != null);

                MethodInfo createMethod = wizardType?.BaseType?.GetMethod(
                    "CreateWithDefaults",
                    BindingFlags.Static | BindingFlags.NonPublic);

                if (wizardType == null || createMethod == null)
                {
                    throw new InvalidOperationException(
                        "Meta Grab Wizard could not be located.");
                }

                var previousHands = new HashSet<HandGrabInteractable>(
                    plane.GetComponentsInChildren
                        <HandGrabInteractable>(true));

                var previousGrabs = new HashSet<GrabInteractable>(
                    plane.GetComponentsInChildren
                        <GrabInteractable>(true));

                createMethod.MakeGenericMethod(wizardType).Invoke(
                    null, new object[] { plane, true, null });

                interactionRoot = plane.transform
                    .Cast<Transform>()
                    .FirstOrDefault(t =>
                        t.name.StartsWith(
                            "ISDK_HandGrabInteraction",
                            StringComparison.Ordinal));

                if (interactionRoot == null)
                {
                    throw new InvalidOperationException(
                        "The wizard did not create the expected interaction child.");
                }

                handGrab = interactionRoot.GetComponentInChildren
                    <HandGrabInteractable>(true);

                controllerGrab = interactionRoot.GetComponentInChildren
                    <GrabInteractable>(true);

                if (handGrab == null || controllerGrab == null ||
                    previousHands.Contains(handGrab) ||
                    previousGrabs.Contains(controllerGrab))
                {
                    throw new InvalidOperationException(
                        "The wizard did not create new hand and controller interactions.");
                }
            }

            if (handGrab == null || controllerGrab == null)
            {
                throw new InvalidOperationException(
                    "The whole-plane interaction setup is missing a hand " +
                    "or controller Grab Interactable.");
            }

            // 9. Configure the controller GrabInteractable Meta TagSet.
            ConfigureTagSet(controllerGrab.gameObject, PlaneTag);

            // 10. Configure whole-plane hand grab to Palm.
            SerializedObject serializedGrab =
                new SerializedObject(handGrab);

            SerializedProperty supportedTypes = null;
            SerializedProperty iterator = serializedGrab.GetIterator();

            while (iterator.Next(true))
            {
                if (iterator.propertyType == SerializedPropertyType.Enum &&
                    iterator.propertyPath.IndexOf(
                        "supportedgrabtypes",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    supportedTypes =
                        serializedGrab.FindProperty(iterator.propertyPath);
                    break;
                }
            }

            if (supportedTypes == null ||
                !supportedTypes.enumNames.Contains("Palm"))
            {
                throw new InvalidOperationException(
                    "Could not find Palm in the serialized grab-type field.");
            }

            string fieldName =
                supportedTypes.propertyPath.Split('.').Last();

            FieldInfo enumField = null;
            Type currentType = handGrab.GetType();

            while (currentType != null && enumField == null)
            {
                enumField = currentType.GetField(
                    fieldName,
                    BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

                currentType = currentType.BaseType;
            }

            if (enumField == null || !enumField.FieldType.IsEnum)
            {
                throw new InvalidOperationException(
                    "Could not resolve the SDK grab-type enum.");
            }

            string palmName = enumField.FieldType.GetEnumNames()
                .FirstOrDefault(n =>
                    string.Equals(
                        n, "Palm",
                        StringComparison.OrdinalIgnoreCase));

            if (palmName == null)
            {
                throw new InvalidOperationException(
                    "The SDK grab-type enum does not define Palm.");
            }

            Undo.RecordObject(handGrab, "Set Whole Plane Palm Grab");

            supportedTypes.intValue = Convert.ToInt32(
                Enum.Parse(enumField.FieldType, palmName));

            serializedGrab.ApplyModifiedProperties();

            EditorUtility.SetDirty(handGrab);
            EditorUtility.SetDirty(controllerGrab);

            EditorSceneManager.MarkSceneDirty(plane.scene);
            Undo.CollapseUndoOperations(undoGroup);

            Debug.Log(
                "Whole-plane setup complete. Rigidbody, Grabbable, " +
                "kinematic lock, Palm detection bounds, selection handler, " +
                "colliders, Palm hand grab, controller grab, controller " +
                "TagSet, root networking and room alignment were checked. " +
                $"Networking components added: {networkingAdded}. " +
                "Existing controller TagSetFilters were left untouched. " +
                "Individual aircraft parts were not changed.",
                plane);
        }
        catch (Exception exception)
        {
            Exception actual =
                exception is TargetInvocationException &&
                exception.InnerException != null
                    ? exception.InnerException
                    : exception;

            Debug.LogError(
                "Whole-plane setup failed: " + actual.Message +
                ". Inspect the Hierarchy and Console before retrying.",
                plane);
        }
    }

    private static void ConfigureTagSet(GameObject target, string tag)
    {
        TagSet tagSet = target.GetComponent<TagSet>();

        if (tagSet == null)
        {
            tagSet = Undo.AddComponent<TagSet>(target);
        }

        SerializedObject serializedTagSet =
            new SerializedObject(tagSet);

        SerializedProperty tags =
            serializedTagSet.FindProperty("_tags");

        if (tags == null || !tags.isArray)
        {
            throw new InvalidOperationException(
                "Could not find the _tags array on the Meta TagSet component.");
        }

        Undo.RecordObject(tagSet, "Configure Whole Plane Meta TagSet");

        tags.arraySize = 1;
        tags.GetArrayElementAtIndex(0).stringValue = tag;

        serializedTagSet.ApplyModifiedProperties();

        EditorUtility.SetDirty(tagSet);

        Debug.Log(
            $"Configured Meta TagSet on {target.name} with required tag {tag}.",
            target);
    }

    private static Bounds CalculateLocalBounds(
        Transform root, Renderer[] renderers)
    {
        bool initialized = false;
        Bounds bounds = new Bounds(Vector3.zero, Vector3.zero);

        foreach (Renderer renderer in renderers)
        {
            Bounds world = renderer.bounds;
            Vector3 min = world.min;
            Vector3 max = world.max;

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
                Vector3 local = root.InverseTransformPoint(corner);

                if (!initialized)
                {
                    bounds = new Bounds(local, Vector3.zero);
                    initialized = true;
                }
                else
                {
                    bounds.Encapsulate(local);
                }
            }
        }

        return bounds;
    }
}
