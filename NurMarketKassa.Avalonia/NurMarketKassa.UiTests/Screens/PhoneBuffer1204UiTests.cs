using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.PhoneLink;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04: накопитель сканов с телефона — приём в накопитель вместо чека, окно, перенос в «Приём товара», «Склад → Приёмка», ревизию и чек.
/// Накопитель — во временной папке.</summary>
[Collection("UiScenarios")]
public sealed class PhoneBuffer1204UiTests : IDisposable
{
    private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    private const string Unknown = "9999999999993";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-phonebuf-ui-" + Guid.NewGuid().ToString("N"));
    private readonly List<CatalogProductTileVm> _saved;
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly PhoneScanBuffer _buffer;

    public PhoneBuffer1204UiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        ReceivingDraftStore.DataDirOverride = _dir;
        ReceivingDraftStore.Disabled = false;
        ReceivingDraftStore.ResetForTests();
        _saved = CatalogCacheService.Products.ToList();
        _buffer = new PhoneScanBuffer(Path.Combine(_dir, PhoneScanBuffer.FileName));
        PhoneScanBuffer.OverrideForTests(_buffer);
    }

    public void Dispose()
    {
        PhoneScanBuffer.OverrideForTests(null);
        ReceivingDraftStore.Disabled = true;
        ReceivingDraftStore.DataDirOverride = null;
        ReceivingDraftStore.ResetForTests();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        PosApp.ActiveShiftId = _savedShift;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = _savedShift;
        try { Directory.Delete(_dir, true); } catch (IOException) { /* антивирус */ }
    }

    private static CatalogProductTileVm Tile(string id, string title, string barcode) =>
        new(id, title, "130 сом", false) { Barcode = barcode, Unit = "шт", Quantity = 10, PurchasePrice = 100 };

    private static void SetCatalog()
    {
        UiShot.Settle(10, 30);
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(Tile("pb1204-1", "Вода питьевая негазированная 0,5 л", "4600000120411"));
        CatalogCacheService.Products.Add(Tile("pb1204-2", "Сок яблочный осветлённый 1 л", "4600000120428"));
    }

    private static async Task LoginAsync()
    {
        UiFake.Reset();
        var fake = UiFake.Server;
        fake.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true}}");
        fake.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private void Collect(string code, string name, int count)
    {
        for (var i = 0; i < count; i++)
            _buffer.Add(code, name).Should().BeTrue();
    }

    private static bool WaitFor(Func<bool> condition, int ms = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < until)
            UiShot.Settle(1, 30);
        return condition();
    }

    private static Button Named(Visual root, string name) => root.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible);

    private static object? Call(object target, string method, params object?[] args) =>
        target.GetType().GetMethods(Hidden).Single(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(target, args);

    private static PhoneScanMove Move(object window, string method, IReadOnlyList<PhoneScanItem> items)
    {
        var task = (Task<PhoneScanMove>)Call(window, method, items)!;
        WaitFor(() => task.IsCompleted, 20000).Should().BeTrue(method + " закончился");
        return task.GetAwaiter().GetResult();
    }

    private static List<string> Overlaps(Window window)
    {
        window.UpdateLayout();
        var found = new List<string>(OverlapProbe.Find(window));
        found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, "phone-buffer-1204").Select(v => v.Key + " — " + v.Detail));
        return found;
    }

    [AvaloniaFact]
    public async Task Handler_Collects_Instead_Of_Receipt_While_Collecting()
    {
        var enqueued = new List<string>();
        var handler = new PhoneScanHandler(_ => Task.FromResult(false), // касса не активна — накопителю это не мешает
            (code, _) => Task.FromResult(code == Unknown ? new PhoneScanHandler.LookupResult(PhoneScanHandler.LookupKind.NotFound) : new PhoneScanHandler.LookupResult(PhoneScanHandler.LookupKind.Found, "Вода", code)),
            (code, _) => { enqueued.Add(code); return Task.FromResult(PhoneScanHandler.EnqueueResult.Added); }, buffer: _buffer);
        // тело — как из сети (разобранный JSON); at = 1 — заведомо «старый» скан: в накопитель он всё равно ложится (в чек не идёт)
        Task<PhoneLinkReply> Scan(string code, int seq, bool old = true) => handler.HandleAsync(new PhoneLinkCall { Op = "scan", Phone = "p1",
            Body = (JsonObject)JsonNode.Parse(old ? $"{{\"code\":\"{code}\",\"seq\":{seq},\"at\":1}}" : $"{{\"code\":\"{code}\",\"seq\":{seq}}}")! }, default);

        (await Scan("4600000120411", 1, old: false)).Code.Should().Be(PhoneLinkCodes.TillInactive, "накопитель выключен — всё как раньше");
        (await Scan("4600000120411", 10)).Code.Should().Be(PhoneLinkCodes.Stale, "старый скан в чек не идёт — как раньше");
        _buffer.Total.Should().Be(0);

        _buffer.Collecting = true;
        var added = await Scan("4600000120411", 2);
        added.Ok.Should().BeTrue();
        added.Extra!["buffered"]!.GetValue<bool>().Should().BeTrue();
        (await Scan("4600000120411", 2)).Code.Should().Be(PhoneLinkCodes.Duplicate, "повтор того же seq не считается");
        (await Scan("4600000120411", 3)).Ok.Should().BeTrue();
        (await Scan(Unknown, 4)).Ok.Should().BeTrue("незнакомый код тоже копится");

        _buffer.Items.Select(i => (i.Code, i.Name, i.Count)).Should().Equal((Unknown, "", 1), ("4600000120411", "Вода", 2));
        enqueued.Should().BeEmpty("в чек ничего не ушло");
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Window_Fits(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Collect("4600000120411", "Вода питьевая негазированная 0,5 л в очень длинной упаковке по двенадцать штук", 12);
        Collect(Unknown, "", 1);
        for (var i = 0; i < 8; i++)
            Collect("46000009000" + i, "Товар " + i, 1);
        var moveText = Tr.T("Перенести в приём", "Кабыл алууга которуу", "Transfer to receiving", "Mal kabule aktar", "Qabulga ko'chirish");
        await NewWindowCheck.Check(() => new PhoneScanBufferWindow(_buffer, moveText, _ => Task.FromResult(PhoneScanMove.Nothing("—"))), "phone-buffer", theme, lang, new UiSize(w, h), window =>
        {
            Named(window, "PhoneBufferMove").IsEffectivelyEnabled.Should().BeTrue();
            window.GetVisualDescendants().OfType<Button>().Count(b => Equals(b.Tag, "phone-buffer-remove")).Should().Be(10);
            return Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1366, 768, UiTheme.Touch, AppLanguage.Uzbek)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Purchases_Receiving_Takes_Collected_Scans(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await LoginAsync();
        SetCatalog();
        Collect("4600000120411", "Вода", 3);
        Collect("4600000120428", "Сок", 1);
        Collect(Unknown, "", 2);
        var window = new PurchasesWindow();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[] { ("pb1204-2", "Сок яблочный осветлённый 1 л", "шт", 2.0, (double?)100) }));
            UiShot.Settle(14, 20);
            var state = typeof(PurchasesWindow).GetField("_receive", Hidden)!.GetValue(window)!;
            var lines = (IList<ReceivingLineVm>)state.GetType().GetField("Lines")!.GetValue(state)!;

            var open = Named(window, "ReceivePhoneButton");
            (open.Content as string).Should().Contain("(6)", tag);
            open.BringIntoView();
            UiShot.Settle(4);
            Overlaps(window).Where(p => p.Contains("ReceivePhoneButton")).Should().BeEmpty(tag);
            UiDrive.Click(window, open);
            WaitFor(() => window.OwnedWindows.OfType<PhoneScanBufferWindow>().Any(o => o.IsVisible)).Should().BeTrue("накопитель открылся " + tag);
            var dialog = window.OwnedWindows.OfType<PhoneScanBufferWindow>().First(o => o.IsVisible);
            UiShot.Settle(8);
            UiDrive.Click(dialog, Named(dialog, "PhoneBufferMove"));

            WaitFor(() => _buffer.Items.Count == 1, 20000).Should().BeTrue("знакомые коды перенесены " + tag);
            _buffer.Items.Single().Code.Should().Be(Unknown, "незнакомый остаётся в накопителе");
            lines.Single(l => l.ProductId == "pb1204-1").Quantity.Should().Be(3);
            lines.Single(l => l.ProductId == "pb1204-2").Quantity.Should().Be(3, "строка уже была: +1");
            UiShot.Settle(8);
            WaitFor(() => dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "PhoneBufferMessage" && t.IsVisible)).Should().BeTrue("окно говорит, что осталось");
            dialog.Close();
            UiShot.Settle(8);

            // во время сверки перенос считается сканами, количество накладной не меняется
            Call(window, "ReceiveVerifySet", state, true);
            Collect("4600000120411", "Вода", 2);
            var result = Move(window, "ReceiveTakePhoneScansAsync", _buffer.Items.Reverse().ToList());
            result.Moved.Should().ContainSingle();
            var water = lines.Single(l => l.ProductId == "pb1204-1");
            water.Quantity.Should().Be(3);
            water.ScannedQty.Should().Be(2);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Warehouse_Receiving_And_Stocktake_Take_Collected_Scans(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await LoginAsync();
        SetCatalog();
        Collect("4600000120411", "Вода", 4);
        Collect(Unknown, "", 1);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        var tag = $"{w}x{h}-{theme}-{lang}";
        var syncOverride = typeof(WarehouseWindow).GetProperty("RevisionSyncOverride", Hidden)!;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(10);
            SetCatalog();
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            tabs.SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
            UiShot.Settle(10);
            (Named(window, "ReceivingPhoneButton").Content as string).Should().Contain("(5)", tag);
            Overlaps(window).Where(p => p.Contains("ReceivingPhoneButton")).Should().BeEmpty(tag);

            var received = Move(window, "ReceivingTakePhoneScansAsync", _buffer.Items.Reverse().ToList());
            received.Moved.Should().ContainSingle();
            received.Left.Should().Be(1);
            var vm = (NurMarketKassa.AvaloniaHost.ViewModels.WarehouseViewModel)window.DataContext!;
            vm.ReceivingLines.Single(l => l.ProductId == "pb1204-1").Quantity.Should().Be(4, tag);
            vm.ReceivingLines.Clear();

            syncOverride.SetValue(null, (Func<CancellationToken, Task<CatalogSyncResult>>)(_ => Task.FromResult(new CatalogSyncResult { Success = true })));
            tabs.SelectedItem = UiDrive.Find<TabItem>(window, "RevisionTabItem");
            UiShot.Settle(8);
            Call(window, "RevisionBeginAsync", false);
            var rev = () => (RevisionSession?)typeof(WarehouseWindow).GetField("_rev", Hidden)!.GetValue(window);
            WaitFor(() => rev() is not null, 20000).Should().BeTrue("ревизия начата " + tag);
            UiShot.Settle(10);
            var session = rev()!;
            try
            {
                var phone = Named(window, "RevisionPhoneButton");
                Overlaps(window).Where(p => p.Contains("RevisionPhoneButton")).Should().BeEmpty(tag);
                var box = new Rect(phone.TranslatePoint(default, window) ?? default, phone.Bounds.Size);
                box.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, "кнопка в окне " + tag);

                Collect("4600000120411", "Вода", 2);
                var counted = Move(window, "RevisionTakePhoneScansAsync", _buffer.Items.Reverse().ToList());
                counted.Moved.Should().ContainSingle();
                session.FindById("pb1204-1")!.Fact.Should().Be(6, "4 + 2 скана в накопителе = 6 штук " + tag);
            }
            finally
            {
                session.Discard();
                Call(window, "RevisionDetach");
            }
        }
        finally
        {
            syncOverride.SetValue(null, null);
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-04 (живая проверка): программа владельца переносит накопленное кассой этого компьютера — кнопка «С телефона» в «Приёме товара»,
    /// в окне нет тумблера «копить» (телефоны принимает только касса); пока переносит другая программа, перенос отказан.</summary>
    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Owner_Receiving_Takes_What_The_Till_Collected(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await LoginAsync();
        SetCatalog();
        // касса — другой объект того же файла
        var till = new PhoneScanBuffer(Path.Combine(_dir, PhoneScanBuffer.FileName));
        till.Add("4600000120411", "Вода");
        till.Add("4600000120411", "Вода");
        var wasOwner = AppMode.IsOwner;
        var isOwner = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
        isOwner.SetValue(null, true);
        PurchasesWindow? window = null;
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            window = new PurchasesWindow();
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[] { ("pb1204-2", "Сок яблочный осветлённый 1 л", "шт", 2.0, (double?)100) }));
            UiShot.Settle(14, 20);
            var state = typeof(PurchasesWindow).GetField("_receive", Hidden)!.GetValue(window)!;
            var lines = (IList<ReceivingLineVm>)state.GetType().GetField("Lines")!.GetValue(state)!;
            var open = Named(window, "ReceivePhoneButton");
            (open.Content as string).Should().Contain("(2)", tag);
            open.BringIntoView();
            UiShot.Settle(4);
            UiDrive.Click(window, open);
            WaitFor(() => window.OwnedWindows.OfType<PhoneScanBufferWindow>().Any(o => o.IsVisible)).Should().BeTrue("накопитель открылся у владельца " + tag);
            var dialog = window.OwnedWindows.OfType<PhoneScanBufferWindow>().First(o => o.IsVisible);
            UiShot.Settle(8);
            dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "PhoneBufferCollect").IsVisible.Should().BeFalse("телефоны принимает только касса");
            Overlaps(dialog).Should().BeEmpty(tag);

            using (var busy = till.TryBeginTransfer())
            {
                busy.Should().NotBeNull();
                UiDrive.Click(dialog, Named(dialog, "PhoneBufferMove"));
                UiShot.Settle(10);
                lines.Should().ContainSingle("пока переносит касса, владелец не переносит " + tag);
                till.Total.Should().Be(2);
            }

            UiDrive.Click(dialog, Named(dialog, "PhoneBufferMove"));
            WaitFor(() => till.Total == 0, 20000).Should().BeTrue("перенесено и убрано из накопителя кассы " + tag);
            lines.Single(l => l.ProductId == "pb1204-1").Quantity.Should().Be(2);
            dialog.Close();
            UiShot.Settle(8);
        }
        finally
        {
            window?.Close();
            UiShot.Pump();
            isOwner.SetValue(null, wasOwner);
        }
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Till_Bar_And_Transfer_To_Receipt(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        var shift = PosApp.ActiveShiftId is { Length: > 0 } open ? open : Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = shift;
        UiFake.Reset();
        UiShot.Setup(theme, lang);
        var tag = $"{w}x{h}-{theme}-{lang}";
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (var _ = UiShot.Render(main, new UiSize(w, h))) { }
        main.Activate();
        UiShot.Settle(10, 40);
        using var guard = UiRobot.Guard();
        try
        {
            Call(main, "InitPhoneBufferBar");
            var basket = ((MainWindowViewModel)main.DataContext!).Basket;
            Border Bar() => main.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PhoneBufferBar");
            Bar().IsVisible.Should().BeFalse("накопитель пуст и выключен — вид прежний");

            _buffer.Collecting = true;
            UiShot.Settle(8);
            Bar().IsVisible.Should().BeTrue(tag);
            Named(main, "PhoneBufferBarOff").IsEffectivelyVisible.Should().BeTrue();
            var product = CatalogCacheService.Products.First(p => !p.MustWeigh && !p.HasPieceOption && !string.IsNullOrWhiteSpace(p.Barcode));
            Collect(product.Barcode!, product.Title, 2);
            Collect(Unknown, "", 1);
            UiShot.Settle(8);
            Overlaps(main).Where(p => p.Contains("PhoneBuffer")).Should().BeEmpty(tag);

            var result = (PhoneScanMove)Call(main, "TakePhoneScansToReceipt", _buffer.Items.Reverse().ToList())!;
            result.Moved.Should().ContainSingle();
            result.Left.Should().Be(1);
            WaitFor(() => basket.Lines.Count == 1 && !basket.IsScanQueueHeld, 15000).Should().BeTrue("товар в чеке " + tag);
            UiShot.Settle(20, 40);

            PosApp.ActiveShiftId = null;
            var refused = (PhoneScanMove)Call(main, "TakePhoneScansToReceipt", _buffer.Items.ToList())!;
            refused.Moved.Should().BeEmpty("без смены в чек не переносим");
            refused.Problem.Should().NotBeNullOrEmpty();
            PosApp.ActiveShiftId = shift;
        }
        finally
        {
            _buffer.Collecting = false;
            main.Close();
            UiShot.Pump();
        }
    }
}
