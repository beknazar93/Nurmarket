using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Catalog;

/// <summary>2026-12-05 («История товара»): разбор журнала change-history, подписи на 5 языках вместо имён полей, закупка только с правом, запросы — только GET.
/// Форма ответа — как её читает веб-кабинет. Запускать только через tools/qa/test-safe.ps1.</summary>
[Collection("UserPreferences")]
public sealed class ProductHistoryTests : IDisposable
{
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;

    public ProductHistoryTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _lang;

    private const string Changes = """
        {"count":5,"page":1,"page_size":3,"results":[
          {"id":"c1","at":"2026-12-01T10:15:00+06:00","op":"update","product_id":"p1","product_name":"Молоко","user_name":"Айгуль","source":"web","source_label":"Сайт NurCRM","ip":"10.0.0.7",
           "changes":{"purchase_price":["40.0000","45.5000"],"price":["55.00","60.00"],"name":["Молоко","Молоко 1 л"],"category_id":["11111111-1111-1111-1111-111111111111",null],
                      "status":["active","archived"],"secret_cost_x":["1","2"],"strange_field":["a","b"],"updated_at":["x","y"],"is_weight":[false,true]}},
          {"id":"c2","at":"2026-11-30T09:00:00+06:00","op":"update","user_name":"Админ","source_label":"Касса NurMarket 1.18.3","changes":{"purchase_price":["39","40"],"markup_percent":["10","12.50"],"client_id":["a","b"]}},
          {"id":"c3","at":"2026-11-21T09:00:00+06:00","op":"create","user_name":"Админ","source":"x","source_label":"mass_import",
           "changes":{"name":"Молоко","price":"55.00","purchase_price":"39.0000","barcode":"4600000000001","quantity":"7","description":"","image":null,"company_id":"z"}}
        ]}
        """;

    private static ProductHistoryPage<ProductChange> Parse() => ProductHistoryApi.ParseChanges(JsonDocument.Parse(Changes).RootElement.Clone());

    private static string All(ProductChange c, bool money) => string.Join("\n", ProductHistoryText.Lines(c, money, (_, id) => id.StartsWith("1111") ? "Молочные" : null)
        .Select(l => l.Before is null ? $"{l.Label}: {l.After}" : $"{l.Label}: {l.Before} → {l.After}"));

    [Fact]
    public void Parse_Pairs_Snapshots_AndPaging()
    {
        var page = Parse();

        page.Rows.Should().HaveCount(3);
        page.Count.Should().Be(5);
        page.HasMore(0).Should().BeTrue("получено 3 из 5");
        page.HasMore(3).Should().BeFalse("вместе с прежними уже больше, чем всего");
        page.Rows[0].Changes.Single(v => v.Field == "price").IsPair.Should().BeTrue();
        page.Rows[2].Changes.Should().OnlyContain(v => !v.IsPair, "создание — значения на тот момент, а не «было → стало»");
        ProductHistoryApi.ParseChanges(JsonDocument.Parse("""{"count":0,"results":[]}""").RootElement.Clone()).HasMore(0).Should().BeFalse();
    }

    /// <summary>2026-12-05 (живая проверка): было «Фото: есть фото → есть фото». Другое фото — «изменено», то же самое — строки нет; добавили и убрали — как раньше.</summary>
    [Fact]
    public void Photo_ChangedSaysSo_UnchangedIsNotShown()
    {
        var rows = ProductHistoryApi.ParseChanges(JsonDocument.Parse("""
            {"count":4,"results":[
              {"id":"p1","at":"2026-12-05T09:00:00+06:00","op":"update","changes":{"image":["https://x/a.jpg","https://x/b.jpg"]}},
              {"id":"p2","at":"2026-12-05T09:00:00+06:00","op":"image_update","changes":{"image":["https://x/a.jpg","https://x/a.jpg"],"is_primary":[false,true]}},
              {"id":"p3","at":"2026-12-05T09:00:00+06:00","op":"update","changes":{"image":[null,"https://x/a.jpg"]}},
              {"id":"p4","at":"2026-12-05T09:00:00+06:00","op":"update","changes":{"image":["https://x/a.jpg",null]}}
            ]}
            """).RootElement.Clone()).Rows;

        All(rows[0], true).Should().Be("Фото: изменено");
        All(rows[1], true).Should().Be("Главное фото: нет → да");
        All(rows[2], true).Should().Be("Фото: — → есть фото");
        All(rows[3], true).Should().Be("Фото: есть фото → —");
    }

