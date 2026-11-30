using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelBatchPipeline — Unified batch compiler for .mvrecipe.json and
//  .mvpack.json authoring assets, plus:
//   • Editor Menu commands under GridBasedSandbox > Micro-Voxel > ...
//   • Toggleable AssetPostprocessor (enabled by default) that auto-compiles
//     modified recipes/packs when Unity Editor is open (solving the
//     Temp/UnityLockfile live-editor workflow seamlessly).
//   • Machine-readable JSON build report at Logs/MicroVoxel/mv_build_report.json.
// ─────────────────────────────────────────────────────────────────────────────

namespace MicroVoxelAuthoring
{
    public sealed class MicroVoxelBatchReport
    {
        public bool                        Success;
        public string                      TimestampUtc;
        public long                        ElapsedMs;
        public string                      InputTarget;
        public int                         RecipesCompiled;
        public int                         RecipesSkipped;
        public int                         RecipesFailed;
        public List<RecipeCompileResult>   Recipes          = new List<RecipeCompileResult>();
        public List<WorldGenPackSummary>   WorldGenPacks    = new List<WorldGenPackSummary>();
        public List<string>                Errors           = new List<string>();
        public bool                        RanBackroomsVerify;
        public bool                        BackroomsVerifyPassed;
        public string                      BackroomsVerifyLog;

        public JsonValue ToJson()
        {
            var rArr = new List<JsonValue>(Recipes.Count);
            for (int i = 0; i < Recipes.Count; i++) rArr.Add(Recipes[i].ToJson());

            var wgArr = new List<JsonValue>(WorldGenPacks.Count);
            for (int i = 0; i < WorldGenPacks.Count; i++) wgArr.Add(WorldGenPacks[i].ToJson());

            var eArr = new List<JsonValue>(Errors.Count);
            for (int i = 0; i < Errors.Count; i++) eArr.Add(new JsonValue(Errors[i]));

            var dict = new Dictionary<string, JsonValue>
            {
                ["success"]         = new JsonValue(Success),
                ["timestampUtc"]    = new JsonValue(TimestampUtc ?? ""),
                ["elapsedMs"]       = new JsonValue(ElapsedMs),
                ["inputTarget"]     = new JsonValue(InputTarget ?? ""),
                ["recipesCompiled"] = new JsonValue(RecipesCompiled),
                ["recipesSkipped"]  = new JsonValue(RecipesSkipped),
                ["recipesFailed"]   = new JsonValue(RecipesFailed),
                ["recipes"]         = new JsonValue(rArr),
                ["worldGenPacks"]   = new JsonValue(wgArr),
                ["errors"]          = new JsonValue(eArr)
            };

            if (RanBackroomsVerify)
            {
                dict["backroomsVerification"] = new JsonValue(new Dictionary<string, JsonValue>
                {
                    ["passed"] = new JsonValue(BackroomsVerifyPassed),
                    ["log"]    = new JsonValue(BackroomsVerifyLog ?? "")
                });
            }

            return new JsonValue(dict);
        }
    }

    public sealed class WorldGenPackSummary
    {
        public string             PackId;
        public string             PackPath;
        public WorldGenBindReport BindReport;

        public JsonValue ToJson()
        {
            return new JsonValue(new Dictionary<string, JsonValue>
            {
                ["packId"]   = new JsonValue(PackId ?? ""),
                ["packPath"] = new JsonValue(PackPath ?? ""),
                ["result"]   = BindReport != null ? BindReport.ToJson() : JsonValue.Null
            });
        }
    }

    public static class MicroVoxelBatchPipeline
    {
        public const string RecipeExtension      = ".mvrecipe.json";
        public const string PackExtension        = ".mvpack.json";
        public const string DefaultReportPath    = "Logs/MicroVoxel/mv_build_report.json";
        public const string DefaultPreviewDir    = "Logs/MicroVoxel/previews";
        private const string AutoCompilePrefKey  = "GridBasedSandbox.MicroVoxel.AutoCompileRecipes";
        private const string AutoCompileMenuPath = "GridBasedSandbox/Micro-Voxel/Auto-Compile Recipes";

        internal static bool IsBuilding { get; private set; }

        public static bool AutoCompileEnabled
        {
            get => EditorPrefs.GetBool(AutoCompilePrefKey, true);
            set => EditorPrefs.SetBool(AutoCompilePrefKey, value);
        }

        // ── Editor Menu Entries ──────────────────────────────────────────────

