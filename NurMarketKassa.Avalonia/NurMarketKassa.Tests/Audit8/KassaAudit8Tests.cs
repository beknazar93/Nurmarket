using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Packages;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Audit8;

/// <summary>2026-12-24 (независимый аудит кассы №8): битый чек не обрывает подсчёт неотправленного; товары битого чека держатся; запомненный остаток ленты
/// не затирает свежий; отметка «кодов нет» снимается по новому updated_at.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class Audit8QueueStockTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly List<string> _queued = new();

    public Audit8QueueStockTests()
    {
        StockSyncService.ResetRememberedForTests();
        FeedStockGuard.InvalidateSnapshot();
    }

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        StockSyncService.ResetRememberedForTests();
        try { OfflineDatabase.RemoveIds(_queued); } catch (Exception) { /* временная база */ }
        FeedStockGuard.InvalidateSnapshot();
    }

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Tile(double qty)
    {
        var id = Guid.NewGuid().ToString();
        CatalogCacheService.Products.Add(new CatalogProductTileVm(id, "Хлеб", "30.00 сом", false) { Unit = "шт", Quantity = qty });
        return id;
    }

    private void Queue(string cartJson)
    {
        var e = new OfflineSaleEntry { Id = Guid.NewGuid().ToString("N"), PaymentMethod = "cash", CashReceived = "30", CreatedAt = DateTimeOffset.Now, CartJson = cartJson };
        OfflinePendingSalesStore.Append(e);
        _queued.Add(e.Id);
    }

    private static string Cart(string productId, double qty) =>
        new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = productId, ["product_name"] = "x", ["quantity"] = qty, ["unit_price"] = 30.0 }) }.ToJsonString();

    [Fact]
    public void BrokenReceipt_DoesNotStopCounting_AndHoldsItsProducts()
    {
        var brokenProduct = Tile(5);
        var good = Tile(10);
        Queue("{\"items\":[{\"product_id\":\"" + brokenProduct + "\",\"quantity\":2,\"unit_pri"); // битый (обрезанный) чек — первым в очереди
        Queue(Cart(good, 3));
        FeedStockGuard.InvalidateSnapshot();

        FeedStockGuard.UnsentQuantity(good).Should().Be(3, "чек после битого тоже вычитается (раньше подсчёт обрывался на битом)");
        FeedStockGuard.IsHeldByBrokenUnsent(brokenProduct).Should().BeTrue("сколько продано в битом чеке — неизвестно: серверный остаток к товару не применяем");
        FeedStockGuard.IsHeldByLocalActivity(brokenProduct).Should().BeTrue();
        FeedStockGuard.IsHeldByBrokenUnsent(good).Should().BeFalse();

        var allow = FeedStockGuard.Create();
        allow(brokenProduct).Should().BeFalse("лента не применяет остаток товара битого чека");
        allow(Guid.NewGuid().ToString()).Should().BeTrue("остальные товары ленты не блокируются (вопрос бэкенда №19)");
    }

    [Fact]
    public void BrokenJson_ProductIds_FoundByText()
    {
        var a = Guid.NewGuid().ToString();
        var b = Guid.NewGuid().ToString();
        var ids = FeedStockGuard.ProductIdsFromBrokenJson("{\"items\":[{\"product\":\"" + a + "\"},{\"product\":{\"name\":\"x\",\"id\":\"" + b + "\"},\"product_name\":\"y\",\"product_id\":null");
        ids.Should().BeEquivalentTo([a, b]);
        FeedStockGuard.ProductIdsFromBrokenJson("{ мусор").Should().BeEmpty();
    }

    [Fact]
    public void FeedApplied_ForgetsRememberedStock()
    {
        var id = Tile(7);
        StockSyncService.NoteSkippedFeedStock(id, J("{\"id\":\"" + id + "\",\"quantity\":\"12\"}")).Should().BeTrue();
        StockSyncService.ForgetRememberedStock(id); // лента позже применила свежий остаток
        StockSyncService.TryApplyRememberedStock(id).Should().BeFalse("старый запомненный остаток не должен затереть свежий из ленты");
        StockSyncService.RememberedMaxAge.Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(3));
    }

    [Fact]
    public void CodeBackfillMark_DroppedOnNewUpdatedAt()
    {
        ProductCodeBackfill.ResetDiskForTests();
        try
        {
            var id = Guid.NewGuid().ToString();
            ProductCodeBackfill.RememberOnDiskForTests(id, J("{\"id\":\"" + id + "\",\"updated_at\":\"2026-12-24T10:00:00Z\"}"));
            ProductCodeBackfill.TriedOnDisk(id).Should().BeTrue();
            ProductCodeBackfill.NoteServerUpdatedAt(id, "2026-12-24T10:00:00Z");
            ProductCodeBackfill.TriedOnDisk(id).Should().BeTrue("тот же updated_at (запас курсора) — отметка остаётся");
            ProductCodeBackfill.NoteServerUpdatedAt(id, "2026-12-24T11:00:00Z");
            ProductCodeBackfill.TriedOnDisk(id).Should().BeFalse("товар изменился на сервере — карточку можно дочитать снова");
        }
        finally
        {
            ProductCodeBackfill.ResetDiskForTests();
        }
    }
}

