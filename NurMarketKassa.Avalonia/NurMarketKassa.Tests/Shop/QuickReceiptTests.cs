using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 3): «Быстрая приёмка» — правила (сумма, оплата сразу и в долг, срок, дата), номер БП-ГГГГ-NNNNNN, разбор суммы из поля,
/// журнал документов в PurchasesStore, чтение paid_amount / debt_amount прихода и колонки «Оплачено» / «Остаток» (сервер → подпись ПК → долг журнала → «—»).</summary>
[Collection("PurchasesStoreStatic")] // 2026-12-06 (волна 5): общий статик-журнал закупок с тестами консигнации — не параллельно
public sealed class QuickReceiptTests
{
    private static readonly DateTime Today = new(2026, 12, 6);

    private static QuickReceiptPlan Plan(string kind, double total, double paid = 0, int days = 30, DateTime? date = null, bool supplier = true) =>
        QuickReceiptPlan.Build(kind, total, paid, days, date ?? Today, Today, supplier);

    [Fact]
    public void Cash_AndDrawer_PayEverythingNow()
    {
        Plan("cash", 1250.5).Should().Be(new QuickReceiptPlan(QuickReceiptError.None, 1250.5, 0));
        Plan("drawer", 80).Should().Be(new QuickReceiptPlan(QuickReceiptError.None, 80, 0));
    }

    [Fact]
    public void Debt_PutsEverythingToDebt_NeedsTerm()
    {
        Plan("debt", 500).Should().Be(new QuickReceiptPlan(QuickReceiptError.None, 0, 500));
        Plan("debt", 500, days: 0).Error.Should().Be(QuickReceiptError.BadTerm);
        Plan("debt", 500, days: 3651).Error.Should().Be(QuickReceiptError.BadTerm);
        Plan("cash", 500, days: 0).Ok.Should().BeTrue("у оплаты сразу срока долга нет");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(0.004)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void TotalMustBePositive(double total) => Plan("cash", total).Error.Should().Be(QuickReceiptError.TotalNotPositive);

    [Fact]
    public void NoSupplier_IsRefusedFirst() => Plan("cash", 0, supplier: false).Error.Should().Be(QuickReceiptError.NoSupplier);

    [Fact]
    public void Partial_PaidMustBeAboveZeroAndBelowTotal()
    {
        Plan("partial", 1000, 300).Should().Be(new QuickReceiptPlan(QuickReceiptError.None, 300, 700));
        Plan("partial", 1000, 0).Error.Should().Be(QuickReceiptError.PaidNotPositive);
        Plan("partial", 1000, -1).Error.Should().Be(QuickReceiptError.PaidNotPositive);
        Plan("partial", 1000, 1000).Error.Should().Be(QuickReceiptError.PaidNotBelowTotal);
        Plan("partial", 1000, 1500).Error.Should().Be(QuickReceiptError.PaidNotBelowTotal, "предоплата больше суммы — не молча урезаем, а просим выбрать «Наличные»");
        Plan("partial", 1000, 300, days: 0).Error.Should().Be(QuickReceiptError.BadTerm);
    }

    [Fact]
    public void Partial_RoundsToKopecks_DebtIsTheRemainder()
    {
        var p = Plan("partial", 100.25, 33.333);
        p.Ok.Should().BeTrue();
        p.Paid.Should().Be(33.33);
        p.Debt.Should().Be(66.92, "сумма 100,25 минус оплачено 33,33");
        (p.Paid + p.Debt).Should().BeApproximately(100.25, 1e-9);
    }

    [Fact]
    public void FutureDate_IsRefused_TodayAndPastAreFine()
    {
        Plan("cash", 10, date: Today.AddDays(1)).Error.Should().Be(QuickReceiptError.FutureDate);
        Plan("cash", 10, date: Today).Ok.Should().BeTrue();
        Plan("cash", 10, date: Today.AddDays(-40)).Ok.Should().BeTrue();
    }

    [Theory]
    [InlineData("1250", 1250)]
    [InlineData(" 1 250,5 ", 1250.5)]
    [InlineData("1 250.55", 1250.55)]
    [InlineData("1,5", 1.5)]
    [InlineData("0,5", 0.5)]
    [InlineData("1,00", 1)]
    [InlineData("1 000", 1000)]
    [InlineData("1,000,000", 1000000)]
    [InlineData("1 000 000,25", 1000000.25)]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("007", 7)]
    [InlineData("-5", -5)]
    public void ParseAmount_AcceptsSpacesCommaAndDot(string text, double expected) => QuickReceiptPlan.ParseAmount(text).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1e99")]
    [InlineData("NaN")]
    [InlineData("5e3")]
    [InlineData("5E3")]
    [InlineData("0x10")]
    [InlineData("1_000")]
    [InlineData("١٢٣")]
    [InlineData("1..5")]
    [InlineData("1.,5")]
    [InlineData("5,")]
    [InlineData(",5")]
    [InlineData("-")]
    [InlineData("10,00,000")]
    [InlineData("1,23,456")]
    public void ParseAmount_RejectsNonNumbers(string? text) => QuickReceiptPlan.ParseAmount(text).Should().BeNull();

