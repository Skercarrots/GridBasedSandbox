# GridBasedSandbox — Project Context & Architecture Reference (v3)

> **Purpose:** Authoritative technical context for AI collaborators and engineers working on **GridBasedSandbox**. Every class name, file path, shader uniform, ScriptableObject, package version, block ID, and architectural constraint below is verified directly against the repository state.
>
> *Supersedes `PROJECT_CONTEXT.md` (note: `PROJECT_CONTEXT_2.md` was not present on disk in the workspace).*

---

## 1. Project Overview & Tech Stack

### Engine, Render Pipeline & Packages
- **Unity Version:** `6000.3.13f1` (`8c4f11e4fb20`, Unity 6)
- **Render Pipeline:** Universal Render Pipeline (`com.unity.render-pipelines.universal` `17.3.0`), configured via `Assets/UniversalRenderPipelineAsset.asset` and `Assets/UniversalRenderPipelineAsset_Renderer.asset`.
- **Build Target / Scenes (`ProjectSettings/EditorBuildSettings.asset`):** `Assets/Scenes/SampleScene.unity` is still referenced in `EditorBuildSettings.asset`, while active development scenes in `Assets/Scenes/` are `Main.unity`, `Plane Player Test.unity`, and `Plane Robot Test.unity`.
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
1. **Voxel Sandbox & Multi-Dimension Exploration:** Players spawn into a procedural, multi-biome Overworld (climate-driven terrain, 3D caves, ores, upgraded procedural trees with cutout leaf foliage and procedural bark/leaf atlas textures, water, and 3-tier LOD rings) rendered via a custom Unity 6 `BatchRendererGroup` (BRG) + Burst binary greedy meshing pipeline. Players break/place both 1×1×1 blocks and multi-cell/4-way rotated custom micro-voxel blocks (`VoxelBlockPlacer`), fly/no-clip via the Dev Menu or double-tap Space, and travel between dimensions (`DimensionManager`)—most notably **The Backrooms (Level 0)**, an enclosed procedural labyrinth with continents, 9 architectural zones, Poolrooms, 4-tier furnished office suites (`OfficeCubicleLayout`), rare landmarks, 60 Hz hum, flickering block/ambient lights, and Kane Pixels–style `WallRiftPortal` return seams.
2. **Grid-Based Entities, Micro-Voxel Phase 3 & Programmable Robotics (`PyBridge`):** Coexisting on the exact same 1-unit integer grid (`GridSystem` with `cellSize = 1`, `gridOffset = 0`), players place interactive devices (`Robot_A`, `Button`, cameras, and procedural multi-part entities) via `SimpleObjectPlacer`, or spawn/scatter them deterministically per chunk via `ChunkEntitySpawner`. Players can open an in-game Python IDE (`InGameIDEController`, backtick `` ` ``), write sandboxed Python scripts (`main.py` persisted to disk) to control robots (`robot.move()`, `robot.jump_forward()`, `robot.surroundings()`, inter-device messaging via `DeviceBus`) and articulated micro-voxel entities (`MicroVoxelPartRig` / `MicroVoxelDeviceAPI`).
3. **AI-Friendly Declarative Micro-Voxel Authoring:** Props, multi-block furniture, and animatable entities can be authored declaratively in `.mvrecipe.json` and `.mvpack.json` files (`Assets/Data/MicroVoxelRecipes/`), compiled headlessly or on asset import (`MicroVoxelRecipeCompiler` / `MicroVoxelBatchPipeline` / `MicroVoxelBatchCLI`), thumbnail-rendered in pure CPU (`MicroVoxelSoftwareThumbnailer`), and bound idempotently to world generation (`MicroVoxelWorldGenBinder`).

---

## 2. Directory & File Tree + `Main.unity` Scene Setup

*(Excludes `.meta` files, `Assets/Plugins/Sirenix/`, `Assets/TextMesh Pro/`, `Assets/StarterAssets/`, and `Assets/StreamingAssets/IronPython/Lib/`.)*

```text
Assets/
├── Data/
│   └── MicroVoxelRecipes/               # 20 .mvrecipe.json + 2 .mvpack.json (backrooms_starter_props, backrooms_office_suite)
├── Documentation/
│   ├── Inventory_README.txt
│   └── VoxelWorld_README.md
├── Editor/
│   ├── BackroomsOfficeAudit.cs
│   ├── BackroomsPhase1Verifier.cs
│   ├── BackroomsPhase2Verifier.cs
│   ├── BackroomsPhase3Verifier.cs
│   ├── CreateDefaultBlocksMenu.cs
│   ├── CreateTextFile.cs
│   ├── DeterminismVerifier.cs
│   ├── DevMenuItemEditorWindow.cs
│   ├── FillPlaceholderAtlasTile.cs
│   ├── MicroVoxel/
│   │   ├── Authoring/                   # MicroVoxelAuthoringVerifier, MicroVoxelBatchCLI, MicroVoxelBatchPipeline (+ MicroVoxelRecipePostprocessor), MicroVoxelMultiGrid, MicroVoxelRecipeCompiler, MicroVoxelRecipeIndex, MicroVoxelSoftwareThumbnailer, MicroVoxelWorldGenBinder, MiniJson
│   │   ├── MicroVoxelBlockExporter.cs
│   │   ├── MicroVoxelEntityExporter.cs
│   │   ├── MicroVoxelModelerWindow.cs
│   │   └── MicroVoxelViewportRenderer.cs
│   ├── OverworldTreeVerifier.cs
│   ├── ProceduralTextureLabWindow.cs
│   ├── ScriptInjectorTool.cs
│   ├── ScriptsBundler.cs
│   ├── StructureEditorWindow.cs
│   ├── UIPrefabBuilder.cs
│   ├── VoxelBlockTypeEditor.cs
│   └── WorldPreviewWindow.cs
├── Materials/
│   └── Block Atlas/                     # BackroomsChunkMaterial.mat, VoxelChunkMaterial.mat, VoxelWaterMaterial.mat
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
│   ├── Items/                           # Button, GO_Example, Grass, Robot, Soil + exported Backrooms_* ItemData assets
│   ├── Loadouts/DefaultLoadout.asset
│   └── Voxel World/
│       ├── Backrooms/
│       │   ├── Continents/              # Continent_A_YellowComplex .. Continent_D_DecayedWing
│       │   ├── Layouts/                 # Layout_CorridorMaze, OfficeCubicles, OpenPlan, Poolrooms, ServiceTunnels
│       │   ├── SpecialRooms/            # Room_ArchwayVortex, CollapsedPit, ColumnForest, DoubleHeightAtrium, ElectricalSubstation, HazardRedRoom, ManilaRoom, PoolBasin, PoolDarkCistern, PoolDeepPlunge
│       │   └── Zones/                   # Zone_ClaustrophobicMaze .. Zone_StandardLobby (9 zones)
│       ├── Biome Definitions/           # BiomeRegistry + Dunes, FantasyHighlands, Forest, Mountains, Ocean, Plains
│       ├── Block Registry/BlockRegistry.asset
│       ├── Blocks/                      # 58 VoxelBlockType assets: Overworld/Legacy (0–19, incl. Log_Pine, Leaves_Pine, Log_Birch, Leaves_Birch), Backrooms Core (20–33), Custom Micro-Voxel (64–87)
│       ├── Dimensions/                  # DimensionRegistry, Dimension_Overworld, Dimension_Backrooms_L0, Env_Overworld, Env_Backrooms_L0
│       ├── Generators/                  # OverworldGenerator, BackroomsGenerator, DefaultCaveConfig
│       ├── MicroVoxels/                 # Generated/<Name>/* + *_MultiBlock.asset templates
│       ├── Ores/                        # Ore_Coal, Ore_Copper, Ore_Gold, Ore_Iron
│       ├── Structures/                  # Backrooms_*_Structure (4), Feature_*Trees (5), Tree_* (5), TreeRecipe_New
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
│   └── VoxelWorldSystem/                # BiomeDefinition, BiomeRegistry, BurstBinaryGreedyMesher (+ VoxelMeshDataUploader), BurstBlockMeta, BurstOverworldGenerator, CaveConfig, ChaosConfig, ChunkGenerationScheduler, ChunkMeshScheduler, ClimateConfig, DeterministicRng, DimensionProfile, NoiseLayerConfig, OreDefinition, OverworldGenerator, VoidKillPlane, VoxelAtlasArrayBuilder, VoxelBatchRenderer, VoxelBlockPlacer, VoxelBlockRegistry, VoxelBlockType, VoxelChunk, VoxelChunkData, VoxelMeshBuilder, VoxelNoise, VoxelSubchunkEngine, VoxelVisibilityGraph, VoxelWorldManager, VoxelWorldSettings, WorldBootstrapper, WorldGenerator, WorldRaycaster
│       ├── MicroVoxel/                  # ChunkEntitySpawner, MicroVoxelColliderGenerator, MicroVoxelDeviceAPI, MicroVoxelEntityLightSampler, MicroVoxelMeshCompiler, MicroVoxelModelAsset, MicroVoxelMultiBlockTemplate, MicroVoxelOperations, MicroVoxelPartRig, MicroVoxelRaycaster, MicroVoxelTextureBaker, MicroVoxelWorldBlockCache, ProceduralEntitySpawnRule
│       ├── ProceduralTextures/          # BackroomsTileGenerators, IProceduralTileGenerator, OverworldTreeTileGenerators, ProceduralPixelCanvas, ProceduralTextureNoise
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

## 3. Core Architecture & Systems (Updated Overview)

### 3.1. Voxel World & Burst/BRG Rendering Pipeline
- **Orchestrator:** `VoxelWorldManager` (`Assets/Scripts/VoxelWorldSystem/VoxelWorldManager.cs`, singleton `Instance`, implements `IChunkNeighbourSampler`).
  - **Bootstrap Flow:** `WorldBootstrapper` (`WorldBootstrapper.cs`) shows `LoadingScreenController`, calls blocking `worldManager.GetSpawnPosition()`, runs async `worldManager.BeginAreaLoad()`, polls `worldManager.IsAreaReady()`, instantiates `playerPrefab`, calls `worldManager.AttachPlayer(player.transform)`, wires `worldRaycaster.SetPlayerCamera(playerCam)`, disables `loadingCamera`, and hides the loading screen.
  - **Data Storage:** `VoxelChunkData` (`VoxelChunkData.cs`) is pure C# (thread-safe, no Unity API) storing flat 1D Y-contiguous `byte[] _blocks` (`(lx * Width + lz) * Height + ly`), a lazy sparse `Dictionary<int, byte> _blockRotations` for 4-way cardinal Y-rotations (`0..3`, zero bytes allocated on unrotated terrain), per-16-block `_sectionHasBlocks`, `_sectionUniformBlock` (`255`=mixed, `0`=all air, `1..254`=uniform), `DirtySectionMask`, `Version`, and cached light-emitter bitmasks (`_emissiveState`, `_emissiveSectionMask`).
  - **Async Generation:** `ChunkGenerationScheduler` (`ChunkGenerationScheduler.cs`) runs a bounded pool of long-lived `Task.Factory.StartNew(..., LongRunning)` workers calling `WorldGenerator.Generate(data, settings, seed)`. Prioritizes closest chunks + camera forward bias, and supports `UpdateFocusAndPrune()`.
  - **Primary Rendering Path (`settings.useBurstBrgPipeline == true`):**
    - `VoxelSubchunkEngine` (`VoxelSubchunkEngine.cs`) splits chunks into 16×16×16 vertical subchunks and manages 3-tier quantized LOD rings: **LOD0** (1×1×1 editable, `lod0RadiusInChunks`), **LOD1** (2×2×2 / 32m, `lod1RadiusInChunks`), **LOD2** (4×4×4 / 64m, `viewDistanceInChunks`).
    - `BurstBinaryGreedyMesher` (`BurstBinaryGreedyMesher.cs`) meshes subchunks off-thread via Unity Jobs + Burst into 16-byte `VoxelPackedVertex` buffers (`VoxelMeshDataUploader` via `Mesh.AllocateWritableMeshData` / `ApplyAndDisposeWritableMeshData`), splitting geometry into **Solid/Opaque** (`_packedOpaqueMat` → `VoxelChunkPacked.shader`), **Cutout Foliage** (`_packedCutoutMat` → `VoxelChunkPacked.shader` with `_ALPHATEST_ON`, `RenderQueue.AlphaTest`), and **Water/Fluid** (`VoxelWaterPacked.shader`), backed by `VoxelAtlasArrayBuilder` (`Texture2DArray`). Custom micro-voxel blocks (`FLAG_CUSTOM_MESH`) are skipped by the full-cube pass and evaluated via per-face rotated 6-bit `FaceOcclusionMask` (`BurstBlockMeta`) so adjacent terrain never leaves holes around partial props or cutouts.
    - `VoxelBatchRenderer` (`VoxelBatchRenderer.cs`) uses Unity 6 `BatchRendererGroup` (BRG) with `MAX_INSTANCES = 32768`, a single persistent `GraphicsBuffer` of `BrgPackedMatrix` (`float3x4`), and a Burst-compiled `OnPerformCulling` job combining frustum culling, shadow-split filtering, and 15-bit BFS cave occlusion culling (`VoxelVisibilityGraph`). Supports a secondary per-subchunk combined micro-voxel mesh (`CustomMeshID` + shared `_customMicroVoxelMat` using `VoxelMicroVoxel.shader`) stamped by `MicroVoxelWorldBlockCache`. Zero chunk GameObjects are spawned for rendering.
    - **Distance-Gated Physics Bubble & Procedural Entities:** `VoxelSubchunkEngine` cooks `MeshCollider`s asynchronously (`Physics.BakeMesh`) only within `physicsCollisionRadiusInChunks` (default 3) around the player and radius 1 around active `VoxelGridMotor` robots (`VoxelTerrainCollider` marker), merging custom micro-voxel greedy collider boxes into the same subchunk `ColliderMesh`. `ChunkEntitySpawner` hooks into chunk activation/unload to deterministically spawn and clean up procedural `MultiPartEntity` prefabs (`ProceduralEntitySpawnRule`).
  - **Legacy Fallback (`useBurstBrgPipeline == false`):** `ChunkMeshScheduler` + `VoxelMeshBuilder` + pooled `VoxelChunk` GameObjects (`Assets/Prefabs/VoxelChunk/VoxelChunk.prefab`).
  - **World Editing API:** `VoxelWorldManager.TrySetBlock(wx, wy, wz, id, rotationY = 0)`, `GetBlockAt(wx, wy, wz)`, `IsSolidBlock(wx, wy, wz)`, `GetTopSolidY(wx, wz)`, `SampleBlockLightAt(...)`, `RefreshCustomBlockCache()`.

### 3.2. Overworld & Backrooms Procedural Generators
- **Base Contract:** `WorldGenerator` (`WorldGenerator.cs`, `ScriptableObject`) exposes `Prepare()`, `Generate(VoxelChunkData, VoxelWorldSettings, int seed)`, and optional `TryGetArrivalPoint(settings, seed, out DimensionArrivalPoint)`.
- **Overworld:** `OverworldGenerator` (`OverworldGenerator.cs`) + `BurstOverworldGenerator` (`BurstOverworldGenerator.cs`):
  1. 5-axis climate sampling (`ClimateConfig`) + `BiomeRegistry.GetBiome()` + 4-neighbor height blending.
  2. Surface rules (`BiomeDefinition`) + optional 3D density chaos islands (`ChaosConfig`).
  3. 3-layer 3D caves (`CaveConfig`: Cheese, Spaghetti, Noodle) with `coarseGridStep = 4`.
  4. Deterministic 27-chunk neighborhood ore veins (`OreDefinition`).
  5. Cross-chunk symmetric structures & procedural 6-connected trees (`StructurePlacer`, `ISurfaceSampler`, `WorldFeature`, `TreeRecipe`).
- **Backrooms (Level 0):** `BackroomsGenerator` (`BackroomsGenerator.cs`) evaluates cells uniformly via `EvaluateCell()` (shared by chunk generation, `VoxelMapController`, and `WorldPreviewWindow`):
  - **Continents (`BackroomsContinentProfile`):** Macro sectors (`continentSize = 256`) with Perlin domain warping (`continentalWarpAmplitude = 44`) and optional gateways/bulkheads.
  - **Zones (`BackroomsZoneProfile`):** `macroSectorSize = 48` sub-zones (Standard or Poolrooms theme, optional double-wall isolation with drain grates, `propRules`, and `entityRules`).
  - **Layout Strategies (`BackroomsLayoutStrategy`):** `OpenPlanLayout`, `CorridorMazeLayout`, `OfficeCubicleLayout` (4-tier furnished 16×16 office suites), `PoolroomsLayout`, `ServiceTunnelLayout`.
  - **Landmarks (`BackroomsFeatureRoom`):** Rare brush-based rooms (supporting multi-block furniture/boards and `isDecorativeProp` flags) stamped with guaranteed North/South `carveAccessCorridors` and Phase 2 carved-wall prop cleanup.
  - **Atmosphere:** `BackroomsAudioHum` (pre-synthesized 60 Hz ballast hum), `BackroomsLightingFlicker`, `BackroomsZoneAtmosphere`, and `WallRiftPortal` return seam.

### 3.3. PyBridge — Sandboxed IronPython & Programmable Devices
- **Device Contract:** `IScriptableDevice` (`Assets/Scripts/PyBridge/IScriptableDevice.cs`) defines `DeviceName`, `DeviceType`, `VariableName`, `IsAnimating`, and `CreateAPI(ScriptRunner)`.
- **Registration:** `DeviceRegistry` (`DeviceRegistry.cs`) auto-registers/unregisters devices in `OnEnable`/`OnDisable`, auto-suffixing duplicate `(Clone)` names (`Robot_A_2`, etc.).
- **Execution:** `ScriptRunner` (`ScriptRunner.cs`) runs IronPython on a background `System.Threading.Thread` with `SANDBOX_SETUP` (restricts `__import__` to `math` and `random`; deletes `open`, `eval`, `exec`, `compile`; disables `clr`). Main-thread Unity calls marshal synchronously via `_runner.EnqueueAndWait(...)`.
- **Device APIs:**
  - `BaseDeviceAPI`: `name`, `type`, `send(to, topic, data)`, `broadcast(topic, data)`, `receive()`, `wait_for_message(timeoutSecs)`, `wait_for_topic(topic, timeoutSecs)`, plus status board methods via `DeviceBus`.
  - `RobotAPI` (`RobotController` = `VoxelGridMotor` + `VoxelBodySensor`): `move(steps)`, `move_back(steps)`, `turn_left()`, `turn_right()`, `jump()`, `jump_forward()`, `jump_back()`, `set_speed()`, `set_turn_speed()`, `set_preserve_momentum()`, `is_grounded()`, `wait_until_grounded()`, `is_blocked_ahead/behind/left/right/above/below()`, `surroundings()`, `can_jump()`, `can_jump_ahead()`, `can_jump_behind()`. (`mine()`, `plant()`, `scan()` remain commented-out placeholders.)
  - `CameraAPI` (`CameraController`): `scan()`, `motion_detected()`, `nearest_device()`.
  - `MicroVoxelDeviceAPI` (`MicroVoxelPartRig`): `get_part_names()`, `set_part_rotation(part, x, y, z)`, `rotate_part(part, x, y, z, duration)`, `get_part_rotation(part)`, `reset_part(part, duration)`, `reset_all_parts(duration)`, `set_part_visible(part, visible)`. Smooth `rotate_part()` tweens set `IsAnimating = true` so `ScriptRunner` blocks Python until completion.
- **IDE & Persistence:** `InGameIDEController` (`UIWindow` subclass, `` ` `` key) edits `main.py` via `IDECodeEditor` + `IDEConsole` and persists `.py` files to `Application.persistentDataPath/UserScripts` via `ScriptStorageManager`.

### 3.4. Inventory & Modular UI Architecture
- **Inventory:** `InventoryManager` owns `List<InventorySlot>` (`slotID`, `ItemStack`). `InventoryUI` renders the hotbar (`Slot_UI.prefab`, icon Image **must** be child index `0`). `PlayerInventoryLoader` initializes the bar in `Awake()` and in `Start()` picks the lowest-`Priority` available `IItemGrantSource`: `InventorySaveService` (`Priority = 0`), `LevelGrantSource` (`Priority = 50`), `DefaultLoadoutSource` (`Priority = 100`, `Assets/ScriptableObjects/Loadouts/DefaultLoadout.asset`).
- **UI Coordinator (`UIManager`, `Assets/Scripts/UI/Core/UIManager.cs`):** Auto-loads `Resources/UI/UIRoot.prefab`, manages hotkeys (`F3` `VoxelDebugHUD`, `F1`/`F4` `DevMenuController`, `M` `VoxelMapController`, `` ` `` `InGameIDEController`, `Esc` Escape stack → `QuickMenuController`), modal exclusion, sorting orders, `GameState` sync, and cursor locking.
- **Base Window (`UIWindow`):** Nested `Canvas` + `CanvasGroup` + `windowRoot` (`SetActive(open)`).
- **Theme & Widgets:** `UITheme` (`Resources/UI/DefaultUITheme.asset`), `UIFocusGroup`/`UIFocusableItem`, `UIButtonWidget`, `UIRowWidget`, `UISliderWidget`, `UIToggleWidget`, `UITabGroup`, `UIItemTileWidget`, `UIObjectPool`. `DevMenuController` hosts `DevFlightTabView`, `DevTeleportTabView`, `DevWorldTabView`, and `DevItemsTabView` (`Resources/DevMenuItemPalette.asset`).

---

## 4. Deep Dive: Lighting & Shading Architecture

### 4.1 Block Light Metadata & 4-Bit RGB Quantization
- **`Assets/Scripts/VoxelWorldSystem/VoxelBlockType.cs` (`VoxelBlockType : ScriptableObject`):**
  - `public bool isEmissive = false;` — Marks self-lit blocks so the shader takes the emissive branch instead of directional + ambient shading.
  - `public byte lightEmission = 0;` (`[Range(0, 15)]`) — Manhattan flood-fill radius/intensity into neighboring air/non-opaque blocks.
  - `public Color lightColor = new Color(1f, 0.96f, 0.84f, 1f);` — RGB emission tint.
  - Occlusion flags: `isSolid`, `isTransparent`, `isCutout`, `faceOcclusionMask` (6-bit mask: `+Y, -Y, +Z, -Z, -X, +X`), `ResolvedFaceOcclusionMask` (`0x3F` for standard opaque cubes, `faceOcclusionMask` for custom micro-voxel meshes, `0` for air/transparent/cutout).
  - Verified Backrooms emitter assets:
    - `Backrooms_Light.asset` (`blockId = 23`): `isEmissive = true`, `lightEmission = 14`, `lightColor = (1.0, 0.95, 0.78, 1.0)` → quantized `(R=14, G=13, B=11)`.
    - `Backrooms_RedLight.asset` (`blockId = 26`): `isEmissive = true`, `lightEmission = 13`, `lightColor = (1.0, 0.20, 0.16, 1.0)` → quantized `(R=13, G=3, B=2)`.
- **`Assets/Scripts/VoxelWorldSystem/VoxelBlockRegistry.cs` (`BlockRenderMeta` & 256-entry fast tables):**
  - `IsFullOpaqueCube = def.isSolid && !def.isTransparent && !def.isCutout && !def.IsCustomMesh`
  - 4-bit per-channel quantization (`[0..15]`):
    - `LightR = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.r), 0, 15)`
    - `LightG = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.g), 0, 15)`
    - `LightB = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.b), 0, 15)`
  - Registry tables baked in `Initialize()`: `HasEmissiveBlocks` (`bool`), `LightEmissionTable` (`byte[256]`), `FullOpaqueCubeTable` (`bool[256]`), `FastMetaTable` (`BlockRenderMeta[256]`).
- **`Assets/Scripts/VoxelWorldSystem/BurstBlockMeta.cs` (`BurstBlockMeta`):**
  - Bit flags: `FLAG_EXISTS (1<<0)`, `FLAG_SOLID (1<<1)`, `FLAG_TRANSPARENT (1<<2)`, `FLAG_EMISSIVE (1<<3)`, `FLAG_CUSTOM_MESH (1<<4)`, `FLAG_CUTOUT (1<<5)`.
  - Baked via `BurstBlockMeta.BakeFromRegistry(VoxelBlockRegistry registry, int atlasSize, Allocator allocator)`.

### 4.2 Zero Persistent Light Grid & Per-Chunk Emitter Tracking
- **`Assets/Scripts/VoxelWorldSystem/VoxelChunkData.cs`:**
  - **No permanent lightmap arrays are stored per chunk.** Block light is computed transiently during meshing and on-demand for entities.
  - Emitter cache fields: `private volatile int _emissiveState = -1;` (`-1` unknown, `0` none, `1` present) and `private volatile uint _emissiveSectionMask;` (per-16-block vertical section bitmask, up to 32 sections).
  - `HasLightEmitters(VoxelBlockRegistry registry)` scans non-empty sections lazily via `registry.LightEmissionTable` when `_emissiveState == -1`; `PrecomputeLightEmitterFlag(VoxelBlockRegistry registry)` pre-warms this on generation threads (`VoxelWorldManager.cs`); `SetBlock(...)` resets `_emissiveState = -1` when a non-air block is placed or when air replaces a block in an emissive chunk.

### 4.3 Cross-Chunk Block-Light BFS Propagation
Both rendering paths run an on-demand 6-neighbor forward BFS with `-1` Manhattan falloff per RGB channel independently (`nr = cr > 1 ? cr - 1 : 0`), updating a neighbor only when the incoming channel exceeds the stored channel:
1. **BRG Pipeline (`Assets/Scripts/VoxelWorldSystem/VoxelSubchunkEngine.cs`):**
   - **O(1) Emissive Gate:** Runs only if `registry.HasEmissiveBlocks` is true AND either `center.HasLightEmitters(registry)` (when `center.Height > 32`, Overworld) or `nb.AnyHasLightEmitters(registry)` across the 3×3 `ChunkNeighborhood3x3` (when `center.Height <= 32`, Backrooms).
   - **`ComputeSubchunkBlockLight(VoxelChunkData center, in ChunkNeighborhood3x3 nb, int sectionY, VoxelBlockRegistry registry, NativeArray<byte> outR, NativeArray<byte> outG, NativeArray<byte> outB)`:**
     - Horizontal padding: `pad = h > 32 ? 8 : 12` → scratch volume `(w + 2*pad) × h × (w + 2*pad)` (`40×h×40` for `w=16, pad=12`) using reusable `_bfsSolid`, `_bfsR`, `_bfsG`, `_bfsB`, `_bfsInQ`, `_bfsQueue`.
     - Light occlusion: `if (m.IsFullOpaqueCube) _bfsSolid[idx] = 1;` — transparent water, cutout leaves, and custom micro-voxel blocks allow light to propagate through them.
     - Seeds every emitter (`m.LightEmission > 0 && (m.LightR | m.LightG | m.LightB) != 0`), runs BFS, then extracts the `18×18×18` padded section slice `[y0-1 .. y0+16]` into `slot.PaddedLightR/G/B` (`(px * 18 + pz) * 18 + py`).
     - LOD1/LOD2 jobs pass `_emptyLightBuf` with `HasBlockLight = false`.
2. **Legacy Pipeline (`Assets/Scripts/VoxelWorldSystem/VoxelMeshBuilder.cs`):**
   - `ComputeBlockLightVolume(...)` uses the same `pad = h > 32 ? 8 : 12` and emitter gates, except it marks `solid[idx] = 1` on `meta.IsSolid` rather than `IsFullOpaqueCube`.
3. **Runtime Edits (`VoxelWorldManager.TrySetBlock`):**
   - In BRG mode, re-enqueues the edited `(cx, sy, cz)` subchunk plus directly touching seam subchunks (`localInSecY == 0/15`, `lx == 0/wMax`, `lz == 0/wMax`); it does not broadcast a full 15-block light invalidation ring across distant chunks.

### 4.4 On-Demand Entity Block-Light Sampling (Reverse BFS)
- **`Assets/Scripts/VoxelWorldSystem/VoxelWorldManager.cs`:**
  - `public Color SampleBlockLightAt(Vector3 worldPos)` / `SampleBlockLightAt(int wx, int wy, int wz)`
  - `public static Color SampleBlockLightFromChunks(int wx, int wy, int wz, VoxelWorldSettings worldSettings, IReadOnlyDictionary<Vector2Int, VoxelChunkData> chunks)`
  - Constants: `LIGHT_SAMPLE_RADIUS = 14`, `LIGHT_SAMPLE_DIM = 29` (`29³ = 24,389` cells in reusable `_lightSampleDist` + `_lightSampleQueue`).
  - Algorithm (`SampleBlockLightCore`):
    - O(1) gate: returns `Color.black` if `!registry.HasEmissiveBlocks` or no chunk in the 3×3 neighborhood has `HasLightEmitters(registry)`.
    - Checks origin block first (returns `Color.white` immediately if emitting `(15,15,15)`).
    - Runs 6-neighbor reverse BFS outward up to `R = 14`, early-terminating as soon as `maxPossible = 15 - nextDist` satisfies `maxPossible <= 0 || (maxPossible <= bestR && maxPossible <= bestG && maxPossible <= bestB)`.
    - At each emitter hit, computes `bestC = max(bestC, m.LightC - nextDist)` per RGB channel, stopping expansion through `m.IsFullOpaqueCube` (exact parity with `ComputeSubchunkBlockLight`).
    - Returns `new Color(bestR / 15f, bestG / 15f, bestB / 15f, 1f)`.

### 4.5 Vertex AO, Smooth Block Light & Greedy Merge Constancy
- **`Assets/Scripts/VoxelWorldSystem/BurstBinaryGreedyMesher.cs` (`BurstBinaryGreedyMeshJob`):**
  - **Emissive quads (`meta.IsEmissive`):** `ao0 = ao1 = ao2 = ao3 = 3`, `l0 = l1 = l2 = l3 = 0xFFFu`.
  - **Non-emissive quads (`ComputeCornerAOLight`):**
    - `IsOpaqueBlock(id)` requires `id != 0 && IsSolid && !IsTransparent && FaceOcclusionMask == 0x3F`.
    - Corner AO: `isWater ? 3 : (s1Solid && s2Solid) ? 0 : (3 - (s1Solid + s2Solid + cSolid))` → `[0..3]`.
    - Smooth RGB block light: averages `(nx, ny, nz)` plus unobstructed `s1`, `s2`, and corner `c` (`!cSolid && !(s1Solid && s2Solid)`), rounded `(sum + (cnt >> 1)) / cnt` clamped `[0..15]`, packed into 12 bits `r | (g << 4) | (b << 8)`.
  - **Greedy Merge Constancy (`GetCornerUVConstancy`):** Quads merge along U or V only when both AO and 12-bit RGB light match across opposite edges (`constU`, `constV`).
  - **Quad Diagonal Flip:** For solid and cutout non-emissive quads, if `ao0 + ao2 < ao1 + ao3`, emits triangles `(1,2,3)` and `(1,3,0)` instead of `(0,1,2)` and `(0,2,3)` to avoid anisotropic AO shading artifacts.
- **`Assets/Scripts/VoxelWorldSystem/VoxelMeshBuilder.cs` (Legacy):** Same AO and 4-cell smoothing (`SampleSmoothedLight`), baking `FaceShades = {1.00, 0.84, 0.88, 0.86, 0.78, 0.80}` × `AoCurve = {0.50, 0.67, 0.84, 1.00}` into `UV1` (`Vector4(lr, lg, lb, shade)` or `(1,1,1,2)` when emissive).

### 4.6 16-Byte `VoxelPackedVertex` Layout & All 5 Shaders

#### `VoxelPackedVertex` (`BurstBlockMeta.cs:132-160` & `BurstBinaryGreedyMesher.cs:1045-1052`)
| Attribute | Format | Bytes | Contents |
|---|---|---|---|
| `Position` (`PosAndFlags`) | `Float16 × 4` (`half4`) | 8 B | `xyz` = local subchunk pos `[0..16]` (1/8 steps for water); `w` = `(faceDir & 7) \| ((ao & 3) << 3) \| (isEmissive ? 32 : 0)` |
| `Color` (`Color`) | `UNorm8 × 4` (`Color32`) | 4 B | RGBA placeholder/biome vertex tint |
| `TexCoord0` (`PackedMeta`) | `UInt32 × 1` (`uint`) | 4 B | Bits `0..7` = `tileSlice`; `8..11` = `lightR` `[0..15]`; `12..15` = `lightG` `[0..15]`; `16..19` = `lightB` `[0..15]` |
| **Total** | | **16 B** | 1 quad (4 verts) = 64 B (1 GPU cache line); normals & tiled UVs derived in vertex shader |

- Vertex shader unpack (`VoxelChunkPacked.shader`): extracts `faceDir = min(wBits & 7u, 5u)`, `aoIdx = (wBits >> 3) & 3u`, `isEmissive = (wBits >> 5) & 1u`; multiplies `kFaceShades[faceDir] * kAoCurve[aoIdx]`; derives LOD UV scaling from `UNITY_MATRIX_M` column lengths (`scaleXZ`, `scaleY`).

#### Global Shader Uniforms
| Global Uniform | Type | Written By | Shader Guard / Usage |
|---|---|---|---|
| `_VoxelDisableMainLight` | `float` | `DimensionEnvironmentController.ApplyInstant` (`0` sun on, `1` sun off) | `mainLightMask = saturate(1.0h - _VoxelDisableMainLight)` |
| `_VoxelBlockLightIntensity` | `float` | `DimensionEnvironmentController.ApplyInstant` (`profile.voxelLightIntensity`) | `lightIntensity = (_VoxelBlockLightIntensity <= 0.001) ? 1.0h : _VoxelBlockLightIntensity` |
| `_VoxelLightTint` | `float4` | `DimensionEnvironmentController.ApplyInstant` (`EvaluateTemperatureTint(...)`) | `lightTint = (_VoxelLightTint.a <= 0.001) ? half3(1,1,1) : _VoxelLightTint.rgb` |
| `_VoxelBlockLightDim` | `float` | `BackroomsLightingFlicker.ApplyDim` / `RestoreBaseLighting` (`[0..0.65]` dip, `0` normal) | `blockLightScale = saturate(1.0h - _VoxelBlockLightDim)` |

#### Shader Inventory & Fragment Math
1. **`Assets/Shaders/VoxelChunkPacked.shader` (`Universal Render Pipeline/Voxel/ChunkPacked`, target 4.5, DOTS/BRG):**
   - Properties: `_TileArray` (`2DArray`), `_BaseColor`, `_Cutoff` (`0.5`). Passes: `ForwardLit`, `ShadowCaster`, `DepthOnly` (all support `#pragma multi_compile_local _ _ALPHATEST_ON`). Used by both `_packedOpaqueMat` and `_packedCutoutMat` (`RenderQueue.AlphaTest`).
   - Emissive (`lightInfo.a > 1.5h`): `MixFog(albedo.rgb * lightTint * max(0.35h, 1.15h * blockLightScale), fogFactor)`.
   - Standard: `shade = (lightInfo.a <= 0.001h) ? 1.0h : lightInfo.a`; `lighting = SampleSH(normalWS)*shade + mainLight.color*(NdotL*shadowAtten*shade*mainLightMask) + lightInfo.rgb*lightTint*(shade*blockLightScale*lightIntensity) + Σ_additional(...)`; `MixFog(albedo.rgb * lighting, fogFactor)`.
2. **`Assets/Shaders/VoxelMicroVoxel.shader` (`Universal Render Pipeline/Voxel/MicroVoxel`, target 4.5, DOTS/BRG):**
   - Properties: `_BaseMap` (`2D`, `"white"`), `_BaseColor`, `_Cutoff` (`0.5`), `[Toggle] _IgnoreVoxelGlobals` (`0.0`), `_EntityBlockLight` (`Color`, `(0,0,0,0)`). Passes: `ForwardLit`, `ShadowCaster`, `DepthOnly`.
   - When `_IgnoreVoxelGlobals >= 0.5`: forces `blockLightScale = 1`, `lightIntensity = 1`, `lightTint = (1,1,1)`, `mainLightMask = 1`, `ambient = half3(0.42, 0.44, 0.48) * shade`, `shadowAtten = 1`, fallback white-warm main light if black, and disables fog (used by editor preview viewport).
   - If `lightInfo.a <= 0.001h`, computes `ComputeFallbackFaceShade(normalWS)` matching `kFaceShades`.
   - Merges static and dynamic block light via `sampledBlockLight = max(input.lightInfo.rgb, _EntityBlockLight.rgb)`.
3. **`Assets/Shaders/VoxelWaterPacked.shader` (`Universal Render Pipeline/Voxel/WaterPacked`, target 4.5, DOTS/BRG):**
   - Transparent (`Queue=Transparent`, `Blend SrcAlpha OneMinusSrcAlpha`, `ZWrite Off`, `Cull Off`), single `UniversalForward` pass. Adds Blinn-Phong specular (`_SpecStrength = 0.25`, `_SpecPower = 32.0`) masked by `mainLightMask`.
4. **`Assets/Shaders/VoxelChunk.shader` (`Universal Render Pipeline/Voxel/Chunk`, target 3.0, legacy):** Unpacked `TEXCOORD1` (`lightInfo`), dynamic `_Cutoff` clip (`if (_Cutoff > 0.001)`), identical lighting math to `VoxelChunkPacked`.
5. **`Assets/Shaders/VoxelWater.shader` (`Universal Render Pipeline/Voxel/Water`, target 3.0, legacy):** Unpacked counterpart to `VoxelWaterPacked`.

### 4.7 Micro-Voxel Micro-AO, Selective Per-Palette Emission & Dynamic Entity Lighting
- **`MicroVoxelModelAsset` (`Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelModelAsset.cs`):** Stores `enableMicroAO` (`true`), `palette` (`List<Color32>`, index `0` = empty), and parallel `paletteEmissive` (`List<bool>`, `IsColorEmissive`, `HasAnyEmissivePaletteColors`, `SetColorEmissive`).
- **`MicroVoxelMeshCompiler` (`Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelMeshCompiler.cs`):**
  - Uses `FaceShades = {1.00, 0.84, 0.88, 0.86, 0.78, 0.80}` and softer `MicroAoCurve = {0.72, 0.82, 0.91, 1.00}` so 1/16th crevices do not over-darken.
  - Checks `hasAnyEmissivePalette = HasAnyEmissive(paletteEmissive, palette.Count)` → `HasSelectiveEmissiveFaces`.
  - Non-emissive faces compute `ComputeCornerAO` against the model's own micro-voxel grid; emissive faces force `ao = 3`. `CellsCanMerge` prevents merging emissive and non-emissive faces.
  - `EmitQuad` packs `LightUVs` (`TEXCOORD1`): `(1, 1, 1, 2.0f)` if `cell.IsEmissive`, else `(0, 0, 0, FaceShades[face] * MicroAoCurve[ao])`. Applies quad diagonal flip when `ao0 + ao2 < ao1 + ao3`.
- **`MicroVoxelWorldBlockCache` (`Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelWorldBlockCache.cs`):**
  - `MicroVoxelBlockTemplate` stores `VisualData`, `IsEmissive` (from `VoxelBlockType.isEmissive`), and `HasSelectiveEmissive` (`compiled.Parts[0].HasSelectiveEmissiveFaces`).
  - `BuildSubchunkCustomGeometry` samples block light whenever `hasBlockLight && (!tpl.IsEmissive || tpl.HasSelectiveEmissive)` — so selective-emissive blocks (e.g., `Backrooms_DeskLamp` #73, `Backrooms_RetroPC` #72, `Backrooms_ExitSign` #67) still receive surrounding block light on their non-emissive housing faces.
  - `SampleBlockLightRGB` reads `paddedLightR/G/B` at `(px, py, pz)` and falls back to the per-channel `max` of its 6 cardinal neighbors in the `18×18×18` padded arrays if `(r | g | b) == 0`.
  - `StampVisualTemplate` checks `vertSelfLit = wholeBlockEmissive || (selectiveEmissive && srcAlpha > 1.5f)`: keeps `(1, 1, 1, 2.0f)` for self-lit vertices and writes `(lr, lg, lb, srcAlpha)` for shaded vertices.
- **`MicroVoxelEntityLightSampler` (`Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelEntityLightSampler.cs`):**
  - Attached to every exported `MultiPartEntity` prefab (`sampleOffset = (0, 0.5, 0)`, `periodicRefreshSeconds = 0.35f`, `moveThreshold = 0.25f`, `blendSpeed = 8f`).
  - In `LateUpdate()`, re-samples `VoxelWorldManager.Instance.SampleBlockLightAt(transform.position + sampleOffset)` on displacement `>= 0.25m` or every `0.35s`, lerps `_currentLight` toward `_targetLight` at `Time.deltaTime * blendSpeed` (skipping writes when Manhattan delta `<= 0.002f`), and pushes `Vector4(r, g, b, 1f)` to all child `MeshRenderer`s via `MaterialPropertyBlock` property `_EntityBlockLight`.

### 4.8 Environment & Backrooms Atmosphere Lighting
- **`DimensionEnvironmentProfile` (`Assets/Scripts/Dimensions/DimensionEnvironmentProfile.cs`):**
  - `EvaluateTemperatureTint(float temperature)`: for `>= 0`, `Lerp(white, (1.12, 0.96, 0.68), clamp01(t))`; for `< 0`, `Lerp(white, (0.78, 0.96, 1.16), clamp01(-t))`.
- **`DimensionEnvironmentController` (`Assets/Scripts/Dimensions/DimensionEnvironmentController.cs`):**
  - Computes `tint = EvaluateTemperatureTint(Clamp(profile.colorTemperature + _zoneTempOffset, -1f, 1f))`, `effAmbient = profile.ambientLightColor * profile.ambientMultiplier * tint`, `effFog = profile.fogColor * tint`.
  - `ApplyInstant` sets `AmbientMode.Flat`, `RenderSettings.ambientLight`, `RenderSettings.skybox`, global uniforms (`_VoxelDisableMainLight`, `_VoxelBlockLightIntensity`, `_VoxelLightTint`), scene `Directional` lights + `RenderSettings.sun`, auto-fitted linear fog (`viewDistanceInChunks * chunkWidth`: enclosed `fogStart <= 0.25 * maxViewDist`, open `>= 0.58 * maxViewDist`), and `SyncCameraBackground()` (solid fog clear color when `skyboxMaterial == null`, `farClipPlane = Clamp(maxViewDist + 64f, 128f, 1200f)`).
  - `ApplyEnvironment(profile, immediate)` runs `ConfigureFlicker(profile)` **before** `ApplyInstant`/`BlendEnvironmentCoroutine(1.2f)` so disabling an outgoing dimension's flicker restores its baseline cleanly.
- **`BackroomsLightingFlicker` (`Assets/Scripts/Dimensions/Backrooms/BackroomsLightingFlicker.cs`):**
  - `FlickerLoop` waits `Random.Range(minInterval, maxInterval)`, then runs 1–3 pulses of `0.04–0.09s` dip (`ApplyDim(drop)`: dims `RenderSettings.ambientLight = baseColor * drop` and sets `_VoxelBlockLightDim = clamp01(1f - drop) * 0.65f`) and `0.03–0.08s` restore (`RestoreBaseLighting`: restores `ambientLight` and resets `_VoxelBlockLightDim = 0f`, also called in `OnDisable`).
- **`BackroomsZoneAtmosphere` (`Assets/Scripts/Dimensions/Backrooms/BackroomsZoneAtmosphere.cs`):**
  - Auto-added by `DimensionEnvironmentController.Awake()`. Polls `BackroomsGenerator.GetZoneAt(wx, wz, wm.Seed)` every `0.35s` unscaled time, smoothly moves (`blendSpeed = 2.0f`) toward `zone.temperatureOffset` and `zone.humVolumeMultiplier`, and applies them via `SetZoneAtmosphereModulation`.

| Field | `Env_Overworld.asset` | `Env_Backrooms_L0.asset` |
|---|---|---|
| `enableFog` / `fogMode` | `true` / `ExponentialSquared (3)` | `true` / `Linear (1)` |
| `fogColor` / `fogDensity` | `(0.486, 0.694, 0.812, 1)` / `0.004` | `(0.34, 0.31, 0.20, 1)` / `0.032` |
| `linearFogStart..End` | `0..300` | `8..56` |
| `autoFitFogToViewDistance` / `fraction` | `true` / `0.96` | `true` / `0.72` |
| `skyboxMaterial` / `matchCameraBackgroundToFog` | Assigned / `false` | `null` / `true` |
| `ambientLightColor` / `ambientMultiplier` | `(0.94, 0.90, 0.85, 1)` / `1` | `(0.20, 0.18, 0.12, 1)` / `1` |
| `enableDirectionalLight` | `true` (`_VoxelDisableMainLight = 0`) | `false` (`_VoxelDisableMainLight = 1`) |
| `directionalLightColor` / `intensity` | `(1, 0.98, 0.92, 1)` / `1.0` | `(0.9, 0.85, 0.6, 1)` / `0.02` |
| `voxelLightIntensity` / `colorTemperature` | `1.0` / `0.0` (neutral) | `1.2` / `0.15` (warm yellow-amber) |
| `enableLightFlicker` | `false` | `true` (`interval=(4, 15)`, `brightness=0.62` → dip `_VoxelBlockLightDim = 0.247`) |
| `useProcedural60HzHum` / `volume` | `false` / `0.5` | `true` / `0.45` |

---

## 5. Deep Dive: Player Controller, Movement Physics, Camera, Raycasting & Dimension Travel

### 5.1 Rigidbody, CapsuleCollider & Physics Material (`PlayerController.cs` & `Player.prefab`)
- **`Assets/Physics Material/Zero Friction.physicMaterial`:** `dynamicFriction = 0`, `staticFriction = 0`, `bounciness = 0`, `frictionCombine = Minimum`, `bounceCombine = Minimum` (prevents wall-sticking against voxel surfaces).
- **`Rigidbody` (`PlayerController.Awake()` overrides `Player.prefab` YAML):**
  - `mass = 1`, `linearDamping = 0`, `angularDamping = 0.05`, `isKinematic = false`.
  - `Awake()` forces `freezeRotation = true`, `useGravity = false`, `interpolation = RigidbodyInterpolation.Interpolate`, `collisionDetectionMode = CollisionDetectionMode.Continuous`.
- **`CapsuleCollider`:** `height = 1.8f`, `radius = 0.3f`, `center = (0, 0.9, 0)`, `direction = 1` (Y-axis), `isTrigger = false`, `material = Zero Friction.physicMaterial`. Root `Player` is on `Layer 0 (Default)`, `Tag: Untagged`.

| Tunable Field | `PlayerController.cs` Default | `Player.prefab` Override |
|---|---|---|
| `walkSpeed` / `sprintSpeed` | `4.3f` / `5.6f` | `4.3` / **`7.5`** |
| `jumpHeight` | `1.2f` | **`1.3`** |
| `gravity` | `-28f` | **`-40`** |
| `fallGravityMultiplier` | `2f` | **`0.7`** *(reduces downward accel on `Player.prefab` from `-40` to `-28`)* |
| `maxFallSpeed` | `40f` | `40` |
| `mouseSensitivity` / `maxPitch` | `0.15f` / `89f` | **`5`** / `89` |
| `groundLayers` | `0` | **`2176`** (`1<<7 \| 1<<11` = Layer 7 `Ground` + Layer 11 `Chunk`) |
| `groundCheckRadius` / `groundCheckOffset` | `0.25f` / `0.06f` | `0.25` / `0.06` |
| `waterMoveSpeedMultiplier` / `swimUpSpeed` / `waterExitJumpSpeed` | `0.65f` / `4.2f` / `6.2f` | *(script defaults)* |
| `waterGravity` / `waterMaxSinkSpeed` | `-6.5f` / `-2.2f` | *(script defaults)* |
| `isFlying` / `flySpeed` / `flySprintMultiplier` / `cameraRelativeFly` / `noClip` | `false` / `16f` / `2f` / `false` / `false` | *(script defaults)* |

### 5.2 Ground Check, Walk/Sprint, Jump, Water Swimming & Creative Flight
- **Ground Detection (`HandleGroundCheck` in `Update`):**
  - Sphere center `checkPos = transform.position + _col.center + Vector3.down * (_col.height * 0.5f - _col.radius + groundCheckOffset)` → `y + 0.24f` (bottom at `y - 0.01f`).
  - Query: `Physics.CheckSphere(checkPos, groundCheckRadius, groundLayers, QueryTriggerInteraction.Ignore)`.
- **Locomotion, Jump & Gravity (`FixedUpdate`):**
  - When `GameState.IsAnyUIOpen` is true, `Update` skips gameplay input, `HandleMovement` zeroes horizontal velocity, and `HandleFlyingMovement` zeroes `linearVelocity`.
  - Sprint requires `LeftShift && v > 0f`. Grounded sets horizontal `linearVelocity` directly and stores `_takeoffSpeed = speed`.
  - Jump (`Input.GetButtonDown("Jump") && _isGrounded && !_inWater`): `jumpVelocity = Mathf.Sqrt(2f * Mathf.Abs(gravity) * jumpHeight)` (`≈ 10.198 u/s` on `Player.prefab`).
  - Airborne: `AddForce((targetVelocity - currentH) * 0.08f, ForceMode.VelocityChange)` capped to `_takeoffSpeed`.
  - Gravity (`HandleGravity`): Grounded & `vel.y <= 0` pins `vel.y = -2f` to prevent slope bounce; airborne applies `(vel.y < 0f) ? gravity * fallGravityMultiplier : gravity` via `ForceMode.Acceleration`, clamped at `-maxFallSpeed`.
- **Water Buoyancy & Swimming (`HandleWaterCheck` + `HandleMovement`):**
  - Samples `VoxelWorldManager.Instance.GetBlockAt(FloorToInt(x), wy, FloorToInt(z))` at 3 offsets: feet (`+0.15f`), waist (`+0.85f`), head (`+1.50f`). `IsWaterVoxel`: `id != 0 && def != null && def.isTransparent && !def.isSolid`.
  - On entry (`!_inWater -> nowInWater`), if `vel.y < -3f`, dampens `vel.y *= 0.45f`.
  - Horizontal drag: `speed *= waterMoveSpeedMultiplier` (`0.65f`), lerped at `10f * Time.fixedDeltaTime`.
  - Holding `Space` (`_swimUpHeld`): moves `vel.y` toward `(!_headInWater ? waterExitJumpSpeed : swimUpSpeed)` at `32f * Time.fixedDeltaTime`. Releasing `Space` sinks under `waterGravity (-6.5f)` clamped to `waterMaxSinkSpeed (-2.2f)` (grounded pin `-0.5f`).
- **Creative Flight & No-Clip:**
  - Toggle via double-tap `Space` (`DoubleTapTimeThreshold = 0.28f`, blocked when `_inWater && !isFlying`) or `DevFlightTabView` (`SetFlying(bool)`).
  - Vertical: `Space` (`+1`), `LeftControl` or `C` (`-1`). Sprint (`LeftShift`) multiplies `flySpeed` (`16f`) by `flySprintMultiplier` (`2f`). `cameraRelativeFly` toggles planar yaw vs 3D camera-basis flight.
  - `DevFlightTabView` exposes slider `1..80 m/s`, sprint presets `{1.5, 2.0, 3.0, 4.0}`, No-Clip toggle, and Planar/Camera 3D toggle (scroll wheel remains bound to hotbar cycling in `GameInputManager`).
  - No-Clip sets `_col.enabled = !(isFlying && noClip)` and fires `OnNoClipChanged`. `Teleport(Vector3)` sets both `transform.position` and `_rb.position` and zeroes `linearVelocity` & `angularVelocity`.

### 5.3 Camera Hierarchy & First-Person Mouse-Look
- **Hierarchy (`Player.prefab`):** `Player` (root, never rotates) → `CameraHolder` (`localPosition = (0, 1.6, 0)`, assigned to `PlayerController.cameraTransform`) → `MainCamera` (`localPosition = (0, 0, 0)`, FOV `60`, near `0.3`, far `1000`, `AudioListener`, `UniversalAdditionalCameraData`).
- **Mouse-Look (`HandleMouseLook`):** Runs only when `Cursor.lockState == CursorLockMode.Locked`; accumulates `_yaw += mouseX` and `_pitch = Clamp(_pitch - mouseY, -maxPitch, maxPitch)` (`±89°`); assigns world-space `cameraTransform.rotation = Quaternion.Euler(_pitch, _yaw, 0f)`.
- **Cursor Locking (`HandleCursorToggle`):** `Escape` unlocks (unless `UIManager.LastEscapeConsumedFrame == Time.frameCount`); LMB locks when `!GameState.IsAnyUIOpen` and pointer is not over UI.

### 5.4 Single-Raycast & Dual Placement Pipeline
- **`WorldRaycaster` (`Assets/Scripts/VoxelWorldSystem/WorldRaycaster.cs`):** Fires one `Physics.Raycast` per frame (`maxDistance = 5f`, `HitBias = 0.2f`), nudged forward `0.35m` along `LastRay.direction` to clear the player's `0.3m` capsule. Uses `RaycastAll` fallback if the first hit shares `playerCamera.transform.root`. Exposes `HasHit`, `Point`, `Normal`, `Collider`, `AdjustedPoint`, and `HoveredEntity`.
- **`VoxelBlockPlacer` (`Assets/Scripts/VoxelWorldSystem/VoxelBlockPlacer.cs`):**
  - `PlaceBlock`: Uses `MicroHitEpsilon = 0.005f` to locate `hitBlockPos`, steps `Point + Normal * HitBias`, applies an inset-face guard (`hitBlockPos + DominantCardinalNormal(normal)`) if `blockPos == hitBlockPos` (essential for thin micro-voxel slabs), checks `IsSolidBlock` & `gridSystem.IsCellOccupied`, resolves 4-way Y-rotation via `MicroVoxelWorldBlockCache.ForwardToCardinalRotY`, and routes multi-block templates through atomic 2-pass `TryPlaceMultiBlock`.
  - `RemoveBlock`: 3-stage depth probe (`0.005f` → `0.2f` → `0.3f`), enforces `IsBlockBreakable` (`dimension.allowBlockBreaking && !def.isUnbreakable`), and clears multi-block siblings via `TryRemoveMultiBlock`.
- **`SimpleObjectPlacer` (`Assets/Scripts/Placement/SimpleObjectPlacer.cs`):** Spawns `ItemData.itemPrefab` at bottom-center `(center.x, center.y - cellSize/2f, center.z)`, enforces both `gridSystem.IsCellOccupied` and `VoxelWorldManager.Instance.IsSolidBlock`, and registers `PlacedItem` in `GridSystem`.
- **`GameInputManager` (`Assets/Scripts/Core/GameInputManager.cs`):** Routes `1..0` + mouse wheel to hotbar, LMB to `RemoveBlock()`, and RMB to `TryInteract()` (when empty-handed) → `PlaceBlock(0)` → `SimpleObjectPlacer.PlaceObjectInCell()` (`isEntity`) or `VoxelBlockPlacer.PlaceBlock(voxelBlockId)`.

### 5.5 1×1×1 Terrain vs. Custom Micro-Voxel & Entity Colliders
- **Distance-Gated Physics Bubble (`VoxelWorldManager.IsInPhysicsBubble`):** Cooks colliders only within Chebyshev radius `physicsCollisionRadiusInChunks` (`3`, i.e., `7×7` chunks) of the player and radius `1` (`3×3` chunks) of active `VoxelGridMotor` robots. LOD1/LOD2 rings never build colliders (`BuildCollider = false`).
- **Merged Terrain + Custom Micro-Voxel Subchunk Colliders:**
  1. `BurstBinaryGreedyMeshJob` emits greedy-merged quads for 1×1×1 solid blocks into `slot.OutColVertices` / `OutColIndices` (skipping `FLAG_CUSTOM_MESH` blocks and setting `HasCustomBlocks`).
  2. When `HasCustomBlocks != 0`, `MicroVoxelWorldBlockCache.BuildSubchunkCustomGeometry` iterates custom blocks and calls `StampColliderTemplateNative`, appending rotated 3D greedy box triangles (`MicroVoxelColliderGenerator.GenerateCombinedBoxes` in `[0,1]³`) **directly into the same `slot.OutColVertices` / `OutColIndices` buffers**.
  3. `VoxelMeshDataUploader.PopulateColliderMeshData` uploads the combined mesh; `ScheduleColliderBake` runs `BakeColliderJob` (`Physics.BakeMesh(..., FastCookingOptions)`); pooled `GameObject("SubchunkCollider")` objects on `_chunkLayer` carry `MeshCollider` + `VoxelTerrainCollider`.
- **Contrast — Entity Colliders:**
  - `MicroVoxelEntityExporter` builds per-part compound `BoxCollider`s in `PartPivotLocal` space on child GameObjects (never `MeshCollider`), so colliders move with `MicroVoxelPartRig` hinges.
  - `Robot_A.prefab` uses a single `BoxCollider` (`size = (0.85, 0.95, 0.85)`, `center = (0, 0.5, 0)`, `Zero Friction`) + `Rigidbody` + `VoxelGridMotor`.

### 5.6 World Bootstrapping, `VoidKillPlane` & Dimension Travel
- **`WorldBootstrapper`:** Shows loading screen → blocking `GetSpawnPosition` → async `BeginAreaLoad(radius = 2)` → polls `IsAreaReady(..., requireCollider: true)` → spawns `Player.prefab`, attaches player & camera, hides loading screen.
- **Spawn Safety:**
  - `BackroomsGenerator.TryGetArrivalPoint` returns a guaranteed carved arrival chamber (`position = (3.5, 2.0, 3.5)`, `returnAnchorPosition = (1.06, 2.0, 3.5)`, `returnAnchorYaw = 90f`).
  - `VoxelWorldManager.GetSpawnPosition` uses `TryFindEnclosedSpawn` (Chebyshev spiral `r = 0..16`, `minSpawnClearance >= 3` air cells, avoiding the ceiling plenum) when `isEnclosed == true`, or top-solid scan otherwise.
- **`VoidKillPlane` (`Assets/Scripts/VoxelWorldSystem/VoidKillPlane.cs`):**
  - Triggers when `transform.position.y < settings.minHeight - depthBelowMin` (`depthBelowMin = 5`, e.g., Overworld `-69`, Backrooms `-9`).
  - If `noclipToBackroomsOnVoidFall` (default `true`) and currently in `"overworld"`, triggers `DimensionManager.Instance.SwitchDimension("backrooms_level0")`; otherwise teleports to `TryGetArrivalPoint` or `GetSpawnPosition(safeColumn)`.
  - *Note:* `VoidKillPlane` is **not** attached to `Assets/Prefabs/Player.prefab` by default and must be added to the player instance/prefab to be active.
- **`DimensionManager` & `WallRiftPortal` (`DimensionManager.cs`, `WallRiftPortal.cs`):**
  - `ArrivalGraceSeconds = 2.5f` (`IsInArrivalGrace => Time.time < _arrivalGraceUntil`), preventing immediate re-triggering of `WallRiftPortal` (`BoxCollider` trigger `0.8 × 3.0 × 0.8` at `(0, 1.5, 0)`).
  - `SwitchDimensionRoutine`:
    1. Saves outgoing player position into `_savedDimensionPositions[CurrentDimensionId]` (unless `y < minHeight` void fall, where it saves surface spawn, or `IsNearActivePortal(currentPos, 3.5f)`, where it removes the saved key so re-entry doesn't spawn inside the rift). Updates `LastOverworldBasePosition` when leaving `"overworld"`.
    2. Exports chunk data into `_dimensionCaches[CurrentDimensionId]` (`ExportChunkDataCache`), clears renderers/entities/colliders, swaps `DimensionProfile`, applies `DimensionSeed.Derive(baseSeed, dimensionId, seedSalt)`, imports incoming `_dimensionCaches[targetId]`.
    3. Resolves arrival position priority: `explicitTargetPos` → `_savedDimensionPositions[targetId]` → `TryGetArrivalPoint` → `GetSpawnPosition(defaultSpawnColumn)`.
    4. Pre-loads `preLoadRadius = 2` (10s timeout), teleports player, attaches to `VoxelWorldManager`, spawns `WallRiftPortal` at `returnAnchorPosition` if `spawnReturnPortal == true`, hides loading screen, and starts the `2.5s` arrival grace window.

---

## 6. Deep Dive: AI-Friendly Declarative Micro-Voxel Authoring, Phase 3 Runtime & World-Gen Binder

### 6.1 Editor Tooling (`Assets/Editor/MicroVoxel/` & `Authoring/`)
- **`MicroVoxelModelerWindow.cs` & `MicroVoxelViewportRenderer.cs`:** Interactive Blockbench-style 3D sculptor/painter/rigger (`[OnOpenAsset(1)]` for `MicroVoxelModelAsset`), 9 tools (`VoxelAdd`, `VoxelCarve`, `BoxAdd`, `BoxCarve`, `PaintBrush`, `BucketFill`, `Eyedropper`, `PivotGizmo`, `AssignPartBox`), X/Y/Z mirror, live hinge preview, and dual Block/Entity export.
- **`MicroVoxelBlockExporter.cs`:** Exports `StaticVoxelBlock` in `VertexColors` mode (`BlockCornerZeroToOne`) so all custom blocks share one BRG material. Allocates free IDs starting at **`CustomBlockIdStart = 64`** (`[64..254]` before `[1..63]`), forces `isSolid = true` & `isTransparent = false`, generates `MicroVoxelColliderGenerator.GenerateCombinedBoxes`, writes `<Name>_BlockMesh.asset`, renders 128×128 icon (auto-switching to `MicroVoxelSoftwareThumbnailer` in `-batchmode`/`-nographics`), registers `VoxelBlockType` in `BlockRegistry.asset`, creates `ItemData` (`id = "mv_block_<lower>"`, `isEntity = false`), optionally registers in `DevMenuItemPalette.asset`, and calls `VoxelWorldManager.Instance.RefreshCustomBlockCache()` if playing.
- **`MicroVoxelEntityExporter.cs`:** Exports `MultiPartEntity` prefabs (`Assets/Prefabs/Items/<Name>.prefab`) in `PartPivotLocal` space aligned to `(0.5, 0, 0.5)`, bakes optional point-filtered PNG atlas (`<Name>_Atlas.png`), attaches `PlacedItem`, **`MicroVoxelEntityLightSampler`**, per-part compound `BoxCollider`s, and optional `MicroVoxelPartRig` + `ScriptRunner` + `RobotInteraction`, plus `ItemData` (`id = "mv_entity_<lower>"`, `isEntity = true`).

Inside `Assets/Editor/MicroVoxel/Authoring/` (namespace `MicroVoxelAuthoring` except `MicroVoxelSoftwareThumbnailer`, `MicroVoxelBatchCLI`, `MicroVoxelAuthoringVerifier`):
1. **`MiniJson.cs`:** Zero-dependency strict RFC-8259 parser/serializer rejecting duplicate keys with `line:col` errors and providing `JsonObjectReader.ValidateNoUnknownKeys()` JSONPath diagnostics.
2. **`MicroVoxelMultiGrid.cs`:** Unified multi-cell grid (`SizeX = GridSize.x * Resolution`, `[1..4]` per axis, max 16 cells). Supports `FillBox`, `FillFrame`, `FillCylinder`, `FillEllipsoid`, `FillWedge`, `DrawLine`, `SetVoxelWithMirror`, `PaintBoxFace`, `DitherColorInBox`, `Hollow`, `FillInteriorCavities`, `Nudge`, `ReplaceColor`, `SliceToPart(cx, cy, cz)`, and 3D Amanatides–Woo `Raycast`.
3. **`MicroVoxelRecipeCompiler.cs`:** Validates `.mvrecipe.json`, resolves parent-child hierarchy & semantic pivots (`bottomCenter`, `center`, `topCenter`, `backHinge`, `frontHinge`, `leftHinge`, `rightHinge`, `origin`, or `[x,y,z]`), runs geometry lint (0 solid voxels = error; floating `occMin.y > 0` without `allowFloating: true` = warning), and executes CSG ops (`box`, `carveBox`, `frame`, `carveFrame`, `cylinder`, `carveCylinder`, `ellipsoid`, `carveEllipsoid`, `sphere`, `carveSphere`, `wedge`, `carveWedge`, `line`, `carveLine`, `voxel`/`voxels`, `paintFace`, `dither`, `repeat` up to 64, `hollow`, `fillCavities`, `nudge`, `replaceColor`, plus single-cell `rotate90` & `preset`).
   - **Multi-Cell Auto-Slicer (`CompileMultiCellStaticBlock`):** When `gridSize != [1,1,1]`, slices occupied cells into `<Name>_x<cx>_y<cy>_z<cz>.asset` sub-blocks, builds `MicroVoxelMultiBlockTemplate` (`<Name>_MultiBlock.asset`), builds `VoxelStructureTemplate` (`Structures/<Name>_Structure.asset`, `ReplaceAirOnly`), and emits ONE unified 128×128 icon, ONE 768×192 QA sheet, ONE `ItemData` pointing to the primary anchor `blockId`, and ONE `DevMenuItemPalette` entry.
4. **`MicroVoxelSoftwareThumbnailer.cs`:** Pure-CPU orthographic DDA raycaster rendering 128×128 icons and 768×192 4-panel QA sheets (`ISO | FRONT +Z | RIGHT +X | TOP +Y`, `[0..1]³` wireframe, RGB axes, micro-AO, selective emissive `1.08f`, 3×5 bitmap font), plus multi-cell variants with amber slice-seam overlays.
5. **`MicroVoxelRecipeIndex.cs`:** Stores SHA-256 recipe & model content hashes in `Library/MicroVoxelRecipeIndex.json` for incremental skipping (`skipped_unchanged`) and human-edit protection (`overwritePolicy: "ifUnmodified"` → `skipped_human_modified`).
6. **`MicroVoxelBatchPipeline.cs` (+ `MicroVoxelRecipePostprocessor`):** Builds packs first, runs `worldGen` bindings, builds standalone recipes, executes one batched `AssetDatabase.SaveAssets()`, writes `Logs/MicroVoxel/mv_build_report.json`, and watches `.mvrecipe.json`/`.mvpack.json` imports via `MicroVoxelRecipePostprocessor : AssetPostprocessor` (`EditorPrefs` key `GridBasedSandbox.MicroVoxel.AutoCompileRecipes`).
7. **`MicroVoxelBatchCLI.cs`:** Headless entry point `-executeMethod MicroVoxelBatchCLI.Run` (`-mvInput`, `-mvReport`, `-mvPreviewDir`, `-mvForce`, `-mvIncremental`, `-mvNoQaSheets`, `-mvVerifyBackrooms`).
8. **`MicroVoxelWorldGenBinder.cs`:** Idempotently applies 5 `$.worldGen` sections (`backroomsZoneProps`, `backroomsFeatureRooms`, `overworldStructures`, `backroomsZoneEntities`, `overworldBiomeEntities`) tagging managed rules with `managedTag = "pack:<packId>"` so re-runs never duplicate rules or clobber hand-authored entries.
9. **`MicroVoxelAuthoringVerifier.cs`:** 9-test end-to-end verification suite covering URP shaders, strict JSON validation, CSG primitives, end-to-end recipes + human-edit round-trip, world-gen rotation & scatter, Phase 3 parity, multi-cell auto-slicer + atomic `TryPlaceMultiBlock`/`TryRemoveMultiBlock`, selective emission + `SampleBlockLightFromChunks` + `MicroVoxelEntityLightSampler`, and `ChunkEntitySpawner` lifecycle/suppression.
10. **`Assets/Editor/BackroomsOfficeAudit.cs`:** 5-seed (`12345, 22222, 555123, 77777, 98765`) audit of `Zone_OfficeCubicles` & `Zone_StandardLobby` verifying zero broken 2m desks/boards, zero floating clutter, all 4 suite density tiers, all 4 desk rotations, and writing `Logs/MicroVoxel/previews/Backrooms_OfficeCubicles_LayoutMap.png` + `Logs/MicroVoxel/backrooms_office_audit.txt`.

#### Editor Menu & CLI Entry Points
| Menu Path / CLI Flag | Target |
|---|---|
| `GridBasedSandbox/Micro-Voxel Block Modeler` | `MicroVoxelModelerWindow` |
| `GridBasedSandbox/Micro-Voxel/Auto-Compile Recipes` | `MicroVoxelBatchPipeline.ToggleAutoCompileMenu` |
| `GridBasedSandbox/Micro-Voxel/Rebuild Changed Recipes` | `MicroVoxelBatchPipeline.RebuildChangedRecipesMenu` |
| `GridBasedSandbox/Micro-Voxel/Rebuild All Recipes (Force)` | `MicroVoxelBatchPipeline.RebuildAllRecipesForceMenu` |
| `GridBasedSandbox/Micro-Voxel/Open Last Build Report` | `MicroVoxelBatchPipeline.OpenBuildReportMenu` |
| `GridBasedSandbox/Micro-Voxel/Run Authoring Verification Suite` | `MicroVoxelAuthoringVerifier.RunFromMenu` |
| `GridBasedSandbox/Backrooms/Audit Office Cubicle Layout & Spawns` | `BackroomsOfficeAudit.RunFromMenu` |
| `-executeMethod MicroVoxelBatchCLI.Run` | `MicroVoxelBatchCLI.Run` |
| `-executeMethod MicroVoxelAuthoringVerifier.RunHeadless` | `MicroVoxelAuthoringVerifier.RunHeadless` |
| `-executeMethod BackroomsOfficeAudit.RunHeadless` | `BackroomsOfficeAudit.RunHeadless` |

### 6.2 `.mvrecipe.json` & `.mvpack.json` Schema + Recipe Inventory (22 Files)
- **`.mvrecipe.json` Keys:** Required: `assetName`, `parts` (`name`, `parent`, `visible`, `pivot`, `ops`), `palette` (`"key": "#RRGGBB"` or `{ "color": "#RRGGBB", "emissive": true }`, unless `useDefaultPalette: true`). Optional: `schemaVersion`, `displayName`, `resolution` (`8|16|32`), `gridSize` (`[1..4]` per axis, ≤16 cells, `StaticVoxelBlock` only), `anchorCell`, `outputMode`, `textureMode`, `enableMicroAO`, `allowFloating`, `overwritePolicy`, `notes`, `block` (`preferredBlockId`, `supports4WayRotation`, `isUnbreakable`, `isEmissive`, `lightEmission`, `lightColor`, `devMenu`), `entity` (`attachScriptableRig`, `deviceType`, `variableName`, `devMenu`).
- **`.mvpack.json` Keys:** `schemaVersion`, `packId`, `notes`, `recipes`, `worldGen`.
- **Packs (2) in `Assets/Data/MicroVoxelRecipes/`:**
  - `backrooms_starter_props.mvpack.json` — 5 starter props (`OfficeChair`, `FilingCabinet`, `WaterCooler`, `ExitSign`, `CardboardBox`) bound across 6 Backrooms zones.
  - `backrooms_office_suite.mvpack.json` — 15 office suite props (`CubicleDivider`, `OfficeDesk`, `RetroPC`, `DeskLamp`, `PaperStackAndTray`, `PottedOfficePlant`, `ChalkboardNotes`, `ChalkboardFrantic`, `CorkboardPostIts`, `WallPostIts`, `ScatteredPapers`, `SinglePaperSheet`, `TwoLoosePapers`, `CrumpledPapers`, `DroppedBinderStack`) bound across `Zone_OfficeCubicles`, `Zone_StandardLobby`, `Zone_DecayedWing`, `Zone_OpenMegaHalls`.
- **Recipes (20 — all `StaticVoxelBlock`, res 16, `VertexColors`):**
  - Multi-cell `[2, 1, 1]` (4): `Backrooms_OfficeDesk`, `Backrooms_ChalkboardNotes` (`allowFloating: true`), `Backrooms_ChalkboardFrantic`, `Backrooms_CorkboardPostIts`.
  - Single-cell `[1, 1, 1]` (16): `Backrooms_CardboardBox`, `Backrooms_CrumpledPapers`, `Backrooms_CubicleDivider`, `Backrooms_DeskLamp` (`lightEmission: 7`, selective emissive `bulb_warm` & `shade_glow`), `Backrooms_DroppedBinderStack`, `Backrooms_ExitSign` (`lightEmission: 10`), `Backrooms_FilingCabinet`, `Backrooms_OfficeChair`, `Backrooms_PaperStackAndTray`, `Backrooms_PottedOfficePlant`, `Backrooms_RetroPC` (`lightEmission: 5`), `Backrooms_ScatteredPapers`, `Backrooms_SinglePaperSheet`, `Backrooms_TwoLoosePapers`, `Backrooms_WallPostIts`, `Backrooms_WaterCooler`.

### 6.3 Phase 3 Runtime Systems & Backrooms Furnishing
- **`MicroVoxelMultiBlockTemplate` (`Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelMultiBlockTemplate.cs`):** Stores `assemblyName`, `gridSize`, `anchorOffset`, `supports4WayRotation`, `List<MultiBlockCellEntry> cells`, `linkedStructureTemplate`, `linkedItemData`. Provides thread-safe `BakeCells()`, `MaxHorizontalReach()`, and `RotateCellOffsetY(offset, rotY)` (`1→(z,y,-x)`, `2→(-x,y,-z)`, `3→(-z,y,x)`).
- **`ProceduralEntitySpawnRule` & `ChunkEntitySpawner` (`Assets/Scripts/VoxelWorldSystem/MicroVoxel/`):**
  - `ProceduralEntitySpawnRule` (`AgainstWall`, `WallCorner`, `OpenFloor`, `CeilingHang`, `Surface`) attaches to `BackroomsZoneProfile.entityRules` and `BiomeDefinition.entityRules`.
  - `ChunkEntitySpawner` (`VoxelWorldManager.EntitySpawner`) hooks into `VoxelWorldManager` chunk activation (`OnChunkActivated`) and unloading (`OnChunkUnloaded`), plus `ClearAll` on dimension switches. Deterministically places `MultiPartEntity` prefabs, initializes `MicroVoxelEntityLightSampler.SetLightImmediate`, registers in `GridSystem`, and records moved (`> 0.2m`) or destroyed entities in `_suppressedCells` so chunk reloads never duplicate or resurrect modified entities.
- **`BackroomsZoneProfile` & `BackroomsFeatureRoom`:** `BackroomsZoneProfile` holds `propRules` (`List<BackroomsPropRule>`) and `entityRules` (`List<ProceduralEntitySpawnRule>`). `BackroomsFeatureRoom.LandmarkBrush` supports both `block` and `multiBlock`, `rotationY`, `isDecorativeProp` (ignored by minimap/BFS wall classification), and `managedTag`.
- **`BackroomsGenerator` & `OfficeCubicleLayout`:** When `_maxMultiBlockPropReach > 0`, `BackroomsGenerator` runs a padded `[-pad .. width+pad)` cross-chunk multi-block prop pass before single-cell props, plus Phase 2 cleanup (`IsPropCompromisedBySpecialRoom`) around carved landmarks. `OfficeCubicleLayout` furnishes `Zone_OfficeCubicles` in 16×16 suites across 4 density tiers (`Empty` 22%, `Minimal` 24%, `Moderate` 32%, `Dense` 22%) × 5 archetypes × 4-way rotation.

---

## 7. Deep Dive: Procedural Textures, Overworld Trees & Remaining Subsystems

### 7.1 Procedural Textures (`Assets/Scripts/VoxelWorldSystem/ProceduralTextures/` & `ProceduralTextureLabWindow.cs`)
- **`ProceduralPixelCanvas.cs`:** Zero-Unity-dependency RGBA8 buffer (`Rgba32`, top-left origin) with `Fill`, `SetPixelWrapped`, `BlendPixel`, `BlitOverCheckerboard`, `UpscaleNearest`, `Tile`, built-in 5×7 bitmap font (`DrawText`), pure C# `EncodePng()` (Zlib `0x78 0x9C` + `DeflateStream` + `Adler32` + IEEE `CRC-32`), and `#if UNITY_5_3_OR_NEWER` `ToTexture2D(bool pointFilter = true)` (flips Y for Unity).
- **`ProceduralTextureNoise.cs`:** Periodic noise primitives (`Hash01`, `SeamlessValueNoise` with cubic smoothstep, `SeamlessFbm`, toroidal 3×3 `SeamlessBlotch`).
- **`IProceduralTileGenerator.cs`:** Defines `IProceduralTileGenerator`, `ProceduralTileCatalog` (23 generators: 9 Overworld Tree + 14 Backrooms), and `ProceduralPreviewBuilder` (`BuildContactSheet`, `BuildTilingVerificationSheet`, `BuildOverworld8x8Atlas`, `BuildBackrooms8x8Atlas`).

#### Canonical 8×8 Atlas Layout (All 23 Generators)
*(Rows `0..1` preserve existing terrain: `(0,0)` Stone, `(1,0)` Dirt, `(2,0)` Grass Top, `(3,0)` Sand, `(0,1)` Water, `(2,1)` Grass Side. Slot `(3,3)` is skipped/pure white as `VoxelBlockType.PlaceholderTile`, and `(7,7)` is pure white.)*

| Generator Class | `Id` | Atlas `(col, row)` | Seamless | Notes |
|---|---|---|---|---|
| `OverworldOakLogSideTileGenerator` | `overworld_oak_log_side` | `(1, 1)` | Yes | 4 vertical bark ridges, staggered plate cracks, crevice moss |
| `OverworldOakLogTopTileGenerator` | `overworld_oak_log_top` | `(3, 1)` | No | Concentric rings (`ringFrequency: 3.1f`), heartwood, radial drying check |
| `OverworldOakLeavesTileGenerator` | `overworld_oak_leaves` | `(4, 0)` | Yes | 3-layer rosettes, cutout pores `16%–22%`, mipmap-safe interior RGB void |
| `OverworldPineLogSideTileGenerator` | `overworld_pine_log_side` | `(5, 0)` | Yes | 4-column scaly conifer bark |
| `OverworldPineLogTopTileGenerator` | `overworld_pine_log_top` | `(6, 0)` | No | Concentric rings (`ringFrequency: 3.6f`) |
| `OverworldPineLeavesTileGenerator` | `overworld_pine_leaves` | `(7, 0)` | Yes | Spiky diamond tufts + needles, cutout pores `13%–18%` |
| `OverworldBirchLogSideTileGenerator` | `overworld_birch_log_side` | `(4, 1)` | Yes | Cream papery bark, 9 charcoal lenticel dashes, dark knot |
| `OverworldBirchLogTopTileGenerator` | `overworld_birch_log_top` | `(5, 1)` | No | Concentric rings (`ringFrequency: 2.9f`) + lenticels |
| `OverworldBirchLeavesTileGenerator` | `overworld_birch_leaves` | `(6, 1)` | Yes | Airy lime/olive clusters, cutout pores `19%–24%` |
| `BackroomsWallpaperTileGenerator` | `backrooms_wallpaper` | `(0, 2)` | Yes | 8px vertical stripes, half-drop 16×16 damask, `x==0` seam, damp mottling |
| `BackroomsDarkWallpaperTileGenerator` | `backrooms_dark_wallpaper` | `(1, 2)` | Yes | Dark brown-ochre damask + vertical water streaks |
| `BackroomsCarpetTileGenerator` | `backrooms_carpet` | `(2, 2)` | Yes | 2×2 boucle cross-hatch weave + 3-octave FBM mottling |
| `BackroomsStainedCarpetTileGenerator` | `backrooms_stained_carpet` | `(3, 2)` | Yes | Base carpet + toroidal `SeamlessBlotch` water stains |
| `BackroomsCeilingTileGenerator` | `backrooms_ceiling` | `(4, 2)` | No | T-bar frame, recessed bevel, mineral-fiber pinholes, edge yellowing |
| `BackroomsFluorescentLightTileGenerator` | `backrooms_light` | `(5, 2)` | No | Housing + dual glowing tubes (`ny=0.34, 0.66`) + louver lines |
| `BackroomsRedLightTileGenerator` | `backrooms_red_light` | `(6, 2)` | No | Dark housing + protective grille bars + dual red tubes |
| `BackroomsMetalPanelTileGenerator` | `backrooms_metal_panel` | `(7, 2)` | No | Beveled steel border, brushed grain, 4 corner rivets |
| `BackroomsPlenumTileGenerator` | `backrooms_plenum` | `(0, 3)` | Yes | Corrugated HVAC duct ribs every 4px |
| `BackroomsConcreteWallTileGenerator` | `backrooms_concrete_wall` | `(1, 3)` | Yes | 3-octave FBM + pits + formwork seams & tie holes |
| `BackroomsIndustrialFloorTileGenerator` | `backrooms_industrial_floor` | `(2, 3)` | Yes | Anti-slip diamond micro-tread + oil stains |
| `BackroomsPoolTileGenerator` | `backrooms_pool_tile` | `(4, 3)` | Yes | 4×4 half-offset ceramic wall tiles |
| `BackroomsPoolFloorTileGenerator` | `backrooms_pool_floor` | `(5, 3)` | Yes | 8×8 mosaic floor tiles + FBM shimmer |
| `BackroomsDrainGrateTileGenerator` | `backrooms_drain_grate` | `(6, 3)` | No | Ceramic collar, metal rim, center crossbeam, parallel slots, 4 screws |

- **Mipmap-Safe Leaf Cutouts (`OverworldTreeTileHelpers.BalanceLeafCutoutPores`):** Breaks up 2×2 voids and 3-in-a-row runs, tunes transparent pore ratio, and writes deep interior foliage RGB into every `A == 0` pixel so mipmaps/bilinear filtering never bleed black/white halos.
- **`ProceduralTextureLabWindow.cs`:** Menu `GridBasedSandbox/Voxel World/Procedural Texture Lab` and `GridBasedSandbox/Backrooms/Procedural Texture Lab`. Previews contact/tiling sheets, exports PNGs to `Assets/Textures/Block Atlas/Previews/`, and bakes uncompressed Point-filtered 8×8 atlases (`Block Atlast.png` 128×128, `BackroomsBlockAtlas.png` 256×256) while upgrading `WorldSettings.asset` `atlasSize = 8`.

### 7.2 Overworld Trees & Structures (`Assets/Scripts/VoxelWorldSystem/Structures/`)
- **Core Contracts:** `ISurfaceSampler` (`TryGetSurface`, `IsAirColumn`, `GetBiome`), `StructureRecipe` (`GenerateData(int seed)`, `MaxExtent`), `VoxelStructureTemplate` / `StructureData` (`Rotate90`, `MirrorX`, `ReplaceMode`).
- **`TreeRecipe.cs` (`CanopyShape`: `0 = Ellipsoid`, `1 = LayeredCone`, `2 = ClusteredBlobs`, `3 = Umbrella`):**
  - 6-stage deterministic `GenerateData(int seed)`: (1) `GenerateRootFlare` (`y = -1/-2` + cardinal/diagonal buttresses), (2) 6-connected tapered leaning trunk (`3→2→1`), (3) 6-connected Manhattan-bridged primary branches + optional sub-twigs (`branchDepth` 1–2), (4) shape-specific canopy + hanging clusters (`StampOrganicDome`, layered evergreen spire/whorls, clustered domes, umbrella plates), (5) log priority (`leaves.ExceptWith(logs)`) + `PruneOrphanLeaves` (6-connected flood check), (6) canonical coordinate sort (`ReplaceAirOnly`).
- **`WorldFeature` & `StructurePlacer`:** `WorldFeature` pre-bakes `16 × 8 = 128` (`PREBAKED_VARIANTS × 4 rot × 2 mirror`) `StructureData` entries on main thread in `BakeVariantCache()`. `StructurePlacer.PlaceFeatures` steps a jittered grid (`cellSize = Clamp(RoundToInt(16 / Sqrt(density)), 4, 64)`), validates cluster noise, `IsBiomeAllowed`, `TryGetSurface`, altitude, `avoidWater` (`surfaceY <= seaLevel`), slope, `IsGroundAllowed`, and `IsAirColumn`, and clips writes to chunk bounds.
- **`OverworldGenerator` Integration:** `Prepare()` collects and alphabetically sorts all features from `BiomeRegistry.Biomes` + `globalFeatures`, calls `BakeVariantCache()`, and caches `_biomeCanopyLeafCache` for LOD1 foliage hints.

| Tree Asset | Shape | Trunk H | Thick / Taper / Lean | Branches (Cnt/Ang/Len/Depth) | Canopy (RX/RY/RZ) | Blocks (Log / Leaf) |
|---|---|---|---|---|---|---|
| `Tree_Oak` | `Ellipsoid` | 5–8 | 1 / 0 / 0.06 | 3 / 42° / 2 / 0 | 3/3/3 | `Log` (#7) / `Leaves` (#8) |
| `Tree_Birch` | `Ellipsoid` | 6–10 | 1 / 0 / 0.05 | 2 / 52° / 2 / 0 | 2/4/2 | `Log_Birch` (#18) / `Leaves_Birch` (#19) |
| `Tree_Spruce` | `LayeredCone` | 8–15 | 1 / 0 / 0.02 | 0 / 25° / 1 / 0 | 3/5/3 | `Log_Pine` (#16) / `Leaves_Pine` (#17) |
| `Tree_Savanna` | `Umbrella` | 5–7 | 1 / 0 / 0.22 | 3 / 48° / 3 / 1 | 4/2/4 | `Log` (#7) / `Leaves` (#8) |
| `Tree_TallFantasy` | `ClusteredBlobs` | 11–17 | 2 / 0.25 / 0.09 | 5 / 38° / 5 / 1 | 4/3/4 | `Log` (#7) / `Leaves` (#8) |
| `TreeRecipe_New` | `Ellipsoid` | 5–8 | 1 / 0 / 0.08 | 3 / 42° / 2 / 0 | 3/3/3 | `Log` (#7) / `Leaves` (#8) |

- **Biome → Tree Spawn Matrix:**
  - `Biome_Plains`: `Feature_OakTrees` (1.2), plus `Feature_SavannaTrees` (0.6, via `allowedBiomes` including Plains).
  - `Biome_Forest`: `Feature_OakTrees` (1.2), `Feature_BirchTrees` (1.8), plus `Feature_SpruceTrees` (1.5, via `allowedBiomes` including Forest).
  - `Biome_Mountains`: `Feature_SpruceTrees` (1.5).
  - `Biome_Dunes`: `Feature_SavannaTrees` (0.6).
  - `Biome_FantasyHighlands`: `Feature_FantasyTrees` (0.8).
  - `Biome_Ocean`: None.
- **`OverworldTreeVerifier.cs` (`GridBasedSandbox/Voxel World/Verify Trees & Cutout Foliage`):** 5-suite verifier testing procedural tree tile determinism & cutout pore/halo rules, 8×8 atlas/block wiring, `BurstBinaryGreedyMeshJob` cutout non-culling (`SolidIndexCount == 36`, `CutoutIndexCount == 180`), 20-seed `TreeRecipe` bounds & 6-connected log integrity, and `DeterminismVerifier` Overworld parity.

### 7.3 Remaining Gameplay, UI & Editor Subsystems
- **`CellVisualizer` (`Assets/Scripts/Grid/CellVisualizer.cs`):** Instantiates `cellUIPrefab` rotated `(90, 0, 0)`, reads `WorldRaycaster.Instance` every frame (no duplicate raycast), snaps `AdjustedPoint` to `GridSystem`, and positions the quad at `(center.x, center.y - cellSize/2f + 0.01f, center.z)` (`Z_FIGHTING_OFFSET = 0.01f`).
- **`VoxelMapController` (`Assets/Scripts/UI/VoxelMapController.cs`):** Non-interactive `UIWindow` (`M` key) running a double-buffered (`_frontBuffer`/`_backBuffer`, `RGBA32`, `FilterMode.Point`) async `Task.Run` renderer (`mapResolution = 96`, `viewRadius = 48`, `minRefreshInterval = 0.15s`). Zoom via `=`/`-` (`[16..160]`, gated by `!GameState.IsAnyUIOpen`). Rotates `playerArrow` by `-yaw`, updates `coordsText` & `zoneText` via zero-GC `StringBuilder`. Overworld renders terrain altitude bands (`Water`, `Sand`, `Grass`, `Stone`); Backrooms calls `BackroomsGenerator.FillMapBuffer` + `BackroomsFeatureRoom.TryEvaluateMapCell` (skips `isDecorativeProp` brushes, evaluates `FullFreeHeight`/`FreeVolume` walls & floors plus North/South T-crossbar access corridors).
- **`BackroomsAudioHum` (`Assets/Scripts/Dimensions/Backrooms/BackroomsAudioHum.cs`):** Pre-synthesizes a seamless 2.0-second mono `AudioClip` at `44100 Hz` (`88,200` samples) via `AudioClip.Create` + `SetData`:
  $$s(t) = 0.55\sin(120\pi t) + 0.28\sin(240\pi t) + 0.12\sin(360\pi t) + 0.05\sin(480\pi t) + 0.03\sin(720\pi t) + 0.04\sin(60\pi t) + 0.015 \cdot U(-1, 1)$$
  Played via a 2D looping `AudioSource` (`spatialBlend = 0`, `priority = 64`), controlled by `SetHumActive` / `SetVolume`.
- **`VoxelDebugHUD` (`Assets/Scripts/UI/VoxelDebugHUD.cs`):** Zero-GC `StringBuilder` F3 telemetry (`refreshInterval = 0.2f`): FPS, frame ms, Dimension, Seed, Active/LOD1/LOD2/Gen/Mesh chunk counts, BRG subchunks/visible/colliders, XYZ, Block + chunk/local coords, Speed, Facing, Overworld Biome/Surface Y or Backrooms Sector/Zone/Breaking, Target Entity or Target Block (`WorldRaycaster` + 8m fallback), and resolution/managed memory. *(Does not currently display block-light RGB levels, micro-voxel sub-grid coordinates, or procedural entity spawn counts.)*
- **`ScriptInjectorTool.cs` (`Tools/Sker/Script Injector`) & `ScriptsBundler.cs` (`Tools/Sker/Script Bundler`):** `ScriptInjectorDynamic` imports external text/code files (19 extensions) into a Unity `DefaultAsset` folder via inbox + recursive folder tree with collision prompts; `ScriptsBundlerWindow` exports a directory tree + concatenated `*.cs` dump to clipboard or `Assets/Tool Exports/ScriptsBundle_*.txt`.

---

## 8. Data Models, Complete `BlockRegistry.asset` ID Table & Persistence Schemas

### 8.1 Core ScriptableObjects & Data Types
| Asset / Type | Path | Purpose & Key Fields |
|---|---|---|
| `VoxelWorldSettings` | `Assets/Scripts/VoxelWorldSystem/VoxelWorldSettings.cs` | `blockRegistry`, `waterBlock`, `stoneBlock`, `seaLevel`, `chunkWidth` (16), `minHeight` (-64), `maxHeight` (192), `viewDistanceInChunks`, `maxChunkBuildsPerFrame`, `meshUploadBudgetMs`, `physicsCollisionRadiusInChunks` (3), `useBurstBrgPipeline`, `enableLodRings`, `lod0RadiusInChunks`, `lod1RadiusInChunks`, `enableCaveOcclusionCulling`, `packedChunkShader`, `packedWaterShader`, `microVoxelShader`, `seed`, `atlasSize` (8), `chunkMaterial`, `waterMaterial`, `waterHeight`, `debugOresOnly`. |
| `VoxelBlockType` | `Assets/Scripts/VoxelWorldSystem/VoxelBlockType.cs` | `blockId` (`byte`, `0`=Air), `blockName`, `isSolid`, `isTransparent`, `isCutout`, `isUnbreakable`, `microVoxelModel`, `multiBlockTemplate`, `multiBlockCellOffset`, `supports4WayRotation`, `faceOcclusionMask`, `isEmissive`, `lightEmission` (0–15), `lightColor`, `placeholderColor`, `defaultTile`, `tileTop/Bottom/Front/Back/Left/Right`. |
| `VoxelBlockRegistry` | `Assets/Scripts/VoxelWorldSystem/VoxelBlockRegistry.cs` | 256-entry `FastMetaTable` (`BlockRenderMeta`), `FullOpaqueCubeTable`, `LightEmissionTable`, `HasEmissiveBlocks`, `CustomBlockCache` (`MicroVoxelWorldBlockCache`). |
| `MicroVoxelModelAsset` | `Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelModelAsset.cs` | `resolution` (`8|16|32`), `outputMode`, `textureMode`, `enableMicroAO`, `palette`, `paletteEmissive`, `parts` (`partId`, `parentPartId`, `pivot`, `voxels`, `faceOverrides`), export links, PyBridge rig config. |
| `MicroVoxelMultiBlockTemplate` | `Assets/Scripts/VoxelWorldSystem/MicroVoxel/MicroVoxelMultiBlockTemplate.cs` | `assemblyName`, `gridSize`, `anchorOffset`, `supports4WayRotation`, `cells` (`MultiBlockCellEntry[]`), `linkedStructureTemplate`, `linkedItemData`. |
| `ProceduralEntitySpawnRule` | `Assets/Scripts/VoxelWorldSystem/MicroVoxel/ProceduralEntitySpawnRule.cs` | `ruleName`, `itemData`, `prefab`, `anchor` (`AgainstWall`, `WallCorner`, `OpenFloor`, `CeilingHang`, `Surface`), `density`, `clusterThreshold`, `managedTag`. |
| `DimensionProfile` | `Assets/Scripts/VoxelWorldSystem/DimensionProfile.cs` | `dimensionId`, `dimensionName`, `generator`, `settings`, `environmentProfile`, `defaultSpawnColumn`, `isEnclosed`, `minSpawnClearance`, `seedSalt`, `spawnReturnPortal`, `returnDimensionId`, `allowBlockBreaking`. |
| `DimensionRegistry` | `Assets/Scripts/Dimensions/DimensionRegistry.cs` | Catalog of `DimensionProfile` assets (`Resources/DimensionRegistry.asset`). |
| `DimensionEnvironmentProfile` | `Assets/Scripts/Dimensions/DimensionEnvironmentProfile.cs` | Fog, `skyboxMaterial`, ambient/directional light, `ambientAudioClip`, `useProcedural60HzHum`, `enableLightFlicker`, `voxelLightIntensity`, `colorTemperature` (-1..+1), `ambientMultiplier`, `autoFitFogToViewDistance`. |
| `BiomeDefinition` / `ClimateConfig` / `ChaosConfig` / `CaveConfig` / `OreDefinition` | `Assets/Scripts/VoxelWorldSystem/` | 5-axis climate ranges, surface rules, `features`, `entityRules`, chaos islands, 3-layer caves, ore vein ellipsoids. |
| `BackroomsContinentProfile` / `BackroomsZoneProfile` / `BackroomsFeatureRoom` | `Assets/Scripts/Dimensions/Backrooms/` | Continents, Zones (`propRules`, `entityRules`, `temperatureOffset`, `humVolumeMultiplier`), Landmarks (`LandmarkBrush` with `block`/`multiBlock`, `isDecorativeProp`, `managedTag`). |
| `TreeRecipe` / `WorldFeature` / `VoxelStructureTemplate` | `Assets/Scripts/VoxelWorldSystem/Structures/` | Procedural tree parameters, 128-entry pre-baked feature variant caches, rotatable block structure templates. |
| `ItemData` & `ItemStack` | `Assets/Scripts/Inventory/ItemData.cs` | `id`, `itemName`, `icon`, `maxStackAmount`, `itemPrefab`, `isPlaceable`, `isUsable`, `isEntity`, `voxelBlockId`. |
| `UITheme` | `Assets/Scripts/UI/Core/UITheme.cs` | Surface, interactive, accent, text colors, `primaryFont`/`monoFont`, 9-slice sprites. |

### 8.2 Complete Verified `BlockRegistry.asset` ID Table (58 Registered Blocks)

#### Overworld & Legacy Range (IDs 0–19)
| ID | Asset File | `blockName` | Solid | Trans | Cutout | Unbrk | Emis | Light | Rot4 | OccMask | `microVoxelModel` |
|---:|---|---|:---:|:---:|:---:|:---:|:---:|---:|:---:|---:|---|
| 0 | `Air` | Air | False | False | False | False | False | 0 | False | 0 | — |
| 1 | `Stone` | Stone | True | False | False | False | False | 0 | False | 0 | — |
| 2 | `Dirt` | Dirt | True | False | False | False | False | 0 | False | 0 | — |
| 3 | `Grass` | Grass | True | False | False | False | False | 0 | False | 0 | — |
| 4 | `Sand` | Sand | True | False | False | False | False | 0 | False | 0 | — |
| 5 | `Water` | Water | False | True | False | False | False | 0 | False | 0 | — |
| 6 | `Bedrock` | Bedrock | True | False | False | True | False | 0 | False | 0 | — |
| 7 | `Log` | Log | True | False | False | False | False | 0 | False | 0 | — |
| 8 | `Leaves` | Leaves | True | False | True | False | False | 0 | False | 0 | — |
| 9 | `Snow` | Snow | True | False | False | False | False | 0 | False | 0 | — |
| 10 | `Gravel` | Gravel | True | False | False | False | False | 0 | False | 0 | — |
| 11 | `CoalOre` | Coal Ore | True | False | False | False | False | 0 | False | 0 | — |
| 12 | `IronOre` | Iron Ore | True | False | False | False | False | 0 | False | 0 | — |
| 13 | `CopperOre` | Copper Ore | True | False | False | False | False | 0 | False | 0 | — |
| 14 | `GoldOre` | Gold Ore | True | False | False | False | False | 0 | False | 0 | — |
| 15 | `MicroVoxel_New_1` | MicroVoxel_New_1 | True | False | False | False | False | 0 | True | 6 | `MicroVoxel_New 1` |
| 16 | `Log_Pine` | Pine Log | True | False | False | False | False | 0 | False | 0 | — |
| 17 | `Leaves_Pine` | Pine Leaves | True | False | True | False | False | 0 | False | 0 | — |
| 18 | `Log_Birch` | Birch Log | True | False | False | False | False | 0 | False | 0 | — |
| 19 | `Leaves_Birch` | Birch Leaves | True | False | True | False | False | 0 | False | 0 | — |

#### Backrooms Core Range (IDs 20–33; IDs 34–63 Reserved/Unused)
| ID | Asset File | `blockName` | Solid | Trans | Cutout | Unbrk | Emis | Light | Rot4 | OccMask |
|---:|---|---|:---:|:---:|:---:|:---:|:---:|---:|:---:|---:|
| 20 | `Backrooms_Carpet` | Backrooms Carpet | True | False | False | False | False | 0 | False | 0 |
| 21 | `Backrooms_Wallpaper` | Backrooms Wallpaper | True | False | False | False | False | 0 | False | 0 |
| 22 | `Backrooms_Ceiling` | Backrooms Ceiling Tile | True | False | False | False | False | 0 | False | 0 |
| 23 | `Backrooms_Light` | Fluorescent Light | True | False | False | False | True | 14 | False | 0 |
| 24 | `Backrooms_Plenum` | Plenum Void | True | False | False | False | False | 0 | False | 0 |
| 25 | `Backrooms_DarkWallpaper` | Backrooms Dark Wallpaper | True | False | False | False | False | 0 | False | 0 |
| 26 | `Backrooms_RedLight` | Backrooms Red Light | True | False | False | False | True | 13 | False | 0 |
| 27 | `Backrooms_StainedCarpet` | Backrooms Stained Carpet | True | False | False | False | False | 0 | False | 0 |
| 28 | `Backrooms_MetalPanel` | Backrooms Metal Panel | True | False | False | False | False | 0 | False | 0 |
| 29 | `Backrooms_ConcreteWall` | Backrooms Concrete Wall | True | False | False | False | False | 0 | False | 0 |
| 30 | `Backrooms_IndustrialFloor` | Backrooms Industrial Floor | True | False | False | False | False | 0 | False | 0 |
| 31 | `Backrooms_PoolTile` | Backrooms Pool Tile | True | False | False | False | False | 0 | False | 0 |
| 32 | `Backrooms_PoolFloor` | Backrooms Pool Floor | True | False | False | False | False | 0 | False | 0 |
| 33 | `Backrooms_DrainGrate` | Backrooms Drain Grate | True | False | False | False | False | 0 | False | 0 |

#### Custom Micro-Voxel Range (IDs 64–87; All `isSolid=True`, `isTransparent=False`, `isUnbreakable=False`, `supports4WayRotation=True`, `faceOcclusionMask=0`)
| ID | Asset File | `blockName` | Emis | Light | `microVoxelModel` | `multiBlockTemplate` (Cell Offset) |
|---:|---|---|:---:|---:|---|---|
| 64 | `Backrooms_OfficeChair` | Backrooms Office Chair | False | 0 | `Backrooms_OfficeChair` | — |
| 65 | `Backrooms_FilingCabinet` | Backrooms Filing Cabinet | False | 0 | `Backrooms_FilingCabinet` | — |
| 66 | `Backrooms_WaterCooler` | Backrooms Water Cooler | False | 0 | `Backrooms_WaterCooler` | — |
| 67 | `Backrooms_ExitSign` | Backrooms Exit Sign | True | 10 | `Backrooms_ExitSign` | — |
| 68 | `Backrooms_CardboardBox` | Backrooms Cardboard Box | False | 0 | `Backrooms_CardboardBox` | — |
| 69 | `Backrooms_CubicleDivider` | Backrooms Cubicle Divider | False | 0 | `Backrooms_CubicleDivider` | — |
| 70 | `Backrooms_OfficeDesk_x0_y0_z0` | Backrooms Office Desk (0,0,0) | False | 0 | `Backrooms_OfficeDesk_x0_y0_z0` | `Backrooms_OfficeDesk_MultiBlock` `(0,0,0)` |
| 71 | `Backrooms_OfficeDesk_x1_y0_z0` | Backrooms Office Desk (1,0,0) | False | 0 | `Backrooms_OfficeDesk_x1_y0_z0` | `Backrooms_OfficeDesk_MultiBlock` `(1,0,0)` |
| 72 | `Backrooms_RetroPC` | Backrooms Retro CRT PC | True | 5 | `Backrooms_RetroPC` | — |
| 73 | `Backrooms_DeskLamp` | Backrooms Desk Lamp | True | 7 | `Backrooms_DeskLamp` | — |
| 74 | `Backrooms_PaperStackAndTray` | Backrooms Paper Stack & Tray | False | 0 | `Backrooms_PaperStackAndTray` | — |
| 75 | `Backrooms_PottedOfficePlant` | Backrooms Potted Office Plant | False | 0 | `Backrooms_PottedOfficePlant` | — |
| 76 | `Backrooms_ChalkboardNotes_x0_y0_z0` | Backrooms Chalkboard (Notes) (0,0,0) | False | 0 | `Backrooms_ChalkboardNotes_x0_y0_z0` | `Backrooms_ChalkboardNotes_MultiBlock` `(0,0,0)` |
| 77 | `Backrooms_ChalkboardNotes_x1_y0_z0` | Backrooms Chalkboard (Notes) (1,0,0) | False | 0 | `Backrooms_ChalkboardNotes_x1_y0_z0` | `Backrooms_ChalkboardNotes_MultiBlock` `(1,0,0)` |
| 78 | `Backrooms_ChalkboardFrantic_x0_y0_z0` | Backrooms Chalkboard (Scribbles) (0,0,0) | False | 0 | `Backrooms_ChalkboardFrantic_x0_y0_z0` | `Backrooms_ChalkboardFrantic_MultiBlock` `(0,0,0)` |
| 79 | `Backrooms_ChalkboardFrantic_x1_y0_z0` | Backrooms Chalkboard (Scribbles) (1,0,0) | False | 0 | `Backrooms_ChalkboardFrantic_x1_y0_z0` | `Backrooms_ChalkboardFrantic_MultiBlock` `(1,0,0)` |
| 80 | `Backrooms_CorkboardPostIts_x0_y0_z0` | Backrooms Corkboard (Post-Its) (0,0,0) | False | 0 | `Backrooms_CorkboardPostIts_x0_y0_z0` | `Backrooms_CorkboardPostIts_MultiBlock` `(0,0,0)` |
| 81 | `Backrooms_CorkboardPostIts_x1_y0_z0` | Backrooms Corkboard (Post-Its) (1,0,0) | False | 0 | `Backrooms_CorkboardPostIts_x1_y0_z0` | `Backrooms_CorkboardPostIts_MultiBlock` `(1,0,0)` |
| 82 | `Backrooms_WallPostIts` | Backrooms Wall Post-Its & Notice | False | 0 | `Backrooms_WallPostIts` | — |
| 83 | `Backrooms_ScatteredPapers` | Backrooms Scattered Papers | False | 0 | `Backrooms_ScatteredPapers` | — |
| 84 | `Backrooms_SinglePaperSheet` | Backrooms Single Paper Sheet | False | 0 | `Backrooms_SinglePaperSheet` | — |
| 85 | `Backrooms_TwoLoosePapers` | Backrooms Two Loose Papers | False | 0 | `Backrooms_TwoLoosePapers` | — |
| 86 | `Backrooms_CrumpledPapers` | Backrooms Crumpled Papers | False | 0 | `Backrooms_CrumpledPapers` | — |
| 87 | `Backrooms_DroppedBinderStack` | Backrooms Dropped Report Stack | False | 0 | `Backrooms_DroppedBinderStack` | — |

### 8.3 Persistence Schemas
- **Inventory (`InventorySaveService`):** `PlayerPrefs` key `"inventory_save"` storing JSON-serialized slot/item data via `JsonUtility`.
- **Python Scripts (`ScriptStorageManager`):** Plain `.py` files in `Application.persistentDataPath/UserScripts/` (defaulting to `main.py`).
- **Recipe Build Index (`MicroVoxelRecipeIndex`):** Editor incremental & human-edit SHA-256 index at `Library/MicroVoxelRecipeIndex.json`.

---

## 9. Current State, Known Bottlenecks & Strict Architectural Constraints

### What Is Currently Working
- **Burst + BRG + 3-Tier LOD Voxel Engine:** Full 16×16×16 subchunk binary greedy meshing, 16-byte `VoxelPackedVertex`, `Texture2DArray` (`atlasSize = 8`), GPU-driven `BatchRendererGroup` rendering with opaque, cutout foliage (`_ALPHATEST_ON`), water, and custom micro-voxel passes, 15-bit BFS cave occlusion culling, and distance-gated async `MeshCollider` physics bubbles with merged micro-voxel colliders.
- **Voxel Lighting & Atmosphere Pipeline:** Cross-chunk 4-bit RGB block light BFS, smooth 4-cell light + AO interpolation, selective per-palette-color micro-voxel emission (`LightUVs.w > 1.5f`), dynamic entity `_EntityBlockLight` sampling (`MicroVoxelEntityLightSampler`), Backrooms temperature/hum zone modulation, and `_VoxelBlockLightDim` lighting flicker.
- **Overworld & Backrooms Dimensions:** Deterministic multi-biome Overworld (climate, caves, ores, 6-connected procedural trees with procedural bark/leaf cutout textures) and modular Backrooms Level 0 (continents, 9 zones, 5 layouts incl. 4-tier furnished `OfficeCubicleLayout`, 10 special rooms, 60 Hz hum, `WallRiftPortal` transitions).
- **Micro-Voxel Modeler, Phase 3 Runtime & Declarative Authoring:** Interactive 3D modeler, headless/on-import `.mvrecipe.json` & `.mvpack.json` compiler, `[2,1,1]` multi-block auto-slicing + atomic placement/removal, CPU software thumbnailer + 4-view QA sheets, idempotent `MicroVoxelWorldGenBinder`, `ChunkEntitySpawner` with reload suppression, and 24 registered Backrooms office & starter prop blocks (`64..87`).
- **IronPython Robotics & Modular UI:** Sandboxed IronPython execution (`RobotAPI`, `CameraAPI`, `MicroVoxelDeviceAPI`, `DeviceBus`), `InGameIDEController`, `UIManager` + `UIWindow` suite, and automated verification suites (`DeterminismVerifier`, `BackroomsPhase1/2/3Verifier`, `OverworldTreeVerifier`, `MicroVoxelAuthoringVerifier`, `BackroomsOfficeAudit`).

### Incomplete Systems, Documentation Drift & Known Caveats
- **`RobotAPI` Unimplemented Actions:** In `Assets/Scripts/PyBridge/RobotAPI.cs` (lines 293–296), `mine()`, `plant()`, and `scan()` remain commented-out placeholders.
- **Outdated `VoxelWorld_README.md`:** `Assets/Documentation/VoxelWorld_README.md` still describes the legacy Phase 0 `VoxelTerrainGenerator` / `VoxelMeshBuilder` / `VoxelChunk` GameObject pipeline (`minHeight=-4..4`).
- **Inventory Save Fragility:** Noted in `Assets/Documentation/Inventory_README.txt`—`InventorySaveService` serializes `ItemData` as a `ScriptableObject` reference via `JsonUtility` rather than by `ItemData.id`.
- **Build Settings Scene List:** `ProjectSettings/EditorBuildSettings.asset` still references `Assets/Scenes/SampleScene.unity`, whereas active scenes are `Main.unity`, `Plane Player Test.unity`, and `Plane Robot Test.unity`.
- **`VoidKillPlane` Not Pre-Attached to `Player.prefab`:** `Assets/Prefabs/Player.prefab` does not include `VoidKillPlane` by default; void-fall recovery and void-noclip-to-Backrooms require attaching `VoidKillPlane` to the player.
- **`VoxelDebugHUD` Telemetry Gaps:** `VoxelDebugHUD` does not currently display sampled RGB block-light levels, micro-voxel sub-grid coordinates, or active `ChunkEntitySpawner` entity counts.
- **Runtime `TrySetBlock` Light Radius:** In BRG mode, `VoxelWorldManager.TrySetBlock` only re-enqueues the edited subchunk and directly touching seam subchunks (`0/15`), not a full 15-block cross-chunk light propagation ring.

### Strict Architectural Constraints & Patterns
1. **Single-Raycast & Shared Grid Convention:** Never add per-component `Physics.Raycast` calls or resolve `Camera.main` in `Start()`. Read `WorldRaycaster.Instance` instead (wired by `WorldBootstrapper`). Keep `GridSystem.cellSize = 1` and `gridOffset = Vector3.zero` so `GridSystem` cells and voxel block coordinates remain identical.
2. **Thread-Safety in World Generation:** `WorldGenerator.Generate()` and `VoxelChunkData` run on background worker threads. Never call Unity main-thread APIs (`AnimationCurve.Evaluate`, `Instantiate`, `GetComponent`, `Transform`) inside `Generate()`—pre-bake LUTs, `StructureData` variant caches, and Burst blobs in `WorldGenerator.Prepare()` / `BackroomsZoneProfile.CacheIds()` / `BackroomsFeatureRoom.Bake()`.
3. **Zero-GC Hot Paths & Burst/BRG:** `VoxelDebugHUD`, `VoxelMapController`, and `LoadingScreenController` use pre-allocated `StringBuilder`s; `VoxelSubchunkEngine` and `VoxelWorldManager.SampleBlockLightAt` reuse scratch arrays; `VoxelBlockRegistry` uses flat 256-entry tables. New voxel/HUD code must avoid per-frame allocations.
4. **Main-Thread Marshaling for IronPython:** `ScriptRunner` executes Python on a background thread. Every `BaseDeviceAPI` / `RobotAPI` / `MicroVoxelDeviceAPI` method touching Unity objects or transforms **must** marshal via `_runner.EnqueueAndWait(...)`.
5. **UI Layering & Input Gating:** All new non-inventory windows must subclass `UIWindow` (dedicated nested `Canvas` + `windowRoot.SetActive`) and register with `UIManager`. Gameplay input handlers must check `GameState.IsAnyUIOpen` (and `UIManager.LastEscapeConsumedFrame` for Escape handling).
6. **Inventory Initialization Order:** `PlayerInventoryLoader` owns calling `InventoryManager.InitializeInventoryBar()` in `Awake()` and populating in `Start()`. Do not re-add initialization in `InventoryManager.Awake()`.
7. **Custom Micro-Voxel Block Flags, Cutout Leaves & Editor Isolation:**
   - Never set `VoxelBlockType.isTransparent = true` on solid custom micro-voxel blocks or cutout leaves (`isTransparent` routes to the lowered water pass and swimming physics). Use `isCutout = true` for foliage and `microVoxelModel` (`IsCustomMesh` / `FLAG_CUSTOM_MESH`) + 6-bit `faceOcclusionMask` for micro-voxels.
   - Keep custom block IDs in `64..254` (`CustomBlockIdStart = 64`), preserving `0..19` for Overworld and `20..63` for Backrooms.
   - Keep all `UnityEditor` dependencies strictly inside `Assets/Editor/MicroVoxel/` so `Assets/Scripts/VoxelWorldSystem/MicroVoxel/` remains standalone-build and runtime-modeler ready.
   - Preserve `managedTag = "pack:<packId>"` when programmatically binding rules via `MicroVoxelWorldGenBinder` so hand-authored world-gen entries are never overwritten.

---

## 10. Autonomous Verification & Definition-of-Done Protocol

> **Mandatory Rule for All Future AI Sessions & Engineering Changes:** Never declare a task complete until headless compilation, functional verification, and (for visual changes) real GPU-rendered screenshot inspection have all passed with zero unexpected console errors.

### 10.1 Lockfile & Batchmode Invocation Rules (Windows / Unity `6000.3.13f1`)
- Before launching Unity in `-batchmode`, check whether an interactive Unity Editor holds `Temp/UnityLockfile` (verify active `Unity` processes; if no `Unity` process is running, a stale `Temp/UnityLockfile` may be safely removed, whereas if an interactive Unity Editor is open, ask the user to close it first).
- Always wait on the primary Unity process handle in PowerShell (`$p = Start-Process ... -PassThru; $p.WaitForExit()`), **never** `Start-Process -Wait`, because Unity's detached licensing/package worker processes can outlive the editor exit and hang job-object waits.

### 10.2 Mandatory Technical Health Gate (`ProjectHealthVerifier`)
Run **`ProjectHealthVerifier.RunAllHeadless`** after **any** C#, prefab, ScriptableObject, or scene change:
```powershell
$unity = "C:\Program Files\Unity\Hub\Editor\6000.3.13f1\Editor\Unity.exe"
$proj  = "c:\Users\Usuario\WorkSpace\GridBasedSandbox\GridBasedSandbox"
$p = Start-Process -FilePath $unity -ArgumentList "-batchmode -nographics -projectPath `"$proj`" -executeMethod ProjectHealthVerifier.RunAllHeadless -logFile `"$proj\Logs\ProjectHealth\unity_health.log`"" -PassThru
$p.WaitForExit()
```
- **Editor Menu:** `GridBasedSandbox > Verify All (Master Health Suite)`
- **Outputs:** `Logs/ProjectHealth/health_report.md` and `Logs/ProjectHealth/health_report.json`
- **Definition of Done:**
  1. Exit code `0` and `allPassed: true`.
  2. Zero C# compiler errors (`error CS`) and zero unexpected `LogType.Error` / `LogType.Exception` / `LogType.Assert` logs (`Zero Console Error Gate`).
  3. All 9 sub-checks PASS: Lockfile Guard, Scene/Prefab/Asset Integrity Audit (`Main.unity`, `Player.prefab`, `Robot_A.prefab`, `UIRoot.prefab`, `BlockRegistry`, `DimensionRegistry`, `BiomeRegistry`, `DevMenuItemPalette`), Gameplay/Dimension/UI/Robot-Trace Smoke Test, `DeterminismVerifier`, `OverworldTreeVerifier`, `MicroVoxelAuthoringVerifier`, `BackroomsPhase3Verifier`, `LightingUpgradeVerifier`, and `RobotLifecycleVerifier`.

### 10.3 Mandatory GPU Visual QA & Aesthetic Inspection (`VisualQACaptureRunner`)
Run **`VisualQACaptureRunner.RunHeadless`** (explicitly **WITHOUT `-nographics`** so DX11/DX12 URP shadows, ACES tonemapping, Bloom, cutout foliage, contact AO, and RGB block lighting render identically to Play Mode) after **any** shader, lighting, texture, 3D/micro-voxel model, world-gen, or UI visual change:
```powershell
$unity = "C:\Program Files\Unity\Hub\Editor\6000.3.13f1\Editor\Unity.exe"
$proj  = "c:\Users\Usuario\WorkSpace\GridBasedSandbox\GridBasedSandbox"
$p = Start-Process -FilePath $unity -ArgumentList "-batchmode -quit -projectPath `"$proj`" -executeMethod VisualQACaptureRunner.RunHeadless -logFile `"$proj\Logs\VisualQA\unity_visual_qa.log`"" -PassThru
$p.WaitForExit()
```
- **Editor Menu:** `GridBasedSandbox > Visual QA > Capture World & Robot Screenshots`
- **Generated `1280×720` PNGs (`Logs/VisualQA/`):**
  1. `01_Overworld_Vista.png` — Elevated vista (terrain, trees, cutout foliage shadows, shoreline/water, height fog, skybox).
  2. `02_Overworld_FoliageShadow_Closeup.png` — Ground-level bark, cutout leaves, dappled shadows, and `Robot_A`.
  3. `03_Backrooms_OfficeSuite.png` — Furnished `Zone_OfficeCubicles` suite (desks, chairs, cabinets, floor contact AO, `DeskLamp` / `RetroPC` local RGB light + bloom).
  4. `04_Backrooms_CorridorDepth.png` — Corridor perspective (fluorescent pools, shadow falloff, warm linear fog, glowing `ExitSign`).
  5. `05_Robot_HeroAngle.png` — 3/4 close-up of `Robot_A` (tank tracks, chassis, emissive lenses, ambient/block light sampling).
  6. `VisualQA_Sheet.png` — Combined 3×2 contact sheet.
- **Definition of Done:** Visually open and inspect the rendered PNGs directly with the image-reading tool (`read_file`), confirm proper exposure, shadows, color harmony, zero magenta/broken shaders, zero clipping/floating geometry, and fix any visual defects before concluding.

### 10.4 Robot Field Diagnostics & Trace Tools (`PyBridge`)
- **Step-by-Step Trace Logger (`RobotTraceLogger.cs`):** Automatically records world seed, dimension, spawn cell, per-step 6-direction sensor surroundings, attempted actions, outcomes, XZ drift, and failure diagnostics to `Logs/PyBridge/Traces/<Robot>_<Timestamp>.trace.md` (and `latest_trace.md`). Toggleable via **Dev Menu → World → Robot Trace Log**.
- **Debug Camera (`RobotDebugCamera.cs`):** Cycle between `Player`, `Robot_A (3P Follow)`, and `Robot_A (1P POV)` live via **Dev Menu → World → Debug Camera** or hotkey **`F6`**.
- **Visual Gizmos & Editor Lab:** Toggle 6-direction probe wireframes via **`F3`** / **Dev Menu → World → Robot Gizmos** (`RobotDebugOverlay.cs`), and inspect/tune/edit live robots via **`GridBasedSandbox > PyBridge > Robot Lab & Debugger`** (`RobotInspectorWindow.cs`).

