using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-19 (ТЗ «ИИ-закупщик», тесты приёмки 8.9–8.12 с числами из ТЗ): SupplierPriceBook (приходы + ручные цены), сравнение поставщиков и PurchasePriceWatch
/// (порог, ползучий рост, наценка). Время фиксировано (19.12.2026). Файлы — только во временной папке теста; без сети и боевых данных.</summary>
[Collection("UserPreferences")]
public sealed class ProcurementPricesTests
{
    private static readonly DateTime Today = new(2026, 12, 19, 15, 0, 0);

    private static ProcurementSettings Settings()
    {
        var s = new ProcurementSettings();
        s.Normalize();
        return s;
    }

    private static SupplierReceipt Receipt(string id, string supplierId, string supplierName, DateTime at, params (string ProductId, string Name, double Qty, double Price)[] lines) =>
        new(id, supplierId, supplierName, "", at, lines.Length, lines.Sum(l => l.Qty * l.Price), 0,
            lines.Select((l, i) => new SupplierReceiptLine(id + "-" + i, l.ProductId, l.Name, "", l.Qty, l.Price, 0, "шт")).ToList());

    private static SupplierPriceBook BookWith(params SupplierReceipt[] receipts)
    {
        var book = new SupplierPriceBook();
        book.AddReceipts(receipts, Today);
        return book;
    }

    // ───────────── книга цен ─────────────

    [Fact]
    public void Book_adds_only_new_receipts_skips_quick_old_and_bad_lines()
    {
        var r1 = Receipt("r1", "A", "Ата-Тех", new DateTime(2026, 12, 10), ("sugar", "Сахар", 4, 2650));
        var book = new SupplierPriceBook();
        book.AddReceipts(new[] { r1 }, Today).Should().Be(1);
        book.AddReceipts(new[] { r1 }, Today).Should().Be(0, "тот же приход второй раз не учитывается");
        book.AddReceipts(new[]
        {
            Receipt("old", "A", "Ата-Тех", Today.AddDays(-200), ("sugar", "Сахар", 1, 2000)),   // старше 180 дней
            Receipt("bad", "A", "Ата-Тех", new DateTime(2026, 12, 11), ("sugar", "Сахар", 1, 0), ("tea", "Чай", 0, 50)),
            r1 with { Id = "quick", Kind = "quick" },
        }, Today).Should().Be(0);
        book.LastReceiptAt.Should().Be(new DateTime(2026, 12, 10));
    }

