using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>購入Applicationの判定を表示状態へ写し、表示側で前提や残高を再計算しない。</summary>
public sealed class SkillTreePresentationApplication
{
    public enum EquipmentCategory { None, Extraction, Crafting, Transport, Storage }

    public readonly struct NodeState
    {
        public SkillNodeDomain Node { get; }
        public bool Owned { get; }
        public SkillPurchaseResultApplication PurchaseResult { get; }
        public EquipmentCategory Category { get; }
        public int Tier { get; }
        public bool Visible => Owned || PurchaseResult is not (SkillPurchaseResultApplication.PrerequisiteMissing or SkillPurchaseResultApplication.DeliveryStageMissing);
        public bool Highlighted => !Owned && PurchaseResult == SkillPurchaseResultApplication.Success;
        internal NodeState(SkillNodeDomain node, bool owned, SkillPurchaseResultApplication result, EquipmentCategory category, int tier)
        { Node = node; Owned = owned; PurchaseResult = result; Category = category; Tier = tier; }
    }
    private readonly SkillTreeApplication _skills;
    private readonly Dictionary<string, (EquipmentCategory Category, int Tier)> _nodeDisplay = new();
    public SkillTreePresentationApplication(SkillTreeApplication skills)
    {
        _skills = skills ?? throw new ArgumentNullException(nameof(skills));
        var nodes = skills.Catalog.Nodes;
        var precedingTiers = new Dictionary<string, string>();
        foreach (var node in nodes)
        {
            if (node.TargetCellTypes.Count == 0 || !skills.Catalog.TryGet(node.Prerequisite, out var previous)) continue;
            if (node.Stat == previous.Stat && node.TargetCellTypes.Count == previous.TargetCellTypes.Count &&
                node.TargetCellTypes.All(previous.TargetCellTypes.Contains))
                precedingTiers.Add(node.Uid, previous.Uid);
        }
        var tierStarts = precedingTiers.Values.ToHashSet();
        // 段階は開放状況や表示順に左右されないよう、カタログ全体から決める。
        foreach (var node in nodes)
        {
            int tier = precedingTiers.ContainsKey(node.Uid) || tierStarts.Contains(node.Uid) ? 1 : 0;
            for (var uid = node.Uid; precedingTiers.TryGetValue(uid, out var previous); uid = previous) tier++;
            var categories = node.TargetCellTypes.Select(CategoryOf).Distinct().ToArray();
            _nodeDisplay.Add(node.Uid, (categories.Length == 1 ? categories[0] : EquipmentCategory.None, tier));
        }
    }

    private static EquipmentCategory CategoryOf(CellTypeDomain type) => type switch
    {
        _ when ResourceCellRulesDomain.IsExtractor(type) => EquipmentCategory.Extraction,
        CellTypeDomain.Crafter or CellTypeDomain.AdvancedCrafter => EquipmentCategory.Crafting,
        CellTypeDomain.Conveyor or CellTypeDomain.ExportConveyor or CellTypeDomain.Crossing => EquipmentCategory.Transport,
        CellTypeDomain.Storage => EquipmentCategory.Storage,
        _ => EquipmentCategory.None
    };
    public IReadOnlyList<NodeState> Capture()
    {
        var states = new List<NodeState>();
        foreach (var node in _skills.Catalog.Nodes)
        {
            var (category, tier) = _nodeDisplay[node.Uid];
            states.Add(new NodeState(node, _skills.IsOwned(node.Uid), _skills.CanPurchase(node.Uid), category, tier));
        }
        return states.AsReadOnly();
    }
}
