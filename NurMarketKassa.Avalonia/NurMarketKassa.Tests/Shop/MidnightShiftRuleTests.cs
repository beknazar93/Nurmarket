using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Subscription;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-11-28 (решение владельца: «в продуктовом закрытие смены в 23:59 по часам ПК, сама, с предупреждением за 2 минуты, а если нет движения — не закрывай»):
/// чистое правило MidnightShiftRule, определение «было ли движение» (ShiftMovement), настройка с обратной совместимостью и тексты на 5 языках.</summary>
[Collection("UserPreferences")]
public sealed class MidnightShiftRuleTests
{
    private static readonly DateTime Day = new(2026, 11, 28);
    private static DateTime At(int h, int m, int s = 0, int dayShift = 0) => Day.AddDays(dayShift).AddHours(h).AddMinutes(m).AddSeconds(s);

    private static readonly DateTime OpenedMorning = At(9, 0);

    // ── предупреждение: с 23:57:00 ────────────────────────────────────────────────

    [Theory]
    [InlineData(23, 56, 59, false)]
    [InlineData(23, 57, 0, true)]
    [InlineData(23, 58, 30, true)]
    [InlineData(23, 58, 59, true)]
    public void Warn_StartsExactlyTwoMinutesBeforeClose(int h, int m, int s, bool expectedWarn)
    {
        MidnightShiftRule.ShouldWarn(At(h, m, s), OpenedMorning, hasMovement: true, enabled: true).Should().Be(expectedWarn);
    }

    [Fact]
    public void Warn_TimeLeftCountsDownToClose()
    {
        MidnightShiftRule.Evaluate(At(23, 57), OpenedMorning, true, true).TimeLeft.Should().Be(TimeSpan.FromMinutes(2));
        MidnightShiftRule.Evaluate(At(23, 58, 30), OpenedMorning, true, true).TimeLeft.Should().Be(TimeSpan.FromSeconds(30));
        MidnightShiftRule.TimeLeft(At(23, 58), OpenedMorning).Should().Be(TimeSpan.FromMinutes(1));
        MidnightShiftRule.CloseAt(OpenedMorning).Should().Be(At(23, 59));
        MidnightShiftRule.WarnFrom(OpenedMorning).Should().Be(At(23, 57));
    }

    // ── закрытие: 23:59:00, а не 00:00 ────────────────────────────────────────────

    [Fact]
    public void Close_At2359_WithMovement_AfterWarning()
    {
        var warnedAt = At(23, 57, 1);
        MidnightShiftRule.ShouldAutoClose(At(23, 58, 59), hasMovement: true, OpenedMorning, enabled: true, warnedAt).Should().BeFalse("ещё минута");
        MidnightShiftRule.ShouldAutoClose(At(23, 59), hasMovement: true, OpenedMorning, enabled: true, warnedAt).Should().BeTrue();
        MidnightShiftRule.ShouldAutoClose(At(0, 0, 0, dayShift: 1), hasMovement: true, OpenedMorning, enabled: true, warnedAt).Should().BeTrue("повтор после неудачи или поздний такт — всё ещё «закрыть»");
        MidnightShiftRule.ShouldWarn(At(23, 59), OpenedMorning, true, true, warnedAt).Should().BeFalse("в 23:59 — уже закрытие, не предупреждение");
    }

    [Fact]
    public void NoMovement_NeverWarnsNorCloses()
    {
        foreach (var now in new[] { At(23, 57), At(23, 58, 30), At(23, 59), At(0, 5, 0, 1) })
        {
            MidnightShiftRule.ShouldWarn(now, OpenedMorning, hasMovement: false, enabled: true, At(23, 57)).Should().BeFalse();
            MidnightShiftRule.ShouldAutoClose(now, hasMovement: false, OpenedMorning, enabled: true, At(23, 57)).Should().BeFalse("нет движения — смену не закрывать");
        }
    }

