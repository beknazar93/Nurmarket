using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// Списание товара прямо из кассы: «⋮ Ещё» → «Списание» (2026-09-27, просьба владельца).
/// Само списание — то же, что во вкладке «Списание» склада (WarehouseViewModel.RunWriteOffAsync):
/// остаток перечитывается с сервера, проводится акт, запись идёт в журнал списаний и в отчёт
/// смены. Здесь только выбор товара (из текущего чека, поиском или сканером), количество и причина.
/// </summary>
public partial class WriteOffDialog : Window
{
    private readonly WarehouseViewModel _vm;
    private readonly List<RadioButton> _reasonButtons = new();
    private CatalogProductTileVm? _selected;
    private bool _busy;
    private bool _productLocked; // 2026-11-03 (аудит №3, Т3-01): удаление «как в 1С» — товар жёстко привязан, сменить его в окне нельзя

    /// <summary>Что списали — для строки под корзиной после закрытия.</summary>
    public string? ResultMessage { get; private set; }

    /// <summary>2026-11-03 (аудит №3, Т3-02): акт списания отправлен, но сервер за 8 с не ответил — итог придёт фоном. Удаление товара в этом случае не продолжается.</summary>
    public bool Pending { get; private set; }

    public WriteOffDialog() : this(Array.Empty<CatalogProductTileVm>()) { }