    [Fact]
    public void Book_saves_and_loads_from_own_folder_and_remembers_receipt_ids()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nm-proc-book-" + Guid.NewGuid().ToString("N"));
        try
        {
            var book = SupplierPriceBook.Open("comp1", dir);
            book.AddReceipts(new[] { Receipt("r1", "A", "Ата-Тех", new DateTime(2026, 12, 10), ("sugar", "Сахар", 4, 2650)) }, Today);
            book.SetManual("sugar", "Сахар", "B", "Сахар-Опт", 2500, new DateTime(2026, 12, 15));
            book.Save();
            var again = SupplierPriceBook.Open("comp1", dir);
            again.Count.Should().Be(2);
            again.AddReceipts(new[] { Receipt("r1", "A", "Ата-Тех", new DateTime(2026, 12, 10), ("sugar", "Сахар", 4, 2650)) }, Today).Should().Be(0);
            SupplierPriceBook.Open("other", dir).Count.Should().Be(0, "у каждой компании свой файл");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { /* не критично */ }
        }
    }

    [Fact]
    public void Manual_price_is_valid_30_days_receipt_price_60_days()
    {
        var book = BookWith(Receipt("r1", "A", "Ата-Тех", Today.AddDays(-50), ("sugar", "Сахар", 1, 2650)));
        book.SetManual("sugar", "Сахар", "B", "Сахар-Опт", 2500, Today.AddDays(-35));
        var offers = book.Offers("sugar", Today, Settings());
        offers.Single(o => o.SupplierId == "A").IsFresh.Should().BeTrue("приход 50 дней назад ≤ 60");
        offers.Single(o => o.SupplierId == "B").IsFresh.Should().BeFalse("ручная цена 35 дней назад > 30");
        book.SetManual("sugar", "Сахар", "B", "Сахар-Опт", 2490, Today.AddDays(-10));
        book.Offers("sugar", Today, Settings()).Single(o => o.SupplierId == "B").Price.Should().Be(2490, "свежая ручная цена вытесняет старую");
    }

    [Fact]
    public void Average90_is_mean_of_receipt_lines_in_90_days()
    {
        var book = BookWith(
            Receipt("a", "A", "А", Today.AddDays(-80), ("p", "Т", 1, 100)),
            Receipt("b", "A", "А", Today.AddDays(-40), ("p", "Т", 1, 110)),
            Receipt("c", "B", "Б", Today.AddDays(-20), ("p", "Т", 1, 120)),
            Receipt("d", "A", "А", Today.AddDays(-120), ("p", "Т", 1, 500)));
        book.Average90("p", "A", Today).Should().Be(105);
        book.Average90("p", null, Today).Should().Be(110);
    }

    // ───────────── 8.9 сравнение ─────────────

    private static SupplierPriceBook Sugar(DateTime bPriceAt) => BookWith(
        Receipt("a", "A", "Ата-Тех", new DateTime(2026, 12, 10), ("sugar", "Сахар", 4, 2650)),
        Receipt("b", "B", "Сахар-Опт", bPriceAt, ("sugar", "Сахар", 4, 2520)));

    private static readonly PriceCompareLine SugarLine = new("sugar", "Сахар", 4, "A", 2650);

    [Fact]
    public void T8_9_Sugar_B_cheaper_minus_4_9_percent_saving_520_move_to_B()
    {
        var advice = PriceComparison.Advise(Sugar(new DateTime(2026, 12, 5)), SugarLine, null, Settings(), Today);
        advice.Kind.Should().Be(PriceAdviceKind.Move);
        advice.TargetSupplierId.Should().Be("B");
        advice.Saving.Should().Be(520);
        advice.SavingPercent.Should().BeApproximately(4.9, 0.01);
        advice.Text.Should().Contain("Сахар-Опт").And.Contain("520");
    }

    [Fact]
    public void T8_9_Sugar_B_price_from_01_10_is_stale_not_offered_ask_instead()
    {
        var advice = PriceComparison.Advise(Sugar(new DateTime(2026, 10, 1)), SugarLine, null, Settings(), Today);
        advice.Kind.Should().Be(PriceAdviceKind.StalePrice, "цена Б старше 60 дней");
        advice.AskSupplierIds.Should().Equal("B");
        advice.Text.Should().Be("Цена устарела — спросить");
    }

    // ───────────── 8.10 мелкая экономия ─────────────

    [Fact]
    public void T8_10_Small_saving_2_percent_or_80_som_gives_no_offer()
    {
        var two = BookWith(Receipt("a", "A", "А", new DateTime(2026, 12, 10), ("p", "Т", 4, 2650)), Receipt("b", "B", "Б", new DateTime(2026, 12, 12), ("p", "Т", 4, 2597)));
        PriceComparison.Advise(two, new PriceCompareLine("p", "Т", 4, "A", 2650), null, Settings(), Today).Kind.Should().Be(PriceAdviceKind.None, "2 % при экономии 212 сом");
        var eighty = BookWith(Receipt("a", "A", "А", new DateTime(2026, 12, 10), ("p", "Т", 1, 2650)), Receipt("b", "B", "Б", new DateTime(2026, 12, 12), ("p", "Т", 1, 2570)));
        PriceComparison.Advise(eighty, new PriceCompareLine("p", "Т", 1, "A", 2650), null, Settings(), Today).Kind.Should().Be(PriceAdviceKind.None, "3 %, но всего 80 сом");
    }

    [Fact]
    public void Move_is_blocked_by_slow_delivery_or_by_min_sum_of_B()
    {
        var book = Sugar(new DateTime(2026, 12, 5));
        var slow = new Dictionary<string, SupplierTerms>
        {
            ["A"] = new("A", "Ата-Тех", 2, 0, 0),
            ["B"] = new("B", "Сахар-Опт", 5, 0, 0),
        };
        var advice = PriceComparison.Advise(book, SugarLine, slow, Settings(), Today);
        advice.Kind.Should().Be(PriceAdviceKind.CheaperButSlower);
        advice.TargetLeadDays.Should().Be(5);
        advice.Text.Should().Contain("5 дн.");

        var okLead = new Dictionary<string, SupplierTerms> { ["A"] = new("A", "Ата-Тех", 2, 0, 0), ["B"] = new("B", "Сахар-Опт", 4, 20000, 5000) }; // L + 2 = 4 допустимо
        PriceComparison.Advise(book, SugarLine, okLead, Settings(), Today).Kind.Should().Be(PriceAdviceKind.CheaperBelowMinSum, "5 000 + 10 080 < 20 000");
        var enough = new Dictionary<string, SupplierTerms> { ["A"] = new("A", "Ата-Тех", 2, 0, 0), ["B"] = new("B", "Сахар-Опт", 4, 20000, 10000) };
        PriceComparison.Advise(book, SugarLine, enough, Settings(), Today).Kind.Should().Be(PriceAdviceKind.Move, "10 000 + 10 080 ≥ 20 000");
    }

    [Fact]
    public void MoveOffers_groups_by_target_supplier_with_total_saving()
    {
        var book = BookWith(
            Receipt("a", "A", "Ата-Тех", new DateTime(2026, 12, 10), ("sugar", "Сахар", 4, 2650), ("flour", "Мука", 10, 1000)),
            Receipt("b", "B", "Сахар-Опт", new DateTime(2026, 12, 5), ("sugar", "Сахар", 4, 2520), ("flour", "Мука", 10, 900)));
        var advices = new[]
        {
            PriceComparison.Advise(book, new PriceCompareLine("sugar", "Сахар", 4, "A", 2650), null, Settings(), Today),
            PriceComparison.Advise(book, new PriceCompareLine("flour", "Мука", 10, "A", 1000), null, Settings(), Today),
        };
        var offers = PriceComparison.MoveOffers(advices);
        var offer = offers.Should().ContainSingle().Subject;
        offer.SupplierName.Should().Be("Сахар-Опт");
        offer.Count.Should().Be(2);
        offer.TotalSaving.Should().Be(520 + 1000);
    }

    // ───────────── 8.11 подорожание ─────────────

    private static PricePoint P(double price, int daysBack, string supplier = "A") =>
        new("p1", "Сахар", supplier, supplier, price, Today.AddDays(-daysBack), PriceSource.Receipt);

    [Fact]
    public void T8_11_Rise_120_to_138_plus_15_percent_flags_120_to_126_plus_5_does_not()
    {
        var history = new[] { P(120, 20) };
        var up = PurchasePriceWatch.Evaluate(history, "p1", "Сахар", "A", "Ата-Тех", 138, Today, Settings());
        up.Should().NotBeNull();
        up!.IsJump.Should().BeTrue();
        up.Before.Should().Be(120);
        up.After.Should().Be(138);
        up.Percent.Should().BeApproximately(15, 1e-9);
        up.Text.Should().Be("Было 120 → стало 138 (+15 %)");
        up.ShortText.Should().Be("Подорожал на 15 %");
        PurchasePriceWatch.Evaluate(history, "p1", "Сахар", "A", "Ата-Тех", 126, Today, Settings()).Should().BeNull("+5 % ниже порога 10 %");
    }

    [Fact]
    public void T8_11_Rise_needs_both_percent_and_5_som()
    {
        // +10 % от 40 = 4 сома < 5 — не срабатывает; +10 % от 100 = 10 сом — срабатывает
        PurchasePriceWatch.Evaluate(new[] { P(40, 5) }, "p1", "Т", "A", "А", 44, Today, Settings()).Should().BeNull();
        PurchasePriceWatch.Evaluate(new[] { P(100, 5) }, "p1", "Т", "A", "А", 110, Today, Settings()).Should().NotBeNull();
    }

    [Fact]
    public void T8_11_Creeping_100_105_110_116_in_90_days_is_creeping_plus_16()
    {
        var history = new[] { P(100, 80), P(105, 55), P(110, 30) };
        var alert = PurchasePriceWatch.Evaluate(history, "p1", "Сахар", "A", "Ата-Тех", 116, Today, Settings());
        alert.Should().NotBeNull();
        alert!.IsCreeping.Should().BeTrue();
        alert.CreepPercent.Should().Be(16);
        alert.CreepSteps.Should().Be(3);
        alert.CreepText.Should().Be("Ползучий рост +16 % (повышений: 3)");
        // два повышения или меньше 15 % — не ползучий
        PurchasePriceWatch.Evaluate(new[] { P(100, 80), P(105, 55) }, "p1", "Т", "A", "А", 110, Today, Settings()).Should().BeNull("всего 2 повышения и +10 % к первой цене ниже порога прыжка к прошлой (+4,8 %)");
        PurchasePriceWatch.Evaluate(new[] { P(100, 80), P(101, 55), P(102, 30) }, "p1", "Т", "A", "А", 104, Today, Settings()).Should().BeNull("3 повышения, но +4 % всего");
    }

    [Fact]
    public void Creeping_ignores_prices_older_than_90_days()
    {
        var history = new[] { P(90, 150), P(100, 80), P(105, 55), P(110, 30) };
        var alert = PurchasePriceWatch.Evaluate(history, "p1", "Сахар", "A", "Ата-Тех", 116, Today, Settings());
        alert!.CreepPercent.Should().Be(16, "старая цена 90 — вне окна 90 дней");
    }

    [Fact]
    public void Rise_threshold_is_configurable_3_to_50()
    {
        var s = Settings();
        s.RisePercent = 3;
        s.Normalize();
        PurchasePriceWatch.Evaluate(new[] { P(120, 5) }, "p1", "Т", "A", "А", 126, Today, s).Should().NotBeNull("порог 3 % — +5 % уже подорожание");
        s.RisePercent = 1000;
        s.Normalize();
        s.RisePercent.Should().Be(50);
    }

    [Fact]
    public void RisesBetween_finds_rises_after_receipts_from_other_devices_latest_per_product()
    {
        var book = BookWith(
            Receipt("r1", "A", "Ата-Тех", Today.AddDays(-30), ("sugar", "Сахар", 1, 120), ("tea", "Чай", 1, 50)),
            Receipt("r2", "A", "Ата-Тех", Today.AddDays(-1), ("sugar", "Сахар", 1, 138), ("tea", "Чай", 1, 51)));
        var rises = PurchasePriceWatch.RisesBetween(book, Today.AddDays(-2), Today, Settings());
        rises.Should().ContainSingle().Which.ProductId.Should().Be("sugar");
        rises[0].After.Should().Be(138);
    }

    [Fact]
    public void Evaluate_through_book_excludes_the_new_receipt_itself()
    {
        var book = BookWith(Receipt("r1", "A", "Ата-Тех", Today.AddDays(-20), ("sugar", "Сахар", 1, 120)));
        PurchasePriceWatch.Evaluate(book, "sugar", "Сахар", "A", "Ата-Тех", 138, Today, Settings())!.Before.Should().Be(120);
        PurchasePriceWatch.Evaluate(book, "unknown", "Нет", "A", "Ата-Тех", 138, Today, Settings()).Should().BeNull("цен для сравнения нет");
    }

    // ───────────── 8.12 наценка ─────────────

    [Fact]
    public void T8_12_Markup_fell_to_8_7_percent_suggests_170_and_does_not_change_sale_price()
    {
        const double currentSale = 150;
        var advice = PurchasePriceWatch.Markup(newPurchase: 138, currentSale, targetMarkup: 20, niceStep: 5);
        advice.Should().NotBeNull();
        advice!.CurrentMarkup.Should().BeApproximately(8.7, 0.001);
        advice.SuggestedSale.Should().Be(170);
        advice.Text.Should().Be("Наценка упала до 8.7 %. Предлагаем цену продажи 170");
        advice.CurrentSale.Should().Be(150, "рекомендация — только данные, цена продажи остаётся 150 до нажатия владельца");
        currentSale.Should().Be(150);
    }

    [Fact]
    public void Markup_no_advice_when_at_target_or_no_target()
    {
        PurchasePriceWatch.Markup(100, 125, 20, 5).Should().BeNull("наценка 25 % ≥ цели 20 %");
        PurchasePriceWatch.Markup(100, 110, null, 5).Should().BeNull("цели нет");
        PurchasePriceWatch.Markup(0, 110, 20, 5).Should().BeNull();
    }

    [Fact]
    public void TargetMarkup_category_then_receiving_category_then_default()
    {
        var shop = new ShopAutomationData();
        shop.CategoryTargetMarkup["Молочка"] = 30;
        var receiving = new ReceivingMarkupSettings { DefaultPercent = 12 };
        receiving.CategoryPercents["Овощи"] = 25;
        PurchasePriceWatch.TargetMarkup("молочка", shop, receiving).Should().Be(30);
        PurchasePriceWatch.TargetMarkup("Овощи", shop, receiving).Should().Be(25);
        PurchasePriceWatch.TargetMarkup("Прочее", shop, receiving).Should().Be(12);
        PurchasePriceWatch.TargetMarkup(null, shop, new ReceivingMarkupSettings()).Should().BeNull();
    }

    // ───────────── настройки ─────────────

    [Fact]
    public void Settings_file_roundtrip_and_normalize_in_own_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nm-proc-settings-" + Guid.NewGuid().ToString("N"));
        var old = ProcurementSettingsStore.DataDirOverride;
        try
        {
            ProcurementSettingsStore.DataDirOverride = dir;
            ProcurementSettingsStore.Load().PeriodDays.Should().Be(28, "файла нет — умолчания");
            var s = new ProcurementSettings { PeriodDays = 56, RisePercent = 12, MorningCollect = true };
            s.SupplierOrderEveryDays["s1"] = 3;
            ProcurementSettingsStore.Save(s);
            var back = ProcurementSettingsStore.Load();
            back.PeriodDays.Should().Be(56);
            back.RisePercent.Should().Be(12);
            back.MorningCollect.Should().BeTrue();
            back.OrderEveryOf("s1").Should().Be(3);
            back.OrderEveryOf("other").Should().Be(7);
            new ProcurementSettings { PeriodDays = 30, CreepDays = 5 }.Also(x => x.Normalize()).PeriodDays.Should().Be(28);
        }
        finally
        {
            ProcurementSettingsStore.DataDirOverride = old;
            try { Directory.Delete(dir, true); } catch (IOException) { /* не критично */ }
        }
    }
}

internal static class ProcurementTestExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