    [Fact]
    public void Owner_SeesBeforeAndAfter_InWords()
    {
        var text = All(Parse().Rows[0], money: true);

        text.Should().Contain("Цена продажи: 55,00 сом → 60,00 сом");
        text.Should().Contain("Цена закупки: 40,00 сом → 45,50 сом");
        text.Should().Contain("Название: Молоко → Молоко 1 л");
        text.Should().Contain("Категория: Молочные → —");
        text.Should().Contain("Статус: активен → в архиве");
        text.Should().Contain("Весовой: нет → да");
        text.Should().Contain("Прочие данные: изменено");
        text.Should().NotContain("strange_field").And.NotContain("secret_cost_x").And.NotContain("updated_at").And.NotContain("archived").And.NotContain("purchase_price");
    }

    [Fact]
    public void Cashier_NeverSeesPurchaseMarkupOrSupplier()
    {
        var rows = Parse().Rows;

        var update = All(rows[0], money: false);
        update.Should().Contain("Цена продажи: 55,00 сом → 60,00 сом");
        update.Should().NotContain("закупки").And.NotContain("40,00").And.NotContain("45,50");

        ProductHistoryText.IsVisible(rows[1], false).Should().BeFalse("менялись только закупка, наценка и поставщик");
        ProductHistoryText.IsVisible(rows[1], true).Should().BeTrue();
        All(rows[1], money: false).Should().BeEmpty();

        var created = All(rows[2], money: false);
        created.Should().Contain("Штрихкод: 4600000000001").And.NotContain("закупки").And.NotContain("39");
        ProductHistoryText.NeededRefs(new[] { rows[1] }, false).Should().BeEmpty("поставщика кассиру и не спрашиваем");
        ProductHistoryText.NeededRefs(new[] { rows[1] }, true).Should().Equal(ProductHistoryRef.Supplier);
    }

    [Fact]
    public void Snapshot_SkipsEmptyAndStock_SourceIsHumanOnly()
    {
        var rows = Parse().Rows;

        All(rows[2], money: true).Should().NotContain("Остаток").And.NotContain("Описание").And.NotContain("Фото");
        ProductHistoryText.Meta(rows[0], showIp: true).Should().Be("Айгуль · откуда: Сайт NurCRM · IP 10.0.0.7");
        ProductHistoryText.Meta(rows[0], showIp: false).Should().Be("Айгуль · откуда: Сайт NurCRM");
        ProductHistoryText.Meta(rows[2], showIp: true).Should().Be("Админ", "машинный код источника на экран не выводится");
        ProductHistoryText.OpText("some_new_op").Should().Be("Другое действие");
    }

    [Theory]
    [InlineData(AppLanguage.Kyrgyz, "Сатуу баасы")]
    [InlineData(AppLanguage.English, "Sale price")]
    [InlineData(AppLanguage.Turkish, "Satış fiyatı")]
    [InlineData(AppLanguage.Uzbek, "Sotuv narxi")]
    public void Labels_FollowLanguage(AppLanguage lang, string price)
    {
        UserPreferences.Instance.Language = lang;

        ProductHistoryText.FieldLabel("price").Should().Be(price);
        ProductHistoryText.SourceText("Касса NurMarket 1.18.3").Should().EndWith("1.18.3").And.NotStartWith("Касса NurMarket");
    }

