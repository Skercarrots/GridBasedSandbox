# GridBasedSandbox — Project Context & Architecture Reference

> **Purpose:** Authoritative technical context for AI collaborators and engineers working on **GridBasedSandbox**. Every class name, file path, ScriptableObject, package version, and architectural constraint below is derived directly from the repository state.

---

## 1. Project Overview & Tech Stack

### Engine, Render Pipeline & Packages
- **Unity Version:** `6000.3.13f1` (`8c4f11e4fb20`, Unity 6)
- **Render Pipeline:** Universal Render Pipeline (`com.unity.render-pipelines.universal` `17.3.0`), configured via `Assets/UniversalRenderPipelineAsset.asset` and `Assets/UniversalRenderPipelineAsset_Renderer.asset`.
- **Build Target / Scenes (`ProjectSettings/EditorBuildSettings.asset`):** `Assets/Scenes/SampleScene.unity` is currently listed in `EditorBuildSettings.asset`, while active development scenes in `Assets/Scenes/` are `Main.unity`, `Plane Player Test.unity`, and `Plane Robot Test.unity`.
- **Installed UPM Packages (`Packages/manifest.json`):**
  - `com.unity.burst` (`1.8.29`), `com.unity.collections` (`2.6.5`), `com.unity.mathematics` (`1.3.3`) — Burst-compiled world generation, binary greedy meshing, LOD generation, and BRG culling.
  - `com.unity.inputsystem` (`1.19.0`) — Input System actions (`Assets/InputSystem_Actions.inputactions`), alongside legacy `UnityEngine.Input` polling in `GameInputManager`, `UIManager`, and `PlayerController`.
  - `com.unity.cinemachine` (`3.1.6`), `com.unity.ai.navigation` (`2.0.12`), `com.unity.timeline` (`1.8.12`), `com.unity.ugui` (`2.0.0`), `com.unity.2d.sprite` (`1.0.0`), `com.unity.visualscripting` (`1.9.11`), `com.unity.test-framework` (`1.6.0`).
- **Third-Party Plugins & Embedded Runtimes:**
  - **Odin Inspector & Odin Validator** (`Assets/Plugins/Sirenix/`)
  - **IronPython** (`Assets/Pluguins/IronPython/` — `IronPython.dll`, `IronPython.Modules.dll`, `Microsoft.Dynamic.dll`, `Microsoft.Scripting.dll`, plus standard library in `Assets/StreamingAssets/IronPython/Lib/`) — note the folder spelling `Pluguins`.
  - **TextMesh Pro** (`Assets/TextMesh Pro/`) and **Unity StarterAssets** (`Assets/StarterAssets/`).
  - *Note:* Narrative/tweening packages such as Ink or DOTween are **not** installed.

