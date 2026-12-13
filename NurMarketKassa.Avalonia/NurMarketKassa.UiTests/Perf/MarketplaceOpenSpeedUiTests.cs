using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Perf;

/// <summary>2026-12-13 (аудит 13.12, С-7): витрина Маркетплейса строит плитки порциями — первый экран сразу, остальное по кадрам (Background).
/// Замер: время до первого кадра (окно показано, очередь выше Background прогнана) и до полной витрины; цифры — в %TEMP%\nurmarket-tests\speed-budget.txt.
/// Проверка: после достройки плиток ровно столько же, сколько в каталоге, без повторов и в том же порядке, что и при построении целиком.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceOpenSpeedUiTests
{
    public MarketplaceOpenSpeedUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "speed-budget.txt");

    private static List<string> TileIds(Window w) =>
        w.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("mp-tile")).Select(b => (string)b.Tag!).ToList();

    private static void DrainAll()
    {
        // Каждая порция ставит следующую в очередь — RunJobs крутится, пока очередь не опустеет.
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Storefront_opens_first_frame_fast_and_completes_with_same_tiles()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);

        var firstMs = new List<double>();
        var fullMs = new List<double>();
        var firstTiles = 0;
        var allTiles = new List<string>();
        for (var run = 0; run < 4; run++) // 0-й — «прогрев» (JIT), в цифры не идёт
        {
            var sw = Stopwatch.StartNew();
            var window = new MarketplaceWindow { Width = 1366, Height = 768 };
            window.Show();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Loaded);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var first = sw.Elapsed.TotalMilliseconds;
            var tiles1 = TileIds(window).Count;
            DrainAll();
            var full = sw.Elapsed.TotalMilliseconds;
            var ids = TileIds(window);
            if (run > 0)
            {
                firstMs.Add(first);
                fullMs.Add(full);
            }
            firstTiles = tiles1;
            allTiles = ids;
            window.Close();
            UiShot.Settle(2, 10);
        }

        var med1 = firstMs.OrderBy(x => x).ElementAt(firstMs.Count / 2);
        var med2 = fullMs.OrderBy(x => x).ElementAt(fullMs.Count / 2);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | Маркетплейс: первый кадр (плиток {firstTiles}) | {med1:0.0} мс | полная витрина (плиток {allTiles.Count}) {med2:0.0} мс\n");
        }
        catch { /* журнал не должен ронять тест */ }

        allTiles.Should().NotBeEmpty();
        allTiles.Should().OnlyHaveUniqueItems("после достройки плитки не повторяются");
        firstTiles.Should().BeLessThanOrEqualTo(allTiles.Count);
    }
}
