using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>Выбор способа продажи товара с упаковкой: целая пачка (обычная цена) или
/// поштучно (цена и остаток пересчитываются от package.quantity_in_package/piece_unit_price).
/// Двухшаговый мастер, как в веб-версии: сначала способ продажи, затем количество с живым
/// расчётом суммы.</summary>
public partial class PackageChoiceDialog : Window
{
    private readonly ProductPackageOption? _pieceOption;
    private readonly double _stockQuantity;
    private readonly double _wholePackPrice;
    // 2026-10-27: голосовое управление кассой убрано (есть ИИ-ассистент) — голосовые ответы диалога и подсказка удалены.

    /// <summary>True — выбран режим "Поштучно"; Quantity в этом случае — число штук (не пачек).</summary>
    public bool IsPieceMode { get; private set; }

    /// <summary>Введённое количество: пачки (обычный режим) или штуки (поштучный режим).</summary>
    public double Quantity { get; private set; }

    public PackageChoiceDialog() : this("", "", 0, null) { }

    // 2026-12-22 (аудит, удобство): окно помнит последний выбор для этой упаковки (до перезапуска кассы) — кассир, который продаёт сигареты поштучно, не переключает каждый раз.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> LastPieceMode = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-12-22 (аудит, локализация): единица в режиме окна после числа — «шт» или «уп.» (одно слово упаковки на всю кассу, как в остатке «5 уп. + 3 шт»).</summary>
    private string UnitFor(double n) => IsPieceMode ? PackStockText.PiecesWordFor(n) : PackStockText.PacksWordFor(n);

    /// <summary>2026-12-22: предел в режиме упаковок — «5 уп. + 3 шт», как в шапке «Остаток», а не «5,75 пачек».</summary>
    private string LimitText(double limit) =>
        !IsPieceMode && PackStockText.Applies(_pieceOption) ? PackStockText.Format(limit, _pieceOption!.QuantityInPackage) : $"{FormatQty(limit)} {UnitFor(limit)}";

