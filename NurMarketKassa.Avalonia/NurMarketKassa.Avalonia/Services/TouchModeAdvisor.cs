using Avalonia.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-02 (плохой отзыв клиента: «не практична для сенсорного ПК и с маленьким разрешением»): на моноблоках с резистивным/ИК-сенсором Windows видит палец как мышь,
/// поэтому «Сенсорный режим: Авто» (1.18.0) там не включается никогда, а переключатель спрятан в Настройки → Экран. Один раз на ПК с небольшим экраном (до 1366×1024) и без
/// признаков сенсора касса спрашивает «Это сенсорный экран?»: «Да» — «Включён», «Нет» — «Выключен», «Отмена»/закрыть — не спрашивать 7 дней.
/// Состояние — <see cref="UserPreferences.TouchQuestionState"/> (null — не спрашивали; "done" — ответили; иначе дата ISO, раньше которой не спрашиваем).
/// Не спрашивает: на Android, при ручном выборе «Включён»/«Выключен», при найденном сенсоре, на больших экранах (в том числе в программе владельца) и в стендах (тесты).</summary>
public static class TouchModeAdvisor
{
    public const string Done = "done";

    /// <summary>Сколько не спрашивать после «Позже».</summary>
    public static readonly TimeSpan LaterGap = TimeSpan.FromDays(7);

    /// <summary>Максимальный размер экрана (DIP), на котором вопрос уместен: 1366×768, 1280×1024, 1024×768 — да; Full HD — нет.</summary>
    public const double MaxWidth = 1366;
    public const double MaxHeight = 1024;

    /// <summary>Чистое правило: спрашивать ли (тесты подставляют цифры).</summary>
    public static bool ShouldAsk(string? touchMode, string? state, DateTime nowUtc, double screenW, double screenH, bool hasTouchScreen, bool isAndroid)
    {
        if (isAndroid || hasTouchScreen)
            return false;
        if (!string.IsNullOrEmpty(touchMode) && !string.Equals(touchMode, "auto", StringComparison.OrdinalIgnoreCase))
            return false; // выбор уже сделан руками
        if (screenW <= 0 || screenH <= 0 || screenW > MaxWidth || screenH > MaxHeight)
            return false;
        if (string.Equals(state, Done, StringComparison.Ordinal))
            return false;
        if (DateTime.TryParse(state, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var until))
            return nowUtc >= until.ToUniversalTime();
        return true;
    }

    public static string Question() => Tr.T(
        "Это сенсорный экран? Если да — включим «Сенсорный режим»: крупные кнопки и клавиатура по касанию поля. Нет — оставим обычный вид. «Отмена» — спросить через 7 дней. Изменить можно в Настройки → Экран → «Сенсорный режим».",
        "Бул сенсордук экранбы? Ооба болсо — «Сенсордук режимди» күйгүзөбүз: чоң баскычтар жана талааны басканда клавиатура. Жок — кадимки көрүнүш калат. «Жокко чыгаруу» — 7 күндөн кийин сурайбыз. Өзгөртүү: Жөндөөлөр → Экран → «Сенсордук режим».",
        "Is this a touch screen? If yes, we will turn on “Touch mode”: large buttons and a keyboard when you tap a field. If no, the usual look stays. “Cancel” — ask again in 7 days. You can change it in Settings → Screen → “Touch mode”.",
        "Bu dokunmatik ekran mı? Evet ise «Dokunmatik mod» açılır: büyük düğmeler ve alana dokununca klavye. Hayır ise normal görünüm kalır. «İptal» — 7 gün sonra tekrar sorulur. Ayarlar → Ekran → «Dokunmatik mod» bölümünden değiştirebilirsiniz.",
        "Bu sensorli ekranmi? Ha bo'lsa — «Sensorli rejim» yoqiladi: katta tugmalar va maydonga tegilganda klaviatura. Yo'q bo'lsa — odatiy ko'rinish qoladi. «Bekor qilish» — 7 kundan keyin yana so'raymiz. O'zgartirish: Sozlamalar → Ekran → «Sensorli rejim».");

    /// <summary>Применить ответ: Yes → «Включён», No → «Выключен», иначе — отложить на 7 дней. Возвращает новое состояние (тесты).</summary>
    public static string Apply(bool? answer, DateTime nowUtc)
    {
        var prefs = UserPreferences.Instance;
        if (answer is { } yes)
        {
            prefs.TouchQuestionState = Done;
            UserPreferences.SetTouchMode(yes ? "on" : "off"); // сохраняет на диск и будит открытые окна
            prefs.SaveToDisk();
        }
        else
        {
            prefs.TouchQuestionState = (nowUtc + LaterGap).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            prefs.SaveToDisk();
        }
        return prefs.TouchQuestionState ?? "";
    }

    /// <summary>Вызывается из главного окна кассы после показа; не блокирует (ждёт спокойного момента сам).</summary>
    public static async Task MaybeAskAsync(Window owner)
    {
        try
        {
            if (OperatingSystem.IsAndroid() || AppPaths.DataRootOverride is not null)
                return;
            var prefs = UserPreferences.Instance;
            var (w, h, _) = ScreenProfile.ScreenOf(owner);
            if (!ShouldAsk(prefs.TouchMode, prefs.TouchQuestionState, DateTime.UtcNow, w, h, ScreenProfile.HasTouchScreen, OperatingSystem.IsAndroid()))
                return;
            await Task.Delay(TimeSpan.FromSeconds(35)).ConfigureAwait(true);
            if (!owner.IsVisible || owner.WindowState == WindowState.Minimized)
                return;
#if !NURANDROID
            if (Views.Dialogs.ModalWindowManager.PreferredOwner() is { } top && !ReferenceEquals(top, owner))
                return; // поверх другое окно (оплата, вопрос) — спросим в следующий запуск
#endif
            // ещё раз: за 35 с могли поймать касание или выбрать режим руками
            if (!ShouldAsk(prefs.TouchMode, prefs.TouchQuestionState, DateTime.UtcNow, w, h, ScreenProfile.HasTouchScreen, false))
                return;
            PosLogger.Log($"Экран {w:0}×{h:0} без признаков сенсора, «Сенсорный режим» в «Авто» — спрашиваем «Это сенсорный экран?».", "SETTINGS");
            var result = await PosMessageBox.ShowModalAsync(owner, Question(), Tr.T("Сенсорный экран?", "Сенсордук экранбы?", "Touch screen?", "Dokunmatik ekran mı?", "Sensorli ekranmi?"),
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question).ConfigureAwait(true);
            var state = Apply(result switch { MessageBoxResult.Yes => true, MessageBoxResult.No => false, _ => (bool?)null }, DateTime.UtcNow);
            PosLogger.Log($"«Это сенсорный экран?»: ответ {result}, состояние «{state}».", "SETTINGS");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Вопрос про сенсорный экран не показан ({ex.Message}).", "WARNING");
        }
    }
}
