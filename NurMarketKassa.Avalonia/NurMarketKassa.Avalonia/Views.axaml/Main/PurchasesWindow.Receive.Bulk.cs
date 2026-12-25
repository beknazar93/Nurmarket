using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-12-25 (сравнение с UMAG, раздел 6, п. 4; модуль Маркетплейса «Закупки»): массовые действия в «Приёме товара» — галочка у строки, «выбрать все» в шапке
// и панель над строками: число → «= Цена продажи» / «= Наценка %», «Прежняя цена», «Ценники выбранным», «Отменить», «Снять выбор».
// Цены меняет ReceivingBulkActions тем же кодом, что ручной ввод в ячейку; «Отменить» — снимок строк до действия (до «Оприходовать»).
// Модуль выключен — ни галочек, ни панели: приёмка как раньше.
public partial class PurchasesWindow
{
    /// <summary>Отметки строк и элементы панели одной открытой приёмки.</summary>
    private sealed class ReceiveBulkState
    {
        public readonly HashSet<ReceivingLineVm> Checked = new();
        public readonly Stack<ReceivingBulkUndo> Undo = new();
        public Border Bar = null!;
        public TextBlock Count = null!;
        public TextBox Value = null!;
        public Button UndoButton = null!, Labels = null!;
        public CheckBox? All;
        public bool Syncing;
    }

    private static List<ReceivingLineVm> ReceiveBulkSelected(ReceiveState s) => s.Lines.Where(s.Bulk.Checked.Contains).ToList();

