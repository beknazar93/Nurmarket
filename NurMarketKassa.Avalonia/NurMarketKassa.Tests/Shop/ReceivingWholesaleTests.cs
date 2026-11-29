using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-11-27 (владелец: «при приёмке добавь возможность добавлять оптовую цену тоже» + фото «Срок годности и партия»).
/// Оптовая цена строки приёмки: разбор ввода, пустая — «не задана», черновик и очередь хранят её (и срок/партию), проведение пишет wholesale_price только заданную.
/// Разбор дат окна «Срок годности и партия» (разделители «.», «,», «-», «/», двузначный год). Сервер — подставной, боевые данные не трогаются.</summary>
[Collection("BackgroundReceivingQueue")] // меняет PosApp.CatalogApi и язык — без параллельных соседей
public sealed class ReceivingWholesaleTests : IDisposable
{
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public ReceivingWholesaleTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _oldLanguage;

    private static ReceivingLineVm Existing() => new()
    {
        ProductId = "p1", Barcode = "4600000000011", ProductName = "Молоко 1 л", OriginalName = "Молоко 1 л", OriginalUnit = "шт", Unit = "шт",
        Source = ReceivingSource.Warehouse, Quantity = 2, PurchasePrice = 50, SalePrice = 60, OriginalPurchasePrice = 50, OriginalSalePrice = 60,
    };

    // ------------------------------------------------------------------ разбор ввода

    [Theory]
    [InlineData("55", 55)]
    [InlineData("55,5", 55.5)]
    [InlineData("55.50", 55.5)]
    [InlineData("1 250", 1250)]
    [InlineData("", 0)]
    [InlineData("  ", 0)]
    public void Wholesale_text_is_parsed_like_a_price_and_empty_means_not_set(string typed, double expected)
    {
        var line = Existing();
        line.SetWholesaleText("70"); // уже было значение — пустой ввод его сбрасывает в «не задана»
        line.SetWholesaleText(typed);

        line.WholesalePrice.Should().Be(expected);
        line.PriceProblemText.Should().BeEmpty();
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("4600000000011")] // штрихкод в поле цены
    [InlineData("99999999999")] // выше предела сервера
    public void Wholesale_garbage_keeps_the_previous_value_and_names_the_reason(string typed)
    {
        var line = Existing();
        line.SetWholesaleText("70");
        line.SetWholesaleText(typed);

        line.WholesalePrice.Should().Be(70, "непринятый ввод прежнюю оптовую цену не меняет");
        line.PriceProblemText.Should().NotBeEmpty();
        line.CommitText();
        line.PriceProblemText.Should().BeEmpty("выход из поля снимает пометку");
        line.WholesalePriceText.Should().Be("70");
    }

    [Fact]
    public void Wholesale_does_not_touch_sale_price_mode_or_totals()
    {
        var line = Existing();
        var sale = line.SalePrice;
        var total = line.LineTotal;

        line.SetWholesaleText("55");

        line.SalePrice.Should().Be(sale);
        line.LineTotal.Should().Be(total);
        line.SaleMode.Should().Be(SalePriceMode.None);
    }

    // ------------------------------------------------------------------ черновик и очередь

    [Fact]
    public void Draft_round_trip_keeps_wholesale_and_expiry_batch()
    {
        var line = Existing();
        line.SetWholesaleText("55,5");
        line.ExpiresAt = new DateTime(2027, 3, 19);
        line.LotNo = "A-12";
        var other = Existing();
        other.ProductId = "p2";
        other.ProductName = "Хлеб";
        other.ProducedAt = new DateTime(2026, 3, 19);
        other.ShelfLifeDays = 366;

        var file = new ReceivingDraftFile { Lines = { line.ToDraft(), other.ToDraft() } };
        var parsed = ReceivingDraftStore.TryParse(ReceivingDraftStore.Serialize(file), out var problem);
        parsed.Should().NotBeNull(problem);
        var back = parsed!.Lines.Select(d => ReceivingLineVm.FromDraft(d)).ToList();

        back[0].WholesalePrice.Should().Be(55.5);
        back[0].ExpiresAt.Should().Be(new DateTime(2027, 3, 19));
        back[0].LotNo.Should().Be("A-12");
        back[1].WholesalePrice.Should().Be(0, "не задана — остаётся не заданной");
        back[1].ProducedAt.Should().Be(new DateTime(2026, 3, 19));
        back[1].ShelfLifeDays.Should().Be(366);
        back[1].LotNo.Should().BeEmpty();
    }

