# Object Spawning Scripts (Capstone 3D Prototype)

## Files

- `CapstoneObjectSpawner.cs`: Main spawner singleton (`CapstoneObjectSpawner.Instance`). Manages the spawnable prefab registry, spawn point, jitter, rotation, haptic feedback, VR controller triggers (e.g. Meta Quest 3S 'A' button / Trigger / 'X'), and editor Play Mode keyboard shortcuts (Space, 1, 2, 3, C).
- `SpawnButton.cs`: Attached to UI buttons (Ray click or physical Poke). Spawns an assigned prefab or index, sets it as the active prefab for controller button spawning, and automatically resolves the spawner if unlinked.

## Supported Spawning Modes

1. **VR UI Buttons (Ray Interactor or Poke Interactor)**:
   - Clicking or poking the button invokes `SpawnButton.OnButtonClicked()`, spawning the 3D interactable object and setting it as the active prefab.
2. **VR Controller Button Push (Meta Quest 3S Touch Plus & XR Common Usages)**:
   - Pressing the configured controller button (default: `A` / Primary Button or Trigger) spawns the currently active 3D object.
   - Includes haptic rumble on the spawning hand.
3. **Editor Play Mode Keyboard Shortcuts**:
   - `Spacebar`: Spawn currently active 3D object.
   - `1`: Spawn Cube (Index 0).
   - `2`: Spawn Sphere (Index 1).
   - `3`: Spawn Torus (Index 2).
   - `C`: Clear all spawned objects.
4. **Clear / Reset**:
   - `ClearSpawned()` destroys all objects spawned in the session (both under `SpawnedObjects` parent and internally tracked spawned instances). Wired to the UI "Delete" button.

## Active Scene Configuration (`Assets/Scenes/VR Game.unity`)

- **Spawner GameObject**: `Object Spawner`
  - `Spawn Point`: Child Transform at local `(0, 0, 0)`
  - `Spawned Parent`: `SpawnedObjects` GameObject
  - `Position Jitter`: `(0.05, 0.02, 0.05)`
  - `Randomize Rotation Y`: Enabled
  - `Spawnable Prefabs`:
    0. `Cube Interactable.prefab`
    1. `Sphere Interactable.prefab`
    2. `Torus Interactable Variant.prefab`
- **UI Menu**: Located in the Create / Pause Menu Canvas
  - `Cube Button`: Spawns Cube (Index 0)
  - `Sphere Button`: Spawns Sphere (Index 1)
  - `Torus Button`: Spawns Torus (Index 2)
  - `Delete Button`: Calls `ClearSpawned()`
