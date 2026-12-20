using FluentAssertions;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Helpers;

namespace NurMarketKassa.Tests.Catalog;

/// <summary>2026-12-20 (жалоба клиента «сгенерированные штрихкоды повторяют коды других товаров»): сгенерированный код не совпадает ни с кодом товара в базе кассы (в любой записи:
/// EAN-13 / GTIN-14 / UPC-A, доп. штрихкод), ни с кодом, который сервер назвал занятым при проверке, ни с кодом, выданным недавно; не весовой (20–29) и не «0…»; пространство кодов — ~8·10^11.
/// Запускать только tools/qa/test-safe.ps1.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class BarcodeUniquenessTests : IDisposable
{
    private readonly LocalProductRepository _repo = LocalProductRepository.Instance;
    private readonly List<CatalogProductTileVm> _savedCatalog = CatalogCacheService.Products.ToList();

    public BarcodeUniquenessTests()
    {
        _repo.EnsureSchema();
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
        BarcodeGenerator.ResetServerBusyForTests();
    }

    public void Dispose()
    {
        ServerBarcodes.NextOverride = null;
        BarcodeGenerator.ServerLookupOverride = null;
        BarcodeGenerator.ResetServerBusyForTests();
        UserPreferences.Instance.NoFactoryBarcodeIdsJson = null;
        NoFactoryBarcodes.ResetForTests();
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_savedCatalog);
    }

    private static void AssertGood(string code)
    {
        code.Should().MatchRegex("^[1-9][0-9]{12}$");
        code[0].Should().NotBe('2');
        code.Should().NotStartWith("470");
        BarcodeGenerator.HasValidCheckDigit(code).Should().BeTrue(code);
        WeightBarcodeParser.TryParse(code, out _).Should().BeFalse("код не должен читаться как этикетка весов: " + code);
    }

    [Fact]
    public void Local_codes_are_unique_valid_and_never_scale_labels()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 5000; i++)
        {
            var code = BarcodeGenerator.GenerateForCatalog(seen);
            AssertGood(code);
            seen.Add(code).Should().BeTrue("повторов нет");
        }
    }

    [Fact]
    public void Code_is_unsafe_when_any_form_of_it_is_in_the_kassa_base_or_it_is_a_scale_label()
    {
        const string ean = "4600682000136";
        var asGtin = CatalogTestHelper.CreateTile("g14", "Как GTIN-14", "0" + ean, 50);
        var withAlt = CatalogTestHelper.CreateTile("alt", "С доп. кодом", "8683130029459", 60);
        withAlt.AlternateBarcodeVariants = new List<AlternateBarcodeVariant> { new() { Barcode = "7640171220010", Name = "доп.", Quantity = 1 } };
        _repo.SyncReplaceAllWithDiff([asGtin, withAlt]);
        CatalogCacheService.Products.AddRange([asGtin, withAlt]);

        BarcodeGenerator.IsUnsafeLocally(ean, null).Should().BeTrue("в базе тот же код записью GTIN-14");
        BarcodeGenerator.IsUnsafeLocally("8683130029459", null).Should().BeTrue("основной штрихкод");
        BarcodeGenerator.IsUnsafeLocally("9999999999994", new HashSet<string> { "9999999999994" }).Should().BeTrue("введён в открытом окне");
        BarcodeGenerator.IsUnsafeLocally("2000000000015", null).Should().BeTrue("весовой префикс");
        BarcodeGenerator.IsUnsafeLocally("0036000291452", null).Should().BeTrue("ведущий ноль");
        BarcodeGenerator.IsUnsafeLocally("4006381333931", null).Should().BeFalse("свободный код");
    }

    [Fact]
    public async Task Server_codes_that_the_server_lookup_calls_busy_are_never_given_out()
    {
        var busyOnServer = new HashSet<string> { "4600682000136", "8683130029459", "4006381333931" };
        ServerBarcodes.NextOverride = (n, _) => Task.FromResult<IReadOnlyList<string>?>(
            new[] { "4600682000136", "8683130029459", "4006381333931", "5449000000996", "7622210449283" }.Take(n).ToList());
        BarcodeGenerator.ServerLookupOverride = (code, _) => Task.FromResult<bool?>(busyOnServer.Contains(code));

        var codes = await BarcodeGenerator.GenerateManyForCatalogAsync(5);

        codes.Should().HaveCount(5).And.OnlyHaveUniqueItems();
        codes.Should().NotContain(busyOnServer, "сервер сказал, что эти коды у товаров (архивных/другого филиала)");
        codes.Should().Contain(["5449000000996", "7622210449283"], "свободные коды сервера берутся");
    }

    [Fact]
    public async Task Same_unreserved_server_code_is_not_given_to_two_callers()
    {
        // сервер не резервирует код: пока товар не сохранён, он отдаёт один и тот же
        ServerBarcodes.NextOverride = (n, _) => Task.FromResult<IReadOnlyList<string>?>(Enumerable.Repeat("5449000000996", n).ToList());
        BarcodeGenerator.ServerLookupOverride = (_, _) => Task.FromResult<bool?>(false);

        var first = await BarcodeGenerator.GenerateForCatalogAsync();
        var second = await BarcodeGenerator.GenerateForCatalogAsync();

        first.Should().Be("5449000000996");
        second.Should().NotBe(first, "второе окно/строка получает другой код, а не тот же ещё не сохранённый");
        AssertGood(second);
    }

    [Fact]
    public async Task Own_random_code_is_checked_against_the_server_too()
    {
        ServerBarcodes.NextOverride = (_, _) => Task.FromResult<IReadOnlyList<string>?>(null); // сервер кодов не выдаёт — свой генератор
        var asked = new List<string>();
        BarcodeGenerator.ServerLookupOverride = (code, _) =>
        {
            asked.Add(code);
            return Task.FromResult<bool?>(asked.Count <= 2); // первые два кода на сервере заняты
        };

        var code = await BarcodeGenerator.GenerateForCatalogAsync();

        asked.Should().HaveCount(3);
        code.Should().Be(asked[2]);
        asked.Distinct().Should().HaveCount(3);
        AssertGood(code);
    }

    [Fact]
    public async Task Many_codes_are_unique_and_do_not_touch_existing_ones()
    {
        var existing = Enumerable.Range(0, 200).Select(i => CatalogTestHelper.CreateTile("e" + i, "Товар " + i, (4600000000000L + i * 17).ToString(), 10)).ToList();
        CatalogCacheService.Products.AddRange(existing);
        ServerBarcodes.NextOverride = (_, _) => Task.FromResult<IReadOnlyList<string>?>(null);
        BarcodeGenerator.ServerLookupOverride = (_, _) => Task.FromResult<bool?>(false);

        var codes = await BarcodeGenerator.GenerateManyForCatalogAsync(300);

        codes.Should().HaveCount(300).And.OnlyHaveUniqueItems();
        codes.Should().NotContain(existing.Select(p => p.Barcode!));
        foreach (var c in codes)
            AssertGood(c);
    }
}

