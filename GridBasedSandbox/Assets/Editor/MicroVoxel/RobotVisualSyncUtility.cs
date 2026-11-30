using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// ─────────────────────────────────────────────────────────────────────────────
//  RobotVisualSyncUtility — Safely swaps the exported Micro-Voxel MultiPartEntity
//  visual hierarchy (chassis -> track_left, track_right, head) + light sampler
//  into gameplay Robot prefabs (Robot_A.prefab & Robot_Test.prefab) without
//  touching Rigidbody, BoxCollider, RobotController, VoxelGridMotor,
//  VoxelBodySensor, RobotInteraction, ScriptRunner, or PlacedItem components,
//  and updates Robot.asset's inventory icon Sprite.
// ─────────────────────────────────────────────────────────────────────────────

public static class RobotVisualSyncUtility
{
    private const string ExportedEntityPrefabPath = "Assets/Prefabs/Items/Robot_A.prefab";
    private const string IconSpritePath           = "Assets/ScriptableObjects/Voxel World/MicroVoxels/Generated/Robot_A/Robot_A_Icon.png";
    private const string RobotItemDataPath        = "Assets/ScriptableObjects/Items/Robot.asset";
    private const string RobotAPrefabPath         = "Assets/Prefabs/PythonEntities/Robot_A.prefab";
    private const string RobotTestPrefabPath      = "Assets/Prefabs/PythonEntities/Robot_Test.prefab";

    [MenuItem("GridBasedSandbox/Micro-Voxel/Sync Robot_A Visuals to Robot Prefabs", false, 65)]
    public static void SyncFromMenu()
    {
        bool ok = SyncAllAndVerify(out string log);
        if (ok) Debug.Log(log);
        else Debug.LogError(log);
    }

    [MenuItem("GridBasedSandbox/PyBridge/Upgrade Robot Prefabs & Plane Test Scene", false, 45)]
    public static void UpgradePrefabsFromMenu()
    {
        bool ok = UpgradeRobotPrefabsAndTestScene(out string log);
        if (ok) Debug.Log(log);
        else Debug.LogError(log);
    }

    public static void UpgradePrefabsHeadless()
    {
        bool ok = UpgradeRobotPrefabsAndTestScene(out string log);
        Debug.Log(log);
        if (Application.isBatchMode)
            EditorApplication.Exit(ok ? 0 : 1);
    }

    /// <summary>
    /// Flattens Robot_A.prefab so RobotController/Rigidbody/BoxCollider/ScriptRunner live directly
    /// on the Robot_A root (fixing DeviceName="Robot_Root", 0.5m spawn offset, PlacedItem/GridSystem
    /// drift, and Cinemachine tracking), attaches RobotDebugOverlay to both Robot_A and Robot_Test
    /// prefabs, and repairs Plane Robot Test.unity (Ground layer, Y=0 feet, Py_IDE runner link).
    /// </summary>
    public static bool UpgradeRobotPrefabsAndTestScene(out string report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== ROBOT PREFAB & PLANE ROBOT TEST UPGRADE ===");
        bool ok = true;

        ok &= FlattenAndAttachOverlayToPrefab(RobotAPrefabPath, sb);
        ok &= FlattenAndAttachOverlayToPrefab(RobotTestPrefabPath, sb);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        ok &= RepairPlaneRobotTestScene(sb);

        ok &= VerifyGameplayRobotPrefab(RobotAPrefabPath, sb);
        ok &= VerifyGameplayRobotPrefab(RobotTestPrefabPath, sb);

        sb.AppendLine(ok ? "OVERALL RESULT: ROBOT PREFAB UPGRADE PASSED" : "OVERALL RESULT: FAILED");
        report = sb.ToString();
        return ok;
    }

    private static bool FlattenAndAttachOverlayToPrefab(string prefabPath, StringBuilder sb)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
        if (root == null)
        {
            sb.AppendLine($"[FAIL] Could not load prefab '{prefabPath}'.");
            return false;
        }

