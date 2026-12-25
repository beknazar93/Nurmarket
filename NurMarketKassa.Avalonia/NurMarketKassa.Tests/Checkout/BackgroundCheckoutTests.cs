using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-03 (владелец: «верни отправку чеков как было! у тебя сразу падает на офлайн! делай отправку фоново, чтобы оплата проходила моментально!»):
/// оплата с BackgroundSend оформляет чек локально сразу (запись очереди с ключом = Idempotency-Key, «Отправляется…», без «офлайн»), отправка — в фоне тем же ключом;
/// медленный/молчащий сервер не включает «Автономно»; окончательный отказ сервера — «Требует проверки» и уведомление кассиру; досылка без дубля.</summary>
[Collection("ServerFeatures")]
public sealed class BackgroundCheckoutTests : IDisposable
{
    // 2026-12-25: с 1.18.15 «Продавать без остатка» по умолчанию выключена; эти тесты проверяют фоновую оплату при включённой настройке (как было по умолчанию) — ставим явно.
    private readonly bool _savedSellWithoutStock = UserPreferences.Instance.SellWithoutStock;
    private static readonly TimeSpan Instant = TimeSpan.FromSeconds(0.5);

    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _names = new();

    public BackgroundCheckoutTests()
    {
        UserPreferences.Instance.SellWithoutStock = true;
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>();
        ServerOutageMonitor.ResetForTests();
        // 2026-12-22 (аудит В-3, причина 2–4 с у «в долг»): замер журнала показал, что оплата сети не ждёт — время уходило на ПЕРВОЕ в процессе открытие базы товаров
        // (миграция схемы и создание индексов, ~0,6–2 с на нагруженном стенде), и платил его тот тест, что шёл первым (обычно debt). В кассе схема готовится при запуске
        // (AvaloniaHostServiceRegistration → LocalProductRepository.EnsureSchema) до первой оплаты — здесь то же самое, проверка «< 0,5 с» не ослаблена.
        LocalProductRepository.Instance.EnsureSchema();
    }

