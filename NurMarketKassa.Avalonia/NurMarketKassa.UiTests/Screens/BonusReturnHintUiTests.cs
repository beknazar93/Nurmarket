using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-29 (ответ Умара: баллы при возврате сервер считает сам): настоящее окно возврата в Avalonia.Headless против поддельного NurCRM. Чек с bonus_return_preview — под заголовком
/// чека подсказка «Вернётся клиенту: ≈ N баллов; снимется начисленных: ≈ M» по отмеченным строкам (сумма возврата × *_per_som), пересчитывается при изменении количества и попадает
/// в подтверждение возврата; чек без поля — подсказки нет (и прежней строки «Бонусы клиента» по журналу кассы тоже: она — только для старого сервера без поля).</summary>
[Collection("UiScenarios")]
public sealed class BonusReturnHintUiTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;

    public BonusReturnHintUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
    }

    public void Dispose() => PosApp.ActiveShiftId = _savedShift;

    private static string Row(string id, int number, string total) =>
        "{\"id\":\"" + id + "\",\"number\":" + number + ",\"status\":\"paid\",\"return_status\":\"none\",\"total\":\"" + total + "\",\"payment_method\":\"cash\""
        + ",\"created_at\":\"" + DateTimeOffset.Now.AddMinutes(-number).ToString("O") + "\",\"first_item_name\":\"Клей\",\"user_display\":\"Айбек\"}";

    private static string Sale(string id, int number, string? preview) =>
        "{\"id\":\"" + id + "\",\"number\":" + number + ",\"status\":\"paid\",\"return_status\":\"none\",\"payment_method\":\"cash\",\"total\":\"1000.00\","
        + "\"created_at\":\"" + DateTimeOffset.Now.AddMinutes(-number).ToString("O") + "\"," + (preview is null ? "" : "\"bonus_return_preview\":" + preview + ",")
        + "\"items\":[{\"id\":\"" + id + "-1\",\"product_id\":\"p-1\",\"name\":\"Клей\",\"quantity\":\"4\",\"unit_price\":\"250\",\"total\":\"1000\",\"returnable_qty\":4}]}";

    private const string Preview = "{\"bonus_return_left\":\"30.00\",\"bonus_revert_left\":\"10.00\",\"bonus_return_per_som\":\"0.03\",\"bonus_revert_per_som\":\"0.01\"}";

    private static async Task LoginAsync()
    {
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        await api.LoginAsync("cashier@test.kg", "12345678");
    }

    private static void WaitFor(Func<bool> condition, int ms = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < deadline)
            UiShot.Settle(1, 30);
    }

    private static Task OpenAsync(ReturnSaleDialog dialog, string saleId) =>
        (Task)typeof(ReturnSaleDialog).GetMethod("OpenSaleByIdAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(dialog, [saleId])!;

    private static Task<string> ConfirmTextAsync(ReturnSaleDialog dialog, string saleId, decimal amount, bool reversesLoyalty) =>
        (Task<string>)typeof(ReturnSaleDialog).GetMethod("ExpectedPayoutTextAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(dialog, [saleId, amount, reversesLoyalty])!;

    [AvaloniaFact]
    public async Task ReturnDialog_BonusHint_FollowsSelectionAndQuantity_AndIsInConfirmation()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, "{\"count\":2,\"next\":null,\"previous\":null,\"results\":[" + Row("s-b1", 7001, "1000.00") + "," + Row("s-b2", 7002, "1000.00") + "]}");
        UiFake.Server.Json("GET", "/api/main/pos/sales/s-b1/", 200, Sale("s-b1", 7001, Preview));
        UiFake.Server.Json("GET", "/api/main/pos/sales/s-b2/", 200, Sale("s-b2", 7002, null));
        await LoginAsync();
        var dialog = new ReturnSaleDialog();
        try
        {
            UiShot.Render(dialog, new UiSize(1366, 768));
            WaitFor(() => dialog.Sales.Count == 2);
            await OpenAsync(dialog, "s-b1");
            UiShot.Settle(4, 30);

            var hint = dialog.FindControl<TextBlock>("BonusReturnHintText")!;
            dialog.Lines.Should().HaveCount(1);
            hint.IsVisible.Should().BeFalse("ничего не отмечено — подсказки нет");

            dialog.Lines[0].IsSelected = true;
            UiShot.Settle(3, 30);
            hint.IsVisible.Should().BeTrue();
            hint.Text.Should().Be("Вернётся клиенту: ≈ 30 баллов; снимется начисленных: ≈ 10", "вся строка = весь остаток чека (1000 сом × per_som)");

            dialog.Lines[0].ReturnQuantity = 2; // половина строки → 500 сом
            UiShot.Settle(3, 30);
            hint.Text.Should().Be("Вернётся клиенту: ≈ 15 баллов; снимется начисленных: ≈ 5", "после правки количества подсказка пересчитана");

            var confirm = await ConfirmTextAsync(dialog, "s-b1", 500m, reversesLoyalty: false);
            confirm.Should().Contain("Вернётся клиенту: ≈ 15 баллов; снимется начисленных: ≈ 5", "та же подсказка — в подтверждении возврата");

            dialog.Lines[0].IsSelected = false;
            UiShot.Settle(3, 30);
            hint.IsVisible.Should().BeFalse("отметку сняли — подсказки нет");

            // чек без поля bonus_return_preview: подсказки нет, и строки «Бонусы клиента» по журналу кассы тоже нет
            await OpenAsync(dialog, "s-b2");
            UiShot.Settle(4, 30);
            dialog.Lines[0].IsSelected = true;
            UiShot.Settle(3, 30);
            hint.IsVisible.Should().BeFalse("поле необязательное: нет его — нет подсказки");
            (await ConfirmTextAsync(dialog, "s-b2", 1000m, reversesLoyalty: true)).Should().NotContain("Вернётся клиенту");
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-26 (живая проверка кассы, К6): до выбора чека «Все» и «Снять» недоступны (отмечать нечего), после выбора — доступны;
    /// у каждой кнопки «Выбрать» своё имя «Выбрать чек №» для диктора и автоматизации.</summary>
    [AvaloniaFact]
    public async Task ReturnDialog_MarkButtons_DisabledUntilReceiptChosen_AndSelectButtonsHaveNames()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, "{\"count\":1,\"next\":null,\"previous\":null,\"results\":[" + Row("s-k6", 7101, "1000.00") + "]}");
        UiFake.Server.Json("GET", "/api/main/pos/sales/s-k6/", 200, Sale("s-k6", 7101, null));
        await LoginAsync();
        var dialog = new ReturnSaleDialog();
        try
        {
            UiShot.Render(dialog, new UiSize(1366, 768));
            WaitFor(() => dialog.Sales.Count == 1);
            UiShot.Settle(3, 30);
            var all = dialog.FindControl<Button>("SelectAllButton")!;
            var clear = dialog.FindControl<Button>("ClearSelectionButton")!;
            all.IsEnabled.Should().BeFalse("чек ещё не выбран — отмечать нечего");
            clear.IsEnabled.Should().BeFalse();
            var row = dialog.FilteredSales.Single();
            row.SelectAutomationName.Should().Be("Выбрать чек " + row.DisplayNumber).And.Contain("7101");

            await OpenAsync(dialog, "s-k6");
            UiShot.Settle(4, 30);
            dialog.Lines.Should().HaveCount(1);
            all.IsEnabled.Should().BeTrue("в выбранном чеке есть что вернуть");
            clear.IsEnabled.Should().BeTrue();
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }
}
