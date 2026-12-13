using System.ComponentModel;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов» для Windows): видна ли кнопка камеры (чек, поиск, карточка товара, склад).
/// Кнопка есть, когда сканер камеры установлен (CameraScan.Scanner) и настройка «Камера как сканер» (Настройки → Принтер и печать) не «Никогда»:
/// «Сам» (по умолчанию) — только если в компьютере найдена камера (проверка раз в 30 с без открытия камеры — USB-камеру могут вставить посреди смены),
/// «Всегда» — даже если камеру не нашли (например, виртуальная). Кассиру без камеры кнопка не мешает. XAML привязывается к <see cref="Instance"/>.</summary>
public sealed class CameraScanUi : INotifyPropertyChanged
{
    public static CameraScanUi Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    private volatile bool _present = true;
    private bool _lastVisible;
    private System.Threading.Timer? _timer;

    public bool IsVisible => CameraScan.IsAvailable && UserPreferences.Instance.CameraScanButtonMode switch
    {
        1 => true,
        2 => false,
        _ => _present,
    };

    /// <summary>Пересчитать видимость (после смены настройки или установки сканера) и сообщить привязкам.</summary>
    public void Refresh()
    {
        var visible = IsVisible;
        if (visible == _lastVisible)
            return;
        _lastVisible = visible;
        if (Dispatcher.UIThread.CheckAccess())
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
        else
            Dispatcher.UIThread.Post(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible))));
    }

    /// <summary>Проверить наличие камеры в фоне (не блокирует интерфейс) и обновить кнопки.</summary>
    public void ProbeAsync() => System.Threading.Tasks.Task.Run(() =>
    {
        try
        {
            _present = CameraScan.DevicePresentProbe?.Invoke() ?? true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Камера-сканер: проверка наличия камеры не удалась ({ex.GetType().Name}).", "WARNING");
            _present = true; // не уверены — лучше показать кнопку, чем спрятать
        }
        Refresh();
    });

    /// <summary>Запуск при установке сканера: проверка сразу и далее раз в 30 с.</summary>
    public void StartMonitoring()
    {
        if (_timer is not null)
            return;
        _timer = new System.Threading.Timer(_ => ProbeAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    /// <summary>Для проверок: задать «камера найдена / нет» и пересчитать.</summary>
    public void SetPresentForTests(bool present)
    {
        _present = present;
        Refresh();
    }
}