    public PackageChoiceDialog(
        string productTitle,
        string wholePackPriceLine,
        double stockQuantity,
        ProductPackageOption? pieceOption)
    {
        InitializeComponent();
        this.ClampToScreenHeight();
        _pieceOption = pieceOption;
        _stockQuantity = stockQuantity;
        _wholePackPrice = ParsePriceLine(wholePackPriceLine);

        Title = Tr.T("Как добавить в корзину?", "Себетке кантип кошуу керек?", "How should it be added to the cart?", "Sepete nasıl eklenir?", "Savatga qanday qo'shilsin?");
        // 2026-10-17, этап 3: товар и остаток — в шапке общей оболочки модалки (Shell.Title / Shell.Subtitle).
        Shell.Title = productTitle;
        // Раньше здесь был обобщённый вопрос "Как добавить в корзину?" — при наличии
        // поштучной опции (единственный случай, когда это окно вообще открывается, см.
        // MainWindow.Dialogs.cs AddProductFromCatalogAsync) кассир должен сразу видеть тот же
        // вопрос, который заодно и озвучивается .
        QuestionText.Text = pieceOption != null
            ? Tr.T("Поштучно или целая упаковка?", "Даанадан же бүтүн таңгак менен?", "By the piece or a whole pack?", "Adet mi, tam paket mi?", "Donalabmi yoki butun qadoqmi?") // 2026-12-22: одно слово упаковки (уп./таңгак/qadoq)
            : Tr.T("Как добавить в корзину?", "Себетке кантип кошуу керек?", "How should it be added to the cart?", "Sepete nasıl eklenir?", "Savatga qanday qo'shilsin?");

        WholePackTitle.Text = Tr.T("Целая упаковка", "Бүтүн таңгак", "Whole pack", "Tam paket", "Butun qadoq");
        WholePackSubtitle.Text = string.IsNullOrWhiteSpace(wholePackPriceLine)
            ? ""
            // 2026-10-20, живая проверка: «20.00 сом за пачку» — сумма тем же видом, что в чеке («20,00 сом»).
            : $"{MoneyText.SomFromText(wholePackPriceLine)} {Tr.T("за упаковку", "таңгагы үчүн", "per pack", "paket başına", "qadoq uchun")}";

        if (pieceOption != null)
        {
            PieceTitle.Text = Tr.T("Поштучно", "Даанадан", "By the piece", "Adet olarak", "Donalab");
            // 2026-10-20 (живой аудит кассы, К18): «15,00 сом за шт» (MoneyText), как «20,00 сом за пачку» выше.
            PieceSubtitle.Text = Tr.T(
                $"{MoneyText.Som(pieceOption.PieceUnitPrice)} за шт " +
                $"({FormatQty(pieceOption.QuantityInPackage)} шт в упаковке)",
                $"{MoneyText.Som(pieceOption.PieceUnitPrice)} даанасы " +
                $"(таңгакта {FormatQty(pieceOption.QuantityInPackage)} даана)", $"{MoneyText.Som(pieceOption.PieceUnitPrice)} per pc ({FormatQty(pieceOption.QuantityInPackage)} pcs per pack)", $"{MoneyText.Som(pieceOption.PieceUnitPrice)}/adet (pakette {FormatQty(pieceOption.QuantityInPackage)} adet)", $"Donasi {MoneyText.Som(pieceOption.PieceUnitPrice)} (qadoqda {FormatQty(pieceOption.QuantityInPackage)} dona)");
            if (pieceOption.Id is { Length: > 0 } rememberId && LastPieceMode.TryGetValue(rememberId, out var lastPiece) && lastPiece)
                PieceOption.IsChecked = true; // 2026-12-22: последний выбор для этой упаковки
        }
        else
        {
            PieceOption.IsVisible = false;
        }

        CancelButton.Content = Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish");
        NextButton.Content = Tr.T("Далее", "Кийинки", "Next", "İleri", "Keyingi");
        BackButton.Content = Tr.T("Назад", "Артка", "Back", "Geri", "Orqaga");
        OkButton.Content = Tr.T("Добавить", "Кошуу", "Add", "Ekle", "Qo'shish");

        UpdateStockText();

        Opened += (_, _) => (PieceOption.IsChecked == true ? PieceOption : WholePackOption).Focus();

        // 2026-10-22 (модалки, пакет 1): окно открывается сканом — Enter сканера (серия быстрых клавиш) не нажимает «Далее»
        // и не добавляет количество (раньше Enter конца кода сразу проводил выбор). Подключено раньше обработчика окна.

        // Tunnel, а не обычный (Bubble) KeyDown: Tab-навигация может увести фокус на
        // "Кийинки"/радиокнопку, и её собственная обработка Enter/Space иначе перехватывала
        // бы событие раньше, чем оно дойдёт до окна. Tunnel гарантированно срабатывает
        // первым, независимо от того, что именно сейчас в фокусе.
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
        // 2026-10-22 (модалки, пакет 1): охранник скана подключён ПОСЛЕ обработчика окна: у Tunnel-маршрута Avalonia обработчики одного окна идут в обратном порядке, и охранник должен сработать раньше OnDialogKeyDown.
        ScannerEnterGuard.Attach(this, () => ShowQuantityError(Tr.T(
            "Скан штрихкода не принят. Выберите вариант и нажмите «Далее» или Enter.",
            "Штрихкод кабыл алынган жок. Вариантты тандап, «Кийинки» же Enter басыңыз.",
            "The barcode scan was ignored. Choose an option and press Next or Enter.",
            "Barkod okutması kabul edilmedi. Bir seçenek seçip «İleri» veya Enter'a basın.",
            "Shtrix-kod qabul qilinmadi. Variantni tanlang va «Keyingi» yoki Enter tugmasini bosing.")));
    }

    private void Option_Checked(object? sender, RoutedEventArgs e)
    {
        // Конструктор ещё не отработал при первом Checked обычной радиокнопки — поля могут быть не готовы.
        if (Shell == null)
            return;

        // Читать PieceOption.IsChecked здесь ненадёжно: когда WholePackOption только что стал
        // Checked (группа переключилась), соседний PieceOption.IsChecked ещё не успевает
        // обновиться до false в момент этого события — берём режим прямо из sender.
        SetStockText(_pieceOption != null && ReferenceEquals(sender, PieceOption));
    }

