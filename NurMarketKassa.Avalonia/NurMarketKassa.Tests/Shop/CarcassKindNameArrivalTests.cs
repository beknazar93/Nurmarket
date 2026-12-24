using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-18 (ТЗ владельца «Учёт мяса», кусок B): у туши — вид животного (код + свой текст), название и дата поступления (ArrivedAt).
/// Старые записи (журнал carcasses.json, метка в черновике и в очереди «Неотправленное») без новых полей читаются и работают как раньше.</summary>
[Collection("UserPreferences")]
public sealed class CarcassKindNameArrivalTests : IDisposable
{
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;
    private readonly ICarcassStore _store = CarcassJournal.Store;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "carcass-kind-" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly DateTime D1 = new(2026, 12, 1, 9, 0, 0);
    private static readonly DateTime D2 = new(2026, 12, 5, 9, 0, 0);

    public CarcassKindNameArrivalTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        Directory.CreateDirectory(_dir);
        CarcassJournal.Store = new LocalCarcassStore(Path.Combine(_dir, "carcasses.json"));
    }

    public void Dispose()
    {
        UserPreferences.Instance.Language = _lang;
        CarcassJournal.Store = _store;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    // ------------------------------------------------------------------ старые записи читаются

    [Fact]
    public void OldJournalFile_WithoutNewFields_Opens_AndTitleIsJustTheNumber()
    {
        File.WriteAllText(Path.Combine(_dir, "carcasses.json"),
            """[{"Id":"T1","CompanyId":"","Number":3,"At":"2026-12-01T09:00:00","SupplierId":"s","SupplierName":"S","ReceiptId":"R1","ReceiptNumber":"1","Gross":250,"PricePerKg":800,"Total":200000,"WasteInPrice":false,"Lines":[],"Expenses":[]}]""");
        var doc = CarcassJournal.Store.Load().Should().ContainSingle().Subject;
        doc.Kind.Should().BeEmpty();
        doc.KindText.Should().BeEmpty();
        doc.Name.Should().BeEmpty();
        doc.ArrivedAt.Should().BeNull();
        doc.Arrived.Should().Be(D1, "без даты поступления — как раньше, время прихода");
        doc.Title.Should().Be("Туша №3");
    }

    [Fact]
    public void OldQueueRecord_AndOldDraftLine_WithoutNewTagFields_Deserialize()
    {
        const string tag = """{"CarcassId":"T1","Number":2,"Gross":250,"PricePerKg":800,"WasteInPrice":true,"CostPerKg":952.38,"PieceWeight":0}""";
        var job = JsonSerializer.Deserialize<JobLine>("""{"ProductName":"Вырезка","Unit":"кг","Quantity":20,"CarcassSplit":""" + tag + "}")!;
        job.CarcassSplit.Should().NotBeNull();
        job.CarcassSplit!.Number.Should().Be(2);
        job.CarcassSplit.Gross.Should().Be(250m);
        job.CarcassSplit.Kind.Should().BeEmpty();
        job.CarcassSplit.Name.Should().BeEmpty();
        job.CarcassSplit.ArrivedAt.Should().BeNull();
        var draft = JsonSerializer.Deserialize<ReceivingDraftLine>("""{"ProductName":"Рёбра","Unit":"кг","Quantity":40,"CarcassSplit":""" + tag + "}")!;
        draft.CarcassSplit!.CarcassId.Should().Be("T1");
        draft.CarcassSplit.KindText.Should().BeEmpty();
    }

    [Fact]
    public void Tag_WithNewFields_RoundTripsThroughTheQueueRecord()
    {
        var tag = new CarcassSplitTag("T1", 2, 250m, 800m, true, 952.38m, 0m) { Kind = "cow", Name = "Алай", ArrivedAt = new DateTime(2026, 12, 10) };
        var back = JsonSerializer.Deserialize<JobLine>(JsonSerializer.Serialize(new JobLine { ProductName = "x", CarcassSplit = tag }))!;
        back.CarcassSplit.Should().Be(tag);
        (back.CarcassSplit! with { Number = 7 }).Kind.Should().Be("cow", "смена номера не теряет вид и название");
    }

    // ------------------------------------------------------------------ название туши

    [Theory]
    [InlineData("", "", "", "Туша №4")]
    [InlineData("cow", "", "", "Туша №4 · Корова")]
    [InlineData("cow", "", "Алай", "Туша №4 · Корова · Алай")]
    [InlineData("", "", "Алай", "Туша №4 · Алай")]
    [InlineData("other", "Кулан", "  ", "Туша №4 · Кулан")]
    [InlineData("other", "", "", "Туша №4 · Другое")]
    [InlineData("horse", "игнорируется", "Серая", "Туша №4 · Лошадь · Серая")]
    public void Title_SkipsEmptyParts(string kind, string kindText, string name, string expected)
    {
        var shownKindText = kind == "horse" ? "" : kindText; // у «Лошадь» свой текст в журнале не хранится — см. CleanKindText
        CarcassTexts.Title(4, kind, shownKindText, name).Should().Be(expected);
        new CarcassDoc { Number = 4, Kind = kind, KindText = shownKindText, Name = name }.Title.Should().Be(expected);
    }

    [Fact]
    public void KindLabels_AreTranslated_ForAllCodes_InFiveLanguages()
    {
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            var labels = CarcassKinds.Codes.Select(c => CarcassTexts.KindLabel(c)).ToList();
            labels.Should().OnlyContain(l => l.Length > 0 && l != "bull" && !CarcassKinds.Codes.Contains(l), $"{lang}: у каждого кода есть подпись");
            labels.Should().OnlyHaveUniqueItems();
        }
        UserPreferences.Instance.Language = AppLanguage.Russian;
        CarcassKinds.Codes.Should().Equal("bull", "cow", "calf", "yak", "horse", "ram", "goat", "chicken", "other"); // 2026-12-22: + «Курица» (ТЗ «Туши по описанию владельца»)
    }

    [Fact]
    public void CleanName_TrimsAndCutsTo64_AndOwnKindTextOnlyForOther()
    {
        CarcassKinds.CleanName("  " + new string('я', 80) + "  ").Length.Should().Be(CarcassKinds.NameMax);
        CarcassKinds.CleanKindText("cow", "что-то").Should().BeEmpty();
        CarcassKinds.CleanKindText("other", " Кулан ").Should().Be("Кулан");
    }

    // ------------------------------------------------------------------ запись журнала

    private static ReceivingLineVm Posted(CarcassSplitTag tag, string productId)
    {
        var vm = new ReceivingLineVm { ProductName = productId, Unit = "кг", Quantity = 100, PurchasePrice = 800, Source = ReceivingSource.Warehouse, CarcassSplit = tag };
        typeof(ReceivingLineVm).GetField("_productId", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(vm, productId);
        return vm;
    }

    [Fact]
    public void OnReceiptPosted_WritesKindNameAndArrival_FromTheTag_AndRepeatKeepsTheCardEdits()
    {
        var tag = new CarcassSplitTag("T1", 1, 250m, 800m, false, 800m, 0m) { Kind = "other", KindText = "Кулан", Name = "Алай", ArrivedAt = new DateTime(2026, 11, 28, 15, 30, 0) };
        CarcassJournal.OnReceiptPosted("R1", "1", D1, "s", "S", new[] { Posted(tag, "p1") });
        var doc = CarcassJournal.Store.Load().Should().ContainSingle().Subject;
        doc.Kind.Should().Be("other");
        doc.KindText.Should().Be("Кулан");
        doc.Name.Should().Be("Алай");
        doc.ArrivedAt.Should().Be(new DateTime(2026, 11, 28), "дата поступления — без времени");
        doc.Arrived.Should().Be(new DateTime(2026, 11, 28));
        doc.Title.Should().Be("Туша №1 · Кулан · Алай");

        CarcassJournal.UpdateInfo("T1", "cow", "игнор", "Новая", D1).Should().BeTrue();
        CarcassJournal.OnReceiptPosted("R1", "1", D1, "s", "S", new[] { Posted(tag, "p1") }); // повтор прихода после обрыва
        var again = CarcassJournal.Store.Load().Should().ContainSingle().Subject;
        again.Kind.Should().Be("cow");
        again.KindText.Should().BeEmpty("свой текст только у «Другое»");
        again.Name.Should().Be("Новая");
        again.ArrivedAt.Should().Be(D1.Date);
        again.Arrived.Should().Be(D1, "поступила в тот же день, что и приход — порядок внутри дня по времени прихода");
        CarcassJournal.UpdateInfo("нет такой", "cow", "", "", null).Should().BeFalse();
    }

    [Fact]
    public void OnReceiptPosted_OldTagWithoutNewFields_GivesAnOldStyleCarcass()
    {
        var tag = new CarcassSplitTag("T1", 1, 250m, 800m, false, 800m, 0m);
        CarcassJournal.OnReceiptPosted("R1", "1", D1, "s", "S", new[] { Posted(tag, "p1") });
        var doc = CarcassJournal.Store.Load().Should().ContainSingle().Subject;
        doc.Kind.Should().BeEmpty();
        doc.ArrivedAt.Should().BeNull();
        doc.Title.Should().Be("Туша №1");
    }

    [Fact]
    public void Journal_RoundTripsNewFields_ThroughTheFile()
    {
        CarcassJournal.Store.Save(new CarcassDoc { Id = "T1", Number = 1, At = D1, Kind = "yak", Name = "Горная", ArrivedAt = new DateTime(2026, 11, 30) });
        var doc = CarcassJournal.Store.Load().Single();
        (doc.Kind, doc.Name, doc.ArrivedAt).Should().Be(("yak", "Горная", (DateTime?)new DateTime(2026, 11, 30)));
    }

    // ------------------------------------------------------------------ порядок FIFO по дате поступления

    private static CarcassDoc Doc(string id, int number, DateTime at, DateTime? arrived) => new()
    {
        Id = id, Number = number, At = at, ArrivedAt = arrived, Gross = 10m, PricePerKg = 800m, Total = 8_000m,
        Lines = { new CarcassLine { ProductId = "meat", Name = "Мякоть", Unit = "кг", Weight = 10m, Qty = 10m, CostPerKg = 800m } },
    };

    private static IReadOnlyDictionary<string, IReadOnlyList<CarcassSale>> Sales(params CarcassSale[] sales) =>
        new Dictionary<string, IReadOnlyList<CarcassSale>>(StringComparer.OrdinalIgnoreCase) { ["meat"] = sales };

    [Fact]
    public void Fifo_UsesArrivedAt_WhenSet_ElseAt()
    {
        // №1 проведена раньше (1 дек), но поступила физически позже (10 дек); №2 проведена 5 дек без даты поступления.
        // Раньше «старшей» была бы №1 (по At), теперь — №2 (5 дек раньше 10 дек): продажа 10 кг должна уйти ей.
        var a = Doc("A", 1, D1, new DateTime(2026, 12, 10));
        var b = Doc("B", 2, D2, null);
        var stats = CarcassCalc.Analyze(new[] { a, b }, Sales(new CarcassSale(new DateTime(2026, 12, 12), 10m, 1_000m))).ToDictionary(s => s.Doc.Id);
        stats["B"].SoldKg.Should().Be(10m);
        stats["A"].SoldKg.Should().Be(0m);
        CarcassCalc.Analyze(new[] { a, b }, Sales()).Select(s => s.Doc.Id).Should().Equal("B", "A");
    }

    [Fact]
    public void Fifo_WithoutArrivedAt_StaysByAt_AndSameDayArrivalKeepsTheTimeOrder()
    {
        var a = Doc("A", 1, D1, null);
        var b = Doc("B", 2, D2, null);
        CarcassCalc.Analyze(new[] { b, a }, Sales(new CarcassSale(D2.AddDays(1), 10m, 1_000m))).ToDictionary(s => s.Doc.Id)["A"].SoldKg.Should().Be(10m, "как раньше: старшая по At");
        var sameDayLate = Doc("C", 3, D2.AddHours(5), D2.Date); // дата поступления = день прихода (по умолчанию в окне разделения)
        var sameDayEarly = Doc("D", 4, D2.AddHours(1), D2.Date);
        CarcassCalc.Analyze(new[] { sameDayLate, sameDayEarly }, Sales()).Select(s => s.Doc.Id).Should().Equal("D", "C");
    }
}