    private const string Movements = """
        {"count":7,"results":[
          {"at":"2026-12-03T12:00:00+06:00","type":"sale","qty_delta":"-2.000","price":"60.00","doc_number":"2204","user":"Кассир Айдана","branch":{"name":"Центр"},"before":"10","after":"8"},
          {"at":"2026-12-02T12:00:00+06:00","type":"receipt","qty_delta":12,"price":"45.50","doc_number":"ПР-7","user":"Админ","branch":"11111111-1111-1111-1111-111111111111","reason":"ОсОО Поставка, долг","movement_label":"Накладная поставщика"},
          {"at":"2026-11-20T12:00:00+06:00","type":"return","qty_delta":1,"price":"60.00","is_defect":true,"reason":"damaged_code"},
          {"at":"2026-11-10T12:00:00+06:00","type":"rename","name_before":"Молоко","name_after":"Молоко 1 л","user":"Админ"},
          {"at":"2026-10-15T12:00:00+06:00","type":"sale","qty_delta":-0.35},
          {"at":"2026-10-02T12:00:00+06:00","type":"brand_new_kind","qty_delta":0,"price":"39.00","movement_label":"manual_edit"},
          {"at":"2025-01-02T12:00:00+06:00","type":"sale","qty_delta":-100}
        ]}
        """;

    private static ProductHistoryPage<ProductMovement> ParseMoves() => ProductHistoryApi.ParseMovements(JsonDocument.Parse(Movements).RootElement.Clone());

    private static string All(ProductMovement m, bool money)
    {
        var v = ProductHistoryText.Movement(m, money, "шт");
        return string.Join("\n", new[] { v.Title, v.Quantity ?? "" }.Concat(v.Details));
    }

    [Fact]
    public void Movement_ShownInWords()
    {
        var rows = ParseMoves().Rows;

        rows.Should().HaveCount(7);
        All(rows[0], true).Should().Be("Продажа № 2204\n−2 шт\nЦена: 60,00 сом\nОстаток: 10 → 8\nКассир Айдана · Центр");
        All(rows[1], true).Should().Contain("Приёмка от поставщика: Накладная поставщика № ПР-7").And.Contain("+12 шт").And.Contain("Цена в документе: 45,50 сом")
            .And.Contain("Причина: ОсОО Поставка, долг").And.NotContain("11111111");
        All(rows[2], true).Should().Contain("Возврат от покупателя").And.Contain("брак, остаток не меняется").And.NotContain("damaged_code");
        All(rows[3], true).Should().Be("Переименование\n\n«Молоко» → «Молоко 1 л»\nАдмин");
        All(rows[5], true).Should().StartWith("Другая операция\n0 шт").And.NotContain("brand_new_kind").And.NotContain("manual_edit");
    }

    [Fact]
    public void Movement_CashierSeesSalePrice_ButNoPurchaseOrSupplier()
    {
        var rows = ParseMoves().Rows;

        All(rows[0], false).Should().Contain("Цена: 60,00 сом");
        All(rows[1], false).Should().Contain("Приёмка от поставщика № ПР-7").And.Contain("+12 шт").And.NotContain("45,50").And.NotContain("ОсОО").And.NotContain("Накладная");
        All(rows[5], false).Should().NotContain("39,00");
    }

    [Fact]
    public void Movement_FilterByKind()
    {
        var rows = ParseMoves().Rows;
        int Of(ProductMovementGroup g) => rows.Count(r => ProductHistoryText.Matches(r, g));

        Of(ProductMovementGroup.All).Should().Be(7);
        Of(ProductMovementGroup.Sale).Should().Be(3);
        Of(ProductMovementGroup.Incoming).Should().Be(1);
        Of(ProductMovementGroup.Return).Should().Be(1);
        Of(ProductMovementGroup.Edits).Should().Be(1);
        Of(ProductMovementGroup.Other).Should().Be(1);
        Of(ProductMovementGroup.WriteOff).Should().Be(0);
        ProductHistoryText.GroupOf("inventory").Should().Be(ProductMovementGroup.Count);
    }

