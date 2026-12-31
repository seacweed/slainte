using System;
using UnityEngine;

// Quest props live outside the shop/bottle catalog. The shelf can reuse its usual
// selection visuals, but this reference must never alias a consumable ItemDef.
[CreateAssetMenu(menuName = "Bartending/Quest Item", fileName = "quest_")]
public sealed class QuestItemDef : LiquorBottleDef
{
    private const string Directory = "Bartending/QuestItems/";

    [Header("퀘스트 전달")]
    public bool canHandOver = true;
    public bool showVolume;
    public bool showSubCategory;
    [Min(.01f)] public float worldHeight = 3.4f;
    [Tooltip("스프라이트 왼쪽 아래가 (0, 0), 오른쪽 위가 (1, 1)입니다.")]
    public Rect colliderNormalized = new Rect(0, 0, 1, 1);

    public static bool IsQuestId(string value) =>
        value != null && value.Trim().StartsWith("quest_", StringComparison.OrdinalIgnoreCase);

    public static QuestItemDef Load(string value)
    {
        if (!IsQuestId(value)) return null;
        string key = value.Trim();
        if (key.Length <= 6 || key.IndexOfAny(new[] { '/', '\\', '|', '.' }) >= 0) return null;
        var def = Resources.Load<QuestItemDef>(Directory + key);
        return def != null && string.Equals(def.id, key, StringComparison.OrdinalIgnoreCase)
            && def.IsUsable ? def : null;
    }

    public static QuestItemDef[] LoadAll() =>
        Array.FindAll(Resources.LoadAll<QuestItemDef>(Directory.TrimEnd('/')),
            def => def != null && Load(def.id) == def);

    private bool IsUsable => item == null && !string.IsNullOrWhiteSpace(displayName)
        && category != null && GetShelfSprite() != null && GetBarSprite() != null
        && worldHeight > 0f && colliderNormalized.width > 0f && colliderNormalized.height > 0f
        && colliderNormalized.xMin >= 0 && colliderNormalized.xMax <= 1
        && colliderNormalized.yMin >= 0 && colliderNormalized.yMax <= 1;
}
