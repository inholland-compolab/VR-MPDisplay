
using UnityEngine;
using UnityEngine.EventSystems;

public class DragonflyButtonPressAnimation : MonoBehaviour,
    IPointerDownHandler,
    IPointerUpHandler,
    IPointerExitHandler
{
    [Header("Button")]
    [SerializeField] private Transform buttonTop;
    [SerializeField] private DragonflyResetManager resetManager;

    [Header("Movement")]
    [SerializeField] private float raisedLocalY = 1f;
    [SerializeField] private float pressedLocalY = 0.55f;
    [SerializeField] private float smoothTime = 0.06f;

    private float velocity;
    private bool isPressed;
    private bool subscribedToNetwork;

    private void Awake()
    {
        if (buttonTop == null)
        {
            Debug.LogError("[BUTTON-ANIMATION] Button Top is not assigned!", this);
            return;
        }

        Vector3 position = buttonTop.localPosition;
        position.y = raisedLocalY;
        buttonTop.localPosition = position;
    }

    private void Update()
    {
        // Subscribe once the Reset Manager has spawned.
        if (!subscribedToNetwork &&
            resetManager != null &&
            resetManager.IsSpawned)
        {
            resetManager.ResetButtonPressed.OnValueChanged +=
                OnNetworkButtonPressedChanged;

            subscribedToNetwork = true;

            isPressed = resetManager.ResetButtonPressed.Value;
        }

        if (buttonTop == null)
            return;

        float targetY = isPressed ? pressedLocalY : raisedLocalY;

        Vector3 position = buttonTop.localPosition;

        position.y = Mathf.SmoothDamp(
            position.y,
            targetY,
            ref velocity,
            smoothTime
        );

        buttonTop.localPosition = position;
    }

    private void OnNetworkButtonPressedChanged(
        bool previousValue, bool newValue)
    {
        isPressed = newValue;
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        SetPressed(true);
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        SetPressed(false);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        SetPressed(false);
    }

    private void SetPressed(bool pressed)
    {
        // Immediate local visual response.
        isPressed = pressed;

        // Synchronise the state with the other headset.
        if (resetManager != null && resetManager.IsSpawned)
        {
            resetManager.SetResetButtonPressed(pressed);
        }
    }

    private void OnDisable()
    {
        if (subscribedToNetwork && resetManager != null)
        {
            resetManager.ResetButtonPressed.OnValueChanged -=
                OnNetworkButtonPressedChanged;

            subscribedToNetwork = false;
        }

        isPressed = false;
    }
}