    // 2026-12-06 (ревью денег, п. 8): «1,000» не читается молча как 1,00; экспонента запрещена; причина отказа различима.
    [Theory]
    [InlineData("1,000")]
    [InlineData("1.000")]
    [InlineData("12.500")]
    [InlineData("999,999")]
    public void ParseAmount_ThousandOrOne_IsAmbiguous_NotGuessed(string text)
    {
        var p = QuickReceiptPlan.TryParse(text);
        p.Problem.Should().Be(AmountProblem.Ambiguous);
        p.Value.Should().BeNull("не угадываем: тысяча это или одна целая");
    }

    [Theory]
    [InlineData("12,346", AmountProblem.Ambiguous)]
    [InlineData("0,005", AmountProblem.TooManyDecimals)]
    [InlineData("12,3456", AmountProblem.TooManyDecimals)]
    [InlineData("5e3", AmountProblem.NotNumber)]
    [InlineData("abc", AmountProblem.NotNumber)]
    [InlineData("", AmountProblem.Empty)]
    [InlineData("   ", AmountProblem.Empty)]
    [InlineData("1000000000001", AmountProblem.TooBig)]
    [InlineData("99999999999999", AmountProblem.TooBig)]
    public void TryParse_NamesTheProblem(string text, AmountProblem expected) => QuickReceiptPlan.TryParse(text).Problem.Should().Be(expected);

    [Fact]
    public void TryParse_Ok_HasNoProblem()
    {
        var p = QuickReceiptPlan.TryParse("12 500,50");
        p.Problem.Should().Be(AmountProblem.None);
        p.Value.Should().Be(12500.5);
        QuickReceiptPlan.TryParse("\u00A01\u202F250").Value.Should().Be(1250, "неразрывные и узкие пробелы — тоже пробелы");
    }

    [Fact]
    public void LargeAmount_ThresholdIsTenMillion()
    {
        QuickReceiptPlan.IsLarge(9_999_999.99).Should().BeFalse();
        QuickReceiptPlan.IsLarge(10_000_000).Should().BeTrue();
        QuickReceiptPlan.IsLarge(250_000_000).Should().BeTrue();
        QuickReceiptPlan.IsLarge(1250).Should().BeFalse();
    }

    // ------------------------------------------------------------------ повторный ввод (п. 7)

    private static QuickReceiptDoc Twin(string id, string supplier = "s1", string number = "НК-7", double total = 500, DateTime? at = null) => new()
    {
        Id = id, SupplierId = supplier, SupplierName = "Альфа", SupplierDocNumber = number, Total = total, At = at ?? new DateTime(2026, 12, 6, 10, 30, 0),
    };