    public void Dispose()
    {
        UserPreferences.Instance.SellWithoutStock = _savedSellWithoutStock;
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList());
        }
        catch (Exception) { }
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        _fake.Dispose();
    }

    private async Task<PosCheckoutService> ServiceAsync(string cartJson)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(MakeCart(cartJson), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

    private string NewName(string prefix)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        return name;
    }

    private static PosCheckoutRequest Pay(string method, string debtClient = "c-bg") => method switch
    {
        "mixed" => new() { PaymentMethod = "mixed", CashReceived = "10", NonCashReceived = "20", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true },
        "debt" => new() { PaymentMethod = "debt", ClientId = debtClient, ClientNameForReceipt = "Асан", CashReceived = "10", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true },
        "card" => new() { PaymentMethod = "card", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true },
        _ => new() { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true },
    };

    private static void RememberDebtClient()
    {
        // лимит и текущий долг известны кассе — «в долг» проходит проверку по кэшу без вопроса (иначе — прежний путь с ответом сервера)
        using var doc = JsonDocument.Parse("{\"id\":\"c-bg\",\"full_name\":\"Асан\",\"phone\":\"+996555000222\",\"type\":\"client\",\"debt_limit\":\"1000\"}");
        OfflineClientCache.RememberClients(new[] { doc.RootElement.Clone() });
        OfflineClientCache.RememberDebtors(new[] { ("c-bg", "Асан", (string?)"+996555000222", 0m) });
    }

    private OfflineSaleEntry Queued(string name) =>
        OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal));

    private async Task ReplayAsync()
    {
        var api = await LoggedInAsync(_fake);
        var sync = new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, null!, null!);
        try
        {
            try { await sync.ProbeNowAsync(); await sync.TriggerSyncNowAsync(); }
            catch (Exception) { /* у подставных служб нет каталога и т. п. — важен итог по чеку */ }
        }
        finally
        {
            sync.Dispose();
        }
    }

    private List<string?> RecordCheckoutKeys(int status, string body, TimeSpan? delay = null)
    {
        var keys = new List<string?>();
        var response = Response.Create().WithCallback(request =>
        {
            lock (keys)
                keys.Add(request.Headers is { } h && h.TryGetValue("Idempotency-Key", out var v) ? v.FirstOrDefault() : null);
            var message = new WireMock.ResponseMessage
            {
                StatusCode = status,
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body },
            };
            message.AddHeader("Content-Type", "application/json");
            return message;
        });
        if (delay is { } d)
            response = response.WithDelay(d);
        _fake.Server.Given(Request.Create().WithPath("/api/main/pos/checkout/").UsingMethod("POST")).RespondWith(response);
        return keys;
    }

    [Theory]
    [InlineData("cash")]
    [InlineData("card")]
    [InlineData("mixed")]
    [InlineData("debt")]
    public async Task SilentServer_PaymentIsInstant_NotOffline_AndCarriesTheKey(string method)
    {
        if (method == "debt")
            RememberDebtClient();
        _fake.Slow("POST", "/api/main/pos/checkout/", TimeSpan.FromSeconds(10), "{\"id\":\"sale-bg\",\"number\":7,\"total\":\"30.00\"}");
        var name = NewName("bg-" + method);
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var watch = Stopwatch.StartNew();
        var result = await service.CheckoutAsync(Pay(method));
        watch.Stop();

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SentInBackground.Should().BeTrue("чек оформлен локально, отправка — в фоне");
        watch.Elapsed.Should().BeLessThan(Instant, "оплата не ждёт сервер вовсе (сервер «молчит» 10 с)");
        ServerOutageMonitor.IsOutage.Should().BeFalse("одна медленная отправка — не «Автономно»");
        result.InfoMessage.Should().NotContainAny("офлайн", "Офлайн", "локально", "связи");
        var entry = Queued(name);
        entry.BackgroundSend.Should().BeTrue();
        entry.QuickCheckoutAttempted.Should().BeTrue("досылка — тем же ключом быстрым путём");
        entry.Id.Should().HaveLength(32).And.Be(result.QueueEntryId);
        if (method == "debt")
            entry.OfflineDebt.Should().BeTrue("долг учитывается как у чека в очереди (кэш клиента, остаток смены)");
        if (method == "mixed")
            entry.NonCashReceived.Should().Be("20");
    }

    [Fact]
    public async Task BackgroundReplay_SameKey_NoDuplicate_EvenWhenSentTwice()
    {
        var keys = RecordCheckoutKeys(200, "{\"id\":\"sale-bg\",\"number\":501,\"status\":\"paid\",\"total\":\"30.00\"}");
        var name = NewName("bg-once");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay("cash"));
        result.SentInBackground.Should().BeTrue(result.ErrorMessage);
        var id = Queued(name).Id;

        await ReplayAsync();
        await ReplayAsync(); // повтор прохода: чек уже проведён — второй отправки нет

        lock (keys)
            keys.Where(k => k is not null).Should().ContainSingle("проведённый чек не отправляется второй раз").Which.Should().Be(id, "ключ = id записи очереди");
        var after = OfflinePendingSalesStore.TryGetById(id);
        (after is null || after.CheckoutCompleted).Should().BeTrue("чек проведён и закрыт");
    }

    [Fact]
    public async Task ServerRefusal_MarksNeedsReview_AndNotifiesCashier()
    {
        RecordCheckoutKeys(400, "{\"code\":\"empty_sale\",\"detail\":\"Нельзя провести чек на 0\"}");
        var name = NewName("bg-refused");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));
        string? notice = null;
        void OnRejected(string entryId, string text) => notice = text;
        BackgroundCheckoutNotice.Rejected += OnRejected;
        try
        {
            var result = await service.CheckoutAsync(Pay("cash"));
            result.SentInBackground.Should().BeTrue(result.ErrorMessage);
            var id = Queued(name).Id;

            await ReplayAsync();

            var after = OfflinePendingSalesStore.TryGetById(id);
            after.Should().NotBeNull("чек не теряется");
            after!.ReviewNeeded.Should().BeTrue("отказ по существу — «Требует проверки»");
            after.Status.Should().Be(OfflineSaleEntry.Failed);
            notice.Should().NotBeNull("кассир видит заметное уведомление с причиной").And.Contain("Требует проверки");
        }
        finally
        {
            BackgroundCheckoutNotice.Rejected -= OnRejected;
        }
    }

    [Fact]
    public async Task GatewayError_OnFreshBackgroundCheck_DoesNotDeclareOutage()
    {
        RecordCheckoutKeys(503, "{\"detail\":\"Service Unavailable\"}");
        var name = NewName("bg-503");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay("card"));
        result.SentInBackground.Should().BeTrue(result.ErrorMessage);
        await ReplayAsync();

        ServerOutageMonitor.IsOutage.Should().BeFalse("свежий чек фоновой отправки: один сбой шлюза — не «Автономно»");
        var after = Queued(name);
        after.ReviewNeeded.Should().BeFalse("временный сбой — повторим тем же ключом");
        after.Status.Should().Be(OfflineSaleEntry.PendingSync);
    }

    [Fact]
    public async Task DebtWithUnknownClient_IsNotSentInBackground()
    {
        // клиента нет в кэше кассы — лимит долга без сервера не проверить: прежний путь (сервер отвечает сразу — обычная онлайн-продажа)
        _fake.StubCheckout();
        var name = NewName("bg-debt-unknown");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var result = await service.CheckoutAsync(Pay("debt", "c-unknown-" + Guid.NewGuid().ToString("N")[..6]));

        result.SentInBackground.Should().BeFalse("долг без данных клиента — только с ответом сервера");
    }

    [Fact]
    public async Task WithoutBackgroundFlag_OldPathUnchanged()
    {
        _fake.StubCheckout();
        var name = NewName("bg-off");
        var service = await ServiceAsync(CartJson([(name, 3, 10, 0)]));

        var request = new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 };
        var result = await service.CheckoutAsync(request);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SentInBackground.Should().BeFalse();
        result.SavedOffline.Should().BeFalse("без флага — прежняя онлайн-оплата");
    }
}
