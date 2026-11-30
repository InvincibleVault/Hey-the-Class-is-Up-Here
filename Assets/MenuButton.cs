using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using MetaQuest3S.Input;
using XRInputDevice = UnityEngine.XR.InputDevice;
using XRCommonUsages = UnityEngine.XR.CommonUsages;

public enum MenuToggleFallbackButton
{
    None,
    LeftMenu,
    LeftY_Secondary,
    LeftX_Primary,
    RightB_Secondary
}

/// <summary>
/// Toggles a target menu GameObject and positions it in front of the player's head when shown.
/// Supports Input System actions with Quest3SInputManager and direct XR InputDevices fallback.
/// </summary>
public class MenuToggle : MonoBehaviour
{
    [SerializeField] private InputActionProperty menuAction; // bind to Menu or Y button
    [SerializeField] private GameObject menu;                // your menu canvas or panel
    [SerializeField] private Transform head;                 // Main Camera in XR Origin
    [SerializeField] private float distance = 1.5f;
    [SerializeField] private MenuToggleFallbackButton fallbackButton = MenuToggleFallbackButton.None;

    private int m_LastToggleFrame = -1;
    private bool m_WasFallbackPressed = false;

    private void OnEnable()
    {
        if (menuAction.action != null)
        {
            menuAction.action.Enable();
            menuAction.action.performed += OnMenuPressed;
        }
    }

    private void OnDisable()
    {
        if (menuAction.action != null)
        {
            menuAction.action.performed -= OnMenuPressed;
            menuAction.action.Disable();
        }
    }

    private void Update()
    {
        if (fallbackButton == MenuToggleFallbackButton.None || m_LastToggleFrame == Time.frameCount)
        {
            return;
        }

        if (CheckFallbackButtonDown())
        {
            ToggleMenu();
        }
    }

    private void OnMenuPressed(InputAction.CallbackContext ctx)
    {
        ToggleMenu();
    }

    public void ToggleMenu()
    {
        if (menu == null || m_LastToggleFrame == Time.frameCount)
        {
            return;
        }

        m_LastToggleFrame = Time.frameCount;
        bool show = !menu.activeSelf;
        menu.SetActive(show);

        if (show)
        {
            PlaceInFrontOfPlayer();
        }
    }

    private void PlaceInFrontOfPlayer()
    {
        Transform headTransform = head;
        if (headTransform == null && Camera.main != null)
        {
            headTransform = Camera.main.transform;
        }
        if (headTransform == null)
        {
            return;
        }

        Vector3 forward = headTransform.forward;
        forward.y = 0f; // ignore looking up/down
        if (forward.sqrMagnitude < 0.001f)
        {
            forward = Vector3.forward;
        }
        forward.Normalize();

        menu.transform.position = headTransform.position + forward * distance;
        menu.transform.rotation = Quaternion.LookRotation(forward);
    }

    private bool CheckFallbackButtonDown()
    {
        var manager = Quest3SInputManager.Instance;
        if (manager != null && IsQuest3SControllerConnected(manager))
        {
            m_WasFallbackPressed = IsQuest3SButtonHeld();
            if (IsQuest3SButtonDown())
            {
                return true;
            }
        }

        InputDeviceCharacteristics handChar = fallbackButton == MenuToggleFallbackButton.RightB_Secondary
            ? (InputDeviceCharacteristics.Right | InputDeviceCharacteristics.Controller)
            : (InputDeviceCharacteristics.Left | InputDeviceCharacteristics.Controller);

        InputFeatureUsage<bool> feature = fallbackButton switch
        {
            MenuToggleFallbackButton.LeftMenu => XRCommonUsages.menuButton,
            MenuToggleFallbackButton.LeftY_Secondary or MenuToggleFallbackButton.RightB_Secondary => XRCommonUsages.secondaryButton,
            _ => XRCommonUsages.primaryButton
        };

        bool pressedNow = false;
        var devices = new List<XRInputDevice>();
        InputDevices.GetDevicesWithCharacteristics(handChar, devices);
        foreach (var device in devices)
        {
            if (device.TryGetFeatureValue(feature, out bool pressed) && pressed)
            {
                pressedNow = true;
                break;
            }
        }

        if (pressedNow)
        {
            if (!m_WasFallbackPressed)
            {
                m_WasFallbackPressed = true;
                return true;
            }
        }
        else
        {
            m_WasFallbackPressed = false;
        }

        return false;
    }

    private bool IsQuest3SControllerConnected(Quest3SInputManager manager)
    {
        return fallbackButton == MenuToggleFallbackButton.RightB_Secondary
            ? (manager.Right != null && manager.Right.IsConnected)
            : (manager.Left != null && manager.Left.IsConnected);
    }

    private bool IsQuest3SButtonDown()
    {
        return fallbackButton switch
        {
            MenuToggleFallbackButton.LeftMenu => Quest3SInputManager.GetButtonDown(Quest3SButton.LeftMenu),
            MenuToggleFallbackButton.LeftY_Secondary => Quest3SInputManager.GetButtonDown(Quest3SButton.Y),
            MenuToggleFallbackButton.LeftX_Primary => Quest3SInputManager.GetButtonDown(Quest3SButton.X),
            MenuToggleFallbackButton.RightB_Secondary => Quest3SInputManager.GetButtonDown(Quest3SButton.B),
            _ => false
        };
    }

    private bool IsQuest3SButtonHeld()
    {
        return fallbackButton switch
        {
            MenuToggleFallbackButton.LeftMenu => Quest3SInputManager.GetButton(Quest3SButton.LeftMenu),
            MenuToggleFallbackButton.LeftY_Secondary => Quest3SInputManager.GetButton(Quest3SButton.Y),
            MenuToggleFallbackButton.LeftX_Primary => Quest3SInputManager.GetButton(Quest3SButton.X),
            MenuToggleFallbackButton.RightB_Secondary => Quest3SInputManager.GetButton(Quest3SButton.B),
            _ => false
        };
    }
}