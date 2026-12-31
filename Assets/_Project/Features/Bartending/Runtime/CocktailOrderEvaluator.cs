using System.Text;

namespace Slainte.Bartending
{
    public enum CocktailOrderEvaluationOutcome
    {
        Bad,
        MidWrongMenu,
        MidIce,
        MidGlass,
        MidIceGlass,
        Good,
        Over,
        Under
    }

    public sealed class CocktailOrderEvaluationResult
    {
        public GeneratedCocktailOrder order;
        public CocktailEvaluationResult detectedRecipeResult;
        public CocktailEvaluationResult requestedRecipeResult;
        public CocktailOrderEvaluationOutcome outcome = CocktailOrderEvaluationOutcome.Bad;
        public bool isSuccess;
        public string failureReason;

        public string ToDebugString()
        {
            StringBuilder builder = new StringBuilder();
            builder.Append(isSuccess ? "주문 성공" : "주문 실패");
            builder.Append(" | ");
            builder.Append(outcome);
            builder.Append(" | ");
            builder.Append(order != null ? order.line : "진행 중인 주문 없음");
            builder.AppendLine();

            if (order != null)
            {
                builder.Append("요청 레시피: ");
                builder.Append(order.RequestedRecipeName);
                builder.Append(" (");
                builder.Append(CocktailOrderEvaluator.GetOrderTypeLabel(order.orderType));
                builder.AppendLine(")");
            }

            if (!string.IsNullOrWhiteSpace(failureReason))
                builder.AppendLine(failureReason);

            if (detectedRecipeResult != null)
            {
                builder.Append("감지된 레시피: ");
                builder.Append(GetRecipeLabel(detectedRecipeResult));
                builder.Append(" | ");
                builder.Append(detectedRecipeResult.isSuccess ? "레시피 일치" : "레시피 불일치");
                builder.AppendLine();
            }

            if (requestedRecipeResult != null)
            {
                builder.AppendLine("요청 레시피 판정:");
                builder.Append(requestedRecipeResult.ToDebugString());
            }

            return builder.ToString();
        }

        private static string GetRecipeLabel(CocktailEvaluationResult result)
        {
            if (result == null || result.matchedRecipe == null)
                return "레시피 없음";

            if (!string.IsNullOrWhiteSpace(result.matchedRecipe.displayName))
                return result.matchedRecipe.displayName;

            return result.matchedRecipe.id;
        }
    }

    // Resolve each accepted answer before comparing a different detected menu.
    public sealed class CocktailOrderEvaluator
    {
        private readonly CocktailEvaluator cocktailEvaluator;

        public CocktailOrderEvaluator(CocktailEvaluator cocktailEvaluator)
        {
            this.cocktailEvaluator = cocktailEvaluator;
        }

        public CocktailOrderEvaluationResult Evaluate(GeneratedCocktailOrder order, CocktailComposition composition)
        {
            CocktailEvaluationResult detectedRecipeResult = cocktailEvaluator != null
                ? cocktailEvaluator.Evaluate(composition)
                : null;

            return Evaluate(order, composition, detectedRecipeResult);
        }

        public CocktailOrderEvaluationResult Evaluate(
            GeneratedCocktailOrder order,
            CocktailComposition composition,
            CocktailEvaluationResult detectedRecipeResult)
        {
            if (order == null)
            {
                return new CocktailOrderEvaluationResult
                {
                    order = null,
                    detectedRecipeResult = detectedRecipeResult,
                    isSuccess = false,
                    failureReason = "진행 중인 주문이 없습니다."
                };
            }

            switch (order.orderType)
            {
                case CocktailOrderType.RecipeOrder:
                case CocktailOrderType.RecipeModifierOrder:
                case CocktailOrderType.CustomRecipeOrder:
                case CocktailOrderType.EpisodeOrder:
                    return EvaluateRecipeOrder(order, composition, detectedRecipeResult);
                case CocktailOrderType.TasteOrder:
                    return EvaluateTagOrder(order, composition, detectedRecipeResult, true);
                case CocktailOrderType.MoodOrder:
                    return EvaluateTagOrder(order, composition, detectedRecipeResult, false);
                default:
                    return new CocktailOrderEvaluationResult
                    {
                        order = order,
                        detectedRecipeResult = detectedRecipeResult,
                        isSuccess = false,
                        failureReason = $"'{GetOrderTypeLabel(order.orderType)}' 주문 유형은 아직 지원하지 않습니다."
                    };
            }
        }