    [Fact]
    public void Duplicate_SameSupplierNumberAmountAndDate_IsFound_TimeOfDayIgnored()
    {
        var hit = QuickReceiptPlan.FindDuplicate([Twin("a")], "s1", " нк-7 ", 500, new DateTime(2026, 12, 6));
        hit.Should().NotBeNull("номер сравнивается без пробелов и регистра, время суток не важно");
        hit!.Id.Should().Be("a");
    }

    [Fact]
    public void Duplicate_AnyDifference_IsNotDuplicate()
    {
        var existing = new[] { Twin("a") };
        var day = new DateTime(2026, 12, 6);
        QuickReceiptPlan.FindDuplicate(existing, "s2", "НК-7", 500, day).Should().BeNull("другой поставщик");
        QuickReceiptPlan.FindDuplicate(existing, "s1", "НК-8", 500, day).Should().BeNull("другой номер накладной");
        QuickReceiptPlan.FindDuplicate(existing, "s1", "НК-7", 500.01, day).Should().BeNull("другая сумма");
        QuickReceiptPlan.FindDuplicate(existing, "s1", "НК-7", 500, day.AddDays(-1)).Should().BeNull("другая дата");
        QuickReceiptPlan.FindDuplicate(existing, "s1", "", 500, day).Should().BeNull("номер пуст, а у прежнего есть");
        QuickReceiptPlan.FindDuplicate([Twin("b", number: "")], "s1", "", 500, day).Should().NotBeNull("без номера совпадают поставщик, сумма и дата");
        QuickReceiptPlan.FindDuplicate(existing, "s1", "НК-7", 500, day, exceptId: "a").Should().BeNull("сам документ не считается своим дублем");
    }

    // ------------------------------------------------------------------ факт шагов (п. 3–4)

    [Fact]
    public void Fact_PaidAndDebt_FollowDoneMarks_NotThePlan()
    {
        var d = new QuickReceiptDoc { Id = "a", Total = 1000, Paid = 300, Debt = 700, PayKind = "partial" };
        d.FactPaid.Should().Be(0, "оплата не проведена");
        d.FactDebt.Should().Be(0, "долг не записан");
        d.IsPending.Should().BeTrue();
        d.Rest().Should().Be(1000, "ничего не оплачено — должны всю сумму");
        d.PaidDone = true;
        d.FactPaid.Should().Be(300);
        d.Rest().Should().Be(700);
        d.IsPending.Should().BeTrue("долг ещё не записан");
        d.DebtDone = true;
        d.FactDebt.Should().Be(700);
        d.IsPending.Should().BeFalse();
        d.Rest().Should().Be(700);
    }

    [Fact]
    public void Rest_UsesCurrentDealBalance_WhenKnown_AndNeverBelowZero()
    {
        var d = new QuickReceiptDoc { Id = "a", Total = 1000, Paid = 300, Debt = 700, PayKind = "partial", PaidDone = true, DebtDone = true };
        d.Rest(250).Should().Be(250, "долг частично погашен — остаток по сделке поставщика");
        d.Rest(0).Should().Be(0, "погашен целиком — настоящий 0");
        d.Rest(-5).Should().Be(0);
        d.Rest(null).Should().Be(700, "остаток по сделке неизвестен — на момент прихода");
        new QuickReceiptDoc { Total = 1000, Debt = 700, DebtDone = false, PaidDone = true, Paid = 300 }.Rest(250).Should().Be(700, "долг не записан — сделки нет, её остаток не берём");
    }

    [Fact]
    public void Fact_Properties_AreNotWrittenToJournalJson()
    {
        var json = JsonSerializer.Serialize(new QuickReceiptDoc { Id = "a", Total = 10, Paid = 10, PaidDone = true });
        json.Should().NotContain("FactPaid").And.NotContain("FactDebt").And.NotContain("IsPending");
        JsonSerializer.Deserialize<QuickReceiptDoc>(json)!.PaidDone.Should().BeTrue();
    }

