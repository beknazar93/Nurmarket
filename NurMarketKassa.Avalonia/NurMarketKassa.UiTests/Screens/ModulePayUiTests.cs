using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Billing;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-13 (ответ Умара 13.12: оплата платного модуля по ELQR): окно оплаты модуля (SubscriptionWindow в режиме модуля) на заглушке IBillingApi и «Оплатить и подключить» в Маркетплейсе
/// на заглушках окна/сервера. Проверяется: расчёт сервера (сумма, строки, «действует до», notice) до QR, «Показать QR» → счёт → опрос → «Оплачено, модуль подключён» и обновление модулей,
/// один ключ на попытку, живой неоплаченный счёт показывается снова, счета модулей не в истории подписки, кассир, запасной путь через поддержку (старый сервер, оплата не подключена, нет права),
/// ответы 409 понятными словами, нет связи — «Повторить», размер на ru и ky, светлая и тёмная тема. Настоящий сервер и настоящие счета не используются.</summary>
[Collection("UiScenarios")]
public sealed class ModulePayUiTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 20, 0, 0, TimeSpan.FromHours(6));
    private const string NoticeText = "Деньги не возвращаются. Модуль можно отключить в любой момент — он работает до конца оплаченного срока.";

    private sealed class FakeModuleBilling : IBillingApi
    {
        public BillingConfig Config = Cfg();
        public Exception? ConfigError;
        public Exception? PreviewError;
        public Exception? CreateError;
        public int FailCreates;
        public int PreviewCalls;
        public int Created;
        public List<string> Keys { get; } = [];
        public List<string> Cancels { get; } = [];
        public Queue<BillingInvoice> Polls { get; } = new();
        public int PollCount;
        public IReadOnlyList<BillingInvoice> History = [];
        public BillingModulePreview Preview = BillingParser.ParseModulePreview(JsonDocument.Parse(PreviewJson).RootElement.Clone());

        public Task<BillingConfig> GetConfigAsync(CancellationToken ct = default) =>
            ConfigError is not null ? Task.FromException<BillingConfig>(ConfigError) : Task.FromResult(Config);

        public Task<BillingModulePreview> PreviewModulesAsync(IReadOnlyList<string> modules, CancellationToken ct = default)
        {
            PreviewCalls++;
            return PreviewError is not null ? Task.FromException<BillingModulePreview>(PreviewError) : Task.FromResult(Preview);
        }

        public Task<BillingInvoice> CreateModulesInvoiceAsync(IReadOnlyList<string> modules, string idempotencyKey, CancellationToken ct = default)
        {
            Keys.Add(idempotencyKey);
            if (FailCreates-- > 0)
                throw new HttpRequestException("обрыв связи");
            if (CreateError is not null)
                throw CreateError;
            Created++;
            return Task.FromResult(ModInvoice("pending", Qr));
        }

        public Task<BillingInvoice> CreateInvoiceAsync(int months, string? planCode, string idempotencyKey, CancellationToken ct = default) => throw new InvalidOperationException("подписку здесь не создают");

        public Task<BillingInvoice> GetInvoiceAsync(string invoiceId, CancellationToken ct = default)
        {
            PollCount++;
            if (Polls.Count > 0)
                return Task.FromResult(Polls.Dequeue());
            return Task.FromResult(History.FirstOrDefault(i => i.InvoiceId == invoiceId) ?? ModInvoice("pending", null));
        }

        public Task<IReadOnlyList<BillingInvoice>> ListInvoicesAsync(string? status = null, CancellationToken ct = default) => Task.FromResult(History);

        public Task<BillingInvoice?> CancelInvoiceAsync(string invoiceId, CancellationToken ct = default)
        {
            Cancels.Add(invoiceId);
            return Task.FromResult<BillingInvoice?>(ModInvoice("cancelled", null));
        }

        public Task<BillingInvoice?> TestPayAsync(string invoiceId, string result, CancellationToken ct = default) => Task.FromResult<BillingInvoice?>(null);
    }

    private const string PreviewJson = """
        {"days":16,"until":"2026-12-29","subtotal":"53.00","bank_fee":"30.00","amount":"83.00",
         "lines":[{"title":"Модуль «Купоны», 16 дн.","amount":"53.00"},{"title":"Комиссия банка — 30 сом","amount":"30.00"}],
         "notice":"Деньги не возвращаются. Модуль можно отключить в любой момент — он работает до конца оплаченного срока."}
        """;

    private static readonly string Qr = MakeQr();

    private static string MakeQr()
    {
        using var bmp = new SKBitmap(64, 64);
        bmp.Erase(SKColors.Black);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return Convert.ToBase64String(data.ToArray());
    }

    private static BillingConfig Cfg(string mode = "live", bool available = true) =>
        BillingParser.ParseConfig(JsonDocument.Parse("{\"available\":" + (available ? "true" : "false") + ",\"mode\":\"" + mode + "\",\"bank_fee\":\"30.00\",\"months\":[1,3,6,12],\"current_plan\":\"start\",\"valid_until\":\"2026-12-29\","
            + "\"plans\":[{\"code\":\"start\",\"price_month\":\"1300.00\"}],\"qr_ttl_seconds\":1200}").RootElement.Clone());

    private static BillingInvoice ModInvoice(string status, string? qr, string id = "inv-m1", string kind = "modules", string module = "coupons", string? expires = null) =>
        BillingParser.ParseInvoice(JsonDocument.Parse("{\"invoice_id\":\"" + id + "\",\"kind\":\"" + kind + "\",\"modules\":[\"" + module + "\"],\"status\":\"" + status + "\",\"test_mode\":false,\"amount\":\"83.00\",\"subtotal\":\"53.00\",\"bank_fee\":\"30.00\","
            + "\"lines\":[{\"title\":\"Модуль «Купоны», 16 дн.\",\"amount\":\"53.00\"},{\"title\":\"Комиссия банка — 30 сом\",\"amount\":\"30.00\"}],"
            + (qr is null ? "" : "\"qr_image\":\"" + qr + "\",\"qr_link\":\"https://qr.example/pay/abc\",")
            + "\"notice\":\"" + NoticeText + "\",\"expires_at\":\"" + (expires ?? Now.AddMinutes(20).ToString("O")) + "\",\"created_at\":\"" + Now.ToString("O") + "\"}").RootElement.Clone());

    private static BillingInvoice SubInvoice(string status, int months) =>
        BillingParser.ParseInvoice(JsonDocument.Parse("{\"invoice_id\":\"sub-1\",\"status\":\"" + status + "\",\"months\":" + months + ",\"amount\":\"3630.00\",\"qr_image\":\"" + Qr + "\",\"qr_link\":\"https://qr.example/pay/sub\",\"created_at\":\"" + Now.ToString("O") + "\",\"expires_at\":\"" + Now.AddMinutes(20).ToString("O") + "\"}").RootElement.Clone());

    private static string Norm(string text) => text.Replace((char)0x00A0, ' ').Replace((char)0x202F, ' ');

    private static ApiException Api(int status, string code) => new("x", status, JsonDocument.Parse("{\"code\":\"" + code + "\"}").RootElement.Clone());

    private static SubscriptionWindow Make(FakeModuleBilling api, bool canManage = true, Action<string>? afterPaid = null)
    {
        var window = new SubscriptionWindow(api, canManage, new ModulePayRequest(new[] { "coupons" }, "Купоны"))
        {
            Clock = () => Now,
            AnimationsOn = false,
            PaidHold = TimeSpan.FromMilliseconds(60),
            AfterPaid = () => { afterPaid?.Invoke("paid"); return Task.CompletedTask; },
        };
        return window;
    }

    private static async Task Open(SubscriptionWindow window)
    {
        window.Show();
        await window.LoadAsync();
        await window.PreviewTaskForTest;
    }

    private static async Task WithTimeout(Task task, int seconds = 10)
    {
        var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        done.Should().BeSameAs(task, "последовательность должна закончиться");
        await task;
    }

    // ── Окно оплаты модуля ─────────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task HappyPath_Preview_ShowQr_Invoice_Poll_Paid_ModuleConnected_AndModulesRefreshed()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling();
        var refreshed = 0;
        var window = Make(api, afterPaid: _ => refreshed++);
        try
        {
            await Open(window);
            window.IsModuleMode.Should().BeTrue();
            window.IsModulePreview.Should().BeTrue("сначала расчёт, QR ещё нет");
            window.HasQr.Should().BeFalse();
            api.Created.Should().Be(0, "счёт создаётся только по «Показать QR»");
            window.Title.Should().Be("Оплата модуля");
            UiDrive.AllText(window).Should().Contain("Модуль: Купоны");
            window.ModuleLineTexts.Select(l => l.Title).Should().Equal("Модуль «Купоны», 16 дн.", "Комиссия банка — 30 сом");
            Norm(window.ModuleAmountText).Should().Contain("83");
            window.ModuleUntilText.Should().Contain("29.12.2026").And.Contain("16");
            window.ModuleNoticeText.Should().Be(NoticeText, "текст сервера показан до оплаты как есть");
            window.PayButtonText.Should().Be("Показать QR");
            window.UntilText.Should().Contain("29.12.2026");

            await window.CreateForTestAsync();
            window.IsPayPage.Should().BeTrue();
            window.HasQr.Should().BeTrue();
            window.LineTexts.Select(l => l.Title).Should().Equal("Модуль «Купоны», 16 дн.", "Комиссия банка — 30 сом");
            Norm(window.AmountText).Should().Contain("83");
            window.StatusText.Should().Contain("Ожидаем оплату");
            window.TimerText.Should().Contain("20:00");
            api.Keys.Should().HaveCount(1);

            api.Polls.Enqueue(ModInvoice("processing", null));
            await window.PollForTestAsync();
            window.StatusText.Should().Contain("Обрабатывается");

            api.Polls.Enqueue(ModInvoice("paid", null));
            await window.PollForTestAsync();
            window.StatusText.Should().Contain("Оплачено ✓").And.Contain("Модуль «Купоны» подключён");
            window.StatusText.Should().NotContain("Подписка продлена");
            window.HasQr.Should().BeFalse();
            refreshed.Should().Be(1, "список модулей перечитан один раз");
            window.DoneUntilText.Should().Be("Модуль «Купоны» подключён");

            await WithTimeout(window.PaidSequenceForTest);
            window.DoneTitleText.Should().Be("Оплачено");
            window.ModuleOutcome.Should().Be(ModulePayOutcome.Paid);
            window.IsVisible.Should().BeFalse("после «Оплачено» окно закрывается");
            api.Cancels.Should().BeEmpty("оплаченный счёт не отменяется");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task SameKey_OnRepeatAndAfterConnectionLoss_NewKeyOnlyForNewQr()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling { FailCreates = 1 };
        var window = Make(api);
        try
        {
            await Open(window);
            await window.CreateForTestAsync();
            window.IsPayPage.Should().BeFalse("связи не было — счёт не показан");
            window.ErrorText.Should().NotBeNull().And.Contain("ещё раз").And.Contain("Показать QR");
            await window.CreateForTestAsync();
            api.Keys.Should().HaveCount(2);
            api.Keys.Distinct().Should().HaveCount(1, "повтор после обрыва связи — тот же ключ");
            api.Created.Should().Be(1);
            window.IsPayPage.Should().BeTrue();

            api.Polls.Enqueue(ModInvoice("expired", null));
            await window.PollForTestAsync();
            window.OverlayButtonText.Should().Be("Новый QR");
            await window.NewQrForTestAsync();
            await window.PreviewTaskForTest;
            window.IsModulePreview.Should().BeTrue("после «Новый QR» — свежий расчёт, notice виден снова");
            api.PreviewCalls.Should().Be(2);
            await window.CreateForTestAsync();
            api.Keys.Distinct().Should().HaveCount(2, "новый QR — новый ключ");
            api.Created.Should().Be(2);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task LiveUnpaidInvoice_IsShownAgain_NotASecondOne_AndSubscriptionOrOtherModuleOrExpiredAreIgnored()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling { History = [SubInvoice("pending", 1), ModInvoice("pending", Qr, "inv-other", module: "repair"), ModInvoice("pending", Qr, "inv-old", expires: Now.AddMinutes(-5).ToString("O")), ModInvoice("pending", Qr, "inv-live")] };
        var window = Make(api);
        try
        {
            await Open(window);
            window.IsPayPage.Should().BeTrue("прежний неоплаченный счёт показан сразу");
            window.InvoiceId.Should().Be("inv-live");
            window.HasQr.Should().BeTrue();
            window.InvoiceNoticeText.Should().Be(NoticeText, "notice виден и на экране счёта");
            api.Created.Should().Be(0);
            api.PreviewCalls.Should().Be(0);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var none = new FakeModuleBilling { History = [SubInvoice("pending", 1), ModInvoice("paid", null, "inv-paid")] };
        var second = Make(none);
        try
        {
            await Open(second);
            second.IsModulePreview.Should().BeTrue("живого счёта этого модуля нет — обычный расчёт");
            none.PreviewCalls.Should().Be(1);
        }
        finally
        {
            second.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ClosingWindowWithUnpaidInvoice_DoesNotCancelIt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling();
        var window = Make(api);
        await Open(window);
        await window.CreateForTestAsync();
        window.Close();
        UiShot.Pump();
        await Task.Delay(200);
        api.Cancels.Should().BeEmpty("клиент мог уже заплатить, а подтверждение банка ещё в пути"); // 2026-12-13
        window.ModuleOutcome.Should().Be(ModulePayOutcome.None);
    }

    [AvaloniaFact]
    public async Task SubscriptionWindow_HistoryDoesNotShow_ModuleInvoices_AsRenewals()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling { History = [ModInvoice("paid", null, "inv-m9"), SubInvoice("paid", 3)] };
        var window = new SubscriptionWindow(api, true) { Clock = () => Now, AnimationsOn = false };
        try
        {
            window.Show();
            await window.LoadAsync();
            UiShot.Settle(4);
            window.IsChoosePage.Should().BeTrue();
            window.HistoryRows.Should().Be(1, "счёт модуля — не продление подписки");
            UiDrive.AllText(window).Should().Contain("3 мес.").And.NotContain("Модуль «Купоны»");
            api.PreviewCalls.Should().Be(0);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_CannotPay_SeesOwnerHint_AndNothingIsRequested()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling();
        var window = Make(api, canManage: false);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.PreviewTaskForTest;
            window.PayEnabled.Should().BeFalse();
            UiDrive.AllText(window).Should().Contain("Оплату модуля выполняет владелец или администратор");
            await window.CreateForTestAsync();
            api.Created.Should().Be(0);
            api.PreviewCalls.Should().Be(0);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Fallback_OldServerOrPaymentNotConnected_ClosesWithFallbackOutcome()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var api in new[]
                 {
                     new FakeModuleBilling { PreviewError = new ApiException("x", 404, JsonDocument.Parse("{\"detail\":\"Not found\"}").RootElement.Clone()) },
                     new FakeModuleBilling { PreviewError = new ApiException("x", 400, JsonDocument.Parse("{\"detail\":\"kind\"}").RootElement.Clone()) },
                     new FakeModuleBilling { Config = Cfg(available: false) },
                     new FakeModuleBilling { ConfigError = Api(409, "billing_unavailable") },
                 })
        {
            var window = Make(api);
            await Open(window);
            window.ModuleOutcome.Should().Be(ModulePayOutcome.Fallback);
            window.IsVisible.Should().BeFalse("окно закрылось — Маркетплейс идёт прежним путём");
            api.Created.Should().Be(0);
        }
    }

    [AvaloniaFact]
    public async Task Conflict409_AtPreview_GivesPlainWordsAndTheRightNextStep()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);

        var inactive = new FakeModuleBilling { PreviewError = Api(409, "subscription_inactive") };
        var w1 = Make(inactive);
        try
        {
            await Open(w1);
            w1.ErrorText.Should().Contain("Сначала оплатите подписку");
            w1.PayButtonText.Should().Be("Оплатить подписку");
            await w1.CreateForTestAsync();
            w1.ModuleOutcome.Should().Be(ModulePayOutcome.SubscriptionNeeded);
            w1.IsVisible.Should().BeFalse();
        }
        finally { w1.Close(); }

        foreach (var (code, outcome) in new[] { ("module_already_active", ModulePayOutcome.AlreadyActive), ("module_no_payment", ModulePayOutcome.NoPaymentNeeded) })
        {
            var w = Make(new FakeModuleBilling { PreviewError = Api(409, code) });
            await Open(w);
            w.ModuleOutcome.Should().Be(outcome);
            w.IsVisible.Should().BeFalse();
        }

        var unknown = new FakeModuleBilling { PreviewError = Api(409, "module_unknown") };
        var w3 = Make(unknown);
        try
        {
            await Open(w3);
            w3.ErrorText.Should().Contain("не знает такого модуля").And.NotContain("module_unknown");
            w3.PayButtonText.Should().BeEmpty("платить нечем — только «Закрыть»");
            w3.ModuleOutcome.Should().Be(ModulePayOutcome.None);
        }
        finally { w3.Close(); }
    }

    [AvaloniaFact]
    public async Task Conflict409_AtInvoiceCreation_AlsoHandled()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling { CreateError = Api(409, "module_already_active") };
        var window = Make(api);
        await Open(window);
        await window.CreateForTestAsync();
        window.ModuleOutcome.Should().Be(ModulePayOutcome.AlreadyActive);
        window.IsVisible.Should().BeFalse();
        api.Created.Should().Be(0);
    }

    [AvaloniaFact]
    public async Task NoConnection_AtPreview_ShowsMessageAndRetryWorks()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeModuleBilling { PreviewError = new HttpRequestException("нет сети") };
        var window = Make(api);
        try
        {
            await Open(window);
            window.IsModulePreview.Should().BeFalse();
            window.ErrorText.Should().NotBeNullOrWhiteSpace();
            window.PayButtonText.Should().Be("Повторить");
            api.PreviewError = null;
            await window.CreateForTestAsync(); // «Повторить»
            await window.PreviewTaskForTest;
            window.IsModulePreview.Should().BeTrue();
            window.PayButtonText.Should().Be("Показать QR");
            window.ErrorText.Should().BeNull();
            api.Created.Should().Be(0);
            window.ModuleOutcome.Should().Be(ModulePayOutcome.None);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> LayoutCases() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz }.SelectMany(l => new[] { UiTheme.Light, UiTheme.Dark }.Select(t => new object[] { l, t }));

    /// <summary>Окно помещается в 1024×640 на ru и ky, в светлой и тёмной теме, на расчёте и на экране счёта; поля и надписи не вылезают за край. Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\module-pay-*.png.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(LayoutCases))]
    public async Task Window_FitsIn1024x640_OnPreviewAndInvoice(AppLanguage lang, UiTheme theme)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var api = new FakeModuleBilling();
        var window = Make(api);
        try
        {
            await Open(window);
            window.IsModulePreview.Should().BeTrue();
            Fits(window, "расчёт", lang, theme);
            await window.CreateForTestAsync();
            window.IsPayPage.Should().BeTrue();
            Fits(window, "счёт", lang, theme);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static void Fits(SubscriptionWindow window, string state, AppLanguage lang, UiTheme theme)
    {
        UiShot.Settle(3);
        window.Bounds.Height.Should().BeLessOrEqualTo(640, $"{state}: окно по высоте помещается в 1024×640");
        window.Bounds.Width.Should().BeLessOrEqualTo(1024);
        foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)))
        {
            var topLeft = text.TranslatePoint(new Point(0, 0), window);
            topLeft.Should().NotBeNull();
            (topLeft!.Value.X + text.Bounds.Width).Should().BeLessOrEqualTo(window.Bounds.Width + 1, $"{state}: «{text.Text}» не выходит за правый край");
            (topLeft.Value.Y + text.Bounds.Height).Should().BeLessOrEqualTo(window.Bounds.Height + 1, $"{state}: «{text.Text}» не выходит за нижний край");
        }
        try
        {
            using var bmp = UiShot.Render(window);
            using var image = SKImage.FromBitmap(bmp);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"module-pay-{(state == "расчёт" ? "preview" : "invoice")}-{UiShot.Slug(theme, lang)}.png"), data.ToArray());
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // снимок — только для глаз
        }
    }

    // ── Маркетплейс: «Оплатить и подключить» ─────────────────────────────────────────

    private const string FuncPayJson = """{"plan":"start","legacy_days":60,"items":[{"id":"stock_pro","monthly":300,"price_start":300,"free_on_plan":false,"payment_required":true,"enabled":false,"source":"off","until":null,"permissions":[]}]}""";
    private const string FuncPlainJson = """{"plan":"start","legacy_days":60,"items":[{"id":"stock_pro","monthly":300,"price_start":300,"free_on_plan":false,"enabled":false,"source":"off","until":null,"permissions":[]}]}""";

    private sealed class Stand : IDisposable
    {
        public readonly FakeNurCrmServer Server = new();
        private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
        private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
        private readonly Func<NurMarketApiClient?>? _apiProvider = CompanyModules.ApiProvider;
        private readonly Func<Window?, string, string, string, Task<bool>> _confirm = MarketplaceView.ModuleConfirm;
        private readonly Action<Window?, string, string, PosAlertKind> _alert = MarketplaceView.AddonRequestAlert;
        private readonly Action<Window?, string, string> _payAlert = MarketplaceView.PaymentRequiredAlert;
        private readonly Func<bool> _available = MarketplaceView.ModulePayAvailable;
        private readonly Func<Window?, ModulePayRequest, Task<ModulePayOutcome>> _runner = MarketplaceView.ModulePayRunner;
        private readonly Action<Window?> _openSub = MarketplaceView.OpenSubscriptionWindow;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "modpay-ui-" + Guid.NewGuid().ToString("N")[..8]);
        public readonly List<string> Alerts = [];
        public readonly List<ModulePayRequest> Requests = [];
        public int Confirms;
        public int SubscriptionOpened;
        public NurMarketApiClient Api = null!;

        public async Task InitAsync(string funcJson, ModulePayOutcome outcome, bool available = true)
        {
            Directory.CreateDirectory(_dir);
            CompanyModules.DirOverride = _dir;
            CompanyModules.ResetForTests();
            FuncModules.Reset();
            UserPreferences.Instance.LastDataAccountKey = "c:ui-module-pay";
            Owner();
            Server.StubLogin();
            Api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = Server.Url });
            await Api.LoginAsync("owner@test.kg", "12345678");
            CompanyModules.ApiProvider = () => Api;
            Server.Json("GET", "/api/users/func-modules/", 200, funcJson);
            Server.Json("GET", "/api/users/company/modules/", 200, """{"profile":"grocery","modules":[],"items":[],"version":"1"}""");
            FuncModules.SetForTests(FuncModulesSnapshot.Parse(JsonDocument.Parse(funcJson).RootElement.Clone()));
            MarketplaceView.ModulePayAvailable = () => available;
            MarketplaceView.ModulePayRunner = (_, request) => { Requests.Add(request); return Task.FromResult(outcome); };
            MarketplaceView.OpenSubscriptionWindow = _ => SubscriptionOpened++;
            MarketplaceView.AddonRequestAlert = (_, title, text, _) => Alerts.Add(title + "|" + text);
            MarketplaceView.PaymentRequiredAlert = (_, title, text) => Alerts.Add(title + "|" + text);
            MarketplaceView.ModuleConfirm = (_, _, _, _) => { Confirms++; return Task.FromResult(true); };
        }

        public static void Owner() { var u = JsonDocument.Parse("""{"id":"u1","role":"owner"}""").RootElement.Clone(); EmployeeAccessGate.CurrentUserProvider = () => u; }

        public static void Cashier() { var u = JsonDocument.Parse("""{"id":"u2","role":"cashier"}""").RootElement.Clone(); EmployeeAccessGate.CurrentUserProvider = () => u; }

        public int Hits(string method, string path) => Server.Server.LogEntries.Count(e => e.RequestMessage.Method == method && e.RequestMessage.Path == path);

        public void Dispose()
        {
            MarketplaceView.ModuleConfirm = _confirm;
            MarketplaceView.AddonRequestAlert = _alert;
            MarketplaceView.PaymentRequiredAlert = _payAlert;
            MarketplaceView.ModulePayAvailable = _available;
            MarketplaceView.ModulePayRunner = _runner;
            MarketplaceView.OpenSubscriptionWindow = _openSub;
            CompanyModules.ApiProvider = _apiProvider;
            CompanyModules.ResetForTests();
            CompanyModules.DirOverride = null;
            FuncModules.Reset();
            EmployeeAccessGate.CurrentUserProvider = _user;
            UserPreferences.Instance.LastDataAccountKey = _account;
            Server.Dispose();
            try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
        }
    }

    public ModulePayUiTests() => TestHost.Ensure();

    public void Dispose() { }

    [AvaloniaFact]
    public async Task Marketplace_PayAndConnect_OpensOnlinePayment_NoSupportConfirm_AndRefreshesModulesAfterPaid()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using var s = new Stand();
        await s.InitAsync(FuncPayJson, ModulePayOutcome.Paid);

        await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");

        s.Requests.Should().ContainSingle().Which.Should().BeEquivalentTo(new ModulePayRequest(new[] { "stock_pro" }, "Склад Pro"));
        s.Confirms.Should().Be(0, "текст «оплата через поддержку» здесь не показывается");
        s.Alerts.Should().BeEmpty();
        s.Hits("PUT", "/api/users/company/modules/").Should().Be(0, "включает сервер после оплаты, касса сама ничего не включает");
        s.Hits("GET", "/api/users/func-modules/").Should().BeGreaterThan(0, "после оплаты список модулей перечитан");
        s.Hits("GET", "/api/users/company/modules/").Should().BeGreaterThan(0);
    }

    [AvaloniaFact]
    public async Task Marketplace_FallbackOutcome_GoesTheOldWay_ThroughSupport()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using var s = new Stand();
        await s.InitAsync(FuncPayJson, ModulePayOutcome.Fallback);
        s.Server.Json("PUT", "/api/users/company/modules/", 402, """{"code":"payment_required","amount":"100.00","currency":"KGS","modules":["stock_pro"]}""");

        await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");

        s.Requests.Should().HaveCount(1);
        s.Confirms.Should().Be(1, "старое подтверждение «Оплатить и подключить»");
        s.Hits("PUT", "/api/users/company/modules/").Should().Be(1);
        s.Alerts.Should().ContainSingle().Which.Should().Contain("Как оплатить").And.Contain("поддерж");
    }

    [AvaloniaFact]
    public async Task Marketplace_OnlinePaymentUnavailable_Or_Cashier_NeverOpensTheWindow()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using (var s = new Stand())
        {
            await s.InitAsync(FuncPayJson, ModulePayOutcome.Paid, available: false);
            s.Server.Json("PUT", "/api/users/company/modules/", 402, """{"code":"payment_required","amount":"100.00","modules":["stock_pro"]}""");
            await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
            s.Requests.Should().BeEmpty("нет признака billing_elqr / не владелец — окна оплаты нет");
            s.Confirms.Should().Be(1);
            s.Alerts.Should().ContainSingle().Which.Should().Contain("поддерж");
        }

        using (var s = new Stand())
        {
            await s.InitAsync(FuncPayJson, ModulePayOutcome.Paid);
            Stand.Cashier();
            await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
            s.Requests.Should().BeEmpty("кассир, как раньше, видит «Обратитесь к владельцу»");
            s.Confirms.Should().Be(0);
            s.Alerts.Should().ContainSingle().Which.Should().Contain("владелец");
            s.Hits("PUT", "/api/users/company/modules/").Should().Be(0);
        }
    }

    [AvaloniaFact]
    public async Task Marketplace_SubscriptionNeeded_OpensSubscriptionWindow_AlreadyActive_RefreshesAndTells_NoPaymentNeeded_ConnectsPlainly()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using (var s = new Stand())
        {
            await s.InitAsync(FuncPayJson, ModulePayOutcome.SubscriptionNeeded);
            await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
            s.SubscriptionOpened.Should().Be(1);
            s.Alerts.Should().BeEmpty();
            s.Confirms.Should().Be(0);
        }

        using (var s = new Stand())
        {
            await s.InitAsync(FuncPayJson, ModulePayOutcome.AlreadyActive);
            await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
            s.Alerts.Should().ContainSingle().Which.Should().Contain("уже подключён");
            s.Hits("GET", "/api/users/func-modules/").Should().BeGreaterThan(0);
        }

        using (var s = new Stand())
        {
            await s.InitAsync(FuncPayJson, ModulePayOutcome.NoPaymentNeeded);
            s.Server.Json("PUT", "/api/users/company/modules/", 200, """{"profile":"grocery","modules":["stock_pro"],"items":[{"id":"stock_pro","enabled":true,"source":"added"}],"version":"2"}""");
            await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
            s.Hits("PUT", "/api/users/company/modules/").Should().Be(1, "«Стандарт»: подключается обычным запросом");
            s.Alerts.Should().BeEmpty();
        }
    }

    [AvaloniaFact]
    public async Task Marketplace_402WithPay_AfterPlainEnable_LeadsToOnlinePayment_402WithoutPay_StaysSupport()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using (var s = new Stand())
        {
            await s.InitAsync(FuncPlainJson, ModulePayOutcome.Paid);
            s.Server.Json("PUT", "/api/users/company/modules/", 402, """{"code":"payment_required","amount":"83.00","currency":"KGS","modules":["stock_pro"],"pay":{"amount":"83.00","days":16,"notice":"Деньги не возвращаются"}}""");
            await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
            s.Hits("PUT", "/api/users/company/modules/").Should().Be(1);
            s.Requests.Should().ContainSingle();
            s.Alerts.Should().BeEmpty("окно «после оплаты через поддержку» не показано — сервер умеет QR");
        }

        using (var s = new Stand())
        {
            await s.InitAsync(FuncPlainJson, ModulePayOutcome.Paid);
            s.Server.Json("PUT", "/api/users/company/modules/", 402, """{"code":"payment_required","amount":"100.00","currency":"KGS","modules":["stock_pro"]}""");
            await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
            s.Requests.Should().BeEmpty("нет поля pay — старый сервер");
            s.Alerts.Should().ContainSingle().Which.Should().Contain("Как оплатить");
        }
    }

    [AvaloniaFact]
    public async Task Disconnect_PaidModule_WarnsMoneyIsNotReturned_AndShowsPaidUntilDateWhenServerGaveIt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        const string json = """{"plan":"start","legacy_days":60,"items":[{"id":"stock_pro","monthly":300,"price_start":300,"free_on_plan":false,"enabled":true,"source":"added","until":"2027-01-10","permissions":[]}]}""";

        async Task<string?> ConfirmTextFor(string body)
        {
            using var s = new Stand();
            await s.InitAsync(body, ModulePayOutcome.None);
            string? text = null;
            MarketplaceView.ModuleConfirm = (_, _, t, _) => { text = t; return Task.FromResult(false); };
            await new MarketplaceView().DisconnectFuncModuleAsync("stock_pro");
            return text;
        }

        var withDate = await ConfirmTextFor(json);
        withDate.Should().NotBeNull();
        withDate.Should().Contain("не возвращаются").And.Contain("до конца оплаченного срока").And.Contain("10.01.2027");

        var noDate = await ConfirmTextFor(json.Replace("\"until\":\"2027-01-10\"", "\"until\":null"));
        noDate.Should().Contain("не возвращаются").And.NotContain("2027", "дату показываем, только если сервер её прислал");

        var free = await ConfirmTextFor(json.Replace("\"free_on_plan\":false", "\"free_on_plan\":true"));
        free.Should().NotBeNull().And.NotContain("не возвращаются", "входит в тариф — денег нет");
    }
}
