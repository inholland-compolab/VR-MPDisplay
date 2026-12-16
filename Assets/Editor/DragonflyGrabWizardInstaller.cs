
using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unity.Netcode;
using Oculus.Interaction;
using Oculus.Interaction.HandGrab;
using Meta.XR.MultiplayerBlocks.NGO;
using Meta.XR.MultiplayerBlocks.Shared;

public static class DragonflyGrabWizardInstaller
{
    private const string PartUnityTag = "DragonflyInteractable";
    private const string PartMetaTag = "DragonflyIndividualPart";
    private const string GripSelectorName = "GripButtonSelector";

    private const float RequiredOutlineWidth = 0.005f;
    private static readonly Color RequiredGhostColor = 
        new Color(0.42f, 0.44f, 0.47f, 0.15f);

    [MenuItem("Tools/Dragonfly/Install Mesh Grab Setup on All Tagged Parts")]
    private static void InstallMeshGrabSetup()
    {
        if (EditorApplication.isPlaying)
        {
            Debug.LogError(
                "Stop Play Mode before installing the individual-part setup.");
            return;
        }

        GameObject[] targets =
            UnityEngine.Object.FindObjectsByType<GameObject>(
                FindObjectsInactive.Include)
            .Where(o => o.scene.IsValid() && o.CompareTag(PartUnityTag))
            .ToArray();

        if (targets.Length == 0)
        {
            Debug.LogError("No DragonflyInteractable objects found.");
            return;
        }

        const string wizardTypeName =
            "Oculus.Interaction.Editor.QuickActions.GrabWizard";

        Type wizardType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(wizardTypeName))
            .FirstOrDefault(t => t != null);

        MethodInfo createMethod = wizardType?.BaseType?.GetMethod(
            "CreateWithDefaults",
            BindingFlags.Static | BindingFlags.NonPublic);

        if (wizardType == null || createMethod == null)
        {
            Debug.LogError(
                "Could not find Meta Grab Wizard. No parts were changed.");
            return;
        }

        MethodInfo genericMethod =
            createMethod.MakeGenericMethod(wizardType);

        int installed = 0;
        int skipped = 0;
        int meshCollidersAdded = 0;
        int pinchConfigured = 0;
        int pinchSkipped = 0;
        int tagSetsConfigured = 0;
        int networkingAdded = 0;
        int localSpaceConfigured = 0;
        int selectionHandlersAdded = 0;
        int selectionHandlersAlreadyPresent = 0;
        int reattachmentAdded = 0;
        int reattachmentAlreadyPresent = 0;
        int ghostAppearancesUpdated = 0;
        int failed = 0;

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();

        Undo.SetCurrentGroupName(
            "Install Dragonfly Individual Grab and Reattachment");

