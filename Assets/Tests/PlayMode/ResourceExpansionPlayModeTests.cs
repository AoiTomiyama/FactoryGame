#if UNITY_EDITOR
using System.Collections;
using System.Reflection;
using System.Linq;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

[TestFixture, Category("ResourceExpansion")]
public sealed class ResourceExtractionPlayModeTests : FactoryPlayModeScope
{
    [UnityTest] public IEnumerator NewRawResourcesAreMinedAndTransferredToStorage() => Mine().ToCoroutine();
    private static async UniTask Mine()
    {
        var pool = new GameObject("MiningPool").AddComponent<ResourceItemObjectPoolAdapter>();
        typeof(ResourceItemObjectPoolAdapter).GetField("resourceDatabase", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(pool, AssetDatabase.LoadAssetAtPath<ResourceDefinition>("Assets/Scripts/ScriptableObject/ResourceDB.asset"));
        Time.timeScale = 10;
        foreach (var type in new[] { ResourceTypeDomain.Iron, ResourceTypeDomain.Copper, ResourceTypeDomain.Coal })
        {
            var grid = new GameObject("MiningRoute").AddComponent<GridFieldDatabaseAdapter>();
            T Cell<T>(string name, int z, float angle = 0) where T : CellBaseAdapter => Object.Instantiate(
                AssetDatabase.LoadAssetAtPath<T>("Assets/Prefabs/Field/General/F_" + name + "Cell.prefab"),
                new Vector3(4, 0, z), Quaternion.Euler(0, angle, 0), grid.transform);
            var resource = Cell<ResourceCellAdapter>("Resource" + type, 6);
            var extractor = Cell<ExtractorCellAdapter>("Extractor" + type, 5);
            var exporter = Cell<ExportConveyorCellAdapter>("ExportConveyor", 4, 180);
            var conveyor = Cell<ConveyorCellAdapter>("Conveyor", 3, 180);
            var storage = Cell<StorageCellAdapter>("Storage", 2);
            grid.InitializeCells(10);
            extractor.InitializeSystem(); storage.InitializeSystem(); conveyor.InitializeSystem(); exporter.InitializeSystem();
            var deadline = Time.realtimeSinceStartup + 5;
            while (storage.CurrentLoad < 1 && Time.realtimeSinceStartup < deadline) await UniTask.Yield();
            Assert.That(storage.CurrentLoad, Is.GreaterThan(0), "採取と実搬送: " + type);
            Assert.That(storage.StoredResourceType, Is.EqualTo(type));
            var before = extractor.CurrentLoad;
            resource.gameObject.SetActive(false); await UniTask.Delay(200, ignoreTimeScale: true);
            // 中断後に新しい生産が起きないことを、搬出停止後の在庫で確認する。
            exporter.gameObject.SetActive(false); await UniTask.Delay(200, ignoreTimeScale: true);
            var stopped = extractor.CurrentLoad; await UniTask.Delay(200, ignoreTimeScale: true);
            Assert.That(extractor.CurrentLoad, Is.EqualTo(stopped));
            Object.Destroy(grid.gameObject); await UniTask.Yield(); await UniTask.Yield();
        }
    }
}

[TestFixture, Category("ResourceExpansion")]
public sealed class ResourceExpansionHudPlayModeTests : FactoryPlayModeScope
{
    protected override bool NeedsMainScene => true;
    [UnityTest] public IEnumerator MiningChoicesAndFinalRecipeFitBothPcSizes() => VerifyHud().ToCoroutine();

    [UnityTest] public IEnumerator ReferenceTabsNavigateIngredientsAndKeepIndependentSelection() => Browse().ToCoroutine();

