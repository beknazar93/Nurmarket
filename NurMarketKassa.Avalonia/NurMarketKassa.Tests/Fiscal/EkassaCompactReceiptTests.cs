using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Fiscal;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Checkout;
using NurMarketKassa.Tests.Infrastructure;
using SkiaSharp;
using Xunit;
using ZXing;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Fiscal;

/// <summary>2026-12-04: компактный фискальный чек из ekassa_print / ekassa_print_returns[] — только при виде «Компактный»; всё берётся из блока;
/// любая неполнота или расхождение — серверный receipt_text, как раньше. Настоящие чеки не пробиваются, на принтер ничего не уходит. Все данные вымышленные.</summary>
[Collection(nameof(FiscalStateCollection))]
public sealed partial class EkassaCompactReceiptTests : IDisposable
{
    private const string SaleQr = "https://example.test/ekassa/check?fm=0000000000000001&fd=1234&fpd=0000009999&sum=1495.12";
    private const string ReturnQr = "https://example.test/ekassa/check?fm=0000000000000001&fd=1240&fpd=0000008888&sum=650.00";
    private const string LongName = "Капсула для стирки с очень длинным названием для проверки переноса Яблоко-Груша 18 шт";
    private const string ServerText = "СЕРВЕРНЫЙ ЧЕК ЕКАССЫ\nИТОГ 1495.12\nQR\t" + SaleQr;

    private const string SaleBlock = """
        {
          "operation": "income", "operation_name": "Приход", "datetime": "2026-12-04T14:30:05+06:00",
          "shift_number": 58, "receipt_number_in_shift": "12",
          "kkm_reg_number": "0000000000012345", "fm_number": "9999999999999999", "fd_number": 1234, "fpd": "0000009999",
          "qr_link": "https://example.test/ekassa/check?fm=0000000000000001&fd=1234&fpd=0000009999&sum=1495.12",
          "ffd_version": "1.1", "total": "1495.12", "paid_cash": "495.12", "paid_cashless": 1000,
          "vat": [ { "rate_code": "vat12", "rate_percent": "12.00", "amount": "158.77" } ], "vat_total": "158.77",
          "nsp": [ { "rate_code": "nsp1", "rate_percent": 1, "amount": "13.14" }, { "rate_code": "nsp2", "rate_percent": "2.00", "amount": "0.19" } ], "nsp_total": "13.33",
          "items": [
            { "n": 1, "item_id": "a", "name": "Капсула для стирки с очень длинным названием для проверки переноса Яблоко-Груша 18 шт", "quantity": "2", "price": "650.00", "total": "1300.00", "vat_rate_percent": "12.00", "nsp_rate_percent": "1.00" },
            { "n": 2, "item_id": "b", "name": "Колбаса тестовая", "quantity": 0.356, "price": 520, "total": "185.12", "vat_rate_percent": "12.00", "nsp_rate_percent": "1.00" },
            { "n": 3, "item_id": "c", "name": "Хлеб белый", "quantity": "1", "price": "10.00", "total": "10.00", "vat_rate_percent": "12.00", "nsp_rate_percent": "2.00" }
          ],
          "tax_system_code": "1", "tax_system_name": "Общий налоговый режим",
          "org_name": "ОсОО «Ромашка-Тест»", "org_tin": "00000000000000", "store_name": "Магазин «Тестовый»",
          "address": "г. Тестоград, ул. Примерная, 1", "cashier_name": "Тестова Айгуль",
          "kkm_serial_number": "TEST-ZN-000001", "kkm_model": "eKassa Test", "kkm_version": "2.0"
        }
        """;

