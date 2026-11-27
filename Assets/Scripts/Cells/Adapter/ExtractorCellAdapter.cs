using System.Threading;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using UnityEngine;
using System;

public sealed class ExtractorCellAdapter : ConnectableCellBaseAdapter, IExportableApplication, IDataProvidableApplication
{
    [Header("抽出設定")]
    [SerializeField] private ResourceTypeDomain resourceType;
    [SerializeField] private float extractionSecond;
    [SerializeField] private int extractionAmount;
    [SerializeField] private int storageCapacity;

    [Header("その他設定")]
    [SerializeField] private ResourceDefinition resourceDatabase;
    [SerializeField] private ExtractorProviderDefinition extractorProvider;

    private ResourceCellAdapter _forwardCell;
    private GridFieldDatabaseAdapter _grid;
    private bool _initialized;
    private bool _isActivate;
    private bool _runnerActive;
    private CancellationTokenSource _cts;
    private int _cycleAmount;
    private float _cycleSeconds;
    private SaveGameApplication.Job _resumeJob;

    public int CurrentLoad { get; private set; }
    public float ElapsedTime { get; private set; }
    public float ExtractionSecond => EffectiveDuration(extractionSecond, EquipmentStatDomain.ExtractionSpeed);
    public float ActiveExtractionSecond => _cycleAmount > 0 ? _cycleSeconds : _resumeJob?.seconds ?? ExtractionSecond;
    public ResourceTypeDomain ResourceTypeDomain => resourceType;
    public bool HasResourceSource { get; private set; }
    public event Action StatusChanged;
    public event Action ExportStockAvailable;
    int IExportableApplication.ExportStock => CurrentLoad;

    public int StorageCapacity => EffectiveStat(storageCapacity, EquipmentStatDomain.Capacity);
    public int ExtractionAmount => EffectiveStat(extractionAmount, EquipmentStatDomain.ExtractionAmount);
    public override CellTypeDomain ProgressionType => ResourceCellRulesDomain.ExtractorType(resourceType);
    protected override void ValidateBaseStats()
    {
        ValidateStat(storageCapacity, EquipmentStatDomain.Capacity);
        ValidateStat(extractionAmount, EquipmentStatDomain.ExtractionAmount);
        ValidateDuration(extractionSecond, EquipmentStatDomain.ExtractionSpeed);
    }
    protected override void OnStatsChanged() => UpdateUI();

    public IUIDataProviderApplication GetDataProvider() => CellStatusProviderAdapter.Create(this, extractorProvider);
    public SaveGameApplication.Slot[] CaptureInventory() => CurrentLoad == 0 ? Array.Empty<SaveGameApplication.Slot>() :
        new[] { SaveGameApplication.SlotValue(0,resourceType,CurrentLoad) };
    public SaveGameApplication.Job CaptureJob() => _cycleAmount == 0 ? _resumeJob : new()
        {amount = _cycleAmount, seconds = _cycleSeconds, elapsed = ElapsedTime, result = SaveKeysApplication.Key(resourceType), inputs = Array.Empty<SaveGameApplication.Slot>()};
    public void ValidateSavedState(SaveGameApplication.Cell data, SharedStatEffectsApplication effects)
    {
        var limit = EffectiveStatsRulesDomain.Calculate(storageCapacity,effects.GetModifier(ProgressionType,EquipmentStatDomain.Capacity));
        var amountLimit = EffectiveStatsRulesDomain.Calculate(extractionAmount,effects.GetModifier(ProgressionType,EquipmentStatDomain.ExtractionAmount));
        if (data.inventory.Length > 1 || data.inventory.Length == 1 && (data.inventory[0].port != 0 ||
            SaveKeysApplication.Resource(data.inventory[0].resource) != resourceType || data.inventory[0].amount > limit))
            throw new InvalidOperationException("Invalid saved extraction inventory.");
        var minimumSeconds = EffectiveStatsRulesDomain.CalculateDuration(extractionSecond,
            effects.GetModifier(ProgressionType, EquipmentStatDomain.ExtractionSpeed));
        var load = data.inventory.Length == 0 ? 0 : data.inventory[0].amount;
        if (data.job != null && (data.job.inputs.Length != 0 || SaveKeysApplication.Resource(data.job.result) != resourceType ||
            data.job.seconds <= 0 || data.job.seconds < minimumSeconds || data.job.seconds > extractionSecond ||
            data.job.amount > amountLimit || data.job.amount > limit - load))
            throw new InvalidOperationException("Invalid saved extraction cycle.");
    }
    public void RestoreState(SaveGameApplication.Cell data)
    {
        if (_initialized || CurrentLoad != 0) throw new InvalidOperationException("Restore requires fresh extractor.");
        CurrentLoad = data.inventory.Length == 0 ? 0 : data.inventory[0].amount;
        _resumeJob = data.job;
    }

    public override void InitializeSystem()
    {
        StopExtraction();
        base.InitializeSystem();
        _grid = GridFieldDatabaseAdapter.Instance;
        _initialized = true;
        _isActivate = isActiveAndEnabled;
        // 再初期化でも切断購読と生産処理を重複させない。
        OnDisconnected -= StopForDisconnect;
        OnDisconnected += StopForDisconnect;
        RefreshExtraction();
    }

