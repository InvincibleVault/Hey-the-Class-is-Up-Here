using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using XRInputDevice = UnityEngine.XR.InputDevice;
using XRCommonUsages = UnityEngine.XR.CommonUsages;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
#endif
using MetaQuest3S.Input;

public enum ControllerSpawnButton
{
    A_Or_Primary,
    RightTrigger,
    LeftTrigger,
    X_Button,
    AnyPrimaryOrTrigger,
    B_Or_Secondary
}

public enum ControllerDespawnButton
{
    None,
    X_Or_Primary,
    Y_Or_Secondary,
    B_Button,
    LeftTrigger,
    RightTrigger
}

public enum DespawnMode
{
    LastSpawned,
    ClearAll,
    PointedAt
}

/// <summary>
/// CapstoneObjectSpawner: Manages spawning and despawning 3D objects in the capstone VR prototype.
/// Supports spawning through:
///  1. In-VR UI buttons (ray click, physical poke, or mouse click) via SpawnButton.
///  2. VR controller buttons (e.g. Meta Quest 3S 'B' to spawn, 'X' to despawn) via InputSystem and XR InputDevices.
///  3. Keyboard shortcuts in Editor Play Mode (Space = active, 1-5 = prefab, Backspace = despawn last, C = clear).
/// </summary>
public class CapstoneObjectSpawner : MonoBehaviour
{
    [Header("Spawn Settings")]
    [Tooltip("Where spawned objects appear. Leave empty to use this GameObject's position.")]
    [SerializeField] private Transform spawnPoint;

    [Tooltip("If true, spawns objects in front of the Main Camera so they always appear in front of the player.")]
    [SerializeField] private bool spawnInFrontOfCamera = true;

    [Tooltip("Distance in meters in front of the Main Camera when Spawn In Front Of Camera is enabled.")]
    [SerializeField] private float cameraSpawnDistance = 1.5f;

    [Tooltip("Optional parent for spawned objects, keeps the Hierarchy tidy. Leave empty for scene root.")]
    [SerializeField] private Transform spawnedParent;

    [Tooltip("Random offset applied to each spawn position, per axis. Zero means exact spawn point.")]
    [SerializeField] private Vector3 positionJitter = new Vector3(0.05f, 0.02f, 0.05f);

    [Tooltip("If true, each spawned object gets a random Y rotation.")]
    [SerializeField] private bool randomizeRotationY = true;

    [Header("Objects")]
    [Tooltip("Prefabs in button order. Button 0 spawns index 0, button 1 spawns index 1, and so on.")]
    [SerializeField] private List<GameObject> spawnablePrefabs = new List<GameObject>();

    [Tooltip("Index of the currently active prefab to spawn when pressing controller buttons or Spacebar.")]
    [SerializeField] private int activePrefabIndex = 0;

    [Header("Controller Button Push (Meta Quest 3S / XR)")]
    [Tooltip("Enable spawning objects when pressing a controller button (e.g. 'B').")]
    [SerializeField] private bool enableControllerButtonSpawn = true;

    [Tooltip("Which controller button triggers object spawning.")]
    [SerializeField] private ControllerSpawnButton controllerButton = ControllerSpawnButton.B_Or_Secondary;

    [Tooltip("Enable despawning spawned objects when pressing a controller button (e.g. 'X').")]
    [SerializeField] private bool enableControllerButtonDespawn = true;

    [Tooltip("Which controller button triggers object despawning.")]
    [SerializeField] private ControllerDespawnButton controllerDespawnButton = ControllerDespawnButton.X_Or_Primary;

    [Tooltip("Whether the despawner removes the most recently spawned object or clears all spawned objects.")]
    [SerializeField] private DespawnMode despawnMode = DespawnMode.LastSpawned;

    [Tooltip("Pointed At mode: the left controller's Near-Far Interactor.")]
    [SerializeField] private UnityEngine.XR.Interaction.Toolkit.Interactors.XRBaseInteractor despawnPointer;

    [Tooltip("Play haptic rumble when an object is spawned or despawned.")]
    [SerializeField] private bool enableHaptics = true;

    [Header("Editor Keyboard Shortcuts (Play Mode)")]
    [Tooltip("Enable testing in Editor Play Mode using keyboard (Space = spawn active, 1-5 = spawn specific, Backspace = despawn last, C = clear).")]
    [SerializeField] private bool enableKeyboardShortcuts = true;

