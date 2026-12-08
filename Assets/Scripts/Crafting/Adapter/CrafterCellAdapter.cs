using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using UnityEngine;


public class CrafterCellAdapter : ConnectableCellBaseAdapter, IContainableApplication, IExportableApplication, IDataProvidableApplication
{
    [Header("クラフト設定")]
    [SerializeField] private int ingredientCapacity;
    [SerializeField] private CellTypeDomain equipmentType = CellTypeDomain.Crafter;
    [SerializeField] private int exporterCapacity;
    [SerializeField] [InlineSOAttributeAdapter]
    private RecipeDatabaseDefinition recipeDatabase;

    [Header("その他の設定")]
    [SerializeField] private CrafterProviderDefinition crafterProvider;

    private readonly Dictionary<int, ResourceInputData> _resourceInputs = new();
    private bool _isActivate;
    private bool _isInitialized;
    private CraftingOperationApplication _operation;
    private SaveGameApplication.Job _resumeJob;
    private float _recipeSeconds;

    public int ExportStorageAmount { get; private set; }
    public float ProcessTime { get; private set; }
    public float ElapsedProcessTime { get; private set; }
    public event Action StatusChanged;
    public event Action ExportStockAvailable;
    int IExportableApplication.ExportStock => ExportStorageAmount;

    public ResourceTypeDomain ExportResourceType { get; private set; }

    public int IngredientCapacity => EffectiveStat(ingredientCapacity, EquipmentStatDomain.InputCapacity);

    public int BaseIngredientCapacity => ingredientCapacity;
    public int BaseExporterCapacity => exporterCapacity;
    public IReadOnlyList<RecipeDataDefinition> ConfiguredRecipes => recipeDatabase != null && recipeDatabase.recipes != null
        ? Array.AsReadOnly(recipeDatabase.recipes)
        : Array.Empty<RecipeDataDefinition>();

    public int ExporterCapacity => EffectiveStat(exporterCapacity, EquipmentStatDomain.OutputCapacity);
    public override CellTypeDomain ProgressionType => equipmentType;
    protected override void ValidateBaseStats()
    {
        if (equipmentType is not (CellTypeDomain.Crafter or CellTypeDomain.AdvancedCrafter))
            throw new InvalidOperationException("Unsupported crafting equipment type.");
        ValidateStat(ingredientCapacity, EquipmentStatDomain.InputCapacity);
        ValidateStat(exporterCapacity, EquipmentStatDomain.OutputCapacity);
        if (recipeDatabase != null && recipeDatabase.recipes != null)
            foreach (var recipe in recipeDatabase.recipes.Where(r => r != null)) ValidateDuration(recipe.CraftSecond,EquipmentStatDomain.CraftingSpeed);
    }
    private int _lastInputCapacity;
    protected override void OnStatsChanged()
    {
        var capacityIncreased = IngredientCapacity > _lastInputCapacity;
        _lastInputCapacity = IngredientCapacity;
        UpdateUI();
        if (capacityIncreased) NotifyReceiveSpace();
    }

