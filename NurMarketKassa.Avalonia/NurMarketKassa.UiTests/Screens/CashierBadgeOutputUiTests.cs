using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-01 (1.18.0): окно «QR для входа» — «Напечатать…» (лист A4 / чековая лента), «Отправить…» (PDF, картинка в буфер, папка). Кнопки есть, без QR неактивны с подсказкой
/// «Сначала выпустите QR», после выпуска активны; действия идут через подмены (настоящий принтер, диалог файла и буфер не нужны); ошибка принтера — сообщение под полем, не падение;
/// в карточке для печати — только имя, роль, магазин, срок и QR. Окно не создаёт файлов без явного «Сохранить».</summary>
[Collection("UiScenarios")]
public sealed class CashierBadgeOutputUiTests : IDisposable
{
    private static readonly Type WindowType = typeof(LoginWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Settings.CashierBadgeWindow")!;
    private const string Code = "NMBADGE:v1:a1b2c3d4e5f6:00112233445566778899aabbccddeeff";
    private const BindingFlags Inst = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    private const BindingFlags Stat = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    public CashierBadgeOutputUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        foreach (var f in new[] { "PickPrinterOverride", "SavePathOverride", "PrintRibbonOverride", "PrintA4Override", "CopyImageOverride" })
            WindowType.GetField(f, Stat)!.SetValue(null, null);
    }

    internal static Window Create(bool issued)
    {
        var window = (Window)Activator.CreateInstance(WindowType, "badge-ui-42", "Кассир Тест", "kassir@nbs.kg")!;
        if (issued)
            Issue(window);
        return window;
    }

