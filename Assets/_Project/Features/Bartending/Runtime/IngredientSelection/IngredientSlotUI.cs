using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Slainte.Bartending
{
    // 술 선택 공간의 재료 하나. 호버·라벨·클릭 가드는 SelectionSlotUI가 맡고, 여기서는 재료 정의를
    // 아이콘·이름·소분류로 표시하고 재고 없음을 _dis 이미지(없으면 반투명)로 나타낸다. 호버 라벨에는
    // 술장 잔량을 stock_ 아이콘 줄로, 재고가 없고 배송 가능하면 배송 가격 줄을 덧붙인다. 클릭하면 소유
    // 컨트롤러(IngredientSelectionUI)가 병이나 가니쉬를 꺼내 손에 쥐여 주거나 배송을 주문한다.
    // 호버 순간 최신 재고·소지금으로 라벨을 다시 채워 달라고 요청받는 소유자.
    // 소지금은 변경 이벤트가 없어, 라벨이 보이는 시점에 다시 묻는 것이 가장 싸고 정확하다.
    public interface IIngredientSlotRefresher
    {
        void RefreshSlot(IngredientSlotUI slot);
    }

    public sealed class IngredientSlotUI : SelectionSlotUI
    {
        [Header("Icon")]
        [SerializeField] private Image icon;

        [Header("Stock Icons")]
        [SerializeField] private LiquorStockLevelPalette stockLevelPalette;
        [Tooltip("Row that holds one icon per bottleCount. The template child is cloned at runtime.")]
        [SerializeField] private RectTransform stockIconRow;
        [SerializeField] private Image stockIconTemplate;

        [Header("Delivery")]
        [SerializeField] private GameObject deliveryPriceRoot;
        [SerializeField] private TMP_Text deliveryPriceLabel;
        [SerializeField] private Color affordablePriceColor = Color.white;
        [SerializeField] private Color unaffordablePriceColor = new Color(1f, 0.35f, 0.35f, 1f);

        private readonly List<Image> stockIcons = new List<Image>();

        public LiquorBottleDef Definition { get; private set; }
        public bool IsDepleted { get; private set; }
        public bool IsCheckedOut { get; private set; }
        public bool IsUnlimited { get; private set; }
        public bool TryGetShelfWorldSize(out Vector2 size, BartendingViewport viewport = null)
            => BartendingViewport.TryGetImageWorldSize(icon, out size, viewport, transform as RectTransform);

        // The original 160 x 320 icon is width-limited. Extend only its canvas,
        // keeping the same rendered height for both shelf and disabled art.
        private float referenceWidth;
        private void FitShelfSprite(Sprite sprite)
        {
            if (icon == null || sprite == null || Definition is GarnishDef) return;
            if (referenceWidth <= 0f) referenceWidth = icon.rectTransform.rect.width;
            if (referenceWidth <= 0f) return;
            float width = referenceWidth;
            if (BartendingArtFrame.IsSupported(sprite.rect.size))
                width *= sprite.rect.width / BartendingArtFrame.Width;
            if (!Mathf.Approximately(icon.rectTransform.rect.width, width))
                icon.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        }

        protected override void PlayHoverSound()
        {
            if (Definition is GarnishDef) CraftingSfx.PlayGarnishHover();
            else if (Definition != null) SlainteSfx.PlayVariant(CraftingSfx.BottleHover);
        }

        protected override void OnInitialize()
        {
            if (icon != null)
                icon.raycastTarget = false;
            if (stockIconTemplate != null)
            {
                stockIconTemplate.raycastTarget = false;
                stockIconTemplate.gameObject.SetActive(false);
            }
            if (deliveryPriceLabel != null)
                deliveryPriceLabel.raycastTarget = false;
            if (deliveryPriceRoot != null)
                deliveryPriceRoot.SetActive(false);
        }

        public void Setup(LiquorBottleDef definition, ISelectionSlotOwner selection)
        {
            EnsureInitialized();
            Definition = definition;
            BindOwner(selection);

            if (icon != null)
            {
                Sprite sprite = definition != null ? definition.GetShelfSprite() : null;
                icon.sprite = sprite;
                icon.enabled = sprite != null;
                icon.preserveAspect = true;
                FitShelfSprite(sprite);
                var disabled = definition != null ? definition.GetShelfDisabledSprite() : null;
                if (definition is not GarnishDef && sprite != null && BartendingArtFrame.IsSupported(sprite.rect.size))
                {
                    float w = Mathf.Max(sprite.rect.width, disabled != null ? disabled.rect.width : 0f);
                    if (w > BartendingArtFrame.Width)
                        ((RectTransform)transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                            referenceWidth * w / BartendingArtFrame.Width);
                }
            }

            SetLabels(
                definition != null ? definition.displayName : string.Empty,
                DescribeStock(definition, false),
                definition != null && definition.category != null
                    ? definition.category.color
                    : (Color?)null);
        }

        private static string DescribeStock(LiquorBottleDef definition, bool unlimited)
        {
            if (definition == null) return string.Empty;
            var quest = definition as QuestItemDef;
            string category = quest == null || quest.showSubCategory ? definition.subCategory : string.Empty;
            string detail = quest != null
                ? (quest.showVolume ? $"{definition.unitVolume:0.#}ml" : string.Empty)
                : (unlimited ? "무제한" : string.Empty);
            if (string.IsNullOrWhiteSpace(category)) return detail;
            return string.IsNullOrEmpty(detail) ? category : $"{category} · {detail}";
        }

        // 병을 꺼내도 전체 재고를 표시한다. 꺼내 둔 빈 병도 배송으로 채울 수 있다.
        public void SetStock(float shelfAmount, BottleDeliveryOffer offer, bool checkedOut = false, bool unlimited = false)
        {
            EnsureInitialized();
            if (Definition == null)
                return;

            if (unlimited != IsUnlimited && subCategoryLabel != null)
                subCategoryLabel.text = DescribeStock(Definition, unlimited);
            IsUnlimited = unlimited;
            bool finiteStock = !unlimited && Definition is not QuestItemDef;
            IsDepleted = finiteStock && shelfAmount <= 0.01f;
            IsCheckedOut = checkedOut;
            ApplyAvailabilityVisual(!IsDepleted && !IsCheckedOut);
            if (stockIconRow != null) stockIconRow.gameObject.SetActive(finiteStock);
            if (finiteStock) RefreshStockIcons(shelfAmount);
            RefreshDeliveryPrice(finiteStock ? offer : BottleDeliveryOffer.None);
        }

        // 꺼낸 상태와 재고 없음은 전용 _dis 이미지로 표시한다. 전용 이미지가 없는 재료(가니쉬 등)만
        // 기존처럼 반투명으로 대신한다 — _dis 아트 자체가 비활성 표현이라 알파를 겹치면 이중으로 흐려진다.
        private void ApplyAvailabilityVisual(bool available)
        {
            if (icon == null)
                return;

            Sprite disabledSprite = Definition.GetShelfDisabledSprite();
            bool swapSprite = !available && disabledSprite != null;
            Sprite target = swapSprite ? disabledSprite : Definition.GetShelfSprite();
            if (icon.sprite != target)
            {
                icon.sprite = target;
                FitShelfSprite(target);
            }

            Color color = icon.color;
            color.a = available || swapSprite ? 1f : depletedAlpha;
            icon.color = color;
        }

        // 기존 술장 정보카드와 같은 규칙: 가득 찬 병 → 따 둔 병 1칸(남은 비율) → 빈 병 순으로
        // bottleCount칸을 채운다.
        private void RefreshStockIcons(float shelfAmount)
        {
            if (stockLevelPalette == null || stockIconRow == null || stockIconTemplate == null)
                return;

            int bottleCount = Mathf.Max(0, Definition.bottleCount);
            float unit = Mathf.Max(0.01f, Definition.unitVolume);
            float clamped = Mathf.Clamp(shelfAmount, 0f, Definition.MaxAmount);
            int fullCount = Mathf.Min(bottleCount, Mathf.FloorToInt((clamped + 0.01f) / unit));
            float remainder = Mathf.Max(0f, clamped - fullCount * unit);
            bool hasInUse = remainder > 0.01f && fullCount < bottleCount;

            EnsureStockIconCount(bottleCount);
            for (int i = 0; i < stockIcons.Count; i++)
            {
                Image stockIcon = stockIcons[i];
                bool inRange = i < bottleCount;
                stockIcon.gameObject.SetActive(inRange);
                if (!inRange)
                    continue;

                float ratio = i < fullCount ? 1f
                    : hasInUse && i == fullCount ? remainder / unit
                    : 0f;
                Sprite sprite = stockLevelPalette.GetSprite(ratio);
                stockIcon.sprite = sprite;
                stockIcon.enabled = sprite != null;
            }
        }

        // 아이콘은 필요한 수만큼만 한 번 복제해 재사용한다(재고 변화마다 생성·파괴하지 않음).
        private void EnsureStockIconCount(int count)
        {
            while (stockIcons.Count < count)
            {
                Image clone = Instantiate(stockIconTemplate, stockIconRow);
                clone.name = stockIconTemplate.name + "_" + stockIcons.Count;
                clone.raycastTarget = false;
                stockIcons.Add(clone);
            }
        }

        protected override void SetHoverDecorations(bool visible)
        {
            if (visible && Owner is IIngredientSlotRefresher refresher)
                refresher.RefreshSlot(this);
            base.SetHoverDecorations(visible);
        }

        private void RefreshDeliveryPrice(BottleDeliveryOffer offer)
        {
            if (deliveryPriceRoot == null)
                return;

            deliveryPriceRoot.SetActive(offer.Show);
            if (!offer.Show || deliveryPriceLabel == null)
                return;

            deliveryPriceLabel.text = offer.Price.ToString("N0");
            deliveryPriceLabel.color = offer.Affordable ? affordablePriceColor : unaffordablePriceColor;
        }
    }
}
