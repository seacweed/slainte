using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Slainte.Bartending.EditorTools
{
    // The window owns the temporary target. Only the explicit save button writes to the asset.
    public sealed partial class BartendingSizeWindow : EditorWindow
    {
        private const string Root = "Assets/_Project/Features/Bartending/";
        private const string SettingsPath = Root + "Content/GpuCraftingSettings.asset";
        private const string Cabinet = "Assets/Resources/Bartending/ToolCabinet/";
        private const int Minimum = 100, Maximum = 150;
        private GpuCraftingSettings settings;
        private GpuCraftingSession session;
        private PreviewItem[] examples;
        [SerializeField] private int percent;
        [SerializeField] private bool temporary;
        private int savedPercent;
        private Vector2 scroll;

        [MenuItem("Slainte/Bartending/술장 및 테이블 편집기")]
        public static void OpenCabinet() => ShowTab(0);

        [MenuItem("Slainte/Bartending/아이템 크기")]
        public static void Open() => ShowTab(1);

        private static void ShowTab(int page)
        {
            var window = GetWindow<BartendingSizeWindow>("바텐딩 배치");
            window.minSize = new Vector2(520, 440);
            window.tab = page;
            window.Repaint();
        }

        private static int Percent(float multiplier) =>
            Mathf.Clamp(Mathf.RoundToInt(multiplier * 100), Minimum, Maximum);

        private void OnEnable()
        {
            Undo.undoRedoPerformed += RefreshUndo;
            EditorApplication.playModeStateChanged += HandlePlayMode;
            SceneView.duringSceneGui += DrawFloorGuide;
            ReadDefault();
            if (!hasDraft) ResetDraft();
            else RefreshUndo();
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= RefreshUndo;
            SceneView.duringSceneGui -= DrawFloorGuide;
            EndLayoutPreview();
            EditorApplication.playModeStateChanged -= HandlePlayMode;
        }

        private void HandlePlayMode(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode && state != PlayModeStateChange.EnteredPlayMode)
                return;
            temporary = false;
            session = null;
            previewSession = null;
            layoutChanged = true;
            percent = 0;
            ReadDefault();
        }

        private void ReadDefault()
        {
            settings = AssetDatabase.LoadAssetAtPath<GpuCraftingSettings>(SettingsPath);
            if (settings == null) return;
            int current = Percent(settings.deployedScale);
            if (percent == 0 || (current != savedPercent && !temporary)) percent = current;
            savedPercent = current;
            Repaint();
        }

        private void OnProjectChange()
        {
            examples = null;
            catalogItems = null;
            ReadDefault();
        }

        private void OnInspectorUpdate()
        {
            if (!EditorApplication.isPlaying) return;
            ApplyPreview();
            PreviewLayout();
            Repaint();
        }

        private void ApplyPreview()
        {
            if (!EditorApplication.isPlaying || settings == null) return;
            if (session == null || !session.isActiveAndEnabled)
                session = FindFirstObjectByType<GpuCraftingSession>();
            // Ready also goes false during pause and while waiting for the next order.
            if (session == null || !session.Ready || session.Supply == null) return;
            if (!temporary) percent = Percent(session.Supply.DeployedScale);
            else if (!Mathf.Approximately(session.Supply.DeployedScale, percent / 100f))
                session.TrySetDeployedScale(percent / 100f);
        }

        private void Choose(int value)
        {
            percent = Mathf.Clamp(value, Minimum, Maximum);
            temporary = EditorApplication.isPlaying;
            ApplyPreview();
        }

        private static void SaveDefault(GpuCraftingSettings target, int value)
        {
            Undo.RecordObject(target, "바텐딩 아이템 크기 저장");
            target.deployedScale = Mathf.Clamp(value, Minimum, Maximum) / 100f;
            EditorUtility.SetDirty(target);
            AssetDatabase.SaveAssetIfDirty(target);
        }

        private void OnGUI()
        {
            if (settings == null)
            {
                EditorGUILayout.HelpBox("제조 설정을 찾지 못했습니다.\n" + SettingsPath, MessageType.Error);
                return;
            }

            int newTab = GUILayout.Toolbar(tab, new[] { "술장 진열", "꺼낸 아이템", "테이블 바닥" }, GUILayout.Height(25));
            if (newTab != tab)
            {
                GUI.FocusControl(null);
                tab = newTab;
                SceneView.RepaintAll();
                PreviewLayout();
            }
            if (tab != 1)
            {
                DrawLayoutPage();
                return;
            }
            scroll = EditorGUILayout.BeginScrollView(scroll);
            using (new EditorGUILayout.VerticalScope(EditorStyles.inspectorDefaultMargins))
            {
                EditorGUILayout.Space(8);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("꺼낸 아이템 공통 배율", EditorStyles.largeLabel);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label($"저장된 기본값   {savedPercent}%", EditorStyles.boldLabel);
                }

                EditorGUILayout.Space(6);
                using (new EditorGUILayout.HorizontalScope())
                {
                    int value = EditorGUILayout.IntSlider(percent, Minimum, Maximum);
                    if (value != percent) Choose(value);
                    GUILayout.Label("%", GUILayout.Width(16));
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("100%", EditorStyles.miniButtonLeft)) Choose(100);
                    if (GUILayout.Button("125%", EditorStyles.miniButtonMid)) Choose(125);
                    if (GUILayout.Button("150%", EditorStyles.miniButtonRight)) Choose(150);
                }

                EditorGUILayout.Space(10);
                DrawComparison();
                EditorGUILayout.Space(6);
                EditorGUILayout.HelpBox(Status(), MessageType.Info);
                EditorGUILayout.Space(4);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("저장값으로 되돌리기", GUILayout.Height(26))) Choose(savedPercent);
                    using (new EditorGUI.DisabledScope(Mathf.Approximately(settings.deployedScale, percent / 100f)))
                    {
                        if (GUILayout.Button($"{percent}% 기본값 저장", GUILayout.Height(26)))
                        {
                            SaveDefault(settings, percent);
                            ReadDefault();
                        }
                    }
                }
                EditorGUILayout.Space(8);
            }
            EditorGUILayout.EndScrollView();
        }

        private string Status()
        {
            if (!EditorApplication.isPlaying)
                return "병·잔·도구를 꺼냈을 때의 공통 배율입니다. 수납 크기와 용량은 유지됩니다. 재생 중에는 임시로 적용됩니다.";
            if (session == null || !session.Ready || session.Supply == null)
                return temporary ? $"제조 진입 또는 재개 시 {percent}%를 임시 적용합니다. 창을 열어 두세요."
                    : "제조 대기 중입니다. 크기를 선택해 두면 제조를 시작할 때 적용됩니다.";
            int active = Percent(session.Supply.DeployedScale);
            return active == percent
                ? $"현재 제조 배율 {active}%  ·  기본값 저장을 눌러야 다음 실행에도 유지됩니다."
                : $"현재 {active}%  ·  {percent}% 적용 대기 중입니다. 제조가 가능해지면 다시 시도합니다.";
        }

        // Each side uses the same frame size at 100%. Layered GPU prefab art keeps
        // the configured glass transparency and the two assembled shaker parts.
        private sealed class PreviewItem
        {
            internal readonly Sprite Shelf;
            internal readonly SpriteRenderer[] Layers;

            internal PreviewItem(Sprite shelf, string prefab)
            {
                Shelf = shelf;
                var source = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "FluidGpuExperiment/Prefabs/" + prefab + ".prefab");
                Layers = source == null ? Array.Empty<SpriteRenderer>() :
                    source.GetComponentsInChildren<SpriteRenderer>(true)
                        .Where(r => r.enabled && r.sprite != null)
                        .OrderBy(r => r.sortingOrder).ThenBy(r => r.name).ToArray();
            }
        }

        private static PreviewItem[] LoadExamples()
        {
            var bottle = LiquorShopCatalog.LoadDefault()?.bottles.FirstOrDefault(b => b != null && b.item != null && b.item.id == "item_1001");
            var glass = AssetDatabase.LoadAssetAtPath<GlassDef>(Cabinet + "Highball.asset");
            var shaker = AssetDatabase.LoadAssetAtPath<ToolDef>(Cabinet + "CobblerShaker.asset");
            return new[]
            {
                new PreviewItem(bottle?.GetShelfSprite(), "Bottle_item_1001"),
                new PreviewItem(glass?.shelfInSprite, "Glass_highball"),
                new PreviewItem(shaker?.shelfInSprite, "Shaker")
            };
        }

        private void DrawComparison()
        {
            var rect = GUILayoutUtility.GetRect(1, Mathf.Clamp(position.width * .42f, 160, 290), GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            examples ??= LoadExamples();
            float width = (rect.width - 6) * .5f;
            DrawPanel(new Rect(rect.x, rect.y, width, rect.height), false);
            DrawPanel(new Rect(rect.x + width + 6, rect.y, width, rect.height), true);
        }

        private void DrawPanel(Rect rect, bool deployed)
        {
            Color accent = deployed ? new Color(1f, .76f, .4f) : new Color(.55f, .87f, .8f);
            EditorGUI.DrawRect(rect, new Color(.13f, .16f, .19f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 2), accent);
            var title = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter };
            title.normal.textColor = accent;
            GUI.Label(new Rect(rect.x, rect.y + 6, rect.width, 20), deployed ? $"꺼낸 후   {percent}%" : "수납   100%", title);
            float floor = rect.yMax - 12;
            EditorGUI.DrawRect(new Rect(rect.x + 8, floor, rect.width - 16, 2), new Color(.62f, .48f, .33f));
            float cell = (rect.width - 16) / examples.Length;
            float height = Mathf.Min(rect.height - 44, cell / examples.Max(e => e.Shelf != null ? e.Shelf.rect.width / e.Shelf.rect.height : 1f)) / 1.5f * (deployed ? percent / 100f : 1);
            for (int i = 0; i < examples.Length; i++)
            {
                float center = rect.x + 8 + cell * (i + .5f);
                var item = examples[i];
                if (!deployed) DrawSprite(item.Shelf, Color.white, center, floor, height);
                else foreach (var layer in item.Layers)
                    if (layer != null) DrawSprite(layer.sprite, layer.color, center, floor, height);
            }
        }

        private static void DrawSprite(Sprite sprite, Color tint, float center, float floor, float height)
        {
            if (sprite == null || sprite.texture == null) return;
            var uv = UnityEngine.Sprites.DataUtility.GetOuterUV(sprite);
            float width = height * sprite.rect.width / sprite.rect.height;
            Color before = GUI.color;
            GUI.color = tint;
            GUI.DrawTextureWithTexCoords(new Rect(center - width * .5f, floor - height, width, height),
                sprite.texture, Rect.MinMaxRect(uv.x, uv.y, uv.z, uv.w), true);
            GUI.color = before;
        }

        // Batch-only smoke check. Exercise asset persistence on a disposable copy
        // so neither the original file nor the user's settings are changed.
        public static void ValidateSettings()
        {
            if (!Application.isBatchMode || EditorApplication.isPlaying)
                throw new InvalidOperationException("Run the editor check in batch edit mode.");
            var source = AssetDatabase.LoadAssetAtPath<GpuCraftingSettings>(SettingsPath);
            float original = source.deployedScale;
            var items = LoadExamples();
            if (items.Any(i => i.Shelf == null || i.Layers.Length == 0))
                throw new InvalidOperationException("Shelf or deployed art is missing.");
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/SizeWindowValidation.asset");
            var copy = Instantiate(source);
            try
            {
                AssetDatabase.CreateAsset(copy, path);
                int testValue = Percent(original) == 137 ? 128 : 137;
                Undo.IncrementCurrentGroup();
                SaveDefault(copy, testValue);
                Undo.FlushUndoRecordObjects();
                if (EditorUtility.IsDirty(copy) || Percent(copy.deployedScale) != testValue)
                    throw new InvalidOperationException("Size did not save.");
                Undo.PerformUndo();
                if (!Mathf.Approximately(copy.deployedScale, original))
                    throw new InvalidOperationException("Size undo failed.");
                string before = JsonUtility.ToJson(source);
                var placement = new ShelfPlacement("glass_rock")
                    { scale = 1.35f, offset = new Vector2(-13f, 24f), gapAfter = 16f };
                Undo.IncrementCurrentGroup();
                SaveLayout(copy, new[] { placement, new ShelfPlacement("glass_martini") }, 52f);
                Undo.FlushUndoRecordObjects();
                if (EditorUtility.IsDirty(copy) || copy.shelfLayout.Length != 1
                    || !copy.shelfLayout[0].Equals(placement) || copy.tableFloorOffsetPixels != 52f
                    || copy.deployedScale != original)
                    throw new InvalidOperationException("Shelf layout or table height did not save independently.");
                Undo.PerformUndo();
                AssetDatabase.SaveAssetIfDirty(copy);
                if (Fingerprint(copy.shelfLayout) != Fingerprint(source.shelfLayout)
                    || copy.tableFloorOffsetPixels != source.tableFloorOffsetPixels
                    || JsonUtility.ToJson(source) != before || source.deployedScale != original)
                    throw new InvalidOperationException("Layout undo failed or source settings changed.");
                Debug.Log($"[BartendingSize] PASS. 3 preview pairs, {testValue}%, independent shelf and table settings, undo restored {Percent(original)}%.");
            }
            finally
            {
                if (AssetDatabase.GetAssetPath(copy) == path) AssetDatabase.DeleteAsset(path);
                else DestroyImmediate(copy);
            }
        }
    }
}
