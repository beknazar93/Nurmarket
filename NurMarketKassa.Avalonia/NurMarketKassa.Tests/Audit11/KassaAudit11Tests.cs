using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Packages;

namespace NurMarketKassa.Tests.Audit11;

/// <summary>2026-12-24 (независимый аудит кассы №11, Б-1): предупреждение «без связи остатка может не хватить» складывает нужное по группе туш «общий вес»
/// (у группы один общий остаток), а не по каждому товару отдельно.</summary>
[Collection("ServerFeatures")]
public sealed class KassaAudit11CarcassShortageTests : IDisposable
{
    private static readonly string Tenderloin = Guid.NewGuid().ToString();
    private static readonly string Brisket = Guid.NewGuid().ToString();
    private static readonly string Cola = Guid.NewGuid().ToString();
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Dictionary<string, CatalogProductTileVm> _tiles = new();

    public KassaAudit11CarcassShortageTests()
    {
        ServerCarcasses.ResetForTests();
        ServerCarcasses.SetForTests(ServerCarcasses.Parse(JsonDocument.Parse(
            "[{\"id\":\"c1\",\"number\":\"ТУША-1\",\"mode\":\"shared\",\"kind\":\"Бык\",\"left\":10,\"products\":[\"" + Tenderloin + "\",\"" + Brisket + "\"]}]").RootElement.Clone()));
        // у сервера quantity каждого товара группы = общий остаток группы (10 кг)
        _tiles[Tenderloin] = new CatalogProductTileVm(Tenderloin, "Вырезка", "900.00 сом", true) { Unit = "кг", Quantity = 10 };
        _tiles[Brisket] = new CatalogProductTileVm(Brisket, "Грудинка", "700.00 сом", true) { Unit = "кг", Quantity = 10 };
        _tiles[Cola] = new CatalogProductTileVm(Cola, "Кола", "80.00 сом", false) { Unit = "шт", Quantity = 5 };
        NegativeStockPolicy.TileLookup = id => _tiles.TryGetValue(id, out var t) ? t : null;
    }

    public void Dispose()
    {
        NegativeStockPolicy.TileLookup = _lookup;
        ServerCarcasses.ResetForTests();
    }

    private static JsonObject Body(params (string Product, string Qty)[] lines)
    {
        var items = new JsonArray();
        foreach (var (p, q) in lines)
            items.Add(new JsonObject { ["product"] = p, ["qty"] = q, ["price"] = "100.00" });
        return new JsonObject { ["items"] = items };
    }

    [Fact]
    public void SharedGroup_NeedIsSummed_AcrossProducts()
    {
        var shortage = NegativeStockPolicy.LocalShortage(Body((Tenderloin, "6"), (Brisket, "6")));
        shortage.Should().ContainSingle("6 + 6 кг при общем остатке 10 кг — нехватка одной строкой на группу");
        shortage[0].Should().Contain("Вырезка").And.Contain("Грудинка");
    }

    [Fact]
    public void SharedGroup_Enough_NoWarning_OtherProductsAsBefore()
    {
        NegativeStockPolicy.LocalShortage(Body((Tenderloin, "4"), (Brisket, "5"))).Should().BeEmpty("4 + 5 кг ≤ 10 кг");
        NegativeStockPolicy.LocalShortage(Body((Cola, "3"), (Cola, "3"))).Should().ContainSingle("обычный товар — по товару, как раньше (3 + 3 > 5)");
        NegativeStockPolicy.LocalShortage(Body((Cola, "5"), (Tenderloin, "10"))).Should().BeEmpty();
    }

    [Fact]
    public void CheckoutStock_SharedGroup_AllMembersGetServerNumber()
    {
        // 2026-12-24 (ответ бэкенда #0022a, п. 6): в stock[] только проданный товар, а остаток группы общий — грудинка получает то же число
        var a = new CatalogProductTileVm(Tenderloin, "Вырезка", "900.00 сом", true) { Unit = "кг", Quantity = 10 };
        var b = new CatalogProductTileVm(Brisket, "Грудинка", "700.00 сом", true) { Unit = "кг", Quantity = 10 };
        CatalogCacheService.Products.Add(a);
        CatalogCacheService.Products.Add(b);
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.PackPiecesExact);
        try
        {
            FeedStockGuard.InvalidateSnapshot();
            StockSyncService.ApplyCheckoutResponseStock(JsonDocument.Parse("{\"stock\":[{\"product_id\":\"" + Tenderloin + "\",\"quantity\":\"7.250\"}]}").RootElement)
                .Should().Be(2);
            a.Quantity.Should().Be(7.25);
            b.Quantity.Should().Be(7.25, "товар той же группы туши — общий остаток");
        }
        finally
        {
            CatalogCacheService.Products.RemoveAll(t => t.Id == Tenderloin || t.Id == Brisket);
            ServerCapabilities.SetFeaturesForTests();
            StockSyncService.ResetRememberedForTests();
        }
    }

    [Fact]
    public void GroupKey_SameForAllMembers()
    {
        NegativeStockPolicy.StockGroupKey(Tenderloin).Should().Be(NegativeStockPolicy.StockGroupKey(Brisket));
        NegativeStockPolicy.StockGroupKey(Cola).Should().Be(Cola);
    }
}

