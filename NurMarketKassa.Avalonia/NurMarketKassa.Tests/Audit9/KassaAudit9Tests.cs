using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Packages;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Audit9;

/// <summary>2026-12-24 (независимый аудит кассы №9, Б-1 и Ф-2): ручная продажа в минус предупреждает, что флаг снимет запрет просрочки/резерва;
/// отказ по остатку при безнале говорит «верните деньги».</summary>
[Collection("ServerFeatures")]
public sealed class Audit9SaleIntoMinusTests : IDisposable
{
    public Audit9SaleIntoMinusTests()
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
    public void ManualPath_KnowsWhenTheFlagLiftsExpiredOrReservedBans()
    {
        NegativeStockPolicy.FlagAllowedByStockPolicies("тест", log: false).Should().BeTrue("запретов у компании нет — предупреждать не о чем");
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.ExpiredSalePolicy, ServerCapabilities.Reservations);
        NegativeStockPolicy.FlagAllowedByStockPolicies("тест", log: false).Should().BeFalse("политики не прочитаны — предупреждаем");
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Block, StockPolicies.Warn));
        NegativeStockPolicy.FlagAllowedByStockPolicies("тест", log: false).Should().BeFalse("просрочка запрещена");
        ServerStock.SetPoliciesForTests(new StockPolicies("fifo", true, StockPolicies.Allow, StockPolicies.Allow));
        NegativeStockPolicy.FlagAllowedByStockPolicies("тест", log: false).Should().BeTrue();
    }

    [Fact]
    public async Task Cashier_PinWindowSaysExpiredAndReservedWillBeSoldToo()
    {
        using var h = new BasketVmHarness();
        string? reason = null;
        h.Vm.AskOwnerPin = r => { reason = r; return Task.FromResult(true); };
        var m = typeof(BasketPanelViewModel).GetMethod("ConfirmSaleIntoMinusCoreAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        (await (Task<string?>)m.Invoke(h.Vm, ["Не хватает: Сахар.", true])!).Should().NotBeNull();
        reason.Should().Contain(BasketPanelViewModel.StockBansLiftedWarning(), "PIN не должен молча продавать просрочку и резерв");

        (await (Task<string?>)m.Invoke(h.Vm, ["Не хватает: Сахар.", false])!).Should().NotBeNull();
        reason.Should().NotContain(BasketPanelViewModel.StockBansLiftedWarning(), "запретов нет — лишнего предупреждения нет");
    }

    [Fact]
    public void Refusal_ForNonCash_TellsToGiveTheMoneyBack()
    {
        var cash = BasketPanelViewModel.SaleIntoMinusCancelledText("cash");
        cash.Should().Be(BasketPanelViewModel.SaleIntoMinusCancelledText());
        foreach (var method in new[] { "transfer", "mixed" })
        {
            var text = BasketPanelViewModel.SaleIntoMinusCancelledText(method);
            text.Should().StartWith(cash).And.NotBe(cash, $"{method}: деньги могли быть уже приняты — нужна подсказка вернуть их");
        }
        BasketPanelViewModel.SaleIntoMinusCancelledText("debt").Should().Be(cash);
    }

    [Fact]
    public void ProcessingWindow_UsesTheWindowTotal_NotTheCartTotal()
    {
        // Окно «Проводим оплату…» после окна оплаты должно получать сумму окна (EffectiveTotalDue), а не расчёт кассы до окна.
        var src = File.ReadAllText(Path.Combine(Audit9Paths.Solution(), "NurMarketKassa.ViewModels", "Main", "BasketPanelViewModel.Checkout.cs"));
        src.Should().NotContain("ShowPaymentProcessingAsync(totals.TotalDue").And.NotContain("ReopenProcessingForResultAsync(totals.TotalDue");
        src.Should().Contain("ShowPaymentProcessingAsync(checkoutVm.EffectiveTotalDue");
    }
}

internal static class Audit9Paths
{
    public static string Solution()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.ViewModels")) && Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Не найдена папка решения.");
    }
}