    /// <summary>Как после «Выпустить QR»: код в окне, QR виден, кнопки действий обновлены.</summary>
    internal static void Issue(Window window)
    {
        WindowType.GetField("_code", Inst)!.SetValue(window, Code);
        WindowType.GetField("_issuedUntil", Inst)!.SetValue(window, (DateTimeOffset?)new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero));
        ((Control)WindowType.GetField("_qrFrame", Inst)!.GetValue(window)!).IsVisible = true;
        WindowType.GetMethod("RefreshOutputs", Inst)!.Invoke(window, null);
    }

    private static T Field<T>(Window w, string name) => (T)WindowType.GetField(name, Inst)!.GetValue(w)!;

    private static Task Call(Window w, string method, params object[] args) => (Task)WindowType.GetMethod(method, Inst)!.Invoke(w, args)!;

    private static void SetHook(string name, object? value) => WindowType.GetField(name, Stat)!.SetValue(null, value);

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public void Buttons_AreDisabledWithoutQr_WithHint_AndEnabledAfterIssue(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = Create(issued: false);
        try
        {
            window.Show();
            UiShot.Settle(5);
            var save = Field<Button>(window, "_save");
            var print = Field<Button>(window, "_print");
            var send = Field<Button>(window, "_send");
            foreach (var b in new[] { save, print, send })
            {
                b.IsEffectivelyVisible.Should().BeTrue($"кнопка «{b.Content}» есть ({lang})");
                b.IsEnabled.Should().BeFalse($"без QR «{b.Content}» неактивна ({lang})");
                (ToolTip.GetTip(b) as string).Should().NotBeNullOrWhiteSpace($"подсказка «Сначала выпустите QR» ({lang})");
                ToolTip.GetShowOnDisabled(b).Should().BeTrue();
            }
            var hint = (string)ToolTip.GetTip(print)!;
            Issue(window);
            UiShot.Settle(3);
            foreach (var b in new[] { save, print, send })
            {
                b.IsEnabled.Should().BeTrue($"после выпуска «{b.Content}» активна ({lang})");
                ((string)ToolTip.GetTip(b)!).Should().NotBe(hint, "после выпуска — другая подсказка, не «сначала выпустите»");
            }
            // меню: «Напечатать…» — лист A4 и чековая лента; «Отправить…» — два PDF, картинка, папка; подписи непустые на всех языках
            var printItems = ((MenuFlyout)print.Flyout!).Items.OfType<MenuItem>().ToList();
            printItems.Count.Should().Be(2);
            var sendItems = ((MenuFlyout)send.Flyout!).Items.OfType<MenuItem>().ToList();
            sendItems.Count.Should().Be(4);
            foreach (var item in printItems.Concat(sendItems))
                (item.Header as string).Should().NotBeNullOrWhiteSpace();
            sendItems[3].IsEnabled.Should().BeFalse("«Открыть папку» — только после сохранения файла");
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public async Task RevokeLikeState_DisablesButtonsAgain()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create(issued: true);
        try
        {
            WindowType.GetField("_code", Inst)!.SetValue(window, null);
            WindowType.GetMethod("RefreshOutputs", Inst)!.Invoke(window, null);
            Field<Button>(window, "_print").IsEnabled.Should().BeFalse();
            // действия без QR — молча ничего не делают (ни принтера, ни файла)
            var called = false;
            SetHook("PrintRibbonOverride", new Func<CashierBadgeCard, Task<string?>>(_ => { called = true; return Task.FromResult<string?>(null); }));
            await Call(window, "PrintRibbonAsync");
            called.Should().BeFalse();
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public async Task Print_A4AndRibbon_GetOnlyBadgeFields_AndPrinterErrorIsShownNotThrown()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create(issued: true);
        try
        {
            window.Show();
            UiShot.Settle(3);
            CashierBadgeCard? ribbon = null, a4 = null;
            string? a4Printer = null;
            SetHook("PickPrinterOverride", new Func<Window, Task<string?>>(_ => Task.FromResult<string?>("Fake A4")));
            SetHook("PrintA4Override", new Func<string, CashierBadgeCard, Task<string?>>((p, c) => { a4Printer = p; a4 = c; return Task.FromResult<string?>(null); }));
            SetHook("PrintRibbonOverride", new Func<CashierBadgeCard, Task<string?>>(c => { ribbon = c; return Task.FromResult<string?>("Принтер не ответил — тест."); }));

            await Call(window, "PrintA4Async");
            a4Printer.Should().Be("Fake A4");
            a4!.Code.Should().Be(Code);
            a4.Name.Should().Be("Кассир Тест");
            a4.ValidUntil.Should().NotBeNull();

            var error = Field<TextBlock>(window, "_error");
            await Call(window, "PrintRibbonAsync");
            ribbon.Should().NotBeNull();
            error.IsVisible.Should().BeTrue("ошибка принтера — под полем, понятным текстом");
            error.Text.Should().Contain("Принтер не ответил");
            Field<TextBlock>(window, "_notice").IsVisible.Should().BeFalse("«Отправлено» после ошибки не показывается");

            // в карточке нет ничего, кроме полей бейджа (пароль и PIN сюда не попадают по самому типу)
            typeof(CashierBadgeCard).GetProperties().Select(p => p.Name).Should().BeEquivalentTo("Code", "Name", "Role", "Store", "ValidUntil");
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public async Task SavePdf_WritesRealPdf_OnlyToChosenPath_AndEnablesOpenFolder_CopyImageUsesClipboardHook()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Uzbek);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "badge-pdf-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var window = Create(issued: true);
        try
        {
            window.Show();
            UiShot.Settle(3);
            var target = Path.Combine(dir, "badge.pdf");
            SetHook("SavePathOverride", new Func<string, string, Task<string?>>((_, _) => Task.FromResult<string?>(target)));
            await Call(window, "SavePdfAsync", CashierBadgeFormat.Ribbon);
            File.Exists(target).Should().BeTrue();
            File.ReadAllBytes(target).Take(5).Select(b => (char)b).Should().Equal('%', 'P', 'D', 'F', '-');
            Directory.GetFiles(dir).Should().HaveCount(1, "рядом ничего лишнего");
            var send = Field<Button>(window, "_send");
            ((MenuFlyout)send.Flyout!).Items.OfType<MenuItem>().Last().IsEnabled.Should().BeTrue("после сохранения «Открыть папку» доступна");

            byte[]? copied = null;
            SetHook("CopyImageOverride", new Func<byte[], Task<bool>>(png => { copied = png; return Task.FromResult(true); }));
            await Call(window, "CopyImageAsync");
            copied.Should().NotBeNull();
            copied!.Take(4).Should().Equal(0x89, 0x50, 0x4E, 0x47);
            Field<TextBlock>(window, "_notice").IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, 1024, 600)]
    [InlineData(AppLanguage.Kyrgyz, 1024, 600)]
    [InlineData(AppLanguage.Uzbek, 1024, 600)]
    [InlineData(AppLanguage.Russian, 1366, 768)]
    [InlineData(AppLanguage.Kyrgyz, 1366, 768)]
    [InlineData(AppLanguage.Uzbek, 1366, 768)]
    public void Window_AfterIssue_ButtonsAndFieldsDoNotOverlap(AppLanguage lang, int w, int h)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = Create(issued: true);
        try
        {
            using (UiShot.Render(window, new UiSize(w, h))) { }
            UiShot.Settle(3);
            var found = OverlapProbe.Find(window);
            found.Should().BeEmpty($"поля и кнопки окна «QR для входа» не налезают ({lang}, {w}×{h}):\n" + string.Join("\n", found));
            var width = window.Bounds.Width;
            foreach (var b in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string))
            {
                var tl = b.TranslatePoint(default, window) ?? default;
                (tl.X + b.Bounds.Width).Should().BeLessThanOrEqualTo(width - 8, $"кнопка «{b.Content}» целиком в окне ({lang})");
                tl.X.Should().BeGreaterThanOrEqualTo(0);
            }
        }
        finally { window.Close(); UiShot.Pump(); }
    }
}