        private CocktailOrderEvaluationResult EvaluateTagOrder(
            GeneratedCocktailOrder order,
            CocktailComposition composition,
            CocktailEvaluationResult detectedRecipeResult,
            bool tasteOrder)
        {
            System.Collections.Generic.HashSet<string> required = tasteOrder
                ? order.requiredTasteTags
                : order.requiredMoodTags;
            bool hasRequirement = required != null && required.Count > 0;
            CocktailEvaluationResult requestedResult = null;
            if (hasRequirement && cocktailEvaluator != null && composition != null)
            {
                requestedResult = cocktailEvaluator.EvaluateFirstOrderable(
                    composition,
                    recipe => HasRequiredTags(recipe, required, tasteOrder),
                    true);
            }
            else if (hasRequirement
                && detectedRecipeResult != null
                && HasRequiredTags(detectedRecipeResult.matchedRecipe, required, tasteOrder))
            {
                requestedResult = detectedRecipeResult;
            }

            CocktailOrderEvaluationOutcome outcome = hasRequirement
                ? ClassifyRequestedOutcome(requestedResult)
                : CocktailOrderEvaluationOutcome.Bad;
            if (outcome == CocktailOrderEvaluationOutcome.Bad
                && detectedRecipeResult != null
                && detectedRecipeResult.isSuccess)
            {
                outcome = CocktailOrderEvaluationOutcome.MidWrongMenu;
            }

            bool success = IsRequestedOrderSuccess(outcome);
            string label = tasteOrder ? "맛" : "분위기";
            return new CocktailOrderEvaluationResult
            {
                order = order,
                detectedRecipeResult = detectedRecipeResult,
                requestedRecipeResult = requestedResult ?? detectedRecipeResult,
                outcome = outcome,
                isSuccess = success,
                failureReason = success
                    ? string.Empty
                    : !hasRequirement
                        ? $"이 주문에 {label} 태그가 설정되지 않았습니다."
                        : outcome == CocktailOrderEvaluationOutcome.MidWrongMenu
                            ? $"제출한 칵테일이 요청한 {label} 조건과 일치하지 않습니다."
                        : detectedRecipeResult == null || !detectedRecipeResult.isSuccess
                            ? "제출한 칵테일이 알려진 레시피와 일치하지 않습니다."
                            : $"제출한 칵테일이 요청한 {label} 조건과 일치하지 않습니다."
            };
        }

        private CocktailOrderEvaluationResult EvaluateRecipeOrder(
            GeneratedCocktailOrder order,
            CocktailComposition composition,
            CocktailEvaluationResult detectedRecipeResult)
        {
            CocktailEvaluationResult best = null;
            var outcome = CocktailOrderEvaluationOutcome.Bad;
            int rank = -1;
            float distance = float.MaxValue;
            var candidates = order.acceptedRecipes;
            int count = candidates.Length;
            for (int i = 0; i < System.Math.Max(1, count); i++)
            {
                string id = count == 0 ? order.requestedRecipeId : candidates[i].id;
                var result = cocktailEvaluator?.EvaluateRecipe(id, composition);
                var candidate = ClassifyRequestedOutcome(result);
                int priority = candidate switch
                {
                    CocktailOrderEvaluationOutcome.Good => 4,
                    CocktailOrderEvaluationOutcome.MidIceGlass => 2,
                    CocktailOrderEvaluationOutcome.Bad => 0,
                    _ => 3
                };
                float delta = float.MaxValue;
                if (candidate == CocktailOrderEvaluationOutcome.Bad && HasOnlyVolumeError(result))
                {
                    float error = result.ingredients[0].deltaMl;
                    candidate = error > 0 ? CocktailOrderEvaluationOutcome.Over : CocktailOrderEvaluationOutcome.Under;
                    priority = 1;
                    delta = System.Math.Abs(error);
                }
                if (priority < rank || (priority == rank && delta >= distance)) continue;
                best = result;
                outcome = candidate;
                rank = priority;
                distance = delta;
                if (outcome == CocktailOrderEvaluationOutcome.Good) break;
            }

            // A double is still a real menu for other orders. Exclude only this answer's
            // explicit twin from the wrong-menu fallback and only during this evaluation.
            var detected = detectedRecipeResult?.matchedRecipe;
            if (rank <= 1 && detectedRecipeResult?.isSuccess == true && detected != null
                && !string.Equals(detected.id, best?.matchedRecipe?.pairedRecipeId, System.StringComparison.OrdinalIgnoreCase)
                && !string.Equals(detected.id, best?.matchedRecipe?.id, System.StringComparison.OrdinalIgnoreCase))
                outcome = CocktailOrderEvaluationOutcome.MidWrongMenu;

            bool success = IsRequestedOrderSuccess(outcome);
            return new CocktailOrderEvaluationResult
            {
                order = order,
                detectedRecipeResult = detectedRecipeResult,
                requestedRecipeResult = best,
                outcome = outcome,
                isSuccess = success,
                failureReason = success ? string.Empty : outcome switch
                {
                    CocktailOrderEvaluationOutcome.Over => "주문량보다 많이 따랐습니다.",
                    CocktailOrderEvaluationOutcome.Under => "주문량보다 적게 따랐습니다.",
                    _ => BuildRecipeOrderFailure(order, detectedRecipeResult, best)
                }
            };
        }