    [Fact]
    public void Number_IsOwnSeriesPerYear_NextIsMaxPlusOne()
    {
        QuickReceiptPlan.NumberText(2026, 7).Should().Be("БП-2026-000007");
        QuickReceiptPlan.NextSeq([], 2026).Should().Be(1);
        QuickReceiptPlan.NextSeq(["БП-2026-000007", "БП-2026-000003", "БП-2025-000099", "ПР-2026-000500", "мусор"], 2026).Should().Be(8, "чужие годы и серии не считаются");
    }

    // ------------------------------------------------------------------ журнал

    private static IDisposable Memory()
    {
        var old = PurchasesStore.ReadOnly;
        var oldDir = PurchasesStore.DataDirOverride;
        PurchasesStore.ReadOnly = true;
        PurchasesStore.DataDirOverride = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "quick-" + Guid.NewGuid().ToString("N")[..8]);
        PurchasesStore.Load().QuickReceipts.Clear();
        return new Restore(() =>
        {
            PurchasesStore.ReadOnly = old;
            PurchasesStore.DataDirOverride = oldDir;
        });
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private static QuickReceiptDoc Doc(string id, double total = 100) => new()
    {
        Id = id, SupplierId = "s1", SupplierName = "Альфа", Total = total, Paid = total, PayKind = "cash", At = new DateTime(2026, 12, 6, 10, 0, 0),
    };

    [Fact]
    public void Journal_GivesNumbers_AndSameIdUpdatesInsteadOfDuplicating()
    {
        using var _ = Memory();
        var first = PurchasesStore.SaveQuickReceipt(Doc("a"));
        var second = PurchasesStore.SaveQuickReceipt(Doc("b"));
        first.Number.Should().Be("БП-2026-000001");
        second.Number.Should().Be("БП-2026-000002");

        // Повтор того же документа (обрыв и «Повторить»): отметка шага и примечание сохраняются, номер и количество записей — прежние.
        first.DebtDone = true;
        first.MoneyNote = "ok";
        PurchasesStore.SaveQuickReceipt(first);
        var all = PurchasesStore.QuickReceipts();
        all.Should().HaveCount(2);
        all.Single(q => q.Id == "a").Should().Match<QuickReceiptDoc>(q => q.Number == "БП-2026-000001" && q.DebtDone && q.MoneyNote == "ok");
    }

    [Fact]
    public void Journal_NewDocWithSameIdButEmptyNumber_KeepsOldNumber()
    {
        using var _ = Memory();
        PurchasesStore.SaveQuickReceipt(Doc("a"));
        var again = Doc("a");
        again.Paid = 5;
        PurchasesStore.SaveQuickReceipt(again).Number.Should().Be("БП-2026-000001");
        PurchasesStore.QuickReceipts().Should().ContainSingle();
    }

    [Fact]
    public void Journal_ListsNewestFirst()
    {
        using var _ = Memory();
        var old = Doc("old");
        old.At = new DateTime(2026, 11, 1);
        PurchasesStore.SaveQuickReceipt(old);
        PurchasesStore.SaveQuickReceipt(Doc("new"));
        PurchasesStore.QuickReceipts().Select(q => q.Id).Should().Equal("new", "old");
    }

    // ------------------------------------------------------------------ «Оплачено» и «Остаток»

    private static SupplierReceipt Receipt(double total, double paid = 0, double debt = 0, bool known = false, bool? paidKnown = null, bool? debtKnown = null) =>
        new("r1", "s1", "Альфа", "кассир", Today, 1, total, 0, [], PaidAmount: paid, DebtAmount: debt, PaidKnown: paidKnown ?? known, DebtKnown: debtKnown ?? known);

    [Fact]
    public void Columns_ServerWins_WhenItSentMoney()
    {
        var c = ReceiptPaymentColumns.Resolve(Receipt(1000, 300, 700, true), new PurchaseReceiptNote { Paid = 1000, Debt = 0 }, 123);
        c.Should().Be(new ReceiptPaymentColumns(300, 700, "server"));
    }

