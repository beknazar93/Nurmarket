using System.Text;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Catalog;
using NurMarketKassa.Tests.Helpers;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Scales;

/// <summary>2026-12-20 (жалоба клиента на весы Rongta и фото с кассы 1.18.12: «PLU 26 раньше был у товара «Бука щея 2», а теперь у «Колбасса сосиска»»):
/// номер PLU, однажды выданный товару, не уходит другому, пока его явно не освободили; окно «старая этикетка» называет оба товара и по умолчанию ничего не добавляет;
/// отправка на весы говорит «отправлено N из M» и почему не ушли остальные. Тесты без сети. Запускать только tools/qa/test-safe.ps1.</summary>
[Collection(nameof(CatalogMemoryIndexTests))]
public sealed class ScalePluStabilityTests : IDisposable
{
    private const string ApiBase = "https://app.nurcrm.kg/";
    private readonly LocalProductRepository _repo = LocalProductRepository.Instance;
    private readonly List<CatalogProductTileVm> _savedCatalog = CatalogCacheService.Products.ToList();
    private readonly string _savedLayout = WeightBarcodeParser.Layout;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-plustab-" + Guid.NewGuid().ToString("N")[..8]);
    private DateTime _now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    public ScalePluStabilityTests()
    {
        Directory.CreateDirectory(_dir);
        ScalePluHistory.DirOverride = _dir;
        ScalePluHistory.NowUtcOverride = () => _now;
        ScalePluHistory.ResetForTests();
        WeightBarcodeParser.Layout = "plu";
        _repo.EnsureSchema();
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
    }

    public void Dispose()
    {
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_savedCatalog);
        WeightBarcodeParser.Layout = _savedLayout;
        ScalePluHistory.DirOverride = null;
        ScalePluHistory.NowUtcOverride = null;
        ScalePluHistory.ResetForTests();
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ------------------------------------------------------------------ стабильность номеров

    [Fact]
    public void New_product_does_not_get_the_number_of_a_product_that_left_the_catalog()
    {
        // «Бука» держал 26 и пропал из каталога (архив) — раньше 26 считался свободным и уходил новому товару.
        var pinned = new Dictionary<string, int> { ["buka"] = 26, ["a"] = 1, ["b"] = 2 };
        var live = new HashSet<string> { "a", "b", "kolbasa" };

        var fresh = ScalePluPlanner.AssignMissing(pinned, ["kolbasa"], start: 26, max: 4000, isLive: live.Contains);

        fresh["kolbasa"].Should().Be(27, "номер ушедшего товара ещё на весах и на этикетках — его никому не отдаём");
    }

    [Fact]
    public void Recently_retired_and_on_scale_numbers_are_avoided_and_own_number_is_kept()
    {
        var pinned = new Dictionary<string, int> { ["a"] = 1 };
        var avoid = new[] { 2, 3 };                                // 2 — недавно у другого товара, 3 — ячейка весов с чужим товаром
        var onScale = new Dictionary<string, int> { ["c"] = 40 };  // «c» уже записан на весы под 40

        var fresh = ScalePluPlanner.AssignMissing(pinned, ["b", "c"], start: 1, max: 4000, avoid: avoid, preferred: onScale);

        fresh["b"].Should().Be(4);
        fresh["c"].Should().Be(40, "товар, уже записанный на весы, сохраняет свой номер, а не получает наименьший свободный");
    }

    [Fact]
    public void Pinned_numbers_never_move_when_order_or_selection_changes()
    {
        var pinned = new Dictionary<string, int> { ["x"] = 5, ["y"] = 6 };

        ScalePluPlanner.AssignMissing(pinned, ["y", "x", "z"], start: 1, max: 4000).Should().Equal(new Dictionary<string, int> { ["z"] = 1 });
        ScalePluPlanner.AssignMissing(pinned, ["z", "y"], start: 1, max: 4000).Should().Equal(new Dictionary<string, int> { ["z"] = 1 });
    }

    [Fact]
    public void NextFree_skips_used_and_avoided_and_reports_a_full_table()
    {
        ScalePluPlanner.NextFree(1, 10, new HashSet<int> { 1, 2 }, new HashSet<int> { 3 }).Should().Be(4);
        ScalePluPlanner.NextFree(1, 3, new HashSet<int> { 1, 2 }, new HashSet<int> { 3 }).Should().BeNull("таблица весов заполнена — не отдаём чужой номер");
    }

    [Fact]
    public void Full_scale_table_leaves_the_rest_without_number_instead_of_reusing()
    {
        var pinned = Enumerable.Range(1, 4000).ToDictionary(i => "p" + i, i => i);

        ScalePluPlanner.AssignMissing(pinned, ["new"], start: 1, max: DahuaTmProtocol.MaxPluNumber).Should().BeEmpty();
    }

