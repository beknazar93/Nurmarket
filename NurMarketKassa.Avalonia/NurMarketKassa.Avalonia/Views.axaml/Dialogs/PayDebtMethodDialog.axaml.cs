using Avalonia.Controls;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-07: выбор кассира в окне «Принять от … по чеку …». Method — "cash" / "transfer" / <see cref="Mixed"/>;
/// NonCash — безналичная часть только для «Смешанно» (наличная — остаток суммы).</summary>
public sealed record DebtMethodChoice(string Method, double NonCash)
{
    public const string Mixed = "mixed";

    public bool IsMixed => Method == Mixed;
}

/// <summary>2026-12-07 (владелец, скриншот «Оплата долга»): «Оплатить» у строки долга больше не берёт способ молча из переключателя вверху окна —
/// спрашивает: Наличные / Безнал / Смешанно. Выбор по умолчанию — способ из окна; способы, выключенные в настройках «Оплата долга», недоступны
/// (с пояснением), «Смешанно» скрыто, если нет обоих способов или сервер не принимает оплату по чеку. «Смешанно»: поле «Из них безналом» —
/// строго больше нуля и меньше суммы (остальное наличными), как у «Погасить».</summary>
public partial class PayDebtMethodDialog : Window
{
    private readonly decimal _total;
    private readonly string _amountText;

    /// <summary>Результат после «Принять …»; null — отмена.</summary>
    public DebtMethodChoice? Choice { get; private set; }

    public PayDebtMethodDialog()
    {
        InitializeComponent();
        _total = 0m;
        _amountText = "";
    }

    /// <param name="message">Вопрос «Принять от … по чеку …? Останется по чеку: …» (с предупреждением о повторе, если есть).</param>
    /// <param name="total">Сумма оплаты (до копеек).</param>
    /// <param name="defaultMethod">"cash" / "transfer" / <see cref="DebtMethodChoice.Mixed"/> — что выбрано сразу.</param>
    /// <param name="offHint">Пояснение, если один из способов выключен в настройках; null — нет.</param>
    public PayDebtMethodDialog(string message, decimal total, string defaultMethod, bool allowCash, bool allowTransfer, bool allowMixed, string? offHint)
    {
        InitializeComponent();
        _total = DebtPaymentFlow.Cents(total);
        _amountText = DebtPaymentFlow.Money((double)_total);
        var title = Tr.T("Оплата долга", "Карызды төлөө", "Debt payment", "Borç ödemesi", "Qarzni to'lash");
        Title = title;
        Shell.Title = title;
        MessageText.Text = message;
        MethodTitleText.Text = Tr.T("Способ оплаты:", "Төлөө ыкмасы:", "Payment method:", "Ödeme yöntemi:", "To'lov usuli:");
        CancelButton.Content = PosConfirmDialog.DefaultCancelText;
        ConfirmButton.Content = Tr.T($"Принять {_amountText}", $"{_amountText} кабыл алуу", $"Accept {_amountText}", $"{_amountText} al", $"{_amountText} qabul qilish");
        Avalonia.Automation.AutomationProperties.SetName(CancelButton, CancelButton.Content as string);
        Avalonia.Automation.AutomationProperties.SetName(ConfirmButton, ConfirmButton.Content as string);

        ChoiceCashRadio.Content = DebtPaymentFlow.MethodTitle(DebtPaymentSettings.MethodCash);
        ChoiceTransferRadio.Content = DebtPaymentFlow.MethodTitle(DebtPaymentSettings.MethodTransfer);
        ChoiceMixedRadio.Content = ShiftEventText.MixedLabel;
        ChoiceCashRadio.IsEnabled = allowCash;
        ChoiceTransferRadio.IsEnabled = allowTransfer;
        ChoiceMixedRadio.IsVisible = allowMixed;
        if (!allowMixed)
            MethodGrid.ColumnDefinitions = new ColumnDefinitions("*,*");
        NonCashLabelText.Text = Tr.T("Из них безналом:", "Анын ичинен накталай эмес:", "Of which non-cash:", "Bunun nakitsiz kısmı:", "Shundan naqd emas:");
        if (!string.IsNullOrWhiteSpace(offHint))
        {
            OffHintText.Text = offHint;
            OffHintText.IsVisible = true;
        }

        // Выбор по умолчанию — способ из окна; если он недоступен — первый доступный.
        var start = defaultMethod == DebtMethodChoice.Mixed && allowMixed ? DebtMethodChoice.Mixed
            : defaultMethod == DebtPaymentSettings.MethodTransfer && allowTransfer ? DebtPaymentSettings.MethodTransfer
            : allowCash ? DebtPaymentSettings.MethodCash
            : allowTransfer ? DebtPaymentSettings.MethodTransfer : DebtPaymentSettings.MethodCash;
        ChoiceCashRadio.IsChecked = start == DebtPaymentSettings.MethodCash;
        ChoiceTransferRadio.IsChecked = start == DebtPaymentSettings.MethodTransfer;
        ChoiceMixedRadio.IsChecked = start == DebtMethodChoice.Mixed;
        ApplyMethod();
    }

