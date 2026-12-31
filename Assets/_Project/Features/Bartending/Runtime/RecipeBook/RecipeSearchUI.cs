using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using TMPro;
using UnityEngine.UI;
using Slainte.Bartending;
using Slainte.Content;

public enum RecipeSearchCategory
{
    Mood,
    Taste
}

public class RecipeSearchUI : MonoBehaviour
{
    private enum DetailOrigin
    {
        CategoryResults,
        SearchInline
    }

    [Serializable]
    private class CategoryHeaderConfig
    {
        public RecipeSearchCategory category;
        public string               title;
        public Sprite               headerIcon;
    }

    [Header("Views")]
    [SerializeField] private GameObject mainView;
    [SerializeField] private GameObject categoryView;
    [SerializeField] private GameObject resultsView;
    [SerializeField] private GameObject detailView;

    [Header("Category Header (Category View)")]
    [SerializeField] private TMP_Text categoryTitleText;
    [SerializeField] private Image    categoryHeaderIcon;
    [SerializeField] private Button   backButton;

    [Header("Results Header (Results View)")]
    [SerializeField] private TMP_Text resultsTitleText;
    [SerializeField] private Button   resultsBackButton;

    [Header("Category Buttons (Main View)")]
    [SerializeField] private GameObject categoryButtonsRoot;
    [SerializeField] private Button     moodButton;
    [SerializeField] private Button     tasteButton;
    [Tooltip("Search by ingredient is not implemented yet. Shown like the design but never hovers or clicks.")]
    [SerializeField] private HoverSwapButton ingredientButton;

    [Header("Category Options (Category View)")]
    [SerializeField] private Transform               optionsContent;
    [SerializeField] private RecipeSearchOptionButton optionButtonPrefab;

    [Header("Category Headers")]
    [SerializeField]
    private List<CategoryHeaderConfig> categoryHeaders = new List<CategoryHeaderConfig>
    {
        new CategoryHeaderConfig { category = RecipeSearchCategory.Mood },
        new CategoryHeaderConfig { category = RecipeSearchCategory.Taste },
    };

    [Header("Tag Palette")]
    [SerializeField] private TasteMoodTagPaletteDef tagPalette;

    [Header("Search (Main View)")]
    [SerializeField] private TMP_InputField searchInputField;
    [SerializeField] private Button         searchButton;
    [SerializeField] private GameObject     searchResultsRoot;
    [SerializeField] private Transform      searchResultsContent;

    [Header("Recipe List")]
    [SerializeField] private Transform          resultsContent;
    [SerializeField] private RecipeListItemUI   recipeListItemPrefab;

    [Header("Detail View")]
    [SerializeField] private RecipeDetailUI recipeDetailUI;
    [SerializeField] private Button         detailBackButton;

    private RecipeSearchCategory _currentCategory;
    private DetailOrigin         _detailOrigin;
    private CocktailRecipeCatalog _catalog;
    public IReadOnlyList<CocktailRecipe> BookRecipes { get; private set; } = Array.Empty<CocktailRecipe>();
    public IReadOnlyList<CocktailRecipe> SearchResults { get; private set; } = Array.Empty<CocktailRecipe>();

    void Awake()
    {
        BindScreenClick(moodButton, () => ShowCategory(RecipeSearchCategory.Mood));
        BindScreenClick(tasteButton, () => ShowCategory(RecipeSearchCategory.Taste));
        BindScreenClick(backButton, ShowMain);
        BindScreenClick(resultsBackButton, BackFromResults);
        BindScreenClick(detailBackButton, BackFromDetail);
        BindScreenClick(searchButton, OnSearchSubmit);
        if (searchInputField) searchInputField.onSubmit.AddListener(_ => OnSearchSubmit());
        // 재료로 찾기는 아직 기능이 없어 시안대로 자리만 보여 주고 반응하지 않게 둔다.
        if (ingredientButton) ingredientButton.SetInteractable(false);

        // A business session may have supplied its catalog before this view was enabled.
        if (_catalog == null) SetCatalog(null);
    }

    private static void BindScreenClick(UnityEngine.UI.Button button, Action onClick)
    {
        if (!button) return;

        button.onClick.AddListener(() =>
        {
            SlainteSfx.Play("sfx_click_screen");
            onClick();
        });
    }

