using UnityEngine;
using UnityEngine.UI;

/// <summary>既存Providerの表示値を、共通HUDの書体・色・寸法で描画する。</summary>
public sealed class HudStatusRowAdapter : UIStatusRowBaseAdapter
{
    [SerializeField] private Text _label, _value;
    [SerializeField] private Image _icon, _gauge;
    private ResourceDefinition _resources;
    public void Configure(Font font, ResourceDefinition resources)
    {
        _resources = resources;
        if (_label.font == null) _label.font = font;
        if (_value.font == null) _value.font = font;
    }
    public override void RenderUIByData(UIElementDataBaseApplication data)
    {
        // 空の進捗ゲージは隠し、在庫の0は残す。非表示の行も次の描画で再表示できる。
        gameObject.SetActive(data switch
        {
            TextElementDataApplication textValue => textValue.Visible,
            StorageElementDataApplication => true,
            GaugeElementDataApplication gaugeValue => gaugeValue.Current > 0,
            _ => true
        });
        _label.text = data.StatusName;
        _icon.gameObject.SetActive(false); _gauge.gameObject.SetActive(false);
        switch (data)
        {
            case StorageElementDataApplication stock:
                var resource = _resources != null ? _resources.GetResourceByType(stock.ResourceTypeDomain) : default;
                _icon.sprite = resource.Icon;
                _icon.gameObject.SetActive(resource.Icon != null);
                var amount = $"{resource.ResourceName} {stock.Current}/{stock.Max}";
                _value.text = stock.Warning ? $"<color=#FFD269>! {amount}</color>" : amount;
                SetGauge(stock);
                break;
            case GaugeElementDataApplication gauge:
                _value.text = gauge.GaugeText.Replace(" sec", " 秒"); SetGauge(gauge); break;
            case TextElementDataApplication text:
                _value.text = text.Text; break;
        }
    }
    private void SetGauge(GaugeElementDataApplication data)
    {
        _gauge.gameObject.SetActive(true);
        var rect = _gauge.rectTransform;
        var fill = data.Max > 0 ? Mathf.Clamp01(data.Current / data.Max) : 0;
        const float inset = 8;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = new Vector2(fill, 0);
        rect.offsetMin = new Vector2(inset, 2);
        // 左右の余白を除いた幅で在庫の割合を示す。
        rect.offsetMax = new Vector2(Mathf.Lerp(inset, -inset, fill), 5);
    }
}
