using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-28, окно «Поделиться долгом»: флажки меняют текст, на 1024×600 кнопки видны и не налезают. Данные подставляются (сервер не нужен),
/// ничего не открывается и не отправляется. Снимки: %TEMP%\nurmarket-tests\ui-actual\debt-share-{тема}-{язык}-1024x600.png.</summary>
[Collection("UiScenarios")]
public sealed class DebtShareWindowUiTests
{
    public static IEnumerable<object[]> Cases() =>
        new[] { UiTheme.Light, UiTheme.Dark }.SelectMany(t => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz }.Select(l => new object[] { t, l }));

    private static DebtShareData Data(bool complete = true, bool known = true) => new(
        Enumerable.Range(1, 12).Select(i => new DebtShareRow("s" + i,
            new DebtShareText.Receipt((100 + i).ToString(), new DateTime(2026, 11, i), 1000m, 100m * i), known || i != 2)).ToList(),
        complete, "ru", false);

    private static Task<JsonElement> Sale(string id, CancellationToken ct) =>
        Task.FromResult(JsonDocument.Parse($$"""{"id":"{{id}}","items":[{"name":"Товар {{id}}","product_name":"Товар {{id}}","quantity":"2"}]}""").RootElement.Clone());

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static List<CheckBox> Receipts(Window window) =>
        window.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Name != "DebtShareGeneral").ToList();

    private static DebtShareWindow Open(DebtShareData data, string? phone = "0700 123 456")
    {
        var window = new DebtShareWindow("c1", "Айбек Асанов", phone, _ => Task.FromResult(data), Sale);
        using (UiShot.Render(window, new UiSize(1024, 600)))
        {
        }
        UiShot.Settle(6);
        return window;
    }

    [AvaloniaFact]
    public async Task Checkboxes_change_the_message()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Open(Data());
        try
        {
            var general = Named<CheckBox>(window, "DebtShareGeneral");
            var preview = Named<SelectableTextBlock>(window, "DebtSharePreview");
            general.IsChecked.Should().BeTrue("по умолчанию — общий долг");
            preview.Text.Should().Contain("Общий долг: 7 800,00 сом").And.Contain("Долг с 01.11.2026");

            var boxes = Receipts(window);
            boxes.Should().HaveCount(12);
            boxes[0].IsChecked = true;
            UiShot.Settle(6);
            general.IsChecked.Should().BeFalse();
            preview.Text.Should().Contain("Чек №101").And.Contain("• Товар s1 × 2").And.Contain("Итого к оплате: 100,00 сом").And.NotContain("№102");

            boxes[1].IsChecked = true;
            UiShot.Settle(6);
            preview.Text.Should().Contain("Чек №101").And.Contain("Чек №102").And.Contain("Итого к оплате: 300,00 сом");

            boxes[0].IsChecked = false;
            boxes[1].IsChecked = false;
            UiShot.Settle(3);
            Named<Button>(window, "DebtShareCopy").IsEnabled.Should().BeFalse("ничего не выбрано");
            Named<Button>(window, "DebtShareWhatsApp").IsEnabled.Should().BeFalse();

            Named<Button>(window, "DebtShareAll").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            boxes.Should().OnlyContain(b => b.IsChecked == true);
            preview.Text.Should().Contain("Итого к оплате: 7 800,00 сом");

            general.IsChecked = true;
            UiShot.Settle(3);
            boxes.Should().OnlyContain(b => b.IsChecked == false);
            preview.Text.Should().Contain("Общий долг");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Unknown_balance_blocks_general_debt_and_no_phone_blocks_whatsapp()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Open(Data(known: false), phone: "");
        try
        {
            Named<CheckBox>(window, "DebtShareGeneral").IsEnabled.Should().BeFalse();
            var boxes = Receipts(window);
            boxes[1].IsEnabled.Should().BeFalse("остаток не получен");
            boxes[0].IsChecked = true;
            UiShot.Settle(3);
            Named<Button>(window, "DebtShareCopy").IsEnabled.Should().BeTrue();
            Named<Button>(window, "DebtShareTelegram").IsEnabled.Should().BeTrue();
            Named<Button>(window, "DebtShareWhatsApp").IsEnabled.Should().BeFalse("нет номера");
            Named<Button>(window, "DebtShareSystem").IsVisible.Should().BeFalse("только Android");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    private static bool IsShare(Button b) => b.GetType().Name == "DebtShareButton";

    /// <summary>Значок виден, внутри окна и стоит сразу справа от имени клиента, на одной высоте с ним.</summary>
    private static void NextToName(Window window, string name, string tag)
    {
        var buttons = window.GetVisualDescendants().OfType<Button>()
            .Where(b => IsShare(b) && b.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(b) ?? "").Contains(name)).ToList();
        buttons.Should().NotBeEmpty(tag);
        foreach (var button in buttons)
        {
            var text = ((Panel)button.Parent!).Children.OfType<TextBlock>().Single();
            var b = new Rect(button.TranslatePoint(default, window)!.Value, button.Bounds.Size);
            var t = new Rect(text.TranslatePoint(default, window)!.Value, text.Bounds.Size);
            (b.X - t.Right).Should().BeInRange(0, 8, "значок сразу справа от имени " + tag);
            Math.Abs(b.Center.Y - t.Center.Y).Should().BeLessThan(3, tag);
            b.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, tag);
        }
    }

    private static void Save(Window window, string file)
    {
        using var shot = UiShot.Render(window);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, file), data.ToArray());
    }

    [AvaloniaFact]
    public async Task ShareIcon_IsRightAfterTheName_InDebts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new DebtsWindow();
        try
        {
            var view = (DebtsView)window.Content!;
            var type = typeof(DebtsView);
            var saleType = type.GetNestedType("DebtSale", BindingFlags.NonPublic)!;
            var debtorType = type.GetNestedType("Debtor", BindingFlags.NonPublic)!;
            var sales = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(saleType))!;
            sales.Add(Activator.CreateInstance(saleType, "s1", "101", DateTime.Now.AddDays(-3), "Товар", 500m, 0m, 500m, "Кассир", "Касса", false, false));
            var debtors = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(debtorType))!;
            const string name = "Айбек Асанов Очень Длинное Отчество Бакытбекович Жолдошбеков";
            debtors.Add(Activator.CreateInstance(debtorType, "c1", name, "", sales));
            type.GetField("_loadStarted", Hidden)!.SetValue(view, true);
            type.GetField("_debtors", Hidden)!.SetValue(view, debtors);

            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            type.GetMethod("Render", Hidden)!.Invoke(view, null);
            UiShot.Settle(6);

            NextToName(window, name, "Долги");
            Save(window, "debt-share-icon-debts-1024x600.png");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ShareIcon_IsRightAfterTheName_InClientListAndCard()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = (ClientsWindow)TestHost.Services.GetService(typeof(ClientsWindow))!;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            UiShot.Settle(10, 30);
            var rows = (List<ClientRow>)typeof(ClientsWindow).GetField("_allClients", Hidden)!.GetValue(window)!;
            rows.Clear();
            var debtor = new ClientRow { Id = "c1", FullName = "Айбек Асанов", Phone = "0700 123 456", Debt = 500, DebtSalesCount = 1, DebtUnknown = false };
            rows.Add(debtor);
            rows.Add(new ClientRow { Id = "c2", FullName = "Мээрим Без Долга", DebtUnknown = false });
            typeof(ClientsWindow).GetMethod("ApplyFilter", Hidden)!.Invoke(window, null);
            UiShot.Settle(6, 30);

            NextToName(window, "Айбек Асанов", "список клиентов");
            window.GetVisualDescendants().OfType<Button>().Where(b => IsShare(b) && b.IsEffectivelyVisible).Should().HaveCount(1, "без долга значка нет");
            Save(window, "debt-share-icon-clients-1024x600.png");

            typeof(ClientsWindow).GetProperty("SelectedClient", BindingFlags.Public | Hidden)!.SetValue(window, debtor);
            typeof(ClientsWindow).GetMethod("UpdateCardDebt", Hidden)!.Invoke(window, null);
            UiShot.Settle(6, 30);
            NextToName(window, "Айбек Асанов", "карточка клиента");
            window.FindControl<Button>("CardShareButton")!.IsEffectivelyVisible.Should().BeTrue();
            Save(window, "debt-share-icon-card-1024x600.png");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Fits1024x600_WithoutOverlap(UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        // Хук Android (внутренний класс) — отражением: самый тесный низ — с кнопкой «Поделиться…».
        var share = typeof(DebtShareWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Services.PlatformLauncher")!.GetProperty("AndroidShareText")!;
        var saved = share.GetValue(null);
        share.SetValue(null, (Func<string, bool>)(_ => true));
        var window = Open(Data());
        try
        {
            var buttons = window.GetVisualDescendants().OfType<Button>()
                .Where(b => b is not CheckBox && b.IsEffectivelyVisible && b.Name is { } n && n.StartsWith("DebtShare", StringComparison.Ordinal)).ToList();
            buttons.Should().HaveCount(5);
            var rects = buttons.Select(b => (b.Name, Rect: new Rect(b.TranslatePoint(default, window)!.Value, b.Bounds.Size))).ToList();
            foreach (var (name, rect) in rects)
            {
                rect.X.Should().BeGreaterThanOrEqualTo(0, name);
                rect.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, name);
                rect.Bottom.Should().BeLessThanOrEqualTo(window.Bounds.Height + 0.5, name);
                window.Bounds.Height.Should().BeLessThanOrEqualTo(600);
            }
            for (var i = 0; i < rects.Count; i++)
                for (var j = i + 1; j < rects.Count; j++)
                    rects[i].Rect.Deflate(0.5).Intersects(rects[j].Rect.Deflate(0.5)).Should().BeFalse($"{rects[i].Name} и {rects[j].Name}");

            var code = lang == AppLanguage.Kyrgyz ? "ky" : "ru";
            var clipped = TextClipChecker.Find(window, "debt-share", code);
            clipped.Should().BeEmpty(string.Join("; ", clipped.Select(v => v.Detail)));

            using var shot = UiShot.Render(window);
            using var image = SKImage.FromBitmap(shot);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"debt-share-{theme.ToString().ToLowerInvariant()}-{code}-1024x600.png"), data.ToArray());
        }
        finally
        {
            share.SetValue(null, saved);
            window.Close();
            UiShot.Pump();
        }
    }
}
