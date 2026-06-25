using UnityEngine;

namespace ARPG.Graph
{
    /// <summary>
    /// Runtime combat-debug overlay. Shows:
    ///  • All registered entities with live HP bars.
    ///  • Recent damage events (last 12 hits, newest first).
    ///  • Total skill cast / hook counters.
    ///
    /// Compatible with any skill type — no hardcoded opcode list.
    /// Refreshes at <see cref="refreshHz"/> (default 15 Hz).
    /// </summary>
    public sealed class SkillProfilerHUD : MonoBehaviour
    {
        [SerializeField, Min(0.5f)] private float scale    = 2f;
        [SerializeField] private Vector2          position = new Vector2(10, 10);
        [SerializeField, Min(1f)]  private float  refreshHz = 15f;

        // ── cached state ──────────────────────────────────────────────────────
        private float _nextRefresh = -1f;

        // Entity snapshot
        private const int MaxEntities = 32;
        private readonly EntityId[] _entityBuf = new EntityId[MaxEntities];
        private int _entityCount;

        // Damage log snapshot (newest first, up to DmgShow entries)
        private const int DmgShow = 12;
        private readonly SkillCommandBuffer.DmgLogEntry[] _dmgBuf =
            new SkillCommandBuffer.DmgLogEntry[DmgShow];
        private int _dmgCount;

        // Cast summary
        private long   _totalCasts, _totalHooks;

        // ── IMGUI styles ──────────────────────────────────────────────────────
        private GUIStyle _titleStyle, _sectionStyle, _dataStyle, _dimStyle, _deadStyle;
        private bool     _stylesReady;

        // ── layout constants ──────────────────────────────────────────────────
        private const float PanelW = 380f;
        private const float Pad    = 8f;
        private const float RowH   = 20f;
        private const float BarW   = 100f;

        // ── Unity ────────────────────────────────────────────────────────────

        private void OnGUI()
        {
            EnsureStyles();
            RefreshIfDue();

            Matrix4x4 saved = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(
                new Vector3(position.x, position.y, 0f),
                Quaternion.identity,
                new Vector3(scale, scale, 1f));

            float h = CalcHeight();
            GUI.Box(new Rect(0, 0, PanelW, h), GUIContent.none);

            var r = new Rect(Pad, Pad, PanelW - Pad * 2f, RowH);

            // ── Header ───────────────────────────────────────────────────────
            GUI.Label(r, $"Combat Debug  |  Casts {_totalCasts}  Hooks {_totalHooks}", _titleStyle);
            r.y += RowH * 1.4f;

            // ── Entities ─────────────────────────────────────────────────────
            GUI.Label(r, "── ENTITIES ──", _sectionStyle);
            r.y += RowH;

            if (_entityCount == 0)
            {
                GUI.Label(r, "  (none registered)", _dimStyle);
                r.y += RowH;
            }

            for (int i = 0; i < _entityCount; i++)
            {
                EntityId id   = _entityBuf[i];
                bool     dead = CombatWorld.IsDead(id);
                string   name = CombatWorld.GetEntityName(id);
                float    cur  = CombatWorld.CurrentHealth(id);
                float    max  = CombatWorld.MaxHealth(id);
                float    fill = max > 0f ? Mathf.Clamp01(cur / max) : 0f;

                GUIStyle nameStyle = dead ? _deadStyle : _dataStyle;

                // Name column
                GUI.Label(new Rect(r.x, r.y, 110f, RowH), (dead ? "✕ " : "  ") + name, nameStyle);

                // HP bar
                float bx = r.x + 114f;
                DrawBar(bx, r.y, BarW, fill, dead);

                // HP numbers
                string hpText = dead ? "DEAD" : $"{cur:F0}/{max:F0}";
                GUI.Label(new Rect(bx + BarW + 4f, r.y, 90f, RowH), hpText, dead ? _deadStyle : _dimStyle);

                r.y += RowH;
            }

            r.y += RowH * 0.4f;

            // ── Damage log ───────────────────────────────────────────────────
            GUI.Label(r, "── RECENT DAMAGE ──", _sectionStyle);
            r.y += RowH;

            if (_dmgCount == 0)
            {
                GUI.Label(r, "  (no hits yet)", _dimStyle);
                r.y += RowH;
            }

            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < _dmgCount; i++)
            {
                var e    = _dmgBuf[i];
                float dt = now - e.GameTime;
                EntityId id   = CombatWorld.GetEntityAt(e.TargetIndex);
                string   name = id.IsValid ? CombatWorld.GetEntityName(id) : $"#{e.TargetIndex}";

                // Fade older entries
                Color prev = GUI.color;
                GUI.color = new Color(1, 1, 1, Mathf.Clamp01(1.2f - dt * 0.4f));
                GUI.Label(r, $"  {name,-14}  -{e.Amount:F1}  ({dt:F1}s ago)", _dataStyle);
                GUI.color = prev;

                r.y += RowH;
            }

            GUI.matrix = saved;
        }

        // ── helpers ───────────────────────────────────────────────────────────

        private void DrawBar(float x, float y, float w, float fill, bool dead)
        {
            GUI.Box(new Rect(x, y + 3f, w, RowH - 6f), GUIContent.none);

            if (!dead && fill > 0f)
            {
                Color prev = GUI.color;
                GUI.color = fill > 0.5f ? new Color(0.2f, 0.8f, 0.2f)
                          : fill > 0.25f ? new Color(0.9f, 0.7f, 0.1f)
                          :                new Color(0.9f, 0.2f, 0.2f);
                GUI.Box(new Rect(x, y + 3f, w * fill, RowH - 6f), GUIContent.none);
                GUI.color = prev;
            }
        }

        private void RefreshIfDue()
        {
            if (Time.realtimeSinceStartup < _nextRefresh) return;
            _nextRefresh = Time.realtimeSinceStartup + (1f / refreshHz);

            // Entity snapshot
            _entityCount = CombatWorld.GetEntitySnapshot(_entityBuf);

            // Damage log snapshot (newest first)
            int head = SkillCommandBuffer.DmgLogHead;
            _dmgCount = Mathf.Min(head, DmgShow);
            for (int i = 0; i < _dmgCount; i++)
                _dmgBuf[i] = SkillCommandBuffer.GetDmgLogEntry(head - 1 - i);

            // Cast totals
            var allCasts = SkillCastStats.ComputeCast();
            var allHooks = SkillCastStats.ComputeHook();
            _totalCasts = allCasts.N;
            _totalHooks = allHooks.N;
        }

        private float CalcHeight()
        {
            int entityRows = _entityCount == 0 ? 1 : _entityCount;
            int dmgRows    = _dmgCount    == 0 ? 1 : _dmgCount;
            return Pad * 2f
                + RowH * 1.4f          // header
                + RowH                 // entity section label
                + RowH * entityRows    // entity rows
                + RowH * 0.4f          // gap
                + RowH                 // damage section label
                + RowH * dmgRows;      // damage rows
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _titleStyle   = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
            _sectionStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold };
            _dataStyle    = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            _dimStyle     = new GUIStyle(GUI.skin.label) { fontSize = 11 };
            _deadStyle    = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            _dimStyle.normal.textColor  = new Color(0.6f, 0.6f, 0.6f);
            _deadStyle.normal.textColor = new Color(0.7f, 0.3f, 0.3f);
            _stylesReady = true;
        }
    }
}
