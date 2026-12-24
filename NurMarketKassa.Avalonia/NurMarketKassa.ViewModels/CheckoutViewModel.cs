using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;

namespace NurMarketKassa.ViewModels
{
    public class BankAccount
    {
        public string BankName { get; set; } = "";
        public string QrCodeImagePath { get; set; } = "";
        public string LogoPath { get; set; } = "";
    }

    public class ClientOption : INotifyPropertyChanged
    {
        public string Id { get; init; } = "";
        public string DisplayName { get; init; } = "";

        /// <summary>Имя и телефон по отдельности — для строки списка клиентов (2026-09-24).
        /// Если их не задали, берутся из DisplayName вида «Имя · телефон».</summary>
        public string Name
        {
            get => string.IsNullOrWhiteSpace(_name) ? SplitDisplay().Name : _name!;
            init => _name = value;
        }

        public string Phone
        {
            get => string.IsNullOrWhiteSpace(_phone) ? SplitDisplay().Phone : _phone!;
            init => _phone = value;
        }

        public bool HasPhone => !string.IsNullOrWhiteSpace(Phone);

        // 2026-10-23 (аудит, «выбор клиента не показывает долг»): метка «Долг: N сом» в строке списка клиентов. Сумма — из уже загруженных
        // долгов (общий кэш «Долги клиентов», новых запросов нет): окно выбора ставит DebtLookup; нет данных — 0 и метки нет.
        public static Func<string, double>? DebtLookup { get; set; }

        public double Debt => string.IsNullOrEmpty(Id) ? 0 : DebtLookup?.Invoke(Id) ?? 0;

