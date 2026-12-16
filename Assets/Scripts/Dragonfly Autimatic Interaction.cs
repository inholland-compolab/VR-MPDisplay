
using UnityEngine;

public class DragonflyAutomaticInteraction : MonoBehaviour
{
    private void Start()
    {
        Transform[] allObjects = GetComponentsInChildren<Transform>(true);
        int componentsFound = 0;

        foreach (Transform component in allObjects)
        {
            if (!component.CompareTag("DragonflyInteractable"))
            {
                continue;
            }

            componentsFound++;

            // Preserve the existing Grab Wizard setup.
            // Only add the custom selection-highlighting behaviour.
            if (component.GetComponent<DragonflySelectionHandler>() == null)
            {
                component.gameObject.AddComponent<DragonflySelectionHandler>();
            }

            Debug.Log(
                "Preserved Grab Wizard setup: " + component.name,
                component
            );
        }

        Debug.Log(
            "Dragonfly interaction setup complete. Found: "
            + componentsFound + " tagged components."
        );
    }
}