    public void SetCatalog(CocktailRecipeCatalog catalog)
    {
        _catalog = catalog ?? CocktailRecipeDataLoader.LoadDefault(
            ItemDefCatalog.LoadFromResources(ProjectResourcePaths.BartendingItems));
        BookRecipes = _catalog.Recipes
            .Where(recipe => recipe != null && recipe.appearsInRecipeBook)
            .OrderBy(recipe => recipe.id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        ClearContent(optionsContent);
        ClearContent(resultsContent);
        if (resultsTitleText) resultsTitleText.text = string.Empty;
        if (recipeDetailUI) recipeDetailUI.Bind(null);
        ShowMain();
    }

    // Called by RecipeBookUI only when the book transitions from disabled back to enabled
    // (e.g. EpisodeMode -> OrderMode/CraftingMode). Plain Tab-toggle open/close must not reset.
    public void ResetToMain() => ShowMain();

    public bool IsSearchFocused => searchInputField != null && searchInputField.isFocused;

    public void ShowMain()
    {
        SearchResults = Array.Empty<CocktailRecipe>();
        if (searchInputField) searchInputField.SetTextWithoutNotify(string.Empty);
        ClearContent(searchResultsContent);
        SetSearchActive(false);
        SetViews(main: true, category: false, results: false, detail: false);
    }

    public void ShowCategory(RecipeSearchCategory category)
    {
        SearchResults = Array.Empty<CocktailRecipe>();
        _currentCategory = category;

        CategoryHeaderConfig header = categoryHeaders.FirstOrDefault(c => c.category == category);
        if (categoryTitleText) categoryTitleText.text = header?.title;
        if (categoryHeaderIcon)
        {
            categoryHeaderIcon.sprite = header?.headerIcon;
            categoryHeaderIcon.gameObject.SetActive(header?.headerIcon != null);
        }

        SetViews(main: false, category: true, results: false, detail: false);
        PopulateOptions(category);
    }

    private void OnSearchSubmit()
    {
        string query = searchInputField ? searchInputField.text.Trim() : string.Empty;
        if (string.IsNullOrEmpty(query))
        {
            ShowMain();
            return;
        }

        SetSearchActive(true);
        var matches = BookRecipes.Where(recipe =>
            Matches(recipe.displayName, query) || Matches(recipe.englishName, query)).ToArray();
        PopulateRecipeList(searchResultsContent, matches, recipe => ShowDetail(recipe, DetailOrigin.SearchInline));
        SetViews(main: true, category: false, results: false, detail: false);
    }

    private static bool Matches(string name, string query) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

    private void SetSearchActive(bool active)
    {
        if (categoryButtonsRoot) categoryButtonsRoot.SetActive(!active);
        if (searchResultsRoot)   searchResultsRoot.SetActive(active);
    }

    private void PopulateOptions(RecipeSearchCategory category)
    {
        ClearContent(optionsContent);
        if (!optionButtonPrefab || !optionsContent) return;

        // Keep the authored order where possible. A new sector may contain tags
        // that were never in the palette, while hidden recipes must not add options.
        var tags = new HashSet<string>(BookRecipes.SelectMany(recipe => Tags(recipe, category)),
            StringComparer.OrdinalIgnoreCase);
        var palette = category == RecipeSearchCategory.Mood ? tagPalette?.moodEntries : tagPalette?.tasteEntries;
        if (palette != null)
            foreach (var entry in palette)
                if (entry != null && tags.Remove(entry.tag))
                    AddOption(entry.tag);

        foreach (string tag in tags.OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase))
            AddOption(tag);

        void AddOption(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return;
            var option = Instantiate(optionButtonPrefab, optionsContent);
            option.Setup(tag, selected => OnTagSelected(category, selected));
        }
    }

    private static HashSet<string> Tags(CocktailRecipe recipe, RecipeSearchCategory category) =>
        category == RecipeSearchCategory.Mood ? recipe.moodTags : recipe.tasteTags;

    private void OnTagSelected(RecipeSearchCategory category, string tag)
    {
        SlainteSfx.Play("sfx_click_screen");
        var matches = BookRecipes.Where(recipe => Tags(recipe, category).Contains(tag)).ToArray();
        PopulateRecipeList(resultsContent, matches, recipe => ShowDetail(recipe, DetailOrigin.CategoryResults));

        if (resultsTitleText) resultsTitleText.text = tag;

        SetViews(main: false, category: false, results: true, detail: false);
    }

    private void BackFromResults()
    {
        ShowCategory(_currentCategory);
    }

    private void ShowDetail(CocktailRecipe recipe, DetailOrigin origin)
    {
        // A button from the previous catalog can still exist until the end of the frame.
        if (recipe == null || !recipe.appearsInRecipeBook || !BookRecipes.Contains(recipe)) return;
        SlainteSfx.Play("sfx_click_screen");
        _detailOrigin = origin;
        recipeDetailUI?.Bind(recipe);
        SetViews(main: false, category: false, results: false, detail: true);
    }

    private void BackFromDetail()
    {
        if (_detailOrigin == DetailOrigin.SearchInline)
        {
            SetSearchActive(true);
            SetViews(main: true, category: false, results: false, detail: false);
        }
        else
        {
            SetViews(main: false, category: false, results: true, detail: false);
        }
    }

    private void PopulateRecipeList(Transform content, IReadOnlyList<CocktailRecipe> recipes, Action<CocktailRecipe> onClick)
    {
        SearchResults = recipes;
        ClearContent(content);
        if (!content || !recipeListItemPrefab) return;

        foreach (CocktailRecipe recipe in recipes)
        {
            RecipeListItemUI item = Instantiate(recipeListItemPrefab, content);
            item.Setup(recipe, onClick);
        }
    }

    private void SetViews(bool main, bool category, bool results, bool detail)
    {
        if (mainView)     mainView.SetActive(main);
        if (categoryView) categoryView.SetActive(category);
        if (resultsView)  resultsView.SetActive(results);
        if (detailView)   detailView.SetActive(detail);
    }

    private static void ClearContent(Transform content)
    {
        if (!content) return;
        for (int i = content.childCount - 1; i >= 0; i--)
        {
            var child = content.GetChild(i).gameObject;
            child.SetActive(false);
            Destroy(child);
        }
    }
}
