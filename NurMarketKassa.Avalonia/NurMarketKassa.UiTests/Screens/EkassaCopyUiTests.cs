using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04: «Копия фискального чека» в «Истории чеков»: кнопка только у чека, пробитого в eKassa; с возвратом — выбор «продажа / возврат»;
/// сервер только читается. Печать чеков в тесте выключена — на принтер ничего не уходит. Все данные вымышленные.
/// Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\ekassa-copy-*.png.</summary>
[Collection("UiScenarios")]
public sealed class EkassaCopyUiTests : IDisposable
{
    private readonly string? _shift = PosApp.ActiveShiftId;
    private readonly bool _receipts = UserPreferences.Instance.ReceiptEnabled;

    public EkassaCopyUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        PosApp.ActiveShiftId = _shift;
        UserPreferences.Instance.ReceiptEnabled = _receipts;
    }

    public static IEnumerable<object[]> Cases() =>
        new (int W, int H)[] { (1024, 600), (1366, 768) }
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz }.Select(l => new object[] { s.W, s.H, l }));

    private static void Wait(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            Thread.Sleep(50);
            UiShot.Pump();
        }
    }

    private static string Row(string id, string number, DateTime at) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = id, ["number"] = number, ["status"] = "paid", ["total"] = "100.00", ["payment_method"] = "cash",
            ["created_at"] = at.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), ["first_item_name"] = "Хлеб",
        });

    private static void Detail(string id, string extra) => UiFake.Server.Json("GET", $"/api/main/pos/sales/{id}/", 200,
        "{\"id\":\"" + id + "\",\"status\":\"paid\",\"total\":\"100.00\",\"payment_method\":\"cash\",\"items\":[{\"id\":\"l1\",\"product_name\":\"Хлеб\",\"quantity\":1,\"unit_price\":100,\"line_total\":100}]"
        + extra + "}");

    private static void Save(Window window, string name)
    {
        using var shot = UiShot.Render(window);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "ekassa-copy-" + name + ".png"), data.ToArray());
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Copy_button_only_for_punched_receipts_fits_and_only_reads(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UiFake.Reset();
        PosApp.ActiveShiftId = null;
        UserPreferences.Instance.ReceiptEnabled = false; // принтер в тесте не трогаем

        var at = DateTime.Today.AddHours(11);
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, "{\"count\":3,\"next\":null,\"previous\":null,\"results\":["
            + Row("sale-k1", "000901", at.AddMinutes(3)) + "," + Row("sale-k2", "000902", at.AddMinutes(2)) + "," + Row("sale-k3", "000903", at.AddMinutes(1)) + "]}");
        Detail("sale-k1", ",\"ekassa\":{\"status\":\"ok\",\"fd_number\":1234}");
        Detail("sale-k2", ",\"ekassa\":{\"status\":\"ok\"},\"ekassa_fiscal\":{\"returns\":{\"r1\":{\"status\":\"ok\",\"fd_number\":1240,\"receipt_txt\":\"ВОЗВРАТ\"}}}");
        Detail("sale-k3", "");
        UiFake.Server.Json("GET", "/api/main/pos/sales/sale-k1/receipt/", 200, "{\"ekassa\":{\"status\":\"ok\"},\"receipt_text\":\"ФИСКАЛЬНЫЙ ЧЕК\"}");

        var tag = $"{width}x{height} {lang}";
        var slug = $"{(lang == AppLanguage.Kyrgyz ? "ky" : "ru")}-{width}x{height}";
        var window = new ReceiptHistoryWindow();
        try
        {
            UiShot.Render(window, new UiSize(width, height));
            var list = UiDrive.Find<ListBox>(window, "ReceiptsList");
            Wait(() => list.ItemCount == 3);
            list.ItemCount.Should().Be(3, tag);

            list.SelectedIndex = 0;
            Wait(() => Copy(window) is { IsVisible: true });
            UiShot.Settle(6);
            var button = Copy(window)!;
            button.IsVisible.Should().BeTrue(tag);
            button.Flyout.Should().BeNull("один пробитый чек — печать сразу");
            button.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, tag);
            TextClipChecker.Find(window, "ekassa-copy", lang == AppLanguage.Kyrgyz ? "ky" : "ru")
                .Where(v => v.Detail.Contains("FiscalCopy") || v.Detail.Contains("фискал", StringComparison.OrdinalIgnoreCase))
                .Should().BeEmpty($"текст не обрезан ({tag})");
            Save(window, slug);

            UiFake.Server.Server.ResetLogEntries();
            var message = UiDrive.Find<TextBlock>(window, "ActionMessage");
            UiDrive.Click(window, button);
            Wait(() => message.Text?.Contains(Tr.T("выключена", "өчүрүлгөн", "turned off", "kapalı", "o'chirilgan")) == true);
            message.Text.Should().Contain(Tr.T("выключена", "өчүрүлгөн", "turned off", "kapalı", "o'chirilgan"), "чек получен и ушёл в печать, а печать в тесте выключена");
            UiFake.Server.Server.LogEntries.Should().OnlyContain(e => e.RequestMessage!.Method == "GET", "копия только читает");

            list.SelectedIndex = 1;
            Wait(() => Copy(window) is { IsVisible: true, Flyout: not null });
            Copy(window)!.Flyout.Should().NotBeNull("есть фискальный возврат — выбор «продажа / возврат»");

            list.SelectedIndex = 2;
            Wait(() => UiDrive.Find<ContentControl>(window, "ReceiptPaperHost").IsVisible);
            UiShot.Settle(6);
            Copy(window)!.IsVisible.Should().BeFalse("чек не пробит — копировать нечего");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static Button? Copy(Window window) => UiDrive.Find<Button>(window, "FiscalCopyButton");
}
