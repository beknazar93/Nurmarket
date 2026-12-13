using Android.Content;
using NurMarketKassa.Services;

namespace NurMarketKassa.Droid;

/// <summary>2026-12-10 (цель: касса на Sunmi T2 Mini с 1–2 ГБ, память < 300 МБ): диагностика «куда ушла память» — по запросу, не в обычной работе.
/// Включается пустым файлом «mem-probe» в папке внешних файлов программы (adb push — в /sdcard/Android/data/kg.nurmarket.kassa/files/, ничего не спрашивая у кассира).
/// Раз в минуту читает свой /proc/self/smaps (приватную карту памяти процесса читать можно) и пишет в журнал (adb logcat -s NurMarket): сколько Pss в каких отображениях
/// (куча malloc, анонимные области Mono/GC, код .so, APK, шрифты…) и управляемую кучу до/после сборки. Без файла не делает ничего.</summary>
internal static class AndroidMemoryProbe
{
    public static void StartIfRequested(Context context)
    {
        try
        {
            var dir = context.GetExternalFilesDir(null)?.AbsolutePath;
            if (dir is null || !File.Exists(Path.Combine(dir, "mem-probe")))
                return;
            PosLogger.Log("MEMPROBE: включён файлом mem-probe — замер памяти раз в минуту.", "INFO");
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(45)).ConfigureAwait(false);
                for (var i = 0; i < 30; i++)
                {
                    Report(i);
                    await Task.Delay(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                }
            });
        }
        catch
        {
            // диагностика не должна мешать запуску
        }
    }

    private static void Report(int n)
    {
        try
        {
            var before = GC.GetTotalMemory(false);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var after = GC.GetTotalMemory(true);
            var (thumbs, thumbBytes) = NurMarketKassa.AvaloniaHost.Converters.AssetPathToBitmapConverter.ThumbCacheStats();
            PosLogger.Log($"MEMPROBE #{n}: управляемая куча до сборки {before >> 20} МБ, после {after >> 20} МБ; миниатюр {thumbs} / {thumbBytes >> 20} МБ.", "INFO");

            // Группы: «путь + права» (анонимные — по правам); сумма Pss, КБ.
            var groups = new Dictionary<string, long>();
            string? current = null;
            string lastNamed = "";
            long total = 0;
            foreach (var line in File.ReadLines("/proc/self/smaps"))
            {
                if (line.Length > 0 && (char.IsDigit(line[0]) || (line[0] is >= 'a' and <= 'f')) && line.Contains('-') && line.IndexOf(' ') > 8)
                {
                    var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
                    var perms = parts.Length > 1 ? parts[1] : "";
                    var path = parts.Length > 5 ? parts[5].Trim() : "";
                    if (path.Length == 0)
                        path = "[anon]";
                    else if (path.StartsWith("/data/app/") || path.StartsWith("/data/data/") || path.StartsWith("/data/user/"))
                        path = Path.GetFileName(path);
                    if (path.StartsWith("[anon:.bss]"))
                        path = "[bss после " + lastNamed + "]";
                    else if (!path.StartsWith("[anon"))
                        lastNamed = path;
                    current = path + " " + perms;
                }
                else if (line.StartsWith("Pss:", StringComparison.Ordinal) && current is not null)
                {
                    var digits = new string(line.Where(char.IsDigit).ToArray());
                    if (long.TryParse(digits, out var kb))
                    {
                        groups[current] = groups.GetValueOrDefault(current) + kb;
                        total += kb;
                    }
                }
            }
            try
            {
                PosLogger.Log($"MEMPROBE #{n}: Skia: кэш ресурсов {SkiaSharp.SKGraphics.GetResourceCacheTotalBytesUsed() >> 20}/{SkiaSharp.SKGraphics.GetResourceCacheTotalByteLimit() >> 20} МБ, "
                              + $"кэш шрифтов {SkiaSharp.SKGraphics.GetFontCacheUsed() >> 10}/{SkiaSharp.SKGraphics.GetFontCacheLimit() >> 10} КБ, кэш картинок {SkiaSharp.SKGraphics.GetResourceCacheSingleAllocationByteLimit() >> 20} МБ (предел одной).", "INFO");
            }
            catch (Exception ex) { PosLogger.Log("MEMPROBE: Skia — " + ex.Message, "WARNING"); }
            if (n == 1)
            {
                // Только классы программы: обход статических полей Avalonia уронил процесс (SIGABRT) — не включать.
                try { ReportStatics(n, includeAvalonia: false); }
                catch (Exception ex) { PosLogger.Log("MEMPROBE: статические поля — " + ex.Message, "WARNING"); }
                try { ReportServices(n); }
                catch (Exception ex) { PosLogger.Log("MEMPROBE: службы — " + ex.Message, "WARNING"); }
            }
            try { ReportTiles(n); }
            catch (Exception ex) { PosLogger.Log("MEMPROBE: плитки — " + ex.Message, "WARNING"); }
            var top = groups.OrderByDescending(g => g.Value).Take(22).Select(g => $"{g.Key} {g.Value / 1024} МБ");
            PosLogger.Log($"MEMPROBE #{n}: Pss всего {total / 1024} МБ; крупные: {string.Join("; ", top)}.", "INFO");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"MEMPROBE: {ex.Message}", "WARNING");
        }
    }

    // Грубая оценка памяти плиток каталога по полям (строки считаются один раз, общие — тоже): сравнить с «управляемой кучей после сборки» и понять, сколько занимает каталог.
    private static void ReportTiles(int n)
    {
        var tiles = NurMarketKassa.Services.CatalogCacheService.Products.ToArray();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var byField = new Dictionary<string, long>();
        long total = 0;
        foreach (var tile in tiles)
        {
            seen.Add(tile);
            total += 24;
            foreach (var f in tile.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
            {
                long b = f.FieldType.IsValueType ? 8 : 8 + Measure(f.GetValue(tile), seen, 4);
                byField[f.Name] = byField.GetValueOrDefault(f.Name) + b;
                total += b;
            }
        }
        var top = byField.OrderByDescending(x => x.Value).Take(14).Select(x => $"{x.Key} {x.Value / 1024} КБ");
        PosLogger.Log($"MEMPROBE #{n}: плиток {tiles.Length}, по оценке {total >> 20} МБ ({(tiles.Length > 0 ? total / tiles.Length : 0)} Б на плитку); по полям: {string.Join("; ", top)}.", "INFO");
    }

    private static long Measure(object? o, HashSet<object> seen, int depth)
    {
        if (o is null || depth < 0)
            return 0;
        if (o is string str)
            return seen.Add(o) ? 22 + 2L * str.Length : 0;
        var t = o.GetType();
        if (o is Delegate)
            return 32;
        if (t.Namespace is { } ns && (ns.StartsWith("Avalonia") || ns.StartsWith("System.Reflection") || ns.StartsWith("System.Threading")))
            return 16;
        if (!seen.Add(o))
            return 0;
        if (o is Array arr)
        {
            long size = 24;
            if (t.GetElementType() is { IsValueType: true })
                return size + 8L * arr.Length;
            var i = 0;
            foreach (var e in arr)
            {
                size += 8 + Measure(e, seen, depth - 1);
                if (++i >= 256)
                    break;
            }
            return size;
        }
        if (o is System.Collections.IEnumerable en && t.IsGenericType)
        {
            long size = 48;
            var i = 0;
            foreach (var e in en)
            {
                size += 16 + Measure(e, seen, depth - 1);
                if (++i >= 256)
                    break;
            }
            return size;
        }
        long total = 16;
        foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
            total += f.FieldType.IsValueType ? 8 : 8 + Measure(f.GetValue(o), seen, depth - 1);
        return total;
    }

    // Что держат статические поля классов программы (и при includeAvalonia — Avalonia): размер достижимого графа по полю, по убыванию. Один раз, с ограничением по времени.
    private static void ReportStatics(int n, bool includeAvalonia)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var rows = new List<(string Name, long Bytes)>();
        var skipAvalonia = !includeAvalonia;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var an = asm.GetName().Name ?? "";
            if (!(an.StartsWith("NurMarketKassa") || (includeAvalonia && an.StartsWith("Avalonia")) || an.StartsWith("SkiaSharp") || an.StartsWith("Microsoft.Extensions")))
                continue;
            Type[] types;
            try { types = asm.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(t => t is not null).ToArray()!; }
            foreach (var t in types)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(40))
                    break;
                if (t.ContainsGenericParameters)
                    continue;
                System.Reflection.FieldInfo[] fields;
                try { fields = t.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly); }
                catch { continue; }
                foreach (var f in fields)
                {
                    if (f.IsLiteral || f.FieldType.IsValueType || f.IsInitOnly && f.FieldType == typeof(string) && false)
                        continue;
                    object? v;
                    try { v = f.GetValue(null); } catch { continue; }
                    if (v is null)
                        continue;
                    var b = MeasureDeep(v, seen, 14, skipAvalonia, watch);
                    if (b >= 256 * 1024)
                        rows.Add((t.FullName + "." + f.Name, b));
                }
            }
        }
        var top = rows.OrderByDescending(r => r.Bytes).Take(30).Select(r => $"{r.Name} {r.Bytes >> 20}.{(r.Bytes % (1 << 20)) * 10 >> 20} МБ");
        PosLogger.Log($"MEMPROBE #{n}: статические поля ({(includeAvalonia ? "с Avalonia" : "только программа")}), всего {rows.Sum(r => r.Bytes) >> 20} МБ за {watch.Elapsed.TotalSeconds:0} с: {string.Join("; ", top)}.", "INFO");
    }

    private static long MeasureDeep(object? o, HashSet<object> seen, int depth, bool skipAvalonia, System.Diagnostics.Stopwatch watch)
    {
        if (o is null || depth < 0 || watch.Elapsed > TimeSpan.FromSeconds(40))
            return 0;
        if (o is string str)
            return seen.Add(o) ? 22 + 2L * str.Length : 0;
        var t = o.GetType();
        if (t.IsPrimitive || t.IsEnum || o is Delegate || o is Type || o is System.Reflection.MemberInfo || o is System.Reflection.Assembly || o is System.Threading.Thread)
            return 0;
        if (t.Namespace is { } ns0 && (ns0.StartsWith("Java") || ns0.StartsWith("Android") || ns0.StartsWith("Microsoft.Android") || ns0.StartsWith("SkiaSharp")))
            return 16;
        if (skipAvalonia && t.Namespace is { } ns && ns.StartsWith("Avalonia"))
            return 16;
        if (!t.IsValueType && !seen.Add(o))
            return 0;
        if (o is Array arr)
        {
            var et = t.GetElementType()!;
            if (et.IsPrimitive)
                return 24 + (long)arr.Length * System.Runtime.InteropServices.Marshal.SizeOf(et);
            long size = 24 + 8L * arr.Length;
            foreach (var e in arr)
                size += MeasureDeep(e, seen, depth - 1, skipAvalonia, watch);
            return size;
        }
        long total = 16;
        foreach (var f in AllInstanceFields(t))
        {
            if (f.FieldType.IsPrimitive || f.FieldType.IsEnum)
            {
                total += 8;
                continue;
            }
            object? v;
            try { v = f.GetValue(o); } catch { continue; }
            total += 8 + MeasureDeep(v, seen, depth - 1, skipAvalonia, watch);
        }
        return total;
    }

    private static IEnumerable<System.Reflection.FieldInfo> AllInstanceFields(Type t)
    {
        for (var c = t; c is not null && c != typeof(object); c = c.BaseType)
            foreach (var f in c.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
                yield return f;
    }

    // Одиночные службы контейнера (ServiceProvider.Root.ResolvedServices): сколько достижимо из каждой (общие объекты считаются за первой). Avalonia не обходим.
    private static void ReportServices(int n)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var host = NurMarketKassa.AvaloniaHost.App.AppHost ?? throw new InvalidOperationException("нет AppHost");
        var sp = host.Services;
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var factory = sp.GetType().GetProperty("CallSiteFactory", flags)?.GetValue(sp) ?? throw new InvalidOperationException("нет CallSiteFactory");
        var cache = factory.GetType().GetField("_callSiteCache", flags)?.GetValue(factory) as System.Collections.IDictionary ?? throw new InvalidOperationException("нет _callSiteCache");
        var instances = new List<object?>();
        foreach (var callSite in cache.Values.Cast<object?>().ToArray())
        {
            if (callSite is null)
                continue;
            var valueProp = callSite.GetType().GetProperty("Value", flags);
            instances.Add(valueProp?.GetValue(callSite));
        }
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var rows = new List<(string Name, long Bytes)>();
        foreach (var v in instances)
        {
            if (v is null)
                continue;
            var b = MeasureDeep(v, seen, 12, true, watch);
            rows.Add((v.GetType().Name, b));
        }
        var top = rows.OrderByDescending(r => r.Bytes).Take(25).Select(r => $"{r.Name} {r.Bytes >> 20}.{(r.Bytes % (1 << 20)) * 10 >> 20} МБ");
        PosLogger.Log($"MEMPROBE #{n}: службы контейнера: {rows.Count} шт., всего {rows.Sum(r => r.Bytes) >> 20} МБ за {watch.Elapsed.TotalSeconds:0} с: {string.Join("; ", top)}.", "INFO");
    }
}
