using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (владелец: долг клиента перенесён из другой программы сделкой БЕЗ чека — список был пуст, платить нечем):
/// долг без чека виден строкой «Долг без чека (перенос)»; «Оплатить долг суммой» шлёт POST clients/{id}/pay-debt/ (amount, method, Idempotency-Key);
/// строк нет совсем, а сводка сервера насчитала долг — кнопка всё равно есть; больше остатка не принимается; повтор после обрыва — с тем же ключом.</summary>
[Collection("UiScenarios")]
public sealed class PayDebtByAmountUiTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticHidden = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed record Post(string Amount, string Method, string? Key);

    private static List<Post> Posts(Tests.Infrastructure.FakeNurCrmServer fake, string clientId) => fake.Server.LogEntries
        .Where(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path == "/api/main/clients/" + clientId + "/pay-debt/")
        .Select(e => new Post(Field(e.RequestMessage.Body, "amount"), Field(e.RequestMessage.Body, "method"),
            e.RequestMessage.Headers is { } h && h.TryGetValue("Idempotency-Key", out var k) ? k.ToString() : null)).ToList();

    private static string Field(string? body, string field)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return doc.RootElement.TryGetProperty(field, out var v) ? v.ToString() : "";
    }

    private static T Get<T>(PayDebtDialog dialog, string property) => (T)typeof(PayDebtDialog).GetProperty(property, Hidden)!.GetValue(dialog)!;

    private static async Task<T> Call<T>(PayDebtDialog dialog, string method, params object[] args)
    {
        var task = (Task)typeof(PayDebtDialog).GetMethod(method, Hidden)!.Invoke(dialog, args)!;
        UiRobot.WaitFor(() => task.IsCompleted, 20000);
        await task;
        return task is Task<T> t ? t.Result : default!;
    }

    /// <summary>Настоящее окно «Оплата долга»: чеков нет, сделки и сводка должников — из поддельного сервера.</summary>
    private static async Task Run(string deals, string debtors, Func<PayDebtDialog, Tests.Infrastructure.FakeNurCrmServer, string, Task> scenario)
    {
        TestHost.Ensure();
        var fake = UiFake.Reset();
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var clientId = "debt-" + Guid.NewGuid().ToString("N")[..10];
        var prefs = UserPreferences.Instance;
        var saved = (prefs.DebtPaymentOptions, prefs.DebtPaymentOptionsCompanyId, prefs.LastDebtPaymentMethod);
        var companyProp = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
        var savedCompany = companyProp.GetValue(null);
        companyProp.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = "Стандарт", Features = new List<string>() });
        prefs.DebtPaymentOptions = new DebtPaymentOptions { KassaCash = true, KassaTransfer = true };
        prefs.DebtPaymentOptionsCompanyId = "fake-company-1";
        prefs.LastDebtPaymentMethod = DebtPaymentSettings.MethodCash;
        typeof(DebtPaymentSettings).GetField("_loadedFor", StaticHidden)!.SetValue(null, "fake-company-1");
        typeof(DebtPaymentSettings).GetField("_lastOkUtc", StaticHidden)!.SetValue(null, DateTime.UtcNow);
        fake.Json("GET", "/api/main/clients/", 200, "{\"count\":0,\"next\":null,\"previous\":null,\"results\":[]}");
        fake.Json("GET", "/api/main/pos/sales/", 200, "{\"count\":0,\"next\":null,\"previous\":null,\"results\":[]}");
        fake.Json("GET", "/api/main/clients/debtors/", 200, debtors.Replace("{id}", clientId));
        fake.Json("GET", "/api/main/clients/" + clientId + "/deals/", 200, deals);
        var dialog = new PayDebtDialog();
        try
        {
            typeof(PayDebtDialog).GetProperty("SelectedClient", Hidden)!.SetValue(dialog, new ClientOption { Id = clientId, DisplayName = "Тестовый должник" });
            using (UiShot.Render(dialog, new UiSize(1024, 700)))
            {
            }
            await Call<object>(dialog, "LoadDebtorsAsync", CancellationToken.None);
            await Call<bool>(dialog, "LoadDebtSalesAsync", clientId, false);
            UiShot.Settle(4);
            UiRobot.Reset(dialog);
            UiRobot.WhenOpened<PosConfirmDialog>(d => UiDrive.Click(d, UiDrive.Find<Button>(d, "ConfirmButton")));
            using var guard = UiRobot.Guard(20000);
            await scenario(dialog, fake, clientId);
            UiRobot.Problems.Should().BeEmpty();
        }
        finally
        {
            UiRobot.CloseAll();
            try { dialog.Close(); } catch { /* уже закрыто */ }
            UiShot.Pump();
            UiRobot.Reset();
            typeof(DebtPaymentSettings).GetField("_loadedFor", StaticHidden)!.SetValue(null, null);
            typeof(DebtPaymentSettings).GetField("_lastOkUtc", StaticHidden)!.SetValue(null, DateTime.MinValue);
            companyProp.SetValue(null, savedCompany);
            (prefs.DebtPaymentOptions, prefs.DebtPaymentOptionsCompanyId, prefs.LastDebtPaymentMethod) = saved;
        }
    }

    private const string TransferredDeal = "{\"count\":1,\"next\":null,\"results\":[{\"id\":\"901\",\"kind\":\"debt\",\"title\":\"Долг\",\"sale\":null,\"amount\":\"11419.00\",\"remaining_debt\":\"11419.00\",\"created_at\":\"2026-10-01T09:00:00Z\"}]}";
    private const string NoDeals = "{\"count\":0,\"next\":null,\"results\":[]}";
    private const string Debtor = "[{\"client_id\":\"{id}\",\"id\":\"{id}\",\"full_name\":\"Тестовый должник\",\"debt_total\":\"11419.00\"}]";

    private static void PayAll(PayDebtDialog dialog)
    {
        UiShot.Settle(3);
        var button = UiDrive.Find<Button>(dialog, "PayAllButton");
        button.IsEffectivelyVisible.Should().BeTrue();
        UiDrive.Click(dialog, button);
    }

    [AvaloniaFact]
    public Task TransferredDealWithoutReceipt_IsListed_AndPaidByAmount() => Run(TransferredDeal, "[]", async (dialog, fake, clientId) =>
    {
        var row = dialog.DebtSales.Should().ContainSingle().Subject;
        row.FirstItemName.Should().StartWith("Долг без чека (перенос)");
        row.Amount.Should().Be(11419);
        UiDrive.Find<Button>(dialog, "PayAllButton").Content.Should().Be("Оплатить долг суммой");
        fake.Json("POST", "/api/main/clients/" + clientId + "/pay-debt/", 200, "{\"paid\":\"1000.00\",\"left\":\"10419.00\",\"applied\":[]}");

        // больше долга — отказ, на сервер ничего не уходит
        dialog.PayAllAmountText = "11419.01";
        PayAll(dialog);
        UiRobot.WaitFor(() => false, 300);
        dialog.ErrorMessage.Should().Contain("не может превышать");
        Posts(fake, clientId).Should().BeEmpty();

        dialog.PayAllAmountText = "1000";
        PayAll(dialog);
        UiRobot.WaitFor(() => Posts(fake, clientId).Count >= 1, 10000);
        var post = Posts(fake, clientId).Should().ContainSingle().Subject;
        post.Amount.Should().Be("1000.00");
        post.Method.Should().Be("cash");
        post.Key.Should().NotBeNullOrEmpty();
        await Task.CompletedTask;
    });

    [AvaloniaFact]
    public Task NoRowsAtAll_ServerSummaryHasDebt_ButtonPaysByAmount() => Run(NoDeals, Debtor, async (dialog, fake, clientId) =>
    {
        dialog.DebtSales.Should().BeEmpty();
        Get<double>(dialog, "ServerPayTotal").Should().Be(11419);
        Get<bool>(dialog, "ShowPayAllBlock").Should().BeTrue("платить есть чем и без строк");
        dialog.PayAllAmountText.Should().Be("11419,00");
        UiDrive.Find<Button>(dialog, "PayAllButton").Content.Should().Be("Оплатить долг суммой");
        UiDrive.AllText(dialog).Should().Contain("Долг клиента на сервере");
        fake.Json("POST", "/api/main/clients/" + clientId + "/pay-debt/", 200, "{\"paid\":\"11419.00\",\"left\":\"0.00\",\"applied\":[]}");
        PayAll(dialog);
        UiRobot.WaitFor(() => Posts(fake, clientId).Count >= 1, 10000);
        Posts(fake, clientId).Should().ContainSingle().Which.Amount.Should().Be("11419.00");
        await Task.CompletedTask;
    });

    [AvaloniaFact]
    public Task LostAnswer_RetrySendsTheSameKey() => Run(NoDeals, Debtor, async (dialog, fake, clientId) =>
    {
        fake.Json("POST", "/api/main/clients/" + clientId + "/pay-debt/", 500, "{\"detail\":\"сбой\"}");
        dialog.PayAllAmountText = "500";
        PayAll(dialog);
        var retry = typeof(PayDebtDialog).GetProperty("CanRetryUnknown", Hidden)!;
        UiRobot.WaitFor(() => Posts(fake, clientId).Count >= 1 && Get<bool>(dialog, "HasUnknownPayment") && (bool)retry.GetValue(dialog)!, 15000);
        var first = Posts(fake, clientId);
        first.Should().NotBeEmpty();
        first.Select(p => p.Key).Distinct().Should().ContainSingle();

        fake.Server.Reset(); // ответ теперь доходит; журнал чист — всё, что в нём появится, — это повтор
        fake.Json("POST", "/api/main/clients/" + clientId + "/pay-debt/", 200, "{\"paid\":\"500.00\",\"left\":\"10919.00\",\"applied\":[]}");
        typeof(PayDebtDialog).GetMethod("RetryUnknown_Click", Hidden)!.Invoke(dialog, [null, new Avalonia.Interactivity.RoutedEventArgs()]);
        UiRobot.WaitFor(() => Posts(fake, clientId).Count >= 1, 15000);
        var again = Posts(fake, clientId);
        again.Should().NotBeEmpty();
        again[0].Key.Should().Be(first[0].Key, "повтор после обрыва — тем же ключом, сервер не проведёт деньги дважды");
        again[0].Amount.Should().Be("500.00");
        await Task.CompletedTask;
    });
}
