using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Billing;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using SkiaSharp;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-10 (аудит 10.12, «у новых окон — купоны, подписка — эталонов-снимков нет»): эталоны окон «Скидочные купоны» (вкладка «Выдать») и «Подписка» (выбор срока и тарифа) —
/// 3 темы × ru/ky × 1024×640 и 1366×768. Окна в каталог ScreenCatalog не входят: им нужны свои данные (клиент в форме выдачи, заглушка биллинга с фиксированными часами), а каталог
/// создаёт окна без подготовки. Вкладка «Выданные», окно оплаты в сенсорном режиме и «Оплачено» — в ExtraWindow_MatchesBaseline (ниже). Создать эталоны:
/// test-safe.ps1 -Phase ui -UpdateSnapshots -Filter "FullyQualifiedName~NewWindowsSnapshotTests" (только эти файлы).</summary>
public sealed class NewWindowsSnapshotTests
{
    private static readonly UiSize[] Sizes = [UiSize.Small, UiSize.Large];

    public static IEnumerable<object[]> Matrix()
    {
        foreach (var name in new[] { "coupons-issue", "subscription-choose" })
        foreach (var theme in Enum.GetValues<UiTheme>())
        foreach (var lang in UiShot.Languages)
        foreach (var size in Sizes)
            yield return [name, theme, lang, size.ToString()];
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Window_MatchesBaseline(string screen, UiTheme theme, AppLanguage lang, string size)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(theme, lang);
        var uiSize = ScreenCatalog.ParseSize(size)!.Value;
        Window window = screen == "coupons-issue"
            ? CouponsUiFixture.CreateIssueWindow()
            : new SubscriptionWindow(new FixedBilling(), true) { Clock = () => new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.FromHours(6)), AnimationsOn = false };
        try
        {
            if (window is SubscriptionWindow sub)
            {
                sub.Show();
                await sub.LoadAsync();
                UiShot.Settle(8);
            }
            var name = $"{screen}-{UiShot.Slug(theme, lang, uiSize)}";
            var problem = UiShot.Shoot(window, name, uiSize);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ───────────── 2026-12-11 (повторный аудит, дизайн P1/P2): ещё три эталона — по одному файлу на тему × язык × размер, имена новые ─────────────

    public static IEnumerable<object[]> ExtraMatrix()
    {
        foreach (var name in new[] { "checkout-touchmode", "subscription-paid", "coupons-issued" })
        foreach (var theme in Enum.GetValues<UiTheme>())
        foreach (var lang in UiShot.Languages)
        foreach (var size in Sizes)
            yield return [name, theme, lang, size.ToString()];
    }

    /// <summary>«checkout-touchmode» — окно оплаты в сенсорном режиме (класс touch-mode от TouchFit, как на моноблоке/планшете): поверх окна кассы заявленного размера, подогнано под рабочую область (DialogScreenFit);
    /// «subscription-paid» — экран «Оплачено» окна подписки (пауза после оплаты, часы и счёт заданы); «coupons-issued» — вкладка «Выданные» (записи с фиксированными кодами, id и датами: настоящая выдача
    /// даёт случайный код, а «до …» считалось бы от сегодняшнего дня). Эталоны создаёт test-safe.ps1 -Phase ui -UpdateSnapshots -Filter "FullyQualifiedName~ExtraWindow_MatchesBaseline".</summary>
    [AvaloniaTheory]
    [MemberData(nameof(ExtraMatrix))]
    public async Task ExtraWindow_MatchesBaseline(string screen, UiTheme theme, AppLanguage lang, string size)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(theme, lang);
        var uiSize = ScreenCatalog.ParseSize(size)!.Value;
        var name = $"{screen}-{UiShot.Slug(theme, lang, uiSize)}";
        if (screen == "checkout-touchmode")
        {
            await CheckoutTouchModeAsync(name, uiSize);
            return;
        }

        Window window;
        if (screen == "subscription-paid")
            window = new SubscriptionWindow(new PaidBilling(), true) { Clock = () => new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.FromHours(6)), AnimationsOn = false, PaidHold = TimeSpan.FromSeconds(120) };
        else
            window = CreateIssuedFixedWindow();
        try
        {
            if (window is SubscriptionWindow sub)
            {
                sub.Show();
                await sub.LoadAsync();
                await sub.CreateForTestAsync();
                await sub.PollForTestAsync(); // счёт оплачен — «Оплачено», подписка продлена
                UiShot.Settle(8);
                Assert.True(sub.DoneVisible, "экран «Оплачено» не показан");
            }
            var problem = UiShot.Shoot(window, name, uiSize);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Окно оплаты в сенсорном режиме: на малом экране оно ужимается до рабочей области, кнопки подвала целиком в окне, подсказка «Enter» скрыта. Снимок — самого окна (оно меньше экрана).</summary>
    private static async Task CheckoutTouchModeAsync(string name, UiSize size)
    {
        TouchFit.Register();
        TouchFit.ForcedForTests = true; // в Headless нет главного окна кассы малого размера — режим включаем, как он включился бы на моноблоке
        var working = new Size(size.Width, size.Height - 40); // рабочая область: экран за вычетом панели задач
        ModalShell.WorkingAreaForTests = working;
        var owner = new Window { Width = working.Width, Height = working.Height };
        owner.Show();
        UiShot.Pump();
        CheckoutDialog? dialog = null;
        try
        {
            var cartJson = CartJson([("Хлеб «Бородинский» нарезной", 3, 45, 0), ("Стиральный порошок 3 кг", 1, 12500, 0)]);
            var totals = CartTotalsCalculator.Calculate(JsonDocument.Parse(cartJson).RootElement);
            var vm = new CheckoutViewModel(totals, "", "") { IsPrintReceiptEnabled = false };
            dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
            dialog.DockTo(owner);
            dialog.Show(owner);
            UiShot.Settle(8, 40);
            typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit")!
                .GetMethod("OnWindowOpened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [dialog]);
            UiShot.Settle(10, 40);
            TouchFit.Walk(dialog);
            // Фокус снимаем: с фокусом в поле «Получено» то есть, то нет рамка, выделение суммы и каретка (зависит от порядка тестов) — снимок расходился на 0,4–0,5 %.
            // 2026-12-28: цвет рамки поля ввода переходит плавно (BrushTransition 0,55 с, AppControlStyles), а в Headless переход идёт по кадрам и к снимку не всегда успевает:
            // рамка выходила то темнее, то светлее (0,4–0,75 % расхождения только в полном прогоне). Переходы у рамок выключаем — снимается конечный вид.
            foreach (var frame in dialog.GetVisualDescendants().OfType<Border>().Where(x => x.Name == "PART_BorderElement"))
                frame.Transitions = null;
            dialog.FocusManager?.ClearFocus();
            dialog.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "CashReceivedBox")?.ClearSelection();
            UiShot.Settle(6, 40);

            Assert.True(dialog.Classes.Contains("touch-mode"), $"{name}: окно оплаты без класса touch-mode");
            Assert.True(dialog.Bounds.Height <= working.Height + 1 && dialog.Bounds.Width <= working.Width + 1, $"{name}: окно больше рабочей области: {dialog.Bounds.Width}×{dialog.Bounds.Height}");
            foreach (var b in dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && (b.Classes.Contains("foot-pay") || b.Classes.Contains("foot-cancel"))))
            {
                var r = new Rect(b.Bounds.Size).TransformToAABB(b.TransformToVisual(dialog)!.Value);
                Assert.True(r.Bottom <= dialog.Bounds.Height + 0.5 && r.Right <= dialog.Bounds.Width + 0.5 && r.Top >= -0.5 && r.Left >= -0.5, $"{name}: кнопка подвала за краем окна: {r}");
                Assert.True(r.Height >= 59.5, $"{name}: кнопка подвала ниже 60: {r.Height}");
            }
            // 2026-12-24 (аудит кассы №13, Д-7): подпись плитки «Безналичные» (ky «Накталай эмес») в одну строку, как «Наличные» — не переносится и не обрезается.
            static double NeedWidth(TextBlock t) => new Avalonia.Media.FormattedText(t.Text ?? "", System.Globalization.CultureInfo.CurrentCulture, Avalonia.Media.FlowDirection.LeftToRight,
                new Avalonia.Media.Typeface(t.FontFamily, t.FontStyle, t.FontWeight), t.FontSize, null).Width;
            TextBlock TileLabel(string option) => dialog.GetVisualDescendants().OfType<RadioButton>().First(r => r.Name == option)
                .GetVisualDescendants().OfType<TextBlock>().First(t => Grid.GetRow(t) == 1);
            var cashLabel = TileLabel("PayCashOption");
            var transferLabel = TileLabel("PayTransferOption");
            Assert.True(Math.Abs(transferLabel.Bounds.Height - cashLabel.Bounds.Height) < 1,
                $"{name}: «{transferLabel.Text}» в две строки: высота {transferLabel.Bounds.Height:0.#} против {cashLabel.Bounds.Height:0.#}, ширина {transferLabel.Bounds.Width:0.#} (нужно {NeedWidth(transferLabel):0.#}), кегль {transferLabel.FontSize}");
            Assert.False(transferLabel.TextLayout.TextLines.Any(l => l.HasCollapsed), $"{name}: «{transferLabel.Text}» обрезана");
            var pay = dialog.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("foot-pay"));
            Assert.DoesNotContain(pay.GetVisualDescendants().OfType<Border>(), x => x.Classes.Contains("key-badge") && x.IsEffectivelyVisible); // «Enter» на сенсоре не нужен
            var problem = UiShot.Shoot(dialog, name);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            TouchFit.ResetForTests();
            try { dialog?.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Вкладка «Выданные» с тремя записями: действует (именной), заблокирован, почти израсходован — коды, id и даты зафиксированы (срок далеко впереди, чтобы статус не менялся со временем).</summary>
    private static Window CreateIssuedFixedWindow()
    {
        var prefs = UserPreferences.Instance;
        var old = prefs.CouponsJson;
        var created = new DateTimeOffset(2036, 1, 10, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long Days(int d) => created + (long)TimeSpan.FromDays(d).TotalMilliseconds;
        var list = new List<CouponRecord>
        {
            new() { Id = "a1b2c3d4e5f6", Hash = "00", Last2 = "7K", Kind = CouponRegistry.KindPercent, Value = 10, MaxUses = 7, MinReceipt = 500, CreatedAt = created, ExpiresAt = Days(30),
                    ClientId = "c-ui", ClientName = "Айгуль Темирова", ClientPhone = "+996700111222", VisitStatus = "regular" },
            new() { Id = "b1b2c3d4e5f6", Hash = "01", Last2 = "Q4", Kind = CouponRegistry.KindSum, Value = 150, MaxUses = 12, CreatedAt = created, BlockedAt = created + 1000 },
            new() { Id = "c1b2c3d4e5f6", Hash = "02", Last2 = "XA", Kind = CouponRegistry.KindPercent, Value = 5, MaxUses = 24, CreatedAt = created, ExpiresAt = Days(90) },
        };
        prefs.CouponsJson = CouponRegistry.Serialize(list);
        var window = new CouponsWindow();
        window.Closed += (_, _) => prefs.CouponsJson = old;
        window.ShowTabForTests(issued: true);
        return window;
    }

    /// <summary>Заглушка биллинга для экрана «Оплачено»: счёт создаётся с QR, а при опросе приходит оплаченным с датой продления.</summary>
    private sealed class PaidBilling : IBillingApi
    {
        private static readonly string Qr = MakeQr();
        private const string Stamp = "2026-11-20T12:00:00+06:00";

        private static string MakeQr()
        {
            using var bmp = new SKBitmap(64, 64);
            bmp.Erase(SKColors.Black);
            using var image = SKImage.FromBitmap(bmp);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return Convert.ToBase64String(data.ToArray());
        }

        private static BillingInvoice Invoice(string status, bool paid) =>
            BillingParser.ParseInvoice(JsonDocument.Parse("{\"invoice_id\":\"inv-1\",\"status\":\"" + status + "\",\"test_mode\":true,\"plan\":\"standard\",\"plan_name\":\"Стандарт\",\"months\":3"
                + ",\"subtotal\":\"10800.00\",\"discount\":\"0.00\",\"bank_fee\":\"30.00\",\"amount\":\"10830.00\","
                + "\"lines\":[{\"title\":\"Подписка NurCRM, 3 мес.\",\"amount\":\"10800.00\"},{\"title\":\"Комиссия банка — 30 сом\",\"amount\":\"30.00\"}],"
                + (paid ? "\"valid_until\":\"2027-03-19\"," : "\"qr_image\":\"" + Qr + "\",\"qr_link\":\"https://qr.example/pay/abc\",")
                + "\"expires_at\":\"2026-11-20T12:20:00+06:00\",\"created_at\":\"" + Stamp + "\"}").RootElement.Clone());

        public Task<BillingConfig> GetConfigAsync(CancellationToken ct = default) =>
            Task.FromResult(BillingParser.ParseConfig(JsonDocument.Parse("{\"available\":true,\"mode\":\"live\",\"bank_fee\":\"30.00\",\"months\":[1,3,6,12],\"current_plan\":\"standard\",\"valid_until\":\"2027-03-19\","
                + "\"plans\":[{\"code\":\"start\",\"price_month\":\"1300.00\"},{\"code\":\"standard\",\"price_month\":\"3600.00\"}],\"qr_ttl_seconds\":1200}").RootElement.Clone()));

        public Task<BillingInvoice> CreateInvoiceAsync(int months, string? planCode, string idempotencyKey, CancellationToken ct = default) => Task.FromResult(Invoice("pending", false));

        public Task<BillingInvoice> GetInvoiceAsync(string invoiceId, CancellationToken ct = default) => Task.FromResult(Invoice("paid", true));

        public Task<IReadOnlyList<BillingInvoice>> ListInvoicesAsync(string? status = null, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BillingInvoice>>([]);

        public Task<BillingInvoice?> CancelInvoiceAsync(string invoiceId, CancellationToken ct = default) => Task.FromResult<BillingInvoice?>(null);

        public Task<BillingInvoice?> TestPayAsync(string invoiceId, string result, CancellationToken ct = default) => Task.FromResult<BillingInvoice?>(null);
    }

    /// <summary>Заглушка биллинга: два тарифа, сроки 1/3/6/12 со скидками, счетов нет (сервер не нужен).</summary>
    private sealed class FixedBilling : IBillingApi
    {
        public Task<BillingConfig> GetConfigAsync(CancellationToken ct = default) =>
            Task.FromResult(BillingParser.ParseConfig(JsonDocument.Parse("{\"available\":true,\"mode\":\"test\",\"bank_fee\":\"30.00\",\"months\":[1,3,6,12],\"current_plan\":\"standard\",\"valid_until\":\"2026-12-19\","
                + "\"plans\":[{\"code\":\"start\",\"price_month\":\"1300.00\",\"prices\":{\"1\":\"1300.00\",\"3\":\"3705.00\",\"6\":\"7020.00\",\"12\":\"12480.00\"}},{\"code\":\"standard\",\"price_month\":\"3600.00\",\"prices\":{\"1\":\"3600.00\",\"3\":\"10260.00\",\"6\":\"19440.00\",\"12\":\"34560.00\"}}],"
                + "\"period_discounts\":{\"3\":5,\"6\":10,\"12\":20},\"gift_months\":{\"12\":1},\"qr_ttl_seconds\":1200}").RootElement.Clone()));

        public Task<BillingInvoice> CreateInvoiceAsync(int months, string? planCode, string idempotencyKey, CancellationToken ct = default) => throw new HttpRequestException("нет связи");

        public Task<BillingInvoice> GetInvoiceAsync(string invoiceId, CancellationToken ct = default) => throw new HttpRequestException("нет связи");

        public Task<IReadOnlyList<BillingInvoice>> ListInvoicesAsync(string? status = null, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BillingInvoice>>([]);

        public Task<BillingInvoice?> CancelInvoiceAsync(string invoiceId, CancellationToken ct = default) => Task.FromResult<BillingInvoice?>(null);

        public Task<BillingInvoice?> TestPayAsync(string invoiceId, string result, CancellationToken ct = default) => Task.FromResult<BillingInvoice?>(null);
    }
}
