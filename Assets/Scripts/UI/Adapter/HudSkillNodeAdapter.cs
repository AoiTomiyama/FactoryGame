using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
using Category = SkillTreePresentationApplication.EquipmentCategory;

public sealed class HudSkillNodeAdapter : MonoBehaviour
{
    [SerializeField] private Image categoryIcon;
    [SerializeField] private Text tierLabel, stateMark;
    [SerializeField] private Sprite extractionIcon, craftingIcon, transportIcon, storageIcon;

    private static readonly string[] Units = { "", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX" };
    private static readonly string[] Tens = { "", "X", "XX", "XXX", "XL", "L", "LX", "LXX", "LXXX", "XC" };

    public void Configure(Category category, int tier, Font font)
    {
        categoryIcon.sprite = category switch
        {
            Category.Extraction => extractionIcon,
            Category.Crafting => craftingIcon,
            Category.Transport => transportIcon,
            Category.Storage => storageIcon,
            _ => null
        };
        categoryIcon.gameObject.SetActive(categoryIcon.sprite != null);
        tierLabel.font = stateMark.font = font;
        tierLabel.text = tier < 100 ? Tens[tier / 10] + Units[tier % 10] : tier.ToString(CultureInfo.InvariantCulture);
        tierLabel.gameObject.SetActive(tier > 0);
    }

    public void SetOwned(bool owned)
    {
        if (stateMark.gameObject.activeSelf == owned) return;
        if (owned) stateMark.text = stateMark.font.HasCharacter('✓') ? "✓" : "●";
        stateMark.gameObject.SetActive(owned);
    }
}
