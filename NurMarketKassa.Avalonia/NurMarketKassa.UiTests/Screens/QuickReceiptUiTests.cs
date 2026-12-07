using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 3): «Быстрая приёмка» (приход одной суммой) — окно (поля не налезают на 1920×1080, 1366×768, 1024×768, обычная и сенсорная тема,
/// ru / ky / uz; предоплата — самое длинное состояние), проверки ввода, Enter — «Принять», Esc — отмена, повтор после замечания проводит тот же документ (тот же Id), строка «одной суммой, без
/// товаров» и колонки «Оплачено / Остаток» в истории закупок. Журнал закупок — в памяти (PurchasesStore.ReadOnly), настоящие деньги и сервер не трогаются (проведение подменено).</summary>
[Collection("UiScenarios")]
public sealed class QuickReceiptUiTests : IDisposable
{
    private const string Tag = "БПТест1206";
    private readonly bool _readOnly = PurchasesStore.ReadOnly;
    private readonly string? _dataDir = PurchasesStore.DataDirOverride;
    private readonly Func<QuickReceiptDoc, Task<QuickReceiptOutcome>>? _hook = QuickReceiptDialog.PostOverrideForTests;
    private readonly Func<bool>? _ownerProbe = QuickReceiptAccess.OwnerProbe;
    private readonly Func<bool>? _openProbe = QuickReceiptAccess.OpenProbe;
    private readonly Func<string, Task<IReadOnlyList<SupplierDeal>>>? _deals = PurchasesWindow.DealsLoaderForTests;
    private readonly string? _shift = PosApp.ActiveShiftId;
    private readonly string? _cashbox = PosApp.PosCashboxId;

    public QuickReceiptUiTests()
    {
        TestHost.Ensure();
        PurchasesStore.ReadOnly = true;
        PurchasesStore.Load().QuickReceipts.Clear();
        QuickReceiptDialog.PostOverrideForTests = null;
        // 2026-12-06 (ревью денег, п. 6): права в тестах окон — владелец, Склад открыт; отдельные тесты ниже их отзывают. Сделки поставщиков в истории — пустые (без сети).
        QuickReceiptAccess.OwnerProbe = () => true;
        QuickReceiptAccess.OpenProbe = () => true;
        PurchasesWindow.DealsLoaderForTests = _ => Task.FromResult<IReadOnlyList<SupplierDeal>>([]);
    }

    public void Dispose()
    {
        PurchasesStore.ReadOnly = _readOnly;
        PurchasesStore.DataDirOverride = _dataDir;
        QuickReceiptDialog.PostOverrideForTests = _hook;
        QuickReceiptAccess.OwnerProbe = _ownerProbe;
        QuickReceiptAccess.OpenProbe = _openProbe;
        PurchasesWindow.DealsLoaderForTests = _deals;
        PosApp.ActiveShiftId = _shift;
        PosApp.PosCashboxId = _cashbox;
    }

    private static readonly SupplierInfo Alpha = new(Tag + "-s1", Tag + " Альфа Дистрибуция Бишкек", "+996700000001", "", "", "", "", "", "", "", null);

    private static QuickReceiptDialog Dialog(bool pick = true)
    {
        var d = new QuickReceiptDialog();
        d.SetSuppliersForTests([Alpha], pick ? Alpha : null);
        d.SetCashboxesForTests([("c1", "Основная касса компании"), ("c2", "Касса расходов")]);
        return d;
    }

    public static IEnumerable<object[]> Sizes() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_Prepayment_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        QuickReceiptDialog? shown = null;
        await NewWindowCheck.Check(() => shown = Dialog(), "quick-receipt-partial", theme, lang, new UiSize(w, h), after: window =>
        {
            var d = (QuickReceiptDialog)window;
            d.ChooseKindForTests(PurchasePayKind.Partial);
            Fill(d, "12 500,50", "5 000", "НК-2026/0007", "Бытовая химия, часть товара довезут позже");
            return Task.CompletedTask;
        });
        shown.Should().NotBeNull();
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, "cash")]
    [InlineData(1366, 768, "debt")]
    [InlineData(1024, 768, "debt")]
    [InlineData(1024, 768, "cash")]
    public async Task Window_CashAndDebt_FitsAndNothingOverlaps(int w, int h, string state)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Touch, AppLanguage.Uzbek);
        await NewWindowCheck.Check(() => Dialog(), "quick-receipt-" + state, UiTheme.Touch, AppLanguage.Uzbek, new UiSize(w, h), after: window =>
        {
            var d = (QuickReceiptDialog)window;
            d.ChooseKindForTests(state == "debt" ? PurchasePayKind.Debt : PurchasePayKind.Cash);
            Fill(d, "12500,50");
            return Task.CompletedTask;
        });
    }

    /// <summary>Впечатать поля и дать окну обработать TextChanged (Avalonia шлёт его не сразу): иначе итог и ошибка обновятся уже после проверки.</summary>
    private static void Fill(QuickReceiptDialog d, string total, string paid = "", string docNumber = "", string comment = "")
    {
        d.FillForTests(total, paid, docNumber, comment);
        UiShot.Pump();
    }

    private static async Task<QuickReceiptDialog> ShownAsync(Func<QuickReceiptDialog>? make = null)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = (make ?? (() => Dialog()))();
        ServiceFormsFitUiTests.ShowLikeInApp(d, new UiSize(1366, 768));
        return d;
    }

    private static void Close(Window d)
    {
        d.Close();
        UiShot.Pump();
    }

    [AvaloniaFact]
    public async Task Validation_ShowsPlainRussianTexts_AndNothingIsPosted()
    {
        var posted = 0;
        QuickReceiptDialog.PostOverrideForTests = doc => { posted++; return Task.FromResult(new QuickReceiptOutcome(doc, "", false)); };
        var d = await ShownAsync(() => Dialog(pick: false));
        try
        {
            async Task<string> Submit()
            {
                await d.SubmitForTestsAsync();
                UiShot.Settle(3, 20);
                return d.ErrorText;
            }
            (await Submit()).Should().Be("Выберите поставщика.");
            d.SetSuppliersForTests([Alpha], Alpha);
            (await Submit()).Should().Contain("Укажите сумму прихода");
            Fill(d, "0");
            (await Submit()).Should().Contain("Укажите сумму прихода");
            d.ChooseKindForTests(PurchasePayKind.Partial);
            Fill(d, "1000", "");
            (await Submit()).Should().Be("Укажите сумму предоплаты.");
            Fill(d, "1000", "1000");
            (await Submit()).Should().Contain("не может быть больше или равна");
            Fill(d, "1000", "1500");
            (await Submit()).Should().Contain("не может быть больше или равна", "предоплата больше суммы не урезается молча");
            posted.Should().Be(0, "ни одна ошибка не доходит до проведения");
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task PaidFromCompanyTill_NeedsCashboxChosen()
    {
        QuickReceiptDialog.PostOverrideForTests = doc => Task.FromResult(new QuickReceiptOutcome(doc, "", false));
        var d = await ShownAsync(() =>
        {
            var dialog = new QuickReceiptDialog();
            dialog.SetSuppliersForTests([Alpha], Alpha); // касс компании нет (не загрузились)
            return dialog;
        });
        try
        {
            Fill(d, "250");
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("Выберите кассу компании");
            d.Posted.Should().BeFalse();
            d.Doc.Should().BeNull("пока ввод не прошёл проверку, документ не заводится");
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Debt_BuildsDocument_PostsOnce_AndShowsDone()
    {
        var calls = new List<QuickReceiptDoc>();
        QuickReceiptDialog.PostOverrideForTests = doc => { calls.Add(doc); return Task.FromResult(new QuickReceiptOutcome(doc, "Долг поставщику записан: 12 500,50 сом.", false)); };
        var d = await ShownAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "12500,50", docNumber: "НК-7", comment: "Химия");
            d.SummaryText.Should().Contain("Долг поставщику", "ошибка плана: " + d.PlanErrorForTests);
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle();
            var doc = calls[0];
            doc.Should().Match<QuickReceiptDoc>(q => q.SupplierId == Alpha.Id && q.PayKind == "debt" && q.Total == 12500.5 && q.Debt == 12500.5 && q.Paid == 0 && q.DueDays == 30
                                                     && q.SupplierDocNumber == "НК-7" && q.Comment == "Химия" && q.Id.Length == 36);
            d.Posted.Should().BeTrue();
            UiDrive.AllText(d).Should().Contain("Готово");
            await d.SubmitForTestsAsync(); // «Готово» закрывает окно, а не проводит второй раз
            calls.Should().ContainSingle();
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Warning_KeepsDocument_RetrySendsSameIdAndLocksFields()
    {
        var ids = new List<string>();
        var attempt = 0;
        QuickReceiptDialog.PostOverrideForTests = doc =>
        {
            ids.Add(doc.Id);
            return Task.FromResult(new QuickReceiptOutcome(doc, ++attempt == 1 ? "Долг не записан — повторите." : "Долг поставщику записан.", attempt == 1));
        };
        var d = await ShownAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "700");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            d.Posted.Should().BeFalse("с замечанием документ не считается проведённым");
            UiDrive.AllText(d).Should().Contain("Повторить").And.Contain("Долг не записан");
            var boxes = d.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible).ToList();
            boxes.Should().NotBeEmpty();
            boxes.Should().OnlyContain(t => !t.IsEffectivelyEnabled, "после первой попытки поля заблокированы — повтор проводит тот же документ");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            ids.Should().HaveCount(2);
            ids[0].Should().Be(ids[1], "тот же Id — ключ повтора: второй долг и второй расход не создаются");
            d.Posted.Should().BeTrue();
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Enter_Accepts_Escape_Cancels()
    {
        var calls = 0;
        QuickReceiptDialog.PostOverrideForTests = doc => { calls++; return Task.FromResult(new QuickReceiptOutcome(doc, "", false)); };
        var d = await ShownAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "300");
            var total = d.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(t) == "Сумма прихода");
            total.Focus();
            UiShot.Pump();
            d.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            d.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            UiShot.Settle(6, 30);
            calls.Should().Be(1, "Enter из поля суммы нажимает «Принять»");
            UiDrive.ButtonByText(d, "Принять", "Готово").IsDefault.Should().BeTrue();
        }
        finally
        {
            Close(d);
        }
        var cancel = await ShownAsync();
        try
        {
            var button = UiDrive.ButtonByText(cancel, "Отмена");
            button.IsCancel.Should().BeTrue("Esc нажимает «Отмена»");
            cancel.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); // окно закрывается на нажатии — отпускать клавишу уже не в чем
            UiShot.Settle(6, 30);
            cancel.IsVisible.Should().BeFalse("Esc закрыл окно без проведения");
            calls.Should().Be(1);
        }
        finally
        {
            Close(cancel);
        }
    }

    [AvaloniaFact]
    public async Task Service_StepsAlreadyDone_AreNotRepeated()
    {
        await TestHost.WarmAsync();
        var doc = new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, Total = 1000, Paid = 400, Debt = 600, PayKind = "partial", DueDays = 14,
            At = DateTime.Today, DebtDone = true, PaidDone = true,
        };
        var outcome = await QuickReceiptService.PostAsync(doc);
        outcome.Warning.Should().BeFalse();
        outcome.Summary.Should().BeEmpty("долг и оплата уже проведены — ни сервер, ни ящик не трогаются");
        outcome.Doc.Number.Should().StartWith("БП-");
        PurchasesStore.QuickReceipts().Should().ContainSingle(q => q.Id == doc.Id);
        (await QuickReceiptService.PostAsync(doc)).Summary.Should().BeEmpty();
        PurchasesStore.QuickReceipts().Count(q => q.Id == doc.Id).Should().Be(1, "повтор не заводит второй документ");
    }

    // ------------------------------------------------------------------ история закупок

    public static IEnumerable<object[]> HistorySizes()
    {
        yield return [1366, 768, UiTheme.Light, AppLanguage.Russian];
        yield return [1024, 768, UiTheme.Touch, AppLanguage.Uzbek];
        yield return [1920, 1080, UiTheme.Touch, AppLanguage.Kyrgyz];
    }

    [AvaloniaTheory]
    [MemberData(nameof(HistorySizes))]
    public async Task History_ShowsPaidAndBalanceColumns_AndQuickRow_NoOverlap(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        PurchasesStore.SaveQuickReceipt(new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = "sa", SupplierName = "Альфа Дистрибуция", Total = 4200, Paid = 1200, Debt = 3000, PayKind = "partial", DueDays = 14,
            DueDate = DateTime.Today.AddDays(14), At = DateTime.Today.AddHours(11), CreatedAt = DateTime.Now, SupplierDocNumber = "НК-77", Comment = "Бытовая химия",
            DebtDone = true, PaidDone = true, // 2026-12-06: колонки — по факту шагов, а не по плану
        });
        var today = DateTime.Today;
        var receipts = new List<SupplierReceipt>
        {
            new("r1", "sa", "Альфа Дистрибуция", "кассир", today.AddHours(10), 3, 1250, 0, [], PaidAmount: 300, DebtAmount: 950, PaidKnown: true, DebtKnown: true),
            new("r2", "sb", "Бета Опт", "кассир", today.AddDays(-1).AddHours(9), 2, 750, 0, [], PaidAmount: 750, DebtAmount: 0, PaidKnown: true, DebtKnown: true),
            new("r3", "sc", "Старый ответ без полей", "кассир", today.AddDays(-2).AddHours(9), 1, 99, 0, []),
        };
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(10);
            window.ShowReceipts(receipts, 3, 2099, 1, false);
            UiShot.Settle(12, 30);
            var text = UiDrive.AllText(window);
            text.Should().Contain("БП-").And.Contain("Альфа Дистрибуция");
            var code = lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" };
            if (lang == AppLanguage.Russian)
            {
                text.Should().Contain("Оплачено").And.Contain("Остаток").And.Contain("одной суммой, без товаров");
                var digits = new string(text.Where(c => char.IsDigit(c) || c == '\n').ToArray());
                digits.Should().Contain("95000", "остаток по приходу r1 — 950,00").And.Contain("300000", "долг быстрой приёмки — 3 000,00");
            }
            var problems = OverlapProbe.Find(window).ToList();
            problems.AddRange(TextClipChecker.Find(window, "purchases-history-quick", code).Select(v => v.Detail));
            problems.Should().BeEmpty($"{w}x{h} {theme} {lang}: нет обрезания и налезания\n  " + string.Join("\n  ", problems));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task History_QuickRow_StandsByDate_AmongReceipts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        PurchasesStore.SaveQuickReceipt(new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = "sa", SupplierName = "Альфа", Total = 10, Paid = 10, PayKind = "cash", At = DateTime.Today.AddHours(9).AddMinutes(30), CreatedAt = DateTime.Now,
            PaidDone = true,
        });
        var today = DateTime.Today;
        var receipts = new List<SupplierReceipt>
        {
            new("r1", "sa", "Верхний приход", "кассир", today.AddHours(12), 1, 100, 0, []),
            new("r2", "sa", "Нижний приход", "кассир", today.AddHours(8), 1, 100, 0, []),
        };
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(10);
            window.ShowReceipts(receipts, 2, 200, 1, false);
            UiShot.Settle(12, 30);
            var rows = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("pur-row")).Select(b => Avalonia.Automation.AutomationProperties.GetName(b) ?? "").ToList();
            rows.Should().HaveCount(3);
            rows[0].Should().Contain("Верхний");
            rows[1].Should().StartWith("БП-");
            rows[2].Should().Contain("Нижний");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ ревью денег 06.12.2026

    private static TextBox TotalBox(Window d) => d.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(t) == "Сумма прихода");

    private static async Task<(QuickReceiptDialog Dialog, List<QuickReceiptDoc> Calls)> CountingAsync(Func<QuickReceiptDialog>? make = null)
    {
        var calls = new List<QuickReceiptDoc>();
        QuickReceiptDialog.PostOverrideForTests = doc => { calls.Add(doc); return Task.FromResult(new QuickReceiptOutcome(doc, "", false)); };
        return (await ShownAsync(make), calls);
    }

    // п. 8: разбор суммы в окне — понятные причины, ничего не проводится.
    [AvaloniaTheory]
    [InlineData("1,000", "неясная сумма")]
    [InlineData("12.500", "неясная сумма")]
    [InlineData("5e3", "только цифры")]
    [InlineData("1e99", "только цифры")]
    [InlineData("12,3456", "не больше двух знаков")]
    [InlineData("1000000000001", "слишком большая")]
    public async Task Amount_Ambiguous_Exponent_Decimals_AreRefusedWithReason(string text, string reason)
    {
        var (d, calls) = await CountingAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, text);
            await d.SubmitForTestsAsync();
            UiShot.Settle(3, 20);
            d.ErrorText.Should().Contain(reason);
            calls.Should().BeEmpty("сумму, которую не поняли, не проводим");
            d.Doc.Should().BeNull();
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Amount_PrepaymentField_HasTheSameRules()
    {
        var (d, calls) = await CountingAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Partial);
            Fill(d, "5000", "1,000");
            await d.SubmitForTestsAsync();
            UiShot.Settle(3, 20);
            d.ErrorText.Should().Contain("Предоплата").And.Contain("неясная сумма");
            calls.Should().BeEmpty();
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Amount_Large_NeedsConfirmCheckbox_EnterDoesNotPostAtOnce()
    {
        var (d, calls) = await CountingAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "10 000 000");
            TotalBox(d).Focus();
            UiShot.Pump();
            d.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            d.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            UiShot.Settle(6, 30);
            calls.Should().BeEmpty("Enter на очень большой сумме не проводит сразу");
            d.ConfirmVisibleForTests.Should().BeTrue();
            d.ConfirmTextForTests.Should().Contain("Очень большая сумма").And.Contain("нулей");
            d.ErrorText.Should().Contain("Подтверждаю");
            d.SetConfirmedForTests(true);
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle().Which.Total.Should().Be(10_000_000);
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Amount_JustBelowThreshold_PostsWithoutConfirm()
    {
        var (d, calls) = await CountingAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "9 999 999,99");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle();
            d.ConfirmVisibleForTests.Should().BeFalse();
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Confirm_IsDroppedWhenTheNumbersChange()
    {
        var (d, calls) = await CountingAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "20 000 000");
            await d.SubmitForTestsAsync();
            d.ConfirmVisibleForTests.Should().BeTrue();
            d.SetConfirmedForTests(true);
            Fill(d, "30 000 000"); // сумма изменилась — прежняя галочка относилась к другой сумме
            d.ConfirmVisibleForTests.Should().BeFalse();
            await d.SubmitForTestsAsync();
            calls.Should().BeEmpty("после правки суммы подтверждение запрашивается заново");
            d.ConfirmVisibleForTests.Should().BeTrue();
        }
        finally
        {
            Close(d);
        }
    }

    // п. 7: тот же документ второй раз.
    [AvaloniaFact]
    public async Task Duplicate_SameSupplierNumberAmountDate_AsksConfirmation()
    {
        PurchasesStore.SaveQuickReceipt(new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, SupplierDocNumber = "НК-7", Total = 500, Debt = 500, PayKind = "debt", DueDays = 30,
            At = DateTime.Today.AddHours(9), CreatedAt = DateTime.Now, DebtDone = true,
        });
        var (d, calls) = await CountingAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "500", docNumber: "НК-7");
            await d.SubmitForTestsAsync();
            UiShot.Settle(3, 20);
            calls.Should().BeEmpty("тот же поставщик, номер, сумма и дата — сначала подтверждение");
            d.ConfirmVisibleForTests.Should().BeTrue();
            d.ConfirmTextForTests.Should().Contain("БП-").And.Contain("уже есть");
            d.SetConfirmedForTests(true);
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle("с галочкой — пишем: это может быть настоящая вторая накладная");
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task Duplicate_DifferentNumberOrAmount_PostsAtOnce()
    {
        PurchasesStore.SaveQuickReceipt(new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, SupplierDocNumber = "НК-7", Total = 500, Debt = 500, PayKind = "debt", DueDays = 30,
            At = DateTime.Today.AddHours(9), CreatedAt = DateTime.Now, DebtDone = true,
        });
        var (d, calls) = await CountingAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "500", docNumber: "НК-8");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle("другой номер накладной — не повтор");
            d.ConfirmVisibleForTests.Should().BeFalse();
        }
        finally
        {
            Close(d);
        }
    }

    // п. 6: права.
    [AvaloniaFact]
    public async Task CompanyTill_ForCashier_IsRefused_AndPanelHidden()
    {
        QuickReceiptAccess.OwnerProbe = () => false;
        var (d, calls) = await CountingAsync();
        try
        {
            Fill(d, "250"); // наличные, ящика смены нет — осталась бы касса компании
            await d.SubmitForTestsAsync();
            UiShot.Settle(3, 20);
            d.ErrorText.Should().Contain("владелец или администратор");
            calls.Should().BeEmpty();
            d.Doc.Should().BeNull();
            d.GetVisualDescendants().OfType<ComboBox>().Where(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Касса компании").Should().OnlyContain(c => !c.IsEffectivelyVisible,
                "кассиру выбор кассы компании не показывается");
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "250");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle("долг кассиру можно: денег из кассы он не берёт");
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task CompanyTill_AboveBalance_IsRefused_BelowOrEqualPasses()
    {
        var (d, calls) = await CountingAsync(() =>
        {
            var dialog = new QuickReceiptDialog();
            dialog.SetSuppliersForTests([Alpha], Alpha);
            dialog.SetCashboxesForTests([("c1", "Касса расходов", (double?)100.0)]);
            return dialog;
        });
        try
        {
            Fill(d, "250");
            await d.SubmitForTestsAsync();
            UiShot.Settle(3, 20);
            d.ErrorText.Should().Contain("Касса расходов").And.Contain("нельзя");
            calls.Should().BeEmpty("больше остатка кассы компании — как изъятие больше наличных в ящике");
            Fill(d, "100");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle("ровно остаток — можно");
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task CompanyTill_UnknownBalance_IsNotBlocked()
    {
        var (d, calls) = await CountingAsync(() =>
        {
            var dialog = new QuickReceiptDialog();
            dialog.SetSuppliersForTests([Alpha], Alpha);
            dialog.SetCashboxesForTests([("c1", "Касса", (double?)null)]);
            return dialog;
        });
        try
        {
            Fill(d, "99999");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            calls.Should().ContainSingle("остаток не известен — не выдумываем запрет");
        }
        finally
        {
            Close(d);
        }
    }

    [AvaloniaFact]
    public async Task OpenWithoutWarehouseRight_IsRefused_AndServiceDoesNothing()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        QuickReceiptAccess.OpenProbe = () => false;
        QuickReceiptAccess.OpenRefusal().Should().NotBeNullOrEmpty();
        var doc = new QuickReceiptDoc { Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, Total = 100, Debt = 100, PayKind = "debt", DueDays = 7, At = DateTime.Today };
        var outcome = await QuickReceiptService.PostAsync(doc);
        outcome.Warning.Should().BeTrue();
        outcome.Summary.Should().NotBeNullOrEmpty();
        PurchasesStore.QuickReceipts().Should().BeEmpty("без права документ не создаётся");
        doc.DebtDone.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Service_CompanyTill_ForNonOwner_DoesNotPost()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        QuickReceiptAccess.OwnerProbe = () => false;
        var doc = new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, Total = 100, Paid = 100, PayKind = "cash", CashboxId = "c1", CashboxName = "Касса", At = DateTime.Today,
        };
        var outcome = await QuickReceiptService.PostAsync(doc);
        outcome.Warning.Should().BeTrue();
        outcome.Summary.Should().Contain("владелец или администратор");
        doc.PaidDone.Should().BeFalse();
        PurchasesStore.QuickReceipts().Should().BeEmpty();
    }

    // п. 1: документ записывается и проверяется ДО денег.
    [AvaloniaFact]
    public async Task Service_JournalWriteFails_NoMoneyPosted_PlainMessage()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var blocker = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "quick-ui-blocker-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "файл вместо папки");
        try
        {
            PurchasesStore.ReadOnly = false;
            PurchasesStore.DataDirOverride = Path.Combine(blocker, "journal");
            var doc = new QuickReceiptDoc
            {
                Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, Total = 1000, Paid = 400, Debt = 600, PayKind = "partial", DueDays = 14,
                CashboxId = "c1", CashboxName = "Касса", At = DateTime.Today,
            };
            var outcome = await QuickReceiptService.PostAsync(doc);
            outcome.NotSaved.Should().BeTrue();
            outcome.Warning.Should().BeTrue();
            outcome.Summary.Should().Contain("не записан").And.Contain("деньги НЕ проведены");
            outcome.Summary.Should().NotContain("\n", "до денег дело не дошло — других строк нет");
            doc.DebtDone.Should().BeFalse();
            doc.PaidDone.Should().BeFalse();
            doc.CreatedAt.Should().Be(default(DateTime), "следующая попытка — как первая");
            doc.Number.Should().BeEmpty();
        }
        finally
        {
            File.Delete(blocker);
        }
    }

    [AvaloniaFact]
    public async Task Dialog_NotSaved_ShowsMessage_AndRetryReusesSameDocument()
    {
        var ids = new List<string>();
        var attempt = 0;
        QuickReceiptDialog.PostOverrideForTests = doc =>
        {
            ids.Add(doc.Id);
            return Task.FromResult(++attempt == 1
                ? new QuickReceiptOutcome(doc, "Документ не записан в журнал — деньги НЕ проведены.", true, NotSaved: true)
                : new QuickReceiptOutcome(doc, "", false));
        };
        var d = await ShownAsync();
        try
        {
            d.ChooseKindForTests(PurchasePayKind.Debt);
            Fill(d, "700");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            d.Posted.Should().BeFalse();
            var text = UiDrive.AllText(d);
            text.Should().Contain("Документ не записан, деньги не проведены").And.Contain("Повторить");
            text.Should().NotContain("записан.", "заголовок «Документ БП-… записан» при сбое не показывается");
            await d.SubmitForTestsAsync();
            UiShot.Settle(4, 20);
            ids.Should().HaveCount(2);
            ids[0].Should().Be(ids[1]);
            d.Posted.Should().BeTrue();
        }
        finally
        {
            Close(d);
        }
    }

    // п. 2: повтор незавершённых шагов из истории — тот же документ.
    [AvaloniaFact]
    public async Task Retry_FromHistory_ReusesSameDoc_AndSkipsDoneSteps()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        PosApp.ActiveShiftId = null; // смены нет — оплата из ящика не пройдёт, шаг останется незавершённым
        var doc = new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, Total = 1000, Paid = 400, Debt = 600, PayKind = "partial", PartialFromDrawer = true, DueDays = 14,
            At = DateTime.Today.AddHours(10), CreatedAt = DateTime.Now, DebtDone = true,
        };
        PurchasesStore.SaveQuickReceipt(doc);
        var number = PurchasesStore.QuickReceipts().Single().Number;
        var outcome = await QuickReceiptService.RetryAsync(doc.Id);
        outcome.Should().NotBeNull();
        outcome!.Warning.Should().BeTrue("оплата из ящика без открытой смены не записана");
        outcome.Summary.Should().Contain("Смена не открыта").And.NotContain("Долг поставщику", "долг уже записан — второй раз не трогаем");
        var saved = PurchasesStore.QuickReceipts().Should().ContainSingle().Subject;
        saved.Id.Should().Be(doc.Id);
        saved.Number.Should().Be(number, "тот же документ, номер прежний");
        saved.MoneyProblem.Should().BeTrue();
        saved.PaidDone.Should().BeFalse();
        saved.DebtDone.Should().BeTrue();

        // Когда все шаги выполнены (например, изъятие оформили вручную), повторять нечего.
        saved.PaidDone = true;
        PurchasesStore.SaveQuickReceipt(saved);
        var done = await QuickReceiptService.RetryAsync(doc.Id);
        done!.Summary.Should().BeEmpty();
        done.Warning.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Retry_UnknownDocument_ReturnsNull()
    {
        await TestHost.WarmAsync();
        (await QuickReceiptService.RetryAsync("нет-такого")).Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Retry_Drawer_ShiftChanged_IsNotWrittenIntoAnotherShift()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        PosApp.ActiveShiftId = "shift-B-" + Tag;
        PosApp.PosCashboxId = "cashbox-" + Tag;
        var doc = new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, Total = 300, Paid = 300, PayKind = "drawer", ShiftId = "shift-A-" + Tag,
            At = DateTime.Today.AddHours(10), CreatedAt = DateTime.Now,
        };
        PurchasesStore.SaveQuickReceipt(doc);
        if (AppMode.IsOwner)
            return; // окно запущено как программа владельца — ящика смены нет, проверять нечего
        var outcome = await QuickReceiptService.RetryAsync(doc.Id);
        outcome!.Warning.Should().BeTrue();
        outcome.Summary.Should().Contain("Смена сменилась").And.Contain("вручную");
        PurchasesStore.QuickReceipts().Single().PaidDone.Should().BeFalse("в чужую смену изъятие не пишется");
    }

    // 2026-12-07: приход одной суммой на сервере — расход и долг пишет сервер, касса своих запросов денег не шлёт; после обрыва приход находится по метке, второй не отправляется.
    private static QuickReceiptDoc ServerDoc() => new()
    {
        Id = Guid.NewGuid().ToString("D"), SupplierId = Alpha.Id, SupplierName = Alpha.Name, Total = 1000, Paid = 400, Debt = 600, PayKind = "partial", DueDays = 14,
        CashboxId = "c1", CashboxName = "Касса", At = DateTime.Today,
    };

    private static async Task<NurMarketKassa.Tests.Infrastructure.FakeNurCrmServer> ServerAsync()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var fake = UiFake.Reset();
        await ((NurMarketApiClient)TestHost.Services.GetService(typeof(NurMarketApiClient))!).LoginAsync("cashier@test.kg", "12345678");
        ServerOutageMonitor.ResetForTests();
        return fake;
    }

    private static int Count(NurMarketKassa.Tests.Infrastructure.FakeNurCrmServer fake, string method, string path) =>
        fake.Server.LogEntries.Count(e => e.RequestMessage.Method == method && e.RequestMessage.Path.Contains(path));

    [AvaloniaFact]
    public async Task Server_AcceptsQuickReceipt_TillWritesNoMoneyItself()
    {
        var fake = await ServerAsync();
        fake.Json("POST", "/api/main/suppliers/*/receipt/", 200, "{\"receipt_id\":\"r-1\",\"cashflow_id\":\"c-1\",\"deal_id\":\"d-1\"}");
        var doc = ServerDoc();

        var outcome = await QuickReceiptService.PostAsync(doc);

        outcome.Warning.Should().BeFalse(outcome.Summary);
        doc.Channel.Should().Be("server");
        doc.ServerReceiptId.Should().Be("r-1");
        doc.IsPending.Should().BeFalse();
        Count(fake, "POST", "/receipt/").Should().Be(1);
        Count(fake, "POST", "/construction/cashflows/").Should().Be(0, "расход записал сервер");
        Count(fake, "POST", "/deals/").Should().Be(0, "долг записал сервер");
        PurchasesStore.QuickReceipts().Single().ServerReceiptId.Should().Be("r-1");
    }

    [AvaloniaFact]
    public async Task Server_NoAnswer_RetryFindsTheDelivery_AndDoesNotSendItAgain()
    {
        var fake = await ServerAsync();
        fake.Error("POST", "/api/main/suppliers/*/receipt/", 500);
        var doc = ServerDoc();

        var first = await QuickReceiptService.PostAsync(doc);

        first.Warning.Should().BeTrue();
        first.Summary.Should().Contain("неизвестно");
        doc.IsPending.Should().BeTrue();

        fake.Json("GET", "/api/main/suppliers/receipts/", 200,
            "{\"results\":[{\"id\":\"r-9\",\"supplier_id\":\"" + Alpha.Id + "\",\"comment\":\"" + QuickReceiptApi.Tag(doc.Id) + "\"}]}");
        var again = await QuickReceiptService.RetryAsync(doc.Id);

        again!.Warning.Should().BeFalse(again.Summary);
        again.Doc.ServerReceiptId.Should().Be("r-9");
        again.Doc.IsPending.Should().BeFalse();
        Count(fake, "POST", "/receipt/").Should().Be(1, "приход уже на сервере");
        Count(fake, "POST", "/construction/cashflows/").Should().Be(0);
    }

    // п. 3–4: история — по факту шагов; остаток — текущий по сделке или «на момент прихода».
    [AvaloniaFact]
    public async Task History_PendingDoc_ShowsFactNotPlan_AndRetryButton()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        PurchasesStore.SaveQuickReceipt(new QuickReceiptDoc
        {
            Id = Guid.NewGuid().ToString("D"), SupplierId = "sa", SupplierName = "Альфа Тест", Total = 4200, Paid = 1200, Debt = 3000, PayKind = "partial", DueDays = 14,
            DueDate = DateTime.Today.AddDays(14), At = DateTime.Today.AddHours(11), CreatedAt = DateTime.Now, SupplierDocNumber = "НК-5", DebtDone = false, PaidDone = true, MoneyProblem = true,
        });
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(10);
            window.ShowReceipts([new SupplierReceipt("rz", "sz", "Прочий поставщик", "кассир", DateTime.Today.AddDays(-3), 1, 10, 0, [])], 1, 10, 1, false);
            UiShot.Settle(12, 30);
            var text = UiDrive.AllText(window);
            text.Should().Contain("не записано: долг", "долг по плану 3 000, но по факту не записан");
            var retry = UiDrive.ButtonByText(window, "Повторить");
            retry.Should().NotBeNull("незавершённый документ можно повторить из истории");
            var digits = new string(text.Where(c => char.IsDigit(c) || c == '\n').ToArray());
            digits.Should().Contain("120000", "оплачено по факту 1 200").And.Contain("300000", "остаток к оплате: 4 200 − 1 200");
            var problems = OverlapProbe.Find(window).ToList();
            problems.Should().BeEmpty(string.Join("\n", problems));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task History_Rest_IsCurrentDealBalance_WhenFound_AndMarkedAtReceiptTimeWhenNot()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var withDeal = Guid.NewGuid().ToString("D");
        var noDeal = Guid.NewGuid().ToString("D");
        PurchasesStore.SaveQuickReceipt(new QuickReceiptDoc
        {
            Id = withDeal, SupplierId = "sa", SupplierName = "Альфа Тест", Total = 5000, Debt = 5000, PayKind = "debt", DueDays = 30, DueDate = DateTime.Today.AddDays(30),
            At = DateTime.Today.AddHours(12), CreatedAt = DateTime.Now, DebtDone = true,
        });
        PurchasesStore.SaveQuickReceipt(new QuickReceiptDoc
        {
            Id = noDeal, SupplierId = "sb", SupplierName = "Бета Тест", Total = 7000, Debt = 7000, PayKind = "debt", DueDays = 30, DueDate = DateTime.Today.AddDays(30),
            At = DateTime.Today.AddHours(8), CreatedAt = DateTime.Now, DebtDone = true,
        });
        PurchasesWindow.DealsLoaderForTests = supplier => Task.FromResult<IReadOnlyList<SupplierDeal>>(supplier == "sa"
            ? [new SupplierDeal("d1", "Долги Альфа Тест", "debt", 5000, 0, 1250, null, DateTime.Now, "Приёмка (receipt:" + withDeal + ")", [], [], [])]
            : []);
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(10);
            window.ShowReceipts([new SupplierReceipt("rz", "sz", "Прочий поставщик", "кассир", DateTime.Today.AddDays(-3), 1, 10, 0, [])], 1, 10, 1, false);
            UiShot.Settle(14, 40);
            var text = UiDrive.AllText(window);
            var digits = new string(text.Where(c => char.IsDigit(c) || c == '*' || c == '\n').ToArray());
            digits.Should().Contain("125000", "по сделке поставщика осталось 1 250 — погашения учтены");
            digits.Should().NotContain("125000*", "текущий остаток без пометки");
            digits.Should().Contain("700000*", "сделка не найдена — остаток «на момент прихода» с пометкой");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
