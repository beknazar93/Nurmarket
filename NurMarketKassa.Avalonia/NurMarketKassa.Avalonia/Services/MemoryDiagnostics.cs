using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-05 (аудит №3, Р3-01 / В4-05): память программы владельца росла с 0,4 до 2,9–3,65 ГБ за часы, причина не найдена.
/// Диагностика для следующего замера (в журнал, без тяжёлых действий): раз в 5 минут — куча, частная память, дескрипторы, потоки, число окон,
/// кэш картинок поиска фото; при превышении 1 ГБ (не чаще раза в час) — отдельная строка-предупреждение (принудительной сборки с 03.12.2026 нет); и по каждому разделу —
/// «до / через 8 с после» открытия и закрытия (<see cref="LogAround"/>), чтобы видно было, какой раздел держит гигабайты.</summary>
public static class MemoryDiagnostics
{
    private const long OverBytes = 1024L * 1024 * 1024;
    private static Timer? _timer;
    private static DateTime _lastHeavyUtc = DateTime.MinValue;

    public static void Start()
    {
        if (_timer is not null)
            return;
        _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
        // 2026-11-06 (В16, память): точка отсчёта — строка сразу при старте (до каталога и окон); дальше раз в 5 минут «ПАМЯТЬ:» с разбивкой.
        OwnerMemoryTrim.BeforeTrim = () => NurMarketKassa.AvaloniaHost.Converters.AssetPathToBitmapConverter.TrimThumbs(48);
        PosLogger.Log($"ПАМЯТЬ старт: {Snapshot()}.", "INFO");
    }

    private static string Mb(long bytes) => (bytes / (1024 * 1024)).ToString();

    /// <summary>Одна строка: куча (до сборки), частная память, дескрипторы, потоки.</summary>
    public static string Snapshot()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var info = GC.GetGCMemoryInfo();
            // 2026-11-06 (В16): разбивка «управляемая куча / LOH / зафиксировано сборщиком / частная / WorkingSet» — по ней видно, чья память: управляемая (куча, LOH),
            // «зафиксирована, но пуста» (committed − куча) или родная (частная − committed: картинки Skia, SQLite, сам .NET). Первая часть строки прежняя.
            long Gen(int i) => info.GenerationInfo.Length > i ? info.GenerationInfo[i].SizeAfterBytes : 0;
            var heap = GC.GetTotalMemory(false);
            return $"куча {Mb(heap)} МБ (LOH {Mb(Gen(3))} МБ, сборок gen2: {GC.CollectionCount(2)}), "
                   + $"частная {Mb(process.PrivateMemorySize64)} МБ, дескрипторы {process.HandleCount}, потоки {process.Threads.Count}; "
                   + $"разбивка: gen0 {Mb(Gen(0))}, gen1 {Mb(Gen(1))}, gen2 {Mb(Gen(2))}, LOH {Mb(Gen(3))}, POH {Mb(Gen(4))} МБ после последней сборки; "
                   + $"зафиксировано сборщиком {Mb(info.TotalCommittedBytes)} МБ, фрагментация {Mb(info.FragmentedBytes)} МБ; WorkingSet {Mb(process.WorkingSet64)} МБ; "
                   + $"вне управляемой кучи ≈ {Mb(Math.Max(0, process.PrivateMemorySize64 - info.TotalCommittedBytes))} МБ";
        }
        catch (Exception ex)
        {
            return "память не прочитана: " + ex.Message;
        }
    }

    private static async Task TickAsync()
    {
        try
        {
            var windows = -1;
            try
            {
                windows = await Dispatcher.UIThread.InvokeAsync(() =>
                    Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d ? d.Windows.Count : -1);
            }
            catch (Exception)
            {
                // окон не посчитали — остальное пишем
            }

            var (photos, photoBytes) = ProductPhotoFinder.RecentImagesStats();
            var (thumbs, thumbBytes) = NurMarketKassa.AvaloniaHost.Converters.AssetPathToBitmapConverter.ThumbCacheStats();
            PosLogger.Log($"ПАМЯТЬ: {Snapshot()}; окон {windows}; кэш картинок поиска фото {photos} шт. / {Mb(photoBytes)} МБ; кэш миниатюр {thumbs} шт. / {Mb(thumbBytes)} МБ.", "INFO");

            // 2026-11-06 (В11, ПМ-1): закрытые разделы, что остались в памяти после ≥3 сборок второго поколения и ≥10 минут, — это утечка окна; называем раздел.
            // Сам этот вызов сборку не запускает: ждём обычных сборок (их много — gen2 каждые несколько минут).
            var survivors = ClosedObjectWatch.Instance.FindSurvivors(DateTime.UtcNow, GC.CollectionCount(2), TimeSpan.FromMinutes(10), 3);
            if (survivors.Count > 0)
                PosLogger.Log("ПАМЯТЬ: закрытые разделы всё ещё в памяти (их кто-то держит): "
                    + string.Join(", ", survivors.Select(s => $"«{s.Name}» {s.Age.TotalMinutes:0} мин")) + ".", "WARNING");

            using var process = Process.GetCurrentProcess();
            if ((process.PrivateMemorySize64 > OverBytes || GC.GetTotalMemory(false) > OverBytes) && DateTime.UtcNow - _lastHeavyUtc > TimeSpan.FromHours(1))
            {
                _lastHeavyUtc = DateTime.UtcNow;
                ReportOverLimit(windows);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"ПАМЯТЬ: замер не удался ({ex.Message}).", "DEBUG");
        }
    }

    // 2026-12-03 (клиент: «касса не отвечает 2–3 минуты», слабый моноблок): раньше здесь была GC.Collect(blocking, compacting) ради цифры «живых объектов» —
    // она останавливает поток интерфейса, а на ПК с выгруженной на диск памятью тянет из подкачки всю кучу. Теперь только запись; сборки делает сам .NET.
    public static void ReportOverLimit(int windows) =>
        PosLogger.Log($"ПАМЯТЬ >1 ГБ (принудительная сборка не запускается): {Snapshot()}; окон {windows}.", "WARNING");

    /// <summary>Что-то открыли/закрыли (раздел): строка «до» сразу и «через 8 с» с разницей — по ней видно, кто растит память.</summary>
    public static void LogAround(string what)
    {
        try
        {
            var heap0 = GC.GetTotalMemory(false);
            long private0;
            using (var process = Process.GetCurrentProcess())
                private0 = process.PrivateMemorySize64;
            PosLogger.Log($"ПАМЯТЬ до «{what}»: {Snapshot()}.", "INFO");
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                using var process = Process.GetCurrentProcess();
                PosLogger.Log($"ПАМЯТЬ через 8 с после «{what}»: {Snapshot()}; изменение: куча {(GC.GetTotalMemory(false) - heap0) / (1024 * 1024):+0;-0;0} МБ, частная {(process.PrivateMemorySize64 - private0) / (1024 * 1024):+0;-0;0} МБ.", "INFO");
            });
        }
        catch (Exception)
        {
            // диагностика не должна мешать работе
        }
    }
}