/// <summary>2026-12-24 (аудит №9, У-2): очистка при идущей отправке — свой исход и честный текст.</summary>
public sealed class Audit9UnsentClearTextTests
{
    [Fact]
    public void QueueBusy_TextIsNotNothingToClear()
    {
        UnsentReceiptsCleaner.Texts.QueueBusy.Should().NotBe(UnsentReceiptsCleaner.Texts.Nothing).And.NotBeNullOrWhiteSpace();
        Enum.IsDefined(UnsentClearOutcome.QueueBusy).Should().BeTrue();
    }
}

/// <summary>2026-12-24 (аудит №9, Ф-1): записи очереди в карантине выгружаются в файл для поддержки как есть; база не меняется.</summary>
[Collection("Outbox")]
public sealed class Audit9QuarantineExportTests : IDisposable
{
    private readonly string _id = "broken9-" + Guid.NewGuid().ToString("N");
    private readonly string _file = Path.Combine(Path.GetTempPath(), "nm-audit9-" + Guid.NewGuid().ToString("N"), "q.json");

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds([_id]); } catch (Exception) { /* временная база */ }
        try { Directory.Delete(Path.GetDirectoryName(_file)!, true); } catch (Exception) { /* временная папка */ }
    }

    [Fact]
    public void BrokenRow_IsExportedRaw_AndStaysInTheDatabase()
    {
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = OfflineDatabase.DatabasePath }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO OfflineSales (id, created_at, receipt_number, json_data, sync_status, is_synced) VALUES ($id, $at, '', '{ битый чек 1250', $st, 0);";
            cmd.Parameters.AddWithValue("$id", _id);
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.Now.ToString("O"));
            cmd.Parameters.AddWithValue("$st", OfflineSaleEntry.PendingSync);
            cmd.ExecuteNonQuery();
        }
        _ = OfflinePendingSalesStore.LoadPendingForSync(); // чтение очереди отправляет строку в карантин

        var n = DatabaseService.Instance.ExportQuarantinedOfflineSales(_file);
        n.Should().BeGreaterThan(0);
        var doc = JsonNode.Parse(File.ReadAllText(_file))!;
        doc["rows"]!.AsArray().Should().Contain(r => r!["id"]!.GetValue<string>() == _id && r["json_data_raw"]!.GetValue<string>() == "{ битый чек 1250");
        OfflinePendingSalesStore.QuarantinedCount().Should().BeGreaterThan(0, "выгрузка ничего не удаляет");
    }
}

/// <summary>2026-12-24 (аудит №9, О-1): счётчик изменений плиток для фонового отбора каталога — растёт от остатка и избранного, не от лишних полей.</summary>
public sealed class Audit9CatalogStampTests
{
    [Fact]
    public void Stamp_ChangesWithQuantityAndFavorite()
    {
        var tile = new CatalogProductTileVm(Guid.NewGuid().ToString(), "Хлеб", "30.00 сом", false) { Unit = "шт", Quantity = 5 };
        var s0 = CatalogProductTileVm.FilterStateStamp;
        tile.Quantity = 0;
        CatalogProductTileVm.FilterStateStamp.Should().BeGreaterThan(s0);
        var s1 = CatalogProductTileVm.FilterStateStamp;
        tile.IsFavorite = !tile.IsFavorite;
        CatalogProductTileVm.FilterStateStamp.Should().BeGreaterThan(s1);
    }

    [Fact]
    public void BackgroundFilter_ChecksTheStampBeforePublishing()
    {
        var src = File.ReadAllText(Path.Combine(Audit9Paths.Solution(), "NurMarketKassa.ViewModels", "Main", "CatalogPanelViewModel.cs"));
        System.Text.RegularExpressions.Regex.Matches(src, @"stamp != CatalogProductTileVm\.FilterStateStamp").Count
            .Should().BeGreaterThanOrEqualTo(2, "оба фоновых отбора (поиск и пересчёт после продажи) отбрасывают результат, если плитки менялись");
    }
}