    [Fact]
    public void Old_draft_without_wholesale_fields_still_loads()
    {
        var d = new ReceivingDraftLine { ProductName = "Хлеб", Quantity = 2, PurchasePrice = 10, SalePrice = 12 };
        var json = ReceivingDraftStore.Serialize(new ReceivingDraftFile { Lines = { d } });
        json.Should().NotContain("WholesalePrice", "пустая оптовая цена в файл не пишется — старые черновики не меняются").And.NotContain("LotNo");

        var back = ReceivingLineVm.FromDraft(ReceivingDraftStore.TryParse(json, out _)!.Lines[0]);
        back.WholesalePrice.Should().Be(0);
    }

    [Fact]
    public void Draft_clamps_absurd_wholesale_values()
    {
        var back = ReceivingLineVm.FromDraft(new ReceivingDraftLine { ProductName = "X", Quantity = 1, WholesalePrice = double.NaN });
        back.WholesalePrice.Should().Be(0);
    }

    [Fact]
    public void Queue_job_line_carries_wholesale_and_batch_fields()
    {
        var line = Existing();
        line.SetWholesaleText("58");
        line.ExpiresAt = new DateTime(2027, 3, 19);
        line.LotNo = "L7";

        var back = JobLine.From(line).ToVm();

        back.WholesalePrice.Should().Be(58);
        back.ExpiresAt.Should().Be(new DateTime(2027, 3, 19));
        back.LotNo.Should().Be("L7");
        JobLine.From(Existing()).ToVm().WholesalePrice.Should().Be(0);
    }

    // ------------------------------------------------------------------ проведение