/// <summary>2026-12-24 (аудит №8, п. 2): автоповтор с allow_negative_stock при «Продавать без остатка» — только без запретов просрочки/резерва.</summary>
[Collection("ServerFeatures")]
public sealed class Audit8NegativeRetryTests : IDisposable
{
    public Audit8NegativeRetryTests()
    {
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    public void Dispose()
    {
        ServerCapabilities.SetFeaturesForTests();
        ServerStock.SetPoliciesForTests(null);
    }

    [Fact]
    public void AutoRetry_NotAllowed_WhenExpiredOrReservedBlocked()
    {
        NegativeStockPolicy.AutoRetryFlagAllowed().Should().BeTrue("запретов просрочки/резерва у компании нет");
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ExpiredSalePolicy, ServerCapabilities.Reservations);
        NegativeStockPolicy.AutoRetryFlagAllowed().Should().BeFalse("политики ещё не прочитаны — без явного решения нельзя");
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Block, StockPolicies.Warn));
        NegativeStockPolicy.AutoRetryFlagAllowed().Should().BeFalse("просрочка запрещена — флаг снял бы запрет без вопроса");
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Allow, StockPolicies.Block));
        NegativeStockPolicy.AutoRetryFlagAllowed().Should().BeFalse("резерв запрещён");
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Allow, StockPolicies.Warn));
        NegativeStockPolicy.AutoRetryFlagAllowed().Should().BeTrue();
    }

    [Fact]
    public void StockTolerance_SameValuesAsBefore()
    {
        StockTolerance.Exact.Should().Be(1e-6);
        StockTolerance.Thousandth.Should().Be(0.0005);
        StockTolerance.PieceTail(6).Should().BeApproximately(0.5 / 6, 1e-12);
        NegativeStockPolicy.Tolerance(null).Should().Be(StockTolerance.Exact);
    }
}

/// <summary>2026-12-24 (аудит №8, п. 3): сумма сервера выше кассовой — оплата только после «Да, взять X»; плашка короткая.</summary>
public sealed class Audit8ServerTotalTests
{
    private static CheckoutViewModel Vm() => new(new CartTotalsCalculator.CartTotals { Subtotal = 1250, TotalDue = 1250, LineCount = 1 }, "", "") { IsPrintReceiptEnabled = false };

    [Fact]
    public void HigherServerTotal_NeedsExplicitConfirm()
    {
        var vm = Vm();
        vm.UseServerTotal(1260);
        vm.NeedsServerTotalConfirm.Should().BeTrue();
        vm.CanPay.Should().BeFalse("без подтверждения кассира сумму выше кассовой не берём");
        vm.PayBlockedHint.Should().NotBeNullOrWhiteSpace();
        vm.ServerTotalConfirmText.Should().Contain("1");
        vm.ConfirmServerTotalCommand.Execute(null);
        vm.NeedsServerTotalConfirm.Should().BeFalse();
        vm.CanPay.Should().BeTrue("кассир подтвердил — наличные по умолчанию равны итогу");
    }

    [Fact]
    public void LowerServerTotal_NoConfirm()
    {
        var vm = Vm();
        vm.UseServerTotal(1237);
        vm.NeedsServerTotalConfirm.Should().BeFalse("сумма ниже (акция) — подтверждение не нужно");
    }

    [Fact]
    public void Notice_IsOneShortLine()
    {
        var text = BasketPanelViewModel.ServerTotalNotice(1260, 1250);
        text.Should().NotContain("\n");
        text.Length.Should().BeLessThan(70, "на 1024×600 — не больше одной-двух строк над кнопками оплаты");
    }
}