    private const string ReturnBlock = """
        {
          "return_id": "ret-test-1",
          "operation": "income_return", "operation_name": "Возврат прихода", "datetime": "2026-12-04T16:05:41+06:00",
          "shift_number": "58", "receipt_number_in_shift": 18,
          "kkm_reg_number": "0000000000012345", "fm_number": "9999999999999999", "fd_number": "1240", "fpd": "0000008888",
          "qr_link": "https://example.test/ekassa/check?fm=0000000000000001&fd=1240&fpd=0000008888&sum=650.00",
          "ffd_version": "1.1", "total": "650.00", "paid_cash": "650.00", "paid_cashless": "0.00",
          "vat": [ { "rate_code": "vat12", "rate_percent": "12.00", "amount": "69.03" } ], "vat_total": "69.03",
          "nsp": [ { "rate_code": "nsp1", "rate_percent": "1.00", "amount": "5.75" } ], "nsp_total": "5.75",
          "items": [ { "n": 1, "item_id": "a", "name": "Капсула для стирки с очень длинным названием для проверки переноса Яблоко-Груша 18 шт", "quantity": "1", "price": "650.00", "total": "650.00", "vat_rate_percent": "12.00", "nsp_rate_percent": "1.00" } ],
          "tax_system_code": 1, "tax_system_name": "Общий налоговый режим",
          "org_name": "ОсОО «Ромашка-Тест»", "org_tin": "00000000000000", "store_name": "Магазин «Тестовый»",
          "address": "г. Тестоград, ул. Примерная, 1", "cashier_name": "Тестова Айгуль",
          "kkm_serial_number": "TEST-ZN-000001", "kkm_model": "eKassa Test", "kkm_version": "2.0"
        }
        """;

    private readonly UserPreferences _p = UserPreferences.Instance;
    private readonly (bool, int) _keep;
    private readonly ISalesApiService _sales = PosApp.SalesApi;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-ekassa-" + Guid.NewGuid().ToString("N"));

