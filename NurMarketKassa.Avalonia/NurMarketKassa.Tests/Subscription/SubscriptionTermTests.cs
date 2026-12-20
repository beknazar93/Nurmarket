using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.Tests.Subscription;

/// <summary>2026-12-19 (аудит тарифов, п. 2, 5, 7, 8): срок подписки — дата без времени до конца дня по Бишкеку, защита от перевода часов, льгота 3 дня после окончания,
/// единое правило напоминаний 7/3/1, предел офлайна по тарифу. Чистые правила + кэш настроек в памяти (на диск не пишется).</summary>
[Collection("UserPreferences")]
public sealed class SubscriptionTermTests : IDisposable
{
    private static readonly TimeSpan Bishkek = TimeSpan.FromHours(6);

    private readonly string? _savedEnd = UserPreferences.Instance.SubscriptionEndDateRaw;
    private readonly string? _savedServerTime = UserPreferences.Instance.LastServerTimeUtc;
    private readonly int? _savedOfflineDays = UserPreferences.Instance.LastKnownOfflineMaxDays;
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
        SubscriptionTerm.NowOverride = null;
        prefs.SubscriptionEndDateRaw = _savedEnd;
        prefs.LastServerTimeUtc = _savedServerTime;
        prefs.LastKnownOfflineMaxDays = _savedOfflineDays;
        prefs.Language = _savedLanguage;
    }

    private static DateTimeOffset At(int day, int hour, int minute = 0, int month = 12) => new(2026, month, day, hour, minute, 0, Bishkek);

    // ── (а) дата без времени — до конца дня по Бишкеку ──

    [Fact]
    public void ParseEnd_DateOnly_IsEndOfThatDayInBishkek()
    {
        var end = SubscriptionTerm.ParseEnd("2026-12-19")!.Value;

        end.Offset.Should().Be(Bishkek);
        end.Date.Should().Be(new DateTime(2026, 12, 19));
        end.Should().BeAfter(At(19, 23, 59));
        end.Should().BeBefore(At(20, 0));
    }

    [Fact]
    public void ParseEnd_WithTime_IsKeptAsIs_AndGarbageGivesNull()
    {
        SubscriptionTerm.ParseEnd("2026-12-19T10:00:00+06:00").Should().Be(At(19, 10));
        SubscriptionTerm.ParseEnd("not-a-date").Should().BeNull();
        SubscriptionTerm.ParseEnd("  ").Should().BeNull();
        SubscriptionTerm.ParseEnd(null).Should().BeNull();
    }

    [Fact]
    public void DateOnly_EndDate_IsValidAllOfTheLastDay_NotUntilMidnight()
    {
        var end = SubscriptionTerm.ParseEnd("2026-12-19")!.Value;

        var morning = SubscriptionTerm.Compute(end, At(19, 0, 5));
        var evening = SubscriptionTerm.Compute(end, At(19, 23, 30));

        morning.IsExpired.Should().BeFalse();
        morning.InGrace.Should().BeFalse("в последний день подписка ещё действует, не льгота");
        evening.IsExpired.Should().BeFalse();
        evening.InGrace.Should().BeFalse();
        evening.IsNearExpiry.Should().BeTrue("последний день — ступень «1»");
        SubscriptionTerm.Compute(end, At(20, 0, 1)).InGrace.Should().BeTrue("со следующих суток — льгота");
    }

    // ── (в) льгота 3 дня ──

    [Fact]
    public void Grace_LastsThreeDaysAfterEndDay_ThenAccessIsClosed()
    {
        var end = SubscriptionTerm.ParseEnd("2026-12-19")!.Value;

        var d1 = SubscriptionTerm.Compute(end, At(20, 9));
        d1.InGrace.Should().BeTrue();
        d1.IsExpired.Should().BeFalse();
        d1.GraceDaysLeft.Should().Be(3);
        d1.IsNearExpiry.Should().BeFalse("после срока — не «скоро истекает», а льгота");

        SubscriptionTerm.Compute(end, At(21, 9)).GraceDaysLeft.Should().Be(2);
        var last = SubscriptionTerm.Compute(end, At(22, 23, 59));
        last.InGrace.Should().BeTrue("до конца 3-го дня включительно");
        last.GraceDaysLeft.Should().Be(1);

        var closed = SubscriptionTerm.Compute(end, At(23, 0, 1));
        closed.IsExpired.Should().BeTrue();
        closed.InGrace.Should().BeFalse();
        closed.GraceDaysLeft.Should().Be(0);
    }

    [Fact]
    public void Grace_Applies_ToEndDateWithTimeToo()
    {
        var end = At(19, 10);
        SubscriptionTerm.Compute(end, At(19, 12)).InGrace.Should().BeTrue();
        SubscriptionTerm.Compute(end, At(22, 23, 0)).InGrace.Should().BeTrue();
        SubscriptionTerm.Compute(end, At(23, 0, 1)).IsExpired.Should().BeTrue();
    }

    [Fact]
    public void CachedStatus_UsesTermRules_ForDateOnlyEndDate()
    {
        UserPreferences.Instance.SubscriptionEndDateRaw = "2026-12-19";

        SubscriptionTerm.NowOverride = () => At(19, 22);
        CompanyInfoService.GetCachedSubscriptionStatus()!.IsExpired.Should().BeFalse();
        SubscriptionTerm.NowOverride = () => At(21, 12);
        var grace = CompanyInfoService.GetCachedSubscriptionStatus()!;
        grace.InGrace.Should().BeTrue();
        grace.IsExpired.Should().BeFalse();
        SubscriptionTerm.NowOverride = () => At(24, 12);
        CompanyInfoService.GetCachedSubscriptionStatus()!.IsExpired.Should().BeTrue();
    }

    // ── (б) защита от перевода часов ──

    [Fact]
    public void EffectiveNow_NeverGoesBelowTheLastServerTime()
    {
        var server = At(24, 12);
        var rolledBack = At(18, 12);

        SubscriptionTerm.EffectiveNow(rolledBack, server).Should().Be(server);
        SubscriptionTerm.EffectiveNow(At(25, 1), server).Should().Be(At(25, 1), "часы впереди — берём часы");
        SubscriptionTerm.EffectiveNow(rolledBack, null).Should().Be(rolledBack, "серверного времени ещё не было");

        var end = SubscriptionTerm.ParseEnd("2026-12-19")!.Value;
        SubscriptionTerm.Compute(end, rolledBack).IsExpired.Should().BeFalse("если верить часам, подписка ещё идёт");
        SubscriptionTerm.Compute(end, SubscriptionTerm.EffectiveNow(rolledBack, server)).IsExpired.Should().BeTrue("часы назад срок не продлевают");
    }

    [Fact]
    public void NoteServerTime_KeepsOnlyTheLargest()
    {
        var prefs = UserPreferences.Instance;
        prefs.LastServerTimeUtc = null;

        SubscriptionTerm.NoteServerTime(At(20, 10));
        var first = prefs.LastServerTimeUtc;
        first.Should().NotBeNull();

        SubscriptionTerm.NoteServerTime(At(19, 10));
        prefs.LastServerTimeUtc.Should().Be(first, "более раннее время не затирает большее");

        SubscriptionTerm.NoteServerTime(At(21, 10));
        DateTimeOffset.Parse(prefs.LastServerTimeUtc!, null, System.Globalization.DateTimeStyles.None).Should().Be(At(21, 10));
    }

    // ── п. 2: одно правило напоминаний 7/3/1 ──

    [Theory]
    [InlineData(10, false)]
    [InlineData(8, false)]
    [InlineData(7, true)]
    [InlineData(5, true)]
    [InlineData(3, true)]
    [InlineData(1, true)]
    public void NearExpiry_FollowsReminderSteps_7_3_1(int daysAhead, bool near)
    {
        var now = At(10, 12);
        var end = now.AddDays(daysAhead);

        SubscriptionTerm.Compute(end, now).IsNearExpiry.Should().Be(near);
        (BillingAccess.ReminderStep(end, now) > 0).Should().Be(near, "касса и владелец решают по одному правилу");
        (BillingAccess.ExpiryState(end, now) == BillingExpiry.Soon).Should().Be(near);
    }

    [Fact]
    public void ExpiryState_AgreesWithReminderStep_ForEveryDay()
    {
        var now = At(10, 12);
        for (var d = -3; d <= 12; d++)
        {
            var end = now.AddDays(d);
            var expected = BillingAccess.ReminderStep(end, now) switch
            {
                -1 => BillingExpiry.Expired,
                0 => BillingExpiry.Normal,
                _ => BillingExpiry.Soon,
            };
            BillingAccess.ExpiryState(end, now).Should().Be(expected, $"день {d}");
        }
    }

    [Fact]
    public void ReminderInterval_IsLongerForFarSteps()
    {
        BillingAccess.ReminderInterval(7).Should().BeGreaterThan(BillingAccess.ReminderInterval(3));
        BillingAccess.ReminderInterval(3).Should().BeGreaterThan(BillingAccess.ReminderInterval(1));
        BillingAccess.ReminderInterval(-1).Should().Be(BillingAccess.ReminderInterval(1));
    }

    // ── тексты предупреждений: 5 языков ──

    [Fact]
    public void GraceTexts_AreTranslated_AndNameTheDateAndDays()
    {
        var end = SubscriptionTerm.ParseEnd("2026-12-19")!.Value;
        var grace = new List<string>();
        var shift = new List<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            var g = BillingAccess.GraceText(end, 2);
            g.Should().Contain("19.12").And.Contain("2", $"дата и остаток дней ({lang})");
            grace.Add(g);
            shift.Add(BillingAccess.ExpiredOpenShiftText(end));
        }

        grace.Distinct().Should().HaveCount(5);
        shift.Distinct().Should().HaveCount(5);
        UserPreferences.Instance.Language = AppLanguage.Russian;
        BillingAccess.GraceText(end, 2).Should().Be("Подписка закончилась 19.12 — оплатите, осталось 2 дн.");
    }

    // ── п. 8: предел офлайна по тарифу ──

    [Fact]
    public void OfflineLimit_TakenFromPlan_OtherwiseSixtyHours()
    {
        var prefs = UserPreferences.Instance;
        prefs.LastKnownOfflineMaxDays = null;
        OfflineAuthSessionStore.MaxOfflineDuration.Should().Be(TimeSpan.FromHours(60));

        OfflineAuthSessionStore.NoteServerOfflineMaxDays(7);
        OfflineAuthSessionStore.MaxOfflineDuration.Should().Be(TimeSpan.FromDays(7));

        OfflineAuthSessionStore.NoteServerOfflineMaxDays(null);
        OfflineAuthSessionStore.MaxOfflineDuration.Should().Be(TimeSpan.FromHours(60), "тариф предел не задаёт — как раньше");

        OfflineAuthSessionStore.NoteServerOfflineMaxDays(0);
        OfflineAuthSessionStore.MaxOfflineDuration.Should().Be(TimeSpan.FromHours(60));
        OfflineAuthSessionStore.NoteServerOfflineMaxDays(5000);
        OfflineAuthSessionStore.MaxOfflineDuration.Should().Be(TimeSpan.FromHours(60), "нереальное значение — ошибка данных");
    }

    [Fact]
    public void PlanInfo_ParsesOfflineMaxDays_FromPlanOrLimits()
    {
        static PlanInfo? Parse(string json)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return PlanInfo.Parse(doc.RootElement);
        }

        Parse("""{"plan":{"code":"mini","name":"Мини","offline_max_days":3}}""")!.OfflineMaxDays.Should().Be(3);
        Parse("""{"plan":{"code":"mini","name":"Мини","limits":{"max_staff":2,"offline_max_days":14}}}""")!.OfflineMaxDays.Should().Be(14);
        Parse("""{"plan":{"code":"mini","name":"Мини"}}""")!.OfflineMaxDays.Should().BeNull();
        Parse("""{"plan":{"code":"mini","name":"Мини","offline_max_days":0}}""")!.OfflineMaxDays.Should().BeNull();
        Parse("""{"plan":{"code":"mini","name":"Мини","offline_max_days":"3"}}""")!.OfflineMaxDays.Should().BeNull("не число — как нет значения");
    }
}
