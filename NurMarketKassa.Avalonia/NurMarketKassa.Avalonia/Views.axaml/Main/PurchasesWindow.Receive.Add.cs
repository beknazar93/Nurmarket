using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.InvoiceImport;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-12-03 (видео клиента Umag 30.11 «хочу так же»): в «Закупки → Приём товара» — те же три кнопки у таблицы, что в «Склад → Приёмка»
// («Из списка», «+ Новый товар», «Загрузить накладную»), ввод суммы строки, «Скидка % / цена со скидкой» и «Бонус».
public partial class PurchasesWindow
{
    // ------------------------------------------------------------------ кнопки добавления товаров

    private Panel ReceiveBuildAddBar(ReceiveState s)
    {
        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        Button Add(string text, string name, string tip, Action click)
        {
            var b = UiKit.Ghost(this, text);
            b.Name = name;
            b.MinHeight = ReceiveTouchMin(40); // 2026-12-04: было 34 — ниже минимума 40 px для цели нажатия (DesignAudit c-purchases-receive на 1024×600)
            b.Height = double.NaN;
            b.Padding = new Thickness(12, 4);
            b.Margin = new Thickness(0, 0, 8, 0);
            b.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(b, tip);
            Avalonia.Automation.AutomationProperties.SetName(b, text);
            b.Click += (_, _) => click();
            bar.Children.Add(b);
            return b;
        }

        Add(T("Из списка", "Тизмеден", "From list", "Listeden", "Ro'yxatdan"), "ReceiveFromListButton",
            T("Выбрать товары склада из списка — можно сразу несколько.", "Кампанын товарларын тизмеден тандоо — бир нечесин бирден.", "Pick warehouse products from a list — several at once.",
                "Depo ürünlerini listeden seçin — birkaçını birden.", "Ombor mahsulotlarini ro'yxatdan tanlang — bir nechtasini birdan."),
            () => _ = ReceivePickFromListAsync(s));
        Add(T("+ Новый товар", "+ Жаңы товар", "+ New product", "+ Yeni ürün", "+ Yangi mahsulot"), "ReceiveNewProductButton",
            T("Пустая строка нового товара: впишите название, количество и цены. Штрихкод не обязателен.", "Жаңы товардын бош сабы: атын, санын жана бааларын жазыңыз. Штрихкод милдеттүү эмес.",
                "An empty line for a new product: type its name, quantity and prices. A barcode is optional.", "Yeni ürün için boş satır: adı, miktarı ve fiyatları yazın. Barkod zorunlu değil.",
                "Yangi mahsulot uchun bo'sh qator: nomi, miqdori va narxlarini yozing. Shtrix-kod shart emas."),
            () => ReceiveNewProductLine(s));
        if (InvoiceImportFlow.CanImport()) // как в «Склад → Приёмка»: загрузка накладной из файла — только в программе владельца (решение 21.11)
            Add(T("Загрузить накладную", "Накладнойду жүктөө", "Load an invoice", "Fatura yükle", "Yuk xatini yuklash"), "ReceiveInvoiceImportButton",
                T("Электронная накладная поставщика: Excel (.xlsx), CSV или XML. Строки попадут в этот приём, оприходуете вы сами.",
                    "Жеткирүүчүнүн электрондук накладнойу: Excel (.xlsx), CSV же XML. Саптар ушул кабыл алууга түшөт, кирешеге өзүңүз аласыз.",
                    "A supplier's electronic invoice: Excel (.xlsx), CSV or XML. Lines go into this receipt; you post it yourself.",
                    "Tedarikçinin elektronik faturası: Excel (.xlsx), CSV veya XML. Satırlar bu kabule gider, stoğa siz alırsınız.",
                    "Yetkazib beruvchining elektron yuk xati: Excel (.xlsx), CSV yoki XML. Qatorlar shu qabulga tushadi, kirimni o'zingiz qilasiz."),
                () => _ = InvoiceImportFlow.RunAsync(this, new ReceiveInvoiceTarget(this, s)));
        // 2026-12-04 (видео клиента Umag, В11): проверить привезённое сканером против занесённого по накладной.
        s.VerifyButton = Add(ReceiveVerifyButtonText(false), "ReceiveVerifyButton",
            T("Пропикать привезённое и сравнить с количеством по накладной: расхождения подсвечиваются. Количество не меняется, пока не нажмёте «Принять по скану».",
                "Алып келингенди сканерлеп, накладной боюнча сан менен салыштыруу: айырмалар белгиленет. «Скан боюнча кабыл алуу» басылмайынча сан өзгөрбөйт.",
                "Scan the delivered goods and compare with the invoice quantities: differences are highlighted. Quantities change only if you press “Accept as scanned”.",
                "Gelen malı okutup fatura miktarıyla karşılaştırın: farklar vurgulanır. «Okutulana göre al» demeden miktar değişmez.",
                "Kelgan mahsulotni skanerlab yuk xati miqdori bilan solishtiring: farqlar ajratiladi. «Skan bo'yicha qabul qilish» bosilmaguncha miqdor o'zgarmaydi."),
            () => ReceiveVerifyToggle(s));
        // 2026-12-04: накопитель сканов с телефона — кнопка есть, только когда приём с телефонов открыт или в накопителе что-то есть.
        PhoneScanBufferWindow.WatchEntry(Add(PhoneScanBufferWindow.EntryText(), "ReceivePhoneButton", "", () => _ = ReceiveOpenPhoneBufferAsync(s)));

        return bar;
    }