    /// <summary>В режиме "Поштучно" остаток пересчитывается в штуки (пачки × шт. в пачке) —
    /// иначе кассир видит "12 шт" и не понимает, что это 12 пачек, а не 12 отдельных штук.</summary>
    private void UpdateStockText() => SetStockText(isPieceMode: false);

    private void SetStockText(bool isPieceMode)
    {
        // 2026-11-22: товар в минусе — «Остаток: Минус −3 шт» (StockLabel), а не «-3 шт».
        var qty = isPieceMode ? _stockQuantity * _pieceOption!.QuantityInPackage : _stockQuantity;
        // 2026-12-21 (баг «5.75 шт»): в режиме пачки число — в ПАЧКАХ, а не в штуках: «5 уп. + 3 шт» / «6 уп.» (только подпись, _stockQuantity не меняется).
        // _pieceOption == null в этом окне не бывает; запасной вариант — «5,75 уп.».
        if (!isPieceMode)
        {
            var packsText = StockLabel.Wrap(qty, PackStockText.Format(StockLabel.Shown(qty), _pieceOption?.QuantityInPackage ?? 0), _pieceOption); // 2026-12-22 (В-1): хвост −0,002 пачки — «0 шт»
            Shell.Subtitle = $"{Tr.T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq")}: {packsText}";
            return;
        }
        var unit = Tr.T("шт", "даана", "pcs", "adet", "dona");
        // 2026-12-22 (В-1): хвост округления сервера меньше полштуки (−0,012 шт) — «0 шт», без «Минус»
        if (Math.Abs(qty) < 0.5)
            qty = 0;
        Shell.Subtitle = $"{Tr.T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq")}: {StockLabel.Wrap(qty, $"{FormatQty(StockLabel.Shown(qty))} {unit}")}";
    }

    private void Next_Click(object? sender, RoutedEventArgs e)
    {
        IsPieceMode = _pieceOption != null && PieceOption.IsChecked == true;
        if (_pieceOption?.Id is { Length: > 0 } rememberId)
            LastPieceMode[rememberId] = IsPieceMode; // 2026-12-22: запомнить выбор

        QuantityLabel.Text = IsPieceMode
            ? Tr.T("Сколько шт добавить?", "Канча даана кошуу керек?", "How many pieces to add?", "Kaç adet eklensin?", "Nechta dona qo'shilsin?")
            : Tr.T("Сколько упаковок добавить?", "Канча таңгак кошуу керек?", "How many packs to add?", "Kaç paket eklensin?", "Nechta qadoq qo'shilsin?");
        QuantityUnitText.Text = IsPieceMode ? PackStockText.PiecesWord : PackStockText.PacksWord; // 2026-12-22: «уп.» как в остатке

        QuantityBox.Text = "1";
        UpdatePriceCalc();

        Step1Panel.IsVisible = false;
        Step2Panel.IsVisible = true;
        QuantityBox.Focus();
        QuantityBox.SelectAll();
    }

    private void Back_Click(object? sender, RoutedEventArgs e)
    {
        Step2Panel.IsVisible = false;
        Step1Panel.IsVisible = true;
    }

    private void QuantityBox_TextChanged(object? sender, Avalonia.Controls.TextChangedEventArgs e)
    {
        QuantityErrorText.IsVisible = false; // 2026-10-22 (модалки, пакет 1)
        UpdatePriceCalc();
    }

    // 2026-12-22 (приёмка Fable Н-16): тот же допуск полштуки, что NegativeStockPolicy.HasStock (хвост округления сервера: пачка 6, осталась последняя штука = 0,165 уп.),
    // иначе «Доступно до 0,99 шт» и лишний вопрос «пополнить склад». Только при выключенной продаже в минус; при включённой — как было.
    private double ToleranceForMode =>
        NegativeStockPolicy.Enabled ? 1e-6
        : NegativeStockPolicy.Tolerance(_pieceOption) * (IsPieceMode ? _pieceOption!.QuantityInPackage : 1);

    /// <summary>Остаток в единицах режима (штуки или пачки) без допуска.</summary>
    private double StockForMode =>
        IsPieceMode ? _stockQuantity * _pieceOption!.QuantityInPackage : _stockQuantity;

    /// <summary>Показываемый предел: хвост меньше допуска — до целого (0,99 шт → 1 шт).</summary>
    private double MaxAllowedQuantity => NegativeStockPolicy.Enabled
        ? StockForMode
        : NegativeStockPolicy.LimitWithTolerance(StockForMode, ToleranceForMode);

    private double UnitPriceForMode =>
        IsPieceMode ? _pieceOption!.PieceUnitPrice : _wholePackPrice;

    private void UpdatePriceCalc()
    {
        var qty = ParseQuantity();
        var unitPrice = UnitPriceForMode;
        var total = (qty ?? 0) * unitPrice;

        PriceCalcText.Text = Tr.T(
            $"Цена: {MoneyText.Weight(unitPrice, "0.00")} сом × {MoneyText.Weight(qty ?? 0)} = {MoneyText.Weight(total, "0.00")} сом",
            $"Баасы: {MoneyText.Weight(unitPrice, "0.00")} сом × {MoneyText.Weight(qty ?? 0)} = {MoneyText.Weight(total, "0.00")} сом", $"Price: {MoneyText.Weight(unitPrice, "0.00")} som × {MoneyText.Weight(qty ?? 0)} = {MoneyText.Weight(total, "0.00")} som", $"Fiyat: {MoneyText.Weight(unitPrice, "0.00")} som × {MoneyText.Weight(qty ?? 0)} = {MoneyText.Weight(total, "0.00")} som", $"Narxi: {MoneyText.Weight(unitPrice, "0.00")} so'm × {MoneyText.Weight(qty ?? 0)} = {MoneyText.Weight(total, "0.00")} so'm");

        // 2026-12-22 (аудит, локализация): «Доступно до 1 уп.» / «до 5 уп. + 3 шт» вместо «до 1 пачек» / «5,75 пачек»
        var limit = LimitText(MaxAllowedQuantity);
        AvailableText.Text = Tr.T(
            $"Доступно до {limit}",
            $"Эң көп: {limit}", $"Up to {limit} available", $"En fazla {limit} eklenebilir", $"Ko'pi bilan: {limit}");
    }

    private double? ParseQuantity()
    {
        var raw = (QuantityBox.Text ?? "").Trim().Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var qty) && qty > 0
            ? qty
            : null;
    }

    private static double ParsePriceLine(string priceLine)
    {
        var digits = new string(priceLine.Where(c => char.IsDigit(c) || c is '.' or ',').ToArray()).Replace(',', '.');
        return double.TryParse(digits, NumberStyles.Any, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    // 2026-11-13 (Д-5): общий формат количества (запятая) вместо местной копии с точкой.
    private static string FormatQty(double value) => MoneyText.Qty(value);

    private void QuantityBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryCloseOk();
        }
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => TryCloseOk();

    private void TryCloseOk()
    {
        var qty = ParseQuantity();
        if (qty is not { } value)
        {
            // 2026-10-22 (модалки, пакет 1): под полем, а не всплывающим окном.
            ShowQuantityError(Tr.T("Укажите количество.", "Санды көрсөтүңүз.", "Enter the quantity.", "Miktarı belirtin.", "Miqdorni ko'rsating."));
            return;
        }

        // 2026-12-23 (аудит №4 кассы, п. 5, Б-5): поштучно — только целые штуки. Штучная строка уходит на сервер целым числом: «2,5 шт» по 15 сом на экране давали 37,50,
        // а в чек шло 2 шт (30,00); без связи чек досылался без сверки итога — расхождение 7,50.
        if (IsPieceMode && !QuantityRules.IsWholeCount(value))
        {
            ShowQuantityError(Tr.T("Поштучно — только целое число штук (например, 2 или 3).", "Даанадан — даананын бүтүн саны гана (мисалы, 2 же 3).",
                "By the piece — whole pieces only (for example, 2 or 3).", "Adet olarak — yalnızca tam sayı (örneğin 2 veya 3).", "Donalab — faqat butun son (masalan, 2 yoki 3)."));
            return;
        }

        var maxAllowed = MaxAllowedQuantity;
        if (value > StockForMode + ToleranceForMode && !NegativeStockPolicy.Enabled) // 2026-12-22 (Н-16): допуск полштуки, как при добавлении (HasStock) // 2026-11-21: продажа без остатка разрешена настройкой — вопрос про склад не задаём
        {
            var limit = LimitText(maxAllowed); // 2026-12-22: «5 уп. + 3 шт» / «1 уп.» вместо «1 пачек»

            // Раньше здесь был тупик: сообщение с одной кнопкой «Закрыть» и return. Из-за
            // этого кассир НИКОГДА не видел предложения пополнить склад, хотя оно есть и
            // работает — вызывающий код (MainWindow.Dialogs.cs) сам проверяет остаток и, если
            // его не хватает, показывает «Подтвердить и добавить» с последующим актом
            // пополнения (TryReplenishStockForOverrideAsync). Просто до той ветки дело не
            // доходило: этот диалог не пропускал количество дальше.
            // Теперь спрашиваем — и при согласии отдаём количество наверх, где пополнение и
            // предлагается. Кассир по-прежнему предупреждён, но больше не заперт.
            var answer = PosMessageBox.Show(
                this,
                Tr.T(
                    $"На складе только {limit}. Можно добавить в чек больше и пополнить склад.",
                    $"Кампада болгону {limit}. Чекке көбүрөөк кошуп, кампаны толуктаса болот.",
                    $"Only {limit} in stock. You can add more to the receipt and restock.",
                    $"Depoda yalnızca {limit} var. Fişe daha fazla ekleyip stoğu tamamlayabilirsiniz.",
                    $"Omborda faqat {limit} bor. Chekka ko'proq qo'shib, omborni to'ldirish mumkin."),
                Tr.T("Недостаточно остатка", "Калдык жетишсиз", "Not enough stock", "Stok yetersiz", "Qoldiq yetarli emas"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning,
                // 2026-10-22 (модалки, пакет 1): глагол вместо «Продолжить?» / «Да»; ответ и дальнейшая логика прежние.
                confirmText: Tr.T("Добавить и пополнить склад", "Кошуп, кампаны толуктоо", "Add and restock", "Ekle ve stoğu tamamla", "Qo'shish va omborni to'ldirish"));

            if (answer != MessageBoxResult.Yes)
                return;
        }

        Quantity = value;
        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>2026-10-22 (модалки, пакет 1): ошибка — красной строкой под полем количества (на шаге 1 — под вариантами);
    /// на шаге 2 фокус в поле, значение выделено. Снимается, когда кассир меняет количество.</summary>
    private void ShowQuantityError(string message)
    {
        QuantityErrorText.Text = message;
        QuantityErrorText.IsVisible = true;
        if (Step2Panel.IsVisible)
        {
            QuantityBox.Focus();
            QuantityBox.SelectAll();
        }
    }

    /// <summary>На шаге выбора способа продажи стрелки переключают между "Целая пачка" и
    /// "Поштучно" — сами RadioButton в обычном StackPanel такой навигации не поддерживают.
    /// Вверх/Вниз — по раскладке, Влево/Вправо (2026-09-27) — так же, как в окне оплаты, где
    /// ими выбирают способ оплаты: кассиру не нужно помнить, в каком окне какие стрелки. Enter на этом шаге —
    /// то же самое, что клик по "Кийинки", и срабатывает независимо от того, что именно
    /// сейчас в фокусе (Tab мог увести фокус на что угодно внутри диалога).</summary>
    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (!Step1Panel.IsVisible)
            return;

        if (PieceOption.IsVisible && (e.Key is Key.Up or Key.Down or Key.Left or Key.Right))
        {
            e.Handled = true;
            var target = WholePackOption.IsChecked == true ? PieceOption : WholePackOption;
            target.IsChecked = true;
            target.Focus();
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Next_Click(this, e);
        }
    }
}
