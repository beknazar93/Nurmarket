using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Packages;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Helpers;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Audit12;

/// <summary>2026-12-24 (независимый аудит кассы №12, Б-5): тест офлайн-прихода падал в полном прогоне — фоновые задачи других тестов сообщали «сервер ответил»
/// и снимали аварию. Изоляция ServerOutageMonitor: сообщения из чужого асинхронного потока не меняют состояние; свои (и задачи, запущенные из теста) — меняют.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class KassaAudit12OutageIsolationTests : IDisposable
{
    public KassaAudit12OutageIsolationTests() => ServerOutageMonitor.ResetForTests();

    public void Dispose() => ServerOutageMonitor.ResetForTests();

    private static Task Foreign(Action act)
    {
        // задача без контекста теста — как фон другого теста
        using (ExecutionContext.SuppressFlow())
            return Task.Run(act);
    }

    [Fact]
    public async Task ForeignSuccess_DoesNotClearOutage_OwnSuccessDoes()
    {
        using var isolation = ServerOutageMonitor.IsolateForTests();
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        ServerOutageMonitor.IsOutage.Should().BeTrue();

        await Foreign(() => ServerOutageMonitor.ReportSuccess("чужой тест"));
        ServerOutageMonitor.IsOutage.Should().BeTrue("ответ сервера другого теста не снимает аварию этого теста");

        await Task.Run(() => ServerOutageMonitor.ReportSuccess("своя задача"));
        ServerOutageMonitor.IsOutage.Should().BeFalse("задача, запущенная из теста (очередь прихода), — своя");
    }

    [Fact]
    public async Task ForeignFailure_DoesNotDeclareOutage_AndIsolationEndsOnDispose()
    {
        var isolation = ServerOutageMonitor.IsolateForTests();
        await Foreign(() => ServerOutageMonitor.ReportFailure("чужой тест", "обрыв", hard: true));
        ServerOutageMonitor.IsOutage.Should().BeFalse("чужой сбой не объявляет аварию посреди теста");
        isolation.Dispose();

        await Foreign(() => ServerOutageMonitor.ReportFailure("после изоляции", "обрыв", hard: true));
        ServerOutageMonitor.IsOutage.Should().BeTrue("без изоляции всё как в работе: сбой из любого потока");
    }
}

/// <summary>2026-12-24 (аудит кассы №12, п. 4): список отзыва с диска принимается по тем же правилам, что из каталога — подписанный уже отозванным ключом не принимается.</summary>
public sealed class KassaAudit12ModuleTrustTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-trust12-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ECDsa _primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _reserve = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public KassaAudit12ModuleTrustTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _primary.Dispose();
        _reserve.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private IReadOnlyList<byte[]> Both => [_primary.ExportSubjectPublicKeyInfo(), _reserve.ExportSubjectPublicKeyInfo()];
    private static string Id(ECDsa k) => ModuleSigningKeys.KeyId(k.ExportSubjectPublicKeyInfo());

    private static (string Payload, string Sig) Signed(long seq, ECDsa signer, params string[] revoke)
    {
        var payload = ModuleKeyTrust.EncodePayload(seq, revoke);
        return (payload, Convert.ToBase64String(signer.SignData(ModuleKeyTrust.RevocationSigningBytes(payload), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
    }

    private static JsonElement CatalogWith((string Payload, string Sig) rev) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new { packages = Array.Empty<object>(), key_revocation = new { payload = rev.Payload, sig = rev.Sig } })).RootElement.Clone();

    private ModuleKeyTrust Fresh() =>
        (ModuleKeyTrust)typeof(ModuleKeyTrust).GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, [typeof(string)])!
            .Invoke([Path.GetFullPath(_dir)]);

    private static void WriteMirror(ModuleKeyTrust trust, (string Payload, string Sig) rev)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(trust.MirrorPathForTests)!);
        File.WriteAllText(trust.MirrorPathForTests, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["v"] = 2, ["catalog_seq"] = 0, ["revocation_payload"] = rev.Payload, ["revocation_sig"] = rev.Sig,
        }));
    }

    [Fact]
    public void DiskList_SignedByRevokedKey_WithHigherSeq_DoesNotUnrevoke()
    {
        var trust = Fresh();
        trust.TryAcceptRevocation(CatalogWith(Signed(1, _primary, Id(_reserve))), Both).Should().BeTrue("основной отзывает запасной");
        // украденный (уже отозванный) запасной ключ подписал «пустой» список с бо́льшим номером и подложил его в копию состояния
        WriteMirror(trust, Signed(9, _reserve));

        Fresh().Filter(Both).Select(ModuleSigningKeys.KeyId).Should().Equal(new[] { Id(_primary) }, "отозванный ключ не может подписать список, отменяющий свой отзыв");
    }

    [Fact]
    public void DiskList_SignedByBuiltInRevokedKey_IsIgnored()
    {
        var trust = Fresh();
        trust.RevokedBuiltIn = [Id(_primary)];
        WriteMirror(trust, Signed(3, _primary, Id(_reserve)));
        var reloaded = Fresh();
        reloaded.RevokedBuiltIn = [Id(_primary)];

        reloaded.RevokedFor(Both).Should().BeEquivalentTo([Id(_primary)], "список, подписанный ключом из зашитого отзыва, не принимается — запасной ключ не отозван им");
    }

    [Fact]
    public void DiskList_ValidChain_StillAccepted()
    {
        var trust = Fresh();
        trust.TryAcceptRevocation(CatalogWith(Signed(2, _primary, Id(_reserve))), Both).Should().BeTrue();

        Fresh().Filter(Both).Select(ModuleSigningKeys.KeyId).Should().Equal(new[] { Id(_primary) }, "законный список основного ключа читается с диска, как раньше");
    }
}