    public IUIDataProviderApplication GetDataProvider() => CellStatusProviderAdapter.Create(this, crafterProvider);
    public SaveGameApplication.Slot[] CaptureInventory()
    {
        var values = _resourceInputs.Where(p => p.Value.Amount > 0)
            .Select(p => SaveGameApplication.SlotValue(p.Key,p.Value.Type,p.Value.Amount)).ToList();
        // 出力は入力ポートIDと区別する専用スロットに保存する。
        if (ExportStorageAmount > 0) values.Add(SaveGameApplication.SlotValue(int.MaxValue,ExportResourceType,ExportStorageAmount));
        return values.OrderBy(s => s.port).ToArray();
    }
    public SaveGameApplication.Job CaptureJob() => _operation?.CurrentStage == CraftingOperationApplication.Stage.Processing ? new()
    {
        seconds = ProcessTime, recipeSeconds = _recipeSeconds, elapsed = ElapsedProcessTime, result = SaveKeysApplication.Key(_operation.Plan.ResultType), amount = _operation.Plan.ResultAmount,
        inputs = _operation.Plan.Consumptions.Select(c => SaveGameApplication.SlotValue(c.InputId,c.Type,c.Amount)).ToArray()
    } : _resumeJob;
    private static RecipePlanDomain SavedPlan(SaveGameApplication.Job job) => new(job.inputs.Select(s =>
        new RecipePlanDomain.Consumption(s.port,SaveKeysApplication.Resource(s.resource),s.amount)).ToArray(),SaveKeysApplication.Resource(job.result),job.amount);
    public void ValidateSavedState(SaveGameApplication.Cell data, SharedStatEffectsApplication effects)
    {
        var inputCapacity = EffectiveStatsRulesDomain.Calculate(ingredientCapacity,effects.GetModifier(ProgressionType,EquipmentStatDomain.InputCapacity));
        var outputCapacity = EffectiveStatsRulesDomain.Calculate(exporterCapacity,effects.GetModifier(ProgressionType,EquipmentStatDomain.OutputCapacity));
        foreach (var slot in data.inventory)
            if (slot.port == int.MaxValue ? slot.amount > outputCapacity : !HasPort(slot.port,CellPortUseDomain.Input) || slot.amount > inputCapacity)
                throw new InvalidOperationException("Invalid saved crafting inventory.");
        if (data.job == null) return;
        var fastest = EffectiveStatsRulesDomain.CalculateDuration(data.job.recipeSeconds,effects.GetModifier(ProgressionType,EquipmentStatDomain.CraftingSpeed));
        if (data.job.seconds < fastest || data.job.seconds > data.job.recipeSeconds)
            throw new InvalidOperationException("Saved crafting time is outside the acquired speed range.");
        var plan = SavedPlan(data.job);
        var inputs = Ports.Where(p => (p.Use & CellPortUseDomain.Input) != 0).Select(p =>
        {
            var s = data.inventory.FirstOrDefault(i => i.port == p.Id);
            return new RecipeRulesDomain.Input(p.Id,s == null ? ResourceTypeDomain.None : SaveKeysApplication.Resource(s.resource),s?.amount ?? 0,0);
        }).ToArray();
        var output = data.inventory.FirstOrDefault(s => s.port == int.MaxValue);
        if (!RecipeRulesDomain.TryApply(plan,inputs,new RecipeRulesDomain.Output(output == null ? ResourceTypeDomain.None : SaveKeysApplication.Resource(output.resource),output?.amount ?? 0),outputCapacity,out _))
            throw new InvalidOperationException("Saved crafting plan cannot complete with its inventory.");
        var ingredients = plan.Consumptions.GroupBy(c => c.Type).ToDictionary(g => g.Key,g => g.Sum(c => (long)c.Amount));
        if (recipeDatabase == null || !recipeDatabase.recipes.Any(r => r != null && r.CraftSecond == data.job.recipeSeconds &&
            r.Result == plan.ResultType && r.ResultAmount == plan.ResultAmount && r.Ingredients != null &&
            r.Ingredients.GroupBy(i => i.resourceType).ToDictionary(g => g.Key,g => g.Sum(i => (long)i.requiredAmount)) is var required &&
            required.Count == ingredients.Count && required.All(p => ingredients.TryGetValue(p.Key,out var n) && n == p.Value)))
            throw new InvalidOperationException("Saved crafting plan no longer matches a recipe.");
    }
    public void RestoreState(SaveGameApplication.Cell data)
    {
        if (_isInitialized || _resourceInputs.Count != 0) throw new InvalidOperationException("Restore requires fresh crafter.");
        InitAccessPoint();
        foreach (var slot in data.inventory)
            if (slot.port == int.MaxValue) { ExportResourceType = SaveKeysApplication.Resource(slot.resource); ExportStorageAmount = slot.amount; }
            else _resourceInputs[slot.port] = new ResourceInputData {Type = SaveKeysApplication.Resource(slot.resource),Amount = slot.amount};
        _resumeJob = data.job;
    }

    private CancellationTokenSource _cts;

    public struct ResourceInputData
    {
        public ResourceTypeDomain Type { get; set; }
        public int Amount { get; set; }
        public int Allocated { get; set; }
    }

    private static ResourceStorageRulesDomain.Stock ToStock(ResourceInputData input)
        => new(input.Type, input.Amount, input.Allocated);

    private void ApplyInput(int direction, ResourceStorageRulesDomain.Stock stock)
    {
        _resourceInputs[direction] = new ResourceInputData
        {
            Type = stock.Type, Amount = stock.Amount, Allocated = stock.Reserved
        };
        UpdateUI();
    }