    private static async UniTask Browse()
    {
        var panel = TestScenes.Find<EconomyPanelAdapter>();
        var layout = TestScenes.Find<HudLayoutAdapter>();
        var game = TestScenes.Find<GameInitializerAdapter>();
        var status = TestScenes.Find<CellStatusViewAdapter>();
        var core = TestScenes.Find<SingularityCellAdapter>();
        status.UpdateUIStatusWindow(core);
        var placer = TestScenes.Find<CellPlacerAdapter>();
        void Select(Transform root, ResourceTypeDomain type)
        {
            var row = root.GetComponentsInChildren<RecipeResourceRowAdapter>().Single(value => value.name == "Reference_" + type);
            Assert.That(row.Icon.sprite, Is.EqualTo(layout.Resources.GetResourceByType(type).Icon));
            Assert.That(row.Link.enabled, Is.True);
            row.Link.onClick.Invoke();
        }

        var preparedRecipe = layout.RecipeDetails.GetComponentsInChildren<Text>(true);
        var preparedEncyclopedia = layout.EncyclopediaDetails.GetComponentsInChildren<Text>(true);
        Assert.That(preparedRecipe, Is.Not.Empty);
        Assert.That(preparedEncyclopedia, Is.Not.Empty);
        panel.PageButton(EconomyPanelAdapter.RecipePage).onClick.Invoke();
        await UniTask.DelayFrame(3);
        Assert.That(placer.PlacementEnabled, Is.False);
        Assert.That(panel.RecipeContent.GetComponentsInChildren<RecipeResourceRowAdapter>().Length, Is.EqualTo(8));
        Select(panel.RecipeContent, ResourceTypeDomain.MachineParts);
        Assert.That(panel.RecipeView.CurrentResource, Is.EqualTo(ResourceTypeDomain.MachineParts));
        Assert.That(status.StatusScroll.content, Is.SameAs(layout.RecipeDetails));
        Assert.That(status.StatusContent.gameObject.activeInHierarchy, Is.False);
        Assert.That(status.SelectedCell, Is.SameAs(core));
        Assert.That(panel.RecipeContent.GetComponentsInChildren<RecipeResourceRowAdapter>().Length, Is.EqualTo(8));
        var details = layout.RecipeDetails.GetComponentsInChildren<Text>().Select(text => text.text.TrimEnd(' ', '›'));
        CollectionAssert.AreEqual(new[] { "機械部品 ×1", "鋼材 ×1", "銅線 ×2", "6 秒" }, details);
        Select(layout.RecipeDetails, ResourceTypeDomain.Steel);
        Select(layout.RecipeDetails, ResourceTypeDomain.IronIngot);
        var raw = layout.RecipeDetails.GetComponentsInChildren<RecipeResourceRowAdapter>().Single();
        Assert.That(raw.name, Is.EqualTo("Reference_Iron"));
        Assert.That(raw.Link.enabled, Is.False);

        panel.PageButton(EconomyPanelAdapter.EncyclopediaPage).onClick.Invoke();
        Assert.That(panel.EncyclopediaContent.GetComponentsInChildren<RecipeResourceRowAdapter>().Length,
            Is.EqualTo(layout.Resources.GetAllResources().Length));
        Select(panel.EncyclopediaContent, ResourceTypeDomain.MachineParts);
        var processed = layout.EncyclopediaDetails.GetComponentsInChildren<Text>().Select(text => text.text).ToArray();
        Assert.That(processed[0], Is.EqualTo("機械部品"));
        Assert.That(processed[1], Does.StartWith("売値 "));
        Assert.That(processed, Does.Contain("できあがり 1個"));
        Select(panel.EncyclopediaContent, ResourceTypeDomain.Iron);
        Assert.That(layout.EncyclopediaDetails.GetComponentsInChildren<Text>()[0].text, Is.EqualTo("鉄鉱石"));
        Assert.That(game.Prices.TryGetSaleAmount(ResourceTypeDomain.Iron, 1, out var unit));
        Assert.That(status.StatusScroll.content, Is.SameAs(layout.EncyclopediaDetails));
        var encyclopedia = string.Join("\n", layout.EncyclopediaDetails.GetComponentsInChildren<Text>().Select(text => text.text));
        Assert.That(encyclopedia, Does.Contain($"売値 {unit:N0} / 個").And.Contain("鉄鉱石採取"));
        panel.PageButton(EconomyPanelAdapter.RecipePage).onClick.Invoke();
        Assert.That(panel.RecipeView.CurrentResource, Is.EqualTo(ResourceTypeDomain.IronIngot));
        Select(panel.RecipeContent, ResourceTypeDomain.MachineParts);
        Assert.That(panel.RecipeView.CurrentResource, Is.EqualTo(ResourceTypeDomain.MachineParts));
        status.CloseButton.onClick.Invoke();
        Assert.That(panel.RecipeView.IsDetail, Is.False);
        Assert.That(status.StatusScroll.content, Is.SameAs(status.StatusContent));
        Assert.That(status.SelectedCell, Is.SameAs(core));
        Assert.That(panel.RecipeContent.gameObject.activeInHierarchy, Is.True);
        panel.PageButton(EconomyPanelAdapter.EncyclopediaPage).onClick.Invoke();
        Assert.That(panel.EncyclopediaView.CurrentResource, Is.EqualTo(ResourceTypeDomain.Iron));
        Assert.That(status.StatusScroll.content, Is.SameAs(layout.EncyclopediaDetails));
        panel.PageButton(0).onClick.Invoke();
        Assert.That(layout.EncyclopediaDetails.gameObject.activeInHierarchy, Is.False);
        Assert.That(status.StatusContent.gameObject.activeInHierarchy, Is.True);
        Assert.That(status.SelectedCell, Is.SameAs(core));
        Assert.That(placer.PlacementEnabled, Is.True);
        panel.PageButton(EconomyPanelAdapter.EncyclopediaPage).onClick.Invoke();
        Assert.That(placer.PlacementEnabled, Is.False);
        CollectionAssert.AreEqual(preparedRecipe, layout.RecipeDetails.GetComponentsInChildren<Text>(true));
        CollectionAssert.AreEqual(preparedEncyclopedia, layout.EncyclopediaDetails.GetComponentsInChildren<Text>(true));
    }
    private static async UniTask VerifyHud()
    {
        var panel = Object.FindAnyObjectByType<EconomyPanelAdapter>();
        var game = TestScenes.Find<GameInitializerAdapter>();
        var stock = game.ConstructionStock;
        Assert.That(stock.TryReserveDeposit(ResourceTypeDomain.Plank, 1234567890, out var planks), Is.True);
        Assert.That(planks.TryCommit(), Is.True);
        Assert.That(game.Prices.TryGetMaterialCosts(CellTypeDomain.AdvancedCrafter, 1, out var costs), Is.True);
        var plankCost = costs.Single(c => c.Resource == ResourceTypeDomain.Plank).Amount;
        var ironCost = costs.Single(c => c.Resource == ResourceTypeDomain.IronIngot).Amount;
        var layout = Object.FindAnyObjectByType<HudLayoutAdapter>();
        var canvas = layout.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
        canvas.GetComponent<CanvasScaler>().enabled = false;
        var bar = Object.FindAnyObjectByType<OperationBarAdapter>();
        var barCanvas = bar.GetComponentInParent<Canvas>();
        barCanvas.renderMode = RenderMode.WorldSpace; barCanvas.GetComponent<CanvasScaler>().enabled = false;
        foreach (var size in new[] { new Vector2(1600,900),new Vector2(1366,768) })
        {
            ((RectTransform)canvas.transform).sizeDelta = new Vector2(size.x*720/size.y,720);
            ((RectTransform)barCanvas.transform).sizeDelta = new Vector2(size.x*720/size.y,720);
            panel.ShowPage(0); await UniTask.DelayFrame(5);
            Object.FindAnyObjectByType<CellPlacerAdapter>().SetSelectedCellType(CellTypeDomain.AdvancedCrafter);
            await UniTask.DelayFrame(4); Canvas.ForceUpdateCanvases();
            Assert.That(panel.PlacementText, Does.Contain($"板材 1234567890/{plankCost}")
                .And.Contain($"<color=#FFD269>! 鉄インゴット 0/{ironCost}</color>").And.Not.Contain("! 板材"));
            Assert.That(bar.PlacementInfo.preferredHeight,Is.LessThanOrEqualTo(bar.PlacementInfo.rectTransform.rect.height+1));
            var quoteRect = bar.PlacementInfo.rectTransform;
            var rows = quoteRect.GetComponentsInChildren<Text>().Where(row => row != bar.PlacementInfo).ToArray();
            foreach (var row in rows)
            {
                var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(quoteRect, row.rectTransform);
                Assert.That(bounds.max.x, Is.LessThanOrEqualTo(quoteRect.rect.xMax + 1), row.text);
                Assert.That(bounds.min.y, Is.GreaterThanOrEqualTo(quoteRect.rect.yMin - 1), row.text);
                Assert.That(row.preferredHeight, Is.LessThanOrEqualTo(row.rectTransform.rect.height + 1), row.text);
            }
            var placer = Object.FindAnyObjectByType<CellPlacerAdapter>();
            var empty = GridFieldDatabaseAdapter.Instance.Owners.OfType<EmptyCellAdapter>().First();
            placer.SelectGrid(empty.gameObject);
            placer.PointerBegin();
            rows.Single(row => row.text.Contains("鉄インゴット")).GetComponent<Button>().onClick.Invoke();
            Assert.That(panel.RecipeView.CurrentResource, Is.EqualTo(ResourceTypeDomain.IronIngot));
            Assert.That(placer.PlacementEnabled, Is.False);
            Assert.That(placer.PreviewCount, Is.Zero);
            TestScenes.Find<CellStatusViewAdapter>().CloseButton.onClick.Invoke();
            Assert.That(placer.PlacementEnabled);
            Assert.That(placer.SelectedType, Is.EqualTo(CellTypeDomain.AdvancedCrafter));
            var menu = layout.GetComponentsInChildren<CellSelectButtonUIAdapter>(true).Single(b => b.name == "ExtractorWoodSubMenuButton");
            var choices = layout.GetComponentsInChildren<CellSelectButtonUIAdapter>(true).Where(b => b.name.EndsWith("Choice")).ToArray();
            if (!choices.Any(b => b.gameObject.activeSelf)) menu.GetComponentInChildren<Button>(true).onClick.Invoke();
            await UniTask.DelayFrame(5); Canvas.ForceUpdateCanvases();
            Assert.That(choices.Length,Is.EqualTo(5));
            foreach (var choice in choices)
            {
                Assert.That(choice.gameObject.activeInHierarchy);
                var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(layout.Body.viewport,(RectTransform)choice.transform);
                Assert.That(bounds.min.x,Is.GreaterThanOrEqualTo(layout.Body.viewport.rect.xMin-1));
                Assert.That(bounds.max.x,Is.LessThanOrEqualTo(layout.Body.viewport.rect.xMax+1));
                foreach (var text in choice.GetComponentsInChildren<UnityEngine.UI.Text>())
                    Assert.That(text.preferredHeight,Is.LessThanOrEqualTo(text.rectTransform.rect.height+1),text.text);
            }
            panel.ShowPage(1); await UniTask.DelayFrame(5); Canvas.ForceUpdateCanvases();
            foreach (var text in panel.RecipeContent.GetComponentsInChildren<UnityEngine.UI.Text>())
                Assert.That(text.preferredHeight,Is.LessThanOrEqualTo(text.rectTransform.rect.height+1),text.text);
            var last = panel.RecipeContent.GetComponentsInChildren<RecipeResourceRowAdapter>().Last();
            layout.Body.verticalNormalizedPosition = 0; await UniTask.DelayFrame(4); Canvas.ForceUpdateCanvases();
            var end = RectTransformUtility.CalculateRelativeRectTransformBounds(layout.Body.viewport,(RectTransform)last.transform);
            Assert.That(end.min.y,Is.GreaterThanOrEqualTo(layout.Body.viewport.rect.yMin-1));
            Assert.That(end.max.y,Is.LessThanOrEqualTo(layout.Body.viewport.rect.yMax+1));
        }
    }
}
#endif
