using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>保存済み操作帯のボタンを既存入力へ接続する。</summary>
public sealed class OperationBarAdapter : MonoBehaviour
{
    [SerializeField] private Button rotateButton, viewButton, walkButton;
    [SerializeField] private RectTransform walkingHelp;
    [SerializeField] private RectTransform bar;
    [SerializeField] private Text placementInfo;
    [SerializeField] private SaveSlotMenuAdapter saveSlotMenu;
    internal SaveSlotMenuAdapter SaveSlotMenu => saveSlotMenu;
    public Text PlacementInfo => placementInfo;
    private readonly List<(Text Text, ResourceTypeDomain Shortcut)> _materialRows = new();
    public RectTransform WalkingHelp => walkingHelp;
    public Button WalkButton => walkButton;
    private bool _placementActive, _firstPerson;
    public void SetPlacementActive(bool active)
    {
        // シーン終了時は操作帯が先に破棄される場合もある。
        _placementActive = active;
        if (bar != null) bar.gameObject.SetActive(active && !_firstPerson);
    }
    public void SetFirstPersonMode(bool active)
    {
        _firstPerson = active;
        if (walkingHelp != null) walkingHelp.gameObject.SetActive(active);
        if (bar != null) bar.gameObject.SetActive(_placementActive && !active);
    }
    private PlayerCursorBehaviourAdapter _cursor;
    private CameraControllerAdapter _cameraController;
    public Button RotateButton => rotateButton;
    public Button ViewButton => viewButton;
    public RectTransform Bar => bar;

    internal string RenderPlacementQuote(string heading, string notice, IReadOnlyList<ResourceCostDomain> costs,
        ConstructionStockApplication stock, ResourceDefinition resources, Text rowPrefab,
        Func<ResourceTypeDomain, bool> hasRecipe, Action<ResourceTypeDomain> open, float rejectionTime)
    {
        // 見積もりを読み続けられるよう、理由の行だけを短く2回強調する。
        var elapsed = Time.unscaledTime - rejectionTime;
        if (notice.Length > 0 && (elapsed < .16f || elapsed >= .28f && elapsed < .44f))
            notice = $"<color=#FF5447>{notice}</color>";
        var text = string.IsNullOrEmpty(notice) ? heading : heading + "\n" + notice;
        placementInfo.alignment = costs.Count > 0 ? TextAnchor.UpperLeft : TextAnchor.MiddleLeft;
        if (placementInfo.text != text) placementInfo.text = text;
        var quote = text;
        var root = placementInfo.rectTransform;
        var x = 0f;
        var y = Mathf.Ceil(placementInfo.preferredHeight);
        var line = 0f;
        for (var i = 0; i < costs.Count; i++)
        {
            var cost = costs[i];
            if (i == _materialRows.Count)
            {
                // 素材の数に応じて行を増やし、次の見積もりでも同じ行を使う。
                var row = Instantiate(rowPrefab, root, false);
                row.name = "PlacementMaterial";
                row.font = placementInfo.font;
                row.fontSize = placementInfo.fontSize;
                row.raycastTarget = false;
                var rect = row.rectTransform;
                rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
                _materialRows.Add((row, ResourceTypeDomain.None));
            }
            var (item, previous) = _materialRows[i];
            item.alignment = TextAnchor.UpperLeft;
            var resource = hasRecipe(cost.Resource) ? cost.Resource : ResourceTypeDomain.None;
            if (previous != resource)
            {
                RecipeReferenceViewAdapter.BindShortcut(item, resource, open);
                _materialRows[i] = (item, resource);
            }
            var available = stock.Available(cost.Resource);
            var label = $"{resources.GetResourceByType(cost.Resource).ResourceName} {available}/{cost.Amount}";
            if (available < cost.Amount) label = $"<color=#FFD269>! {label}</color>";
            quote += "\n" + label;
            var value = resource == ResourceTypeDomain.None ? label : label + "  ›";
            if (item.text != value) item.text = value;
            var width = Mathf.Min(root.rect.width, Mathf.Ceil(item.preferredWidth) + 2);
            if (x > 0 && x + width > root.rect.width)
            {
                y += line;
                x = line = 0;
            }
            var itemRect = item.rectTransform;
            itemRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            var height = Mathf.Max(resource == ResourceTypeDomain.None ? 0 : 24, Mathf.Ceil(item.preferredHeight));
            itemRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            itemRect.anchoredPosition = new Vector2(x, -y);
            x += width + 16;
            line = Mathf.Max(line, height);
            item.gameObject.SetActive(true);
        }
        for (var i = costs.Count; i < _materialRows.Count; i++) _materialRows[i].Text.gameObject.SetActive(false);
        return quote;
    }
    public void Configure(PlayerCursorBehaviourAdapter cursor, CameraControllerAdapter cameraController)
    {
        HudMotionAdapter.Reveal(bar);
        HudMotionAdapter.Reveal(walkingHelp);
        rotateButton.onClick.RemoveListener(Rotate);
        viewButton.onClick.RemoveListener(SwitchView);
        walkButton.onClick.RemoveListener(Walk);
        _cursor = cursor; _cameraController = cameraController;
        rotateButton.onClick.AddListener(Rotate);
        viewButton.onClick.AddListener(SwitchView);
        walkButton.onClick.AddListener(Walk);
        viewButton.interactable = _cameraController != null;
        foreach (var root in gameObject.scene.GetRootGameObjects())
        {
            var hud = root.GetComponentInChildren<HudLayoutAdapter>(true);
            if (hud == null) continue;
            ApplyColors(hud);
            break;
        }
    }
    public void ApplyColors(HudLayoutAdapter hud)
    {
        hud.StyleButton(rotateButton); hud.StyleButton(viewButton); hud.StyleButton(walkButton);
    }
    private void Rotate() => _cursor?.RotatePlacement();
    private void SwitchView() => _cameraController?.SwitchCameraAngle();
    private void Walk() => _cameraController?.ToggleFirstPerson();
    private void OnDestroy()
    {
        if (rotateButton != null) rotateButton.onClick.RemoveListener(Rotate);
        if (viewButton != null) viewButton.onClick.RemoveListener(SwitchView);
        if (walkButton != null) walkButton.onClick.RemoveListener(Walk);
    }
}
