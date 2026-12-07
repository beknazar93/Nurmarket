using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07: платные модули-функции на витрине (своя иконка, цена только с сервера, состояния), подключение только владельцем после подтверждения и без двойного
/// подключения, отказ по новому праву и раздел новых прав в окне «Доступы». Сервер — заглушка WireMock.</summary>
[Collection("UiScenarios")]
public sealed class FuncModulesUiTests : IDisposable
{
    private static string FuncJson(string stockSource = "off", bool stockOn = false) => """
        {"plan":"start","legacy_days":60,"items":[
        """ + string.Join(",", FuncModuleIds.All.Select(id =>
    {
        var (enabled, source, until) = id switch
        {
            "stock_pro" => (stockOn, stockSource, "null"),
            "purchasing" => (true, "legacy", "\"2027-02-05\""),
            "branches" => (true, "purchased", "\"2027-01-10\""),
            "labels_scales" => (true, "trial", "\"2026-12-14\""),
            "analytics_pro" => (true, "added", "null"),
            "clients_loyalty" => (true, "default", "null"),
            _ => (false, "off", "null"),
        };
        return $$"""{"id":"{{id}}","description":{"ru":"Описание {{id}}","ky":"Сүрөттөмө {{id}}","en":"About {{id}}","tr":"Açıklama {{id}}","uz":"Tavsif {{id}}"},"monthly":300,"price_start":300,"free_on_plan":false,"enabled":{{(enabled ? "true" : "false")}},"source":"{{source}}","until":{{until}},"permissions":["{{FuncRights.All.First(r => r.Module == id).Code}}"]}""";
    })) + "]}";