    private bool m_WasXrButtonPressed = false;
    private bool m_WasXrDespawnPressed = false;
    private int m_LastControllerSpawnFrame = -1;
    private int m_LastControllerDespawnFrame = -1;
    private GameObject m_ActivePrefabOverride;
    private readonly List<GameObject> m_SpawnedInstances = new List<GameObject>();
#if ENABLE_INPUT_SYSTEM
    private InputAction m_SpawnInputAction;
    private ControllerSpawnButton m_BoundControllerButton;
    private InputAction m_DespawnInputAction;
    private ControllerDespawnButton m_BoundDespawnButton;
#endif

    public int ActivePrefabIndex => activePrefabIndex;
    public Transform SpawnPoint => spawnPoint;

    private void OnEnable()
    {
#if ENABLE_INPUT_SYSTEM
        RebuildSpawnInputAction();
        RebuildDespawnInputAction();
#endif
    }

    private void OnDisable()
    {
#if ENABLE_INPUT_SYSTEM
        DisposeSpawnInputAction();
        DisposeDespawnInputAction();
#endif
    }

#if ENABLE_INPUT_SYSTEM
    private void RebuildSpawnInputAction()
    {
        DisposeSpawnInputAction();

        m_SpawnInputAction = new InputAction("SpawnObject", InputActionType.Button);
        m_BoundControllerButton = controllerButton;

        switch (controllerButton)
        {
            case ControllerSpawnButton.A_Or_Primary:
                m_SpawnInputAction.AddBinding("<XRController>{RightHand}/primaryButton");
                break;
            case ControllerSpawnButton.B_Or_Secondary:
                m_SpawnInputAction.AddBinding("<XRController>{RightHand}/secondaryButton");
                break;
            case ControllerSpawnButton.X_Button:
                m_SpawnInputAction.AddBinding("<XRController>{LeftHand}/primaryButton");
                break;
            case ControllerSpawnButton.RightTrigger:
                m_SpawnInputAction.AddBinding("<XRController>{RightHand}/triggerPressed");
                break;
            case ControllerSpawnButton.LeftTrigger:
                m_SpawnInputAction.AddBinding("<XRController>{LeftHand}/triggerPressed");
                break;
            case ControllerSpawnButton.AnyPrimaryOrTrigger:
                m_SpawnInputAction.AddBinding("<XRController>{RightHand}/primaryButton");
                m_SpawnInputAction.AddBinding("<XRController>{LeftHand}/primaryButton");
                m_SpawnInputAction.AddBinding("<XRController>{RightHand}/triggerPressed");
                m_SpawnInputAction.AddBinding("<XRController>{LeftHand}/triggerPressed");
                break;
        }

        m_SpawnInputAction.Enable();
    }

    private void DisposeSpawnInputAction()
    {
        if (m_SpawnInputAction != null)
        {
            m_SpawnInputAction.Disable();
            m_SpawnInputAction.Dispose();
            m_SpawnInputAction = null;
        }
    }

    private void RebuildDespawnInputAction()
    {
        DisposeDespawnInputAction();

        m_BoundDespawnButton = controllerDespawnButton;
        if (controllerDespawnButton == ControllerDespawnButton.None)
        {
            return;
        }

        m_DespawnInputAction = new InputAction("DespawnObject", InputActionType.Button);
        switch (controllerDespawnButton)
        {
            case ControllerDespawnButton.X_Or_Primary:
                m_DespawnInputAction.AddBinding("<XRController>{LeftHand}/primaryButton");
                break;
            case ControllerDespawnButton.Y_Or_Secondary:
                m_DespawnInputAction.AddBinding("<XRController>{LeftHand}/secondaryButton");
                break;
            case ControllerDespawnButton.B_Button:
                m_DespawnInputAction.AddBinding("<XRController>{RightHand}/secondaryButton");
                break;
            case ControllerDespawnButton.LeftTrigger:
                m_DespawnInputAction.AddBinding("<XRController>{LeftHand}/triggerPressed");
                break;
            case ControllerDespawnButton.RightTrigger:
                m_DespawnInputAction.AddBinding("<XRController>{RightHand}/triggerPressed");
                break;
        }

        m_DespawnInputAction.Enable();
    }