    [Fact]
    public void Disabled_NeverWarnsNorCloses()
    {
        MidnightShiftRule.ShouldWarn(At(23, 58), OpenedMorning, true, enabled: false).Should().BeFalse();
        MidnightShiftRule.ShouldAutoClose(At(23, 59), true, OpenedMorning, enabled: false, At(23, 57)).Should().BeFalse();
    }

    [Theory]
    [InlineData(null, true, true)]   // по умолчанию в «Продуктовом» — включено
    [InlineData(true, true, true)]
    [InlineData(false, true, false)] // владелец выключил
    [InlineData(null, false, false)] // другая сфера — правило не действует
    [InlineData(true, false, false)] // даже если когда-то было включено — вне «Продуктового» молчит
    public void IsEnabled_GroceryOnly_DefaultOn(bool? preference, bool grocery, bool expected)
    {
        MidnightShiftRule.IsEnabled(preference, grocery).Should().Be(expected);
    }

    // ── граница суток: смена после предупреждения — уже следующие сутки ─────────────

    [Fact]
    public void ShiftOpenedAfterMidnight_BelongsToNextDay_NotClosedNow()
    {
        var openedAfterMidnight = At(0, 30, 0, dayShift: 1);
        MidnightShiftRule.CloseAt(openedAfterMidnight).Should().Be(At(23, 59, 0, dayShift: 1));
        MidnightShiftRule.ShouldAutoClose(At(0, 31, 0, dayShift: 1), true, openedAfterMidnight, true, null).Should().BeFalse();
        MidnightShiftRule.ShouldWarn(At(12, 0, 0, dayShift: 1), openedAfterMidnight, true, true).Should().BeFalse();
    }

    [Fact]
    public void ShiftReopenedInsideWarning_IsNextDaysShift_NotClosedAgainAt2359()
    {
        // кассир послушался: закрыл и открыл заново в 23:58 — эту смену в 23:59 не закрываем, она закроется только в 23:59 следующего дня
        var reopened = At(23, 58);
        MidnightShiftRule.CloseAt(reopened).Should().Be(At(23, 59, 0, dayShift: 1));
        MidnightShiftRule.ShouldWarn(At(23, 58, 30), reopened, true, true).Should().BeFalse();
        MidnightShiftRule.ShouldAutoClose(At(23, 59, 10), true, reopened, true, null).Should().BeFalse();
        // а смена, открытая за секунду до начала предупреждения, ещё сегодняшняя
        MidnightShiftRule.CloseAt(At(23, 56, 59)).Should().Be(At(23, 59));
    }

    [Fact]
    public void ShiftOpenedRightAfterCloseTime_BelongsToNextDay()
    {
        MidnightShiftRule.CloseAt(At(23, 59, 30)).Should().Be(At(23, 59, 0, dayShift: 1));
        MidnightShiftRule.ShouldAutoClose(At(23, 59, 45), true, At(23, 59, 30), true, null).Should().BeFalse();
    }

    // ── касса была выключена в 23:59 ─────────────────────────────────────────────

    [Fact]
    public void StartupAfterClose_WithMovement_WarnsTwoMinutesFromDetection_ThenCloses()
    {
        var opened = At(9, 0);                         // смена с прошлых суток
        var detected = At(8, 0, 0, dayShift: 1);       // касса включена утром
        var first = MidnightShiftRule.Evaluate(detected, opened, hasMovement: true, enabled: true, warnedAt: null);
        first.Phase.Should().Be(MidnightShiftPhase.Warn);
        first.TimeLeft.Should().Be(TimeSpan.FromMinutes(2));

        MidnightShiftRule.Evaluate(detected.AddSeconds(90), opened, true, true, detected).Phase.Should().Be(MidnightShiftPhase.Warn);
        MidnightShiftRule.Evaluate(detected.AddSeconds(90), opened, true, true, detected).TimeLeft.Should().Be(TimeSpan.FromSeconds(30));
        MidnightShiftRule.Evaluate(detected.AddMinutes(2), opened, true, true, detected).Phase.Should().Be(MidnightShiftPhase.Close);
    }

