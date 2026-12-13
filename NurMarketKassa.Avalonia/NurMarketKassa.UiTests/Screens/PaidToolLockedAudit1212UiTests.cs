using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-12 (аудит 12.12): окно «подключите» — «Подключить» / «Написать в поддержку» (плитки нет) / «Обратитесь к владельцу» (кассир); окно кассы снимает подписки на FuncModules.Changed при закрытии.
/// Временные данные, эталоны не трогаются.</summary>
[Collection("UiScenarios")]
public sealed class PaidToolLockedAudit1212UiTests : IDisposable
{
    public PaidToolLockedAudit1212UiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose() => FuncModules.Reset();

    private static void Modules(params string[] ids)
    {
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", ids.Select(i => "{\"id\":\"" + i + "\",\"enabled\":false,\"source\":\"off\",\"free_on_plan\":false,\"monthly\":\"200.00\"}")) + "]}";
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    private static async Task<PaidToolLockedWindow> ShowAsync(PaidTool tool, bool mayConnect)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new PaidToolLockedWindow(tool, mayConnect);
        using var _ = UiShot.Render(window, new UiSize(900, 600));
        UiShot.Settle(4);
        return window;
    }

    [AvaloniaFact]
    public async Task NoTile_Owner_ShowsSupportButton_NotConnect()
    {
        Modules("kassa_plus"); // «Операции» (operations_pro) сервер не прислал — плитки нет
        var w = await ShowAsync(PaidTool.Operations, mayConnect: true);
        w.Action.Should().Be(PaidTools.ConnectAction.Support);
        w.ConnectButton.Should().NotBeNull();
        w.ConnectButton!.Name.Should().Be("PaidToolSupportButton");
        UiDrive.TextOf(w.ConnectButton).Should().Be("Написать в поддержку");
        UiDrive.Find<TextBlock>(w, "PaidToolPriceText").Text.Should().Contain("NurCRM");
        UiDrive.Click(w, w.ConnectButton);
        w.SupportChosen.Should().BeTrue();
        w.ConnectChosen.Should().BeFalse("в Маркетплейс вести некуда");
    }

    [AvaloniaFact]
    public async Task TilePresent_Owner_ShowsConnect_AsBefore()
    {
        Modules("kassa_plus");
        var w = await ShowAsync(PaidTool.CustomerDisplay, mayConnect: true);
        w.Action.Should().Be(PaidTools.ConnectAction.Connect);
        w.ConnectButton!.Name.Should().Be("PaidToolConnectButton");
        UiDrive.TextOf(w.ConnectButton).Should().Be("Подключить");
        UiDrive.Click(w, w.ConnectButton);
        w.ConnectChosen.Should().BeTrue();
        w.SupportChosen.Should().BeFalse();
    }

    [AvaloniaTheory]
    [InlineData(PaidTool.CustomerDisplay)]
    [InlineData(PaidTool.Operations)]
    public async Task Cashier_SeesAskOwnerText_AndOnlyClose(PaidTool tool)
    {
        Modules("kassa_plus");
        var w = await ShowAsync(tool, mayConnect: false);
        w.Action.Should().Be(PaidTools.ConnectAction.AskOwner);
        w.ConnectButton.Should().BeNull("кассир подключать не вправе");
        UiDrive.Find<TextBlock>(w, "PaidToolAskOwnerText").Text.Should().Be("Обратитесь к владельцу.");
        UiDrive.Find<Button>(w, "PaidToolCloseButton").Should().NotBeNull();
        UiDrive.AllText(w).Should().NotContain("Подключить").And.NotContain("Написать в поддержку");
        w.ConnectChosen.Should().BeFalse();
        w.SupportChosen.Should().BeFalse();
    }

    private static bool Subscribed(Delegate? handler)
    {
        var field = typeof(FuncModules).GetField("Changed", BindingFlags.NonPublic | BindingFlags.Static)!;
        return handler is not null && (field.GetValue(null) as Delegate)?.GetInvocationList().Contains(handler) == true;
    }

    private static Delegate? Handler(MainWindow main, string field) =>
        typeof(MainWindow).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main) as Delegate;

    [AvaloniaFact]
    public async Task MainWindow_UnsubscribesFromFuncModulesChanged_OnClose()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        typeof(MainWindow).GetMethod("ShowOperationsLockedNoticeIfDue", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, null);
        typeof(MainWindow).GetMethod("ShowCustomerDisplayLockedNoticeIfDue", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, null);
        var ops = Handler(main, "_operationsNoticeHandler");
        var display = Handler(main, "_customerDisplayNoticeHandler");
        Subscribed(ops).Should().BeTrue("плашка «Операции» подписана на обновление модулей");
        Subscribed(display).Should().BeTrue("плашка «Экран покупателя» — тоже");
        // Window.Close() в тестовом хосте виснет — поднимаем событие закрытия тем же путём, каким его поднимает Avalonia.
        typeof(Window).GetMethod("OnClosed", BindingFlags.NonPublic | BindingFlags.Instance, [typeof(EventArgs)])!.Invoke(main, [EventArgs.Empty]);
        Subscribed(ops).Should().BeFalse("закрытое окно не остаётся в статическом событии");
        Subscribed(display).Should().BeFalse();
    }
}
