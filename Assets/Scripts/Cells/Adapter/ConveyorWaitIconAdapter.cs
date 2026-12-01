using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

/// <summary>受入待ちから警告を出す。搬送の予約や再試行には関与しない。</summary>
internal sealed class ConveyorWaitIconAdapter : IDisposable
{
    internal const float WarningDelay = 3f;
    private static CellIconViewAdapter _prefab;
    private readonly CellBaseAdapter _owner;
    private readonly Vector3 _offset;
    private CancellationTokenSource _delay;
    private CellIconViewAdapter _view;

    public ConveyorWaitIconAdapter(CellBaseAdapter owner, Vector3 offset)
    {
        _owner = owner;
        _offset = offset;
    }

    // 交差は後続レーンが実際に詰まっている場合だけ後ろの警告を省く。
    public static bool IsQueuedBehind(IContainableApplication target, int port) => target?.IsAlive == true && (target switch
    {
        ConveyorCellAdapter belt => belt.HasOccupiedBuffer,
        CrossingCellAdapter crossing => crossing.HasOccupiedLane(port),
        ConveyorJunctionCellAdapter junction => junction.HasOccupiedInput(port),
        _ => false
    });

    public void WaitForTarget(IContainableApplication target, int port)
    {
        if (IsQueuedBehind(target, port)) Clear();
        else Begin();
    }

    public void Begin()
    {
        if (_delay != null || _view != null) return;
        _delay = new CancellationTokenSource();
        ShowAfterDelay(_delay).Forget();
    }

    private async UniTask ShowAfterDelay(CancellationTokenSource delay)
    {
        try
        {
            await UniTask.Delay(TimeSpan.FromSeconds(WarningDelay), cancellationToken: delay.Token);
            if (delay.IsCancellationRequested || _owner == null) return;
            // 短い待機では描画オブジェクトを作らない。
            if (_prefab == null) _prefab = UnityEngine.Resources.Load<GameObject>("FieldCellIcon").GetComponent<CellIconViewAdapter>();
            _view = UnityEngine.Object.Instantiate(_prefab, _owner.transform);
            _view.name = "ConveyorStopIcon";
            _view.transform.position = _owner.transform.position + _offset;
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_delay, delay)) _delay = null;
            delay.Dispose();
        }
    }

    public void Clear()
    {
        var delay = _delay;
        _delay = null;
        delay?.Cancel();
        if (_view == null) return;
        _view.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(_view.gameObject);
        _view = null;
    }

    public void Dispose() => Clear();
}
