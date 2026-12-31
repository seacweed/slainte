using System;
using System.Collections.Generic;
using System.Linq;
using Slainte.Content;
using UnityEditor;
using UnityEngine;

namespace Slainte.Bartending.EditorTools
{
    public sealed partial class BartendingSizeWindow
    {
        [SerializeField] private int tab;
        [SerializeField] private bool hasDraft;
        [SerializeField] private ShelfPlacement[] draft;
        [SerializeField] private float floorPixels;
        [SerializeField] private List<string> selected = new();
        private bool layoutChanged, floorPreviewed;
        [SerializeField] private string savedLayout;
        [SerializeField] private float savedFloor;
        private string floorWarning;
        private int previewRow;
        private Vector2 layoutScroll, listScroll;
        private GpuCraftingSession previewSession;
        private List<Entry> catalogItems;
        private RectTransform floorAnchor;

        private sealed class Entry
        {
            public string id, name, group;
            public Sprite sprite;
            public float width, height, baseSpacing, sink;
        }

        private void LoadCatalog()
        {
            catalogItems = new List<Entry>();
            var bottles = AssetDatabase.LoadAssetAtPath<LiquorBottleCatalog>(
                Root + "Content/Generated/LiquorBottles/Liquor Bottle Catalog.asset");
            var cabinet = Resources.Load<ToolCabinetCatalog>(ProjectResourcePaths.BartendingToolCabinetCatalog);
            if (bottles != null)
            {
                foreach (var bottle in bottles.bottles)
                {
                    if (bottle == null || bottle.category == null || string.IsNullOrEmpty(bottle.InventoryId)) continue;
                    var sprite = bottle.GetShelfSprite();
                    if (sprite == null) continue;
                    float h = Mathf.Min(320, 160f * sprite.rect.height /
                        (BartendingArtFrame.IsSupported(sprite.rect.size) ? BartendingArtFrame.Width : sprite.rect.width));
                    catalogItems.Add(new Entry
                    {
                        id = bottle.InventoryId, name = bottle.displayName, sprite = sprite,
                        group = bottle is GarnishDef ? "가니쉬" : "술병 · " + bottle.category.displayName,
                        height = h, width = Mathf.Max(160, h * sprite.rect.width / sprite.rect.height),
                        baseSpacing = -60, sink = 150 - (320 - h) * .5f
                    });
                }
            }
            if (cabinet == null) return;
            foreach (string id in ToolSelectionUI.GlassOrder)
                if (cabinet.TryGetGlass(id, out var glass))
                    AddTool(id, glass.displayName, "잔", glass.shelfInSprite, glass.worldScale, -32);
            foreach (var kind in ToolSelectionUI.ToolOrder)
            {
                var tool = cabinet.tools.FirstOrDefault(t => t != null && t.kind == kind);
                if (tool != null) AddTool(tool.StableId, tool.displayName, "도구", tool.shelfInSprite, tool.worldScale, 0);
            }

            void AddTool(string id, string name, string group, Sprite art, float scale, float spacing)
            {
                if (art == null) return;
                Vector2 size = art.rect.size * (Mathf.Max(.05f, scale) * .7f);
                catalogItems.Add(new Entry { id = id, name = name, group = group, sprite = art,
                    width = size.x, height = size.y, baseSpacing = spacing, sink = size.y * .5f });
            }
        }

        [Serializable] private struct Placements { public ShelfPlacement[] items; }
        private static string Fingerprint(ShelfPlacement[] items) => JsonUtility.ToJson(new Placements { items = items });
        private void ResetDraft()
        {
            if (settings == null) return;
            draft = settings.shelfLayout?.ToArray() ?? Array.Empty<ShelfPlacement>();
            savedLayout = Fingerprint(draft);
            floorPixels = savedFloor = settings.tableFloorOffsetPixels;
            hasDraft = true;
            Changed();
        }

        private void RefreshUndo()
        {
            ReadDefault();
            if (settings == null) return;
            if (savedLayout != Fingerprint(settings.shelfLayout) || savedFloor != settings.tableFloorOffsetPixels)
                ResetDraft();
            else Changed();
        }

        private void Changed()
        {
            layoutChanged = true;
            PreviewLayout();
            SceneView.RepaintAll();
            Repaint();
        }

        private void PreviewLayout()
        {
            if (!EditorApplication.isPlaying || settings == null) return;
            if (layoutChanged)
            {
                ShelfLayoutRow.Preview(draft);
                layoutChanged = false;
            }
            if (session == null || !session.Ready) return;
            if (previewSession != session)
            {
                previewSession = session;
                floorPreviewed = false;
            }
            session.SetTableFloorGuideVisible(tab == 2);
            if (floorPixels != session.TableFloorOffsetPixels || !string.IsNullOrEmpty(floorWarning))
            {
                floorPreviewed = true;
                session.TryPreviewTableFloor(floorPixels, out floorWarning);
            }
        }