    private void DisposeDespawnInputAction()
    {
        if (m_DespawnInputAction != null)
        {
            m_DespawnInputAction.Disable();
            m_DespawnInputAction.Dispose();
            m_DespawnInputAction = null;
        }
    }
#endif

    public void SetActiveIndex(int index)
    {
        if (spawnablePrefabs != null && index >= 0 && index < spawnablePrefabs.Count)
        {
            activePrefabIndex = index;
            m_ActivePrefabOverride = null;
        }
    }

    public void SetActivePrefab(GameObject prefab)
    {
        if (prefab == null) return;
        int idx = spawnablePrefabs != null ? spawnablePrefabs.IndexOf(prefab) : -1;
        if (idx >= 0)
        {
            activePrefabIndex = idx;
            m_ActivePrefabOverride = null;
        }
        else
        {
            m_ActivePrefabOverride = prefab;
        }
    }

    private void Update()
    {
        // 1. Controller button press (Spawn)
        if (enableControllerButtonSpawn && CheckControllerButtonDown())
        {
            SpawnActiveObject();
        }

        // 2. Controller button press (Despawn)
        if (enableControllerButtonDespawn && CheckControllerDespawnDown())
        {
            Despawn();
        }

        // 3. Editor keyboard shortcuts
        if (enableKeyboardShortcuts)
        {
            CheckKeyboardShortcuts();
        }
    }

    // Spawn the currently selected object (activePrefabIndex or override prefab)
    public void SpawnActiveObject()
    {
        if (m_ActivePrefabOverride != null)
        {
            SpawnPrefab(m_ActivePrefabOverride);
            return;
        }

        if (spawnablePrefabs == null || spawnablePrefabs.Count == 0)
        {
            Debug.LogWarning("[CapstoneObjectSpawner] No prefabs in Spawnable Prefabs list.");
            return;
        }

        if (activePrefabIndex < 0 || activePrefabIndex >= spawnablePrefabs.Count)
        {
            activePrefabIndex = 0;
        }

        SpawnPrefab(spawnablePrefabs[activePrefabIndex]);
    }

    // Spawn by button index. Safe to wire straight into a Button's OnClick event.
    public void SpawnObject(int index)
    {
        if (spawnablePrefabs == null || index < 0 || index >= spawnablePrefabs.Count)
        {
            Debug.LogWarning($"[CapstoneObjectSpawner] No prefab at index {index}. Check the Spawnable Prefabs list.");
            return;
        }

        activePrefabIndex = index;
        m_ActivePrefabOverride = null;
        SpawnPrefab(spawnablePrefabs[index]);
    }

    // Spawn a specific prefab.
    public void SpawnPrefab(GameObject prefab)
    {
        if (prefab == null)
        {
            Debug.LogWarning("[CapstoneObjectSpawner] Tried to spawn a null prefab. Assign one on the button or in the list.");
            return;
        }

        SetActivePrefab(prefab);

        Vector3 position = GetSpawnOrigin();
        position += new Vector3(
            Random.Range(-positionJitter.x, positionJitter.x),
            Random.Range(-positionJitter.y, positionJitter.y),
            Random.Range(-positionJitter.z, positionJitter.z)
        );

        Quaternion rotation = prefab.transform.rotation;
        if (randomizeRotationY)
        {
            rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f) * rotation;
        }

        GameObject spawned = Instantiate(prefab, position, rotation);
        m_SpawnedInstances.Add(spawned);

        if (spawnedParent != null)
        {
            spawned.transform.SetParent(spawnedParent, true);
        }

