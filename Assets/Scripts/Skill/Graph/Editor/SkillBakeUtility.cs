using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// Edit-time tooling that compiles a <see cref="SkillGraphAsset"/> into a
    /// serialized <see cref="BakedSkillProgram"/> and stores it back on the asset, so
    /// the runtime loads a pre-baked program instead of baking at Awake.
    ///
    /// A source hash (over the authoring data, excluding the baked blob) guards
    /// against redundant work: <see cref="RebakeIfStale"/> skips assets whose graph
    /// hasn't changed. The hash is computed from a throwaway clone so the live asset
    /// is never mutated just to measure it.
    /// </summary>
    public static class SkillBakeUtility
    {
        /// <summary>Bakes <paramref name="asset"/> and persists the result. Always rebakes.</summary>
        public static bool Rebake(SkillGraphAsset asset)
        {
            if (asset == null) return false;

            string hash = ComputeSourceHash(asset);
            BakedSkillProgram baked = SkillBaker.BakeToAsset(asset, hash);
            if (baked == null) return false;

            asset.SetBaked(baked);
            EditorUtility.SetDirty(asset);
            return true;
        }

        /// <summary>Bakes only if the authoring graph changed since the last bake.</summary>
        public static bool RebakeIfStale(SkillGraphAsset asset)
        {
            if (asset == null) return false;

            string hash = ComputeSourceHash(asset);
            if (asset.Baked != null && !asset.Baked.IsEmpty && asset.Baked.SourceHash == hash)
                return false; // up to date

            BakedSkillProgram baked = SkillBaker.BakeToAsset(asset, hash);
            if (baked == null) return false;

            asset.SetBaked(baked);
            EditorUtility.SetDirty(asset);
            return true;
        }

        // ── Source hashing ──────────────────────────────────────────────────────

        /// <summary>
        /// Stable hash of the authoring data only. Clones the asset, clears the baked
        /// blob on the clone, and hashes its serialized JSON — so editing any authoring
        /// field (a damage multiplier, an edge, a node) changes the hash, but re-baking
        /// (which only writes the blob) does not.
        /// </summary>
        private static string ComputeSourceHash(SkillGraphAsset asset)
        {
            var clone = Object.Instantiate(asset);
            try
            {
                clone.SetBaked(null);
                string json = EditorJsonUtility.ToJson(clone, prettyPrint: false);
                using var md5 = MD5.Create();
                byte[] bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(json));
                var sb = new StringBuilder(bytes.Length * 2);
                foreach (byte b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
            finally
            {
                Object.DestroyImmediate(clone);
            }
        }

        // ── Menu ────────────────────────────────────────────────────────────────

        [MenuItem("ARPG/Rebake All Skills")]
        public static void RebakeAll()
        {
            string[] guids = AssetDatabase.FindAssets("t:SkillGraphAsset");
            int baked = 0;
            foreach (string guid in guids)
            {
                string path  = AssetDatabase.GUIDToAssetPath(guid);
                var    asset = AssetDatabase.LoadAssetAtPath<SkillGraphAsset>(path);
                if (asset != null && Rebake(asset)) baked++;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[SkillBake] Rebaked {baked}/{guids.Length} skill graph(s).");
        }
    }

    /// <summary>
    /// Re-bakes a <see cref="SkillGraphAsset"/> after import when its authoring graph
    /// changed. Deferred via <see cref="EditorApplication.delayCall"/> so the write
    /// happens after import settles; the source-hash guard prevents an import loop
    /// (the second import hashes equal and is skipped).
    /// </summary>
    public sealed class SkillGraphBakePostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(
            string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            foreach (string path in imported)
            {
                if (!path.EndsWith(".asset")) continue;
                if (AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(SkillGraphAsset)) continue;

                string captured = path;
                EditorApplication.delayCall += () =>
                {
                    var asset = AssetDatabase.LoadAssetAtPath<SkillGraphAsset>(captured);
                    if (asset != null && SkillBakeUtility.RebakeIfStale(asset))
                    {
                        AssetDatabase.SaveAssets();
                        Debug.Log($"[SkillBake] Auto-rebaked stale graph '{asset.name}'.");
                    }
                };
            }
        }
    }
}