/// <summary>Массовая генерация («Штрихкоды и ценники»): тот же запрет повторов, что у одиночной (проверка сервера, весовые префиксы, коды, уже выданные сервером).</summary>
[Collection("Wave5Database")]
public sealed class BulkBarcodeUniquenessTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();
    private readonly Dictionary<string, string> _server = new();

    public BulkBarcodeUniquenessTests()
    {
        CatalogCacheService.Products.Clear();
        BarcodeGenerator.ResetServerBusyForTests();
        BulkBarcodeGenerator.ReadBarcodeOverride = (id, _) => Task.FromResult<string?>(_server.GetValueOrDefault(id) ?? "");
        BulkBarcodeGenerator.SaveOverride = (id, code, _) =>
        {
            _server[id] = code;
            return Task.FromResult<string?>(null);
        };
        BulkBarcodeGenerator.RefreshOverride = _ => Task.CompletedTask;
        BulkBarcodeGenerator.DelayOverride = (_, _) => Task.CompletedTask;
    }

    public void Dispose()
    {
        BulkBarcodeGenerator.ReadBarcodeOverride = null;
        BulkBarcodeGenerator.SaveOverride = null;
        BulkBarcodeGenerator.RefreshOverride = null;
        BulkBarcodeGenerator.DelayOverride = null;
        ServerBarcodes.NextOverride = null;
        BarcodeGenerator.ServerLookupOverride = null;
        BarcodeGenerator.ResetServerBusyForTests();
        UserPreferences.Instance.NoFactoryBarcodeIdsJson = null;
        NoFactoryBarcodes.ResetForTests();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
    }

    [Fact]
    public async Task Bulk_run_skips_codes_busy_on_server_weight_labels_and_repeats()
    {
        var items = Enumerable.Range(0, 12).Select(i => new CatalogProductTileVm("n" + i, "Товар " + i, "10.00 сом", false) { Unit = "шт" }).ToList();
        CatalogCacheService.Products.AddRange(items);
        var busyOnServer = new HashSet<string> { "4600682000136", "8683130029459" };
        // сервер выдаёт: занятые на сервере, весовую этикетку, повтор и свободные
        var offered = new[] { "4600682000136", "2000000000015", "8683130029459", "5449000000996", "5449000000996", "7622210449283", "4006381333931" };
        ServerBarcodes.NextOverride = (n, _) => Task.FromResult<IReadOnlyList<string>?>(offered.Take(n).ToList());
        BarcodeGenerator.ServerLookupOverride = (code, _) => Task.FromResult<bool?>(busyOnServer.Contains(code));

        var result = await BulkBarcodeGenerator.RunAsync(items, null, "тест", CancellationToken.None);

        result.Failed.Should().BeEmpty();
        var codes = result.Created.Select(c => c.Code).ToList();
        codes.Should().HaveCount(12).And.OnlyHaveUniqueItems();
        codes.Should().NotContain(busyOnServer).And.NotContain("2000000000015");
        codes.Should().OnlyContain(c => c.Length == 13 && BarcodeGenerator.HasValidCheckDigit(c) && c[0] != '0' && c[0] != '2' && !c.StartsWith("470"));
        codes.Should().Contain(["5449000000996", "7622210449283", "4006381333931"]);
    }
}
