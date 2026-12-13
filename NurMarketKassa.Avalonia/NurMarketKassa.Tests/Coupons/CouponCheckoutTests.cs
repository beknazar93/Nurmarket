using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Coupons;

/// <summary>2026-12-10: скидочные купоны, этап 2 — скан в кассе: проверки (срок, остаток, блокировка, чужой клиент, минимальная сумма), скидка на чек заменяет ручную,
/// именной купон подставляет клиента, применение списывается только после успешной оплаты, купон снимается из чека, если перестал действовать до оплаты.
/// Реестр — в UserPreferences (возвращается в Dispose), журнал — в папке данных теста (NURMARKET_DATA_ROOT).</summary>
[Collection("Wave5Database")]
public sealed class CouponCheckoutTests : IDisposable
{
    private readonly string? _savedRegistry = UserPreferences.Instance.CouponsJson;
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public CouponCheckoutTests() => UserPreferences.Instance.CouponsJson = null;

    public void Dispose() => UserPreferences.Instance.CouponsJson = _savedRegistry;

    private static CouponRegistry.IssueSpec Spec(bool percent = true, decimal value = 10, int uses = 7, int? days = 30, decimal? min = null, string? client = null, string? name = null) =>
        new(percent, value, uses, days, min, client, name, client is null ? null : "+996700111222", null);