    public override void InitializeSystem()
    {
        if (_isInitialized) { base.InitializeSystem(); return; }
        base.InitializeSystem();
        InitAccessPoint();
        _isInitialized = true;
        StartProcessing();
    }

    private void OnEnable()
    {
        StartProcessing();
        if (ExportStorageAmount > 0) ExportStockAvailable?.Invoke();
    }
    private void OnDisable() => StopProcessing();
    protected override void OnDestroy() { base.OnDestroy(); StopProcessing(); }

    private void StartProcessing()
    {
        if (!_isInitialized || !isActiveAndEnabled || _cts != null) return;
        _isActivate = true;
        _cts = new CancellationTokenSource();
        CraftAsync(_cts.Token).Forget();
    }

    private void StopProcessing()
    {
        _isActivate = false;
        _operation?.TryCancel();
        var cts = _cts;
        _cts = null;
        cts?.Cancel();
        cts?.Dispose();
    }

    private void InitAccessPoint()
    {
        foreach (var port in Ports)
            if ((port.Use & CellPortUseDomain.Input) != 0) _resourceInputs.TryAdd(port.Id, new());
    }

    public ResourceInputData GetInput(int portId) => _resourceInputs.GetValueOrDefault(portId, new());
    public ResourceInputData GetInputAt(int index)
    {
        var ids = new List<int>(_resourceInputs.Keys); ids.Sort();
        return index >= 0 && index < ids.Count ? GetInput(ids[index]) : new();
    }
    public int InputCount => _resourceInputs.Count;

    private void UpdateUI()
    {
        StatusChanged?.Invoke();
    }

    private RecipeRulesDomain.Input[] CaptureInputs()
    {
        var inputs = new RecipeRulesDomain.Input[_resourceInputs.Count];
        var i = 0;
        foreach (var pair in _resourceInputs)
        {
            var id = pair.Key;
            var value = pair.Value;
            inputs[i++] = new RecipeRulesDomain.Input(id, value.Type, value.Amount, value.Allocated);
        }
        return inputs;
    }

    private RecipeRulesDomain.Output CaptureOutput() => new(ExportResourceType, ExportStorageAmount);

    internal (int Inputs, bool Output) ReadWaitingRows()
    {
        if (!_isActivate || _operation != null || _resumeJob != null || recipeDatabase?.recipes == null) return default;
        var inputs = CaptureInputs();
        Array.Sort(inputs, (a, b) => a.Id.CompareTo(b.Id));
        var output = CaptureOutput();
        var bestMatch = -1;
        var leastMissing = int.MaxValue;
        var missingRows = 0;
        var outputBlocked = false;
        foreach (var definition in recipeDatabase.recipes)
        {
            if (definition == null || !definition.TryReadRecipe(out var recipe) ||
                !RecipeRulesDomain.ValidIngredients(recipe) || recipe.Ingredients.Count > inputs.Length) continue;
            var shortage = RecipeRulesDomain.InputShortage(recipe, inputs);
            if (shortage.Missing == 0)
            {
                if (RecipeRulesDomain.CanProduce(output, ExporterCapacity, recipe.ResultType, recipe.ResultAmount))
                    return default;
                outputBlocked = true;
            }
            else if (shortage.MatchingTypes > bestMatch ||
                     (shortage.MatchingTypes == bestMatch && shortage.Missing < leastMissing))
            {
                bestMatch = shortage.MatchingTypes;
                leastMissing = shortage.Missing;
                missingRows = shortage.MissingRows;
            }
            else if (shortage.MatchingTypes == bestMatch && shortage.Missing == leastMissing)
                missingRows &= shortage.MissingRows;
        }
        return outputBlocked ? (0, true) : (missingRows, false);
    }

    private bool TryStartOperation(out CraftingOperationApplication operation, out float seconds)
    {
        operation = null;
        seconds = 0;
        if (recipeDatabase == null || recipeDatabase.recipes == null) return false;
        var inputs = CaptureInputs();
        foreach (var definition in recipeDatabase.recipes)
        {
            if (definition == null || !definition.TryReadRecipe(out var recipe)) continue;
            if (!RecipeRulesDomain.TryCreatePlan(recipe, inputs, CaptureOutput(), ExporterCapacity, out var plan))
                continue;
            operation = new CraftingOperationApplication(plan);
            _recipeSeconds = definition.CraftSecond;
            seconds = EffectiveDuration(_recipeSeconds,EquipmentStatDomain.CraftingSpeed);
            return true;
        }
        return false;
    }

