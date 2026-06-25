using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace ARPG.Editor
{
    /// <summary>
    /// Live view of all entities registered in <see cref="CombatWorld"/>.
    /// Open via <c>ARPG / Combat World Debugger</c>.
    /// Only meaningful in Play mode — shows (not in play mode) otherwise.
    /// </summary>
    public sealed class CombatWorldDebugger : EditorWindow
    {
        [MenuItem("ARPG/Combat World Debugger")]
        public static void Open() => GetWindow<CombatWorldDebugger>("Combat World");

        private Vector2 _scroll;
        private bool    _autoRefresh = true;

        // Cached column widths
        private const float ColName   = 160f;
        private const float ColId     =  80f;
        private const float ColBar    = 100f;
        private const float ColStat   =  64f;
        private const float RowH      =  20f;
        private const float HeaderH   =  22f;

        // Styles (lazy)
        private GUIStyle _header, _cell, _dead, _bar, _barBg;
        private bool     _stylesReady;

        private void OnInspectorUpdate()
        {
            if (_autoRefresh && EditorApplication.isPlaying)
                Repaint();
        }

        private void OnGUI()
        {
            EnsureStyles();
            DrawToolbar();

            if (!EditorApplication.isPlaying)
            {
                EditorGUILayout.HelpBox("Enter Play mode to see registered entities.", MessageType.Info);
                return;
            }

            DrawColumnHeaders();
            DrawEntityRows();
            DrawFooter();
        }

        // ── Toolbar ───────────────────────────────────────────────────────────────

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _autoRefresh = GUILayout.Toggle(_autoRefresh, "Auto Refresh", EditorStyles.toolbarButton, GUILayout.Width(100));
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(70)))
                    Repaint();
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{CombatWorld.RegisteredCount} entities", EditorStyles.miniLabel);
            }
        }

        // ── Column headers ────────────────────────────────────────────────────────

        private void DrawColumnHeaders()
        {
            var r = new Rect(0, HeaderH + 2, position.width, HeaderH);
            GUI.Box(r, GUIContent.none);

            float x = 4f;
            GUI.Label(Col(ref x, ColName),  "Name",        _header);
            GUI.Label(Col(ref x, ColId),    "Id",          _header);
            GUI.Label(Col(ref x, ColBar),   "HP",          _header);
            GUI.Label(Col(ref x, ColStat),  "Dmg",         _header);
            GUI.Label(Col(ref x, ColStat),  "Spd",         _header);
            GUI.Label(Col(ref x, ColStat),  "AtkSpd",      _header);
            GUI.Label(Col(ref x, ColStat),  "Regen",       _header);
            GUI.Label(Col(ref x, 50f),      "Dead",        _header);
        }

        // ── Entity rows ───────────────────────────────────────────────────────────

        private void DrawEntityRows()
        {
            float yStart = HeaderH * 2f + 4f;
            var scrollRect = new Rect(0, yStart, position.width, position.height - yStart - 24f);
            var viewRect   = new Rect(0, 0, position.width - 16f,
                CombatWorld.RegisteredCount * RowH + 2f);

            using var ids = CombatWorld.Editor_GetAllIds(Allocator.Temp);

            _scroll = GUI.BeginScrollView(scrollRect, _scroll, viewRect);

            float y = 2f;
            bool alt = false;
            foreach (EntityId id in ids)
            {
                if (!CombatWorld.IsAlive(id)) continue;

                bool dead = CombatWorld.IsDead(id);
                if (alt) GUI.Box(new Rect(0, y, viewRect.width, RowH), GUIContent.none);

                float x = 4f;
                GUIStyle nameStyle = dead ? _dead : _cell;
                GUI.Label(Col(ref x, ColName, y), CombatWorld.Editor_GetName(id), nameStyle);
                GUI.Label(Col(ref x, ColId,   y), $"{id.Index}:g{id.Gen}",        _cell);

                DrawHealthBar(ref x, y, id);

                GUI.Label(Col(ref x, ColStat, y), CombatWorld.BaseDamage  (id).ToString("F1"), _cell);
                GUI.Label(Col(ref x, ColStat, y), CombatWorld.MoveSpeed   (id).ToString("F1"), _cell);
                GUI.Label(Col(ref x, ColStat, y), CombatWorld.AttackSpeed (id).ToString("F1"), _cell);
                GUI.Label(Col(ref x, ColStat, y), CombatWorld.HealthRegen (id).ToString("F1"), _cell);
                GUI.Label(Col(ref x, 50f,     y), dead ? "✕" : "–",                            dead ? _dead : _cell);

                y  += RowH;
                alt = !alt;
            }

            GUI.EndScrollView();
        }

        private void DrawHealthBar(ref float x, float y, EntityId id)
        {
            float cur = CombatWorld.CurrentHealth(id);
            float max = CombatWorld.MaxHealth(id);
            float fill = max > 0f ? Mathf.Clamp01(cur / max) : 0f;

            var bgRect  = Col(ref x, ColBar, y);
            var barRect = new Rect(bgRect.x, bgRect.y + 3f, (bgRect.width - 2f) * fill, bgRect.height - 6f);

            GUI.Box(bgRect, GUIContent.none, _barBg);

            Color prev = GUI.color;
            GUI.color = fill > 0.5f ? new Color(0.2f, 0.8f, 0.2f) :
                        fill > 0.25f ? new Color(0.9f, 0.7f, 0.1f) :
                                       new Color(0.9f, 0.2f, 0.2f);
            GUI.Box(barRect, GUIContent.none, _bar);
            GUI.color = prev;

            // Overlay text
            GUI.Label(bgRect, $" {cur:F0}/{max:F0}", _cell);
        }

        // ── Footer ────────────────────────────────────────────────────────────────

        private void DrawFooter()
        {
            var r = new Rect(0, position.height - 22f, position.width, 22f);
            GUI.Box(r, GUIContent.none);
            GUI.Label(new Rect(4f, r.y + 2f, position.width, 18f),
                $"  {CombatWorld.RegisteredCount} entities registered   |   " +
                $"Max slots: 512   |   " +
                $"Free: {512 - CombatWorld.RegisteredCount - 1}",
                EditorStyles.miniLabel);
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        private static Rect Col(ref float x, float w, float y = HeaderH + 2f)
        {
            var r = new Rect(x, y, w, RowH);
            x += w + 2f;
            return r;
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _header = new GUIStyle(EditorStyles.boldLabel) { fontSize = 11, alignment = TextAnchor.MiddleLeft };
            _cell   = new GUIStyle(EditorStyles.label)     { fontSize = 11, alignment = TextAnchor.MiddleLeft };
            _dead   = new GUIStyle(_cell);
            _dead.normal.textColor = new Color(0.6f, 0.3f, 0.3f);
            _bar    = new GUIStyle(GUI.skin.box);
            _barBg  = new GUIStyle(GUI.skin.box);
            _stylesReady = true;
        }
    }
}
