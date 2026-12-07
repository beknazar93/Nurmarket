using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 5): консигнация в окнах — «Консигнация» (поля, подписи и кнопки не налезают на 1920×1080, 1366×768, 1024×768, обычная и сенсорная тема,
/// ru / ky / uz; карточки: к начислению, не завершено, не посчитано), потоки «Начислить долг за проданное» и «Вернуть непроданное» с подтверждением, закрытые кнопки у кассира, пятый способ оплаты
/// «На реализацию» в окне оплаты прихода, строка «На реализации» и кнопка «Консигнация» в «Закупках». Сервер подменён, журнал закупок — в памяти.</summary>
[Collection("UiScenarios")]
public sealed class ConsignmentUiTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 1, 10, 0, 0);
    private readonly bool _readOnly = PurchasesStore.ReadOnly;
    private readonly string? _dataDir = PurchasesStore.DataDirOverride;
    private readonly Func<bool>? _ownerProbe = QuickReceiptAccess.OwnerProbe;
    private readonly Func<bool>? _openProbe = QuickReceiptAccess.OpenProbe;
    private readonly Func<ConsignmentService>? _service = ConsignmentWindow.ServiceForTests;
    private readonly Func<string, Task<bool>>? _confirm = ConsignmentWindow.ConfirmForTests;
    private readonly Func<string, Task<IReadOnlyList<SupplierDeal>>>? _deals = PurchasesWindow.DealsLoaderForTests;

    public ConsignmentUiTests()
    {
        TestHost.Ensure();
        PurchasesStore.ReadOnly = true;
        PurchasesStore.Load().Consignments.Clear();
        QuickReceiptAccess.OwnerProbe = () => true;
        QuickReceiptAccess.OpenProbe = () => true;
        PurchasesWindow.DealsLoaderForTests = _ => Task.FromResult<IReadOnlyList<SupplierDeal>>([]);
    }

    public void Dispose()
    {
        PurchasesStore.ReadOnly = _readOnly;
        PurchasesStore.DataDirOverride = _dataDir;
        QuickReceiptAccess.OwnerProbe = _ownerProbe;
        QuickReceiptAccess.OpenProbe = _openProbe;
        ConsignmentWindow.ServiceForTests = _service;
        ConsignmentWindow.ConfirmForTests = _confirm;
        PurchasesWindow.DealsLoaderForTests = _deals;
    }

    public static IEnumerable<object[]> Sizes() => NewWindowCheck.Matrix();

    // ------------------------------------------------------------------ подставной сервер

    private sealed class Stub : IConsignmentGateway
    {
        public readonly Dictionary<string, (DateTime At, string Name, double Qty, double Price, double Returned)> Receipts = new();
        public readonly Dictionary<string, List<ConsignmentSaleEvent>> Sales = new();
        public readonly HashSet<string> Unreadable = new();
        public readonly List<SupplierDebtRequest> Debts = new();
        public readonly List<IDictionary<string, object?>> Returns = new();
        // 2026-12-06 (ревью денег): сделки-долги «на сервере» (RecordDebtAsync дописывает их сам), очередь неотправленных продаж этой кассы.
        public readonly List<SupplierDeal> Deals = new();
        public Dictionary<string, double>? Pending = new();
        public bool DealsFail;

        public Stub Charged(string receiptId, double amount, int n = 1)
        {
            Deals.Add(new SupplierDeal("deal-" + receiptId + n, "Долг", "debt", amount, 0, amount, null, DateTime.Now, $"consign:{receiptId}-{n} · приход", [], [], []));
            return this;
        }

        public Stub Receipt(string id, string name, double qty, double price, double sold = 0)
        {
            Receipts[id] = (T0, name, qty, price, 0);
            Sales["p-" + id] = sold > 0 ? [new ConsignmentSaleEvent(T0.AddDays(1), sold)] : [];
            return this;
        }

        private SupplierReceipt Build(string id)
        {
            var r = Receipts[id];
            return new SupplierReceipt(id, "sup-" + id, "Поставщик " + id + " Бишкек Опт", "кассир", r.At, 1, r.Qty * r.Price, 0,
                [new SupplierReceiptLine("l-" + id, "p-" + id, r.Name, "", r.Qty, r.Price, r.Returned, "шт")], Comment: "комментарий: " + ConsignmentRules.Marker + " привезли", NumberDisplay: "ПР-" + id);
        }

        public Task<ConsignmentReceipts> ReceiptsAsync(CancellationToken ct) => Task.FromResult(new ConsignmentReceipts(Receipts.Keys.Select(Build).ToList()));

        public Task<IReadOnlyList<SupplierDeal>> DealsAsync(string supplierId, CancellationToken ct) =>
            DealsFail ? throw new HttpRequestException("deals down") : Task.FromResult<IReadOnlyList<SupplierDeal>>(Deals.ToList());

        public Task<IReadOnlyDictionary<string, double>?> PendingSalesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<string, double>?>(Pending);

        public Task<SupplierReceipt?> ReceiptAsync(string id, CancellationToken ct) => Task.FromResult(Receipts.ContainsKey(id) ? Build(id) : null);

        public Task<IReadOnlyList<ConsignmentSaleEvent>?> SaleEventsAsync(string productId, DateTime since, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ConsignmentSaleEvent>?>(Unreadable.Contains(productId) ? null : Sales.GetValueOrDefault(productId) ?? []);

        public Task<SupplierReturnPosted> PostReturnAsync(string supplierId, IDictionary<string, object?> body, string idempotencyKey, CancellationToken ct)
        {
            Returns.Add(body);
            var id = ((string)body["receipt_id"]!);
            var qty = ((IEnumerable<Dictionary<string, object?>>)body["items"]!).Sum(i => double.Parse((string)i["qty"]!, System.Globalization.CultureInfo.InvariantCulture));
            var r = Receipts[id];
            Receipts[id] = (r.At, r.Name, r.Qty, r.Price, r.Returned + qty);
            return Task.FromResult(new SupplierReturnPosted("ret-" + Returns.Count, null));
        }

        // 2026-12-06 (второе ревью): журнал записи долгов в стенде пуст; снятие строки очереди — всегда «снята»
        public readonly List<string> Cancelled = new();

        public IReadOnlyList<int> QueuedChargeNumbers(string receiptId) => [];

        public Task<DebtQueueCancel> CancelQueuedChargeAsync(string marker, CancellationToken ct)
        {
            Cancelled.Add(marker);
            return Task.FromResult(DebtQueueCancel.Removed);
        }

        public Task<SupplierDebtResult> RecordDebtAsync(SupplierDebtRequest request, CancellationToken ct)
        {
            Debts.Add(request);
            Deals.Add(new SupplierDeal("deal-" + Debts.Count, "Долг", "debt", request.Amount, 0, request.Amount, null, DateTime.Now, request.Marker + " · приход", [], [], []));
            return Task.FromResult(new SupplierDebtResult(SupplierDebtResultKind.Created, "deal-" + Debts.Count, request.Amount, null));
        }
    }

    private static Stub Three()
    {
        var stub = new Stub().Receipt("A", "Шампунь «Тест» 400 мл", 10, 100, sold: 4).Receipt("B", "Мыло хозяйственное брусок", 20, 35.5, sold: 7).Receipt("C", "Крем для рук с очень длинным названием для проверки переноса", 6, 250);
        stub.Unreadable.Add("p-C");
        // B — начисление, которое не завершилось (долг не записался): кнопка «Повторить начисление».
        PurchasesStore.TrySaveConsignment(new ConsignmentDoc
        {
            Id = "B", SupplierId = "sup-B", SupplierName = "Поставщик B Бишкек Опт", Number = "ПР-B", ReceivedAt = T0,
            Charges = [new ConsignmentCharge { N = 1, Marker = "consign:B-1", Amount = 248.5, At = T0.AddDays(2), Done = false, Error = "сервер не ответил", Lines = [new ConsignmentQty { ProductId = "p-B", Qty = 7 }] }],
        }, out _);
        return stub;
    }

    private static ConsignmentWindow Open(Stub stub, Func<string?>? refusal = null)
    {
        ConsignmentWindow.ServiceForTests = () => new ConsignmentService(stub, refusal ?? (() => null));
        return new ConsignmentWindow();
    }

    // ------------------------------------------------------------------ окно

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_ThreeCards_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var stub = Three();
        await NewWindowCheck.Check(() => Open(stub), "consignment", theme, lang, new UiSize(w, h), after: async window =>
        {
            await ((ConsignmentWindow)window).LoadAsync();
            ((ConsignmentWindow)window).Snapshot!.Items.Should().HaveCount(3);
        });
    }

    [AvaloniaFact]
    public async Task Window_Empty_ShowsHint_AndNoMoneyButtons()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Open(new Stub());
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(8, 30);
            window.StatusText.Should().Contain("«На реализацию (консигнация)»");
            UiDrive.AllText(window).Should().NotContain("Начислить долг");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_ShowsSoldToChargeAndPendingStates()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Open(Three());
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(10, 30);
            var text = UiDrive.AllText(window);
            text.Should().Contain("К начислению 400").And.Contain("Не посчитано").And.Contain("Не завершено");
            text.Should().Contain("Повторить начисление", "у B начисление не завершено");
            text.Should().Contain("Начислить долг за проданное");
            window.ButtonsForTests("A").Should().Be(("Начислить долг за проданное", true, "Вернуть непроданное", true));
            window.ButtonsForTests("C")!.Value.ChargeEnabled.Should().BeFalse("продажи не прочитались — деньги закрыты");
            window.ButtonsForTests("C")!.Value.ReturnEnabled.Should().BeFalse();
            window.ButtonsForTests("B")!.Value.Charge.Should().Be("Повторить начисление");
            window.ButtonsForTests("B")!.Value.ChargeEnabled.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_Cashier_MoneyButtonsClosed_AndClickGivesRefusal()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        QuickReceiptAccess.OwnerProbe = () => false;
        var stub = Three();
        var asked = false;
        ConsignmentWindow.ConfirmForTests = q =>
        {
            asked = true;
            return Task.FromResult(true);
        };
        var window = Open(stub, () => "нет прав");
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(8, 30);
            var a = window.ButtonsForTests("A")!.Value;
            a.ChargeEnabled.Should().BeFalse();
            a.ReturnEnabled.Should().BeFalse();
            UiDrive.AllText(window).Should().Contain("владелец или администратор");
            await window.ChargeClickAsync("A");
            await window.ReturnClickAsync("A");
            asked.Should().BeFalse("права проверяются до вопроса");
            window.ErrorText.Should().Contain("владелец или администратор");
            stub.Debts.Should().BeEmpty();
            stub.Returns.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_Charge_AsksWithAmount_ThenRecordsDebtOnce()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = new Stub().Receipt("A", "Шампунь", 10, 100, sold: 4);
        var question = "";
        ConsignmentWindow.ConfirmForTests = text =>
        {
            question = text;
            return Task.FromResult(true);
        };
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            await window.ChargeClickAsync("A");
            UiShot.Settle(8, 30);
            question.Should().Contain("400").And.Contain("Поставщик A");
            stub.Debts.Should().ContainSingle().Which.Should().Match<SupplierDebtRequest>(d => d.Marker == "consign:A-1" && Math.Abs(d.Amount - 400) < 0.001);
            window.InfoText.Should().Contain("КН-ПР-A-1");
            window.ErrorText.Should().BeEmpty();
            window.ButtonsForTests("A")!.Value.ChargeEnabled.Should().BeFalse("проданное начислено — второй раз нечего");
            await window.ChargeClickAsync("A");
            stub.Debts.Should().HaveCount(1);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_Charge_Declined_DoesNothing()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = new Stub().Receipt("A", "Шампунь", 10, 100, sold: 4);
        ConsignmentWindow.ConfirmForTests = q => Task.FromResult(false);
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            await window.ChargeClickAsync("A");
            await window.ReturnClickAsync("A");
            stub.Debts.Should().BeEmpty();
            stub.Returns.Should().BeEmpty();
            PurchasesStore.Consignments().SelectMany(c => c.Charges).Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_Return_AsksWithQuantity_ThenClosesReceipt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = new Stub().Receipt("A", "Шампунь", 10, 100, sold: 4);
        var question = "";
        ConsignmentWindow.ConfirmForTests = text =>
        {
            question = text;
            return Task.FromResult(true);
        };
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            await window.ChargeClickAsync("A");
            await window.ReturnClickAsync("A");
            UiShot.Settle(8, 30);
            question.Should().Contain("6").And.Contain("Остаток на складе уменьшится");
            var body = stub.Returns.Should().ContainSingle().Subject;
            body["compensation"].Should().Be("none");
            window.InfoText.Should().Contain("Непроданное возвращено");
            UiDrive.AllText(window).Should().Contain("Закрыто", "продано начислено, непроданное возвращено");
            window.ButtonsForTests("A")!.Value.ReturnEnabled.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ 2026-12-06: ревью денег — состояния «переначислено», «очередь продаж», «начисленное не прочитано»

    private static Stub ReviewStates()
    {
        // D: продано 10, начислено на сервере 1000, покупатель вернул 3 → «Начислено больше», возврат закрыт с причиной.
        // E: продано 4, но на кассе есть неотправленная продажа → возврат закрыт, начисление открыто.
        var stub = new Stub().Receipt("D", "Шампунь «Тест» 400 мл", 10, 100, sold: 10).Receipt("E", "Мыло хозяйственное брусок", 10, 100, sold: 4);
        stub.Sales["p-D"].Add(new ConsignmentSaleEvent(T0.AddDays(2), -3));
        stub.Charged("D", 1000);
        stub.Pending = new Dictionary<string, double> { ["p-E"] = 2 };
        return stub;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_ReviewStates_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var stub = ReviewStates();
        await NewWindowCheck.Check(() => Open(stub), "consignment-review", theme, lang, new UiSize(w, h), after: async window =>
        {
            await ((ConsignmentWindow)window).LoadAsync();
            ((ConsignmentWindow)window).Snapshot!.Items.Should().HaveCount(2);
        });
    }

    [AvaloniaFact]
    public async Task Window_Overcharged_ShowsReason_AndClosesReturn()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = ReviewStates();
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(10, 30);
            var text = UiDrive.AllText(window);
            text.Should().Contain("покупатель вернул этот товар после начисления").And.Contain("Начислено больше");
            var d = window.ButtonsForTests("D")!.Value;
            d.ReturnEnabled.Should().BeFalse("3 штуки уже оплачены поставщику — вернуть их нельзя");
            d.ChargeEnabled.Should().BeFalse("всё проданное уже начислено");
            await window.ReturnClickAsync("D");
            stub.Returns.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_QueuedSales_ClosesReturn_WithReason_ChargeStaysOpen()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = ReviewStates();
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(10, 30);
            UiDrive.AllText(window).Should().Contain("неотправленные продажи");
            var e = window.ButtonsForTests("E")!.Value;
            e.ChargeEnabled.Should().BeTrue();
            e.ReturnEnabled.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_ChargesNotRead_ClosesMoneyButtons_WithReason()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = new Stub().Receipt("A", "Шампунь", 10, 100, sold: 4);
        stub.DealsFail = true;
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(10, 30);
            var a = window.ButtonsForTests("A")!.Value;
            a.ChargeEnabled.Should().BeFalse();
            a.ReturnEnabled.Should().BeFalse();
            UiDrive.AllText(window).Should().Contain("Начисленное не прочитано");
            await window.ChargeClickAsync("A");
            stub.Debts.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_Retry_PendingCharge_UsesSameMarker()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = Three();
        var question = "";
        ConsignmentWindow.ConfirmForTests = text =>
        {
            question = text;
            return Task.FromResult(true);
        };
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            await window.ChargeClickAsync("B");
            question.Should().Contain("248,5", "сумма зафиксированного начисления, а не пересчёт");
            stub.Debts.Should().ContainSingle().Which.Marker.Should().Be("consign:B-1");
            window.ButtonsForTests("B")!.Value.Charge.Should().Be("Начислить долг за проданное");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ окно оплаты прихода

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task PaymentDialog_ConsignmentKind_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new PurchasePaymentDialog("Тест Альфа Дистрибуция Бишкек", 12, 12500.5), "payment-consignment", theme, lang, new UiSize(w, h), after: window =>
        {
            var chip = window.GetVisualDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) is { } n
                && (n.Contains("реализацию", StringComparison.OrdinalIgnoreCase) || n.Contains("Сатууга") || n.Contains("Sotuvga")));
            UiDrive.Click(window, chip);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task PaymentDialog_Consignment_GivesKindWithoutMoneyOrTerm()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dialog = new PurchasePaymentDialog("Альфа", 3, 900);
        try
        {
            using var shot = UiShot.Render(dialog, new UiSize(1366, 768));
            UiShot.Settle(6, 30);
            UiDrive.Click(dialog, UiDrive.ButtonByText(dialog, "На реализацию"));
            UiShot.Settle(4, 30);
            var text = UiDrive.AllText(dialog);
            text.Should().Contain("долг не записывается").And.Contain("На реализации: 900,00");
            text.Should().NotContain("Срок оплаты долга", "срок долга нужен только «в долг» и «предоплате»");
            UiDrive.Click(dialog, UiDrive.ButtonByText(dialog, "Подтвердить и оприходовать"));
            dialog.Result.Should().NotBeNull();
            dialog.Result!.Kind.Should().Be(PurchasePayKind.Consignment);
            dialog.Result.PaidNow.Should().Be(0);
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ «Закупки»

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task History_ConsignmentRow_ShowsPill_NoDebtBalance_ButtonFits(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var today = DateTime.Today;
        var receipts = new List<SupplierReceipt>
        {
            // сервер видит «в долг» (debt_amount заполнен), но это консигнация: «Остаток» не показываем
            new("c1", "sa", "Альфа Дистрибуция", "кассир", today.AddHours(10), 3, 1250, 0, [], Comment: "комментарий: " + ConsignmentRules.Marker + " привезли до пятницы",
                PaymentType: "debt", PaidAmount: 0, DebtAmount: 1111, PaidKnown: true, DebtKnown: true),
            new("r2", "sb", "Бета Опт", "кассир", today.AddDays(-1).AddHours(9), 2, 750, 0, [], PaidAmount: 750, DebtAmount: 0, PaidKnown: true, DebtKnown: true),
        };
        var window = new PurchasesWindow();
        try
        {
            using var shot = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(10);
            window.ShowReceipts(receipts, 2, 2000, 1, false);
            UiShot.Settle(12, 30);
            var text = UiDrive.AllText(window);
            if (lang == AppLanguage.Russian)
            {
                text.Should().Contain("На реализации");
                var digits = new string(text.Where(c => char.IsDigit(c) || c == '\n').ToArray());
                digits.Should().NotContain("111100", "остаток консигнации (debt_amount сервера) не показывается как долг");
                UiDrive.ButtonByText(window, "Консигнация").Should().NotBeNull();
            }
            var code = lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" };
            var problems = OverlapProbe.Find(window).ToList();
            problems.AddRange(TextClipChecker.Find(window, "purchases-history-consignment", code).Select(v => v.Detail));
            problems.Should().BeEmpty($"{w}x{h} {theme} {lang}: нет обрезания и налезания\n  " + string.Join("\n  ", problems));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ 2026-12-06: второе ревью — «Сверить с сервером» и «Отменить начисление»

    private static Stub SecondReviewStates()
    {
        // F: незаконченное начисление на 400 в журнале, а на сервере долг с этой меткой на 150 (конфликт) — «Сверить с сервером» и «Отменить начисление».
        // G: продано 4, покупатель вернул 2, незаконченное начисление на 400 до сервера не дошло — «Отменить начисление» (на сервере его нет).
        var stub = new Stub().Receipt("F", "Шампунь «Тест» 400 мл", 10, 100, sold: 4).Receipt("G", "Мыло хозяйственное брусок", 10, 100, sold: 4);
        stub.Sales["p-G"].Add(new ConsignmentSaleEvent(T0.AddDays(2), -2));
        stub.Charged("F", 150);
        foreach (var id in new[] { "F", "G" })
            PurchasesStore.TrySaveConsignment(new ConsignmentDoc
            {
                Id = id, SupplierId = "sup-" + id, SupplierName = "Поставщик " + id + " Бишкек Опт", Number = "ПР-" + id, ReceivedAt = T0,
                Charges = [new ConsignmentCharge { N = 1, Marker = $"consign:{id}-1", Amount = 400, At = T0.AddDays(2), Done = false, Error = "сервер не ответил", Lines = [new ConsignmentQty { ProductId = "p-" + id, Qty = 4 }] }],
            }, out _);
        return stub;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_ConflictAndCancelButtons_FitAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var stub = SecondReviewStates();
        await NewWindowCheck.Check(() => Open(stub), "consignment-conflict", theme, lang, new UiSize(w, h), after: async window =>
        {
            await ((ConsignmentWindow)window).LoadAsync();
            ((ConsignmentWindow)window).Snapshot!.Items.Should().HaveCount(2);
            ((ConsignmentWindow)window).ExtraButtonsForTests("F").Should().Be((true, true));
            ((ConsignmentWindow)window).ExtraButtonsForTests("G")!.Value.Reconcile.Should().BeFalse();
        });
    }

    [AvaloniaFact]
    public async Task Window_Conflict_ReconcileAsksWithBothAmounts_ThenAcceptsServerAmount()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = SecondReviewStates();
        var question = "";
        ConsignmentWindow.ConfirmForTests = text =>
        {
            question = text;
            return Task.FromResult(true);
        };
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(8, 30);
            UiDrive.AllText(window).Should().Contain("Сверить с сервером").And.Contain("Отменить начисление");
            window.ButtonsForTests("F")!.Value.ChargeEnabled.Should().BeFalse("начисленное расходится с сервером — начислять нельзя, пока не сверено");
            await window.ReconcileClickAsync("F");
            question.Should().Contain("150").And.Contain("400");
            stub.Debts.Should().BeEmpty("сверка денег не создаёт");
            window.InfoText.Should().Contain("Сверено с сервером");
            var charge = PurchasesStore.Consignments().Single(c => c.Id == "F").Charges.Single();
            charge.Done.Should().BeTrue();
            charge.Amount.Should().Be(150);
            window.ExtraButtonsForTests("F")!.Value.Reconcile.Should().BeFalse("расхождения больше нет");
            stub.Cancelled.Should().Contain("consign:F-1");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_PendingChargeLargerThanToCharge_CancelThenChargeAgain()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var stub = SecondReviewStates();
        var questions = new List<string>();
        ConsignmentWindow.ConfirmForTests = text =>
        {
            questions.Add(text);
            return Task.FromResult(true);
        };
        var window = Open(stub);
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(8, 30);
            await window.ChargeClickAsync("G");
            window.ErrorText.Should().Contain("Отменить начисление", "незаконченное начисление больше, чем к начислению сейчас");
            stub.Debts.Should().BeEmpty();
            await window.CancelChargeClickAsync("G");
            window.InfoText.Should().Contain("отменено");
            PurchasesStore.Consignments().Single(c => c.Id == "G").Charges.Should().BeEmpty();
            stub.Cancelled.Should().Contain("consign:G-1");
            await window.ChargeClickAsync("G");
            stub.Debts.Should().ContainSingle().Which.Amount.Should().Be(200, "пересчитано: продано 4 − возврат покупателя 2 = 2 × 100");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Window_Cashier_HasNoReconcileOrCancelButtons()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        QuickReceiptAccess.OwnerProbe = () => false;
        var stub = SecondReviewStates();
        var window = Open(stub, () => "нет прав");
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(8, 30);
            window.ExtraButtonsForTests("F").Should().Be((false, false));
            window.ExtraButtonsForTests("G").Should().Be((false, false));
            await window.ReconcileClickAsync("F");
            await window.CancelChargeClickAsync("G");
            PurchasesStore.Consignments().Single(c => c.Id == "F").Charges.Single().Amount.Should().Be(400, "кассир журнал не меняет");
            stub.Cancelled.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
