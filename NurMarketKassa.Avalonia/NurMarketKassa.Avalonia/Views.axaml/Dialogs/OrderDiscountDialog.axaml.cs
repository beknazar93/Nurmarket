using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public partial class OrderDiscountDialog : Window
{
    public string DiscountMode { get; private set; } = "percent";
    public string DiscountScope { get; private set; } = "check";
    public string DiscountValue { get; private set; } = "";
    public bool ClearRequested { get; private set; }

    /// <summary>2026-12-03: вместо скидки нажали «Изменить цену» — окно цены открывает вызывающий.</summary>
    public bool PriceRequested { get; private set; }

    /// <summary>2026-12-03: показать «Изменить цену товара» (только в режиме позиции и только тому, кому это разрешено).</summary>
    public void OfferPriceChange()
    {
        ChangePriceButton.Content = LinePriceDialog.ActionText;
        ChangePriceButton.IsVisible = true;
    }

    private void ChangePrice_Click(object? sender, RoutedEventArgs e)
    {
        PriceRequested = true;
        Close(true);
    }

    // 2026-10-04: переключение тумблера кассиром запоминается (UserPreferences.DiscountModePercent),
    // программные установки при открытии окна — нет.
    private bool _initializing = true;

    public OrderDiscountDialog() : this("", "") { }

    public OrderDiscountDialog(string currentPercent, string currentSum)
    {
        InitializeComponent();
        ScannerEnterGuard.Attach(this); // 2026-11-01 (К-10): Enter сканера (PLU в поле «сом») не становится скидкой

        var pct = (currentPercent ?? "").Trim();
        var sum = (currentSum ?? "").Trim();

        if (!string.IsNullOrEmpty(sum))
        {
            DiscountTypeToggle.IsChecked = false; // sum
            ValueBox.Text = sum;
        }
        else if (!string.IsNullOrEmpty(pct))
        {
            DiscountTypeToggle.IsChecked = true; // percent
            ValueBox.Text = pct;
        }
        else
        {
            // Скидки ещё нет — режим, который кассир выбрал в прошлый раз.
            DiscountTypeToggle.IsChecked = UserPreferences.Instance.DiscountModePercent;
            ValueBox.Text = "";
        }

        ScopeCheckBox.IsChecked = false; // весь чек
        DiscountScope = "check";
        SyncModeUi();
        _initializing = false;
        ValueBox.TextChanged += (_, _) => UpdatePreview();
        ScopeCheckBox.IsCheckedChanged += (_, _) => UpdatePreview();
        // 2026-11-02 (приёмка круга 3, п. 5): после Д3-04 «%» / «сом» стали фокусируемыми — нажатие мышью/пальцем уводило фокус на переключатель:
        // цифры не шли в поле, а Enter «нажимал» сам переключатель, а не «Применить». Теперь (Tunnel — раньше собственной обработки кнопки):
        // Enter на переключателе всегда применяет скидку; после выбора режима (мышь, касание, Пробел) фокус возвращается в поле суммы;
        // набранные на переключателе цифры уходят в поле; ←/→ переключают режим и оставляют фокус на переключателе.
        foreach (var segment in new[] { PercentSegment, SumSegment })
        {
            segment.AddHandler(KeyDownEvent, ModeSegment_KeyDown, RoutingStrategies.Tunnel);
            segment.AddHandler(TextInputEvent, ModeSegment_TextInput, RoutingStrategies.Tunnel);
            segment.Click += (_, _) => FocusValueBox();
        }
    }

    private void FocusValueBox() =>
        Dispatcher.UIThread.Post(() =>
        {
            ValueBox.Focus();
            ValueBox.CaretIndex = ValueBox.Text?.Length ?? 0;
        });

    /// <summary>Цифры/знаки, набранные при фокусе на «%» / «сом», вставляются в поле суммы (фокус — в поле).</summary>
    private void ModeSegment_TextInput(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return;
        e.Handled = true;
        ValueBox.Focus();
        var text = ValueBox.Text ?? "";
        var caret = Math.Clamp(ValueBox.CaretIndex, 0, text.Length);
        ValueBox.Text = text.Insert(caret, e.Text);
        ValueBox.CaretIndex = caret + e.Text.Length;
    }

    /// <summary>2026-11-02 (аудит №2, Д3-04): ←/→ на «%» / «сом» переключают режим (как у сегментов), Пробел — штатно; Enter — «Применить» (при пустом поле — выбор режима).</summary>
    private void ModeSegment_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            // 2026-11-02 (живая проверка круга 3): поле суммы заполнено — Enter применяет скидку; пусто — Enter на переключателе выбирает
            // режим (как Пробел) и оставляет окно открытым, фокус — в поле суммы.
            if (string.IsNullOrWhiteSpace(ValueBox.Text) && sender is RadioButton segment)
            {
                segment.IsChecked = true;
                FocusValueBox();
            }
            else
                Apply_Click(sender, e);
            return;
        }

        if (e.Key is not (Key.Left or Key.Right))
            return;
        var target = ReferenceEquals(sender, PercentSegment) ? SumSegment : PercentSegment;
        target.IsChecked = true;
        target.Focus();
        e.Handled = true;
    }

    /// <summary>2026-10-21 (пакет 6, п. 18): сумма, от которой считается скидка (весь чек после скидок на строки или
    /// строка «цена × количество»), — для предпросмотра «Было → станет». 0 — предпросмотра нет.</summary>
    private decimal _previewBase;

    public void SetPreviewBase(double amount)
    {
        _previewBase = Math.Round((decimal)Math.Max(0, amount), 2);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        // 2026-10-27 (приёмка 1.17.63, Д-1): предпросмотр и кнопка «Применить» разбирают ввод ОДНОЙ функцией (OrderDiscountHelper.TryParseValue).
        var value = 0m;
        // Галочка «к выбранному товару» в окне скидки на чек — база другая (строка), предпросмотр не показываем.
        if (_previewBase <= 0m || (ScopePanel.IsVisible && ScopeCheckBox.IsChecked == true)
            || OrderDiscountHelper.TryParseValue(ValueBox.Text, DiscountTypeToggle.IsChecked == true, out value) != OrderDiscountHelper.DiscountParse.Ok || value <= 0m)
        {
            PreviewText.IsVisible = false;
            return;
        }

        // 2026-10-27, аудит Н-2: 150 % показывало «станет 0,00 (скидка 4,00)» рядом с ошибкой «от 0 до 100» — расчёт при неверном проценте прячем.
        if (DiscountTypeToggle.IsChecked == true && value > 100m)
        {
            PreviewText.IsVisible = false;
            return;
        }
        var discount = DiscountTypeToggle.IsChecked == true
            ? Math.Round(_previewBase * Math.Min(value, 100m) / 100m, 2, MidpointRounding.AwayFromZero)
            : value;
        PreviewText.IsVisible = true;
        if (discount > _previewBase)
        {
            PreviewText.Text = Tr.T($"Скидка больше суммы ({MoneyText.Som(_previewBase)}).", $"Арзандатуу суммадан көп ({MoneyText.Som(_previewBase)}).",
                $"The discount is more than the amount ({MoneyText.Som(_previewBase)}).", $"İndirim tutardan fazla ({MoneyText.Som(_previewBase)}).",
                $"Chegirma summadan ko'p ({MoneyText.Som(_previewBase)}).");
            return;
        }
        var after = MoneyText.Som(_previewBase - discount);
        var before = MoneyText.Amount(_previewBase);
        var minus = MoneyText.Amount(discount);
        PreviewText.Text = Tr.T($"Было {before} → станет {after} (скидка {minus})", $"Болчу {before} → болот {after} (арзандатуу {minus})",
            $"Was {before} → becomes {after} (discount {minus})", $"Önce {before} → sonra {after} (indirim {minus})",
            $"Edi {before} → bo'ladi {after} (chegirma {minus})");
    }

    public void SetItemMode(string itemTitle, string? currentDiscountType, decimal? currentDiscountValue)
    {
        _initializing = true;
        Title = Tr.T("Скидка на товар", "Товарга арзандатуу", "Product discount", "Ürün indirimi", "Mahsulotga chegirma");
        Shell.Title = Tr.T("Скидка на товар", "Товарга арзандатуу", "Product discount", "Ürün indirimi", "Mahsulotga chegirma");
        ItemTitleLabel.Text = itemTitle;
        ItemTitleLabel.IsVisible = true;
        ScopePanel.IsVisible = false;
        ScopeCheckBox.IsChecked = true;
        DiscountScope = "item";

        if (currentDiscountValue.HasValue && currentDiscountType != null)
        {
            if (currentDiscountType == "percent")
            {
                DiscountTypeToggle.IsChecked = true;
                ValueBox.Text = currentDiscountValue.Value.ToString("F0", CultureInfo.InvariantCulture);
            }
            else if (currentDiscountType == "sum")
            {
                DiscountTypeToggle.IsChecked = false;
                ValueBox.Text = currentDiscountValue.Value.ToString("F2", CultureInfo.InvariantCulture);
            }
        }
        else
        {
            DiscountTypeToggle.IsChecked = UserPreferences.Instance.DiscountModePercent;
            ValueBox.Text = "";
        }

        SyncModeUi();
        _initializing = false;
    }

    private void DiscountType_Changed(object? sender, RoutedEventArgs e)
    {
        SyncModeUi();
        if (_initializing)
            return;
        var prefs = UserPreferences.Instance;
        var percent = DiscountTypeToggle.IsChecked == true;
        if (prefs.DiscountModePercent == percent)
            return;
        prefs.DiscountModePercent = percent;
        prefs.SaveToDisk();
    }

    /// <summary>2026-10-17, этап 3: кассир выбрал «%» или «сом» — переключаем скрытый тумблер, дальше всё
    /// как раньше (DiscountType_Changed: подписи, запоминание режима).</summary>
    private void ModeSegment_Changed(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { IsChecked: true } segment)
            return;
        var percent = ReferenceEquals(segment, PercentSegment);
        if ((DiscountTypeToggle.IsChecked == true) != percent)
            DiscountTypeToggle.IsChecked = percent;
    }

    private void SyncModeUi()
    {
        var isPercent = DiscountTypeToggle.IsChecked == true;
        DiscountMode = isPercent ? "percent" : "sum";
        // 2026-10-17, этап 3: сегменты «%» / «сом» показывают режим тумблера (он скрыт, состояние — в нём).
        PercentSegment.IsChecked = isPercent;
        SumSegment.IsChecked = !isPercent;
        // 2026-11-02 (аудит №2, Д3-03): имя поля и переключателей для диктора следует за режимом (раньше в режиме «%» поле называлось «сумма»).
        AutomationProperties.SetName(PercentSegment, Tr.T("Скидка в процентах", "Арзандатуу пайыз менен", "Discount in percent", "Yüzde olarak indirim", "Foizda chegirma"));
        AutomationProperties.SetName(SumSegment, Tr.T("Скидка в сомах", "Арзандатуу сом менен", "Discount in som", "Som olarak indirim", "So'mda chegirma"));
        ValueLabel.Text = isPercent ? Tr.T("Введите процент скидки", "Арзандатуу пайызын киргизиңиз", "Enter discount percentage", "İndirim yüzdesini girin", "Chegirma foizini kiriting") : Tr.T("Введите сумму скидки", "Арзандатуу суммасын киргизиңиз", "Enter discount amount", "İndirim tutarını girin", "Chegirma summasini kiriting");
        AutomationProperties.SetName(ValueBox, ValueLabel.Text);
        DiscountTypeLabel.Text = isPercent ? Tr.T("Режим скидки: Процент (%)", "Арзандатуу режими: Пайыз (%)", "Discount mode: percent (%)", "İndirim modu: Yüzde (%)", "Chegirma rejimi: Foiz (%)") : Tr.T("Режим скидки: Сумма (сом)", "Арзандатуу режими: Сумма (сом)", "Discount mode: amount (som)", "İndirim modu: Tutar (som)", "Chegirma rejimi: Summa (so'm)");

        if (ScopePanel.IsVisible)
            DiscountScope = ScopeCheckBox.IsChecked == true ? "item" : "check";
        UpdatePreview();
    }

    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        ErrorText.IsVisible = false;
        ErrorText.Text = "";
        SyncModeUi();

        string? error = null;

        // 2026-10-27 (приёмка 1.17.63, Д-1): раньше первым шёл TryParse(Any, Invariant), где «,» — разделитель тысяч:
        // «0,50» → 50, «2,5» → 25. Теперь тот же разбор, что в предпросмотре.
        var parse = OrderDiscountHelper.TryParseValue(ValueBox.Text, DiscountMode == "percent", out var val);
        switch (parse)
        {
            case OrderDiscountHelper.DiscountParse.Ok:
                if (DiscountMode == "percent" && val > 100)
                    error = Tr.T("Процент должен быть от 0 до 100", "Пайыз 0дөн 100гө чейин болушу керек", "Percentage must be between 0 and 100", "Yüzde 0 ile 100 arasında olmalıdır", "Foiz 0 dan 100 gacha bo'lishi kerak");
                break;
            case OrderDiscountHelper.DiscountParse.Negative:
                error = DiscountMode == "percent"
                    ? Tr.T("Процент должен быть от 0 до 100", "Пайыз 0дөн 100гө чейин болушу керек", "Percentage must be between 0 and 100", "Yüzde 0 ile 100 arasında olmalıdır", "Foiz 0 dan 100 gacha bo'lishi kerak")
                    : Tr.T("Сумма не может быть отрицательной", "Сумма терс болбошу керек", "Amount cannot be negative", "Tutar negatif olamaz", "Summa manfiy bo'lishi mumkin emas");
                break;
            case OrderDiscountHelper.DiscountParse.TooManyDecimals:
                error = CheckoutValidation.AmountProblemText(CheckoutValidation.AmountParse.TooManyDecimals);
                break;
            default:
                error = Tr.T("Введите корректное число", "Туура сан киргизиңиз", "Enter a valid number", "Geçerli bir sayı girin", "To'g'ri son kiriting");
                break;
        }

        if (error != null)
        {
            ErrorText.Text = error;
            ErrorText.IsVisible = true;
            PreviewText.IsVisible = false; // 2026-10-27 (Н-2): при ошибке расчёт не показываем
            // 2026-10-22 (модалки, пакет 1): ошибка под полем — фокус в поле, значение выделено.
            ValueBox.Focus();
            ValueBox.SelectAll();
            return;
        }

        DiscountValue = val.ToString(CultureInfo.InvariantCulture);
        ClearRequested = false;
        Close(true);
    }

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        ClearRequested = true;
        DiscountValue = "";
        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