    [Fact]
    public void StartupAfterClose_WithoutMovement_DoesNothing()
    {
        MidnightShiftRule.Evaluate(At(8, 0, 0, 1), At(9, 0), hasMovement: false, enabled: true, warnedAt: null).Phase.Should().Be(MidnightShiftPhase.None);
    }

    [Fact]
    public void MovementAppearsAfterClose_GetsTwoMinutesWarningFirst()
    {
        // до 23:59 движения не было (предупреждения не показывали), потом продажа в 23:59:30 — сначала отсчёт, потом закрытие
        var detected = At(23, 59, 30);
        MidnightShiftRule.Evaluate(detected, OpenedMorning, true, true, null).Phase.Should().Be(MidnightShiftPhase.Warn);
        MidnightShiftRule.Evaluate(detected.AddMinutes(2), OpenedMorning, true, true, detected).Phase.Should().Be(MidnightShiftPhase.Close);
    }

    // ── что считается движением ───────────────────────────────────────────────────

    [Fact]
    public void Movement_NothingAtAll_IsFalse()
    {
        ShiftMovement.HasMovement(0, 0m, 100m, 100m, 0, new Dictionary<string, double>(), 0m, 0m).Should().BeFalse();
        ShiftMovement.HasMovement(null, null, null, null, 0, null, 0m, 0m).Should().BeFalse();
        // только списание товара со склада — деньги ящика не двигались
        ShiftMovement.HasMovement(null, null, null, null, 0, new Dictionary<string, double> { [ShiftEventsStore.KindWriteOff] = 50 }, 0m, 0m).Should().BeFalse();
    }

    [Fact]
    public void Movement_SaleReturnDepositWithdrawalDebtPayment_AreMovement()
    {
        ShiftMovement.HasMovement(3, 450m, 100m, 550m, 0, null, 0m, 0m).Should().BeTrue("продажи на сервере");
        ShiftMovement.HasMovement(null, null, null, null, 1, null, 0m, 0m).Should().BeTrue("продажа в журнале или очереди кассы");
        ShiftMovement.HasMovement(null, null, null, null, 0, new Dictionary<string, double> { [ShiftEventsStore.KindReturn] = 40 }, 0m, 0m).Should().BeTrue("возврат");
        ShiftMovement.HasMovement(null, null, null, null, 0, new Dictionary<string, double> { [ShiftEventsStore.KindDebtPayment] = 40 }, 0m, 0m).Should().BeTrue("оплата долга наличными");
        ShiftMovement.HasMovement(null, null, null, null, 0, new Dictionary<string, double> { [ShiftEventsStore.KindDebtPaymentNonCash] = 40 }, 0m, 0m).Should().BeTrue("оплата долга безналом");
        ShiftMovement.HasMovement(null, null, null, null, 0, null, 500m, 0m).Should().BeTrue("внесение");
        ShiftMovement.HasMovement(null, null, null, null, 0, null, 0m, 200m).Should().BeTrue("изъятие");
        ShiftMovement.HasMovement(null, null, null, null, 0, new Dictionary<string, double> { [ShiftEventsStore.KindExpense] = 200 }, 0m, 0m).Should().BeTrue("расход");
        ShiftMovement.HasMovement(null, null, 100m, 250m, 0, null, 0m, 0m).Should().BeTrue("сервер знает о деньгах, которых касса не видела");
        ShiftMovement.HasMovement(0, 0m, 100m, 100m, 0, null, 0m, 0m, pendingCashDelta: -30m).Should().BeTrue("возврат без связи ещё не ушёл на сервер");
    }

    // ── настройка: необязательное поле, обновление ничего не меняет ───────────────

    [Fact]
    public void Preference_IsOptionalNullable_AndNotWrittenWhenUntouched()
    {
        var prop = typeof(UserPreferences).GetProperty(nameof(UserPreferences.ShiftAutoCloseMidnight))!;
        prop.PropertyType.Should().Be(typeof(bool?));
        new UserPreferences().ShiftAutoCloseMidnight.Should().BeNull("по умолчанию — не задано: у существующих настроек поля нет, поведение решает правило (ВКЛ только в «Продуктовом»)");
    }

