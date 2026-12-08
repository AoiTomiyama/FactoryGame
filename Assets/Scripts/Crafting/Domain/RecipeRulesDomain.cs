using System;
using System.Collections.Generic;

/// <summary>シーン・時間・UI に依存せず、レシピの対応付けと全量の素材消費を計算する。</summary>
public static class RecipeRulesDomain
{
    public readonly struct Ingredient
    {
        public ResourceTypeDomain Type { get; }
        public int Amount { get; }
        public Ingredient(ResourceTypeDomain type, int amount) { Type = type; Amount = amount; }
    }

    public sealed class Recipe
    {
        public IReadOnlyList<Ingredient> Ingredients { get; }
        public ResourceTypeDomain ResultType { get; }
        public int ResultAmount { get; }

        public Recipe(Ingredient[] ingredients, ResourceTypeDomain resultType, int resultAmount)
        {
            Ingredients = Array.AsReadOnly((Ingredient[])(ingredients ?? Array.Empty<Ingredient>()).Clone());
            ResultType = resultType;
            ResultAmount = resultAmount;
        }
    }

    public readonly struct Input
    {
        public int Id { get; }
        public ResourceTypeDomain Type { get; }
        public int Amount { get; }
        public int Reserved { get; }
        public Input(int id, ResourceTypeDomain type, int amount, int reserved = 0)
        { Id = id; Type = type; Amount = amount; Reserved = reserved; }
    }

    public readonly struct Output
    {
        public ResourceTypeDomain Type { get; }
        public int Amount { get; }
        public Output(ResourceTypeDomain type, int amount) { Type = type; Amount = amount; }
    }

    public sealed class Commit
    {
        public IReadOnlyList<Input> Inputs { get; }
        public Output Result { get; }
        internal Commit(Input[] inputs, Output result)
        { Inputs = Array.AsReadOnly(inputs); Result = result; }
    }

    // 設備の入力口に最大限都合よく材料を置き、実加工と同じ対応付けで調べる。
    public static bool CanUseInputPorts(Recipe recipe, int inputPortCount)
    {
        if (recipe == null || recipe.Ingredients.Count > inputPortCount) return false;
        var inputs = new Input[recipe.Ingredients.Count];
        for (var i = 0; i < inputs.Length; i++)
        {
            var ingredient = recipe.Ingredients[i];
            inputs[i] = new Input(i, ingredient.Type, ingredient.Amount);
        }
        return TryCreatePlan(recipe, inputs, default, recipe.ResultAmount, out _);
    }

    public static bool TryCreatePlan(Recipe recipe, IReadOnlyList<Input> inputs, Output output,
        int outputCapacity, out RecipePlanDomain plan)
    {
        plan = null;
        if (!ValidIngredients(recipe) || !ValidInputs(inputs) ||
            !CanProduce(output, outputCapacity, recipe.ResultType, recipe.ResultAmount)) return false;
        if (recipe.Ingredients.Count > inputs.Count) return false;
        var used = new bool[inputs.Count];
        var consumptions = new RecipePlanDomain.Consumption[recipe.Ingredients.Count];
        foreach (var ingredientIndex in IngredientOrder(recipe))
        {
            var ingredient = recipe.Ingredients[ingredientIndex];
            var selected = FindInput(ingredient, inputs, used);
            if (selected < 0) return false;
            used[selected] = true;
            consumptions[ingredientIndex] = new RecipePlanDomain.Consumption(
                inputs[selected].Id, ingredient.Type, ingredient.Amount);
        }
        plan = new RecipePlanDomain(consumptions, recipe.ResultType, recipe.ResultAmount);
        return true;
    }

