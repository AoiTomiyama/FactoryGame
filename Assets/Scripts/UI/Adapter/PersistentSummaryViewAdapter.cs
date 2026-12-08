using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>常時表示項目を指定順で横に並べ、画面幅に応じて折り返す。</summary>
public sealed class PersistentSummaryViewAdapter
{
    private readonly Font _font;
    private readonly List<Text> _items = new();
    private readonly Text[] _walletItems;
    private Text _income;
    private decimal? _displayedIncome;
    public Text IncomeItem => _income;
    public RectTransform Rect { get; }
    public string BalanceText => _walletItems[0].text;
    public IReadOnlyList<Text> WalletItems => _walletItems;
    public IReadOnlyList<Text> Items => _items;
    private readonly Text _rowPrefab;
    private readonly RectTransform[] _actions;
    private bool _firstPerson;
    private int _itemCount;
    private bool _walletRendered;
    public void SetFirstPersonMode(bool active)
    {
        _firstPerson = active;
        for (var i = 0; i < _items.Count; i++) _items[i].gameObject.SetActive(!active && i < _itemCount);
        UpdateLayout();
    }
    public PersistentSummaryViewAdapter(RectTransform root, Font font, Text[] walletItems, Text rowPrefab, params RectTransform[] actions)
    {
        _font = font;
        Rect = root;
        _rowPrefab = rowPrefab;
        _walletItems = walletItems;
        _actions = actions;
    }
    public void RenderWallet(CurrencyWalletApplication.Snapshot wallet)
    {
        // 通貨の予約値は取引内部で保持し、プレイヤーには確定した残高を表示する。
        var balance = $"残高 {wallet.Balance}";
        if (_walletRendered && _walletItems[0].text != balance)
            HudMotionAdapter.Bind(_walletItems[0]).Pulse();
        _walletItems[0].text = balance;
        _walletRendered = true;
        UpdateLayout();
    }
    public void RenderIncome(decimal incomePerSecond)
    {
        if (_income == null)
        {
            _income = CreateItem();
            _displayedIncome = null;
        }
        if (_displayedIncome == incomePerSecond) return;
        _displayedIncome = incomePerSecond;
        var text = $"収入 {incomePerSecond:0.#} / 秒";
        if (_income.text == text) return;
        _income.text = text;
        UpdateLayout();
    }
    public void SetItems(params string[] items) => SetItems(items, null, null);

    internal void SetItems(string[] items, ResourceTypeDomain[] shortcuts, System.Action<ResourceTypeDomain> open)
    {
        _itemCount = items.Length;
        while (_items.Count < items.Length) _items.Add(CreateItem());
        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].gameObject.SetActive(!_firstPerson && i < items.Length);
            var resource = shortcuts != null && i < shortcuts.Length ? shortcuts[i] : ResourceTypeDomain.None;
            RecipeReferenceViewAdapter.BindShortcut(_items[i], resource, open);
            if (i < items.Length)
                _items[i].text = resource == ResourceTypeDomain.None ? items[i] : items[i] + "  ›";
        }
        UpdateLayout();
    }
    public void Dispose()
    {
        foreach (var text in _items) if (text != null) UnityEngine.Object.Destroy(text.gameObject);
        _items.Clear();
        if (_income != null) UnityEngine.Object.Destroy(_income.gameObject);
    }
    private Text CreateItem()
    {
        var text = UnityEngine.Object.Instantiate(_rowPrefab, Rect);
        if (text.font == null) text.font = _font;
        return text;
    }
    public void UpdateLayout()
    {
        // 全項目を通常の表示領域へ置き、画面幅に応じて行を増やす。
        var actionWidth = _actions.Where(action => action != null && action.gameObject.activeSelf)
            .Sum(action => action.rect.width + 12);
        var available = Mathf.Max(1, Rect.rect.width - 24 - actionWidth);
        var x = 0f; var y = 8f; var rowHeight = 0f;
        foreach (var text in _walletItems.Append(_income).Concat(_items).Where(text => text != null && text.gameObject.activeSelf))
        {
            var width = Mathf.Min(available, Mathf.Ceil(text.preferredWidth) + 8);
            if (x > 0 && x + width > available)
            {
                x = 0; y += rowHeight + 6; rowHeight = 0;
            }
            var rect = text.rectTransform;
            rect.anchorMin = rect.anchorMax = Vector2.up; rect.pivot = Vector2.up;
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            var minimumHeight = text.TryGetComponent<Button>(out _) ? 32 : 28;
            var height = Mathf.Max(minimumHeight, Mathf.Ceil(text.preferredHeight));
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            rect.anchoredPosition = new Vector2(12 + x, -y);
            rowHeight = Mathf.Max(rowHeight, height);
            x += width + 16;
        }
        Rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Max(64, y + rowHeight + 8));
    }
}
