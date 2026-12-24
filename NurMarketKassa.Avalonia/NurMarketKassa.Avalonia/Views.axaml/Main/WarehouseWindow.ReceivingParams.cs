using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-11 (владелец, снимки «Склад → Приёмка»: «верхние настройки и параметры должны скрываться, а показываться по нажатию; список товаров очень маленький»):
/// сверху остаётся ОДИН ряд — поле скана, количество, «Выбрать из списка», «+ Новый товар», поставщик (кнопка, «＋», «Оплачено сразу / В долг») и «Параметры ▾».
/// Всё остальное (наценка для всех, «Сразу к скану», способ приёма и «Ко всем строкам», загрузка накладной, «Действия над отмеченными», «Убрать», «Наценка…», «Очистить список»,
/// «Ценники», «Подробнее», товары поставщика) лежит в раскрывающейся панели под рядом. Раскрыта/скрыта — в receiving-view.json этого ПК (<see cref="ReceivingViewPrefs.ParamsOpen"/>), по умолчанию скрыта.
/// Если в скрытой панели включено нестандартное (наценка для всех, способ не «В штуках», «Сразу к скану»), на кнопке — значок с числом. Элементы остаются в окне (только в скрытой панели),
/// поэтому F4 и остальные клавиши работают при скрытой панели. Сам расчёт, наценки и проведение прихода не менялись.</summary>
public partial class WarehouseWindow
{
    private Border? _rcvParamsPanel;
    private WrapPanel? _rcvParamsWrap;
    private Button? _rcvParamsButton;
    private TextBlock? _rcvParamsText;
    private Border? _rcvParamsBadge;
    private TextBlock? _rcvParamsBadgeText;
    private TextBlock? _rcvKeysHint;

    /// <summary>Панель «Параметры» раскрыта.</summary>
    internal bool ReceivingParamsOpen => _rcvParamsPanel?.IsVisible == true;

    private static string ParamsLabel => Tr.T("Параметры", "Параметрлер", "Options", "Seçenekler", "Parametrlar");

    /// <summary>Подключение (из InitReceivingKeys, после InitReceivingPackBar): переезд элементов в панель и кнопка «Параметры ▾».</summary>
    private void InitReceivingParams()
    {
        if (_rcvParamsPanel is not null || ReceivingToolsWrap.Parent is not Grid root)
            return;
        var wrap = _rcvParamsWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        var panel = _rcvParamsPanel = new Border { Padding = new Thickness(12, 8, 12, 2), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), IsVisible = false, Child = wrap, Name = "ReceivingParamsPanel" };
        panel.Bind(Border.BackgroundProperty, panel.GetResourceObservable("BrushPanelSoft"));
        panel.Bind(Border.BorderBrushProperty, panel.GetResourceObservable("BrushBorder"));
        Grid.SetRow(panel, 1);
        root.Children.Add(panel);

        static void MoveTo(Control control, Panel target)
        {
            if (control.Parent is Panel parent && !ReferenceEquals(parent, target))
                parent.Children.Remove(control);
            if (!target.Children.Contains(control))
                target.Children.Add(control);
        }

        // Ряд «Поставщик» уходит наверх, в один ряд со сканом: кнопка выбора, «＋», «Оплачено сразу / В долг» (видно, когда поставщик выбран). Подпись «Поставщик» не нужна — на кнопке написано «Без поставщика».
        if (ReceivingSupplierWrap.Children.OfType<TextBlock>().FirstOrDefault() is { } supplierCaption)
            supplierCaption.IsVisible = false;
        MoveTo(ReceivingSupplierButton, ReceivingToolsWrap);
        MoveTo(ReceivingNewSupplierButton, ReceivingToolsWrap);
        if (ReceivingPaidRadio.Parent?.Parent is Border segment)
            MoveTo(segment, ReceivingToolsWrap);

