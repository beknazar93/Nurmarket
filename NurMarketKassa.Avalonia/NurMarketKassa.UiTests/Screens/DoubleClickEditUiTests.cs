using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (двойной щелчок / двойное касание по записи списка открывает правку): поставщик в списке «Поставщики» → окно реквизитов;
/// товар на вкладке «Товары» карточки поставщика → карточка товара, только с правом «Склад: редактирование».</summary>
[Collection("UiScenarios")]
public sealed class DoubleClickEditUiTests : IDisposable
{
    public DoubleClickEditUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        ReceivingCardEditor.CanEditOverride = null;
        ReceivingCardEditor.EditorOverride = null;
        UiFake.Reset();
        UiShot.Pump();
    }

    private static void Server()
    {
        var fake = UiFake.Server;
        fake.Server.ResetMappings();
        fake.StubLogin();
        fake.StubProfile();
        fake.StubProducts();
        fake.Json("GET", "/api/main/clients/", 200, "{\"count\":1,\"results\":[{\"id\":\"sa\",\"full_name\":\"Альфа\",\"phone\":\"+996700000001\"}]}");
        fake.Json("GET", "/api/main/clients/sa/kpis/", 200, "{\"debt\":{\"amount\":\"0\",\"count\":0},\"prepayment\":{\"amount\":\"0\",\"count\":0},\"sale\":{\"amount\":\"0\",\"count\":0}}");
        fake.Json("GET", "/api/main/clients/sa/deals/", 200, "{\"results\":[]}");
        fake.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"results\":[]}");
        fake.Json("GET", "/api/main/suppliers/sa/products/", 200,
            "{\"count\":1,\"results\":[{\"id\":\"dbl-p1\",\"name\":\"Сок двойной щелчок\",\"code\":\"77\",\"price\":\"90.00\",\"purchase_price\":\"60.00\",\"quantity\":\"5\"}]}");
    }

    private static void Wait(Func<bool> condition, int ms = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < deadline)
            UiShot.Settle(1, 30);
    }

    private static Point Centre(Window w, Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;

    private static void DoubleClick(Window w, Point p)
    {
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        UiShot.Pump();
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        UiShot.Settle(3, 30);
    }

    [AvaloniaFact]
    public async Task DoubleClickOnASupplierOpensTheEditDialog_ASingleClickOnlyTheCard()
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Reset();
        Server();
        var window = new SuppliersWindow();
        window.AsOwnerSection();
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768)))
            {
                Button? Row() => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("sup-row"));
                Wait(() => Row() is not null);
                var point = Centre(window, Row()!);

                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                UiShot.Settle(3, 30);
                window.GetVisualDescendants().OfType<SupplierCardView>().Should().ContainSingle();
                window.OwnedWindows.Should().BeEmpty("один щелчок — только карточка");

                // назад к списку и двойной щелчок (пауза дольше срока двойного нажатия, чтобы щелчки не склеились с прошлым)
                var back = window.GetVisualDescendants().OfType<Button>().First(b => UiDrive.LabelOf(b)?.StartsWith("← Все", StringComparison.Ordinal) == true);
                await Task.Delay(700);
                UiDrive.Click(window, back);
                Wait(() => Row() is not null);
                await Task.Delay(700);
                DoubleClick(window, Centre(window, Row()!));

                Wait(() => window.OwnedWindows.Count > 0, 5000);
                window.OwnedWindows.Select(w => w.GetType().Name).Should().ContainSingle().Which.Should().Be("SupplierEditDialog");
                foreach (var dialog in window.OwnedWindows.ToList())
                    dialog.Close();
                UiShot.Pump();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoubleClickOnASupplierProductOpensTheProductCard_OnlyWithTheRight(bool canEdit)
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Reset();
        Server();
        var saved = CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Add(new CatalogProductTileVm("dbl-p1", "Сок двойной щелчок", "90.00 сом", false) { Unit = "шт", Quantity = 5, PurchasePrice = 60 });
        var opened = new List<string>();
        ReceivingCardEditor.CanEditOverride = () => canEdit;
        ReceivingCardEditor.EditorOverride = before =>
        {
            opened.Add(before.Id);
            return Task.FromResult<CatalogProductTileVm?>(new CatalogProductTileVm(before.Id, "Сок переименован", "95.00 сом", false) { Unit = "шт", Quantity = 5, PurchasePrice = 60 });
        };
        var window = new SuppliersWindow();
        window.AsOwnerSection();
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768)))
            {
                Button? Row() => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("sup-row"));
                Wait(() => Row() is not null);
                UiDrive.Click(window, Row()!);
                Button? Tab() => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && UiDrive.LabelOf(b)?.StartsWith("Товары", StringComparison.Ordinal) == true);
                Wait(() => Tab() is not null);
                await Task.Delay(700);
                UiDrive.Click(window, Tab()!);
                Wait(() => UiDrive.AllText(window).Contains("Сок двойной щелчок"));
                var name = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text?.StartsWith("Сок двойной щелчок", StringComparison.Ordinal) == true);
                await Task.Delay(700);

                DoubleClick(window, Centre(window, name));

                if (canEdit)
                {
                    Wait(() => UiDrive.AllText(window).Contains("Сок переименован"), 5000);
                    opened.Should().Equal("dbl-p1");
                    UiDrive.AllText(window).Should().Contain("Сок переименован");
                }
                else
                {
                    opened.Should().BeEmpty("без права редактировать склад карточка не открывается");
                }
            }
        }
        finally
        {
            window.Close();
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(saved);
        }
    }
}
