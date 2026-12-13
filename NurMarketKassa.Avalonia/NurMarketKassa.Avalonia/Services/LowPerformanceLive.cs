using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-21 (просьба владельца «при включении режима слабого ПК не обязательно перезаходить»): режим слабого устройства применяется на лету.
/// Что читало настройку один раз при построении и теперь пересобирается по событию <see cref="UserPreferences.LowPerformanceModeChanged"/>:
/// ресурсы темы (прозрачные окна диалогов ↔ обычные, узоры-орнаменты), обои и размытие главного окна кассы, «стекло», узоры экрана покупателя.
/// Что читает настройку при каждом использовании (подхватывает само): анимации и затемнение под модалками (ModalMotion), размытие под модалками,
/// интервалы опроса каталога и сервера (SyncService, AvaloniaCatalogCacheService), анимация меню. 2026-12-12: строка чека (BasketPanelView) сама подписана на
/// <see cref="UserPreferences.LowPerformanceModeChanged"/> и подставляет облегчённый шаблон LiteCartLine / возвращает обычный. Остаётся до перезапуска ТОЛЬКО программная отрисовка
/// (способ отрисовки Avalonia задаётся при запуске) — см. <see cref="RenderModeSettings.LowPerformanceRestartNeeded"/>.</summary>
public static class LowPerformanceLive
{
    private static bool _attached;
    private static Styles? _lite;

    /// <summary>2026-12-12 (Sunmi T2 Mini, «всё в 5–7 раз медленнее Windows»): в режиме слабого устройства у кнопок, полей ввода и списков выбора убираются плавные переходы
    /// из общих стилей (AppControlStyles: 0,12–0,55 с на нажатие кнопки и на фокус поля поиска). Пока идёт переход, кадры рисуются подряд (60 в секунду), и на слабом
    /// процессоре они съедают время именно в момент нажатия — отклик кнопок и поиска «вязнет». Без переходов нажатие и фокус меняют вид сразу, тем же кадром.
    /// Стиль добавляется в конец стилей приложения (позже общих — значит главнее) и снимается при выключении режима. Свои переходы окон (строка чека, окно входа) не трогаются.</summary>
    public static bool LiteStylesApplied => _lite is not null;

    public static void SyncLiteStyles(bool on)
    {
        var app = Application.Current;
        if (app is null)
            return;
        if (on && _lite is null)
        {
            var lite = new Styles();
            Style NoTransitions(Func<Selector?, Selector> selector)
            {
                var style = new Style(selector);
                style.Setters.Add(new Setter(Animatable.TransitionsProperty, null));
                return style;
            }
            // 2026-12-13 (аудит Н-7): Is<>, а не OfType<> — OfType берёт только точный тип и пропускал RepeatButton, SplitButton и свои наследники Button (у них переходы оставались)
            lite.Add(NoTransitions(x => x.Is<Button>()));
            // 2026-12-13 (аудит 13.12, А-3): общие стили кнопок (PosDialogStyles: .cart-action, .btn-primary, .modal-*, .sec-*) вешают переходы фона/рамки
            // ещё и на ContentPresenter#PART_ContentPresenter внутри кнопки, а сегменты ToggleButton/RadioButton (.sec-seg, .modal-seg) — на сам элемент:
            // без этих селекторов нажатие всё равно шло плавным переходом 80–120 мс с кадрами подряд.
            lite.Add(NoTransitions(x => x.Is<Button>().Template().OfType<ContentPresenter>().Name("PART_ContentPresenter")));
            lite.Add(NoTransitions(x => x.Is<ToggleButton>()));
            lite.Add(NoTransitions(x => x.Is<ToggleButton>().Template().OfType<ContentPresenter>().Name("PART_ContentPresenter")));
            lite.Add(NoTransitions(x => x.Is<RadioButton>()));
            lite.Add(NoTransitions(x => x.Is<RadioButton>().Template().OfType<ContentPresenter>().Name("PART_ContentPresenter")));
            lite.Add(NoTransitions(x => x.Is<TextBox>()));
            lite.Add(NoTransitions(x => x.Is<TextBox>().Template().OfType<Border>().Name("PART_BorderElement")));
            lite.Add(NoTransitions(x => x.Is<ComboBox>().Template().OfType<Border>().Name("PART_Border")));
            app.Styles.Add(lite);
            _lite = lite;
        }
        else if (!on && _lite is not null)
        {
            app.Styles.Remove(_lite);
            _lite = null;
        }
    }

    /// <summary>Сколько раз режим применялся на лету за этот запуск (тесты, диагностика).</summary>
    public static int AppliedCount { get; private set; }

    /// <summary>Подписаться на смену режима (App при запуске). Повторный вызов ничего не делает.</summary>
    public static void Attach()
    {
        if (_attached)
            return;
        _attached = true;
        Step("стили без переходов", () => SyncLiteStyles(UserPreferences.Instance.LowPerformanceMode));
        UserPreferences.LowPerformanceModeChanged += () =>
        {
            if (Dispatcher.UIThread.CheckAccess())
                Apply();
            else
                Dispatcher.UIThread.Post(Apply);
        };
    }

    /// <summary>Пересобрать то, что зависит от режима. Вызывается из потока интерфейса; сбой одной части не мешает остальным.</summary>
    public static void Apply()
    {
        var prefs = UserPreferences.Instance;
        AppliedCount++;
        PosLogger.Log($"«Лёгкий интерфейс» (режим слабого устройства) {(prefs.LowPerformanceMode ? "включён" : "выключен")} — применяется без перезапуска.", "SETTINGS");
        Step("стили без переходов", () => SyncLiteStyles(prefs.LowPerformanceMode));
        Step("тема", () => AccentThemeService.Apply(prefs.AccentTheme, prefs.DarkTheme));
        Step("обои и размытие кассы", () => NurMarketKassa.AvaloniaHost.App.GetRequiredService<MainWindowHostBridge>().Window?.RefreshBackgroundWallpaper());
        Step("экран покупателя", () => NurMarketKassa.AvaloniaHost.App.GetRequiredService<AvaloniaCustomerDisplayService>().RefreshStyle());
        // Затемнение, уже стоящее под открытой модалкой, пересоздавать не нужно: следующий показ модалки читает режим заново.
    }

    private static void Step(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Режим слабого устройства: «{what}» не обновлено ({ex.Message}).", "WARNING");
        }
    }
}
