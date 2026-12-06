using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 (карточка смены «всё в одном окне», идея из UMAG): вкладки окна смены с подставным сервером — ленивая загрузка, цифры вкладок,
/// сравнение с прошлой сменой этой кассы, продажи по часам, раскладка ящика сервера с «не объяснено», честные подписи без связи и без прав,
/// раскладка 1024×600 и 1366×768 (обычная и сенсорная тема).</summary>
[Collection("UiScenarios")]
public sealed class ShiftCardTabsUiTests
{
    private static readonly DateTime Day = new(2026, 12, 4);

    private static readonly string[] AllTabs =
    [
        ShiftDetailsDialog.TabOverviewKey, ShiftDetailsDialog.TabSalesKey, ShiftDetailsDialog.TabReturnsKey, ShiftDetailsDialog.TabPurchasesKey,
        ShiftDetailsDialog.TabMoneyKey, ShiftDetailsDialog.TabDebtsKey, ShiftDetailsDialog.TabDeletedKey,
    ];

    private static string N(string? s) => (s ?? "").Replace(' ', ' ').Replace(' ', ' ');

    private static string At(int hour, int minute = 0, int addDays = 0) =>
        new DateTimeOffset(DateTime.SpecifyKind(Day.AddDays(addDays).AddHours(hour).AddMinutes(minute), DateTimeKind.Local)).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    private static ShiftModel Shift(string id) => new()
    {
        Id = id, ShiftNumber = id, Status = "Закрыта", Cashier = "Тест Кассир", OpenedAt = Day.AddHours(9), ClosedAt = Day.AddHours(18),
        Revenue = 1000m, CashSales = 600m, NonCashSales = 300m, DebtSales = 100m, SalesCount = 3, OpeningCash = 1000m, ClosingCash = 1640m, ExpectedCash = 1640m,
    };

