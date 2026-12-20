using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-10-06, редизайн склада: «±» в строке товара — изменить остаток без перехода во вкладки: приход, списание
/// (с причиной, как во вкладке «Списание») или точное количество (ревизия одного товара). Проводит ProductActions —
/// остаток перечитывается с сервера, документ ревизии с итоговым количеством. Результат ShowDialog — true, если проведено.</summary>
public sealed class StockAdjustDialog : Window
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly CatalogProductTileVm _product;
    private readonly StackPanel _modes = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly WrapPanel _reasons = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _qty;
    private readonly TextBox _note;
    private readonly TextBlock _preview = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _apply;
    private readonly ModalShell _shell;
    private string _mode = "in";
    private string _reason = "";

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public StockAdjustDialog(CatalogProductTileVm product)
    {
        _product = product;
        Title = T("Изменить остаток", "Калдыкты өзгөртүү", "Change stock", "Stoğu değiştir", "Qoldiqni o'zgartirish");
        // 2026-10-20, аудит программы владельца: было окно с системной рамкой Windows (бирюзовая полоса, «свернуть/развернуть»),
        // остальные диалоги — без рамки, в общей оболочке ModalShell (заголовок и ✕ сверху, кнопки снизу). Теперь так же.
        // 2026-10-22 (модалки, пакет 3): ширина по сетке — S = 512 (было 552).
        Width = 512;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));
        // 2026-10-22 (модалки, пакет 0): во время проведения Esc окно не закрывает — иначе запрос доходил до сервера,
        // а окно уже закрыто и кассир проводил изменение ещё раз.
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_shell.IsBusy) Close(false); };

        var root = new StackPanel { Spacing = 10 };
        var name = new TextBlock { Text = product.Title, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        Use(name, TextBlock.ForegroundProperty, "BrushText");
        root.Children.Add(name);
        var now = new TextBlock
        {
            Text = T($"Сейчас на складе: {Qty(product.Quantity)} {Unit}", $"Азыр кампада: {Qty(product.Quantity)} {Unit}", $"In stock now: {Qty(product.Quantity)} {Unit}",
                $"Şu an stokta: {Qty(product.Quantity)} {Unit}", $"Hozir omborda: {Qty(product.Quantity)} {Unit}"),
            FontSize = 13,
        };
        Use(now, TextBlock.ForegroundProperty, "BrushTextSoft");
        root.Children.Add(now);

        root.Children.Add(_modes);
        root.Children.Add(UiKit.Label(this, T("Количество", "Саны", "Quantity", "Miktar", "Miqdor")));
        _qty = UiKit.Input(this, "0", 44);
        _qty.Text = "1";
        _qty.TextChanged += (_, _) => UpdatePreview();
        _qty.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await ApplyAsync().ConfigureAwait(true); };
        root.Children.Add(_qty);
        root.Children.Add(_reasons);
        // 2026-10-22 (модалки, пакет 3): поле комментария 44 px (было 40).
        _note = UiKit.Input(this, T("Комментарий (необязательно)", "Комментарий (милдеттүү эмес)", "Comment (optional)", "Yorum (isteğe bağlı)", "Izoh (ixtiyoriy)"), 44);
        root.Children.Add(_note);
        Use(_preview, TextBlock.ForegroundProperty, "BrushText");
        root.Children.Add(_preview);
        Use(_error, TextBlock.ForegroundProperty, "BrushDanger");
        root.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = UiKit.Ghost(this, T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        cancel.IsCancel = true; // ✕ оболочки нажимает кнопку с IsCancel
        cancel.Click += (_, _) => { if (!_shell.IsBusy) Close(false); }; // 2026-11-05 (ревью А-1): во время запроса окно не закрываем
        _apply = UiKit.Primary(this, T("Провести", "Өткөрүү", "Apply", "Uygula", "O'tkazish"));
        _apply.Click += async (_, _) => await ApplyAsync().ConfigureAwait(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_apply);
        _shell = new ModalShell { Margin = new Thickness(16), Title = Title, Footer = buttons, Content = root };
        Content = _shell;

        BuildModes();
        Opened += (_, _) => { _qty.Focus(); _qty.SelectAll(); };
    }

    private string Unit => _product.MustWeigh ? T("кг", "кг", "kg", "kg", "kg") : T("шт", "даана", "pcs", "adet", "dona");

    private static string Qty(double v) => v.ToString("0.###", Ru);

    private void BuildModes()
    {
        _modes.Children.Clear();
        foreach (var (key, text) in new[]
                 {
                     ("in", T("＋ Приход", "＋ Кириш", "＋ Receipt", "＋ Giriş", "＋ Kirim")),
                     ("out", T("− Списание", "− Эсептен чыгаруу", "− Write-off", "− Düşüm", "− Hisobdan chiqarish")),
                     ("set", T("= Точное количество", "= Так сан", "= Exact quantity", "= Tam miktar", "= Aniq miqdor")),
                 })
        {
            var chip = UiKit.Chip(this, text, _mode == key);
            chip.MinHeight = 44; // 2026-10-22 (модалки, пакет 3): чип 44 px (UiKit.Chip — 40)
            var k = key;
            chip.Click += (_, _) =>
            {
                _mode = k;
                _reason = "";
                BuildModes();
                if (k == "set")
                    _qty.Text = Qty(_product.Quantity);
                _qty.Focus();
                _qty.SelectAll();
            };
            _modes.Children.Add(chip);
        }

        // Причины — только у списания, те же, что во вкладке «Списание».
        _reasons.Children.Clear();
        _reasons.IsVisible = _mode == "out";
        if (_mode == "out")
        {
            var reasons = WarehouseViewModel.WriteOffReasons;
            if (_reason.Length == 0 && reasons.Length > 0)
                _reason = reasons[0];
            foreach (var r in reasons)
            {
                var chip = UiKit.Chip(this, r, r == _reason);
                chip.Margin = new Thickness(0, 0, 8, 8);
                chip.MinHeight = 44; // 2026-10-22 (модалки, пакет 3): чип 44 px, между соседними — 8
                var reason = r;
                chip.Click += (_, _) =>
                {
                    _reason = reason;
                    BuildModes();
                };
                _reasons.Children.Add(chip);
            }
        }
        UpdatePreview();
    }

    private double? ParsedQty() =>
        double.TryParse((_qty.Text ?? "").Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

    private void UpdatePreview()
    {
        _error.IsVisible = false;
        if (ParsedQty() is not { } q)
        {
            _preview.Text = "";
            return;
        }
        var result = _mode switch
        {
            "in" => _product.Quantity + q,
            "out" => _product.Quantity - q,
            _ => q,
        };
        _preview.Text = T($"Станет: {Qty(result)} {Unit} (остаток сверим с сервером при проведении)", $"Болот: {Qty(result)} {Unit} (калдык өткөрүүдө сервер менен текшерилет)",
            $"Will be: {Qty(result)} {Unit} (stock is checked with the server)", $"Olacak: {Qty(result)} {Unit} (stok sunucuyla kontrol edilir)",
            $"Bo'ladi: {Qty(result)} {Unit} (qoldiq server bilan tekshiriladi)");
    }

    private async Task ApplyAsync()
    {
        // 2026-10-22 (модалки, пакет 0), СРОЧНО: повторный Enter в поле количества (или Enter + клик) во время запроса
        // проводил изменение остатка ДВАЖДЫ — кнопка «Провести» выключалась, но Enter в поле её не спрашивал. Теперь окно
        // занято (ModalShell.IsBusy): второй вызов сразу выходит, кнопки, ✕ и Esc выключены до ответа сервера.
        if (_shell.IsBusy)
            return;
        if (ParsedQty() is not { } q || (q <= 0 && _mode != "set"))
        {
            _error.Text = T("Укажите количество больше нуля.", "Нөлдөн көп санды көрсөтүңүз.", "Enter a quantity above zero.", "Sıfırdan büyük bir miktar girin.", "Noldan katta miqdorni kiriting.");
            _error.IsVisible = true;
            return;
        }
        var note = (_note.Text ?? "").Trim();
        var reason = _mode switch
        {
            "in" => T("Приход", "Кириш", "Receipt", "Giriş", "Kirim") + (note.Length > 0 ? ": " + note : ""),
            "out" => T("Списание", "Эсептен чыгаруу", "Write-off", "Düşüm", "Hisobdan chiqarish") + ": " + _reason + (note.Length > 0 ? " — " + note : ""),
            _ => T("Ревизия", "Ревизия", "Stock count", "Sayım", "Reviziya") + (note.Length > 0 ? ": " + note : ""),
        };
        // 2026-11-05 (аудит №3, Т3-08): в примечание акта на сервере — по-русски (ключ), на экране и в местном журнале — на языке интерфейса.
        var serverReason = _mode switch
        {
            "in" => "Приход" + (note.Length > 0 ? ": " + note : ""),
            "out" => "Списание: " + WarehouseViewModel.WriteOffReasonForServer(_reason) + (note.Length > 0 ? " — " + note : ""),
            _ => "Ревизия" + (note.Length > 0 ? ": " + note : ""),
        };
        if (!_shell.TryBeginBusy())
            return;
        _apply.IsEnabled = false;
        try
        {
            var result = await ProductActions.ChangeStockAsync(_product.Id,
                _mode == "in" ? q : _mode == "out" ? -q : null,
                _mode == "set" ? q : null,
                serverReason, NurMarketKassa.PosApp.CurrentUserDisplayName, historyReason: reason).ConfigureAwait(true);
            if (!result.Ok)
            {
                _error.Text = result.Message;
                _error.IsVisible = true;
                return;
            }
            // 2026-10-27, аудит владельца С-11: «было 10, стало 15» — плашкой на 3 с, а не окном с кнопкой «Понятно».
            NurMarketKassa.AvaloniaHost.Views.SuccessToast.Show(result.Message);
            Close(true);
        }
        catch (OperationCanceledException)
        {
            // 2026-11-01 (контрольный аудит, С2-15): тайм-аут «провести» раньше вылетал из async void. Теперь — понятный текст; повторное нажатие сначала проверит прошлый акт.
            _error.Text = T("Сервер не ответил вовремя — неизвестно, прошло ли изменение. Нажмите «Применить» ещё раз: касса сначала проверит прошлое изменение и не добавит остаток дважды.",
                "Сервер өз убагында жооп берген жок — өзгөртүү өткөнү белгисиз. «Колдонуу» баскычын дагы бир жолу басыңыз: касса адегенде мурунку өзгөртүүнү текшерет жана калдыкты эки жолу кошпойт.",
                "The server did not answer in time — it is unknown whether the change went through. Press Apply again: the till will first check the previous change and will not add the stock twice.",
                "Sunucu zamanında yanıt vermedi — değişikliğin yapılıp yapılmadığı bilinmiyor. «Uygula»ya tekrar basın: kasa önce önceki değişikliği kontrol eder ve stoğu iki kez eklemez.",
                "Server o'z vaqtida javob bermadi — o'zgarish o'tgani noma'lum. «Qo'llash»ni yana bosing: kassa avval oldingi o'zgarishni tekshiradi va qoldiqni ikki marta qo'shmaydi.");
            _error.IsVisible = true;
        }
        finally
        {
            _apply.IsEnabled = true;
            _shell.EndBusy();
        }
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