        Debug.Log($"[CapstoneObjectSpawner] Spawned '{spawned.name}' at {position}.");
        TriggerHaptics();
    }

    private Vector3 GetSpawnOrigin()
    {
        if (spawnInFrontOfCamera)
        {
            Camera mainCam = Camera.main;
            if (mainCam == null)
            {
                mainCam = FindAnyObjectByType<Camera>();
            }

            if (mainCam != null)
            {
                Vector3 forward = mainCam.transform.forward;
                Vector3 flatForward = new Vector3(forward.x, 0f, forward.z);
                Vector3 dir = flatForward.sqrMagnitude > 0.001f ? flatForward.normalized : forward.normalized;
                Vector3 target = mainCam.transform.position + dir * cameraSpawnDistance;
                target.y = Mathf.Max(mainCam.transform.position.y - 0.15f, 0.5f);
                return target;
            }
        }

        return spawnPoint != null ? spawnPoint.position : transform.position;
    }

    /// <summary>
    /// Despawns spawned object(s) according to the configured Despawn Mode.
    /// </summary>
    public void Despawn()
    {
        if (despawnMode == DespawnMode.ClearAll)
        {
            ClearSpawned();
            return;
        }

        if (despawnMode == DespawnMode.PointedAt)
        {
            DespawnPointedObject();
            return;
        }

        DespawnLastObject();
    }

    /// <summary>
    /// Removes the spawned object the left controller is pointing at (if any).
    /// </summary>
    public void DespawnPointedObject()
    {
        GameObject target = FindPointedSpawnedObject();
        if (target == null)
        {
            Debug.Log("[CapstoneObjectSpawner] Not pointing at a spawned object.");
            return;
        }

        m_SpawnedInstances.Remove(target);
        Destroy(target);
        TriggerHaptics(amplitude: 0.35f, duration: 0.08f, leftHand: true);
    }

    private GameObject FindPointedSpawnedObject()
    {
        if (despawnPointer == null)
        {
            Debug.LogWarning("[CapstoneObjectSpawner] Despawn Mode is Pointed At, but no Despawn Pointer is assigned.");
            return null;
        }

        foreach (var hovered in despawnPointer.interactablesHovered)
        {
            GameObject root = FindSpawnedRoot(hovered.transform);
            if (root != null) return root;
        }
        return null;
    }

    // The spawned object that 't' is part of, or null.
    private GameObject FindSpawnedRoot(Transform t)
    {
        foreach (GameObject instance in m_SpawnedInstances)
        {
            if (instance != null && t.IsChildOf(instance.transform)) return instance;
        }
        return null;
    }

    /// <summary>
    /// Removes the most recently spawned object still in the scene.
    /// </summary>
    public void DespawnLastObject()
    {
        while (m_SpawnedInstances.Count > 0)
        {
            int lastIdx = m_SpawnedInstances.Count - 1;
            GameObject candidate = m_SpawnedInstances[lastIdx];
            m_SpawnedInstances.RemoveAt(lastIdx);

            if (candidate != null)
            {
                string objName = candidate.name;
                Destroy(candidate);
                Debug.Log($"[CapstoneObjectSpawner] Despawned '{objName}'.");
                TriggerHaptics(amplitude: 0.35f, duration: 0.08f, leftHand: true);
                return;
            }
        }

        if (spawnedParent != null && spawnedParent.childCount > 0)
        {
            Transform lastChild = spawnedParent.GetChild(spawnedParent.childCount - 1);
            if (lastChild != null)
            {
                string objName = lastChild.gameObject.name;
                Destroy(lastChild.gameObject);
                Debug.Log($"[CapstoneObjectSpawner] Despawned '{objName}' from spawnedParent.");
                TriggerHaptics(amplitude: 0.35f, duration: 0.08f, leftHand: true);
            }
        }
    }

    // Removes everything this spawner created.
    public void ClearSpawned()
    {
        bool clearedAny = false;

        if (spawnedParent != null)
        {
            foreach (Transform child in spawnedParent)
            {
                if (!m_SpawnedInstances.Contains(child.gameObject))
                {
                    Destroy(child.gameObject);
                    clearedAny = true;
                }
            }
        }

        for (int i = m_SpawnedInstances.Count - 1; i >= 0; i--)
        {
            if (m_SpawnedInstances[i] != null)
            {
                Destroy(m_SpawnedInstances[i]);
                clearedAny = true;
            }
        }
        m_SpawnedInstances.Clear();

        if (clearedAny)
        {
            Debug.Log("[CapstoneObjectSpawner] Cleared spawned objects.");
            TriggerHaptics(amplitude: 0.3f, duration: 0.08f);
        }
    }

    // Controller input polling: every source is combined into one "held" value,
    // and a single edge check turns that into exactly one press.
    private bool CheckControllerButtonDown()
    {
        bool held = false;

#if ENABLE_INPUT_SYSTEM
        if (m_SpawnInputAction == null || m_BoundControllerButton != controllerButton)
        {
            RebuildSpawnInputAction();
        }

        if (m_SpawnInputAction != null && m_SpawnInputAction.IsPressed())
        {
            held = true;
        }
#endif

        if (!held)
        {
            var manager = Quest3SInputManager.Instance;
            if (manager != null && IsQuest3SControllerConnected(manager) && IsQuest3SButtonHeld())
            {
                held = true;
            }
        }

        if (!held)
        {
            if (controllerButton == ControllerSpawnButton.AnyPrimaryOrTrigger)
            {
                var allControllers = new List<XRInputDevice>();
                InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Controller, allControllers);
                foreach (var dev in allControllers)
                {
                    if ((dev.TryGetFeatureValue(XRCommonUsages.primaryButton, out bool p) && p) ||
                        (dev.TryGetFeatureValue(XRCommonUsages.triggerButton, out bool t) && t))
                    {
                        held = true;
                        break;
                    }
                }
            }
            else
            {
                InputDeviceCharacteristics handChar = (controllerButton == ControllerSpawnButton.X_Button || controllerButton == ControllerSpawnButton.LeftTrigger)
                    ? (InputDeviceCharacteristics.Left | InputDeviceCharacteristics.Controller)
                    : (InputDeviceCharacteristics.Right | InputDeviceCharacteristics.Controller);

                InputFeatureUsage<bool> feature = controllerButton switch
                {
                    ControllerSpawnButton.RightTrigger or ControllerSpawnButton.LeftTrigger => XRCommonUsages.triggerButton,
                    ControllerSpawnButton.B_Or_Secondary => XRCommonUsages.secondaryButton,
                    _ => XRCommonUsages.primaryButton
                };

                held = IsDirectXRFeaturePressed(handChar, feature);
            }
        }

        return UpdateEdgeTrigger(held, ref m_WasXrButtonPressed, ref m_LastControllerSpawnFrame);
    }

    private bool CheckControllerDespawnDown()
    {
        if (controllerDespawnButton == ControllerDespawnButton.None)
        {
            return false;
        }

        bool held = false;

#if ENABLE_INPUT_SYSTEM
        if (m_DespawnInputAction == null || m_BoundDespawnButton != controllerDespawnButton)
        {
            RebuildDespawnInputAction();
        }

        if (m_DespawnInputAction != null && m_DespawnInputAction.IsPressed())
        {
            held = true;
        }
#endif

        if (!held)
        {
            var manager = Quest3SInputManager.Instance;
            if (manager != null && IsQuest3SDespawnControllerConnected(manager) && IsQuest3SDespawnButtonHeld())
            {
                held = true;
            }
        }

        if (!held)
        {
            InputDeviceCharacteristics handChar =
                (controllerDespawnButton == ControllerDespawnButton.B_Button ||
                 controllerDespawnButton == ControllerDespawnButton.RightTrigger)
                    ? (InputDeviceCharacteristics.Right | InputDeviceCharacteristics.Controller)
                    : (InputDeviceCharacteristics.Left | InputDeviceCharacteristics.Controller);

            InputFeatureUsage<bool> feature = controllerDespawnButton switch
            {
                ControllerDespawnButton.Y_Or_Secondary or ControllerDespawnButton.B_Button => XRCommonUsages.secondaryButton,
                ControllerDespawnButton.LeftTrigger or ControllerDespawnButton.RightTrigger => XRCommonUsages.triggerButton,
                _ => XRCommonUsages.primaryButton
            };

            held = IsDirectXRFeaturePressed(handChar, feature);
        }

        return UpdateEdgeTrigger(held, ref m_WasXrDespawnPressed, ref m_LastControllerDespawnFrame);
    }