    /// <summary>Панель действий над строками таблицы (скрыта, пока ничего не отмечено или модуль выключен).</summary>
    private Control ReceiveBulkBuildBar(ReceiveState s)
    {
        var b = s.Bulk;
        Button Make(Button button, string name, string tip)
        {
            button.Name = name;
            button.MinHeight = 44;
            button.Height = double.NaN;
            button.Padding = new Thickness(12, 4);
            button.Margin = new Thickness(0, 0, 8, 6);
            button.VerticalAlignment = VerticalAlignment.Center;
            Avalonia.Automation.AutomationProperties.SetName(button, tip);
            ToolTip.SetTip(button, tip);
            return button;
        }

        b.Count = new ThemedText("NurFontCaption") { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 6) };
        Use(b.Count, TextBlock.ForegroundProperty, "BrushText");
        b.Value = new TextBox
        {
            Name = "ReceiveBulkValue", Width = 110, MinHeight = 44, Margin = new Thickness(0, 0, 8, 6), VerticalContentAlignment = VerticalAlignment.Center,
            Watermark = T("Число", "Сан", "Number", "Sayı", "Son"), MaxLength = 12,
        };
        Avalonia.Automation.AutomationProperties.SetName(b.Value, T("Цена или наценка для выбранных", "Тандалгандар үчүн баа же кошумча", "Price or markup for the selected", "Seçilenler için fiyat veya kâr", "Tanlanganlar uchun narx yoki ustama"));
        var price = Make(UiKit.Ghost(this, T("= Цена продажи", "= Сатуу баасы", "= Sale price", "= Satış fiyatı", "= Sotuv narxi")), "ReceiveBulkPrice",
            T("Задать выбранным товарам эту цену продажи", "Тандалган товарларга ушул сатуу баасын коюу", "Set this sale price for the selected products", "Seçilen ürünlere bu satış fiyatını ver", "Tanlangan mahsulotlarga shu sotuv narxini qo'yish"));
        price.Click += (_, _) => ReceiveBulkApply(s, lines => ReceivingBulkActions.SetSalePrice(lines, b.Value.Text), needsValue: true);
        var markup = Make(UiKit.Ghost(this, T("= Наценка %", "= Кошумча %", "= Markup %", "= Kâr %", "= Ustama %")), "ReceiveBulkMarkup",
            T("Пересчитать цену продажи выбранных товаров по этой наценке от цены закупки", "Тандалган товарлардын сатуу баасын сатып алуу баасынан ушул кошумча боюнча кайра эсептөө",
                "Recalculate the sale price of the selected products with this markup over the purchase price", "Seçilen ürünlerin satış fiyatını alış fiyatı üzerinden bu kâr oranıyla yeniden hesapla",
                "Tanlangan mahsulotlarning sotuv narxini xarid narxidan shu ustama bo'yicha qayta hisoblash"));
        markup.Click += (_, _) => ReceiveBulkApply(s, lines => ReceivingBulkActions.SetMarkup(lines, b.Value.Text), needsValue: true);
        var previous = Make(UiKit.Ghost(this, T("Прежняя цена", "Мурунку баа", "Previous price", "Önceki fiyat", "Avvalgi narx")), "ReceiveBulkPrevious",
            T("Вернуть выбранным товарам цену продажи, которая была до этого прихода", "Тандалган товарларга бул кирешеге чейинки сатуу баасын кайтаруу",
                "Restore the sale price the selected products had before this receipt", "Seçilen ürünlere bu girişten önceki satış fiyatını geri ver",
                "Tanlangan mahsulotlarga shu kirimdan oldingi sotuv narxini qaytarish"));
        previous.Click += (_, _) => ReceiveBulkApply(s, ReceivingBulkActions.RestorePreviousSale, needsValue: false);
        b.Labels = Make(UiKit.Ghost(this, T("🏷 Ценники выбранным", "🏷 Тандалгандарга баа белгилери", "🏷 Tags for selected", "🏷 Seçilenlere etiket", "🏷 Tanlanganlarga yorliq")), "ReceiveBulkLabels",
            T("Напечатать ценники только на выбранные товары", "Тандалган товарларга гана баа белгилерин басып чыгаруу", "Print price tags only for the selected products", "Yalnızca seçilen ürünlere fiyat etiketi yazdır",
                "Faqat tanlangan mahsulotlarga narx yorlig'ini chop etish"));
        b.Labels.IsVisible = ReceiptLabelsUi.Supported; // в Android-кассе печати этикеток нет
        b.Labels.Click += async (_, _) => await ReceivePrintLabelsAsync(s, ReceiveBulkSelected(s)).ConfigureAwait(true);
        b.UndoButton = Make(UiKit.Ghost(this, T("↶ Отменить", "↶ Жокко чыгаруу", "↶ Undo", "↶ Geri al", "↶ Bekor qilish")), "ReceiveBulkUndo",
            T("Вернуть цены, какими они были до последнего массового действия", "Бааларды акыркы массалык аракетке чейинкидей кайтаруу", "Restore the prices as they were before the last bulk action",
                "Fiyatları son toplu işlemden önceki hâline getir", "Narxlarni oxirgi ommaviy amaldan oldingi holatiga qaytarish"));
        b.UndoButton.Click += (_, _) => ReceiveBulkUndoLast(s);
        var clear = Make(UiKit.Ghost(this, T("Снять выбор", "Тандоону алуу", "Clear selection", "Seçimi kaldır", "Tanlovni olib tashlash")), "ReceiveBulkClear",
            T("Снять галочки со всех строк", "Бардык саптардан белгини алуу", "Untick all lines", "Tüm satırların işaretini kaldır", "Barcha qatorlardan belgini olib tashlash"));
        clear.Click += (_, _) =>
        {
            b.Checked.Clear();
            ReceiveRender();
        };
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Children = { b.Count, b.Value, price, markup, previous, b.Labels, b.UndoButton, clear } };
        b.Bar = new Border { Name = "ReceiveBulkBar", Padding = new Thickness(14, 8, 8, 2), BorderThickness = new Thickness(0, 0, 0, 1), Child = wrap, IsVisible = false };
        Use(b.Bar, Border.BackgroundProperty, "BrushPanelSoft");
        Use(b.Bar, Border.BorderBrushProperty, "BrushBorder");
        return b.Bar;
    }

    /// <summary>Шапка колонки «Товар»: модуль включён — «выбрать все» и подпись; иначе — прежняя подпись.</summary>
    private Control ReceiveBulkHeader(ReceiveState s, TextBlock title)
    {
        if (!ReceivingBulkFeature.IsAvailable || s.Lines.Count == 0)
        {
            s.Bulk.All = null;
            return title;
        }
        var all = new CheckBox { Name = "ReceiveBulkAll", Width = 40, MinWidth = 40, MinHeight = 40, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(all, T("Выбрать все строки", "Бардык саптарды тандоо", "Select all lines", "Tüm satırları seç", "Barcha qatorlarni tanlash"));
        ToolTip.SetTip(all, T("Выбрать все", "Баарын тандоо", "Select all", "Tümünü seç", "Hammasini tanlash"));
        s.Bulk.All = all;
        all.IsCheckedChanged += (_, _) =>
        {
            if (s.Bulk.Syncing)
                return;
            if (all.IsChecked == true)
                foreach (var line in s.Lines)
                    s.Bulk.Checked.Add(line);
            else
                s.Bulk.Checked.Clear();
            ReceiveRender();
        };
        title.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(title, 1);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { all, title } };
        return grid;
    }

    /// <summary>Галочка строки; null — модуль выключен (строка без галочки, как раньше).</summary>
    private CheckBox? ReceiveBulkRowCheck(ReceiveState s, ReceivingLineVm line)
    {
        if (!ReceivingBulkFeature.IsAvailable)
            return null;
        var check = new CheckBox
        {
            IsChecked = s.Bulk.Checked.Contains(line), Width = 40, MinWidth = 40, MinHeight = 40, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Top, Tag = "rcv-bulk-check",
        };
        Avalonia.Automation.AutomationProperties.SetName(check, T("Выбрать", "Тандоо", "Select", "Seç", "Tanlash") + " " + line.ProductName);
        check.IsCheckedChanged += (_, _) =>
        {
            if (check.IsChecked == true)
                s.Bulk.Checked.Add(line);
            else
                s.Bulk.Checked.Remove(line);
            ReceiveBulkRefresh(s);
        };
        return check;
    }

    /// <summary>Число выбранных, видимость панели и «выбрать все» (вызывается при каждом обновлении приёмки).</summary>
    private void ReceiveBulkRefresh(ReceiveState s)
    {
        var b = s.Bulk;
        if (b.Bar is null)
            return;
        b.Checked.RemoveWhere(l => !s.Lines.Contains(l)); // убранные строки из выбора выпадают
        var n = b.Checked.Count;
        b.Bar.IsVisible = ReceivingBulkFeature.IsAvailable && n > 0;
        b.Count.Text = T($"Выбрано: {n} из {s.Lines.Count}", $"Тандалды: {n} / {s.Lines.Count}", $"Selected: {n} of {s.Lines.Count}", $"Seçili: {n} / {s.Lines.Count}", $"Tanlandi: {n} / {s.Lines.Count}");
        b.UndoButton.IsVisible = b.Undo.Count > 0;
        if (b.All is { } all)
        {
            b.Syncing = true;
            try { all.IsChecked = n > 0 && n == s.Lines.Count; }
            finally { b.Syncing = false; }
        }
    }

    /// <summary>Массовое действие над выбранными: снимок для «Отменить», само действие, итог в плашке приёмки.</summary>
    private void ReceiveBulkApply(ReceiveState s, Func<IReadOnlyList<ReceivingLineVm>, ReceivingBulkActions.Result> action, bool needsValue)
    {
        if (_receive != s)
            return;
        var lines = ReceiveBulkSelected(s);
        if (lines.Count == 0)
            return;
        if (needsValue && string.IsNullOrWhiteSpace(s.Bulk.Value.Text))
        {
            ReceiveMessage(T("Введите число в поле слева от кнопки.", "Баскычтын сол жагындагы талаага сан жазыңыз.", "Enter a number in the field to the left of the button.", "Düğmenin solundaki alana bir sayı girin.", "Tugmaning chap tomonidagi maydonga son kiriting."), warning: true);
            s.Bulk.Value.Focus();
            return;
        }
        var undo = ReceivingBulkActions.Capture(lines);
        var result = action(lines);
        if (result.Changed > 0)
            s.Bulk.Undo.Push(undo);
        PosLogger.Log($"Приём товара: массовое действие над {lines.Count} строками — изменено {result.Changed}, пропущено {result.Skipped}.", "UI");
        ReceiveMessage(ReceivingBulkActions.ResultText(result), warning: result.Changed == 0, notice: result.Changed > 0);
        ReceiveRefresh();
    }

    /// <summary>«Отменить» — строки последнего массового действия возвращаются к снимку.</summary>
    private void ReceiveBulkUndoLast(ReceiveState s)
    {
        if (_receive != s || s.Bulk.Undo.Count == 0)
            return;
        var undo = s.Bulk.Undo.Pop();
        ReceivingBulkActions.Restore(undo);
        PosLogger.Log($"Приём товара: массовое действие отменено ({undo.Count} строк).", "UI");
        ReceiveMessage(T("Отменено: цены вернулись к прежним.", "Жокко чыгарылды: баалар мурункусуна кайтты.", "Undone: the prices are back as they were.", "Geri alındı: fiyatlar önceki hâline döndü.", "Bekor qilindi: narxlar avvalgi holatiga qaytdi."), notice: true);
        ReceiveRefresh();
    }
}