        private static bool HasOnlyVolumeError(CocktailEvaluationResult result)
        {
            if (result?.matchedRecipe == null || result.ingredients.Count != 1
                || !result.glassValid || !result.iceValid || !result.shakeIceValid || !result.techniqueValid
                || !result.extrasValid || result.extraIngredients.Count != 0) return false;
            var part = result.ingredients[0];
            return part.isResolved && !part.isWithinTolerance && part.actualMl > 0 && float.IsFinite(part.actualMl);
        }

        // coreValid(배합·기법·추가재료 조건)가 이미 깨졌다면 잔/얼음을 볼 것도 없이 Bad다.
        // coreValid인데 잔/얼음만 어긋난 경우에만 Mid* 등급을 주되, 제출한 잔 자체가 알려진
        // 잔 종류가 아니면(오타·미등록 glassId) "부분 성공"으로 인정하지 않고 Bad로 취급한다.
        private CocktailOrderEvaluationOutcome ClassifyRequestedOutcome(
            CocktailEvaluationResult result)
        {
            if (result == null || result.matchedRecipe == null)
                return CocktailOrderEvaluationOutcome.Bad;
            if (result.isSuccess)
                return CocktailOrderEvaluationOutcome.Good;
            if (!result.coreValid)
                return CocktailOrderEvaluationOutcome.Bad;

            bool glassInvalid = !result.glassValid;
            bool iceInvalid = !result.iceValid;
            if (glassInvalid
                && (cocktailEvaluator == null
                    || !cocktailEvaluator.IsKnownGlass(result.actualGlassId)))
            {
                return CocktailOrderEvaluationOutcome.Bad;
            }

            if (glassInvalid && iceInvalid)
                return CocktailOrderEvaluationOutcome.MidIceGlass;
            if (iceInvalid)
                return CocktailOrderEvaluationOutcome.MidIce;
            if (glassInvalid)
                return CocktailOrderEvaluationOutcome.MidGlass;
            return CocktailOrderEvaluationOutcome.Bad;
        }

        private static bool HasRequiredTags(
            CocktailRecipe recipe,
            System.Collections.Generic.HashSet<string> required,
            bool tasteOrder)
        {
            if (recipe == null || required == null || required.Count == 0)
                return false;

            System.Collections.Generic.HashSet<string> actual = tasteOrder
                ? recipe.tasteTags
                : recipe.moodTags;
            if (actual == null)
                return false;

            foreach (string tag in required)
            {
                if (!actual.Contains(tag))
                    return false;
            }

            return true;
        }

        private static bool IsRequestedOrderSuccess(CocktailOrderEvaluationOutcome outcome)
        {
            return outcome == CocktailOrderEvaluationOutcome.Good
                || outcome == CocktailOrderEvaluationOutcome.MidIce
                || outcome == CocktailOrderEvaluationOutcome.MidGlass
                || outcome == CocktailOrderEvaluationOutcome.MidIceGlass;
        }

        private static string BuildRecipeOrderFailure(
            GeneratedCocktailOrder order,
            CocktailEvaluationResult detectedRecipeResult,
            CocktailEvaluationResult requestedRecipeResult)
        {
            string requestedName = order != null ? order.RequestedRecipeName : "요청 레시피";

            if (detectedRecipeResult != null
                && detectedRecipeResult.isSuccess
                && detectedRecipeResult.matchedRecipe != null
                && order != null
                && !string.Equals(detectedRecipeResult.matchedRecipe.id, order.requestedRecipeId, System.StringComparison.OrdinalIgnoreCase))
            {
                return $"{GetRecipeLabel(detectedRecipeResult)}을 제출했지만 주문은 {requestedName}입니다.";
            }

            if (requestedRecipeResult != null && !string.IsNullOrWhiteSpace(requestedRecipeResult.failureReason))
                return $"{requestedName} 조건을 만족하지 않습니다: {requestedRecipeResult.failureReason}.";

            return $"{requestedName} 조건을 만족하지 않습니다.";
        }

        private static string GetRecipeLabel(CocktailEvaluationResult result)
        {
            if (result == null || result.matchedRecipe == null)
                return "레시피 없음";

            if (!string.IsNullOrWhiteSpace(result.matchedRecipe.displayName))
                return result.matchedRecipe.displayName;

            return result.matchedRecipe.id;
        }

        internal static string GetOrderTypeLabel(CocktailOrderType orderType)
        {
            return orderType switch
            {
                CocktailOrderType.RecipeOrder => "레시피 주문",
                CocktailOrderType.RecipeModifierOrder => "조건 변경 주문",
                CocktailOrderType.TasteOrder => "맛 주문",
                CocktailOrderType.MoodOrder => "분위기 주문",
                CocktailOrderType.CustomRecipeOrder => "수제 레시피 주문",
                CocktailOrderType.EpisodeOrder => "에피소드 주문",
                _ => "알 수 없는 주문"
            };
        }
    }
}
