using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Billing;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-19 (оплата подписки через ELQR): окно «Подписка» в Avalonia.Headless на заглушке IBillingApi (сервер не нужен). Проверяется: выбор срока и тарифа, счёт со строками сервера, QR и таймер,
/// опрос статуса до «Оплачено ✓», «Время оплаты вышло» и «Создать новый счёт», ошибка банка 502 (можно повторить новым счётом), обрыв связи (тот же Idempotency-Key, повторное нажатие не плодит счета),
/// «нет прав у кассира», «оплата не подключена», учебная оплата только в test, текст не обрезан на 1024×600 и 1366×768 (ru, ky, uz). Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\subscription-*.png.</summary>
[Collection("UiScenarios")]
public sealed class SubscriptionWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 20, 0, 0, TimeSpan.FromHours(6));

    private sealed class FakeBillingApi : IBillingApi
    {
        public BillingConfig Config = Cfg();
        public Exception? ConfigError;
        public Exception? CreateError;
        public int FailCreates;                       // сколько первых созданий падает обрывом связи
        public List<string> Keys { get; } = [];
        public int Created;
        public List<int> CreatedMonths { get; } = [];
        public Queue<BillingInvoice> Polls { get; } = new();
        public bool PollFails;
        public int PollCount;
        public List<string> TestPays { get; } = [];
        public List<string> Cancels { get; } = [];
        public string Qr = MakeQr();
        public BillingInvoice? NextInvoice;
        public IReadOnlyList<BillingInvoice> History = [];

        public Task<BillingConfig> GetConfigAsync(CancellationToken ct = default) =>
            ConfigError is not null ? Task.FromException<BillingConfig>(ConfigError) : Task.FromResult(Config);

        public Task<BillingInvoice> CreateInvoiceAsync(int months, string? planCode, string idempotencyKey, CancellationToken ct = default)
        {
            CreatedMonths.Add(months);
            Keys.Add(idempotencyKey);
            if (FailCreates-- > 0)
                throw new HttpRequestException("обрыв связи");
            if (CreateError is not null)
                throw CreateError;
            Created++;
            return Task.FromResult(NextInvoice ?? Invoice("pending", months, Qr));
        }

        public Task<BillingInvoice> GetInvoiceAsync(string invoiceId, CancellationToken ct = default)
        {
            PollCount++;
            if (PollFails)
                throw new HttpRequestException("нет сети");
            return Task.FromResult(Polls.Count > 0 ? Polls.Dequeue() : Invoice("pending", 3, null));
        }

        public Task<IReadOnlyList<BillingInvoice>> ListInvoicesAsync(string? status = null, CancellationToken ct = default) => Task.FromResult(History);

        public Task<BillingInvoice?> CancelInvoiceAsync(string invoiceId, CancellationToken ct = default)
        {
            Cancels.Add(invoiceId);
            return Task.FromResult<BillingInvoice?>(Invoice("cancelled", 3, null));
        }

        public Task<BillingInvoice?> TestPayAsync(string invoiceId, string result, CancellationToken ct = default)
        {
            TestPays.Add(result);
            Polls.Enqueue(Invoice(result == "success" ? "paid" : result == "processing" ? "processing" : result, 3, null, paidUntil: "2027-01-19"));
            return Task.FromResult<BillingInvoice?>(null);
        }
    }

    private static string MakeQr()
    {
        using var bmp = new SKBitmap(64, 64);
        bmp.Erase(SKColors.Black);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return Convert.ToBase64String(data.ToArray());
    }

    private static BillingConfig Cfg(string mode = "test", bool available = true, string? until = "2026-12-19", bool terms = false) =>
        BillingParser.ParseConfig(JsonDocument.Parse("{\"available\":" + (available ? "true" : "false") + ",\"mode\":\"" + mode + "\",\"bank_fee\":\"30.00\",\"months\":[1,3,6,12],\"current_plan\":\"standard\","
            + (until is null ? "" : "\"valid_until\":\"" + until + "\",")
            + (terms ? "\"plans\":[{\"code\":\"start\",\"price_month\":\"1300.00\",\"prices\":{\"1\":\"1300.00\",\"3\":\"3705.00\",\"6\":\"7020.00\",\"12\":\"12480.00\"}},{\"code\":\"standard\",\"price_month\":\"3600.00\",\"prices\":{\"1\":\"3600.00\",\"3\":\"10260.00\",\"6\":\"19440.00\",\"12\":\"34560.00\"}}],\"period_discounts\":{\"3\":5,\"6\":10,\"12\":20},\"gift_months\":{\"12\":1},\"year_paid_months\":9.6,\"periods\":[\"month\",\"year\"],"
                : "\"plans\":[{\"code\":\"start\",\"price_month\":\"1300.00\"},{\"code\":\"standard\",\"price_month\":\"3600.00\"}],")
            + "\"qr_ttl_seconds\":1200}").RootElement.Clone());

    private static BillingInvoice Invoice(string status, int months, string? qr, string? paidUntil = null) =>
        BillingParser.ParseInvoice(JsonDocument.Parse("{\"invoice_id\":\"inv-1\",\"status\":\"" + status + "\",\"test_mode\":true,\"plan\":\"standard\",\"plan_name\":\"Стандарт\",\"months\":" + months
            + ",\"subtotal\":\"10800.00\",\"discount\":\"0.00\",\"bank_fee\":\"30.00\",\"amount\":\"10830.00\","
            + "\"lines\":[{\"title\":\"Подписка NurCRM, 3 мес.\",\"amount\":\"10800.00\"},{\"title\":\"Комиссия банка — 30 сом\",\"amount\":\"30.00\"}],"
            + (qr is null ? "" : "\"qr_image\":\"" + qr + "\",\"qr_link\":\"https://qr.example/pay/abc\",")
            + "\"expires_at\":\"" + Now.AddMinutes(20).ToString("O") + "\","
            + (paidUntil is null ? "" : "\"valid_until\":\"" + paidUntil + "\",")
            + "\"created_at\":\"" + Now.ToString("O") + "\"}").RootElement.Clone());

    private static string Norm(string text) => text.Replace((char)0x00A0, ' ').Replace((char)0x202F, ' ');

    private static SubscriptionWindow Make(FakeBillingApi api, bool canManage = true, Action<string>? afterPaid = null)
    {
        // 2026-12-10: без анимаций и с долгой паузой на экране «Оплачено» — состояние проверяется сразу, а не по часам отрисовки; анимации — отдельный тест.
        var window = new SubscriptionWindow(api, canManage) { Clock = () => Now, AnimationsOn = false, PaidHold = TimeSpan.FromSeconds(30), AfterPaid = () => { afterPaid?.Invoke("paid"); return Task.CompletedTask; } };
        return window;
    }

    [AvaloniaFact]
    public async Task HappyPath_Choose_Invoice_Qr_Timer_Polling_Paid()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { Config = Cfg(terms: true) }; // 2026-12-10: сроки 1/3/6/12 — только когда сервер дал цены сроков
        var refreshed = 0;
        var window = Make(api, afterPaid: _ => refreshed++);
        try
        {
            window.Show();
            await window.LoadAsync();
            window.IsChoosePage.Should().BeTrue();
            window.MonthChoices.Should().Equal(1, 3, 6, 12);
            window.UntilText.Should().Contain("19.12.2026").And.Contain("Подписка до");
            window.PayEnabled.Should().BeTrue();
            window.TestPayVisible.Should().BeFalse("до счёта учебной оплаты нет");

            window.SetMonths(3);
            await window.CreateForTestAsync();
            window.IsPayPage.Should().BeTrue();
            window.HasQr.Should().BeTrue("QR из base64 PNG");
            window.LineTexts.Select(l => l.Title).Should().Equal("Подписка NurCRM, 3 мес.", "Комиссия банка — 30 сом");
            Norm(window.AmountText).Should().Contain("10 830");
            window.TimerText.Should().Contain("20:00");
            window.StatusText.Should().Contain("Ожидаем оплату");
            window.TestPayVisible.Should().BeTrue("config.mode == test и владелец");
            window.CopyLinkVisible.Should().BeTrue();
            api.Keys.Should().HaveCount(1);

            api.Polls.Enqueue(Invoice("processing", 3, null));
            await window.PollForTestAsync();
            window.StatusText.Should().Contain("Обрабатывается");

            api.Polls.Enqueue(Invoice("paid", 3, null, paidUntil: "2027-03-19"));
            await window.PollForTestAsync();
            window.StatusText.Should().Contain("Оплачено ✓").And.Contain("19.03.2027");
            window.UntilText.Should().Contain("19.03.2027", "шапка обновилась");
            window.TestPayVisible.Should().BeFalse();
            window.HasQr.Should().BeFalse("после оплаты QR не нужен");
            refreshed.Should().Be(1, "профиль компании обновлён один раз");

            await window.PollForTestAsync(); // счёт закрыт — опрос больше ничего не делает
            api.PollCount.Should().Be(2);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-10 (ТЗ бэкенда 10.12): скидки за срок — кнопки 1/3/6/12 мес. с ценой сервера (plans[].prices) и плашкой «−5 %» / «−10 %» / «−20 %»; у года «+1 мес. в подарок»; итог = цена срока + комиссия 30;
    /// другой тариф — другие цены; счёт уходит с months (без period), строки и сумма — из ответа сервера, extend_months 13 — «продлится на 13 мес.»; старый сервер (нет prices) — только 1 месяц без своих расчётов.</summary>
    [AvaloniaFact]
    public async Task Terms_ShowServerPricesAndDiscountBadges_TotalIsPricePlusFee_AndOldServerHasOnlyOneMonth()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { Config = Cfg(mode: "live", terms: true) };
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            window.MonthChoices.Should().Equal(1, 3, 6, 12);
            Norm(window.TermChipText(1)).Should().Be("1 мес.\n3 600 сом");
            Norm(window.TermChipText(3)).Should().Be("3 мес. · −5 %\n10 260 сом");
            Norm(window.TermChipText(6)).Should().Be("6 мес. · −10 %\n19 440 сом");
            Norm(window.TermChipText(12)).Should().Be("12 мес. · −20 %\n34 560 сом");
            window.TermNoteText.Should().BeEmpty("у одного месяца скидки нет");
            Norm(window.FeeNoteText).Should().Contain("3 600 сом + комиссия банка 30 сом").And.Contain("= 3 630 сом");

            window.SetMonths(3);
            window.TermNoteText.Should().Contain("−5 %");
            Norm(window.FeeNoteText).Should().Contain("10 260 сом + комиссия банка 30 сом").And.Contain("= 10 290 сом");
            window.SetMonths(12);
            window.TermNoteText.Should().Contain("−20 % и +1 мес. в подарок").And.Contain("13 мес.");
            Norm(window.FeeNoteText).Should().Contain("34 560 сом + комиссия банка 30 сом").And.Contain("= 34 590 сом");

            window.SetPlan("start");
            Norm(window.TermChipText(12)).Should().Contain("12 480 сом", "цена срока зависит от тарифа");
            Norm(window.FeeNoteText).Should().Contain("= 12 510 сом");
            Norm(window.PlanChipText("standard")).Should().Contain("3 600").And.Contain("/ мес").And.NotContain("/ год");
            UiDrive.AllText(window).Should().NotContain("10 мес");
            window.SetPlan("standard");

            await window.CreateForTestAsync();
            api.CreatedMonths.Should().Equal(new[] { 12 }, "уходит срок, цену и скидку считает сервер");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var old = new FakeBillingApi();
        var window2 = Make(old);
        try
        {
            window2.Show();
            await window2.LoadAsync();
            window2.MonthChoices.Should().Equal(1);
            window2.ChooseMonthsVisible.Should().BeFalse("выбирать нечего");
            window2.TermNoteText.Should().BeEmpty();
            UiDrive.AllText(window2).Should().NotContain("−").And.NotContain("в подарок");
            await window2.CreateForTestAsync();
            old.CreatedMonths.Should().Equal(1);
        }
        finally
        {
            window2.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task YearInvoice_ShowsServerLines_AndExtendNote13Months()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { Config = Cfg(mode: "live", terms: true) };
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            window.SetMonths(12);
            api.NextInvoice = BillingParser.ParseInvoice(JsonDocument.Parse("{\"invoice_id\":\"inv-1\",\"status\":\"pending\",\"plan\":\"standard\",\"months\":12,\"discount_percent\":20,\"gift_months\":1,\"extend_months\":13,"
                + "\"amount\":\"34590.00\",\"lines\":[{\"title\":\"Подписка NurCRM, 12 мес.\",\"amount\":\"43200.00\"},{\"title\":\"Скидка 20% за 12 мес.\",\"amount\":\"-8640.00\"},{\"title\":\"Комиссия банка — 30 сом\",\"amount\":\"30.00\"}],"
                + "\"qr_image\":\"" + MakeQr() + "\",\"qr_link\":\"https://qr.example/pay/abc\",\"expires_at\":\"" + Now.AddMinutes(20).ToString("O") + "\"}").RootElement.Clone());
            await window.CreateForTestAsync();
            window.LineTexts.Select(l => l.Title).Should().Equal("Подписка NurCRM, 12 мес.", "Скидка 20% за 12 мес.", "Комиссия банка — 30 сом");
            Norm(window.AmountText).Should().Contain("34 590");
            window.ExtendNoteText.Should().Contain("13 мес.").And.Contain("12 + 1");

            api.Polls.Enqueue(Invoice("paid", 12, null, paidUntil: "2028-01-19"));
            await window.PollForTestAsync();
            window.DoneUntilText.Should().Be("Подписка продлена до 19.01.2028", "дата — из valid_until ответа");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task DoubleClickOnPay_DoesNotCreateSecondInvoice()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            var first = window.CreateForTestAsync();
            var second = window.CreateForTestAsync(); // второе нажатие, пока первое идёт
            await Task.WhenAll(first, second);
            api.Created.Should().Be(1);
            api.Keys.Should().HaveCount(1);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Expired_ShowsTimeIsUp_AndNewInvoiceUsesNewKey()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            api.Polls.Enqueue(Invoice("expired", 3, null));
            await window.PollForTestAsync();
            window.StatusText.Should().Contain("Время оплаты вышло").And.Contain("Новый QR");
            window.NewInvoiceVisible.Should().BeTrue();
            // 2026-12-10: старый QR бледный (0,3) и не годится для оплаты; поверх «Время вышло» и кнопка «Новый QR»
            window.QrDimmed.Should().BeTrue();
            window.OverlayText.Should().Be("Время вышло");
            window.OverlayButtonText.Should().Be("Новый QR");
            UiDrive.ButtonByText(window, "Новый QR").Should().NotBeNull();

            await window.NewQrForTestAsync(); // «Новый QR» — сразу новый счёт с новым ключом попытки
            window.IsPayPage.Should().BeTrue();
            window.QrDimmed.Should().BeFalse();
            window.OverlayVisible.Should().BeFalse();
            api.Keys.Should().HaveCount(2).And.OnlyHaveUniqueItems("новая попытка — новый ключ, старый счёт не переиспользуется");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task LocalExpiry_WhenServerStillPending_AfterTimerRunsOut()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            window.Clock = () => Now.AddMinutes(21); // срок вышел 1 минуту назад
            await window.TickForTestAsync();
            window.StatusText.Should().Contain("Время оплаты вышло");
            window.NewInvoiceVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task BankUnavailable502_ShowsMessage_AndRetryCreatesNewAttempt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi
        {
            CreateError = new ApiException("bank", 502, JsonDocument.Parse("{\"code\":\"bank_unavailable\",\"data\":{\"invoice_id\":\"inv-err\"}}").RootElement.Clone()),
        };
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            window.IsChoosePage.Should().BeTrue("остаёмся на выборе — можно повторить");
            window.ErrorText.Should().NotBeNull().And.Contain("Банк").And.Contain("ещё раз");
            window.PayEnabled.Should().BeTrue();

            api.CreateError = null;
            await window.CreateForTestAsync();
            window.IsPayPage.Should().BeTrue();
            api.Keys.Should().HaveCount(2).And.OnlyHaveUniqueItems("после ответа банка 502 — новый счёт с новым ключом");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task NetworkDrop_OnCreate_KeepsSameKey_ForSafeRetry()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { FailCreates = 1 };
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            window.ErrorText.Should().NotBeNull().And.Contain("не задвоится");
            await window.CreateForTestAsync();
            api.Keys.Should().HaveCount(2);
            api.Keys[0].Should().Be(api.Keys[1], "обрыв связи — повтор с тем же ключом: сервер вернёт тот же счёт");
            window.IsPayPage.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task NetworkDrop_ThenTermChanged_UsesNewKey_SoInvoiceIsNotForTheOldTerm()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { FailCreates = 1, Config = Cfg(terms: true) };
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            window.SetMonths(12);
            await window.CreateForTestAsync(); // «12 мес.» → обрыв связи
            window.SetMonths(1);                // кассир передумал: «1 мес.»
            await window.CreateForTestAsync();
            api.CreatedMonths.Should().Equal(12, 1);
            api.Keys.Should().HaveCount(2);
            api.Keys[0].Should().NotBe(api.Keys[1], "срок сменили — счёт на прежний срок по старому ключу прийти не должен");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task NetworkDrop_ThenPlanChanged_UsesNewKey()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { FailCreates = 1, Config = Cfg(terms: true) };
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            window.SetPlan("start");
            await window.CreateForTestAsync();
            api.Keys.Should().HaveCount(2);
            api.Keys[0].Should().NotBe(api.Keys[1], "тариф сменили после обрыва связи — новый ключ");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task LostConnection_AfterQr_ShowsMessage_AndPollingContinues()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            api.PollFails = true;
            await window.PollForTestAsync();
            UiDrive.AllText(window).Should().Contain("Нет связи с сервером").And.Contain("проверка продолжится");
            window.IsPayPage.Should().BeTrue();
            window.HasQr.Should().BeTrue("QR остаётся на экране");

            api.PollFails = false;
            api.Polls.Enqueue(Invoice("paid", 3, null, paidUntil: "2027-01-19"));
            await window.PollForTestAsync(); // продолжили по invoice_id
            UiDrive.AllText(window).Should().NotContain("Нет связи с сервером");
            window.StatusText.Should().Contain("Оплачено ✓");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_SeesDateOnly_NoPayButton()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api, canManage: false);
        try
        {
            window.Show();
            await window.LoadAsync();
            window.PayEnabled.Should().BeFalse("кассиру «Оплатить» не показывается");
            window.UntilText.Should().Contain("19.12.2026");
            UiDrive.AllText(window).Should().Contain("владелец или администратор");
            await window.CreateForTestAsync();
            api.Created.Should().Be(0);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task NotConnected_ConfigUnavailable_Or409_ShowsExplanation()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var api in new[]
                 {
                     new FakeBillingApi { Config = Cfg(available: false) },
                     new FakeBillingApi { ConfigError = new ApiException("x", 409, JsonDocument.Parse("{\"code\":\"billing_unavailable\"}").RootElement.Clone()) },
                 })
        {
            var window = Make(api);
            try
            {
                window.Show();
                await window.LoadAsync();
                window.IsNotConnected.Should().BeTrue();
                window.PayEnabled.Should().BeFalse();
                UiDrive.AllText(window).Should().Contain("Оплата подписки через приложение ещё не подключена для вашей компании");
                // 2026-12-17: владельцу — «как оплатить»: сайт личного кабинета и поддержка (без реквизитов и цен)
                UiShot.Settle(3, 30); // кнопки блока появились уже после показа окна — им нужен проход разметки
                UiDrive.AllText(window).Should().Contain("Открыть сайт nurcrm.kg").And.Contain("Написать в поддержку");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaFact]
    public async Task TestPay_OnlyInTestMode_LiveHasNoSuchButton_AndSuccessPaysTheInvoice()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);

        var live = new FakeBillingApi { Config = Cfg(mode: "live") };
        var liveWindow = Make(live);
        try
        {
            liveWindow.Show();
            await liveWindow.LoadAsync();
            await liveWindow.CreateForTestAsync();
            liveWindow.TestPayVisible.Should().BeFalse("в боевом режиме учебной оплаты нет вообще");
            await liveWindow.TestPayForTestAsync("success");
            live.TestPays.Should().BeEmpty("в боевом режиме запрос test-pay не уходит");
            UiDrive.AllText(liveWindow).Should().NotContain("Учебная оплата");
        }
        finally
        {
            liveWindow.Close();
            UiShot.Pump();
        }

        var test = new FakeBillingApi();
        var testWindow = Make(test);
        try
        {
            testWindow.Show();
            await testWindow.LoadAsync();
            await testWindow.CreateForTestAsync();
            testWindow.TestPayVisible.Should().BeTrue();
            UiDrive.AllText(testWindow).Should().Contain("Учебная оплата (тест)");
            await testWindow.TestPayForTestAsync("success");
            test.TestPays.Should().Equal("success");
            testWindow.StatusText.Should().Contain("Оплачено ✓").And.Contain("19.01.2027");
        }
        finally
        {
            testWindow.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Back_CancelsUnpaidInvoice_AndReturnsToChoice()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            await window.BackForTestAsync();
            api.Cancels.Should().Equal("inv-1");
            window.IsChoosePage.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ExpiryInHeader_SoonIsWarned_ExpiredIsMarked()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var soon = Make(new FakeBillingApi { Config = Cfg(until: "2026-11-22") });
        var expired = Make(new FakeBillingApi { Config = Cfg(until: "2026-11-10") });
        try
        {
            soon.Show();
            await soon.LoadAsync();
            soon.UntilText.Should().Contain("22.11.2026").And.Contain("осталось 3 дн.");
            expired.Show();
            await expired.LoadAsync();
            expired.UntilText.Should().Contain("просрочена");
        }
        finally
        {
            soon.Close();
            expired.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task History_ShowsDateTermAmountStatus()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { History = [Invoice("paid", 3, null), Invoice("expired", 1, null)] };
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            UiShot.Settle(4);
            window.HistoryRows.Should().Be(2);
            var all = Norm(UiDrive.AllText(window));
            all.Should().Contain("История платежей").And.Contain("Оплачено").And.Contain("Истёк").And.Contain("10 830");
            // 2026-12-26 (живая проверка кассы, К8): суммы прошлых счетов отличались от цен выше — в строке тариф счёта, под заголовком пояснение про комиссию и цену на день счёта.
            all.Should().Contain("Стандарт · 3 мес.").And.Contain("Сумма счёта — с комиссией банка, по цене на день счёта.");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task OnlyOneWindow_PerProgram()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        WindowSingleton.ResetForTests();
        var api = new FakeBillingApi();
        var first = WindowSingleton.ShowOnce<SubscriptionWindow>(null, () => Make(api));
        var second = WindowSingleton.ShowOnce<SubscriptionWindow>(null, () => Make(api));
        try
        {
            second.Should().BeSameAs(first);
            WindowSingleton.Count.Should().Be(1);
        }
        finally
        {
            first.Close();
            UiShot.Pump();
        }
    }

    // ── 2026-12-10 (ТЗ бэкенда 10.12: ELQR в бою): экран «Оплачено» и другие статусы ──────────────────────────────

    private static async Task WithTimeout(Task task, int seconds = 10)
    {
        var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        done.Should().BeSameAs(task, "последовательность должна закончиться");
        await task;
    }

    [AvaloniaFact]
    public async Task Paid_StopsPolling_ShowsCheck_AndReturnsToSubscriptionWithNewDate()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        window.PaidHold = TimeSpan.FromMilliseconds(60);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            window.HasQr.Should().BeTrue();

            api.Config = Cfg(mode: "live", until: "2027-03-19"); // сервер уже отдаёт новую дату
            api.Polls.Enqueue(Invoice("paid", 3, null, paidUntil: "2027-03-19"));
            await window.PollForTestAsync();

            window.CurrentPaidPhase.Should().Be(SubscriptionWindow.PaidPhase.Hold, "анимации выключены — сразу на паузе");
            window.DoneVisible.Should().BeTrue();
            window.DoneTitleText.Should().Be("Оплачено");
            window.DoneUntilText.Should().Be("Подписка продлена до 19.03.2027");
            window.DoneReceiptText.Should().Be("Квитанция отправлена на почту");
            window.HasQr.Should().BeFalse("QR исчез");
            window.DoneButtonVisible.Should().BeTrue();
            api.PollCount.Should().Be(1);
            await window.PollForTestAsync(); // счёт закрыт — опрос стоит
            api.PollCount.Should().Be(1);

            await WithTimeout(window.PaidSequenceForTest);
            window.CurrentPaidPhase.Should().Be(SubscriptionWindow.PaidPhase.Finished);
            window.IsChoosePage.Should().BeTrue("после паузы — снова экран «Подписка»");
            window.DoneVisible.Should().BeFalse();
            window.UntilText.Should().Contain("19.03.2027");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Paid_WithoutDateInInvoice_RereadsConfig_AndHidesLineIfThatFails()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            api.Config = Cfg(until: "2027-02-19");
            api.Polls.Enqueue(Invoice("paid", 1, null)); // в ответе нет valid_until
            await window.PollForTestAsync();
            window.DoneUntilText.Should().Be("Подписка продлена до 19.02.2027", "дата из перечитанного billing/config/");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var broken = new FakeBillingApi();
        var window2 = Make(broken);
        try
        {
            window2.Show();
            await window2.LoadAsync();
            await window2.CreateForTestAsync();
            broken.ConfigError = new HttpRequestException("нет сети");
            broken.Polls.Enqueue(Invoice("paid", 1, null));
            await window2.PollForTestAsync();
            window2.DoneTitleText.Should().Be("Оплачено");
            window2.DoneUntilText.Should().BeEmpty("старую дату не показываем");
        }
        finally
        {
            window2.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Paid_DoneButton_SkipsThePause_AndClosingTheWindowStopsEverything()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api); // пауза 30 с — без «Готово» не дождаться
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            api.Polls.Enqueue(Invoice("paid", 3, null, paidUntil: "2027-03-19"));
            await window.PollForTestAsync();
            window.CurrentPaidPhase.Should().Be(SubscriptionWindow.PaidPhase.Hold);
            UiShot.Settle(4);
            using (var shot = UiShot.Render(window))
            using (var image = SKImage.FromBitmap(shot))
            using (var data = image.Encode(SKEncodedImageFormat.Png, 90))
            {
                var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "subscription-paid.png"), data.ToArray());
            }
            UiDrive.Click(window, UiDrive.ButtonByText(window, "Готово"));
            await WithTimeout(window.PaidSequenceForTest, 5);
            window.CurrentPaidPhase.Should().Be(SubscriptionWindow.PaidPhase.Finished);
            window.IsChoosePage.Should().BeTrue();
            window.DoneButtonVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var api2 = new FakeBillingApi();
        var window2 = Make(api2);
        window2.Show();
        await window2.LoadAsync();
        await window2.CreateForTestAsync();
        api2.Polls.Enqueue(Invoice("paid", 3, null, paidUntil: "2027-03-19"));
        await window2.PollForTestAsync();
        window2.Close(); // закрыли окно на паузе
        UiShot.Pump();
        await WithTimeout(window2.PaidSequenceForTest, 5);
        window2.CurrentPaidPhase.Should().Be(SubscriptionWindow.PaidPhase.Hold, "после закрытия окна дальше ничего не идёт");
        window2.SpinnerRunning.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Paid_WithAnimations_Finishes_OnSchedule()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi { Config = Cfg(mode: "live", until: "2027-03-19") };
        var window = Make(api);
        window.AnimationsOn = true;
        window.PaidHold = TimeSpan.FromMilliseconds(100);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            api.Polls.Enqueue(Invoice("paid", 3, null, paidUntil: "2027-03-19"));
            var started = DateTime.UtcNow;
            await window.PollForTestAsync();
            window.PaidError.Should().BeNull();
            window.CurrentPaidPhase.Should().Be(SubscriptionWindow.PaidPhase.QrOut, "сначала гаснет QR");
            window.DoneVisible.Should().BeFalse();
            await WithTimeout(window.PaidSequenceForTest, 15);
            (DateTime.UtcNow - started).Should().BeGreaterThan(TimeSpan.FromMilliseconds(SubscriptionWindow.QrOutMs + SubscriptionWindow.CircleMs + SubscriptionWindow.CheckMs - 100),
                "анимации идут по расписанию, а не мгновенно");
            window.CurrentPaidPhase.Should().Be(SubscriptionWindow.PaidPhase.Finished);
            window.IsChoosePage.Should().BeTrue();
            window.UntilText.Should().Contain("19.03.2027");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Processing_KeepsQr_ShowsBankChecking_WithSpinnerThatStops()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            window.ProcessingVisible.Should().BeFalse();
            window.SpinnerRunning.Should().BeFalse();

            api.Polls.Enqueue(Invoice("processing", 3, null));
            await window.PollForTestAsync();
            window.HasQr.Should().BeTrue("QR остаётся");
            window.QrDimmed.Should().BeFalse();
            window.ProcessingVisible.Should().BeTrue();
            window.ProcessingText.Should().Be("Банк проверяет оплату…");
            window.SpinnerRunning.Should().BeTrue();

            api.Polls.Enqueue(Invoice("pending", 3, null));
            await window.PollForTestAsync();
            window.ProcessingVisible.Should().BeFalse("статус сменился — крутилки нет");
            window.SpinnerRunning.Should().BeFalse();

            api.Polls.Enqueue(Invoice("processing", 3, null));
            await window.PollForTestAsync();
            window.SpinnerRunning.Should().BeTrue();
            api.Polls.Enqueue(Invoice("paid", 3, null, paidUntil: "2027-03-19"));
            await window.PollForTestAsync();
            window.SpinnerRunning.Should().BeFalse("после «Оплачено» бесконечных анимаций нет");
            window.ProcessingVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var api2 = new FakeBillingApi();
        var window2 = Make(api2);
        window2.Show();
        await window2.LoadAsync();
        await window2.CreateForTestAsync();
        api2.Polls.Enqueue(Invoice("processing", 3, null));
        await window2.PollForTestAsync();
        window2.SpinnerRunning.Should().BeTrue();
        window2.Close();
        UiShot.Pump();
        window2.SpinnerRunning.Should().BeFalse("закрыли окно — таймер крутилки остановлен");
    }

    [AvaloniaTheory]
    [InlineData("error")]
    [InlineData("cancelled")]
    public async Task ErrorOrCancelled_DimsQr_ShowsNoMoneyCharged_AndTryAgainMakesNewInvoice(string status)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new FakeBillingApi();
        var window = Make(api);
        try
        {
            window.Show();
            await window.LoadAsync();
            await window.CreateForTestAsync();
            api.Polls.Enqueue(Invoice(status, 3, null));
            await window.PollForTestAsync();

            window.QrDimmed.Should().BeTrue();
            window.OverlayText.Should().Be("Оплата не прошла. Деньги не списаны");
            window.OverlayButtonText.Should().Be("Попробовать снова");
            window.NewInvoiceVisible.Should().BeTrue();
            window.DoneVisible.Should().BeFalse();
            window.SpinnerRunning.Should().BeFalse();
            using (var shot = UiShot.Render(window))
            using (var image = SKImage.FromBitmap(shot))
            using (var data = image.Encode(SKEncodedImageFormat.Png, 90))
            {
                var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "subscription-" + status + ".png"), data.ToArray());
            }

            UiDrive.Click(window, UiDrive.ButtonByText(window, "Попробовать снова"));
            UiShot.Settle(4);
            window.IsPayPage.Should().BeTrue("новый счёт создан");
            window.OverlayVisible.Should().BeFalse();
            window.QrDimmed.Should().BeFalse();
            api.Keys.Should().HaveCount(2).And.OnlyHaveUniqueItems("старый счёт не используется — новый ключ");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Sizes() =>
        new (int W, int H)[] { (1024, 600), (1366, 768) }
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { s.W, s.H, l }));

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task ChooseAndPayScreens_FitScreen_NoClippedText(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var api = new FakeBillingApi { History = [Invoice("paid", 3, null)] };
        var window = Make(api);
        var langCode = lang == AppLanguage.Kyrgyz ? "ky" : lang == AppLanguage.Uzbek ? "uz" : "ru";
        var tag = $"{width}x{height} {lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            await window.LoadAsync();
            UiShot.Settle(8);
            Check(window, tag, langCode, width, height, "choose");

            await window.CreateForTestAsync();
            UiShot.Settle(8);
            window.IsPayPage.Should().BeTrue();
            Check(window, tag, langCode, width, height, "pay");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static void Check(SubscriptionWindow window, string tag, string langCode, int width, int height, string page)
    {
        var clipped = TextClipChecker.Find(window, "subscription-" + page, langCode);
        clipped.Should().BeEmpty($"текст не обрезан ({tag}, {page}): " + string.Join("; ", clipped.Select(v => v.Detail)));
        foreach (var btn in window.GetVisualDescendants().OfType<Button>().Where(b => b.GetType() == typeof(Button) && b.IsEffectivelyVisible && b.Bounds.Height > 0 && b.Classes.Contains("modal-primary")))
        {
            var p = btn.TranslatePoint(default, window)!.Value;
            (p.Y + btn.Bounds.Height).Should().BeLessThanOrEqualTo(window.Bounds.Height + 0.5, $"главная кнопка «{UiDrive.TextOf(btn)}» внутри окна ({tag}, {page})");
        }
        window.Bounds.Width.Should().BeLessThanOrEqualTo(width + 0.5, tag);
        window.Bounds.Height.Should().BeLessThanOrEqualTo(height + 0.5, tag);

        using var shot = UiShot.Render(window);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"subscription-{page}-{langCode}-{width}x{height}.png"), data.ToArray());
    }
}
