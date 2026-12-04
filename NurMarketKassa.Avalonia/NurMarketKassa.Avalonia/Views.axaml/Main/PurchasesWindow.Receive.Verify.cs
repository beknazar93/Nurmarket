using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-12-04 (видео клиента Umag, В11 «сверка принятого сканером»): приход занесён по накладной, привезённое пропикивают — у строки «скан: 3 из 5»,
// расхождения красным. Пока сверка включена, скан НЕ меняет количество накладной; «Принять по скану» — отдельно и с вопросом. Правила — ReceivingScanVerify.
public partial class PurchasesWindow
{
    private Control ReceiveBuildVerifyBar(ReceiveState s)
    {
        var text = new TextBlock { FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Use(text, TextBlock.ForegroundProperty, "BrushText");
        s.VerifyText = text;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        Button Add(string caption, string name, Func<Task> click)
        {
            var b = UiKit.Ghost(this, caption);
            b.Name = name;
            b.MinHeight = ReceiveTouchMin(40);
            b.Height = double.NaN;
            b.Padding = new Thickness(12, 4);
            b.Focusable = true;
            Avalonia.Automation.AutomationProperties.SetName(b, caption);
            b.Click += async (_, _) => await click().ConfigureAwait(true);
            buttons.Children.Add(b);
            return b;
        }
        s.VerifyAccept = Add(T("Принять по скану", "Скан боюнча кабыл алуу", "Accept as scanned", "Okutulana göre al", "Skan bo'yicha qabul qilish"), "ReceiveVerifyAccept", () => ReceiveVerifyAcceptAsync(s));
        Add(T("Обнулить скан", "Сканды нөлдөө", "Reset scans", "Okutmayı sıfırla", "Skanni nollash"), "ReceiveVerifyReset", () => ReceiveVerifyResetAsync(s));
        Add(T("Закончить", "Бүтүрүү", "Finish", "Bitir", "Tugatish"), "ReceiveVerifyDone", () => { ReceiveVerifySet(s, false); return Task.CompletedTask; });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { text, buttons } };
        Grid.SetColumn(buttons, 1);
        s.VerifyBar = new Border { Name = "ReceiveVerifyBar", CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(12, 6), Margin = new Thickness(0, 0, 0, 8), IsVisible = false, Child = grid };
        Use(s.VerifyBar, Border.BackgroundProperty, "BrushWarningSoft");
        Use(s.VerifyBar, Border.BorderBrushProperty, "BrushBorder");
        return s.VerifyBar;
    }

    private static string ReceiveVerifyButtonText(bool on) => on
        ? T("✓ Идёт сверка", "✓ Салыштыруу жүрүүдө", "✓ Checking", "✓ Kontrol sürüyor", "✓ Tekshiruv ketmoqda")
        : T("Сверка сканером", "Сканер менен салыштыруу", "Check by scanner", "Okutarak kontrol", "Skaner bilan tekshirish");

    private void ReceiveVerifyToggle(ReceiveState s)
    {
        if (_receive != s)
            return;
        if (!s.Verify && !ReceiveHasWork)
        {
            ReceiveMessage(T("Сначала занесите приход по накладной (строки с количеством), затем включите сверку и сканируйте то, что привезли.",
                "Адегенде кирүүнү накладной боюнча жазыңыз (саны бар саптар), анан салыштырууну күйгүзүп, алып келингенди сканерлеңиз.",
                "First enter the delivery from the invoice (lines with quantities), then turn the check on and scan what was delivered.",
                "Önce girişi faturaya göre yazın (miktarlı satırlar), sonra kontrolü açıp gelen malı okutun.",
                "Avval kirimni yuk xati bo'yicha kiriting (miqdorli qatorlar), so'ng tekshiruvni yoqib, kelgan mahsulotni skanerlang."), warning: true);
            return;
        }
        ReceiveVerifySet(s, !s.Verify);
    }

