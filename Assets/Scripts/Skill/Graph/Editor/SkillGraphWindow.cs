using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using UnityEngine.UIElements;

namespace ARPG.Graph.Editor
{
    /// <summary>
    /// Host window for the skill node graph editor. Opens when a
    /// <see cref="SkillGraphAsset"/> is double-clicked (via <see cref="OnOpenAsset"/>)
    /// or from the <c>ARPG/Skill Graph Editor</c> menu. Owns the active asset and a
    /// <see cref="SkillGraphView"/>, plus a toolbar (breadcrumb, Save, Frame All, Bake).
    ///
    /// Decoupling: references only the data contract; never the runtime VM directly
    /// (the Bake button calls SkillBaker via the generated reference — same assembly).
    /// </summary>
    public sealed class SkillGraphWindow : EditorWindow
    {
        private SkillGraphAsset _asset;
        private SkillGraphView  _view;
        private Label           _breadcrumbLabel;

        [MenuItem("ARPG/Skill Graph Editor")]
        public static void Open() => GetWindow<SkillGraphWindow>("Skill Graph");

        [OnOpenAsset]
        public static bool OnOpenAsset(int instanceId, int line)
        {
#pragma warning disable CS0618 // InstanceIDToObject(int): no clean non-deprecated alternative for OnOpenAsset int callbacks in Unity 6
            var asset = EditorUtility.InstanceIDToObject(instanceId) as SkillGraphAsset;
#pragma warning restore CS0618
            if (asset == null) return false;

            SkillGraphWindow window = GetWindow<SkillGraphWindow>("Skill Graph");
            window.Load(asset);
            return true;
        }

        private void OnEnable()
        {
            BuildUI();
            if (_asset != null) Load(_asset);
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            _view?.Dispose();
        }

        // Undo/redo mutate the asset in place; rebuild the canvas to match.
        private void OnUndoRedoPerformed()
        {
            if (_asset != null) _view?.Reload();
        }

        private void BuildUI()
        {
            rootVisualElement.Clear();

            var toolbar = new UnityEditor.UIElements.Toolbar();

            _breadcrumbLabel = new Label("(no asset)")
            {
                style =
                {
                    unityFontStyleAndWeight = FontStyle.Bold,
                    marginLeft = 6, marginRight = 12,
                    unityTextAlign = TextAnchor.MiddleLeft,
                    flexGrow = 1,
                }
            };
            toolbar.Add(_breadcrumbLabel);

            toolbar.Add(new UnityEditor.UIElements.ToolbarButton(Save)       { text = "Save"        });
            toolbar.Add(new UnityEditor.UIElements.ToolbarButton(FrameAll)   { text = "Frame All"   });
            toolbar.Add(new UnityEditor.UIElements.ToolbarButton(BakeAndSave){ text = "Bake & Save" });
            toolbar.Add(new UnityEditor.UIElements.ToolbarButton(Benchmark)  { text = "Benchmark"   });

            rootVisualElement.Add(toolbar);

            _view = new SkillGraphView(this) { style = { flexGrow = 1 } };
            _view.BreadcrumbChanged += path =>
            {
                if (_breadcrumbLabel != null)
                    _breadcrumbLabel.text = _asset != null ? $"{_asset.name}  /  {path}" : path;
            };
            rootVisualElement.Add(_view);
        }

        public void Load(SkillGraphAsset asset)
        {
            _asset = asset;
            if (_view == null) BuildUI();
            _view.Populate(asset);
            _view.FrameAllDeferred();
        }

        private void Save()
        {
            if (_asset == null) return;
            _view.SaveTo(_asset);
        }

        private void FrameAll() => _view?.FrameAll();

        private void BakeAndSave()
        {
            if (_asset == null) return;

            // Persist any unsaved graph edits first so the bake reflects the canvas.
            _view.SaveTo(_asset);

            if (!SkillBakeUtility.Rebake(_asset))
            {
                Debug.LogWarning("[SkillGraph] Bake & Save: bake returned null.");
                return;
            }
            AssetDatabase.SaveAssets();

            BakedSkillProgram b = _asset.Baked;
            Debug.Log($"[SkillGraph] Baked & saved '{_asset.name}': " +
                      $"{b.Ops.Length} ops, {b.Managed.Length} managed " +
                      $"(assets={b.Assets.Length} strings={b.Strings.Length}), " +
                      $"{b.SubPrograms.Length} sub-programs, pools={b.PoolCount}, " +
                      $"regs F={b.RegCountF} I={b.RegCountI}");
        }

        private void Benchmark()
        {
            if (_asset == null) return;
            Debug.LogWarning("[SkillGraph] Benchmark removed — SkillMockHarness no longer exists.");
        }
    }
}