        try
        {
            bool changed = false;
            RobotController childController = root.GetComponentInChildren<RobotController>(includeInactive: true);
            if (childController == null)
            {
                sb.AppendLine($"[FAIL] No RobotController found in '{prefabPath}'.");
                return false;
            }

            if (childController.gameObject != root)
            {
                GameObject oldInner = childController.gameObject;

                // Copy core gameplay/physics components from child 'Robot_Root' directly onto root
                Component[] srcComponents = oldInner.GetComponents<Component>();
                for (int i = 0; i < srcComponents.Length; i++)
                {
                    Component src = srcComponents[i];
                    if (src == null || src is Transform) continue;

                    Type t = src.GetType();
                    Component dst = root.GetComponent(t);
                    if (dst == null) dst = root.AddComponent(t);
                    EditorUtility.CopySerialized(src, dst);
                }

                // Re-wire self-referencing serialized fields on root
                var rootController = root.GetComponent<RobotController>();
                var rootRunner     = root.GetComponent<ScriptRunner>();
                var rootCodeUi     = root.GetComponent<CodeEditorUI>();

                if (rootRunner != null && rootController != null)
                {
                    var so = new SerializedObject(rootRunner);
                    var p = so.FindProperty("device");
                    if (p != null) { p.objectReferenceValue = rootController; so.ApplyModifiedPropertiesWithoutUndo(); }
                }

                if (rootCodeUi != null && rootRunner != null)
                {
                    var so = new SerializedObject(rootCodeUi);
                    var p = so.FindProperty("runner");
                    if (p != null) { p.objectReferenceValue = rootRunner; so.ApplyModifiedPropertiesWithoutUndo(); }
                }

                // Reparent all visual children (chassis -> track_left, track_right, head) directly under root
                var children = new List<Transform>();
                for (int i = 0; i < oldInner.transform.childCount; i++)
                    children.Add(oldInner.transform.GetChild(i));
                for (int i = 0; i < children.Count; i++)
                    children[i].SetParent(root.transform, worldPositionStays: false);

                string oldInnerName = oldInner.name;
                UnityEngine.Object.DestroyImmediate(oldInner);
                changed = true;
                sb.AppendLine($"[PASS] Flattened legacy child '{oldInnerName}' onto root '{root.name}' in '{prefabPath}'.");
            }

            if (root.GetComponent<RobotDebugOverlay>() == null)
            {
                root.AddComponent<RobotDebugOverlay>();
                changed = true;
                sb.AppendLine($"[PASS] Attached RobotDebugOverlay to '{prefabPath}'.");
            }

            if (changed)
            {
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath, out bool saved);
                if (!saved)
                {
                    sb.AppendLine($"[FAIL] Failed to save '{prefabPath}'.");
                    return false;
                }
            }
            else
            {
                sb.AppendLine($"[PASS] '{prefabPath}' already flattened with RobotDebugOverlay.");
            }