/// <summary>2026-12-24 (аудит кассы №12, Б-3): итог и сдача окна оплаты — decimal; округление прежнее.</summary>
public sealed class KassaAudit12CheckoutMoneyTests
{
    [Fact]
    public void TotalAndChange_AreDecimalFields()
    {
        var t = typeof(CheckoutViewModel);
        const System.Reflection.BindingFlags f = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        t.GetField("_effectiveTotalDue", f)!.FieldType.Should().Be(typeof(decimal));
        t.GetField("_changeAmount", f)!.FieldType.Should().Be(typeof(decimal));
    }

    [Theory]
    [InlineData(0.1, 0.2, "1000", "999.70")]
    [InlineData(1234.56, 0.01, "2000", "765.43")]
    [InlineData(19.99, 0.02, "20,01", "0.00")]
    public void Change_IsExactCents(double a, double b, string cash, string change)
    {
        var total = (decimal)a + (decimal)b;
        var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { SubtotalMoney = total, TotalDueMoney = total, LineCount = 2 }, "", "");
        vm.CashReceived = cash;

        vm.ChangeAmountDisplay.Should().Be(MoneyText.Amount(decimal.Parse(change, System.Globalization.CultureInfo.InvariantCulture)));
        vm.EffectiveTotalDue.Should().Be((double)total);
        vm.CanPay.Should().BeTrue();
    }

    [Fact]
    public void Mixed_SumsMatch_InDecimal()
    {
        var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { SubtotalMoney = 0.3m, TotalDueMoney = 0.3m, LineCount = 1 }, "", "");
        vm.IsMixed = true;
        vm.MixedCashAmount = "0,10";
        vm.MixedNonCashAmount = "0,20";

        vm.MixedAmountsMatch.Should().BeTrue("0,10 + 0,20 = 0,30 без хвоста double");
    }
}

