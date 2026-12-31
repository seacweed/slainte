using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Slainte.Bartending
{
    // Sector CSVs use planning IDs. The liquid, stock and prefab layers keep their persistent IDs.
    public sealed class SectorRecipeData
    {
        public const string Root = "Bartending/Sector0/";
        public CocktailRecipeCatalog Recipes { get; } = new();
        private readonly Dictionary<string, string> aliases = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> supplies = new(StringComparer.OrdinalIgnoreCase);
        public bool ContainsItem(string id) => id != null && supplies.ContainsKey(id);
        public bool IsUnlimited(string id) => id != null && supplies.TryGetValue(id, out bool value) && value;

        public static SectorRecipeData Load(ItemDefCatalog items)
        {
            string Read(string name) => Resources.Load<TextAsset>(Root + name)?.text
                ?? throw new InvalidDataException("Missing sector CSV: " + name);
            return Parse(items, Read("Ingredients"), Read("Recipes"), Read("Mixes"));
        }

        public static SectorRecipeData Parse(ItemDefCatalog items, string ingredients, string recipes, string mixes)
        {
            var data = new SectorRecipeData();
            var bottles = new Dictionary<string, ItemDef>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in Rows(ingredients))
            {
                string id = Field(row, "ID");
                if (row.Get("Name").Length == 0) continue; // Planning sheet reserves unused IDs.
                string key = Field(row, "기존 ID");
                if (!items.TryGet(key, out var item) || item.displayName != row.Get("Name")
                    || !Mathf.Approximately(item.abvPercent, Number(row, "ABV"))
                    || !string.Equals(ColorUtility.ToHtmlStringRGBA(item.liquidColor), Field(row, "RGBA"),
                        StringComparison.OrdinalIgnoreCase)
                    || !bottles.TryAdd(id, item) || !bottles.TryAdd(key, item))
                    throw new InvalidDataException($"재료 ID, 이름 또는 도수가 일치하지 않습니다. {id} / {key}");
                var stock = new[] { Field(row, "Size(ml)"), Field(row, "기본 소지 개수"), Field(row, "가격") };
                if (stock.Any(v => v == "-") && !stock.All(v => v == "-"))
                    throw new InvalidDataException($"무제한 재료의 용량·수량·가격을 모두 -로 표시하세요. {id}");
                data.supplies.Add(key, stock[0] == "-");
            }

            var formulas = Rows(mixes).ToDictionary(r => Field(r, "ID"), StringComparer.OrdinalIgnoreCase);
            foreach (var row in Rows(recipes))
            {
                string id = Field(row, "ID");
                if (!formulas.Remove(id, out var mix) || mix.Get("Name") != Field(row, "Name")
                    || Field(row, "잔") != "락 글라스" || row.Get("가니쉬") != "-")
                    throw new InvalidDataException($"레시피 이름, 배합, 잔, 가니쉬 확인 필요. {id}");
                bool ice = Flag(row, "얼음 유무");
                if (mix.Get("얼음 유무").Length != 0 && Flag(mix, "얼음 유무") != ice)
                    throw new InvalidDataException($"얼음 설정 불일치. {id}");
                var recipe = new CocktailRecipe
                {
                    id = id, displayName = row.Get("Name"), englishName = Field(row, "Name_eng"),
                    glassId = "rock", toleranceMl = 10, expectedAbvPercent = Number(row, "ABV"),
                    appearsInRecipeBook = Flag(row, "레시피북 노출 여부"),
                    iceRequirement = ice ? IceRequirement.Required : IceRequirement.None,
                    pairedRecipeId = row.Get("기본/더블 짝"),
                    requiredTechnique = Field(row, "제작 방식") switch
                    {
                        "빌드" => CocktailTechnique.Build,
                        "스터" => CocktailTechnique.Stir,
                        "셰이킹" => CocktailTechnique.Shake,
                        _ => throw new InvalidDataException("지원하지 않는 제작 방식 " + id)
                    },
                    description = row.Get("텍스트") == "-" ? "" : row.Get("텍스트")
                };
                recipe.tasteTags.Add(CocktailOrderTagRules.Normalize(Field(row, "맛")));
                recipe.moodTags.Add(CocktailOrderTagRules.Normalize(Field(row, "분위기")));
                for (int i = 1; i <= 4; i++)
                {
                    string col = "재료" + i;
                    string token = mix.Get(col).Split(' ')[0];
                    if (token.Length == 0 && mix.Get(col + " 용량").Length == 0) continue;
                    if (!bottles.TryGetValue(token, out var item) || recipe.ingredients.Any(p => p.item == item))
                        throw new InvalidDataException($"누락 또는 중복 재료. {id} / {token}");
                    recipe.ingredients.Add(new CocktailRecipeIngredient
                    {
                        item = item, ingredientId = item.id, toleranceMl = recipe.toleranceMl,
                        targetMl = Number(mix, col + " 용량")
                    });
                }
                if (recipe.ingredients.Count == 0 || recipe.expectedAbvPercent > 100)
                    throw new InvalidDataException("배합 또는 도수 확인 필요. " + id);
                string legacy = row.Get("기존 ID");
                if (!string.IsNullOrEmpty(legacy))
                {
                    data.aliases.Add(legacy, id);
                    var original = Resources.Load<CocktailRecipeDef>("Bartending/Recipes/" + legacy);
                    if (original == null || original.displayName != recipe.displayName)
                        throw new InvalidDataException($"기존 레시피 연결 오류. {id} / {legacy}");
                    recipe.icon = original.icon;
                }
                data.Recipes.Add(recipe);
            }

            if (formulas.Count != 0 || data.Recipes.Count == 0)
                throw new InvalidDataException("섹터 레시피와 배합의 ID가 일치하지 않습니다.");
            foreach (var r in data.Recipes.Recipes)
            {
                if (string.IsNullOrEmpty(r.pairedRecipeId)) continue;
                if (!data.Recipes.TryGet(r.pairedRecipeId, out var pair) || pair.pairedRecipeId != r.id
                    || pair.iceRequirement != r.iceRequirement || pair.glassId != r.glassId
                    || pair.requiredTechnique != r.requiredTechnique || pair.ingredients.Count != 1
                    || r.ingredients.Count != 1 || pair.ingredients[0].item != r.ingredients[0].item
                    || !IsDouble(r.ingredients[0].targetMl, pair.ingredients[0].targetMl))
                    throw new InvalidDataException($"기본과 더블 배합 쌍이 맞지 않습니다. {r.id}");
            }
            return data;
        }

        private static bool IsDouble(float a, float b) => Mathf.Approximately(Mathf.Min(a,b) * 2, Mathf.Max(a,b));
        private static List<CsvRow> Rows(string text) => CsvTable.Parse(text.TrimStart('\uFEFF'));
        private static string Field(CsvRow row, string key) => row.Get(key).Length > 0 ? row.Get(key)
            : throw new InvalidDataException($"필수 값 누락. {row.Get("ID")} / {key}");
        private static float Number(CsvRow row, string key) =>
            float.TryParse(Field(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out float n)
                && float.IsFinite(n) && n > 0 ? n : throw new InvalidDataException($"숫자 오류. {row.Get("ID")} / {key}");
        private static bool Flag(CsvRow row, string key) => Field(row, key) switch
        {
            "O" => true, "X" => false,
            _ => throw new InvalidDataException($"O 또는 X로 입력하세요. {row.Get("ID")} / {key}")
        };

        public static bool CurrentChapter => GameProgress.Instance != null
            && string.Equals(GameProgress.Instance.CurrentChapterId, "Sector0", StringComparison.OrdinalIgnoreCase);

        // Explicit sector IDs work in episode previews too. Old orders without a new equivalent
        // retain access to their own book and bottles, even in a migrated save.
        public bool Resolve(bool inSector, CocktailOrderType type, string id, IEnumerable<string> tags, out string target)
        {
            target = id;
            if (type == CocktailOrderType.MoodOrder || type == CocktailOrderType.TasteOrder)
                return inSector && CocktailOrderTagRules.TryGetSingleTag(tags, out string tag)
                    && Recipes.Recipes.Any(r => (type == CocktailOrderType.MoodOrder ? r.moodTags : r.tasteTags).Contains(tag));
            var ids = RecipeTargets.Split(id);
            if (ids.Length == 0) return false;
            for (int i = 0; i < ids.Length; i++)
            {
                if (Recipes.TryGet(ids[i], out _)) continue;
                if (!inSector || !aliases.TryGetValue(ids[i], out string mapped)) return false;
                ids[i] = mapped;
            }
            target = string.Join("|", ids);
            return true;
        }
    }
}