        private void EndLayoutPreview()
        {
            if (!EditorApplication.isPlaying) return;
            ShelfLayoutRow.Preview(null);
            if (previewSession == null) return;
            previewSession.SetTableFloorGuideVisible(false);
            if (floorPreviewed && settings != null)
                previewSession.RestoreTableFloorPreview(settings.tableFloorOffsetPixels);
        }

        private static void SaveLayout(GpuCraftingSettings target, ShelfPlacement[] changes, float floor)
        {
            Undo.RecordObject(target, "술장 진열과 바닥 저장");
            target.shelfLayout = changes.Where(v => !v.IsDefault).ToArray();
            target.tableFloorOffsetPixels = GpuCraftingSession.ClampTableFloorOffsetPixels(floor);
            EditorUtility.SetDirty(target);
            AssetDatabase.SaveAssetIfDirty(target);
        }

        private void DrawLayoutPage()
        {
            if (catalogItems == null) LoadCatalog();
            if (catalogItems.Count == 0 || !hasDraft)
            {
                EditorGUILayout.HelpBox("술장 카탈로그와 제조 설정을 확인해 주세요.", MessageType.Error);
                return;
            }

            bool dirty = savedLayout != Fingerprint(draft) || savedFloor != floorPixels;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label(dirty ? "저장 전 미리보기" : "저장된 배치", EditorStyles.miniBoldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!dirty))
                {
                    if (GUILayout.Button("변경 취소", EditorStyles.toolbarButton))
                    {
                        Undo.RecordObject(this, "진열 변경 취소");
                        ResetDraft();
                    }
                    if (GUILayout.Button("진열과 바닥 저장", EditorStyles.toolbarButton))
                    {
                        SaveLayout(settings, draft, floorPixels);
                        ResetDraft();
                    }
                }
            }
            layoutScroll = EditorGUILayout.BeginScrollView(layoutScroll);
            using (new EditorGUILayout.VerticalScope(EditorStyles.inspectorDefaultMargins))
            {
                EditorGUILayout.Space(6);
                if (tab == 2) DrawFloorPage();
                else DrawShelfPage();
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawShelfPage()
        {
            var rows = catalogItems.GroupBy(i => i.group).ToArray();
            previewRow = Mathf.Clamp(previewRow, 0, rows.Length - 1);
            previewRow = EditorGUILayout.Popup("미리 볼 진열 줄", previewRow, rows.Select(r => r.Key).ToArray());
            DrawShelfPreview(rows[previewRow].ToArray());
            using (new EditorGUILayout.HorizontalScope())
            {
                BatchToggle("전체", catalogItems, 68);
                BatchToggle("술병", catalogItems.Where(i => i.group.StartsWith("술병")).ToList(), 68);
                BatchToggle("잔", catalogItems.Where(i => i.group == "잔").ToList(), 52);
                BatchToggle("도구", catalogItems.Where(i => i.group == "도구").ToList(), 68);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("선택 해제", EditorStyles.miniButton)) selected.Clear();
            }
            int n = 0;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(207)))
                {
                    listScroll = EditorGUILayout.BeginScrollView(listScroll, GUILayout.Height(Mathf.Max(218, position.height - 309)));
                    foreach (var row in rows)
                    {
                        if (BatchToggle(row.Key, row.ToList(), 181)) previewRow = n;
                        foreach (var item in row)
                        {
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                GUILayout.Space(14);
                                bool check = selected.Contains(item.id);
                                if (GUILayout.Toggle(check, GUIContent.none, GUILayout.Width(16)) != check)
                                {
                                    if (check) selected.Remove(item.id); else selected.Add(item.id);
                                    previewRow = n;
                                }
                                var entry = ShelfPlacement.Find(draft, item.id);
                                if (GUILayout.Button(new GUIContent(item.name + (entry.IsDefault ? "" : "  •"), item.id),
                                    EditorStyles.label, GUILayout.Width(146)))
                                {
                                    selected.Clear();
                                    selected.Add(item.id);
                                    previewRow = n;
                                }
                            }
                        }
                        n++;
                    }
                    EditorGUILayout.EndScrollView();
                }
                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUILayout.Space(4);
                    if (selected.Count == 0)
                    {
                        EditorGUILayout.HelpBox("이름을 눌러 하나를 선택하거나 체크박스로 여러 개를 선택하세요.", MessageType.Info);
                        return;
                    }
                    GUILayout.Label(selected.Count == 1 ? catalogItems.Find(e => e.id == selected[0])?.name : selected.Count + "개 선택",
                        EditorStyles.boldLabel);
                    var values = selected.Select(id => ShelfPlacement.Find(draft, id)).ToArray();
                    float oldWidth = EditorGUIUtility.labelWidth;
                    EditorGUIUtility.labelWidth = 85;
                    try
                    {
                        DrawField("진열 크기 %", values, v => v.scale * 100, 50, 200, (v, f) => { v.scale = f / 100; return v; });
                        DrawField("좌우 X", values, v => v.offset.x, -640, 640, (v, f) => { v.offset.x = f; return v; });
                        DrawField("높이 Y", values, v => v.offset.y, -250, 250, (v, f) => { v.offset.y = f; return v; });
                        DrawField("뒤 간격 Δ", values, v => v.gapAfter, -100, 250, (v, f) => { v.gapAfter = f; return v; });
                    }
                    finally { EditorGUIUtility.labelWidth = oldWidth; }
                    if (GUILayout.Button("선택 항목만 초기화")) EditSelected(v => new ShelfPlacement(v.id));
                    EditorGUILayout.Space(5);
                    EditorGUILayout.HelpBox("위치와 간격은 기준 배치에서 더할 픽셀입니다. 뒤 간격은 같은 줄의 다음 물체와의 간격입니다. 마지막 칸에는 적용되지 않습니다.", MessageType.None);
                    GUILayout.Label("꺼낸 물체 크기와 용량은 유지됩니다.", EditorStyles.wordWrappedMiniLabel);
                }
            }
        }

        private bool BatchToggle(string title, List<Entry> entries, float width)
        {
            bool all = entries.Count > 0 && entries.All(e => selected.Contains(e.id));
            bool some = !all && entries.Any(e => selected.Contains(e.id));
            EditorGUI.showMixedValue = some;
            EditorGUI.BeginChangeCheck();
            bool on = EditorGUILayout.ToggleLeft(title, all, EditorStyles.boldLabel, GUILayout.Width(width));
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = false;
            if (changed)
                foreach (var e in entries)
                {
                    selected.Remove(e.id);
                    if (on) selected.Add(e.id);
                }
            return changed;
        }

        private void DrawField(string title, ShelfPlacement[] values, Func<ShelfPlacement, float> read,
            float min, float max, Func<ShelfPlacement, float, ShelfPlacement> write)
        {
            float first = read(values[0]);
            EditorGUI.showMixedValue = values.Any(v => !Mathf.Approximately(read(v), first));
            EditorGUI.BeginChangeCheck();
            float value = EditorGUILayout.Slider(title, first, min, max);
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = false;
            if (changed && float.IsFinite(value)) EditSelected(p => write(p, Mathf.Round(value * 10) / 10f));
        }

        private void EditSelected(Func<ShelfPlacement, ShelfPlacement> change)
        {
            Undo.RecordObject(this, "술장 진열 편집");
            var items = draft.ToList();
            foreach (string id in selected)
            {
                int index = items.FindIndex(v => string.Equals(v.id, id, StringComparison.OrdinalIgnoreCase));
                var updated = change(index < 0 ? new ShelfPlacement(id) : items[index]);
                if (updated.IsDefault)
                {
                    if (index >= 0) items.RemoveAt(index);
                }
                else if (index >= 0) items[index] = updated;
                else items.Add(updated);
            }
            draft = items.ToArray();
            Changed();
        }

        private void DrawShelfPreview(Entry[] row)
        {
            var box = GUILayoutUtility.GetRect(50, 160, GUILayout.ExpandWidth(true));
            var items = row.Select(e => ShelfPlacement.Find(draft, e.id)).ToArray();
            float available = row[0].group == "잔" ? 543 : row[0].group == "도구" ? 544 : 2560;
            float zoom = Mathf.Min((box.width - 20) / available, (box.height - 24) / 450f);
            float total = 0;
            var advances = new float[row.Length];
            for (int i = 0; i < row.Length; i++)
            {
                float width = row[i].width * items[i].scale;
                advances[i] = width;
                if (i + 1 < row.Length) advances[i] += row[i].baseSpacing + items[i].ExtraGap(width, row[i].baseSpacing);
                total += advances[i];
            }
            float x = -total * .5f;
            float floor = box.yMax - 22;
            EditorGUI.DrawRect(box, new Color(.12f, .14f, .16f));
            EditorGUI.DrawRect(new Rect(box.center.x - available * zoom * .5f, box.y, available * zoom,
                floor - box.y), new Color(.22f, .25f, .27f));
            GUI.BeginClip(box);
            bool overflow = false;
            for (int i = 0; i < row.Length; i++)
            {
                Entry e = row[i];
                var item = items[i];
                float width = e.width * item.scale;
                float center = x + width * .5f + item.offset.x;
                float cx = box.width * .5f + center * zoom;
                float h = e.height * item.scale * zoom;
                float bottom = floor - box.y + (e.sink * item.scale - item.offset.y) * zoom;
                DrawSprite(e.sprite, Color.white, cx, bottom, h);
                if (selected.Contains(e.id))
                    EditorGUI.DrawRect(new Rect(cx - width * zoom * .5f, bottom - h - 3, width * zoom, 2),
                        new Color(1f, .74f, .33f));
                overflow |= Mathf.Abs(center) + width * .5f > available * .5f + .01f;
                x += advances[i];
            }
            GUI.EndClip();
            EditorGUI.DrawRect(new Rect(box.x, floor, box.width, 22), new Color(.13f, .12f, .11f));
            GUI.Label(new Rect(box.x + 5, floor, box.width - 10, 22),
                overflow ? "진열 폭 초과 — 이웃 칸과 겹칠 수 있습니다." : "수납 위치 예상도   ·   전체 해금 기준", EditorStyles.whiteMiniLabel);
        }

        private void DrawFloorPage()
        {
            GUILayout.Label("물체가 닿는 바닥 높이", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("기존 테이블을 기준으로 위쪽은 +, 아래쪽은 −입니다. 그림은 움직이지 않습니다. 물체를 수납한 뒤 조절해 주세요.", MessageType.Info);
            float value = EditorGUILayout.Slider("높이 차이 (px)", floorPixels,
                GpuCraftingSession.MinTableFloorOffsetPixels, GpuCraftingSession.MaxTableFloorOffsetPixels);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("−1 px")) value--;
                if (GUILayout.Button("기존 위치 (0)")) value = 0;
                if (GUILayout.Button("+1 px")) value++;
            }
            value = GpuCraftingSession.ClampTableFloorOffsetPixels(value);
            if (value != floorPixels)
            {
                Undo.RecordObject(this, "테이블 바닥 높이");
                floorPixels = value;
                Changed();
            }
            var rect = GUILayoutUtility.GetRect(0, 190, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(rect, new Color(.12f, .14f, .16f));
            float y = rect.center.y - floorPixels * (rect.height - 42) / 720f;
            EditorGUI.DrawRect(new Rect(rect.x, rect.center.y, rect.width, 1), Color.gray);
            EditorGUI.DrawRect(new Rect(rect.x, y, rect.width, 2), new Color(.25f, .9f, .78f));
            GUI.Label(new Rect(rect.x + 8, y - 20, rect.width - 16, 20),
                $"미리보기   {floorPixels:+0.##;-0.##;0} px     저장값   {savedFloor:+0.##;-0.##;0} px", EditorStyles.whiteLabel);
            if (!EditorApplication.isPlaying)
                EditorGUILayout.HelpBox("BusinessScene의 Scene 뷰에서 바닥선을 확인할 수 있습니다. 제조에 진입하면 Game 뷰에 실제 충돌선이 표시됩니다.", MessageType.None);
            else if (session == null || !session.Ready)
                EditorGUILayout.HelpBox("다음 제조 진입 시 미리보기를 적용합니다.", MessageType.Info);
            else if (!string.IsNullOrEmpty(floorWarning))
                EditorGUILayout.HelpBox(floorWarning + " 청록색은 실제 바닥, 주황색은 적용 대기 위치입니다.", MessageType.Warning);
            else EditorGUILayout.LabelField($"적용 중    {session.TableFloorOffsetPixels:+0.##;-0.##;0} px");
        }

        private void DrawFloorGuide(SceneView view)
        {
            if (tab != 2 || EditorApplication.isPlaying || Event.current.type != EventType.Repaint) return;
            if (floorAnchor == null)
            {
                var go = GameObject.Find("CraftingSlotRow");
                if (go == null || go.scene.name != "BusinessScene") return;
                floorAnchor = go.transform as RectTransform;
            }
            if (floorAnchor == null || floorAnchor.parent is not RectTransform parent) return;
            var center = parent.InverseTransformPoint(floorAnchor.TransformPoint(floorAnchor.rect.center));
            center.y += floorPixels * parent.rect.height / 1440f;
            Vector3 Edge(float x) => parent.TransformPoint(new Vector3(x, center.y, center.z));
            using (new Handles.DrawingScope(new Color(.25f, .9f, .78f)))
            {
                Handles.DrawAAPolyLine(3, Edge(parent.rect.xMin), Edge(parent.rect.xMax));
                Handles.Label(Edge(parent.rect.center.x), $"테이블 바닥    {floorPixels:+0.##;-0.##;0} px");
            }
        }
    }
}
