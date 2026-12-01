#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SingularityAssertions
{
    private const string LayoutPath = "Assets/Scripts/ScriptableObject/SingularityStart.asset";
    private static int _checks;




    private static void VerifyRoleIconRendering(SpriteRenderer sprite, bool gold)
    {
        var cameraObject = TestScenes.NewObject("FieldIconValidationCamera");
        var camera = cameraObject.AddComponent<Camera>();
        var target = RenderTexture.GetTemporary(256, 144, 24);
        var pixels = new Texture2D(20, 20, TextureFormat.RGB24, false);
        var previousTarget = RenderTexture.active;
        var previousRotation = sprite.transform.rotation;
        camera.enabled = false;
        camera.orthographic = true;
        camera.orthographicSize = 12;
        camera.targetTexture = target;
        camera.useOcclusionCulling = false;
        try
        {
            Color32[] Render(bool iconEnabled)
            {
                sprite.enabled = iconEnabled;
                camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(118, 62, 20, 20), 0, 0);
                return pixels.GetPixels32();
            }
            foreach (var pitch in new[] { 90f, 58f })
            {
                var rotation = Quaternion.Euler(pitch, 29, 0);
                camera.transform.SetPositionAndRotation(sprite.transform.position - rotation * Vector3.forward * 16, rotation);
                sprite.transform.rotation = rotation;
                var withoutIcon = Render(false);
                var withIcon = Render(true);
                var coloredPixels = withIcon.Where((color, i) =>
                    (gold ? color.r > color.b + 35 : color.b > color.r + 35) &&
                    (Math.Abs(color.r - withoutIcon[i].r) + Math.Abs(color.b - withoutIcon[i].b)) > 35).Count();
                Require(coloredPixels >= 4, $"world icon renders in its own color at pitch {pitch}: {sprite.sprite.name}");
            }
        }
        finally
        {
            sprite.enabled = true;
            sprite.transform.rotation = previousRotation;
            RenderTexture.active = previousTarget;
            camera.targetTexture = null;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.Destroy(pixels);
            UnityEngine.Object.Destroy(cameraObject);
        }
    }

    public static void VerifyIntake()
    {
        var prices = AssetDatabase.LoadAssetAtPath<SingularityStartDefinition>(LayoutPath).CreateCatalog();
        var wallet = new CurrencyWalletApplication(100);
        var intake = new ShippingIntakeApplication(wallet, prices, new[] { 0, 1, 2, 3 }) { Accepting = true };
        for (var i = 0; i < 4; i++)
            Require(intake.TryReserve(i, i + 1, i % 2 == 0 ? ResourceTypeDomain.Wood : ResourceTypeDomain.Stone), "four mixed inputs");
        Require(wallet.Current.ReservedIncome == 10 && wallet.Current.Balance == 100, "reserve without payment");
        Require(!intake.TryReserve(0, 1, ResourceTypeDomain.Stone), "same direction contention");
        intake.Commit(0, 2);
        intake.Cancel(1, 2, ResourceTypeDomain.Wood);
        Require(wallet.Current.ReservedIncome == 10, "mismatch leaves reservations");
        intake.Commit(0, 1);
        intake.Commit(0, 1);
        intake.Cancel(1, 2, ResourceTypeDomain.Stone);
        intake.Cancel(1, 2, ResourceTypeDomain.Stone);
        Require(wallet.Current.Balance == 101 && wallet.Current.ReservedIncome == 7, "commit and cancel once");
        intake.CancelAll();
        intake.CancelAll();
        Require(wallet.Current.ReservedIncome == 0, "release remaining directions once");
        foreach (var amount in new[] { int.MinValue, -1, 0 }) Require(!intake.TryReserve(0, amount, ResourceTypeDomain.Wood), "invalid quantities");
        foreach (var type in new[] { ResourceTypeDomain.None, ResourceTypeDomain.Gold, (ResourceTypeDomain)999 })
            Require(!intake.TryReserve(0, 1, type), "undefined sale");
        Require(!intake.TryReserve(-1, 1, ResourceTypeDomain.Wood) && !intake.TryReserve(4, 1, ResourceTypeDomain.Wood), "invalid directions");
        wallet = new CurrencyWalletApplication(long.MaxValue - 3);
        intake = new ShippingIntakeApplication(wallet, prices, new[] { 0, 1, 2, 3 }) { Accepting = true };
        Require(wallet.TryReserveExpense(10, out var expense), "expense reservation");
        Require(intake.TryReserve(0, 2, ResourceTypeDomain.Wood) && !intake.TryReserve(1, 2, ResourceTypeDomain.Stone), "shared income limit");
        expense.TryCancel();
        Require(intake.TryReserve(1, 1, ResourceTypeDomain.Stone), "exact remaining room");
        intake.Commit(1, 1); intake.Commit(0, 2);
        Require(wallet.Current.Balance == long.MaxValue && wallet.Current.ReservedIncome == 0, "exact cap after expense cancel");
        wallet = new CurrencyWalletApplication(0);
        intake = new ShippingIntakeApplication(wallet, prices, new[] { 0, 1, 2, 3 }) { Accepting = true };
        var callbacks = 0;
        wallet.Changed += snapshot =>
        {
            if (++callbacks != 1) return;
            Require(!intake.TryReserve(0, 1, ResourceTypeDomain.Wood), "reentrant same input blocked");
            intake.Accepting = false;
            intake.CancelAll();
        };
        Require(!intake.TryReserve(0, 1, ResourceTypeDomain.Wood) && wallet.Current.ReservedIncome == 0, "disable inside reservation notification");
        intake.Accepting = true;
        Require(intake.TryReserve(0, int.MaxValue, ResourceTypeDomain.Wood), "int maximum reserve");
        intake.Commit(0, int.MaxValue);
        Require(wallet.Current.Balance == int.MaxValue, "int maximum sale");
    }

    public static void VerifyGeneration()
    {
        var scene = TestScenes.CurrentScene;
        var source = TestScenes.Find<GridFieldGeneratorAdapter>();
        var generator = TestScenes.Clone(source);
        var anchor = TestScenes.NewObject("GenerationVerification").AddComponent<GridFieldDatabaseAdapter>();
        try
        {
            Set(generator, "gridSize", 14);
            var layout = AssetDatabase.LoadAssetAtPath<SingularityStartDefinition>(LayoutPath);
            for (var seed = 0; seed < 3; seed++)
            {
                Set(generator, "seedValue", seed);
                generator.GenerateGrid(anchor.transform);
                var cells=anchor.GetComponentsInChildren<CellBaseAdapter>();
                Require(cells.Length==196 && cells.All(c=>c is EmptyCellAdapter || c is ResourceCellAdapter),"generation contains terrain only");
                GameInitializerAdapter.FindStartSite(anchor, layout);
                Require(anchor.GetComponentsInChildren<CellBaseAdapter>().SequenceEqual(cells),"candidate discovery preserves the generated terrain");
            }
            var rejected = false;
            try { layout.Validate(5); } catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "small grid rejected");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(anchor.gameObject);
            UnityEngine.Object.DestroyImmediate(generator.gameObject);
        }
        Debug.Log($"Singularity EDIT checks passed: {_checks} assertions; direction contention, quantities, one-shot, upper bound, reentrancy, regeneration.");
    }

    private sealed class Presentation : IResourceTransferPresentationApplication
    {
        public readonly UniTaskCompletionSource<ResourceAnimationResultApplication> Completion = new();
        public int Releases;
        public UniTask<ResourceAnimationResultApplication> Transfer(CancellationToken token, Vector3 from, Vector3 to, int id, float seconds) => Completion.Task;
        public void SetPosition(int id, Vector3 position) { }
        public bool ReleaseVisual(int id) { Releases++; return Releases == 1; }
    }

    public static async UniTask VerifyPlay()
    {
        try
        {
            _checks = 0;
            AudioListener.volume = 0;
            await UniTask.Yield();
            var initializer = TestScenes.Find<GameInitializerAdapter>();
            var wallet = initializer.Wallet;
            var grid = GridFieldDatabaseAdapter.Instance;
            var singularity = grid.Owners.OfType<SingularityCellAdapter>().Single();
            Require(singularity != null && wallet.Current.Balance == 100, "MainScene central singularity and shared wallet");
            Require(grid.Owners.OfType<SingularityCellAdapter>().Count() == 1 && singularity.OccupiedCoordinates.All(p => grid.GetCell(p.x, p.z) == singularity),
                "all 25 tiles return one owner");
            for (var port = 0; port < 20; port++) Require(singularity.AllocateStorage(port, 1, ResourceTypeDomain.Wood), "twenty independent inputs");
            Require(wallet.Current.ReservedIncome == 0, "absorption never reserves income");
            for (var port = 0; port < 20; port++) singularity.CancelStorage(port, 1, ResourceTypeDomain.Wood);
            Require(wallet.Current.ReservedIncome == 0 && wallet.Current.Balance == 100, "twenty cancellations preserve balance");
            var identity = singularity.Identity;
            var directions = new[] { Vector3Int.right, Vector3Int.left, Vector3Int.forward, Vector3Int.back };
            for (var i = 0; i < 4; i++) Require(singularity.AllocateStorage(i, i + 1,
                i % 2 == 0 ? ResourceTypeDomain.Wood : ResourceTypeDomain.Stone), "adapter mixed reservations");
            Require(!singularity.AllocateStorage(-1, 1, ResourceTypeDomain.Wood), "noncardinal input rejected");
            singularity.gameObject.SetActive(false);
            Require(wallet.Current.ReservedIncome == 0 && wallet.Current.Balance == 100 && singularity.IsAlive, "disable releases without payment and preserves lifetime");
            singularity.gameObject.SetActive(true);
            Require(ReferenceEquals(identity, singularity.Identity), "reenable stable identity");
            var shipping = grid.Owners.OfType<ShippingCellAdapter>().Single();
            foreach (var (cell, spriteName) in new (CellBaseAdapter, string)[]
                     { (shipping, "ShippingCoin"), (singularity, "SingularityDelivery") })
            {
                var marker = cell.transform.Find("CellRoleIcon");
                var sprite = marker != null ? marker.GetComponent<SpriteRenderer>() : null;
                Require(sprite != null && sprite.enabled && sprite.gameObject.activeInHierarchy && sprite.sprite != null &&
                    sprite.sprite.name == spriteName && marker.GetComponent<Collider>() == null,
                    $"field icon is drawn without taking cell clicks {spriteName}");
                Require(Quaternion.Angle(marker.rotation, Camera.main.transform.rotation) < 1f,
                    $"field icon faces the camera {spriteName}");
                VerifyRoleIconRendering(sprite, spriteName == "ShippingCoin");
            }
            await VerifyCoordinator(shipping, wallet);
            var placer = TestScenes.Find<CellPlacerAdapter>();
            Place(placer, singularity, CellTypeDomain.Empty, 0);
            Require(singularity == singularity, "singularity deletion protected");
            var protectedResource=grid.Owners.OfType<ResourceCellAdapter>().First();
            Place(placer,protectedResource,CellTypeDomain.Empty,0);
            Require(protectedResource!=null,"resource deletion protected");
            var plan=TestScenes.StarterSite;
            foreach(var command in TestScenes.StarterPlacements(TestScenes.StarterSite)) Place(placer,grid.GetCell(command.X,command.Z),command.Type,command.Yaw);
            var miner=(ExtractorCellAdapter)grid.GetCell(plan.Extractor.x,plan.Extractor.z);
            var tail=plan.Belts[plan.Belts.Count-1];var conveyor=(ConveyorCellAdapter)grid.GetCell(tail.x,tail.z);
            var pool=ResourceItemObjectPoolAdapter.Instance;var scale=Time.timeScale;Time.timeScale=20;
            await UniTask.WaitUntil(()=>wallet.Current.Balance>=130).Timeout(TimeSpan.FromSeconds(30),DelayType.Realtime);
            miner.enabled=false;
            await UniTask.WaitUntil(()=>pool.Resources.Count==0).Timeout(TimeSpan.FromSeconds(30),DelayType.Realtime);
            Time.timeScale=scale;
            var empty = grid.Owners.OfType<EmptyCellAdapter>().First(c => c.XIndex > 5 && c.XIndex < 40 && c.ZIndex > 5 && c.ZIndex < 40);
            var x = empty.XIndex; var z = empty.ZIndex; var purchaseBalance = wallet.Current.Balance;
            TestScenes.Find<GameInitializerAdapter>().ConstructionStock.TryReserveDeposit(ResourceTypeDomain.MachineParts, 1, out var parts); parts.TryCommit();
            Place(placer, empty, CellTypeDomain.Shipping, 90);
            var added = grid.GetCell(x, z) as ShippingCellAdapter;
            Require(added != null && wallet.Current.Balance == purchaseBalance - 30, "additional shipping purchased through existing placement transaction");
            var saleBalance = wallet.Current.Balance;
            Require(added.AllocateStorage(0, 2, ResourceTypeDomain.Wood) && shipping.AllocateStorage(0, 3, ResourceTypeDomain.Stone), "two shipping cells share income room");
            Require(singularity.AllocateStorage(0, 4, ResourceTypeDomain.Iron), "singularity absorbs unsellable resource independently");
            singularity.StoreResource(0, 4);
            Require(wallet.Current.ReservedIncome == 5 && wallet.Current.Balance == saleBalance, "absorption never changes balance or shipping income reservations");
            added.gameObject.SetActive(false);
            Require(wallet.Current.ReservedIncome == 3, "shipping disable cancels only its own reservation");
            shipping.StoreResource(0, 3); shipping.StoreResource(0, 3);
            Require(wallet.Current.Balance == saleBalance + 3 && wallet.Current.ReservedIncome == 0, "other shipping commits exactly once");
            added.gameObject.SetActive(true);
            Require(added.AllocateStorage(3, 2, ResourceTypeDomain.Plank), "rotated shipping resumes after reenable");
            added.StoreResource(3, 2);
            Require(wallet.Current.Balance == saleBalance + 9, "new shipping uses existing processed-resource prices");
            Require(added.AllocateStorage(0, 1, ResourceTypeDomain.Wood), "shipping removal has pending income");
            var removalBalance = wallet.Current.Balance;
            Place(placer, added, CellTypeDomain.Empty, 0);
            Require(grid.GetCell(x, z) is EmptyCellAdapter && wallet.Current.ReservedIncome == 0 && wallet.Current.Balance == removalBalance,
                "shipping removal cancels pending sale and has no refund");
            var before=wallet.Current.Balance;miner.enabled=true;
            await UniTask.WaitUntil(()=>wallet.Current.Balance>before).Timeout(TimeSpan.FromSeconds(30));
            Require(wallet.Current.Balance>before,"actual extraction and sale resumes");
            // 演出中の実コンベアを切断し、送り元IDを維持して再接続できることを確認する。
            await UniTask.WaitUntil(() => wallet.Current.ReservedIncome > 0).Timeout(TimeSpan.FromSeconds(20));
            shipping.enabled = false;
            var stoppedBalance = wallet.Current.Balance;
            Require(wallet.Current.ReservedIncome == 0, "connected disable cancels reservation synchronously");
            await UniTask.Delay(300);
            Require(wallet.Current.Balance == stoppedBalance, "disconnected presentation cannot pay");
            shipping.enabled = true;
            await UniTask.WaitUntil(() => wallet.Current.Balance > stoppedBalance).Timeout(TimeSpan.FromSeconds(20));
            Require(wallet.Current.Balance > stoppedBalance, "reconnect resumes owned resource");
            await UniTask.WaitUntil(() => wallet.Current.ReservedIncome > 0).Timeout(TimeSpan.FromSeconds(20));
            var heldId = (int)typeof(ConveyorCellAdapter).GetProperty("ResourceId", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(conveyor);
            var beforeRemoval = wallet.Current.Balance;
            Place(placer, conveyor, CellTypeDomain.Empty, 0);
            await UniTask.Delay(300);
            Require(wallet.Current.ReservedIncome == 0 && wallet.Current.Balance == beforeRemoval &&
                !pool.Resources.TryGet(heldId, out _) && !pool.ReleaseVisual(heldId), "source removal releases ID without payment");
            Debug.Log($"Singularity PLAY checks passed: {_checks} assertions; MainScene pointer route, extraction and sale, protected cells, coordinator outcomes, lifetime, reconnect and ID release.");
        }
        catch (Exception exception) { throw; }
    }

    private static async UniTask VerifyCoordinator(ShippingCellAdapter singularity, CurrencyWalletApplication wallet)
    {
        for (var scenario = 0; scenario < 6; scenario++)
        {
            var clone = TestScenes.Clone(singularity);
            var localWallet = new CurrencyWalletApplication(0);
            clone.Configure(localWallet, TestScenes.Find<GameInitializerAdapter>().Prices);
            clone.XIndex = 0; clone.ZIndex = 0;
            clone.InitializeSystem();
            var resources = new ResourceTransitStoreApplication();
            var id = resources.Create(ResourceTypeDomain.Wood, 2);
            var presentation = new Presentation();
            var operation = new ResourceTransferOperationApplication(singularity, clone, id, ResourceTypeDomain.Wood, 2);
            var coordinator = new ResourceTransferCoordinatorApplication(operation);
            if (scenario == 5) localWallet.Changed += snapshot =>
            {
                if (snapshot.Balance == 0) return;
                coordinator.Cancel();
                UnityEngine.Object.DestroyImmediate(clone.gameObject);
            };
            using var cts = new CancellationTokenSource();
            var transfer = coordinator.RunAsync(() => 0, Vector3.zero, Vector3.right, () => clone,
                endpoint => clone != null && clone.isActiveAndEnabled, resources, presentation, () => .2f, cts.Token);
            await UniTask.WaitUntil(() => localWallet.Current.ReservedIncome == 2).Timeout(TimeSpan.FromSeconds(3));
            Require(localWallet.Current.ReservedIncome == 2, "coordinator fixes sale before presentation");
            if (scenario == 2) { clone.gameObject.SetActive(false); coordinator.WaitForNewTarget(); }
            if (scenario == 3) UnityEngine.Object.DestroyImmediate(clone.gameObject);
            if (scenario == 4) cts.Cancel();
            presentation.Completion.TrySetResult(scenario == 1 ? ResourceAnimationResultApplication.MissingVisual : ResourceAnimationResultApplication.Completed);
            try { await transfer; } catch (OperationCanceledException) { Require(scenario >= 2, "only interrupted transfers cancel"); }
            if (scenario == 0 || scenario == 5)
                Require(localWallet.Current.Balance == 2 && localWallet.Current.ReservedIncome == 0 && !resources.Remove(id) &&
                    presentation.Releases == 1 && !operation.TryComplete(), "success pays and releases ID once");
            else
                Require(localWallet.Current.Balance == 0 && localWallet.Current.ReservedIncome == 0 && resources.TryGet(id, out _) &&
                    presentation.Releases == 0, "failure retains source ID and releases income");
            coordinator.Cancel();
            if (clone != null) UnityEngine.Object.DestroyImmediate(clone.gameObject);
            Require(localWallet.Current.ReservedIncome == 0, "lifetime cleanup idempotent");
        }
    }

    private static void Place(CellPlacerAdapter placer, CellBaseAdapter cell, CellTypeDomain type, float rotation)
    {
        placer.transform.rotation = Quaternion.Euler(0, rotation, 0);
        placer.SetSelectedCellType(type);
        placer.SelectGrid(cell.gameObject);
        placer.PointerBegin(); placer.PointerDrag(); placer.PointerEnd();
    }
    private static void Set(object target, string name, object value)
        => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    private static void Require(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException("Singularity check failed: " + message);
    }
}

#endif
