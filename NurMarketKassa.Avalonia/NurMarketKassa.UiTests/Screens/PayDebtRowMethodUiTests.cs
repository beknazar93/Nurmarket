using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (владелец, скриншот «Оплата долга»): «Оплатить» у строки долга спрашивает способ — Наличные / Безнал / Смешанно (раньше брало способ из переключателя вверху окна).
/// Окно выбора <see cref="PayDebtMethodDialog"/>: способ по умолчанию, недоступные по настройкам способы, «Смешанно» с проверкой безналичной части (больше нуля и меньше суммы).</summary>
[Collection("UiScenarios")]
public sealed class PayDebtRowMethodUiTests
{
    private const string Question = "Принять от «Нан» 39,00 сом по чеку №1646?\nОстанется по чеку: 0,00 сом";

    private static PayDebtMethodDialog Open(string defaultMethod, bool cash = true, bool transfer = true, bool mixed = true, string? offHint = null, decimal total = 39m)
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dialog = new PayDebtMethodDialog(Question, total, defaultMethod, cash, transfer, mixed, offHint);
        using (UiShot.Render(dialog, new UiSize(1024, 600)))
        {
        }

        UiShot.Settle(3);
        return dialog;
    }

    private static void Finish(PayDebtMethodDialog dialog)
    {
        try { dialog.Close(); } catch { /* уже закрыто */ }
        UiShot.Pump();
    }

    /// <summary>Настоящее окно «Оплата долга» с одной строкой чека на 39 сом: нажимаем «Оплатить» у строки, робот отвечает в окне выбора способа, собираем запросы pay-debt к поддельному серверу.</summary>
    private static async Task<(List<(string Method, string Amount, string? Key)> Posts, string Default, string Error, string Success)> PayRowAsync(
        string topMethod, Action<PayDebtMethodDialog> drive, int expectedPosts)
    {
        TestHost.Ensure();
        var fake = UiFake.Reset();
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var saved = (UserPreferences.Instance.DebtPaymentOptions, UserPreferences.Instance.DebtPaymentOptionsCompanyId, UserPreferences.Instance.LastDebtPaymentMethod);
        UserPreferences.Instance.DebtPaymentOptions = new DebtPaymentOptions { KassaCash = true, KassaTransfer = true };
        UserPreferences.Instance.DebtPaymentOptionsCompanyId = CompanyInfoService.LastCompany?.Id;
        UserPreferences.Instance.LastDebtPaymentMethod = topMethod == DebtMethodChoice.Mixed ? DebtPaymentSettings.MethodCash : topMethod;
        fake.Json("POST", "/api/main/pos/sales/sale-1646/pay-debt/", 200, "{\"paid\":\"39.00\",\"left\":\"0.00\"}");
        // настройки «Оплата долга» с сервера: оба способа, код сотрудника не нужен (владельца без права «Настройки» тест не считает владельцем)
        fake.Json("GET", "/api/main/app-settings/nurmarket-kassa/", 200, "{\"settings\":{\"DebtPaymentOptions\":{\"KassaCash\":true,\"KassaTransfer\":true,\"RequireEmployeeCode\":false}}}");
        var companyProp = typeof(CompanyInfoService).GetProperty("LastCompany", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!;
        var savedCompany = companyProp.GetValue(null);
        companyProp.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = "Стандарт", Features = new List<string>() });
        UserPreferences.Instance.DebtPaymentOptionsCompanyId = "fake-company-1";
        // настройки «получены с сервера только что» — окно не ходит за ними (ApiProvider в тесте не задан) и код сотрудника не спрашивает
        typeof(DebtPaymentSettings).GetField("_loadedFor", StaticHidden)!.SetValue(null, "fake-company-1");
        typeof(DebtPaymentSettings).GetField("_lastOkUtc", StaticHidden)!.SetValue(null, DateTime.UtcNow);
        var dialog = new PayDebtDialog();
        var defaultSeen = "";
        try
        {
            typeof(PayDebtDialog).GetProperty("SelectedClient", Hidden)!.SetValue(dialog, new ClientOption { Id = "c-1", DisplayName = "Нан · 099980" });
            var row = new DebtSaleRow
            {
                Id = "sale-1646", DealId = "deal-1646", Number = "1646", DateDisplay = "07.12.2026 10:00", FirstItemName = "Хлеб",
                Amount = 39, AmountDisplay = "39,00 сом", AmountToPayText = "39.00", SaleRemaining = 39, CreatedAt = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero),
            };
            dialog.DebtSales.Add(row);
            using (UiShot.Render(dialog, new UiSize(1024, 700)))
            {
            }

            UiShot.Settle(3);
            if (topMethod == DebtMethodChoice.Mixed)
                dialog.IsMixedMethod = true;
            UiRobot.Reset(dialog);
            UiRobot.WhenOpened<PayDebtMethodDialog>(d =>
            {
                defaultSeen = d.FindControl<RadioButton>("ChoiceMixedRadio")!.IsChecked == true ? DebtMethodChoice.Mixed
                    : d.FindControl<RadioButton>("ChoiceTransferRadio")!.IsChecked == true ? DebtPaymentSettings.MethodTransfer : DebtPaymentSettings.MethodCash;
                drive(d);
            });
            using var guard = UiRobot.Guard(15000);
            typeof(PayDebtDialog).GetMethod("PayDebt_Click", Hidden)!.Invoke(dialog, [new Button { Tag = row }, new Avalonia.Interactivity.RoutedEventArgs()]);
            List<(string, string, string?)> Read() => fake.Server.LogEntries
                .Where(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path == "/api/main/pos/sales/sale-1646/pay-debt/")
                .Select(e => (Method: Json(e.RequestMessage.Body, "payment_method"), Amount: Json(e.RequestMessage.Body, "amount"),
                    Key: e.RequestMessage.Headers is { } h && h.TryGetValue("Idempotency-Key", out var k) ? k.ToString() : null)).ToList();
            UiRobot.WaitFor(() => Read().Count >= expectedPosts, 8000);
            UiRobot.WaitFor(() => false, 300); // лишнего запроса не должно прийти
            var err = (string)typeof(PayDebtDialog).GetProperty("ErrorMessage", Hidden)!.GetValue(dialog)!;
            var ok = (string)typeof(PayDebtDialog).GetProperty("SuccessMessage", Hidden)!.GetValue(dialog)!;
            UiRobot.Problems.Should().BeEmpty();
            return (Read(), defaultSeen, err, ok);
        }
        finally
        {
            UiRobot.CloseAll();
            try { dialog.Close(); } catch { /* уже закрыто */ }
            UiShot.Pump();
            UiRobot.Reset(); // робот окна выбора не должен срабатывать в соседних тестах
            typeof(DebtPaymentSettings).GetField("_loadedFor", StaticHidden)!.SetValue(null, null);
            typeof(DebtPaymentSettings).GetField("_lastOkUtc", StaticHidden)!.SetValue(null, DateTime.MinValue);
            companyProp.SetValue(null, savedCompany);
            (UserPreferences.Instance.DebtPaymentOptions, UserPreferences.Instance.DebtPaymentOptionsCompanyId, UserPreferences.Instance.LastDebtPaymentMethod) = saved;
        }
    }

    private const System.Reflection.BindingFlags StaticHidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    private static string Json(string? body, string field)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return doc.RootElement.TryGetProperty(field, out var v) ? v.ToString() : "";
    }

    [AvaloniaFact]
    public async Task RowPay_ChoiceTransfer_SendsTransfer_NotTheTopSwitchMethod()
    {
        var (posts, defaultSeen, error, _) = await PayRowAsync(DebtPaymentSettings.MethodCash, d =>
        {
            UiDrive.Click(d, UiDrive.Find<RadioButton>(d, "ChoiceTransferRadio"));
            UiDrive.Click(d, UiDrive.Find<Button>(d, "ConfirmButton"));
        }, 1);
        defaultSeen.Should().Be(DebtPaymentSettings.MethodCash, "по умолчанию — способ из окна");
        posts.Should().ContainSingle();
        error.Should().NotContain("изменились в настройках", "«способ изменился» не должно появляться: выбранный в вопросе способ доходит до оплаты");
        posts[0].Method.Should().Be(DebtPaymentSettings.MethodTransfer);
        posts[0].Amount.Should().Be("39.00");
    }

    [AvaloniaFact]
    public async Task RowPay_Mixed_SendsTwoPartsOnTheSameReceipt_CashThenNonCash()
    {
        var (posts, defaultSeen, error, success) = await PayRowAsync(DebtMethodChoice.Mixed, d =>
        {
            UiDrive.Type(d, UiDrive.Find<TextBox>(d, "NonCashBox"), "30");
            UiDrive.Click(d, UiDrive.Find<Button>(d, "ConfirmButton"));
        }, 2);
        defaultSeen.Should().Be(DebtMethodChoice.Mixed, "вверху окна выбрано «Смешанно» — оно и предложено");
        posts.Should().HaveCount(2, "две части одного чека");
        error.Should().NotContain("изменились в настройках").And.NotContain("НЕ принята");
        posts[0].Method.Should().Be(DebtPaymentSettings.MethodCash);
        posts[0].Amount.Should().Be("9.00");
        posts[1].Method.Should().Be(DebtPaymentSettings.MethodTransfer);
        posts[1].Amount.Should().Be("30.00");
        posts[0].Key.Should().NotBe(posts[1].Key, "у каждой части свой ключ повтора");
        success.Should().Contain("9,00").And.Contain("30,00");
    }

    [AvaloniaFact]
    public async Task RowPay_Cancel_SendsNothing()
    {
        var (posts, _, error, _) = await PayRowAsync(DebtPaymentSettings.MethodCash, d => UiDrive.Click(d, UiDrive.Find<Button>(d, "CancelButton")), 0);
        posts.Should().BeEmpty();
        error.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Cash_IsDefault_AllThreeMethodsShown_ConfirmReturnsCash()
    {
        await TestHost.WarmAsync();
        var dialog = Open(DebtPaymentSettings.MethodCash);
        try
        {
            UiDrive.Find<RadioButton>(dialog, "ChoiceCashRadio").IsChecked.Should().BeTrue("по умолчанию — способ из окна");
            UiDrive.Find<RadioButton>(dialog, "ChoiceTransferRadio").IsEffectivelyVisible.Should().BeTrue();
            UiDrive.Find<RadioButton>(dialog, "ChoiceMixedRadio").IsEffectivelyVisible.Should().BeTrue();
            UiDrive.Find<Grid>(dialog, "MixedGrid").IsVisible.Should().BeFalse("поле «Из них безналом» только при «Смешанно»");
            UiDrive.AllText(dialog).Should().Contain("Принять от «Нан» 39,00 сом по чеку №1646?").And.Contain("Останется по чеку: 0,00 сом");
            UiDrive.Find<Button>(dialog, "ConfirmButton").Content.Should().Be("Принять 39,00 сом");

            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "ConfirmButton"));
            dialog.Choice.Should().NotBeNull();
            dialog.Choice!.Method.Should().Be(DebtPaymentSettings.MethodCash);
            dialog.Choice.NonCash.Should().Be(0);
        }
        finally
        {
            Finish(dialog);
        }
    }

    [AvaloniaFact]
    public async Task Transfer_Chosen_ConfirmReturnsTransfer_AndOffHintShownWhenCashDisabled()
    {
        await TestHost.WarmAsync();
        var dialog = Open(DebtPaymentSettings.MethodCash, cash: false, mixed: false, offHint: "Наличные выключены в настройках");
        try
        {
            // наличные выключены в настройках — недоступны с пояснением, «Смешанно» скрыто, выбран безнал
            UiDrive.Find<RadioButton>(dialog, "ChoiceCashRadio").IsEnabled.Should().BeFalse();
            UiDrive.Find<RadioButton>(dialog, "ChoiceMixedRadio").IsEffectivelyVisible.Should().BeFalse();
            UiDrive.Find<RadioButton>(dialog, "ChoiceTransferRadio").IsChecked.Should().BeTrue("наличные недоступны — выбран первый доступный способ");
            UiDrive.Find<TextBlock>(dialog, "OffHintText").IsEffectivelyVisible.Should().BeTrue();

            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "ConfirmButton"));
            dialog.Choice.Should().NotBeNull();
            dialog.Choice!.Method.Should().Be(DebtPaymentSettings.MethodTransfer);
        }
        finally
        {
            Finish(dialog);
        }
    }

    [AvaloniaFact]
    public async Task Mixed_RequiresNonCashPart_BetweenZeroAndTotal_ThenReturnsSplit()
    {
        await TestHost.WarmAsync();
        var dialog = Open(DebtMethodChoice.Mixed);
        try
        {
            UiDrive.Find<RadioButton>(dialog, "ChoiceMixedRadio").IsChecked.Should().BeTrue("в окне выбрано «Смешанно» — оно и предложено");
            UiDrive.Find<Grid>(dialog, "MixedGrid").IsVisible.Should().BeTrue();
            var box = UiDrive.Find<TextBox>(dialog, "NonCashBox");
            var confirm = UiDrive.Find<Button>(dialog, "ConfirmButton");

            // пусто, 0 и вся сумма — отказ, окно остаётся, объяснение на экране
            foreach (var bad in new[] { "", "0", "39", "45" })
            {
                box.Text = bad;
                UiShot.Pump();
                UiDrive.Click(dialog, confirm);
                dialog.Choice.Should().BeNull($"«{bad}» безналом — не годится");
                dialog.IsVisible.Should().BeTrue();
                UiDrive.Find<TextBlock>(dialog, "ErrorText").IsEffectivelyVisible.Should().BeTrue();
            }

            box.Text = "30";
            UiShot.Pump();
            UiDrive.Find<TextBlock>(dialog, "MixedHintText").Text.Should().Contain("9,00").And.Contain("30,00", "подсказка: наличными 9,00 + безналом 30,00");
            UiDrive.Click(dialog, confirm);
            dialog.Choice.Should().NotBeNull();
            dialog.Choice!.IsMixed.Should().BeTrue();
            dialog.Choice.NonCash.Should().Be(30);
        }
        finally
        {
            Finish(dialog);
        }
    }
}