### What the Game Is & Core Gameplay Loop
**GridBasedSandbox** is a first-person 3D voxel sandbox and programmable robotics game with multi-dimensional exploration:
1. **Voxel Sandbox & Multi-Dimension Exploration:** Players spawn into a procedural, multi-biome Overworld (climate-driven terrain, 3D caves, ores, trees, water, 3-tier LOD rings out to 64+ chunks) rendered via a custom Unity 6 `BatchRendererGroup` (BRG) + Burst binary greedy meshing pipeline. Players can break/place voxel blocks (`VoxelBlockPlacer`), fly/no-clip via the Dev Menu, and travel between dimensions (`DimensionManager`)—most notably **The Backrooms (Level 0)**, an enclosed procedural labyrinth with continents, architectural zones, Poolrooms, rare landmarks, 60 Hz hum, flickering lights, and Kane Pixels–style `WallRiftPortal` return seams.
2. **Grid-Based Entities & Programmable Robotics (`PyBridge`):** Coexisting on the exact same 1-unit integer grid (`GridSystem` with `cellSize = 1`, `gridOffset = 0`), players can place interactive devices (`Robot_A`, `Button`, cameras) via `SimpleObjectPlacer`, open an in-game Python IDE (`InGameIDEController`, backtick `` ` ``), and write sandboxed Python scripts (`main.py` persisted to disk) to control robots (`robot.move()`, `robot.jump_forward()`, `robot.surroundings()`, inter-device messaging via `DeviceBus`).

---

## 2. Directory & File Tree

*(Excludes `.meta` files, `Assets/Plugins/Sirenix/`, `Assets/TextMesh Pro/`, `Assets/StarterAssets/`, and `Assets/StreamingAssets/IronPython/Lib/`.)*

```text
Assets/
├── Documentation/
│   ├── Inventory_README.txt
│   └── VoxelWorld_README.md
├── Editor/
│   ├── BackroomsPhase1Verifier.cs
│   ├── BackroomsPhase2Verifier.cs
│   ├── BackroomsPhase3Verifier.cs
│   ├── CreateDefaultBlocksMenu.cs
│   ├── CreateTextFile.cs
│   ├── DeterminismVerifier.cs
│   ├── DevMenuItemEditorWindow.cs
│   ├── FillPlaceholderAtlasTile.cs
│   ├── MicroVoxel/                      # MicroVoxelBlockExporter, MicroVoxelEntityExporter, MicroVoxelModelerWindow, MicroVoxelViewportRenderer
│   ├── ProceduralTextureLabWindow.cs
│   ├── ScriptInjectorTool.cs
│   ├── ScriptsBundler.cs
│   ├── StructureEditorWindow.cs
│   ├── UIPrefabBuilder.cs
│   ├── VoxelBlockTypeEditor.cs
│   └── WorldPreviewWindow.cs
├── Materials/
│   └── Block Atlas/
│       ├── BackroomsChunkMaterial.mat
│       ├── VoxelChunkMaterial.mat
│       └── VoxelWaterMaterial.mat
├── Physics Material/
│   └── Zero Friction.physicMaterial
├── Pluguins/IronPython/                 # IronPython.dll, Modules, Microsoft.Dynamic/Scripting
├── Prefabs/
│   ├── Items/                           # Button.prefab, GO_Example.prefab, Soil.prefab
│   ├── PythonEntities/                  # Robot_A.prefab, Robot_Test.prefab
│   ├── UI/
│   │   ├── Components/                  # UI_Button, UI_Card, UI_ItemTile, UI_ListItem, UI_Row, UI_Slider, UI_TabButton, UI_Toggle
│   │   └── Windows/                     # UI_DebugHUD, UI_DevMenu, UI_PythonIDE, UI_QuickMenu, UI_WorldMap
│   ├── VoxelChunk/VoxelChunk.prefab
│   ├── DebugLabelPrefab.prefab
│   ├── Player.prefab
│   ├── Py_IDE_Unpack.prefab
│   └── SphereHitObject.prefab
├── Resources/
│   ├── UI/
│   │   ├── DefaultUITheme.asset
│   │   └── UIRoot.prefab                # Auto-instantiated by UIManager at runtime
│   ├── DevMenuItemPalette.asset
│   └── DimensionRegistry.asset
├── Scenes/
│   ├── Main.unity
│   ├── Plane Player Test.unity
│   └── Plane Robot Test.unity
├── ScriptableObjects/
│   ├── Items/                           # Button, GO_Example, Grass, Robot, Soil
│   ├── Loadouts/DefaultLoadout.asset
│   └── Voxel World/
│       ├── Backrooms/
│       │   ├── Continents/              # Continent_A_YellowComplex .. Continent_D_DecayedWing
│       │   ├── Layouts/                 # Layout_CorridorMaze, OfficeCubicles, OpenPlan, Poolrooms, ServiceTunnels
│       │   ├── SpecialRooms/            # Room_ArchwayVortex, CollapsedPit, ColumnForest, DoubleHeightAtrium, ElectricalSubstation, HazardRedRoom, ManilaRoom, PoolBasin, PoolDarkCistern, PoolDeepPlunge
│       │   └── Zones/                   # Zone_ClaustrophobicMaze .. Zone_StandardLobby (9 zones)
│       ├── Biome Definitions/           # BiomeRegistry + Dunes, FantasyHighlands, Forest, Mountains, Ocean, Plains
│       ├── Block Registry/BlockRegistry.asset
│       ├── Blocks/                      # Air, Bedrock, CoalOre, CopperOre, Dirt, GoldOre, Grass, Gravel, IronOre, Leaves, Log, Sand, Snow, Stone, Water + 13 Backrooms_* blocks
│       ├── Dimensions/                  # DimensionRegistry, Dimension_Overworld, Dimension_Backrooms_L0, Env_Overworld, Env_Backrooms_L0
│       ├── Generators/                  # OverworldGenerator, BackroomsGenerator, DefaultCaveConfig
│       ├── Ores/                        # Ore_Coal, Ore_Copper, Ore_Gold, Ore_Iron
│       ├── Structures/                  # Feature_*Trees, Tree_*, TreeRecipe_New
│       └── World Settings/              # WorldSettings.asset, BackroomsWorldSettings.asset
├── Scripts/
│   ├── Core/                            # CultureBootstrap, GameInputManager, GameState, LoadingScreenController
│   ├── Dimensions/                      # DimensionArrivalPoint, DimensionEnvironmentController, DimensionEnvironmentProfile, DimensionManager, DimensionRegistry, DimensionSeed
│   │   ├── Backrooms/                   # BackroomsAudioHum, BackroomsContinentProfile, BackroomsFeatureRoom, BackroomsGenerator, BackroomsLightingFlicker, BackroomsZoneAtmosphere, BackroomsZoneProfile
│   │   │   └── Layout/                  # BackroomsLayoutStrategy, CorridorMazeLayout, OfficeCubicleLayout, OpenPlanLayout, PoolroomsLayout, ServiceTunnelLayout
│   │   └── Portal/                      # WallRiftPortal
│   ├── Grid/                            # CellVisualizer, GridSystem
│   ├── Interactables/                   # Button, IInteractable, RobotInteraction
│   ├── Inventory/                       # DefaultLoadoutSource, IItemGrantSource, InventoryManager, InventorySaveService, InventoryUI, ItemData, LevelGrantSource, PlayerInventoryLoader
│   ├── Placement/                       # PlacedItem, SimpleObjectPlacer
│   ├── Player/                          # PlayerController
│   ├── PyBridge/                        # BaseDeviceAPI, CameraAPI, CameraController, CodeEditorUI, DeviceBus, DeviceRegistry, IDECodeEditor, IDEConsole, InGameIDEController, IScriptableDevice, RobotAPI, RobotController, ScriptRunner, ScriptStorageManager, VoxelBodySensor, VoxelGridMotor
│   ├── UI/                              # DebugLabel, DevMenuController, DevMenuItemPalette, QuickMenuController, VoxelDebugHUD, VoxelMapController
│   │   ├── Components/                  # UIButtonWidget, UIItemTileWidget, UIRowWidget, UISliderWidget, UITabButtonWidget, UITabGroup, UIToggleWidget
│   │   ├── Core/                        # UIDraggableWindow, UIFocusableItem, UIFocusGroup, UIManager, UIObjectPool, UIStringFormat, UITheme, UIWindow
│   │   └── DevMenu/                     # DevFlightTabView, DevItemsTabView, DevTeleportTabView, DevWorldTabView
│   └── VoxelWorldSystem/                # BiomeDefinition, BiomeRegistry, BurstBinaryGreedyMesher, BurstBlockMeta, BurstOverworldGenerator, CaveConfig, ChaosConfig, ChunkGenerationScheduler, ChunkMeshScheduler, ClimateConfig, DeterministicRng, DimensionProfile, NoiseLayerConfig, OreDefinition, OverworldGenerator, VoidKillPlane, VoxelAtlasArrayBuilder, VoxelBatchRenderer, VoxelBlockPlacer, VoxelBlockRegistry, VoxelBlockType, VoxelChunk, VoxelChunkData, VoxelMeshBuilder, VoxelNoise, VoxelSubchunkEngine, VoxelVisibilityGraph, VoxelWorldManager, VoxelWorldSettings, WorldBootstrapper, WorldGenerator, WorldRaycaster
│       ├── MicroVoxel/                  # MicroVoxelColliderGenerator, MicroVoxelDeviceAPI, MicroVoxelMeshCompiler, MicroVoxelModelAsset, MicroVoxelOperations, MicroVoxelPartRig, MicroVoxelRaycaster, MicroVoxelTextureBaker, MicroVoxelWorldBlockCache
│       ├── ProceduralTextures/          # BackroomsTileGenerators, IProceduralTileGenerator, ProceduralPixelCanvas, ProceduralTextureNoise
│       └── Structures/                  # ISurfaceSampler, StructurePlacer, StructureRecipe, TreeRecipe, VoxelStructureTemplate, WorldFeature
├── Shaders/
│   ├── VoxelChunk.shader
│   ├── VoxelChunkPacked.shader
│   ├── VoxelMicroVoxel.shader
│   ├── VoxelWater.shader
│   └── VoxelWaterPacked.shader
└── Textures/Block Atlas/                # BackroomsBlockAtlas.png, Block Atlast.png, Previews/
```

### `Main.unity` Scene Hierarchy Setup
Root scene objects in `Assets/Scenes/Main.unity`:
- `VoxelWorldManager` (+ `WorldBootstrapper` spawns `Player.prefab` after initial chunk ring finishes)
- `GridSystem`, `CellVisualizer`, `Simple Object Placer`, `WorldRaycaster`, `GameInputManager`
- `InventoryComponents` (`InventoryManager`, `PlayerInventoryLoader`, `InventorySaveService`)
- `Canvas` (`Inventory_Bar_UI`, `Crosshair`)
- `LoadingCamera`, `LoadingCanvas` (`LoadingScreenPanel` with `LoadingScreenController`, `ProgressBarBackground`, `ProgressBarFill`, `Text (TMP)`)
- `Lighting` (`Directional Light`)
- **Auto-spawned singletons (`[RuntimeInitializeOnLoadMethod]`):**
  - `UIManager` loads `Resources/UI/UIRoot.prefab` (`DontDestroyOnLoad`) if no `UIManager` is in the scene.
  - `DimensionManager` (+ `DimensionEnvironmentController`) auto-creates a `DontDestroyOnLoad` GameObject if not present.
  - `CultureBootstrap` forces `CultureInfo.InvariantCulture` at `SubsystemRegistration`.

---

## 3. Core Architecture & Systems

### 3.1. Voxel World & Burst/BRG Rendering Pipeline
- **Orchestrator:** `VoxelWorldManager` (`Assets/Scripts/VoxelWorldSystem/VoxelWorldManager.cs`, singleton `Instance`, implements `IChunkNeighbourSampler`).
  - **Bootstrap Flow:** `WorldBootstrapper` (`WorldBootstrapper.cs`) shows `LoadingScreenController`, calls blocking `worldManager.GetSpawnPosition()`, runs async `worldManager.BeginAreaLoad()`, polls `worldManager.IsAreaReady()`, instantiates `playerPrefab`, calls `worldManager.AttachPlayer(player.transform)`, wires `worldRaycaster.SetPlayerCamera(playerCam)`, disables `loadingCamera`, and hides the loading screen.
  - **Data Storage:** `VoxelChunkData` (`VoxelChunkData.cs`) is pure C# (thread-safe, no Unity API) storing flat 1D Y-contiguous `byte[] _blocks` (`(lx * Width + lz) * Height + ly`), a lazy sparse `Dictionary<int, byte> _blockRotations` for 4-way cardinal Y-rotations (`0..3`, zero bytes allocated on unrotated terrain), per-16-block `_sectionHasBlocks`, `_sectionUniformBlock` (`255`=mixed, `0`=all air, `1..254`=uniform), `DirtySectionMask`, and `Version`.
  - **Async Generation:** `ChunkGenerationScheduler` (`ChunkGenerationScheduler.cs`) runs a bounded pool of long-lived `Task.Factory.StartNew(..., LongRunning)` workers calling `WorldGenerator.Generate(data, settings, seed)`. Prioritizes closest chunks + camera forward bias, and supports `UpdateFocusAndPrune()`.
  - **Primary Rendering Path (`settings.useBurstBrgPipeline == true`):**
    - `VoxelSubchunkEngine` (`VoxelSubchunkEngine.cs`) splits chunks into 16×16×16 vertical subchunks and manages 3-tier quantized LOD rings: **LOD0** (1×1×1 editable, `lod0RadiusInChunks`), **LOD1** (2×2×2 / 32m, `lod1RadiusInChunks`), **LOD2** (4×4×4 / 64m, `viewDistanceInChunks`).
    - `BurstBinaryGreedyMesher` (`BurstBinaryGreedyMesher.cs`) meshes subchunks off-thread via Unity Jobs + Burst into 16-byte `VoxelPackedVertex` buffers (`Mesh.AllocateWritableMeshData` / `ApplyAndDisposeWritableMeshData`), using `VoxelAtlasArrayBuilder` (`Texture2DArray`) and `VoxelChunkPacked.shader` / `VoxelWaterPacked.shader`. Custom micro-voxel blocks (`FLAG_CUSTOM_MESH`) are skipped by the full-cube pass and evaluated via per-face rotated 6-bit `FaceOcclusionMask` (`BurstBlockMeta`) so adjacent terrain never leaves holes around slabs, stairs, or anvils.
    - `VoxelBatchRenderer` (`VoxelBatchRenderer.cs`) uses Unity 6 `BatchRendererGroup` (BRG) with `MAX_INSTANCES = 32768`, a single persistent `GraphicsBuffer` of `BrgPackedMatrix` (`float3x4`), and a Burst-compiled `OnPerformCulling` job combining frustum culling, shadow-split filtering, and 15-bit BFS cave occlusion culling (`VoxelVisibilityGraph`). Supports a secondary per-subchunk combined micro-voxel mesh (`CustomMeshID` + shared `VoxelMicroVoxel.shader` material) stamped by `MicroVoxelWorldBlockCache`. Zero chunk GameObjects are spawned for rendering.
    - **Distance-Gated Physics Bubble:** `VoxelSubchunkEngine` cooks `MeshCollider`s asynchronously (`Physics.BakeMesh`) only within `physicsCollisionRadiusInChunks` (default 3) around the player and radius 1 around active `VoxelGridMotor` robots (`VoxelTerrainCollider` marker), merging custom micro-voxel greedy collider boxes into the same subchunk `ColliderMesh`.
  - **Legacy Fallback (`useBurstBrgPipeline == false`):** `ChunkMeshScheduler` + `VoxelMeshBuilder` (also supports custom micro-voxel blocks & 4-way rotation) + pooled `VoxelChunk` GameObjects (`Assets/Prefabs/VoxelChunk/VoxelChunk.prefab`).
  - **World Editing API:** `VoxelWorldManager.TrySetBlock(wx, wy, wz, id, rotationY = 0)`, `GetBlockAt(wx, wy, wz)`, `IsSolidBlock(wx, wy, wz)`, `GetTopSolidY(wx, wz)`, `RefreshCustomBlockCache()`.

### 3.2. Overworld & Backrooms Procedural Generators
- **Base Contract:** `WorldGenerator` (`WorldGenerator.cs`, `ScriptableObject`) exposes `Prepare()` (main-thread pre-bake hook for `AnimationCurve` LUTs, sorted feature lists, Burst blobs), `Generate(VoxelChunkData, VoxelWorldSettings, int seed)`, and optional `TryGetArrivalPoint(settings, seed, out DimensionArrivalPoint)`.
- **Overworld:** `OverworldGenerator` (`OverworldGenerator.cs`) + `BurstOverworldGenerator` (`BurstOverworldGenerator.cs`):
  1. 5-axis climate sampling (`ClimateConfig`: Continentalness, Erosion, Peaks/Valleys, Temperature, Humidity) + `BiomeRegistry.GetBiome()` + 4-neighbor height blending (`blendRadius`).
  2. Surface rules (`BiomeDefinition`: steep slope, snowline, beach, underwater dirt/sand) + optional 3D density chaos islands (`ChaosConfig`, coarse-grid trilinear interpolation).
  3. 3-layer 3D caves (`CaveConfig`: Cheese, Spaghetti, Noodle) using `coarseGridStep = 4` (~98.9% noise reduction).
  4. Deterministic 27-chunk neighborhood ore veins (`OreDefinition`).
  5. Cross-chunk symmetric structures & trees (`StructurePlacer`, `ISurfaceSampler`, `WorldFeature`, `TreeRecipe`).
- **Backrooms (Level 0):** `BackroomsGenerator` (`BackroomsGenerator.cs`) evaluates cells uniformly via `EvaluateCell()` (shared by chunk generation, `VoxelMapController`, and `WorldPreviewWindow`):
  - **Continents (`BackroomsContinentProfile`):** Macro sectors (`continentSize = 256`) with Perlin domain warping (`continentalWarpAmplitude = 44`) and optional gateways/bulkheads.
  - **Zones (`BackroomsZoneProfile`):** `macroSectorSize = 48` sub-zones (Standard or Poolrooms theme, optional double-wall isolation with drain grates).
  - **Layout Strategies (`BackroomsLayoutStrategy`):** `OpenPlanLayout`, `CorridorMazeLayout`, `OfficeCubicleLayout`, `PoolroomsLayout`, `ServiceTunnelLayout`.
  - **Landmarks (`BackroomsFeatureRoom`):** Rare brush-based rooms stamped with guaranteed North/South `carveAccessCorridors`.
  - **Atmosphere:** `BackroomsAudioHum` (procedural 60 Hz ballast hum), `BackroomsLightingFlicker`, `BackroomsZoneAtmosphere`, and `WallRiftPortal` (Kane Pixels–style return seam spawned at `DimensionArrivalPoint`).

### 3.3. Dimension System
- **Manager:** `DimensionManager` (`Assets/Scripts/Dimensions/DimensionManager.cs`, singleton `Instance`).
  - Holds `DimensionRegistry` (`Resources/DimensionRegistry.asset`), `CurrentDimension`, `IsTransitioning`, `IsInArrivalGrace` (`2.5f` seconds post-arrival portal cooldown), and per-dimension chunk caches (`_dimensionCaches`) + saved player positions (`_savedDimensionPositions`).
  - **Events:** `event Action<DimensionProfile> OnDimensionChanging`, `event Action<DimensionProfile> OnDimensionChanged`.
  - **Seed Derivation:** `DimensionSeed.Derive(baseSeed, profile.dimensionId, profile.seedSalt)`.
  - **Environment:** `DimensionEnvironmentController` applies `DimensionEnvironmentProfile` (fog, skybox, ambient light, directional sun, color temperature, voxel light intensity, procedural hum, flicker).

### 3.4. PyBridge — Sandboxed IronPython & Programmable Devices
- **Device Contract:** `IScriptableDevice` (`Assets/Scripts/PyBridge/IScriptableDevice.cs`) defines `DeviceName`, `DeviceType`, `VariableName`, `IsAnimating`, and `CreateAPI(ScriptRunner)`.
- **Registration:** `DeviceRegistry` (`DeviceRegistry.cs`) auto-registers/unregisters devices in `OnEnable`/`OnDisable`, auto-suffixing duplicate `(Clone)` names (`Robot_A_2`, etc.).
- **Execution:** `ScriptRunner` (`ScriptRunner.cs`) runs IronPython on a background `System.Threading.Thread` with `SANDBOX_SETUP` (restricts `__import__` to `math` and `random`; deletes `open`, `eval`, `exec`, `compile`; disables `clr`). Main-thread Unity calls marshal synchronously via `_runner.EnqueueAndWait(...)`.
  - **Events:** `static event Action<ScriptRunner, string, LogType> OnAnyPythonOutput`, `event Action<string, LogType> OnOutput`.
- **Device APIs:**
  - `BaseDeviceAPI`: `name`, `type`, `send(to, topic, data)`, `broadcast(topic, data)`, `receive()`, `wait_for_message(timeoutSecs)`, `wait_for_topic(topic, timeoutSecs)`, plus status board methods via `DeviceBus`.
  - `RobotAPI` (for `RobotController` composed of `VoxelGridMotor` + `VoxelBodySensor`): `move(steps)`, `move_back(steps)`, `turn_left()`, `turn_right()`, `jump()`, `jump_forward()`, `jump_back()`, `set_speed()`, `set_turn_speed()`, `set_preserve_momentum()`, `is_grounded()`, `wait_until_grounded()`, `is_blocked_ahead/behind/left/right/above/below()`, `surroundings()`, `can_jump()`, `can_jump_ahead()`, `can_jump_behind()`.
  - `CameraAPI` (for `CameraController`): `scan()`, `motion_detected()`, `nearest_device()`.
  - `MicroVoxelDeviceAPI` (for `MicroVoxelPartRig` on exported multi-part entities): `get_part_names()`, `set_part_rotation(part, x, y, z)`, `rotate_part(part, x, y, z, duration)`, `get_part_rotation(part)`, `reset_part(part, duration)`, `reset_all_parts(duration)`, `set_part_visible(part, visible)`. Smooth `rotate_part()` tweens set `IsAnimating = true` so `ScriptRunner` blocks Python until the hinge animation finishes.
- **IDE & Persistence:** `InGameIDEController` (`UIWindow` subclass, `` ` `` key) edits `main.py` via `IDECodeEditor` + `IDEConsole` and persists `.py` files to `Application.persistentDataPath/UserScripts` via `ScriptStorageManager`.

