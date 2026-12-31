using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Slainte.Bartending;
using UnityEditor;
using UnityEngine;

namespace Slainte.EditorTools
{
    // Names are convenient for the planning sheets. Only IDs from a single
    // catalog are serialized so changing a label never changes an existing order.
    internal sealed class CustomerRecipeOptions
    {
        public readonly CocktailRecipeCatalog Legacy;
        public readonly CocktailRecipeCatalog Sector;

        public CustomerRecipeOptions(List<string> errors = null)
        {
            var items = ItemDefCatalog.LoadFromResources();
            Legacy = CocktailRecipeDataLoader.LoadDefault(items);
            Sector = SectorRecipeData.Load(items).Recipes;
            if (errors == null) return;
            foreach (var catalog in new[] { Legacy, Sector })
                foreach (var group in catalog.Recipes.GroupBy(recipe => recipe.displayName?.Trim(),
                             StringComparer.OrdinalIgnoreCase))
                    if (!string.IsNullOrWhiteSpace(group.Key) && group.Count() > 1)
                        errors.Add($"중복 레시피 표시명: {group.Key}");
        }

        public bool IsValid(string ids) =>
            RecipeTargets.TryResolve(Legacy, ids, out _) || RecipeTargets.TryResolve(Sector, ids, out _);

        public bool TryParse(string value, out string ids, out string label)
        {
            ids = label = null;
            var tokens = RecipeTargets.Split(value);
            if (tokens.Length == 0) return false;
            // Preserve old single-name order keys. Prefer the new sheet for new lists.
            var catalogs = tokens.Length == 1 ? new[] { Legacy, Sector } : new[] { Sector, Legacy };
            foreach (var catalog in catalogs)
            {
                var resolved = new List<CocktailRecipe>();
                foreach (var token in tokens)
                {
                    string name = token.Trim().Normalize(NormalizationForm.FormKC);
                    if (name == "갓 레이디") name = "갓레이디";
                    if (!catalog.TryGet(name, out var recipe))
                    {
                        var matches = catalog.OrderableRecipes.Where(r =>
                            string.Equals(r.displayName, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                        if (matches.Length != 1) break;
                        recipe = matches[0];
                    }
                    if (!recipe.isOrderable || resolved.Contains(recipe)) break;
                    resolved.Add(recipe);
                }
                if (resolved.Count != tokens.Length) continue;
                ids = string.Join("|", resolved.Select(r => r.id));
                label = string.Join(" / ", resolved.Select(r => r.displayName));
                return true;
            }
            return false;
        }

        public static string KeySuffix(string ids) => ids.ToLowerInvariant().Replace("|", "_or_");
    }

    [CustomEditor(typeof(CustomerOrderData))]
    public sealed class CustomerOrderDataEditor : UnityEditor.Editor
    {
        private CustomerRecipeOptions options;
        private bool expanded;

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            if (((CustomerOrderData)target).orderType != CocktailOrderType.RecipeOrder) return;
            expanded = EditorGUILayout.Foldout(expanded, "정답 레시피 선택", true);
            if (!expanded) return;
            options ??= new CustomerRecipeOptions();
            serializedObject.Update();
            var field = serializedObject.FindProperty(nameof(CustomerOrderData.requestedRecipeId));
            var selected = RecipeTargets.Split(field.stringValue).ToList();
            if (!options.IsValid(field.stringValue))
                EditorGUILayout.HelpBox("한 목록에서 주문 가능한 레시피를 하나 이상 선택하세요.", MessageType.Warning);
            bool changed = GUILayout.Button("정답 선택 해제");
            if (changed) selected.Clear();

            DrawList("섹터 0", options.Sector);
            DrawList("기존 레시피", options.Legacy);
            if (changed)
            {
                field.stringValue = string.Join("|", selected);
                serializedObject.ApplyModifiedProperties();
            }

            void DrawList(string title, CocktailRecipeCatalog catalog)
            {
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                bool blocked = selected.Any(id => !catalog.TryGet(id, out _));
                foreach (var recipe in catalog.OrderableRecipes.OrderBy(r => r.id, StringComparer.OrdinalIgnoreCase))
                {
                    int index = selected.FindIndex(id => string.Equals(id, recipe.id, StringComparison.OrdinalIgnoreCase));
                    bool active = index >= 0;
                    using (new EditorGUI.DisabledScope(blocked && !active))
                    {
                        bool next = EditorGUILayout.ToggleLeft($"{recipe.displayName}  ({recipe.id})", active);
                        if (next == active) continue;
                        changed = true;
                        if (next) selected.Add(recipe.id);
                        else selected.RemoveAt(index);
                    }
                }
            }
        }
    }
}
