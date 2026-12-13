using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>Кадр камеры для разбора: яркость (серый, 1 байт на пиксель, строка за строкой; значимы первые Width×Height байт — массив может быть из пула и длиннее).
/// 2026-12-13 (аудит К-2): <paramref name="Release"/> — вернуть буфер в пул, когда кадр разобран (null — буфер ничей, возвращать нечего).</summary>
public readonly record struct CameraFrame(byte[] Luma, int Width, int Height, Action? Release = null);

/// <summary>Камера из списка устройств (имя может быть пустым, пока системе не дали доступ).</summary>
public readonly record struct CameraDeviceInfo(string Id, string Name);

/// <summary>Почему камера не заработала (окно показывает понятное сообщение).</summary>
public enum CameraProblem
{
    /// <summary>Камеры нет или отключена.</summary>
    NoCamera,
    /// <summary>Доступ запрещён (настройки конфиденциальности Windows).</summary>
    Denied,
    /// <summary>Камеру занимает другая программа.</summary>
    Busy,
    /// <summary>Нет WebView2 Runtime.</summary>
    NoRuntime,
    /// <summary>Другая ошибка.</summary>
    Failed,
}

/// <summary>2026-12-12: источник кадров для окна «Сканер камерой». В Windows — WebView2Camera (страница с getUserMedia); в проверках — подмена без камеры.
/// События приходят на потоке интерфейса. Кадры идут по одному: следующий — после <see cref="RequestNextFrame"/>.</summary>
public interface ICameraScanSource : IDisposable
{
    /// <summary>Что показать в окне вместо картинки: живое видео (WebView2) или заглушка.</summary>
    Control Preview { get; }
    event Action<CameraFrame>? FrameReceived;
    /// <summary>Список камер и текущая (идентификатор).</summary>
    event Action<IReadOnlyList<CameraDeviceInfo>, string?>? DevicesChanged;
    /// <summary>Видео пошло.</summary>
    event Action? Started;
    event Action<CameraProblem, string?>? Failed;
    /// <summary>Включить камеру с этим идентификатором (пусто — первую).</summary>
    void Start(string? deviceId);
    void RequestNextFrame();
}

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов» для Windows): модальное окно «Сканер камерой» поверх кассы.
/// Живое видео и разбор кадров (ZXing, в фоне, ~6 кадров/с) — как у Android-сканера; первый уверенный код: рамка зеленеет, короткий сигнал,
/// окно закрывается и возвращает код (<see cref="Result"/>). Несколько камер — выпадающий список, выбор запоминается (UserPreferences.CameraScanDeviceId).
/// Нет камеры / доступ запрещён / нет WebView2 — сообщение и «Повторить», без падений. Закрытие окна отпускает камеру (<see cref="ICameraScanSource.Dispose"/>).</summary>
public sealed class CameraScannerWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Сигнал «считано» (ставит Windows-часть; в проверках не задан).</summary>
    public static Action? BeepAction { get; set; }

    private readonly ICameraScanSource _source;
    private readonly Action<string>? _onCode;
    private int _count;
    private string? _lastCode;
    private long _lastCodeTick;
    private readonly CameraBarcodeDecoder _decoder = new();
    private readonly ModalShell _shell;
    private readonly Border _previewFrame;
    private readonly TextBlock _status;
    private readonly TextBlock _problem;
    private readonly Border _problemBox;
    private readonly Button _retry;
    private readonly Button _close;
    private readonly ComboBox _devices;
    private readonly StackPanel _devicesRow;
    private List<CameraDeviceInfo> _deviceList = new();
    private bool _suppressDevice;
    private bool _decoding;
    private bool _done;
    private bool _closed;

    /// <summary>Считанный код; null — закрыли без кода.</summary>
    public string? Result { get; private set; }

    /// <summary>Для проверок: окно закончило (код считан).</summary>
    public bool IsDone => _done;

    public Control PreviewControl => _source.Preview;
    public TextBlock StatusText => _status;
    public TextBlock ProblemText => _problem;
    public Button RetryButton => _retry;
    public Button CloseButton => _close;
    public ComboBox DevicesBox => _devices;
    public Border PreviewFrame => _previewFrame;

    /// <param name="onCode">2026-12-13 (владелец: массовая приёмка — «сканировать подряд»): задан — окно не закрывается после кода, каждый новый код уходит в onCode (на потоке интерфейса), счётчик и вспышка; закрывает кассир кнопкой «Готово».</param>
    public CameraScannerWindow(ICameraScanSource source, Action<string>? onCode = null)
    {
        _source = source;
        _onCode = onCode;
        Title = T("Сканер камерой", "Камера сканери", "Camera scanner", "Kamera tarayıcı", "Kamera skaneri");
        SectionCards.AsModal(this, 672);

        // 2026-12-13 (аудит, шрифты на тему): размеры — из шкалы темы (NurFontBody), не зашитым числом
        _status = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("BrushTextSoft"));
        Avalonia.Automation.AutomationProperties.SetAutomationId(_status, "camera-scan-status");

        // Рамка вокруг видео: зеленеет, когда код считан (родное окно WebView2 скруглить нельзя — углы прямые).
        _previewFrame = new Border { BorderThickness = new Thickness(3), Height = 260, Child = source.Preview, Background = Brushes.Black };
        _previewFrame.Bind(Border.BorderBrushProperty, _previewFrame.GetResourceObservable("BrushBorder"));
        Avalonia.Automation.AutomationProperties.SetAutomationId(_previewFrame, "camera-scan-preview");

        _problem = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_problem, "camera-scan-problem");
        _problemBox = SectionCards.ErrorBox(this, _problem);
        _problem.IsVisible = false;

        var cameraLabel = new ThemedText("NurFontBody") { Text = T("Камера", "Камера", "Camera", "Kamera", "Kamera"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        cameraLabel.Bind(TextBlock.ForegroundProperty, cameraLabel.GetResourceObservable("BrushTextSoft"));
        _devices = SectionCards.Field(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
        Avalonia.Automation.AutomationProperties.SetAutomationId(_devices, "camera-scan-devices");
        Avalonia.Automation.AutomationProperties.SetName(_devices, cameraLabel.Text);
        Grid.SetColumn(_devices, 1);
        _devicesRow = new StackPanel { IsVisible = false };
        _devicesRow.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { cameraLabel, _devices } });
        _devices.SelectionChanged += (_, _) => OnDevicePicked();

        _close = SectionCards.Cancel(onCode is null ? T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish") : T("Готово", "Даяр", "Done", "Tamam", "Tayyor"));
        Avalonia.Automation.AutomationProperties.SetAutomationId(_close, "camera-scan-close");
        _close.Click += (_, _) => Close(null);
        _retry = SectionCards.Secondary(T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish"));
        Avalonia.Automation.AutomationProperties.SetAutomationId(_retry, "camera-scan-retry");
        _retry.IsVisible = false;
        _retry.Click += (_, _) => Restart();

        var body = new StackPanel { Spacing = 10, Children = { _devicesRow, _previewFrame, _problemBox, _status } };
        _shell = SectionCards.Shell(Title!, null, body, SectionCards.Buttons(_retry, _close));
        Content = _shell;
        SetHint(starting: true);

        source.FrameReceived += OnFrame;
        source.DevicesChanged += OnDevices;
        source.Started += OnStarted;
        source.Failed += OnFailed;

        Opened += (_, _) => Restart();
        Closing += (_, _) =>
        {
            _closed = true;
            source.FrameReceived -= OnFrame;
            source.DevicesChanged -= OnDevices;
            source.Started -= OnStarted;
            source.Failed -= OnFailed;
            try { source.Dispose(); }
            catch (Exception ex) { PosLogger.Log($"Камера-сканер: камера не освобождена ({ex.GetType().Name}).", "WARNING"); }
        };
    }

    private void SetHint(bool starting)
    {
        _status.Text = starting
            ? T("Запускаем камеру…", "Камера иштетилүүдө…", "Starting the camera…", "Kamera başlatılıyor…", "Kamera ishga tushirilmoqda…")
            : _onCode is not null
                ? T("Наводите камеру на коды по очереди — каждый добавится. Закончили — «Готово»", "Камераны коддорго кезек менен багыттаңыз — ар бири кошулат. Бүткөндө — «Даяр»", "Point the camera at the codes one by one — each is added. When finished press “Done”", "Kamerayı kodlara sırayla doğrultun — her biri eklenir. Bitince «Tamam»a basın", "Kamerani kodlarga navbat bilan qarating — har biri qo'shiladi. Tugagach «Tayyor»ni bosing")
                : T("Наведите камеру на штрихкод или QR", "Камераны штрихкодго же QR-кодго багыттаңыз", "Point the camera at a barcode or QR code", "Kamerayı barkoda veya QR koda doğrultun", "Kamerani shtrix-kod yoki QR-kodga qarating");
    }

    private void Restart()
    {
        if (_closed || _done)
            return;
        _problem.IsVisible = false;
        _retry.IsVisible = false;
        _previewFrame.IsVisible = true;
        SetHint(starting: true);
        var id = UserPreferences.Instance.CameraScanDeviceId;
        _source.Start(string.IsNullOrWhiteSpace(id) ? null : id);
    }

    private void OnStarted()
    {
        if (_closed || _done)
            return;
        SetHint(starting: false);
        _source.RequestNextFrame();
    }

    private void OnDevices(IReadOnlyList<CameraDeviceInfo> list, string? current)
    {
        if (_closed)
            return;
        _deviceList = list.ToList();
        _suppressDevice = true;
        try
        {
            _devices.ItemsSource = _deviceList.Select((d, i) => string.IsNullOrWhiteSpace(d.Name) ? T($"Камера {i + 1}", $"Камера {i + 1}", $"Camera {i + 1}", $"Kamera {i + 1}", $"Kamera {i + 1}") : d.Name).ToList();
            var index = _deviceList.FindIndex(d => d.Id == current);
            _devices.SelectedIndex = index >= 0 ? index : (_deviceList.Count > 0 ? 0 : -1);
        }
        finally
        {
            _suppressDevice = false;
        }
        _devicesRow.IsVisible = _deviceList.Count > 1;
    }

    private void OnDevicePicked()
    {
        if (_suppressDevice || _closed || _done || _devices.SelectedIndex < 0 || _devices.SelectedIndex >= _deviceList.Count)
            return;
        var id = _deviceList[_devices.SelectedIndex].Id;
        if (id == UserPreferences.Instance.CameraScanDeviceId)
            return;
        UserPreferences.Instance.CameraScanDeviceId = id; // запоминаем выбор
        try { UserPreferences.Instance.SaveToDisk(); }
        catch (Exception ex) { PosLogger.Log($"Камера-сканер: выбор камеры не сохранён: {ex.Message}", "WARNING"); }
        Restart();
    }

    private void OnFailed(CameraProblem problem, string? detail)
    {
        if (_closed || _done)
            return;
        _previewFrame.IsVisible = false;
        _devicesRow.IsVisible = false;
        _status.Text = "";
        _problem.Text = MessageFor(problem, detail);
        _problem.IsVisible = true;
        _retry.IsVisible = problem != CameraProblem.NoRuntime;
        PosLogger.Log($"Камера-сканер: {problem} ({detail}).", "WARNING");
    }

    /// <summary>Понятное сообщение для кассира (подробности — только в журнале).</summary>
    public static string MessageFor(CameraProblem problem, string? detail) => problem switch
    {
        CameraProblem.NoCamera => T("Камера не найдена. Подключите веб-камеру и нажмите «Повторить».",
            "Камера табылган жок. Веб-камераны туташтырып, «Кайталоо» баскычын басыңыз.",
            "No camera found. Connect a webcam and press “Retry”.",
            "Kamera bulunamadı. Bir web kamerası bağlayıp «Tekrar dene»ye basın.",
            "Kamera topilmadi. Veb-kamerani ulab, «Qayta urinish»ni bosing."),
        CameraProblem.Denied => T("Нет доступа к камере. Разрешите его: Параметры Windows → Конфиденциальность и защита → Камера → «Разрешить классическим приложениям доступ к камере».",
            "Камерага уруксат жок. Уруксат бериңиз: Windows жөндөөлөрү → Купуялык жана коопсуздук → Камера → «Классикалык колдонмолорго камерага кирүүгө уруксат берүү».",
            "No camera access. Allow it: Windows Settings → Privacy & security → Camera → “Let desktop apps access your camera”.",
            "Kamera erişimi yok. İzin verin: Windows Ayarları → Gizlilik ve güvenlik → Kamera → «Masaüstü uygulamalarının kameranıza erişmesine izin ver».",
            "Kameraga ruxsat yo'q. Ruxsat bering: Windows sozlamalari → Maxfiylik va xavfsizlik → Kamera → «Ish stoli ilovalariga kameraga kirishga ruxsat berish»."),
        CameraProblem.Busy => T("Камера занята другой программой. Закройте её и нажмите «Повторить».",
            "Камераны башка программа колдонуп жатат. Аны жаап, «Кайталоо» баскычын басыңыз.",
            "Another program is using the camera. Close it and press “Retry”.",
            "Kamerayı başka bir program kullanıyor. Onu kapatıp «Tekrar dene»ye basın.",
            "Kameradan boshqa dastur foydalanmoqda. Uni yopib, «Qayta urinish»ni bosing."),
        CameraProblem.NoRuntime => T("Не найден компонент Microsoft Edge WebView2 Runtime — он нужен для камеры. Установите его с сайта Microsoft и откройте окно снова.",
            "Microsoft Edge WebView2 Runtime компоненти табылган жок — ал камера үчүн керек. Аны Microsoft сайтынан орнотуп, терезени кайра ачыңыз.",
            "The Microsoft Edge WebView2 Runtime component is missing — the camera needs it. Install it from the Microsoft website and open this window again.",
            "Microsoft Edge WebView2 Runtime bileşeni bulunamadı — kamera için gerekli. Microsoft sitesinden kurup pencereyi yeniden açın.",
            "Microsoft Edge WebView2 Runtime komponenti topilmadi — kamera uchun kerak. Uni Microsoft saytidan o'rnatib, oynani qayta oching."),
        _ => T("Не удалось включить камеру. Нажмите «Повторить» или выберите другую камеру.",
            "Камераны күйгүзүү мүмкүн болгон жок. «Кайталоо» баскычын басыңыз же башка камераны тандаңыз.",
            "Could not turn the camera on. Press “Retry” or pick another camera.",
            "Kamera açılamadı. «Tekrar dene»ye basın veya başka bir kamera seçin.",
            "Kamerani yoqib bo'lmadi. «Qayta urinish»ni bosing yoki boshqa kamerani tanlang."),
    };

    // ----------------------------------------------------------------- разбор кадров

    private void OnFrame(CameraFrame frame)
    {
        if (_closed || _done)
        {
            frame.Release?.Invoke();
            return;
        }
        if (_decoding)
        {
            frame.Release?.Invoke();
            _source.RequestNextFrame();
            return;
        }
        _decoding = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            CameraBarcodeDecoder.Hit? hit = null;
            try { hit = _decoder.Decode(frame.Luma, frame.Width, frame.Height); }
            catch { /* кадр не разобран — следующий */ }
            finally { frame.Release?.Invoke(); }
            Dispatcher.UIThread.Post(() => AfterDecode(hit));
        });
    }

    private void AfterDecode(CameraBarcodeDecoder.Hit? hit)
    {
        _decoding = false;
        if (_closed || _done)
            return;
        if (hit is { } h && _decoder.Confirm(h))
        {
            if (_onCode is null)
                Succeed(h.Text);
            else
                AcceptMany(h.Text);
            return;
        }
        _source.RequestNextFrame();
    }

    /// <summary>Режим «подряд» (<see cref="_onCode"/>): тот же код, что только что приняли, и виден дальше в кадре — не добавляем второй раз (2,5 с);
    /// новый код — вспышка рамки, сигнал, счётчик, отдаём окну-хозяину, камера продолжает.</summary>
    private void AcceptMany(string code)
    {
        var now = Environment.TickCount64;
        var same = string.Equals(code, _lastCode, StringComparison.Ordinal) && now - _lastCodeTick < ManyRepeatMs;
        _lastCodeTick = now;
        if (!same)
        {
            _lastCode = code;
            _count++;
            Result = code;
            _previewFrame.Bind(Border.BorderBrushProperty, _previewFrame.GetResourceObservable("BrushSuccess"));
            _status.Text = T($"✓ {code} · считано: {_count}", $"✓ {code} · окулду: {_count}", $"✓ {code} · scanned: {_count}", $"✓ {code} · okundu: {_count}", $"✓ {code} · o'qildi: {_count}");
            PosLogger.Log($"Камера-сканер (подряд): код {_count} ({code.Length} симв.).", "CART");
            try { BeepAction?.Invoke(); }
            catch { /* сигнал не обязателен */ }
            try { _onCode!(code); }
            catch (Exception ex) { PosLogger.Log($"Камера-сканер (подряд): код не принят окном ({ex.GetType().Name}).", "WARNING"); }
            _ = System.Threading.Tasks.Task.Delay(300).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                if (!_closed)
                    _previewFrame.Bind(Border.BorderBrushProperty, _previewFrame.GetResourceObservable("BrushBorder"));
            }), System.Threading.Tasks.TaskScheduler.Default);
        }
        _source.RequestNextFrame();
    }

    private const int ManyRepeatMs = 2500;

    private void Succeed(string code)
    {
        _done = true;
        Result = code;
        _previewFrame.Bind(Border.BorderBrushProperty, _previewFrame.GetResourceObservable("BrushSuccess"));
        _status.Text = "✓ " + code;
        PosLogger.Log($"Камера-сканер: считан код ({code.Length} симв.).", "CART");
        try { BeepAction?.Invoke(); }
        catch { /* сигнал не обязателен */ }
        // Короткая задержка, чтобы кассир увидел зелёную рамку; потом окно закрывается и отдаёт код.
        _ = System.Threading.Tasks.Task.Delay(220).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (!_closed)
                Close(code);
        }), System.Threading.Tasks.TaskScheduler.Default);
    }
}