    [Fact]
    public void Monthly_SumsOnlyWhatServerSent_AndMarksNotLoadedMonths()
    {
        var rows = ParseMoves().Rows;
        var today = new DateTime(2026, 12, 5);

        ProductHistoryText.SalesFrom(today).Should().Be(new DateTime(2026, 1, 1));

        var all = ProductHistoryText.Monthly(rows.ToList(), today, allLoaded: true);
        all.Should().HaveCount(12).And.OnlyContain(m => m.Complete);
        all[0].Should().Be(new ProductMonthSales(2026, 1, 0, 0, true));
        all[11].Should().Be(new ProductMonthSales(2026, 12, 2, 0, true));
        all[10].Returned.Should().Be(1);
        all[9].Sold.Should().BeApproximately(0.35, 1e-9);
        all.Sum(m => m.Sold).Should().BeApproximately(2.35, 1e-9, "продажа 2025 года в двенадцать месяцев не входит");

        // Загружены только первые пять строк: самая старая — 15.10, поэтому октябрь и всё раньше — неполные.
        var part = ProductHistoryText.Monthly(rows.Take(5).ToList(), today, allLoaded: false);
        part.Where(m => m.Complete).Select(m => m.Month).Should().Equal(11, 12);
        ProductHistoryText.Monthly([], today, allLoaded: false).Should().OnlyContain(m => !m.Complete);

        var noQuantity = rows[0] with { Quantity = null };
        ProductHistoryText.Monthly(new[] { noQuantity }, today, allLoaded: true)[11].Complete.Should().BeFalse("сервер не прислал количество — сумму не показываем");
    }

    [Fact]
    public void ShiftedPage_DoesNotRepeatOperations()
    {
        var rows = ParseMoves().Rows;
        var loaded = rows.Take(3).ToList();
        // Пока листали, продали ещё раз: «всего» выросло на 1, и вторая страница начинается с уже загруженной третьей строки.
        var second = new ProductHistoryPage<ProductMovement>(new[] { rows[2], rows[3] }, 2, 8, false);

        ProductHistoryApi.SkipShifted(loaded, second, 7).Rows.Should().Equal(rows[3]);
        ProductHistoryApi.SkipShifted(loaded, second, 8).Rows.Should().HaveCount(2, "ничего не добавилось — одинаковые строки не выбрасываем");
    }