/// <summary>2026-12-24 (аудит №8, п. 4): назначение подписи, отзыв ключей, номер и срок запасного каталога, кэш проверенных медиа.</summary>
public sealed class Audit8ModuleTrustTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-trust-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ECDsa _k1 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _k2 = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public Audit8ModuleTrustTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _k1.Dispose();
        _k2.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private IReadOnlyList<byte[]> Both => [_k1.ExportSubjectPublicKeyInfo(), _k2.ExportSubjectPublicKeyInfo()];
    private string Id(ECDsa k) => ModuleSigningKeys.KeyId(k.ExportSubjectPublicKeyInfo());
    private static byte[] Sign(ECDsa k, byte[] data) => k.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    private JsonElement CatalogWith(long seq, ECDsa signer, params string[] revoke)
    {
        var payload = ModuleKeyTrust.EncodePayload(seq, revoke);
        var sig = Convert.ToBase64String(Sign(signer, ModuleKeyTrust.RevocationSigningBytes(payload)));
        return JsonDocument.Parse(JsonSerializer.Serialize(new { packages = Array.Empty<object>(), key_revocation = new { payload, sig } })).RootElement.Clone();
    }

    [Fact]
    public void ManifestSignature_HasDomain_LegacyStillAccepted_CatalogSigNotAManifest()
    {
        var manifest = "{\"module\":\"x\"}"u8.ToArray();
        IReadOnlyList<byte[]> keys = [_k1.ExportSubjectPublicKeyInfo()];
        ModuleSigningKeys.VerifyManifest(manifest, Sign(_k1, ModuleSigningKeys.WithDomain(ModuleSigningKeys.ManifestDomain, manifest)), keys).Should().BeTrue();
        ModuleSigningKeys.VerifyManifest(manifest, Sign(_k1, manifest), keys).Should().BeTrue("образец 23.12 подписан без префикса — совместимость");
        ModuleSigningKeys.VerifyManifest(manifest, Sign(_k1, ModuleSigningKeys.WithDomain(ModuleSigningKeys.CatalogDomain, manifest)), keys)
            .Should().BeFalse("подпись каталога не годится как подпись манифеста");
    }

    [Fact]
    public void Revocation_ByOtherKey_Accepted_SelfOrBothRejected()
    {
        var trust = ModuleKeyTrust.ForRoot(_dir);
        trust.TryAcceptRevocation(CatalogWith(1, _k1, Id(_k1)), Both).Should().BeFalse("ключ не отзывает сам себя");
        trust.TryAcceptRevocation(CatalogWith(1, _k2, Id(_k1), Id(_k2)), Both).Should().BeFalse("оба ключа одним сообщением — нельзя");
        // 2026-12-24 (аудит кассы №11, п. 4, М-1): правило изменено намеренно — запасной ключ основной НЕ отзывает (раньше мог), основной отзывает запасной.
        trust.TryAcceptRevocation(CatalogWith(1, _k2, Id(_k1)), Both).Should().BeFalse("запасной ключ не отзывает основной");
        trust.TryAcceptRevocation(CatalogWith(1, _k1, Id(_k2)), Both).Should().BeTrue("основной ключ отзывает утёкший запасной");
        trust.Filter(Both).Select(ModuleSigningKeys.KeyId).Should().Equal(Id(_k1));
        trust.TryAcceptRevocation(CatalogWith(2, _k2, Id(_k2), Id(_k1)), Both).Should().BeFalse("отозванный ключ больше ничего не подписывает");
        trust.TryAcceptRevocation(CatalogWith(1, _k1, Id(_k2)), Both).Should().BeFalse("тот же/старый номер");

        // новый процесс: состояние с диска, подпись списка проверяется заново
        var reloaded = typeof(ModuleKeyTrust).GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, [typeof(string)])!
            .Invoke([Path.GetFullPath(_dir)]) as ModuleKeyTrust;
        reloaded!.Filter(Both).Select(ModuleSigningKeys.KeyId).Should().Equal(Id(_k1));
    }

    [Fact]
    public void RevokedKey_NoLongerVerifiesPackages()
    {
        var trust = ModuleKeyTrust.ForRoot(_dir);
        trust.TryAcceptRevocation(CatalogWith(1, _k1, Id(_k2)), Both).Should().BeTrue(); // 2026-12-24 (аудит №11, п. 4): отзыв — основным ключом
        var manifest = "{}"u8.ToArray();
        ModuleSigningKeys.VerifyManifest(manifest, Sign(_k2, ModuleSigningKeys.WithDomain(ModuleSigningKeys.ManifestDomain, manifest)), trust.Filter(Both))
            .Should().BeFalse("пакет с подписью отозванного ключа не проходит");
    }

    [Fact]
    public void FallbackCatalog_SeqAndExpiry()
    {
        var trust = ModuleKeyTrust.ForRoot(_dir);
        JsonElement Cat(long? seq, DateTime? exp) => JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["seq"] = seq, ["expires_at"] = exp?.ToString("o"), ["packages"] = Array.Empty<object>(),
        }.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value))).RootElement.Clone();

        trust.AcceptFallbackCatalog(Cat(5, DateTime.UtcNow.AddDays(10)), out _).Should().BeTrue();
        trust.AcceptFallbackCatalog(Cat(5, DateTime.UtcNow.AddDays(10)), out _).Should().BeTrue("тот же каталог при ежечасной проверке");
        trust.AcceptFallbackCatalog(Cat(4, DateTime.UtcNow.AddDays(10)), out var why).Should().BeFalse("старый подписанный каталог — повторная подкладка");
        why.Should().Contain("4");
        trust.AcceptFallbackCatalog(Cat(6, DateTime.UtcNow.AddMinutes(-1)), out _).Should().BeFalse("срок вышел");
        trust.AcceptFallbackCatalog(Cat(null, DateTime.UtcNow.AddDays(1)), out _).Should().BeFalse("без номера");
        trust.AcceptFallbackCatalog(Cat(7, null), out _).Should().BeFalse("без срока");
        trust.AcceptFallbackCatalog(Cat(8, DateTime.UtcNow.AddDays(1000)), out _).Should().BeFalse("«вечный» каталог");
        trust.CatalogSeqForTests.Should().Be(5);
    }

    [Fact]
    public void ReadVerified_CachesCheckedBytes()
    {
        var bytes = Encoding.UTF8.GetBytes("картинка " + Guid.NewGuid());
        File.WriteAllBytes(Path.Combine(_dir, "a.png"), bytes);
        var manifest = new ModuleManifest
        {
            Module = "m", PackageId = "m", Version = "1.0.0", Kind = "content",
            Title = new ModuleText(new Dictionary<string, string>()), Description = new ModuleText(new Dictionary<string, string>()),
            Files = [new ModuleManifestFile("a.png", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant())],
        };
        var before = ModulePackageVerifier.VerifiedHashesForTests;
        ModulePackageVerifier.ReadVerified(_dir, manifest, "a.png").Should().Equal(bytes);
        ModulePackageVerifier.ReadVerified(_dir, manifest, "a.png").Should().Equal(bytes);
        (ModulePackageVerifier.VerifiedHashesForTests - before).Should().Be(1, "второе открытие — из кэша, без чтения файла и sha256");
    }
}