        [MenuItem(AutoCompileMenuPath, false, 10)]
        private static void ToggleAutoCompileMenu()
        {
            AutoCompileEnabled = !AutoCompileEnabled;
            Menu.SetChecked(AutoCompileMenuPath, AutoCompileEnabled);
            Debug.Log($"[MicroVoxel] Auto-Compile Recipes on reimport: {(AutoCompileEnabled ? "ENABLED" : "DISABLED")}");
        }

        [MenuItem(AutoCompileMenuPath, true)]
        private static bool ToggleAutoCompileMenuValidate()
        {
            Menu.SetChecked(AutoCompileMenuPath, AutoCompileEnabled);
            return true;
        }

        [MenuItem("GridBasedSandbox/Micro-Voxel/Rebuild Changed Recipes", false, 21)]
        public static void RebuildChangedRecipesMenu()
        {
            var opts = new RecipeCompileOptions
            {
                OnlyIfRecipeChanged = true,
                ForceOverwrite      = false,
                GenerateQaSheets    = true
            };
            var report = BuildAllInProject(opts, DefaultReportPath, runBackroomsVerify: false);
            LogSummary(report);
        }

        [MenuItem("GridBasedSandbox/Micro-Voxel/Rebuild All Recipes (Force)", false, 22)]
        public static void RebuildAllRecipesForceMenu()
        {
            var opts = new RecipeCompileOptions
            {
                OnlyIfRecipeChanged = false,
                ForceOverwrite      = true,
                GenerateQaSheets    = true
            };
            var report = BuildAllInProject(opts, DefaultReportPath, runBackroomsVerify: false);
            LogSummary(report);
        }

        [MenuItem("GridBasedSandbox/Micro-Voxel/Open Last Build Report", false, 40)]
        private static void OpenBuildReportMenu()
        {
            if (File.Exists(DefaultReportPath))
                EditorUtility.OpenWithDefaultApp(Path.GetFullPath(DefaultReportPath));
            else
                Debug.LogWarning($"[MicroVoxel] No build report found at '{DefaultReportPath}'. Run a recipe build first.");
        }

        // ── Public Entry Points ──────────────────────────────────────────────

        public static MicroVoxelBatchReport BuildAllInProject(
            RecipeCompileOptions options = null,
            string reportPath = DefaultReportPath,
            bool runBackroomsVerify = false)
        {
            var packs   = FindFilesWithSuffix("Assets", PackExtension);
            var recipes = FindFilesWithSuffix("Assets", RecipeExtension);
            return BuildTargets(packs, recipes, "Assets (All)", options, reportPath, runBackroomsVerify);
        }

        public static MicroVoxelBatchReport BuildInputPath(
            string inputPath,
            RecipeCompileOptions options = null,
            string reportPath = DefaultReportPath,
            bool runBackroomsVerify = false)
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                return BuildAllInProject(options, reportPath, runBackroomsVerify);

            string norm = inputPath.Replace('\\', '/');
            var packs   = new List<string>();
            var recipes = new List<string>();

            if (Directory.Exists(norm))
            {
                packs.AddRange(FindFilesWithSuffix(norm, PackExtension));
                recipes.AddRange(FindFilesWithSuffix(norm, RecipeExtension));
            }
            else if (File.Exists(norm))
            {
                if (norm.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase))
                    packs.Add(norm);
                else if (norm.EndsWith(RecipeExtension, StringComparison.OrdinalIgnoreCase))
                    recipes.Add(norm);
                else
                {
                    var bad = new MicroVoxelBatchReport
                    {
                        Success      = false,
                        TimestampUtc = DateTime.UtcNow.ToString("O"),
                        InputTarget  = norm
                    };
                    bad.Errors.Add($"Unsupported input file '{norm}'. Expected *{RecipeExtension} or *{PackExtension}.");
                    WriteReport(bad, reportPath);
                    return bad;
                }
            }
            else
            {
                var missing = new MicroVoxelBatchReport
                {
                    Success      = false,
                    TimestampUtc = DateTime.UtcNow.ToString("O"),
                    InputTarget  = norm
                };
                missing.Errors.Add($"Input path not found: '{norm}'.");
                WriteReport(missing, reportPath);
                return missing;
            }