/// <summary>2026-12-24 (аудит №9, М-1, М-2, М-3, М-5, М-7): пакеты .content и .data одной версии не стирают друг друга; отзыв и планка каталога зашиты в программу.</summary>
public sealed class Audit9ModuleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-audit9-mod-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _k2 = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public Audit9ModuleTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _key.Dispose();
        _k2.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private IReadOnlyList<byte[]> Keys => [_key.ExportSubjectPublicKeyInfo()];

    private static Dictionary<string, string> Five(string ru) => new() { ["ru"] = ru, ["ky"] = ru + " ky", ["en"] = ru + " en", ["tr"] = ru + " tr", ["uz"] = ru + " uz" };

    private string Build(string packageId, string kind, string version = "1.0.0")
    {
        var files = new Dictionary<string, byte[]>
        {
            ["icon.svg"] = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M4,4 L20,4 L20,20 Z\"/></svg>"),
            ["data.json"] = Encoding.UTF8.GetBytes("{\"what\":\"" + packageId + "\"}"),
        };
        var manifest = new Dictionary<string, object?>
        {
            ["schema_version"] = 1, ["module"] = "meat_counter", ["package_id"] = packageId, ["version"] = version, ["kind"] = kind,
            ["engine_level"] = 1, ["platforms"] = new[] { "win", "linux", "android" }, ["min_app_version"] = "1.18.15", ["max_app_version"] = null,
            ["icon"] = "icon.svg", ["title"] = Five("Мясной отдел"), ["description"] = Five("Что делает модуль"),
            ["files"] = files.Select(f => new Dictionary<string, object> { ["path"] = f.Key, ["size"] = f.Value.LongLength, ["sha256"] = Convert.ToHexString(SHA256.HashData(f.Value)).ToLowerInvariant() }).ToList(),
        };
        var mBytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var sig = _key.SignData(ModuleSigningKeys.WithDomain(ModuleSigningKeys.ManifestDomain, mBytes), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var path = Path.Combine(_dir, $"pkg-{Guid.NewGuid():N}.zip");
        using (var fs = File.Create(path))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            void Add(string n, byte[] b)
            {
                using var s = zip.CreateEntry(n, CompressionLevel.Optimal).Open();
                s.Write(b);
            }
            Add("manifest.json", mBytes);
            Add("manifest.sig", Encoding.ASCII.GetBytes(Convert.ToBase64String(sig)));
            foreach (var (k, v) in files)
                Add(k, v);
        }
        return path;
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public void ContentAndData_SameVersion_DoNotEraseEachOther()
    {
        var store = new ModuleStore(Path.Combine(_dir, "Modules"), () => Keys, () => new Version(1, 18, 15));
        store.PackageDir("meat_counter", "meat_counter.content", "1.0.0").Should().NotBe(store.PackageDir("meat_counter", "meat_counter.data", "1.0.0"));
        store.PackageDir("meat_counter", "meat_counter.content", "1.0.0").Should().Be(Path.Combine(store.Root, "meat_counter", "1.0.0"), "уже установленные .content остаются на месте");

        var content = Build("meat_counter.content", "content");
        var data = Build("meat_counter.data", "data");
        store.InstallFromZip(content, Sha(content)).Status.Should().Be(ModuleInstallStatus.Installed);
        store.InstallFromZip(data, Sha(data)).Status.Should().Be(ModuleInstallStatus.Installed);

        File.ReadAllText(Path.Combine(store.ActiveDir(store.Find("meat_counter.content")!)!, "data.json")).Should().Contain("meat_counter.content", "второй пакет не стёр первый");
        File.ReadAllText(Path.Combine(store.ActiveDir(store.Find("meat_counter.data")!)!, "data.json")).Should().Contain("meat_counter.data");
    }

    [Fact]
    public void BareAndContent_SameVersion_SecondIsRefused_NotOverwritten()
    {
        var store = new ModuleStore(Path.Combine(_dir, "Modules"), () => Keys, () => new Version(1, 18, 15));
        var content = Build("meat_counter.content", "content");
        var bare = Build("meat_counter", "content");
        store.InstallFromZip(content, Sha(content)).Status.Should().Be(ModuleInstallStatus.Installed);
        store.InstallFromZip(bare, Sha(bare)).Status.Should().Be(ModuleInstallStatus.Rejected, "папка занята другим пакетом модуля");
        File.ReadAllText(Path.Combine(store.ActiveDir(store.Find("meat_counter.content")!)!, "data.json")).Should().Contain("meat_counter.content");
    }

    [Fact]
    public void Version_WithSpaces_GivesFolderWithoutSpaces()
    {
        // М-7 аудита: проверено — строки манифеста читаются уже обрезанными (ModuleManifest.Str → Trim), папка версии без пробела. Проверка закрепляет это.
        var spaced = Build("meat_counter.content", "content", " 1.0.0");
        var r = ModulePackageVerifier.VerifyFile(spaced, Keys);
        r.Ok.Should().BeTrue();
        r.Manifest!.Version.Should().Be("1.0.0");
    }

    [Fact]
    public void BuiltInRevocation_SurvivesDeletedTrustState()
    {
        var root = Path.Combine(_dir, "trust-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        var trust = ModuleKeyTrust.ForRoot(root);
        IReadOnlyList<byte[]> both = [_key.ExportSubjectPublicKeyInfo(), _k2.ExportSubjectPublicKeyInfo()];
        trust.RevokedBuiltIn = [ModuleSigningKeys.KeyId(_key.ExportSubjectPublicKeyInfo())];
        File.Exists(Path.Combine(root, "trust-state.json")).Should().BeFalse("файла состояния нет (удалён)");
        trust.Filter(both).Select(ModuleSigningKeys.KeyId).Should().BeEquivalentTo(new[] { ModuleSigningKeys.KeyId(_k2.ExportSubjectPublicKeyInfo()) }, "зашитый отзыв действует без trust-state.json");

        // подписанный список отзыва от отозванного зашитым списком ключа не принимается
        var payload = ModuleKeyTrust.EncodePayload(1, [ModuleSigningKeys.KeyId(_k2.ExportSubjectPublicKeyInfo())]);
        var sig = Convert.ToBase64String(_key.SignData(ModuleKeyTrust.RevocationSigningBytes(payload), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        var cat = JsonDocument.Parse(JsonSerializer.Serialize(new { packages = Array.Empty<object>(), key_revocation = new { payload, sig } })).RootElement.Clone();
        trust.TryAcceptRevocation(cat, both).Should().BeFalse();
    }

    [Fact]
    public void BuiltInCatalogSeq_IsTheFloor()
    {
        var root = Path.Combine(_dir, "trust-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        var trust = ModuleKeyTrust.ForRoot(root);
        trust.MinCatalogSeqBuiltIn = 10;
        JsonElement Cat(long seq) => JsonDocument.Parse(JsonSerializer.Serialize(new { seq, expires_at = DateTime.UtcNow.AddDays(5).ToString("o"), packages = Array.Empty<object>() })).RootElement.Clone();
        trust.AcceptFallbackCatalog(Cat(9), out var why).Should().BeFalse("каталог старше зашитой планки — даже без trust-state.json");
        why.Should().Contain("10");
        trust.AcceptFallbackCatalog(Cat(10), out _).Should().BeTrue();
        ModuleKeyTrust.BuiltInMinCatalogSeq.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void LegacyManifest_HasSunsetDate()
    {
        // Напоминание: после даты выключения приём старой подписи манифеста должен быть выключен (переподписать образец и поставить false).
        if (DateTime.UtcNow > ModuleSigningKeys.LegacyManifestSunsetUtc)
            ModuleSigningKeys.AcceptLegacyManifest.Should().BeFalse("срок приёма старых подписей манифеста вышел — переподпишите пакеты и выключите AcceptLegacyManifest");
        ModuleSigningKeys.LegacyManifestSunsetUtc.Should().BeAfter(new DateTime(2026, 12, 24));
    }

    [Fact]
    public void FallbackSigUrl_KeepsQuery()
    {
        var src = File.ReadAllText(Path.Combine(Audit9Paths.Solution(), "NurMarketKassa.Infrastructure", "Services", "Modules", "Packages", "ModulePackages.cs"));
        src.Should().NotContain("new Uri(uri + \".sig\")", "«.sig» дописывается к пути через UriBuilder, а не в конец адреса с ?query");
        var uri = new Uri("https://example.org/m/catalog.json?v=3");
        new UriBuilder(uri) { Path = uri.AbsolutePath + ".sig" }.Uri.ToString().Should().Be("https://example.org/m/catalog.json.sig?v=3");
    }
}