            return true;
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static bool RepairPlaneRobotTestScene(StringBuilder sb)
    {
        const string scenePath = "Assets/Scenes/Plane Robot Test.unity";
        if (!System.IO.File.Exists(scenePath))
        {
            sb.AppendLine($"[WARN] Scene '{scenePath}' not found — skipped.");
            return true;
        }

        Scene prevScene = SceneManager.GetActiveScene();
        string prevPath = prevScene.path;

        try
        {
            Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            bool dirty = false;

            GameObject[] roots = scene.GetRootGameObjects();
            ScriptRunner robotRunner = null;

            for (int i = 0; i < roots.Length; i++)
            {
                GameObject go = roots[i];
                if (go.name == "Plane")
                {
                    int groundLayer = LayerMask.NameToLayer("Ground");
                    if (groundLayer >= 0 && go.layer != groundLayer)
                    {
                        go.layer = groundLayer;
                        dirty = true;
                    }
                }
                else if (go.name == "Robot_A")
                {
                    if (Mathf.Abs(go.transform.position.y) > 0.01f)
                    {
                        go.transform.position = new Vector3(0.5f, 0f, 0.5f);
                        dirty = true;
                    }
                    robotRunner = go.GetComponentInChildren<ScriptRunner>(true);
                }
            }

            if (robotRunner != null)
            {
                for (int i = 0; i < roots.Length; i++)
                {
                    var ide = roots[i].GetComponentInChildren<InGameIDEController>(true);
                    if (ide != null && ide.runner != robotRunner)
                    {
                        ide.runner = robotRunner;
                        EditorUtility.SetDirty(ide);
                        dirty = true;
                    }
                    var codeUi = roots[i].GetComponentInChildren<CodeEditorUI>(true);
                    if (codeUi != null && roots[i].name != "Robot_A")
                    {
                        var so = new SerializedObject(codeUi);
                        var rp = so.FindProperty("runner");
                        if (rp != null && rp.objectReferenceValue != robotRunner)
                        {
                            rp.objectReferenceValue = robotRunner;
                            so.ApplyModifiedPropertiesWithoutUndo();
                            dirty = true;
                        }
                    }
                }
            }

            if (dirty)
            {
                EditorSceneManager.SaveScene(scene);
                sb.AppendLine($"[PASS] Repaired '{scenePath}' (Plane->Ground layer, Robot_A feet at (0.5,0,0.5), IDE runner linked).");
            }
            else
            {
                sb.AppendLine($"[PASS] '{scenePath}' already up to date.");
            }

            return true;
        }
        catch (Exception ex)
        {
            sb.AppendLine($"[FAIL] Error updating '{scenePath}': {ex.Message}");
            return false;
        }
        finally
        {
            if (!string.IsNullOrEmpty(prevPath) && prevPath != scenePath && System.IO.File.Exists(prevPath))
                EditorSceneManager.OpenScene(prevPath, OpenSceneMode.Single);
        }
    }

    public static void SyncAndVerifyHeadless()
    {
        bool ok = SyncAllAndVerify(out string log);
        Debug.Log(log);
        if (Application.isBatchMode)
            EditorApplication.Exit(ok ? 0 : 1);
    }

    public static bool SyncAllAndVerify(out string report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== ROBOT_A MICRO-VOXEL VISUAL SYNC & INTEGRITY CHECK ===");

        GameObject sourcePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ExportedEntityPrefabPath);
        if (sourcePrefab == null)
        {
            sb.AppendLine($"[FAIL] Exported entity prefab not found at '{ExportedEntityPrefabPath}'. Compile Robot_A.mvrecipe.json first.");
            report = sb.ToString();
            return false;
        }

        Transform sourceChassis = sourcePrefab.transform.Find("chassis");
        if (sourceChassis == null)
        {
            sb.AppendLine($"[FAIL] Expected root part 'chassis' under '{ExportedEntityPrefabPath}'.");
            report = sb.ToString();
            return false;
        }

        Sprite iconSprite = AssetDatabase.LoadAssetAtPath<Sprite>(IconSpritePath);
        if (iconSprite == null)
        {
            sb.AppendLine($"[FAIL] Icon Sprite not found at '{IconSpritePath}'.");
            report = sb.ToString();
            return false;
        }

        bool ok = true;

        // 1. Upgrade Robot_A.prefab (physics/gameplay live on child 'Robot_Root')
        ok &= SwapVisualsInGameplayPrefab(RobotAPrefabPath, sourceChassis, sb);

        // 2. Upgrade Robot_Test.prefab (referenced by Robot.asset; physics/gameplay live on root)
        ok &= SwapVisualsInGameplayPrefab(RobotTestPrefabPath, sourceChassis, sb);

