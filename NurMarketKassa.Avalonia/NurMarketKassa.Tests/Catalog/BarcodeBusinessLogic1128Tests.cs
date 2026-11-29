using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Helpers;
using NurMarketKassa.Tests.Infrastructure;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace NurMarketKassa.Tests.Catalog;

/// <summary>2026-11-28 (аудит бизнес-логики штрихкодов, исполнитель №3): контрольная цифра GTIN на известных кодах, внутренний генератор, «занятые на сервере» коды (409),
/// поиск кассы по записям кода (пробелы, GTIN-14 ↔ EAN-13, UPC-A на сервере), обычный код на «2…» не в базе кассы, и декодирование напечатанных штрихкодов всех видов (ZXing).
/// Запускать только tools/qa/test-safe.ps1.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class BarcodeBusinessLogic1128Tests : IDisposable
{
    private readonly LocalProductRepository _repo = LocalProductRepository.Instance;
    private readonly List<CatalogProductTileVm> _savedCatalog = CatalogCacheService.Products.ToList();
    private readonly IReadOnlyList<WeightBarcodeCustomLayout> _savedLayouts = WeightBarcodeParser.CustomLayouts;
    private readonly IReadOnlySet<string> _savedAmount = WeightBarcodeParser.AmountPrefixes;
    private readonly IReadOnlySet<string> _savedWeight = WeightBarcodeParser.WeightPrefixes;
    private readonly string _savedMode = WeightBarcodeParser.Mode;
    private readonly string _savedLayout = WeightBarcodeParser.Layout;

    public BarcodeBusinessLogic1128Tests()
    {
        _repo.EnsureSchema();
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
        BarcodeGenerator.ResetServerBusyForTests();
        WeightBarcodeParser.CustomLayouts = Array.Empty<WeightBarcodeCustomLayout>();
        WeightBarcodeParser.AmountPrefixes = new HashSet<string>();
        WeightBarcodeParser.WeightPrefixes = new HashSet<string>();
        WeightBarcodeParser.Mode = "auto";
        WeightBarcodeParser.Layout = "plu";
    }

    public void Dispose()
    {
        ServerBarcodes.NextOverride = null;
        BarcodeGenerator.ResetServerBusyForTests();
        WeightBarcodeParser.CustomLayouts = _savedLayouts;
        WeightBarcodeParser.AmountPrefixes = _savedAmount;
        WeightBarcodeParser.WeightPrefixes = _savedWeight;
        WeightBarcodeParser.Mode = _savedMode;
        WeightBarcodeParser.Layout = _savedLayout;
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_savedCatalog);
    }

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    // ---------------------------------------------------------------- контрольная цифра и генератор

    [Theory]
    [InlineData("4600682000136", true)]  // EAN-13
    [InlineData("8683130029459", true)]  // EAN-13 с фото ценника 28.11
    [InlineData("4006381333931", true)]  // EAN-13 (пример из стандарта)
    [InlineData("036000291452", true)]   // UPC-A
    [InlineData("96385074", true)]       // EAN-8
    [InlineData("04600682000136", true)] // GTIN-14
    [InlineData("8683130029458", false)]
    [InlineData("036000291453", false)]
    [InlineData("96385075", false)]
    [InlineData("46006820001A0", false)]
    [InlineData("", false)]
    public void Gtin_check_digit_matches_known_codes(string code, bool valid)
    {
        BarcodeGenerator.HasValidGtinCheckDigit(code).Should().Be(valid, code);
        if (code.Length == 13)
            BarcodeGenerator.HasValidCheckDigit(code).Should().Be(valid, "EAN-13 тем же весом 1/3");
    }

    [Fact]
    public void Local_generator_gives_unique_valid_ean13_not_starting_with_0_2_or_470()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 20000; i++)
        {
            var code = BarcodeGenerator.Generate(seen, note: false);
            code.Should().HaveLength(13).And.MatchRegex("^[0-9]{13}$");
            code[0].Should().NotBe('0').And.NotBe('2');
            code.Should().NotStartWith("470");
            BarcodeGenerator.HasValidGtinCheckDigit(code).Should().BeTrue(code);
            WeightBarcodeParser.TryParse(code, out _).Should().BeFalse("внутренний код не должен разбираться как этикетка весов");
            seen.Add(code).Should().BeTrue("повторов нет");
        }
    }

    [Theory]
    [InlineData("4600682000136", true)]
    [InlineData("96385074", true)]
    [InlineData("1000000001", true)]
    [InlineData("2000000000015", false)] // весовой префикс
    [InlineData("0036000291452", false)] // ведущий ноль
    [InlineData("123456789012345", false)] // длиннее 14
    public void Server_code_usability_rules_are_unchanged(string code, bool usable) =>
        ServerBarcodes.LooksUsable(code).Should().Be(usable, code);

    [Fact]
    public async Task Code_rejected_by_the_server_as_duplicate_is_never_offered_again()
    {
        const string busy = "4600682000136";
        // сервер упорно выдаёт один и тот же код (не резервирует), а при сохранении отвечает 409 barcode_duplicate
        ServerBarcodes.NextOverride = (n, _) => Task.FromResult<IReadOnlyList<string>?>(Enumerable.Repeat(busy, n).ToList());
        (await BarcodeGenerator.GenerateForCatalogAsync()).Should().Be(busy, "пока сервер не сказал «занят», код сервера берётся");

        var owner = ServerBarcodeErrors.TryDuplicate(J("{\"code\":\"barcode_duplicate\",\"data\":{\"product_id\":\"arch-1\",\"name\":\"Архивный товар\",\"barcode\":\"" + busy + "\"}}"));
        owner.Should().NotBeNull();
        BarcodeGenerator.ServerBusyCodes.Should().Contain(busy);

        for (var i = 0; i < 5; i++)
        {
            var next = await BarcodeGenerator.GenerateForCatalogAsync();
            next.Should().NotBe(busy, "после 409 тот же код не предлагается — иначе «Сгенерировать» крутится на занятом коде");
            BarcodeGenerator.HasValidGtinCheckDigit(next).Should().BeTrue();
        }
        BarcodeGenerator.GenerateForCatalog().Should().NotBe(busy);
    }

    // ---------------------------------------------------------------- поиск кассы по записям кода

    [Fact]
    public void Kassa_exact_lookup_finds_gtin14_and_ean13_forms_and_codes_with_spaces()
    {
        var ean = "4600682000136";
        var asGtin = CatalogTestHelper.CreateTile("g14", "Товар как GTIN-14", "0" + ean, 50);
        var plain = CatalogTestHelper.CreateTile("e13", "Товар EAN-13", "8683130029459", 60);
        _repo.SyncReplaceAllWithDiff([asGtin, plain]);
        CatalogCacheService.Products.AddRange([asGtin, plain]);

        ProductCodeLookup.FindExact(ean)!.Id.Should().Be("g14", "EAN-13 со сканера находит товар, записанный как GTIN-14");
        ProductCodeLookup.FindExact("08683130029459")!.Id.Should().Be("e13", "GTIN-14 с коробки находит товар с EAN-13");
        ProductCodeLookup.FindExact("8683 1300 29459")!.Id.Should().Be("e13", "пробелы внутри цифр (набрано руками/вставлено из накладной)");
        ProductCodeLookup.FindExact("8683130029459\u001D")!.Id.Should().Be("e13", "управляющий символ сканера в конце");
        ProductCodeLookup.FindExact("008683130029459").Should().BeNull("два нуля — уже не та запись");
        ProductCodeLookup.FindExact("8683130029458").Should().BeNull("сосед по контрольной цифре не находит");
    }

    private static async Task<(FakeNurCrmServer Server, ICatalogApiService? Previous)> StartAsync()
    {
        var server = new FakeNurCrmServer();
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        var client = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await client.LoginAsync("cashier@test.kg", "12345678");
        var previous = PosApp.CatalogApi;
        PosApp.CatalogApi = new CatalogApiService(client);
        return (server, previous);
    }

    private static void StubProduct(FakeNurCrmServer server, string id, string name, string barcode, string unit = "шт")
    {
        var card = "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"price\":\"100\",\"barcode\":\"" + barcode + "\",\"unit\":\"" + unit + "\",\"kind\":\"product\",\"quantity\":5}";
        server.Json("GET", "/api/main/products/list/", 200, "{\"count\":1,\"next\":null,\"previous\":null,\"results\":[" + card + "]}");
        server.Json("GET", $"/api/main/products/{id}/", 200, card);
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int ms = 6000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            if (condition())
                return true;
            await Task.Delay(30);
        }
        return condition();
    }

    [Fact]
    public async Task Regular_code_starting_with_2_not_in_the_kassa_db_is_found_on_the_server_not_reported_as_unknown_plu()
    {
        // внутренний код 1С «2000000012346» с верной контрольной цифрой: товар заведён на сайте минуту назад, в базе кассы его ещё нет
        var code = "200000001234" + CheckDigit13("200000001234");
        WeightBarcodeParser.TryParse(code, out _).Should().BeTrue("код формально похож на этикетку весов (префикс 20)");
        var offers = new List<string>();
        var (server, previous) = await StartAsync();
        using (server)
        {
            StubProduct(server, "c1", "Шампунь 400мл", code);
            try
            {
                using var h = new BasketVmHarness(c => { offers.Add(c); return Task.CompletedTask; });
                h.Vm.EnqueueBarcode(code);
                (await WaitAsync(() => h.Cart.Items.Count > 0 || h.Prompts.Errors.Count > 0)).Should().BeTrue();
                h.Prompts.Errors.Should().BeEmpty("раньше: «Весовой товар с PLU 00000 не найден»");
                h.Cart.Items.Should().ContainSingle("товар с сервера добавлен в чек");
                offers.Should().BeEmpty();
            }
            finally
            {
                PosApp.CatalogApi = previous!;
            }
        }
    }

    [Fact]
    public async Task Configured_scale_prefix_still_reports_unknown_plu_without_asking_the_server()
    {
        var code = "210012301250" + CheckDigit13("210012301250");
        WeightBarcodeParser.WeightPrefixes = new HashSet<string> { "21" };
        using var h = new BasketVmHarness();
        h.Vm.EnqueueBarcode(code);
        (await WaitAsync(() => h.Prompts.Errors.Count > 0)).Should().BeTrue();
        h.Prompts.Errors.Should().ContainSingle().Which.Should().Contain("PLU");
        h.Cart.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Upc_a_scan_finds_the_server_product_stored_as_ean13_with_a_leading_zero_instead_of_offering_a_duplicate()
    {
        var offers = new List<string>();
        var (server, previous) = await StartAsync();
        using (server)
        {
            StubProduct(server, "u1", "Колa 0,33", "0036000291452");
            try
            {
                using var h = new BasketVmHarness(c => { offers.Add(c); return Task.CompletedTask; });
                h.Vm.EnqueueBarcode("036000291452");
                (await WaitAsync(() => h.Cart.Items.Count > 0 || offers.Count > 0)).Should().BeTrue();
                offers.Should().BeEmpty("тот же товар на сервере — «Добавить товар» (дубль) не предлагается");
                h.Cart.Items.Should().ContainSingle();
            }
            finally
            {
                PosApp.CatalogApi = previous!;
            }
        }
    }

    [Fact]
    public async Task Unknown_code_typed_with_spaces_offers_the_new_product_with_a_clean_code()
    {
        var offers = new List<string>();
        var (server, previous) = await StartAsync();
        using (server)
        {
            server.Json("GET", "/api/main/products/list/", 200, "{\"count\":0,\"next\":null,\"previous\":null,\"results\":[]}");
            try
            {
                using var h = new BasketVmHarness(c => { offers.Add(c); return Task.CompletedTask; });
                h.Vm.EnqueueBarcode("4600 6820 00136");
                (await WaitAsync(() => offers.Count > 0)).Should().BeTrue();
                offers.Should().ContainSingle().Which.Should().Be("4600682000136", "новый товар не получает штрихкод с пробелами");
            }
            finally
            {
                PosApp.CatalogApi = previous!;
            }
        }
    }

    private static string CheckDigit13(string first12)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
            sum += (first12[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return ((10 - sum % 10) % 10).ToString();
    }

    // ---------------------------------------------------------------- напечатанный штрихкод читается (ZXing)

    public static IEnumerable<object[]> PrintedCodes() =>
    [
        ["4600682000136", LabelBarcodeFormat.Auto, BarcodeFormat.EAN_13],
        ["8683130029459", LabelBarcodeFormat.Auto, BarcodeFormat.EAN_13],
        ["036000291452", LabelBarcodeFormat.Auto, BarcodeFormat.UPC_A],
        ["96385074", LabelBarcodeFormat.Auto, BarcodeFormat.EAN_8],
        ["4600682000131", LabelBarcodeFormat.Auto, BarcodeFormat.CODE_128],  // неверная контрольная — Code 128, читается ровно как у товара
        ["0036000291452", LabelBarcodeFormat.Auto, BarcodeFormat.CODE_128],  // EAN-13 с ведущим нулём — Code 128 (иначе сканер даст 12 цифр)
        ["04600682000136", LabelBarcodeFormat.Auto, BarcodeFormat.CODE_128], // GTIN-14
        ["ABC-12345", LabelBarcodeFormat.Auto, BarcodeFormat.CODE_128],
        ["1234", LabelBarcodeFormat.Auto, BarcodeFormat.CODE_128],
        ["4600682000136", LabelBarcodeFormat.Code128, BarcodeFormat.CODE_128],
        ["96385074", LabelBarcodeFormat.Ean13, BarcodeFormat.CODE_128],     // «EAN-13» в шаблоне, а код EAN-8 — Code 128 с предупреждением
        ["4600682000136", LabelBarcodeFormat.QrCode, BarcodeFormat.QR_CODE],
        ["https://nurcrm.kg/p/1", LabelBarcodeFormat.QrCode, BarcodeFormat.QR_CODE],
    ];

    [Theory]
    [MemberData(nameof(PrintedCodes))]
    public void Printed_label_barcode_decodes_to_exactly_the_product_code(string code, LabelBarcodeFormat requested, BarcodeFormat expected)
    {
        foreach (var (w, h, bw) in new[] { (40.0, 30.0, 36.0), (58.0, 40.0, 54.0) })
        {
            var t = LabelTemplate.CreateDefault();
            t.WidthMm = w;
            t.HeightMm = h;
            t.Barcode = new LabelElementLayout { XMm = 2, YMm = 1, WidthMm = bw, HeightMm = 16 };
            t.BarcodeFormat = requested;
            var scene = BarcodeLabelService.BuildLabelScene("Товар", code, "100 сом", t);
            using var bmp = LabelSceneSkia.Render(scene);
            SavePng(bmp, $"{expected}-{requested}-{Safe(code)}-{w:0}x{h:0}.png");

            var result = Decode(bmp, expected);
            result.Should().NotBeNull($"{code} ({requested}) на этикетке {w}×{h} мм должен читаться сканером");
            result!.BarcodeFormat.Should().Be(expected, code);
            result.Text.Should().Be(code, "сканер должен отдать ровно код товара (поиск — точное совпадение)");

            if (requested != LabelBarcodeFormat.QrCode)
            {
                // цифры под штрихкодом — ровно то, что закодировано
                scene.Items.OfType<LabelSceneText>().Should().Contain(x => x.Family == "Consolas" && x.Text == code, "подпись под кодом = закодированный код");
            }
        }
    }

    [Fact]
    public void Generated_internal_codes_print_as_ean13_and_decode()
    {
        for (var i = 0; i < 20; i++)
        {
            var code = BarcodeGenerator.Generate(note: false);
            var t = LabelTemplate.CreateDefault();
            using var bmp = LabelSceneSkia.Render(BarcodeLabelService.BuildLabelScene("Товар", code, "100 сом", t));
            var result = Decode(bmp, BarcodeFormat.EAN_13);
            result.Should().NotBeNull(code);
            result!.Text.Should().Be(code);
        }
    }

    private static ZXing.Result? Decode(SKBitmap bmp, BarcodeFormat format)
    {
        var gray = new byte[bmp.Width * bmp.Height];
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
                gray[y * bmp.Width + x] = (byte)Math.Clamp(SkiaRaster.Luminance(bmp.GetPixel(x, y)), 0, 255);
        var source = new RGBLuminanceSource(gray, bmp.Width, bmp.Height, RGBLuminanceSource.BitmapFormat.Gray8);
        var hints = new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { format },
            [DecodeHintType.TRY_HARDER] = true,
        };
        if (format == BarcodeFormat.QR_CODE)
            hints[DecodeHintType.CHARACTER_SET] = "UTF-8";
        try
        {
            return new MultiFormatReader().decode(new BinaryBitmap(new HybridBinarizer(source)), hints);
        }
        catch (ReaderException)
        {
            return null;
        }
    }

    private static string Safe(string s) => new(s.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    /// <summary>PNG этикеток для отчёта — только если задана папка NURMARKET_BARCODE_PNG_DIR (обычный прогон ничего не пишет).</summary>
    private static void SavePng(SKBitmap bmp, string name)
    {
        var dir = Environment.GetEnvironmentVariable("NURMARKET_BARCODE_PNG_DIR");
        if (string.IsNullOrWhiteSpace(dir))
            return;
        try
        {
            Directory.CreateDirectory(dir);
            using var image = SKImage.FromBitmap(bmp);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(dir, name), data.ToArray());
        }
        catch (IOException)
        {
        }
    }
}
