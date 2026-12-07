using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (аудит 06.12, «Оплата долга»): сбой загрузки клиентов — причина простыми словами и кнопка «Повторить» (раньше тупик: текст без следующего шага).
/// После «Повторить» при живом сервере ошибка и кнопка исчезают.</summary>
[Collection("UiScenarios")]
public sealed class PayDebtLoadRetryUiTests
{
    public PayDebtLoadRetryUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    [AvaloniaFact]
    public async Task ClientsLoadFailure_ShowsReasonAndRetry_AndRetryRecovers()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Server.Json("GET", "/api/main/clients/", 400, "{\"detail\":\"Клиенты временно недоступны, повторите позже\"}");
        UiFake.Server.Json("GET", "/api/main/clients/debtors/", 200, "[]");
        var dialog = new PayDebtDialog();
        try
        {
            using (UiShot.Render(dialog, new UiSize(1024, 600))) { }
            UiRobot.WaitFor(() => !string.IsNullOrEmpty(dialog.ErrorMessage), 6000).Should().BeTrue("сбой загрузки клиентов показан текстом");
            UiShot.Settle(3, 30);
            dialog.ErrorMessage.Should().Contain("Не удалось загрузить клиентов").And.Contain("временно недоступны", "причина простыми словами, а не сырой текст исключения");
            var retry = UiDrive.Find<Button>(dialog, "RetryLoadButton");
            retry.IsEffectivelyVisible.Should().BeTrue("рядом с причиной — следующий шаг");
            retry.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "кнопка под сенсор");
            UiDrive.AllText(dialog).Should().Contain("Повторить");

            UiFake.Reset();
            UiFake.Server.Json("GET", "/api/main/clients/", 200, "{\"count\":0,\"next\":null,\"previous\":null,\"results\":[]}");
            UiFake.Server.Json("GET", "/api/main/clients/debtors/", 200, "[]");
            UiDrive.Click(dialog, retry);
            UiRobot.WaitFor(() => string.IsNullOrEmpty(dialog.ErrorMessage), 6000).Should().BeTrue("после «Повторить» при живом сервере ошибка снята");
            UiShot.Settle(3, 30);
            dialog.CanRetryLoad.Should().BeFalse();
            retry.IsEffectivelyVisible.Should().BeFalse();
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }
}
