using Avalonia.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-21 (просьба владельца «предложи автоопределение слабого ПК»): один раз на компьютере, если у него мало оперативной памяти (до 4 ГБ) или
/// не больше двух ядер, касса спрашивает «Включить режим слабого ПК?». «Включить» — режим включается сразу (см. <see cref="LowPerformanceLive"/>), «Не нужно» —
/// больше не спрашиваем (<see cref="UserPreferences.WeakPcHintShown"/>); включить можно и позже: Настройки → Экран → Производительность.
/// Не спрашивает: в программе владельца, в стендах с подменой папки данных (тесты) и если режим уже включён.</summary>
public static class WeakPcAdvisor
{
    /// <summary>Сколько ждать после показа окна, прежде чем спросить: кассир сначала видит свою кассу.</summary>
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(20);

    /// <summary>Чистое правило: спрашивать ли (тесты подставляют цифры).</summary>
    // 2026-12-11 (моноблоки «3 в 1»): если окно реально рисуется на процессоре (программная отрисовка: «Авто» ушёл с ANGLE из-за старого драйвера, либо выбран «Программный»),
    // а памяти до 8 ГБ — касса тоже предлагает «Лёгкий интерфейс» (раньше только при ≤ 4 ГБ или ≤ 2 ядер). Выбор владельца по-прежнему не меняется молча — только вопрос один раз.
    public static bool ShouldAsk(bool alreadyShown, bool lowModeOn, long totalMemoryBytes, int logicalCores, bool softwareRender = false) =>
        !alreadyShown && !lowModeOn
        && (UserPreferences.LooksLikeWeakPc(totalMemoryBytes, logicalCores)
            || (softwareRender && totalMemoryBytes > 0 && totalMemoryBytes <= 8L * 1024 * 1024 * 1024 + 256L * 1024 * 1024));

    /// <summary>Оперативная память (всего, байт) и число логических ядер этого компьютера.</summary>
    public static (long MemoryBytes, int Cores) Probe()
    {
        long memory = 0;
        try
        {
            memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            // 2026-12-13 (Sunmi T2 Mini: в журнале «память 250 МБ» при 1,9 ГБ): Mono отдаёт здесь предел своей кучи, а не ОЗУ аппарата — берём ОЗУ от Android (AndroidMemoryTuning).
            if (OperatingSystem.IsAndroid() && SyncCenter.DeviceTotalRamBytes > 0)
                memory = SyncCenter.DeviceTotalRamBytes;
        }
        catch
        {
            // цифры недоступны — не считаем ПК слабым
        }
        return (memory, Environment.ProcessorCount);
    }

    public static string Question() => Tr.T(
        // 2026-12-02: «Лёгкий интерфейс» — честный текст: что делает и чего НЕ делает (отрисовку и размер кнопок не меняет).
        "Этот компьютер выглядит слабым (мало памяти или ядер). Включить «Лёгкий интерфейс»? Он убирает анимации, размытие, узоры, тени и обои, реже обновляет каталог — окна открываются проще и быстрее. Он НЕ меняет способ отрисовки (видеокарта остаётся) и размер кнопок. Включается сразу; выключить: Настройки → Экран → Производительность.",
        "Бул компьютер алсыздай (эс тутум же ядролор аз). «Жеңил интерфейс» күйгүзүлсүнбү? Ал анимацияны, бүдөмүктөтүүнү, оюуларды, көлөкөлөрдү жана тушкагаздарды алып салат, каталогду сейректей жаңылайт — терезелер жөнөкөй жана тез ачылат. Ал сүрөт тартуу ыкмасын (видеокарта калат) жана баскычтардын өлчөмүн ӨЗГӨРТПӨЙТ. Дароо күйөт; өчүрүү: Жөндөөлөр → Экран → Өндүрүмдүүлүк.",
        "This computer looks weak (little memory or few cores). Turn on “Light interface”? It removes animations, blur, patterns, shadows and wallpapers and refreshes the catalog less often — windows open simpler and faster. It does NOT change the rendering method (the graphics card stays in use) or the button size. It turns on right away; turn it off in Settings → Screen → Performance.",
        "Bu bilgisayar zayıf görünüyor (az bellek veya çekirdek). «Hafif arayüz» açılsın mı? Animasyon, bulanıklık, desen, gölge ve duvar kâğıdını kaldırır, kataloğu daha seyrek yeniler — pencereler daha sade ve hızlı açılır. Çizim yöntemini (ekran kartı kalır) ve düğme boyutunu DEĞİŞTİRMEZ. Hemen açılır; Ayarlar → Ekran → Performans'tan kapatabilirsiniz.",
        "Bu kompyuter zaif ko'rinadi (xotira yoki yadrolar kam). «Yengil interfeys» yoqilsinmi? U animatsiya, xiralashtirish, naqsh, soya va fon rasmini olib tashlaydi, katalogni kamroq yangilaydi — oynalar sodda va tez ochiladi. U chizish usulini (videokarta qoladi) va tugmalar o'lchamini O'ZGARTIRMAYDI. Darhol yoqiladi; o'chirish: Sozlamalar → Ekran → Unumdorlik.");

    /// <summary>Вызывается из главного окна кассы после его показа; не блокирует (ждёт спокойного момента сам).</summary>
    public static async Task MaybeAskAsync(Window owner)
    {
        try
        {
            // 2026-12-13 (аудит 13.12, А-8): на Android тоже спрашиваем (раз на устройстве): AndroidLowRam включает режим сам только при первом запуске,
            // а у тех, кто выключил его или обновился с версии без этого, Sunmi T2 Mini оставался без «Лёгкого интерфейса».
            if (AppMode.IsOwner || AppPaths.DataRootOverride is not null)
                return;
            var prefs = UserPreferences.Instance;
            var (memory, cores) = Probe();
            if (!ShouldAsk(prefs.WeakPcHintShown, prefs.LowPerformanceMode, memory, cores, RenderInfo.IsSoftwareRendering() == true))
                return;

            await Task.Delay(SettleDelay).ConfigureAwait(true);
            // Спрашиваем, только когда касса на виду и поверх нет других окон (оплата, вопрос); иначе — в следующий запуск.
            if (!owner.IsVisible || owner.WindowState == WindowState.Minimized)
                return;
#if !NURANDROID
            if (Views.Dialogs.ModalWindowManager.PreferredOwner() is { } top && !ReferenceEquals(top, owner))
                return;
#endif
            prefs.WeakPcHintShown = true;
            prefs.SaveToDisk();
            PosLogger.Log($"Слабый ПК (память {memory / (1024 * 1024)} МБ, ядер {cores}) — предлагаем режим слабого устройства.", "SETTINGS");
            var yes = await NurMarketKassa.AvaloniaHost.App.GetRequiredService<IUserPrompts>().ConfirmAsync(
                Question(),
                Tr.T("Включить", "Күйгүзүү", "Turn on", "Aç", "Yoqish"),
                Tr.T("Не нужно", "Кереги жок", "No need", "Gerek yok", "Kerak emas")).ConfigureAwait(true);
            if (yes)
                UserPreferences.SetLowPerformanceMode(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Слабый ПК: предложение режима не показано ({ex.Message}).", "WARNING");
        }
    }
}
