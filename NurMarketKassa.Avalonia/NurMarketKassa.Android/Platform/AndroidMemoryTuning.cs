using Android.App;
using Android.Content;
using NurMarketKassa.Services;

namespace NurMarketKassa.Droid;

/// <summary>2026-12-10 (цель владельца: касса на Sunmi T2 Mini «без тормозов», бывает 1 ГБ ОЗУ): кэши картинок и Skia — по объёму памяти аппарата. Каждый запуск (не «один раз», как AndroidLowRam):
/// выбор не хранится, а считается по ActivityManager. Замер на планшете показал, что сами кэши малы (миниатюры 2 МБ, ресурсы Skia 0 из 32 МБ, шрифты 0,1 МБ), поэтому здесь только
/// предохранитель от разрастания при долгой прокрутке каталога: на 1 ГБ миниатюр не больше 16 МБ (было 48), на 2 ГБ — 32 МБ.</summary>
internal static class AndroidMemoryTuning
{
    public static void Apply(Context context)
    {
        try
        {
            var manager = context.GetSystemService(Context.ActivityService) as ActivityManager;
            if (manager is null)
                return;
            var info = new ActivityManager.MemoryInfo();
            manager.GetMemoryInfo(info);
            var totalMb = info.TotalMem / 1048576;
            SyncCenter.DeviceTotalRamBytes = info.TotalMem; // 2026-12-11: опрос ленты при открытом чеке на < 3 ГБ — реже (SyncCenter.OpenCheckFeedInterval)
            var low = manager.IsLowRamDevice;
            // Уровни: ≤ 1,3 ГБ (или система сама назвала аппарат «малой памяти») — узкий; ≤ 2,3 ГБ — средний; больше — как было.
            var tier = low || totalMb <= 1300 ? 1 : totalMb <= 2300 ? 2 : 3;
            if (tier == 1)
            {
                NurMarketKassa.AvaloniaHost.Converters.AssetPathToBitmapConverter.ConfigureThumbBudget(60, 16L * 1024 * 1024);
                SkiaSharp.SKGraphics.SetResourceCacheTotalByteLimit(16L * 1024 * 1024);
                SkiaSharp.SKGraphics.SetFontCacheLimit(1024 * 1024);
            }
            else if (tier == 2)
            {
                NurMarketKassa.AvaloniaHost.Converters.AssetPathToBitmapConverter.ConfigureThumbBudget(100, 32L * 1024 * 1024);
                SkiaSharp.SKGraphics.SetResourceCacheTotalByteLimit(24L * 1024 * 1024);
            }
            // 2026-12-13 (Sunmi T2 Mini, 2 ГБ, Cortex-A53, 15,5 тыс. товаров): смена страницы каталога «Вперёд» — 1,2–5,7 с (замер записью экрана), почти всё — создание
            // 50 плиток, а на экране видно ~8. На аппаратах ≤ 2,3 ГБ — 16 товаров на страницу (два экрана), как у телефонов (там 12). Телефон уже поставил своё — не трогаем.
            if (tier <= 2 && NurMarketKassa.ViewModels.Main.CatalogPanelViewModel.PageSizeOverride == 0)
                NurMarketKassa.ViewModels.Main.CatalogPanelViewModel.PageSizeOverride = 16;
            PosLogger.Log($"Android: память {totalMb} МБ, класс кучи {manager.MemoryClass} МБ, IsLowRamDevice={low} — уровень кэшей {tier} (1 — узкий, 2 — средний, 3 — обычный), MONO_GC_PARAMS={System.Environment.GetEnvironmentVariable("MONO_GC_PARAMS") ?? "—"}.", "INFO");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: настройка кэшей по памяти — {ex.Message}", "WARNING");
        }
    }
}