    public EkassaCompactReceiptTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _keep = (_p.ReceiptCompact, _p.ReceiptPaperWidthMm);
        FiscalSettings.DirOverride = _dir;
        FiscalSettings.AccountOverride = "test|ekassa-compact";
        FiscalSettings.ResetMemoryForTests();
        Paper(58);
        ReceiptStyle.Override = true;
    }

    public void Dispose()
    {
        ReceiptStyle.Override = null;
        ReceiptLayout.WidthOverride = null;
        (_p.ReceiptCompact, _p.ReceiptPaperWidthMm) = _keep;
        PosApp.SalesApi = _sales;
        FiscalSettings.ResetMemoryForTests();
        FiscalSettings.DirOverride = null;
        FiscalSettings.AccountOverride = null;
        ServerOutageMonitor.ResetForTests(); // 2026-12-04: ответы 500 и остановленный сервер в тестах копии не должны достаться соседним тестам
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
        catch (IOException) { }
    }

    private void Paper(int mm)
    {
        _p.ReceiptPaperWidthMm = mm;
        ReceiptLayout.WidthOverride = ReceiptPaperProfile.GetCharWidth(mm);
    }

    private static JsonObject SaleAnswer(Action<JsonObject>? change = null)
    {
        var block = JsonNode.Parse(SaleBlock)!.AsObject();
        change?.Invoke(block);
        return new JsonObject { ["ekassa"] = new JsonObject { ["status"] = "ok" }, ["receipt_text"] = ServerText, ["ekassa_print"] = block };
    }

    private static JsonElement El(JsonNode node)
    {
        using var doc = JsonDocument.Parse(node.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static JsonObject ReturnAnswer() => new()
    {
        ["ekassa_print"] = JsonNode.Parse(SaleBlock),
        ["ekassa_print_returns"] = new JsonArray(JsonNode.Parse(ReturnBlock)),
    };

    private static string Compact(JsonNode answer, string? returnId = null)
    {
        var text = EkassaCompactReceipt.TryBuild(El(answer), returnId, 0, out var reason);
        text.Should().NotBeNull(reason);
        return text!;
    }

    private static string Joined(string text) => string.Join(" ", ReceiptLineStyle.Strip(text).Split('\n').Select(l => l.Trim()));

    private static ReceiptPrinterSettings Cfg() => new() { Enabled = true, DevicePath = "LPT1", TextEncoding = "wpc1251", EscPosTableByte = 46, RetryCount = 1 };

    private static string Ansi(byte[] payload) => Encoding.GetEncoding(1251).GetString(payload);

    private static int Cuts(byte[] payload)
    {
        var n = 0;
        for (var i = 0; i + 2 < payload.Length; i++)
            if (payload[i] == 0x1D && payload[i + 1] == 0x56 && payload[i + 2] == 0x42)
                n++;
        return n;
    }

    // ─── Содержимое ────────────────────────────────────────────

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void Sale_AllRequisitesFromBlock_LinesFit(int mm)
    {
        Paper(mm);
        var width = ReceiptLayout.CharWidth;
        var text = Compact(SaleAnswer());
        var printed = ReceiptLineStyle.Strip(ReceiptPrintPipeline.Prepare(text, width));
        foreach (var line in printed.Split('\n'))
            line.Length.Should().BeLessThanOrEqualTo(width, line);
        var all = Joined(text);
        foreach (var expected in new[]
                 {
                     "Ромашка-Тест", "Магазин «Тестовый»", "ИНН 00000000000000", "Примерная", "СНО: Общий", "Кассовый чек", "Приход", "Смена №58", "Чек за смену №12",
                     "04.12.2026 14:30:05", "Кассир: Тестова Айгуль", "1. Капсула", "2 x 650.00", "1300.00", "0.356 x 520.00", "185.12", "ИТОГО: 1495.12 сом",
                     "Наличными:", "495.12 сом", "Безналичными:", "1000.00 сом", "НДС 12%:", "158.77", "НсП 1%:", "13.14", "НсП 2%:", "0.19", "Всего НсП:", "13.33",
                     "РН ККМ:", "0000000000012345", "ЗН ККМ:", "TEST-ZN-000001", "Модель ККМ:", "eKassa Test", "Версия ККМ:", "2.0", "ФФД:", "1.1",
                     "ФМ:", "9999999999999999", "ФД:", "1234", "ФПД:", "0000009999", "СПАСИБО ЗА ПОКУПКУ!",
                 })
            all.Should().Contain(expected);
        all.Should().NotContain("Сдача", "сдачи в блоке нет — не вычисляем").And.NotContain("СЕРВЕРНЫЙ").And.NotContain(CompactReceipt.RequisitesSection, "метки разделов не печатаются");
        var joinedWords = Joined(ReceiptPrintPipeline.Prepare(text, width));
        foreach (var word in LongName.Split(' '))
            joinedWords.Should().Contain(word);
    }

    [Fact]
    public void Sale_ShopSettingsAndEditorTemplate_DoNotChangeFiscalReceipt()
    {
        var template = ReceiptTemplate.Default();
        template.Block(ReceiptTemplate.Items).On = false;
        template.Block(ReceiptTemplate.Store).On = false;
        var before = Compact(SaleAnswer());
        using var draft = ReceiptTemplateEngine.UseDraft(template);
        Compact(SaleAnswer()).Should().Be(before);
    }

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void Return_ByReturnId(int mm)
    {
        Paper(mm);
        var all = Joined(Compact(ReturnAnswer(), "RET-TEST-1"));
        all.Should().Contain("Возврат прихода").And.Contain("Чек за смену №18").And.Contain("ИТОГО: 650.00 сом").And.Contain("1240").And.Contain("0000008888")
            .And.NotContain("1495.12").And.NotContain("СПАСИБО").And.NotContain("Безналичными");
        EkassaCompactReceipt.TryBuild(El(ReturnAnswer()), "ret-other", 0, out _).Should().BeNull("блока другого возврата нет — чужой не печатаем");
        EkassaCompactReceipt.TryBuild(El(ReturnAnswer()), "ret-test-1", 9999, out _).Should().BeNull("ФД не совпал с карточкой возврата");
        EkassaCompactReceipt.TryBuild(El(ReturnAnswer()), "ret-test-1", 1240, out _).Should().NotBeNull();
        EkassaCompactReceipt.TryBuild(El(new JsonObject { ["ekassa_print"] = JsonNode.Parse(ReturnBlock) }), null, 0, out _)
            .Should().BeNull("чек продажи с операцией возврата не печатаем");
    }

    [Theory]
    [InlineData("2026-12-04T14:30:05", "04.12.2026 14:30:05")]
    [InlineData("2026-12-04 14:30:05+06:00", "04.12.2026 14:30:05")]
    [InlineData("04.12.2026 14:30", "04.12.2026 14:30")]
    public void Date_IsPrintedAsSent(string sent, string printed) =>
        Joined(Compact(SaleAnswer(b => b["datetime"] = sent))).Should().Contain(printed);

    // ─── Запасной путь ─────────────────────────────────────────

    [Theory]
    [InlineData("operation")]
    [InlineData("operation_name")]
    [InlineData("datetime")]
    [InlineData("shift_number")]
    [InlineData("receipt_number_in_shift")]
    [InlineData("kkm_reg_number")]
    [InlineData("kkm_serial_number")]
    [InlineData("fm_number")]
    [InlineData("fd_number")]
    [InlineData("fpd")]
    [InlineData("qr_link")]
    [InlineData("total")]
    [InlineData("paid_cash")]
    [InlineData("paid_cashless")]
    [InlineData("vat")]
    [InlineData("nsp")]
    [InlineData("vat_total")]
    [InlineData("nsp_total")]
    [InlineData("items")]
    [InlineData("tax_system_name")]
    [InlineData("org_name")]
    [InlineData("org_tin")]
    [InlineData("address")]
    [InlineData("cashier_name")]
    public void MissingRequisite_ServerTextOnly(string field) =>
        EkassaCompactReceipt.Compose(ServerText, El(SaleAnswer(b => b.Remove(field)))).Should().Be(FiscalServerReceipt.Marker + ServerText);

    public static IEnumerable<object[]> Broken() => new (string, Action<JsonObject>)[]
    {
        ("итог не равен позициям", b => b["total"] = "1495.13"),
        ("количество × цена", b => b["items"]![2]!["price"] = "11.00"),
        ("оплата не равна итогу", b => b["paid_cash"] = "500.00"),
        ("налог не равен ставкам", b => b["nsp_total"] = "13.14"),
        ("запятая в сумме", b => b["total"] = "1495,12"),
        ("отрицательная сумма", b => b["paid_cash"] = "-1.00"),
        ("три знака в деньгах", b => b["vat"]![0]!["amount"] = "158.771"),
        ("сумма объектом", b => b["total"] = new JsonObject()),
        ("позиция без названия", b => b["items"]![0]!.AsObject().Remove("name")),
        ("нет позиций", b => b["items"] = new JsonArray()),
        ("чужая дата", b => b["datetime"] = "вчера"),
        ("qr не ссылка", b => b["qr_link"] = "0000009999"),
        ("слишком длинная ссылка", b => b["qr_link"] = "https://example.test/" + new string('a', 700)),
        ("операция возврата", b => b["operation"] = "income_return"),
    }.Select(x => new object[] { x.Item1, x.Item2 });

    [Theory]
    [MemberData(nameof(Broken))]
    public void BrokenBlock_ServerTextOnly(string why, Action<JsonObject> change) =>
        EkassaCompactReceipt.Compose(ServerText, El(SaleAnswer(change))).Should().Be(FiscalServerReceipt.Marker + ServerText, why);

    // 2026-12-05 (уточнение бэкенда): price = total / quantity, округлено до тыйына — допуск строки растёт с количеством, сумма позиции печатается как прислана.
    [Theory]
    [InlineData("3", "33.33", "100.00", "1585.12", "585.12", true)]
    [InlineData("300", "0.33", "100.00", "1585.12", "585.12", true)]
    [InlineData("3", "33.33", "100.03", "1585.15", "585.15", false)]
    [InlineData("300", "0.33", "100.51", "1585.63", "585.63", false)]
    public void LineRounding_GrowsWithQuantity(string quantity, string price, string lineTotal, string total, string cash, bool compact)
    {
        var answer = El(SaleAnswer(b =>
        {
            var line = b["items"]![2]!;
            (line["quantity"], line["price"], line["total"]) = (quantity, price, lineTotal);
            (b["total"], b["paid_cash"]) = (total, cash);
        }));

        var text = EkassaCompactReceipt.Compose(ServerText, answer);

        if (!compact)
        {
            text.Should().Be(FiscalServerReceipt.Marker + ServerText);
            return;
        }
        EkassaCompactReceipt.TryBuild(answer, null, 0, out var reason).Should().NotBeNull(reason);
        Joined(EkassaCompactReceipt.TryBuild(answer, null, 0, out _)!).Should().Contain(quantity + " x " + price).And.Contain(lineTotal).And.Contain("ИТОГО: " + total + " сом");
    }

    [Fact]
    public void NoBlock_OrNoAnswer_ServerTextOnly()
    {
        var plain = FiscalServerReceipt.Marker + ServerText;
        EkassaCompactReceipt.Compose(ServerText, El(new JsonObject { ["receipt_text"] = ServerText })).Should().Be(plain);
        EkassaCompactReceipt.Compose(ServerText, default).Should().Be(plain);
        EkassaCompactReceipt.Compose(ServerText, El(new JsonObject { ["ekassa_print"] = null })).Should().Be(plain);
    }

    [Fact]
    public void ClassicStyle_ServerTextWordForWord()
    {
        ReceiptStyle.Override = false;
        var text = EkassaCompactReceipt.Compose(ServerText, El(SaleAnswer()));
        text.Should().Be(FiscalServerReceipt.Marker + ServerText);
    }

    // ─── 2026-12-05: скидка на чек, получено и сдача ───────────

    /// <summary>Позиции 1495.12, скидка на чек 536.86, итог 958.26; наличными: получено 1000.00, сдача 41.74 (пример бэкенда).</summary>
    private static void Discounted(JsonObject b)
    {
        (b["discount"], b["total"]) = ("536.86", "958.26");
        (b["paid_cash"], b["paid_cashless"]) = ("958.26", "0.00");
        (b["received"], b["change"]) = ("1000.00", "41.74");
    }

    private static JsonObject DiscountedAnswer(Action<JsonObject>? change = null) =>
        SaleAnswer(b =>
        {
            Discounted(b);
            change?.Invoke(b);
        });

    private static string[] Printed(string text) =>
        ReceiptLineStyle.Strip(ReceiptPrintPipeline.Prepare(text, ReceiptLayout.CharWidth)).Split('\n');

    private static void LineIs(string text, string label, string amount) =>
        Printed(text).Should().ContainSingle(l => l.StartsWith(label)).Which.TrimEnd().Should().EndWith(" " + amount + " сом");

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void Discount_Received_Change_Printed_LinesFit(int mm)
    {
        Paper(mm);

        var text = Compact(DiscountedAnswer());

        Printed(text).Should().OnlyContain(l => l.Length <= ReceiptLayout.CharWidth);
        LineIs(text, "Скидка на чек:", "-536.86");
        LineIs(text, "Наличными:", "958.26");
        LineIs(text, "Получено:", "1000.00");
        LineIs(text, "Сдача:", "41.74");
        var all = Joined(text);
        all.Should().Contain("ИТОГО: 958.26 сом").And.Contain("1300.00").And.Contain("185.12").And.NotContain("СЕРВЕРНЫЙ");
        all.IndexOf("Скидка на чек:", StringComparison.Ordinal).Should().BeLessThan(all.IndexOf("ИТОГО", StringComparison.Ordinal));
        all.IndexOf("Получено:", StringComparison.Ordinal).Should().BeGreaterThan(all.IndexOf("Наличными:", StringComparison.Ordinal));
    }

    public static IEnumerable<object[]> DiscountBroken() => new (string, Action<JsonObject>)[]
    {
        ("на тыйын больше", b => b["discount"] = "536.87"),
        ("на тыйын меньше", b => b["discount"] = "536.85"),
        ("скидка уже в строках — повторно не вычитаем", b => b["total"] = "1495.12"),
        ("скидки нет, а итог меньше позиций", b => b.Remove("discount")),
        ("скидка null, а итог меньше позиций", b => b["discount"] = null),
        ("запятая", b => b["discount"] = "536,86"),
        ("отрицательная", b => b["discount"] = "-536.86"),
        ("пустая строка", b => b["discount"] = ""),
        ("объектом", b => b["discount"] = new JsonObject()),
    }.Select(x => new object[] { x.Item1, x.Item2 });

    [Theory]
    [MemberData(nameof(DiscountBroken))]
    public void Discount_DoesNotAddUp_ServerTextOnly(string why, Action<JsonObject> change) =>
        EkassaCompactReceipt.Compose(ServerText, El(DiscountedAnswer(change))).Should().Be(FiscalServerReceipt.Marker + ServerText, why);

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void NewFields_NullOrAbsent_SameReceiptAsBefore(int mm)
    {
        Paper(mm);
        var before = Compact(SaleAnswer());

        Compact(SaleAnswer(b => (b["discount"], b["received"], b["change"]) = ((JsonNode?)null, (JsonNode?)null, (JsonNode?)null))).Should().Be(before);
        Compact(SaleAnswer(b => b["discount"] = "0.00")).Should().Be(before, "нулевая скидка строки не даёт");
        Compact(SaleAnswer(b => b["change"] = "0.00")).Should().Be(before, "без received сдача не печатается");
        before.Should().NotContain("Скидка").And.NotContain("Получено").And.NotContain("Сдача");
    }

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void Received_MixedPayment_ComparedWithCashPart(int mm)
    {
        Paper(mm);

        var text = Compact(DiscountedAnswer(b => (b["paid_cash"], b["paid_cashless"], b["received"]) = ("458.26", "500.00", "500.00")));

        LineIs(text, "Наличными:", "458.26");
        LineIs(text, "Безналичными:", "500.00");
        LineIs(text, "Получено:", "500.00");
        LineIs(text, "Сдача:", "41.74");
    }

    [Theory]
    [InlineData("958.26", "0.00", "0.00")]       // без сдачи
    [InlineData("1000.01", "41.74", "41.74")]    // допуск тыйын
    [InlineData("999.99", "41.74", "41.74")]
    public void Received_Consistent_AsSent(string received, string change, string printedChange)
    {
        var text = Compact(DiscountedAnswer(b => (b["received"], b["change"]) = (received, change)));

        LineIs(text, "Получено:", received);
        LineIs(text, "Сдача:", printedChange);
    }

    public static IEnumerable<object[]> TenderBroken() => new (string, Action<JsonObject>)[]
    {
        ("не сходится на 2 тыйына", b => b["received"] = "1000.02"),
        ("не сходится", b => b["change"] = "40.00"),
        ("received null", b => b["received"] = null),
        ("received нет", b => b.Remove("received")),
        ("change null", b => b["change"] = null),
        ("change нет", b => b.Remove("change")),
        ("отрицательная сдача", b => (b["received"], b["change"]) = ("900.00", "-58.26")),
        ("запятая", b => b["received"] = "1000,00"),
        ("мусор", b => b["change"] = "abc"),
        ("три знака", b => b["received"] = "1000.001"),
        ("объектом", b => b["change"] = new JsonObject()),
        ("наличных не было", b => (b["paid_cash"], b["paid_cashless"], b["received"], b["change"]) = ("0.00", "958.26", "0.00", "0.00")),
    }.Select(x => new object[] { x.Item1, x.Item2 });

    [Theory]
    [MemberData(nameof(TenderBroken))]
    public void Received_Inconsistent_LinesOmitted_ReceiptKept(string why, Action<JsonObject> change)
    {
        var text = Compact(DiscountedAnswer(change));

        Joined(text).Should().Contain("ИТОГО: 958.26 сом").And.Contain("Скидка на чек:").And.NotContain("Получено", why).And.NotContain("Сдача", why);
    }

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void Return_NewFields_SameChecks(int mm)
    {
        Paper(mm);
        JsonObject Answer(string discount, string received)
        {
            var answer = ReturnAnswer();
            var block = answer["ekassa_print_returns"]![0]!.AsObject();
            (block["discount"], block["total"], block["paid_cash"]) = (discount, "600.00", "600.00");
            (block["received"], block["change"]) = (received, "400.00");
            return answer;
        }

        var text = Compact(Answer("50.00", "1000.00"), "ret-test-1");
        LineIs(text, "Скидка на чек:", "-50.00");
        LineIs(text, "Получено:", "1000.00");
        LineIs(text, "Сдача:", "400.00");

        Joined(Compact(Answer("50.00", "900.00"), "ret-test-1")).Should().NotContain("Получено").And.NotContain("Сдача").And.Contain("ИТОГО: 600.00 сом");
        EkassaCompactReceipt.TryBuild(El(Answer("49.00", "1000.00")), "ret-test-1", 1240, out _).Should().BeNull("скидка не сходится — receipt_text");
    }

    // ─── Печать (только байты) ─────────────────────────────────

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void PrinterBytes_Discount_Received_Change(int mm)
    {
        Paper(mm);
        var composed = EkassaCompactReceipt.Compose(ServerText, El(DiscountedAnswer()));

        var payload = EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg(), composed[FiscalServerReceipt.Marker.Length..]);

        Ansi(payload).Should().Contain("Скидка на чек:").And.Contain("-536.86").And.Contain("Получено:").And.Contain("Сдача:").And.NotContain("СЕРВЕРНЫЙ");
        EscPosQrReader.Read(payload).Should().ContainSingle().Which.Text.Should().Be(SaleQr);
        Cuts(payload).Should().Be(1);
    }

    [Theory]
    [InlineData(58, false)]
    [InlineData(80, false)]
    [InlineData(58, true)]
    [InlineData(80, true)]
    public void PrinterBytes_OneReceipt_QrDecodes(int mm, bool isReturn)
    {
        Paper(mm);
        var composed = isReturn
            ? EkassaCompactReceipt.Compose(ServerText, El(ReturnAnswer()), "ret-test-1", 1240)
            : EkassaCompactReceipt.Compose(ServerText, El(SaleAnswer()));
        composed.Should().StartWith(FiscalServerReceipt.Marker).And.Contain(EkassaCompactReceipt.FallbackSeparator);
        var payload = EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg(), composed[FiscalServerReceipt.Marker.Length..]);
        EscPosQrReader.Read(payload).Should().ContainSingle().Which.Text.Should().Be(isReturn ? ReturnQr : SaleQr);
        EscPosQrReader.IndexOf(payload, EscPosQrReader.NativeQr).Should().BeLessThan(0);
        Cuts(payload).Should().Be(1, "один чек");
        Ansi(payload).Should().Contain("Кассовый чек").And.Contain("ИТОГО").And.NotContain("СЕРВЕРНЫЙ").And.NotContain("FISCALTEXT");
    }

    [Fact]
    public void PrinterBytes_CompactCannotBePrinted_ServerTextInstead_Once()
    {
        // Испорченный компактный вид (QR не помещается на 58 мм) — вместо него уходит серверный текст.
        var composed = EkassaCompactReceipt.Compose(ServerText, El(SaleAnswer()));
        var body = composed[FiscalServerReceipt.Marker.Length..];
        var at = body.IndexOf(EkassaCompactReceipt.FallbackSeparator, StringComparison.Ordinal);
        var compact = body[..at].Replace(SaleQr, "https://example.test/" + new string('a', 1500), StringComparison.Ordinal);
        var payload = EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg(), compact + body[at..]);
        Ansi(payload).Should().Contain("СЕРВЕРНЫЙ ЧЕК ЕКАССЫ").And.NotContain("Кассовый чек");
        Cuts(payload).Should().Be(1);
        ReceiptPrintService.TryBuildGraphicFiscal(compact, new GraphicReceiptSettings { PaperWidthPixels = 384 }).Should().BeNull();
        ReceiptPrintService.TryBuildGraphicFiscal(body[..at], new GraphicReceiptSettings { PaperWidthPixels = 384, ShowQrCode = true }).Should().NotBeNull();
    }

    [Fact]
    public void PlainServerText_BytesUnchanged()
    {
        var payload = EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg(), ServerText);
        Ansi(payload).Should().Contain("СЕРВЕРНЫЙ ЧЕК ЕКАССЫ\nИТОГ 1495.12\n");
        EscPosQrReader.Read(payload).Should().ContainSingle().Which.Text.Should().Be(SaleQr);
    }

    // ─── Пути кассы (поддельный сервер) ────────────────────────

    [Fact]
    public async Task Checkout_FirstPrint_UsesOneReceiptRequest()
    {
        using var fake = new FakeNurCrmServer();
        fake.Json("GET", "/api/main/pos/sales/sale-ek/receipt/", 200, SaleAnswer().ToJsonString());
        var api = await LoggedInAsync(fake);
        FiscalSettings.SetCurrent(new FiscalCapabilities(false, FiscalMode.Server));
        _p.ReceiptCompact = true;
        ReceiptStyle.Override = null;
        var service = new PosCheckoutService(MakeCart(CartJson([("Хлеб", 1, 10, 0)])), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        var prepare = typeof(PosCheckoutService).GetMethod("PrepareReceiptTextAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        using var sale = JsonDocument.Parse("{\"id\":\"sale-ek\"}");

        var text = await (Task<string?>)prepare.Invoke(service, new object?[] { (JsonElement?)sale.RootElement, false })!; // 2026-12-05: второй параметр ownLines — чек без «Расхода» берёт текст сервера, как раньше

        text.Should().StartWith(FiscalServerReceipt.Marker).And.Contain("Чек за смену №12").And.EndWith(EkassaCompactReceipt.FallbackSeparator + ServerText);
        var request = Requests(fake, "GET", "/api/main/pos/sales/sale-ek/receipt/").Should().ContainSingle("оплата не делает лишних запросов").Subject;
        request.RequestMessage!.Url.Should().Contain("wait_ekassa=1").And.Contain("receipt_text=1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Return_FirstPrint_TakesBlockByReturnId_OnlyWhenCompact(bool compact)
    {
        using var fake = new FakeNurCrmServer();
        var saleId = "sale-ret-" + compact;
        var returnId = "ret-test-1";
        FiscalServerReceipt.PrintedReturns.Remove(returnId);
        fake.Json("GET", $"/api/main/pos/sales/{saleId}/", 200,
            "{\"id\":\"" + saleId + "\",\"ekassa_fiscal\":{\"returns\":{\"" + returnId + "\":{\"status\":\"ok\",\"fd_number\":1240,\"receipt_txt\":\"СЕРВЕРНЫЙ ВОЗВРАТ\"}}}}");
        fake.Json("GET", $"/api/main/pos/sales/{saleId}/receipt/", 200, ReturnAnswer().ToJsonString());
        PosApp.SalesApi = new SalesApiService(await LoggedInAsync(fake));
        FiscalSettings.SetCurrent(new FiscalCapabilities(false, FiscalMode.Server));
        ReceiptStyle.Override = compact;

        var text = OperationReceiptPrinter.TryFiscalReturnText(saleId);

        if (compact)
            text.Should().StartWith(FiscalServerReceipt.Marker).And.Contain("Возврат прихода").And.EndWith(EkassaCompactReceipt.FallbackSeparator + "СЕРВЕРНЫЙ ВОЗВРАТ");
        else
        {
            text.Should().Be(FiscalServerReceipt.Marker + "СЕРВЕРНЫЙ ВОЗВРАТ");
            Requests(fake, "GET", $"/api/main/pos/sales/{saleId}/receipt/").Should().BeEmpty("при «Обычном» виде лишних запросов нет");
        }

        FiscalServerReceipt.PrintedReturns.Remove(returnId);
    }

    // ─── Образцы ───────────────────────────────────────────────

    /// <summary>Картинки для владельца: пишутся, только если задана папка в NURMARKET_RECEIPT_SAMPLES; QR расшифровывается всегда.</summary>
    [Fact]
    public void WriteSamples_WhenFolderGiven()
    {
        var folder = Environment.GetEnvironmentVariable("NURMARKET_RECEIPT_SAMPLES");
        foreach (var mm in new[] { 58, 80 })
        {
            Paper(mm);
            foreach (var (name, text, qr) in new[]
                     {
                         ($"ekassa_sale_{mm}mm.png", Compact(SaleAnswer()), SaleQr),
                         ($"ekassa_return_{mm}mm.png", Compact(ReturnAnswer(), "ret-test-1"), ReturnQr),
                         ($"ekassa_discount_change_{mm}mm.png", Compact(DiscountedAnswer()), SaleQr), // 2026-12-05
                     })
            {
                using var picture = CompactReceiptRaster.RenderReceipt(text, ReceiptLayout.RasterWidthPixels, ReceiptLayout.CharWidth);
                Decode(picture).Should().Be(qr, name);
                if (string.IsNullOrWhiteSpace(folder))
                    continue;
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name), CompactReceiptRaster.ToPng(picture));
            }
        }
    }

    private static string? Decode(SKBitmap picture)
    {
        var gray = new byte[picture.Width * picture.Height];
        for (var y = 0; y < picture.Height; y++)
            for (var x = 0; x < picture.Width; x++)
                gray[y * picture.Width + x] = picture.GetPixel(x, y).Red;
        var reader = new BarcodeReaderGeneric { Options = new ZXing.Common.DecodingOptions { TryHarder = true, PossibleFormats = new[] { BarcodeFormat.QR_CODE } } };
        return reader.Decode(new RGBLuminanceSource(gray, picture.Width, picture.Height, RGBLuminanceSource.BitmapFormat.Gray8))?.Text;
    }
}