### 3.5. Grid, Placement, Raycasting, Player & Input
- **Single-Raycast Architecture:** `WorldRaycaster` (`WorldRaycaster.cs`, singleton `Instance`) fires **one** `Physics.Raycast` per frame from `playerCamera` (center screen when cursor locked, mouse pos when unlocked) with `HitBias = 0.2f`, exposing `HasHit`, `Point`, `Normal`, `AdjustedPoint`, and `HoveredEntity`.
- **Dual Parallel Placement:** Both systems share the exact 1-unit integer grid (`GridSystem.cellSize = 1`, `gridOffset = Vector3.zero`):
  - **Voxel Blocks:** `VoxelBlockPlacer` (`VoxelBlockPlacer.cs`) handles `PlaceBlock(byte blockId)` (uses a `5 mm` probe epsilon + inset-face adjacent cell stepping for thin slabs/anvils, computes 4-way cardinal Y-rotation for directional custom blocks, and checks `gridSystem.IsCellOccupied(blockPos)` so blocks aren't placed inside robots/entities) and `RemoveBlock()` (probes `5 mm` into hit surface first and enforces `VoxelBlockType.isUnbreakable` and `DimensionProfile.allowBlockBreaking`).
  - **Grid Entities / Props:** `SimpleObjectPlacer` (`SimpleObjectPlacer.cs`) spawns `ItemData.itemPrefab` at bottom-center `(bx+0.5, by, bz+0.5)`, reuses or attaches `PlacedItem`, sets `placedObjectLayer`, checks `gridSystem.IsCellOccupied()` and `VoxelWorldManager.Instance.IsSolidBlock()`, and registers in `GridSystem`.
  - **Interactables:** `IInteractable` (`Interact()`) implemented by `Button` and `RobotInteraction`.
- **Player & Input:**
  - `PlayerController` (`PlayerController.cs`, singleton `Instance`) — Rigidbody + CapsuleCollider (`height=1.8`, `radius=0.3`), custom gravity, fall multiplier, water swimming physics, and creative flight/no-clip (double-tap Space). Events: `OnFlightStateChanged`, `OnFlySpeedChanged`, `OnNoClipChanged`.
  - `GameState` (`GameState.cs`) — static flags `IsIDEOpen`, `IsDevMenuOpen`, `IsQuickMenuOpen`, `LastUICloseFrame`, `IsAnyUIOpen`.
  - `GameInputManager` (`GameInputManager.cs`) — gates on `GameState.IsAnyUIOpen`; handles hotbar keys `1..0` + scroll wheel, LMB (`voxelBlockPlacer.RemoveBlock()`), RMB (`TryInteract()` → `objectPlacer.PlaceObjectInCell()` if `selected.isEntity` → `voxelBlockPlacer.PlaceBlock(selected.voxelBlockId)`).

### 3.6. Inventory System
- **Separation of Concerns:**
  - `InventoryManager` (`InventoryManager.cs`) — owns `List<InventorySlot>` (`slotID`, `ItemStack`), `TryAddItem()`, `ChangeCurrentSelectedSlot()`, `GetSelectedItem()`, `GetSlots()`.
  - `InventoryUI` (`InventoryUI.cs`) — renders the bottom hotbar (`Slot_UI.prefab`, icon Image **must** be child index `0`).
  - `PlayerInventoryLoader` (`PlayerInventoryLoader.cs`) — initializes `InventoryManager` in `Awake()`, then in `Start()` picks the lowest-`Priority` available `IItemGrantSource`:
    1. `InventorySaveService` (`Priority = 0`) — JSON serialized to `PlayerPrefs` (`"inventory_save"`).
    2. `LevelGrantSource` (`Priority = 50`) — per-scene `MonoBehaviour`.
    3. `DefaultLoadoutSource` (`Priority = 100`) — `ScriptableObject` (`Assets/ScriptableObjects/Loadouts/DefaultLoadout.asset`).

### 3.7. Modular UI Architecture
- **Coordinator:** `UIManager` (`Assets/Scripts/UI/Core/UIManager.cs`, singleton `Instance`) auto-loads `Resources/UI/UIRoot.prefab`. Manages hotkeys, Escape stack (opens `QuickMenuController` when no modal is open), modal exclusion, dynamic sorting orders, `GameState` sync, and cursor lock/unlock.
  - **Hotkeys:** `F3` (`VoxelDebugHUD`), `F1`/`F4` (`DevMenuController`), `M` (`VoxelMapController`), `` ` `` (`InGameIDEController`), `Esc` (close top modal or open `QuickMenuController`).
- **Base Window:** `UIWindow` (`UIWindow.cs`) — each window owns a nested `Canvas` + `CanvasGroup` + `windowRoot` (`SetActive(open)` so closed windows have zero Update/render cost).
- **Theme & Widgets:** `UITheme` (`Resources/UI/DefaultUITheme.asset`), `UIFocusGroup` / `UIFocusableItem` (keyboard + mouse navigation), `UIButtonWidget`, `UIRowWidget`, `UISliderWidget`, `UIToggleWidget`, `UITabGroup`, `UIItemTileWidget`, `UIObjectPool`.
- **Dev Menu Tabs:** `DevMenuController` hosts `DevFlightTabView`, `DevTeleportTabView`, `DevWorldTabView`, and `DevItemsTabView` (driven by `Resources/DevMenuItemPalette.asset`).

### 3.8. Custom Editor Tools (`Assets/Editor/`)
- **Verification Suites:** `DeterminismVerifier.cs` (`GridBasedSandbox/Terrain Determinism Verifier`, `Tools/Voxel World/Verify Determinism`), `BackroomsPhase1Verifier.cs`, `BackroomsPhase2Verifier.cs`, `BackroomsPhase3Verifier.cs` (`GridBasedSandbox/Backrooms/Run Phase 1/2/3 Verification Suite`).
- **World & Content Authoring:** `MicroVoxelModelerWindow.cs` (`GridBasedSandbox/Micro-Voxel Block Modeler` — Blockbench-inspired 3D micro-voxel sculptor, pixel painter, multi-part rigger, and dual Block/Entity exporter with `MicroVoxelViewportRenderer`, `MicroVoxelBlockExporter`, `MicroVoxelEntityExporter`), `WorldPreviewWindow.cs` (`GridBasedSandbox/World Preview`), `StructureEditorWindow.cs` (`GridBasedSandbox/Structure Editor`), `ProceduralTextureLabWindow.cs` (`GridBasedSandbox/Backrooms/Procedural Texture Lab`), `CreateDefaultBlocksMenu.cs`, `FillPlaceholderAtlasTile.cs`, `VoxelBlockTypeEditor.cs`.
- **UI & Utilities:** `UIPrefabBuilder.cs` (`Tools/UI/Build Modular UI Assets & Prefabs`, `Tools/UI/Verify Modular UI Setup`), `DevMenuItemEditorWindow.cs`, `ScriptInjectorTool.cs` (`Tools/Sker/Script Injector`), `ScriptsBundler.cs` (`Tools/Sker/Script Bundler`), `CreateTextFile.cs`.

### 3.9. Micro-Voxel Block & Entity Modeler Pipeline
- **Runtime/Editor Isolation:** Pure data model, sculpting/painting operations, zero-internal-face greedy mesher, point-filtered atlas baker, 3D greedy box collider generator, 3D Amanatides–Woo DDA raycaster, world block template cache, and `MicroVoxelPartRig`/`MicroVoxelDeviceAPI` all live in runtime `Assets/Scripts/VoxelWorldSystem/MicroVoxel/` (zero `UnityEditor` dependencies, ready for future in-game `UIWindow` modeling). Only `EditorWindow`, `PreviewRenderUtility` viewport, and asset exporters live in `Assets/Editor/MicroVoxel/`.
- **Unified Shader (`Assets/Shaders/VoxelMicroVoxel.shader`):** `Universal Render Pipeline/Voxel/MicroVoxel` (`DOTS.hlsl` BRG-compatible `ForwardLit`, `ShadowCaster`, `DepthOnly`) matching `VoxelChunkPacked.shader` lighting, shadows, fog, and Backrooms global uniforms (`_VoxelBlockLightDim`, `_VoxelDisableMainLight`, `_VoxelBlockLightIntensity`, `_VoxelLightTint`), with `_IgnoreVoxelGlobals` for consistent studio previews.
- **Dual Output Targets:**
  1. **Static Custom Voxel Block (`MicroVoxelBlockExporter`):** Vertex-color greedy mesh compiled in `[0..1]³` (1 shared BRG material, zero atlas slots), auto-computed 6-bit `faceOcclusionMask`, 4-way cardinal Y-rotation, `VoxelBlockType` registered in `BlockRegistry.asset`, `ItemData` (`isEntity = false`), and optional `DevMenuItemPalette` entry.
  2. **Multi-Part Animatable Entity (`MicroVoxelEntityExporter`):** Hierarchical parent→child prefab in `Assets/Prefabs/Items/` aligned to `SimpleObjectPlacer` bottom-center (`X/Z ∈ [-0.5, 0.5]`, `Y ∈ [0, 1]`), per-part pivot-local meshes + compound `BoxCollider`s, crisp point-filtered baked PNG atlas (1 px extruded gutter) or vertex colors, optional `MicroVoxelPartRig` (`IScriptableDevice`) + wired `ScriptRunner` + `RobotInteraction`, thumbnail `Sprite`, `ItemData` (`isEntity = true`), and optional `DevMenuItemPalette` entry.

---

## 4. Data Models & Configuration

| Asset / Type | Path | Purpose & Key Fields |
|---|---|---|
| `VoxelWorldSettings` | `Assets/Scripts/VoxelWorldSystem/VoxelWorldSettings.cs` | `blockRegistry`, `waterBlock`, `stoneBlock`, `seaLevel`, `chunkWidth` (16), `minHeight` (-64), `maxHeight` (192), `viewDistanceInChunks`, `maxChunkBuildsPerFrame`, `meshUploadBudgetMs`, `physicsCollisionRadiusInChunks`, `useBurstBrgPipeline`, `enableLodRings`, `lod0RadiusInChunks`, `lod1RadiusInChunks`, `enableCaveOcclusionCulling`, `packedChunkShader`, `packedWaterShader`, `microVoxelShader`, `seed`, `atlasSize`, `chunkMaterial`, `waterMaterial`, `waterHeight`, `debugOresOnly`. |
| `VoxelBlockType` | `Assets/Scripts/VoxelWorldSystem/VoxelBlockType.cs` | `blockId` (`byte`, `0` = Air), `blockName`, `isSolid`, `isTransparent` (water/fluid pass), `isUnbreakable`, `microVoxelModel` (`MicroVoxelModelAsset`), `supports4WayRotation`, `faceOcclusionMask` (6-bit outer-face mask), `isEmissive`, `lightEmission` (0–15), `lightColor`, `placeholderColor`, `defaultTile`, `tileTop/Bottom/Front/Back/Left/Right`. |
| `VoxelBlockRegistry` | `Assets/Scripts/VoxelWorldSystem/VoxelBlockRegistry.cs` | List of `VoxelBlockType`; `Initialize()` bakes flat 256-entry `BlockRenderMeta[] _fastMeta`, `bool[] _isSolid`, `bool[] _isFullOpaqueCube`, `byte[] _lightEmission`, and `MicroVoxelWorldBlockCache CustomBlockCache` for O(1) thread-safe lookups. |
| `MicroVoxelModelAsset` | `Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelModelAsset.cs` | `resolution` (`8`/`16`/`32`, default `16`), `outputMode` (`StaticVoxelBlock`/`MultiPartEntity`), `textureMode` (`VertexColors`/`BakedPointTexture`), `enableMicroAO`, `palette` (up to 255 `Color32`, `0`=empty), `parts` (`List<MicroVoxelPart>` with `partId`, `parentPartId`, `pivot`, `byte[] voxels`, sparse `faceOverrides`), linked export asset refs, and PyBridge rig settings. |
| `DimensionProfile` | `Assets/Scripts/VoxelWorldSystem/DimensionProfile.cs` | `dimensionId`, `dimensionName`, `generator` (`WorldGenerator`), `settings` (`VoxelWorldSettings`), `environmentProfile`, `defaultSpawnColumn`, `isEnclosed`, `minSpawnClearance`, `seedSalt`, `spawnReturnPortal`, `returnDimensionId`, `allowBlockBreaking`. |
| `DimensionRegistry` | `Assets/Scripts/Dimensions/DimensionRegistry.cs` | Catalog of `DimensionProfile` assets (`Resources/DimensionRegistry.asset`). |
| `DimensionEnvironmentProfile` | `Assets/Scripts/Dimensions/DimensionEnvironmentProfile.cs` | Fog, `skyboxMaterial`, ambient/directional light, `ambientAudioClip`, `useProcedural60HzHum`, `enableLightFlicker`, `voxelLightIntensity`, `colorTemperature` (-1..+1), `autoFitFogToViewDistance`. |
| `BiomeDefinition` | `Assets/Scripts/VoxelWorldSystem/BiomeDefinition.cs` | 5-axis climate ranges (`Temperature`, `Humidity`, `Continentalness`, `Erosion`, `Weirdness`), `heightCurve`, `surfaceBlock`, `subsurfaceBlock`, `steepSlopeBlock`, `snowlineBlock`, `beachBlock`, `features`. |
| `ClimateConfig` / `ChaosConfig` / `CaveConfig` / `OreDefinition` | `Assets/Scripts/VoxelWorldSystem/` | Overworld climate noise, 3D chaos density islands, Cheese/Spaghetti/Noodle cave parameters, deterministic ore vein ellipsoids. |
| `BackroomsContinentProfile` / `BackroomsZoneProfile` / `BackroomsFeatureRoom` | `Assets/Scripts/Dimensions/Backrooms/` | Continents (`allowedZones`, `borderWallBlock`), Zones (`BackroomsZoneTheme`: `Standard`/`Poolrooms`, `layout`, hall/wall/pillar/beam metrics), Landmarks (`LandmarkBrush[]` with `LandmarkLayer`, `offset`, `size`, `repeat`, `spacing`, `block`). |
| `ItemData` & `ItemStack` | `Assets/Scripts/Inventory/ItemData.cs` | `id`, `itemName`, `icon`, `maxStackAmount`, `itemPrefab`, `isPlaceable`, `isUsable`, `isEntity` (routes to `SimpleObjectPlacer` vs `VoxelBlockPlacer`), `voxelBlockId`. |
| `UITheme` | `Assets/Scripts/UI/Core/UITheme.cs` | Surface, interactive, accent, text colors, `primaryFont`/`monoFont`, 9-slice sprites. |

**Persistence Schemas:**
- **Inventory (`InventorySaveService`):** `PlayerPrefs` key `"inventory_save"` storing JSON-serialized slot/item data via `JsonUtility`.
- **Python Scripts (`ScriptStorageManager`):** Plain `.py` files in `Application.persistentDataPath/UserScripts/` (defaulting to `main.py`).

---

## 5. Current State, Known Bottlenecks & Active Plans

### What Is Currently Working
- **Burst + BRG + 3-Tier LOD Voxel Engine:** Full 16×16×16 subchunk binary greedy meshing, `Texture2DArray` packed vertices, GPU-driven `BatchRendererGroup` rendering with URP shadows/depth/water, 15-bit BFS cave occlusion culling, and distance-gated async `MeshCollider` physics bubbles.
- **Overworld & Backrooms Dimensions:** Deterministic multi-biome Overworld (climate, caves, ores, trees) and modular Backrooms Level 0 (continents, 9 zones, 5 layout strategies, 10 special rooms, 60 Hz hum, flickering lights, `WallRiftPortal` transitions).
- **IronPython Robotics & In-Game IDE:** Sandboxed IronPython execution with `RobotAPI` movement/jump/sensor primitives, `DeviceBus` messaging, `InGameIDEController` (`main.py` persistence).
- **Modular UI & Editor Tooling:** `UIManager` + `UIWindow` suite (`QuickMenu`, `DevMenu`, `VoxelDebugHUD`, `VoxelMapController`, `InGameIDEController`) and automated verification suites (`DeterminismVerifier`, `BackroomsPhase1/2/3Verifier`).
- **Micro-Voxel Block & Entity Modeler:** Full Blockbench-inspired in-editor 3D sculptor, single-face/whole-voxel pixel painter, hierarchical multi-part rigger with interactive 3D pivot handles and live hinge previews, one-click Multi-Part Entity prefab exporter (with `PyBridge` `MicroVoxelPartRig` / `MicroVoxelDeviceAPI`), and Static Custom Voxel Block BRG integration with 6-face directional occlusion, sparse 4-way Y-rotation, merged subchunk colliders, and `VoxelBlockPlacer` thin-block placement/removal.

### Incomplete Systems, Documentation Drift & Extension Points
- **`RobotAPI` Unimplemented Actions:** In `Assets/Scripts/PyBridge/RobotAPI.cs` (lines 293–296), `mine()`, `plant()`, and `scan()` are commented-out placeholders.
- **Outdated `VoxelWorld_README.md`:** `Assets/Documentation/VoxelWorld_README.md` describes the original Phase 0 single-threaded `VoxelTerrainGenerator` / `VoxelMeshBuilder` / `VoxelChunk` GameObject pipeline (`minHeight=-4..4`). The live codebase has evolved to `OverworldGenerator`, `WorldBootstrapper`, `DimensionProfile`, and the Burst/BRG `VoxelSubchunkEngine` (`minHeight=-64..192`), while retaining the GameObject path only as a fallback when `useBurstBrgPipeline == false`.
- **Inventory Save Fragility:** Noted in `Assets/Documentation/Inventory_README.txt`—`InventorySaveService` serializes `ItemData` as a `ScriptableObject` reference via `JsonUtility` rather than by `ItemData.id`, which can break across asset renames/moves.
- **Build Settings Scene List:** `ProjectSettings/EditorBuildSettings.asset` still references `Assets/Scenes/SampleScene.unity`, whereas active scenes are `Main.unity`, `Plane Player Test.unity`, and `Plane Robot Test.unity`.

### Strict Architectural Constraints & Patterns
1. **Single-Raycast & Shared Grid Convention:** Never add per-component `Physics.Raycast` calls or resolve `Camera.main` in `Start()`. Read `WorldRaycaster.Instance` instead (wired by `WorldBootstrapper`). Keep `GridSystem.cellSize = 1` and `gridOffset = Vector3.zero` so `GridSystem` cells and voxel block coordinates remain identical.
2. **Thread-Safety in World Generation:** `WorldGenerator.Generate()` and `VoxelChunkData` run on background worker threads. Never call Unity main-thread APIs (`AnimationCurve.Evaluate`, `Instantiate`, `GetComponent`, `Transform`) inside `Generate()`—pre-bake LUTs and Burst blobs in `WorldGenerator.Prepare()`.
3. **Zero-GC Hot Paths & Burst/BRG:** `VoxelDebugHUD` and `LoadingScreenController` use pre-allocated `StringBuilder`s; `VoxelSubchunkEngine` reuses `SubchunkJobSlot` `NativeArray`/`NativeList` buffers; `VoxelBlockRegistry` uses flat 256-entry `BlockRenderMeta[]` arrays. New voxel/HUD code must avoid per-frame allocations.
4. **Main-Thread Marshaling for IronPython:** `ScriptRunner` executes Python on a background thread. Every `BaseDeviceAPI` / `RobotAPI` method touching Unity objects or transforms **must** marshal via `_runner.EnqueueAndWait(...)`.
5. **UI Layering & Input Gating:** All new non-inventory windows must subclass `UIWindow` (dedicated nested `Canvas` + `windowRoot.SetActive`) and register with `UIManager`. Gameplay input handlers must check `GameState.IsAnyUIOpen` (and `UIManager.LastEscapeConsumedFrame` for Escape handling).
6. **Inventory Initialization Order:** `PlayerInventoryLoader` owns calling `InventoryManager.InitializeInventoryBar()` in `Awake()` and populating in `Start()`. Do not re-add initialization in `InventoryManager.Awake()`.
7. **Custom Micro-Voxel Block Flags & Isolation:** Never set `VoxelBlockType.isTransparent = true` on solid custom micro-voxel blocks (`isTransparent` routes to the lowered water pass and swimming physics). Use `microVoxelModel` (`IsCustomMesh` / `FLAG_CUSTOM_MESH`) + 6-bit `faceOcclusionMask` instead, and keep all `UnityEditor` dependencies strictly inside `Assets/Editor/MicroVoxel/` so `Assets/Scripts/VoxelWorldSystem/MicroVoxel/` remains standalone-build and runtime-modeler ready.