    [Fact]
    public void Retired_PLU_is_remembered_for_a_month()
    {
        ScalePluHistory.NoteChange("buka", "Бука щея 2", 26, 4);

        ScalePluHistory.RecentlyRetiredPlus().Should().Contain(26);
        _now = _now.AddDays(31);
        ScalePluHistory.RecentlyRetiredPlus().Should().NotContain(26, "через месяц этикетки обновлены — номер можно выдавать");
    }

    // ------------------------------------------------------------------ окно «старая этикетка»

    private static string Card(string id, string name, int? plu) =>
        "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"price\":\"120.00\",\"quantity\":\"5\",\"unit\":\"кг\",\"is_weight\":true,\"plu\":"
        + (plu is null ? "null" : plu.ToString()) + ",\"barcode\":\"\",\"article\":\"\",\"code\":\"\",\"updated_at\":\"2026-12-20T09:00:00Z\"}";

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static CatalogFeedPage Page(params string[] cards) => new()
    {
        Status = CatalogFeedStatus.Ok,
        Items = cards.Select(J).ToList(),
        NextCursor = "c-1",
    };

    private void Seed(string json) => _repo.SyncReplaceAllWithDiff([ProductCatalogMapper.TryTile(J(json), ApiBase)!], deleteMissing: false);

