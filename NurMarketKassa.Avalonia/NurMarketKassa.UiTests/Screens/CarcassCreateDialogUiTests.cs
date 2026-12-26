using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-20 (кусок B плана «Мясо по тушам», ТЗ владельца разделы 1–2): окно «Новая туша» (CarcassCreateDialog) — создаёт тушу на сервере. Сервер подставной (PostOverrideForTests), настоящих запросов нет.
/// (1) Окно открывается и поля, подписи и кнопки не налезают и не обрезаются: 1920×1080, 1366×768, 1024×768, обычная и сенсорная тема, ru / ky / uz — в заполненном виде (12 частей с длинными названиями, «Другое» со своим видом, предоплата).
/// (2) Проверка ввода: поставщик, вид, название, вес, цена, части. (3) Запрос: вид и название в title, части без qty, тот же Idempotency-Key при повторе после обрыва. (4) «Создать» не срабатывает дважды, пока идёт запрос.
/// (5) Успех — «Туша №N создана» с номером из ответа; отказ сервера показывается, поля остаются доступны. (6) Кнопка «Новая туша» в приёмке — только когда можно создавать.</summary>
[Collection("UiScenarios")]
public sealed class CarcassCreateDialogUiTests : IDisposable
{
    private readonly Func<bool>? _canCreate = CarcassCreateDialog.CanCreateProbe;
    private readonly Func<bool>? _shared = CarcassCreateDialog.SharedModeProbe;
    private readonly Func<MeatCarcassCreateRequest, string, Task<MeatCarcassCreateOutcome>>? _post = CarcassCreateDialog.PostOverrideForTests;
    private readonly Func<bool>? _ownerProbe = QuickReceiptAccess.OwnerProbe;
    private readonly string? _shift = PosApp.ActiveShiftId;
    private readonly string? _cashbox = PosApp.PosCashboxId;
    private readonly string _pendingFile = Path.Combine(Path.GetTempPath(), "nm-carcass-ui-pending-" + Guid.NewGuid().ToString("N") + ".json");

    public CarcassCreateDialogUiTests()
    {
        TestHost.Ensure();
        CarcassCreateDialog.CanCreateProbe = () => true;
        // 2026-12-26 (Т1): прежние проверки — про режим «общий вес» (части без кг); обычный режим с кг частей — отдельные тесты ниже и раскладка
        CarcassCreateDialog.SharedModeProbe = () => true;
        CarcassCreateDialog.PostOverrideForTests = null;
        CarcassCreateDialog.ConfirmCloseForTests = null;
        MeatCarcassCreate.PendingFileOverride = _pendingFile; // 2026-12-21: попытки без ответа — на диске; тесты пишут в свой временный файл
        MeatCarcassCreate.ResetPendingForTests();
        MeatCarcassCreate.CompanyIdProbe = () => "co-ui";
        QuickReceiptAccess.OwnerProbe = () => true;
        PosApp.ActiveShiftId = null;
        PosApp.PosCashboxId = null;
    }

    public void Dispose()
    {
        CarcassCreateDialog.CanCreateProbe = _canCreate;
        CarcassCreateDialog.SharedModeProbe = _shared;
        CarcassCreateDialog.PostOverrideForTests = _post;
        CarcassCreateDialog.ConfirmCloseForTests = null;
        MeatCarcassCreate.ResetPendingForTests();
        MeatCarcassCreate.PendingFileOverride = null;
        if (File.Exists(_pendingFile))
            File.Delete(_pendingFile);
        QuickReceiptAccess.OwnerProbe = _ownerProbe;
        PosApp.ActiveShiftId = _shift;
        PosApp.PosCashboxId = _cashbox;
    }

    private static readonly SupplierInfo Alpha = new("cc-s1", "ОсОО «Альфа Дистрибуция Бишкек» мясокомбинат", "+996700000001", "", "", "", "", "", "", "", null);