    private static int[] IngredientOrder(Recipe recipe)
    {
        // 大きい材料条件から割り当て、小さい条件が適合する入力を先取りしないようにする。
        var order = new int[recipe.Ingredients.Count];
        for (var i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            var comparison = recipe.Ingredients[b].Amount.CompareTo(recipe.Ingredients[a].Amount);
            return comparison != 0 ? comparison : a.CompareTo(b);
        });
        return order;
    }

    private static int FindInput(Ingredient ingredient, IReadOnlyList<Input> inputs, bool[] used)
    {
        var selected = -1;
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            if (used[i] || input.Type != ingredient.Type || input.Amount < ingredient.Amount) continue;
            if (selected < 0 || input.Amount < inputs[selected].Amount ||
                (input.Amount == inputs[selected].Amount && input.Id < inputs[selected].Id)) selected = i;
        }
        return selected;
    }

    internal static (int Missing, int MatchingTypes, int MissingRows) InputShortage(Recipe recipe, IReadOnlyList<Input> inputs)
    {
        var used = new bool[inputs.Count];
        var missing = new List<Ingredient>();
        foreach (var index in IngredientOrder(recipe))
        {
            var ingredient = recipe.Ingredients[index];
            var selected = FindInput(ingredient, inputs, used);
            if (selected >= 0) used[selected] = true;
            else missing.Add(ingredient);
        }
        var matchingTypes = recipe.Ingredients.Count - missing.Count;
        var missingRows = 0;
        foreach (var ingredient in missing)
        {
            var selected = -1;
            var best = int.MaxValue;
            for (var i = 0; i < inputs.Count; i++)
            {
                if (used[i]) continue;
                var rank = inputs[i].Type == ingredient.Type ? 0 : inputs[i].Type == ResourceTypeDomain.None ? 1 : 2;
                if (rank >= best) continue;
                selected = i;
                best = rank;
            }
            used[selected] = true;
            missingRows |= 1 << selected;
            if (best == 0) matchingTypes++;
        }
        return (missing.Count, matchingTypes, missingRows);
    }

    internal static bool ValidIngredients(Recipe recipe)
    {
        if (recipe == null || recipe.Ingredients.Count == 0) return false;
        foreach (var ingredient in recipe.Ingredients)
            if (!ValidType(ingredient.Type) || ingredient.Amount <= 0) return false;
        return true;
    }

    /// <summary>同じ入力 ID を再確認し、全条件が成立した場合だけ反映用の数量を返す。</summary>
    public static bool TryApply(RecipePlanDomain plan, IReadOnlyList<Input> inputs, Output output,
        int outputCapacity, out Commit commit)
    {
        commit = null;
        if (plan == null || !ValidInputs(inputs) ||
            !CanProduce(output, outputCapacity, plan.ResultType, plan.ResultAmount)) return false;
        var next = new Input[inputs.Count];
        var indices = new Dictionary<int, int>();
        for (var i = 0; i < inputs.Count; i++) { next[i] = inputs[i]; indices.Add(inputs[i].Id, i); }
        foreach (var consumption in plan.Consumptions)
        {
            if (!indices.TryGetValue(consumption.InputId, out var i)) return false;
            var input = next[i];
            if (input.Type != consumption.Type || input.Amount < consumption.Amount) return false;
            // 搬入予約は保持する。元の入力は書き換えず、成功後に Adapter が一括反映する。
            var remaining = input.Amount - consumption.Amount;
            // 空になった入力は別資源へ接続し直せる。搬入予約が残る間は種別を保持する。
            var nextType = remaining == 0 && input.Reserved == 0 ? ResourceTypeDomain.None : input.Type;
            next[i] = new Input(input.Id, nextType, remaining, input.Reserved);
        }
        commit = new Commit(next, new Output(plan.ResultType, output.Amount + plan.ResultAmount));
        return true;
    }

    internal static bool CanProduce(Output output, int capacity, ResourceTypeDomain type, int amount)
        => ValidType(type) && amount > 0 && capacity >= 0 && output.Amount >= 0 &&
           output.Amount <= capacity && amount <= capacity - output.Amount &&
           (output.Amount == 0 || (ValidType(output.Type) && output.Type == type));

    private static bool ValidType(ResourceTypeDomain type)
        => type != ResourceTypeDomain.None && Enum.IsDefined(typeof(ResourceTypeDomain), type);

    private static bool ValidInputs(IReadOnlyList<Input> inputs)
    {
        if (inputs == null) return false;
        var ids = new HashSet<int>();
        foreach (var input in inputs)
            if (!ids.Add(input.Id) || input.Amount < 0 || input.Reserved < 0 ||
                (!ValidType(input.Type) && !(input.Type == ResourceTypeDomain.None &&
                                            input.Amount == 0 && input.Reserved == 0))) return false;
        return true;
    }
}