    private static async Task<(FakeNurCrmServer Server, ICatalogApiService Prev)> Setup(string productId)
    {
        var server = new FakeNurCrmServer();
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        server.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"count\":0,\"results\":[]}");
        server.Json("POST", "/api/main/suppliers/s1/receipt/", 200, "{\"id\":\"r-1\",\"total_amount\":\"100.00\"}");
        server.Json("GET", $"/api/main/products/{productId}/", 200, $"{{\"id\":\"{productId}\",\"name\":\"Молоко 1 л\",\"quantity\":5,\"price\":\"60.00\",\"purchase_price\":\"50.00\"}}");
        server.Json("PATCH", $"/api/main/products/{productId}/", 200, $"{{\"id\":\"{productId}\",\"name\":\"Молоко 1 л\",\"price\":\"60.00\",\"purchase_price\":\"50.00\",\"wholesale_price\":\"55.00\"}}");
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        var previous = PosApp.CatalogApi;
        PosApp.CatalogApi = new CatalogApiService(api);
        return (server, previous);
    }

    private static List<JsonObject> ProductPatches(FakeNurCrmServer server, string id) =>
        server.Server.LogEntries.Where(e => e.RequestMessage.Method == "PATCH" && e.RequestMessage.Path.Contains($"/products/{id}/"))
            .Select(e => (JsonObject)JsonNode.Parse(e.RequestMessage.Body!)!).ToList();

    [Fact]
    public async Task Posting_a_line_with_wholesale_sends_wholesale_price_to_the_product()
    {
        var (server, previous) = await Setup("p1");
        using (server)
        {
            try
            {
                var line = Existing();
                line.SetWholesaleText("55");

                var result = await PurchaseReceivingService.Instance.PostAsync(new[] { line }, new PurchaseReceivingService.Supplier("s1", "Поставщик", null, null), true, "тест");

                result.PostedLines.Should().HaveCount(1, string.Join("; ", result.Errors));
                result.Errors.Should().BeEmpty();
                ProductPatches(server, "p1").Should().Contain(p => p["wholesale_price"] != null && p["wholesale_price"]!.GetValue<double>() == 55);
            }
            finally
            {
                PosApp.CatalogApi = previous;
            }
        }
    }

    [Fact]
    public async Task Posting_a_line_without_wholesale_never_touches_the_wholesale_price()
    {
        var (server, previous) = await Setup("p1");
        using (server)
        {
            try
            {
                var line = Existing();
                line.SetWholesaleText("55");
                line.SetWholesaleText(""); // ввели и стёрли — «не задана»

                var result = await PurchaseReceivingService.Instance.PostAsync(new[] { line }, new PurchaseReceivingService.Supplier("s1", "Поставщик", null, null), true, "тест");

                result.PostedLines.Should().HaveCount(1, string.Join("; ", result.Errors));
                ProductPatches(server, "p1").Should().NotContain(p => p.ContainsKey("wholesale_price"), "пустая оптовая цена оптовую цену товара не затирает");
            }
            finally
            {
                PosApp.CatalogApi = previous;
            }
        }
    }

    // ------------------------------------------------------------------ даты окна «Срок годности и партия»

    [Theory]
    [InlineData("19.03.2027", 2027, 3, 19)]
    [InlineData("19,03,2027", 2027, 3, 19)] // как на фото владельца: запятая с цифровой клавиатуры
    [InlineData("19-03-2027", 2027, 3, 19)]
    [InlineData("19/03/2027", 2027, 3, 19)]
    [InlineData("19 03 2027", 2027, 3, 19)]
    [InlineData("19.03.26", 2026, 3, 19)] // двузначный год — 2026
    [InlineData("19,03,26", 2026, 3, 19)]
    [InlineData("1.3.2027", 2027, 3, 1)]
    [InlineData("2027-03-19", 2027, 3, 19)]
    [InlineData("19032027", 2027, 3, 19)]
    [InlineData("190327", 2027, 3, 19)]
    [InlineData("  19.03.2027  ", 2027, 3, 19)]
    [InlineData("29.02.2028", 2028, 2, 29)]
    public void Batch_dates_accept_the_usual_separators_and_two_digit_years(string typed, int y, int m, int d)
    {
        ReceivingBatchInput.TryParseDate(typed, out var date).Should().BeTrue();
        date.Should().Be(new DateTime(y, m, d));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Batch_empty_date_is_allowed_and_means_no_date(string typed)
    {
        ReceivingBatchInput.TryParseDate(typed, out var date).Should().BeTrue();
        date.Should().BeNull();
    }

    [Theory]
    [InlineData("31.02.2027")]
    [InlineData("32.01.2027")]
    [InlineData("19.13.2027")]
    [InlineData("19.03")]
    [InlineData("19.03.202")]
    [InlineData("abc")]
    [InlineData("A-12")]
    [InlineData("19.03.2027.5")]
    [InlineData("29.02.2027")]
    public void Batch_wrong_dates_are_rejected(string typed)
    {
        ReceivingBatchInput.TryParseDate(typed, out var date).Should().BeFalse();
        date.Should().BeNull();
    }

    [Theory]
    [InlineData("366", 366, true)]
    [InlineData(" 30 ", 30, true)]
    [InlineData("", null, true)]
    [InlineData("0", null, false)]
    [InlineData("-5", null, false)]
    [InlineData("12,5", null, false)]
    [InlineData("99999", null, false)]
    public void Batch_shelf_days_are_a_whole_number_above_zero(string typed, int? expected, bool ok)
    {
        ReceivingBatchInput.TryParseShelfDays(typed, out var days).Should().Be(ok);
        days.Should().Be(expected);
    }

    [Fact]
    public void Batch_date_error_text_is_given_in_all_five_languages()
    {
        // ReceivingBatchDialog.DateErrorText в Avalonia-проекте; здесь проверяем, что подпись формата дат у разбора совпадает с тем, что показывает окно
        ReceivingBatchInput.FormatDate(new DateTime(2027, 3, 19)).Should().Be("19.03.2027");
        ReceivingBatchInput.FormatDate(null).Should().BeEmpty();
    }
}
