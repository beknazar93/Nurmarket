using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Devices;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-25 (ответ бэкенда #0027a): окно владельца «Кассы магазина» на поддельном сервере — список (на связи / «связь была N назад», «устарела, обновите»),
/// без налезаний и обрезки на 1024×600 и 1366×768 в ru/ky, светлой/тёмной/сенсорной теме; «Забыть» (только владелец, DELETE и перезагрузка); 404, пусто и ошибка — понятным текстом.</summary>
[Collection("UiScenarios")]
public sealed class ShopDevicesWindowUiTests
{
    private const string List = """
        {"count":3,"results":[
        {"device_key":"kOLD0000aaaa","kind":"kassa","name":"Касса у входа","app_version":"1.18.10","cashbox":"c2","cashbox_name":"Касса №2","user":{"full_name":"Айгуль Токтогулова"},"last_seen_at":"2026-12-25T09:00:00Z","online":false},
        {"device_key":"kNEW0000bbbb","kind":"kassa","name":"DESKTOP-KASSA1","app_version":"1.18.15","cashbox":"c1","cashbox_name":"Касса №1","user":"Бакыт","last_seen_at":"2026-12-25T09:59:30Z","online":true},
        {"device_key":"kNULL000cccc","kind":"kassa","name":"Android 3f2a","app_version":"","cashbox":null,"cashbox_name":null,"user":null,"last_seen_at":null,"online":false}]}
        """;

    private static readonly DateTimeOffset ServerNow = DateTimeOffset.Parse("2026-12-25T10:00:00Z");

    private static async Task<FakeNurCrmServer> ServerAsync(int status, string body, string role = "owner")
    {
        await TestHost.WarmAsync();
        var s = UiFake.Reset();
        if (role != "owner")
        {
            s.Server.Reset();
            var user = "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"" + role + "\",\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}";
            s.Json("POST", "/api/users/auth/login/", 200, "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":" + user + "}");
            s.Json("GET", "/api/users/profile/", 200, user);
        }
        s.Json("GET", "/api/users/company/devices/", status, body);
        await Task.Run(() => TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678"));
        return s;
    }

    private static List<string> Requests(FakeNurCrmServer s, string method) =>
        s.Server.LogEntries.Where(e => e.RequestMessage.Method == method && e.RequestMessage.Path.Contains("/company/devices/"))
            .Select(e => e.RequestMessage.Path).ToList();

    private static ShopDevicesWindow Make(Func<ShopDevice, Task<bool>>? confirm = null) =>
        new(null, confirm: confirm ?? (_ => Task.FromResult(true)), serverNow: () => ServerNow, currentVersion: "1.18.15");

    private static async Task WaitAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until)
        {
            await Task.Delay(25);
            UiShot.Pump();
        }
        done().Should().BeTrue("ждали ответа заглушки");
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, UiTheme.Light, 1024, 600)]
    [InlineData(AppLanguage.Kyrgyz, UiTheme.Light, 1024, 600)]
    [InlineData(AppLanguage.Kyrgyz, UiTheme.Dark, 1366, 768)]
    [InlineData(AppLanguage.Kyrgyz, UiTheme.Touch, 1024, 600)]
    public async Task List_shows_status_version_and_fits(AppLanguage lang, UiTheme theme, int width, int height)
    {
        await ServerAsync(200, List);
        UiShot.Setup(theme, lang);
        var window = Make();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            await WaitAsync(() => window.Devices.Count == 3);
            UiShot.Settle();

            var text = UiDrive.AllText(window);
            var ru = lang == AppLanguage.Russian;
            text.Should().Contain(ru ? "Кассы магазина" : "Дүкөндүн кассалары");
            text.Should().Contain(ru ? "На связи" : "Байланышта");
            text.Should().Contain(ru ? "Связь была 1 ч назад" : "Байланыш 1 саат мурун болгон", "время — по часам сервера");
            text.Should().Contain(ru ? "Связи ещё не было" : "Байланыш али болгон эмес");
            text.Should().Contain(ru ? "устарела, обновите" : "эскирген, жаңыртыңыз", "1.18.10 ниже версии программы владельца");
            text.Should().Contain("Касса №1").And.Contain("Айгуль Токтогулова").And.Contain("1.18.15");
            text.Should().Contain(ru ? "На связи: 1 из 3" : "Байланышта: 3 ичинен 1");
            window.MessageText.Should().BeEmpty();
            window.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible && UiDrive.LabelOf(b) == (ru ? "Забыть" : "Унутуу")).Should().Be(3, "владелец может забыть любое устройство");

            OverlapProbe.Find(window).Should().BeEmpty("на {0}×{1} ничего не налезает", width, height);
            TextClipChecker.Find(window, "shopdevices", lang.ToString()).Select(v => v.Detail).Should().BeEmpty("тексты не обрезаны");
        }
        finally
        {
            window.Close();
            UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        }
    }

    [AvaloniaFact]
    public async Task Forget_asks_deletes_and_reloads()
    {
        var s = await ServerAsync(200, List);
        s.Json("DELETE", "/api/users/company/devices/*", 204, "");
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var asked = new List<string>();
        var answer = false;
        var window = Make(d => { asked.Add(d.Key); return Task.FromResult(answer); });
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            await WaitAsync(() => window.Devices.Count == 3);

            UiDrive.Click(window, UiDrive.ButtonByText(window, "Забыть устройство Касса у входа"));
            asked.Should().Equal("kOLD0000aaaa");
            Requests(s, "DELETE").Should().BeEmpty("«Отмена» — ничего не удаляется");

            answer = true;
            UiDrive.Click(window, UiDrive.ButtonByText(window, "Забыть устройство Касса у входа"));
            await WaitAsync(() => Requests(s, "DELETE").Count == 1 && Requests(s, "GET").Count >= 2 && window.RefreshButton.IsEnabled);
            Requests(s, "DELETE").Should().Equal("/api/users/company/devices/kOLD0000aaaa/");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Admin_sees_the_list_but_cannot_forget()
    {
        await ServerAsync(200, List, role: "admin");
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new ShopDevicesWindow(null, serverNow: () => ServerNow, currentVersion: "1.18.15");
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            await WaitAsync(() => window.Devices.Count == 3);
            window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(UiDrive.LabelOf).Should().NotContain("Забыть", "DELETE — только владелец");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(404, "{\"detail\":\"Not found.\"}", "Сервер пока не поддерживает список касс")]
    [InlineData(200, "{\"count\":0,\"results\":[]}", "Пока ни одна касса не сообщила о себе")]
    [InlineData(400, "{\"detail\":\"error\"}", "нет связи с сервером")] // не 5xx: тот не должен объявлять «аварию сервера» соседним сценариям
    public async Task Unsupported_empty_and_error_are_explained(int status, string body, string expected)
    {
        await ServerAsync(status, body);
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Make();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            await WaitAsync(() => window.MessageText.Length > 0);
            window.MessageText.Should().Contain(expected);
            window.Devices.Should().BeEmpty();
            OverlapProbe.Find(window).Should().BeEmpty();
        }
        finally
        {
            window.Close();
        }
    }
}