        // 3. Update Robot.asset icon Sprite
        var robotItem = AssetDatabase.LoadAssetAtPath<ItemData>(RobotItemDataPath);
        if (robotItem == null)
        {
            sb.AppendLine($"[FAIL] ItemData not found at '{RobotItemDataPath}'.");
            ok = false;
        }
        else
        {
            robotItem.icon = iconSprite;
            EditorUtility.SetDirty(robotItem);
            sb.AppendLine($"[PASS] Updated '{RobotItemDataPath}' icon -> '{IconSpritePath}' (sprite='{iconSprite.name}').");
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        // 4. Verify prefab integrity (zero missing scripts/refs, single IScriptableDevice, intact collider/motor/light sampler)
        ok &= VerifyGameplayRobotPrefab(RobotAPrefabPath, sb);
        ok &= VerifyGameplayRobotPrefab(RobotTestPrefabPath, sb);

        // 5. Verify Robot.asset icon persisted cleanly
        var reloadedItem = AssetDatabase.LoadAssetAtPath<ItemData>(RobotItemDataPath);
        bool iconOk = reloadedItem != null && reloadedItem.icon == iconSprite && reloadedItem.itemPrefab != null;
        sb.AppendLine(iconOk
            ? $"[PASS] Verified '{RobotItemDataPath}': icon='{reloadedItem.icon.name}', itemPrefab='{reloadedItem.itemPrefab.name}'."
            : $"[FAIL] '{RobotItemDataPath}' verification failed.");
        ok &= iconOk;

        sb.AppendLine(ok ? "OVERALL RESULT: ROBOT VISUAL SYNC & VALIDATION PASSED" : "OVERALL RESULT: FAILED");
        report = sb.ToString();
        return ok;
    }

    private static bool SwapVisualsInGameplayPrefab(string prefabPath, Transform sourceChassis, StringBuilder sb)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
        if (root == null)
        {
            sb.AppendLine($"[FAIL] Could not load prefab contents at '{prefabPath}'.");
            return false;
        }

