using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-18 (ТЗ «ИИ-контроль кассы», этап 1): норма кассира и светофор, отметки «проверено», новые правила (скидки одному клиенту, серия расхождений, вне рабочих часов,
/// PIN этому кассиру), сводка за вчера, инструменты советника, мягкие пороги новой установки. Без сети и настоящих файлов кассы — всё во временной папке.</summary>
[Collection("UserPreferences")]
public sealed class CashControlTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-cashcontrol-" + Guid.NewGuid().ToString("N")[..8]);

    public CashControlTests()
    {
        Directory.CreateDirectory(_dir);
        AntiFraudSettingsStore.DataDirOverride = _dir;
        AntiFraudSettingsStore.Reset();
        FraudEventStore.PathOverride = Path.Combine(_dir, "events.jsonl");
        CashierTally.PathOverride = Path.Combine(_dir, "tally.json");
        FraudReviewStore.PathOverride = Path.Combine(_dir, "reviews.json");
        ClientDiscountWatch.PathOverride = Path.Combine(_dir, "scd.json");
        CashMismatchStreak.PathOverride = Path.Combine(_dir, "streak.json");
    }

    public void Dispose()
    {
        AntiFraudSettingsStore.DataDirOverride = null;
        AntiFraudSettingsStore.Reset();
        FraudEventStore.PathOverride = null;
        CashierTally.PathOverride = null;
        FraudReviewStore.PathOverride = null;
        ClientDiscountWatch.PathOverride = null;
        CashMismatchStreak.PathOverride = null;
        AiCashControlFeature.ResetForTests();
        try { Directory.Delete(_dir, true); } catch (IOException) { /* временная папка */ }
    }

    // «Сейчас» — 18.12.2026 12:00 по местному времени; период — последние 7 дней (с 12.12), база — 28 дней до него
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Local));
    private static readonly DateTimeOffset From = new(new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Local));

    private static FraudEvent Ev(string cashier, DateTimeOffset at, string kind = FraudKinds.Removal, double amount = 500, string? id = null, string? receipt = null) => new()
    {
        Id = id ?? Guid.NewGuid().ToString("N"), At = at, Kind = kind, Cashier = cashier, Amount = amount, Receipt = receipt, SaleId = "sale-" + Guid.NewGuid().ToString("N")[..6],
    };

    private static TallyDay Day(string cashier, DateTimeOffset at, int receipts, double revenue = 0) => new() { Day = at.LocalDateTime.ToString("yyyy-MM-dd"), Cashier = cashier, Receipts = receipts, Revenue = revenue == 0 ? receipts * 300 : revenue };

    /// <summary>Айдай: 4 недели по 100 чеков и по 1 удалению в неделю; за последнюю неделю — 100 чеков и <paramref name="recentRemovals"/> удалений.</summary>
    private static (List<FraudEvent> Events, List<TallyDay> Tally) Aiday(int recentRemovals)
    {
        var events = new List<FraudEvent>();
        var tally = new List<TallyDay>();
        for (var w = 1; w <= 4; w++)
        {
            tally.Add(Day("Айдай", From.AddDays(-7 * w + 1), 100));
            events.Add(Ev("Айдай", From.AddDays(-7 * w + 2)));
        }
        tally.Add(Day("Айдай", From.AddDays(2), 100));
        for (var i = 0; i < recentRemovals; i++)
            events.Add(Ev("Айдай", From.AddHours(10 + i * 20)));
        return (events, tally);
    }

    // ───────── норма кассира ─────────

    [Fact]
    public void Removals_jump_from_one_to_six_per_100_receipts_is_check()
    {
        var (events, tally) = Aiday(6);
        var row = CashierNorm.Compute(events, tally, [], From, Now.AddMinutes(1)).Single(r => r.Cashier == "Айдай");
        row.FewData.Should().BeFalse();
        row.Status.Should().Be(NormStatus.Check);
        var cell = row.Cells.Single(c => c.Group == NormGroup.Removal);
        cell.Deviates.Should().BeTrue();
        cell.Recent.Should().Be(6);
        cell.RecentPer100.Should().BeApproximately(6, 0.01);
        cell.BasePer100.Should().BeApproximately(1, 0.01);
    }

    [Fact]
    public void Two_removals_is_still_green()
    {
        var (events, tally) = Aiday(2);
        var row = CashierNorm.Compute(events, tally, [], From, Now.AddMinutes(1)).Single();
        row.Status.Should().Be(NormStatus.Green, "две штуки — слишком мало событий, чтобы считать это отклонением");
    }

    [Fact]
    public void New_cashier_with_few_receipts_is_compared_with_the_store_only_and_never_check()
    {
        var (events, tally) = Aiday(1);
        tally.Add(Day("Новенькая", Now, 20));
        for (var i = 0; i < 5; i++)
            events.Add(Ev("Новенькая", From.AddHours(5 + i)));
        var row = CashierNorm.Compute(events, tally, [], From, Now.AddMinutes(1)).Single(r => r.Cashier == "Новенькая");
        row.FewData.Should().BeTrue("меньше 50 чеков — нормы кассира ещё нет");
        row.Status.Should().NotBe(NormStatus.Check, "«проверить» по новичку не ставим");
        row.Status.Should().Be(NormStatus.Attention, "против магазина отклонение видно");
    }

    [Fact]
    public void Reviewed_events_do_not_count_and_similar_ones_weigh_half()
    {
        var (events, tally) = Aiday(6);
        var recent = events.Where(e => e.At >= From).ToList();
        var reviews = recent.Select(e => new FraudReview { EventId = e.Id, Cashier = "Айдай", Kind = e.Kind, At = Now.AddHours(-1) }).ToList();
        var row = CashierNorm.Compute(events, tally, reviews, From, Now.AddMinutes(1)).Single();
        row.Status.Should().Be(NormStatus.Green, "владелец отметил «всё в порядке» — события не считаются");

        var one = Ev("Айдай", Now.AddDays(-1));
        var past = new List<FraudReview> { new() { EventId = "other", Cashier = "Айдай", Kind = one.Kind, At = Now.AddDays(-10) } };
        FraudReviewStore.Factor(one, past).Should().Be(0.5, "такое же событие того же кассира отмечено за 30 дней до этого");
        FraudReviewStore.Factor(one, [new FraudReview { EventId = "other", Cashier = "Бакыт", Kind = one.Kind, At = Now.AddDays(-10) }]).Should().Be(1);
        FraudReviewStore.Factor(one, [new FraudReview { EventId = "other", Cashier = "Айдай", Kind = one.Kind, At = Now.AddDays(-40) }]).Should().Be(1, "старше 30 дней");
        FraudReviewStore.Factor(one, [new FraudReview { EventId = one.Id, Cashier = "Айдай", Kind = one.Kind, At = Now }]).Should().Be(0);
    }

    [Fact]
    public void MarkReviewed_is_saved_and_repeatable()
    {
        var e = Ev("Айдай", Now.AddDays(-1));
        FraudReviewStore.MarkReviewed([e], Now);
        FraudReviewStore.MarkReviewed([e], Now);
        FraudReviewStore.ReadAll().Should().ContainSingle(r => r.EventId == e.Id);
    }

    [Fact]
    public void Tally_adds_receipts_per_cashier_and_day_and_drops_old_rows()
    {
        var t = CashierTally.Add(null, "Айдай", 500, Now);
        t = CashierTally.Add(t, "Айдай", 250, Now);
        t = CashierTally.Add(t, "Бакыт", 100, Now);
        t = CashierTally.Add(t, "Айдай", 100, Now.AddDays(-60));
        t = CashierTally.Add(t, "Айдай", 100, Now);
        var rows = System.Text.Json.JsonSerializer.Deserialize<List<TallyDay>>(t)!;
        rows.Single(r => r.Cashier == "Айдай" && r.Day == Now.LocalDateTime.ToString("yyyy-MM-dd")).Receipts.Should().Be(3);
        rows.Should().HaveCount(2, "строка 60-дневной давности удалена");
    }

    // ───────── правила ─────────

    [Theory]
    [InlineData(12, 8, 22, false)]
    [InlineData(23, 8, 22, true)]
    [InlineData(3, 8, 22, true)]
    [InlineData(22, 8, 22, true)]
    [InlineData(8, 8, 22, false)]
    [InlineData(1, 20, 6, false)]
    [InlineData(12, 20, 6, true)]
    [InlineData(5, 8, 8, false)]
    public void Off_hours_rule(int hour, int from, int to, bool off) =>
        CashControlRules.IsOffHours(new DateTime(2026, 12, 18, hour, 0, 0), from, to).Should().Be(off);

    [Fact]
    public void Same_client_discount_fires_only_after_the_threshold_and_keeps_one_id_per_week()
    {
        var hits = new List<ClientDiscountWatch.Hit>();
        FraudEvent? ev = null;
        for (var i = 1; i <= 4; i++)
        {
            var hit = new ClientDiscountWatch.Hit { Cashier = "Айдай", Key = CashControlRules.ClientKey("client-1"), At = Now.AddHours(-i), SaleId = "s" + i, Amount = 100 };
            hits = ClientDiscountWatch.Evaluate(hits, hit, 3, Now, out ev);
            if (i <= 3)
                ev.Should().BeNull($"скидок {i} — не больше порога 3");
        }
        ev.Should().NotBeNull();
        ev!.Kind.Should().Be(FraudKinds.SameClientDiscount);
        ev.Value.Should().Be(4);
        ev.SaleIds.Should().HaveCount(4);
        var first = ev.Id;
        hits = ClientDiscountWatch.Evaluate(hits, new ClientDiscountWatch.Hit { Cashier = "Айдай", Key = CashControlRules.ClientKey("client-1"), At = Now, SaleId = "s5", Amount = 100 }, 3, Now, out ev);
        ev!.Id.Should().Be(first, "одно событие на клиента и неделю — журнал не засоряется");
        CashControlRules.ClientKey("client-1").Should().NotContain("client", "в журнале только хэш клиента");
        ev.GroupKey.Should().NotContain("client");
    }

    [Fact]
    public void Cash_mismatch_streak_counts_shifts_in_a_row_and_ignores_repeated_close()
    {
        CashMismatchStreak.Note("s1", true).Should().Be(1);
        CashMismatchStreak.Note("s1", true).Should().Be(1, "повторное закрытие той же смены не удваивает");
        CashMismatchStreak.Note("s2", true).Should().Be(2);
        CashMismatchStreak.Note("s3", true).Should().Be(3);
        CashMismatchStreak.Note("s4", false).Should().Be(0, "сошлась — серия сброшена");
    }

    [Fact]
    public void Pin_for_this_cashier_works_even_when_general_protection_is_off()
    {
        var g = new ActionGuardRules { Enabled = false };
        g.PinCashiers.Add("Айдай");
        ActionGuardPolicy.NeedsPin(GuardAction.Return, 100, g, "Айдай").Should().BeTrue();
        ActionGuardPolicy.NeedsPin(GuardAction.RemovalAfterRing, 10, g, "айдай").Should().BeTrue("регистр не важен");
        ActionGuardPolicy.NeedsPin(GuardAction.Discount, 5, g, "Айдай").Should().BeTrue();
        ActionGuardPolicy.NeedsPin(GuardAction.Discount, 0, g, "Айдай").Should().BeFalse("скидки нет — PIN не нужен");
        ActionGuardPolicy.NeedsPin(GuardAction.Return, 100, g, "Бакыт").Should().BeFalse("другому кассиру PIN не нужен");
        ActionGuardPolicy.NeedsPin(GuardAction.Return, 100, new ActionGuardRules { Enabled = false }, "Айдай").Should().BeFalse("список пуст — как раньше");
    }

    // ───────── мягкие пороги новой установки ─────────

    [Fact]
    public void Fresh_install_gets_soft_thresholds_with_control_on_and_pin_blocking_off()
    {
        AntiFraudSettingsStore.SeedForFreshInstall(freshInstall: true, settingsUnread: false).Should().BeTrue();
        AntiFraudSettingsStore.Reset();
        var d = AntiFraudSettingsStore.Current;
        d.Fraud.Enabled.Should().BeTrue();
        d.Fraud.InstantCriticalOnly.Should().BeTrue();
        d.Fraud.RemovalAmount.Should().Be(1000);
        d.Fraud.DiscountPercent.Should().Be(30);
        d.Guard.Enabled.Should().BeFalse("PIN-блокировки по умолчанию не включаются");
        d.Guard.PinCashiers.Should().BeEmpty();
    }

    [Fact]
    public void Existing_client_settings_are_not_changed()
    {
        // обновление прежнего клиента: настройки программы уже были — файл антифрода не создаётся
        AntiFraudSettingsStore.SeedForFreshInstall(freshInstall: false, settingsUnread: false).Should().BeFalse();
        AntiFraudSettingsStore.Reset();
        AntiFraudSettingsStore.Current.Fraud.Enabled.Should().BeFalse("как у прежних клиентов: выключено");
        // файл настроек не прочитался — тоже не трогаем
        AntiFraudSettingsStore.SeedForFreshInstall(freshInstall: true, settingsUnread: true).Should().BeFalse();
        // уже сохранённые настройки антифрода нового запуска не перетираются
        AntiFraudSettingsStore.Update(x => { x.Fraud.Enabled = true; x.Fraud.RemovalAmount = 777; x.Fraud.InstantCriticalOnly = false; });
        AntiFraudSettingsStore.SeedForFreshInstall(freshInstall: true, settingsUnread: false).Should().BeFalse();
        AntiFraudSettingsStore.Reset();
        AntiFraudSettingsStore.Current.Fraud.RemovalAmount.Should().Be(777);
        AntiFraudSettingsStore.Current.Fraud.InstantCriticalOnly.Should().BeFalse();
    }

    // ───────── сводка за вчера и инструменты советника ─────────

    private static CashControlSnapshot Snapshot(int recentRemovals, DateTimeOffset? lastEventAt = null)
    {
        var (events, tally) = Aiday(recentRemovals);
        if (lastEventAt is { } at)
            events.Add(Ev("Айдай", at, FraudKinds.Removal, 800, receipt: "№1182"));
        return new CashControlSnapshot(events, tally, []);
    }

    [Fact]
    public void Summary_is_calm_without_unusual_actions()
    {
        var r = CashControlSummary.Build(Snapshot(1), Now);
        r.Calm.Should().BeTrue();
        r.Items.Should().BeEmpty();
        r.Text.Should().Contain("спокойно");
    }

    [Fact]
    public void Summary_numbers_come_from_the_journal_and_wording_is_not_an_accusation()
    {
        // вчера (17.12) ещё одно удаление, всего за неделю 7 — против нормы 1 на 100 чеков
        var snap = Snapshot(6, Now.AddDays(-1));
        var r = CashControlSummary.Build(snap, Now);
        r.Calm.Should().BeFalse();
        r.Items.Should().HaveCountLessOrEqualTo(CashControlSummary.MaxItems);
        var item = r.Items.Single(i => i.Cashier == "Айдай");
        var weekEvents = snap.Events.Where(e => e.Cashier == "Айдай" && e.At >= Now.Date.AddDays(-7) && e.At < Now.Date);
        item.Count.Should().Be(weekEvents.Count());
        item.Amount.Should().Be(weekEvents.Sum(e => e.Amount));
        r.Text.Should().Contain(item.Count.ToString()).And.Contain("№1182").And.Contain("необычно");
        r.Text.ToLowerInvariant().Should().NotContain("воровств").And.NotContain("украл").And.NotContain("виновен");
    }

    [Fact]
    public void Advisor_json_has_no_customer_fields_and_limits_events()
    {
        var snap = Snapshot(6);
        var dev = CashControlAdvisor.Deviations(snap, Now.Date.AddDays(-6), Now.AddMinutes(1).DateTime, "week").ToJsonString(Relaxed);
        dev.Should().Contain("Айдай");
        var many = new CashControlSnapshot([.. snap.Events, .. Enumerable.Range(0, 60).Select(i => Ev("Айдай", Now.AddHours(-i % 100)))], snap.Tally, []);
        var ev = CashControlAdvisor.Events(many, Now.Date.AddDays(-29), Now.AddMinutes(1).DateTime, "month", null, null);
        ((JsonArray)ev["events"]!).Count.Should().BeLessOrEqualTo(CashControlAdvisor.MaxEvents);
        var all = ev.ToJsonString(Relaxed).ToLowerInvariant();
        all.Should().NotContain("phone").And.NotContain("client").And.NotContain("customer").And.NotContain("телефон");
    }

    private static readonly System.Text.Json.JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static AdvisorToolHost Host(bool moduleOn, bool settingsRight, CashControlSnapshot snap) => new()
    {
        HasPermission = p => p != PosPermissions.ViewSettings || settingsRight,
        CapOn = _ => true,
        CashControlOn = () => moduleOn,
        CashControlData = () => snap,
        Today = () => Now.Date,
    };

    [Fact]
    public async Task Advisor_tools_exist_only_with_the_module_and_the_settings_right()
    {
        var snap = Snapshot(6);
        var names = (AdvisorToolDispatcher d) => d.Declarations().Select(f => f!["name"]!.GetValue<string>()).ToList();
        names(new AdvisorToolDispatcher(Host(false, true, snap))).Should().NotContain(CashControlAdvisor.DeviationsTool);
        names(new AdvisorToolDispatcher(Host(true, false, snap))).Should().NotContain(CashControlAdvisor.DeviationsTool);
        var on = new AdvisorToolDispatcher(Host(true, true, snap));
        names(on).Should().Contain(new[] { CashControlAdvisor.DeviationsTool, CashControlAdvisor.EventsTool });
        (await on.CallAsync(CashControlAdvisor.DeviationsTool, "{\"period\":\"week\"}", default)).Should().Contain("Айдай");
        (await new AdvisorToolDispatcher(Host(true, false, snap)).CallAsync(CashControlAdvisor.DeviationsTool, "{}", default)).Should().StartWith("НЕТ ПРАВА");
        (await new AdvisorToolDispatcher(Host(false, true, snap)).CallAsync(CashControlAdvisor.DeviationsTool, "{}", default)).Should().NotContain("Айдай");
    }

    [Fact]
    public void New_event_kinds_have_texts_in_all_languages_and_weights()
    {
        foreach (var kind in new[] { FraudKinds.VoidAfterPay, FraudKinds.ReturnSoon, FraudKinds.ReturnCashForCard, FraudKinds.DrawerNoSale, FraudKinds.ManualPriceOften, FraudKinds.SameClientDiscount, FraudKinds.OffHoursSale, FraudKinds.CashMismatch })
        {
            FraudKinds.All.Should().Contain(kind);
            FraudKinds.Weight(kind).Should().BeGreaterThan(0, kind);
            FraudText.Title(kind).Should().NotBeNullOrWhiteSpace(kind);
            FraudText.Describe(new FraudEvent { Kind = kind, Cashier = "Айдай", Amount = 100, Value = 3 }).Should().Contain("Айдай");
        }
    }
}
