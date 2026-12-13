using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-10-04, владелец: «доступ к камере добавь в Android, чтобы его как сканер тоже можно было
/// использовать в кассе, и ещё при создании товаров, приёмке товаров», «и в админке тоже».
/// Камера аппарата как сканер штрихкодов. Сам сканер ставит платформа (Android: экран камеры + ZXing,
/// см. AndroidCameraScanner); считанный код уходит в кассу как скан USB-сканера
/// (AvaloniaKeyboardWedgeBarcodeService.Inject) — его ловят те же обработчики: чек, карточка товара,
/// склад (приёмка, ревизия, списание) в кассе и в программе владельца. 2026-12-12: в Windows камера тоже есть — окно «Сканер камерой»
/// (WindowsCameraScanner, WebView2 + ZXing); на Linux кнопки камеры нет. Показ кнопок — CameraScanUi.</summary>
public static class CameraScan
{
    /// <summary>Открыть камеру и вернуть код (null — закрыли без кода). Ставит Android-часть.</summary>
    public static Func<Task<string?>>? Scanner { get; set; }

    public static bool IsAvailable => Scanner is not null;

    /// <summary>2026-12-12 (Windows): дешёвая проверка «в компьютере есть камера» без её открытия (список устройств видеозахвата Windows).
    /// Не задана (Android) — камера считается есть.</summary>
    public static Func<bool>? DevicePresentProbe { get; set; }

    /// <summary>2026-12-13 (владелец: массовая приёмка): режим «сканировать подряд» — окно камеры не закрывается после кода, каждый код уходит в переданное действие;
    /// закрывает кассир. Ставит Windows-часть; на Android не задан — тогда один код за раз (<see cref="ScanManyAsync"/>).</summary>
    public static Func<Action<string>, Task>? ManyScanner { get; set; }

    /// <summary>2026-10-05, владелец: «добавь сканер при поиске товара» — считать код камерой и вернуть его
    /// (null — закрыли без кода или камеры нет).</summary>
    public static async Task<string?> ScanCodeAsync()
    {
        if (Scanner is not { } scanner)
            return null;
        try
        {
            var code = await scanner().ConfigureAwait(true);
            return string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Камера-сканер: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>2026-12-13: «подряд» — каждый считанный код отдаётся в <paramref name="onCode"/> (на потоке интерфейса), пока кассир не закроет окно камеры.
    /// Без поддержки (Android) — один код, как <see cref="ScanCodeAsync"/>.</summary>
    public static async Task ScanManyAsync(Action<string> onCode)
    {
        if (ManyScanner is { } many)
        {
            try { await many(onCode).ConfigureAwait(true); }
            catch (Exception ex) { PosLogger.Log($"Камера-сканер: {ex.Message}", "WARNING"); }
            return;
        }
        if (await ScanCodeAsync().ConfigureAwait(true) is { } code)
            onCode(code);
    }

    /// <summary>Отдать код кассе как скан USB-сканера: его получит окно, которое сейчас принимает сканы (чек, склад, карточка товара…).</summary>
    public static void InjectAsScan(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return;
        if (App.GetRequiredService<IBarcodeInputService>() is AvaloniaKeyboardWedgeBarcodeService wedge)
            wedge.Inject(code);
    }

    /// <summary>Считать код камерой и отдать его кассе как скан.</summary>
    public static async Task ScanIntoKassaAsync()
    {
        if (Scanner is not { } scanner)
            return;
        string? code;
        try
        {
            code = await scanner().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Камера-сканер: {ex.Message}", "WARNING");
            return;
        }
        if (string.IsNullOrWhiteSpace(code))
            return;
        PosLogger.Log($"Камера-сканер: считан код ({code.Length} симв.).", "CART");
        if (App.GetRequiredService<IBarcodeInputService>() is AvaloniaKeyboardWedgeBarcodeService wedge)
            wedge.Inject(code);
    }
}
