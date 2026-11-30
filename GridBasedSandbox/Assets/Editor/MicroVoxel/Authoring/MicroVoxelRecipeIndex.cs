using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelRecipeIndex — Local editor cache (Library/MicroVoxelRecipeIndex.json)
//  tracking recipe file hashes and compiled MicroVoxelModelAsset content hashes.
//
//  Provides:
//   • Incremental "Rebuild Changed Recipes" detection (skips unchanged recipes).
//   • Round-trip human edit protection: if an artist later hand-sculpts an
//     AI-generated MicroVoxelModelAsset in MicroVoxelModelerWindow, its content
//     hash diverges from the last-compiled hash, so "ifUnmodified" recipes refuse
//     to clobber manual edits unless forced.
// ─────────────────────────────────────────────────────────────────────────────

namespace MicroVoxelAuthoring
{
    public sealed class MicroVoxelRecipeIndexEntry
    {
        public string AssetName;
        public string RecipePath;
        public string RecipeSha256;
        public string ModelAssetPath;
        public string ModelContentHash;
    }

    public sealed class MicroVoxelRecipeIndex
    {
        private const string IndexPath = "Library/MicroVoxelRecipeIndex.json";

        private readonly Dictionary<string, MicroVoxelRecipeIndexEntry> _entries =
            new Dictionary<string, MicroVoxelRecipeIndexEntry>(StringComparer.OrdinalIgnoreCase);

        public static MicroVoxelRecipeIndex Load()
        {
            var idx = new MicroVoxelRecipeIndex();
            if (!File.Exists(IndexPath)) return idx;

            try
            {
                string raw = File.ReadAllText(IndexPath, Encoding.UTF8);
                if (!MiniJson.TryParse(raw, out JsonValue root, out _) || !root.IsObject)
                    return idx;

                if (!root.ObjectValue.TryGetValue("entries", out JsonValue entriesVal) || !entriesVal.IsArray)
                    return idx;

                for (int i = 0; i < entriesVal.ArrayValue.Count; i++)
                {
                    var ev = entriesVal.ArrayValue[i];
                    if (!ev.IsObject) continue;
                    var o = ev.ObjectValue;
                    string name = GetStr(o, "assetName");
                    if (string.IsNullOrEmpty(name)) continue;

                    idx._entries[name] = new MicroVoxelRecipeIndexEntry
                    {
                        AssetName        = name,
                        RecipePath       = GetStr(o, "recipePath"),
                        RecipeSha256     = GetStr(o, "recipeSha256"),
                        ModelAssetPath   = GetStr(o, "modelAssetPath"),
                        ModelContentHash = GetStr(o, "modelContentHash")
                    };
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MicroVoxelRecipeIndex] Failed to read {IndexPath}: {ex.Message}");
            }

            return idx;
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(IndexPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var list = new List<JsonValue>(_entries.Count);
                foreach (var kvp in _entries)
                {
                    var e = kvp.Value;
                    list.Add(new JsonValue(new Dictionary<string, JsonValue>
                    {
                        ["assetName"]        = new JsonValue(e.AssetName ?? ""),
                        ["recipePath"]       = new JsonValue(e.RecipePath ?? ""),
                        ["recipeSha256"]     = new JsonValue(e.RecipeSha256 ?? ""),
                        ["modelAssetPath"]   = new JsonValue(e.ModelAssetPath ?? ""),
                        ["modelContentHash"] = new JsonValue(e.ModelContentHash ?? "")
                    }));
                }

                var root = new JsonValue(new Dictionary<string, JsonValue>
                {
                    ["version"] = new JsonValue(1),
                    ["entries"] = new JsonValue(list)
                });

                File.WriteAllText(IndexPath, MiniJson.Serialize(root, indented: true), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MicroVoxelRecipeIndex] Failed to save {IndexPath}: {ex.Message}");
            }
        }

        public bool TryGet(string assetName, out MicroVoxelRecipeIndexEntry entry)
            => _entries.TryGetValue(assetName ?? "", out entry);

        public void Set(MicroVoxelRecipeIndexEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.AssetName)) return;
            _entries[entry.AssetName] = entry;
        }

        public static string ComputeTextSha256(string text)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
            return ToHex(hash);
        }

        /// <summary>
        /// Computes a deterministic SHA-256 hash over a <see cref="MicroVoxelModelAsset"/>'s
        /// sculpted geometry, palette, part hierarchy, pivots, face overrides, and rig settings.
        /// </summary>
        public static string ComputeModelContentHash(MicroVoxelModelAsset model)
        {
            if (model == null) return "";
            model.EnsureValid();

            using var ms = new MemoryStream(4096);
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

            bw.Write(model.resolution);
            bw.Write((int)model.outputMode);
            bw.Write((int)model.textureMode);
            bw.Write(model.enableMicroAO);
            bw.Write(model.attachScriptableRig);
            bw.Write(model.scriptableDeviceType ?? "");
            bw.Write(model.scriptableVariableName ?? "");

            bw.Write(model.palette.Count);
            for (int i = 0; i < model.palette.Count; i++)
            {
                Color32 c = model.palette[i];
                bw.Write(c.r); bw.Write(c.g); bw.Write(c.b); bw.Write(c.a);
                bw.Write(model.IsColorEmissive((byte)i));
            }

            bw.Write(model.parts.Count);
            for (int i = 0; i < model.parts.Count; i++)
            {
                var p = model.parts[i];
                bw.Write(p.partId);
                bw.Write(p.partName ?? "");
                bw.Write(p.parentPartId);
                bw.Write(Mathf.RoundToInt(p.pivot.x * 1000f));
                bw.Write(Mathf.RoundToInt(p.pivot.y * 1000f));
                bw.Write(Mathf.RoundToInt(p.pivot.z * 1000f));
                bw.Write(p.visible);

                byte[] vox = p.voxels ?? Array.Empty<byte>();
                bw.Write(vox.Length);
                bw.Write(vox);

                int ovCount = p.faceOverrides != null ? p.faceOverrides.Count : 0;
                bw.Write(ovCount);
                for (int j = 0; j < ovCount; j++)
                {
                    var fp = p.faceOverrides[j];
                    bw.Write(fp.voxelIndex);
                    bw.Write(fp.faceDir);
                    bw.Write(fp.colorIndex);
                }
            }

            bw.Flush();
            ms.Position = 0;
            using var sha = SHA256.Create();
            return ToHex(sha.ComputeHash(ms));
        }

        private static string GetStr(Dictionary<string, JsonValue> obj, string key)
            => obj.TryGetValue(key, out JsonValue v) && v.IsString ? v.StringValue : "";

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
