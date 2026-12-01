using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-29 (жалоба владельца «изменения цены весовых товаров при включённой галочке автоотправки на весы не работает» и решение «из кассы убери настройки и отправки на весы»).
/// Задача C: (1) «Отмена»/✕ в окне «Настройки весов» больше не снимает галочку автоотправки и не откатывает отправленные товары и номера PLU; (2) автоотправку блокируют только окна весов,
/// а не раздел «Настройки» и не оболочка программы владельца; (3) подсказка у галочки — на пяти языках. Задача D: (4) в кассе нет вкладки «Весы с этикетками» (список весов, «Настроить…»,
/// «Отправить товары»), окно «Весы» из окон марок не открывается, «Отправить товары…» в окнах марок скрыта, служба автоотправки в кассе не стартует; в программе владельца всё это есть.
/// Данные (label-scales.json) не трогаются: новые весы создаются и удаляются самим тестом, общий выбор весов и настройки марки возвращаются.</summary>
[Collection("UiScenarios")]
public sealed class ScalesAutoSendFixesUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly string _savedActiveId;
    private readonly string _savedBrand = UserPreferences.Instance.ScaleBrand;
    private readonly string? _savedTmIp = UserPreferences.Instance.TmScaleIp;
    private readonly int _savedTmPort = UserPreferences.Instance.TmScalePort;
    private readonly List<string> _created = new();

    public ScalesAutoSendFixesUiTests()
    {
        TestHost.Ensure();
        _savedActiveId = LabelScaleStore.Active.Id; // стартовые весы создаются до правок настроек
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        ScaleAutoSendService.ResetForTests();
        if (LabelScaleStore.Find(_savedActiveId) is { } active)
            LabelScaleStore.Activate(active);
        foreach (var id in _created)
            LabelScaleStore.Delete(id);
        var prefs = UserPreferences.Instance;
        prefs.ScaleBrand = _savedBrand;
        prefs.TmScaleIp = _savedTmIp;
        prefs.TmScalePort = _savedTmPort;
    }

    private LabelScaleProfile NewProfile()
    {
        var profile = LabelScaleStore.Add();
        _created.Add(profile.Id);
        profile.Brand = "tm";
        profile.Ip = "10.0.0.5";
        profile.Port = 4001;
        profile.Name = "Весы тест";
        profile.Categories = ["Мясо"];
        return profile;
    }

    private static void SimulateWorkWhileSettingsWindowIsOpen(LabelScaleProfile p)
    {
        // пока окно «Настройки весов» открыто: в окне «Весы» (кнопка «Отправить на весы» в нём открывает его поверх) поставили галочку и отправили товары
        p.AutoSend = true;
        p.AutoSendAt = new DateTime(2026, 11, 29, 12, 0, 0);
        p.AutoSendCount = 2;
        p.SentPlus["x"] = new ScaleSentPlu { Plu = 5, Code = "5", Name = "Сыр", Sig = "Сыр|650|кг|w|5|5" };
        p.PluNumbers["x"] = 5;
        p.BarcodeCodes["x"] = "5";
        p.Hotkeys["x"] = 3;
        p.StaleSlots[7] = "Старая ячейка";
        p.ProductIds.Add("x");
    }

    private static void AssertWorkKept(LabelScaleProfile p)
    {
        p.AutoSend.Should().BeTrue("галочка «Отправлять изменения на весы автоматически» не снимается");
        p.AutoSendAt.Should().Be(new DateTime(2026, 11, 29, 12, 0, 0));
        p.AutoSendCount.Should().Be(2);
        p.SentPlus.Should().ContainKey("x");
        p.SentPlus["x"].Sig.Should().Be("Сыр|650|кг|w|5|5", "отпечаток отправленного товара остался — иначе автоотправка слала бы его заново");
        p.PluNumbers.Should().ContainKey("x");
        p.BarcodeCodes.Should().ContainKey("x");
        p.Hotkeys.Should().ContainKey("x");
        p.StaleSlots.Should().ContainKey(7);
        p.ProductIds.Should().Contain("x");
    }

    // ───────────── C1. «Отмена» в окне настроек весов ─────────────

    [Fact]
    public void Restore_RevertsOnlyAddressNameAndCategories_AndKeepsAutoSendSentGoodsAndPlu()
    {
        var profile = NewProfile();
        var snapshot = profile.Clone(); // снимок при открытии окна
        SimulateWorkWhileSettingsWindowIsOpen(profile);
        profile.Ip = "10.0.0.99";
        profile.Port = 9999;
        profile.Name = "Другое имя";
        profile.Categories = ["Рыба"];
        profile.Brand = "rongta";

        LabelScaleStore.Restore(snapshot);

        var live = LabelScaleStore.Find(profile.Id)!;
        ReferenceEquals(live, profile).Should().BeTrue("профиль остаётся тем же объектом — ссылки окон и службы не устаревают");
        live.Ip.Should().Be("10.0.0.5");
        live.Port.Should().Be(4001);
        live.Name.Should().Be("Весы тест");
        live.Categories.Should().Equal("Мясо");
        live.Brand.Should().Be("tm");
        AssertWorkKept(live);
    }

    [AvaloniaFact]
    public async Task CancelInTheScaleSettingsWindow_DoesNotSwitchOffAutoSend()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var profile = NewProfile();
        var window = new LabelScaleEditWindow(profile);
        try
        {
            window.Show();
            UiShot.Settle(4, 30);
            SimulateWorkWhileSettingsWindowIsOpen(profile);
            window.Close(); // ✕ или «Отмена»: окно не сохраняли
            UiShot.Pump();
            window.Saved.Should().BeFalse();
            AssertWorkKept(LabelScaleStore.Find(profile.Id)!);
        }
        finally
        {
            try { window.Close(); } catch (InvalidOperationException) { /* уже закрыто */ }
            UiShot.Pump();
        }
    }

    [Fact]
    public void CompanySwitch_ForgetsScalesInMemory_SoOldCompanyProfilesDoNotLeakIntoTheNewFile()
    {
        var profile = NewProfile();
        profile.AutoSend = true;
        profile.PluNumbers["old-company-product"] = 7;
        LabelScaleStore.Save();
        LabelScaleStore.ResetMemory(); // смена компании: файл унесён, память забывается; дальше список читается из файла заново
        var reloaded = LabelScaleStore.Find(profile.Id);
        reloaded.Should().NotBeNull("в этом тесте файл на месте — профиль прочитан заново");
        ReferenceEquals(reloaded, profile).Should().BeFalse("после сброса памяти список прочитан заново, а не тот же объект");
        reloaded!.PluNumbers.Should().ContainKey("old-company-product");
    }

    // ───────────── C3. что блокирует автоотправку ─────────────

    [Theory]
    [InlineData("ScalesPluWindow", true)]
    [InlineData("LabelScaleEditWindow", true)]
    [InlineData("TmScaleSettingsWindow", true)]
    [InlineData("RongtaScaleSettingsWindow", true)]
    [InlineData("ShtrikhScaleSettingsWindow", true)]
    [InlineData("ShtrikhPcSettingsWindow", true)]
    [InlineData("CasScaleSettingsWindow", true)]
    [InlineData("MassaKScaleSettingsWindow", true)]
    [InlineData("ScaleNetworkScanWindow", true)]
    [InlineData("ScalesPreflightWindow", true)]
    [InlineData("PosSettingsWindow", false)]      // раздел «Настройки» программы владельца отправку не блокирует
    [InlineData("OwnerShellWindow", false)]
    [InlineData("MainWindow", false)]
    [InlineData("HotkeySettingsWindow", false)]
    [InlineData("SiteSettingsWindow", false)]
    [InlineData("BotSellerSettingsWindow", false)]
    [InlineData("MorningReportSettingsWindow", false)]
    [InlineData("WarehouseWindow", false)]
    public void WindowBlocksSending_OnlyScaleWindows(string typeName, bool expected) =>
        ScaleAutoSendService.WindowBlocksSending(typeName).Should().Be(expected);

    // ───────────── C5. подсказка у галочки ─────────────

    [Fact]
    public void AutoSendHint_ExplainsItWorksOnlyInTheProgramWhereItIsOnAndWhileItIsOpen_InFiveLanguages()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            var seen = new HashSet<string>();
            foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = language;
                var hint = (string)typeof(NurMarketKassa.AvaloniaHost.Views.ScalesPluWindow)
                    .GetProperty("AutoSendHint", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                hint.Should().NotBeNullOrWhiteSpace();
                seen.Add(hint).Should().BeTrue($"подсказка на {language} отличается от остальных");
                if (language == AppLanguage.Russian)
                    hint.Should().Contain("только в той программе").And.Contain("пока она открыта");
            }
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    // ───────────── D. из кассы убрана отправка на весы ─────────────

    [AvaloniaFact]
    public async Task Kassa_HasNoLabelScalesTab_Owner_Has()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, false);
        var view = new ScaleSettingsView();
        var window = new Window { Width = 1100, Height = 800, Content = view };
        window.Show();
        UiShot.Settle(4, 30);
        try
        {
            view.RefreshPluCardVisibility();
            UiShot.Settle(2, 20);
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().BeFalse("в кассе вкладки «Весы с этикетками» (список весов, «Настроить…», «Отправить товары») нет");
            view.FindControl<RadioButton>("TabWeighingButton")!.IsVisible.Should().BeTrue("взвешивание на кассе (COM) остаётся");
            view.FindControl<RadioButton>("TabBarcodeButton")!.IsVisible.Should().BeTrue("правила весовых штрихкодов остаются");
            view.FindControl<RadioButton>("TabDisplayButton")!.IsVisible.Should().BeTrue("табло цены остаётся");
            view.ShowSection(1);
            UiShot.Settle(2, 20);
            view.FindControl<Control>("PluCard")!.IsVisible.Should().BeFalse("вход на вкладку 1 из кассы не открывает список весов");
            view.FindControl<Control>("WeighingSection")!.IsVisible.Should().BeTrue("вместо неё — «Весы на кассе»");

            // 2026-11-29 (уточнение владельца): встроенные весы моноблоков (чтение веса при продаже: COM/USB/HID) остаются — вход в настройки подключения весов для взвешивания в кассе есть
            view.ShowSection(0);
            UiShot.Settle(2, 20);
            view.FindControl<Control>("WeighingSection")!.IsEffectivelyVisible.Should().BeTrue("настройки подключения весов для взвешивания доступны");
            view.FindControl<CheckBox>("ScaleEnabledCheck")!.IsEffectivelyVisible.Should().BeTrue("«Включить опрос весов» — на месте");
            view.FindControl<ComboBox>("ScaleComCombo").Should().NotBeNull("выбор COM-порта весов — на месте (показывается, когда опрос весов включён)");
            view.FindControl<Control>("PluCard")!.IsVisible.Should().BeFalse("а страницы отправки цен/PLU на весы («Весы с этикетками») в кассе нет");

            IsOwnerProp.SetValue(null, true);
            view.RefreshPluCardVisibility();
            UiShot.Settle(2, 20);
            view.FindControl<RadioButton>("TabLabelButton")!.IsVisible.Should().BeTrue("в программе владельца вкладка есть всегда (2026-11-30: без подключённого дополнения — с плашкой «Подключить»; проверка стоит на входе в «Весы»)");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Kassa_CannotOpenTheScalesWindow_FromBrandWindows_Owner_Can()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        UiShot.Pump();
        UiRobot.Reset();
        try
        {
            IsOwnerProp.SetValue(null, false);
            // ScaleUi — внутренний класс приложения: вызываем отражением, как это делают кнопки «Отправить товары…» окон марок
            typeof(NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi")!
                .GetMethod("OpenScalesWindow", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [owner, "tm"]);
            UiShot.Settle(3, 20);
            UiRobot.Opened.Any(w => w is NurMarketKassa.AvaloniaHost.Views.ScalesPluWindow).Should().BeFalse("из кассы окно «Весы» (отправка цен и PLU) не открывается");
            UiRobot.Opened.Any(w => w.GetType().Name == "ScalesPluWindow").Should().BeFalse();
        }
        finally
        {
            UiRobot.CloseAll();
            owner.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrandWindows_SendGoodsButton_OnlyInOwnerProgram(bool owner)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, owner);
        var prefs = UserPreferences.Instance;
        prefs.TmScaleIp = ""; // адрес пустой — окно при открытии к весам не обращается
        var window = new TmScaleSettingsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1100, 800));
            UiShot.Settle(6, 30);
            var send = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => UiDrive.LabelOf(b) == "Отправить товары…");
            if (owner)
                send.Should().NotBeNull("в программе владельца «Отправить товары…» на месте");
            else
                (send is null || !send.IsEffectivelyVisible).Should().BeTrue("в кассе «Отправить товары…» скрыта");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task AutoSendService_DoesNotStartInKassa_StartsInOwnerProgram()
    {
        await TestHost.WarmAsync();
        ScaleAutoSendService.ResetForTests();
        IsOwnerProp.SetValue(null, false);
        ScaleAutoSendService.Start();
        ScaleAutoSendService.IsRunning.Should().BeFalse("в кассе службы автоотправки цен на весы нет");

        IsOwnerProp.SetValue(null, true);
        ScaleAutoSendService.Start();
        ScaleAutoSendService.IsRunning.Should().BeTrue("в программе владельца служба стартует");
        ScaleAutoSendService.ResetForTests();
        ScaleAutoSendService.IsRunning.Should().BeFalse();
    }
}
