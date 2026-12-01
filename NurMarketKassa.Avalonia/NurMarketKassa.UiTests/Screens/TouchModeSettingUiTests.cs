using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Input.GestureRecognizers;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-29 (владелец: «Windows иногда видит сенсорный экран/моноблок как мышь»): ручной переключатель «Настройки → Экран → Сенсорный режим» — Авто / Включён / Выключен.
/// Проверяется: (1) чистая логика профиля экрана с ручным выбором; (2) значение хранится в настройках (поле необязательное, старый файл без поля читается как «Авто», при смене компании не сбрасывается);
/// (3) окно кассы: «Включён» подгоняет кнопки под палец и поднимает порог прокрутки, «Выключен» возвращает прежние размеры; (4) страница «Экран» показывает три пункта на пяти языках
/// и выбор сохраняется; (5) в сенсорном режиме у списка чека справа есть место под полосу прокрутки (кнопка «корзина» не под полосой).
/// Файл настроек пишется только во временную папку стенда (test-safe).</summary>
[Collection("UiScenarios")]
public sealed class TouchModeSettingUiTests : IDisposable
{
    private readonly string _savedMode = UserPreferences.Instance.TouchMode;

    public TouchModeSettingUiTests()
    {
        TestHost.Ensure();
        UserPreferences.Instance.TouchMode = "auto";
        ScreenProfile.TouchForTests = false;
    }

    public void Dispose()
    {
        UserPreferences.Instance.TouchMode = _savedMode;
        ScreenProfile.TouchForTests = null;
        TouchFit.ResetForTests();
    }

    // ───────────── 1. логика профиля ─────────────

    [Theory]
    // ширина, высота, есть сенсор, ручной выбор (null — «Авто») → режим «палец»
    [InlineData(1920, 1080, false, null, false)]   // большой монитор без сенсора, «Авто» — как раньше
    [InlineData(1920, 1080, false, true, true)]    // «Включён» — сенсорные размеры даже на большом мониторе без сенсора
    [InlineData(1920, 1080, true, null, true)]     // «Авто» + сенсор — как раньше
    [InlineData(1920, 1080, true, false, false)]   // «Выключен» сильнее сенсора
    [InlineData(1024, 768, false, null, true)]     // «Авто»: малый экран — режим «палец», как раньше
    [InlineData(1024, 768, false, false, false)]   // «Выключен» убирает режим и на малом экране
    [InlineData(1024, 768, false, true, true)]
    public void Compute_ManualChoice_WinsOverAutoDetection(int width, int height, bool touch, bool? manual, bool expected)
    {
        var profile = ScreenProfile.Compute(width, height, 0, 0, 1, touch, null, manual);
        profile.IsTouchMode.Should().Be(expected);
        profile.CssClasses.Contains("lx-touch").Should().Be(expected);
        // размер, форма и компоновка от переключателя не зависят — меняется только «палец»
        var auto = ScreenProfile.Compute(width, height, 0, 0, 1, touch);
        profile.IsSmall.Should().Be(auto.IsSmall);
        profile.Shape.Should().Be(auto.Shape);
        profile.Arrangement.Should().Be(auto.Arrangement);
    }