/// <summary>2026-12-24 (аудит кассы №11, Б-3): суммы чека и сдача на границах — decimal; округления прежние.</summary>
public sealed class KassaAudit11MoneyTests
{
    private static CartTotalsCalculator.CartTotals Totals(params (double Qty, double Price)[] lines)
    {
        var items = new JsonArray();
        foreach (var (q, p) in lines)
            items.Add(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["quantity"] = q, ["unit_price"] = p });
        using var doc = JsonDocument.Parse(new JsonObject { ["items"] = items }.ToJsonString());
        return CartTotalsCalculator.Calculate(doc.RootElement);
    }

    [Fact]
    public void Totals_DecimalAndDouble_SameValues()
    {
        var t = Totals((2, 33.33), (1, 0.51));
        t.TotalDueMoney.Should().Be(67.17m, "66,66 + 0,51");
        t.TotalDue.Should().Be((double)t.TotalDueMoney);
        t.SubtotalMoney.Should().Be(67.17m);
        t.RawTotalMoney.Should().Be(t.TotalDueMoney);
        ((decimal)t.Subtotal).Should().Be(t.SubtotalMoney);
    }

    [Fact]
    public void Totals_InitByDouble_StillWorks()
    {
        var t = new CartTotalsCalculator.CartTotals { Subtotal = 1250, TotalDue = 1250, LineCount = 1 };
        t.TotalDueMoney.Should().Be(1250m);
        t.TotalDue.Should().Be(1250d);
        new CartTotalsCalculator.CartTotals { TotalDue = double.NaN }.TotalDueMoney.Should().Be(0m, "нечисло — 0, без исключения");
    }

    [Fact]
    public void Change_Decimal_ExactCents()
    {
        CartTotalsCalculator.CalculateChange(100m, 99.7m).Should().Be(0.30m);
        CartTotalsCalculator.CalculateChange(99.7m, 99.7m).Should().Be(0m);
        CartTotalsCalculator.CalculateChange(50m, 99.7m).Should().Be(0m);
        ((decimal)CartTotalsCalculator.CalculateChange(100d, 99.7d)).Should().Be(0.30m, "double-версия даёт ту же сдачу");
    }
}

/// <summary>2026-12-24 (аудит кассы №11, О-2): решение о повторе оплаты при нехватке — одно место.</summary>
public sealed class KassaAudit11RetryPolicyTests
{
    [Theory]
    [InlineData(true, true, false, true, true, CheckoutRetryAction.None)]
    [InlineData(false, false, false, true, true, CheckoutRetryAction.None)]
    [InlineData(false, true, true, true, true, CheckoutRetryAction.None)]
    [InlineData(false, true, false, true, true, CheckoutRetryAction.AutoRetryIntoMinus)]
    [InlineData(false, true, false, true, false, CheckoutRetryAction.AskSaleIntoMinus)]
    [InlineData(false, true, false, false, true, CheckoutRetryAction.AskSaleIntoMinus)]
    public void Decide_Matrix(bool success, bool insufficient, bool alreadyFlag, bool sellWithoutStock, bool flagAllowed, CheckoutRetryAction expected)
    {
        var asked = 0;
        CheckoutRetryPolicy.Decide(success, insufficient, alreadyFlag, sellWithoutStock, () => { asked++; return flagAllowed; }).Should().Be(expected);
        asked.Should().BeLessThanOrEqualTo(1);
        if (!sellWithoutStock || success || !insufficient || alreadyFlag)
            asked.Should().Be(0, "проверка политик склада пишет в журнал — вызывается только когда нужна");
    }
}