/// <summary>2026-12-24 (аудит кассы №12, быстродействие): Enter раньше паузы поиска на большом каталоге — отбор в фоне, список не мигает пустым.</summary>
[Collection("Wave5Database")]
public sealed class KassaAudit12CatalogEnterTests
{
    private sealed class FakeCache : ICatalogCacheService
    {
        public List<CatalogProductTileVm> Items { get; } = new();
        public Task<CatalogSyncResult> SyncCatalogFullAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CatalogSyncResult { Success = true });
        public bool TryLoadFromDatabase() => true;
        public IReadOnlyList<CatalogProductTileVm> GetProducts() => Items;
    }

    private sealed class Online : IConnectivityService
    {
        public Task<bool> IsOnlineAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    [Fact]
    public async Task EnterBeforeDebounce_BigCatalog_FiltersInBackground_NoEmptyFlash()
    {
        var cache = new FakeCache();
        for (var i = 0; i < CatalogPanelViewModel.BackgroundFilterThreshold + 500; i++)
            cache.Items.Add(CatalogTestHelper.CreateTile("id" + i, (i % 50 == 0 ? "Яблоко " : "Товар ") + i, "46000" + i.ToString("D7"), 10 + i % 90));
        var vm = new CatalogPanelViewModel(cache, new InlineDispatcher(), new Online());
        typeof(CatalogPanelViewModel).GetMethod("PublishProducts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(vm, new object[] { cache.Items.ToList(), false });
        var emptySeen = false;
        vm.Products.CollectionChanged += (_, e) =>
        {
            // сброс коллекции перед заполнением (Reset) — часть одной публикации; пустой список после события, кроме Reset, — «мигание»
            if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset && vm.Products.Count == 0)
                emptySeen = true;
        };
        var before = vm.Products.Count;
        before.Should().BeGreaterThan(0);

        vm.SearchText = "яблоко 2450"; // и сразу Enter — пауза поиска (220 мс) ещё не прошла
        var started = vm.ApplyPendingSearchAsync();
        // пока фон считает, на экране прежний список (не пустой)
        if (!started.IsCompleted)
            vm.Products.Count.Should().Be(before);
        (await started).Should().BeTrue("кассир этот список ещё не видел");

        vm.Products.Should().NotBeEmpty().And.OnlyContain(p => p.Title.StartsWith("Яблоко 2450"));
        emptySeen.Should().BeFalse();
    }
}

/// <summary>2026-12-24 (аудит кассы №12, дизайн): сенсорные диалоги кассира — шрифты токенами темы, а не числами.</summary>
public sealed class KassaAudit12DialogXamlTests
{
    private static string Xaml(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var file = Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "Views.axaml", "Dialogs", name + ".axaml");
            if (File.Exists(file))
                return File.ReadAllText(file);
            dir = dir.Parent;
        }
        return "";
    }

    [Theory]
    [InlineData("WeighedProductDialog")]
    [InlineData("ClientPickerDialog")]
    [InlineData("PayDebtDialog")]
    [InlineData("ShiftDetailsDialog")]
    [InlineData("WriteOffDialog")]
    // 2026-12-24 (аудит кассы №13, Д-8): окна кассира, которые видны каждую смену, — тоже только ключи NurFont*.
    [InlineData("OpenShiftDialog")]
    [InlineData("PackageChoiceDialog")]
    [InlineData("PaymentStatusDialog")]
    [InlineData("SaleSuccessDialog")]
    [InlineData("CartRemovalReasonDialog")]
    [InlineData("ReturnLineReasonDialog")]
    [InlineData("OrderDiscountDialog")]
    [InlineData("PasswordPromptDialog")]
    [InlineData("NoStockDialog")]
    [InlineData("SwitchCashierDialog")]
    [InlineData("ShiftActionsMenu")]
    [InlineData("ProductAlternativesDialog")]
    [InlineData("PayDebtMethodDialog")]
    [InlineData("CustomServiceDialog")]
    [InlineData("ShiftDrillDownDialog")]
    [InlineData("ProductDetailDialog")]
    // 2026-12-24 (аудит кассы №14, Д-9): «Внесение/изъятие» (из шапки кассы) и «Добавить остаток» — тоже только ключи NurFont*.
    [InlineData("NewOperationDialog")]
    [InlineData("AddStockQuantityDialog")]
    public void Dialog_NoLiteralFontSizes(string name)
    {
        var xaml = Xaml(name);
        if (xaml.Length == 0)
            return; // исходников рядом нет — проверка только в репозитории
        Regex.Matches(xaml, "FontSize=\"\\d").Should().BeEmpty("кегли — ключи NurFont* (растут с сенсорной темой)");
        Regex.Matches(xaml, "Property=\"FontSize\" Value=\"\\d").Should().BeEmpty();
    }

    [Fact]
    public void QuickWeights_AreLarge()
    {
        var xaml = Xaml("WeighedProductDialog");
        if (xaml.Length == 0)
            return;
        xaml.Should().Contain("x:Name=\"QuickWeightRow\" ColumnDefinitions=\"*,*,*,*,*\" Height=\"52\"");
        Regex.Matches(xaml, "Click=\"OnQuickWeight_Click\"").Count.Should().Be(5);
        Regex.Matches(xaml, "FontSize=\"\\{DynamicResource NurFontSubtitle\\}\" Click=\"OnQuickWeight_Click\"").Count.Should().Be(5, "быстрые веса — 16 px, а не 12");
    }
}