        try
        {
            foreach (GameObject target in targets)
            {
                try
                {
                    bool hasGrab =
                        target.GetComponentInChildren<GrabInteractable>(true)
                        != null;

                    bool hasHandGrab =
                        target.GetComponentInChildren<HandGrabInteractable>(true)
                        != null;

                    if (!hasGrab || !hasHandGrab)
                    {
                        genericMethod.Invoke(
                            null,
                            new object[] { target, true, null });

                        installed++;
                    }
                    else
                    {
                        skipped++;
                    }

                    HandGrabInteractable[] handGrabs =
                        target.GetComponentsInChildren<HandGrabInteractable>(true);

                    if (handGrabs.Length == 0)
                    {
                        Debug.LogWarning(
                            "No HandGrabInteractable found on " + target.name,
                            target);

                        pinchSkipped++;
                    }
                    else
                    {
                        foreach (HandGrabInteractable handGrab in handGrabs)
                        {
                            if (SetPinchOnly(handGrab))
                                pinchConfigured++;
                            else
                                pinchSkipped++;
                        }
                    }

                    GrabInteractable[] grabs =
                        target.GetComponentsInChildren<GrabInteractable>(true);

                    if (grabs.Length == 0)
                    {
                        throw new InvalidOperationException(
                            "No GrabInteractable found on " + target.name);
                    }

                    foreach (GrabInteractable grab in grabs)
                    {
                        ConfigureTagSet(grab.gameObject, PartMetaTag);
                        tagSetsConfigured++;
                    }

                    Collider existingCollider =
                        target.GetComponent<Collider>();

                    if (existingCollider == null)
                    {
                        Mesh mesh = null;

                        MeshFilter meshFilter =
                            target.GetComponent<MeshFilter>();

                        if (meshFilter != null)
                            mesh = meshFilter.sharedMesh;

                        if (mesh == null)
                        {
                            SkinnedMeshRenderer skinned =
                                target.GetComponent<SkinnedMeshRenderer>();

                            if (skinned != null)
                                mesh = skinned.sharedMesh;
                        }

                        if (mesh != null)
                        {
                            MeshCollider meshCollider =
                                Undo.AddComponent<MeshCollider>(target);

                            Undo.RecordObject(
                                meshCollider,
                                "Configure New Mesh Collider");

                            meshCollider.sharedMesh = mesh;
                            meshCollider.convex = true;
                            meshCollider.isTrigger = true;

                            EditorUtility.SetDirty(meshCollider);
                            meshCollidersAdded++;
                        }
                        else
                        {
                            Debug.LogWarning(
                                "No collider or mesh found on " +
                                target.name +
                                ". Existing child colliders were left unchanged.",
                                target);
                        }
                    }

                    DragonflySelectionHandler selectionHandler =
                        target.GetComponent<DragonflySelectionHandler>();

                    if (selectionHandler == null)
                    {
                        Undo.AddComponent<DragonflySelectionHandler>(target);
                        selectionHandlersAdded++;
                    }
                    else
                    {
                        selectionHandlersAlreadyPresent++;
                    }

                    networkingAdded += InstallNetworking(target);
                    localSpaceConfigured++;

                    DragonflyPartReattachment reattachment =
                        target.GetComponent<DragonflyPartReattachment>();

                    if (reattachment == null)
                    {
                        reattachment =
                            Undo.AddComponent<DragonflyPartReattachment>(target);

                        reattachmentAdded++;
                    }
                    else
                    {
                        reattachmentAlreadyPresent++;
                    }

                    SetGhostAppearance(reattachment);
                    ghostAppearancesUpdated++;

                    EditorUtility.SetDirty(target);
                    EditorSceneManager.MarkSceneDirty(target.scene);

                    Debug.Log(
                        "Individual grab, selection, Meta TagSet, networking, " +
                        "Local Space, reattachment and ghost appearance configured for " +
                        target.name,
                        target);
                }
                catch (Exception exception)
                {
                    failed++;

                    Exception actual =
                        exception is TargetInvocationException &&
                        exception.InnerException != null
                            ? exception.InnerException
                            : exception;

                    Debug.LogError(
                        "Failed to configure " + target.name + ": " + actual,
                        target);
                }
            }

            int configuredInteractors =
                ConfigureInteractorFilters(
                    GripSelectorName,
                    PartMetaTag);

            Debug.Log(
                "Grip interactors configured: " + configuredInteractors);
        }
        catch (Exception exception)
        {
            Exception actual =
                exception is TargetInvocationException &&
                exception.InnerException != null
                    ? exception.InnerException
                    : exception;

            Debug.LogError(
                "Grip filter configuration failed: " + actual);
        }
        finally
        {
            Undo.CollapseUndoOperations(group);
        }