        // В панель: всё остальное.
        var items = new List<Control>
        {
            ReceivingMarkupGroup, ReceivingFastNextCheck,
        };
        if (_rcvPackBar is { } bar)
            items.Add(bar.Host);
        if (ReceivingInvoiceImportButton.Parent is not null) // в кассе без переноса данных кнопка снята ещё в InitInvoiceImport — не возвращаем
            items.Add(ReceivingInvoiceImportButton);
        items.AddRange(new Control[] { _bulkOpsToggle, ReceivingSupplierProductsButton, ReceivingRemoveButton, ReceivingMarkupButton, ReceivingClearButton, ReceivingOpenLabelsButton });
        if (_rcvDetailsButton is { } details)
            items.Add(details);
        foreach (var c in items)
        {
            MoveTo(c, wrap);
            c.Margin = new Thickness(0, 0, 10, 8);
        }
        ReceivingMarkupGroup.VerticalAlignment = VerticalAlignment.Center;
        ReceivingFastNextCheck.VerticalAlignment = VerticalAlignment.Center;
        // Подсказка «Как работает…» — последней строкой панели (в одну строку с обрезкой, полный текст — подсказкой поля скана).
        ReceivingHintText.Margin = new Thickness(0, 0, 0, 8);
        ReceivingHintText.MaxWidth = 640;
        MoveTo(ReceivingHintText, wrap);