    [Theory]
    [InlineData("on", true)]
    [InlineData("off", false)]
    [InlineData("auto", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("мусор", null)]
    public void ParseTouchMode_OnlyOnAndOffAreManual(string? text, bool? expected) =>
        ScreenProfile.ParseTouchMode(text).Should().Be(expected);

    [Fact]
    public void TouchOverride_FollowsPreference_AndAutoIsNull()
    {
        ScreenProfile.TouchOverride.Should().BeNull("по умолчанию «Авто»");
        UserPreferences.Instance.TouchMode = "on";
        ScreenProfile.TouchOverride.Should().BeTrue();
        UserPreferences.Instance.TouchMode = "off";
        ScreenProfile.TouchOverride.Should().BeFalse();
        UserPreferences.Instance.TouchMode = "auto";
        ScreenProfile.TouchOverride.Should().BeNull();
    }

    [AvaloniaFact]
    public void Of_ForWindow_UsesManualChoice()
    {
        var window = new Window { Width = 1600, Height = 900, Content = new Border() };
        window.Show();
        UiShot.Settle(2, 20);
        try
        {
            ScreenProfile.Of(window).IsTouchMode.Should().BeFalse("большое окно, сенсора нет, «Авто»");
            UserPreferences.Instance.TouchMode = "on";
            ScreenProfile.Of(window).IsTouchMode.Should().BeTrue("«Включён»");
            ScreenProfile.TouchForTests = true;
            ScreenProfile.Of(window).IsTouchMode.Should().BeTrue();
            UserPreferences.Instance.TouchMode = "off";
            ScreenProfile.Of(window).IsTouchMode.Should().BeFalse("«Выключен» сильнее сенсора");
            UserPreferences.Instance.TouchMode = "auto";
            ScreenProfile.Of(window).IsTouchMode.Should().BeTrue("«Авто» + сенсор — как раньше");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ───────────── 2. хранение ─────────────

    [Fact]
    public void Preference_DefaultIsAuto_OldFileWithoutTheFieldReadsAsAuto_GarbageToo()
    {
        new UserPreferences().TouchMode.Should().Be("auto");
        var dto = typeof(UserPreferences).GetNestedType("UserPreferencesDto", BindingFlags.NonPublic)!;
        var property = dto.GetProperty("TouchMode")!;
        property.PropertyType.Should().Be(typeof(string), "поле необязательное: null = в файле его нет");
        property.GetValue(JsonSerializer.Deserialize("{}", dto)).Should().BeNull("в старом файле настроек поля нет");
        UserPreferences.ResolveTouchMode((string?)property.GetValue(JsonSerializer.Deserialize("{}", dto))).Should().Be("auto");
        UserPreferences.ResolveTouchMode((string?)property.GetValue(JsonSerializer.Deserialize("{\"TouchMode\":\"on\"}", dto))).Should().Be("on");
        UserPreferences.ResolveTouchMode((string?)property.GetValue(JsonSerializer.Deserialize("{\"TouchMode\":\"OFF\"}", dto))).Should().Be("off");
        UserPreferences.ResolveTouchMode("перекошено").Should().Be("auto");
        UserPreferences.ResolveTouchMode(null).Should().Be("auto");
    }

    [Fact]
    public void SetTouchMode_SavesToFile_RaisesEvent_AndIgnoresGarbage()
    {
        if (AppPaths.DataRootOverride is null)
            return; // тест пишет user-settings.json — только во временной папке стенда (test-safe)
        var raised = 0;
        void OnChanged() => raised++;
        UserPreferences.TouchModeChanged += OnChanged;
        try
        {
            UserPreferences.SetTouchMode("on");
            UserPreferences.Instance.TouchMode.Should().Be("on");
            raised.Should().Be(1);
            using (var doc = JsonDocument.Parse(File.ReadAllText(RenderModeSettings.SettingsFilePath)))
                doc.RootElement.GetProperty("TouchMode").GetString().Should().Be("on", "выбор записан в user-settings.json");
            UserPreferences.SetTouchMode("on");
            raised.Should().Be(1, "то же значение — ничего не пишем и никого не зовём");
            UserPreferences.SetTouchMode("что-то");
            UserPreferences.Instance.TouchMode.Should().Be("auto", "непонятное значение — «Авто»");
            raised.Should().Be(2);
        }
        finally
        {
            UserPreferences.TouchModeChanged -= OnChanged;
        }
    }

    [Fact]
    public void CompanySwitch_DoesNotResetTouchMode_ItIsAPropertyOfTheScreen()
    {
        var target = new UserPreferences { TouchMode = "on" };
        CompanyScopedSettings.ResetForAccountSwitch(target);
        target.TouchMode.Should().Be("on", "сенсорный режим — свойство этого ПК/экрана, а не компании");
    }

    // ───────────── 3. окно кассы ─────────────

    [AvaloniaFact]
    public void TouchFit_IsActive_ManualChoiceWinsOverSensorAndSize()
    {
        TouchFit.Register();
        var window = new Window { Width = 1600, Height = 900, Content = new Border() };
        window.Show();
        UiShot.Settle(2, 20);
        try
        {
            TouchFit.IsActive(window).Should().BeFalse("«Авто», большое окно, сенсора нет");
            UserPreferences.Instance.TouchMode = "on";
            TouchFit.IsActive(window).Should().BeTrue("«Включён»");
            ScreenProfile.TouchForTests = true;
            UserPreferences.Instance.TouchMode = "off";
            TouchFit.IsActive(window).Should().BeFalse("«Выключен» сильнее сенсора");
            UserPreferences.Instance.TouchMode = "auto";
            TouchFit.IsActive(window).Should().BeTrue("«Авто» + сенсор — как раньше");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void TouchFit_WalkAndRelease_EnlargeAndRestoreButtons_WithoutRestart()
    {
        TouchFit.Register();
        var button = new Button { Content = "Нажми", Height = 30, Width = 200, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        var window = new Window { Width = 800, Height = 500, Content = button };
        window.Show();
        UiShot.Settle(3, 20);
        try
        {
            button.MinHeight.Should().Be(0);
            UserPreferences.Instance.TouchMode = "on";
            TouchFit.Walk(window);
            UiShot.Settle(2, 20);
            button.MinHeight.Should().BeGreaterThanOrEqualTo(44, "«Включён»: цель нажатия не меньше 44");
            window.Classes.Contains(TouchFit.TouchModeClass).Should().BeTrue();

            UserPreferences.Instance.TouchMode = "off";
            TouchFit.Release(window);
            button.MinHeight.Should().Be(0, "«Выключен»: прежний размер вернулся без перезапуска");
            window.Classes.Contains(TouchFit.TouchModeClass).Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void ScrollSlop_OnWindows_IsRaisedOnlyInTouchMode()
    {
        TouchFit.Register(); // регистрирует и порог прокрутки пальцем для Windows (условие — сенсорный режим окна)
        ScrollGestureRecognizer? Recognizer(Window w) =>
            w.GetVisualDescendants().OfType<ScrollContentPresenter>().SelectMany(p => p.GestureRecognizers).OfType<ScrollGestureRecognizer>().FirstOrDefault();

        UserPreferences.Instance.TouchMode = "off";
        var plain = new Window { Width = 600, Height = 400, Content = new ScrollViewer { Content = new Border { Height = 2000 } } };
        plain.Show();
        UiShot.Settle(3, 20);
        UserPreferences.Instance.TouchMode = "on";
        var touch = new Window { Width = 600, Height = 400, Content = new ScrollViewer { Content = new Border { Height = 2000 } } };
        touch.Show();
        UiShot.Settle(3, 20);
        try
        {
            Recognizer(plain)!.ScrollStartDistance.Should().BeLessThan(TouchScrollSlop.Distance, "«Выключен»: порог Avalonia (5 точек) не тронут");
            Recognizer(touch)!.ScrollStartDistance.Should().Be(TouchScrollSlop.Distance, "«Включён»: палец «плывёт» на 3–8 точек — порог 8, нажатие не съедается прокруткой");
            // окно, которое уже было загружено, подхватывает порог по Walk (включили режим на лету)
            UserPreferences.Instance.TouchMode = "on";
            TouchFit.Walk(plain);
            Recognizer(plain)!.ScrollStartDistance.Should().Be(TouchScrollSlop.Distance);
        }
        finally
        {
            plain.Close();
            touch.Close();
            UiShot.Pump();
        }
    }

    // ───────────── 4. страница «Экран» ─────────────

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, "Сенсорный режим", "Авто", "Включён", "Выключен")]
    [InlineData(AppLanguage.Kyrgyz, "Сенсордук режим", "Авто", "Күйүк", "Өчүк")]
    [InlineData(AppLanguage.English, "Touch mode", "Auto", "On", "Off")]
    [InlineData(AppLanguage.Turkish, "Dokunmatik mod", "Otomatik", "Açık", "Kapalı")]
    [InlineData(AppLanguage.Uzbek, "Sensorli rejim", "Avto", "Yoqilgan", "O'chirilgan")]
    public async Task ScreenSettings_ShowsTouchModeInFiveLanguages_AndChoiceIsSaved(AppLanguage language, string title, string auto, string on, string off)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        var view = new ScreenSettingsView();
        var window = new Window { Width = 1100, Height = 900, Content = view };
        window.Show();
        UiShot.Settle(4, 30);
        try
        {
            view.FindControl<TextBlock>("TouchModeTitle")!.Text.Should().Be(title);
            view.FindControl<TextBlock>("TouchModeDesc")!.Text.Should().NotBeNullOrWhiteSpace();
            var autoRadio = view.FindControl<RadioButton>("TouchModeAutoRadio")!;
            var onRadio = view.FindControl<RadioButton>("TouchModeOnRadio")!;
            var offRadio = view.FindControl<RadioButton>("TouchModeOffRadio")!;
            autoRadio.Content.Should().Be(auto);
            onRadio.Content.Should().Be(on);
            offRadio.Content.Should().Be(off);
            autoRadio.IsChecked.Should().BeTrue("по умолчанию «Авто»");

            if (AppPaths.DataRootOverride is null)
                return; // выбор пишется в user-settings.json — только во временной папке стенда
            onRadio.IsChecked = true;
            UiShot.Settle(2, 20);
            UserPreferences.Instance.TouchMode.Should().Be("on");
            offRadio.IsChecked = true;
            UiShot.Settle(2, 20);
            UserPreferences.Instance.TouchMode.Should().Be("off");
            autoRadio.IsChecked = true;
            UiShot.Settle(2, 20);
            UserPreferences.Instance.TouchMode.Should().Be("auto");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [Fact]
    public void TouchModeHint_IsFilledIn_ForAllFiveLanguages()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            var texts = new HashSet<string>();
            foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = language;
                var hint = (string)typeof(ScreenSettingsView).GetProperty("TouchModeHintText", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                hint.Should().NotBeNullOrWhiteSpace();
                texts.Add(hint).Should().BeTrue($"подсказка на {language} отличается от остальных языков");
            }
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }
}