        public bool HasDebt => Debt > 0.005;

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>2026-10-23: список долгов пришёл позже строки — перечитать метку «Долг: N» (место в строке уже занято, без прыжков).</summary>
        public void RefreshDebt()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Debt)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasDebt)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DebtText)));
        }

        public string DebtText => Tr.T($"Долг: {MoneyText.Som(Debt)}", $"Карыз: {MoneyText.Som(Debt)}", $"Debt: {MoneyText.Som(Debt)}",
            $"Borç: {MoneyText.Som(Debt)}", $"Qarz: {MoneyText.Som(Debt)}");

        /// <summary>Одна-две буквы для кружка слева: «Кайрат» → «К», «Нур Тест» → «НТ».</summary>
        public string Initials
        {
            get
            {
                var parts = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.TrimStart('|', '-', '.', '"'))
                    .Where(p => p.Length > 0)
                    .ToList();
                if (parts.Count == 0)
                    return "?";
                var letters = parts.Count == 1
                    ? parts[0][..1]
                    : string.Concat(parts[0][0], parts[1][0]);
                return letters.ToUpperInvariant();
            }
        }

        private readonly string? _name;
        private readonly string? _phone;

        private (string Name, string Phone) SplitDisplay()
        {
            var i = DisplayName.LastIndexOf(" · ", StringComparison.Ordinal);
            return i < 0 ? (DisplayName.Trim(), "") : (DisplayName[..i].Trim(), DisplayName[(i + 3)..].Trim());
        }
    }

    public partial class CheckoutViewModel : INotifyPropertyChanged
    {
        private readonly double _subtotal;
        private readonly double _lineDiscounts;
        private readonly string _initialPercent;
        private readonly string _initialSum;

        private string _paymentMethod = "cash";
        private string _cashReceived = "";
        private string _lastCashReceived = "";
        private string _errorMessage = "";
        private bool _isPrintReceiptEnabled = true;
        private BankAccount? _selectedBank;
        private ObservableCollection<BankAccount> _banks = new();

        private bool _isDiscountPercent = true;
        private string _discountInput = "0";
        private double _orderDiscountAmount;
        // 2026-11-01 (ответ Умара, округление): суммы строк и скидки строк без округления — скидка чека считается от них, итог округляется один раз.
        private decimal _subtotalExact;
        private decimal _lineDiscountsExact;
        private decimal _orderDiscountExact;
        private decimal _roundingAdjustment; // 2026-11-02 (К3-07): только для показа строки «Округление весовых»
        private bool _roundingWeighed;
        // 2026-12-24 (аудит кассы №12, Б-3): итог и сдача хранятся в decimal (до копейки), без накопления ошибки double; double — только для полей ввода и сравнения с ними.
        private decimal _effectiveTotalDue;
        private decimal _changeAmount;

        /// <summary>Итог как double — для разобранных полей ввода (они double) и подсказок.</summary>
        private double TotalDueD => (double)_effectiveTotalDue;
        private bool _isInsufficientCash;
        private bool _discountDirty;

        private readonly IClientsApiService? _clientsApi;
        private readonly ICustomerDisplayService? _customerDisplay;
        private List<ClientOption> _allClients = new();
        private bool _clientsLoaded;
        private bool _isLoadingClients;
        private ClientOption? _selectedClient;
        private string _clientSearchText = "";
        private string _newClientName = "";
        private string _newClientPhone = "";
        private string _newClientAddress = "";
        private bool _isAddingClient;
        // 2026-10-20, владелец (долг Д3): показ «0,00», как суммы везде; ввод принимает и точку, и запятую (ParseNonNegative).
        private string _debtCashReceived = "0,00";
        private string _mixedCashAmount = "";
        private string _mixedNonCashAmount = "";

        private double _clientLoyaltyBalance;
        private string _pointsToRedeemInput = "0";
        private double _pointsRedeemed;

        public CheckoutViewModel(
            CartTotalsCalculator.CartTotals totals,
            string initialPercent,
            string initialSum,
            IClientsApiService? clientsApi = null,
            ICustomerDisplayService? customerDisplay = null)
        {
            PropertyChanged += RaiseRedesignDependents; // 2026-10-30: показные свойства редизайна окна оплаты (CheckoutViewModel.Redesign.cs)
            _clientsApi = clientsApi;
            _customerDisplay = customerDisplay;
            _subtotal = totals.Subtotal;
            _lineDiscounts = totals.LineDiscounts;
            // Если «точных» сумм нет (CartTotals собран вручную) — берём округлённые.
            _subtotalExact = totals.SubtotalExact != 0m ? totals.SubtotalExact : (decimal)totals.Subtotal;
            _lineDiscountsExact = totals.LineDiscountsExact != 0m ? totals.LineDiscountsExact : (decimal)totals.LineDiscounts;
            _roundingAdjustment = totals.RoundingAdjustment;
            _roundingWeighed = totals.HasWeighedLines;
            _effectiveTotalDue = totals.TotalDueMoney;
            _initialPercent = initialPercent ?? "";
            _initialSum = initialSum ?? "";

            if (!string.IsNullOrWhiteSpace(_initialPercent) && !OrderDiscountHelper.IsEmptyOrZeroLike(_initialPercent))
            {
                _isDiscountPercent = true;
                _discountInput = _initialPercent;
            }
            else if (!string.IsNullOrWhiteSpace(_initialSum) && !OrderDiscountHelper.IsEmptyOrZeroLike(_initialSum))
            {
                _isDiscountPercent = false;
                _discountInput = _initialSum;
            }

            CashReceived = ShowDec(totals.TotalDue);
            _cashIsAuto = true; // 2026-12-05: сумму подставила касса — первое «+ купюра» начнёт с нуля
            _lastCashReceived = CashReceived;
            // 2026-09-29: последний выбор кассира в «Напечатать чек» (UserPreferences.CheckoutPrintReceipt);
            // кто его не трогал — как раньше, по «Печатать чек после оплаты» в настройках.
            _isPrintReceiptEnabled = UserPreferences.Instance.CheckoutPrintReceiptDefault;

            PayCommand = new RelayCommand(ExecutePay);
            ConfirmServerTotalCommand = new RelayCommand(ConfirmServerTotal); // 2026-12-24 (аудит №8, п. 3)
            // 2026-10-02, владелец: «добавь сюда аренду / прокат — и в чек с номером проката и суммой».
            RentalCommand = new RelayCommand(() =>
            {
                RentalRequested = true;
                _customerDisplay?.SetSelectedBankQrPath(null);
                RequestClose?.Invoke(false);
            });
            CancelCommand = new RelayCommand(() =>
            {
                _customerDisplay?.SetSelectedBankQrPath(null);
                RequestClose?.Invoke(false);
            });
            ApplyCashSuggestion1Command = new RelayCommand(() => SetCash(CashSuggestion1), () => HasCashSuggestion1);
            ApplyCashSuggestion2Command = new RelayCommand(() => SetCash(CashSuggestion2), () => HasCashSuggestion2);
            ApplyCashSuggestion3Command = new RelayCommand(() => SetCash(CashSuggestion3), () => HasCashSuggestion3);
            ExactCashCommand = new RelayCommand(SetExactCash, () => IsCashMode);
            ClearCashCommand = new RelayCommand(ClearCash, () => IsCashMode);
            SelectClientCommand = new RelayCommand<ClientOption>(SelectClient);
            RetryLoadClientsCommand = new RelayCommand(() => { ErrorMessage = ""; _ = EnsureClientsLoadedAsync(); }); // 2026-10-30
            ClearClientCommand = new RelayCommand(ClearSelectedClient);
            AddClientCommand = new AsyncRelayCommand(AddClientAsync, CanAddClient);
            SelectDuplicateClientCommand = new RelayCommand(() =>
            {
                if (DuplicateClient is { } existing)
                {
                    SelectClient(existing);
                    NewClientName = "";
                    NewClientPhone = "";
                }
            });

            LoadBanks();
            RecalculateTotals();
            UpdatePaymentMode();

            // 2026-09-17, по просьбе пользователя ("есть бонусная программа но нет выбора
            // клиента при продаже") — выбор клиента доступен всегда, для любого способа оплаты
            // (наличные/безнал/смешанная/долг), а не только когда включена бонусная программа
            // или продажа "в долг". Список клиентов подгружаем сразу, чтобы поиск в пикере
            // открывался без задержки.
            _ = EnsureClientsLoadedAsync();
        }

        /// <summary>Бонусная программа включена в Настройки → Операции (см. AI-фичи 2026-09-04) —
        /// баланс хранится локально на этой кассе, см. ClientLoyaltyStore.</summary>
        public bool LoyaltyEnabled => UserPreferences.Instance.LoyaltyEnabled;

        /// <summary>Блок выбора клиента в диалоге чекаута — доступен всегда (2026-09-17), чтобы
        /// кассир мог привязать клиента к любой продаже, а не только к долгу или когда включена
        /// бонусная программа. Блок бонусов внутри него по-прежнему скрыт без LoyaltyEnabled
        /// (см. ShowLoyaltyBlock).</summary>
        public bool ShowClientSection => true;

        public bool ShowLoyaltyBlock => LoyaltyEnabled && HasSelectedClient;

        public double ClientLoyaltyBalance => _clientLoyaltyBalance;

        public string ClientLoyaltyBalanceDisplay => Tr.T(
            $"Бонусов доступно: {_clientLoyaltyBalance:0.##} сом",
            $"Жеткиликтүү бонус: {_clientLoyaltyBalance:0.##} сом",
            $"Points available: {_clientLoyaltyBalance:0.##} som",
            $"Kullanılabilir puan: {_clientLoyaltyBalance:0.##} som",
            $"Mavjud bonuslar: {_clientLoyaltyBalance:0.##} so'm");

        public string PointsToRedeemInput
        {
            get => _pointsToRedeemInput;
            set
            {
                if (_pointsToRedeemInput == value)
                    return;
                _pointsToRedeemInput = value;
                OnPropertyChanged();
                RecalculateTotals();
            }
        }

        /// <summary>Сколько реально спишется бонусами при текущем чеке — уже обрезано и по
        /// балансу клиента, и по остатку суммы к оплате (нельзя уйти в отрицательный итог).</summary>
        public double PointsRedeemed => _pointsRedeemed;

        /// <summary>Обычная скидка на чек в сомах (без бонусов) — нужна отчётам смены.</summary>
        // 2026-11-01: наружу (журнал смены, оценка потерь) — до копейки, как раньше; внутри скидка хранится без округления.
        public double OrderDiscountAmount => (double)Math.Round(_orderDiscountExact, 2, MidpointRounding.AwayFromZero);

        /// <summary>Сколько бонусов начислится клиенту при успешной оплате — считается от
        /// ИТОГОВОЙ суммы к оплате (после всех скидок и списания баллов), не от подытога, чтобы
        /// не начислять бонусы на уже списанные бонусы.</summary>
        // 2026-10-05: процент и «баллы включены» — из настройки магазина на сервере (ServerLoyalty), без связи — последние.
        // 2026-10-20 (живой аудит кассы, К13): бонусы начисляет касса (CreditOrRedeemLoyaltyPoints → ServerLoyalty «earn»), и на
        // продажу «в долг» они начислялись со всей суммы (+0,6 при неоплаченном чеке). Теперь у долга — только с внесённой
        // сейчас части; погашение долга позже бонусов не даёт (правила бонусов: начисляются при оплате чека).
        public double EarnedPointsPreview => LoyaltyEnabled && HasSelectedClient && ServerLoyalty.EarnEnabled
            ? Math.Round(EarnBase * ServerLoyalty.EarnPercent / 100.0, 2)
            : 0;

        private double EarnBase => IsDebtMode
            ? Math.Clamp(ParseNonNegative(_debtCashReceived) ?? 0, 0, Math.Max(0, TotalDueD))
            : TotalDueD;

        // 2026-10-20 (живой аудит кассы, К18): «2,60 сом» (MoneyText) вместо «2,6 сом».
        public string EarnedPointsPreviewDisplay => Tr.T(
            $"За этот чек начислится: {MoneyText.Som(EarnedPointsPreview)} бонусов",
            $"Бул чек үчүн кошулат: {MoneyText.Som(EarnedPointsPreview)} бонус",
            $"Points earned on this receipt: {MoneyText.Som(EarnedPointsPreview)}",
            $"Bu fişten kazanılacak puan: {MoneyText.Som(EarnedPointsPreview)}",
            $"Bu chek uchun beriladigan bonus: {MoneyText.Som(EarnedPointsPreview)}");

        public double EffectiveTotalDue => TotalDueD;

        /// <summary>2026-09-15, по просьбе пользователя ("при оплате частично и остальное в долг
        /// должна меняться сумма... там должна быть сумма частичной оплаты", затем уточнено —
        /// это касается именно большой суммы "ИТОГ К ОПЛАТЕ" в диалоге оплаты, не только кнопки
        /// "Оплатить") — при продаже «в долг» кассир реально принимает в кассу только введённую
        /// в "Получено сейчас" сумму (остальное уходит в долг клиента, не в кассу), поэтому "итог
        /// к оплате" должен отражать именно её, а не полную сумму чека.</summary>
        private double EffectivePayableNow =>
            IsDebtMode && ParseNonNegative(_debtCashReceived) is { } debtPaidNow && debtPaidNow > 0.005
                ? debtPaidNow
                : TotalDueD;

        // 2026-10-19, К1: суммы окна оплаты — одним видом «1 234,50» (MoneyText), как в чеке; только показ,
        // поля ввода (CashReceived и т.п.) и расчёт — по-прежнему «0.00» InvariantCulture.
        public string BigTotalDisplay =>
            MoneyText.Amount(EffectivePayableNow);

        // 2026-11-02 (К3-07): «Сумма позиций» — сумма строк, как они показаны в чеке; строка «Округление весовых» ниже сводит её с подытогом сервера.
        public string SubtotalDisplay =>
            MoneyText.Som(_subtotal - (double)_roundingAdjustment);

        public bool HasRoundingAdjustment => _roundingAdjustment != 0m;
        public string RoundingLabel => CartTotalsCalculator.RoundingLabel(_roundingWeighed);
        public string RoundingDisplay => (_roundingAdjustment < 0 ? "−" : "+") + MoneyText.Som(Math.Abs(_roundingAdjustment));

        public string DiscountSummaryDisplay =>
            MoneyText.Som(_orderDiscountAmount);

        /// <summary>Раньше видимость плашки скидки была завязана на "!!DiscountSummaryDisplay" —
        /// эта строка НИКОГДА не пуста (даже "0.00 сом" без реальной скидки), так что красная
        /// плашка "0.00 сом" висела в диалоге оплаты всегда, даже без скидки — путала кассира,
        /// выглядя как нечто связанное с частичной оплатой в долг.</summary>
        public bool HasDiscount => _orderDiscountAmount > 0.005;

        public string PayableDisplay =>
            MoneyText.Som(EffectivePayableNow);

        public string PayButtonText
        {
            get
            {
                var amount = EffectivePayableNow;
                // 2026-10-20, владелец (долг Д4): «В долг 22,00 сом» без внесения; «Получить 5,00 · в долг 17,00» при частичном.
                if (IsDebtMode)
                {
                    var paidNow = Math.Clamp(ParseNonNegative(_debtCashReceived) ?? 0, 0, Math.Max(0, TotalDueD));
                    var debtLeft = (double)Math.Max(0m, _effectiveTotalDue - (decimal)paidNow);
                    return paidNow > 0.005
                        ? Tr.T($"Получить {MoneyText.Amount(paidNow)} · в долг {MoneyText.Amount(debtLeft)}",
                            $"Алуу {MoneyText.Amount(paidNow)} · карызга {MoneyText.Amount(debtLeft)}",
                            $"Take {MoneyText.Amount(paidNow)} · on credit {MoneyText.Amount(debtLeft)}",
                            $"Al {MoneyText.Amount(paidNow)} · veresiye {MoneyText.Amount(debtLeft)}",
                            $"Olish {MoneyText.Amount(paidNow)} · qarzga {MoneyText.Amount(debtLeft)}")
                        : Tr.T($"В долг {MoneyText.Som(debtLeft)}", $"Карызга {MoneyText.Som(debtLeft)}", $"On credit {MoneyText.Som(debtLeft)}",
                            $"Veresiye {MoneyText.Som(debtLeft)}", $"Qarzga {MoneyText.Som(debtLeft)}");
                }
                return $"{Tr.T("Оплатить", "Төлөө", "Pay", "Öde", "To'lash")} {MoneyText.Som(amount)}";
            }
        }

        // 2026-10-24 (аудит, круг 8, С-18, П-15): в долг крупная сумма — только то, что кассир берёт сейчас, и чек пропадал из виду.
        // Только подписи (расчёт сумм и кнопка оплаты — как были): строка «Чек · сейчас · в долг» под итогом и подпись итога.
        public string DebtSplitDisplay
        {
            get
            {
                var total = Math.Max(0, TotalDueD);
                var paidNow = Math.Clamp(ParseNonNegative(_debtCashReceived) ?? 0, 0, total);
                var debtLeft = (double)Math.Max(0m, Math.Max(0m, _effectiveTotalDue) - (decimal)paidNow);
                return Tr.T($"Чек {MoneyText.Amount(total)} · сейчас {MoneyText.Amount(paidNow)} · в долг {MoneyText.Amount(debtLeft)}",
                    $"Чек {MoneyText.Amount(total)} · азыр {MoneyText.Amount(paidNow)} · карызга {MoneyText.Amount(debtLeft)}",
                    $"Receipt {MoneyText.Amount(total)} · now {MoneyText.Amount(paidNow)} · on credit {MoneyText.Amount(debtLeft)}",
                    $"Fiş {MoneyText.Amount(total)} · şimdi {MoneyText.Amount(paidNow)} · veresiye {MoneyText.Amount(debtLeft)}",
                    $"Chek {MoneyText.Amount(total)} · hozir {MoneyText.Amount(paidNow)} · qarzga {MoneyText.Amount(debtLeft)}");
            }
        }

        /// <summary>Подпись итога: в долг с внесённой суммой — «Получить сейчас»; в долг без внесения крупно виден весь чек — «Сумма чека»
        /// (иначе «Получить сейчас» стояло бы над суммой, которую никто не берёт); вне долга в окне остаётся прежний «Итог к оплате» из ресурса.</summary>
        public string TotalDueLabel
        {
            get
            {
                // Вне долга окно берёт подпись из ресурса csh.checkout.totalDue (XAML), это значение — запасное.
                if (!IsDebtMode)
                    return Tr.T("Итог к оплате", "Төлөнүүчү сумма", "Total due", "Ödenecek tutar", "To'lov summasi");
                return ParseNonNegative(_debtCashReceived) is { } paid && paid > 0.005
                    ? Tr.T("Получить сейчас", "Азыр алуу", "Take now", "Şimdi al", "Hozir olish")
                    : Tr.T("Сумма чека", "Чектин суммасы", "Receipt total", "Fiş tutarı", "Chek summasi");
            }
        }

        /// <summary>Подпись поля «списать бонусами» (поле показывает «0», поэтому Watermark не виден).</summary>
        public string LoyaltyRedeemLabel => Tr.T("Списать бонусами, сом", "Бонус менен чыгаруу, сом", "Redeem with bonuses, som", "Bonusla öde, som", "Bonus bilan yechish, so'm");

        public string ChangeAmountDisplay =>
            MoneyText.Amount(_changeAmount);

        public string ChangeStatusText =>
            IsCashMode
                ? _isInsufficientCash
                    ? Tr.T("Недостаточно средств", "Каражат жетишсиз", "Insufficient funds", "Tutar yetersiz", "Mablag' yetarli emas")
                    : _changeAmount > 0m
                        ? Tr.T("Сдача будет выдана клиенту", "Клиентке кайтарым берилет", "Change will be given to the customer", "Para üstü müşteriye verilecek", "Qaytim mijozga beriladi")
                        : Tr.T("Точная сумма", "Так сумма", "Exact amount", "Tam tutar", "Aniq summa")
                : "";

        public bool ShowChangeBlock => IsCashMode;
        public bool ChangeStatusIsOk => IsCashMode && !_isInsufficientCash;
        public bool ChangeStatusIsWarn => IsCashMode && _isInsufficientCash;

        /// <summary>2026-09-17, по просьбе пользователя: подсказки "клиент дал круглую сумму" —
        /// как на сайте (например при чеке на 120 сом снизу предлагаются 200/500/1000), чтобы не
        /// набирать сумму, которую дал покупатель, вручную. Ближайшие 3 круглые суммы не меньше
        /// итога чека, по возрастанию.</summary>
        // 2026-10-27 (аудит кассы, Н-9): добавлены 10 и 20 (чек 5 сом раньше начинался с 50), а при чеке больше 10 000 кнопок не было вовсе —
        // теперь ближайшие круглые суммы выше итога (тысячи, пятёрки тысяч, десятки тысяч). Сумма чека и расчёт сдачи не менялись.
        private static readonly double[] CashSuggestionSteps = { 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000 };

        public static double[] CashSuggestionsFor(double total)
        {
            if (!(total > 0))
                return Array.Empty<double>();
            var values = CashSuggestionSteps.Where(s => s >= total).Distinct().OrderBy(s => s).Take(3).ToList();
            if (total > CashSuggestionSteps[^1])
            {
                foreach (var unit in new[] { 1000d, 5000d, 10000d, 50000d, 100000d })
                {
                    var up = Math.Ceiling(total / unit) * unit;
                    if (up >= total && !values.Contains(up))
                        values.Add(up);
                }
                values = values.OrderBy(v => v).Take(3).ToList();
            }
            return values.ToArray();
        }

        private double[] CashSuggestionValues => CashSuggestionsFor(TotalDueD);

        public double CashSuggestion1 => CashSuggestionValues.Length > 0 ? CashSuggestionValues[0] : 0;
        public double CashSuggestion2 => CashSuggestionValues.Length > 1 ? CashSuggestionValues[1] : 0;
        public double CashSuggestion3 => CashSuggestionValues.Length > 2 ? CashSuggestionValues[2] : 0;
        public string CashSuggestion1Display => NurMarketKassa.Services.MoneyText.Weight(CashSuggestion1, "0.##"); // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
        public string CashSuggestion2Display => NurMarketKassa.Services.MoneyText.Weight(CashSuggestion2, "0.##"); // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
        public string CashSuggestion3Display => NurMarketKassa.Services.MoneyText.Weight(CashSuggestion3, "0.##"); // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
        public bool HasCashSuggestion1 => IsCashMode && CashSuggestion1 > 0;
        public bool HasCashSuggestion2 => IsCashMode && CashSuggestion2 > 0;
        public bool HasCashSuggestion3 => IsCashMode && CashSuggestion3 > 0;

        public bool IsDiscountPercent
        {
            get => _isDiscountPercent;
            set
            {
                if (_isDiscountPercent == value)
                    return;
                _isDiscountPercent = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDiscountSum));
                OnPropertyChanged(nameof(DiscountInputSuffix));
                RecalculateTotals();
            }
        }

        public bool IsDiscountSum
        {
            get => !_isDiscountPercent;
            set { if (value) IsDiscountPercent = false; }
        }

        public string DiscountInputSuffix => _isDiscountPercent ? "%" : Tr.T("сом", "сом", "som", "som", "so'm");

        public string DiscountInput
        {
            get => _discountInput;
            set
            {
                if (_discountInput == value)
                    return;
                _discountInput = value;
                OnPropertyChanged();
                RecalculateTotals();
            }
        }

        public string DiscountAmountPreview => DiscountSummaryDisplay;

        public bool IsCash
        {
            get => _paymentMethod == "cash";
            set { if (value) PaymentMethod = "cash"; }
        }

        public bool IsTransfer
        {
            get => _paymentMethod == "transfer";
            set { if (value) PaymentMethod = "transfer"; }
        }

        public bool IsDebt
        {
            get => _paymentMethod == "debt";
            set { if (value) PaymentMethod = "debt"; }
        }

        public bool IsMixed
        {
            get => _paymentMethod == "mixed";
            set { if (value) PaymentMethod = "mixed"; }
        }

        public string PaymentMethod
        {
            get => _paymentMethod;
            private set
            {
                if (_paymentMethod == value)
                    return;
                if (_paymentMethod == "cash")
                {
                    _lastCashReceived = _cashReceived;
                    _lastCashAuto = _cashIsAuto;
                }
                _paymentMethod = value;
                OnPropertyChanged();
                if (_paymentMethod == "cash")
                    RestoreCashAmount();
                UpdatePaymentMode();
                ErrorMessage = "";
                RaiseCommandsCanExecuteChanged();
            }
        }

        public string CashReceived
        {
            get => _cashReceived;
            set
            {
                if (_cashReceived == value)
                    return;
                _cashReceived = value;
                _cashIsAuto = false; // 2026-12-05: сумму поменяли; кто подставляет её сам — ставит признак после присваивания
                OnPropertyChanged();
                UpdateCashState();
                ErrorMessage = "";
                RaiseCommandsCanExecuteChanged();
            }
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            set
            {
                _errorMessage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasError));
            }
        }

        /// <summary>Переключатель «Напечатать чек» в окне оплаты. 2026-09-29, просьба магазина: выбор
        /// кассира запоминается сразу (UserPreferences.CheckoutPrintReceipt + запись на диск) — следующая
        /// оплата, перезапуск и обновление открывают окно с тем же положением.</summary>
        public bool IsPrintReceiptEnabled
        {
            get => _isPrintReceiptEnabled;
            set
            {
                if (_isPrintReceiptEnabled == value)
                    return;
                _isPrintReceiptEnabled = value;
                OnPropertyChanged();
                // 2026-10-30 (приёмка 1.17.67, мелочи): запись на диск — не на каждое нажатие F7 (удержание клавиши писало файл десятки раз);
                // окно оплаты вызывает FlushPrintReceiptPreference с задержкой и при закрытии.
                UserPreferences.Instance.CheckoutPrintReceipt = value;
                _printReceiptPrefDirty = true;
            }
        }

        private bool _printReceiptPrefDirty;

        /// <summary>2026-10-30: записать выбор «Напечатать чек» на диск, если он менялся (вызывает окно оплаты: с задержкой и при закрытии).</summary>
        public void FlushPrintReceiptPreference()
        {
            if (!_printReceiptPrefDirty)
                return;
            _printReceiptPrefDirty = false;
            UserPreferences.Instance.SaveToDisk();
        }

        /// <summary>2026-10-20 (живой аудит кассы, К7): «Печатать чек после оплаты» в Настройках — главный выключатель; без
        /// него чек не печатается при любом положении «Напечатать чек» (переключатель в окне оплаты тогда неактивен).</summary>
        public bool IsPrintReceiptAvailable => UserPreferences.Instance.ReceiptEnabled;

        /// <summary>2026-10-20 (К7): подпись под «Напечатать чек» — откуда положение и что выбор запоминается.</summary>
        public string PrintReceiptHint => UserPreferences.Instance.ReceiptEnabled
            ? Tr.T("Выбор запоминается для следующих чеков. Главный выключатель — Настройки → Печать.",
                "Тандоо кийинки чектер үчүн эсте калат. Негизги которгуч — Жөндөөлөр → Басып чыгаруу.",
                "Your choice is remembered for the next receipts. The main switch is in Settings → Printing.",
                "Seçiminiz sonraki fişler için hatırlanır. Ana anahtar: Ayarlar → Yazdırma.",
                "Tanlov keyingi cheklar uchun eslab qolinadi. Asosiy kalit — Sozlamalar → Chop etish.")
            : Tr.T("Печать чеков выключена в Настройках → Печать («Печатать чек после оплаты»).",
                "Чек басып чыгаруу Жөндөөлөр → Басып чыгарууда өчүрүлгөн («Төлөмдөн кийин чек басуу»).",
                "Receipt printing is off in Settings → Printing (“Print receipt after payment”).",
                "Fiş yazdırma Ayarlar → Yazdırma'da kapalı («Ödemeden sonra fiş yazdır»).",
                "Chek chop etish Sozlamalar → Chop etishda o'chirilgan («To'lovdan keyin chek chop etish»).");

        /// <summary>2026-09-29: принтер не подключён и кассир выбрал «Продолжить без печати» — чек не
        /// печатается только в этой оплате. Это не выбор в переключателе, поэтому не запоминается.</summary>
        public void SkipPrintForThisPayment()
        {
            if (!_isPrintReceiptEnabled)
                return;
            _isPrintReceiptEnabled = false;
            OnPropertyChanged(nameof(IsPrintReceiptEnabled));
        }

        public bool IsCashMode => _paymentMethod == "cash";
        public bool IsBankSelectionVisible => _paymentMethod is "transfer" or "mixed";
        public bool IsDebtMode => _paymentMethod == "debt";

        // 2026-10-03, клиент: «при оплате долга предоплата куда падает? Нужен выбор, как он даёт предоплату;
        // включать и выключать в настройках» (UserPreferences.DebtPrepaymentChooseMethod).
        private bool _debtPrepaymentNonCash;

        // 2026-12-01 (владелец: «при взятии в долг клиент может дать переводом и наличным — добавь выбор при частичной оплате, а то потом баг»): выбор «Наличные / Безнал» виден всегда
        // в режиме «В долг» (раньше — только по настройке DebtPrepaymentChooseMethod, выключенной у всех); по умолчанию «Наличные» — поведение прежнее. Настройка больше ничего не решает.
        public bool ShowDebtPrepaymentMethod => IsDebtMode;

        public bool IsDebtPrepaymentCash
        {
            get => !_debtPrepaymentNonCash;
            set { if (value) IsDebtPrepaymentNonCash = false; }
        }

        public bool IsDebtPrepaymentNonCash
        {
            get => _debtPrepaymentNonCash;
            set
            {
                if (_debtPrepaymentNonCash == value)
                    return;
                _debtPrepaymentNonCash = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDebtPrepaymentCash));
            }
        }
        public bool IsMixedMode => _paymentMethod == "mixed";
        public bool CanPay => CanExecutePay(null);

        /// <summary>2026-10-21 (пакет 6, п. 15): почему «Оплатить» серая — кассир видел неактивную кнопку при продаже
        /// «в долг» без пояснения (нужны клиент и срок). Пусто — кнопка активна или причина уже видна в поле суммы.</summary>
        public string PayBlockedHint
        {
            get
            {
                if (CanPay)
                    return "";
                if (NeedsServerTotalConfirm) // 2026-12-24 (аудит №8, п. 3)
                    return Tr.T("Подтвердите сумму к оплате.", "Төлөм суммасын ырастаңыз.", "Confirm the amount to pay.", "Ödenecek tutarı onaylayın.", "To'lov summasini tasdiqlang.");
                if (HasBelowCostBlock)
                    return Tr.T("Цена ниже закупки — нужна другая скидка или право.", "Баа сатып алуудан төмөн — арзандатууну өзгөртүңүз же укук керек.", "Price below cost — change the discount or get the permission.",
                        "Fiyat alışın altında — indirimi değiştirin veya yetki gerekir.", "Narx xarid narxidan past — chegirmani o'zgartiring yoki huquq kerak.");
                // 2026-10-27 (Н-8/Н-7): сумма активного способа введена неверно — говорим, что не так (пример, не больше двух знаков).
                var amountProblem = PaymentMethod switch
                {
                    "cash" => AmountFieldProblem(CashReceived),
                    "debt" => AmountFieldProblem(_debtCashReceived),
                    "mixed" => AmountFieldProblem(_mixedCashAmount) ?? AmountFieldProblem(_mixedNonCashAmount),
                    _ => null,
                };
                if (amountProblem != null)
                    return amountProblem;
                if (PaymentMethod == "cash" && string.IsNullOrWhiteSpace(CashReceived))
                    return Tr.T("Введите сумму, полученную наличными.", "Накталай алынган сумманы киргизиңиз.", "Enter the amount received in cash.",
                        "Nakit alınan tutarı girin.", "Naqd olingan summani kiriting.");
                // 2026-11-27 (живой проход, 1920×1080): длинная подсказка в узкой колонке подвала (≈160 px) резалась многоточием на 3-й строке
                // («…больше нуля. Дл…»). Как разделить сумму, уже сказано жёлтой строкой над полями — здесь только суть.
                if (PaymentMethod == "mixed" && MixedAmountsMatch && !MixedPartsPositive)
                    return Tr.T("Обе суммы должны быть больше нуля.",
                        "Эки сумма тең нөлдөн чоң болушу керек.",
                        "Both amounts must be above zero.",
                        "İki tutar da sıfırdan büyük olmalı.",
                        "Ikkala summa ham noldan katta bo'lishi kerak.");
                if (PaymentMethod == "debt")
                {
                    if (SelectedClient == null)
                        return Tr.T("Чтобы продать в долг, выберите клиента.", "Карызга сатуу үчүн кардарды тандаңыз.",
                            "To sell on credit, choose a client.", "Veresiye satış için müşteri seçin.", "Qarzga sotish uchun mijozni tanlang.");
                    if (!IsDebtScheduleValid)
                        return Tr.T("Укажите, до какого числа клиент вернёт долг: 7, 14, 30 дней или дату.",
                            "Кардар карызды качанга чейин кайтарарын көрсөтүңүз: 7, 14, 30 күн же дата.",
                            "Set the date the client will repay by: 7, 14, 30 days or a date.",
                            "Müşterinin borcu ne zamana kadar ödeyeceğini belirtin: 7, 14, 30 gün veya tarih.",
                            "Mijoz qarzni qachongacha qaytarishini ko'rsating: 7, 14, 30 kun yoki sana.");
                    return Tr.T("Получено больше суммы чека — исправьте сумму.", "Алынган сумма чектен көп — сумманы оңдоңуз.",
                        "Received is more than the receipt total — fix the amount.", "Alınan tutar fiş toplamından fazla — tutarı düzeltin.",
                        "Olingan summa chekdan ko'p — summani to'g'rilang.");
                }
                if (PaymentMethod != "cash" && SelectedBank == null)
                    return Tr.T("Выберите банк для безналичной оплаты.", "Накталай эмес төлөм үчүн банкты тандаңыз.",
                        "Choose a bank for the cashless payment.", "Nakitsiz ödeme için banka seçin.", "Naqdsiz to'lov uchun bankni tanlang.");
                return "";
            }
        }

        public bool HasPayBlockedHint => PayBlockedHint.Length > 0;

        private decimal? _serverTotal;

        /// <summary>2026-12-21: итог окна взят у сервера (после отказа «сумма чека на сервере другая») — окно показывает его, пока скидку не меняли и бонусы не списывают.</summary>
        public bool UsesServerTotal => ServerTotalStillValid() is not null;

        private string _serverTotalDiscountKey = "";

        private string DiscountKey() => (_isDiscountPercent ? "p:" : "s:") + OrderDiscountHelper.NormalizeDecimal(_discountInput);

        /// <summary>Итог сервера годится, пока кассир не менял скидку (с момента, когда окно взяло этот итог) и бонусы не списываются.</summary>
        private decimal? ServerTotalStillValid() =>
            _serverTotal is { } st && DiscountKey() == _serverTotalDiscountKey && _pointsRedeemed <= 1e-9 ? st : null;

        /// <summary>2026-12-21 (страховка от петли отказов): вызывается сразу после создания окна. <paramref name="serverTotal"/> — поле total серверной корзины (копейки, половина вверх).
        /// Итог окна, «Получено» и сдача сразу пересчитываются от него. Сумму для покупателя тихо не меняем: кассир видит её в окне и плашку <see cref="PriceChangeNotice"/>.</summary>
        public void UseServerTotal(double serverTotal)
        {
            if (!double.IsFinite(serverTotal) || serverTotal <= 0.005) // 2026-12-21 (ревью денег Н-3): итог сервера 0 — не берём
                return;
            // 2026-12-24 (аудит №8, п. 3): расчёт кассы до подмены — чтобы понять, что сервер просит БОЛЬШЕ (тогда нужно явное подтверждение кассира).
            _serverTotalCalcBase = _serverTotal is null ? _effectiveTotalDue : _serverTotalCalcBase;
            _serverTotal = Math.Round((decimal)serverTotal, 2, MidpointRounding.AwayFromZero);
            _serverTotalDiscountKey = DiscountKey();
            _serverTotalConfirmed = false;
            RecalculateTotals();
        }

        private decimal _serverTotalCalcBase;
        private bool _serverTotalConfirmed;

        /// <summary>2026-12-24 (аудит №8, п. 3): окно по сумме сервера, она выше расчёта кассы, и кассир ещё не нажал «Да, взять X».</summary>
        public bool NeedsServerTotalConfirm =>
            !_serverTotalConfirmed && ServerTotalStillValid() is { } st && st > Math.Round(_serverTotalCalcBase, 2, MidpointRounding.AwayFromZero) + 0.005m;

        /// <summary>Надпись кнопки подтверждения: «Да, взять 1 260».</summary>
        public string ServerTotalConfirmText
        {
            get
            {
                var pay = MoneyText.Som(ServerTotalStillValid() is { } st ? st : _effectiveTotalDue);
                return Tr.T($"Да, взять {pay}", $"Ооба, {pay} алуу", $"Yes, take {pay}", $"Evet, {pay} al", $"Ha, {pay} olish");
            }
        }

        private void ConfirmServerTotal()
        {
            if (!NeedsServerTotalConfirm)
                return;
            _serverTotalConfirmed = true;
            PosLogger.Log($"PAY: кассир подтвердил сумму к оплате {ServerTotalStillValid():0.00} (расчёт кассы {_serverTotalCalcBase:0.00}).", "PAYMENT");
            OnPropertyChanged(nameof(NeedsServerTotalConfirm));
            RaiseCommandsCanExecuteChanged();
        }

        /// <summary>2026-10-27 (приёмка 1.17.63, Д-6): «Цена изменилась: … Чек обновлён.» — перед оплатой цены строк сверились с сервером. Раньше
        /// это была плашка на 4 секунды, которая гасла одновременно с открытием окна оплаты и кассир видел только новый итог. Теперь текст стоит
        /// в окне оплаты над кнопками, пока оно открыто (без модального окна). Пусто — цены не менялись.</summary>
        public string PriceChangeNotice
        {
            // 2026-12-21 (ревью денег Н-2): текст «Окно оплаты — по сумме сервера» добавляется, только пока итог окна действительно по сумме сервера
            // (кассир сменил скидку или списывает бонусы — итог снова кассовый, плашка про сервер снимается).
            get => UsesServerTotal && !string.IsNullOrWhiteSpace(ServerTotalNotice)
                ? (string.IsNullOrWhiteSpace(_priceChangeNoticeText) ? ServerTotalNotice : _priceChangeNoticeText + "\n" + ServerTotalNotice) // 2026-12-23 (аудит №7, дизайн п. 3): два смысла — две строки
                : _priceChangeNoticeText;
            set => _priceChangeNoticeText = value ?? "";
        }

        private string _priceChangeNoticeText = "";

        /// <summary>2026-12-21 (ревью денег Н-2): плашка «сервер считает чек иначе» — показывается в <see cref="PriceChangeNotice"/>, пока <see cref="UsesServerTotal"/>.</summary>
        public string ServerTotalNotice { get; set; } = "";

        // 2026-11-13 (сервер bc1112, находка проверяющего п. 4): скидка на чек вводится В ЭТОМ окне, поэтому проверку «ниже закупки» делаем здесь — при каждом пересчёте итога.
        // Проверку задаёт чек (BasketPanelViewModel): сумма скидки с бонусами → текст отказа или null. Бонусы считаются скидкой: уходят на сервер одной суммой со скидкой на чек.
        private string? _belowCostText;
        private bool _belowCostRecheckStarted;
        private Func<double, string?>? _belowCostCheck;

        public Func<double, string?>? BelowCostCheck
        {
            get => _belowCostCheck;
            set
            {
                _belowCostCheck = value;
                RefreshBelowCost();
            }
        }

        /// <summary>Перечитать профиль прав (право могли выдать на сайте при открытом чеке); true — профиль получен. Вызывается один раз за окно, когда оплата заблокирована.</summary>
        public Func<Task<bool>>? BelowCostRecheck { get; set; }

        public bool HasBelowCostBlock => !string.IsNullOrEmpty(_belowCostText);

        public string BelowCostBlockText => _belowCostText ?? "";

        private void RefreshBelowCost()
        {
            string? text = null;
            try
            {
                text = _belowCostCheck?.Invoke((double)_orderDiscountExact + _pointsRedeemed);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                text = null; // сбой проверки не должен запирать оплату: сервер всё равно откажет понятным текстом
            }
            var changed = !string.Equals(text, _belowCostText, StringComparison.Ordinal);
            _belowCostText = text;
            if (changed)
            {
                OnPropertyChanged(nameof(HasBelowCostBlock));
                OnPropertyChanged(nameof(BelowCostBlockText));
                RaiseCommandsCanExecuteChanged();
            }
            if (text != null && !_belowCostRecheckStarted && BelowCostRecheck is { } recheck)
            {
                _belowCostRecheckStarted = true;
                _ = RecheckBelowCostAsync(recheck);
            }
        }

        private async Task RecheckBelowCostAsync(Func<Task<bool>> recheck)
        {
            try
            {
                if (await recheck().ConfigureAwait(true))
                    RefreshBelowCost(); // право могло появиться — проверка берёт его заново
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // перепроверка прав необязательна: окно остаётся заблокированным до смены скидки
            }
        }

        public bool HasPriceChangeNotice => !string.IsNullOrWhiteSpace(PriceChangeNotice);

        /// <summary>2026-10-27 (приёмка 1.17.63, Д-7): куда окно оплаты передаёт код, отсканированный клавиатурным сканером, пока оно открыто, —
        /// очередь сканов чека кассы (<c>PaymentScanGate</c>, на время оплаты удержана). После оплаты код попадёт в новый чек, при отмене — в тот же.
        /// null — очереди нет (код не принимается).</summary>
        public Action<string>? ScanSink { get; set; }

        /// <summary>Сколько кассир получил сейчас при продаже «в долг» — остальное уходит в долг клиента.
        /// "0.00" по умолчанию (весь долг целиком), но можно указать частичную оплату.</summary>
        public string DebtCashReceived
        {
            get => _debtCashReceived;
            set
            {
                if (_debtCashReceived == value)
                    return;
                _debtCashReceived = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DebtRemainingText));
                // 2026-10-20 (К13): бонусы у долга — с внесённой сейчас суммы.
                OnPropertyChanged(nameof(EarnedPointsPreview));
                OnPropertyChanged(nameof(EarnedPointsPreviewDisplay));
                RaiseDebtScheduleChanged();
                OnPropertyChanged(nameof(PayButtonText));
                OnPropertyChanged(nameof(DebtSplitDisplay));
                OnPropertyChanged(nameof(TotalDueLabel));
                OnPropertyChanged(nameof(BigTotalDisplay));
                OnPropertyChanged(nameof(PayableDisplay));
                ErrorMessage = "";
                RaiseCommandsCanExecuteChanged();
            }
        }

        public string DebtRemainingText
        {
            get
            {
                var paid = ParseNonNegative(_debtCashReceived) ?? 0;
                var remaining = Math.Max(0m, _effectiveTotalDue - (decimal)paid);
                return $"{Tr.T("Останется в долг", "Карызга калат", "Left as debt", "Borç olarak kalacak", "Qarz bo'lib qoladi")}: {MoneyText.Som(remaining)}";
            }
        }

        public string MixedCashAmount
        {
            get => _mixedCashAmount;
            set
            {
                if (_mixedCashAmount == value)
                    return;
                _mixedCashAmount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MixedRemainingText));
                OnPropertyChanged(nameof(MixedAmountsMatch));
                RaiseMixedViewProps();
                ErrorMessage = "";
                RaiseCommandsCanExecuteChanged();
                SyncMixedAmount(fromCash: true);
            }
        }

        public string MixedNonCashAmount
        {
            get => _mixedNonCashAmount;
            set
            {
                if (_mixedNonCashAmount == value)
                    return;
                _mixedNonCashAmount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MixedRemainingText));
                OnPropertyChanged(nameof(MixedAmountsMatch));
                RaiseMixedViewProps();
                ErrorMessage = "";
                RaiseCommandsCanExecuteChanged();
                SyncMixedAmount(fromCash: false);
            }
        }

        private bool _isSyncingMixedAmounts;

        /// <summary>Наличные и безналичные в смешанной оплате всегда должны давать сумму чека —
        /// правим второе поле сразу при вводе первого, а не оставляем кассиру считать разницу
        /// самому (было: оба поля независимые, кассир должен был сам подгонять остаток).</summary>
        private void SyncMixedAmount(bool fromCash)
        {
            if (_isSyncingMixedAmounts)
                return;

            var source = ParseNonNegative(fromCash ? _mixedCashAmount : _mixedNonCashAmount);
            if (source is not { } value)
                return;

            var other = (double)Math.Max(0m, _effectiveTotalDue - (decimal)value);
            var otherFormatted = ShowDec(other);

            _isSyncingMixedAmounts = true;
            try
            {
                if (fromCash)
                    MixedNonCashAmount = otherFormatted;
                else
                    MixedCashAmount = otherFormatted;
            }
            finally
            {
                _isSyncingMixedAmounts = false;
            }
        }

        public string MixedRemainingText
        {
            get
            {
                var cash = ParseNonNegative(_mixedCashAmount) ?? 0;
                var nonCash = ParseNonNegative(_mixedNonCashAmount) ?? 0;
                var remaining = _effectiveTotalDue - (decimal)cash - (decimal)nonCash;
                if (Math.Abs(remaining) < 0.005m)
                    return Tr.T("Сумма сходится", "Сумма туура келет", "Amount matches", "Tutar uyuşuyor", "Summa mos keladi");
                return remaining > 0
                    ? $"{Tr.T("Не хватает", "Жетишсиз", "Still due", "Eksik", "Yetishmaydi")}: {MoneyText.Som(remaining)}"
                    : $"{Tr.T("Лишнее", "Ашык", "Overpaid", "Fazla", "Ortiqcha")}: {MoneyText.Som(-remaining)}";
            }
        }

        public bool MixedAmountsMatch
        {
            get
            {
                var cash = ParseNonNegative(_mixedCashAmount);
                var nonCash = ParseNonNegative(_mixedNonCashAmount);
                if (cash is not { } c || nonCash is not { } n)
                    return false;
                return Math.Abs((decimal)c + (decimal)n - _effectiveTotalDue) < 0.005m;
            }
        }

        // 2026-11-05 (аудит №4, Д4-12): зелёное «Сумма сходится» — только когда обе части больше нуля; иначе на входе в «Смешанная»
        // (наличными = итог, безнал = 0) оно висело вместе с ошибкой «обе суммы должны быть больше нуля».
        public bool ShowMixedMatch => MixedAmountsMatch && MixedPartsPositive;
        public bool ShowMixedPartsHint => MixedAmountsMatch && !MixedPartsPositive;
        public bool ShowMixedMismatch => !MixedAmountsMatch;

        public string MixedPartsHintText => Tr.T(
            "Введите сумму наличными — остаток пойдёт на безнал",
            "Накталай сумманы киргизиңиз — калганы накталай эмес болот",
            "Enter the cash amount — the rest goes to cashless",
            "Nakit tutarı girin — kalanı nakitsiz olur",
            "Naqd summani kiriting — qolgani naqdsizga o'tadi");

        // Д4-12: QR и его подпись в смешанной оплате — по безналичной части (раньше подпись брала весь итог чека: риск двойной оплаты).
        public bool ShowQrCard => HasQrCode && (!IsMixedMode || (ParseNonNegative(_mixedNonCashAmount) ?? 0) > 0.004);

        public string QrAmountDisplay => IsMixedMode ? MoneyText.Som(ParseNonNegative(_mixedNonCashAmount) ?? 0) : PayableDisplay;

        private void RaiseMixedViewProps()
        {
            OnPropertyChanged(nameof(ShowMixedMatch));
            OnPropertyChanged(nameof(ShowMixedPartsHint));
            OnPropertyChanged(nameof(ShowMixedMismatch));
            OnPropertyChanged(nameof(ShowQrCard));
            OnPropertyChanged(nameof(QrAmountDisplay));
            // 2026-11-05 (ревью п. 17): экран покупателя строит динамический QR по безналичной части, а не по всему чеку.
            _customerDisplay?.SetQrAmount(IsMixedMode ? ParseNonNegative(_mixedNonCashAmount) : null);
            RefreshCashierQr(); // 2026-11-12: QR окна оплаты (с суммой, если включено) — CheckoutViewModel.PaymentQr.cs
        }

        public bool IsLoadingClients
        {
            get => _isLoadingClients;
            private set { _isLoadingClients = value; OnPropertyChanged(); }
        }

        // 2026-10-30 (приёмка 1.17.65, «Важно» 2): список клиентов не загрузился — кнопка «Повторить»; во время автоповтора при «Сервер занят» — нейтральная надпись.
        private bool _clientsLoadFailed;
        private string _clientsStatusText = "";

        public bool ClientsLoadFailed
        {
            get => _clientsLoadFailed;
            private set { _clientsLoadFailed = value; OnPropertyChanged(); }
        }

        public string ClientsStatusText
        {
            get => _clientsStatusText;
            private set { _clientsStatusText = value ?? ""; OnPropertyChanged(); OnPropertyChanged(nameof(HasClientsStatus)); }
        }

        public bool HasClientsStatus => !string.IsNullOrEmpty(_clientsStatusText);

        public ICommand RetryLoadClientsCommand { get; private set; } = null!;

        public ObservableCollection<ClientOption> ClientSearchResults { get; } = new();

        public ClientOption? SelectedClient
        {
            get => _selectedClient;
            private set
            {
                _selectedClient = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedClientName));
                OnPropertyChanged(nameof(HasSelectedClient));
                OnPropertyChanged(nameof(ShowLoyaltyBlock));
                ErrorMessage = "";
                RaiseCommandsCanExecuteChanged();

                _clientLoyaltyBalance = value != null ? ClientLoyaltyStore.GetBalance(value.Id) : 0;
                _pointsToRedeemInput = "0";
                RefreshClientObjects(value); // 2026-11-14: объекты прораба (хозмаг) для окна оплаты
                // 2026-10-05, запрос NurCRM: «баланс в окне оплаты с сервера» — сначала последний известный, потом серверный.
                if (value != null && LoyaltyEnabled)
                    _ = LoadServerBalanceAsync(value.Id);
                OnPropertyChanged(nameof(ClientLoyaltyBalance));
                OnPropertyChanged(nameof(ClientLoyaltyBalanceDisplay));
                OnPropertyChanged(nameof(PointsToRedeemInput));
                RecalculateTotals();
                // 2026-11-12 (ХМ8, цена прораба): выбран клиент, отмеченный «прораб», а строки чека ещё не по опту — окно закрывается без оплаты,
                // чек пересчитывает корзина (BasketPanelViewModel.PayCoreAsync) и открывает окно оплаты снова. Для других сфер проверка не задана.
                if (value != null && ForemanRepriceCheck?.Invoke(value) == true)
                {
                    ForemanClient = value;
                    _customerDisplay?.SetSelectedBankQrPath(null);
                    RequestClose?.Invoke(false);
                }
            }
        }

        /// <summary>2026-11-12 (ХМ8): нужно ли пересчитать чек по цене прораба для этого клиента (задаёт корзина; null — не нужно никогда).</summary>
        public Func<ClientOption, bool>? ForemanRepriceCheck { get; set; }

        /// <summary>2026-11-12 (ХМ8): клиент-прораб, из-за которого окно оплаты закрыто для пересчёта чека; иначе null.</summary>
        public ClientOption? ForemanClient { get; private set; }

        public bool HasSelectedClient => _selectedClient != null;

        /// <summary>Баланс клиента с сервера NurCRM: пришёл, а клиент тот же — показываем его и пересчитываем списание.</summary>
        private async Task LoadServerBalanceAsync(string clientId)
        {
            var balance = await ServerLoyalty.GetBalanceAsync(clientId).ConfigureAwait(true);
            if (balance is not { } b || _selectedClient?.Id != clientId)
                return;
            _clientLoyaltyBalance = b;
            OnPropertyChanged(nameof(ClientLoyaltyBalance));
            OnPropertyChanged(nameof(ClientLoyaltyBalanceDisplay));
            RecalculateTotals();
        }
        public string? ClientId => _selectedClient?.Id;

        public string SelectedClientName =>
            _selectedClient?.DisplayName ?? Tr.T("Клиент не выбран", "Клиент тандалган жок", "No client selected", "Müşteri seçilmedi", "Mijoz tanlanmagan");

        public string ClientSearchText
        {
            get => _clientSearchText;
            set
            {
                if (_clientSearchText == value)
                    return;
                _clientSearchText = value;
                OnPropertyChanged();
                ApplyClientFilter();
            }
        }

        public string NewClientName
        {
            get => _newClientName;
            set
            {
                _newClientName = value;
                OnPropertyChanged();
                (AddClientCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Адрес нового клиента — необязательное поле. Заполняется прежде всего при
        /// продаже в долг: телефон покупателя может не отвечать, и тогда адрес — единственное,
        /// по чему его можно найти. На пустом значении поведение прежнее.</summary>
        public string NewClientAddress
        {
            get => _newClientAddress;
            set
            {
                _newClientAddress = value ?? "";
                OnPropertyChanged();
            }
        }

        public string NewClientPhone
        {
            get => _newClientPhone;
            set
            {
                _newClientPhone = value;
                OnPropertyChanged();
                (AddClientCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                RaiseDuplicateClient();
            }
        }

        // 2026-10-23 (аудит, круг 6: «Аудит Клиент» ×2): такой телефон (последние 9 цифр) уже есть у клиента из загруженного списка —
        // предупреждение под полем и кнопка «Выбрать существующего». Новых запросов нет: список уже загружен для выбора клиента.
        private static string PhoneTail(string? phone)
        {
            var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
            return digits.Length >= 9 ? digits[^9..] : "";
        }

        public ClientOption? DuplicateClient
        {
            get
            {
                var tail = PhoneTail(_newClientPhone);
                return tail.Length == 0 ? null : _allClients.FirstOrDefault(c => PhoneTail(c.Phone) == tail);
            }
        }

        public bool HasDuplicateClient => DuplicateClient != null;

        public string DuplicateClientText => DuplicateClient is { } c
            ? Tr.T($"Клиент с таким телефоном уже есть: {c.Name}", $"Бул телефон менен кардар бар: {c.Name}",
                $"A client with this phone already exists: {c.Name}", $"Bu telefonla bir müşteri zaten var: {c.Name}",
                $"Bu telefonli mijoz allaqachon bor: {c.Name}")
            : "";

        public string SelectDuplicateClientText => Tr.T("Выбрать существующего", "Бар кардарды тандоо", "Select the existing one", "Mevcut olanı seç", "Mavjudini tanlash");

        public ICommand SelectDuplicateClientCommand { get; private set; } = null!;

        private void RaiseDuplicateClient()
        {
            OnPropertyChanged(nameof(DuplicateClient));
            OnPropertyChanged(nameof(HasDuplicateClient));
            OnPropertyChanged(nameof(DuplicateClientText));
        }

        public bool IsAddingClient
        {
            get => _isAddingClient;
            private set { _isAddingClient = value; OnPropertyChanged(); }
        }

        public ICommand SelectClientCommand { get; private set; } = null!;
        public ICommand ClearClientCommand { get; private set; } = null!;
        public ICommand AddClientCommand { get; private set; } = null!;

        public ObservableCollection<BankAccount> Banks
        {
            get => _banks;
            set
            {
                var previous = _banks;
                _banks = value;
                WatchBanks(previous, value); // 2026-12-05: ряд кнопок банков (CheckoutViewModel.QuickPay.cs)
                OnPropertyChanged();
            }
        }

        public BankAccount? SelectedBank
        {
            get => _selectedBank;
            set
            {
                _selectedBank = value;
                MarkSelectedBankChip();
                OnPropertyChanged();
                OnPropertyChanged(nameof(QrCodePath));
                OnPropertyChanged(nameof(HasQrCode));
                RaiseMixedViewProps();
                // 2026-09-21: раньше экран покупателя не знал о выборе банка в этом диалоге вовсе
                // и всегда показывал первый попавшийся загруженный QR — независимо от того, какой
                // банк реально выбрал кассир (жалоба: "QR не меняется смотря на банк").
                _customerDisplay?.SetSelectedBankQrPath(QrCodePath);
                ErrorMessage = "";
                RaiseCommandsCanExecuteChanged();
            }
        }

        // 2026-11-06 (Д4-15): оплата картой через терминал — QR не показываем (ни в окне, ни на экране покупателя).
        public string? QrCodePath =>
            !_cardPay
            && !string.IsNullOrWhiteSpace(SelectedBank?.QrCodeImagePath)
            && File.Exists(SelectedBank.QrCodeImagePath)
                ? SelectedBank.QrCodeImagePath
                : null;

        public bool HasQrCode => !string.IsNullOrEmpty(QrCodePath);
        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        public ICommand PayCommand { get; }

        /// <summary>2026-12-24 (аудит №8, п. 3): «Да, взять X» — кассир согласен с суммой сервера, которая выше расчёта кассы.</summary>
        public ICommand ConfirmServerTotalCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand ApplyCashSuggestion1Command { get; }
        public ICommand ApplyCashSuggestion2Command { get; }
        public ICommand ApplyCashSuggestion3Command { get; }
        public ICommand ExactCashCommand { get; }
        public ICommand ClearCashCommand { get; }

        public event Action<bool>? RequestClose;

        // 2026-10-27 (аудит кассы, В-2): скидка на чек и списание бонусов делаются уже в этом окне — экран покупателя и динамический QR
        // брали сумму из корзины (до скидки) и просили перевести больше. Окно сообщает «к оплате» и общую скидку при любом изменении;
        // BasketPanelViewModel подставляет их в снимок экрана покупателя, пока окно открыто. Смешанная: QR — на безналичную часть.
        // Расчёт сумм оплаты не затронут — это только показ.
        public event Action? CustomerDisplayAmountChanged;

        /// <summary>Сколько просить у покупателя сейчас: безналичная часть смешанной (если задана), иначе то, что берётся сейчас.</summary>
        public double CustomerDisplayAmountDue
        {
            get
            {
                if (_paymentMethod == "mixed" && ParseNonNegative(_mixedNonCashAmount) is { } nonCash && nonCash > 0.004)
                    return Math.Round(Math.Min(nonCash, TotalDueD), 2, MidpointRounding.AwayFromZero);
                return Math.Round(EffectivePayableNow, 2, MidpointRounding.AwayFromZero);
            }
        }

        /// <summary>Вся скидка чека для экрана покупателя: на строки + на чек + бонусы.</summary>
        public double CustomerDisplayDiscount =>
            Math.Round(_lineDiscounts + _orderDiscountAmount + _pointsRedeemed, 2, MidpointRounding.AwayFromZero);

        private (double Due, double Discount)? _lastDisplayAmount;

        private void RaiseCustomerDisplayAmount()
        {
            var now = (CustomerDisplayAmountDue, CustomerDisplayDiscount);
            if (_lastDisplayAmount is { } last && last.Due == now.Item1 && last.Discount == now.Item2)
                return;
            _lastDisplayAmount = now;
            CustomerDisplayAmountChanged?.Invoke();
        }

        /// <summary>2026-10-02: кассир нажал «Оформить как прокат» — касса откроет «Новый прокат» с вещами
        /// из чека, заменит их строкой «Прокат №N…» и снова откроет оплату.</summary>
        public bool RentalRequested { get; private set; }

        public System.Windows.Input.ICommand RentalCommand { get; private set; } = null!;

        /// <summary>Прокат — только в сферах «Одежда» и «Услуги».</summary>
        // 2026-10-20: прокат во всех сферах; скрыт галочкой «Прокат» в «Показывать разделы» — и кнопки нет.
        // 2026-11-20: теперь только строймаркет, модуль «Прокат» из Маркетплейса или уже имеющийся прокат (RentalFeature.IsAvailable через HasRentals).
        public bool ShowRentalButton => HasRentableItems && NurMarketKassa.Services.MarketSpheres.HasRentals
                                        && !NurMarketKassa.Services.SectionVisibility.IsHidden("kassa.rental");

        /// <summary>В чеке есть товары (не только «Доп. услуги» и строка «Прокат №…») — их можно выдать в прокат.</summary>
        public bool HasRentableItems { get; set; } = true;

        /// <summary>Сумма, которую нужно передать как cash_received при чекауте — зависит от
        /// выбранного способа оплаты (для "долга" это частичная оплата, для "смешанной" — наличная часть).</summary>
        public string CashReceivedForApi => PaymentMethod switch
        {
            // 2026-10-27 (Н-8): в запрос уходит разобранная сумма «0.00», а не сырой текст поля.
            "cash" => CheckoutValidation.TryParseAmount(CashReceived, out var cashValue) == CheckoutValidation.AmountParse.Ok
                ? cashValue.ToString("0.00", CultureInfo.InvariantCulture)
                : _effectiveTotalDue.ToString("0.00", CultureInfo.InvariantCulture),
            "debt" => (ParseNonNegative(_debtCashReceived) ?? 0).ToString("0.00", CultureInfo.InvariantCulture),
            "mixed" => (ParseNonNegative(_mixedCashAmount) ?? 0).ToString("0.00", CultureInfo.InvariantCulture),
            _ => "0.00",
        };

        /// <summary>Безналичная часть смешанной оплаты — null для остальных способов оплаты.</summary>
        public string? NonCashReceivedForApi =>
            PaymentMethod == "mixed"
                ? (ParseNonNegative(_mixedNonCashAmount) ?? 0).ToString("0.00", CultureInfo.InvariantCulture)
                // 2026-10-03: предоплата долга безналом — вся внесённая сумма (cash_received несёт её же целиком).
                : PaymentMethod == "debt" && ShowDebtPrepaymentMethod && _debtPrepaymentNonCash && ParseNonNegative(_debtCashReceived) is > 0.005
                    ? ParseNonNegative(_debtCashReceived)!.Value.ToString("0.00", CultureInfo.InvariantCulture)
                    : null;

        public Dictionary<string, string>? PendingOrderDiscountBody
        {
            get
            {
                // Бонусы клиента — дополнительная скидка, о которой сервер сам не знает (в API
                // клиентов NurCRM нет понятия баллов) — поэтому когда баллы списаны, отправляем
                // ВЕСЬ совокупный размер скидки (обычная + бонусы) одной суммой. Без этого сервер
                // посчитал бы итог чека больше денег, которые реально забрали у покупателя.
                // 2026-09-21, живой баг ("оплата не прошла... проверьте параметры скидки"):
                // раньше здесь ДОПОЛНИТЕЛЬНО отправлялся "order_discount_percent": "0" — сервер
                // требует РОВНО ОДНО из двух полей в теле запроса, а не "оба, но одно нулевое"
                // (подтверждено живым ответом: non_field_errors "Выберите либо фиксированную
                // скидку, либо скидку в процентах"). Присутствие второго ключа — уже ошибка,
                // даже если его значение "0".
                if (_pointsRedeemed > 1e-9)
                {
                    // Бонусы — это ДЕНЬГИ, а не процент: покупателю обещано «минус 8 сом», а не
                    // «минус 5 %». Процентом их отправлять нельзя ещё и потому, что на сервере
                    // стоит потолок скидки (max_discount_percent, у этой компании 10 %): бонус
                    // в 10 сом с чека на 39 сом — это 25,64 %, и сервер отказывал совершенно
                    // законно, хотя речь шла о тех же десяти сомах.
                    return new Dictionary<string, string>
                    {
                        // 2026-11-01: скидка чека теперь не округлена — сумма округляется здесь (половина вверх), один раз.
                        ["order_discount_total"] = Math.Round(_orderDiscountExact + (decimal)_pointsRedeemed, 2, MidpointRounding.AwayFromZero)
                            .ToString("0.00", CultureInfo.InvariantCulture),
                    };
                }

                if (!_discountDirty)
                    return null;

                // BuildPatchBody/BuildClearPatchBody (OrderDiscountHelper) уже гарантируют не
                // больше одного ключа за раз — раньше здесь ДОПОЛНИТЕЛЬНО дописывался
                // противоположный ключ = "0" (та же ошибка, что и у бонусов выше), сводя на нет
                // их же собственную защиту.
                var body = OrderDiscountHelper.BuildPatchBody(_isDiscountPercent, _discountInput);
                if (body.Count > 0)
                    return body;

                // Скидка снята: гасим только то поле, которое реально было выставлено раньше.
                var clear = OrderDiscountHelper.BuildClearPatchBody(_initialPercent, _initialSum);
                return clear.Count == 0 ? null : clear;
            }
        }



        // 2026-10-22 (аудит 1.17.59, П-В): в полях окна оплаты «Получено 1,00» — запятая, как везде в кассе; разбор
        // (NormalizeDecimal) и отправка на сервер по-прежнему через точку — расчёт денег не меняется.
        private static string ShowDec(double value) => value.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

        private void SetCash(double amount)
        {
            CashReceived = ShowDec(amount);
            _cashIsAuto = false; // 2026-12-05: кнопка круглой суммы — купюра покупателя, «+» прибавляет к ней
        }

        private void SetExactCash()
        {
            CashReceived = ShowDec(TotalDueD);
            _cashIsAuto = true; // 2026-12-05: «Ровно» — это итог, а не купюры: «+» начнёт с нуля
        }

        private void ClearCash() => CashReceived = "";

        private void RecalculateTotals()
        {
            var previousTotal = TotalDueD;
            _orderDiscountExact = ComputeOrderDiscountAmount();
            _orderDiscountAmount = (double)_orderDiscountExact;
            // 2026-11-01 (ответ Умара, округление): итог округляется ОДИН раз (до 0,01, половина вверх) — от неокруглённых сумм строк.
            var baseExact = Math.Max(0m, _subtotalExact - _lineDiscountsExact);
            // 2026-11-01 (сверка с чеками NBS): подытог округляется один раз, скидка чека уже округлена отдельно, итог = подытог − скидка.
            var baseRounded = Math.Round(baseExact, 2, MidpointRounding.AwayFromZero);
            var afterDiscount = (double)Math.Max(0m, baseRounded - _orderDiscountExact);
            _pointsRedeemed = ComputePointsRedeemed(afterDiscount);
            // Бонусы уходят на сервер вместе со скидкой ОДНОЙ суммой до копейки (см. свойство с "order_discount_total") —
            // итог считаем от неё, как сервер.
            var discountAndPoints = _pointsRedeemed > 1e-9
                ? Math.Round(_orderDiscountExact + (decimal)_pointsRedeemed, 2, MidpointRounding.AwayFromZero)
                : _orderDiscountExact;
            _effectiveTotalDue = Math.Max(0m, baseRounded - discountAndPoints);
            _discountDirty = IsDiscountChangedFromInitial();
            // 2026-12-21 (страховка от петли отказов «Сумма чека на сервере X, а в окне оплаты было Y»): после такого отказа итог окна — итог сервера, пока кассир не менял скидку и не списывает бонусы
            // (иначе итог — прежний расчёт кассы). Сдача, быстрые суммы и смешанная оплата считаются от _effectiveTotalDue, поэтому берут итог сервера сами.
            if (ServerTotalStillValid() is { } serverTotal)
                _effectiveTotalDue = serverTotal;
            OnPropertyChanged(nameof(UsesServerTotal)); // 2026-12-21 (ревью денег Н-2): плашка про сумму сервера — от того, по чьей сумме окно сейчас
            OnPropertyChanged(nameof(NeedsServerTotalConfirm)); // 2026-12-24 (аудит №8, п. 3)
            OnPropertyChanged(nameof(ServerTotalConfirmText));
            OnPropertyChanged(nameof(PriceChangeNotice));
            OnPropertyChanged(nameof(HasPriceChangeNotice));
            RefreshBelowCost(); // 2026-11-13: скидка/бонусы изменились — проверка «ниже закупки» до приёма денег

            OnPropertyChanged(nameof(BigTotalDisplay));
            OnPropertyChanged(nameof(SubtotalDisplay));
            OnPropertyChanged(nameof(DiscountSummaryDisplay));
            OnPropertyChanged(nameof(HasDiscount));
            OnPropertyChanged(nameof(ShowSubtotalRow));
            OnPropertyChanged(nameof(DiscountAmountPreview));
            OnPropertyChanged(nameof(PayableDisplay));
            OnPropertyChanged(nameof(PayButtonText));
            OnPropertyChanged(nameof(DebtSplitDisplay));
            OnPropertyChanged(nameof(TotalDueLabel));
            OnPropertyChanged(nameof(DebtRemainingText));
            // 2026-10-06: суммы платежей рассрочки зависят от итога.
            OnPropertyChanged(nameof(InstallmentRows));
            OnPropertyChanged(nameof(InstallmentSummary));
            OnPropertyChanged(nameof(MixedRemainingText));
            RaiseMixedViewProps();
            OnPropertyChanged(nameof(PointsRedeemed));
            OnPropertyChanged(nameof(EarnedPointsPreview));
            OnPropertyChanged(nameof(EarnedPointsPreviewDisplay));

            if (IsCashMode)
            {
                var cash = ParseCash();
                if (cash == null || Math.Abs(cash.Value - previousTotal) < 1e-9)
                {
                    // 2026-12-05: та же цифра, что набрал кассир (итог не изменился), остаётся «набранной».
                    var auto = _cashIsAuto || cash == null || Math.Abs(cash.Value - TotalDueD) >= 0.005;
                    CashReceived = ShowDec(TotalDueD);
                    _cashIsAuto = auto;
                }
            }

            UpdateCashState();
        }

        private decimal ComputeOrderDiscountAmount()
        {
            var normalized = OrderDiscountHelper.NormalizeDecimal(_discountInput);
            if (string.IsNullOrWhiteSpace(normalized) || OrderDiscountHelper.IsEmptyOrZeroLike(normalized))
                return 0;

            if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var val) || val <= 0)
                return 0;

            var baseAmount = Math.Max(0m, _subtotalExact - _lineDiscountsExact);
            if (_isDiscountPercent)
            {
                // 2026-11-01 (живая сверка с сервером NBS): процент — от ОКРУГЛЁННОГО подытога (чек 1977: 1,425 → 1,43, 50 % = 0,715 → 0,72),
                // сумма скидки округляется отдельно (половина вверх); 17,00 × 2,5 % → 0,43 → 16,57; 5,00 × 2,5 % → 0,13 → 4,87.
                var baseRounded = Math.Round(baseAmount, 2, MidpointRounding.AwayFromZero);
                return Math.Min(baseRounded, Math.Round(baseRounded * Math.Min(val, 100m) / 100m, 2, MidpointRounding.AwayFromZero));
            }

            return Math.Min(Math.Round(baseAmount, 2, MidpointRounding.AwayFromZero), val);
        }

        /// <summary>Сколько бонусов реально спишется — не больше баланса клиента и не больше
        /// суммы, оставшейся к оплате после обычной скидки (иначе итог ушёл бы в минус).</summary>
        private double ComputePointsRedeemed(double amountAfterDiscount)
        {
            if (!LoyaltyEnabled || !HasSelectedClient)
                return 0;

            var normalized = OrderDiscountHelper.NormalizeDecimal(_pointsToRedeemInput);
            if (string.IsNullOrWhiteSpace(normalized)
                || !double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var requested)
                || requested <= 0)
                return 0;

            return Math.Min(Math.Min(requested, _clientLoyaltyBalance), amountAfterDiscount);
        }

        private bool IsDiscountChangedFromInitial()
        {
            var normalized = OrderDiscountHelper.NormalizeDecimal(_discountInput);
            if (_isDiscountPercent)
            {
                var init = OrderDiscountHelper.NormalizeDecimal(_initialPercent);
                return !string.Equals(normalized, init, StringComparison.Ordinal);
            }

            var initSum = OrderDiscountHelper.NormalizeDecimal(_initialSum);
            return !string.Equals(normalized, initSum, StringComparison.Ordinal);
        }

        private void UpdateCashState()
        {
            if (!IsCashMode)
            {
                _changeAmount = 0m;
                _isInsufficientCash = false;
            }
            else
            {
                var cash = ParseCash();
                if (cash == null)
                {
                    _changeAmount = 0m;
                    _isInsufficientCash = true;
                }
                else if (cash.Value + 1e-9 < TotalDueD)
                {
                    _changeAmount = 0m;
                    _isInsufficientCash = true;
                }
                else
                {
                    // 2026-12-24 (аудит кассы №11, п. 2, Б-3): сдача считается в decimal (до копейки), а не разностью double (0,30 вместо 0,2999…).
                    _changeAmount = CartTotalsCalculator.CalculateChange(QuantityRules.ToMoneyDecimal(cash.Value), _effectiveTotalDue);
                    _isInsufficientCash = false;
                }
            }

            OnPropertyChanged(nameof(ChangeAmountDisplay));
            OnPropertyChanged(nameof(ChangeStatusText));
            OnPropertyChanged(nameof(ChangeStatusIsOk));
            OnPropertyChanged(nameof(ChangeStatusIsWarn));
            OnPropertyChanged(nameof(ShowChangeBlock));
            RaiseCommandsCanExecuteChanged();
        }

        private void RaiseCommandsCanExecuteChanged()
        {
            OnPropertyChanged(nameof(CanPay));
            OnPropertyChanged(nameof(PayBlockedHint));
            OnPropertyChanged(nameof(HasPayBlockedHint));
            OnPropertyChanged(nameof(CashSuggestion1));
            OnPropertyChanged(nameof(CashSuggestion2));
            OnPropertyChanged(nameof(CashSuggestion3));
            OnPropertyChanged(nameof(CashSuggestion1Display));
            OnPropertyChanged(nameof(CashSuggestion2Display));
            OnPropertyChanged(nameof(CashSuggestion3Display));
            OnPropertyChanged(nameof(HasCashSuggestion1));
            OnPropertyChanged(nameof(HasCashSuggestion2));
            OnPropertyChanged(nameof(HasCashSuggestion3));
            OnPropertyChanged(nameof(ConsultantCommissionPreview));
            (PayCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ApplyCashSuggestion1Command as RelayCommand)?.RaiseCanExecuteChanged();
            (ApplyCashSuggestion2Command as RelayCommand)?.RaiseCanExecuteChanged();
            (ApplyCashSuggestion3Command as RelayCommand)?.RaiseCanExecuteChanged();
            (ExactCashCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ClearCashCommand as RelayCommand)?.RaiseCanExecuteChanged();
            RaiseCustomerDisplayAmount();
        }

        // 2026-10-27 (аудит кассы, Н-8/Н-7): суммы окна оплаты разбираются общими правилами CheckoutValidation.TryParseAmount
        // (как CashAmountInput в смене): «1.000» — ошибка, а не 1; «(100)» и «1e3» — ошибка; больше двух знаков после запятой — ошибка.
        private double? ParseCash() =>
            CheckoutValidation.TryParseAmount(CashReceived, out var cash) == CheckoutValidation.AmountParse.Ok ? cash : null;

        private static double? ParseNonNegative(string? raw) =>
            CheckoutValidation.TryParseAmount(raw, out var value) == CheckoutValidation.AmountParse.Ok && value >= 0 ? value : null;

        /// <summary>2026-10-27: текст «сумма введена неверно» для непустого поля, которое не разобралось; null — поле пустое или верное.</summary>
        private static string? AmountFieldProblem(string? raw) =>
            CheckoutValidation.AmountProblemText(CheckoutValidation.TryParseAmount(raw, out _));

        private void RestoreCashAmount()
        {
            var kept = CheckoutValidation.TryParseAmount(_lastCashReceived, out var cash) == CheckoutValidation.AmountParse.Ok
                && cash + 1e-9 >= TotalDueD;
            CashReceived = ShowDec(kept ? cash : TotalDueD);
            _cashIsAuto = !kept || _lastCashAuto; // 2026-12-05
        }

        private bool CanExecutePay(object? _)
        {
            // 2026-12-24 (аудит №8, п. 3): сумма сервера выше кассовой (например, сервер не принял скидку) — без явного «Да, взять X» оплату не принимаем.
            if (NeedsServerTotalConfirm)
                return false;
            // 2026-11-13: цена со скидкой ниже закупки без права «Продажа ниже закупки» — оплату не принимаем ДО приёма денег (QR/карта), а не после.
            if (HasBelowCostBlock)
                return false;
            if (PaymentMethod == "cash")
            {
                var cash = ParseCash();
                return cash is { } c && c + 1e-9 >= TotalDueD;
            }

            if (PaymentMethod == "debt")
            {
                if (SelectedClient == null)
                    return false;
                // 2026-10-06: срок возврата, названный клиентом, или график рассрочки обязателен (CheckoutViewModel.DebtDue.cs).
                if (!IsDebtScheduleValid)
                    return false;
                var paid = ParseNonNegative(_debtCashReceived);
                return paid is { } p && p <= TotalDueD + 1e-9;
            }

            // 2026-09-16, по просьбе пользователя ("сделай возможной оплату онлайн без
            // обязательного QR") — раньше банк без загруженного QR-кода полностью блокировал
            // безналичную/смешанную оплату (кассир не мог принять оплату, даже подтвердив её
            // другим способом, просто потому что в настройках банка не приложена картинка QR).
            // QR остаётся опциональным удобством (показывается, если есть — см. QrCodePath), но
            // больше не обязателен для завершения продажи.
            if (PaymentMethod == "mixed")
                return MixedAmountsMatch && MixedPartsPositive && SelectedBank != null;

            return SelectedBank != null;
        }

        /// <summary>2026-10-27 (аудит кассы, Н-7): в смешанной оплате обе части больше нуля — иначе это обычная наличная или
        /// безналичная оплата, записанная как «смешанная» (в отчётах смены и сайте она попадала бы не туда).</summary>
        public bool MixedPartsPositive =>
            ParseNonNegative(_mixedCashAmount) is > 0.004 && ParseNonNegative(_mixedNonCashAmount) is > 0.004;

        private string? _confirmedLargeCash; // 2026-11-01 (К2-16): сумма «Получено», по которой уже спросили подтверждение

        private void ExecutePay()
        {
            var discountError = ValidateDiscount();
            if (discountError != null)
            {
                ErrorMessage = discountError;
                return;
            }

            if (PaymentMethod == "cash")
            {
                // 2026-10-27 (аудит кассы, В-1): пустое поле «Получено» раньше проходило проверку («ошибки нет»), и Enter проводил
                // оплату в обход серой кнопки «Оплатить» с суммой, подставленной кассой. Теперь пустое или неверное поле — отказ.
                var cashParse = CheckoutValidation.TryParseAmount(CashReceived, out _);
                if (cashParse != CheckoutValidation.AmountParse.Ok)
                {
                    ErrorMessage = CheckoutValidation.AmountProblemText(cashParse) ?? Tr.T(
                        "Введите сумму, полученную наличными.",
                        "Накталай алынган сумманы киргизиңиз.",
                        "Enter the amount received in cash.",
                        "Nakit alınan tutarı girin.",
                        "Naqd olingan summani kiriting.");
                    return;
                }

                var error = CheckoutValidation.ValidateCashReceived(CashReceived, TotalDueD);
                if (error != null)
                {
                    ErrorMessage = error;
                    return;
                }

                // 2026-11-01 (контрольный аудит, К2-16): «Получено» больше 10× итога и больше 5 000 (EAN-8, внутренний код, лишний ноль) — сначала
                // просим проверить; повторное «Оплатить» с тем же числом принимается.
                if (CheckoutValidation.TryParseAmount(CashReceived, out var cashValue) == CheckoutValidation.AmountParse.Ok
                    && _effectiveTotalDue > 0 && cashValue > 5000 && cashValue > TotalDueD * 10
                    && !string.Equals(_confirmedLargeCash, CashReceived?.Trim(), StringComparison.Ordinal))
                {
                    _confirmedLargeCash = CashReceived?.Trim();
                    ErrorMessage = Tr.T(
                        $"Получено {cashValue:0.##} — больше итога ({_effectiveTotalDue:0.##}) более чем в 10 раз. Проверьте сумму; если верно, нажмите «Оплатить» ещё раз.",
                        $"Алынды {cashValue:0.##} — жыйынтыктан ({_effectiveTotalDue:0.##}) 10 эседен ашык көп. Сумманы текшериңиз; туура болсо, «Төлөө» баскычын дагы бир жолу басыңыз.",
                        $"Received {cashValue:0.##} is more than 10 times the total ({_effectiveTotalDue:0.##}). Check the amount; if it is correct, press Pay again.",
                        $"Alınan {cashValue:0.##}, toplamın ({_effectiveTotalDue:0.##}) 10 katından fazla. Tutarı kontrol edin; doğruysa «Öde»ye tekrar basın.",
                        $"Olingan {cashValue:0.##} jami summadan ({_effectiveTotalDue:0.##}) 10 baravardan ko'p. Summani tekshiring; to'g'ri bo'lsa, «To'lash»ni yana bir marta bosing.");
                    return;
                }
            }
            else if (PaymentMethod == "debt")
            {
                if (SelectedClient == null)
                {
                    ErrorMessage = Tr.T("Для продажи в долг выберите клиента.",
                        "Карызга сатуу үчүн клиентти тандаңыз.",
                        "Select a client to sell on credit.",
                        "Veresiye satış için müşteri seçin.",
                        "Qarzga sotish uchun mijozni tanlang.");
                    return;
                }

                var paid = ParseNonNegative(_debtCashReceived);
                if (paid == null)
                {
                    ErrorMessage = AmountFieldProblem(_debtCashReceived) ?? Tr.T("Укажите сумму, полученную сейчас (может быть 0).",
                        "Азыр алынган сумманы көрсөтүңүз (0 болушу мүмкүн).",
                        "Enter the amount received now (can be 0).",
                        "Şimdi alınan tutarı girin (0 olabilir).",
                        "Hozir olingan summani kiriting (0 bo'lishi mumkin).");
                    return;
                }

                if (paid.Value > TotalDueD + 1e-9)
                {
                    ErrorMessage = Tr.T("Полученная сумма не может превышать итог чека.",
                        "Азыр алынган сумма чектин жыйынтыгынан ашпашы керек.",
                        "The amount received can't exceed the receipt total.",
                        "Alınan tutar fiş toplamını aşamaz.",
                        "Olingan summa chek summasidan oshmasligi kerak.");
                    return;
                }

                // 2026-10-27 (аудит кассы, В-1): «в долг» без срока возврата (или графика рассрочки) раньше проходил по Enter — кнопка при этом была серой.
                if (!IsDebtScheduleValid)
                {
                    ErrorMessage = PayBlockedHint;
                    return;
                }
            }
            else if (PaymentMethod == "mixed")
            {
                var mixedProblem = AmountFieldProblem(_mixedCashAmount) ?? AmountFieldProblem(_mixedNonCashAmount);
                if (mixedProblem != null)
                {
                    ErrorMessage = mixedProblem;
                    return;
                }

                if (!MixedAmountsMatch)
                {
                    ErrorMessage = Tr.T("Сумма наличными и безналичными должна совпадать с итогом чека.",
                        "Накталай жана накталай эмес суммалардын жыйындысы чектин жыйынтыгына барабар болушу керек.",
                        "The cash and cashless amounts must add up to the receipt total.",
                        "Nakit ve nakitsiz tutarların toplamı fiş toplamına eşit olmalıdır.",
                        "Naqd va naqdsiz summalar yig'indisi chek summasiga teng bo'lishi kerak.");
                    return;
                }

                if (SelectedBank == null)
                {
                    ErrorMessage = Tr.T("Выберите банк для безналичной части.",
                        "Накталай эмес бөлүгү үчүн банкты тандаңыз.",
                        "Select a bank for the cashless part.",
                        "Nakitsiz kısım için banka seçin.",
                        "Naqdsiz qism uchun bankni tanlang.");
                    return;
                }

                // 2026-10-27 (Н-7): обе части больше нуля (нулевая часть — не «смешанная» оплата).
                if (!MixedPartsPositive)
                {
                    ErrorMessage = PayBlockedHint;
                    return;
                }
            }
            else
            {
                if (SelectedBank == null)
                {
                    ErrorMessage = Tr.T("Выберите банк для безналичной оплаты.",
                        "Накталай эмес төлөм үчүн банкты тандаңыз.",
                        "Select a bank for the cashless payment.",
                        "Nakitsiz ödeme için banka seçin.",
                        "Naqd pulsiz to'lov uchun bankni tanlang.");
                    return;
                }
            }

            var consultantError = ValidateConsultant();
            if (consultantError != null)
            {
                ErrorMessage = consultantError;
                return;
            }

            // 2026-10-27 (аудит кассы, В-1): последний рубеж — Enter и любой вызов команды обязаны пройти те же условия, что и серая
            // кнопка «Оплатить» (CanPay). Команда PayCommand без CanExecute больше не обходит их.
            if (!CanExecutePay(null))
            {
                ErrorMessage = HasPayBlockedHint ? PayBlockedHint : Tr.T(
                    "Оплата сейчас недоступна: проверьте сумму и способ оплаты.",
                    "Төлөм азыр жеткиликсиз: сумманы жана төлөм ыкмасын текшериңиз.",
                    "Payment is not available right now: check the amount and the payment method.",
                    "Ödeme şu anda kullanılamıyor: tutarı ve ödeme yöntemini kontrol edin.",
                    "To'lov hozir mavjud emas: summa va to'lov usulini tekshiring.");
                return;
            }

            RequestClose?.Invoke(true);
        }

        private string? ValidateDiscount()
        {
            var normalized = OrderDiscountHelper.NormalizeDecimal(_discountInput);
            if (OrderDiscountHelper.IsEmptyOrZeroLike(normalized))
                return null;

            var error = _isDiscountPercent
                ? OrderDiscountHelper.ValidatePercent(normalized)
                : OrderDiscountHelper.ValidateSum(normalized);
            if (error != null)
                return error;

            if (!_isDiscountPercent
                && double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            {
                var maximum = Math.Max(0, _subtotal - _lineDiscounts);
                if (value > maximum + 1e-9)
                    return Tr.T($"Скидка не может превышать сумму товаров: {MoneyText.Amount(maximum)} сом.",
                        $"Арзандатуу товарлардын суммасынан ашпашы керек: {MoneyText.Amount(maximum)} сом.",
                        $"The discount can't exceed the total of the items: {MoneyText.Amount(maximum)} som.",
                        $"İndirim, ürünlerin toplam tutarını aşamaz: {MoneyText.Amount(maximum)} som.",
                        $"Chegirma mahsulotlar summasidan oshmasligi kerak: {MoneyText.Amount(maximum)} so'm.");
            }

            // 2026-09-23. Потолок скидки компании (max_discount_percent) проверялся только в
            // корзине. Окно оплаты о нём не знало, и кассир ставил здесь любую скидку в обход
            // ограничения владельца. Сумма приводится к процентам, иначе ограничение обходилось
            // бы переключением «процент → сумма».
            if (double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var entered)
                && MaxDiscountGate.Exceeds(entered, _isDiscountPercent, Math.Max(0, _subtotal - _lineDiscounts))
                && MaxDiscountGate.Limit is { } limit)
            {
                return Tr.T(
                    $"Скидка не может превышать {limit:0.##}% — таково ограничение для сотрудников.",
                    $"Арзандатуу {limit:0.##}%дан ашпашы керек — бул кызматкерлер үчүн чектөө.",
                    $"The discount can't exceed {limit:0.##}% — that's the limit set for employees.",
                    $"İndirim en fazla %{limit:0.##} olabilir — personel için belirlenen sınır budur.",
                    $"Chegirma {limit:0.##}%dan oshmasligi kerak — bu xodimlar uchun belgilangan chegara.");
            }

            return null;
        }

        private void UpdatePaymentMode()
        {
            OnPropertyChanged(nameof(IsCash));
            OnPropertyChanged(nameof(IsTransfer));
            OnPropertyChanged(nameof(IsDebt));
            OnPropertyChanged(nameof(IsMixed));
            OnPropertyChanged(nameof(IsCashMode));
            OnPropertyChanged(nameof(IsBankSelectionVisible));
            OnPropertyChanged(nameof(IsDebtMode));
            OnPropertyChanged(nameof(ShowSubtotalRow));
            // 2026-10-20 (К13): у долга бонусы — только с внесённой части.
            OnPropertyChanged(nameof(EarnedPointsPreview));
            OnPropertyChanged(nameof(EarnedPointsPreviewDisplay));
            OnPropertyChanged(nameof(ShowDebtPrepaymentMethod));
            OnPropertyChanged(nameof(IsMixedMode));
            OnPropertyChanged(nameof(ShowClientSection));
            OnPropertyChanged(nameof(PayButtonText));
            OnPropertyChanged(nameof(DebtSplitDisplay));
            OnPropertyChanged(nameof(TotalDueLabel));
            OnPropertyChanged(nameof(BigTotalDisplay));
            OnPropertyChanged(nameof(PayableDisplay));
            RaiseMixedViewProps();
            UpdateCashState();

            if (IsDebtMode)
            {
                ApplyDefaultDebtDue(); // 2026-11-06 (Д4-13): срок по умолчанию — 14 дней
                _ = EnsureClientsLoadedAsync();
            }

            if (IsMixedMode && string.IsNullOrWhiteSpace(_mixedCashAmount) && string.IsNullOrWhiteSpace(_mixedNonCashAmount))
            {
                // Разумные значения по умолчанию: всё наличными, кассир перераспределяет сам.
                MixedCashAmount = ShowDec(TotalDueD);
                MixedNonCashAmount = "0,00";
            }
        }

        private void LoadBanks()
        {
            var prefs = UserPreferences.Instance;
            prefs.BankQrPaths ??= new Dictionary<string, string>();

            // 2026-09-23, живой баг («при выборе безнал не видны остальные банки»). Причин было
            // две, и обе здесь.
            //
            // Первая: список был жёстко задан тремя строками, хотя в Кыргызстане по реестру
            // НБКР работают 26 коммерческих банков. Кассир физически не мог выбрать свой банк.
            //
            // Вторая: банки, которые владелец добавляет сам в «Настройки → Операции →
            // Добавить банк», складываются в prefs.CustomBankNames, и окно оплаты о них не
            // знало вовсе — банк заводился, QR к нему загружался, а выбрать его было нельзя.
            //
            // Названия встроенных банков менять НЕЛЬЗЯ: prefs.BankQrPaths хранит загруженные
            // QR-коды по имени банка как по ключу, и переименование потеряет уже настроенные QR.
            // Показываем только то, что владелец отметил в «Настройки → Операции». Банков в
            // Кыргызстане больше двух десятков, и вываливать их все кассиру в очереди нельзя.
            // Пустой список означает «не выбирал» — тогда те же три банка, что и до обновления.
            var visible = prefs.VisibleBankNames is { Count: > 0 }
                ? prefs.VisibleBankNames
                : KyrgyzBanks.DefaultVisible.ToList();

            var bankNames = visible
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            // Банки с загруженным QR — наверх. Их у магазина обычно один-два, и заставлять
            // кассира искать свой банк среди двух с половиной десятков в очереди не стоит.
            bankNames = bankNames
                .OrderByDescending(name => prefs.BankQrPaths.ContainsKey(name))
                .ToList();

            // Логотипы есть только у встроенных: файлы лежат в Assets и взяты из официальных
            // материалов самих банков. Для остальных путь остаётся пустым — подставлять
            // несуществующий нельзя, конвертер молча вернёт null и следа в журнале не оставит.
            var logoNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Элкарт", "Elkart-logo.png" },
                { "MBank", "Mbank-logo.png" },
                { "ФинкаБанк", "Finca-logo.png" },
            };

            if (bankNames.Count == 0)
                bankNames = KyrgyzBanks.DefaultVisible.ToList();

            var list = new ObservableCollection<BankAccount>();
            foreach (var name in bankNames)
            {
                var qrPath = prefs.BankQrPaths.TryGetValue(name, out var path) ? path : "";
                var logoPath = logoNames.TryGetValue(name, out var logo)
                    ? $"avares://NurMarketKassa.Avalonia/Assets/{logo}"
                    : "";

                list.Add(new BankAccount
                {
                    BankName = name,
                    QrCodeImagePath = qrPath,
                    LogoPath = logoPath,
                });
            }

            Banks = list;
            if (Banks.Count > 0)
                SelectedBank = Banks.FirstOrDefault(bank =>
                    !string.IsNullOrWhiteSpace(bank.QrCodeImagePath)
                    && File.Exists(bank.QrCodeImagePath)) ?? Banks[0];
        }

        private void SelectClient(ClientOption? client)
        {
            if (client == null)
                return;
            SelectedClient = client;
            ClientSearchText = "";
        }

        /// <summary>2026-10-04: клиент, уже выбранный в чеке сканом QR клиента NurCRM («NURCRM…»)
        /// (BasketPanelViewModel.ClientQr) — окно оплаты открывается сразу с ним, как после «Выбрать
        /// клиента»: бонусы и продажа в долг работают как обычно, кассир может его сменить или убрать.</summary>
        public void PreselectClient(ClientOption client) => SelectClient(client);

        /// <summary>Отменяет выбор клиента, если он выбран по ошибке (2026-09-05, по просьбе
        /// пользователя: "если по ошибке выбрали клиента добавь возможность отмены") — раньше
        /// после выбора отменить было нельзя вообще, единственный публичный путь менять
        /// SelectedClient был SelectClient(), который явно игнорирует null.</summary>
        private void ClearSelectedClient() => SelectedClient = null;

        private bool CanAddClient() =>
            !_isAddingClient
            && _clientsApi != null
            && !OfflineModeHelper.UseLocalOperations
            && !string.IsNullOrWhiteSpace(_newClientName)
            && !string.IsNullOrWhiteSpace(_newClientPhone);

        private async Task AddClientAsync()
        {
            if (_clientsApi == null)
                return;

            // 2026-09-10: клиенты — вне охвата автономного/офлайн режима (нет сервера, на
            // который заводить реального клиента). Без этой проверки CreateClientAsync падал с
            // сырым серверным "Сессия недействительна…", который кассир видел прямо в диалоге.
            if (OfflineModeHelper.UseLocalOperations)
            {
                ErrorMessage = Tr.T("Клиенты недоступны офлайн.",
                    "Клиенттер офлайн режимде жеткиликсиз.",
                    "Clients are unavailable offline.",
                    "Müşteriler çevrimdışı modda kullanılamaz.",
                    "Mijozlar oflayn rejimda mavjud emas.");
                return;
            }

            IsAddingClient = true;
            try
            {
                var created = await _clientsApi
                    .CreateClientAsync(_newClientName, _newClientPhone, null, _newClientAddress)
                    .ConfigureAwait(true);

                var option = ToClientOption(created);
                if (string.IsNullOrWhiteSpace(option.Id))
                {
                    ErrorMessage = Tr.T("Не удалось добавить клиента.",
                        "Клиентти кошуу мүмкүн болгон жок.",
                        "Could not add the client.",
                        "Müşteri eklenemedi.",
                        "Mijozni qo'shib bo'lmadi.");
                    return;
                }

                _allClients.Insert(0, option);
                SelectClient(option);
                NewClientName = "";
                NewClientPhone = "";
            }
            catch (ApiException ex)
            {
                ErrorMessage = NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
                PosLogger.Log($"Checkout add client failed: {ex}", "PAYMENT");
            }
            catch (Exception ex)
            {
                ErrorMessage = Tr.T("Не удалось добавить клиента.",
                    "Клиентти кошуу мүмкүн болгон жок.",
                    "Could not add the client.",
                    "Müşteri eklenemedi.",
                    "Mijozni qo'shib bo'lmadi.");
                PosLogger.Log($"Checkout add client failed: {ex}", "PAYMENT");
            }
            finally
            {
                IsAddingClient = false;
            }
        }

        private async Task EnsureClientsLoadedAsync()
        {
            if (_clientsLoaded || _isLoadingClients || _clientsApi == null)
                return;

            // 2026-10-04, стенд «сбои сервера»: и в аварии сервера (ServerOutageMonitor) — сразу «недоступны»,
            // а не крутящийся список до таймаута HttpClient (55 с при «чёрной дыре»).
            if (OfflineModeHelper.UseLocalOperations || OfflineModeHelper.IsServerOutage)
            {
                // 2026-10-29: без связи клиенты берутся из памяти кассы (OfflineClientCache) — для «в долг» без связи; долг — с учётом неподтверждённого в очереди.
                var cached = OfflineClientCache.All();
                if (cached.Count == 0)
                {
                    ErrorMessage = Tr.T("Клиенты недоступны офлайн: в памяти кассы их нет (они сохраняются, пока есть связь).",
                        "Клиенттер офлайн режимде жеткиликсиз: кассанын эсинде жок (байланыш болгондо сакталат).",
                        "Clients are unavailable offline: the till has none in memory (they are saved while there is a connection).",
                        "Müşteriler çevrimdışı modda kullanılamaz: kasanın hafızasında yok (bağlantı varken kaydedilir).",
                        "Mijozlar oflayn rejimda mavjud emas: kassa xotirasida yo'q (aloqa bor paytda saqlanadi).");
                    return;
                }

                ClientOption.DebtLookup = id => OfflineClientCache.Get(id) is { } c ? (double)(OfflineClientCache.KnownDebt(c, includeRejectedSales: true) ?? 0m) : 0;
                _allClients = cached
                    .Select(c => new ClientOption
                    {
                        Id = c.Id,
                        DisplayName = string.IsNullOrWhiteSpace(c.Phone) ? c.Name : $"{c.Name} · {c.Phone}",
                        Name = c.Name,
                        Phone = c.Phone,
                    })
                    .OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                _clientsLoaded = true;
                ApplyClientFilter();
                var stamp = OfflineDebtRules.DataStamp(OfflineClientCache.LastUpdatedAt, DateTimeOffset.Now);
                ErrorMessage = Tr.T($"Без связи: клиенты из памяти кассы ({stamp}).", $"Байланышсыз: клиенттер кассанын эсинен ({stamp}).",
                    $"No connection: clients from the till's memory ({stamp}).", $"Bağlantı yok: müşteriler kasanın hafızasından ({stamp}).", $"Aloqasiz: mijozlar kassa xotirasidan ({stamp}).");
                return;
            }

            IsLoadingClients = true;
            ClientsLoadFailed = false;
            ClientsStatusText = "";
            try
            {
                // 2026-10-30 (приёмка кассы 1.17.65, «Важно» 2): 429 («Сервер занят») не повод оставлять окно без клиентов — автоматический повтор до трёх раз
                // с паузой сервера и надписью «повтор через N с»; не вышло — «Повторить» (кнопка), а не молчаливая ошибка.
                List<JsonElement> raw;
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        raw = await _clientsApi.GetClientsAsync(null).ConfigureAwait(true);
                        break;
                    }
                    catch (Exception retryEx) when (ApiThrottle.IsThrottled(retryEx) && attempt < 3)
                    {
                        var seconds = Math.Max(2, ApiThrottle.RetrySeconds);
                        ClientsStatusText = Tr.T($"Сервер занят, повтор через {seconds} с…", $"Сервер бош эмес, {seconds} с кийин кайталанат…",
                            $"Server busy, retrying in {seconds} s…", $"Sunucu meşgul, {seconds} sn sonra tekrar…", $"Server band, {seconds} s dan keyin qayta uriniladi…");
                        await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(true);
                    }
                }

                ClientsStatusText = "";
                _allClients = raw
                    // "type" различает реальных клиентов и поставщиков/подрядчиков в той же
                    // таблице NurCRM — для продажи в долг нужны только настоящие клиенты.
                    .Where(el => TryGetString(el, "type") is null or "client")
                    .Select(ToClientOption)
                    .Where(c => !string.IsNullOrWhiteSpace(c.Id))
                    .OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                _clientsLoaded = true;
                ApplyClientFilter();
                RaiseDuplicateClient();
            }
            catch (Exception ex)
            {
                ClientsStatusText = "";
                ClientsLoadFailed = true; // 2026-10-30: кнопка «Повторить» рядом с ошибкой
                ErrorMessage = ApiThrottle.IsThrottled(ex)
                    ? Tr.T("Сервер занят — список клиентов пока не загрузился. Нажмите «Повторить».",
                        "Сервер бош эмес — кардарлардын тизмеси азырынча жүктөлгөн жок. «Кайра аракет» баскычын басыңыз.",
                        "The server is busy — the client list has not loaded yet. Press “Retry”.",
                        "Sunucu meşgul — müşteri listesi henüz yüklenmedi. «Tekrar dene» düğmesine basın.",
                        "Server band — mijozlar ro'yxati hali yuklanmadi. «Qayta urinish» tugmasini bosing.")
                    : Tr.T("Не удалось загрузить список клиентов.",
                        "Клиенттердин тизмесин жүктөө мүмкүн болгон жок.",
                        "Could not load the client list.",
                        "Müşteri listesi yüklenemedi.",
                        "Mijozlar ro'yxatini yuklab bo'lmadi.");
                PosLogger.Log($"Checkout clients load failed: {ex}", "PAYMENT");
            }
            finally
            {
                IsLoadingClients = false;
            }
        }

        private void ApplyClientFilter()
        {
            ClientSearchResults.Clear();
            var query = _clientSearchText?.Trim() ?? "";
            IEnumerable<ClientOption> source = _allClients;
            if (query.Length > 0)
                source = source.Where(c => SearchMatch.Matches(query, c.DisplayName)); // 2026-10-29: единый поиск

            foreach (var client in source.Take(30))
                ClientSearchResults.Add(client);
        }

        private static ClientOption ToClientOption(JsonElement element)
        {
            var id = TryGetString(element, "id") ?? "";
            var name = TryGetString(element, "full_name") ?? "";
            var phone = TryGetString(element, "phone") ?? "";
            var display = string.IsNullOrWhiteSpace(phone) ? name : $"{name} · {phone}";
            return new ClientOption { Id = id, DisplayName = display, Name = name, Phone = phone };
        }

        private static string? TryGetString(JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;
            if (!element.TryGetProperty(property, out var value))
                return null;
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                _ => null,
            };
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