    [Fact]
    public void Columns_ServerPaidOnly_RestIsTotalMinusPaid()
    {
        ReceiptPaymentColumns.Resolve(Receipt(1000, 400, paidKnown: true, debtKnown: false), null, null).Should().Be(new ReceiptPaymentColumns(400, 600, "server"));
        ReceiptPaymentColumns.Resolve(Receipt(1000, 1200, paidKnown: true, debtKnown: false), null, null).Rest.Should().Be(0, "оплачено больше суммы — остаток не уходит в минус");
    }

    // 2026-12-06 (ревью денег, п. 5): настоящий 0 от сервера — это 0, а не «посчитаем сами».
    [Fact]
    public void Columns_ServerZeroDebt_IsRealZero_NotReplacedByTotalMinusPaid()
    {
        var c = ReceiptPaymentColumns.Resolve(Receipt(1000, 400, 0, true), null, null);
        c.Rest.Should().Be(0, "debt_amount пришёл и равен 0 — остаток 0, хотя сумма минус оплачено дала бы 600");
        c.Paid.Should().Be(400);
    }

    [Fact]
    public void Columns_ServerDebtOnlyKnown_PaidIsTotalMinusDebt() =>
        ReceiptPaymentColumns.Resolve(Receipt(1000, 0, 250, paidKnown: false, debtKnown: true), null, null).Should().Be(new ReceiptPaymentColumns(750, 250, "server"));

    [Fact]
    public void Columns_PaidInFullFromServer_RestIsZero() =>
        ReceiptPaymentColumns.Resolve(Receipt(1000, 1000, 0, true), null, null).Should().Be(new ReceiptPaymentColumns(1000, 0, "server"));

    [Fact]
    public void Columns_PcNoteAndJournal_AreMarkedAsAtReceiptTime()
    {
        ReceiptPaymentColumns.Resolve(Receipt(150), new PurchaseReceiptNote { Paid = 100, Debt = 50 }, null).AtReceiptTime.Should().BeTrue("долг из подписи — на момент прихода, погашения не учтены");
        ReceiptPaymentColumns.Resolve(Receipt(150), null, 77).AtReceiptTime.Should().BeTrue();
        ReceiptPaymentColumns.Resolve(Receipt(1000, 300, 700, true), null, null).AtReceiptTime.Should().BeFalse("ответ сервера — текущий");
    }

    // 2026-12-26 (живая проверка «Закупок»): колонка «Оплата» была «—» у приходов с «Оплачено 0 · Остаток 195 000» — вид оплаты берётся из полей сервера.
    [Fact]
    public void ServerPayKind_FromPaidAndDebtAmounts()
    {
        ReceiptPaymentColumns.ServerPayKind(Receipt(195000, 0, 195000, true)).Should().Be("debt");
        ReceiptPaymentColumns.ServerPayKind(Receipt(1000, 300, 700, true)).Should().Be("partial");
        ReceiptPaymentColumns.ServerPayKind(Receipt(1000, 1000, 0, true)).Should().Be("cash");
        ReceiptPaymentColumns.ServerPayKind(Receipt(1000)).Should().Be("", "сервер не прислал сумм — вид оплаты неизвестен");
        ReceiptPaymentColumns.ServerPayKind(Receipt(1000, 0, 0, true)).Should().Be("", "оба поля 0 при ненулевой сумме — сервер ничего не посчитал");
    }

    [Fact]
    public void Columns_ServerDebtOnly_PaidIsZero() =>
        ReceiptPaymentColumns.Resolve(Receipt(500, 0, 500, true), null, null).Should().Be(new ReceiptPaymentColumns(0, 500, "server"));

    [Fact]
    public void Columns_ServerSentZeros_FallsBackToPcNote()
    {
        var note = new PurchaseReceiptNote { Paid = 100, Debt = 50 };
        ReceiptPaymentColumns.Resolve(Receipt(150, 0, 0, true), note, null).Should().Be(new ReceiptPaymentColumns(100, 50, "note", true),
            "сервер прислал оба поля нулями — это «не посчитано», а не «ничего не оплачено»");
    }