    private void OnEnable()
    {
        _isActivate = _initialized;
        RefreshExtraction();
        if (CurrentLoad > 0) ExportStockAvailable?.Invoke();
    }

    private void Update() => RefreshExtraction();
    public void RefreshResourceSource()
    {
        // 復元した周期がまだ再開していないフレームでも、消えた採取元のジョブを保存しない。
        if (ResolveForwardResource() == null) _resumeJob = null;
        RefreshExtraction();
    }

    private void OnDisable()
    {
        _isActivate = false;
        StopExtraction();
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        OnDisconnected -= StopForDisconnect;
        _initialized = false;
        _isActivate = false;
        StopExtraction();
    }

    private void StopForDisconnect()
    {
        _initialized = false;
        _isActivate = false;
        StopExtraction();
    }

    private ResourceCellAdapter ResolveForwardResource() =>
        FindResourceSource(_grid, XIndex, ZIndex, transform.forward);

    internal ResourceCellAdapter FindResourceSource(GridFieldDatabaseAdapter grid, int x, int z, Vector3 forward)
    {
        x += Mathf.RoundToInt(forward.x);
        z += Mathf.RoundToInt(forward.z);
        if (grid == null || !grid.IsWithinBounds(x, z)) return null;
        var cell = grid.GetCell(x, z) as ResourceCellAdapter;
        return cell != null && cell.isActiveAndEnabled && cell.ResourceTypeDomain == resourceType ? cell : null;
    }

    private void RefreshExtraction()
    {
        if (!_initialized || !_isActivate || !isActiveAndEnabled) return;
        // 資源セルは非接続型なので、通知や初期化時の隣接配列だけでは後置き・交換を検知できない。
        var target = ResolveForwardResource();
        var hasSource = target != null;
        var sourceStatusChanged = HasResourceSource != hasSource;
        HasResourceSource = hasSource;
        if (target == null || target != _forwardCell)
        {
            StopExtraction();
            _forwardCell = target;
        }
        // 進捗が止まっている間も、採取元の変化は設備情報へ届ける。
        if (sourceStatusChanged) UpdateUI();
        if (target == null || _runnerActive) return;
        _cts = new CancellationTokenSource();
        _runnerActive = true;
        RunExtractionAsync(target, _cts).Forget();
    }

    private void StopExtraction()
    {
        // CTSのDisposeは所有するrunnerが行う。取消完了前の新runner起動を防ぐ。
        var source = _cts;
        _cts = null;
        _forwardCell = null;
        source?.Cancel();
        _cycleAmount = 0;
        if (ElapsedTime != 0)
        {
            ElapsedTime = 0;
            UpdateUI();
        }
    }

    private void UpdateUI() => StatusChanged?.Invoke();

    private async UniTask RunExtractionAsync(ResourceCellAdapter target, CancellationTokenSource source)
    {
        var token = source.Token;
        Tween tween = null;
        try
        {
            await UniTask.Yield(PlayerLoopTiming.Update,token);
            while (_isActivate && !token.IsCancellationRequested)
            {
                await UniTask.WaitUntil(() => CurrentLoad < StorageCapacity, cancellationToken: token);
                // 周期開始時に量と所要時間を固定し、途中の強化は次周期へ反映する。
                _cycleAmount = _resumeJob?.amount ?? Mathf.Min(StorageCapacity - CurrentLoad, ExtractionAmount);
                _cycleSeconds = _resumeJob?.seconds ?? ExtractionSecond;
                ElapsedTime = _resumeJob?.elapsed ?? 0;
                _resumeJob = null;
                var completed = false;
                tween = DOTween.To(() => ElapsedTime, x => ElapsedTime = x,
                        _cycleSeconds, Mathf.Max(0,_cycleSeconds - ElapsedTime))
                    .OnUpdate(UpdateUI).OnComplete(() => completed = true).SetEase(Ease.Linear);
                await tween.ToUniTask(TweenCancelBehaviour.CancelAwait, token);
                // Tween完了と資源確定は別。取消・削除・交換・外部Killでは未完了分を増やさない。
                if (token.IsCancellationRequested || !completed || !_isActivate || !isActiveAndEnabled ||
                    !_initialized || target == null || ResolveForwardResource() != target) return;
                ElapsedTime = 0;
                CurrentLoad += _cycleAmount;
                _cycleAmount = 0;
                ExportStockAvailable?.Invoke();
                UpdateUI();
                tween = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 対象喪失・無効化・切断による正常な中断。
        }
        finally
        {
            if (tween != null && tween.IsActive()) tween.Kill();
            if (ReferenceEquals(_cts, source))
            {
                _cts = null;
                _cycleAmount = 0;
                ElapsedTime = 0;
                UpdateUI();
            }
            _runnerActive = false;
            source.Dispose();
        }
    }

    public Vector3 GetPosition(int portId) => PortPosition(portId);

    public bool TryExport(int portId, int requestedAmount, out int amount, out ResourceTypeDomain type)
    {
        amount = 0;
        type = resourceType;
        if (!HasPort(portId, CellPortUseDomain.Output)) return false;
        
        // 出力可能な量がない、または要求量がない場合はfalseを返す
        amount = ResourceStorageRulesDomain.GetExportableAmount(CurrentLoad, requestedAmount);
        if (amount == 0) return false;
        CurrentLoad -= amount;
        
        UpdateUI();
        return true;
    }
}