    [Fact]
    public void GroceryShopFlag_IsStrict_OnlyPlainGroceryProfile()
    {
        var prefs = UserPreferences.Instance;
        var oldSphere = prefs.MarketSphere;
        var oldDetail = prefs.MarketSphereDetail;
        try
        {
            prefs.MarketSphere = MarketSpheres.Grocery;
            prefs.MarketSphereDetail = null;
            MarketSpheres.IsGroceryShop.Should().BeTrue();
            prefs.MarketSphereDetail = HardwareProfile.HozmagId;
            MarketSpheres.IsGroceryShop.Should().BeFalse("Хозмаг с базой grocery продуктовым не считается");
            prefs.MarketSphereDetail = BazaarProfile.Id;
            MarketSpheres.IsGroceryShop.Should().BeFalse("Базар тоже");
            prefs.MarketSphereDetail = null;
            prefs.MarketSphere = MarketSpheres.Clothing;
            MarketSpheres.IsGroceryShop.Should().BeFalse();
        }
        finally
        {
            prefs.MarketSphere = oldSphere;
            prefs.MarketSphereDetail = oldDetail;
        }
    }

    // ── тексты на 5 языках ────────────────────────────────────────────────────────

    [Fact]
    public void Texts_AreFilledInAllFiveLanguages_WarningNamesTimeAndAction()
    {
        var prefs = UserPreferences.Instance;
        var old = prefs.Language;
        try
        {
            var seen = new HashSet<string>();
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                prefs.Language = lang;
                var warn = MidnightShiftTexts.Warning(TimeSpan.FromSeconds(95), overdue: false);
                warn.Should().Contain("23:59").And.Contain("1:35", $"{lang}: время закрытия и отсчёт");
                var overdue = MidnightShiftTexts.Warning(TimeSpan.FromSeconds(95), overdue: true);
                overdue.Should().Contain("1:35");
                var closed = MidnightShiftTexts.Closed(new DateTime(2026, 11, 28, 23, 59, 3));
                var closedEmpty = MidnightShiftTexts.Closed(new DateTime(2026, 11, 28, 23, 59, 3), cartKept: false);
                closed.Should().Contain("23:59");
                closedEmpty.Should().Contain("23:59").And.NotBe(closed, $"{lang}: 2026-12-05 — при пустой корзине про чек не пишем");
                closedEmpty.Length.Should().BeLessThan(closed.Length);
                foreach (var text in new[] { warn, overdue, MidnightShiftTexts.Failed(), MidnightShiftTexts.SettingTitle(), MidnightShiftTexts.SettingToggle(), MidnightShiftTexts.SettingHint() })
                    text.Should().NotBeNullOrWhiteSpace();
                seen.Add(warn);
            }
            seen.Count.Should().Be(5, "пять разных переводов предупреждения");
        }
        finally
        {
            prefs.Language = old;
        }
    }

    [Fact]
    public void Warning_RussianText_SaysCloseAndReopen()
    {
        var prefs = UserPreferences.Instance;
        var old = prefs.Language;
        try
        {
            prefs.Language = AppLanguage.Russian;
            MidnightShiftTexts.Warning(TimeSpan.FromMinutes(2), overdue: false).Should().StartWith("Закройте смену и откройте заново — в 23:59 смена закроется сама");
        }
        finally
        {
            prefs.Language = old;
        }
    }

    // ── предупреждения по новому правилу сервера (23:59, смены без действий; ответ бэкенда 28.11): за 30, 15 и 5 минут ───────

    [Theory]
    [InlineData(-31 * 60, ShiftAgeLevel.None)]   // раньше чем за 30 минут — молчим
    [InlineData(-30 * 60, ShiftAgeLevel.Yellow)] // 23:29:00
    [InlineData(-16 * 60, ShiftAgeLevel.Yellow)]
    [InlineData(-15 * 60, ShiftAgeLevel.Late)]   // 23:44:00
    [InlineData(-6 * 60, ShiftAgeLevel.Late)]
    [InlineData(-5 * 60, ShiftAgeLevel.Red)]     // 23:54:00
    [InlineData(-1, ShiftAgeLevel.Red)]
    [InlineData(0, ShiftAgeLevel.None)]          // срок наступил, смена жива (были действия) — предупреждать больше не о чем
    [InlineData(300, ShiftAgeLevel.None)]
    public void LevelForClose_ThirtyFifteenFiveMinutesBeforeClose(int secondsFromClose, ShiftAgeLevel expected)
    {
        var closeAt = new DateTime(2026, 11, 28, 23, 59, 0);
        ShiftAgeWarning.LevelForClose(closeAt, closeAt.AddSeconds(secondsFromClose)).Should().Be(expected);
    }

    [Fact]
    public void DefaultCloseAt_IsTodayAt2359_OrTomorrowAfterIt()
    {
        ShiftAgeWarning.DefaultCloseAt(new DateTime(2026, 11, 28, 9, 0, 0)).Should().Be(new DateTime(2026, 11, 28, 23, 59, 0));
        ShiftAgeWarning.DefaultCloseAt(new DateTime(2026, 11, 28, 23, 58, 59)).Should().Be(new DateTime(2026, 11, 28, 23, 59, 0));
        ShiftAgeWarning.DefaultCloseAt(new DateTime(2026, 11, 28, 23, 59, 0)).Should().Be(new DateTime(2026, 11, 29, 23, 59, 0));
        ShiftAgeWarning.DefaultCloseAt(new DateTime(2026, 11, 29, 0, 5, 0)).Should().Be(new DateTime(2026, 11, 29, 23, 59, 0));
    }

    [Fact]
    public void CloseWarning_Text_NamesTimeAndAction_InAllFiveLanguages()
    {
        var prefs = UserPreferences.Instance;
        var old = prefs.Language;
        try
        {
            var seen = new HashSet<string>();
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                prefs.Language = lang;
                var text = MidnightShiftTexts.CloseWarning(new DateTime(2026, 11, 28, 23, 59, 0));
                text.Should().Contain("23:59", $"{lang}: время закрытия");
                seen.Add(text);
            }
            seen.Count.Should().Be(5);
            prefs.Language = AppLanguage.Russian;
            MidnightShiftTexts.CloseWarning(new DateTime(2026, 11, 28, 23, 59, 0)).Should().Be("Смена закроется в 23:59, если не будет действий. Сдайте отчёт или закройте смену");
        }
        finally
        {
            prefs.Language = old;
        }
    }
}

