using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// 2026-12-10 (скорость запуска Android, цель Sunmi T2 Mini: окно кассира ≤ 8 с на эмуляторе, первые открытия окон ≤ 0,5 с): тяжёлые части окна кассира,
/// которые нужны не на первом экране, создаются не при запуске, а в простое после показа окна — по одной, когда у кассира нет ввода.
/// Сейчас — боковое меню ☰ (1831 строка разметки). Если кассир открыл ☰ раньше, меню создаётся сразу (MainWindow.EnsureSideMenuView), здесь ничего не ломается.
/// Windows и Linux не затрагиваются: там меню создаётся вместе с окном.
/// </summary>
internal static class AndroidIdleWarmup
{
    private static int _started;

    /// <summary>Запустить один раз за запуск программы (из MainWindow.OnLoaded).</summary>
    public static void Start(MainWindow window)
    {
        if (!OperatingSystem.IsAndroid() || Interlocked.Exchange(ref _started, 1) != 0)
            return;
        // Не раньше чем через 2 с после показа окна: сначала каталог и чек должны нарисоваться.
        DispatcherTimer.RunOnce(() => Step(window, 0), TimeSpan.FromSeconds(2));
    }

    private static void Step(MainWindow window, int attempt)
    {
        if (!window.IsVisible)
            return; // окно закрыто или заменено (выход, смена пользователя) — прогрев не нужен
        // Кассир работает прямо сейчас — подождать паузу в вводе (до ~1 мин; дальше меню создастся при первом открытии).
        // 2026-12-13 (Sunmi T2 Mini): создание меню держит поток интерфейса 3,1–4,2 с — ждём паузу в вводе 5 с (было 1,5 с), чтобы реже попадать на касание кассира.
        if (SyncCenter.InputIdle() < TimeSpan.FromSeconds(5) && attempt < 30)
        {
            DispatcherTimer.RunOnce(() => Step(window, attempt + 1), TimeSpan.FromSeconds(2));
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var t0 = Environment.TickCount64;
                window.EnsureSideMenuView();
                PosLogger.Log($"Android: боковое меню создано в простое за {Environment.TickCount64 - t0} мс.", "STARTUP");
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Android: прогрев меню не удался ({ex.GetType().Name}: {ex.Message}) — создастся при открытии.", "WARNING");
            }
            // 2026-12-11 (аудит Android 11.12, п. 7.3): следующим шагом простоя — окно оплаты.
            // 2026-12-11: полный прогрев — только на ≥3 ГБ (прогрев стоит +13 МБ и ~0,5 с подвисания в простое).
            // 2026-12-11 (повтор аудита Android, п. 7.3 / задача 3): на 1,5–2,8 ГБ (Sunmi T2 Mini) — облегчённый: позже, только при долгой паузе в вводе, и сразу после прогрева
            // сборка мусора, чтобы 13 МБ дерева не оставались в куче (CheckoutWarmupMode). Ниже 1,5 ГБ и при неизвестной памяти прогрева нет.
            var mode = CheckoutWarmupMode(SyncCenter.DeviceTotalRamBytes);
            if (mode == CheckoutWarmup.Full)
                DispatcherTimer.RunOnce(() => CheckoutStep(window, 0, false), TimeSpan.FromSeconds(1));
            else if (mode == CheckoutWarmup.Light)
                // 2026-12-13 (замер на Sunmi T2 Mini): облегчённый прогрев держал поток интерфейса 3,0–3,8 с в случайный момент «простоя» (касание кассира в это время ждало
                // до 4 с), а первое открытие оплаты после него быстрее всего на ~0,25 с (2,7 против 2,45 с создания окна) — окно оплаты всё равно создаётся заново. Отключён.
                PosLogger.Log("Android: облегчённый прогрев окна оплаты отключён (на слабом аппарате замирание дороже выигрыша).", "STARTUP");
            else
                PosLogger.Log($"Android: прогрев окна оплаты пропущен — ОЗУ {SyncCenter.DeviceTotalRamBytes / 1048576} МБ (< 1,5 ГБ или не известно).", "STARTUP");
        }, DispatcherPriority.Background);
    }

    /// <summary>2026-12-11: решение — прогрев только на ≥3 ГБ, T2 Mini бережём память. ОЗУ ставит AndroidMemoryTuning (SyncCenter.DeviceTotalRamBytes);
    /// 0 — не известно, прогрева нет. Порог 2800 МБ, а не ровно 3072: аппарат «3 ГБ» сообщает меньше (часть занята ядром; эмулятор 3 ГБ — 2979 МБ),
    /// аппараты 2 ГБ (Sunmi T2 Mini) — около 1,8–1,9 ГБ и остаются без прогрева.</summary>
    internal static bool CheckoutWarmupAllowed(long totalRamBytes) => totalRamBytes >= 2800L * 1024 * 1024;

    /// <summary>2026-12-11: как прогревать окно оплаты на этом аппарате.</summary>
    internal enum CheckoutWarmup { None, Light, Full }

    /// <summary>Нижняя граница облегчённого прогрева: аппарат «2 ГБ» сообщает 1,8–1,9 ГБ, «1 ГБ» — меньше 1 ГБ и остаётся без прогрева.</summary>
    internal const long LightMinRamBytes = 1500L * 1024 * 1024;

    /// <summary>Облегчённый прогрев — не раньше чем через столько секунд после меню ☰ (кассир уже работает с чеком, первая продажа ещё не сразу).</summary>
    private const int LightDelaySeconds = 20;

    /// <summary>2026-12-11 (повтор аудита Android, задача 3): ≥ 2800 МБ — полный прогрев; 1500–2800 МБ — облегчённый; иначе (и 0 — «не известно») — без прогрева.</summary>
    internal static CheckoutWarmup CheckoutWarmupMode(long totalRamBytes) =>
        CheckoutWarmupAllowed(totalRamBytes) ? CheckoutWarmup.Full
        : totalRamBytes >= LightMinRamBytes ? CheckoutWarmup.Light
        : CheckoutWarmup.None;

    /// <summary>2026-12-11 (аудит Android 11.12, п. 7.3; первое открытие оплаты было ~0,55 с на эмуляторе, на A53 ожидаемо 1–1,5 с на первой продаже):
    /// прогрев окна оплаты в простое БЕЗ побочных вызовов служб. Создаётся разметка CheckoutDialog с пустым CheckoutViewModel (без API клиентов, без экрана
    /// покупателя; консультанты грузятся только по галочке кассира, а её никто не ставит), её содержимое на один проход раскладки кладётся невидимым
    /// (Opacity 0, без касаний) в слой поверх окна — так применяются стили и шаблоны полей, кнопок и плиток, измеряется текст; затем всё убирается.
    /// Окно не показывается (Show не вызывается): ни экрана покупателя, ни модального слоя, ни записи настроек. Любая ошибка — просто без прогрева.</summary>
    /// <param name="light">Облегчённый режим (1,5–2,8 ГБ): ждём паузу в вводе не 1,5, а 4 с, меньше попыток, после прогрева — сборка мусора.</param>
    private static void CheckoutStep(MainWindow window, int attempt, bool light)
    {
        if (!window.IsVisible)
            return;
        if (SyncCenter.InputIdle() < TimeSpan.FromSeconds(light ? 4 : 1.5) && attempt < (light ? 15 : 30))
        {
            DispatcherTimer.RunOnce(() => CheckoutStep(window, attempt + 1, light), TimeSpan.FromSeconds(2));
            return;
        }
        // Облегчённый прогрев не «догоняет»: кассир всё время в работе (15 попыток по 2 с) — окно оплаты откроется как обычно.
        if (light && SyncCenter.InputIdle() < TimeSpan.FromSeconds(4))
            return;
        Dispatcher.UIThread.Post(() =>
        {
            Panel? host = null;
            OverlayLayer? layer = null;
            try
            {
                var t0 = Environment.TickCount64;
                var heapBefore = light ? GC.GetTotalMemory(false) : 0;
                var dialogService = App.AppHost?.Services.GetService<IDialogService>();
                if (dialogService is null)
                    return;
                layer = OverlayLayer.GetOverlayLayer(window);
                var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals(), "", "");
                var dialog = new CheckoutDialog(vm, dialogService);
                if (layer is null || dialog.Content is not Control content)
                {
                    PosLogger.Log($"Android: окно оплаты создано в простое за {Environment.TickCount64 - t0} мс (без раскладки — нет слоя).", "STARTUP");
                    return;
                }
                host = new Panel { Opacity = 0, IsHitTestVisible = false, Focusable = false, Width = 460, DataContext = vm };
                foreach (var style in dialog.Styles.ToList())
                {
                    dialog.Styles.Remove(style);
                    host.Styles.Add(style);
                }
                foreach (var key in dialog.Resources.Keys.ToList())
                    host.Resources[key] = dialog.Resources[key];
                dialog.Content = null;
                host.Children.Add(content);
                layer.Children.Add(host);
                var created = Environment.TickCount64 - t0;
                var keepHost = host;
                var keepDialog = dialog;
                var keepLayer = layer;
                host = null; // убирает таймер ниже, после прохода раскладки
                DispatcherTimer.RunOnce(() =>
                {
                    try { keepLayer.Children.Remove(keepHost); }
                    catch { /* слой уже закрыт */ }
                    keepHost.Children.Clear();
                    // 2026-12-11 (аудит Android, раунд 4, п. 3): окно оплаты не показывалось и не открывалось, поэтому Close() не зовём — его Closed сохраняет настройки печати/карты
                    // из пустой модели (затёрло бы выбор кассира). Освобождаем связи: модель и разметка отпущены, окно нигде не удерживается (DialogDragHelper/DialogScreenFit — слабые таблицы),
                    // сборщик мусора заберёт его.
                    keepDialog.DataContext = null;
                    keepDialog.Content = null;
                    PosLogger.Log($"Android: окно оплаты прогрето в простое — разметка {created} мс, всего {Environment.TickCount64 - t0} мс.", "STARTUP");
                    if (light)
                        ReleaseAfterLightWarmup(heapBefore);
                }, TimeSpan.FromMilliseconds(400));
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Android: прогрев окна оплаты не удался ({ex.GetType().Name}: {ex.Message}) — откроется как обычно.", "WARNING");
                if (host is not null && layer is not null)
                {
                    try { layer.Children.Remove(host); }
                    catch { /* уже убран */ }
                }
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>2026-12-11: после облегчённого прогрева дерево окна оплаты больше не нужно — собрать мусор в фоновом потоке (в простое, кассир не ждёт), чтобы кучa вернулась к прежнему
    /// размеру; в журнал — управляемая куча до и после (по ней владелец сверит выигрыш на аппарате; PSS — dumpsys meminfo).</summary>
    private static void ReleaseAfterLightWarmup(long heapBefore)
    {
        _ = Task.Run(() =>
        {
            try
            {
                // 2026-12-11 (раунд 4, п. 4): GC.Collect останавливает все потоки (50–200 мс на A53) — только пока кассир не вернулся к вводу (пауза ≥ 4 с), иначе сборка пройдёт сама.
                if (SyncCenter.InputIdle() < TimeSpan.FromSeconds(4))
                {
                    PosLogger.Log("Android: облегчённый прогрев оплаты — кассир вернулся к вводу, сборку мусора не форсируем.", "STARTUP");
                    return;
                }
                var beforeCollect = GC.GetTotalMemory(false);
                GC.Collect();
                PosLogger.Log($"Android: облегчённый прогрев оплаты — управляемая куча {heapBefore / 1048576} МБ до прогрева, {beforeCollect / 1048576} МБ перед сборкой мусора, {GC.GetTotalMemory(false) / 1048576} МБ после.", "STARTUP");
            }
            catch { /* сборка мусора — только забота о памяти */ }
        });
    }
}
