#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

/*
 * JSON SCHEMA  (paste into an AI system prompt to enable skill authoring)
 * ────────────────────────────────────────────────────────────────────────
 * {
 *   "id":          "BasicShot",        // internal id, no spaces
 *   "displayName": "Basic Shot",
 *   "cooldown":    0.5,                // seconds (0 = governed by attack speed)
 *   "maxCharges":  1,
 *   "targeting":   "Forward",          // Forward | Targeted | Self | Positional
 *   "tags":        ["Projectile"],     // SkillTag values (see enum list below)
 *   "nodes": [
 *     { "type": "Event",          "id": "n1", "trigger": "OnActivate" },
 *     { "type": "SpawnProjectile","id": "n2", "defaultCount": 1, "defaultSpread": 0.0, "formation": "Arc", "spawnOrigin": "Muzzle" }, // assign the ProjectileSpec in the Inspector
 *     // speed/lifetime/pierce/despawn live on the ProjectileSpec asset; Target Nearest wires into the "target" port
 *     { "type": "DealDamage",     "id": "d1", "defaultMultiplier": 1.5 },
 *     { "type": "ApplyStatus",    "id": "a1", "tag": "Stunned", "defaultDuration": 2.0, "stacking": "Refresh", "applyToTarget": true },
 *     { "type": "RemoveStatus",   "id": "r1", "tag": "Slowed",  "removeFromTarget": false },
 *     { "type": "Effect",         "id": "e1", "effectType": "ModifyStats", "stat": "MoveSpeed", "flat": 0.0, "multiplier": 2.0, "duration": 3.0 },
 *     { "type": "Delay",          "id": "dl", "delay": 0.3 },
 *     { "type": "Branch",         "id": "br" },
 *     { "type": "Sequence",       "id": "sq", "outputCount": 3 },
 *     { "type": "Parallel",       "id": "pl", "outputCount": 2 },
 *     { "type": "Constant",       "id": "c1", "value": 2.0 },
 *     { "type": "GetPlayerStat",  "id": "ps", "stat": "Damage" },
 *     { "type": "GetTargetStat",  "id": "ts", "stat": "MaxHealth" },
 *     { "type": "Arithmetic",     "id": "m1", "op": "Multiply" },
 *     { "type": "TargetHasStatus","id": "th", "tag": "Burning" },
 *     { "type": "Chance",         "id": "ch", "probability": 0.25 },
 *     { "type": "Compare",        "id": "cm", "op": "Greater" },
 *     { "type": "ProjectileHook", "id": "h1", "hook": "OnHit" }
 *   ],
 *   "edges": [
 *     { "from": "n1.out", "to": "n2.in" }
 *   ]
 * }
 *
 * Projectile/melee hooks live in the SAME flat node+edge list: wire a spawn/melee node's hook port
 * (e.g. SpawnProjectileFromPool.hookOnHit) to a ProjectileHook/MeleeHitHook node and chain effects
 * from there. There is no separate "subGraphs" section.
 *
 * PORT IDs per node type:
 *   Event                   out
 *   DealDamage              in  targets  multiplier  out
 *   ApplyStatus             in  duration  out
 *   RemoveStatus            in  out
 *   SpawnProjectileFromPool in  pool  spec  count  spread  spacing  target  out
 *                             hookOnHit  hookOnWall  hookOnMiss  hookOnMaxDistance  hookOnDistanceTraveled  hookOnTimeTraveled
 *   CreateObjectPool        in  out  pool
 *   ProjectileHook          in  out  target  projectile
 *   Delay                   in  duration  out
 *   Branch                  in  cond  true  false
 *   Sequence/Parallel       in  out0  out1  out2  …
 *   Constant                value
 *   GetPlayerStat           value
 *   GetTargetStat           value
 *   GetStatusStackCount     value
 *   GetVariable             value
 *   Arithmetic              a  b  value
 *   TargetHasStatus         result  (Bool — connect to Branch.cond)
 *   HitHasTag               result  (Bool — connect to Branch.cond)
 *   Chance                  result  (Bool — connect to Branch.cond)
 *   Compare                 a  b  result  (Bool — connect to Branch.cond)
 *
 * ENUM QUICK-REF:
 *   SkillTrigger:   OnActivate | OnTick | OnEnd | OnInit | OnHit | OnMiss | OnDeath | OnRespawn  (only OnActivate + OnInit execute today)
 *   SkillTargeting: Forward | Targeted | Self | Positional
 *   SkillTag:       Projectile | Melee | Spell | Movement | Area | Fire | Cold | Physical | Lightning | Burst
 *   StatusTag:      LostControl | Stunned | Hasted | Slowed | Burning | Shocked | Bleeding | Frozen
 *   CombatTag:      Player | Enemy | Ally | Destructible | Volume
 *   StatusStacking: Refresh | Stack | Ignore
 *   StatType:       Damage | AttackSpeed | MaxHealth | HealthRegen | MoveSpeed
 *   ArithOp:        Add | Subtract | Multiply | Divide | Min | Max
 *   CompareOp:      Less | LessOrEqual | Greater | GreaterOrEqual | Equal | NotEqual
 *   ProjectileHook: OnHit | OnMiss | OnMaxDistanceReached | OnDistanceTraveled | OnTimeTraveled | OnHitWall
 * ────────────────────────────────────────────────────────────────────────
 */

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// Converts <see cref="SkillGraphAsset"/> ↔ JSON for AI skill authoring.
    /// See the schema comment block above for the full format reference.
    ///
    /// Unity Object fields (prefabs, sprites, clips) are silently skipped on both
    /// export and import — developers assign them after import via the Inspector or
    /// the Skill Graph Editor.
    ///
    /// Menu: ARPG / Skill Graph / Export Selected to JSON
    ///        ARPG / Skill Graph / Import JSON into Selected
    ///        ARPG / Skill Graph / New Graph from JSON
    /// </summary>
    public static class SkillGraphSerializer
    {
        // ─────────────────────────────────────────── type registry ──

        // Short alias (class name without "Node" suffix) ↔ Type
        private static readonly Dictionary<string, Type> s_nodeByAlias;
        private static readonly Dictionary<Type, string> s_nodeToAlias;

        static SkillGraphSerializer()
        {
            s_nodeByAlias = new(StringComparer.OrdinalIgnoreCase);
            s_nodeToAlias = new();

            foreach (Type t in TypeCache.GetTypesDerivedFrom<SkillNode>())
            {
                if (t.IsAbstract || t.IsGenericTypeDefinition) continue;
                string alias = Strip(t.Name, "Node");
                s_nodeByAlias[alias] = t;
                s_nodeToAlias[t]     = alias;
            }

        }

        private static string Strip(string name, string suffix)
            => name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name;

        // ───────────────────────────────────────────────── export ──

        /// <summary>Serializes <paramref name="asset"/> to an indented JSON string.</summary>
        public static string ToJson(SkillGraphAsset asset)
        {
            var root = new JObject
            {
                ["id"]          = asset.Id,
                ["displayName"] = asset.DisplayName,
                ["cooldown"]    = asset.Cooldown,
                ["maxCharges"]  = asset.MaxCharges,
                ["targeting"]   = asset.Targeting.ToString(),
                ["tags"]        = TagsArray(asset.Tags),
                ["nodes"]       = NodesArray(asset.Nodes),
                ["edges"]       = EdgesArray(asset.Edges),
            };

            // Hook chains are encoded as regular edges in the main graph
            // (SpawnProjectile.hookOnHit → ProjectileHook.in, etc.) — no subGraphs key needed.

            return root.ToString(Formatting.Indented);
        }

        private static JArray TagsArray(IReadOnlyList<SkillTag> tags)
        {
            var arr = new JArray();
            foreach (var t in tags) arr.Add(t.ToString());
            return arr;
        }

        private static JArray NodesArray(List<SkillNode> nodes)
        {
            var arr = new JArray();
            if (nodes == null) return arr;
            foreach (SkillNode n in nodes)
                if (n != null) arr.Add(NodeObject(n));
            return arr;
        }

        private static JObject NodeObject(SkillNode node)
        {
            s_nodeToAlias.TryGetValue(node.GetType(), out string alias);
            var obj = new JObject
            {
                ["type"] = alias ?? node.GetType().Name,
                ["id"]   = node.Guid,
                ["x"]    = node.Position.x,
                ["y"]    = node.Position.y,
            };

            AppendFields(node, obj);
            return obj;
        }

        /// <summary>
        /// Walks [SerializeField] / [SerializeReference] private fields on
        /// <paramref name="target"/> and appends them as JSON properties.
        /// Skips [HideInInspector] (guid, position, subGraphId) and Unity Objects.
        /// </summary>
        private static void AppendFields(object target, JObject obj)
        {
            for (Type t = target.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (!f.IsDefined(typeof(SerializeField), false) &&
                        !f.IsDefined(typeof(SerializeReference), false)) continue;
                    if (f.IsDefined(typeof(HideInInspector), false)) continue;
                    if (typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType)) continue;

                    JToken jt = ToJToken(f.GetValue(target), f.FieldType);
                    if (jt != null) obj[f.Name] = jt;
                }
            }
        }

        private static JToken ToJToken(object value, Type type)
        {
            if (value == null) return null;
            if (type == typeof(float))  return new JValue((float)value);
            if (type == typeof(double)) return new JValue((double)value);
            if (type == typeof(int))    return new JValue((int)value);
            if (type == typeof(bool))   return new JValue((bool)value);
            if (type == typeof(string)) return new JValue((string)value);
            if (type.IsEnum)            return new JValue(value.ToString());
            if (type == typeof(Vector2)) { var v = (Vector2)value; return new JArray { v.x, v.y }; }
            if (type == typeof(Vector3)) { var v = (Vector3)value; return new JArray { v.x, v.y, v.z }; }
            return null;
        }

        private static JArray EdgesArray(List<NodeEdge> edges)
        {
            var arr = new JArray();
            if (edges == null) return arr;
            foreach (NodeEdge e in edges)
                arr.Add(new JObject
                {
                    ["from"] = $"{e.FromNode}.{e.FromPort}",
                    ["to"]   = $"{e.ToNode}.{e.ToPort}",
                });
            return arr;
        }


        // ───────────────────────────────────────────────── import ──

        /// <summary>
        /// Parses <paramref name="json"/> and fully replaces the content of
        /// <paramref name="asset"/>. Unity Object fields default to null and must
        /// be assigned afterwards in the Inspector or Graph Editor.
        /// </summary>
        public static bool FromJson(string json, SkillGraphAsset asset)
        {
            JObject root;
            try { root = JObject.Parse(json); }
            catch (Exception ex)
            {
                Debug.LogError($"[SkillGraphSerializer] JSON parse error: {ex.Message}");
                return false;
            }

            Undo.RecordObject(asset, "Import Skill Graph JSON");

            PF(asset, "id",         (string)root["id"]         ?? asset.Id);
            PF(asset, "displayName",(string)root["displayName"] ?? asset.DisplayName);
            PF(asset, "cooldown",   root["cooldown"]?.Value<float>() ?? 0f);
            PF(asset, "maxCharges", Mathf.Max(1, root["maxCharges"]?.Value<int>() ?? 1));

            if (Enum.TryParse<SkillTargeting>((string)root["targeting"], out var tgt))
                PF(asset, "targeting", tgt);

            var tags = new List<SkillTag>();
            foreach (JToken tn in EachItem(root["tags"]))
                if (Enum.TryParse<SkillTag>((string)tn, out var tag)) tags.Add(tag);
            PF(asset, "tags", tags);

            // Nodes — build AI-id → GUID map used to resolve edge endpoints.
            var idMap = new Dictionary<string, string>();
            var nodes = ImportNodes(root["nodes"] as JArray, idMap);
            PF(asset, "nodes", nodes);
            PF(asset, "edges", ImportEdges(root["edges"] as JArray, idMap));

            EditorUtility.SetDirty(asset);

            // Hook chains are expressed as regular edges (SpawnProjectile.hookOnHit →
            // ProjectileHook.in), so they are already captured in the edges list above.
            Debug.Log($"[SkillGraphSerializer] Imported '{asset.name}': " +
                      $"{nodes.Count} nodes, {asset.Edges.Count} edges.");
            return true;
        }

        private static List<SkillNode> ImportNodes(JArray arr, Dictionary<string, string> idMap)
        {
            var list = new List<SkillNode>();
            if (arr == null) return list;

            int col = 0, row = 0;
            foreach (JToken jt in arr)
            {
                string alias = (string)jt["type"];
                if (alias == null || !s_nodeByAlias.TryGetValue(alias, out Type nodeType))
                {
                    Debug.LogWarning($"[SkillGraphSerializer] Unknown node type '{alias}' — skipped.");
                    continue;
                }

                var node = (SkillNode)Activator.CreateInstance(nodeType);

                // Map AI-assigned id to the node's stable GUID.
                // Round-trip: if the AI echoes back an exported GUID, reuse it so
                // downstream edge endpoints stay stable.
                string aiId = (string)jt["id"] ?? node.Guid;
                if (IsGuidish(aiId)) PF(node, "guid", aiId);
                idMap[aiId] = node.Guid;

                // Position: explicit if provided, else auto-cascade grid.
                JToken xTok = jt["x"], yTok = jt["y"];
                if (xTok != null && yTok != null)
                {
                    node.Position = new Vector2(xTok.Value<float>(), yTok.Value<float>());
                }
                else
                {
                    node.Position = new Vector2(col * 280f, row * 160f);
                    col++;
                    if (col > 5) { col = 0; row++; }
                }

                PopFields(node, jt as JObject);

                list.Add(node);
            }
            return list;
        }

        private static void PopFields(object target, JObject json)
        {
            if (json == null) return;
            for (Type t = target.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (!f.IsDefined(typeof(SerializeField), false) &&
                        !f.IsDefined(typeof(SerializeReference), false)) continue;
                    if (f.IsDefined(typeof(HideInInspector), false)) continue;
                    if (typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType)) continue;

                    JToken val = json[f.Name];
                    if (val == null) continue;

                    object result = FromJToken(val, f.FieldType);
                    if (result != null) f.SetValue(target, result);
                }
            }
        }

        private static object FromJToken(JToken tok, Type type)
        {
            try
            {
                if (type == typeof(float))  return tok.Value<float>();
                if (type == typeof(int))    return tok.Value<int>();
                if (type == typeof(bool))   return tok.Value<bool>();
                if (type == typeof(string)) return tok.Value<string>();
                if (type.IsEnum)
                    return Enum.TryParse(type, tok.Value<string>(), ignoreCase: true, out var e) ? e : null;
                if (type == typeof(Vector2) && tok is JArray a2 && a2.Count >= 2)
                    return new Vector2(a2[0].Value<float>(), a2[1].Value<float>());
                if (type == typeof(Vector3) && tok is JArray a3 && a3.Count >= 3)
                    return new Vector3(a3[0].Value<float>(), a3[1].Value<float>(), a3[2].Value<float>());
            }
            catch { }
            return null;
        }

        private static List<NodeEdge> ImportEdges(JArray arr, Dictionary<string, string> idMap)
        {
            var list = new List<NodeEdge>();
            if (arr == null) return list;
            foreach (JToken jt in arr)
            {
                if (!SplitEdge((string)jt["from"], idMap, out string fn, out string fp)) continue;
                if (!SplitEdge((string)jt["to"],   idMap, out string tn, out string tp)) continue;
                list.Add(new NodeEdge(fn, fp, tn, tp));
            }
            return list;
        }

        private static bool SplitEdge(string spec, Dictionary<string, string> idMap,
                                       out string guid, out string port)
        {
            guid = port = null;
            if (spec == null) return false;
            int dot = spec.LastIndexOf('.');
            if (dot < 0) return false;
            port = spec[(dot + 1)..];
            return idMap.TryGetValue(spec[..dot], out guid);
        }

        // ──────────────────────────────────────────────── clipboard ──

        /// <summary>
        /// Serializes a single node for the GraphView clipboard: its type alias,
        /// canvas position, current GUID (as <c>id</c>, used to remap edges on paste)
        /// and all authoring fields. Reuses the same field walk as JSON export.
        /// </summary>
        public static JObject NodeToClipboard(SkillNode node) => NodeObject(node);

        /// <summary>
        /// Reconstructs a node from a clipboard JObject produced by
        /// <see cref="NodeToClipboard"/>. The node gets a fresh GUID; the original
        /// GUID is returned via <paramref name="originalId"/> so the caller can remap
        /// edge endpoints. Returns null for an unknown node type.
        /// </summary>
        public static SkillNode NodeFromClipboard(JObject obj, out string originalId)
        {
            originalId = (string)obj?["id"];

            string alias = (string)obj?["type"];
            if (alias == null || !s_nodeByAlias.TryGetValue(alias, out Type nodeType))
                return null;

            var node = (SkillNode)Activator.CreateInstance(nodeType); // fresh GUID

            JToken x = obj["x"], y = obj["y"];
            if (x != null && y != null)
                node.Position = new Vector2(x.Value<float>(), y.Value<float>());

            PopFields(node, obj);
            return node;
        }

        // ─────────────────────────────────────────────────── helpers ──

        private static IEnumerable<JToken> EachItem(JToken tok)
            => tok is JArray a ? a : Enumerable.Empty<JToken>();

        // True when the string looks like our exported GUID (32 hex chars, no dashes).
        private static bool IsGuidish(string s)
            => s.Length == 32 && s.All(c => (c >= '0' && c <= '9') ||
                                             (c >= 'a' && c <= 'f') ||
                                             (c >= 'A' && c <= 'F'));

        // Walks the inheritance chain to set a private/protected field by name.
        private static void PF(object target, string field, object value)
        {
            for (Type t = target.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(field,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                if (f != null) { f.SetValue(target, value); return; }
            }
        }

        // ─────────────────────────────────────────────────── menus ──

        [MenuItem("ARPG/Skill Graph/Export Selected to JSON")]
        private static void MenuExport()
        {
            var asset = Selection.activeObject as SkillGraphAsset;
            if (asset == null)
            {
                EditorUtility.DisplayDialog("Export Skill Graph",
                    "Select a SkillGraphAsset in the Project window first.", "OK");
                return;
            }
            string path = EditorUtility.SaveFilePanel(
                "Export Skill Graph as JSON", "", asset.name + ".json", "json");
            if (string.IsNullOrEmpty(path)) return;
            File.WriteAllText(path, ToJson(asset), Encoding.UTF8);
            Debug.Log($"[SkillGraphSerializer] Exported '{asset.name}' → {path}");
        }

        [MenuItem("ARPG/Skill Graph/Import JSON into Selected")]
        private static void MenuImport()
        {
            var asset = Selection.activeObject as SkillGraphAsset;
            if (asset == null)
            {
                EditorUtility.DisplayDialog("Import Skill Graph JSON",
                    "Select a SkillGraphAsset to overwrite first.", "OK");
                return;
            }
            string path = EditorUtility.OpenFilePanel("Import Skill Graph JSON", "", "json");
            if (string.IsNullOrEmpty(path)) return;
            if (FromJson(File.ReadAllText(path, Encoding.UTF8), asset))
                AssetDatabase.SaveAssets();
        }

        [MenuItem("ARPG/Skill Graph/New Graph from JSON")]
        private static void MenuNewFromJson()
        {
            string jsonPath = EditorUtility.OpenFilePanel("Open Skill Graph JSON", "", "json");
            if (string.IsNullOrEmpty(jsonPath)) return;

            string savePath = EditorUtility.SaveFilePanelInProject(
                "Save New Skill Graph Asset",
                Path.GetFileNameWithoutExtension(jsonPath),
                "asset", "Choose where to save the new SkillGraphAsset");
            if (string.IsNullOrEmpty(savePath)) return;

            var asset = ScriptableObject.CreateInstance<SkillGraphAsset>();
            AssetDatabase.CreateAsset(asset, savePath);
            if (FromJson(File.ReadAllText(jsonPath, Encoding.UTF8), asset))
                AssetDatabase.SaveAssets();
        }
    }
}

#endif