        Debug.Log(
            "Individual-part setup finished. " +
            "New grab setups: " + installed +
            ", existing grab setups: " + skipped +
            ", hand grabs set to Pinch: " + pinchConfigured +
            ", pinch settings skipped: " + pinchSkipped +
            ", Meta TagSets configured: " + tagSetsConfigured +
            ", new Mesh Colliders added: " + meshCollidersAdded +
            ", networking components added: " + networkingAdded +
            ", Local Space enabled: " + localSpaceConfigured +
            ", selection handlers added: " + selectionHandlersAdded +
            ", selection handlers already present: " +
            selectionHandlersAlreadyPresent +
            ", reattachment components added: " + reattachmentAdded +
            ", reattachment components already present: " +
            reattachmentAlreadyPresent +
            ", ghost appearances updated: " + ghostAppearancesUpdated +
            ", failed parts: " + failed +
            ", tagged parts: " + targets.Length +
            ". Grip requires " + PartMetaTag + ".");
    }

    private static void SetGhostAppearance(
        DragonflyPartReattachment component)
    {
        if (component == null)
        {
            throw new InvalidOperationException(
                "DragonflyPartReattachment is missing.");
        }

        SerializedObject serialized = new SerializedObject(component);

        SerializedProperty width =
            serialized.FindProperty("outlineWidth");

        SerializedProperty color =
            serialized.FindProperty("ghostColor");

        if (width == null ||
            width.propertyType != SerializedPropertyType.Float)
        {
            throw new InvalidOperationException(
                "Could not find outlineWidth on " + component.name);
        }

        if (color == null ||
            color.propertyType != SerializedPropertyType.Color)
        {
            throw new InvalidOperationException(
                "Could not find ghostColor on " + component.name);
        }

        Undo.RecordObject(
            component,
            "Set Dragonfly Ghost Appearance");

        width.floatValue = RequiredOutlineWidth;
        color.colorValue = RequiredGhostColor;

        serialized.ApplyModifiedProperties();

        EditorUtility.SetDirty(component);

        EditorSceneManager.MarkSceneDirty(
            component.gameObject.scene);
    }

    private static int InstallNetworking(GameObject target)
    {
        int added = 0;

        if (target.GetComponent<NetworkObject>() == null)
        {
            Undo.AddComponent<NetworkObject>(target);
            added++;
        }

        ClientNetworkTransform networkTransform =
            target.GetComponent<ClientNetworkTransform>();

        if (networkTransform == null)
        {
            networkTransform =
                Undo.AddComponent<ClientNetworkTransform>(target);

            added++;
        }

        SetLocalSpaceEnabled(networkTransform);

        if (target.GetComponent<TransferOwnershipOnSelect>() == null)
        {
            Undo.AddComponent<TransferOwnershipOnSelect>(target);
            added++;
        }

        if (target.GetComponent<TransferOwnershipNGO>() == null)
        {
            Undo.AddComponent<TransferOwnershipNGO>(target);
            added++;
        }

        return added;
    }

    private static void SetLocalSpaceEnabled(
        ClientNetworkTransform networkTransform)
    {
        SerializedObject serialized =
            new SerializedObject(networkTransform);

        SerializedProperty iterator = serialized.GetIterator();
        bool found = false;

        while (iterator.Next(true))
        {
            if (iterator.propertyType == SerializedPropertyType.Boolean &&
                iterator.name.IndexOf(
                    "InLocalSpace",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Undo.RecordObject(
                    networkTransform,
                    "Enable Local Space on Individual Part");

                iterator.boolValue = true;
                found = true;
                break;
            }
        }

        if (!found)
        {
            throw new InvalidOperationException(
                "Could not find the In Local Space setting on " +
                networkTransform.name);
        }

        serialized.ApplyModifiedProperties();

        EditorUtility.SetDirty(networkTransform);

        EditorSceneManager.MarkSceneDirty(
            networkTransform.gameObject.scene);
    }

    private static void ConfigureTagSet(GameObject target, string tag)
    {
        TagSet set = target.GetComponent<TagSet>();

        if (set == null)
            set = Undo.AddComponent<TagSet>(target);

        SerializedObject so = new SerializedObject(set);
        SerializedProperty tags = so.FindProperty("_tags");

        if (tags == null || !tags.isArray)
        {
            throw new InvalidOperationException(
                "TagSet _tags field not found on " + target.name);
        }

        Undo.RecordObject(set, "Configure Individual Part TagSet");

        tags.arraySize = 1;
        tags.GetArrayElementAtIndex(0).stringValue = tag;

        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(set);
    }

    private static int ConfigureInteractorFilters(
        string selectorName,
        string requiredTag)
    {
        GrabInteractor[] interactors =
            UnityEngine.Object.FindObjectsByType<GrabInteractor>(
                FindObjectsInactive.Include);

        var matches = new List<GrabInteractor>();

        foreach (GrabInteractor candidate in interactors)
        {
            SerializedObject so = new SerializedObject(candidate);
            SerializedProperty selector = so.FindProperty("_selector");

            if (selector == null ||
                selector.objectReferenceValue == null)
            {
                continue;
            }

            UnityEngine.Object reference =
                selector.objectReferenceValue;

            GameObject selectorObject = reference as GameObject;

            if (reference is Component component)
                selectorObject = component.gameObject;

            if (selectorObject != null &&
                selectorObject.name == selectorName)
            {
                matches.Add(candidate);
            }
        }

        if (matches.Count == 0)
        {
            throw new InvalidOperationException(
                "No GrabInteractor uses " + selectorName + ".");
        }

        foreach (GrabInteractor target in matches)
        {
            TagSetFilter filter =
                target.GetComponent<TagSetFilter>();

            if (filter == null)
            {
                filter = Undo.AddComponent<TagSetFilter>(
                    target.gameObject);
            }

            SerializedObject filterSO =
                new SerializedObject(filter);

            SerializedProperty required =
                filterSO.FindProperty("_requireTags");

            SerializedProperty excluded =
                filterSO.FindProperty("_excludeTags");

            if (required == null ||
                excluded == null ||
                !required.isArray ||
                !excluded.isArray)
            {
                throw new InvalidOperationException(
                    "TagSetFilter fields not found on " + target.name);
            }

            Undo.RecordObject(filter, "Configure Grip Tag Filter");

            required.arraySize = 1;
            required.GetArrayElementAtIndex(0).stringValue = requiredTag;
            excluded.arraySize = 0;

            filterSO.ApplyModifiedProperties();
            EditorUtility.SetDirty(filter);

            SerializedObject targetSO =
                new SerializedObject(target);

            SerializedProperty filters =
                FindFiltersProperty(targetSO);

            if (filters == null || !filters.isArray)
            {
                throw new InvalidOperationException(
                    "GrabInteractor Interactable Filters list not found.");
            }

            if (filters.arraySize > 0 &&
                filters.GetArrayElementAtIndex(0).propertyType !=
                SerializedPropertyType.ObjectReference)
            {
                throw new InvalidOperationException(
                    "Interactable Filters entries are not object references.");
            }

            Undo.RecordObject(target, "Assign Grip Filter");

            filters.arraySize = 1;
            filters.GetArrayElementAtIndex(0).objectReferenceValue = filter;

            targetSO.ApplyModifiedProperties();

            EditorUtility.SetDirty(target);
            EditorSceneManager.MarkSceneDirty(target.gameObject.scene);
        }

        return matches.Count;
    }

    private static SerializedProperty FindFiltersProperty(
        SerializedObject so)
    {
        SerializedProperty iterator = so.GetIterator();

        while (iterator.Next(true))
        {
            if (iterator.isArray &&
                iterator.propertyPath.IndexOf(
                    "interactableFilters",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return so.FindProperty(iterator.propertyPath);
            }
        }

        return null;
    }

    private static bool SetPinchOnly(
        HandGrabInteractable handGrab)
    {
        SerializedObject serialized =
            new SerializedObject(handGrab);

        SerializedProperty property = null;
        SerializedProperty iterator = serialized.GetIterator();

        while (iterator.Next(true))
        {
            if (iterator.propertyType == SerializedPropertyType.Enum &&
                iterator.propertyPath.IndexOf(
                    "supportedgrabtypes",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                property =
                    serialized.FindProperty(iterator.propertyPath);
                break;
            }
        }

        if (property == null ||
            !property.enumNames.Contains("Pinch"))
        {
            Debug.LogWarning(
                "Could not find Supported Grab Types Pinch on " +
                handGrab.name,
                handGrab);

            return false;
        }

        string fieldName =
            property.propertyPath.Split('.').Last();

        FieldInfo field = null;
        Type currentType = handGrab.GetType();

        while (currentType != null && field == null)
        {
            field = currentType.GetField(
                fieldName,
                BindingFlags.Instance |
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly);

            currentType = currentType.BaseType;
        }

        if (field == null || !field.FieldType.IsEnum)
        {
            Debug.LogWarning(
                "Could not resolve grab-type enum on " +
                handGrab.name,
                handGrab);

            return false;
        }

        string pinchName = field.FieldType.GetEnumNames()
            .FirstOrDefault(n => string.Equals(
                n,
                "Pinch",
                StringComparison.OrdinalIgnoreCase));

        if (pinchName == null)
        {
            Debug.LogWarning(
                "Pinch is not defined by the grab-type enum on " +
                handGrab.name,
                handGrab);

            return false;
        }

        Undo.RecordObject(
            handGrab,
            "Set Hand Grab to Pinch Only");

        property.intValue = Convert.ToInt32(
            Enum.Parse(field.FieldType, pinchName));

        serialized.ApplyModifiedProperties();

        EditorUtility.SetDirty(handGrab);
        EditorSceneManager.MarkSceneDirty(handGrab.gameObject.scene);

        return true;
    }
}
