using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов»): карточка «Камера как сканер» в «Принтер и печать» (Windows):
/// когда показывать кнопку камеры в чеке, поиске, карточке товара и на складе — «Сама» (по умолчанию: только если камера найдена), «Всегда», «Никогда»;
/// строка «камера найдена / не найдена» и кнопка «Проверить камеру» (открывает окно сканера и показывает считанный код). Хранится в UserPreferences.CameraScanButtonMode
/// на этом компьютере, срабатывает сразу. Карточка есть только там, где камера-сканер установлен (Windows).</summary>
public sealed class CameraScanSettingsCard : Border
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>Выбор показа кнопки (для проверки).</summary>
    public ComboBox ModeBox { get; }
    public TextBlock StateText { get; } = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Name = "CameraScanStateText" };
    public Button TestButton { get; }
    private bool _suppress;

    public CameraScanSettingsCard()
    {
        Classes.Add("SettingsCard");
        Classes.Add(PosSettingsWindow.ImmediateSettingClass); // выбор применяется сразу — закрытие окна не спрашивает про несохранённое
        Padding = new Thickness(16);
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new ThemedText("NurFontBody") { Text = T("Камера как сканер", "Камера сканер катары", "Camera as a scanner", "Kamera tarayıcı olarak", "Kamera skaner sifatida"), Classes = { "SettingsCardTitle" } });

        var hint = new ThemedText("NurFontCaption")
        {
            Text = T("Кнопка с камерой в чеке, в поиске товара, в карточке товара и на складе открывает окно «Сканер камерой»: наведите веб-камеру или встроенную камеру на штрихкод или QR — код считается так же, как со сканера. Интернет не нужен.",
                "Чекте, товар издөөдө, товардын карточкасында жана кампада камера баскычы «Камера сканери» терезесин ачат: веб-камераны же камераны штрихкодго же QR-кодго багыттаңыз — код сканердегидей эле окулат. Интернет керек эмес.",
                "The camera button in the receipt, product search, product card and warehouse opens the “Camera scanner” window: point a webcam or the built-in camera at a barcode or QR code — the code is read just like from a scanner. No internet needed.",
                "Fişte, ürün aramasında, ürün kartında ve depoda kamera düğmesi «Kamera tarayıcı» penceresini açar: web kamerasını veya yerleşik kamerayı barkoda ya da QR koda doğrultun — kod tarayıcıdaki gibi okunur. İnternet gerekmez.",
                "Chekda, tovar qidiruvida, tovar kartasida va omborda kamera tugmasi «Kamera skaneri» oynasini ochadi: veb-kamera yoki o'rnatilgan kamerani shtrix-kod yoki QR-kodga qarating — kod skanerdagidek o'qiladi. Internet kerak emas."),
            TextWrapping = TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(hint);

        var label = new ThemedText("NurFontBody")
        {
            Text = T("Кнопка камеры", "Камера баскычы", "Camera button", "Kamera düğmesi", "Kamera tugmasi"),
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushText"));
        ModeBox = SectionCards.Field(new ComboBox { Name = "CameraScanModeBox", MinWidth = 220 });
        ModeBox.ItemsSource = new[]
        {
            T("Сама (если камера найдена)", "Өзү (камера табылса)", "Automatic (if a camera is found)", "Otomatik (kamera bulunursa)", "O'zi (kamera topilsa)"),
            T("Всегда", "Дайыма", "Always", "Her zaman", "Doim"),
            T("Никогда", "Эч качан", "Never", "Hiçbir zaman", "Hech qachon"),
        };
        Avalonia.Automation.AutomationProperties.SetName(ModeBox, label.Text);
        Avalonia.Automation.AutomationProperties.SetAutomationId(ModeBox, "camera-scan-mode");
        Grid.SetColumn(ModeBox, 1);
        stack.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { label, ModeBox } });

        StateText.Bind(TextBlock.ForegroundProperty, StateText.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(StateText);

        TestButton = new Button { Content = T("Проверить камеру", "Камераны текшерүү", "Test the camera", "Kamerayı dene", "Kamerani tekshirish"), HorizontalAlignment = HorizontalAlignment.Left };
        TestButton.Classes.Add("btn-secondary");
        Avalonia.Automation.AutomationProperties.SetName(TestButton, TestButton.Content.ToString());
        Avalonia.Automation.AutomationProperties.SetAutomationId(TestButton, "camera-scan-test");
        TestButton.Click += async (_, _) => await TestAsync();
        stack.Children.Add(TestButton);
        Child = stack;

        _suppress = true;
        ModeBox.SelectedIndex = Math.Clamp(UserPreferences.Instance.CameraScanButtonMode, 0, 2);
        _suppress = false;
        RefreshState();

        ModeBox.SelectionChanged += (_, _) =>
        {
            if (_suppress || ModeBox.SelectedIndex < 0)
                return;
            UserPreferences.Instance.CameraScanButtonMode = ModeBox.SelectedIndex;
            try { UserPreferences.Instance.SaveToDisk(); }
            catch (Exception ex) { PosLogger.Log($"Настройка «Камера как сканер» не сохранена: {ex.Message}", "WARNING"); }
            CameraScanUi.Instance.Refresh();
            RefreshState();
        };
    }

    private void RefreshState()
    {
        bool? found = null;
        try { found = CameraScan.DevicePresentProbe?.Invoke(); }
        catch { /* проверка не удалась — строку не показываем */ }
        StateText.Text = found switch
        {
            true => T("В компьютере найдена камера.", "Компьютерде камера табылды.", "A camera was found in this computer.", "Bilgisayarda kamera bulundu.", "Kompyuterda kamera topildi."),
            false => T("Камера в компьютере не найдена: подключите веб-камеру или выберите «Всегда».", "Компьютерде камера табылган жок: веб-камераны туташтырыңыз же «Дайыма» тандаңыз.",
                "No camera found in this computer: connect a webcam or choose “Always”.", "Bilgisayarda kamera bulunamadı: bir web kamerası bağlayın veya «Her zaman»ı seçin.", "Kompyuterda kamera topilmadi: veb-kamerani ulang yoki «Doim»ni tanlang."),
            _ => "",
        };
        StateText.IsVisible = StateText.Text.Length > 0;
    }

    private async Task TestAsync()
    {
        TestButton.IsEnabled = false;
        try
        {
            var code = await CameraScan.ScanCodeAsync().ConfigureAwait(true);
            StateText.Text = code is null
                ? T("Код не считан.", "Код окулган жок.", "No code was read.", "Kod okunmadı.", "Kod o'qilmadi.")
                : T("Считан код: ", "Окулган код: ", "Code read: ", "Okunan kod: ", "O'qilgan kod: ") + code;
            StateText.IsVisible = true;
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }
}
