using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public class CellPlacerAdapter : MonoBehaviour
{
    [SerializeField] private CellDatabaseDefinition[] cellDatabaseArr;
    private CellBaseAdapter _selectedCell;
    private Vector3Int _selectedCoordinate;
    private CellBaseAdapter _cachedCell;
    private GameObject _placeholderCell;
    private CellTypeDomain _idlePreviewKind;
    private bool _idlePreviewSuppressed;
    private readonly Dictionary<CellBaseAdapter,CellTypeDomain> _rangePreviewKinds = new();
    private readonly Dictionary<CellBaseAdapter, (ConveyorRouteRulesDomain.Route Before,
        ConveyorRouteRulesDomain.Route After, Quaternion Rotation)> _routeChanges = new();
    private Quaternion? _dragRotation;
    private readonly HashSet<(CellBaseAdapter cell, GameObject placeholder)> _selectedRangeCells = new();
    private readonly HashSet<CellBaseAdapter> _previewHiddenOwners = new();
    private PlacementPortPreviewAdapter _portPreview;
    private Vector3Int _dragBeginPos;
    private Vector3Int _dragEndPos;
    private CellTypeDomain _selectedType;
    private EquipmentPlacementApplication _placement;
    private CurrencyPriceCatalogDomain _prices;
    private TerrainClearingAdapter _clearing;
    private TerrainClearingAdapter.Preview _clearingPreview;
    private bool _clearingMode;
    public bool IsClearingSelected => _clearingMode;
    public bool ClearingAvailable => _clearing != null && _clearing.IsUnlocked;
    public string ClearingPriceText => _clearing == null ? "" : $"木 {_clearing.Rules.WoodPrice}・石 {_clearing.Rules.StonePrice} / マス";
    public TerrainClearingApplication.Result LastClearingResult { get; private set; }
    public void ConfigureClearing(TerrainClearingAdapter clearing) => _clearing = clearing;
    private bool _placing;
    private bool _placementEnabled, _dragging, _overlap;
    private bool _missingExtractionSource;
    private Renderer _blockedBase;
    private MaterialPropertyBlock _blockedTint;
    internal float RejectionTime { get; private set; } = float.NegativeInfinity;
    private const string MissingExtractionSourceNotice = "採取元がありません";
    private string _placementNotice = "";
    public string PlacementNotice => _overlap ? "既存セルと重なっています" :
        _placementNotice.Length != 0 ? _placementNotice :
        _missingExtractionSource ? MissingExtractionSourceNotice : "";
    public bool PlacementEnabled => _placementEnabled;
    public void SetPlacementEnabled(bool enabled)
    {
        _placementEnabled = enabled;
        // タブを離れたドラッグは取消し、戻った後のマウス解放で確定させない。
        if (!enabled) { _dragging = false; CancelPlacementPreview(); }
        UpdateIdlePreviewVisibility();
        if (_selectedCell != null) _selectedCell.CellModel.SetActive(!enabled || _selectedCell is not EmptyCellAdapter);
    }
    internal void ResetWorldSelection()
    {
        _selectedCell = null;
        _overlap = false;
        SetSelectedCellType(CellTypeDomain.Empty);
    }
    private CurrencyWalletApplication _wallet;
    private ConstructionStockApplication _stock;
    public ConstructionStockApplication ConstructionStock => _stock;
    public bool IsPlacementTransactionActive => _placing;
    public CellBaseAdapter FieldPrefab(CellTypeDomain type)
        => TryGetDefinition(type,out var info) && info.FieldCellPrefab != null ? info.FieldCellPrefab : throw new InvalidOperationException($"Missing field definition: {type}");
    public IEnumerable<CellBaseAdapter> FieldPrefabs() => cellDatabaseArr.SelectMany(database => database.GetAllCellInfos())
        .Select(info => info.CellTypeDomain).Distinct().Select(FieldPrefab);

    public CellTypeDomain SelectedType => _selectedType;
    public int PreviewCount => _selectedRangeCells.Count(t => t.placeholder.activeSelf);
    public long PreviewCost => _clearingMode ? _clearingPreview?.Quote.Cost ?? 0 :
        _routeChanges.Count != 0 ? _selectedRangeCells.Where(item => item.placeholder.activeSelf).Sum(item =>
            _placement.TryQuote(PlacementPriceType(item.cell), ReplacedType(item.cell), out var quoted, out _) ? quoted : 0) :
        _prices != null && _prices.TryGetPlacementAmount(_selectedType, PreviewCount, out var cost) ? cost : 0;
    public int LastPlacedCount { get; private set; }
    public long LastPlacementCost { get; private set; }
    public EquipmentPlacementApplication.Result LastPlacementResult { get; private set; }

    public void Configure(CurrencyWalletApplication wallet, CurrencyPriceCatalogDomain prices,
        ConstructionStockApplication stock)
    {
        if (_placing) throw new InvalidOperationException("Cannot configure placement during a transaction.");
        _prices = prices;
        _wallet = wallet;
        _stock = stock;
        _placement = new EquipmentPlacementApplication(wallet, prices, stock);
    }

    private bool TryGetDefinition(CellTypeDomain type,out CellInfoDefinition info)
    {
        foreach(var database in cellDatabaseArr) if(database.TryGetCellInfo(type,out info)) return true;
        info = default; return false;
    }
    public GameObject PlaceholderPrefab(CellTypeDomain type)
        => TryGetDefinition(type,out var info) ? info.PlaceholderCellPrefab : throw new InvalidOperationException("Missing preview definition.");
    private CellTypeDomain PlacementKind(int x,int z, Quaternion? rotation = null)
        => _selectedType == CellTypeDomain.Conveyor && ConveyorCellAdapter.HasExtractionSource(
            GridFieldDatabaseAdapter.Instance,x,z,rotation ?? transform.rotation) ? CellTypeDomain.ExportConveyor : _selectedType;

    private CellTypeDomain PlannedKind(CellBaseAdapter cell) => _routeChanges.TryGetValue(cell, out var change)
        ? (change.After.Type == ConveyorRouteRulesDomain.Kind.Crossing ? CellTypeDomain.Crossing : CellTypeDomain.Junction)
        : PlacementKind(cell.XIndex, cell.ZIndex, _dragRotation);
    private CellTypeDomain PlacementPriceType(CellBaseAdapter cell) =>
        _routeChanges.ContainsKey(cell) ? PlannedKind(cell) : _selectedType;
    private CellTypeDomain ReplacedType(CellBaseAdapter cell) =>
        _routeChanges.ContainsKey(cell) ? cell.ProgressionType : CellTypeDomain.None;
    private Quaternion PlannedRotation(CellBaseAdapter cell) => _routeChanges.TryGetValue(cell, out var change)
        ? change.Rotation : _dragRotation ?? transform.rotation;
    private void RefreshIdlePreview()
    {
        if (_selectedType != CellTypeDomain.Conveyor || _placing || _placeholderCell == null || _selectedCell == null) return;
        var kind = PlacementKind(_selectedCoordinate.x,_selectedCoordinate.z);
        if (kind == _idlePreviewKind || !TryGetDefinition(kind,out var info)) return;
        _placeholderCell.SetActive(false); Destroy(_placeholderCell);
        _placeholderCell = Instantiate(info.PlaceholderCellPrefab,transform.position,transform.rotation,transform);
        _idlePreviewKind = kind;
        UpdateIdlePreviewVisibility();
        ConfigurePreview(_placeholderCell,null);
    }
    private void UpdateIdlePreviewVisibility()
    {
        if (_placeholderCell != null)
            _placeholderCell.SetActive(_placementEnabled && !_dragging && !_idlePreviewSuppressed);
        if (!_dragging) UpdateIdleExtractionSource();
    }
    private void LateUpdate()
    {
        RefreshIdlePreview();
        if (!_dragging) UpdateIdleExtractionSource();
        UpdatePortPreview();
    }

    private void UpdatePortPreview()
    {
        _portPreview?.Begin();
        if (_placementEnabled && !_clearingMode && !_placing && _cachedCell is not null &&
            GridFieldDatabaseAdapter.Instance is { } grid)
        {
            _portPreview ??= new PlacementPortPreviewAdapter(transform);
            if (_cachedCell.Footprint.Area > 1 && _selectedCell != null &&
                (_dragging || (_placeholderCell != null && _placeholderCell.activeInHierarchy)))
            {
                var anchor = _dragging ? _dragEndPos : _selectedCoordinate;
                _portPreview.ShowFootprint(grid, _cachedCell.Footprint, anchor, _dragRotation ?? transform.rotation);
            }
            if (_cachedCell is ConnectableCellBaseAdapter && _dragging)
            {
                foreach (var (target, preview) in _selectedRangeCells)
                {
                    if (!preview.activeSelf || FieldPrefab(PlannedKind(target)) is not ConnectableCellBaseAdapter template) continue;
                    var anchor = new Vector3Int(target.XIndex, 0, target.ZIndex);
                    if (_routeChanges.TryGetValue(target, out var change))
                        _portPreview.Show(grid, template, anchor, change.Rotation, _previewHiddenOwners,
                            (ConnectableCellBaseAdapter)target, change.After);
                    else
                        _portPreview.Show(grid, template, anchor, PlannedRotation(target), _previewHiddenOwners, null);
                }
            }
            else if (_cachedCell is ConnectableCellBaseAdapter && _placeholderCell != null &&
                _placeholderCell.activeInHierarchy && !_missingExtractionSource &&
                _selectedCell is EmptyCellAdapter && CanPlaceAt(_selectedCoordinate.x, _selectedCoordinate.z) &&
                FieldPrefab(_idlePreviewKind) is ConnectableCellBaseAdapter idleTemplate)
                _portPreview.Show(grid, idleTemplate, _selectedCoordinate, transform.rotation, _previewHiddenOwners, null);
        }
        _portPreview?.End();
    }

    private bool ValidatesIdleBlock()
    {
        return _cachedCell is ExtractorCellAdapter ||
            (_cachedCell is not null and not EmptyCellAdapter && _cachedCell.Footprint.Area > 1);
    }

    private void UpdateIdleExtractionSource()
    {
        bool idleVisible = _placeholderCell != null && _placeholderCell.activeInHierarchy;
        _missingExtractionSource = idleVisible &&
            UpdateExtractionPreview(_placeholderCell, _selectedCell, transform.rotation);
        if (!ValidatesIdleBlock() || _selectedCell == null || !idleVisible)
        {
            if (!idleVisible && !_dragging)
            {
                _overlap = false;
            }
            RejectionTime = float.NegativeInfinity;
            return;
        }
        _overlap = !CanPlaceAt(_selectedCoordinate.x, _selectedCoordinate.z);
        // 回転や採取元の変化で古い警告が残らないよう、現在の判定を優先する。
        if (_placementNotice is MissingExtractionSourceNotice or "既存セルと重なっています")
        {
            _placementNotice = "";
        }
        if (!_missingExtractionSource && !_overlap)
        {
            RejectionTime = float.NegativeInfinity;
            if (_blockedBase != null)
            {
                _blockedBase.SetPropertyBlock(null);
            }
            _blockedBase = null;
            return;
        }
        if (_blockedBase != null)
        {
            return;
        }
        // 共有マテリアルや採取方向の矢印には触れず、土台だけを着色する。
        Transform model = _placeholderCell.transform.Find("Model");
        if (model == null || !model.TryGetComponent(out Renderer baseRenderer))
        {
            return;
        }
        _blockedBase = baseRenderer;
        _blockedTint ??= new();
        _blockedTint.SetColor("_BaseColor", PlacementPortPreviewAdapter.ObstructionColor);
        _blockedBase.SetPropertyBlock(_blockedTint);
    }

    private bool UpdateExtractionPreview(GameObject preview, CellBaseAdapter anchor, Quaternion rotation)
    {
        if (_cachedCell is not ExtractorCellAdapter extractor) return false;
        var marker = preview.transform.Find("Model/ExtractionSourceMarker");
        var source = anchor is EmptyCellAdapter ? extractor.FindResourceSource(GridFieldDatabaseAdapter.Instance,
            anchor.XIndex, anchor.ZIndex, rotation * Vector3.forward) : null;
        if (marker != null)
        {
            if (source != null)
                marker.SetPositionAndRotation(source.transform.position + Vector3.up * .54f, Quaternion.identity);
            marker.gameObject.SetActive(source != null);
        }
        return anchor is EmptyCellAdapter && source == null;
    }

    private void Start() => SetSelectedCellType(CellTypeDomain.Empty);

    public void PointerBegin()
    {
        if (!_placementEnabled || _placing || _selectedCell == null) return;
        if (_clearingMode && !ClearingAvailable) return;
        _placementNotice = "";
        _idlePreviewSuppressed = false;
        if (ValidatesIdleBlock())
        {
            UpdateIdlePreviewVisibility();
            if (_missingExtractionSource || _overlap)
            {
                // 押したまま有効なマスへ移っても、この入力では設置しない。
                RejectionTime = Time.unscaledTime;
                LastPlacedCount = 0;
                LastPlacementCost = 0;
                LastPlacementResult = _overlap ? EquipmentPlacementApplication.Result.InvalidTarget :
                    EquipmentPlacementApplication.Result.MissingExtractionSource;
                return;
            }
        }
        _dragging = true;
        UpdateIdlePreviewVisibility();
        _missingExtractionSource = false;
        _dragBeginPos = _selectedCoordinate;
        _dragEndPos = _dragBeginPos;
        if (_clearingMode) FindRangedGrid(_dragBeginPos, _dragEndPos);
    }

    public void PointerDrag()
    {
        if (!_placementEnabled || !_dragging || _placing || _selectedCell == null) return;
        _dragEndPos = _selectedCoordinate;
        FindRangedGrid(_dragBeginPos, _dragEndPos);
    }

    public void CancelPlacementPreview()
    {
        _dragging = false;
        _placementNotice = "";
        if (!_placing) ClearRange();
        UpdateIdlePreviewVisibility();
    }
    public void PointerEnd()
    {
        if (!_placementEnabled || !_dragging) return;
        _placementNotice = _overlap ? "既存セルと重なっています" : "";
        _dragging = false; ReplaceRangedCells();
        _portPreview?.Clear();
        UpdateIdlePreviewVisibility();
    }
    public void TransferDataToUI() => CellStatusViewAdapter.Instance.UpdateUIStatusWindow(_selectedCell);

    /// <summary>
    /// カーソルが選択されているセルの位置に移動し、セルを選択する
    /// </summary>
    /// <param name="target"></param>
    public void SelectGrid(GameObject target, Vector3? hitPoint = null)
    {
        if (_placing || target == null) return;

        // 直前に選択されていたオブジェクトがある場合、その色を元に戻す
        if (_selectedCell != null)
        {
            // 直前に選択されていたオブジェクトと同じ場合は何もしない
            _selectedCell.CellModel.SetActive(true);
        }

        var cellBase = target.GetComponentInParent<CellBaseAdapter>();
        if (cellBase == null) return;
        var previousCoordinate = _selectedCoordinate;
        _selectedCell = cellBase;
        _selectedCoordinate = Vector3Int.RoundToInt(hitPoint ?? cellBase.transform.position);
        _selectedCoordinate.y = 0;
        if (!cellBase.OccupiedCoordinates.Contains((_selectedCoordinate.x, _selectedCoordinate.z)))
            _selectedCoordinate = new Vector3Int(cellBase.XIndex, 0, cellBase.ZIndex);
        if (previousCoordinate != _selectedCoordinate)
        {
            RejectionTime = float.NegativeInfinity;
            _idlePreviewSuppressed = false;
            if (_placementNotice == MissingExtractionSourceNotice) _placementNotice = "";
        }
        transform.position = _selectedCoordinate;
        RefreshIdlePreview();
        UpdateIdlePreviewVisibility();

        if (!_placementEnabled || cellBase is not EmptyCellAdapter) return;
        _selectedCell.CellModel.SetActive(false);
    }

    private void FindRangedGrid(Vector3Int from, Vector3Int to)
    {
        _overlap = false;
        _missingExtractionSource = false;
        _routeChanges.Clear();
        _dragRotation = null;
        var newSelection = new HashSet<CellBaseAdapter>();
        // 複数マス設備はカーソル位置へ1台ずつ置く。1マス設備の連続配置は維持する。
        if (_cachedCell is not EmptyCellAdapter && _cachedCell.Footprint.Area > 1) from = to;
        var dir = to - from;

        // 方向ベクトルの絶対値を比較して、どちらの軸を優先するか決定
        var isX = Mathf.Abs(dir.x) >= Mathf.Abs(dir.z);

        // 開始位置と終了位置を決定
        var start = isX ? from.x : from.z;
        var end = isX ? from.x + dir.x : from.z + dir.z;
        var fixedCoord = isX ? from.z : from.x;

        // 正負の方向に応じてステップを決定
        var step = start <= end ? 1 : -1;
        var travel = isX ? new Vector3Int(step, 0, 0) : new Vector3Int(0, 0, step);
        var line = _selectedType == CellTypeDomain.Conveyor && !_clearingMode && start != end
            ? new (int X, int Z, ConveyorRouteRulesDomain.Route Existing, DirectionsDomain ConnectedSides)[Mathf.Abs(end - start) + 1] : null;
        var grid = GridFieldDatabaseAdapter.Instance;
        for (int i = start; i != end + step; i += step)
        {
            var x = isX ? i : fixedCoord;
            var z = isX ? fixedCoord : i;

            if (!grid.IsWithinBounds(x, z)) continue;
            var cell = grid.GetCell(x, z);
            if (cell == null) continue;
            if (_clearingMode)
            {
                if (cell is ResourceCellAdapter raw && _clearing.Rules.CanClear(raw.ResourceTypeDomain)) newSelection.Add(cell);
                continue;
            }
            if (line != null && TryGetExistingRoute(cell, out var current))
            {
                line[(i - start) * step] = (x, z, current, ConnectedSides((ConnectableCellBaseAdapter)cell));
                continue;
            }
            if (_cachedCell is not EmptyCellAdapter && !CanPlaceAt(x, z)) { _overlap = true; continue; }
            // 撤去は設備だけ、設置は空セルだけを対象にする。
            if (cell is not ResourceCellAdapter && cell is not SingularityCellAdapter &&
                (_cachedCell is EmptyCellAdapter && cell is not EmptyCellAdapter ||
                 _cachedCell is not EmptyCellAdapter && cell is EmptyCellAdapter))
            {
                // 置き換え可能なセルを選択
                if (_cachedCell is ExtractorCellAdapter extractor &&
                    extractor.FindResourceSource(grid, x, z, transform.forward) == null)
                {
                    _missingExtractionSource = true;
                    continue;
                }
                newSelection.Add(cell);
            }
        }

        if (line != null)
        {
            var plan = ConveyorRouteRulesDomain.Plan(line, ConveyorRouteRulesDomain.Side(travel.x, travel.z));
            var routesIntoExisting = plan.JoinsBelt || plan.Replacements.Count != 0;
            if (plan.Invalid || (_overlap && routesIntoExisting)) newSelection.Clear();
            else if (routesIntoExisting)
            {
                _dragRotation = Quaternion.LookRotation(travel);
                foreach (var change in plan.Replacements)
                {
                    var cell = grid.GetCell(change.X, change.Z);
                    _routeChanges.Add(cell, (change.Before, change.After, cell.transform.rotation));
                    newSelection.Add(cell);
                }
            }
            _overlap |= plan.Overlap;
        }
        SelectRangedGrid(newSelection);
        if (_clearingMode) _clearingPreview = _clearing.CreatePreview(newSelection.Select(c => (c.XIndex, c.ZIndex)));
    }

    private static bool TryGetExistingRoute(CellBaseAdapter cell, out ConveyorRouteRulesDomain.Route route)
    {
        switch (cell)
        {
            case ConveyorCellAdapter belt:
                var forward = belt.transform.forward.ToCardinalDirection();
                var output = ConveyorRouteRulesDomain.Side(forward.x, forward.z);
                route = new(ConveyorRouteRulesDomain.Opposite(output), output);
                return true;
            case ConveyorJunctionCellAdapter junction:
                route = junction.WorldRoute;
                return true;
            case CrossingCellAdapter crossing when crossing.LocalRoute.Inputs != 0:
                route = ConveyorRouteRulesDomain.Rotate(crossing.LocalRoute, crossing.QuarterTurns);
                return true;
            default:
                route = default;
                return false;
        }
    }

    private static DirectionsDomain ConnectedSides(ConnectableCellBaseAdapter cell)
    {
        var sides = (DirectionsDomain)0;
        foreach (var link in cell.Connections.Values)
        {
            if (link.Neighbor == null) continue;
            var direction = link.Direction;
            sides |= ConveyorRouteRulesDomain.Side(direction.x, direction.z);
        }
        return sides;
    }

    private void SelectRangedGrid(HashSet<CellBaseAdapter> newSelection)
    {
        RestorePreviewModels();
        var newSet = new HashSet<CellBaseAdapter>(newSelection);
        var oldSet = _selectedRangeCells
            .ToDictionary(t => t.cell, t => t.placeholder);

        // 既存の選択範囲から新しい選択範囲に含まれないセルを削除
        foreach (var (cell, placeholder) in _selectedRangeCells)
        {
            if (newSet.Contains(cell)) continue;

            placeholder.SetActive(false);
        }


        // 新しい選択範囲に含まれるセルを追加
        foreach (var cell in newSelection)
        {
            HidePreviewModels(cell);
            var kind = PlannedKind(cell);
            var reusable = oldSet.TryGetValue(cell,out var placeholder) &&
                _rangePreviewKinds.TryGetValue(cell,out var previousKind) && previousKind == kind;
            if (!reusable)
            {
                if (placeholder != null) { _selectedRangeCells.Remove((cell,placeholder)); placeholder.SetActive(false); Destroy(placeholder); }
                if (!TryGetDefinition(kind,out var info)) throw new InvalidOperationException("Missing placement definition.");
                placeholder = Instantiate(info.PlaceholderCellPrefab,cell.transform.position,PlannedRotation(cell));
                _rangePreviewKinds[cell] = kind;
            }
            else
            {
                placeholder.SetActive(true);
            }
            ConfigurePreview(placeholder, cell, PlannedRotation(cell));
            UpdateExtractionPreview(placeholder, cell, PlannedRotation(cell));
            if (_routeChanges.TryGetValue(cell, out var change) && FieldPrefab(CellTypeDomain.Junction) is ConveyorJunctionCellAdapter junction)
            {
                var route = ConveyorRouteRulesDomain.Rotate(change.After, -cell.QuarterTurns);
                if (route.Type == ConveyorRouteRulesDomain.Kind.Crossing)
                    ConveyorRouteViewAdapter.Show(placeholder.transform, route, junction.RouteMaterial);
                else
                    junction.ShowBelt(placeholder.transform, route);
            }
            _selectedRangeCells.Add((cell, placeholder));
        }
    }

    private void ReplaceRangedCells()
    {
        if (_placing || (_selectedRangeCells.Count == 0 && !_missingExtractionSource)) return;
        if (_clearingMode)
        {
            if (PreviewCount == 0) { ClearRange(); return; }
            ClearRangedResources(); return;
        }
        _placing = true;
        LastPlacedCount = 0;
        LastPlacementCost = 0;
        LastPlacementResult = EquipmentPlacementApplication.Result.Success;
        var missingSource = _missingExtractionSource;
        try
        {
            // HashSetの列挙順に依存せず、ドラッグ開始から終端へ一列で確定する。
            var direction = _dragEndPos - _dragBeginPos;
            var isX = Mathf.Abs(direction.x) >= Mathf.Abs(direction.z);
            var sign = (isX ? direction.x : direction.z) < 0 ? -1 : 1;
            var targets = _selectedRangeCells.Where(t => t.placeholder.activeSelf)
                .OrderBy(t => _routeChanges.ContainsKey(t.cell))
                .ThenBy(t => sign * (isX ? t.cell.XIndex : t.cell.ZIndex)).ToArray();
            foreach (var (cell, _) in targets)
            {
                var result = TryReplaceCell(cell, out var cost);
                if (result == EquipmentPlacementApplication.Result.MissingExtractionSource)
                {
                    missingSource = true;
                    continue;
                }
                LastPlacementResult = result;
                if (LastPlacementResult != EquipmentPlacementApplication.Result.Success) break;
                LastPlacedCount++;
                LastPlacementCost = checked(LastPlacementCost + cost);
            }
        }
        finally { ClearRange(); _placing = false; }
        if (missingSource && LastPlacementResult == EquipmentPlacementApplication.Result.Success)
        {
            if (LastPlacedCount == 0) LastPlacementResult = EquipmentPlacementApplication.Result.MissingExtractionSource;
            if (_placementNotice.Length == 0) _placementNotice = MissingExtractionSourceNotice;
            return;
        }
        // プレイヤーが修正できる不足と重なりはHUDへ、処理上の失敗はConsoleへ分ける。
        if (LastPlacementResult == EquipmentPlacementApplication.Result.InsufficientFunds) _placementNotice = "残高不足";
        else if (LastPlacementResult != EquipmentPlacementApplication.Result.Success && LastPlacementResult != EquipmentPlacementApplication.Result.InsufficientMaterials) Debug.LogWarning($"配置失敗：{FailureText}", this);
    }

    private void ClearRange()
    {
        _portPreview?.Clear();
        RestorePreviewModels();
        foreach (var (cell, placeholder) in _selectedRangeCells)
        {
            if (placeholder != null)
            {
                placeholder.SetActive(false);
                Destroy(placeholder);
            }
        }
        _selectedRangeCells.Clear(); _rangePreviewKinds.Clear();
        _routeChanges.Clear(); _dragRotation = null;
        _clearingPreview = null;
        _overlap = false;
        _missingExtractionSource = false;
    }

    // 既存の直接呼出しも同じ取引を通す。
    private void ReplaceCell(CellBaseAdapter replaceTarget)
    {
        if (_placing) return;
        _placing = true;
        try
        {
            LastPlacementResult = TryReplaceCell(replaceTarget, out var cost);
            LastPlacedCount = LastPlacementResult == EquipmentPlacementApplication.Result.Success ? 1 : 0;
            LastPlacementCost = LastPlacedCount == 1 ? cost : 0;
        }
        finally { _placing = false; }
    }

    private bool CanPlaceAt(int x, int z)
    {
        GridFieldDatabaseAdapter grid = GridFieldDatabaseAdapter.Instance;
        if (grid == null)
        {
            return false;
        }
        return _cachedCell.Footprint.Coordinates(x, z, Mathf.RoundToInt(transform.eulerAngles.y / 90f))
            .All(p => grid.IsWithinBounds(p.x, p.z) && grid.GetCell(p.x, p.z) is EmptyCellAdapter);
    }

    private void HidePreviewModels(CellBaseAdapter target)
    {
        var grid = GridFieldDatabaseAdapter.Instance;
        var points = _cachedCell is EmptyCellAdapter ? target.OccupiedCoordinates :
            _cachedCell.Footprint.Coordinates(target.XIndex, target.ZIndex, Mathf.RoundToInt(transform.eulerAngles.y / 90f));
        foreach (var point in points)
            if (grid.IsWithinBounds(point.x, point.z) && grid.GetCell(point.x, point.z) is { } owner)
            {
                owner.CellModel.SetActive(false);
                _previewHiddenOwners.Add(owner);
            }
    }

    private void RestorePreviewModels()
    {
        foreach (var owner in _previewHiddenOwners)
            if (owner != null) owner.CellModel.SetActive(true);
        _previewHiddenOwners.Clear();
    }

    private void ConfigurePreview(GameObject preview, CellBaseAdapter target, Quaternion? plannedRotation = null)
    {
        var removing = _cachedCell is EmptyCellAdapter && target != null;
        var shape = removing ? target.Footprint : _cachedCell.Footprint;
        var rotation = removing ? target.transform.rotation : plannedRotation ?? transform.rotation;
        var anchor = target != null ? target.transform.position : transform.position;
        var baseModel = preview.transform.Find("Model");
        var authoredSize = baseModel.localScale;
        var scale = new Vector3(shape.Width / authoredSize.x, 1, shape.Depth / authoredSize.z);
        var center = new Vector3(shape.OffsetX + (shape.Width - 1) * .5f, 0,
            shape.OffsetZ + (shape.Depth - 1) * .5f);
        // 白いセルと面が重ならない高さへ上げ、プレビューのちらつきを防ぐ。
        preview.transform.SetPositionAndRotation(anchor + Vector3.up * .01f +
            rotation * (center - Vector3.Scale(baseModel.localPosition, scale)), rotation);
        // 作成済みVariantの土台寸法との差分だけを適用し、共有モデルの二重拡大を防ぐ。
        preview.transform.localScale = scale;
    }

    private EquipmentPlacementApplication.Result TryReplaceCell(CellBaseAdapter replaceTarget, out long cost)
    {
        cost = 0;
        if (_placement == null || replaceTarget == null || _cachedCell == null)
            return EquipmentPlacementApplication.Result.InvalidTarget;
        var removing = _cachedCell is EmptyCellAdapter;
        var x = replaceTarget.XIndex;
        var z = replaceTarget.ZIndex;
        var grid = GridFieldDatabaseAdapter.Instance;
        var converting = _routeChanges.TryGetValue(replaceTarget, out var change);
        var oldRoute = converting ? (ConnectableCellBaseAdapter)replaceTarget : null;
        var rotation = PlannedRotation(replaceTarget);
        var detached = false;
        var points = (removing ? replaceTarget.OccupiedCoordinates : _cachedCell.Footprint.Coordinates(x, z,
            Mathf.RoundToInt(transform.eulerAngles.y / 90f))).ToArray();
        if (points.Any(p => !grid.IsWithinBounds(p.x, p.z))) return EquipmentPlacementApplication.Result.InvalidTarget;
        var previous = grid.CaptureCells(points);
        var retired = previous.Select(e => e.Owner).Distinct().ToArray();
        var created = new List<CellBaseAdapter>();
        var removedPorts = (change.Before.Inputs | change.Before.Outputs) & ~(change.After.Inputs | change.After.Outputs);
        var kind = PlannedKind(replaceTarget);
        var template = _cachedCell;
        if (kind != _selectedType && TryGetDefinition(kind,out var resolved)) template = resolved.FieldCellPrefab;
        var missingSource = false;
        bool ValidateSource()
        {
            // 予約通知で採取元が消えた場合も、設置と支払いを確定しない。
            missingSource = template is ExtractorCellAdapter extractor &&
                extractor.FindResourceSource(grid, x, z, rotation * Vector3.forward) == null;
            return !missingSource;
        }
        bool Validate() => this != null && isActiveAndEnabled && replaceTarget != null &&
            replaceTarget.isActiveAndEnabled && _cachedCell != null &&
            replaceTarget is not ResourceCellAdapter && replaceTarget is not SingularityCellAdapter &&
            _cachedCell is not ResourceCellAdapter && _cachedCell is not SingularityCellAdapter &&
            (removing ? replaceTarget is not EmptyCellAdapter && retired.All(c => c == replaceTarget) :
                converting ? retired.All(c => c == replaceTarget) && replaceTarget.transform.rotation == rotation &&
                    TryGetExistingRoute(replaceTarget, out var current) &&
                    current.Inputs == change.Before.Inputs && current.Outputs == change.Before.Outputs &&
                    (removedPorts == 0 || (ConnectedSides(oldRoute) & removedPorts) == 0) :
                retired.All(c => c is EmptyCellAdapter)) &&
            previous.All(e => grid.GetCell(e.X, e.Z) == e.Owner && e.Owner != null && e.Owner.isActiveAndEnabled) &&
            ValidateSource();

        var result = _placement.Execute(PlacementPriceType(replaceTarget), Validate, () =>
        {
            var anchors = removing ? points : new[] { (x, z) };
            foreach (var point in anchors)
            {
                var cell = Instantiate(template, new Vector3(point.Item1, 0, point.Item2),
                    removing ? Quaternion.identity : rotation, grid.transform);
                cell.name = $"Tile_{point.Item1}_{point.Item2}";
                created.Add(cell);
            }
            if (oldRoute != null) { detached = true; oldRoute.DisconnectPorts(); }
            if (!grid.TryReplaceCells(created.ToArray(), previous)) throw new InvalidOperationException("Cell registration failed.");
            foreach (var cell in created)
            {
                cell.gameObject.SetActive(true);
                if (cell is ShippingCellAdapter shipping) shipping.Configure(_wallet, _prices);
                if (cell is ConstructionDepotCellAdapter depot) depot.Configure(_stock);
                if (converting && cell is CrossingCellAdapter crossing) crossing.ConfigureWorldRoute(change.After);
                if (converting && cell is ConveyorJunctionCellAdapter junction) junction.ConfigureWorldRoute(change.After);
                cell.InitializeSystem();
            }
            if (created.Any(c => c == null || !c.isActiveAndEnabled ||
                    c.OccupiedCoordinates.Any(p => grid.GetCell(p.x, p.z) != c)))
                throw new InvalidOperationException("Cell initialization changed the registration.");
        }, () =>
        {
            try
            {
                foreach (var cell in created)
                    if (cell is ConnectableCellBaseAdapter connected) connected.OnDisconnect();
            }
            finally
            {
                grid.RestoreCells(previous);
                foreach (var cell in created)
                    if (cell != null) { cell.gameObject.SetActive(false); Destroy(cell.gameObject); }
                if (detached && oldRoute != null) oldRoute.ConnectPorts();
            }
        }, () =>
        {
            foreach (var old in retired)
            {
                if (old == null) continue;
                try { if (old is ConnectableCellBaseAdapter connected) connected.OnDisconnect(); }
                catch (Exception exception) { Debug.LogException(exception); }
                old.gameObject.SetActive(false);
                Destroy(old.gameObject);
            }
            if (retired.Contains(_selectedCell))
            {
                _selectedCell = grid.GetCell(_selectedCoordinate.x, _selectedCoordinate.z);
                // 同じマスにポインターがある間は、購入した設備をプレビューで覆わない。
                _idlePreviewSuppressed = !removing;
                UpdateIdlePreviewVisibility();
            }
        }, out cost, ReplacedType(replaceTarget));

        if (result == EquipmentPlacementApplication.Result.Success)
        {
            try
            {
                if (removing) CellStatusViewAdapter.Instance.SetStatusWindowActive(false);
                else CellStatusViewAdapter.Instance.UpdateUIStatusWindow(created[0]);
            }
            catch (Exception exception) { Debug.LogException(exception); }
        }
        return missingSource ? EquipmentPlacementApplication.Result.MissingExtractionSource : result;
    }

    public void SetSelectedCellType(CellTypeDomain cellType)
    {
        if (_placing || cellType is CellTypeDomain.Singularity or CellTypeDomain.Junction ||
            ResourceCellRulesDomain.IsNatural(cellType)) return;
        foreach (var database in cellDatabaseArr)
        {
            if (!database.TryGetCellInfo(cellType, out var cellInfo)) continue;
            ClearRange();
            _dragging = false;
            _clearingMode = false;
            _placementNotice = "";
            _selectedType = cellType; _idlePreviewKind = cellType;
            _blockedBase = null;
            RejectionTime = float.NegativeInfinity;
            _idlePreviewSuppressed = false;

            if (_placeholderCell != null) _placeholderCell.SetActive(false);
            Destroy(_placeholderCell);
            _placeholderCell = Instantiate(cellInfo.PlaceholderCellPrefab,
                transform.position, transform.rotation, transform);

            if (_cachedCell != null)
            {
                Destroy(_cachedCell.gameObject);
            }

            _cachedCell = Instantiate(cellInfo.FieldCellPrefab, transform.position, transform.rotation, transform);
            _cachedCell.gameObject.SetActive(false);
            ConfigurePreview(_placeholderCell, null);
            UpdateIdlePreviewVisibility();
            return;
        }

        // Debug.LogWarning($"CellTypeDomain {_selectedCellType} の情報が見つかりません。");
    }

    private void OnDisable()
    {
        _portPreview?.Clear();
        if (!_placing) ClearRange();
    }

    private void OnDestroy() => _portPreview?.DestroyMesh();

    public void SelectClearing()
    {
        if (_placing || !ClearingAvailable) return;
        SetSelectedCellType(CellTypeDomain.Empty);
        _clearingMode = true;
    }

    private void ClearRangedResources()
    {
        _placing = true;
        LastPlacedCount = 0; LastPlacementCost = 0;
        try
        {
            var preview = _clearingPreview;
            LastClearingResult = _clearing.Execute(preview);
            if (LastClearingResult == TerrainClearingApplication.Result.Success)
            {
                LastPlacedCount = preview.Quote.Targets.Count; LastPlacementCost = preview.Quote.Cost;
                var grid = GridFieldDatabaseAdapter.Instance;
                if (grid.IsWithinBounds(_selectedCoordinate.x, _selectedCoordinate.z))
                    _selectedCell = grid.GetCell(_selectedCoordinate.x, _selectedCoordinate.z);
                if (FindAnyObjectByType<CellStatusViewAdapter>() is { } status) status.SetStatusWindowActive(false);
            }
            _placementNotice = LastClearingResult == TerrainClearingApplication.Result.InsufficientFunds ? "残高不足" : "";
            if (_clearing.LastException != null) Debug.LogException(_clearing.LastException, this);
            else if (LastClearingResult is TerrainClearingApplication.Result.InvalidTarget or TerrainClearingApplication.Result.Busy)
                Debug.LogWarning($"整地失敗：{LastClearingResult}", this);
        }
        finally { ClearRange(); _placing = false; }
    }

    public string PreviewText
    {
        get
        {
            if (_clearingMode)
            {
                var cost = PreviewCost;
                return PreviewCount > 0 ? $"整地予定 {PreviewCount}マス / 費用 {cost}" +
                    (cost > (_wallet?.Current.AvailableBalance ?? 0) ? " / 残高不足" : "") + "\n採取元は消失します" :
                    $"整地 / {ClearingPriceText}\n採取元は消失します";
            }
            if (_selectedType == CellTypeDomain.Empty) return PreviewCount > 0 ? $"撤去予定 {PreviewCount}個 / 無料・返金なし" : "撤去 / 無料・返金なし";
            if (_prices == null || !_prices.TryGetPlacementAmount(_selectedType, 1, out var unit)) return "設置価格が無効です";
            if (PreviewCount == 0) return $"{_selectedType} 単価 {unit}";
            return $"{_selectedType} 設置予定 {PreviewCount}個 / 費用 {PreviewCost}" +
                (PreviewCost > (_wallet?.Current.AvailableBalance ?? 0) ? " / 残高不足で途中停止" : "");
        }
    }
    internal IReadOnlyList<ResourceCostDomain> PreviewMaterialCosts()
    {
        if (_prices == null || _clearingMode) return Array.Empty<ResourceCostDomain>();
        var count = PreviewCount;
        if (_dragging && count == 0) return Array.Empty<ResourceCostDomain>();
        // 既設の配線を置き換えるときは、確定時と同じ差額を素材ごとに合算する。
        if (_routeChanges.Count != 0)
            return _selectedRangeCells.Where(item => item.placeholder.activeSelf).SelectMany(item =>
                _placement.TryQuote(PlacementPriceType(item.cell), ReplacedType(item.cell), out _, out var quoted)
                    ? quoted : Array.Empty<ResourceCostDomain>())
                .GroupBy(item => item.Resource).Select(group => new ResourceCostDomain(group.Key, group.Sum(item => item.Amount))).ToArray();
        return _prices.TryGetMaterialCosts(_selectedType, Math.Max(1, count), out var costs)
            ? costs : Array.Empty<ResourceCostDomain>();
    }
    public string FailureText => LastPlacementResult switch
    {
        EquipmentPlacementApplication.Result.InsufficientFunds => "残高不足",
        EquipmentPlacementApplication.Result.InsufficientMaterials => "材料不足",
        EquipmentPlacementApplication.Result.MissingExtractionSource => MissingExtractionSourceNotice,
        EquipmentPlacementApplication.Result.InvalidTarget => "設置先または価格が無効です",
        EquipmentPlacementApplication.Result.Busy => "設置処理中",
        EquipmentPlacementApplication.Result.Failed => "設置に失敗しました",
        _ => ""
    };
    public string ResultText => $"確定 {LastPlacedCount}個 / 支出 {LastPlacementCost}" +
        (string.IsNullOrEmpty(FailureText) ? "" : " / " + FailureText);
}