    /// <summary>Выпускает купон в реестр кассы и возвращает его код и запись.</summary>
    private static (string Code, CouponRecord Record) Issue(CouponRegistry.IssueSpec spec, DateTimeOffset? at = null)
    {
        var (list, code, record) = CouponRegistry.Issue(CouponRegistry.Parse(UserPreferences.Instance.CouponsJson), spec, at ?? Now);
        UserPreferences.Instance.CouponsJson = CouponRegistry.Serialize(list);
        return (code, record);
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int ms = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            if (condition())
                return true;
            await Task.Delay(50);
        }
        return condition();
    }

    private static ClientOption? ClientOf(BasketPanelViewModel vm)
    {
        var session = typeof(BasketPanelViewModel).GetMethod("GetActiveSession", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null)!;
        return (ClientOption?)session.GetType().GetProperty("Client")!.GetValue(session);
    }

    private static void SetClient(BasketPanelViewModel vm, ClientOption? client)
    {
        var session = typeof(BasketPanelViewModel).GetMethod("GetActiveSession", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null)!;
        session.GetType().GetProperty("Client")!.SetValue(session, client);
    }

    private static async Task ScanAsync(BasketPanelViewModel vm, string code)
    {
        vm.EnqueueBarcode(code);
        // скан идёт через очередь; сообщение кассиру меняется, когда купон обработан
        await Task.Delay(150);
    }

    private static BasketVmHarness CartWith(decimal price = 100, double qty = 2)
    {
        var h = new BasketVmHarness();
        h.AddProduct("p-" + Guid.NewGuid().ToString("N")[..6], "Товар", price, qty);
        return h;
    }

    // ───────────── скан ─────────────

    [Fact]
    public async Task Scan_EmptyCart_AsksToAddItems_AndNothingIsApplied()
    {
        using var h = new BasketVmHarness();
        var (code, _) = Issue(Spec());
        await ScanAsync(h.Vm, code);
        h.Vm.CartMessage.Should().NotBeNullOrWhiteSpace();
        h.Vm.HasOrderDiscount.Should().BeFalse();
    }

    [Fact]
    public async Task Scan_PercentCoupon_SetsReceiptDiscount_ShowsMaskAndLeftUses()
    {
        using var h = CartWith(100, 2); // 200 сом
        var (code, record) = Issue(Spec(percent: true, value: 10, uses: 7));

        await ScanAsync(h.Vm, code);

        h.Vm.HasOrderDiscount.Should().BeTrue();
        h.Vm.OrderDiscountAmount.Should().BeApproximately(20, 0.01);
        h.Vm.OrderDiscountText.Should().Contain("…" + record.Last2, "подпись строки скидки — «Купон …XA»");
        h.Vm.CartMessage.Should().Contain("…" + record.Last2).And.Contain("10 %").And.Contain("6").And.Contain("7");
        h.Vm.CartMessage.Should().NotContain(code, "код в сообщениях не показывается");
        CouponUseJournal.Default.UsedCount(record.Id).Should().Be(0, "применение пишется только после оплаты");
    }

    [Fact]
    public async Task Scan_SumCoupon_IsCappedByReceiptTotal()
    {
        using var h = CartWith(100, 1); // 100 сом
        var (code, _) = Issue(Spec(percent: false, value: 500));
        await ScanAsync(h.Vm, code);
        h.Vm.OrderDiscountAmount.Should().BeApproximately(100, 0.01, "скидка не больше суммы чека");
    }

    [Fact]
    public async Task Scan_ReplacesManualDiscount_AndSaysSo()
    {
        using var h = CartWith(100, 2);
        h.Vm.ApplyOrderDiscount("percent", "50").Should().BeTrue();
        h.Vm.OrderDiscountAmount.Should().BeApproximately(100, 0.01);
        var (code, _) = Issue(Spec(percent: true, value: 10));

        await ScanAsync(h.Vm, code);

        h.Vm.OrderDiscountAmount.Should().BeApproximately(20, 0.01, "купон заменил ручную скидку, а не сложился с ней");
        h.Vm.CartMessage.Should().Contain("заменена");
    }

    [Fact]
    public async Task Scan_SameCouponTwice_SecondScanSaysAlreadyApplied()
    {
        using var h = CartWith(100, 2);
        var (code, _) = Issue(Spec());
        await ScanAsync(h.Vm, code);
        await ScanAsync(h.Vm, code);
        h.Vm.OrderDiscountAmount.Should().BeApproximately(20, 0.01);
        h.Vm.CartMessage.Should().Contain("уже применён");
    }

    [Fact]
    public async Task Scan_RefusedCoupons_LeaveTheReceiptAlone()
    {
        using var h = CartWith(100, 2);
        var (expiredCode, _) = Issue(Spec(days: 1), Now.AddDays(-5));
        var (blockedCode, blocked) = Issue(Spec());
        var list = CouponRegistry.Parse(UserPreferences.Instance.CouponsJson);
        CouponRegistry.Block(list, blocked.Id, Now);
        UserPreferences.Instance.CouponsJson = CouponRegistry.Serialize(list);
        var (spentCode, spent) = Issue(Spec(uses: 1));
        CouponUseJournal.Default.Record(spent.Id, "sale-x-" + Guid.NewGuid().ToString("N")[..6], Now);

        foreach (var (code, word) in new[] { (expiredCode, "истёк"), (blockedCode, "заблокирован"), (spentCode, "использованы"), (CouponCode.Generate(), "неизвестен") })
        {
            await ScanAsync(h.Vm, code);
            h.Vm.HasOrderDiscount.Should().BeFalse(word);
            h.Vm.CartMessage.Should().Contain(word);
        }
    }

    [Fact]
    public async Task Scan_BelowMinimumReceipt_IsRefused_ThenAcceptedAfterAddingItems()
    {
        using var h = CartWith(100, 1);
        var (code, _) = Issue(Spec(min: 500));
        await ScanAsync(h.Vm, code);
        h.Vm.HasOrderDiscount.Should().BeFalse();
        h.Vm.CartMessage.Should().Contain("500");

        h.AddProduct("p-big", "Большой товар", 600, 1);
        await ScanAsync(h.Vm, code);
        h.Vm.HasOrderDiscount.Should().BeTrue();
        h.Vm.OrderDiscountAmount.Should().BeApproximately(70, 0.01, "10 % от 700");
    }

    [Fact]
    public async Task Scan_PersonalCoupon_AttachesItsClient_AndRefusesAnotherOne()
    {
        using var h = CartWith(100, 2);
        var (code, _) = Issue(Spec(client: "c-aigul", name: "Айгуль Т."));
        ClientOf(h.Vm).Should().BeNull();

        await ScanAsync(h.Vm, code);
        ClientOf(h.Vm).Should().NotBeNull();
        ClientOf(h.Vm)!.Id.Should().Be("c-aigul", "касса сама подставила клиента купона");
        h.Vm.CartMessage.Should().Contain("Айгуль");
        h.Vm.HasOrderDiscount.Should().BeTrue();

        using var other = CartWith(100, 2);
        SetClient(other.Vm, new ClientOption { Id = "c-other", DisplayName = "Другой · +996555000111" });
        await ScanAsync(other.Vm, code);
        other.Vm.HasOrderDiscount.Should().BeFalse("чужой клиент — отказ");
        other.Vm.CartMessage.Should().Contain("Айгуль").And.Contain("другой клиент");
        ClientOf(other.Vm)!.Id.Should().Be("c-other", "клиента чека касса не меняет");
    }

    [Fact]
    public async Task Scan_BearerCoupon_WorksForAnyClient()
    {
        using var h = CartWith(100, 2);
        SetClient(h.Vm, new ClientOption { Id = "c-any", DisplayName = "Любой · +996555000111" });
        var (code, _) = Issue(Spec());
        await ScanAsync(h.Vm, code);
        h.Vm.HasOrderDiscount.Should().BeTrue();
        ClientOf(h.Vm)!.Id.Should().Be("c-any");
    }

    [Fact]
    public async Task Scan_CouponLookalike_NotInRegistry_NeverFallsThroughToProductSearch()
    {
        var searched = new List<string>();
        using var h = new BasketVmHarness(onBarcodeNotFound: code => { searched.Add(code); return Task.CompletedTask; });
        h.AddProduct("p1", "Товар", 100);
        await ScanAsync(h.Vm, CouponCode.Generate());
        searched.Should().BeEmpty("купон не ищется как товар");
        h.Vm.HasOrderDiscount.Should().BeFalse();
    }

    // ───────────── оплата ─────────────

    private sealed class SuccessCheckout : IPosCheckoutService
    {
        public int Calls;
        public bool Succeed = true;
        public Func<string?>? CartJson;
        public string? PromoCodeAtCheckout;
        public PosCheckoutRequest? LastRequest;
        /// <summary>2026-12-10: сервер отказал по купону (как PosCheckoutService при 4xx coupon_*).</summary>
        public bool CouponRefused;

        public Task<PosCheckoutResult> CheckoutAsync(PosCheckoutRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;
            PromoCodeAtCheckout = System.Text.Json.Nodes.JsonNode.Parse(CartJson?.Invoke() ?? "{}")?["promo_code"]?.ToString();
            if (CouponRefused)
                return Task.FromResult(PosCheckoutResult.CouponFailure("Оплата не проведена, купон снят из чека. " + CouponsApi.MessageFor("coupon_used")));
            return Task.FromResult(Succeed
                ? PosCheckoutResult.Succeeded(180, CartJson?.Invoke() ?? "{}", null, "ok")
                : PosCheckoutResult.Failed("тест: сервер отказал"));
        }

        public Task<bool> ApplyOrderDiscountAsync(Dictionary<string, string> discountBody, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task PrepareCartForCheckoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string?> RestartSaleSessionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private static (BasketPanelViewModel Vm, CartService Cart, SuccessCheckout Checkout) PayHarness(Action<CheckoutViewModel>? onCheckoutDialog = null)
    {
        var cart = new CartService();
        NurMarketKassa.Tests.Helpers.CartTestHelper.StartEmptyCart(cart);
        var checkout = new SuccessCheckout { CartJson = () => cart.GetRawText() };
        var vm = new BasketPanelViewModel(cart, new FakePrompts(), checkout, new FakeDeferred(), new FakeDisplay(), new FakeWindows { ConfirmPayment = true, OnCheckoutDialog = onCheckoutDialog },
            new FakeDialogs(), new InlineDispatcher());
        vm.AddProductFromCatalogWithOverride(NurMarketKassa.Tests.Helpers.CartTestHelper.CreateProduct("p-" + Guid.NewGuid().ToString("N")[..6], "Товар", 100m), 2, 100);
        return (vm, cart, checkout);
    }

    [Fact]
    public async Task Pay_Success_WritesOneUse_AndFailedPaymentWritesNone()
    {
        var (vm, cart, checkout) = PayHarness();
        try
        {
            var (code, record) = Issue(Spec(uses: 3));
            await ScanAsync(vm, code);
            vm.OrderDiscountAmount.Should().BeApproximately(20, 0.01);

            checkout.Succeed = false;
            vm.PayCommand.Execute(null);
            (await WaitAsync(() => checkout.Calls == 1)).Should().BeTrue();
            await Task.Delay(300);
            CouponUseJournal.Default.UsedCount(record.Id).Should().Be(0, "оплата не прошла — применение не списано");

            checkout.Succeed = true;
            vm.PayCommand.Execute(null);
            (await WaitAsync(() => CouponUseJournal.Default.UsedCount(record.Id) == 1)).Should().BeTrue("оплата прошла — применение записано");
            await Task.Delay(300);
            CouponUseJournal.Default.UsedCount(record.Id).Should().Be(1, "один чек — одно применение");
        }
        finally
        {
            vm.Dispose();
            cart.Dispose();
        }
    }

    [Fact]
    public async Task Pay_CouponExpiredAfterScan_IsRemovedFromReceipt_AndPaymentIsStopped()
    {
        var (vm, cart, checkout) = PayHarness();
        try
        {
            var (code, record) = Issue(Spec(uses: 3));
            await ScanAsync(vm, code);
            vm.HasOrderDiscount.Should().BeTrue();

            // владелец заблокировал купон, пока он лежал в чеке
            var list = CouponRegistry.Parse(UserPreferences.Instance.CouponsJson);
            CouponRegistry.Block(list, record.Id, Now);
            UserPreferences.Instance.CouponsJson = CouponRegistry.Serialize(list);

            vm.PayCommand.Execute(null);
            (await WaitAsync(() => !vm.HasOrderDiscount)).Should().BeTrue("купон снят из чека");
            await Task.Delay(300);
            checkout.Calls.Should().Be(0, "оплата остановлена: кассир увидит новый итог");
            vm.CartMessage.Should().Contain("снят").And.Contain("заблокирован");
        }
        finally
        {
            vm.Dispose();
            cart.Dispose();
        }
    }

    [Fact]
    public async Task Pay_ManualDiscountChangedAfterScan_CouponIsNotConsumed()
    {
        var (vm, cart, checkout) = PayHarness();
        try
        {
            var (code, record) = Issue(Spec(uses: 3));
            await ScanAsync(vm, code);
            vm.ApplyOrderDiscount("percent", "30").Should().BeTrue("кассир поменял скидку руками");
            vm.OrderDiscountText.Should().NotContain("…" + record.Last2, "скидка уже не от купона");

            vm.PayCommand.Execute(null);
            (await WaitAsync(() => checkout.Calls == 1)).Should().BeTrue();
            await Task.Delay(400);
            CouponUseJournal.Default.UsedCount(record.Id).Should().Be(0, "ручная скидка заменила купон — применение не списывается");
        }
        finally
        {
            vm.Dispose();
            cart.Dispose();
        }
    }

    // ───────────── серверный режим (признак «coupons», ответ Умара 10.12) ─────────────

    private async Task<(FakeNurCrmServer Server, CouponsApi Api)> ServerModeAsync()
    {
        var server = new FakeNurCrmServer();
        server.StubLogin();
        var client = new NurMarketApiClient(new NurMarketKassa.Configuration.AppSettings { ApiBaseUrl = server.Url });
        await client.LoginAsync("cashier@test.kg", "12345678");
        var api = new CouponsApi(client);
        CouponsApi.FactoryForTests = () => api;
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.Coupons);
        return (server, api);
    }

    private static void EndServerMode(FakeNurCrmServer server)
    {
        CouponsApi.FactoryForTests = null;
        ServerCapabilities.SetFeaturesForTests();
        server.Dispose();
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 7): сервер купонов недоступен — кассир видит «Нет связи с сервером», а не ложное «купон не найден»; ждать не дольше ~4 с.</summary>
    [Fact]
    public async Task ServerMode_NoConnection_SaysNoConnection_NotCouponNotFound_Quickly()
    {
        var (server, _) = await ServerModeAsync();
        using var h = CartWith(100, 2);
        try
        {
            server.Dispose(); // сервер «пропал»: соединение отклоняется
            var code = CouponCode.Generate();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await ScanAsync(h.Vm, code);
            (await WaitAsync(() => h.Vm.CartMessage?.Contains("Нет связи с сервером") == true, 10000)).Should().BeTrue(h.Vm.CartMessage);
            sw.Stop();
            Console.WriteLine($"[PERF] скан купона без связи: ответ кассиру за {sw.ElapsedMilliseconds} мс");
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(7), "таймаут проверки купона 4 с, а не 8");
            h.Vm.HasOrderDiscount.Should().BeFalse();
            h.Vm.CartMessage.Should().NotContain(CouponsApi.MessageFor("coupon_not_found"));
        }
        finally
        {
            CouponsApi.FactoryForTests = null;
            ServerCapabilities.SetFeaturesForTests();
        }
    }

    [Fact]
    public async Task ServerMode_ScanChecksOnServer_DiscountShownLocally_PaymentCarriesPromoCode_AndLocalJournalStaysEmpty()
    {
        var (server, _) = await ServerModeAsync();
        var (vm, cart, checkout) = PayHarness();
        try
        {
            var code = CouponCode.Generate();
            server.Json("GET", "/api/main/pos/coupons/" + code + "/", 200, """{"ok":true,"kind":"percent","value":"10.00","uses_left":6,"uses_total":7}""");
            await ScanAsync(vm, code);
            await Task.Delay(300);

            vm.HasOrderDiscount.Should().BeTrue("скидку показываем сразу, чтобы итог в окне оплаты был верный");
            vm.OrderDiscountAmount.Should().BeApproximately(20, 0.01);
            vm.CartMessage.Should().Contain("…" + code[^2..]).And.Contain("10 %").And.NotContain(code);
            server.Server.LogEntries.Count(e => e.RequestMessage.Path.Contains("/pos/coupons/")).Should().Be(1);

            vm.PayCommand.Execute(null);
            (await WaitAsync(() => checkout.Calls == 1)).Should().BeTrue();
            checkout.PromoCodeAtCheckout.Should().Be(code, "в снимке чека на время оплаты лежит promo_code — из него тело продажи берёт поле");
            await Task.Delay(400);
            cart.GetRawText().Should().NotContain(code, "после оплаты код из чека убран");
            CouponUseJournal.Default.UsedCount("srv:" + code).Should().Be(0, "применение считает сервер, локальный счётчик не ведётся");
        }
        finally
        {
            vm.Dispose();
            cart.Dispose();
            EndServerMode(server);
        }
    }

    [Theory]
    [InlineData(409, "coupon_expired", "истёк")]
    [InlineData(409, "coupon_wrong_client", "другого клиента")]
    [InlineData(404, "coupon_not_found", "не найден")]
    public async Task ServerMode_ServerRefusal_ShowsMessage_AndLeavesTheReceiptAlone(int status, string reason, string word)
    {
        var (server, _) = await ServerModeAsync();
        using var h = CartWith(100, 2);
        try
        {
            var code = CouponCode.Generate();
            server.Json("GET", "/api/main/pos/coupons/" + code + "/", status, $$"""{"code":"{{reason}}","detail":"d"}""");
            await ScanAsync(h.Vm, code);
            await Task.Delay(300);
            h.Vm.HasOrderDiscount.Should().BeFalse();
            h.Vm.CartMessage.Should().Contain(word);
        }
        finally
        {
            EndServerMode(server);
        }
    }

    [Fact]
    public async Task ServerMode_NoConnection_FallsBackToLocalRegistry()
    {
        var (server, _) = await ServerModeAsync();
        using var h = CartWith(100, 2);
        try
        {
            var (code, _) = Issue(Spec());
            server.Json("GET", "/api/main/pos/coupons/" + code + "/", 200, "{}");
            server.Server.Stop(); // сервер недоступен
            await ScanAsync(h.Vm, code);
            (await WaitAsync(() => h.Vm.HasOrderDiscount, 15000)).Should().BeTrue("запасной путь: купон есть в локальном реестре");
        }
        finally
        {
            CouponsApi.FactoryForTests = null;
            ServerCapabilities.SetFeaturesForTests();
        }
    }
    // ───────────── аудит 10.12: дыры купонов ─────────────

    [Fact]
    public async Task ServerMode_ServerRefusesCouponOnPayment_PaymentStopped_CouponAndDiscountRemoved_WithReason()
    {
        var (server, _) = await ServerModeAsync();
        var (vm, cart, checkout) = PayHarness();
        try
        {
            var code = CouponCode.Generate();
            server.Json("GET", "/api/main/pos/coupons/" + code + "/", 200, """{"ok":true,"kind":"percent","value":"10.00","uses_left":1,"uses_total":1}""");
            await ScanAsync(vm, code);
            (await WaitAsync(() => vm.HasOrderDiscount, 15000)).Should().BeTrue("скан серверного купона прошёл");
            vm.HasOrderDiscount.Should().BeTrue();

            checkout.CouponRefused = true; // купон погашен на другой кассе за время между сканом и оплатой
            vm.PayCommand.Execute(null);
            (await WaitAsync(() => checkout.Calls == 1)).Should().BeTrue();
            (await WaitAsync(() => !vm.HasOrderDiscount)).Should().BeTrue("отказ про купон: скидка снята из чека, а не проведена как ручная");
            await Task.Delay(300);
            vm.OrderDiscountText.Should().NotContain("…" + code[^2..]);
            cart.GetRawText().Should().NotContain(code).And.NotContain("promo_code");
        }
        finally
        {
            vm.Dispose();
            cart.Dispose();
            EndServerMode(server);
        }
    }

    [Fact]
    public async Task ServerMode_RestartWithCouponInOpenReceipt_DiscountIsRemoved_AndCashierIsToldToScanAgain()
    {
        var (server, _) = await ServerModeAsync();
        var (vm, cart, _) = PayHarness();
        BasketVmHarness? restarted = null;
        try
        {
            var code = CouponCode.Generate();
            server.Json("GET", "/api/main/pos/coupons/" + code + "/", 200, """{"ok":true,"kind":"percent","value":"10.00","uses_left":3,"uses_total":3}""");
            await ScanAsync(vm, code);
            (await WaitAsync(() => vm.HasOrderDiscount, 15000)).Should().BeTrue("скан серверного купона прошёл");
            vm.OrderDiscountAmount.Should().BeApproximately(20, 0.01);
            var state = vm.CaptureState();
            CouponAppliedStore.Default.Get(state.Sessions[0].Id)?.Server.Should().BeTrue("пометка «серверный купон» записана для перезапуска");
            JsonText(state).Should().NotContain(code, "полный код на диск не попадает");

            // «перезапуск»: новая касса восстанавливает чек из состояния
            restarted = new BasketVmHarness();
            restarted.Vm.RestoreState(state);

            restarted.Vm.HasOrderDiscount.Should().BeFalse("связь с серверным купоном потеряна — скидка не должна остаться «бесплатной»");
            restarted.Vm.CartMessage.Should().Contain("заново");
        }
        finally
        {
            restarted?.Dispose();
            vm.Dispose();
            cart.Dispose();
            EndServerMode(server);
        }
    }

    private static string JsonText(BasketPanelState state) => System.Text.Json.JsonSerializer.Serialize(state);

    [Fact]
    public async Task LocalMode_RestartWithCouponInOpenReceipt_KeepsTheLink_EvenIfCouponStateWasReadBeforeRestore()
    {
        using var h = CartWith(100, 2);
        var (code, record) = Issue(Spec(uses: 3));
        await ScanAsync(h.Vm, code);
        (await WaitAsync(() => h.Vm.OrderDiscountText.Contains("…" + record.Last2), 15000)).Should().BeTrue();
        var state = h.Vm.CaptureState();
        CouponAppliedStore.Default.Get(state.Sessions[0].Id).Should().NotBeNull("запись о купоне чека на диске есть");

        using var restarted = new BasketVmHarness();
        _ = restarted.Vm.OrderDiscountText; // подпись прочитана ДО восстановления вкладок (первичная вкладка) — раньше это ломало связь
        restarted.Vm.RestoreState(state);

        restarted.Vm.OrderDiscountAmount.Should().BeApproximately(20, 0.01);
        restarted.Vm.OrderDiscountText.Should().Contain("…" + record.Last2, "связь с купоном после перезапуска не потеряна");
    }

    [Fact]
    public async Task LocalMode_CouponRemovedFromRegistryBeforeRestart_DiscountIsRemoved()
    {
        using var h = CartWith(100, 2);
        var (code, _) = Issue(Spec(uses: 3));
        await ScanAsync(h.Vm, code);
        var state = h.Vm.CaptureState();
        UserPreferences.Instance.CouponsJson = null; // купон пропал из реестра

        using var restarted = new BasketVmHarness();
        restarted.Vm.RestoreState(state);

        restarted.Vm.HasOrderDiscount.Should().BeFalse();
    }

    [Fact]
    public async Task Scan_SameCouponInAnotherOpenReceipt_IsRefusedWhenNoFreeUsesLeft()
    {
        using var h = CartWith(100, 2);
        var (code, record) = Issue(Spec(uses: 1));
        await ScanAsync(h.Vm, code);
        h.Vm.HasOrderDiscount.Should().BeTrue();

        h.Vm.NewReceiptCommand.Execute(null);
        h.AddProduct("p-second", "Товар 2", 100, 2);
        await ScanAsync(h.Vm, code);

        h.Vm.HasOrderDiscount.Should().BeFalse("единственное применение уже занято чеком 1");
        h.Vm.CartMessage.Should().Contain("другом открытом чеке");
        CouponUseJournal.Default.UsedCount(record.Id).Should().Be(0);
    }

    [Fact]
    public async Task Scan_SameCouponInAnotherOpenReceipt_IsAllowedWhileFreeUsesRemain()
    {
        using var h = CartWith(100, 2);
        var (code, _) = Issue(Spec(uses: 2));
        await ScanAsync(h.Vm, code);

        h.Vm.NewReceiptCommand.Execute(null);
        h.AddProduct("p-second", "Товар 2", 100, 2);
        await ScanAsync(h.Vm, code);

        h.Vm.HasOrderDiscount.Should().BeTrue("два применения — два чека");
    }

    [Fact]
    public async Task ServerMode_DiscountChangedInPaymentWindow_ServerCouponIsDropped_AndManualDiscountGoesAsManual()
    {
        var (server, _) = await ServerModeAsync();
        var (vm, cart, checkout) = PayHarness(window => { window.IsDiscountPercent = true; window.DiscountInput = "30"; });
        try
        {
            var code = CouponCode.Generate();
            server.Json("GET", "/api/main/pos/coupons/" + code + "/", 200, """{"ok":true,"kind":"percent","value":"10.00","uses_left":3,"uses_total":3}""");
            await ScanAsync(vm, code);
            (await WaitAsync(() => vm.HasOrderDiscount, 15000)).Should().BeTrue("скан серверного купона прошёл");

            vm.PayCommand.Execute(null);
            (await WaitAsync(() => checkout.Calls == 1)).Should().BeTrue();

            checkout.PromoCodeAtCheckout.Should().BeNull("скидка изменена в окне оплаты — promo_code сервер отбросил бы вместе с этой скидкой, поэтому купон снят");
            checkout.LastRequest!.OrderDiscountBody.Should().NotBeNull("изменённая кассиром скидка идёт как обычная");
            checkout.LastRequest.OrderDiscountBody!["order_discount_percent"].Should().Be("30");
        }
        finally
        {
            vm.Dispose();
            cart.Dispose();
            EndServerMode(server);
        }
    }
}