/// <summary>2026-12-24 (аудит №8, п. 5 и реестр хранилищ): «+» свёрнутой строки без отрицательных полей; новые файлы данных — в реестре.</summary>
public sealed class Audit8StaticTests
{
    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "App.axaml");
            if (File.Exists(candidate))
                return Path.GetDirectoryName(candidate)!;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Не найдена папка проекта приложения (App.axaml).");
    }

    [Fact]
    public void CompactRowPlus_NoNegativeMargins()
    {
        var xaml = File.ReadAllText(Path.Combine(AppDir(), "Views.axaml", "Controls", "BasketPanelView.axaml"));
        var i = xaml.IndexOf("Selector=\"Border.line-plus-short RepeatButton.cart-qty\"", StringComparison.Ordinal);
        i.Should().BeGreaterThan(0);
        var style = xaml[i..xaml.IndexOf("</Style>", i, StringComparison.Ordinal)];
        System.Text.RegularExpressions.Regex.Matches(style, "Property=\"Margin\" Value=\"([^\"]*)\"").Select(m => m.Groups[1].Value)
            .Should().NotBeEmpty().And.OnlyContain(v => !v.Contains('-'), "поля «+» не должны заходить на соседние строки");
        xaml.Should().Contain("csh.cart.compactRowHint", "подсказка: остальные действия — после выбора строки");
    }

    [Theory]
    [InlineData("pending_carcass_closes.json")]
    [InlineData("pending_carcass_creates.json")]
    [InlineData("pending_stock_acts.json")]
    [InlineData("pending_supplier_returns.json")]
    [InlineData("scale-last-good.txt")]
    public void NewDataFiles_AreInRegistry(string name) =>
        CompanyStoreRegistry.Classify(name).Should().NotBe(CompanyStoreRegistry.StoreKind.Unknown);
}