    /// <summary>Как на фото клиента: «Бука щея 2» был PLU 26, теперь PLU 4; PLU 26 у «Колбасса сосиска».</summary>
    private void ArrangeBukaMovedKolbasaTook26()
    {
        Seed(Card("buka", "Бука щея 2", 26));
        Seed(Card("kolb", "Колбасса сосиска", 50));
        CatalogFeedSync.Apply(Page(Card("buka", "Бука щея 2", 4)), ApiBase, allowStock: true);
        CatalogFeedSync.Apply(Page(Card("kolb", "Колбасса сосиска", 26)), ApiBase, allowStock: true);
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_repo.LoadAllTiles());
    }

    [Fact]
    public void Stale_label_message_names_both_products_without_ambiguous_him()
    {
        ArrangeBukaMovedKolbasaTook26();

        var problem = ScalePluHistory.CheckLabel("26", LocalCartService.FindByEmbeddedCode("26"))!;

        problem.Kind.Should().Be(ScalePluHistory.LabelProblemKind.TakenByOther);
        problem.OldProductId.Should().Be("buka");
        problem.OldName.Should().Be("Бука щея 2");
        problem.FoundName.Should().Be("Колбасса сосиска");
        problem.Message.Should().Contain("PLU 26").And.Contain("«Колбасса сосиска»").And.Contain("у «Бука щея 2» — PLU 4").And.Contain("Какой товар добавить?");
        problem.Message.Should().NotContain("у него", "было непонятно, о каком товаре речь");
    }

    [Fact]
    public void Add_button_text_names_the_product_and_shortens_long_names()
    {
        ScalePluHistory.AddButtonText("Бука щея 2").Should().Be("Добавить «Бука щея 2»");
        var longName = ScalePluHistory.AddButtonText(new string('я', 60));
        longName.Length.Should().BeLessThan(45, "три кнопки в одном ряду не должны налезать");
        longName.Should().EndWith("…»");
    }

    /// <summary>Весовая этикетка «20 00026 01500»: код 26, вес 1,5 кг.</summary>
    private static string Label26()
    {
        const string twelve = "200002601500";
        var sum = 0;
        for (var i = 0; i < 12; i++)
            sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return twelve + ((10 - sum % 10) % 10);
    }

    [Fact]
    public async Task Cashier_choosing_the_first_button_adds_the_previous_product_not_the_new_holder()
    {
        ArrangeBukaMovedKolbasaTook26();
        var prompts = new FakePrompts { Answer = true }; // первая кнопка окна — «Добавить «Бука щея 2»» (этикетку печатали весы со старым списком)
        var added = new List<(string Id, double Kg)>();
        using var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        using var vm = new BasketPanelViewModel(cart, prompts, new FakeCheckout(), new FakeDeferred(), new FakeDisplay(), new FakeWindows(), new FakeDialogs(), new InlineDispatcher(),
            addWeighedProductWithKnownWeight: (p, kg) =>
            {
                added.Add((p.Id, kg));
                return Task.CompletedTask;
            });

        vm.EnqueueBarcode(Label26());

        var until = DateTime.UtcNow.AddSeconds(5);
        while (added.Count == 0 && DateTime.UtcNow < until)
            await Task.Delay(30);
        prompts.Questions.Should().ContainSingle().Which.Should().Contain("Бука щея 2").And.Contain("Колбасса сосиска");
        added.Should().ContainSingle().Which.Id.Should().Be("buka", "по старой этикетке добавляется прежний товар, а не «Колбасса сосиска»");
        added[0].Kg.Should().BeApproximately(1.5, 0.0001);
        ScalePluHistory.CheckLabel("26", LocalCartService.FindByEmbeddedCode("26")).Should().NotBeNull("выбор прежнего товара не подтверждает новый — следующая старая этикетка снова спросит");
    }

    [Fact]
    public async Task Cashier_cancelling_adds_nothing()
    {
        ArrangeBukaMovedKolbasaTook26();
        var prompts = new FakePrompts { Answer = false };
        var added = new List<string>();
        using var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        using var vm = new BasketPanelViewModel(cart, prompts, new FakeCheckout(), new FakeDeferred(), new FakeDisplay(), new FakeWindows(), new FakeDialogs(), new InlineDispatcher(),
            addWeighedProductWithKnownWeight: (p, _) =>
            {
                added.Add(p.Id);
                return Task.CompletedTask;
            });

        vm.EnqueueBarcode(Label26());

        var until = DateTime.UtcNow.AddSeconds(5);
        while (prompts.Questions.Count == 0 && DateTime.UtcNow < until)
            await Task.Delay(30);
        await Task.Delay(200);
        prompts.Questions.Should().ContainSingle();
        added.Should().BeEmpty("«Отмена» (и Enter) — ничего не добавлять");
    }

    // ------------------------------------------------------------------ итог отправки

    [Fact]
    public void Send_summary_says_how_many_of_how_many_and_why()
    {
        var notSent = new List<ScaleSendReport.Skipped>
        {
            new("Говядина", "нет в каталоге кассы — обновите каталог"),
            new("Баранина", "PLU 4001: номер PLU должен быть от 1 до 4000"),
        };

        var text = ScaleSendReport.Summary(5, 3, notSent);

        text.Should().StartWith("Отправлено на весы: 3 из 5.");
        text.Should().Contain("Не отправлено 2: «Говядина» — нет в каталоге кассы").And.Contain("«Баранина» — PLU 4001");
        ScaleSendReport.Summary(5, 5, []).Should().Be("Отправлено на весы: 5 из 5.");
    }

    [Fact]
    public void Send_summary_shows_three_reasons_and_the_log_keeps_all()
    {
        var notSent = Enumerable.Range(1, 5).Select(i => new ScaleSendReport.Skipped("Товар " + i, "причина " + i)).ToList();

        ScaleSendReport.NotSentText(notSent).Should().Contain("Не отправлено 5:").And.Contain("«Товар 3»").And.NotContain("«Товар 4»").And.Contain("(+2)");
        ScaleSendReport.LogLine("Rongta (напрямую)", 7, 2, notSent).Should().Contain("отправлено 2 из 7").And.Contain("«Товар 5» — причина 5");
    }

    [Fact]
    public void Capacity_message_names_both_numbers_and_suggests_splitting()
    {
        var text = ScaleSendReport.CapacityText(4500, DahuaTmProtocol.MaxPluNumber);

        text.Should().Contain("4500").And.Contain("4000").And.Contain("вторые весы");
    }

    [Fact]
    public void Scale_table_limit_is_the_hardware_4000_slots()
    {
        // Rongta RLS1100C (прошивка PV2): 4000 товаров (Rongta.Scales RongtaV2Session.MaxGoods); TM-30F / Rongta «!0V»: 4000 ячеек.
        DahuaTmProtocol.MaxPluNumber.Should().Be(4000);
        DahuaTmProtocol.Validate(new DahuaTmPlu { PluNumber = 4000, ProductCode = 4000, Price = 100m, Name = "А" }, 2).Should().Be(DahuaTmPluProblem.None);
        DahuaTmProtocol.Validate(new DahuaTmPlu { PluNumber = 4001, ProductCode = 4001, Price = 100m, Name = "А" }, 2).Should().Be(DahuaTmPluProblem.BadPluNumber);
    }

    [Fact]
    public void Udp_update_is_split_into_packets_of_four_cards()
    {
        var plus = Enumerable.Range(1, 9).Select(n => new RongtaUdpPlu
        {
            NameBytes = Encoding.ASCII.GetBytes("AAAA"),
            LfCode = n,
            Code = n,
            BarcodeType = 7,
            PriceUnits = 12345,
            WeightUnit = RongtaUdpProtocol.UnitKg,
            Department = 20,
        }).ToList();

        var packets = RongtaUdpProtocol.BuildUpdatePackets(plus);

        packets.Should().HaveCount(3, "по 4 карточки в пакете: 4 + 4 + 1");
        packets.Should().OnlyContain(p => p.Length == RongtaUdpProtocol.PacketLength && RongtaUdpProtocol.ChecksumOk(p));
        packets[2].AsSpan(3 + RongtaUdpProtocol.RecordLength, RongtaUdpProtocol.DataLength - RongtaUdpProtocol.RecordLength).ToArray()
            .Should().OnlyContain(b => b == 0, "пустые места последнего пакета — нули, как у RLS1000");
    }
}
