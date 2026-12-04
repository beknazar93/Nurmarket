using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-11 (Д-5, живой показ 1.17.85): «Есть несохранённые изменения» появлялось в кассе после простого переключения вкладок
/// «Настройки → Весы» и после переключателей, которые применяются сразу (размытие, режим отрисовки, правила штрихкода). Проверяем настоящее окно
/// в Avalonia.Headless: переключили вкладки и «сразу применяемые» переключатели — вопроса нет, окно закрывается; изменили поле, которое сохраняет
/// кнопка «Сохранить», — вопрос будет.</summary>
[Collection("UiScenarios")]
public sealed class SettingsUnsavedUiTests
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

    public SettingsUnsavedUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    /// <summary>Как первое касание окна: исходное состояние полей запоминается (PosSettingsWindow делает это на первом нажатии мыши/клавиши).</summary>
    private static void TakeBaseline(PosSettingsWindow window)
    {
        var snapshot = typeof(PosSettingsWindow).GetMethod("SnapshotEditable", Flags)!.Invoke(window, null);
        typeof(PosSettingsWindow).GetField("_dirtyBaseline", Flags)!.SetValue(window, snapshot);
    }

    private static bool Pending(PosSettingsWindow window) =>
        (bool)typeof(PosSettingsWindow).GetProperty("HasPendingEditsForTests", Flags)!.GetValue(window)!;

    [AvaloniaFact]
    public async Task Switching_tabs_and_immediate_toggles_is_not_unsaved_but_a_real_edit_is()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        await api.LoginAsync("cashier@test.kg", "12345678");
        var savedOwnerSections = AppMode.OwnerSectionsInKassa;
        AppMode.OwnerSectionsInKassa = true; // автономный режим: в кассе видны вкладки «Весы на кассе», «Штрих-код», «Табло»
        var window = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        bool? blurBefore = null;
        CheckBox? blur = null;
        try
        {
            window.Show();
            UiShot.Settle(3, 30);
            var scales = window.GetVisualDescendants().OfType<ScaleSettingsView>().Single();
            TakeBaseline(window);

            // переключение вкладок «Весов» — не правка
            scales.ShowSection(2);
            scales.ShowSection(3);
            scales.ShowSection(0);
            UiShot.Settle(2, 20);
            Pending(window).Should().BeFalse("вкладки — переход по странице, а не несохранённое значение");

            // переключатель «Размытие фона» применяется и сохраняется сразу — тоже не правка
            var screen = (ScreenSettingsView)typeof(PosSettingsWindow).GetField("_screenView", Flags)!.GetValue(window)!; // страница «Экран» (не на экране — не в дереве)
            blur = screen.GetLogicalDescendants().OfType<CheckBox>().FirstOrDefault(c => c.Name == "GfxBlurCheck");
            if (blur is { IsEnabled: true })
            {
                blurBefore = blur.IsChecked;
                blur.IsChecked = blur.IsChecked != true;
                UiShot.Settle(1, 20);
                Pending(window).Should().BeFalse("размытие применяется сразу, без «Сохранить»");
            }

            // закрытие без правок — без вопроса
            window.Close();
            UiShot.Pump();
            window.IsVisible.Should().BeFalse("окно закрылось сразу, вопроса «Есть несохранённые изменения» нет");
        }
        finally
        {
            if (blur is not null && blurBefore is not null)
                UserPreferences.SetModalBackgroundBlur(blurBefore == true);
            if (window.IsVisible)
                window.Close();
            UiShot.Pump();
            AppMode.OwnerSectionsInKassa = savedOwnerSections;
        }

        // настоящая правка поля, которое сохраняет «Сохранить», — вопрос будет
        var second = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        try
        {
            second.Show();
            UiShot.Settle(3, 30);
            TakeBaseline(second);
            var scales = second.GetVisualDescendants().OfType<ScaleSettingsView>().Single();
            var weighing = scales.FindControl<Control>("WeighingSection")!;
            var field = weighing.GetLogicalDescendants().OfType<TextBox>().FirstOrDefault(t => !t.IsReadOnly);
            field.Should().NotBeNull("в разделе «Весы на кассе» есть поле, которое сохраняет кнопка «Сохранить»");
            field!.Text = (field.Text ?? "") + "7";
            UiShot.Settle(1, 20);
            Pending(second).Should().BeTrue("изменённое и не сохранённое значение — повод спросить при закрытии");
        }
        finally
        {
            typeof(PosSettingsWindow).GetField("_closeConfirmed", Flags)!.SetValue(second, true); // закрыть без вопроса в тесте
            second.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-03 (живая проверка 1.18.2): «Настройки → Экран» → раскрыть «Производительность» → «Закрыть» без изменений — ложное
    /// «Есть несохранённые изменения». Раскрытие и сворачивание разделов — не правка.</summary>
    [AvaloniaFact]
    public async Task Expanding_settings_groups_is_not_unsaved()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        await api.LoginAsync("cashier@test.kg", "12345678");
        var window = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        try
        {
            window.Show();
            UiShot.Settle(3, 30);
            foreach (var (tab, field, groups) in new[]
                     {
                         ("screen", "_screenView", new[] { "PerfGroupToggle", "DisplayGroupToggle", "CashierGroupToggle", "LayoutGroupToggle" }),
                         ("print", "_printView", new[] { "PrintAdvancedToggle" }),
                     })
            {
                window.SelectNavTab(tab);
                UiShot.Settle(10, 80);
                TakeBaseline(window);
                var page = (Control)typeof(PosSettingsWindow).GetField(field, Flags)!.GetValue(window)!;
                foreach (var name in groups)
                {
                    var head = page.GetLogicalDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(t => t.Name == name);
                    head.IsChecked = head.IsChecked != true;
                    UiShot.Settle(8, 40);
                    Pending(window).Should().BeFalse("раскрыли раздел «" + name + "» — сохранять нечего");
                }
            }
            window.Close();
            UiShot.Pump();
            window.IsVisible.Should().BeFalse("окно закрылось без вопроса");
        }
        finally
        {
            typeof(PosSettingsWindow).GetField("_closeConfirmed", Flags)!.SetValue(window, true);
            if (window.IsVisible)
                window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-04 (живая проверка 1.18.2): «Принимать сканы с телефонов» (Настройки → Печать) применяется сразу — это не «несохранённое изменение».
    /// Сам тумблер в тесте не действует (_suppress): порт не открываем.</summary>
    [AvaloniaFact]
    public async Task Phone_scans_toggle_is_not_unsaved()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        await api.LoginAsync("cashier@test.kg", "12345678");
        var window = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        try
        {
            window.Show();
            UiShot.Settle(3, 30);
            window.SelectNavTab("print");
            UiShot.Settle(10, 80);
            TakeBaseline(window);
            var page = (Control)typeof(PosSettingsWindow).GetField("_printView", Flags)!.GetValue(window)!;
            var card = page.GetLogicalDescendants().OfType<PhoneLinkSettingsView>().Single();
            typeof(PhoneLinkSettingsView).GetField("_suppress", Flags)!.SetValue(card, true);
            var toggle = (CheckBox)typeof(PhoneLinkSettingsView).GetField("_toggle", Flags)!.GetValue(card)!;
            toggle.IsChecked = toggle.IsChecked != true;
            UiShot.Settle(2, 20);
            Pending(window).Should().BeFalse("тумблер приёма сканов применяется сразу");
            window.Close();
            UiShot.Pump();
            window.IsVisible.Should().BeFalse("окно закрылось без вопроса");
        }
        finally
        {
            typeof(PosSettingsWindow).GetField("_closeConfirmed", Flags)!.SetValue(window, true);
            if (window.IsVisible)
                window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-11-22 (фото владельца 58/59): при закрытии «Настройки → Обновления» без единой правки выскакивал вопрос «Есть несохранённые изменения».
    /// Первое нажатие в окне (кнопка «Обновления») запоминает исходное состояние полей Весов/Печати/Экрана; если страницы потом дозаполняются сами
    /// (загрузка с сервера, списки портов/принтеров), снимок расходился. Проверяем: вкладка «Обновления» + ожидание загрузки — правок нет.</summary>
    [AvaloniaFact]
    public async Task Opening_updates_page_without_edits_is_not_unsaved()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        await api.LoginAsync("cashier@test.kg", "12345678");
        var window = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        try
        {
            window.Show();
            // как первое нажатие владельца сразу после открытия окна: исходное состояние запоминается, пока списки (принтеры этикеток и т.п.) ещё грузятся в фоне
            TakeBaseline(window);
            UiShot.Settle(2, 30);
            // «Обновления» (с фото владельца) и остальные страницы настроек кассы: просто открыли и закрыли — спрашивать не о чем
            foreach (var tab in new[] { "updates", "scales", "print", "screen", "operations", "customization", "account", "keys", "updates" })
            {
                window.SelectNavTab(tab);
                UiShot.Settle(10, 80);
                var before = (((string?)typeof(PosSettingsWindow).GetField("_dirtyBaseline", Flags)!.GetValue(window)) ?? "").Split((char)1);
                var after = ((string)typeof(PosSettingsWindow).GetMethod("SnapshotEditable", Flags)!.Invoke(window, null)!).Split((char)1);
                var diff = string.Join("; ", Enumerable.Range(0, Math.Min(before.Length, after.Length)).Where(i => before[i] != after[i]).Select(i => i + ":'" + before[i] + "'->'" + after[i] + "'"));
                Pending(window).Should().BeFalse("после перехода на «" + tab + "» без правок спрашивать о несохранённом нечего; расхождения: " + diff + " (длины " + before.Length + "/" + after.Length + ")");
            }
        }
        finally
        {
            typeof(PosSettingsWindow).GetField("_closeConfirmed", Flags)!.SetValue(window, true);
            window.Close();
            UiShot.Pump();
        }
    }
}
