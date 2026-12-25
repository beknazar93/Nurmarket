using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-12, жалоба владельца с настоящего Sunmi T2 Mini («касса не видит табло цены»: в «Табло цены» стояло «COM-портов не найдено… Табло подключено по USB?»,
/// а у T2 mini встроенный экран покупателя 128×40 — не COM, им управляет служба принтера Sunmi). Карточка вверху раздела «Табло цены» ТОЛЬКО на аппарате Sunmi:
/// состояние встроенного экрана («подключён» / «не отвечает» / «выключен»), переключатель, кнопка «Тест» (две строки «Тест экрана / Итого» через SunmiLcdService, в фоне)
/// и кнопка, раскрывающая прежний блок COM-табло («Внешнее табло по COM/USB») — он свёрнут, чтобы не пугать «COM-портов не найдено». Вне Sunmi карточка скрыта,
/// COM-блок виден как раньше. Показ идёт в фоновом потоке службы — интерфейс службу не ждёт.</summary>
public sealed class SunmiLcdSettingsCard : Border
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    protected override Type StyleKeyOverride => typeof(Border);

    public CheckBox Toggle { get; }
    public TextBlock StatusText { get; }
    public Button TestButton { get; }
    public Button ExternalButton { get; }
    public TextBlock ResultText { get; }
    public Border ResultBlock { get; }

    private readonly TextBlock _title;
    private readonly TextBlock _hint;
    private bool _syncing;
    private bool _checking;
    private bool? _externalOpen;

    /// <summary>Прежний блок «Дисплей цены покупателя» (COM/USB): на Sunmi свёрнут под кнопкой «Внешнее табло по COM/USB». Ставит страница «Весы».</summary>
    public Control? ExternalCard { get; set; }

    public SunmiLcdSettingsCard()
    {
        Classes.Add("SettingsCard");
        Padding = new Thickness(16);

        _title = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _title.Bind(TextBlock.ForegroundProperty, _title.GetResourceObservable("BrushText"));
        Toggle = new CheckBox { Name = "SunmiLcdToggle", Classes = { "ToggleSwitch" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(_title, 1);
        header.Children.Add(Toggle);
        header.Children.Add(_title);

        StatusText = new ThemedText("NurFontBody") { Name = "SunmiLcdStatus", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        _hint = new TextBlock { FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
        _hint.Bind(TextBlock.ForegroundProperty, _hint.GetResourceObservable("BrushTextSoft"));

        TestButton = new Button { Name = "SunmiLcdTestButton", Classes = { "ScaleGoldButton" }, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 8) };
        ExternalButton = new Button { Name = "SunmiLcdExternalButton", Classes = { "ScaleGoldButton" }, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(TestButton);
        buttons.Children.Add(ExternalButton);

        ResultText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5 };
        ResultText.Bind(TextBlock.ForegroundProperty, ResultText.GetResourceObservable("BrushText"));
        ResultBlock = new Border { Classes = { "AlertBlock" }, IsVisible = false, Padding = new Thickness(10), CornerRadius = new CornerRadius(6), Child = ResultText };

        Child = new StackPanel { Spacing = 10, Children = { header, StatusText, _hint, buttons, ResultBlock } };

        Toggle.IsCheckedChanged += (_, _) =>
        {
            if (_syncing)
                return;
            SunmiLcdService.SetEnabled(Toggle.IsChecked == true);
            ResultBlock.IsVisible = false;
            if (Toggle.IsChecked == true)
                StartCheck();
            RefreshStatus();
        };
        TestButton.Click += async (_, _) => await RunTestAsync();
        ExternalButton.Click += (_, _) =>
        {
            _externalOpen = !(_externalOpen ?? ExternalCard?.IsVisible ?? true);
            ApplyExternal();
        };

        RefreshTexts();
        UpdateVisibility();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SunmiLcdService.StatusChanged += OnServiceStatusChanged;
        Refresh();
        if (IsVisible && SunmiLcdService.IsEnabled && SunmiLcdService.LastShowOk is null)
            StartCheck(); // связь с экраном проверяем при открытии страницы — в фоне
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SunmiLcdService.StatusChanged -= OnServiceStatusChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnServiceStatusChanged() => Dispatcher.UIThread.Post(Refresh);

    /// <summary>Перечитывает аппарат и настройку (страницу могли открыть до того, как Android поставил порт).</summary>
    public void Refresh()
    {
        UpdateVisibility();
        RefreshTexts();
        _syncing = true;
        try { Toggle.IsChecked = SunmiLcdService.IsEnabled; }
        finally { _syncing = false; }
        RefreshStatus();
        ApplyExternal();
    }

    private void UpdateVisibility() => IsVisible = SunmiLcdService.IsSunmiDevice;

    private void ApplyExternal()
    {
        if (ExternalCard is null)
            return;
        // Вне Sunmi блок COM-табло виден всегда; на Sunmi — свёрнут, пока владелец не раскроет (или уже включал COM-табло).
        ExternalCard.IsVisible = !IsVisible || (_externalOpen ?? UserPreferences.Instance.PoleDisplayEnabled);
        ExternalButton.Content = T("Внешнее табло по COM/USB", "COM/USB аркылуу тышкы табло", "External display via COM/USB", "COM/USB ile harici ekran", "COM/USB orqali tashqi tablo")
                                 + (ExternalCard.IsVisible ? "  ▴" : "  ▾");
    }

    private void RefreshTexts()
    {
        _title.Text = T("Встроенный экран покупателя Sunmi", "Sunmi камтылган сатып алуучу экраны", "Built-in Sunmi customer screen", "Sunmi dahili müşteri ekranı", "Sunmi o'rnatilgan xaridor ekrani");
        _hint.Text = T(
            "Маленький экран 128×40 на аппарате (не COM-табло): на нём последний товар с ценой, «Итого», сумма к оплате и сдача. Подключать ничего не нужно — он работает через службу принтера Sunmi.",
            "Аппараттагы кичинекей 128×40 экран (COM-табло эмес): акыркы товар баасы менен, «Жыйынтык», төлөнүүчү сумма жана кайтарым. Эч нерсе туташтыруунун кереги жок — ал Sunmi принтер кызматы аркылуу иштейт.",
            "The small 128×40 screen on the device (not a COM display): last item with its price, “Total”, amount to pay and change. Nothing to connect — it works through the Sunmi printer service.",
            "Cihazdaki küçük 128×40 ekran (COM ekranı değil): son ürün ve fiyatı, «Toplam», ödenecek tutar ve para üstü. Bir şey bağlamanız gerekmez — Sunmi yazıcı hizmeti üzerinden çalışır.",
            "Qurilmadagi kichik 128×40 ekran (COM-tablo emas): oxirgi mahsulot narxi bilan, «Jami», to'lov summasi va qaytim. Hech narsa ulash shart emas — u Sunmi printer xizmati orqali ishlaydi.");
        TestButton.Content = T("Тест", "Текшерүү", "Test", "Test", "Sinov");
    }

    private void RefreshStatus()
    {
        string text;
        string brush;
        if (!SunmiLcdService.IsEnabled)
        {
            text = T("○ Встроенный экран покупателя Sunmi — выключен", "○ Sunmi камтылган экраны — өчүрүлгөн", "○ Built-in Sunmi screen — off", "○ Sunmi dahili ekranı — kapalı", "○ Sunmi o'rnatilgan xaridor ekrani — o'chirilgan");
            brush = "BrushTextSoft";
        }
        else if (SunmiLcdService.LastShowOk is { } ok)
        {
            text = ok
                ? T("● Встроенный экран покупателя Sunmi — подключён", "● Sunmi камтылган экраны — туташкан", "● Built-in Sunmi customer screen — connected", "● Sunmi dahili müşteri ekranı — bağlı", "● Sunmi o'rnatilgan xaridor ekrani — ulangan")
                : T("○ Встроенный экран Sunmi не отвечает. Проверьте, что служба принтера Sunmi работает (перезагрузите аппарат); у некоторых моделей (например, T2 с большим вторым экраном) маленького экрана нет.",
                    "○ Sunmi камтылган экраны жооп бербейт. Sunmi принтер кызматы иштеп жатканын текшериңиз (аппаратты кайра иштетиңиз); айрым моделдерде (мисалы, экинчи чоң экраны бар T2) кичинекей экран жок.",
                    "○ The built-in Sunmi screen does not answer. Check that the Sunmi printer service is running (restart the device); some models (e.g. T2 with a big second display) have no small screen.",
                    "○ Sunmi dahili ekranı yanıt vermiyor. Sunmi yazıcı hizmetinin çalıştığını kontrol edin (cihazı yeniden başlatın); bazı modellerde (ör. büyük ikinci ekranlı T2) küçük ekran yoktur.",
                    "○ Sunmi o'rnatilgan ekrani javob bermayapti. Sunmi printer xizmati ishlayotganini tekshiring (qurilmani qayta ishga tushiring); ba'zi modellarda (masalan, katta ikkinchi ekranli T2) kichik ekran yo'q.");
            brush = ok ? "BrushUiStatusOk" : "BrushWarning";
        }
        else
        {
            text = T("● Встроенный экран покупателя Sunmi — проверяется…", "● Sunmi камтылган экраны — текшерилүүдө…", "● Built-in Sunmi customer screen — checking…", "● Sunmi dahili müşteri ekranı — kontrol ediliyor…", "● Sunmi o'rnatilgan xaridor ekrani — tekshirilmoqda…");
            brush = "BrushTextSoft";
        }
        StatusText.Text = text;
        StatusText.Bind(TextBlock.ForegroundProperty, StatusText.GetResourceObservable(brush));
        TestButton.IsEnabled = !_checking;
    }

    private void StartCheck()
    {
        if (_checking)
            return;
        _ = Task.Run(async () =>
        {
            try { await SunmiLcdService.CheckAsync().ConfigureAwait(false); }
            catch (Exception ex) { PosLogger.Log($"Sunmi LCD: проверка из настроек — {ex.Message}", "CUSTOMER_DISPLAY"); }
        });
    }

    private async Task RunTestAsync()
    {
        if (_checking)
            return;
        _checking = true;
        TestButton.IsEnabled = false;
        ShowResult(T("Отправляю на экран…", "Экранга жөнөтүлүүдө…", "Sending to the screen…", "Ekrana gönderiliyor…", "Ekranga yuborilmoqda…"), false);
        var ok = false;
        try { ok = await SunmiLcdService.TestAsync(); }
        catch (Exception ex) { PosLogger.Log($"Sunmi LCD: тест из настроек — {ex.Message}", "CUSTOMER_DISPLAY"); }
        _checking = false;
        ShowResult(ok
            ? T("Отправлено — посмотрите на маленький экран: «Тест экрана» и «Итого». Через несколько секунд вернётся обычное содержимое.",
                "Жөнөтүлдү — кичинекей экранды караңыз: «Экранды текшерүү» жана «Жыйынтык». Бир нече секундадан кийин адаттагы мазмун кайтат.",
                "Sent — look at the small screen: “Screen test” and “Total”. It returns to normal in a few seconds.",
                "Gönderildi — küçük ekrana bakın: «Ekran testi» ve «Toplam». Birkaç saniye sonra olağan içeriğe döner.",
                "Yuborildi — kichik ekranga qarang: «Ekran sinovi» va «Jami». Bir necha soniyadan keyin odatdagi mazmun qaytadi.")
            : T("Экран не ответил. Служба принтера Sunmi не запущена или у этой модели нет маленького экрана. Перезагрузите аппарат и повторите.",
                "Экран жооп берген жок. Sunmi принтер кызматы иштебейт же бул моделде кичинекей экран жок. Аппаратты кайра иштетип, кайталаңыз.",
                "The screen did not answer. The Sunmi printer service is not running or this model has no small screen. Restart the device and try again.",
                "Ekran yanıt vermedi. Sunmi yazıcı hizmeti çalışmıyor ya da bu modelde küçük ekran yok. Cihazı yeniden başlatıp tekrar deneyin.",
                "Ekran javob bermadi. Sunmi printer xizmati ishlamayapti yoki bu modelda kichik ekran yo'q. Qurilmani qayta ishga tushirib, qayta urinib ko'ring."), !ok);
        RefreshStatus();
    }

    private void ShowResult(string message, bool isError)
    {
        ResultBlock.IsVisible = true;
        ResultText.Text = message;
        ResultBlock.Bind(BackgroundProperty, ResultBlock.GetResourceObservable(isError ? "BrushWarningSoft" : "BrushSuccessSoft"));
        ResultBlock.Bind(BorderBrushProperty, ResultBlock.GetResourceObservable(isError ? "BrushWarning" : "BrushUiStatusOk"));
    }
}