    /// <summary>Подставной сервер одной смены и прошлой смены той же кассы.</summary>
    private static (string Id, string Previous) Stub()
    {
        var s = UiFake.Server;
        var id = Guid.NewGuid().ToString();
        var prev = Guid.NewGuid().ToString();
        s.Json("GET", $"/api/construction/shifts/{id}/report/", 200, $$"""
            {"shift":"{{id}}","status":"closed","cashier":"c1","opened_at":"{{At(9)}}","closed_at":"{{At(18)}}","opening_cash":"1000.00","sales_count":3,"sales_total":"1000.00",
             "by_payment":{"cash":"600.00","transfer":"300.00","debt":"100.00"},"cash_sales":"600.00","noncash_sales":"300.00","returns_total":"50.00","returns_count":1,
             "deposits":"200.00","withdrawals":"100.00","expected_cash":"1640.00","counted_cash":"1640.00","difference":"0",
             "cash_in_drawer_breakdown":[{"code":"opening","amount":"1000.00"},{"code":"cash_sales_excl_prepayments","amount":"600.00"},{"code":"returns_cash","amount":"-50.00"},
               {"code":"deposits","amount":"200.00"},{"code":"withdrawals","amount":"-100.00"},{"code":"supplier_payments_cash","amount":"-20.00"},{"code":"expected_cash","amount":"1640.00"}]}
            """);
        s.Json("GET", $"/api/construction/shifts/{prev}/report/", 200, $$"""
            {"shift":"{{prev}}","status":"closed","cashier":"c1","opened_at":"{{At(9, addDays: -1)}}","closed_at":"{{At(18, addDays: -1)}}","opening_cash":"1000.00","sales_count":2,
             "sales_total":"500.00","by_payment":{"cash":"500.00"},"cash_sales":"500.00","noncash_sales":"0","deposits":"0","withdrawals":"0",
             "expected_cash":"1500.00","counted_cash":"1490.00","difference":"-10.00"}
            """);
        s.Json("GET", "/api/construction/shifts/", 200, $$"""
            {"count":2,"next":null,"results":[
              {"id":"{{id}}","status":"closed","opened_at":"{{At(9)}}","closed_at":"{{At(18)}}","cashbox":"box1","cashbox_name":"Касса 1","cashier":"c1","cashier_display":"Тест Кассир","sales_total":"1000.00"},
              {"id":"{{prev}}","status":"closed","opened_at":"{{At(9, addDays: -1)}}","closed_at":"{{At(18, addDays: -1)}}","cashbox":"box1","cashbox_name":"Касса 1","cashier":"c1",
               "cashier_display":"Тест Кассир","sales_total":"500.00","sales_count":2,"closing_cash":"1490.00","opening_cash":"1000.00","expected_cash":"1500.00"}]}
            """);
        s.Json("GET", "/api/main/pos/sales/", 200, $$"""
            {"count":5,"next":null,"results":[
              {"id":"s1","shift":"{{id}}","created_at":"{{At(9, 15)}}","status":"paid","payment_method":"cash","total":"600.00","number":"101","user_display":"Тест Кассир"},
              {"id":"s2","shift":"{{id}}","created_at":"{{At(11, 30)}}","status":"paid","payment_method":"transfer","total":"300.00","number":"102","user_display":"Тест Кассир"},
              {"id":"s3","shift":"{{id}}","created_at":"{{At(12)}}","status":"debt","payment_method":"debt","total":"100.00","debt_amount":"100.00","number":"103"},
              {"id":"s4","shift":"{{id}}","created_at":"{{At(13)}}","status":"canceled","payment_method":"cash","total":"70.00","number":"104"},
              {"id":"s5","shift":"{{prev}}","created_at":"{{At(14)}}","status":"paid","payment_method":"cash","total":"999.00","number":"999"}]}
            """);
        s.Json("GET", "/api/main/pos/sales/s3/", 200, """{"id":"s3","status":"debt","payment_method":"debt","total":"100.00","cash_received":"0.00","items":[]}""");
        s.Json("GET", "/api/main/pos/returns/", 200, $$"""
            [{"id":"r1","sale":"s1","sale_number":101,"amount":"50.00","shift":"{{id}}","created_at":"{{At(15)}}","number":"ВЗ-7","reason":"брак","items":[{"name":"Хлеб","qty":"1"}]}]
            """);
        s.Json("GET", "/api/main/suppliers/receipts/", 200, $$"""
            {"count":2,"next":null,"results":[
              {"id":"a1","supplier_name":"ОсОО Первый","created_at":"{{At(10)}}","total_amount":"500.00","shift":"{{id}}","number_display":"П-2026-000001","items_count":3},
              {"id":"a2","supplier_name":"ИП Второй","created_at":"{{At(16)}}","total_amount":"250.00","shift":null,"number_display":"П-2026-000002","items_count":1}]}
            """);
        s.Json("GET", "/api/construction/cashflows/", 200, $$"""
            {"count":2,"next":null,"results":[
              {"id":"f1","source_kind":"shift_drawer_inflow","shift":"{{id}}","amount":"200.00","name":"Внесение: размен","created_at":"{{At(9, 30)}}","cashier_display":"Тест Кассир"},
              {"id":"f2","source_kind":"shift_drawer_outflow","shift":"{{id}}","amount":"100.00","name":"Изъятие: инкассация","created_at":"{{At(17)}}","cashier_display":"Тест Кассир"}]}
            """);
        s.Json("GET", "/api/main/pos/cart-item-deletions/", 200, $$"""
            {"results":[{"product_name":"Удалённый сыр","quantity":"2","deleted_by_display":"Тест Кассир","created_at":"{{At(12, 30)}}"}]}
            """);
        return (id, prev);
    }