    private static (string Id, string Name)[] Parts(int count) =>
        Enumerable.Range(1, count).Select(i => ($"p{i}", i % 3 == 0 ? $"Говядина лопаточная часть первой категории охлаждённая, длинное название №{i}" : $"Вырезка {i}")).ToArray();

    private static CarcassCreateDialog Dialog(bool pickSupplier = true)
    {
        var d = new CarcassCreateDialog([]);
        d.SetSuppliersForTests([Alpha], pickSupplier ? Alpha : null);
        d.SetCashboxesForTests([("c1", "Основная касса компании"), ("c2", "Касса расходов")]);
        return d;
    }

    public static IEnumerable<object[]> Sizes() => NewWindowCheck.Matrix();

    private static T ById<T>(Visual root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetAutomationId(c) == id);

    private static async Task Click(Window window, Button button)
    {
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(8);
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ раскладка

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_Filled_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        CarcassCreateDialog.SharedModeProbe = () => false; // 2026-12-26 (Т1): самая тесная раскладка — у каждой из 12 частей поле «кг»
        await NewWindowCheck.Check(() => Dialog(), "carcass-create", theme, lang, new UiSize(w, h), after: window =>
        {
            var d = (CarcassCreateDialog)window;
            d.FillForTests("other", new string('Н', 64), "450,5", "520,75", kindText: new string('К', 40), paid: "100000");
            d.SetPartsForTests(Parts(12));
            d.ChoosePayForTests("prepayment");
            UiShot.Settle(6);
            d.TotalText.Should().NotBe("—", "сумма закупки считается сама");
            return Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_EmptyWithError_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => Dialog(pickSupplier: false), "carcass-create-empty", theme, lang, new UiSize(w, h), after: async window =>
        {
            await ((CarcassCreateDialog)window).SubmitForTestsAsync();
            ((CarcassCreateDialog)window).ErrorText.Should().NotBeEmpty("без поставщика туша не создаётся");
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_DoneState_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        CarcassCreateDialog.PostOverrideForTests = (_, _) => Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "2026-12-0042", "c1"));
        await NewWindowCheck.Check(() => Dialog(), "carcass-create-done", theme, lang, new UiSize(w, h), after: async window =>
        {
            var d = (CarcassCreateDialog)window;
            d.FillForTests("bull", "Чуйская", "300", "480");
            d.SetPartsForTests(Parts(4));
            await d.SubmitForTestsAsync();
            d.ResultText.Should().Contain("2026-12-0042");
        });
    }

    // ------------------------------------------------------------------ проверка ввода

    [AvaloniaFact]
    public async Task Validation_asks_for_supplier_kind_name_weight_price_and_parts_in_order()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var sent = 0;
        CarcassCreateDialog.PostOverrideForTests = (_, _) =>
        {
            sent++;
            return Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "1"));
        };
        var d = Dialog(pickSupplier: false);
        d.Show();
        try
        {
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("поставщика");
            d.SetSuppliersForTests([Alpha], Alpha);
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("вид животного");
            d.FillForTests("other", "", "", "");
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("свой вид");
            d.FillForTests("bull", "", "", "");
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("название");
            d.FillForTests("bull", "Чуйская", "", "");
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("вес туши");
            d.FillForTests("bull", "Чуйская", "250", "");
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("цену");
            d.FillForTests("bull", "Чуйская", "250", "800");
            d.TotalText.Should().Contain("200", $"сразу после ввода: weight=[{ById<TextBox>(d, "carcass-create-weight").Text}] price=[{ById<TextBox>(d, "carcass-create-price").Text}]");
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("часть");
            sent.Should().Be(0, "пока поля не в порядке, на сервер ничего не уходит");
            d.TotalText.Should().Contain("200");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ запрос, двойное нажатие, ключ

    [AvaloniaFact]
    public async Task Request_has_kind_and_name_in_the_title_and_parts_without_qty_and_success_shows_the_server_number()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        MeatCarcassCreateRequest? seen = null;
        CarcassCreateDialog.PostOverrideForTests = (r, _) =>
        {
            seen = r;
            return Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "12", "c-12"));
        };
        var d = Dialog();
        d.Show();
        try
        {
            d.FillForTests("bull", "Чуйская", "250", "800");
            d.SetPartsForTests(Parts(3));
            d.ChoosePayForTests("transfer");
            await d.SubmitForTestsAsync();

            seen.Should().NotBeNull();
            seen!.Title.Should().Be("Бык — Чуйская");
            seen.SupplierId.Should().Be("cc-s1");
            seen.WeightKg.Should().Be(250m);
            seen.PricePerKg.Should().Be(800m);
            seen.PaymentType.Should().Be("transfer");
            seen.CashboxId.Should().NotBeNullOrEmpty();
            seen.Parts.Should().HaveCount(3).And.OnlyContain(p => p.Qty == null, "у частей количества нет");
            seen.Mode.Should().Be(ServerCarcasses.SharedMode, "режим «общий вес»");
            d.TotalText.Should().Contain("200");
            d.ResultText.Should().Contain("Туша №12 создана");
            d.Outcome!.Ok.Should().BeTrue();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task A_second_press_while_the_request_runs_sends_nothing()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var calls = 0;
        var gate = new TaskCompletionSource<MeatCarcassCreateOutcome>();
        CarcassCreateDialog.PostOverrideForTests = (_, _) =>
        {
            calls++;
            return gate.Task;
        };
        var d = Dialog();
        d.Show();
        try
        {
            d.FillForTests("cow", "Алай", "200", "700");
            d.SetPartsForTests(Parts(2));
            var first = d.SubmitForTestsAsync();
            UiShot.Settle(4);
            d.Busy.Should().BeTrue();
            d.OkButtonForTests.IsEnabled.Should().BeFalse("на время запроса «Создать» заблокирована");
            await d.SubmitForTestsAsync(); // второе нажатие (Enter / клик) — ничего не шлёт
            calls.Should().Be(1);
            gate.SetResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "3"));
            await first;
            calls.Should().Be(1);
            d.Busy.Should().BeFalse();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task After_a_lost_answer_the_retry_goes_with_the_same_key_and_same_request()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var keys = new List<string>();
        var requests = new List<MeatCarcassCreateRequest>();
        var answers = new Queue<MeatCarcassCreateOutcome>([
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NoAnswer, MeatCarcassCreate.NoAnswerText()),
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "9"),
        ]);
        CarcassCreateDialog.PostOverrideForTests = (r, key) =>
        {
            requests.Add(r);
            keys.Add(key);
            return Task.FromResult(answers.Dequeue());
        };
        var d = Dialog();
        d.Show();
        try
        {
            d.FillForTests("yak", "Нарын", "180", "650");
            d.SetPartsForTests(Parts(2));
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("Повторить");
            d.ResultText.Should().BeEmpty();

            await d.SubmitForTestsAsync();

            keys.Should().HaveCount(2);
            keys[1].Should().Be(keys[0], "повтор той же попытки — тот же Idempotency-Key");
            requests[1].Should().BeSameAs(requests[0], "и тот же запрос");
            d.ResultText.Should().Contain("Туша №9 создана");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Closing_after_a_lost_answer_asks_first_and_reopening_with_the_same_data_reuses_the_key()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var keys = new List<string>();
        var answers = new Queue<MeatCarcassCreateOutcome>([
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NoAnswer, MeatCarcassCreate.NoAnswerText()),
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "9"),
        ]);
        CarcassCreateDialog.PostOverrideForTests = (_, key) =>
        {
            keys.Add(key);
            return Task.FromResult(answers.Dequeue());
        };
        var asked = 0;
        var answer = false;
        CarcassCreateDialog.ConfirmCloseForTests = () =>
        {
            asked++;
            return Task.FromResult(answer);
        };
        var first = Dialog();
        first.Show();
        try
        {
            first.FillForTests("yak", "Нарын", "180", "650");
            first.SetPartsForTests(Parts(2));
            await first.SubmitForTestsAsync();
            first.ErrorText.Should().Contain("Повторить");

            await first.CloseForTestsAsync(); // «Отмена» — спрашивает, окно остаётся
            asked.Should().Be(1);
            first.IsVisible.Should().BeTrue("ответили «остаться»");

            answer = true;
            await first.CloseForTestsAsync();
            asked.Should().Be(2);
            UiShot.Settle(4);
            first.IsVisible.Should().BeFalse("подтвердили закрытие");
        }
        finally
        {
            first.Close();
            UiShot.Pump();
        }

        // окно открыли снова и ввели то же самое
        var second = Dialog();
        second.Show();
        try
        {
            second.FillForTests("yak", "Нарын", "180", "650");
            second.SetPartsForTests(Parts(2));
            await second.SubmitForTestsAsync();

            keys.Should().HaveCount(2);
            keys[1].Should().Be(keys[0], "после закрытия без ответа тот же ключ: сервер не создаст вторую тушу");
            second.ResultText.Should().Contain("Туша №9 создана");
        }
        finally
        {
            second.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Opening_after_a_lost_answer_warns_and_retry_sends_the_same_request_with_the_same_key()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var keys = new List<string>();
        var sent = new List<MeatCarcassCreateRequest>();
        var answers = new Queue<MeatCarcassCreateOutcome>([
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NoAnswer, MeatCarcassCreate.NoAnswerText()),
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "12"),
        ]);
        CarcassCreateDialog.PostOverrideForTests = (r, key) =>
        {
            sent.Add(r);
            keys.Add(key);
            return Task.FromResult(answers.Dequeue());
        };
        CarcassCreateDialog.ConfirmCloseForTests = () => Task.FromResult(true);

        var clean = Dialog();
        clean.PendingVisibleForTests.Should().BeFalse("попыток без ответа нет — предупреждения нет");
        clean.Close();

        var first = Dialog();
        first.Show();
        try
        {
            first.FillForTests("bull", "Чуйская", "450", "520");
            first.SetPartsForTests(Parts(3));
            await first.SubmitForTestsAsync();
            first.PendingVisibleForTests.Should().BeFalse("в самом окне уже «Повторить»");
            await first.CloseForTestsAsync();
        }
        finally
        {
            first.Close();
            UiShot.Pump();
        }

        // окно открыли снова — поля пустые, но предупреждение о прошлой туше есть
        var second = Dialog();
        second.Show();
        try
        {
            second.PendingVisibleForTests.Should().BeTrue();
            second.PendingTextForTests.Should().Contain("могла создаться").And.Contain("Альфа").And.Contain("450");
            ById<Button>(second, "carcass-create-pending-retry").IsVisible.Should().BeTrue();

            await second.RetryPendingForTestsAsync();

            keys.Should().HaveCount(2);
            keys[1].Should().Be(keys[0], "«Повторить ту же» — тот же ключ");
            sent[1].Should().BeEquivalentTo(sent[0], "уходит сохранённый запрос: дата и порядок частей не меняются");
            second.ResultText.Should().Contain("Туша №12 создана");
            second.PendingVisibleForTests.Should().BeFalse("сервер ответил");
        }
        finally
        {
            second.Close();
            UiShot.Pump();
        }
        MeatCarcassCreate.LastUnanswered().Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Retry_the_same_puts_everything_that_goes_to_the_server_back_on_the_screen()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var sent = new List<MeatCarcassCreateRequest>();
        var keys = new List<string>();
        CarcassCreateDialog.PostOverrideForTests = (r, key) =>
        {
            sent.Add(r);
            keys.Add(key);
            return Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NoAnswer, MeatCarcassCreate.NoAnswerText()));
        };
        CarcassCreateDialog.ConfirmCloseForTests = () => Task.FromResult(true);
        var first = Dialog();
        first.Show();
        try
        {
            first.FillForTests("other", "Чуйская", "450", "520", kindText: "Зубр", paid: "100000");
            first.SetPartsForTests(Parts(3));
            first.ChoosePayForTests("prepayment");
            first.ChooseTermForTests(14);
            first.ChooseCashboxForTests(1);
            await first.SubmitForTestsAsync();
            await first.CloseForTestsAsync();
        }
        finally
        {
            first.Close();
            UiShot.Pump();
        }

        var second = Dialog();
        second.Show();
        try
        {
            second.KindCodeForTests.Should().BeEmpty("окно открыто заново — пусто");
            await second.RetryPendingForTestsAsync();

            sent.Should().HaveCount(2);
            keys[1].Should().Be(keys[0]);
            sent[1].Should().BeEquivalentTo(sent[0]);
            second.KindCodeForTests.Should().Be("other", "вид разобран из названия «Зубр — Чуйская»");
            second.KindTextForTests.Should().Be("Зубр");
            second.NameTextForTests.Should().Be("Чуйская");
            second.TermDaysForTests.Should().Be(14, "срок долга = дата срока − дата поступления");
            second.CashboxIndexForTests.Should().Be(1, "касса компании, из которой платили");
            ById<TextBox>(second, "carcass-create-weight").Text.Should().Contain("450");
            ById<TextBox>(second, "carcass-create-price").Text.Should().Contain("520");
            ById<TextBox>(second, "carcass-create-paid").Text.Should().Contain("100");
        }
        finally
        {
            second.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ 2026-12-22: цена за кг ИЛИ сумма закупки (владелец: «должны быть оба способа»)

    private static decimal Num(string text) => decimal.Parse(text.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);

    [AvaloniaFact]
    public async Task Total_or_price_whichever_was_typed_last_leads_and_weight_change_recalculates_the_other()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        MeatCarcassCreateRequest? seen = null;
        CarcassCreateDialog.PostOverrideForTests = (r, _) =>
        {
            seen = r;
            return Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "15", "c-15"));
        };
        var d = Dialog();
        d.Show();
        try
        {
            // вес + сумма → цена за кг считается сама (на экране до 2 знаков)
            d.FillForTests("bull", "Чуйская", "87,5", "");
            d.TypeTotalForTests("50000");
            UiShot.Settle(6); // события TextChanged приходят с задержкой — ведущее поле не должно перескочить
            d.TotalLeadsForTests.Should().BeTrue();
            Num(d.PriceFieldText).Should().Be(571.43m);
            d.TotalFieldText.Should().Be("50000");
            d.TotalText.Should().Contain("50");
            d.MoneyHintText.Should().StartWith("Цена за кг считается сама", "2026-12-22 (аудит): видно, какое поле посчитано");

            // смена веса: ведёт сумма — пересчитывается цена, сумма та же
            d.TypeWeightForTests("100");
            UiShot.Settle(6);
            Num(d.PriceFieldText).Should().Be(500m);
            d.TotalFieldText.Should().Be("50000");
            d.TotalLeadsForTests.Should().BeTrue();

            // вес 0 — на ноль не делим, ведомое поле пустое
            d.TypeWeightForTests("0");
            UiShot.Settle(6);
            d.PriceFieldText.Should().BeEmpty();
            d.TotalFieldText.Should().Be("50000");
            d.TotalText.Should().Be("—");

            // вписали цену — теперь ведёт она, сумма считается сама
            d.TypeWeightForTests("120");
            d.TypePriceForTests("600");
            UiShot.Settle(6);
            d.TotalLeadsForTests.Should().BeFalse();
            Num(d.TotalFieldText).Should().Be(72000m);
            d.MoneyHintText.Should().StartWith("Сумма считается сама");
            d.TypeWeightForTests("125");
            UiShot.Settle(6);
            d.PriceFieldText.Should().Be("600");
            Num(d.TotalFieldText).Should().Be(75000m);

            // снова сумма → на сервер уходит total (ровно вписанная сумма), цена — 4 знака только для показа
            d.TypeWeightForTests("87,5");
            d.TypeTotalForTests("50000");
            UiShot.Settle(6);
            d.SetPartsForTests(Parts(2));
            d.ChoosePayForTests("debt");
            await d.SubmitForTestsAsync();

            d.ErrorText.Should().BeEmpty();
            seen.Should().NotBeNull();
            seen!.Total.Should().Be(50000m);
            seen.PricePerKg.Should().Be(571.4286m);
            seen.WeightKg.Should().Be(87.5m);
            var body = MeatCarcassCreate.Body(seen);
            body["total"].Should().Be("50000.00");
            body.ContainsKey("price_per_kg").Should().BeFalse();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task By_price_the_request_has_no_total_and_a_total_with_3_decimals_is_refused()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        MeatCarcassCreateRequest? seen = null;
        CarcassCreateDialog.PostOverrideForTests = (r, _) =>
        {
            seen = r;
            return Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "16", "c-16"));
        };
        var d = Dialog();
        d.Show();
        try
        {
            d.FillForTests("cow", "Алай", "200", "");
            d.SetPartsForTests(Parts(1));
            d.ChoosePayForTests("debt");
            d.TypeTotalForTests("1000,005");
            await d.SubmitForTestsAsync();
            seen.Should().BeNull();
            d.ErrorText.Should().Contain("2 знаков");

            d.TypePriceForTests("700");
            UiShot.Settle(6);
            await d.SubmitForTestsAsync();
            seen.Should().NotBeNull();
            seen!.Total.Should().BeNull("ведёт цена — шлётся price_per_kg");
            seen.PricePerKg.Should().Be(700m);
            MeatCarcassCreate.Body(seen)["price_per_kg"].Should().Be("700.00");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-22: 1024×600 — поле «Сумма закупки» стало вводом: подписи и поля не налезают и при вводе суммы.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(SmallScreens))]
    public async Task At_1024x600_the_editable_total_fits_and_nothing_overlaps(UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var screen = new UiSize(1024, 600);
        var d = Dialog();
        try
        {
            d.SetPartsForTests(Parts(3));
            d.FillForTests("bull", "Чуйская", "87,5", "");
            d.TypeTotalForTests("50000");
            ServiceFormsFitUiTests.ShowLikeInApp(d, screen);
            UiShot.Settle(6, 30);

            var total = ById<TextBox>(d, "carcass-create-total");
            total.IsEnabled.Should().BeTrue();
            total.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            var price = ById<TextBox>(d, "carcass-create-price");
            var tp = total.TranslatePoint(default, d)!.Value;
            var pp = price.TranslatePoint(default, d)!.Value;
            new Rect(tp, total.Bounds.Size).Intersects(new Rect(pp, price.Bounds.Size)).Should().BeFalse("поля цены и суммы не налезают");
            ServiceFormsFitUiTests.FitProblems(d, screen, formButtons: false).Should().BeEmpty();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }

    /// <summary>2026-12-22 (ревью В-1): сервер записал другую сумму закупки — под «Создано» предупреждение; на 1024×600 ничего не налезает.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(SmallScreens))]
    public async Task At_1024x600_the_sum_warning_after_create_is_shown_and_fits(UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var warning = MeatCarcassCreate.SumMismatchText(230000m, 234000m);
        CarcassCreateDialog.PostOverrideForTests = (_, _) => Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "42", "c1", warning));
        var screen = new UiSize(1024, 600);
        var d = Dialog();
        try
        {
            d.SetPartsForTests(Parts(3));
            d.FillForTests("bull", "Чуйская", "450", "");
            d.TypeTotalForTests("234000");
            ServiceFormsFitUiTests.ShowLikeInApp(d, screen);
            await d.SubmitForTestsAsync();
            UiShot.Settle(6, 30);

            d.ResultText.Should().Contain("42").And.Contain(warning);
            ById<TextBlock>(d, "carcass-create-sum-warning").IsVisible.Should().BeTrue();
            ServiceFormsFitUiTests.FitProblems(d, screen, formButtons: false).Should().BeEmpty();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }

    public static IEnumerable<object[]> SmallScreens() => new[] { (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Uzbek) }.Select(v => new object[] { v.Item1, v.Item2 });

    /// <summary>1024×600: окно не выше экрана, «Создать» и «Отмена» целиком внутри окна (внизу), содержимое прокручивается.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(SmallScreens))]
    public async Task At_1024x600_the_buttons_stay_on_the_screen_and_the_content_scrolls(UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var screen = new UiSize(1024, 600);
        var d = Dialog();
        try
        {
            d.SetPartsForTests(Parts(12));
            d.FillForTests("other", new string('Н', 64), "450,5", "520,75", kindText: new string('К', 40), paid: "100000");
            d.ChoosePayForTests("prepayment");
            ServiceFormsFitUiTests.ShowLikeInApp(d, screen);
            UiShot.Settle(6, 30);

            d.Bounds.Height.Should().BeLessThanOrEqualTo(screen.Height - 16 + 1, "окно не выше экрана 1024×600");
            foreach (var id in new[] { "carcass-create-ok", "carcass-create-cancel" })
            {
                var b = ById<Button>(d, id);
                var top = b.TranslatePoint(default, d)!.Value.Y;
                top.Should().BeGreaterThanOrEqualTo(0, id);
                (top + b.Bounds.Height).Should().BeLessThanOrEqualTo(d.ClientSize.Height + 1, "кнопка «" + id + "» внизу окна, а не за экраном");
            }
            var scroll = d.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is Avalonia.Controls.StackPanel);
            scroll.Extent.Height.Should().BeGreaterThan(scroll.Viewport.Height, "12 частей и оплата не помещаются — содержимое прокручивается");
            ServiceFormsFitUiTests.FitProblems(d, screen, formButtons: false).Should().BeEmpty();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }

    [AvaloniaFact]
    public void The_shift_drawer_is_unavailable_without_a_cashbox_and_available_with_one()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = Dialog();
        d.Show();
        try
        {
            PosApp.ActiveShiftId = "shift-1";
            PosApp.PosCashboxId = null;
            d.ChoosePayForTests("cash");
            d.DrawerVisibleForTests.Should().BeFalse("смена без кассы смены: «из ящика» недоступно");

            PosApp.PosCashboxId = "cb-pos";
            d.ChoosePayForTests("cash");
            d.DrawerVisibleForTests.Should().BeTrue("и смена, и касса есть");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task A_server_refusal_is_shown_and_the_fields_stay_editable_with_a_fresh_key()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var keys = new List<string>();
        var answers = new Queue<MeatCarcassCreateOutcome>([
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.PartsExceedWeight, MeatCarcassCreate.PartsExceedWeightText()),
            new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "4"),
        ]);
        CarcassCreateDialog.PostOverrideForTests = (_, key) =>
        {
            keys.Add(key);
            return Task.FromResult(answers.Dequeue());
        };
        var d = Dialog();
        d.Show();
        try
        {
            d.FillForTests("horse", "Талас", "300", "900");
            d.SetPartsForTests(Parts(2));
            await d.SubmitForTestsAsync();
            d.ErrorText.Should().Contain("Вес частей больше веса туши");
            ById<TextBox>(d, "carcass-create-weight").IsEnabled.Should().BeTrue("после отказа поля доступны");
            d.OkButtonForTests.IsEnabled.Should().BeTrue();

            d.FillForTests("horse", "Талас", "320", "900");
            await d.SubmitForTestsAsync();

            d.ResultText.Should().Contain("Туша №4 создана");
            keys[1].Should().NotBe(keys[0], "после отказа по существу попытка новая");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Debt_needs_no_cashbox_and_sends_the_due_date()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        MeatCarcassCreateRequest? seen = null;
        CarcassCreateDialog.PostOverrideForTests = (r, _) =>
        {
            seen = r;
            return Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "5"));
        };
        var d = new CarcassCreateDialog([]);
        d.SetSuppliersForTests([Alpha], Alpha); // касс компании нет: при долге они не нужны
        d.Show();
        try
        {
            d.FillForTests("calf", "Иссык-Куль", "90", "850");
            d.SetPartsForTests(Parts(1));
            d.ChoosePayForTests("debt");
            await d.SubmitForTestsAsync();

            seen.Should().NotBeNull();
            seen!.PaymentType.Should().Be("debt");
            seen.CashboxId.Should().BeNull();
            seen.FirstDueDate.Should().Be(DateTime.Today.AddDays(30));
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ вход из приёмки

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Receiving_button_is_shown_only_when_the_carcass_can_be_created(bool allowed)
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        CarcassCreateDialog.CanCreateProbe = () => allowed;
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
            UiShot.Settle(10);
            var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "carcass-create-button");
            button.Should().NotBeNull("кнопка создаётся в панели «Параметры»");
            button!.IsVisible.Should().Be(allowed);
            if (allowed)
                button.MinHeight.Should().BeGreaterThanOrEqualTo(44);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ 2026-12-26 (Т1): обычный режим — вес каждой части

    /// <summary>Живая проверка 26.12: без «общего веса» сервер отвечал 400 parts[0].qty «Обязательно», а окно вес частей не спрашивало. Теперь у каждой части поле «кг»:
    /// без него и при сумме частей больше веса туши — ошибка до отправки (ничего не уходит), с весами — qty в запросе и без mode=shared.</summary>
    [AvaloniaFact]
    public async Task Without_shared_mode_each_part_needs_kg_and_the_request_carries_qty()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        CarcassCreateDialog.SharedModeProbe = () => false;
        MeatCarcassCreateRequest? seen = null;
        var posts = 0;
        CarcassCreateDialog.PostOverrideForTests = (r, _) =>
        {
            posts++;
            seen = r;
            return Task.FromResult(new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", "13", "c-13"));
        };
        var d = Dialog();
        d.Show();
        try
        {
            d.FillForTests("ram", "Проверка 26.12", "10", "100");
            d.SetPartsForTests([("p1", "Вырезка"), ("p2", "Рёбра")]);
            d.ChoosePayForTests("debt");
            UiShot.Settle(2);
            d.PartKgVisibleForTests("p1").Should().BeTrue("у части — поле «кг»");

            await d.SubmitForTestsAsync();
            posts.Should().Be(0, "без веса части запрос не уходит");
            d.ErrorText.Should().Contain("Вырезка").And.Contain("кг");

            d.TypePartKgForTests("p1", "6");
            d.TypePartKgForTests("p2", "5");
            await d.SubmitForTestsAsync();
            posts.Should().Be(0, "части тяжелее туши");
            d.ErrorText.Should().Contain("тяжелее туши");

            d.TypePartKgForTests("p2", "3,5");
            await d.SubmitForTestsAsync();
            posts.Should().Be(1);
            seen!.Parts.Select(p => p.Qty).Should().Equal(6m, 3.5m);
            seen.Mode.Should().BeNull("общего веса нет — mode не шлём");
            var body = System.Text.Json.JsonSerializer.Serialize(MeatCarcassCreate.Body(seen));
            body.Should().Contain("\"qty\":\"6.000\"").And.Contain("\"qty\":\"3.500\"").And.NotContain("\"mode\"");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Shared_mode_has_no_kg_fields()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = Dialog();
        d.Show();
        try
        {
            d.SetPartsForTests([("p1", "Вырезка")]);
            UiShot.Settle(2);
            d.PartKgVisibleForTests("p1").Should().BeFalse("«общий вес»: продажа списывается с веса туши, кг частей не нужны");
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Open_over_a_hidden_owner_does_not_throw()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        var outcome = await CarcassCreateDialog.OpenAsync(owner);
        outcome.Should().BeNull("владелец скрыт — окно не открывается и не падает");
    }
}