    private void ApplyCommit(RecipeRulesDomain.Commit commit)
    {
        // この反映中には await や通知を挟まない。全入力・成果物の更新後に UI を通知する。
        foreach (var input in commit.Inputs)
        {
            _resourceInputs[input.Id] = new ResourceInputData
            { Type = input.Type, Amount = input.Amount, Allocated = input.Reserved };
        }
        ExportResourceType = commit.Result.Type;
        ExportStorageAmount = commit.Result.Amount;
        ExportStockAvailable?.Invoke();
        NotifyReceiveSpace();
    }

    private async UniTask CraftAsync(CancellationToken token)
    {
        try
        {
            await UniTask.Yield(PlayerLoopTiming.Update,token);
            while (_isActivate && !token.IsCancellationRequested)
            {
                CraftingOperationApplication operation = null;
                var seconds = 0f;
                var resumed = _resumeJob;
                _resumeJob = null;
                if (resumed != null) { operation = new CraftingOperationApplication(SavedPlan(resumed)); seconds = resumed.seconds; _recipeSeconds = resumed.recipeSeconds; }
                else await UniTask.WaitUntil(() => TryStartOperation(out operation, out seconds), cancellationToken: token);
                token.ThrowIfCancellationRequested();
                _operation = operation;
                ProcessTime = seconds;
                ElapsedProcessTime = resumed?.elapsed ?? 0;
                Tween tween = null;
                var finished = seconds == 0;
                var killed = false;
                try
                {
                    if (!finished)
                    {
                        tween = DOTween.To(() => ElapsedProcessTime, t => ElapsedProcessTime = t,
                                seconds, Mathf.Max(0,seconds - ElapsedProcessTime)).OnUpdate(UpdateUI).SetEase(Ease.Linear)
                            .OnComplete(() => finished = true).OnKill(() => killed = true);
                        // 待機を取り消してから finally で停止する。外部停止も成功として扱わない。
                        await tween.ToUniTask(TweenCancelBehaviour.CancelAwait, token);
                    }
                    token.ThrowIfCancellationRequested();
                    if (!_isActivate || !finished || this == null) continue;
                    if (operation.TryComplete(CaptureInputs(), CaptureOutput(), ExporterCapacity, out var commit))
                        ApplyCommit(commit);
                }
                finally
                {
                    operation.TryCancel();
                    if (!killed) tween?.Kill();
                    _operation = null;
                    ProcessTime = 0;
                    ElapsedProcessTime = 0;
                    if (this != null) UpdateUI();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 無効化・削除による中断は通常終了。数量の確定は行わない。
        }
    }

    public bool AllocateStorage(int dir, int amount, ResourceTypeDomain resourceType)
    {
        if (!_resourceInputs.TryGetValue(dir, out var inputStorage)) return false;
        if (!ResourceStorageRulesDomain.TryReserve(IngredientCapacity, ToStock(inputStorage), amount,
                resourceType, out var next)) return false;
        ApplyInput(dir, next);
        return true;
    }

    public void StoreResource(int dir, int amount)
    {
        if (!_resourceInputs.TryGetValue(dir, out var inputStorage)) return;
        if (ResourceStorageRulesDomain.TryCommit(IngredientCapacity, ToStock(inputStorage), amount, out var next))
            ApplyInput(dir, next);
    }

    public void CancelStorage(int dir, int amount, ResourceTypeDomain resourceType)
    {
        if (!_resourceInputs.TryGetValue(dir, out var input)) return;
        if (!ResourceStorageRulesDomain.TryCancel(ToStock(input), amount, resourceType, out var next)) return;
        ApplyInput(dir, next);
        NotifyReceiveSpace(dir);
    }

    public Vector3 GetPosition(int portId) => PortPosition(portId);

    public bool TryExport(int portId, int requestedAmount, out int amount, out ResourceTypeDomain type)
    {
        amount = 0;
        type = ExportResourceType;

        if (!HasPort(portId, CellPortUseDomain.Output)) return false;

        // 出力可能な量がない、または要求量がない場合はfalseを返す
        amount = ResourceStorageRulesDomain.GetExportableAmount(ExportStorageAmount, requestedAmount);
        if (amount == 0) return false;
        ExportStorageAmount -= amount;

        UpdateUI();
        return true;
    }
}