    [Fact]
    public void Columns_NoServerData_NoteThenJournalThenDash()
    {
        ReceiptPaymentColumns.Resolve(Receipt(150), new PurchaseReceiptNote { Paid = 150, Debt = 0 }, 77).Source.Should().Be("note");
        ReceiptPaymentColumns.Resolve(Receipt(150), null, 77).Should().Be(new ReceiptPaymentColumns(null, 77, "journal", true), "оплачено неизвестно, остаток — по записанному долгу");
        ReceiptPaymentColumns.Resolve(Receipt(150), null, null).Should().Be(new ReceiptPaymentColumns(null, null, "none"));
        ReceiptPaymentColumns.Resolve(Receipt(150), null, 0).Source.Should().Be("none");
    }

    [Fact]
    public void ReceiptParsing_ReadsPaidAndDebtAmount_AndKnowsWhenAbsent()
    {
        SupplierReceipt Parse(string json) => (SupplierReceipt)typeof(SupplierApiService).GetMethod("ParseReceipt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [JsonDocument.Parse(json).RootElement.Clone()])!;
        var withMoney = Parse("{\"id\":\"r1\",\"supplier_id\":\"s1\",\"total_amount\":\"1000.00\",\"paid_amount\":\"300.00\",\"debt_amount\":\"700.00\",\"items\":[]}");
        withMoney.PaidAmount.Should().Be(300);
        withMoney.DebtAmount.Should().Be(700);
        withMoney.PaymentKnown.Should().BeTrue();
        withMoney.PaidKnown.Should().BeTrue();
        withMoney.DebtKnown.Should().BeTrue();
        Parse("{\"id\":\"r2\",\"supplier_id\":\"s1\",\"total_amount\":\"1000.00\",\"paid_amount\":\"1000.00\",\"items\":[]}").PaymentKnown.Should().BeTrue();
        var paidOnly = Parse("{\"id\":\"r2\",\"supplier_id\":\"s1\",\"total_amount\":\"1000.00\",\"paid_amount\":\"1000.00\",\"items\":[]}");
        paidOnly.PaidKnown.Should().BeTrue();
        paidOnly.DebtKnown.Should().BeFalse("поля раздельные: debt_amount не пришёл");
        var old = Parse("{\"id\":\"r3\",\"supplier_id\":\"s1\",\"total_amount\":\"1000.00\",\"items\":[]}");
        old.PaymentKnown.Should().BeFalse("старый ответ без полей");
        old.DebtAmount.Should().Be(0);
        Parse("{\"id\":\"r4\",\"supplier_id\":\"s1\",\"paid_amount\":null,\"debt_amount\":null,\"items\":[]}").PaymentKnown.Should().BeFalse();
    }

    // ------------------------------------------------------------------ журнал на диске: ошибки чтения и записи (ревью денег, п. 1)

    private sealed class DiskJournal : IDisposable
    {
        private readonly bool _readOnly = PurchasesStore.ReadOnly;
        private readonly string? _dir = PurchasesStore.DataDirOverride;
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "quick-disk-" + Guid.NewGuid().ToString("N")[..8]);
        public string File => Path.Combine(Dir, "purchases.json");

        public DiskJournal(bool createDir = true)
        {
            PurchasesStore.ReadOnly = false;
            PurchasesStore.DataDirOverride = Dir;
            if (createDir)
                Directory.CreateDirectory(Dir);
        }

        public void Dispose()
        {
            PurchasesStore.ReadOnly = _readOnly;
            PurchasesStore.DataDirOverride = _dir;
            try
            {
                Directory.Delete(Dir, true);
            }
            catch
            {
                // чистка временной папки — не критично
            }
        }
    }