        try
        {
            // Find the GameObject carrying RobotController + VoxelGridMotor + Rigidbody
            RobotController controller = root.GetComponentInChildren<RobotController>(includeInactive: true);
            if (controller == null)
            {
                sb.AppendLine($"[FAIL] No RobotController found in '{prefabPath}'.");
                return false;
            }

            GameObject motorGo = controller.gameObject;

            // Remove old placeholder Unity Cube MeshRenderer & MeshFilter on the motor GameObject
            // (prevents VoxelGridMotor.Awake AUTO-FIX 3 from spawning a duplicate cube Visual child)
            var oldMr = motorGo.GetComponent<MeshRenderer>();
            if (oldMr != null) UnityEngine.Object.DestroyImmediate(oldMr);
            var oldMf = motorGo.GetComponent<MeshFilter>();
            if (oldMf != null) UnityEngine.Object.DestroyImmediate(oldMf);

            // Clean up any previous 'chassis' visual subtree or empty legacy 'Robot_Root' child under motorGo
            var toDelete = new List<GameObject>();
            for (int i = 0; i < motorGo.transform.childCount; i++)
            {
                Transform child = motorGo.transform.GetChild(i);
                if (child.name == "chassis" || child.name == "Visual")
                {
                    toDelete.Add(child.gameObject);
                }
                else if (child.name == "Robot_Root" && child.childCount == 0 && child.GetComponents<Component>().Length == 1)
                {
                    // Harmless empty placeholder child left over from original prefab setup
                    toDelete.Add(child.gameObject);
                }
            }
            for (int i = 0; i < toDelete.Count; i++)
                UnityEngine.Object.DestroyImmediate(toDelete[i]);

            // Ensure MicroVoxelEntityLightSampler is attached to the moving motor GameObject
            var lightSampler = motorGo.GetComponent<MicroVoxelEntityLightSampler>();
            if (lightSampler == null)
                lightSampler = motorGo.AddComponent<MicroVoxelEntityLightSampler>();

            // Clone ONLY the visual hierarchy (Transform + MeshFilter + MeshRenderer — NO extra BoxColliders or IScriptableDevice!)
            CloneVisualHierarchyRecursive(sourceChassis, motorGo.transform);

            PrefabUtility.SaveAsPrefabAsset(root, prefabPath, out bool saved);
            if (!saved)
            {
                sb.AppendLine($"[FAIL] PrefabUtility.SaveAsPrefabAsset returned false for '{prefabPath}'.");
                return false;
            }

            sb.AppendLine($"[PASS] Swapped visual hierarchy + MicroVoxelEntityLightSampler into '{prefabPath}' (target='{motorGo.name}').");
            return true;
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static GameObject CloneVisualHierarchyRecursive(Transform src, Transform parent)
    {
        var dst = new GameObject(src.name);
        dst.transform.SetParent(parent, false);
        dst.transform.localPosition = src.localPosition;
        dst.transform.localRotation = src.localRotation;
        dst.transform.localScale    = src.localScale;
        dst.layer = parent.gameObject.layer;

        var srcMf = src.GetComponent<MeshFilter>();
        if (srcMf != null)
        {
            var dstMf = dst.AddComponent<MeshFilter>();
            dstMf.sharedMesh = srcMf.sharedMesh;
        }

        var srcMr = src.GetComponent<MeshRenderer>();
        if (srcMr != null)
        {
            var dstMr = dst.AddComponent<MeshRenderer>();
            dstMr.sharedMaterials = srcMr.sharedMaterials;
            dstMr.shadowCastingMode = srcMr.shadowCastingMode;
            dstMr.receiveShadows    = srcMr.receiveShadows;
        }

        for (int i = 0; i < src.childCount; i++)
            CloneVisualHierarchyRecursive(src.GetChild(i), dst.transform);

        return dst;
    }

    private static bool VerifyGameplayRobotPrefab(string prefabPath, StringBuilder sb)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (prefab == null)
        {
            sb.AppendLine($"[FAIL] Verify: Could not load '{prefabPath}'.");
            return false;
        }

        bool ok = true;

        // 1. Check zero missing scripts across entire hierarchy
        int missingScripts = 0;
        foreach (Transform t in prefab.GetComponentsInChildren<Transform>(true))
            missingScripts += GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);

        if (missingScripts > 0)
        {
            sb.AppendLine($"[FAIL] Verify '{prefabPath}': Found {missingScripts} missing script(s).");
            ok = false;
        }