    private static async Task Until(Func<bool> condition, string why, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < until)
        {
            await Task.Delay(50);
            UiShot.Pump();
        }
        condition().Should().BeTrue(why);
    }

    private static async Task<string> Open(ShiftDetailsDialog dialog, string tab)
    {
        dialog.ShowTab(tab);
        UiShot.Pump();
        await Until(() => dialog.TabTask.IsCompleted, "вкладка " + tab + " загрузилась");
        UiShot.Settle(3);
        dialog.CurrentTab.Should().Be(tab);
        // Вкладка, упавшая на полпути, оставила бы «Загрузка…» навсегда.
        if (tab != ShiftDetailsDialog.TabOverviewKey)
            dialog.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)
                .Should().NotContain(t => t == "Загрузка…" || t == "Жүктөлүүдө…" || t == "Yuklanmoqda…", tab + ": вкладка собрана до конца");
        return N(UiDrive.AllText(dialog));
    }

    private static int Requests(string pathPart) =>
        UiFake.Server.Server.LogEntries.Count(e => (e.RequestMessage?.Path ?? "").Contains(pathPart, StringComparison.OrdinalIgnoreCase));

    private static async Task Prepare(UiTheme theme = UiTheme.Light, AppLanguage language = AppLanguage.Russian)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, language);
        UiFake.Reset();
    }

    /// <summary>Снимок списка смен общий на прогон — обновляется под заглушки этого теста.</summary>
    private static Task RefreshShiftListAsync() => Task.Run(() => TestHost.Services.GetRequiredService<IShiftApiService>().ConstructionShiftsListAsync());

    private static async Task CloseAsync(Window dialog)
    {
        dialog.Close();
        UiShot.Pump();
        await Task.Delay(50);
        UiShot.Pump();
    }

    [AvaloniaFact]
    public async Task Tabs_OpenImmediately_LoadLazily_AndShowShiftData()
    {
        await Prepare();
        var (id, _) = Stub();
        await LoginAsync("owner", rights: true);
        await RefreshShiftListAsync();
        var dialog = new ShiftDetailsDialog(Shift(id));
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1366, 768));
            UiShot.Settle(4);
            dialog.CurrentTab.Should().Be(ShiftDetailsDialog.TabOverviewKey);
            await Until(() => N(UiDrive.AllText(dialog)).Contains("прошлой сменой этой кассы"), "сравнение с прошлой сменой этой кассы");
            var overview = N(UiDrive.AllText(dialog));
            overview.Should().Contain("Касса 1").And.Contain("500,00").And.Contain("900,00").And.Contain("+400,00").And.Contain("(+80 %)").And.Contain("−10,00");
            Requests("suppliers/receipts").Should().Be(0, "вкладки грузятся только при открытии");
            Requests("cart-item-deletions").Should().Be(0);
            // cashflows «Обзор» спрашивал и раньше (статьи изъятий) — вкладка «Деньги» добавляет свой запрос.
            var cashflows = Requests("cashflows");

            var sales =await Open(dialog, ShiftDetailsDialog.TabSalesKey);
            sales.Should().Contain("Продажи по часам").And.Contain("09:00").And.Contain("10:00").And.Contain("11:00");
            sales.Should().Contain("Итого по часам: 2 чек. на 900,00").And.Contain("чек 101").And.Contain("чек 102").And.NotContain("чек 999").And.NotContain("чек 104");
            sales.Should().NotContain("Разница с графиком", "чеки сходятся с выручкой смены");

            var returns = await Open(dialog, ShiftDetailsDialog.TabReturnsKey);
            returns.Should().Contain("ВЗ-7").And.Contain("Хлеб").And.Contain("брак").And.Contain("50,00").And.NotContain("не объяснена");

            var purchases = await Open(dialog, ShiftDetailsDialog.TabPurchasesKey);
            purchases.Should().Contain("П-2026-000001").And.Contain("ОсОО Первый").And.Contain("без привязки к смене").And.Contain("П-2026-000002");

            var money = await Open(dialog, ShiftDetailsDialog.TabMoneyKey);
            money.Should().Contain("Расшифровка").And.Contain("По данным сервера").And.Contain("Прочее / не объяснено").And.Contain("+10,00").And.Contain("1 640,00");
            money.Should().ContainEquivalentOf("инкассация").And.ContainEquivalentOf("размен").And.NotContain("Список не сходится");
            money.Should().Contain("Оплаты поставщикам из ящика").And.Contain("−20,00").And.Contain("Корректировка: прочее / не объяснено");
            Requests("cashflows").Should().BeGreaterThan(cashflows, "движения ящика читаются при открытии вкладки «Деньги»");

            var debts = await Open(dialog, ShiftDetailsDialog.TabDebtsKey);
            debts.Should().Contain("чек 103").And.Contain("остаток долга: 100,00").And.Contain("только эта касса");

            var deleted = await Open(dialog, ShiftDetailsDialog.TabDeletedKey);
            deleted.Should().Contain("чек 104").And.Contain("только эта касса").And.Contain("вся компания").And.Contain("Удалённый сыр");

            var before = Requests("suppliers/receipts");
            await Open(dialog, ShiftDetailsDialog.TabPurchasesKey);
            Requests("suppliers/receipts").Should().Be(before, "загруженная вкладка повторно не запрашивается");
        }
        finally
        {
            await CloseAsync(dialog);
            await RestoreLoginAsync();
        }
    }

    /// <summary>2026-12-05 (живая проверка: «Прочее / не объяснено −40,00 / −388,00»): долги смены погашены, чеки стали paid — график сходится с выручкой
    /// без долга, пометка о долговой части остаётся, а в «Обзоре» названо и число из списка смен (с долгом).</summary>
    [AvaloniaFact]
    public async Task Sales_RepaidDebtReceipts_ChartMatchesRevenue_AndSaysWhy()
    {
        await Prepare();
        var s = UiFake.Server;
        var id = Guid.NewGuid().ToString();
        var partly = "d1-" + id;
        var whole = "d2-" + id;
        s.Json("GET", $"/api/construction/shifts/{id}/report/", 200, $$"""
            {"shift":"{{id}}","status":"closed","cashier":"c1","opened_at":"{{At(9)}}","closed_at":"{{At(18)}}","opening_cash":"0.00","sales_count":3,"sales_total":"1038.00",
             "by_payment":{"cash":"600.00","debt":"428.00"},"cash_sales":"610.00","noncash_sales":"0","debt_prepayments_cash":"10.00","debt_prepayments_noncash":"0",
             "deposits":"0","withdrawals":"0","expected_cash":"610.00","counted_cash":"610.00","difference":"0"}
            """);
        s.Json("GET", "/api/main/pos/sales/", 200, $$"""
            {"count":3,"next":null,"results":[
              {"id":"c-{{id}}","shift":"{{id}}","created_at":"{{At(9, 15)}}","status":"paid","payment_method":"cash","total":"600.00","number":"101"},
              {"id":"{{partly}}","shift":"{{id}}","created_at":"{{At(10)}}","status":"paid","payment_method":"debt","total":"50.00","number":"102"},
              {"id":"{{whole}}","shift":"{{id}}","created_at":"{{At(11)}}","status":"paid","payment_method":"debt","total":"388.00","number":"103"}]}
            """);
        s.Json("GET", $"/api/main/pos/sales/{partly}/", 200, $$"""{"id":"{{partly}}","status":"paid","payment_method":"debt","total":"50.00","cash_received":"10.00","remaining_debt":"0.00","items":[]}""");
        s.Json("GET", $"/api/main/pos/sales/{whole}/", 200, $$"""{"id":"{{whole}}","status":"paid","payment_method":"debt","total":"388.00","cash_received":"0.00","remaining_debt":"0.00","items":[]}""");
        var shift = new ShiftModel
        {
            Id = id, ShiftNumber = id, Status = "Закрыта", Cashier = "Тест Кассир", OpenedAt = Day.AddHours(9), ClosedAt = Day.AddHours(18),
            Revenue = 1038m, CashSales = 610m, NonCashSales = 0m, SalesCount = 3, OpeningCash = 0m, ClosingCash = 610m, ExpectedCash = 610m,
        };
        var dialog = new ShiftDetailsDialog(shift);
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1366, 768));
            UiShot.Settle(4);
            await Until(() => N(UiDrive.AllText(dialog)).Contains("это «Выручка с долгом» в списке смен"), "в «Обзоре» названо число из списка смен");
            N(UiDrive.AllText(dialog)).Should().Contain("Продажи в долг: 428,00").And.Contain("Вместе с ними — 1 038,00");

            var sales = await Open(dialog, ShiftDetailsDialog.TabSalesKey);
            sales.Should().Contain("Итого по часам: 2 чек. на 610,00").And.NotContain("Разница с графиком").And.NotContain("не объяснено").And.NotContain("не удалось прочитать");
            sales.Should().Contain("Чеки в долг (2 на 438,00").And.Contain("только внесённое при продаже — 10,00").And.Contain("Долговая часть (428,00");
        }
        finally
        {
            await CloseAsync(dialog);
        }
    }

    [AvaloniaFact]
    public async Task OfflineShift_EveryTabSaysNoData_AndAsksNothing()
    {
        await Prepare();
        var shift = Shift("offline-" + Guid.NewGuid().ToString("N")[..8]);
        var dialog = new ShiftDetailsDialog(shift);
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1024, 600));
            UiShot.Settle(4);
            await Until(() => N(UiDrive.AllText(dialog)).Contains("смена открыта без связи"), "сравнение честно говорит «нет данных»");
            foreach (var tab in new[] { ShiftDetailsDialog.TabSalesKey, ShiftDetailsDialog.TabReturnsKey, ShiftDetailsDialog.TabPurchasesKey, ShiftDetailsDialog.TabDebtsKey, ShiftDetailsDialog.TabDeletedKey })
                (await Open(dialog, tab)).Should().Contain("Нет данных: смена открыта без связи", tab);
            var money = await Open(dialog, ShiftDetailsDialog.TabMoneyKey);
            money.Should().Contain("Нет данных: смена открыта без связи").And.Contain("Только эта касса").And.NotContain("По данным сервера");
            Requests("suppliers/receipts").Should().Be(0);
            Requests("cart-item-deletions").Should().Be(0);
            Requests("cashflows").Should().Be(0);
        }
        finally
        {
            await CloseAsync(dialog);
        }
    }

    [AvaloniaFact]
    public async Task ServerError_TabSaysNoData_AndAsksAgainNextTime()
    {
        await Prepare();
        var (id, _) = Stub();
        UiFake.Server.Server.Reset();
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        UiFake.Server.Error("GET", "/api/main/suppliers/receipts/", 500);
        var dialog = new ShiftDetailsDialog(Shift(id));
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1366, 768));
            UiShot.Settle(4);
            (await Open(dialog, ShiftDetailsDialog.TabPurchasesKey)).Should().Contain("Сервер не ответил").And.NotContain("Приходов: 0");
            var before = Requests("suppliers/receipts");
            await Open(dialog, ShiftDetailsDialog.TabOverviewKey);
            await Open(dialog, ShiftDetailsDialog.TabPurchasesKey);
            Requests("suppliers/receipts").Should().BeGreaterThan(before, "сервер не ответил — вкладка спрашивает снова");
        }
        finally
        {
            await CloseAsync(dialog);
        }
    }

    [AvaloniaFact]
    public async Task Cashier_WithoutRights_SeesNoPurchasesAndNoRemovalLog()
    {
        await Prepare();
        var (id, _) = Stub();
        await LoginAsync("cashier", rights: false);
        var dialog = new ShiftDetailsDialog(Shift(id));
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1366, 768));
            UiShot.Settle(4);
            var purchases = await Open(dialog, ShiftDetailsDialog.TabPurchasesKey);
            purchases.Should().NotContain("ОсОО Первый").And.NotContain("500,00");
            Requests("suppliers/receipts").Should().Be(0, "без права «Склад» приходы не запрашиваются");
            var deleted = await Open(dialog, ShiftDetailsDialog.TabDeletedKey);
            deleted.Should().Contain("владелец и администратор").And.NotContain("Удалённый сыр");
            Requests("cart-item-deletions").Should().Be(0);
        }
        finally
        {
            await CloseAsync(dialog);
            await RestoreLoginAsync();
        }
    }

    /// <summary>Вход под ролью с правами «Склад» и «Настройки» (rights) или без них.</summary>
    private static async Task LoginAsync(string role, bool rights)
    {
        var flag = rights ? "true" : "false";
        var user = $"{{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"{role}\",\"can_view_cashier\":true,\"can_view_products\":{flag},\"can_view_settings\":{flag}";
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200, "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":" + user + "}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200, user + ",\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await Task.Run(() => TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678"));
    }

    private static async Task RestoreLoginAsync()
    {
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        await Task.Run(() => TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678"));
    }

    public static IEnumerable<object[]> Matrix() =>
        from size in new[] { (1024, 600), (1366, 768) }
        from v in new[] { (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz), (UiTheme.Touch, AppLanguage.Uzbek) }
        select new object[] { size.Item1, size.Item2, v.Item1, v.Item2 };

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Layout_EveryTab_NoOverlap_NoClip_FontsAndTouchTargets(int width, int height, UiTheme theme, AppLanguage language)
    {
        await Prepare(theme, language);
        var (id, _) = Stub();
        await LoginAsync("owner", rights: true);
        await RefreshShiftListAsync();
        // Строки журналов этой кассы — чтобы вкладки «Долги» и «Удалённые» проверялись заполненными.
        ShiftEventsStore.Record(ShiftEventsStore.KindDebtPayment, id, "debt:" + Guid.NewGuid().ToString("N")[..8], 40, "Покупатель с очень длинным именем и фамилией для проверки переноса");
        var savedLog = CartRemovalLogStore.FilePath;
        CartRemovalLogStore.FilePath = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "shift-card-removals-" + Guid.NewGuid().ToString("N")[..8] + ".jsonl");
        CartRemovalLogStore.Append([new CartRemovalRecord
        {
            At = new DateTimeOffset(DateTime.SpecifyKind(Day.AddHours(10), DateTimeKind.Local)), ShiftId = id, Cashier = "Тест Кассир",
            Title = "Шоколад молочный с лесным орехом и изюмом, большая плитка 200 г", Quantity = 3, Unit = "шт", UnitPrice = 150, LineTotal = 450,
        }]);
        await CartRemovalLogStore.FlushAsync();
        var screen = new UiSize(width, height);
        var code = language switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" };
        var dialog = new ShiftDetailsDialog(Shift(id));
        var problems = new List<string>();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(dialog, screen);
            await Until(() => dialog.CompareTask.IsCompleted && dialog.GetVisualDescendants().OfType<StackPanel>().Any(p => p.Name == "CompareRows"), "сравнение собрано");
            foreach (var tab in AllTabs)
            {
                var content = await Open(dialog, tab);
                if (tab == ShiftDetailsDialog.TabDeletedKey)
                    content.Should().Contain("Шоколад").And.Contain("Удалённый сыр");
                if (tab == ShiftDetailsDialog.TabDebtsKey)
                    content.Should().Contain("Покупатель с очень длинным именем");
                ServiceFormsFitUiTests.ApplyKassaScreenLimits(dialog, screen);
                UiShot.Settle(4);
                var name = $"shift-card-{tab}-{code}-{theme}-{screen}";
                ServiceFormsFitUiTests.Save(dialog, name + ".png"); // снимок для глаз: %TEMP%\nurmarket-tests\ui-actual
                problems.AddRange(ServiceFormsFitUiTests.FitProblems(dialog, screen, formButtons: false).Select(p => tab + ": " + p));
                problems.AddRange(FormFieldsOverlapUiTests.FindViolations(dialog, "shift-card").Select(p => tab + ": " + p.Key + " — " + p.Detail));
                problems.AddRange(OverlapProbe.Find(dialog).Select(p => tab + ": " + p));
                problems.AddRange(TextClipChecker.Find(dialog, "shift-card", code).Select(p => tab + ": " + p.Detail));

                var visible = dialog.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Height > 0).ToList();
                var tabs = visible.OfType<RadioButton>().Where(r => r.Classes.Contains("shift-tab")).ToList();
                tabs.Should().HaveCount(7);
                tabs.Should().OnlyContain(r => r.Bounds.Height >= 43.5, "вкладки не ниже 44");
                visible.OfType<Button>().Where(b => b.Classes.Contains("modal-secondary")).Should().OnlyContain(b => b.Bounds.Height >= 43.5, tab + ": кнопки вкладки не ниже 44");
                var host = dialog.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "TabScroll");
                if (tab is ShiftDetailsDialog.TabOverviewKey or ShiftDetailsDialog.TabMoneyKey)
                {
                    // Низ длинной вкладки (сравнение, раскладка сервера) — тоже на глаз и на налезания.
                    host.ScrollToEnd();
                    UiShot.Settle(3);
                    ServiceFormsFitUiTests.Save(dialog, name + "-end.png");
                    problems.AddRange(OverlapProbe.Find(dialog).Select(p => tab + " (низ): " + p));
                }
                host.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text) && t.FontSize < 12)
                    .Select(t => $"{t.Text} ({t.FontSize})").Should().BeEmpty(tab + ": кегль не ниже 12");
            }
        }
        finally
        {
            await CloseAsync(dialog);
            ModalShell.WorkingAreaForTests = null;
            CartRemovalLogStore.FilePath = savedLog;
            await RestoreLoginAsync();
        }
        problems.Should().BeEmpty($"{code} {theme} {screen}\n  " + string.Join("\n  ", problems));
    }
}