/// <summary>2026-11-28 (ответ бэкенда): auto_close_at карточки смены читается как необязательное поле — строка (срок), null (сервер смену не закроет) или нет поля (старый сервер).</summary>
[Collection("Wave5Database")]
public sealed class ServerAutoCloseCardTests
{
    public class CardProxy : DispatchProxy
    {
        public static string Json = "{}";

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;
            if (targetMethod.Name == nameof(IShiftApiService.ConstructionShiftGetAsync))
                return Task.FromResult(JsonDocument.Parse(Json).RootElement.Clone());
            var rt = targetMethod.ReturnType;
            if (rt == typeof(Task))
                return Task.CompletedTask;
            if (rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = rt.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, new[] { inner.IsValueType ? Activator.CreateInstance(inner) : null });
            }
            return rt.IsValueType && rt != typeof(void) ? Activator.CreateInstance(rt) : null;
        }
    }

    [Theory]
    [InlineData("""{"id":"s","opened_at":"2026-11-28T08:00:00+06:00","auto_close_at":"2026-11-29T08:00:00+06:00"}""", true, true)]
    [InlineData("""{"id":"s","opened_at":"2026-11-28T08:00:00+06:00","auto_close_at":null}""", true, false)]
    [InlineData("""{"id":"s","opened_at":"2026-11-28T08:00:00+06:00"}""", false, false)]
    public async Task Card_AutoCloseAt_ReadWhenPresent(string json, bool known, bool hasTime)
    {
        var oldShift = PosApp.ActiveShiftId;
        var id = "card-shift-" + Guid.NewGuid().ToString("N");
        PosApp.ActiveShiftId = id;
        CardProxy.Json = json;
        try
        {
            var api = DispatchProxy.Create<IShiftApiService, CardProxy>();
            var service = new ShiftStateService(api, DispatchProxy.Create<IAutonomousAuthService, StartupShiftTests.NotAutonomous>());
            var opened = await service.GetActiveShiftOpenedAtAsync();
            opened.Should().NotBeNull();
            ShiftAgeWarning.ServerCloseKnown(id).Should().Be(known);
            (ShiftAgeWarning.ServerCloseTime(id) is not null).Should().Be(hasTime);
            ShiftAgeWarning.ServerCloseKnown("another-shift").Should().BeFalse("срок относится только к запомненной смене");
        }
        finally
        {
            PosApp.ActiveShiftId = oldShift;
            ShiftAgeWarning.Remember(null, null);
        }
    }

    [Fact]
    public void CloseAtFor_UsesServerAutoCloseAt_NullMeansNoWarning_NoFieldMeansTodayAt2359()
    {
        var now = new DateTime(2026, 11, 28, 23, 40, 0);
        var id = "age-shift-" + Guid.NewGuid().ToString("N");
        try
        {
            ShiftAgeWarning.Remember(id, new DateTime(2026, 11, 28, 9, 0, 0)); // карточка без поля auto_close_at
            ShiftAgeWarning.CloseAtFor(id, now).Should().Be(new DateTime(2026, 11, 28, 23, 59, 0), "поля нет — сегодня 23:59 по часам ПК");

            ShiftAgeWarning.Remember(id, new DateTime(2026, 11, 28, 9, 0, 0), new DateTime(2026, 11, 28, 23, 59, 0), serverCloseKnown: true);
            ShiftAgeWarning.CloseAtFor(id, now).Should().Be(new DateTime(2026, 11, 28, 23, 59, 0), "срок от сервера");
            ShiftAgeWarning.Remember(id, new DateTime(2026, 11, 28, 9, 0, 0), new DateTime(2026, 11, 28, 20, 0, 0), serverCloseKnown: true);
            ShiftAgeWarning.CloseAtFor(id, now).Should().Be(new DateTime(2026, 11, 28, 23, 59, 0), "срок сервера прошёл, а смена жива (были действия) — идёт до следующей полуночи, берём ближайшие 23:59");

            ShiftAgeWarning.Remember(id, new DateTime(2026, 11, 28, 9, 0, 0), null, serverCloseKnown: true);
            ShiftAgeWarning.CloseAtFor(id, now).Should().BeNull("auto_close_at = null: серверное автозакрытие компании выключено — предупреждать не о чем");
            ShiftAgeWarning.CloseAtFor("другая смена", now).Should().Be(new DateTime(2026, 11, 28, 23, 59, 0), "про другую смену ничего не известно — сегодня 23:59");
        }
        finally
        {
            ShiftAgeWarning.Remember(null, null);
        }
    }

    [Fact]
    public void RememberAndGet_PublicApiUnchanged_OpenedAtIsKeptPerShift()
    {
        var id = "api-shift-" + Guid.NewGuid().ToString("N");
        try
        {
            var opened = new DateTime(2026, 11, 28, 9, 4, 0);
            ShiftAgeWarning.Remember(id, opened); // так вызывают ReceiptHistoryService и CustomerReturnJournals
            ShiftAgeWarning.Get(id).Should().Be(opened);
            ShiftAgeWarning.Get("другая").Should().BeNull();
        }
        finally
        {
            ShiftAgeWarning.Remember(null, null);
        }
    }
}