    private string SelectedChoice => ChoiceMixedRadio.IsChecked == true ? DebtMethodChoice.Mixed
        : ChoiceTransferRadio.IsChecked == true ? DebtPaymentSettings.MethodTransfer : DebtPaymentSettings.MethodCash;

    private void Method_Changed(object? sender, RoutedEventArgs e) => ApplyMethod();

    private void NonCash_Changed(object? sender, TextChangedEventArgs e) => UpdateMixedHint();

    private void ApplyMethod()
    {
        if (MixedGrid is null)
            return;
        var mixed = SelectedChoice == DebtMethodChoice.Mixed;
        MixedGrid.IsVisible = mixed;
        ErrorText.IsVisible = false;
        UpdateMixedHint();
        if (mixed && IsVisible)
            NonCashBox.Focus();
    }

    /// <summary>«Смешанно: наличными 40,00 + безналом 60,00» по введённой безналичной части; пока она не годится — подсказка.</summary>
    private void UpdateMixedHint()
    {
        if (MixedHintText is null)
            return;
        MixedHintText.Text = CashAmountInput.TryParse(NonCashBox.Text, out var non) && ShiftEventText.TrySplitMixed(_total, non, out var cash, out var nonPart)
            ? ShiftEventText.DebtMixed((double)cash, (double)nonPart)
            : Tr.T("Укажите сумму безналом — остальное будет наличными. Безнал в ящик не входит.",
                "Накталай эмес сумманы жазыңыз — калганы накталай болот. Накталай эмес кутуга кирбейт.",
                "Enter the non-cash part — the rest will be cash. Non-cash does not go into the drawer.",
                "Nakitsiz kısmı yazın — kalanı nakit olur. Nakitsiz çekmeceye girmez.",
                "Naqd emas qismini kiriting — qolgani naqd bo'ladi. Naqd emas tortmaga kirmaydi.");
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void ConfirmButton_Click(object? sender, RoutedEventArgs e)
    {
        var method = SelectedChoice;
        var nonCash = 0.0;
        if (method == DebtMethodChoice.Mixed)
        {
            if (!CashAmountInput.TryParse(NonCashBox.Text, out var non) || !ShiftEventText.TrySplitMixed(_total, non, out _, out var nonPart))
            {
                // 2026-12-07: проверка как у «Погасить» — больше нуля и меньше суммы, окно не закрывается.
                ErrorText.Text = Tr.T("Смешанно: укажите сумму безналом — больше нуля и меньше общей суммы (остальное будет наличными).",
                    "Аралаш: накталай эмес сумманы жазыңыз — нөлдөн чоң жана жалпы сумманан кичине (калганы накталай болот).",
                    "Mixed: enter the non-cash amount — more than zero and less than the total (the rest will be cash).",
                    "Karışık: nakitsiz tutarı yazın — sıfırdan büyük ve toplamdan küçük (kalanı nakit olur).",
                    "Aralash: naqd emas summani kiriting — noldan katta va umumiy summadan kichik (qolgani naqd bo'ladi).");
                ErrorText.IsVisible = true;
                NonCashBox.Focus();
                return;
            }
            nonCash = (double)nonPart;
        }

        Choice = new DebtMethodChoice(method, nonCash);
        Close(true);
    }

    /// <summary>Показать выбор способа; null — отмена (Esc, ✕, «Отмена»).</summary>
    public static async Task<DebtMethodChoice?> AskAsync(Window? owner, string message, decimal total, string defaultMethod,
        bool allowCash, bool allowTransfer, bool allowMixed, string? offHint)
    {
        var dlg = new PayDebtMethodDialog(message, total, defaultMethod, allowCash, allowTransfer, allowMixed, offHint);
        return await PosDialogHost.ShowModalAsync(dlg, owner).ConfigureAwait(true) == true ? dlg.Choice : null;
    }
}
