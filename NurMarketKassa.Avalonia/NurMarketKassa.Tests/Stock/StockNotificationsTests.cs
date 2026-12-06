using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-03 (задача D, колокольчик программы владельца): группы уведомлений (просрочено / 7 / 30 дней, партии; нет в наличии / заканчивается по минимуму / минус),
/// «прочитано» без повторного шума, работа по сохранённой копии без связи и смена компании.</summary>
[Collection("UserPreferences")]
public sealed class StockNotificationsTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 12, 3);
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "notices-" + Guid.NewGuid().ToString("N")[..8]);
    private string _company = "c-1";

    public StockNotificationsTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        Directory.CreateDirectory(_dir);
        StockNotificationCenter.PathOverride = Path.Combine(_dir, "owner-notifications.json");
    }

    public void Dispose()
    {
        StockNotificationCenter.PathOverride = null;
        UserPreferences.Instance.Language = _lang;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private StockNotificationCenter Center() => new(() => _company);

    private static CatalogProductTileVm P(string id, string title, double qty, double? min = null, string? kind = null)
    {
        var t = new CatalogProductTileVm(id, title, "10.00 сом", false) { Unit = "шт" };
        if (kind is not null)
            t.Kind = kind;
        t.MinQuantity = min;
        t.Quantity = qty;
        return t;
    }

    private static StockExpiringRow Row(string id, int days, double qty = 5, string batch = "", string lot = "") =>
        new(id, "Товар " + id, Today.AddDays(days), days, days < 0, qty, batch, lot);

    [Fact]
    public void Expiry_SplitsByDays_KeepsBatches_SkipsEmptyAndFar()
    {
        var list = StockNotifications.Expiry(
            [Row("a", -2, batch: "b1", lot: "L-1"), Row("a", 0, batch: "b2"), Row("b", 7), Row("c", 8), Row("d", 30), Row("e", 31), Row("f", -1, qty: 0)], Today);

        list.Select(n => (n.ProductId, n.Kind)).Should().Equal(
            ("a", StockNoticeKind.Expired), ("a", StockNoticeKind.Expiring7), ("b", StockNoticeKind.Expiring7),
            ("c", StockNoticeKind.Expiring30), ("d", StockNoticeKind.Expiring30));
        StockNotifications.Details(list[0]).Should().Contain("Партия № L-1").And.Contain("просрочен с 01.12.2026").And.Contain("остаток 5");
        StockNotifications.Count(list).ExpiryProducts.Should().Be(4, "товар с двумя партиями считается один раз");
    }

    [Fact]
    public void Expiry_DaysAreCountedFromToday_SavedCopyMovesBetweenGroups()
    {
        var row = Row("a", 3);
        StockNotifications.Expiry([row], Today).Single().Kind.Should().Be(StockNoticeKind.Expiring7);
        StockNotifications.Expiry([row], Today.AddDays(4)).Single().Kind.Should().Be(StockNoticeKind.Expired);
    }

    /// <summary>2026-12-03 (живая проверка: «Склад» 229, колокольчик 228): один счёт «заканчивается» — услуга с малым «остатком» не в счёт ни там, ни там.</summary>
    [Fact]
    public void RunningLow_SameCountOnWarehouseAnalyticsAndBell()
    {
        var products = new[] { P("low", "Мало", 3, min: 5), P("nomin", "Без минимума", 3), P("many", "Много", 50, min: 5), P("zero", "Ноль", 0, min: 5), P("srv", "Доставка", 1, min: 5, kind: "service") };

        var bell = StockNotifications.Count(StockNotifications.Stock(products)).Low;
        bell.Should().Be(1);
        products.Count(p => p.IsRunningLow).Should().Be(bell, "«Склад»");
        StockAnalytics.Build(products, true).Low.Should().Be(bell, "«Аналитика склада»");
    }

    [Fact]
    public void Stock_UsesMinimumQuantityOnly_AndSeparatesMinus()
    {
        var list = StockNotifications.Stock(
        [
            P("neg", "Минус", -2), P("zero", "Ноль", 0), P("low", "Мало", 9.5, min: 10), P("nomin", "Без минимума", 1),
            P("min", "С минимумом", 40, min: 50), P("okmin", "Минимум 2", 5, min: 2), P("srv", "Услуга", 0, kind: "service"),
        ]);

        list.Select(n => (n.ProductId, n.Kind)).Should().Equal(
            ("neg", StockNoticeKind.Negative), ("zero", StockNoticeKind.OutOfStock), ("min", StockNoticeKind.Low), ("low", StockNoticeKind.Low));
        list.Single(n => n.ProductId == "min").Threshold.Should().Be(50);
        var counts = StockNotifications.Count(list);
        counts.Low.Should().Be(2);
        counts.OutOfStock.Should().Be(2, "«Нет в наличии» — как на «Складе»: ноль и меньше");
    }

    [Fact]
    public void Read_StaysQuiet_UntilItemLeavesAndReturns_AndSurvivesRestart()
    {
        var low = P("p1", "Сахар", 3, min: 5);
        var center = Center();
        center.Refresh([low], null, null, Today).Unread.Should().Be(1);
        center.MarkAllRead().Unread.Should().Be(0);
        center.Refresh([low], null, null, Today).Unread.Should().Be(0, "повторно не шумит");
        Center().Refresh([low], null, null, Today).Unread.Should().Be(0, "отметка сохранена на диске");
        Center().Refresh([], null, null, Today).Notices.Should().BeEmpty("каталог ещё не загружен");
        Center().Refresh([low], null, null, Today).Unread.Should().Be(0, "пустой каталог отметки не стирает");

        low.Quantity = 0; // стало хуже — новое уведомление
        center.Refresh([low], null, null, Today).Unread.Should().Be(1);
        center.MarkAllRead();
        low.Quantity = 100; // пополнили
        center.Refresh([low], null, null, Today).Notices.Should().BeEmpty();
        low.Quantity = 0;
        center.Refresh([low], null, null, Today).Unread.Should().Be(1, "после пополнения нехватка — снова новость");
    }

    [Fact]
    public void Expiry_SavedCopyUsedOffline_WithItsTime_AndEscalationNotifiesAgain()
    {
        var at = new DateTime(2026, 12, 3, 4, 0, 0, DateTimeKind.Utc);
        var first = Center().Refresh([], [Row("a", 10, batch: "b1")], at, Today);
        first.Unread.Should().Be(1);
        var center = Center();
        center.MarkRead(center.Refresh([], null, null, Today).Notices);

        var offline = Center().Refresh([], null, null, Today);
        offline.ExpiryAtUtc.Should().Be(at, "без связи — сохранённая копия с её временем");
        offline.Notices.Single().Kind.Should().Be(StockNoticeKind.Expiring30);
        offline.Unread.Should().Be(0);

        var later = Center().Refresh([], null, null, Today.AddDays(5));
        later.Notices.Single().Kind.Should().Be(StockNoticeKind.Expiring7);
        later.Unread.Should().Be(1, "перешло в «за 7 дней» — напомнить ещё раз");
    }

    [Fact]
    public void OtherCompany_DoesNotSeeReadMarksOrSavedExpiry()
    {
        var center = Center();
        var low = P("p1", "Сахар", 3, min: 5);
        center.Refresh([low], [Row("a", 1)], DateTime.UtcNow, Today);
        center.MarkAllRead().Unread.Should().Be(0);

        _company = "c-2";
        var other = center.Refresh([low], null, null, Today);
        other.ExpiryLoaded.Should().BeFalse("сроки прежней компании не показываются");
        other.Notices.Single().Kind.Should().Be(StockNoticeKind.Low);
        other.Unread.Should().Be(1);
    }

    // 2026-12-05: /ostatki — то же правило; ответ сервера с товаром вне правила (preset не применён) не показывается.
    [Fact]
    public void TelegramLowStock_ServerRowsOutsideRule_AreRejected()
    {
        static List<System.Text.Json.JsonElement> Rows(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();

        TelegramBotPollingService.BuildLowStockFromServer(Rows("""[{"name":"Сахар","quantity":"3","minimum_quantity":"5","unit":"кг"}]"""), 1)
            .Should().Contain("Сахар — 3 кг");
        TelegramBotPollingService.BuildLowStockFromServer(Rows("""[{"name":"Хлеб","quantity":"0","minimum_quantity":"5"}]"""), 1).Should().BeNull("нулевые — «нет в наличии»");
        TelegramBotPollingService.BuildLowStockFromServer(Rows("""[{"name":"Соль","quantity":"3","minimum_quantity":null}]"""), 1).Should().BeNull("без минимума");
        TelegramBotPollingService.BuildLowStockFromServer(Rows("[]"), 0).Should().Contain("Товаров ниже минимального остатка нет");
    }

    [Fact]
    public void Store_IsRegisteredAsCompanyData()
    {
        CompanyStoreRegistry.CompanyItems.Should().Contain(StockNotificationCenter.FileName).And.Contain(StockNotificationCenter.FileName + ".bak");
    }

    [Fact]
    public void ParseExpiring_KeepsBatchAndLot()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"results":[{"batch_id":"b-7","product_id":"p","name":"Нан","remaining":"2","expires_at":"2026-12-05","lot_no":"A12"}]}""");
        var rows = ServerStock.ParseExpiring(doc.RootElement, Today)!;
        rows.Single().BatchId.Should().Be("b-7");
        rows.Single().LotNo.Should().Be("A12");
    }
}