    [Theory]
    [InlineData(AppLanguage.Kyrgyz, "Эсептен чыгаруу")]
    [InlineData(AppLanguage.English, "Write-off")]
    [InlineData(AppLanguage.Turkish, "Stoktan düşme")]
    [InlineData(AppLanguage.Uzbek, "Hisobdan chiqarish")]
    public void MovementLabels_FollowLanguage(AppLanguage lang, string writeOff)
    {
        UserPreferences.Instance.Language = lang;

        ProductHistoryText.MovementText("write_off").Should().Be(writeOff);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // 2026-12-05 (новые возможности сервера): changes_names, код источника, постоянный id, отбор по виду, сводка по месяцам, скрытая сервером закупка.

    [Fact]
    public void NewServer_NamesComeFromChangesNames_NoReferenceRequests()
    {
        var rows = ProductHistoryApi.ParseChanges(Json("""
            {"count":2,"results":[
              {"id":"h2","at":"2026-12-04T10:00:00+06:00","op":"update","source":"app","source_label":"Приложение",
               "changes":{"category_id":["Молочные",null],"brand_id":["11111111-1111-1111-1111-111111111111","22222222-2222-2222-2222-222222222222"],"client_id":["Nestle","ОсОО Поставка"]},
               "changes_names":{"category_id":["Молочные",null],"brand_id":["Весёлый","Домик"],"client_id":["Nestle","ОсОО Поставка"]}},
              {"id":"h1","at":"2026-11-22T10:00:00+06:00","op":"create","source":"import","changes":{"name":"Молоко","category_id":"Напитки"},"changes_names":{"category_id":"Напитки"}}
            ]}
            """)).Rows;

        ProductHistoryText.NeededRefs(rows, true).Should().BeEmpty("названия прислал сервер");
        All(rows[0], true).Should().Contain("Категория: Молочные → —").And.Contain("Бренд: Весёлый → Домик").And.Contain("Поставщик: Nestle → ОсОО Поставка").And.NotContain("1111");
        All(rows[0], false).Should().NotContain("Nestle").And.NotContain("Поставка");
        All(rows[1], true).Should().Contain("Категория: Напитки");
        ProductHistoryText.NeededRefs(Parse().Rows, true).Should().Contain(ProductHistoryRef.Category, "старый сервер без changes_names — названия по справочнику");
    }

    [Theory]
    [InlineData("web", "Сайт NurCRM")]
    [InlineData("kassa", "Касса")]
    [InlineData("app", "Мобильное приложение")]
    [InlineData("import", "Загрузка из файла")]
    [InlineData("api", "Внешняя программа (API)")]
    [InlineData("system", "Система")]
    [InlineData("journal", "Старый журнал")]
    [InlineData("unknown", "Неизвестно")]
    [InlineData("new_code", "Подпись сервера")]
    public void Source_TranslatedByCode(string code, string expected) => ProductHistoryText.SourceText("Подпись сервера", code).Should().Be(expected);

    [Theory]
    [InlineData(AppLanguage.Kyrgyz, "Эски журнал")]
    [InlineData(AppLanguage.English, "Old log")]
    [InlineData(AppLanguage.Turkish, "Eski günlük")]
    [InlineData(AppLanguage.Uzbek, "Eski jurnal")]
    public void Source_FollowsLanguage(AppLanguage lang, string journal)
    {
        UserPreferences.Instance.Language = lang;

        ProductHistoryText.SourceText("Старый журнал", "journal").Should().Be(journal);
    }

    [Fact]
    public void HiddenByServer_IsDash_NeverZero()
    {
        var row = ProductHistoryApi.ParseMovements(Json("""
            {"count":1,"results":[{"id":"receipt_item:7","at":"2026-12-02T12:00:00+06:00","type":"receipt","qty_delta":"12.000","price":null,"reason":null}]}
            """)).Rows.Single();

        row.Price.Should().BeNull();
        All(row, true).Should().Contain("Цена в документе: —").And.NotContain("0,00").And.NotContain("Причина");
        All(row, false).Should().NotContain("Цена").And.NotContain("0,00");
    }

    [Fact]
    public void StockMovement_NamedAndGroupedByCode()
    {
        var row = ProductHistoryApi.ParseMovements(Json("""
            {"count":1,"results":[{"id":"movement:1","at":"2026-12-02T12:00:00+06:00","type":"movement","movement_type":"writeoff","movement_label":"Списание","qty_delta":"-1","price":null}]}
            """)).Rows.Single();

        All(row, false).Should().StartWith("Движение склада: Списание\n−1 шт");
        ProductHistoryText.Matches(row, ProductMovementGroup.WriteOff).Should().BeTrue();
        ProductHistoryText.Matches(row, ProductMovementGroup.Other).Should().BeFalse();
        foreach (var group in Enum.GetValues<ProductMovementGroup>().Where(g => g != ProductMovementGroup.All))
        {
            var (types, movements) = ProductHistoryText.ServerFilter(group);
            foreach (var type in types.Split(',').Where(t => t != "movement"))
                ProductHistoryText.GroupOf(type).Should().Be(group);
            foreach (var code in movements.Split(',', StringSplitOptions.RemoveEmptyEntries))
                ProductHistoryText.GroupOf("movement", code).Should().Be(group);
        }
    }

    [Fact]
    public void ShiftedPage_WithPermanentIds_DropsRepeatsByIdOnly()
    {
        var a = ParseMoves().Rows[0] with { Id = "sale_item:1" };
        var twin = a with { Id = "sale_item:2" }; // две одинаковые продажи — это две операции
        var older = a with { Id = "sale_item:0", At = a.At.AddDays(-1) };
        var page = new ProductHistoryPage<ProductMovement>(new[] { a, twin, older }, 3, 10, true);

        ProductHistoryApi.SkipShifted(new[] { a }, page, 8).Rows.Should().Equal(twin, older);
    }

    private static string Months(string receiptsSum, int count = 12) => "{\"timezone\":\"Asia/Bishkek\",\"months\":[" + string.Join(",", Enumerable.Range(0, count).Select(i =>
    {
        var month = new DateTime(2026, 1, 1).AddMonths(i).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        return $"{{\"month\":\"{month}\",\"receipts\":{{\"qty\":\"10.000\",\"sum\":{receiptsSum}}},\"sales\":{{\"qty\":\"2.000\",\"sum\":\"120.00\"}},\"returns\":{{\"qty\":\"0\",\"sum\":\"0.00\"}}}}";
    })) + "]}";

    [Fact]
    public void ServerMonths_SumsAsSent_HiddenSumIsDash_AlsoInTotal()
    {
        var shown = ProductHistoryApi.ParseMonthly(Json(Months("\"450.00\"")), 12)!;
        ProductHistoryText.MonthText(shown[0], true, "шт").Should().Be("продано 2 шт (120,00 сом) · возвраты 0 шт (0,00 сом) · приход 10 шт (450,00 сом)");
        ProductHistoryText.MonthText(shown[0], false, "шт").Should().EndWith("приход 10 шт (—)", "закупку касса скрывает и сама");
        ProductHistoryText.MonthText(ProductHistoryText.Total(shown), true, "шт").Should().Contain("продано 24 шт (1").And.Contain("приход 120 шт (5");

        var hidden = ProductHistoryApi.ParseMonthly(Json(Months("null")), 12)!;
        hidden[0].ReceivedSum.Should().BeNull();
        ProductHistoryText.MonthText(hidden[0], true, "шт").Should().EndWith("приход 10 шт (—)");
        var mixed = shown.Take(11).Append(hidden[11]).ToList();
        ProductHistoryText.Total(mixed).ReceivedSum.Should().BeNull("без одного слагаемого итог не считается");
        ProductHistoryText.Total(mixed).SoldSum.Should().Be(1440);
    }

    [Theory]
    [InlineData("""{"detail":"x"}""")]
    [InlineData("""{"months":[]}""")]
    [InlineData("""{"months":{"2026-01":{}}}""")]
    [InlineData("""{"months":[{"month":"2026-01"}]}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""null""")]
    public void ServerMonths_UnexpectedShape_IsNull(string json) => ProductHistoryApi.ParseMonthly(Json(json), 12).Should().BeNull();

    [Fact]
    public void ServerMonths_NotAllMonths_IsNull() => ProductHistoryApi.ParseMonthly(Json(Months("null", 11)), 12).Should().BeNull();

    [Fact]
    public async Task Api_UsesGetOnly_WithPageAndPeriod()
    {
        using var server = new FakeNurCrmServer();
        server.Json("GET", "/api/main/products/p1/change-history/", 200, Changes);
        server.Json("GET", "/api/main/products/p1/history/", 200, """{"count":0,"results":[]}""");
        server.Json("GET", "/api/main/clients/", 200, """{"count":1,"next":null,"results":[{"id":"s1","full_name":"ОсОО Поставка"}]}""");
        var client = new NurMarketApiClient(new AppSettings { ApiBaseUrl = server.Url });
        await client.LoginAsync("owner@test.kg", "12345678");
        var api = new ProductHistoryApi(client);

        (await api.ChangesAsync("p1", 2, default)).Rows.Should().HaveCount(3);
        server.Json("GET", "/api/main/products/p1/monthly/", 200, Months("null"));
        await api.MovementsAsync("p1", 1, 50, new DateTime(2026, 1, 5), ProductMovementGroup.All, default);
        (await api.NamesAsync(ProductHistoryRef.Supplier, default))["s1"].Should().Be("ОсОО Поставка");

        var calls = server.Server.LogEntries.Select(e => e.RequestMessage).Where(r => r.Path.StartsWith("/api/main/", StringComparison.Ordinal)).ToList();
        calls.Should().HaveCount(3).And.OnlyContain(r => r.Method == "GET");
        calls[0].Query!["page"].Single().Should().Be("2");
        calls[1].Query!["date_from"].Single().Should().Be("2026-01-05");
        calls[1].Query!["page_size"].Single().Should().Be("50");
        calls[2].Query!["type"].Single().Should().Be("suppliers");
        calls[1].Query!.Keys.Should().NotContain("type").And.NotContain("movement_type");

        await api.MovementsAsync("p1", 1, 50, null, ProductMovementGroup.WriteOff, default);
        (await api.MonthlyAsync("p1", 12, default)).Should().HaveCount(12);

        calls = server.Server.LogEntries.Select(e => e.RequestMessage).Where(r => r.Path.StartsWith("/api/main/", StringComparison.Ordinal)).ToList();
        calls.Should().HaveCount(5).And.OnlyContain(r => r.Method == "GET");
        Uri.UnescapeDataString(calls[3].RawQuery!).Should().Contain("type=write_off,movement").And.Contain("movement_type=writeoff");
        calls[4].Query!["months"].Single().Should().Be("12");
    }
}
