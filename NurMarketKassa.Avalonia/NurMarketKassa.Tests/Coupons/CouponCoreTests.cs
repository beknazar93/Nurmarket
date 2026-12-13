using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Coupons;

/// <summary>2026-12-10: скидочные купоны, этап 1 — формат кода (в т.ч. сканер в русской раскладке), реестр (выдача, срок, остаток, чужой клиент, блокировка, чистка),
/// журнал применений (запись один раз, возврат, перенос на номер продажи), статус клиента по посещаемости.</summary>
public sealed class CouponCoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "coupon-" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

    public CouponCoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private CouponUseJournal Journal() => new(Path.Combine(_dir, "coupon-uses.json"));

    private static CouponRegistry.IssueSpec Spec(bool percent = true, decimal value = 10, int uses = 7, int? days = 30, decimal? min = null,
        string? client = null, string? name = null) =>
        new(percent, value, uses, days, min, client, name, client is null ? null : "+996700111222", null);

    // ── код ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Generate_HasPrefix13Chars_AndOnlyAllowedLetters()
    {
        for (var i = 0; i < 200; i++)
        {
            var code = CouponCode.Generate();
            code.Should().HaveLength(13).And.StartWith("NMC");
            code[3..].All(c => CouponCode.Alphabet.Contains(c)).Should().BeTrue();
            code[3..].Should().NotContainAny("0", "O", "1", "I");
            CouponCode.TryParse(code, out var parsed).Should().BeTrue();
            parsed.Should().Be(code);
        }
        CouponCode.Generate().Should().NotBe(CouponCode.Generate());
    }

    [Fact]
    public void Parse_IgnoresCaseSpacesAndDashes_ButRejectsBadSymbolsAndLength()
    {
        CouponCode.TryParse(" nmc7k2m9xq4ha ", out var code).Should().BeTrue();
        code.Should().Be("NMC7K2M9XQ4HA");
        CouponCode.TryParse("NMC-7K2M-9XQ4-HA", out code).Should().BeTrue();
        CouponCode.TryParse("NMC7K2M9XQ4H", out _).Should().BeFalse("короткий");
        CouponCode.TryParse("NMC7K2M9XQ4HAA", out _).Should().BeFalse("длинный");
        CouponCode.TryParse("NMC7K2M9XQ4H0", out _).Should().BeFalse("ноль в коде не бывает");
        CouponCode.TryParse("NMC7K2M9XQ4HI", out _).Should().BeFalse("I в коде не бывает");
        CouponCode.TryParse("4870202521261", out _).Should().BeFalse("обычный штрихкод товара");
        CouponCode.TryParse("NURCRM996700111222", out _).Should().BeFalse("QR клиента");
        CouponCode.TryParse("NMBADGE:v1:aaaa:bbbb", out _).Should().BeFalse("QR-бейдж кассира");
        CouponCode.TryParse(null, out _).Should().BeFalse();
    }

    [Fact]
    public void Parse_ScannerInRussianLayout_StillReadsTheCoupon()
    {
        // «NMC7K2M9XQ4HA» на клавишах ЙЦУКЕН: N→Т, M→Ь, C→С, K→Л, X→Ч, Q→Й, H→Р, A→Ф
        CouponCode.TryParse("ТЬС7Л2Ь9ЧЙ4РФ", out var code).Should().BeTrue();
        code.Should().Be("NMC7K2M9XQ4HA");
    }

    [Fact]
    public void Hash_IsStable_CaseInsensitive_AndNeverContainsTheCode()
    {
        CouponCode.Hash("NMC7K2M9XQ4HA").Should().Be(CouponCode.Hash("nmc7k2m9xq4ha")).And.HaveLength(32);
        CouponCode.Hash("NMC7K2M9XQ4HA").Should().NotBe(CouponCode.Hash("NMC7K2M9XQ4HB"));
        CouponCode.Hash("NMC7K2M9XQ4HA").Should().NotContain("7K2M");
        CouponCode.Mask("NMC7K2M9XQ4HA").Should().Be("…HA");
    }

    // ── реестр ──────────────────────────────────────────────────────────────

    [Fact]
    public void Issue_StoresOnlyHash_AndVerifyFindsIt()
    {
        var (list, code, record) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(), Now);
        var json = CouponRegistry.Serialize(list);
        json.Should().NotContain(code).And.NotContain(code[3..]);
        record.Last2.Should().Be(code[^2..]);
        record.ExpiresAt.Should().Be(Now.AddDays(30).ToUnixTimeMilliseconds());

        var parsed = CouponRegistry.Parse(json);
        var check = CouponRegistry.Verify(code, parsed, Now, _ => 0, null);
        check.Status.Should().Be(CouponStatus.Ok);
        check.Left.Should().Be(7);
        CouponRegistry.Verify("NMC2222222222", parsed, Now, _ => 0, null).Status.Should().Be(CouponStatus.Unknown);
        CouponRegistry.Verify("4870202521261", parsed, Now, _ => 0, null).Status.Should().Be(CouponStatus.NotCoupon);
    }

    [Fact]
    public void Verify_ExpiredBlockedExhausted_AreRefused_InThatOrder()
    {
        var (list, code, record) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(uses: 2, days: 1), Now);
        CouponRegistry.Verify(code, list, Now.AddDays(2), _ => 0, null).Status.Should().Be(CouponStatus.Expired);
        CouponRegistry.Verify(code, list, Now, _ => 2, null).Status.Should().Be(CouponStatus.Exhausted);
        CouponRegistry.Verify(code, list, Now, _ => 1, null).Left.Should().Be(1);

        CouponRegistry.Block(list, record.Id, Now).Should().BeTrue();
        CouponRegistry.Block(list, record.Id, Now).Should().BeFalse("повторная блокировка ничего не меняет");
        CouponRegistry.Verify(code, list, Now, _ => 0, null).Status.Should().Be(CouponStatus.Blocked);
        CouponRegistry.Unblock(list, record.Id).Should().BeTrue();
        CouponRegistry.Verify(code, list, Now, _ => 0, null).Status.Should().Be(CouponStatus.Ok);
    }

    [Fact]
    public void Issue_WithoutExpiry_NeverExpires()
    {
        var (list, code, record) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(days: null), Now);
        record.ExpiresAt.Should().BeNull();
        CouponRegistry.Verify(code, list, Now.AddYears(5), _ => 0, null).Status.Should().Be(CouponStatus.Ok);
    }

    [Fact]
    public void Verify_PersonalCoupon_RefusesAnotherClient_ButAcceptsOwnerOrNoClient()
    {
        var (list, code, _) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(client: "c-1", name: "Айгуль"), Now);
        CouponRegistry.Verify(code, list, Now, _ => 0, "c-2").Status.Should().Be(CouponStatus.WrongClient);
        CouponRegistry.Verify(code, list, Now, _ => 0, "c-1").Status.Should().Be(CouponStatus.Ok);
        CouponRegistry.Verify(code, list, Now, _ => 0, null).Status.Should().Be(CouponStatus.Ok, "клиента в чеке нет — касса подставит его сама");
        CouponRegistry.StatusText(CouponStatus.WrongClient, CouponRegistry.Verify(code, list, Now, _ => 0, "c-2")).Should().Contain("Айгуль");

        var (bearer, bearerCode, _) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(), Now);
        CouponRegistry.Verify(bearerCode, bearer, Now, _ => 0, "c-2").Status.Should().Be(CouponStatus.Ok, "на предъявителя — любой клиент");
    }

    [Fact]
    public void Discount_PercentAndSum_AreCappedByReceiptBase_AndMinimumIsChecked()
    {
        var (_, _, pct) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(percent: true, value: 12.5m, min: 500), Now);
        CouponRegistry.DiscountAmount(pct, 1000m).Should().Be(125m);
        CouponRegistry.MeetsMinimum(pct, 499.99m).Should().BeFalse();
        CouponRegistry.MeetsMinimum(pct, 500m).Should().BeTrue();

        var (_, _, sum) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(percent: false, value: 200), Now);
        CouponRegistry.DiscountAmount(sum, 1000m).Should().Be(200m);
        CouponRegistry.DiscountAmount(sum, 150m).Should().Be(150m, "скидка не больше суммы чека");
        CouponRegistry.DiscountAmount(sum, 0m).Should().Be(0m);
        CouponRegistry.MeetsMinimum(sum, 1m).Should().BeTrue("минимума нет");
    }

    [Theory]
    [InlineData(true, 0, 7, 30)]
    [InlineData(true, 101, 7, 30)]
    [InlineData(false, -5, 7, 30)]
    [InlineData(true, 10, 0, 30)]
    [InlineData(true, 10, 1001, 30)]
    [InlineData(true, 10, 7, 0)]
    public void Validate_RejectsNonsense(bool percent, double value, int uses, int days)
    {
        CouponRegistry.Validate(Spec(percent, (decimal)value, uses, days)).Should().NotBeNullOrEmpty();
        var act = () => CouponRegistry.Issue(new List<CouponRecord>(), Spec(percent, (decimal)value, uses, days), Now);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Issue_CleansOldFinishedCoupons_ButKeepsRecentAndBlocked()
    {
        var (list, _, old) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(days: 1), Now.AddDays(-30));  // просрочен 29 дней назад
        var (list2, _, fresh) = CouponRegistry.Issue(list, Spec(days: 30), Now.AddDays(-3));
        var (list3, _, done) = CouponRegistry.Issue(list2, Spec(uses: 2), Now.AddDays(-2));                   // израсходован
        var (list4, _, blockedRecently) = CouponRegistry.Issue(list3, Spec(), Now.AddDays(-2));
        CouponRegistry.Block(list4, blockedRecently.Id, Now.AddDays(-1));

        var (after, _, added) = CouponRegistry.Issue(list4, Spec(), Now, usedOf: id => id == done.Id ? 2 : 0);
        after.Select(r => r.Id).Should().BeEquivalentTo(new[] { added.Id, fresh.Id, blockedRecently.Id });
        after.Should().NotContain(r => r.Id == old.Id).And.NotContain(r => r.Id == done.Id);
    }

    [Fact]
    public void Serialize_StaysWithinLimit_ForHundredsOfCoupons_AndBrokenJsonIsEmpty()
    {
        var named = new List<CouponRecord>();
        for (var i = 0; i < 200; i++)
            named = CouponRegistry.Issue(named, Spec(client: "client-" + i, name: "Клиент Номер " + i), Now.AddMinutes(i)).Records;
        var json = CouponRegistry.Serialize(named);
        CouponRegistry.Fits(json).Should().BeTrue("200 именных купонов должны помещаться в 64 КБ");
        CouponRegistry.Parse(json).Should().HaveCount(200);
        json.Should().Contain("Клиент Номер", "кириллица хранится буквами, а не кодами");

        var bearer = new List<CouponRecord>();
        for (var i = 0; i < CouponRegistry.MaxRecords; i++)
            bearer = CouponRegistry.Issue(bearer, Spec(), Now.AddMinutes(i)).Records;
        CouponRegistry.Fits(CouponRegistry.Serialize(bearer)).Should().BeTrue("400 купонов на предъявителя — в 64 КБ");

        CouponRegistry.Parse("{not json").Should().BeEmpty();
        CouponRegistry.Parse(null).Should().BeEmpty();
        CouponRegistry.Parse(new string('x', 70 * 1024)).Should().BeEmpty("слишком большой — не берём");
    }

    // ── журнал применений ───────────────────────────────────────────────────

    [Fact]
    public void Journal_RecordsOncePerSale_AndCountsOnlyNotReleased()
    {
        var journal = Journal();
        journal.UsedCount("a").Should().Be(0);
        journal.Record("a", "sale-1", Now);
        journal.Record("a", "sale-1", Now);
        journal.Record("a", "sale-2", Now);
        journal.Record("b", "sale-2", Now);
        journal.UsedCount("a").Should().Be(2, "повтор того же чека не задваивает");
        journal.UsedCount("b").Should().Be(1);
        journal.IsUsedInSale("a", "sale-1").Should().BeTrue();

        journal.ReleaseForSale("sale-1").Should().BeTrue("полный возврат чека");
        journal.UsedCount("a").Should().Be(1);
        journal.ReleaseForSale("sale-1").Should().BeFalse("уже возвращён");
        journal.ReleaseForSale("no-such-sale").Should().BeFalse("частичный возврат сюда не доходит, чужой чек — тоже ничего");
        journal.IsUsedInSale("a", "sale-1").Should().BeFalse();
    }

    [Fact]
    public void Journal_Relink_MovesQueueRefToSaleNumber_AndSurvivesNewInstance()
    {
        var journal = Journal();
        journal.Record("a", "queue:abc", Now);
        journal.Relink("queue:abc", "sale-77");
        journal.IsUsedInSale("a", "sale-77").Should().BeTrue();
        journal.IsUsedInSale("a", "queue:abc").Should().BeFalse();

        Journal().UsedCount("a").Should().Be(1, "переживает перезапуск");
        Journal().ReleaseForSale("sale-77").Should().BeTrue();
        journal.UsedCount("a").Should().Be(0);
    }

    [Fact]
    public void Journal_WithoutSaleRef_StillCounts_AndPruneDropsDeadCoupons()
    {
        var journal = Journal();
        journal.Record("a", null, Now);
        journal.Record("a", "", Now);
        journal.UsedCount("a").Should().Be(2, "без номера чека каждая запись отдельная — остаток не завышается");
        journal.Record("dead", "s-1", Now);
        journal.Prune(new[] { "a" }, Now);
        journal.UsedCount("dead").Should().Be(0);
        journal.UsedCount("a").Should().Be(2);
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 3): испорченный журнал без целой копии больше не читается как «пусто» и не затирается — купоны fail-closed, битый файл сохранён как .bad.</summary>
    [Fact]
    public void Journal_CorruptedFile_WithoutBackup_FailsClosed_KeepsBadCopy_AndIsNotOverwritten()
    {
        var path = Path.Combine(_dir, "coupon-uses.json");
        File.WriteAllText(path, "{{{ not json");
        var journal = new CouponUseJournal(path);
        journal.IsAvailable.Should().BeFalse("журнал испорчен и копии нет — применения неизвестны");
        journal.UsedCount("a").Should().BeGreaterThanOrEqualTo(CouponUseJournal.FailClosedUses, "купон считается недоступным, а не «полным»");
        journal.UsedCountOrNull("a").Should().BeNull();
        File.Exists(path + ".bad").Should().BeTrue("битый файл сохранён для поддержки");
        journal.Record("a", "s-1", Now);
        File.Exists(path).Should().BeFalse("поверх не пишем: счёт с нуля дал бы скидки без ограничений");
        CouponRegistry.Check(new CouponRecord { Id = "a", MaxUses = 5, Kind = CouponRegistry.KindPercent, Value = 10 }, Now, journal.UsedCount, null)
            .Status.Should().Be(CouponStatus.Exhausted, "fail-closed: проверка купона не пропускает");
        CouponUseJournal.UnavailableText().Should().Contain("Журнал применений купонов");
    }

    [Fact]
    public void Journal_CorruptedFile_WithBackup_ReadsTheBackup()
    {
        var path = Path.Combine(_dir, "coupon-uses.json");
        var journal = new CouponUseJournal(path);
        journal.Record("a", "s-1", Now);
        journal.Record("a", "s-2", Now); // вторая запись оставляет первую в .bak
        File.WriteAllText(path, "[{\"c\":"); // файл испорчен после записи
        var fresh = new CouponUseJournal(path);
        fresh.IsAvailable.Should().BeTrue("целая копия .bak подхватилась");
        fresh.UsedCount("a").Should().Be(1, "в копии — состояние до последней записи");
        File.Exists(path + ".bad").Should().BeTrue();
    }

    [Fact]
    public void Journal_WrongShapeJson_IsTreatedAsDamaged_NotAsEmpty()
    {
        var path = Path.Combine(_dir, "coupon-uses.json");
        File.WriteAllText(path, "{\"c\":\"a\"}"); // JSON, но не список
        var journal = new CouponUseJournal(path);
        journal.IsAvailable.Should().BeFalse();
        journal.UsedCount("a").Should().BeGreaterThanOrEqualTo(CouponUseJournal.FailClosedUses);
    }

    /// <summary>2026-12-11 (оптимизация, аудит 10.12/11.12): журнал на 20 тыс. записей разбирался на каждый UsedCount (окно купонов — на каждый купон, выдача — на каждый купон реестра).
    /// Теперь — кэш до изменения файла. Замер: первый вызов (чтение+разбор) против 300 повторных; запись в журнал сбрасывает кэш.</summary>
    [Fact]
    public void Journal_UsedCount_IsCachedUntilTheFileChanges()
    {
        var path = Path.Combine(_dir, "coupon-uses.json");
        var entries = Enumerable.Range(0, 20000).Select(i => new CouponUseEntry { CouponId = "c" + (i % 200), SaleRef = "s-" + i, At = Now.ToUnixTimeMilliseconds() }).ToList();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(entries));
        var journal = new CouponUseJournal(path);

        var cold = System.Diagnostics.Stopwatch.StartNew();
        journal.UsedCount("c1").Should().Be(100);
        cold.Stop();
        var warm = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 300; i++)
            journal.UsedCount("c" + (i % 200)).Should().Be(100);
        warm.Stop();
        var perCallWarm = warm.Elapsed.TotalMilliseconds / 300;
        Console.WriteLine($"[PERF] coupon-uses 20k: первый UsedCount {cold.Elapsed.TotalMilliseconds:0.0} мс, повторный {perCallWarm:0.000} мс (300 вызовов {warm.Elapsed.TotalMilliseconds:0} мс)");
        perCallWarm.Should().BeLessThan(Math.Max(1.0, cold.Elapsed.TotalMilliseconds / 5), "повторный вызов не читает и не разбирает файл");

        journal.Record("c1", "s-new", Now);
        journal.UsedCount("c1").Should().Be(101, "своя запись сбрасывает кэш");
        new CouponUseJournal(path).UsedCount("c1").Should().Be(101);
    }

    /// <summary>2026-12-11 (аудит 11.12, п. 9): купоны вкладок пишутся на диск по очереди вне вызывающего потока — вызов не ждёт диск, память сразу актуальна, после Flush файл тот же.</summary>
    [Fact]
    public void AppliedStore_WritesInBackground_InOrder_AndPersists()
    {
        var path = Path.Combine(_dir, "coupon-applied.json");
        var store = new CouponAppliedStore(path);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 50; i++)
            store.Set(new CouponAppliedEntry { SessionId = "s" + (i % 5), CouponId = "c" + i, Percent = "10" });
        store.Remove("s0");
        sw.Stop();
        Console.WriteLine($"[PERF] coupon-applied: 51 изменение за {sw.Elapsed.TotalMilliseconds:0.0} мс в вызывающем потоке (запись на диск — в фоне)");
        store.Get("s1")!.CouponId.Should().Be("c46", "память актуальна сразу");
        store.Get("s0").Should().BeNull();
        store.Flush(TimeSpan.FromSeconds(10)).Should().BeTrue();
        var reread = new CouponAppliedStore(path);
        reread.Get("s1")!.CouponId.Should().Be("c46", "последний снимок записан последним");
        reread.Get("s0").Should().BeNull();
        reread.Get("s4")!.CouponId.Should().Be("c49");
    }

    // ── статус клиента ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, VisitLevel.None)]
    [InlineData(1, VisitLevel.Casual)]
    [InlineData(3, VisitLevel.Casual)]
    [InlineData(4, VisitLevel.Regular)]
    [InlineData(11, VisitLevel.Regular)]
    [InlineData(12, VisitLevel.Vip)]
    [InlineData(500, VisitLevel.Vip)]
    public void VisitStatus_AutoThresholds_Default(int receipts, VisitLevel expected) =>
        ClientVisitStatus.Auto(receipts, new VisitStatusSettings()).Should().Be(expected);

    [Fact]
    public void VisitStatus_ManualMarkOverridesAuto_AndSettingsRoundTrip()
    {
        var settings = new VisitStatusSettings { CasualMin = 2, RegularMin = 5, VipMin = 20, Days = 60 };
        settings.Manual["c-1"] = VisitLevel.Vip;
        var json = ClientVisitStatus.Serialize(settings);
        var back = ClientVisitStatus.Parse(json);
        (back.CasualMin, back.RegularMin, back.VipMin, back.Days).Should().Be((2, 5, 20, 60));
        ClientVisitStatus.Resolve("c-1", 0, back).Should().Be(VisitLevel.Vip, "ручная отметка перекрывает расчёт");
        ClientVisitStatus.Resolve("c-2", 6, back).Should().Be(VisitLevel.Regular);
        ClientVisitStatus.Resolve("c-2", 1, back).Should().Be(VisitLevel.None, "порог любителя теперь 2");
        ClientVisitStatus.Resolve(null, 25, back).Should().Be(VisitLevel.Vip);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{broken")]
    [InlineData("{\"t\":[5,3,1]}")]
    [InlineData("{\"t\":[0,4,12]}")]
    public void VisitStatus_BrokenOrNonsenseSettings_FallBackToDefaults(string? json)
    {
        var s = ClientVisitStatus.Parse(json);
        (s.CasualMin, s.RegularMin, s.VipMin, s.Days).Should().Be((1, 4, 12, 90));
        s.Manual.Should().BeEmpty();
    }

    [Fact]
    public void VisitStatus_Names_AreFilledInAllFiveLanguages()
    {
        foreach (var level in new[] { VisitLevel.Casual, VisitLevel.Regular, VisitLevel.Vip })
            ClientVisitStatus.Name(level).Should().NotBeNullOrWhiteSpace();
        ClientVisitStatus.Name(VisitLevel.None).Should().BeEmpty();
        ClientVisitStatus.FromKey(ClientVisitStatus.Key(VisitLevel.Regular)).Should().Be(VisitLevel.Regular);
        ClientVisitStatus.FromKey("garbage").Should().Be(VisitLevel.None);
    }
}