/// <summary>2026-12-24 (аудит кассы №11, М-1/М-3): запасной ключ не отзывает основной; отзыв и номер каталога переживают удаление trust-state.json.</summary>
public sealed class KassaAudit11ModuleTrustTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-trust11-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ECDsa _primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _reserve = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public KassaAudit11ModuleTrustTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _primary.Dispose();
        _reserve.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private IReadOnlyList<byte[]> Both => [_primary.ExportSubjectPublicKeyInfo(), _reserve.ExportSubjectPublicKeyInfo()];
    private static string Id(ECDsa k) => ModuleSigningKeys.KeyId(k.ExportSubjectPublicKeyInfo());

    private static JsonElement CatalogWith(long seq, ECDsa signer, params string[] revoke)
    {
        var payload = ModuleKeyTrust.EncodePayload(seq, revoke);
        var sig = Convert.ToBase64String(signer.SignData(ModuleKeyTrust.RevocationSigningBytes(payload), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        return JsonDocument.Parse(JsonSerializer.Serialize(new { packages = Array.Empty<object>(), key_revocation = new { payload, sig } })).RootElement.Clone();
    }

    private ModuleKeyTrust Fresh() =>
        (ModuleKeyTrust)typeof(ModuleKeyTrust).GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, [typeof(string)])!
            .Invoke([Path.GetFullPath(_dir)]);

    [Fact]
    public void ReserveKey_CannotRevokePrimary_EvenWithHigherSeq()
    {
        var trust = Fresh();
        trust.TryAcceptRevocation(CatalogWith(5, _reserve, Id(_primary)), Both).Should().BeFalse("украденный запасной ключ не выключает основной");
        trust.Filter(Both).Should().HaveCount(2);
        trust.TryAcceptRevocation(CatalogWith(6, _primary, Id(_reserve)), Both).Should().BeTrue("основной отзывает запасной");
        trust.Filter(Both).Select(ModuleSigningKeys.KeyId).Should().Equal(Id(_primary));
    }

    [Fact]
    public void Revocation_And_CatalogSeq_SurviveDeletedTrustState()
    {
        var trust = Fresh();
        trust.TryAcceptRevocation(CatalogWith(1, _primary, Id(_reserve)), Both).Should().BeTrue();
        trust.AcceptFallbackCatalog(JsonDocument.Parse(JsonSerializer.Serialize(new { seq = 7, expires_at = DateTime.UtcNow.AddDays(5).ToString("o") })).RootElement.Clone(), out _)
            .Should().BeTrue();
        File.Exists(trust.MirrorPathForTests).Should().BeTrue("копия состояния — в папке данных кассы");

        File.Delete(Path.Combine(_dir, "trust-state.json"));
        var reloaded = Fresh();
        reloaded.Filter(Both).Select(ModuleSigningKeys.KeyId).Should().Equal(new[] { Id(_primary) }, "отозванный ключ не возвращается после удаления trust-state.json");
        reloaded.CatalogSeqForTests.Should().Be(7, "планка seq запасного каталога тоже из копии");
        reloaded.AcceptFallbackCatalog(JsonDocument.Parse(JsonSerializer.Serialize(new { seq = 6, expires_at = DateTime.UtcNow.AddDays(5).ToString("o") })).RootElement.Clone(), out _)
            .Should().BeFalse("старый подписанный каталог не подложить");
        File.Exists(Path.Combine(_dir, "trust-state.json")).Should().BeTrue("основной файл восстановлен из копии");
    }

    [Fact]
    public void ForgedMirror_DoesNotHideValidRevocation()
    {
        var trust = Fresh();
        trust.TryAcceptRevocation(CatalogWith(1, _primary, Id(_reserve)), Both).Should().BeTrue();
        // подложная копия с бо́льшим номером, но без верной подписи — не должна вытеснить настоящий список
        var forgedPayload = ModuleKeyTrust.EncodePayload(9, []);
        File.WriteAllText(trust.MirrorPathForTests, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["v"] = 2, ["catalog_seq"] = 0, ["revocation_payload"] = forgedPayload, ["revocation_sig"] = Convert.ToBase64String(new byte[64]),
        }));
        Fresh().Filter(Both).Select(ModuleSigningKeys.KeyId).Should().Equal(new[] { Id(_primary) });
    }

    [Fact]
    public void MirrorFolder_IsInStoreRegistry() =>
        CompanyStoreRegistry.Classify(ModuleKeyTrust.MirrorFolderName).Should().Be(CompanyStoreRegistry.StoreKind.Terminal);
}

/// <summary>2026-12-24 (аудит кассы №11, Д-1/Д-3): главное окно кассира — шрифты и цвета ключами; плашка «Вход истекает» с кнопкой «Войти заново».</summary>
public sealed class KassaAudit11MainWindowXamlTests
{
    private static string Xaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var file = Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "Views.axaml", "MainKassir", "MainWindow.axaml");
            if (File.Exists(file))
                return File.ReadAllText(file);
            dir = dir.Parent;
        }
        return "";
    }

    [Fact]
    public void MainWindow_NoLiteralFontSizes_NoHexColors()
    {
        var xaml = Xaml();
        if (xaml.Length == 0)
            return; // исходников рядом нет — проверка только в репозитории
        System.Text.RegularExpressions.Regex.Matches(xaml, "FontSize=\"\\d").Should().BeEmpty("кегли — ключи NurFont* (растут с темой)");
        System.Text.RegularExpressions.Regex.Matches(xaml, "\"#[0-9A-Fa-f]{6,8}\"").Should().BeEmpty("цвета — ключи ресурсов");
    }

    [Fact]
    public void MainWindow_LoginExpiryBar_WithSignInButton_PayButtonTokens()
    {
        var xaml = Xaml();
        if (xaml.Length == 0)
            return;
        xaml.Should().Contain("x:Name=\"LoginExpiryBar\"").And.Contain("Click=\"LoginExpiryRelogin_Click\"").And.Contain("BrushWarningSoft");
        xaml.Should().Contain("MinHeight=\"{DynamicResource NurHeightPayPhone}\"").And.Contain("NurFontPayPhoneAmount");
        RefreshExpiryWatcher.PromptSignInText().Should().NotBeNullOrWhiteSpace();
    }
}
