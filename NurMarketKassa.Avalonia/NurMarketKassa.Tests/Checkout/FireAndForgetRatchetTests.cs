using System.Text.RegularExpressions;
using FluentAssertions;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-16 (аудит 16.12, дыры 6 и 7): храповик долга кода. <c>async void</c> и «выстрелил и забыл» (<c>_ = …Async(</c>) — места, где исключение уходит в пустоту: сбой не виден кассиру и журналу,
/// а в денежных путях можно потерять чек или оплатить дважды. Числа ниже — предел на 16.12.2026; новых таких мест быть не должно: возвращайте <c>Task</c> и ждите его (await), а для фонового
/// запуска — обёртку с записью в журнал (try/catch + PosLogger). Убрали старые места — уменьшите и предел. Считаются только проекты App / ViewModels / Infrastructure (без obj, bin и тестов), строки-комментарии не считаются.</summary>
public sealed class FireAndForgetRatchetTests
{
    // Было на 16.12.2026: async void — 301, «_ = …Async(» — 715 (в основном обработчики окон и фоновые обновления интерфейса).
    private const int AsyncVoidBaseline = 301;
    private const int DiscardedAsyncBaseline = 680; // 2026-12-18: было 716, оплата/смена/приход/синхронизация переведены на FireAndForget (аудит оптимизации) — потолок понижен до 680 (замер regexp: 680 в рабочей копии); 716 было: 2026-12-16: +1 — OwnerShellWindow.OpenBelowCostList (ShowBelowCostListAsync ловит ошибки сам)

    private static readonly Regex AsyncVoid = new(@"\basync\s+void\b", RegexOptions.Compiled);

    // Считается присвоение пустому имени «_» вызова метода с именем на …Async (в том числе «x => _ = FooAsync()»). «_ = Task.Run(() => …)» сюда не входит (в нём есть «=>»).
    private static readonly Regex DiscardedAsync = new(@"(?<![\w.])_\s*=\s*[^;=]*?\w*Async\s*\(", RegexOptions.Compiled);

    private static string? SolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure")) && Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Avalonia")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static (int AsyncVoidCount, int DiscardedCount, List<string> Top) Count()
    {
        var root = SolutionRoot();
        if (root is null)
            return (0, 0, new List<string>());
        int asyncVoid = 0, discarded = 0;
        var perFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in new[] { "NurMarketKassa.Avalonia", "NurMarketKassa.ViewModels", "NurMarketKassa.Infrastructure" })
        {
            var folder = Path.Combine(root, project);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                    continue;
                foreach (var line in File.ReadLines(file))
                {
                    if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                        continue;
                    var hit = false;
                    if (AsyncVoid.IsMatch(line))
                    {
                        asyncVoid++;
                        hit = true;
                    }
                    if (DiscardedAsync.IsMatch(line))
                    {
                        discarded++;
                        hit = true;
                    }
                    if (hit)
                        perFile[Path.GetFileName(file)] = perFile.GetValueOrDefault(Path.GetFileName(file)) + 1;
                }
            }
        }
        return (asyncVoid, discarded, perFile.OrderByDescending(p => p.Value).Take(8).Select(p => $"{p.Key} ({p.Value})").ToList());
    }

    [Fact]
    public void NoNewAsyncVoid()
    {
        if (SolutionRoot() is null)
            return; // исходников рядом нет (запуск из упакованной сборки) — проверка только в репозитории
        var (asyncVoid, _, top) = Count();
        asyncVoid.Should().BeLessThanOrEqualTo(AsyncVoidBaseline,
            "новый «async void» теряет исключения (сбой оплаты или чека не виден ни кассиру, ни журналу): верните Task и ждите его; для обработчика события — try/catch с PosLogger. Больше всего в: " + string.Join(", ", top));
    }

    [Fact]
    public void NoNewDiscardedAsyncCalls()
    {
        if (SolutionRoot() is null)
            return;
        var (_, discarded, top) = Count();
        discarded.Should().BeLessThanOrEqualTo(DiscardedAsyncBaseline,
            "новый «_ = …Async(» — исключение уходит в пустоту: дождитесь задачи (await) или запустите через обёртку с записью в журнал. Больше всего в: " + string.Join(", ", top));
    }

    [Fact]
    public void Patterns_CatchTheKnownBadForms()
    {
        AsyncVoid.IsMatch("    private async void OnClick(object? s, RoutedEventArgs e)").Should().BeTrue();
        AsyncVoid.IsMatch("    private async Task OnClickAsync()").Should().BeFalse();
        DiscardedAsync.IsMatch("            _ = ResyncShiftAfterDesyncAsync(rejectedShiftId);").Should().BeTrue();
        DiscardedAsync.IsMatch("        _timer = new Timer(_ => _ = FlushAsync(), null, 1, 2);").Should().BeTrue();
        DiscardedAsync.IsMatch("            _ = _service.SendAsync(x);").Should().BeTrue();
        DiscardedAsync.IsMatch("            var result = await FooAsync();").Should().BeFalse("результат используется");
        DiscardedAsync.IsMatch("            Items.Add(_ => x);").Should().BeFalse("лямбда без присвоения");
        DiscardedAsync.IsMatch("            my_ = FooAsync();").Should().BeFalse("имя, а не пустое «_»");
    }

    [Fact]
    public void CurrentCount_IsKnown()
    {
        if (SolutionRoot() is null)
            return;
        var (asyncVoid, discarded, _) = Count();
        asyncVoid.Should().BeGreaterThan(0, "счётчик работает");
        discarded.Should().BeGreaterThan(0, "счётчик работает");
    }
}
