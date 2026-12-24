using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-24 (баг от Умара, аудит владельца №12): «Закупки» → возврат поставщику — весовое количество (1,250) вводится и уходит на сервер строкой «1.250»,
/// у штучного товара дробь не принимается (сервер дал бы 400). Окно на 1024×600 (ru, ky): поле количества и подписи не обрезаны. Поддельный сервер (WireMock).</summary>
[Collection("UiScenarios")]
public sealed class SupplierReturnWeightQtyUiTests : IDisposable
{
    public SupplierReturnWeightQtyUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose() => ModalShell.WorkingAreaForTests = null;

    private static Window Owner(int width, int height)
    {
        var owner = new Window();
        using var _ = UiShot.Render(owner, new UiSize(width, height));
        owner.Show();
        return owner;
    }

    private static void WaitFor(Func<bool> condition, int ms = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < deadline)
            UiShot.Settle(2);
    }

    private static Button ButtonByLabel(Window w, string label) =>
        w.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && UiDrive.LabelOf(b) is { } t && t.Contains(label, StringComparison.OrdinalIgnoreCase));

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, "Оформить возврат", "целое число")]
    [InlineData(AppLanguage.Kyrgyz, "Кайтарууну тариздөө", "бүтүн сан")]
    public async Task WeighedQty_GoesAsThreeDecimals_PieceStaysWhole_Fits1024x600(AppLanguage lang, string saveLabel, string wholeHint)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UiFake.Server.Json("GET", "/api/main/clients/", 200, "{\"results\":[{\"id\":\"sup-1\",\"full_name\":\"Поставщик А\"}]}");
        UiFake.Server.Json("GET", "/api/main/suppliers/sup-1/products/", 200,
            "[{\"id\":\"p-kg\",\"name\":\"Говядина\",\"unit\":\"кг\",\"purchase_price\":\"500.00\",\"quantity\":\"2.500\"}," +
            "{\"id\":\"p-pc\",\"name\":\"Хлеб\",\"unit\":\"шт\",\"purchase_price\":\"30.00\",\"quantity\":\"5\"}]");
        UiFake.Server.Json("GET", "/api/main/clients/sup-1/kpis/", 200, "{\"debt\":{\"amount\":\"1000.00\",\"count\":1}}"); // долг есть — зачёт в долг (касса не нужна)
        UiFake.Server.Server.Given(Request.Create().WithPath("/api/main/suppliers/sup-1/returns/").UsingPost()).AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(201).WithHeader("Content-Type", "application/json").WithBody("{\"id\":\"ret-w\"}"));
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("owner@test.kg", "12345678");
        var owner = Owner(1024, 600);
        var dialog = new SupplierReturnDialog();
        try
        {
            dialog.ApplyPreset([("p-kg", "Говядина", 1.25), ("p-pc", "Хлеб", 2)], "defect");
            ModalShell.WorkingAreaForTests = new Size(1024, 600);
            _ = dialog.ShowDialog<bool>(owner);
            UiShot.Settle(6);
            var supplier = dialog.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible);
            WaitFor(() => supplier.ItemCount > 0);
            supplier.SelectedIndex = 0;
            TextBox QtyOf(string name) => dialog.GetVisualDescendants().OfType<TextBox>()
                .First(t => (Avalonia.Automation.AutomationProperties.GetName(t) ?? "").EndsWith(name, StringComparison.Ordinal));
            WaitFor(() => dialog.GetVisualDescendants().OfType<TextBox>().Count(t => (Avalonia.Automation.AutomationProperties.GetName(t) ?? "").EndsWith("Хлеб", StringComparison.Ordinal)) == 1, 6000);
            UiShot.Settle(4);

            var kg = QtyOf("Говядина");
            var pc = QtyOf("Хлеб");
            kg.Watermark.Should().Be("0,000", "кг — дробь до 3 знаков");
            pc.Watermark.Should().Be("0", "штучный — целое");
            kg.Text = "1,250";
            pc.Text = "1,5";
            UiShot.Settle(3);

            // 1024×600: подписи и поле количества не обрезаны
            TextClipChecker.Find(dialog, "supret-weight@1024x600", lang == AppLanguage.Kyrgyz ? "ky" : "ru").Should().BeEmpty();

            // штучный «1,5» — ошибка до отправки, запроса нет
            UiDrive.Click(dialog, ButtonByLabel(dialog, saveLabel));
            WaitFor(() => dialog.ErrorTextForTests.Length > 0);
            dialog.ErrorTextForTests.Should().Contain(wholeHint).And.Contain("Хлеб");
            UiFake.Server.Server.LogEntries.Should().NotContain(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path == "/api/main/suppliers/sup-1/returns/");

            // целое у штучного — уходит: весовое «1.250» (точка, 3 знака), штучное «2»
            pc.Text = "2";
            UiShot.Settle(2);
            UiDrive.Click(dialog, ButtonByLabel(dialog, saveLabel));
            WaitFor(() => UiFake.Server.Server.LogEntries.Any(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path == "/api/main/suppliers/sup-1/returns/"), 8000);
            var post = UiFake.Server.Server.LogEntries.Last(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path == "/api/main/suppliers/sup-1/returns/");
            using var doc = JsonDocument.Parse(post.RequestMessage.Body!);
            var items = doc.RootElement.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("product_id").GetString()!, i => i.GetProperty("qty").GetString());
            items["p-kg"].Should().Be("1.250");
            items["p-pc"].Should().Be("2");
        }
        finally
        {
            dialog.Close();
            owner.Close();
            UiShot.Pump();
        }
    }
}