        // Кнопка «Параметры ▾» — последней в верхнем ряду; фокус не берёт (Enter сканера не должен её нажимать).
        _rcvParamsText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        _rcvParamsBadgeText = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _rcvParamsBadgeText.Bind(TextBlock.ForegroundProperty, _rcvParamsBadgeText.GetResourceObservable("BrushAccentForeground"));
        _rcvParamsBadge = new Border { MinWidth = 18, Height = 18, CornerRadius = new CornerRadius(9), Padding = new Thickness(5, 0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Child = _rcvParamsBadgeText };
        _rcvParamsBadge.Bind(Border.BackgroundProperty, _rcvParamsBadge.GetResourceObservable("BrushAccent"));
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _rcvParamsText, _rcvParamsBadge } };
        _rcvParamsButton = new Button { Name = "ReceivingParamsButton", MinHeight = 44, Focusable = false, Content = content, VerticalContentAlignment = VerticalAlignment.Center };
        _rcvParamsButton.Classes.Add("SecondaryButton");
        _rcvParamsButton.Click += (_, _) => SetReceivingParamsOpen(!ReceivingParamsOpen, remember: true);
        ReceivingToolsWrap.Children.Add(_rcvParamsButton);
        SetReceivingParamsOpen(ReceivingViewPrefs.ParamsOpen, remember: false);

        // Верхний ряд — одна строка и на окне ~1000 px: поле скана и кнопка поставщика сужаются (в WrapPanel сами они не сжимаются).
        ReceivingToolsWrap.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 1060;
            var scanWidth = narrow ? 206 : 270;
            if (ReceivingScanBox.Width != scanWidth)
                ReceivingScanBox.Width = scanWidth;
            var supplierWidth = narrow ? 138 : 170;
            if (ReceivingSupplierButton.Width != supplierWidth)
                ReceivingSupplierButton.Width = supplierWidth;
        };

        // Значок «включено нестандартное»: наценка для всех, способ приёма, «Сразу к скану».
        ReceivingMarkupBox.TextChanged += (_, _) => RefreshReceivingParamsBadge();
        ReceivingFastNextCheck.IsCheckedChanged += (_, _) => RefreshReceivingParamsBadge();
        if (_rcvPackBar is { } packBar)
            packBar.Synced += RefreshReceivingParamsBadge;
        RefreshReceivingParamsBadge();
        ApplyReceivingParamsGates();
        InitReceivingCarcassSplit(); // 2026-12-12: кнопка «Туша» (разделить на категории; список туш — в её окне) в панели «Параметры» (модуль «Выход мяса»)
        InitReceivingCarcassCreate(); // 2026-12-20: кнопка «Новая туша» (создаёт тушу на сервере; модуль «Учёт мяса по тушам» и право)
    }

    /// <summary>2026-12-11 (решение владельца): раскладка «Приёмки» — для всех тарифов, но платные пункты на «Старте» («Мини», «Своё») без купленного модуля СКРЫТЫ (не с замком): загрузка накладной из файла
    /// (перенос данных, <see cref="PaidTool.DataTransfer"/>), «Ценники» (этикетки и весы / «Склад Pro», <see cref="PaidTool.WhBarcodes"/>) и «Срок годности и партия» в строке (<see cref="PaidTool.WhExpiry"/>, stock_pro).
    /// «Стандарт» и программа владельца — всё как было (PaidTools.IsLocked там всегда false).</summary>
    private void ApplyReceivingParamsGates()
    {
        if (ReceivingInvoiceImportButton.Parent is not null)
            ReceivingInvoiceImportButton.IsVisible = ImportAccess.Allowed && !PaidTools.IsLocked(PaidTool.DataTransfer);
        ReceivingOpenLabelsButton.IsVisible = ReceiptLabelsUi.Supported && !PaidTools.IsLocked(PaidTool.WhBarcodes);
    }

    /// <summary>Загрузка накладной из файла разрешена (кнопка, «Накладная из файла» из «Доп. функций», перетаскивание файла в окно).</summary>
    private static bool InvoiceImportOpen => ImportAccess.Allowed && !PaidTools.IsLocked(PaidTool.DataTransfer);

    /// <summary>Показать/скрыть панель; <paramref name="remember"/> — записать выбор в файл этого ПК.</summary>
    internal void SetReceivingParamsOpen(bool open, bool remember)
    {
        if (_rcvParamsPanel is null)
            return;
        _rcvParamsPanel.IsVisible = open;
        if (remember)
            ReceivingViewPrefs.SetParamsOpen(open);
        RefreshReceivingParamsBadge();
        if (open)
            Dispatcher.UIThread.Post(UpdateReceivingPackPlacement, DispatcherPriority.Background); // способ приёма измеряется, только когда панель на экране
    }

    /// <summary>Сколько нестандартного включено в панели (для значка на кнопке): общая наценка, способ приёма не «В штуках», «Сразу к скану».</summary>
    internal int ReceivingParamsNonDefaultCount()
    {
        var count = 0;
        if (ReceivingMarkupSettingsStore.Current.DefaultPercent > 0)
            count++;
        if (_rcvPackBar?.IsHighlighted == true)
            count++;
        if (ReceivingFastNextCheck.IsChecked == true)
            count++;
        return count;
    }

    private void RefreshReceivingParamsBadge()
    {
        if (_rcvParamsButton is null || _rcvParamsText is null || _rcvParamsBadge is null || _rcvParamsBadgeText is null)
            return;
        var count = ReceivingParamsNonDefaultCount();
        _rcvParamsText.Text = ParamsLabel + (ReceivingParamsOpen ? " ▴" : " ▾");
        _rcvParamsBadge.IsVisible = count > 0;
        _rcvParamsBadgeText.Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var name = ParamsLabel + (count > 0 ? $" ({count})" : "");
        Avalonia.Automation.AutomationProperties.SetName(_rcvParamsButton, name);
        ToolTip.SetTip(_rcvParamsButton, count > 0
            ? Tr.T($"Наценка для всех, способ приёма, загрузка накладной и другое. Включено нестандартного: {count}.", $"Баары үчүн кошумча, кабыл алуу ыкмасы, накладнойду жүктөө жана башкалар. Стандарттан башкасы күйгүзүлгөн: {count}.",
                $"Markup for all, receive mode, invoice import and more. Non-default settings on: {count}.", $"Hepsi için kâr, kabul yolu, fatura yükleme ve daha fazlası. Varsayılan dışı açık: {count}.",
                $"Hammasi uchun ustama, qabul usuli, nakladnoyni yuklash va boshqalar. Standartdan boshqasi yoqilgan: {count}.")
            : Tr.T("Наценка для всех, способ приёма, загрузка накладной, ценники и другое.", "Баары үчүн кошумча, кабыл алуу ыкмасы, накладнойду жүктөө, баа жапкычтар жана башкалар.",
                "Markup for all, receive mode, invoice import, price tags and more.", "Hepsi için kâr, kabul yolu, fatura yükleme, fiyat etiketleri ve daha fazlası.", "Hammasi uchun ustama, qabul usuli, nakladnoyni yuklash, narx yorliqlari va boshqalar."));
    }

    /// <summary>Сенсорный режим включён для этого окна (подсказки клавиш и мелкий штрихкод под названием там не нужны).</summary>
    private bool ReceivingTouchNow() => Classes.Contains(TouchFit.TouchModeClass) || TouchFit.IsActive(this);
}