        // 2. Check exactly one IScriptableDevice (RobotController), no duplicate MicroVoxelPartRig
        var scriptableDevices = new List<Component>();
        foreach (var mb in prefab.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb is IScriptableDevice) scriptableDevices.Add(mb);
        }

        bool singleDevice = scriptableDevices.Count == 1 && scriptableDevices[0] is RobotController;
        if (!singleDevice)
        {
            sb.AppendLine($"[FAIL] Verify '{prefabPath}': Expected exactly 1 IScriptableDevice (RobotController), found {scriptableDevices.Count}.");
            ok = false;
        }

        // 3. Check core gameplay components intact
        var controller = prefab.GetComponentInChildren<RobotController>(true);
        var motor      = prefab.GetComponentInChildren<VoxelGridMotor>(true);
        var sensor     = prefab.GetComponentInChildren<VoxelBodySensor>(true);
        var interact   = prefab.GetComponentInChildren<RobotInteraction>(true);
        var runner     = prefab.GetComponentInChildren<ScriptRunner>(true);
        var rb         = prefab.GetComponentInChildren<Rigidbody>(true);
        var sampler    = prefab.GetComponentInChildren<MicroVoxelEntityLightSampler>(true);

        bool coreOk = controller != null && motor != null && sensor != null && interact != null &&
                      runner != null && rb != null && sampler != null &&
                      controller.gameObject == motor.gameObject &&
                      controller.gameObject == sampler.gameObject;

        // Verify ScriptRunner.device points to RobotController
        bool runnerWired = false;
        if (runner != null)
        {
            var so = new SerializedObject(runner);
            var devProp = so.FindProperty("device");
            runnerWired = devProp != null && devProp.objectReferenceValue == controller;
        }

        // 4. Verify single BoxCollider on motorGo with Zero Friction and exact gameplay dimensions (no child colliders!)
        var allColliders = prefab.GetComponentsInChildren<Collider>(true);
        BoxCollider box = controller != null ? controller.GetComponent<BoxCollider>() : null;
        bool colliderOk = allColliders.Length == 1 && box != null &&
                          Vector3.Distance(box.size, new Vector3(0.85f, 0.95f, 0.85f)) < 0.001f &&
                          Vector3.Distance(box.center, new Vector3(0f, 0.5f, 0f)) < 0.001f &&
                          box.sharedMaterial != null;

        // 5. Verify motorGo has NO placeholder MeshFilter/MeshRenderer, and all 4 visual parts exist with valid meshes & material
        bool noRootPlaceholder = controller != null &&
                                 controller.GetComponent<MeshFilter>() == null &&
                                 controller.GetComponent<MeshRenderer>() == null;

        string[] expectedParts = { "chassis", "chassis/track_left", "chassis/track_right", "chassis/head" };
        bool partsOk = controller != null;
        int totalPartTris = 0;
        if (controller != null)
        {
            foreach (string relPath in expectedParts)
            {
                Transform pt = controller.transform.Find(relPath);
                var mf = pt != null ? pt.GetComponent<MeshFilter>() : null;
                var mr = pt != null ? pt.GetComponent<MeshRenderer>() : null;
                bool validPart = pt != null && mf != null && mf.sharedMesh != null &&
                                 mr != null && mr.sharedMaterial != null &&
                                 pt.GetComponent<Collider>() == null;
                if (!validPart)
                {
                    sb.AppendLine($"[FAIL] Verify '{prefabPath}': Visual part '{relPath}' missing or invalid.");
                    partsOk = false;
                }
                else
                {
                    totalPartTris += mf.sharedMesh.triangles.Length / 3;
                }
            }
        }

        // 6. Check for broken (missing) object references on all components (ignoring intentionally unassigned null refs)
        int brokenRefs = 0;
        foreach (Component comp in prefab.GetComponentsInChildren<Component>(true))
        {
            if (comp == null) { brokenRefs++; continue; }
            var so = new SerializedObject(comp);
            SerializedProperty prop = so.GetIterator();
            while (prop.NextVisible(true))
            {
                if (prop.propertyType == SerializedPropertyType.ObjectReference &&
                    prop.objectReferenceValue == null &&
                    prop.objectReferenceInstanceIDValue != 0)
                {
                    sb.AppendLine($"[FAIL] Verify '{prefabPath}': Missing object reference on {comp.GetType().Name}.{prop.propertyPath}");
                    brokenRefs++;
                }
            }
        }

        bool allPass = ok && singleDevice && coreOk && runnerWired && colliderOk && noRootPlaceholder && partsOk && brokenRefs == 0;
        sb.AppendLine(allPass
            ? $"[PASS] Verified '{prefabPath}': 4 visual parts ({totalPartTris} tris), 1 IScriptableDevice (RobotController), 1 BoxCollider (0.85x0.95x0.85, {box.sharedMaterial.name}), MicroVoxelEntityLightSampler active, 0 missing scripts/refs."
            : $"[FAIL] Verify '{prefabPath}': singleDev={singleDevice}, core={coreOk}, runner={runnerWired}, col={colliderOk}(cnt={allColliders.Length}), noPlaceholder={noRootPlaceholder}, parts={partsOk}, brokenRefs={brokenRefs}");

        return allPass;
    }
}
