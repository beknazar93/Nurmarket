using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 (задача бэкенда: «укажите номер телефона»): плашка на поддельном сервере — роли, «Сделано», «Убрать», неверный номер, ошибка PATCH,
/// пустой список; обязательный телефон в окне нового сотрудника. Номера вымышленные.</summary>
[Collection("UiScenarios")]
public sealed class PhoneRequestUiTests
{
    private const string TwoNotices = """
        {"count":2,"results":[
        {"id":"n1","type":"phone_request","title":"Укажите номер телефона","message":"Нужен для связи с вами.","is_read":true},
        {"id":"n2","type":"phone_request","title":"Укажите номер телефона","message":"Повторное напоминание.","is_read":false}]}
        """;

    private static async Task<FakeNurCrmServer> ServerAsync(string notices, string role = "owner")
    {
        await TestHost.WarmAsync();
        var s = UiFake.Reset();
        s.Server.Reset();
        var user = "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"" + role + "\",\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}";
        s.Json("POST", "/api/users/auth/login/", 200, "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":" + user + "}");
        s.Json("GET", "/api/users/profile/", 200, user);
        s.Json("GET", "/api/main/notifications/", 200, notices);
        await Task.Run(() => TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678"));
        return s;
    }

    private static List<string> Requests(FakeNurCrmServer s, string method, string part) =>
        s.Server.LogEntries.Where(e => e.RequestMessage.Method == method && e.RequestMessage.Path.Contains(part))
            .Select(e => e.RequestMessage.Path + "|" + e.RequestMessage.Body).ToList();

    private static (Window Window, PhoneRequestBanner Banner) Make()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var banner = new PhoneRequestBanner();
        var window = new Window { Content = new StackPanel { Children = { new TextBox { Name = "ScannerBox" }, banner } } };
        return (window, banner);
    }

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

    [AvaloniaFact]
    public async Task Owner_InvalidThenValidNumber_Done_PatchesProfile_DeletesAll()
    {
        var s = await ServerAsync(TwoNotices);
        s.Json("PATCH", "/api/users/profile/", 200, "{\"id\":\"u1\"}");
        s.Json("DELETE", "/api/main/notifications/*", 204, "");
        var (window, banner) = Make();
        using var _ = UiShot.Render(window, new UiSize(1024, 640));
        banner.IsVisible.Should().BeFalse();

        await banner.CheckAsync();
        UiShot.Settle();
        banner.IsVisible.Should().BeTrue("is_read не убирает напоминание");
        banner.TitleText.Should().Be("Укажите номер телефона");
        banner.MessageText.Should().Be("Нужен для связи с вами.");
        banner.PhoneBox.IsFocused.Should().BeFalse("фокус у сканера не забирается");

        var released = 0;
        banner.Released += () => released++;
        UiDrive.Type(window, banner.PhoneBox, "12345");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        UiShot.Pump();
        released.Should().Be(1, "Enter (и от сканера) номер не отправляет");
        Requests(s, "PATCH", "/profile/").Should().BeEmpty();

        UiDrive.Click(window, banner.DoneButton);
        banner.ErrorText.Should().Contain("от 9 до 15 цифр");
        banner.IsVisible.Should().BeTrue();
        Requests(s, "PATCH", "/profile/").Should().BeEmpty();
        Requests(s, "DELETE", "/notifications/").Should().BeEmpty();

        UiDrive.Type(window, banner.PhoneBox, "0700 123 456");
        UiDrive.Click(window, banner.DoneButton);
        await WaitAsync(() => !banner.IsVisible);
        Requests(s, "PATCH", "/profile/").Should().ContainSingle().Which.Should().Contain("996700123456");
        Requests(s, "DELETE", "/notifications/").Select(x => x.Split('|')[0]).Should().BeEquivalentTo("/api/main/notifications/n1/", "/api/main/notifications/n2/");
    }

    [AvaloniaFact]
    public async Task PatchError_KeepsBanner_ShowsReason_DeletesNothing()
    {
        var s = await ServerAsync(TwoNotices, "admin");
        s.Json("PATCH", "/api/users/profile/", 400, "{\"detail\":\"Такой номер уже занят.\"}");
        var (window, banner) = Make();
        using var _ = UiShot.Render(window, new UiSize(1024, 640));
        await banner.CheckAsync();
        UiShot.Settle();
        banner.IsVisible.Should().BeTrue();

        UiDrive.Type(window, banner.PhoneBox, "+996 700 123 456");
        UiDrive.Click(window, banner.DoneButton);
        await WaitAsync(() => banner.ErrorText.Length > 0);
        banner.ErrorText.Should().StartWith("Номер не сохранён.").And.Contain("занят");
        banner.IsVisible.Should().BeTrue();
        banner.DoneButton.IsEnabled.Should().BeTrue();
        Requests(s, "DELETE", "/notifications/").Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Remove_OnlyDeletes()
    {
        var s = await ServerAsync(TwoNotices);
        s.Json("DELETE", "/api/main/notifications/*", 204, "");
        var (window, banner) = Make();
        using var _ = UiShot.Render(window, new UiSize(1024, 640));
        await banner.CheckAsync();
        UiShot.Settle();

        UiDrive.Click(window, banner.RemoveButton);
        await WaitAsync(() => !banner.IsVisible);
        Requests(s, "DELETE", "/notifications/").Should().HaveCount(2);
        Requests(s, "PATCH", "/profile/").Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task EmptyList_AndCashier_ShowNothing()
    {
        var s = await ServerAsync("{\"count\":0,\"results\":[]}");
        var (window, banner) = Make();
        using var _ = UiShot.Render(window, new UiSize(1024, 640));
        await banner.CheckAsync();
        banner.IsVisible.Should().BeFalse();
        Requests(s, "GET", "/notifications/").Should().ContainSingle();

        s = await ServerAsync(TwoNotices, "cashier");
        await banner.CheckAsync();
        banner.IsVisible.Should().BeFalse();
        Requests(s, "GET", "/notifications/").Should().BeEmpty("кассиру список даже не запрашивается");
    }

    private static T Field<T>(AddEmployeeDialog d, string name) =>
        (T)typeof(AddEmployeeDialog).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(d)!;

    [AvaloniaFact]
    public async Task NewEmployee_PhoneIsRequired_AndNormalized()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var role = new RoleInfoDto { Id = "r1", Name = "Кассир" };
        var dialog = new AddEmployeeDialog([role]);
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        using var _ = UiShot.Render(dialog, new UiSize(1024, 640));
        Field<TextBox>(dialog, "_emailBox").Text = "new@test.kg";
        Field<TextBox>(dialog, "_firstNameBox").Text = "Тест";
        Field<TextBox>(dialog, "_lastNameBox").Text = "Тестов";
        Field<ComboBox>(dialog, "_roleBox").SelectedItem = role;
        UiShot.Pump();

        var create = UiDrive.ButtonByText(dialog, "Создать");
        UiDrive.Click(dialog, create);
        closed.Should().BeFalse();
        UiDrive.AllText(dialog).Should().Contain("Телефон *").And.Contain("телефон и выберите роль");

        Field<TextBox>(dialog, "_phoneBox").Text = "12-34";
        UiDrive.Click(dialog, create);
        closed.Should().BeFalse();
        UiDrive.AllText(dialog).Should().Contain("от 9 до 15 цифр");

        Field<TextBox>(dialog, "_phoneBox").Text = "0700 123 456";
        UiDrive.Click(dialog, create);
        await WaitAsync(() => closed);
        dialog.Phone.Should().Be("+996700123456");
    }
}
