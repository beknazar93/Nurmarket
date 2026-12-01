using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-30 (задача K, ответ Умара): новые филиалы добавляет ТОЛЬКО техподдержка, POST users/branches/ от клиента отвечает 403. В «Филиалах» вместо «＋ Новый филиал» — «Написать в поддержку»
/// (обращение через существующее окно поддержки), на сервер ничего не уходит; список филиалов, правка, выключение и перемещения на месте.</summary>
[Collection("UiScenarios")]
public sealed class BranchesAddViaSupportUiTests
{
    private static int BranchPosts() =>
        UiFake.Server.Server.LogEntries.Count(e => e.RequestMessage.Method == "POST" && (e.RequestMessage.Path ?? "").Contains("/api/users/branches"));

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, "Написать в поддержку", "Чтобы добавить филиал, обратитесь в техподдержку.")]
    [InlineData(AppLanguage.English, "Contact support", "To add a branch, contact technical support.")]
    [InlineData(AppLanguage.Kyrgyz, "Колдоого жазуу", "Филиал кошуу үчүн техкөмөккө кайрылыңыз.")]
    public async Task NewBranchButton_IsReplacedBySupport_AndSendsNothingToTheServer(AppLanguage lang, string button, string sentence)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("owner@test.kg", "12345678");
        UiFake.Server.Json("GET", "/api/users/branches/", 200, "{\"count\":1,\"results\":[{\"id\":\"b1\",\"name\":\"Филиал Восток\",\"code\":\"east\",\"address\":\"Бишкек\",\"phone\":\"\",\"email\":\"\",\"timezone\":\"Asia/Bishkek\",\"is_active\":true}]}");
        var window = new BranchesWindow();
        UiRobot.Reset(window);
        using var guard = UiRobot.Guard();
        var posts = BranchPosts();
        var supportOpened = 0;
        string? prefilled = null;
        UiRobot.WhenOpened<SupportRequestWindow>(w =>
        {
            supportOpened++;
            prefilled = UiDrive.AllText(w);
            w.Close();
        });
        try
        {
            window.Show();
            UiRobot.WaitFor(() => UiDrive.AllText(window).Contains("Филиал Восток"), 8000).Should().BeTrue("список филиалов загрузился");

            var all = UiDrive.AllText(window);
            all.Should().NotContain("Новый филиал").And.NotContain("New branch").And.NotContain("Жаңы филиал", "кнопки «＋ Новый филиал» больше нет");
            all.Should().Contain(sentence, "подсказка: филиалы добавляет техподдержка");
            var support = UiDrive.ButtonByText(window, button);

            UiDrive.Click(window, support);
            UiRobot.WaitFor(() => supportOpened > 0, 5000).Should().BeTrue("открылось обращение в поддержку");

            supportOpened.Should().Be(1);
            BranchPosts().Should().Be(posts, "на сервер POST users/branches/ не уходит");
            UiRobot.Problems.Should().BeEmpty();
            // список и правка филиалов не тронуты
            UiDrive.AllText(window).Should().Contain("Филиал Восток");
        }
        finally
        {
            UiRobot.CloseAll();
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task EditDialog_WithoutBranch_NeverPosts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("owner@test.kg", "12345678");
        var posts = BranchPosts();
        var dialog = new BranchEditDialog(null);
        UiRobot.Reset(dialog);
        using var guard = UiRobot.Guard();
        try
        {
            dialog.Show();
            UiShot.Settle(3, 20);
            var name = dialog.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
            UiDrive.Type(dialog, name, "Новый");
            UiDrive.Click(dialog, UiDrive.ButtonByText(dialog, "Сохранить"));
            UiShot.Settle(3, 30);

            BranchPosts().Should().Be(posts, "создание филиала с клиента убрано: сервер не вызывается");
            UiDrive.AllText(dialog).Should().Contain("Чтобы добавить филиал, обратитесь в техподдержку.");
        }
        finally
        {
            UiRobot.CloseAll();
            dialog.Close();
            UiShot.Pump();
        }
    }
}