    private readonly FakeNurCrmServer _server = new();
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly Func<NurMarketApiClient?>? _apiProvider = CompanyModules.ApiProvider;
    private readonly Func<Window?, string, string, string, Task<bool>> _confirm = MarketplaceView.ModuleConfirm;
    private readonly Action<Window?, string, string, PosAlertKind> _alert = MarketplaceView.AddonRequestAlert;
    private readonly Action<Window?, string, string> _rightAlert = FuncRightGate.Alert;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "func-ui-" + Guid.NewGuid().ToString("N")[..8]);

    public FuncModulesUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        CompanyModules.DirOverride = _dir;
        CompanyModules.ResetForTests();
        FuncModules.Reset();
        FuncRights.Reset();
        UserPreferences.Instance.LastDataAccountKey = "c:ui-func-modules";
        User("""{"id":"u1","role":"owner"}""");
    }

    public void Dispose()
    {
        MarketplaceView.ModuleConfirm = _confirm;
        MarketplaceView.AddonRequestAlert = _alert;
        FuncRightGate.Alert = _rightAlert;
        CompanyModules.ApiProvider = _apiProvider;
        CompanyModules.ResetForTests();
        CompanyModules.DirOverride = null;
        FuncModules.Reset();
        FuncRights.Reset();
        EmployeeAccessGate.CurrentUserProvider = _user;
        UserPreferences.Instance.LastDataAccountKey = _account;
        ModalShell.WorkingAreaForTests = null;
        _server.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static void User(string json)
    {
        var user = Json(json);
        EmployeeAccessGate.CurrentUserProvider = () => user;
    }

    private static void Show(string json) => FuncModules.SetForTests(FuncModulesSnapshot.Parse(Json(json)));

    private int Puts => _server.Server.LogEntries.Count(e => e.RequestMessage.Method == "PUT" && e.RequestMessage.Path == "/api/users/company/modules/");

    // ───────────── карточки ─────────────

    [AvaloniaFact]
    public async Task Cards_have_own_icon_server_price_and_state()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        // в реестре модулей компании те же коды (kind "func") — общей карточки «Включить» без подтверждения быть не должно
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(Json("""{"profile":"grocery","modules":[],"items":[{"id":"stock_pro","enabled":false,"source":"off"}],"catalog":[{"id":"stock_pro","kind":"func","name":"Склад Pro","group":"func"}]}""")));
        Show(FuncJson());
        var commands = new List<string>();
        var items = new LocalMarketplaceCatalogSource(commands.Add).GetItems();

        items.Should().NotContain(i => i.Id == "module:stock_pro");
        var cards = items.Where(i => i.Id.StartsWith("func:", StringComparison.Ordinal)).ToList();
        cards.Should().HaveCount(11);
        cards.Select(c => c.IconKey).Should().OnlyHaveUniqueItems().And.NotContain("puzzle-outline").And.NotContain(MarketplaceModuleContent.FallbackIcon);
        cards.Select(c => c.IconKey).Should().OnlyContain(k => MarketplaceIcons.Has(k));
        cards.Should().OnlyContain(c => c.ShortDescription.StartsWith("Описание ") && c.Line.Length > 0 && c.Title.Length > 0);

        var stock = cards.Single(c => c.Id == "func:stock_pro");
        stock.Price!.Label.Should().Be("300 сом/мес");
        stock.Status.Should().Be(MarketplaceStatus.Available);
        stock.Primary!.Label.Should().Be("Подключить");
        stock.Primary.Run();
        commands.Should().Equal("func-on:stock_pro");
        cards.Single(c => c.Id == "func:purchasing").StatusText.Should().Be("По старым условиям");
        cards.Single(c => c.Id == "func:purchasing").Note.Should().Contain("05.02.2027");
        cards.Single(c => c.Id == "func:branches").StatusText.Should().Be("Куплен до 10.01.2027");
        cards.Single(c => c.Id == "func:labels_scales").StatusText.Should().Be("Проба до 14.12.2026");
        cards.Single(c => c.Id == "func:analytics_pro").StatusText.Should().Be("Подключён");
        cards.Single(c => c.Id == "func:analytics_pro").Secondary.Should().ContainSingle(a => a.Label == "Отключить");
        cards.Single(c => c.Id == "func:clients_loyalty").StatusText.Should().Be(TariffGate.IncludedInPlanText);
        cards.Single(c => c.Id == "func:clients_loyalty").Secondary.Should().BeEmpty();
        cards.Single(c => c.Id == "func:purchasing").Secondary.Should().BeEmpty("старые условия не отключаем");

        FuncModules.Reset();
        new LocalMarketplaceCatalogSource(_ => { }).GetItems().Should().NotContain(i => i.Id.StartsWith("func:", StringComparison.Ordinal), "старый сервер — как раньше");
    }

    // ───────────── подключение ─────────────

    [AvaloniaFact]
    public async Task Connect_only_owner_only_after_confirm_once_and_error_marks_nothing()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        CompanyModules.ApiProvider = () => api;
        _server.Json("GET", "/api/users/func-modules/", 200, FuncJson());
        _server.Error("PUT", "/api/users/company/modules/", 500);
        Show(FuncJson());
        var alerts = new List<string>();
        MarketplaceView.AddonRequestAlert = (_, _, text, _) => alerts.Add(text);
        var asked = new List<string>();
        var answer = new TaskCompletionSource<bool>();
        MarketplaceView.ModuleConfirm = (_, _, text, _) => { asked.Add(text); return answer.Task; };
        var view = new MarketplaceView();

        User("""{"id":"u2","role":"cashier"}""");
        await view.ConnectFuncModuleAsync("stock_pro");
        asked.Should().BeEmpty("кассиру окно подтверждения не показываем");
        alerts.Should().ContainSingle().Which.Should().Contain("владелец");
        Puts.Should().Be(0);

        User("""{"id":"u1","role":"owner"}""");
        answer.SetResult(false);
        await view.ConnectFuncModuleAsync("stock_pro");
        asked.Should().ContainSingle().Which.Should().Contain("Склад Pro").And.Contain("300 сом").And.Contain("в месяц");
        Puts.Should().Be(0, "владелец отказался");

        asked.Clear();
        alerts.Clear();
        answer = new TaskCompletionSource<bool>();
        var first = view.ConnectFuncModuleAsync("stock_pro");
        var second = view.ConnectFuncModuleAsync("stock_pro"); // двойной клик
        answer.SetResult(true);
        await first;
        await second;
        asked.Should().HaveCount(1);
        Puts.Should().Be(1);
        alerts.Should().ContainSingle("сервер ответил ошибкой");
        FuncModules.Snapshot!.Item("stock_pro")!.Enabled.Should().BeFalse("при ошибке ничего не отмечаем подключённым");
    }

    // ───────────── отказ по праву ─────────────

    [AvaloniaFact]
    public async Task Explicit_false_right_shows_clear_message()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        User("""{"id":"u2","role":"cashier"}""");
        var shown = new List<string>();
        FuncRightGate.Alert = (_, _, text) => shown.Add(text);

        FuncRightGate.Allow(null, FuncRights.Consignment).Should().BeTrue("ответа сервера нет — как раньше");
        FuncRights.SetForTests(Json("""{"privileged":false,"permissions":{"can_consignment":{"granted":false,"explicit":true}}}"""));
        FuncRightGate.Allow(null, FuncRights.Consignment).Should().BeFalse();
        shown.Should().ContainSingle().Which.Should().Contain("Консигнация");

        User("""{"id":"u2","role":"owner"}""");
        FuncRightGate.Allow(null, FuncRights.Consignment).Should().BeTrue("владельца не запираем");
    }

    // ───────────── окна ─────────────

    private static readonly AppLanguage[] Languages = [AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek];

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.English => "en", AppLanguage.Turkish => "tr", AppLanguage.Uzbek => "uz", _ => "ru" };

    public static IEnumerable<object[]> MarketCases() => Languages.SelectMany(l => new[] { new object[] { l, UiTheme.Light }, new object[] { l, UiTheme.Touch } });

    [AvaloniaTheory]
    [MemberData(nameof(MarketCases))]
    public async Task Marketplace_with_module_cards_does_not_overlap_or_clip(AppLanguage lang, UiTheme theme)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Show(FuncJson());
        ModalShell.WorkingAreaForTests = new Size(1024, 600);
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            foreach (var id in new[] { "func:stock_pro", "func:purchasing", "func:branches", "func:ai_nur" })
            {
                Show(FuncJson()); // открытие витрины перечитывает ответ — держим подставленный
                store.OpenItem(id);
                UiShot.Settle();
                var name = $"func-modules-{id[5..]}-{Code(lang)}-{theme}";
                using (var shot = UiShot.Render(window))
                using (var image = SKImage.FromBitmap(shot))
                using (var data = image.Encode(SKEncodedImageFormat.Png, 90))
                {
                    var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
                }
                FormFieldsOverlapUiTests.FindViolations(window, name).Select(v => v.Key + " — " + v.Detail).ToList().Should().BeEmpty(name);
                TextClipChecker.Find(window, name, Code(lang)).Select(v => v.Key + " — " + v.Detail).ToList().Should().BeEmpty(name);
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(MarketCases))]
    public async Task Connect_confirmation_does_not_overlap_or_clip(AppLanguage lang, UiTheme theme)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Show(FuncJson());
        (string Title, string Text, string Button) asked = default;
        MarketplaceView.ModuleConfirm = (_, title, text, button) => { asked = (title, text, button); return Task.FromResult(false); };
        await new MarketplaceView().ConnectFuncModuleAsync("stock_pro");
        asked.Text.Should().Contain("300");

        await NewWindowCheck.Check(() => new PosConfirmDialog(asked.Title, asked.Text, asked.Button, enterCancels: true), "func-confirm", theme, lang, new UiSize(1024, 768));
    }

    private static string CatalogJson() => """{"groups":[{"code":"base","name":{"ru":"Основное (бесплатно)"},"permissions":[{"code":"can_view_document","name":{"ru":"Документы","ky":"Документтер","en":"Documents","tr":"Belgeler","uz":"Hujjatlar"}}]},"""
        + string.Join(",", FuncModuleIds.All.Select(id => $$"""{"code":"{{id}}","permissions":["""
            + string.Join(",", FuncRights.All.Where(r => r.Module == id).Select(r => $$"""{"code":"{{r.Code}}","legacy_from":"can_view_document"}""")) + "]}")) + "]}";

    private static EmployeeFuncRightsSection Section() => EmployeeFuncRightsSection.Create(FuncRightsCatalog.Parse(Json(CatalogJson()))!,
        FuncRights.All.ToDictionary(r => r.Code, r => r.Code == FuncRights.UseAi ? (bool?)false : null))!;

    [AvaloniaFact]
    public async Task Employee_dialog_new_rights_save_only_changes()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var section = Section();
        section.Changes.Should().BeEmpty();
        var sent = 0;
        var dialog = new EmployeeAccessDialog("Айгуль", new EmployeeAccessFlags { CanViewSale = true }, _ => { sent++; return Task.CompletedTask; }, section);
        var oldDelay = EmployeeAccessDialog.CloseDelayMs;
        EmployeeAccessDialog.CloseDelayMs = 60_000;
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1024, 640));
            dialog.HasChanges.Should().BeFalse();
            var text = UiDrive.AllText(dialog);
            text.Should().Contain("Права по модулям").And.Contain("Склад Pro").And.Contain("Консигнация").And.Contain("по праву «Документы»");

            UiDrive.Find<ComboBox>(dialog, "FuncRight_can_use_ai").SelectedIndex.Should().Be(2, "было запрещено");
            UiDrive.Find<ComboBox>(dialog, "FuncRight_can_use_ai").SelectedIndex = 0;
            UiDrive.Find<ComboBox>(dialog, "FuncRight_can_consignment").SelectedIndex = 2;
            UiShot.Settle();
            dialog.HasChanges.Should().BeTrue();
            section.Changes.Should().HaveCount(2);
            section.Changes["can_use_ai"].Should().BeNull();
            section.Changes["can_consignment"].Should().Be(false);

            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "AccessSaveButton"));
            UiShot.Settle(6);
            sent.Should().Be(1);
            dialog.Saved.Should().BeTrue();
        }
        finally
        {
            EmployeeAccessDialog.CloseDelayMs = oldDelay;
            dialog.Close();
            UiShot.Pump();
        }
    }

    [Fact]
    public void Old_server_employee_has_no_new_section()
    {
        EmployeeFuncRightsSection.HasNewRights(new Dictionary<string, bool?> { ["can_view_sale"] = true }).Should().BeFalse();
        EmployeeFuncRightsSection.HasNewRights(new Dictionary<string, bool?> { ["can_use_ai"] = null }).Should().BeTrue();
    }

    public static IEnumerable<object[]> DialogCases() => NewWindowCheck.Matrix()
        .Concat(new[] { new object[] { 1024, 768, UiTheme.Touch, AppLanguage.English }, new object[] { 1024, 768, UiTheme.Touch, AppLanguage.Turkish } });

    [AvaloniaTheory]
    [MemberData(nameof(DialogCases))]
    public async Task Employee_dialog_with_new_rights_does_not_overlap_or_clip(int width, int height, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new EmployeeAccessDialog("Айгуль Сатыбалдиева", new EmployeeAccessFlags(), _ => Task.CompletedTask, Section()),
            "func-rights", theme, lang, new UiSize(width, height), after: w =>
            {
                // раздел новых прав — ниже галочек: прокручиваем к нему, чтобы он попал в проверку и на снимок
                w.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == "FuncRightsSection").BringIntoView();
                return Task.CompletedTask;
            });
    }
}