    /// <param name="presetQty">2026-11-03: удаление товара «как в 1С» — окно открывается с уже подставленным остатком и причиной «Другое».</param>
    public WriteOffDialog(IReadOnlyList<CatalogProductTileVm> cartProducts, double? presetQty = null)
    {
        InitializeComponent();
        _vm = new WarehouseViewModel(App.GetRequiredService<IInventoryApiService>(), new DialogPrompts(this));
        DataContext = _vm;

        Title = Tr.T("Списание товара", "Товарды эсептен чыгаруу", "Write off a product", "Ürün düşümü", "Mahsulotni hisobdan chiqarish");
        // 2026-10-17, этап 3: заголовок и пояснение — в шапке общей оболочки модалки (ModalShell).
        Shell.Title = Title;
        Shell.Subtitle = Tr.T(
            "Отсканируйте товар, найдите его по названию или выберите из текущего чека. Остаток уменьшится на складе сразу.",
            "Товарды сканерлеңиз, аталышы боюнча табыңыз же учурдагы чектен тандаңыз. Калдык кампада дароо азаят.",
            "Scan the product, find it by name, or pick it from the current receipt. Stock is reduced right away.",
            "Ürünü okutun, adıyla bulun veya mevcut fişten seçin. Stok hemen düşer.",
            "Mahsulotni skanerlang, nomi bo'yicha toping yoki joriy chekdan tanlang. Ombordagi qoldiq darhol kamayadi.");
        CartLabel.Text = Tr.T("Из текущего чека", "Учурдагы чектен", "From the current receipt", "Mevcut fişten", "Joriy chekdan");
        SearchBox.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(SearchBox, size: 36); // 2026-12-13: камера — в поле скана (код + Enter)
        SearchBox.Watermark = Tr.T("Штрихкод или название товара…", "Штрихкод же товардын аталышы…", "Barcode or product name…",
            "Barkod veya ürün adı…", "Shtrix-kod yoki mahsulot nomi…");
        SelectedLabel.Text = Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot");
        QtyLabel.Text = Tr.T("Сколько списать", "Канча эсептен чыгаруу керек", "Quantity to write off", "Düşülecek miktar", "Qancha hisobdan chiqarish");
        ReasonLabel.Text = Tr.T("Причина", "Себеби", "Reason", "Neden", "Sabab");
        CancelButton.Content = Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish");
        WriteOffButton.Content = Tr.T("Списать", "Эсептен чыгаруу", "Write off", "Düş", "Hisobdan chiqarish");

        foreach (var product in cartProducts.Where(p => !string.IsNullOrEmpty(p.Id)).GroupBy(p => p.Id).Select(g => g.First()))
        {
            var chip = new Button { Classes = { "modal-chip" }, Content = product.Title, Tag = product, Margin = new Avalonia.Thickness(0, 0, 8, 8) };
            chip.Click += (_, _) => Select(product);
            CartItemsPanel.Children.Add(chip);
        }
        CartPanel.IsVisible = CartItemsPanel.Children.Count > 0;

        foreach (var reason in WarehouseViewModel.WriteOffReasons)
        {
            // 2026-10-17, этап 3: причины — сегментами модалки (44 px, выбранная залита), PosDialogStyles.axaml.
            var radio = new RadioButton { Classes = { "modal-seg" }, GroupName = "writeoff-reason", Content = reason, Margin = new Avalonia.Thickness(0, 0, 8, 8) };
            _reasonButtons.Add(radio);
            ReasonsPanel.Children.Add(radio);
        }
        _reasonButtons[0].IsChecked = true;

        // Один товар в чеке — почти наверняка его и списывают.
        if (CartItemsPanel.Children.Count == 1)
            Select(cartProducts.First(p => !string.IsNullOrEmpty(p.Id)));
        else
            ShowSelection();

        if (presetQty is > 0 && _selected != null)
        {
            SetQty(presetQty.Value);
            _reasonButtons[^1].IsChecked = true; // «Другое»
            // 2026-11-03 (аудит №3, Т3-01, Т3-09): при удалении товара поиск, чипы чека и подсказки скрыты — списать можно только удаляемый товар
            // (раньше кассир мог выбрать другой товар, списать его, а удаляемый уходил вместе с остатком). Количество менять можно: тогда удаление прервётся.
            _productLocked = true;
            UpdateSelectionButtons(); // 2026-11-27: «✕» при удалении товара скрыта
            CartPanel.IsVisible = false;
            SearchBox.IsVisible = false;
            ResultsList.IsVisible = false;
            Shell.Subtitle = Tr.T(
                "Остаток списывается перед удалением товара. Чтобы товар удалился, спишите весь остаток.",
                "Калдык товарды өчүрүүдөн мурун эсептен чыгарылат. Товар өчүрүлүшү үчүн бүт калдыкты эсептен чыгарыңыз.",
                "The stock is written off before the product is deleted. Write off all of it to delete the product.",
                "Stok, ürün silinmeden önce düşülür. Ürünün silinmesi için tüm stoku düşün.",
                "Qoldiq mahsulot o'chirilishidan oldin hisobdan chiqariladi. Mahsulot o'chirilishi uchun butun qoldiqni hisobdan chiqaring.");
        }

        // 2026-11-27: «✕» у выбранного товара и Del вне полей ввода — убрать товар, выбранный по ошибке.
        var removeTip = Tr.T("Убрать товар (Del)", "Товарды алып салуу (Del)", "Remove the product (Del)", "Ürünü kaldır (Del)", "Mahsulotni olib tashlash (Del)");
        ToolTip.SetTip(ClearSelectedButton, removeTip);
        Avalonia.Automation.AutomationProperties.SetName(ClearSelectedButton, removeTip);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && !e.Handled && FocusManager?.GetFocusedElement() is not TextBox)
            {
                ClearSelection();
                e.Handled = true;
            }
        };

        QtyBox.TextChanged += (_, _) => UpdateQtyHint(); // 2026-12-21: пересчёт «уп. → шт» под полем
        Opened += (_, _) => { if (_productLocked) QtyBox.Focus(); else SearchBox.Focus(); };
    }

    /// <summary>2026-12-21 (приёмка 1.18.15, В-1): у товара «поштучно из упаковки» остаток показан «5 уп. + 3 шт», а в поле количество — в УПАКОВКАХ (так хранит сервер, на сервер уходит то же число).
    /// Раньше единицы у поля не было: «3» вместо трёх штук списывало три упаковки. Теперь у метки — «уп.», а под полем — пересчёт.</summary>
    private double? PackPerUnit => PackStockText.Applies(_selected?.PieceOption) ? _selected!.PieceOption!.QuantityInPackage : null;

    private void UpdateQtyHint()
    {
        var baseLabel = Tr.T("Сколько списать", "Канча эсептен чыгаруу керек", "Quantity to write off", "Düşülecek miktar", "Qancha hisobdan chiqarish");
        if (PackPerUnit is not { } per)
        {
            QtyLabel.Text = baseLabel;
            QtyHint.IsVisible = false;
            return;
        }

        QtyLabel.Text = $"{baseLabel}, {PackStockText.PacksWord}";
        QtyHint.Text = PackStockText.QtyInPacksHint(per, ReadQty());
        QtyHint.IsVisible = true;
    }

    /// <summary>2026-11-27: убрать выбранный товар (кнопка ✕, Del): окно снова «Не выбран», количество 1; «Списать» недоступна, пока товара нет.</summary>
    private void ClearSelection()
    {
        if (_busy || _productLocked || _selected == null)
            return;
        _selected = null;
        _vm.ClearWriteOffSelection();
        QtyBox.Text = "1";
        ShowError(null);
        ShowSelection();
        SearchBox.Focus();
    }

    private void ClearSelected_Click(object? sender, RoutedEventArgs e) => ClearSelection();

    private void Select(CatalogProductTileVm product)
    {
        if (_productLocked && _selected != null && !ReferenceEquals(_selected, product) && _selected.Id != product.Id)
            return; // 2026-11-03 (аудит №3, Т3-01): в режиме удаления другой товар выбрать нельзя
        _selected = product;
        _vm.WriteOffPickCommand.Execute(product);
        ShowError(null);
        ShowSelection();
        QtyBox.Focus();
        QtyBox.SelectAll();
    }

    private void ShowSelection()
    {
        if (_selected == null)
        {
            SelectedName.Text = Tr.T("Не выбран", "Тандалган жок", "Not selected", "Seçilmedi", "Tanlanmagan");
            SelectedStock.Text = "";
            UpdateQtyHint();
            UpdateSelectionButtons();
            return;
        }

        SelectedName.Text = _selected.Title;
        SelectedStock.Text = Tr.T($"На складе: {_selected.StockInfo}", $"Кампада: {_selected.StockInfo}", $"In stock: {_selected.StockInfo}",
            $"Stokta: {_selected.StockInfo}", $"Omborda: {_selected.StockInfo}");
        UpdateQtyHint();
        UpdateSelectionButtons();
    }

    /// <summary>2026-11-27: «Списать» и «✕» недоступны, пока товар не выбран; «✕» скрыта при удалении товара (товар закреплён).</summary>
    private void UpdateSelectionButtons()
    {
        ClearSelectedButton.IsVisible = !_productLocked;
        ClearSelectedButton.IsEnabled = _selected != null && !_busy;
        WriteOffButton.IsEnabled = _selected != null && !_busy;
    }

    private void Result_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CatalogProductTileVm product })
            Select(product);
    }

    /// <summary>Enter в поле поиска: сканер вводит штрихкод и Enter — ищем товар с этим кодом,
    /// иначе берём первый найденный по названию.</summary>
    private async void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;

        var text = (SearchBox.Text ?? "").Trim();
        if (text.Length == 0)
            return;

        // 2026-10-21: код — тем же поиском, что касса (ProductCodeLookup: доп. штрихкод, 12 ↔ 13 цифр, размер, весовая
        // этикетка, артикул; нет на этом компьютере — сервер). Раньше — только точный основной штрихкод (склад не находит
        // товар по скану). Штрихкод из цифр не подменяем первой подсказкой: там мог оказаться чужой товар.
        var code = ProductCodeLookup.Normalize(text);
        var byBarcode = ProductCodeLookup.FindLocal(code)?.Product;
        var digitsOnly = code.Length >= 6 && code.All(char.IsDigit);
        if (byBarcode is null && (digitsOnly || (WarehouseViewModel.LooksLikeCode(code) && _vm.WriteOffSearchResults.Count == 0)))
        {
            SearchBox.Text = "";
            var server = await ProductCodeLookup.FindOnServerAsync(code).ConfigureAwait(true);
            byBarcode = server.Hit?.Product;
            if (byBarcode is null && server.Unavailable)
            {
                ShowError(Tr.T(
                    "Не удалось проверить штрихкод на сервере. Проверьте связь и повторите сканирование; создание нового товара пока недоступно.",
                    "Штрихкодду серверден текшерүү мүмкүн болгон жок. Байланышты текшерип, кайра сканерлеңиз; азырынча жаңы товар түзүү жеткиликсиз.",
                    "The barcode could not be verified with the server. Check the connection and scan again; creating a new product is unavailable for now.",
                    "Barkod sunucuda doğrulanamadı. Bağlantıyı kontrol edip tekrar tarayın; şu anda yeni ürün oluşturma kullanılamıyor.",
                    "Shtrix-kodni serverda tekshirib bo'lmadi. Ulanishni tekshirib qayta skanerlang; hozircha yangi mahsulot yaratib bo'lmaydi."));
                return;
            }

            if (byBarcode is null)
            {
                ShowError(Tr.T($"Товар со штрихкодом {code} не найден — ни на этом компьютере, ни на сервере.",
                    $"{code} штрихкоддуу товар табылган жок — бул компьютерде да, серверде да жок.",
                    $"No product with barcode {code} was found — neither on this computer nor on the server.",
                    $"{code} barkodlu ürün bulunamadı — ne bu bilgisayarda ne de sunucuda.",
                    $"{code} shtrix-kodli mahsulot topilmadi — na shu kompyuterda, na serverda."));
                return;
            }
        }

        var product = byBarcode ?? _vm.WriteOffSearchResults.FirstOrDefault();
        if (product == null)
        {
            ShowError(Tr.T("Товар не найден в каталоге.", "Товар каталогдон табылган жок.", "Product not found in the catalog.",
                "Ürün katalogda bulunamadı.", "Mahsulot katalogda topilmadi."));
            return;
        }

        SearchBox.Text = "";
        Select(product);
    }

    private double ReadQty()
    {
        var raw = (QtyBox.Text ?? "").Trim().Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var qty) ? qty : 0;
    }

    // 2026-11-03 (ревью С-5): дробный остаток не на весах (метры, литры: 2,4) больше не округляется до целого — иначе списывалось 2 и оставалось 0,4.
    private void SetQty(double qty) =>
        QtyBox.Text = MoneyText.Weight(qty, _selected?.MustWeigh == true || Math.Abs(qty - Math.Round(qty)) > 0.0005 ? "0.###" : "0"); // 2026-11-13 (Д-5): запятая; разбор поля её принимает

    private void Minus_Click(object? sender, RoutedEventArgs e) => SetQty(Math.Max(1, ReadQty() - 1));

    private void Plus_Click(object? sender, RoutedEventArgs e) => SetQty(Math.Max(0, ReadQty()) + 1);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private async void WriteOff_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (_selected == null)
        {
            ShowError(Tr.T("Выберите товар для списания.", "Эсептен чыгаруу үчүн товар тандаңыз.", "Select a product to write off.",
                "Düşülecek ürünü seçin.", "Hisobdan chiqarish uchun mahsulotni tanlang."));
            return;
        }

        var qty = ReadQty();
        if (qty <= 0)
        {
            ShowError(Tr.T("Укажите количество для списания.", "Эсептен чыгарылуучу санды көрсөтүңүз.", "Enter the quantity to write off.",
                "Düşülecek miktarı girin.", "Hisobdan chiqariladigan miqdorni kiriting."));
            return;
        }

        var reason = _reasonButtons.FirstOrDefault(r => r.IsChecked == true)?.Content as string ?? WarehouseViewModel.WriteOffReasons[0];
        var name = _selected.Title;
        _vm.WriteOffQuantity = qty;
        _vm.WriteOffReason = reason;

        _busy = true;
        UpdateSelectionButtons();
        CancelButton.IsEnabled = false;
        ShowError(null);
        try
        {
            var ok = await _vm.RunWriteOffAsync().ConfigureAwait(true);
            if (!ok)
                return;

            Pending = _vm.WriteOffPending;
            PosLogger.Log($"Списание из кассы: {name} × {qty:0.###} ({reason}){(Pending ? " — ответ сервера ещё не получен" : "")}", "WRITEOFF");
            // 2026-12-21 (В-1): товар «из упаковки» — «3 уп.» / «1 шт» (число в упаковках с единицей), а не голое «3»
            var qtyText = PackPerUnit is { } perPack ? PackStockText.Format(qty, perPack) : MoneyText.Weight(qty); // 2026-11-12 (Д-5): запятая вместо точки
            ResultMessage = Tr.T($"Списано: {name} — {qtyText} ({reason}).", $"Эсептен чыгарылды: {name} — {qtyText} ({reason}).",
                $"Written off: {name} — {qtyText} ({reason}).", $"Düşüldü: {name} — {qtyText} ({reason}).",
                $"Hisobdan chiqarildi: {name} — {qtyText} ({reason}).");
            Close(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Списание из кассы не удалось: {ex}", "WARNING");
            ShowError(Tr.T("Не удалось провести списание.", "Эсептен чыгаруу мүмкүн болгон жок.", "Could not post the write-off.",
                "Düşüm yapılamadı.", "Hisobdan chiqarishni o'tkazib bo'lmadi."));
        }
        finally
        {
            _busy = false;
            UpdateSelectionButtons();
            CancelButton.IsEnabled = true;
        }
    }

    private void ShowError(string? message)
    {
        ErrorText.Text = message ?? "";
        ErrorText.IsVisible = !string.IsNullOrEmpty(message);
    }

    /// <summary>Сообщения списания — в само окно: всплывашка главного окна пряталась бы под ним.</summary>
    private sealed class DialogPrompts : IUserPrompts
    {
        private readonly WriteOffDialog _dialog;

        public DialogPrompts(WriteOffDialog dialog) => _dialog = dialog;

        public Task<bool> ConfirmAsync(string message) => Task.FromResult(false);

        public void ShowToast(string message, bool isWarning = false)
        {
            if (isWarning)
                _dialog.ShowError(message);
        }

        public void ShowWarning(string message) => _dialog.ShowError(message);

        public void ShowError(string message) => _dialog.ShowError(message);

        public Task<bool> ConfirmWithPasswordAsync(string title, string message, string expectedPassword) => Task.FromResult(false);

        public Task<bool> ConfirmWithCodeAsync(string title, string message, Func<string, bool> validator) => Task.FromResult(false);
    }
}
