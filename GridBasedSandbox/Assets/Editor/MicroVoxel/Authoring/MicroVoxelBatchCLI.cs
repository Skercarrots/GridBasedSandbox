using System;
using MicroVoxelAuthoring;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelBatchCLI — Global-namespace headless Unity CLI entrypoint for
//  batch-compiling declarative .mvrecipe.json & .mvpack.json assets.
//
//  Example invocation (Unity closed):
//    Unity.exe -batchmode -nographics -quit -projectPath "." \
//      -executeMethod MicroVoxelBatchCLI.Run \
//      -mvInput "Assets/Data/MicroVoxelRecipes/backrooms_props.mvpack.json" \
//      -mvReport "Logs/MicroVoxel/mv_build_report.json" \
//      -mvVerifyBackrooms
// ─────────────────────────────────────────────────────────────────────────────

public static class MicroVoxelBatchCLI
{
    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();

        string inputPath   = GetArgValue(args, "-mvInput", null);
        string reportPath  = GetArgValue(args, "-mvReport", MicroVoxelBatchPipeline.DefaultReportPath);
        string previewDir  = GetArgValue(args, "-mvPreviewDir", MicroVoxelBatchPipeline.DefaultPreviewDir);
        bool force         = HasFlag(args, "-mvForce");
        bool incremental   = HasFlag(args, "-mvIncremental");
        bool noQaSheets    = HasFlag(args, "-mvNoQaSheets");
        bool verifyBack    = HasFlag(args, "-mvVerifyBackrooms");

        var opts = new RecipeCompileOptions
        {
            QaPreviewDir          = previewDir,
            GenerateQaSheets      = !noQaSheets,
            UseSoftwareThumbnails = true,
            ForceOverwrite        = force,
            OnlyIfRecipeChanged   = incremental && !force,
            DeferAssetDatabaseSave = true
        };

        Debug.Log($"[MicroVoxelBatchCLI] Starting headless build (input='{inputPath ?? "<all>"}', report='{reportPath}', force={force}, verifyBackrooms={verifyBack})");

        MicroVoxelBatchReport report = MicroVoxelBatchPipeline.BuildInputPath(
            inputPath, opts, reportPath, runBackroomsVerify: verifyBack);

        MicroVoxelBatchPipeline.LogSummary(report);

        if (Application.isBatchMode)
            EditorApplication.Exit(report.Success ? 0 : 1);
    }

    private static string GetArgValue(string[] args, string flag, string defaultValue)
    {
        if (args == null) return defaultValue;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return defaultValue;
    }

    private static bool HasFlag(string[] args, string flag)
    {
        if (args == null) return false;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
