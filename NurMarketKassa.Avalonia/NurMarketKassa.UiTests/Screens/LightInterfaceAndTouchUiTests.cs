using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-02 (плохой отзыв клиента: «не практична для сенсорного ПК и с маленьким разрешением; режим слабого устройства не помогает, а ухудшает»): «Лёгкий интерфейс» (бывший
/// «режим слабого устройства») не включает программную отрисовку; миграция тех, у кого он включён; вопрос «Это сенсорный экран?»; журнал подвисаний; поздно появившиеся кнопки получают 44 px;
/// пункты выпадающих списков и строки таблицы чеков — 44 px в сенсорном режиме; полоса прокрутки в сенсорном режиме всегда видна.</summary>
[Collection("UiScenarios")]
public sealed class LightInterfaceAndTouchUiTests : IDisposable
{
    public LightInterfaceAndTouchUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        TouchFit.ResetForTests();
        ScreenProfile.ResetForTests();
    }

    // ───────────── отрисовка и миграция ─────────────

    [Fact]
    public void Migration_OldFileWithLightModeOn_KeepsLightInterface_RenderingGoesAuto_ThenFallsBackToSoftwareIfWindowDidNotOpen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "light-mig-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var settings = Path.Combine(dir, "user-settings.json");
        var marker = Path.Combine(dir, "marker");
        try
        {
            // Старый файл (до 1.18.1): режим слабого устройства включён, ни WindowsRenderMode, ни TouchQuestionState нет.
            File.WriteAllText(settings, "{\"LowPerformanceMode\":true,\"DarkTheme\":false}");
            var dto = typeof(UserPreferences).GetNestedType("UserPreferencesDto", BindingFlags.NonPublic)!;
            var parsed = JsonSerializer.Deserialize(File.ReadAllText(settings), dto)!;
            dto.GetProperty("LowPerformanceMode")!.GetValue(parsed).Should().Be(true, "облегчённый вид у клиента сохраняется");
            dto.GetProperty("TouchQuestionState")!.GetValue(parsed).Should().BeNull("новое поле необязательное — старый файл читается как раньше");

            var first = RenderModeSettings.PrepareAt(settings, marker, lowPerformance: true, available: true)!;
            first.Effective.Should().Be(RenderModeSettings.Auto, "отрисовка вернулась на «Авто» (видеокарта)");
            first.StartTrial.Should().BeTrue("запуск с видеокартой под проверкой");
            File.Exists(marker).Should().BeTrue();

            // Окно не открылось (маркер остался) — программная, как у клиента было; настройки не теряются.
            var second = RenderModeSettings.PrepareAt(settings, marker, lowPerformance: true, available: true)!;
            second.Effective.Should().Be(RenderModeSettings.Software);
            second.LegacyFallback.Should().BeTrue();
            File.ReadAllText(settings).Should().Contain("\"LowPerformanceMode\":true", "остальные настройки не тронуты");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* временная папка */ }
        }
    }

    [Fact]
    public void LightMode_NoLongerForcesSoftwareRendering_AndNeedsNoRestart()
    {
        RenderModeSettings.Decide(RenderModeSettings.Auto, lowPerformance: true, trialMarkerExists: false).Effective.Should().Be(RenderModeSettings.Auto);
        RenderModeSettings.Decide(RenderModeSettings.Compatible, lowPerformance: true, trialMarkerExists: false).Effective.Should().Be(RenderModeSettings.Compatible);
        RenderModeSettings.LowPerformanceRestartNeeded(true).Should().BeFalse();
        var src = File.ReadAllText(Path.Combine(Repo(), "NurMarketKassa.Avalonia", "Program.cs"));
        src.Should().NotContain("if (IsLowPerformanceModeEnabled())", "Program больше не включает программную отрисовку по режиму");
    }

    [Fact]
    public void LightMode_DoesNotSlowOpenCheckPollingOrOfflineSalesQueue()
    {
        var prefs = UserPreferences.Instance;
        var old = prefs.LowPerformanceMode;
        try
        {
            prefs.LowPerformanceMode = true;
            var syncInterval = typeof(SyncService).GetProperty("CurrentSyncInterval", BindingFlags.NonPublic | BindingFlags.Static)!;
            ((TimeSpan)syncInterval.GetValue(null)!).Should().Be((TimeSpan)typeof(SyncService).GetProperty("SyncInterval", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!,
                "очередь офлайн-продаж «лёгкий интерфейс» не замедляет");
            // 2026-12-11: SyncCenter (аудит Android 11.12, п. 5.4) теперь берёт интервал открытого чека из OpenCheckFeedInterval(ОЗУ, лёгкий режим) — проверяем поведение,
            // а не строку исходника: на ПК (ОЗУ неизвестно или ≥ 3 ГБ) «лёгкий интерфейс» опрос при открытом чеке не растягивает; реже — только слабый Android (< 3 ГБ).
            var src = File.ReadAllText(Path.Combine(Repo(), "NurMarketKassa.Infrastructure", "Services", "SyncCenter.cs"));
            src.Should().Contain("OpenCheck ? OpenCheckFeedInterval(", "при открытом чеке интервал ленты выбирает OpenCheckFeedInterval");
            const long gb = 1024L * 1024 * 1024;
            SyncCenter.OpenCheckFeedInterval(0, lowPerformance: true).Should().Be(SyncCenter.FeedActiveInterval, "ПК (ОЗУ не известно): при открытом чеке опрос не растягивается");
            SyncCenter.OpenCheckFeedInterval(8 * gb, lowPerformance: true).Should().Be(SyncCenter.FeedActiveInterval, "8 ГБ: при открытом чеке опрос не растягивается");
        }
        finally
        {
            prefs.LowPerformanceMode = old;
        }
    }

    [AvaloniaFact]
    public void WeakPcAdvisor_Question_SaysWhatLightInterfaceDoesAndDoesNot_OnFiveLanguages()
    {
        var seen = new HashSet<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            var q = WeakPcAdvisor.Question();
            seen.Add(q).Should().BeTrue("текст на каждом языке свой");
            q.ToLowerInvariant().Should().NotContain("программн", "про программную отрисовку в предложении не говорим");
        }
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        WeakPcAdvisor.Question().Should().Contain("Лёгкий интерфейс").And.Contain("НЕ меняет");
    }

    // ───────────── сторож подвисаний и строка о железе ─────────────

    [Fact]
    public void StallMonitor_Rule_ThresholdAndThrottle()
    {
        var now = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        DeviceDiagnostics.ShouldLogStall(499, DateTime.MinValue, now).Should().BeFalse("до порога 500 мс не пишем");
        DeviceDiagnostics.ShouldLogStall(501, DateTime.MinValue, now).Should().BeTrue();
        DeviceDiagnostics.ShouldLogStall(900, now.AddSeconds(-3), now).Should().BeFalse("не чаще раза в 10 с");
        DeviceDiagnostics.ShouldLogStall(900, now.AddSeconds(-11), now).Should().BeTrue();
        DeviceDiagnostics.HardwareLine(2, 4L * 1024 * 1024 * 1024, "auto", 1366, 768, 1, false, "auto", true)
            .Should().Contain("ядер 2").And.Contain("4096 МБ").And.Contain("1366×768").And.Contain("«Лёгкий интерфейс» вкл");
    }

    // ───────────── «Это сенсорный экран?» ─────────────

    [Theory]
    [InlineData("auto", null, 1366, 768, false, false, true)]      // первый запуск на моноблоке 1366×768 без признаков сенсора
    [InlineData("auto", null, 1280, 1024, false, false, true)]
    [InlineData("auto", null, 1920, 1080, false, false, false)]    // большой экран — не спрашиваем (и в программе владельца)
    [InlineData("auto", null, 1366, 768, true, false, false)]      // Windows видит сенсор — «Авто» и так работает
    [InlineData("on", null, 1366, 768, false, false, false)]       // выбор уже сделан руками
    [InlineData("off", null, 1366, 768, false, false, false)]
    [InlineData("auto", "done", 1366, 768, false, false, false)]   // ответили
    [InlineData("auto", null, 1366, 768, false, true, false)]      // Android
    public void TouchQuestion_Rule(string? mode, string? state, double w, double h, bool hasTouch, bool android, bool expected) =>
        TouchModeAdvisor.ShouldAsk(mode, state, new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc), w, h, hasTouch, android).Should().Be(expected);

    [Fact]
    public void TouchQuestion_Later_MeansSevenDays()
    {
        var now = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        var prefs = UserPreferences.Instance;
        var (oldState, oldMode) = (prefs.TouchQuestionState, prefs.TouchMode);
        try
        {
            var state = TouchModeAdvisor.Apply(null, now);
            TouchModeAdvisor.ShouldAsk("auto", state, now.AddDays(6), 1366, 768, false, false).Should().BeFalse("«Позже» — не спрашивать 7 дней");
            TouchModeAdvisor.ShouldAsk("auto", state, now.AddDays(7).AddMinutes(1), 1366, 768, false, false).Should().BeTrue();
            prefs.TouchMode.Should().Be(oldMode, "«Позже» режим не меняет");
            TouchModeAdvisor.Apply(true, now).Should().Be(TouchModeAdvisor.Done);
            prefs.TouchMode.Should().Be("on", "«Да» — «Включён»");
            TouchModeAdvisor.Apply(false, now);
            prefs.TouchMode.Should().Be("off", "«Нет» — «Выключен»");
        }
        finally
        {
            prefs.TouchQuestionState = oldState;
            prefs.TouchMode = oldMode;
        }
    }

    // ───────────── сенсорный режим: подгонка размеров ─────────────

    [AvaloniaFact]
    public async Task TouchFit_LateShownButtons_SmallCloseButtons_ComboItems_Get44()
    {
        await TestHost.WarmAsync();
        TouchFit.Register();
        TouchFit.ForcedForTests = true;
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var late = new Button { Content = "Позже", Height = 30, IsVisible = false };
        var close = new Button { Content = "✕", Width = 20, Height = 20 }; // мелкий «✕»
        var panel = new StackPanel { Children = { close, late } };
        var w = new Window { Width = 800, Height = 500, Content = panel };
        try
        {
            w.Show();
            UiShot.Settle(4);
            TouchFit.Walk(w);
            UiShot.Settle(3);
            close.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "мелкий ✕ получает зону касания 44");
            close.Bounds.Width.Should().BeGreaterThanOrEqualTo(44);
            late.IsVisible = true; // блок «долг/рассрочка» показали позже — Loaded уже не придёт
            UiShot.Settle(6, 40);
            late.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "поздно появившаяся кнопка подгоняется без перезапуска");
        }
        finally
        {
            w.Close();
            UiShot.Pump();
            TouchFit.ResetForTests();
        }
    }

    [Fact]
    public void TouchStyles_ScrollBarAlwaysVisible_ComboItem44_TouchRows_Present()
    {
        var css = File.ReadAllText(Path.Combine(Repo(), "NurMarketKassa.Avalonia", "Themes", "AppControlStyles.axaml"));
        css.Should().Contain("Window.touch-mode ScrollViewer:not(.cart-scroll):not(.hide-scrollbar)").And.Contain("AllowAutoHide");
        css.Should().Contain("Window.touch-mode ComboBoxItem");
        css.Should().Contain("Window.touch-mode DataGrid.touch-rows DataGridRow /template/ DataGridCellsPresenter"); // 2026-12-05: настоящую высоту меряют TouchRows_*
        foreach (var f in new[] { "Views.axaml\\Dialogs\\ReturnSaleDialog.axaml", "Views.axaml\\Main\\SalesWindow.axaml", "Views.axaml\\Dialogs\\CashHistoryDialog.axaml" })
            File.ReadAllText(Path.Combine(Repo(), "NurMarketKassa.Avalonia", f)).Should().Contain("touch-rows", $"{f}: строки таблицы в сенсорном режиме не ниже 44");
    }

    /// <summary>2026-12-05: размеры сенсорных стилей заданы ключами (ScaleTokensStaticTests) — ключи находятся, значения прежние: 44 и 12.</summary>
    [AvaloniaFact]
    public async Task TouchStyles_ResourceKeys_ResolveToSameSizes()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var item = new ComboBoxItem { Content = "x" };
        var scroll = new ScrollViewer
        {
            Height = 60, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible,
            Content = new Border { Width = 2000, Height = 2000 },
        };
        var w = new Window { Width = 400, Height = 300, Content = new StackPanel { Children = { item, scroll } } };
        w.Classes.Add("touch-mode");
        // Режим — принудительно: подписки TouchFit от соседних тестов иначе снимают класс окна при изменении размера (в общем прогоне пункт получался 36).
        TouchFit.Register();
        TouchFit.ForcedForTests = true;
        try
        {
            w.Show();
            UiShot.Settle(4);
            item.MinHeight.Should().Be(44);
            var bars = scroll.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().ToList();
            bars.Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical).MinWidth.Should().Be(12);
            bars.Single(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal).MinHeight.Should().Be(12);
            // Как в программе: класс окна переключается на ходу — без него общий пункт 36, с ним снова 44.
            w.Classes.Set("touch-mode", false);
            UiShot.Settle(2);
            item.MinHeight.Should().Be(36);
            w.Classes.Set("touch-mode", true);
            UiShot.Settle(2);
            item.MinHeight.Should().Be(44);
        }
        finally
        {
            w.Close();
            UiShot.Pump();
            TouchFit.ResetForTests();
        }
    }

    // ───────────── 2026-12-05: строки таблиц чеков — настоящая высота ─────────────

    private sealed record TouchRow(string Name, int Number);

    private static List<double> RowHeights(DataGrid grid) =>
        grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible && r.Bounds.Height > 0 && r.DataContext is not null)
            .Select(r => Math.Round(r.Bounds.Height, 1)).ToList();

    /// <summary>Высоты строк в обычном режиме → в сенсорном (класс окна touch-mode, как ставит TouchFit) → снова в обычном.</summary>
    private static void AssertTouchRows(Window w, DataGrid grid, string what, double? normal)
    {
        w.Classes.Set(TouchFit.TouchModeClass, false);
        UiShot.Settle(4, 30);
        var before = RowHeights(grid);
        before.Should().NotBeEmpty($"{what}: строки есть");
        if (normal is { } n)
            before.Should().OnlyContain(h => h == n, $"{what}: вне сенсорного режима высота строк прежняя ({string.Join(" ", before)})");
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "nurmarket-tests", "touch-rows.txt"), $"{DateTime.Now:HH:mm:ss} {what}: обычный {string.Join(" ", before)}");
        w.Classes.Set(TouchFit.TouchModeClass, true);
        UiShot.Settle(4, 30);
        var touch = RowHeights(grid);
        touch.Should().NotBeEmpty().And.OnlyContain(h => h >= 44, $"{what}: в сенсорном режиме строка не ниже 44 ({string.Join(" ", touch)})");
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "nurmarket-tests", "touch-rows.txt"), $" | сенсорный {string.Join(" ", touch)}{Environment.NewLine}");
        w.Classes.Set(TouchFit.TouchModeClass, false);
        UiShot.Settle(4, 30);
        RowHeights(grid).Should().Equal(before, $"{what}: выключили сенсорный режим — высота вернулась");
    }

    /// <summary>2026-12-05: стиль «touch-rows» не действовал — селектор потомка не проходит сквозь шаблон таблицы; меряем настоящую высоту строк.
    /// Простая таблица без класса — высота не меняется и в сенсорном режиме (глобально строки не трогаем).</summary>
    [AvaloniaFact]
    public async Task TouchRows_RealRowHeight_44_OnlyInTouchMode_AndOnlyForMarkedGrids()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        DataGrid Make(bool marked)
        {
            var g = new DataGrid { Height = 200, ItemsSource = new[] { new TouchRow("а", 1), new TouchRow("б", 2) }, AutoGenerateColumns = false };
            g.Columns.Add(new DataGridTextColumn { Header = "x", Binding = new Avalonia.Data.Binding(nameof(TouchRow.Name)) });
            if (marked)
                g.Classes.Add("touch-rows");
            return g;
        }
        var marked = Make(true);
        var plain = Make(false);
        var w = new Window { Width = 600, Height = 500, Content = new StackPanel { Children = { marked, plain } } };
        try
        {
            w.Show();
            UiShot.Settle(4, 30);
            AssertTouchRows(w, marked, "таблица touch-rows", 32);
            w.Classes.Set(TouchFit.TouchModeClass, true);
            UiShot.Settle(4, 30);
            RowHeights(plain).Should().NotBeEmpty().And.OnlyContain(h => h == 32, "таблицы без класса touch-rows не меняются");
        }
        finally
        {
            w.Close();
            UiShot.Pump();
            TouchFit.ResetForTests();
        }
    }

    /// <summary>2026-12-05: то же в настоящем окне «История кассы» (у него своя высота строки 40).</summary>
    [AvaloniaFact]
    public async Task TouchRows_CashHistoryDialog_RealRowHeight()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var rows = Enumerable.Range(1, 3).Select(i => new NurMarketKassa.AvaloniaHost.Views.FinanceWindow.CashSessionEntry
            { Amount = 100 * i, UserId = "Айбек", Type = "Приход", Comment = "размен" }).ToList();
        var dialog = new NurMarketKassa.AvaloniaHost.Views.Dialogs.CashHistoryDialog(rows);
        try
        {
            UiShot.Render(dialog, new UiSize(880, 560));
            UiShot.Settle(4, 30);
            AssertTouchRows(dialog, dialog.GetVisualDescendants().OfType<DataGrid>().Single(), "История кассы", 41); // 40 по стилю окна + линия под строкой
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
            TouchFit.ResetForTests();
        }
    }

    /// <summary>2026-12-05: настоящие «Возврат» и «Продажи» (чеки с поддельного сервера): в сенсорном режиме каждая строка не ниже 44, вне его высоты те же, что были.</summary>
    [AvaloniaFact]
    public async Task TouchRows_ReturnDialogAndSales_RealRowHeight()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var shift = PosApp.ActiveShiftId;
        PosApp.ActiveShiftId = null;
        UiFake.Reset();
        string Row(int n) => "{\"id\":\"s-" + n + "\",\"number\":" + n + ",\"status\":\"paid\",\"return_status\":\"none\",\"total\":\"100.00\",\"payment_method\":\"cash\",\"created_at\":\""
            + DateTimeOffset.Now.AddMinutes(-5).ToString("O") + "\",\"first_item_name\":\"Сахар\",\"user_display\":\"Айбек\"}";
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, "{\"count\":3,\"next\":null,\"previous\":null,\"results\":[" + Row(1) + "," + Row(2) + "," + Row(3) + "]}");
        UiFake.Server.Json("GET", "/api/main/pos/returns/", 200, "[]");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        try
        {
            foreach (var (name, make, grid) in new (string, Func<Window>, string)[]
            {
                ("Возврат", () => new NurMarketKassa.AvaloniaHost.Views.Dialogs.ReturnSaleDialog(), "SalesDataGrid"),
                ("Продажи", () => TestHost.Services.GetRequiredService<NurMarketKassa.AvaloniaHost.Views.SalesWindow>(), "SalesGrid"),
            })
            {
                var w = make();
                try
                {
                    UiShot.Render(w, new UiSize(1366, 768));
                    var g = w.FindControl<DataGrid>(grid)!;
                    for (var i = 0; i < 100 && RowHeights(g).Count < 3; i++)
                        UiShot.Settle(1, 50);
                    UiShot.Settle(4, 30);
                    AssertTouchRows(w, g, name, null);
                    w.Classes.Set(TouchFit.TouchModeClass, true);
                    UiShot.Settle(4, 30);
                    using var shot = UiShot.Render(w);
                    using var data = SkiaSharp.SKImage.FromBitmap(shot).Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
                    var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(Path.Combine(dir, "touch-rows-" + grid + ".png"), data.ToArray());
                }
                finally
                {
                    w.Close();
                    UiShot.Pump();
                }
            }
        }
        finally
        {
            PosApp.ActiveShiftId = shift;
            TouchFit.ResetForTests();
        }
    }

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "NurMarketKassa.Avalonia.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Не найден корень решения");
    }
}
