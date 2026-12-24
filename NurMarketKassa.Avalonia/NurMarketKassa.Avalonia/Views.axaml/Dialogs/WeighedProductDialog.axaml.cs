using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public partial class WeighedProductDialog : Window
{
    private readonly IWeightScaleService? _scale;
    private readonly bool _scaleLive;
    private readonly DispatcherTimer? _timer;
    private readonly double _pricePerKg;
    private bool _isAmountMode;
    private bool _suppressPreviewUpdate;

    /// <summary>2026-12-20 (ТЗ «Мясной отдел», М2): кнопки суммы в режиме «По сумме»; null — модуль выключен (окно как раньше).</summary>
    private Grid? _amountPresetRow;

    public string QuantityNormalized { get; private set; } = "";

    /// <summary>2026-11-26: «По сумме» и сервер принимает точную сумму строки (line_total) — введённая сумма; иначе null (в чек идёт вес, сумма = вес × цена).</summary>
    public decimal? AmountTotal { get; private set; }

    private bool _narrowLayout;

    /// <summary>2026-10-05: узкое окно (телефон) — сверху поле веса, ниже быстрые веса и цифры, внизу
    /// «Отмена» / «В чек»; широкое — как было: ввод слева, цифры справа.</summary>
    private void ApplyNarrowLayout(bool narrow)
    {
        if (narrow == _narrowLayout)
            return;
        _narrowLayout = narrow;
        if (narrow)
        {
            ContentPanel.Margin = new Avalonia.Thickness(0); // 2026-10-17: поля даёт ModalShell
            ContentPanel.Spacing = 10;
            BodyGrid.ColumnDefinitions = new ColumnDefinitions("*");
            BodyGrid.RowDefinitions = new RowDefinitions("Auto,12,Auto");
            Grid.SetColumn(KeypadColumn, 0);
            Grid.SetRow(KeypadColumn, 2);
            InputColumn.Children.Remove(ActionButtonsGrid);
            KeypadColumn.Children.Add(ActionButtonsGrid);
            ActionButtonsGrid.Margin = new Avalonia.Thickness(0, 4, 0, 0);
        }
        else
        {
            ContentPanel.Margin = new Avalonia.Thickness(0);
            ContentPanel.Spacing = 16;
            BodyGrid.ColumnDefinitions = new ColumnDefinitions("*,24,310");
            BodyGrid.RowDefinitions = new RowDefinitions();
            Grid.SetColumn(KeypadColumn, 2);
            Grid.SetRow(KeypadColumn, 0);
            KeypadColumn.Children.Remove(ActionButtonsGrid);
            InputColumn.Children.Add(ActionButtonsGrid);
            ActionButtonsGrid.Margin = new Avalonia.Thickness(0, 32, 0, 0);
        }
    }

    public WeighedProductDialog() : this("", "", null) { }

    public WeighedProductDialog(
        string productTitle,
        string pricePerKgLine,
        IWeightScaleService? scale,
        string? initialKg = null,
        string? okButtonText = null,
        string? windowTitle = null)
    {
        InitializeComponent();
        this.ClampToScreenHeight();
        // 2026-11-27 (живой проход): кнопка «стереть» — только значок, диктор/UIA читали «Avalonia.Controls.PathIcon».
        var eraseName = Tr.T("Стереть", "Өчүрүү", "Backspace", "Sil", "O'chirish");
        Avalonia.Automation.AutomationProperties.SetName(BackspaceButton, eraseName);
        ToolTip.SetTip(BackspaceButton, eraseName);
        // 2026-10-27, аудит С-19: сканер следующего товара печатал штрихкод прямо в поле веса («1234 кг»), а его Enter мог
        // подтвердить такой вес. Enter сканера окно не получает (серия быстрых символов + Enter), набранное сканером поле очищаем.
        ScannerEnterGuard.Attach(this, () =>
        {
            WeightBox.Text = "";
            // TextChanged у TextBox приходит позже и снимает красную строку — показываем её после него.
            Dispatcher.UIThread.Post(() => ShowWeightError(Tr.T("Похоже, это штрихкод, а не вес. Введите вес заново.",
                "Бул вес эмес, штрихкод окшойт. Салмакты кайра киргизиңиз.",
                "That looks like a barcode, not a weight. Enter the weight again.",
                "Bu ağırlık değil, barkod gibi görünüyor. Ağırlığı yeniden girin.",
                "Bu og'irlik emas, shtrix-kodga o'xshaydi. Og'irlikni qayta kiriting.")), DispatcherPriority.Background);
        });
        // 2026-10-05, владелец на телефоне: «проблема весовых товаров» — правая колонка (быстрые веса и
        // цифры) шириной 310, и в окне 414 точек поле веса и кнопки «Отмена» / «В чек» сжимались почти
        // в ноль (автоподгонка Android колонки постоянной ширины не перестраивает). Узкое окно — колонки
        // друг под другом, см. ApplyNarrowLayout. На Windows окно 620 — без изменений.
        if (OperatingSystem.IsAndroid())
            SizeChanged += (_, e) => ApplyNarrowLayout(e.NewSize.Width < 560);
        _scale = scale;
        _scaleLive = HasLiveScaleConnection(scale);
        // 2026-09-14, по просьбе владельца: обратный расчёт — кассир вводит сумму (клиент хочет
        // "сахара на 100 сом"), касса сама считает нужный вес. Нужна числовая цена за кг — там,
        // где её не передают (см. AvaloniaWeightInputPrompt), pricePerKgLine пуст и _pricePerKg
        // останется 0 — переключатель тогда просто не показываем, поведение как раньше.
        _pricePerKg = LocalCartService.ParsePrice(pricePerKgLine);

        var title = string.IsNullOrEmpty(windowTitle) ? Tr.T("Взвесить товар", "Товарды тартуу", "Weigh the product", "Ürünü tart", "Mahsulotni tortish") : windowTitle;
        Title = title;

        // Присвоение значения шапке диалога (2026-10-17, этап 3: шапка общей оболочки модалки — Shell)
        Shell.Title = string.IsNullOrEmpty(productTitle)
            ? title
            : Tr.T($"Взвесить: {productTitle}", $"Тартуу: {productTitle}",
                $"Weigh: {productTitle}", $"Tart: {productTitle}", $"Tortish: {productTitle}");
        OkButton.Content = okButtonText ?? Tr.T("В чек", "Чекке", "Add to receipt", "Fişe ekle", "Chekka");
        Shell.Subtitle = string.IsNullOrEmpty(pricePerKgLine)
            ? ""
            : Tr.T("Цена за кг: ", "1 кг баасы: ", "Price per kg: ", "Kg başına fiyat: ", "Kg narxi: ") + MoneyText.SomFromText(pricePerKgLine); // 2026-10-20 (аудит К18): «70,00 сом», а не «70.00 сом»
        WeightLabel.Text = Tr.T("Вес, кг", "Салмагы, кг", "Weight, kg", "Ağırlık, kg", "Og'irlik, kg");
        LiveScaleLabel.Text = Tr.T("На весах сейчас", "Азыр таразада", "On the scale now", "Şu anda terazide", "Hozir tarozida");
        CancelButton.Content = Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish");

        // Кнопка не нужна в обоих случаях: если весы подключены — вес подставляется сам
        // (см. таймер ниже); если весов нет, кнопке всё равно нечего подставлять
        // (она только сообщала "весы не подключены") — вес тогда вводится вручную с нумпада.
        if (FromScaleButton != null)
        {
            FromScaleButton.IsVisible = false;
        }
        if (LiveScaleBlock != null)
        {
            LiveScaleBlock.IsVisible = _scaleLive;
        }

        WeightBox.Text = !string.IsNullOrEmpty(initialKg) ? initialKg.Replace('.', ',') : "0,00"; // 2026-11-12 (Д-5): вес с запятой (разбор принимает обе)
        LiveScaleText.Text = FormatLiveScaleText();

        ModeTabsRow.IsVisible = _pricePerKg > 0;
        ByWeightTab.Content = Tr.T("По весу", "Салмагы боюнча", "By weight", "Ağırlığa göre", "Og'irlik bo'yicha");
        ByAmountTab.Content = Tr.T("По сумме", "Суммасы боюнча", "By amount", "Tutara göre", "Summa bo'yicha");
        BuildAmountPresets();
        UpdateComputedPreview();

        if (_scaleLive)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (_, _) =>
            {
                LiveScaleText.Text = FormatLiveScaleText();
                // 2026-11-01 (контрольный аудит, С2-01): в режиме «По сумме» поле занято суммой кассира — вес в него не пишем (он виден в «живом» весе LiveScaleText).
                if (!_isAmountMode && _scale?.LastWeight is double w && w > 0)
                    // Без TrimEnd: у целого веса формат не печатает точку, и TrimEnd('0') отрезал
                    // нули самого числа — ровно 10 кг с весов подставлялись в поле как 1.
                    WeightBox.Text = MoneyText.Weight(w);
            };
            Opened += (_, _) => _timer.Start();
            Closed += (_, _) => _timer.Stop();
        }

        Opened += (_, _) =>
        {
            WeightBox.Focus();
            WeightBox.SelectAll();
        };
    }

    #region Обработка ввода с On-Screen клавиатуры (Нумпада)

    /// <summary>
    /// Обработчик нажатия на цифры и разделитель (,)
    /// </summary>
    private void OnNumKey_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;

        string inputChar = (btn.Tag ?? btn.Content)?.ToString() ?? "";
        if (inputChar.Length == 0) return;

        // В Avalonia используем SelectionStart и SelectionEnd
        int selStart = WeightBox.SelectionStart;
        int selEnd = WeightBox.SelectionEnd;

        int start = Math.Min(selStart, selEnd);
        int end = Math.Max(selStart, selEnd);
        int selectionLength = end - start;

        string currentText = WeightBox.Text ?? "";

        // Если в тексте уже есть точка/запятая, запрещаем ввод второй
        if ((inputChar == "," || inputChar == ".") &&
            (currentText.Contains(',') || currentText.Contains('.')) &&
            selectionLength == 0)
        {
            return;
        }

        // Если весь текст выделен или поле содержит "0.00" / "0", заменяем новым вводом
        if (selectionLength == currentText.Length || currentText == "0.00" || currentText == "0,00" || currentText == "0")
        {
            if (inputChar == ",") inputChar = "0,";
            WeightBox.Text = inputChar;
            WeightBox.SelectionStart = WeightBox.Text.Length;
            WeightBox.SelectionEnd = WeightBox.Text.Length;
        }
        else
        {
            // Вставляем символ с учетом текущего выделения
            string newText = currentText.Remove(start, selectionLength).Insert(start, inputChar);
            WeightBox.Text = newText;
            WeightBox.SelectionStart = start + inputChar.Length;
            WeightBox.SelectionEnd = start + inputChar.Length;
        }

        WeightBox.Focus();
    }

    /// <summary>
    /// Обработчик кнопки удаления (Backspace / ⌫)
    /// </summary>
    private void OnBackspace_Click(object? sender, RoutedEventArgs e)
    {
        string currentText = WeightBox.Text ?? "";
        int selStart = WeightBox.SelectionStart;
        int selEnd = WeightBox.SelectionEnd;

        int start = Math.Min(selStart, selEnd);
        int end = Math.Max(selStart, selEnd);
        int selectionLength = end - start;

        if (string.IsNullOrEmpty(currentText)) return;

        if (selectionLength > 0)
        {
            // Удаляем выделенный фрагмент
            WeightBox.Text = currentText.Remove(start, selectionLength);
            WeightBox.SelectionStart = start;
            WeightBox.SelectionEnd = start;
        }
        else if (start > 0)
        {
            // Удаляем один символ слева от курсора
            WeightBox.Text = currentText.Remove(start - 1, 1);
            WeightBox.SelectionStart = start - 1;
            WeightBox.SelectionEnd = start - 1;
        }

        if (string.IsNullOrEmpty(WeightBox.Text))
        {
            WeightBox.Text = "0";
            WeightBox.SelectAll();
        }

        WeightBox.Focus();
    }

    #endregion

    /// <summary>
    /// Обработчик для кнопок пресетов (0,1 кг, 0,5 кг, 1 кг и т.д.)
    /// Назначьте Click="OnQuickWeight_Click" для пресетов
    /// </summary>
    private void OnQuickWeight_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;

        var rawContent = (btn.Tag ?? btn.Content)?.ToString()?.Trim() ?? "";
        if (rawContent.Length == 0) return;

        WeightBox.Text = rawContent;
        WeightBox.Focus();
        WeightBox.SelectAll();
    }

    #region Режим "По сумме" — обратный расчёт веса из суммы

    /// <summary>2026-12-20 (ТЗ «Мясной отдел», М2): строка кнопок суммы (по умолчанию 100 / 300 / 500 / 1000 / 2000 сом) под переключателем «По сумме» — вместо быстрых весов, которые в этом режиме скрыты.
    /// Только при включённом модуле «Мясной отдел» (<see cref="MeatCounterSettings.ActiveAmountPresets"/> пуст — окно как раньше). Нажатие просто подставляет сумму в поле, дальше всё как при наборе цифрами
    /// (расчёт «≈ N кг · в чеке: …» и точная сумма чека по решению 26.11 не меняются).</summary>
    private void BuildAmountPresets()
    {
        if (_pricePerKg <= 0)
            return;
        var presets = MeatCounterSettings.ActiveAmountPresets;
        if (presets.Count == 0)
            return;
        var row = new Grid { Height = 52, IsVisible = false }; // 2026-12-20: 52 минус поля 2+2 = кнопка 48 px (сенсорная цель)
        var som = Tr.T("сом", "сом", "som", "som", "so'm");
        for (var i = 0; i < presets.Count; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var text = MoneyText.Weight(presets[i], "0.##");
            var button = new Button { Content = text, Tag = text, Margin = new Avalonia.Thickness(2) };
            button.Classes.Add("NumBtn");
            button.Bind(Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, button.GetResourceObservable("NurFontSubtitle")); // 2026-12-24 (аудит №12): как быстрые веса
            Avalonia.Automation.AutomationProperties.SetName(button, text + " " + som);
            button.Click += OnQuickWeight_Click; // тот же обработчик: подставить значение в поле
            Grid.SetColumn(button, i);
            row.Children.Add(button);
        }
        var at = KeypadColumn.Children.IndexOf(QuickWeightRow);
        KeypadColumn.Children.Insert(at < 0 ? 0 : at + 1, row);
        _amountPresetRow = row;
    }

    private void ByWeightTab_Click(object? sender, RoutedEventArgs e) => SetAmountMode(false);

    private void ByAmountTab_Click(object? sender, RoutedEventArgs e) => SetAmountMode(true);

    private void SetAmountMode(bool amountMode)
    {
        if (_isAmountMode == amountMode)
            return;

        _isAmountMode = amountMode;
        ByWeightTab.Classes.Set("Active", !amountMode);
        ByAmountTab.Classes.Set("Active", amountMode);
        WeightLabel.Text = amountMode
            ? Tr.T("Сумма, сом", "Суммасы, сом", "Amount, som", "Tutar, som", "Summa, so'm")
            : Tr.T("Вес, кг", "Салмагы, кг", "Weight, kg", "Ağırlık, kg", "Og'irlik, kg");
        QuickWeightRow.IsVisible = !amountMode;
        if (_amountPresetRow != null)
            _amountPresetRow.IsVisible = amountMode;
        FromScaleButton.IsVisible = !amountMode && HasLiveScaleConnection(_scale);

        // Поле переиспользуется под другую величину — начинаем заново, чтобы старое значение
        // веса не читалось как сумма (или наоборот).
        _suppressPreviewUpdate = true;
        WeightBox.Text = "0,00";
        _suppressPreviewUpdate = false;

        WeightBox.Focus();
        WeightBox.SelectAll();
        UpdateComputedPreview();
    }

    private void WeightBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        // 2026-10-22 (модалки, пакет 1): кассир исправляет значение — ошибка под полем снимается.
        WeightErrorText.IsVisible = false;
        if (!_suppressPreviewUpdate)
            UpdateComputedPreview();
    }

    /// <summary>В режиме "По сумме" показывает, сколько кг нужно отвесить за введённую сумму
    /// (клиент хочет "сахара на 100 сом" — кассир вводит 100, видит "≈ 0.833 кг" и взвешивает
    /// столько). Считается по той же цене за кг, что показана в шапке диалога.</summary>
    private void UpdateComputedPreview()
    {
        // 2026-10-21 (пакет 6, п. 18): и в режиме «По весу» — сумма строки до «В чек» («= 21,00 сом»), раньше её
        // было видно только в чеке.
        if (_pricePerKg <= 0)
        {
            ComputedPreviewText.IsVisible = false;
            return;
        }

        var raw = (WeightBox.Text ?? "").Trim().Replace(',', '.');
        if (!double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            ComputedPreviewText.IsVisible = false;
            return;
        }

        if (!_isAmountMode)
        {
            ComputedPreviewText.Text = Tr.T("Сумма: ", "Сумма: ", "Amount: ", "Tutar: ", "Summa: ")
                + MoneyText.Som(Math.Round(amount * _pricePerKg, 2, MidpointRounding.AwayFromZero));
            ComputedPreviewText.IsVisible = true;
            return;
        }

        // 2026-11-26 (владелец, фото клиента 24.11: «ввожу 1000, в чеке 999,90»): вес до грамма и сумма в чеке — всегда. Сервер принимает точную сумму строки (line_total) — в чеке ровно введённая сумма;
        // нет признака сервера — честно «в чеке: 999,90» (вес × цена, вниз до шага весов).
        if (WeighedAmount.Plan((decimal)amount, (decimal)_pricePerKg) is not { } plan)
        {
            ComputedPreviewText.IsVisible = false;
            return;
        }

        ComputedPreviewText.Text = "≈ " + MoneyText.Weight((double)plan.Kg) + " " +
            Tr.T("кг", "кг", "kg", "kg", "kg")
            + " · " + Tr.T("в чеке: ", "чекте: ", "on the receipt: ", "fişte: ", "chekda: ") + MoneyText.Som((double)plan.LineTotal);
        ComputedPreviewText.IsVisible = true;
    }

    #endregion

    #region Логика работы с весами и закрытием

    private static bool HasLiveScaleConnection(IWeightScaleService? scale)
    {
        if (!HardwareModeHelper.UsePhysicalScale())
            return false;
        if (scale is VirtualWeightScaleService)
            return false;
        return scale is ComWeightScaleService { IsAvailable: true };
    }

    private string FormatLiveScaleText()
    {
        if (!_scaleLive)
            return "—";
        return _scale?.LastWeight is double w
            ? MoneyText.Weight(w, "0.00") + Tr.T(" кг", " кг", " kg", " kg", " kg")
            : Tr.T("0,00 кг", "0,00 кг", "0,00 kg", "0,00 kg", "0,00 kg");
    }

    private void FromScale_Click(object? sender, RoutedEventArgs e)
    {
        if (_scale == null || !_scaleLive)
        {
            ShowWeightError(Tr.T("Весы не подключены — укажите вес вручную.", "Тараза туташтырылган эмес — салмакты кол менен киргизиңиз.", "The scale is not connected — enter the weight manually.", "Tartı bağlı değil — ağırlığı elle girin.", "Tarozi ulanmagan — og'irlikni qo'lda kiriting."));
            return;
        }

        if (_scale.LastWeight is not double w || w <= 0)
        {
            ShowWeightError(Tr.T("Нет веса с весов.", "Таразадан салмак келген жок.", "No weight reading from the scale.", "Tartıdan ağırlık alınamadı.", "Tarozidan og'irlik kelmadi."));
            return;
        }

        // Без TrimEnd — см. выше: ровно 10 кг по кнопке «С весов» давали 1.
        WeightBox.Text = MoneyText.Weight(w);
        WeightBox.SelectAll();
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => TryCloseOk();

    private void WeightBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryCloseOk();
        }
    }

    private void TryCloseOk()
    {
        var raw = (WeightBox.Text ?? "").Trim().Replace(',', '.');
        if (raw.Length == 0)
        {
            var emptyMessage = _isAmountMode
                ? Tr.T("Введите сумму.", "Сумманы киргизиңиз.", "Enter the amount.", "Tutarı girin.", "Summani kiriting.")
                : Tr.T("Введите вес.", "Салмакты киргизиңиз.", "Enter the weight.", "Ağırlığı girin.", "Og'irlikni kiriting.");
            ShowWeightError(emptyMessage);
            return;
        }

        if (!decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var enteredValue) || enteredValue <= 0)
        {
            var invalidMessage = _isAmountMode
                ? Tr.T("Сумма должна быть положительным числом.", "Сумма оң сан болушу керек.", "Amount must be a positive number.", "Tutar pozitif bir sayı olmalıdır.", "Summa musbat son bo'lishi kerak.")
                : Tr.T("Вес должен быть положительным числом.", "Салмак оң сан болушу керек.", "Weight must be a positive number.", "Ağırlık pozitif bir sayı olmalıdır.", "Og'irlik musbat son bo'lishi kerak.");
            ShowWeightError(invalidMessage);
            return;
        }

        // 2026-09-26, стресс-тест: пока это окно открыто, сканер следующего товара печатает
        // штрихкод прямо в поле веса — «2990000000026» кг + Enter. Касса предлагала
        // «Подтвердить и добавить» такой вес сверх остатка. Столько не весит ни один товар.
        if (enteredValue >= (_isAmountMode ? 10_000_000m : 10_000m))
        {
            WeightBox.Text = "";
            ShowWeightError(
                Tr.T("Слишком большое число — похоже, в поле попал штрихкод. Введите вес заново.",
                    "Өтө чоң сан — талаага штрихкод түшүп калган окшойт. Салмакты кайра киргизиңиз.",
                    "The number is too large — looks like a barcode got into the field. Enter the weight again.",
                    "Sayı çok büyük — alana barkod girilmiş gibi görünüyor. Ağırlığı yeniden girin.",
                    "Son juda katta — maydonga shtrix-kod tushib qolganga o'xshaydi. Og'irlikni qayta kiriting."));
            return;
        }

        // 2026-09-14: в режиме "По сумме" кассир ввёл деньги, а не кг — переводим в вес по той
        // же цене за кг, что показана в шапке диалога, и дальше всё как в обычном режиме
        // (в чек всегда идёт вес, не сумма).
        var kg = _isAmountMode && _pricePerKg > 0 ? enteredValue / (decimal)_pricePerKg : enteredValue;
        if (_isAmountMode && kg <= 0)
        {
            ShowWeightError(
                Tr.T("Не удалось посчитать вес — не задана цена товара.", "Салмакты эсептөө мүмкүн болбоду — товардын баасы көрсөтүлгөн эмес.", "Couldn't calculate the weight — the product price isn't set.", "Ağırlık hesaplanamadı — ürün fiyatı belirtilmemiş.", "Og'irlikni hisoblab bo'lmadi — mahsulot narxi ko'rsatilmagan."));
            return;
        }

        // 2026-11-05 (аудит №3, С2-31): вес меньше 1 г (0,001 кг) после округления до 3 знаков = 0 — окно закрывалось с нулевым весом. Не закрываем, просим ввести больше.
        if (Math.Round(kg, 3, MidpointRounding.AwayFromZero) <= 0m)
        {
            ShowWeightError(_isAmountMode
                ? Tr.T("Сумма слишком маленькая — вес выходит меньше 1 грамма. Введите сумму побольше.", "Сумма өтө кичине — салмак 1 граммдан аз чыгат. Чоңураак сумма киргизиңиз.", "The amount is too small — the weight would be under 1 gram. Enter a larger amount.", "Tutar çok küçük — ağırlık 1 gramdan az çıkar. Daha büyük bir tutar girin.", "Summa juda kichik — og'irlik 1 grammdan kam chiqadi. Kattaroq summa kiriting.")
                : Tr.T("Вес слишком маленький — меньше 1 грамма. Введите вес побольше.", "Салмак өтө кичине — 1 граммдан аз. Чоңураак салмак киргизиңиз.", "The weight is too small — under 1 gram. Enter a larger weight.", "Ağırlık çok küçük — 1 gramdan az. Daha büyük bir ağırlık girin.", "Og'irlik juda kichik — 1 grammdan kam. Kattaroq og'irlik kiriting."));
            return;
        }

        AmountTotal = null;
        if (_isAmountMode && _pricePerKg > 0 && WeighedAmount.Plan(enteredValue, (decimal)_pricePerKg) is { } plan)
        {
            kg = plan.Kg;
            if (plan.ExactLine)
                AmountTotal = plan.LineTotal;
        }

        QuantityNormalized = JsonNumericReader.FormatWeightForApi((double)kg) ?? "0";
        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>2026-10-22 (модалки, пакет 1): ошибка ввода веса/суммы — красной строкой под полем, фокус в поле
    /// (раньше — всплывающее окно поверх модалки). Скрывается, как только кассир меняет значение.</summary>
    private void ShowWeightError(string message)
    {
        WeightErrorText.Text = message;
        WeightErrorText.IsVisible = true;
        WeightBox.Focus();
        WeightBox.SelectAll();
    }

    #endregion
}