            return BuildTargets(packs, recipes, norm, options, reportPath, runBackroomsVerify);
        }

        public static MicroVoxelBatchReport BuildTargets(
            IReadOnlyList<string> packPaths,
            IReadOnlyList<string> standaloneRecipePaths,
            string targetLabel,
            RecipeCompileOptions options = null,
            string reportPath = DefaultReportPath,
            bool runBackroomsVerify = false)
        {
            options ??= new RecipeCompileOptions();
            options.DeferAssetDatabaseSave = true;

            var sw = Stopwatch.StartNew();
            var report = new MicroVoxelBatchReport
            {
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                InputTarget  = targetLabel ?? ""
            };

            if (IsBuilding)
            {
                report.Errors.Add("MicroVoxelBatchPipeline re-entrancy blocked.");
                return report;
            }

            IsBuilding = true;
            try
            {
                var index = MicroVoxelRecipeIndex.Load();
                var compiledRecipesByPath     = new Dictionary<string, RecipeCompileResult>(StringComparer.OrdinalIgnoreCase);
                var compiledBlocksBySlug      = new Dictionary<string, VoxelBlockType>(StringComparer.OrdinalIgnoreCase);
                var compiledMultiBlocksBySlug = new Dictionary<string, MicroVoxelMultiBlockTemplate>(StringComparer.OrdinalIgnoreCase);
                var compiledPrefabsBySlug     = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
                var compiledItemsBySlug       = new Dictionary<string, ItemData>(StringComparer.OrdinalIgnoreCase);

                // 1. Execute all packs (compiles pack recipes first, then binds worldGen by logical slug)
                if (packPaths != null)
                {
                    for (int i = 0; i < packPaths.Count; i++)
                    {
                        ProcessPackFile(
                            packPaths[i], index, options,
                            compiledRecipesByPath, compiledBlocksBySlug,
                            compiledMultiBlocksBySlug, compiledPrefabsBySlug, compiledItemsBySlug,
                            report);
                    }
                }

                // 2. Execute any standalone recipes not already compiled by a pack
                if (standaloneRecipePaths != null)
                {
                    for (int i = 0; i < standaloneRecipePaths.Count; i++)
                    {
                        string rPath = NormalizePath(standaloneRecipePaths[i]);
                        if (compiledRecipesByPath.ContainsKey(rPath)) continue;

                        CompileAndTrackRecipe(
                            rPath, index, options,
                            compiledRecipesByPath, compiledBlocksBySlug,
                            compiledMultiBlocksBySlug, compiledPrefabsBySlug, compiledItemsBySlug,
                            report);
                    }
                }

                // 3. Single batched AssetDatabase save + refresh + index persist
                index.Save();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                // 4. Refresh live runtime custom block cache if currently in Play Mode
                if (Application.isPlaying && VoxelWorldManager.Instance != null)
                    VoxelWorldManager.Instance.RefreshCustomBlockCache();

                // 5. Optional automated Backrooms connectivity & determinism verification gate
                if (runBackroomsVerify)
                {
                    report.RanBackroomsVerify    = true;
                    report.BackroomsVerifyPassed = BackroomsPhase3Verifier.RunAllTests(out string verifyLog);
                    report.BackroomsVerifyLog    = verifyLog;
                    if (!report.BackroomsVerifyPassed)
                        report.Errors.Add("BackroomsPhase3Verifier failed after world-gen wiring. See backroomsVerification.log.");
                }

                bool worldGenOk = true;
                for (int i = 0; i < report.WorldGenPacks.Count; i++)
                {
                    if (report.WorldGenPacks[i].BindReport != null && report.WorldGenPacks[i].BindReport.Errors.Count > 0)
                        worldGenOk = false;
                }

                report.Success = report.Errors.Count == 0 && report.RecipesFailed == 0 && worldGenOk;
            }
            catch (Exception ex)
            {
                report.Success = false;
                report.Errors.Add($"Unhandled exception during batch build: {ex}");
            }
            finally
            {
                sw.Stop();
                report.ElapsedMs = sw.ElapsedMilliseconds;
                IsBuilding = false;
            }

            WriteReport(report, reportPath);
            return report;
        }

        // ── Pack Execution ───────────────────────────────────────────────────

        private static void ProcessPackFile(
            string rawPackPath,
            MicroVoxelRecipeIndex index,
            RecipeCompileOptions options,
            Dictionary<string, RecipeCompileResult> compiledRecipesByPath,
            Dictionary<string, VoxelBlockType> compiledBlocksBySlug,
            Dictionary<string, MicroVoxelMultiBlockTemplate> compiledMultiBlocksBySlug,
            Dictionary<string, GameObject> compiledPrefabsBySlug,
            Dictionary<string, ItemData> compiledItemsBySlug,
            MicroVoxelBatchReport report)
        {
            string packPath = NormalizePath(rawPackPath);
            if (!File.Exists(packPath))
            {
                report.Errors.Add($"Pack file not found: '{packPath}'");
                return;
            }

            string rawJson = File.ReadAllText(packPath, Encoding.UTF8);
            if (!MiniJson.TryParse(rawJson, out JsonValue rootVal, out string parseErr))
            {
                report.Errors.Add($"{packPath}: {parseErr}");
                return;
            }
            if (!rootVal.IsObject)
            {
                report.Errors.Add($"{packPath}: Pack root must be a JSON object.");
                return;
            }

            var packErrors = new List<string>();
            var pr = new JsonObjectReader(rootVal.ObjectValue, packPath, packErrors);

            int schemaVer = pr.GetInt("schemaVersion", 1);
            if (schemaVer != 1)
                packErrors.Add($"{packPath}.schemaVersion: Unsupported schemaVersion {schemaVer} (expected 1).");

            string packId = pr.GetString("packId", required: true);
            var recipesArr = pr.GetArray("recipes", required: false);
            var worldGenObj = pr.GetObject("worldGen", required: false);
            pr.AllowKey("notes");
            pr.ValidateNoUnknownKeys();

            if (packErrors.Count > 0)
            {
                report.Errors.AddRange(packErrors);
                return;
            }

            string packDir = NormalizePath(Path.GetDirectoryName(packPath) ?? "");

            // Compile every recipe referenced by this pack first
            if (recipesArr != null)
            {
                for (int i = 0; i < recipesArr.Count; i++)
                {
                    if (!recipesArr[i].IsString)
                    {
                        report.Errors.Add($"{packPath}.recipes[{i}]: Expected recipe path string.");
                        continue;
                    }

                    string entryPath = NormalizePath(recipesArr[i].StringValue);
                    string resolvedPath = File.Exists(entryPath)
                        ? entryPath
                        : NormalizePath(Path.Combine(packDir, entryPath));

                    if (!compiledRecipesByPath.ContainsKey(resolvedPath))
                    {
                        CompileAndTrackRecipe(
                            resolvedPath, index, options,
                            compiledRecipesByPath, compiledBlocksBySlug,
                            compiledMultiBlocksBySlug, compiledPrefabsBySlug, compiledItemsBySlug,
                            report);
                    }
                }
            }

            // Apply worldGen bindings using freshly compiled blocks, multi-blocks, entities + project catalog
            if (worldGenObj != null)
            {
                WorldGenBindReport wgRep = MicroVoxelWorldGenBinder.ApplyWorldGenSection(
                    worldGenObj, packId.Trim(),
                    compiledBlocksBySlug,
                    compiledMultiBlocksBySlug,
                    compiledPrefabsBySlug,
                    compiledItemsBySlug);

                report.WorldGenPacks.Add(new WorldGenPackSummary
                {
                    PackId     = packId.Trim(),
                    PackPath   = packPath,
                    BindReport = wgRep
                });
            }
        }

        private static void CompileAndTrackRecipe(
            string recipePath,
            MicroVoxelRecipeIndex index,
            RecipeCompileOptions options,
            Dictionary<string, RecipeCompileResult> compiledRecipesByPath,
            Dictionary<string, VoxelBlockType> compiledBlocksBySlug,
            Dictionary<string, MicroVoxelMultiBlockTemplate> compiledMultiBlocksBySlug,
            Dictionary<string, GameObject> compiledPrefabsBySlug,
            Dictionary<string, ItemData> compiledItemsBySlug,
            MicroVoxelBatchReport report)
        {
            RecipeCompileResult res = MicroVoxelRecipeCompiler.CompileRecipeFile(recipePath, index, options);
            compiledRecipesByPath[recipePath] = res;
            report.Recipes.Add(res);

            if (!res.Success)
            {
                report.RecipesFailed++;
            }
            else if (res.Status == "compiled")
            {
                report.RecipesCompiled++;
            }
            else
            {
                report.RecipesSkipped++;
            }

            if (!string.IsNullOrEmpty(res.AssetName))
            {
                if (res.ExportedBlockType != null)
                    compiledBlocksBySlug[res.AssetName] = res.ExportedBlockType;
                if (res.ExportedMultiBlockTemplate != null)
                    compiledMultiBlocksBySlug[res.AssetName] = res.ExportedMultiBlockTemplate;
                if (res.ExportedPrefab != null)
                    compiledPrefabsBySlug[res.AssetName] = res.ExportedPrefab;
                if (res.ExportedItemData != null)
                    compiledItemsBySlug[res.AssetName] = res.ExportedItemData;
            }
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static List<string> FindFilesWithSuffix(string rootDir, string suffix)
        {
            var results = new List<string>();
            if (!Directory.Exists(rootDir)) return results;

            string[] files = Directory.GetFiles(rootDir, "*" + suffix, SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
                results.Add(NormalizePath(files[i]));
            return results;
        }

        private static string NormalizePath(string path)
            => string.IsNullOrEmpty(path) ? "" : path.Replace('\\', '/');

        private static void WriteReport(MicroVoxelBatchReport report, string reportPath)
        {
            if (string.IsNullOrEmpty(reportPath)) return;
            try
            {
                string dir = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(reportPath, MiniJson.Serialize(report.ToJson(), indented: true), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MicroVoxel] Failed to write build report to '{reportPath}': {ex.Message}");
            }
        }

        public static void LogSummary(MicroVoxelBatchReport report)
        {
            if (report == null) return;
            string status = report.Success ? "SUCCEEDED" : "FAILED";
            string msg =
                $"[MicroVoxelBatch] {status} in {report.ElapsedMs} ms — " +
                $"Compiled: {report.RecipesCompiled}, Skipped: {report.RecipesSkipped}, Failed: {report.RecipesFailed}, " +
                $"WorldGen Packs: {report.WorldGenPacks.Count}. Report: {DefaultReportPath}";

            if (report.Success)
                Debug.Log(msg);
            else
                Debug.LogError(msg);

            for (int i = 0; i < report.Errors.Count; i++)
                Debug.LogError($"[MicroVoxelBatch] Error: {report.Errors[i]}");

            for (int i = 0; i < report.Recipes.Count; i++)
            {
                var r = report.Recipes[i];
                for (int w = 0; w < r.Warnings.Count; w++)
                    Debug.LogWarning($"[MicroVoxelBatch] [{r.AssetName}] Warning: {r.Warnings[w]}");
                for (int e = 0; e < r.Errors.Count; e++)
                    Debug.LogError($"[MicroVoxelBatch] [{r.RecipePath}] Error: {r.Errors[e]}");
            }

            for (int i = 0; i < report.WorldGenPacks.Count; i++)
            {
                var wg = report.WorldGenPacks[i].BindReport;
                if (wg == null) continue;
                for (int w = 0; w < wg.Warnings.Count; w++)
                    Debug.LogWarning($"[MicroVoxelBatch] [WorldGen:{report.WorldGenPacks[i].PackId}] Warning: {wg.Warnings[w]}");
                for (int e = 0; e < wg.Errors.Count; e++)
                    Debug.LogError($"[MicroVoxelBatch] [WorldGen:{report.WorldGenPacks[i].PackId}] Error: {wg.Errors[e]}");
            }
        }
    }

    // ── Auto-Compile AssetPostprocessor (Open-Editor Live Workflow) ──────────

    internal sealed class MicroVoxelRecipePostprocessor : AssetPostprocessor
    {
        private static readonly HashSet<string> PendingPacks   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> PendingRecipes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _scheduled;

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (Application.isBatchMode || MicroVoxelBatchPipeline.IsBuilding) return;
            if (!MicroVoxelBatchPipeline.AutoCompileEnabled) return;

            bool queuedAny = false;
            if (importedAssets != null)
            {
                for (int i = 0; i < importedAssets.Length; i++)
                {
                    string p = importedAssets[i];
                    if (string.IsNullOrEmpty(p)) continue;

                    if (p.EndsWith(MicroVoxelBatchPipeline.PackExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        PendingPacks.Add(p);
                        queuedAny = true;
                    }
                    else if (p.EndsWith(MicroVoxelBatchPipeline.RecipeExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        PendingRecipes.Add(p);
                        queuedAny = true;
                    }
                }
            }

            if (queuedAny && !_scheduled)
            {
                _scheduled = true;
                EditorApplication.delayCall += FlushPendingAutoCompile;
            }
        }

        private static void FlushPendingAutoCompile()
        {
            _scheduled = false;
            if (MicroVoxelBatchPipeline.IsBuilding || !MicroVoxelBatchPipeline.AutoCompileEnabled)
            {
                PendingPacks.Clear();
                PendingRecipes.Clear();
                return;
            }

            var packs   = new List<string>(PendingPacks);
            var recipes = new List<string>(PendingRecipes);
            PendingPacks.Clear();
            PendingRecipes.Clear();

            if (packs.Count == 0 && recipes.Count == 0) return;

            var opts = new RecipeCompileOptions
            {
                OnlyIfRecipeChanged = false,
                ForceOverwrite      = false, // Respects human edits in MicroVoxelModelerWindow!
                GenerateQaSheets    = true
            };

            var report = MicroVoxelBatchPipeline.BuildTargets(
                packs, recipes,
                targetLabel: "Auto-Compile (AssetPostprocessor)",
                options: opts,
                reportPath: MicroVoxelBatchPipeline.DefaultReportPath,
                runBackroomsVerify: false);

            MicroVoxelBatchPipeline.LogSummary(report);
        }
    }
}