    private void ReceiveVerifySet(ReceiveState s, bool on)
    {
        if (_receive != s || s.Verify == on)
            return;
        s.CommitPending?.Invoke();
        s.Verify = on;
        ReceiveMessage(on
            ? T("Сканируйте привезённые товары: количество по накладной не меняется, под ним — сколько отсканировано. Без штрихкода — нажмите на пометку «скан: …».",
                "Алып келинген товарларды сканерлеңиз: накладной боюнча саны өзгөрбөйт, астында — канча сканерленгени. Штрихкоду жок болсо — «скан: …» белгисин басыңыз.",
                "Scan the delivered goods: the invoice quantity does not change, the scanned count is shown under it. No barcode — press the “scanned: …” mark.",
                "Gelen ürünleri okutun: fatura miktarı değişmez, altında okutulan sayı görünür. Barkod yoksa «okutulan: …» işaretine basın.",
                "Kelgan mahsulotlarni skanerlang: yuk xati miqdori o'zgarmaydi, ostida skanerlangani ko'rinadi. Shtrix-kodsiz bo'lsa «skan: …» belgisini bosing.")
            : null, notice: true);
        _receiveDraft?.Touch();
        ReceiveRender();
        ReceiveFocusScan(s);
        PosLogger.Log($"Приём товара: сверка сканером {(on ? "включена" : "выключена")}.", "STOCK");
    }

    private void ReceiveVerifyRefresh(ReceiveState s)
    {
        if (s.VerifyBar is null)
            return;
        if (s.Verify && s.Lines.Count == 0)
            s.Verify = false;
        s.VerifyBar.IsVisible = s.Verify;
        if (s.VerifyButton is { } button && button.Content as string != ReceiveVerifyButtonText(s.Verify))
        {
            button.Content = ReceiveVerifyButtonText(s.Verify);
            Avalonia.Automation.AutomationProperties.SetName(button, button.Content as string);
        }
        if (!s.Verify)
            return;
        s.VerifyText.Text = ReceivingScanVerify.SummaryText(ReceivingScanVerify.Of(s.Lines));
        s.VerifyAccept.IsEnabled = s.Lines.Any(l => l.ScannedQty > 0) && ReceivingScanVerify.Acceptable(s.Lines).Count > 0;
    }