#if ENABLE_INPUT_SYSTEM
    private static bool PollInputActionDown(InputAction action, ref bool wasPressed, ref int lastFrame)
    {
        if (action != null && action.controls.Count > 0 && action.WasPressedThisFrame())
        {
            wasPressed = true;
            lastFrame = Time.frameCount;
            return true;
        }

        return false;
    }
#endif

    private static bool IsDirectXRFeaturePressed(InputDeviceCharacteristics handChar, InputFeatureUsage<bool> feature)
    {
        var devices = new List<XRInputDevice>();
        InputDevices.GetDevicesWithCharacteristics(handChar, devices);
        foreach (var device in devices)
        {
            if (device.TryGetFeatureValue(feature, out bool pressed) && pressed)
            {
                return true;
            }
        }

        return false;
    }

    private static bool UpdateEdgeTrigger(bool pressedNow, ref bool wasPressed, ref int lastFrame)
    {
        if (pressedNow)
        {
            if (!wasPressed)
            {
                wasPressed = true;
                lastFrame = Time.frameCount;
                return true;
            }
        }
        else
        {
            wasPressed = false;
        }

        return false;
    }

    private bool IsQuest3SControllerConnected(Quest3SInputManager manager)
    {
        return controllerButton switch
        {
            ControllerSpawnButton.A_Or_Primary => manager.Right != null && manager.Right.IsConnected,
            ControllerSpawnButton.B_Or_Secondary => manager.Right != null && manager.Right.IsConnected,
            ControllerSpawnButton.RightTrigger => manager.Right != null && manager.Right.IsConnected,
            ControllerSpawnButton.X_Button => manager.Left != null && manager.Left.IsConnected,
            ControllerSpawnButton.LeftTrigger => manager.Left != null && manager.Left.IsConnected,
            ControllerSpawnButton.AnyPrimaryOrTrigger =>
                (manager.Right != null && manager.Right.IsConnected) ||
                (manager.Left != null && manager.Left.IsConnected),
            _ => false
        };
    }

    private bool IsQuest3SButtonDown()
    {
        return controllerButton switch
        {
            ControllerSpawnButton.A_Or_Primary => Quest3SInputManager.GetButtonDown(Quest3SButton.A),
            ControllerSpawnButton.B_Or_Secondary => Quest3SInputManager.GetButtonDown(Quest3SButton.B),
            ControllerSpawnButton.X_Button => Quest3SInputManager.GetButtonDown(Quest3SButton.X),
            ControllerSpawnButton.RightTrigger => Quest3SInputManager.GetButtonDown(Quest3SButton.RightTrigger),
            ControllerSpawnButton.LeftTrigger => Quest3SInputManager.GetButtonDown(Quest3SButton.LeftTrigger),
            ControllerSpawnButton.AnyPrimaryOrTrigger =>
                Quest3SInputManager.GetButtonDown(Quest3SButton.A) ||
                Quest3SInputManager.GetButtonDown(Quest3SButton.X) ||
                Quest3SInputManager.GetButtonDown(Quest3SButton.RightTrigger) ||
                Quest3SInputManager.GetButtonDown(Quest3SButton.LeftTrigger),
            _ => false
        };
    }

    private bool IsQuest3SButtonHeld()
    {
        return controllerButton switch
        {
            ControllerSpawnButton.A_Or_Primary => Quest3SInputManager.GetButton(Quest3SButton.A),
            ControllerSpawnButton.B_Or_Secondary => Quest3SInputManager.GetButton(Quest3SButton.B),
            ControllerSpawnButton.X_Button => Quest3SInputManager.GetButton(Quest3SButton.X),
            ControllerSpawnButton.RightTrigger => Quest3SInputManager.GetButton(Quest3SButton.RightTrigger),
            ControllerSpawnButton.LeftTrigger => Quest3SInputManager.GetButton(Quest3SButton.LeftTrigger),
            ControllerSpawnButton.AnyPrimaryOrTrigger =>
                Quest3SInputManager.GetButton(Quest3SButton.A) ||
                Quest3SInputManager.GetButton(Quest3SButton.X) ||
                Quest3SInputManager.GetButton(Quest3SButton.RightTrigger) ||
                Quest3SInputManager.GetButton(Quest3SButton.LeftTrigger),
            _ => false
        };
    }

    private bool IsQuest3SDespawnControllerConnected(Quest3SInputManager manager)
    {
        return controllerDespawnButton switch
        {
            ControllerDespawnButton.B_Button or ControllerDespawnButton.RightTrigger =>
                manager.Right != null && manager.Right.IsConnected,
            ControllerDespawnButton.None => false,
            _ => manager.Left != null && manager.Left.IsConnected
        };
    }

    private bool IsQuest3SDespawnButtonDown()
    {
        return controllerDespawnButton switch
        {
            ControllerDespawnButton.X_Or_Primary => Quest3SInputManager.GetButtonDown(Quest3SButton.X),
            ControllerDespawnButton.Y_Or_Secondary => Quest3SInputManager.GetButtonDown(Quest3SButton.Y),
            ControllerDespawnButton.B_Button => Quest3SInputManager.GetButtonDown(Quest3SButton.B),
            ControllerDespawnButton.LeftTrigger => Quest3SInputManager.GetButtonDown(Quest3SButton.LeftTrigger),
            ControllerDespawnButton.RightTrigger => Quest3SInputManager.GetButtonDown(Quest3SButton.RightTrigger),
            _ => false
        };
    }

    private bool IsQuest3SDespawnButtonHeld()
    {
        return controllerDespawnButton switch
        {
            ControllerDespawnButton.X_Or_Primary => Quest3SInputManager.GetButton(Quest3SButton.X),
            ControllerDespawnButton.Y_Or_Secondary => Quest3SInputManager.GetButton(Quest3SButton.Y),
            ControllerDespawnButton.B_Button => Quest3SInputManager.GetButton(Quest3SButton.B),
            ControllerDespawnButton.LeftTrigger => Quest3SInputManager.GetButton(Quest3SButton.LeftTrigger),
            ControllerDespawnButton.RightTrigger => Quest3SInputManager.GetButton(Quest3SButton.RightTrigger),
            _ => false
        };
    }

    private void CheckKeyboardShortcuts()
    {
#if ENABLE_INPUT_SYSTEM
        var kb = UnityEngine.InputSystem.Keyboard.current;
        if (kb != null)
        {
            if (kb.spaceKey.wasPressedThisFrame) SpawnActiveObject();
            if (kb.digit1Key.wasPressedThisFrame) SpawnObject(0);
            if (kb.digit2Key.wasPressedThisFrame) SpawnObject(1);
            if (kb.digit3Key.wasPressedThisFrame) SpawnObject(2);
            if (kb.digit4Key.wasPressedThisFrame) SpawnObject(3);
            if (kb.digit5Key.wasPressedThisFrame) SpawnObject(4);
            if (kb.backspaceKey.wasPressedThisFrame) Despawn();
            if (kb.cKey.wasPressedThisFrame) ClearSpawned();
            return;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        if (UnityEngine.Input.GetKeyDown(KeyCode.Space)) SpawnActiveObject();
        if (UnityEngine.Input.GetKeyDown(KeyCode.Alpha1)) SpawnObject(0);
        if (UnityEngine.Input.GetKeyDown(KeyCode.Alpha2)) SpawnObject(1);
        if (UnityEngine.Input.GetKeyDown(KeyCode.Alpha3)) SpawnObject(2);
        if (UnityEngine.Input.GetKeyDown(KeyCode.Alpha4)) SpawnObject(3);
        if (UnityEngine.Input.GetKeyDown(KeyCode.Alpha5)) SpawnObject(4);
        if (UnityEngine.Input.GetKeyDown(KeyCode.Backspace)) Despawn();
        if (UnityEngine.Input.GetKeyDown(KeyCode.C)) ClearSpawned();
#endif
    }

    public void TriggerHaptics(float amplitude = 0.5f, float duration = 0.1f, bool leftHand = false)
    {
        if (!enableHaptics) return;

#if ENABLE_INPUT_SYSTEM
        var xrController = leftHand ? UnityEngine.InputSystem.XR.XRController.leftHand : UnityEngine.InputSystem.XR.XRController.rightHand;
        if (xrController is XRControllerWithRumble rumble)
        {
            rumble.SendImpulse(amplitude, duration);
            return;
        }
#endif

        // Try Quest 3S controller mapping first
        if (Quest3SInputManager.Instance != null)
        {
            var mapping = leftHand ? Quest3SInputManager.Instance.Left : Quest3SInputManager.Instance.Right;
            if (mapping != null)
            {
                mapping.SendHapticImpulse(amplitude, duration);
                return;
            }
        }

        // Direct XR fallback
        InputDeviceCharacteristics handChar = leftHand
            ? (InputDeviceCharacteristics.Left | InputDeviceCharacteristics.Controller)
            : (InputDeviceCharacteristics.Right | InputDeviceCharacteristics.Controller);
        var devices = new List<XRInputDevice>();
        InputDevices.GetDevicesWithCharacteristics(handChar, devices);
        foreach (var dev in devices)
        {
            if (dev.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            {
                dev.SendHapticImpulse(0, amplitude, duration);
            }
        }
    }
}