    private async Task ReceivePickFromListAsync(ReceiveState s)
    {
        var dialog = new BundleItemPickerDialog(CatalogCacheService.Products, []);
        if (await dialog.ShowDialog<bool?>(this).ConfigureAwait(true) != true || _receive != s)
            return;
        foreach (var product in dialog.Result)
            ReceiveAddTile(product, 1);
    }

    /// <summary>«+ Новый товар»: пустая строка, курсор — в «Название» (и при «Сразу к скану»: без названия строку не провести).</summary>
    private void ReceiveNewProductLine(ReceiveState s)
    {
        if (_receive != s)
            return;
        var line = new ReceivingLineVm { Source = ReceivingSource.Unknown, Unit = "шт", Quantity = 1 };
        line.EnableAutoSale(); // как «+ Новый товар» склада: цена продажи — по наценке, как только введена закупка
        ReceiveShowTop(s, line, false);
        Dispatcher.UIThread.Post(() =>
        {
            if (_receive == s && s.Lines.Contains(line))
                ReceiveFocusCell(s, line);
        }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ накладная из файла

    /// <summary>Приём товара как получатель «Загрузить накладную» (те же шаги и вопросы, что в «Склад → Приёмка» — Dialogs/InvoiceImportFlow).</summary>
    private sealed class ReceiveInvoiceTarget(PurchasesWindow window, ReceiveState s) : IInvoiceImportTarget
    {
        private List<PurchaseReceivingService.Supplier> _suppliers = new();

        public async Task LoadSuppliersAsync() => _suppliers = (await PurchaseReceivingService.Instance.LoadSuppliersWithSourceAsync().ConfigureAwait(true)).Suppliers.ToList();

        public IReadOnlyList<PurchaseReceivingService.Supplier> Suppliers => _suppliers;

        public PurchaseReceivingService.Supplier? CurrentSupplier =>
            s.Picker.Selected is { } x ? new PurchaseReceivingService.Supplier(x.Id, x.Name, x.Inn, x.Phone) : null;

        public IReadOnlyList<ReceivingLineVm> Lines => s.Lines;

        public void SupplierCreated(PurchaseReceivingService.Supplier supplier) => SelectSupplier(supplier);

        public void SelectSupplier(PurchaseReceivingService.Supplier supplier) =>
            s.Picker.Select(s.Picker.All.FirstOrDefault(x => string.Equals(x.Id, supplier.Id, StringComparison.OrdinalIgnoreCase))
                            ?? new SupplierInfo(supplier.Id, supplier.Name, supplier.Phone ?? "", "", "", supplier.Inn ?? "", "", "", "", "", null));

        public void ResetSupplier() => s.Picker.Select((SupplierInfo?)null);

        public int AddLines(IReadOnlyList<ReceivingLineVm> lines)
        {
            if (window._receive != s)
                return 0;
            foreach (var line in lines)
            {
                var same = line.VariantQuantities is { Count: > 0 } ? null : s.Lines.FirstOrDefault(l => ReceivingLineMerge.SameGoods(l, line));
                if (same is not null)
                {
                    same.Quantity += line.Quantity;
                    continue;
                }
                line.LockPurchase(); // цена из накладной: смена поставщика или его история её не подменяют
                ReceivingListOrder.Place(s.Lines, line);
            }
            window.ReceiveRender();
            return lines.Count;
        }

        public void NoteInvoice(InvoiceImportEntry entry, string number, DateTime? date)
        {
            window.ReceiveWatchInvoices(s);
            s.Invoices.Add(entry);
            if (number.Length > 0)
                s.DocNumber.Text = number.Length > s.DocNumber.MaxLength ? number[..s.DocNumber.MaxLength] : number;
            s.DocDate = date;
        }

        public void ShowInfo(string text) => window.ReceiveMessage(text, notice: true);
    }

    /// <summary>Список приёма опустел без проведения — накладные в нём больше не «лежат» (иначе повторная загрузка того же файла пугала бы дублем).</summary>
    private void ReceiveWatchInvoices(ReceiveState s)
    {
        if (s.InvoicesWatched)
            return;
        s.InvoicesWatched = true;
        s.Lines.CollectionChanged += (_, _) =>
        {
            if (s.Lines.Count > 0 || s.Invoices.Count == 0 || s.Posting)
                return;
            InvoiceImportRegistry.ForgetUnposted(s.Invoices.Select(e => e.Id).ToList());
            s.Invoices.Clear();
            s.DocDate = null;
        };
    }

    // ------------------------------------------------------------------ сумма строки, скидка, бонус

    /// <summary>Поле «Сумма закупки» строки (как в бумажной накладной): сумма вписана — цена закупки = сумма ÷ количество.</summary>
    private static string ReceiveSum(ReceivingLineVm line) => line.LineTotal > 0 ? line.LineTotal.ToString(line.LineTotal % 1 == 0 ? "N0" : "N2", Ru) : "";

    private static string ReceiveSumTyped(TextBox box) => string.Concat((box.Text ?? "").Where(c => !char.IsWhiteSpace(c)));

    private TextBox ReceiveSumBox(ReceiveState s, ReceivingLineVm line, Func<TextBox, bool> echo)
    {
        var box = ReceiveCellBox(ReceiveSum(line), T("Сумма закупки", "Сатып алуу суммасы", "Purchase total", "Alış tutarı", "Xarid summasi") + " " + line.ProductName);
        box.FontWeight = FontWeight.SemiBold;
        ToolTip.SetTip(box, T("Можно вписать сумму строки из накладной — цена за единицу посчитается сама.", "Накладнойдогу саптын суммасын жазса болот — бирдиктин баасы өзү эсептелет.",
            "You may type the line amount from the invoice — the unit price is calculated.", "Faturadaki satır tutarını yazabilirsiniz — birim fiyat hesaplanır.",
            "Yuk xatidagi qator summasini yozish mumkin — birlik narxi o'zi hisoblanadi."));
        ReceiveCommitCell(s, box, line, echo, live: true, apply: () => line.SetLineTotalText(ReceiveSumTyped(box)));
        return box;
    }

    /// <summary>Общее поведение полей «сумма / скидка / цена со скидкой»: <paramref name="apply"/> возвращает пустую строку (принято) или замечание кассиру.
    /// live — применять на каждый символ (замечание всё равно показывается только при уходе из поля). Вернули текст, что был на входе (Esc, откат скана), — строка как была.</summary>
    private void ReceiveCommitCell(ReceiveState s, TextBox box, ReceivingLineVm line, Func<TextBox, bool> echo, bool live, Func<string> apply)
    {
        object? snapshot = null;
        string entry = "";
        var typed = false;
        void Revert()
        {
            typed = false;
            if (snapshot is not null)
                line.RestoreCellField(ReceivingCellField.Purchase, snapshot);
            ReceiveRefresh();
        }
        void Commit()
        {
            if (!typed)
                return;
            typed = false;
            if (ReceivingLineVm.LooksLikeBarcode(box.Text))
                return; // «напечатанный» сканером код — им занимается общий обработчик поля
            var note = apply();
            snapshot = line.CaptureCellState();
            entry = box.Text ?? "";
            if (note.Length > 0)
                ReceiveMessage(note, warning: true);
            ReceiveRefresh();
        }
        box.GotFocus += (_, _) =>
        {
            snapshot = line.CaptureCellState();
            entry = box.Text ?? "";
            typed = false;
            s.CommitPending = Commit;
        };
        box.TextChanged += (_, _) =>
        {
            if (s.RowMap.TryGetValue(line, out var parts) && parts.Syncing || echo(box))
                return;
            if (snapshot is null)
            {
                snapshot = line.CaptureCellState();
                s.CommitPending = Commit;
            }
            if (string.Equals(box.Text ?? "", entry, StringComparison.Ordinal))
            {
                Revert();
                return;
            }
            typed = true;
            if (live && !string.IsNullOrWhiteSpace(box.Text))
            {
                apply();
                ReceiveRefresh();
            }
        };
        box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && snapshot is not null && !string.Equals(box.Text ?? "", entry, StringComparison.Ordinal))
            {
                e.Handled = true;
                Revert();
                box.Text = entry;
                box.SelectAll();
            }
            else if (e.Key is Key.Enter or Key.Tab)
                Commit();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        box.LostFocus += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(box.Text) && live)
            {
                if (typed)
                    Revert(); // поле суммы оставили пустым — прежняя цена
            }
            else
                Commit();
            snapshot = null;
        };
    }

    /// <summary>Под суммой строки: ссылки «+ Скидка» и «Бонус»; по «+ Скидка» под ценой закупки — поля «скидка %» и «цена со скидкой».</summary>
    private sealed record ReceiveDiscountUi(Control Fields, TextBlock Note, Control Links, TextBox Percent, TextBox Price, Action<Action<TextBox, string>> Sync);

    private ReceiveDiscountUi ReceiveDiscountBlock(ReceiveState s, ReceivingLineVm line, Func<TextBox, bool> echo)
    {
        var opened = false;
        TextBox Field(string watermark, string name)
        {
            var b = ReceiveCellBox("", name + " " + line.ProductName);
            b.Height = 36;
            b.MinHeight = 36;
            b.FontSize = 13;
            b.Margin = new Thickness(0, 4, 10, 0);
            b.Watermark = watermark;
            return b;
        }
        var percent = Field("%", T("Скидка %", "Арзандатуу %", "Discount %", "İndirim %", "Chegirma %"));
        var price = Field(T("цена", "баа", "price", "fiyat", "narx"), T("Цена со скидкой", "Арзандатылган баа", "Discounted price", "İndirimli fiyat", "Chegirmali narx"));
        percent.Margin = new Thickness(0, 4, 4, 0);
        percent.Padding = price.Padding = new Thickness(6, 0);
        ToolTip.SetTip(percent, T("Скидка поставщика, %", "Жеткирүүчүнүн арзандатуусу, %", "Supplier's discount, %", "Tedarikçi indirimi, %", "Yetkazib beruvchi chegirmasi, %"));
        ToolTip.SetTip(price, T("Цена закупки со скидкой", "Арзандатуу менен сатып алуу баасы", "Purchase price after discount", "İndirimli alış fiyatı", "Chegirmali xarid narxi"));
        // в строке рядом: «скидка %» и «цена со скидкой» — высота строки на 1024×600 не растёт вдвое
        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("*,1.5*"), IsVisible = false };
        Grid.SetColumn(price, 1);
        fields.Children.Add(percent);
        fields.Children.Add(price);
        var note = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 10, 0), IsVisible = false, Tag = "rcv-discount-note" };
        Use(note, TextBlock.ForegroundProperty, "BrushSuccess");

        TextBlock Link(string tag)
        {
            var t = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, Cursor = new Cursor(StandardCursorType.Hand), TextDecorations = TextDecorations.Underline,
                Margin = new Thickness(8, 2, 0, 0), Padding = new Thickness(0, ReceiveTouchMin(0) > 0 ? 10 : 0), Tag = tag };
            Use(t, TextBlock.ForegroundProperty, "BrushAccent");
            return t;
        }
        var discountLink = Link("rcv-discount-add");
        discountLink.Text = T("+ Скидка", "+ Арзандатуу", "+ Discount", "+ İndirim", "+ Chegirma");
        ToolTip.SetTip(discountLink, T("Скидка поставщика на эту строку: впишите процент или цену со скидкой.", "Жеткирүүчүнүн ушул сапка арзандатуусу: пайызын же арзандатылган баасын жазыңыз.",
            "The supplier's discount on this line: type the percent or the discounted price.", "Tedarikçinin bu satırdaki indirimi: yüzdeyi veya indirimli fiyatı yazın.",
            "Yetkazib beruvchining shu qatorga chegirmasi: foizni yoki chegirmali narxni yozing."));
        var bonusLink = Link("rcv-bonus-toggle");
        ToolTip.SetTip(bonusLink, T("Бонус: поставщик дал товар бесплатно. Остаток вырастет, долг поставщику — нет, себестоимость товара останется прежней.",
            "Бонус: жеткирүүчү товарды акысыз берди. Калдык өсөт, жеткирүүчүгө карыз өспөйт, товардын өздүк наркы мурдагыдай калат.",
            "Bonus: the supplier gave the goods for free. Stock grows, the supplier debt does not, and the product's cost stays as it was.",
            "Bonus: tedarikçi malı ücretsiz verdi. Stok artar, borç artmaz, ürünün maliyeti aynı kalır.",
            "Bonus: yetkazib beruvchi tovarni bepul berdi. Qoldiq ortadi, qarz ortmaydi, mahsulot tannarxi o'zgarmaydi."));
        var links = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 10, 0), Children = { discountLink, bonusLink } };

        Action<Action<TextBox, string>>? sync = null;
        Action<TextBox, string>? lastPut = null;
        discountLink.PointerPressed += (_, _) =>
        {
            opened = true;
            if (lastPut is not null)
                sync!(lastPut);
            Dispatcher.UIThread.Post(() => percent.Focus(), DispatcherPriority.Background);
        };
        bonusLink.PointerPressed += (_, _) =>
        {
            opened = false;
            line.IsBonus = !line.IsBonus;
            if (s.RowMap.TryGetValue(line, out var parts))
                parts.Refresh(true);
            ReceiveRefresh();
        };
        ReceiveCommitCell(s, percent, line, echo, live: false, apply: () => line.SetDiscountPercentText(percent.Text)
            ? ""
            : T("Скидка не принята: впишите число от 0 до 100; сначала — цену по накладной.", "Арзандатуу кабыл алынган жок: 0дөн 100гө чейинки сан жазыңыз; адегенде накладнойдогу баасын.",
                "Discount not accepted: enter 0 to 100; the invoice price goes first.", "İndirim kabul edilmedi: 0 ile 100 arası girin; önce fatura fiyatı.",
                "Chegirma qabul qilinmadi: 0 dan 100 gacha son kiriting; avval yuk xatidagi narx."));
        ReceiveCommitCell(s, price, line, echo, live: false, apply: () => string.IsNullOrWhiteSpace(price.Text) || line.SetDiscountedPriceText(price.Text)
            ? ""
            : T("Цена со скидкой не принята — впишите число.", "Арзандатылган баа кабыл алынган жок — сан жазыңыз.", "The discounted price was not accepted — enter a number.",
                "İndirimli fiyat kabul edilmedi — sayı girin.", "Chegirmali narx qabul qilinmadi — son kiriting."));

        sync = put =>
        {
            lastPut = put;
            var allowed = !line.CarcassOn;
            fields.IsVisible = allowed && (percent.IsFocused || price.IsFocused || !line.IsBonus && (opened || line.HasDiscount));
            price.IsVisible = !line.PackMode; // в режиме «упаковками» поле закупки — за упаковку: скидку задают процентом
            Grid.SetColumnSpan(percent, line.PackMode ? 2 : 1);
            put(percent, line.HasDiscount ? line.DiscountPercent.ToString("0.##", Ru) : "");
            put(price, line.HasDiscount ? ReceiveMoney(line.PurchasePrice) : "");
            note.Text = line.DiscountNoteText;
            note.IsVisible = note.Text.Length > 0;
            links.IsVisible = allowed;
            discountLink.IsVisible = !fields.IsVisible && !line.IsBonus;
            bonusLink.Text = line.IsBonus ? T("Не бонус", "Бонус эмес", "Not a bonus", "Bonus değil", "Bonus emas") : ReceivingLineVm.BonusWord;
        };
        return new ReceiveDiscountUi(fields, note, links, percent, price, sync);
    }
}
