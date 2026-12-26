using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Devices;

namespace NurMarketKassa.Tests.Devices;

/// <summary>2026-12-25 (ответ бэкенда #0027a): сигнал кассы company/devices/heartbeat/ — тело (все поля, формат и постоянство ключа), расписание без лавин,
/// выключение при 404/403 до смены аккаунта; разбор списка company/devices/, «устарела» и «связь была N назад» по часам сервера.</summary>
[Collection("OwnerModeSerial")] // DeviceIdentity и язык — общие статические, как в DeviceKeyStabilityTests
public sealed class DeviceHeartbeatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-heartbeat-" + Guid.NewGuid().ToString("N"));
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;
    private readonly Func<string?> _name = DeviceIdentity.NameProvider;
    private readonly List<IReadOnlyDictionary<string, object?>> _sent = new();
    private string _account = "u1|company-a";

    public DeviceHeartbeatTests()
    {
        Directory.CreateDirectory(_dir);
        DeviceIdentity.DirOverride = _dir;
        DeviceIdentity.ResetForTests();
        DeviceIdentity.NameProvider = () => "Касса 1";
        DeviceHeartbeat.ResetForTests();
        DeviceHeartbeat.IsKassa = () => true;
        DeviceHeartbeat.Ready = () => true;
        DeviceHeartbeat.AccountProvider = () => _account;
        DeviceHeartbeat.CashboxProvider = () => "3fa85f64-5717-4562-b3fc-2c963f66afa6";
        DeviceHeartbeat.CanPrintProvider = () => true;
        DeviceHeartbeat.Sender = (body, _) => { _sent.Add(body); return Task.CompletedTask; };
        UserPreferences.Instance.Language = AppLanguage.Russian;
    }

    public void Dispose()
    {
        DeviceHeartbeat.ResetForTests();
        DeviceIdentity.NameProvider = _name;
        DeviceIdentity.DirOverride = null;
        DeviceIdentity.ResetForTests();
        UserPreferences.Instance.Language = _lang;
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Body_has_every_field_and_a_server_valid_key_that_does_not_change()
    {
        var body = DeviceHeartbeat.BuildBody();
        body.Keys.Should().BeEquivalentTo("device_key", "kind", "name", "app_version", "cashbox", "can_print");
        body["kind"].Should().Be("kassa");
        body["name"].Should().Be("Касса 1");
        body["app_version"].Should().Be(AppVersionInfo.CurrentVersionLabel);
        body["cashbox"].Should().Be("3fa85f64-5717-4562-b3fc-2c963f66afa6");
        body["can_print"].Should().Be(true);
        var key = (string)body["device_key"]!;
        key.Should().MatchRegex("^[A-Za-z0-9_-]{8,64}$", "правило сервера для device_key");

        DeviceIdentity.ResetForTests(); // перезапуск кассы
        DeviceHeartbeat.BuildBody()["device_key"].Should().Be(key, "ключ постоянный — иначе сервер видит каждую минуту новое устройство");
        File.ReadAllText(Path.Combine(_dir, "device-key.txt")).Trim().Should().Be(key);
        CompanyStoreRegistry.Classify("device-key.txt").Should().Be(CompanyStoreRegistry.StoreKind.Terminal, "ключ — свойство ПК, при смене компании не стирается");

        var json = JsonSerializer.Serialize(body);
        json.Should().NotContain("pending_sales").And.NotContain("last_sync_at").And.NotContain("platform", "этих полей сервер пока не хранит");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("касса без id")]
    public void Unknown_cashbox_is_not_sent_and_no_printer_means_false(string? cashbox)
    {
        DeviceHeartbeat.CashboxProvider = () => cashbox;
        DeviceHeartbeat.CanPrintProvider = () => false;
        var body = DeviceHeartbeat.BuildBody();
        body.Should().NotContainKey("cashbox", "cashbox «можно не слать»; null или мусор сервер мог бы отклонить");
        body["can_print"].Should().Be(false);
    }

    [Fact]
    public async Task Sends_only_when_ready_and_only_from_the_kassa()
    {
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Sent);
        _sent.Should().ContainSingle();

        DeviceHeartbeat.Ready = () => false; // не вошли, нет связи или идёт оплата
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Skipped);
        DeviceHeartbeat.Ready = () => true;
        DeviceHeartbeat.IsKassa = () => false; // программа владельца
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Skipped);
        _sent.Should().ContainSingle("пропуск — без запроса");
    }

    [Theory]
    [InlineData(404)]
    [InlineData(403)]
    public async Task Not_found_or_forbidden_turns_it_off_until_the_account_changes(int status)
    {
        var calls = 0;
        DeviceHeartbeat.Sender = (_, _) => { calls++; throw new ApiException("нет", status); };

        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Disabled);
        for (var i = 0; i < 5; i++)
            (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Disabled);
        calls.Should().Be(1, "после 404/403 сервер больше не спрашиваем — до перезапуска или смены аккаунта");

        _account = "u2|company-b";
        DeviceHeartbeat.Sender = (body, _) => { calls++; _sent.Add(body); return Task.CompletedTask; };
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Sent, "другой аккаунт — пробуем снова");
        calls.Should().Be(2);
    }

    [Fact]
    public async Task Other_errors_are_quiet_and_do_not_retry_or_switch_off()
    {
        var calls = 0;
        DeviceHeartbeat.Sender = (_, _) => { calls++; throw new HttpRequestException("нет сети"); };
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Failed);
        calls.Should().Be(1, "без повторов внутри такта — следующий раз по расписанию");

        DeviceHeartbeat.Sender = (_, _) => { calls++; throw new ApiException("сбой", 500); };
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Failed);
        DeviceHeartbeat.Sender = (body, _) => { calls++; _sent.Add(body); return Task.CompletedTask; };
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Sent, "500 и нет сети не выключают сигнал");
        calls.Should().Be(3);
        DeviceHeartbeat.Interval.Should().Be(TimeSpan.FromSeconds(60), "сервер считает «на связи» до 120 с — раз в минуту");
    }

    [Fact]
    public async Task Unknown_cashbox_is_resent_without_it_and_skipped_until_the_cashbox_or_account_changes()
    {
        var bodies = new List<IReadOnlyDictionary<string, object?>>();
        var cashbox = "3fa85f64-5717-4562-b3fc-2c963f66afa6";
        DeviceHeartbeat.CashboxProvider = () => cashbox;
        DeviceHeartbeat.Sender = (body, _) =>
        {
            bodies.Add(new Dictionary<string, object?>(body));
            if (body.ContainsKey("cashbox") && (string)body["cashbox"]! == "3fa85f64-5717-4562-b3fc-2c963f66afa6")
                throw new ApiException("{\"code\":\"cashbox_not_found\"}", 400, JsonDocument.Parse("{\"code\":\"cashbox_not_found\"}").RootElement.Clone());
            return Task.CompletedTask;
        };

        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Sent, "тот же сигнал сразу повторён без кассы — связь отмечена");
        bodies.Should().HaveCount(2);
        bodies[0].Should().ContainKey("cashbox");
        bodies[1].Should().NotContainKey("cashbox");
        bodies[1]["device_key"].Should().Be(bodies[0]["device_key"]);

        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Sent);
        bodies.Should().HaveCount(3, "дальше сразу без кассы — без лишнего 400 каждую минуту");
        bodies[2].Should().NotContainKey("cashbox");

        cashbox = "7c9e6679-7425-40de-944b-e07fc1f90ae7"; // кассу сменили
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Sent);
        bodies[3]["cashbox"].Should().Be(cashbox);

        cashbox = "3fa85f64-5717-4562-b3fc-2c963f66afa6";
        _account = "u2|company-b"; // другой аккаунт — прежнюю кассу пробуем снова
        await DeviceHeartbeat.TickAsync();
        bodies[4]["cashbox"].Should().Be(cashbox);
    }

    [Fact]
    public async Task Other_400_does_not_drop_the_cashbox_or_switch_off()
    {
        var bodies = new List<IReadOnlyDictionary<string, object?>>();
        DeviceHeartbeat.Sender = (body, _) => { bodies.Add(body); throw new ApiException("{\"name\":[\"too long\"]}", 400); };
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Failed);
        (await DeviceHeartbeat.TickAsync()).Should().Be(DeviceHeartbeat.TickResult.Failed);
        bodies.Should().HaveCount(2, "без повтора внутри такта");
        bodies.Should().OnlyContain(b => b.ContainsKey("cashbox"));
    }

    private const string List = """
        {"count":4,"results":[
        {"device_key":"kOLD0000aaaa","kind":"kassa","name":"Касса 2","app_version":"1.18.10","cashbox":"c2","cashbox_name":"Касса №2","user":{"full_name":"Айгуль"},"last_seen_at":"2026-12-25T09:00:00Z","online":false},
        {"device_key":"kNEW0000bbbb","kind":"kassa","name":"Касса 1","app_version":"1.18.15","cashbox":"c1","cashbox_name":"Касса №1","user":"Бакыт","last_seen_at":"2026-12-25T09:59:30Z","online":true},
        {"device_key":"kNULL000cccc","kind":"kassa","name":"Планшет","app_version":"","cashbox":null,"cashbox_name":null,"user":7,"last_seen_at":null,"online":false},
        {"kind":"kassa","name":"без ключа"}]}
        """;

    [Fact]
    public void List_is_parsed_sorted_and_outdated_versions_are_marked()
    {
        using var doc = JsonDocument.Parse(List);
        var devices = ShopDevicesApi.Sort(ShopDevicesApi.Parse(doc.RootElement));
        devices.Select(d => d.Name).Should().Equal("Касса 1", "Касса 2", "Планшет");
        devices[0].Should().Match<ShopDevice>(d => d.Online && d.User == "Бакыт" && d.CashboxName == "Касса №1" && d.CashboxId == "c1");
        devices[1].User.Should().Be("Айгуль");
        devices[2].Should().Match<ShopDevice>(d => d.User == "7" && d.CashboxId == null && d.LastSeenAt == null);

        ShopDevicesApi.IsOutdated("1.18.10", "1.18.15").Should().BeTrue();
        ShopDevicesApi.IsOutdated("1.18.15", "1.18.15").Should().BeFalse();
        ShopDevicesApi.IsOutdated("1.19.0", "1.18.15").Should().BeFalse();
        ShopDevicesApi.IsOutdated("1.18.9", "1.18.15").Should().BeTrue("сравнение по числам, не по строке");
        ShopDevicesApi.IsOutdated("", "1.18.15").Should().BeFalse("непонятная версия — не «устарела»");
        ShopDevicesApi.IsOutdated("kassa/1.17.0", "1.18.15").Should().BeFalse();
    }

    private static ShopDevice Dev(string key, string kind, string version, DateTimeOffset? seen, bool online = false) =>
        new(key, kind, key, version, null, "", "", seen, online);

    [Fact]
    public void Outdated_is_against_newest_till_of_same_kind_seen_within_7_days()
    {
        // 2026-12-26 (аудит владельца, п. 1): мерило — самая новая версия среди касс того же типа, бывших на связи за 7 дней (часы сервера),
        // а не версия программы владельца.
        var now = DateTimeOffset.Parse("2026-12-25T10:00:00Z");
        var devices = new[]
        {
            Dev("a", "kassa", "1.18.15", now.AddMinutes(-1), online: true),
            Dev("b", "kassa", "1.18.10", now.AddDays(-2)),
            Dev("c", "kassa", "1.17.0", now.AddDays(-8)),        // давно не на связи — не считается и не задаёт мерило
            Dev("d", "kassa", "1.19.0", now.AddDays(-30)),       // давно не на связи — новая версия не делает остальных «старыми»
            Dev("e", "mobile", "1.18.36", now.AddHours(-3)),     // другой тип — своё мерило
            Dev("f", "mobile", "1.18.30", now.AddDays(-6.9)),
            Dev("g", "kassa", "", now.AddMinutes(-5)),           // непонятная версия — не «устарела»
            Dev("h", "kassa", "1.18.9", null),                   // связи не было — не считается
        };
        ShopDevicesApi.OutdatedKeys(devices, now).Should().BeEquivalentTo(new[] { "b", "f" });

        // Все кассы на одной версии — ни одна не «устарела», даже если программа владельца новее.
        ShopDevicesApi.OutdatedKeys(new[] { Dev("x", "kassa", "1.18.10", now, true), Dev("y", "kassa", "1.18.10", now.AddDays(-1)) }, now)
            .Should().BeEmpty();
        // Граница 7 суток включительно.
        ShopDevicesApi.OutdatedKeys(new[] { Dev("x", "kassa", "1.18.15", now, true), Dev("y", "kassa", "1.18.1", now.AddDays(-7)) }, now)
            .Should().Equal("y");
    }

    [Fact]
    public void Status_text_uses_server_time()
    {
        using var doc = JsonDocument.Parse(List);
        var d = ShopDevicesApi.Parse(doc.RootElement);
        var serverNow = DateTimeOffset.Parse("2026-12-25T10:00:00Z");
        ShopDevicesApi.StatusText(d.Single(x => x.Name == "Касса 1"), serverNow).Should().Be("На связи");
        ShopDevicesApi.StatusText(d.Single(x => x.Name == "Касса 2"), serverNow).Should().Be("Связь была 1 ч назад");
        ShopDevicesApi.StatusText(d.Single(x => x.Name == "Касса 2"), serverNow.AddMinutes(-45)).Should().Be("Связь была 15 мин назад");
        ShopDevicesApi.StatusText(d.Single(x => x.Name == "Касса 2"), serverNow.AddDays(3)).Should().Be("Связь была 3 дн назад");
        ShopDevicesApi.StatusText(d.Single(x => x.Name == "Планшет"), serverNow).Should().Be("Связи ещё не было");

        UserPreferences.Instance.Language = AppLanguage.Kyrgyz;
        ShopDevicesApi.StatusText(d.Single(x => x.Name == "Касса 2"), serverNow).Should().Be("Байланыш 1 саат мурун болгон");
    }
}
