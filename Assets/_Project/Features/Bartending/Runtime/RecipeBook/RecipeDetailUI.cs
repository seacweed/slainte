using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Slainte.Bartending;

// 상세 화면의 기존 칩 두 칸을 맛과 분위기 표시에 사용한다.
public class RecipeDetailUI : MonoBehaviour
{
    private const int MaxTagChips = 2;

    [Header("Header")]
    [SerializeField] private Image    iconImage;
    [SerializeField] private TMP_Text nameText;
    [SerializeField] private TMP_Text abvText;

    [Header("Ingredients")]
    [SerializeField] private Transform             ingredientListContent;
    [SerializeField] private RecipeIngredientRowUI ingredientRowPrefab;
    [Tooltip("Label sprite for every ingredient until per-category colors exist (element-BG-pink).")]
    [SerializeField] private Sprite                defaultIngredientLabel;

    [Header("Mood Chips")]
    [Tooltip("Bottom-aligned vertical layout. Chips fill from the bottom slot upward.")]
    [SerializeField] private Transform       moodChipContent;
    [SerializeField] private RecipeTagChipUI moodChipPrefab;

    [Header("Description")]
    [SerializeField] private TMP_Text descriptionText;

    private readonly List<GameObject> _spawned = new();

    public void Bind(CocktailRecipe recipe)
    {
        ClearSpawned();
        if (recipe != null && !recipe.appearsInRecipeBook) recipe = null;

        if (iconImage)
        {
            iconImage.sprite = recipe?.icon;
            iconImage.enabled = iconImage.sprite != null;
        }
        if (nameText) nameText.text = recipe?.displayName ?? string.Empty;
        if (abvText) abvText.text = recipe == null ? string.Empty : $"ALC {recipe.expectedAbvPercent:0.0}%";
        if (descriptionText) descriptionText.text = recipe?.description ?? string.Empty;
        if (recipe == null) return;

        PopulateIngredients(recipe);
        PopulateTagChips(recipe);
    }

    private void PopulateIngredients(CocktailRecipe recipe)
    {
        if (!ingredientListContent || !ingredientRowPrefab) return;

        foreach (CocktailRecipeIngredient ingredient in recipe.ingredients)
        {
            if (ingredient == null) continue;
            RecipeIngredientRowUI row = Instantiate(ingredientRowPrefab, ingredientListContent);
            string ingredientName = ingredient.item != null ? ingredient.item.displayName : ingredient.ingredientId;
            row.Setup(ingredientName, ingredient.targetMl, ResolveIngredientLabel(ingredient));
            _spawned.Add(row.gameObject);
        }
    }

    // 재료 카테고리별 색 스프라이트가 준비되면 여기서 카테고리 → 스프라이트를 고른다. 지금은 모두 기본(분홍).
    private Sprite ResolveIngredientLabel(CocktailRecipeIngredient ingredient)
    {
        return defaultIngredientLabel;
    }

    private void PopulateTagChips(CocktailRecipe recipe)
    {
        if (!moodChipContent || !moodChipPrefab) return;

        // 단일 태그 레시피는 위에 맛, 아래에 분위기를 표시한다.
        // 기존 복수 태그 레시피는 원래의 분위기 두 칸을 유지한다.
        bool singlePair = recipe.tasteTags.Count == 1 && recipe.moodTags.Count == 1;
        int count = 0;
        foreach (string tag in recipe.moodTags)
        {
            if (string.IsNullOrWhiteSpace(tag)) continue;
            AddChip(singlePair ? $"분위기 {tag}" : tag);
            if (++count >= MaxTagChips) break;
        }
        if (singlePair)
            foreach (string tag in recipe.tasteTags) AddChip($"맛 {tag}");

        void AddChip(string text)
        {
            RecipeTagChipUI chip = Instantiate(moodChipPrefab, moodChipContent);
            chip.Setup(text);
            chip.transform.SetAsFirstSibling();
            _spawned.Add(chip.gameObject);
        }
    }

    private void ClearSpawned()
    {
        foreach (GameObject go in _spawned)
        {
            if (!go) continue;
            go.SetActive(false);
            Destroy(go);
        }
        _spawned.Clear();
    }
}
