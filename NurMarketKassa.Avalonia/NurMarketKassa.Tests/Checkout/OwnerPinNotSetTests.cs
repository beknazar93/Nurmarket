using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Basket;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-26 (логи сервера, жалоба бэкенда п. 1): касса 4 раза отправила PIN на продажу в минус и 4 раза получила 400 pin_not_set — PIN задан только в двух тестовых
/// компаниях, кассир застревал с любым кодом. Теперь перед окном PIN — has_pin из users/auth/pin/settings/: false — окна нет, кассиру «Владелец ещё не задал PIN…».</summary>
[Collection("UserPreferences")] // меняет язык интерфейса
public sealed class OwnerPinNotSetTests
{
    private static readonly MethodInfo Confirm = typeof(NurMarketKassa.ViewModels.Main.BasketPanelViewModel)
        .GetMethod("ConfirmSaleIntoMinusAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

    [Fact]
    public async Task HasPinFalse_NoPinWindow_CashierSeesWhatToDo()
    {
        using var h = new BasketVmHarness();
        var pinAsked = false;
        h.Vm.AskOwnerPin = _ => { pinAsked = true; return Task.FromResult(true); };
        h.Vm.OwnerPinIsSet = () => Task.FromResult<bool?>(false);

        var approver = await (Task<string?>)Confirm.Invoke(h.Vm, ["Не хватает товара: Сахар (есть 1, нужно 3)."])!;

        approver.Should().BeNull("PIN не задан — продажа в минус не подтверждена");
        pinAsked.Should().BeFalse("окно PIN не показываем: любой код получил бы 400 pin_not_set");
        h.Prompts.Errors.Should().ContainSingle().Which.Should().Contain("Сахар").And.Contain(ServerErrorCodes.OwnerPinNotSetForMinusText());
    }

    [Fact]
    public async Task HasPinUnknownOrTrue_PinWindowAsBefore()
    {
        using var h = new BasketVmHarness();
        var asked = 0;
        h.Vm.AskOwnerPin = _ => { asked++; return Task.FromResult(true); };

        h.Vm.OwnerPinIsSet = () => Task.FromResult<bool?>(null); // не узнали (нет связи, старый сервер)
        (await (Task<string?>)Confirm.Invoke(h.Vm, [null])!).Should().NotBeNull();

        h.Vm.OwnerPinIsSet = () => Task.FromResult<bool?>(true);
        (await (Task<string?>)Confirm.Invoke(h.Vm, [null])!).Should().NotBeNull();

        h.Vm.OwnerPinIsSet = () => throw new HttpRequestException("сеть");
        (await (Task<string?>)Confirm.Invoke(h.Vm, [null])!).Should().NotBeNull("сбой проверки has_pin не мешает спросить PIN");

        asked.Should().Be(3);
        h.Prompts.Errors.Should().BeEmpty();
    }

    // 2026-12-28 (аудит денег/остатков, п. 7): без связи has_pin не спрашиваем — окно PIN сразу; при связи ждём не дольше предела (2 с), потом окно PIN как раньше.
    [Fact]
    public async Task HasPin_Offline_NoWait_NoRequest()
    {
        var called = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var got = await SyncService.OwnerPinIsSetCoreAsync(async ct => { called = true; await Task.Delay(Timeout.Infinite, ct); return true; },
            offline: true, TimeSpan.FromSeconds(30));
        got.Should().BeNull("нет связи — окно PIN как раньше");
        called.Should().BeFalse("сервер не спрашиваем");
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task HasPin_SlowServer_GivesUpAfterTimeout_ReturnsNull()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        (await SyncService.OwnerPinIsSetCoreAsync(async ct => { await Task.Delay(Timeout.Infinite, ct); return false; }, false, TimeSpan.FromMilliseconds(150)))
            .Should().BeNull("ответа нет — окно PIN как раньше (сервер всё равно проверит PIN)");
        (await SyncService.OwnerPinIsSetCoreAsync(async _ => { await Task.Delay(Timeout.Infinite); return false; }, false, TimeSpan.FromMilliseconds(150)))
            .Should().BeNull("и запрос, не слушающий отмену, не держит кассира");
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        (await SyncService.OwnerPinIsSetCoreAsync(_ => Task.FromResult<bool?>(false), false, TimeSpan.FromSeconds(2))).Should().BeFalse();
        (await SyncService.OwnerPinIsSetCoreAsync(_ => Task.FromResult<bool?>(true), false, TimeSpan.FromSeconds(2))).Should().BeTrue();
        SyncService.OwnerPinCheckTimeout.Should().Be(TimeSpan.FromSeconds(2), "при обычной связи кассир ждёт не больше 2 с (было 5)");
    }

    [Theory]
    [InlineData("""{"require_pin":false,"has_pin":false}""", false)]
    [InlineData("""{"require_pin":true,"has_pin":true}""", true)]
    [InlineData("""{"require_pin":false}""", null)]
    [InlineData("""{"has_pin":"yes"}""", null)]
    [InlineData("""[]""", null)]
    public void ParseHasPin_ReadsOnlyBoolean(string json, bool? expected)
    {
        SalesApiService.ParseHasPin(JsonDocument.Parse(json).RootElement).Should().Be(expected);
    }

    [Fact]
    public void FinalReply_DefaultsToFalse_ForOldCallers()
    {
        new CodeCheckReply(false, "x", true).Final.Should().BeFalse();
        new CodeCheckReply(false, "x", false, Final: true).Final.Should().BeTrue();
    }

    [Fact]
    public void Text_HasAllFiveLanguages()
    {
        var old = UserPreferences.Instance.Language;
        try
        {
            foreach (var lang in Enum.GetValues<AppLanguage>())
            {
                UserPreferences.Instance.Language = lang;
                ServerErrorCodes.OwnerPinNotSetForMinusText().Should().NotBeNullOrWhiteSpace();
            }
            UserPreferences.Instance.Language = AppLanguage.Russian;
            ServerErrorCodes.OwnerPinNotSetForMinusText().Should().Be("Владелец ещё не задал PIN. Задайте PIN или разрешите продажу без остатка.");
        }
        finally
        {
            UserPreferences.Instance.Language = old;
        }
    }
}