    /// <summary>Пометка строки «скан: 3 из 5». Нажатие отмечает строку проверенной без сканера (или снимает отметку).</summary>
    private TextBlock ReceiveVerifyNote(ReceiveState s, ReceivingLineVm line)
    {
        var note = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 10, 0), Padding = new Thickness(0, ReceiveTouchMin(0) > 0 ? 8 : 0), Cursor = new Cursor(StandardCursorType.Hand), TextDecorations = TextDecorations.Underline, Background = Brushes.Transparent /* нажатие по всей пометке, не только по буквам */, Tag = "rcv-verify-note", IsVisible = false };
        ToolTip.SetTip(note, T("Нажмите, чтобы отметить строку проверенной без сканера. Повторное нажатие снимает отметку.", "Сапты сканерсиз текшерилди деп белгилөө үчүн басыңыз. Кайра басуу белгини алат.",
            "Press to mark the line as checked without the scanner. Press again to clear it.", "Satırı okutmadan kontrol edildi işaretlemek için basın. Tekrar basınca kalkar.",
            "Qatorni skanersiz tekshirilgan deb belgilash uchun bosing. Qayta bosish belgini oladi."));
        note.PointerPressed += (_, _) =>
        {
            if (_receive != s || !s.Verify)
                return;
            var state = ReceivingScanVerify.StateOf(line);
            line.ScannedQty = state is ReceivingVerifyState.Match or ReceivingVerifyState.Extra ? 0 : line.Quantity;
            ReceiveRefresh();
        };
        return note;
    }

    private void ReceiveVerifyNoteSync(ReceiveState s, ReceivingLineVm line, TextBlock note)
    {
        note.IsVisible = s.Verify && (line.Quantity > 0 || line.ScannedQty > 0);
        if (!note.IsVisible)
            return;
        var state = ReceivingScanVerify.StateOf(line);
        note.Text = (state == ReceivingVerifyState.Match ? "✓ " : "") + ReceivingScanVerify.RowText(line);
        Avalonia.Automation.AutomationProperties.SetName(note, note.Text + " " + line.ProductName);
        Use(note, TextBlock.ForegroundProperty, state == ReceivingVerifyState.Match ? "BrushSuccess" : state == ReceivingVerifyState.Waiting ? "BrushTextSoft" : "BrushDanger");
    }

    /// <summary>Скан (или название) во время сверки: засчитывается строке приёма; товара в накладной нет — строка с количеством 0 «нет в накладной».</summary>
    private async Task ReceiveVerifyCodeAsync(ReceiveState s, string code, string text)
    {
        if (ReceivingScanVerify.Pick(ReceivingScanVerify.ByCode(s.Lines, code)) is { } byCode)
        {
            ReceiveVerifyCount(s, byCode, ReceivingScanVerify.Step(byCode, code), added: false);
            return;
        }
        var local = ProductCodeLookup.FindLocal(code, allowWeightLabel: false)?.Product
                    ?? (ProductSaleUnits.FindByBarcode(code) is { } saleUnitHit ? ProductActions.Find(saleUnitHit.ProductId) : null);
        if (local is not null)
        {
            ReceiveVerifyTile(s, local, code);
            return;
        }
        var looksLikeCode = code.Length >= 4 && code.All(char.IsLetterOrDigit) && code.Count(char.IsDigit) >= Math.Max(4, code.Length - 2);
        if (!looksLikeCode)
        {
            ReceiveSuggest(ReceiveMatches(text, s.SupplierIds).ToList());
            ReceiveMessage(T("Идёт сверка: выберите товар из подсказок — он засчитается как один скан.", "Салыштыруу жүрүүдө: товарды сунуштардан тандаңыз — ал бир скан болуп эсептелет.",
                "Checking: pick the product from the suggestions — it counts as one scan.", "Kontrol sürüyor: ürünü önerilerden seçin — bir okutma sayılır.",
                "Tekshiruv ketmoqda: mahsulotni takliflardan tanlang — bitta skan hisoblanadi."), notice: true);
            return;
        }
        // Весовая этикетка товара, который есть в приёме, — сразу вес с этикетки.
        var weight = ProductCodeLookup.FindWeightLabel(code);
        if (weight?.Product is { } weighed && s.Lines.Any(l => string.Equals(l.ProductId, weighed.Id, StringComparison.OrdinalIgnoreCase)))
        {
            ReceiveVerifyTile(s, weighed, null, weight.Quantity);
            return;
        }
        s.Scan.IsEnabled = false;
        try
        {
            var server = await ProductCodeLookup.FindOnServerAsync(code).ConfigureAwait(true);
            if (_receive != s || !s.Verify)
                return;
            if (server.Hit?.Product is { } found)
                ReceiveVerifyTile(s, found, code);
            else if (weight?.Product is { } other)
                ReceiveVerifyTile(s, other, null, weight.Quantity);
            else
            {
                s.Scan.Text = "";
                ReceiveMessage(T($"«{code}»: этого товара нет ни в приёме, ни на складе — не засчитан.", $"«{code}»: бул товар кабыл алууда да, кампада да жок — эсептелген жок.",
                    $"“{code}”: this product is neither in the receiving nor in stock — not counted.", $"«{code}»: bu ürün ne mal kabulde ne depoda — sayılmadı.",
                    $"«{code}»: bu mahsulot qabulda ham, omborda ham yo'q — hisoblanmadi."), warning: true);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Сверка приёма: скан не обработан ({ex.Message}).", "WARNING");
            ReceiveMessage(T("Не удалось найти товар: ", "Товар табылган жок: ", "Couldn't find the product: ", "Ürün bulunamadı: ", "Mahsulot topilmadi: ") + ServerOutageMonitor.UserText(ex), warning: true);
        }
        finally
        {
            s.Scan.IsEnabled = true;
            s.Scan.Focus();
        }
    }

    private void ReceiveVerifyTile(ReceiveState s, CatalogProductTileVm tile, string? code, double? quantity = null)
    {
        var line = ReceivingScanVerify.Pick(s.Lines.Where(l => string.Equals(l.ProductId, tile.Id, StringComparison.OrdinalIgnoreCase)));
        var added = line is null;
        if (line is null)
        {
            line = PurchaseReceivingService.FromTile(tile, 0);
            ReceiveInitLine(s, line);
        }
        var pack = quantity is null && code is not null && !line.PackMode ? InvoiceBarcodeRules.PackFor(tile, code) : null;
        ReceiveVerifyCount(s, line, quantity ?? pack?.Quantity ?? ReceivingScanVerify.Step(line, code), added);
    }

    private void ReceiveVerifyCount(ReceiveState s, ReceivingLineVm line, double step, bool added)
    {
        s.Scan.Text = "";
        s.SuggestBox.IsVisible = false;
        if (step <= 0)
        {
            ReceiveMessage(T("Вес по этикетке не определён — отметьте строку вручную.", "Этикетка боюнча салмак аныкталган жок — сапты кол менен белгилеңиз.", "The weight on the label is unknown — mark the line by hand.",
                "Etiketten ağırlık belirlenemedi — satırı elle işaretleyin.", "Yorliqdagi vazn aniqlanmadi — qatorni qo'lda belgilang."), warning: true);
            return;
        }
        line.ScannedQty += step;
        if (added)
        {
            ReceivingListOrder.Place(s.Lines, line);
            ReceiveRender();
        }
        else
        {
            if (s.RowMap.TryGetValue(line, out var parts))
                parts.Box.BringIntoView();
            ReceiveRefresh();
        }
        ReceiveHighlight(s, line);
        var state = ReceivingScanVerify.StateOf(line);
        ReceiveMessage(line.ProductName + " — " + ReceivingScanVerify.RowText(line), warning: state is ReceivingVerifyState.Over or ReceivingVerifyState.Extra, notice: state is not (ReceivingVerifyState.Over or ReceivingVerifyState.Extra));
        s.Scan.Focus();
    }

    private async Task ReceiveVerifyAcceptAsync(ReceiveState s)
    {
        s.CommitPending?.Invoke();
        var change = ReceivingScanVerify.Acceptable(s.Lines);
        if (change.Count == 0)
            return;
        var ok = await ConfirmAsync(T($"Количество в приёме станет как отсканировано (изменится строк: {change.Count}). То, что не пропикали, получит 0 и в приход не пойдёт.",
                         $"Кабыл алуудагы сан сканерленгендей болот (өзгөрүүчү саптар: {change.Count}). Сканерленбегени 0 болуп, кирүүгө кирбейт.",
                         $"Quantities will become as scanned (lines to change: {change.Count}). What was not scanned gets 0 and will not be posted.",
                         $"Miktarlar okutulan gibi olacak (değişecek satır: {change.Count}). Okutulmayan 0 olur ve girişe dahil edilmez.",
                         $"Miqdorlar skanerlangandek bo'ladi (o'zgaradigan qatorlar: {change.Count}). Skanerlanmagani 0 bo'lib, kirimga kirmaydi.")
                     + "\n\n" + ReceivingScanVerify.MismatchList(change),
            T("Принять по скану", "Скан боюнча кабыл алуу", "Accept as scanned", "Okutulana göre al", "Skan bo'yicha qabul qilish")).ConfigureAwait(true);
        if (!ok || _receive != s)
            return;
        var changed = ReceivingScanVerify.AcceptScanned(s.Lines);
        ReceiveRender();
        PosLogger.Log($"Приём товара: «Принять по скану» — изменено строк {changed}.", "STOCK");
    }

    private async Task ReceiveVerifyResetAsync(ReceiveState s)
    {
        if (!s.Lines.Any(l => l.ScannedQty > 0))
            return;
        if (!await ConfirmAsync(T("Начать сверку заново? Отсканированное обнулится, количество по накладной не изменится.", "Салыштырууну кайра баштайсызбы? Сканерленгени нөлдөнөт, накладной боюнча сан өзгөрбөйт.",
                    "Start the check again? Scanned counts are reset, invoice quantities stay.", "Kontrol baştan başlasın mı? Okutulanlar sıfırlanır, fatura miktarları kalır.",
                    "Tekshiruv qaytadan boshlansinmi? Skanerlanganlar nollanadi, yuk xati miqdorlari qoladi."),
                T("Обнулить скан", "Сканды нөлдөө", "Reset scans", "Okutmayı sıfırla", "Skanni nollash")).ConfigureAwait(true) || _receive != s)
            return;
        foreach (var l in s.Lines.ToList())
            l.ScannedQty = 0;
        ReceiveRender();
    }

    /// <summary>Перед «Оприходовать» при включённой сверке: расхождения показываем списком. false — вернуться к приёму.</summary>
    private Task<bool> ReceiveVerifyConfirmPostAsync(IReadOnlyList<ReceivingLineVm> mismatches) =>
        ConfirmAsync(T($"Сверка сканером не сошлась ({mismatches.Count}). Оприходовано будет то, что стоит в «Принимаем»:", $"Сканер менен салыштыруу дал келген жок ({mismatches.Count}). «Кабыл алабыз» тилкесиндеги сан кирешке алынат:",
                $"The scanner check does not match ({mismatches.Count}). What is in “Receiving” will be posted:", $"Okutma kontrolü uyuşmuyor ({mismatches.Count}). «Alınıyor» sütunundaki miktar kaydedilir:",
                $"Skaner tekshiruvi mos kelmadi ({mismatches.Count}). «Qabul qilinadi» ustunidagi miqdor kirim qilinadi:") + "\n\n" + ReceivingScanVerify.MismatchList(mismatches),
            T("Оприходовать", "Кирешеге алуу", "Post", "Kaydet", "Kirim qilish"));
}