    [Fact]
    public void Disk_Save_WritesAndVerifies_NumberStartsAtOne()
    {
        using var disk = new DiskJournal();
        var doc = Doc("a");
        PurchasesStore.TrySaveQuickReceipt(doc, out var error).Should().BeTrue(error);
        doc.Number.Should().Be("БП-2026-000001");
        System.IO.File.ReadAllText(disk.File).Should().Contain("\"Id\":\"a\"");
        PurchasesStore.QuickReceipts().Should().ContainSingle(q => q.Id == "a");
    }

    [Fact]
    public void Disk_JournalLocked_SaveFails_JournalIsNotOverwritten()
    {
        using var disk = new DiskJournal();
        PurchasesStore.TrySaveQuickReceipt(Doc("old"), out _).Should().BeTrue();
        var before = System.IO.File.ReadAllBytes(disk.File);
        using (new FileStream(disk.File, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var doc = Doc("new");
            PurchasesStore.TrySaveQuickReceipt(doc, out var error).Should().BeFalse("журнал занят — прочитать нельзя, пустой журнал вместо настоящего не подсовываем");
            error.Should().NotBeEmpty();
            doc.Number.Should().BeEmpty("номер не выдан: иначе после сбоя он снова стал бы 000001");
        }
        System.IO.File.ReadAllBytes(disk.File).Should().Equal(before, "файл журнала не тронут");
        var retry = Doc("new");
        PurchasesStore.TrySaveQuickReceipt(retry, out _).Should().BeTrue("файл освободился — запись проходит");
        retry.Number.Should().Be("БП-2026-000002", "прежний документ на месте, нумерация продолжается, а не начинается с 000001");
        PurchasesStore.QuickReceipts().Select(q => q.Id).Should().BeEquivalentTo("old", "new");
    }

    [Fact]
    public void Disk_JournalLocked_KeepsOrdersAndSettings_WhenOtherChangesAreSaved()
    {
        using var disk = new DiskJournal();
        PurchasesStore.SaveSettings(77, 5, 2);
        PurchasesStore.TrySaveQuickReceipt(Doc("old"), out _).Should().BeTrue();
        var before = System.IO.File.ReadAllBytes(disk.File);
        using (new FileStream(disk.File, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            PurchasesStore.SaveSettings(11, 1, 1); // раньше при сбое чтения журнал молча перезаписывался пустым
        System.IO.File.ReadAllBytes(disk.File).Should().Equal(before);
        PurchasesStore.Load().PeriodDays.Should().Be(77);
    }

    [Fact]
    public void Disk_CorruptJournal_SaveFails_AndFileStays()
    {
        using var disk = new DiskJournal();
        System.IO.File.WriteAllText(disk.File, "{ это не json");
        PurchasesStore.TrySaveQuickReceipt(Doc("a"), out var error).Should().BeFalse();
        error.Should().NotBeEmpty();
        System.IO.File.ReadAllText(disk.File).Should().Be("{ это не json", "битый файл не переименован и не затёрт — разберёт обычное чтение журнала");
    }

    [Fact]
    public void Disk_WriteFails_ReturnsFalse_NotSilentSuccess()
    {
        var blocker = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "quick-blocker-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        System.IO.File.WriteAllText(blocker, "это файл, а не папка");
        try
        {
            using var disk = new DiskJournal(createDir: false);
            PurchasesStore.DataDirOverride = Path.Combine(blocker, "journal"); // папку внутри файла не создать
            var doc = Doc("a");
            PurchasesStore.TrySaveQuickReceipt(doc, out var error).Should().BeFalse("запись не удалась — «записано» не говорим");
            error.Should().NotBeEmpty();
        }
        finally
        {
            System.IO.File.Delete(blocker);
        }
    }

    [Fact]
    public void Disk_SaveQuickReceipt_Wrapper_DoesNotThrowOnFailure()
    {
        using var disk = new DiskJournal();
        System.IO.File.WriteAllText(disk.File, "{ битый");
        var act = () => PurchasesStore.SaveQuickReceipt(Doc("a"));
        act.Should().NotThrow();
    }
}
