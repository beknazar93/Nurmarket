using System.Text.RegularExpressions;
using FluentAssertions;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-06 (аудит 06.12, «36 сырых ex.Message»): храповик. Строки вида <c>Tr.T("Не удалось …: ") + ex.Message</c> показывают кассиру сырой текст исключения (на других языках хвост
/// остаётся по-английски/по-русски). Новых таких мест быть не должно: для экрана — <c>ServerOutageMonitor.UserText(ex)</c> (сеть, сервер, права, свои сообщения) или
/// <c>ServerOutageMonitor.PrintFailureText(ex)</c> (печать). Число оставшихся — предел; уменьшили — уменьшите и предел.</summary>
public sealed class RawExceptionTextRatchetTests
{
    // Было 122 на 06.12.2026 после замены в оплате, возврате, печати чека и смене (кассовые пути); волна A (06.12): файлы — FileFailureText, устройства — DeviceFailureText,
    // сервер — UserText, печать — PrintFailureText, слова сервера в своём исключении — ServerDetailText. Остаток 0: все места ниже в списке — не текст кассиру.
    private const int Baseline = 0;

    // 2026-12-06: файлы, где «+ ex.Message» — не экран: журнал/диагностика/подробности для техподдержки, разбор ответа, код результата устройства. Новые файлы сюда без причины не добавлять.
    private static readonly HashSet<string> NotCashierText = new(StringComparer.OrdinalIgnoreCase)
    {
        "DebtPaymentRunner.cs", "DeviceDiagnostics.Stall.cs", "MemoryDiagnostics.cs", "StateBlock.cs", "ShtrikhPcImportWriter.cs", "SaleReturnLedger.cs",
        "OfflineOperationsStore.cs", "MarketplaceThemePackage.cs", "PrinterQueueInstaller.cs", "ScaleNetworkScanner.Subnets.cs", "ShtrikhScaleSettingsWindow.axaml.cs",
        "DeviceBehavior.cs", "MassaKScaleService.cs", // ответы эмулятора устройства и строка протокола в журнале обмена весов
    };

    private static readonly Regex RawTail = new(@"""\)?\s*\+\s*(ex|e)\.Message\b", RegexOptions.Compiled);

    // 2026-12-07 (аудит 07.12, п. 10): храповик ловил один шаблон «") + ex.Message». Теперь и прямые показы: ShowError(ex.Message) / ShowResult(ex.Message, …) / PosMessageBox.Show(ex.Message, …) / SetStatus(ex.Message),
    // присвоение «….Text = ex.Message;» и «… + (… ?? ex.Message)» в тексте для кассира. Остаток — 0; для экрана — ServerOutageMonitor.UserText / FileFailureText / DeviceFailureText / PrintFailureText / FriendlyError.
    private static readonly Regex[] DirectShows =
    [
        new(@"\b(Show\w*|Set\w*Status\w*|Set\w*Error\w*)\(\s*(ex|e)\.Message\s*[,)]", RegexOptions.Compiled),
        new(@"\.(Text|SummaryText|StatusText|ErrorText)\s*=\s*(ex|e)\.Message\s*;", RegexOptions.Compiled),
        new(@"\+\s*\([^;]*\?\?\s*(ex|e)\.Message\s*\)", RegexOptions.Compiled),
    ];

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

    [Fact]
    public void NoNewRawExceptionMessageAppendedToCashierText()
    {
        var root = SolutionRoot();
        if (root is null)
            return; // исходников рядом нет (запуск из упакованной сборки) — проверка только в репозитории
        var count = 0;
        var where = new List<string>();
        foreach (var project in new[] { "NurMarketKassa.Avalonia", "NurMarketKassa.ViewModels", "NurMarketKassa.Infrastructure" })
        {
            var folder = Path.Combine(root, project);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                    continue;
                if (NotCashierText.Contains(Path.GetFileName(file)))
                    continue;
                foreach (var line in File.ReadLines(file))
                {
                    if (line.Contains("PosLogger", StringComparison.Ordinal) || line.Contains("Log(", StringComparison.Ordinal))
                        continue;
                    // 2026-12-06: «Payload + " " + ex.Message» — разбор ответа сервера по кодам, на экран не идёт.
                    if (line.Contains("Payload", StringComparison.Ordinal))
                        continue;
                    if (RawTail.IsMatch(line))
                    {
                        count++;
                        where.Add(Path.GetFileName(file));
                    }
                }
            }
        }

        count.Should().BeLessThanOrEqualTo(Baseline,
            "сырой текст исключения кассиру не показываем: используйте ServerOutageMonitor.UserText / PrintFailureText. Файлы: " + string.Join(", ", where.Distinct().Take(20)));
    }

    [Fact]
    public void NoDirectExceptionMessageShownOnScreen()
    {
        var root = SolutionRoot();
        if (root is null)
            return;
        var where = new List<string>();
        foreach (var project in new[] { "NurMarketKassa.Avalonia", "NurMarketKassa.ViewModels", "NurMarketKassa.Infrastructure" })
        {
            var folder = Path.Combine(root, project);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                    continue;
                if (NotCashierText.Contains(Path.GetFileName(file)))
                    continue;
                var n = 0;
                foreach (var line in File.ReadLines(file))
                {
                    n++;
                    if (line.Contains("PosLogger", StringComparison.Ordinal) || line.Contains("Log(", StringComparison.Ordinal) || line.Contains("Payload", StringComparison.Ordinal))
                        continue;
                    if (DirectShows.Any(r => r.IsMatch(line)))
                        where.Add(Path.GetFileName(file) + ":" + n);
                }
            }
        }
        where.Should().BeEmpty("сырой текст исключения кассиру не показываем (ShowError(ex.Message), …Text = ex.Message): используйте ServerOutageMonitor.UserText / DeviceFailureText / FileFailureText / FriendlyError");
    }

    /// <summary>2026-12-10 (аудит 10.12, «сырые показы»): в окнах и моделях представления нельзя подставлять <c>{ex.Message}</c> в текст для кассира (<c>Tr.T($"…: {ex.Message}", …)</c>) — на пяти языках
    /// хвост остаётся английским .NET-текстом. Вместо него — ServerOutageMonitor.UserText / FileFailureText / DeviceFailureText / PrintFailureText. Журнал (Log, LogFailure) и разбор ответа не считаются.</summary>
    [Fact]
    public void NoInterpolatedExceptionMessageInWindowsAndViewModels()
    {
        var root = SolutionRoot();
        if (root is null)
            return;
        var raw = new Regex(@"\{(ex|e)\.Message\}", RegexOptions.Compiled);
        var where = new List<string>();
        foreach (var folder in new[] { Path.Combine(root, "NurMarketKassa.Avalonia", "Views.axaml"), Path.Combine(root, "NurMarketKassa.Avalonia", "Views"), Path.Combine(root, "NurMarketKassa.ViewModels") })
        {
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                    continue;
                if (NotCashierText.Contains(Path.GetFileName(file)))
                    continue;
                var n = 0;
                foreach (var line in File.ReadLines(file))
                {
                    n++;
                    if (line.Contains("PosLogger", StringComparison.Ordinal) || line.Contains("Log(", StringComparison.Ordinal) || line.Contains("LogFailure", StringComparison.Ordinal)
                        || line.Contains("Payload", StringComparison.Ordinal) || line.Contains("GetType()", StringComparison.Ordinal))
                        continue; // журнал, разбор ответа, «Имя типа: текст» для журнала/диагностики
                    if (raw.IsMatch(line))
                        where.Add(Path.GetFileName(file) + ":" + n);
                }
            }
        }
        where.Should().BeEmpty("сырой {ex.Message} в тексте окна не показываем: ServerOutageMonitor.UserText / FileFailureText / DeviceFailureText / PrintFailureText");
    }

    [Fact]
    public void DirectShowPatterns_CatchTheKnownBadForms()
    {
        DirectShows.Any(r => r.IsMatch("            ShowError(ex.Message);")).Should().BeTrue();
        DirectShows.Any(r => r.IsMatch("            ShowResult(ex.Message, true);")).Should().BeTrue();
        DirectShows.Any(r => r.IsMatch("                PosMessageBox.Show(ex.Message, \"x\", b, i);")).Should().BeTrue();
        DirectShows.Any(r => r.IsMatch("            StatusText.Text = ex.Message;")).Should().BeTrue();
        DirectShows.Any(r => r.IsMatch("            _error.Text = T(\"a\", \"b\") + (ReturnSaleDialog.RefundExceedsText(ex) ?? ex.Message);")).Should().BeTrue();
        DirectShows.Any(r => r.IsMatch("            ShowError(ServerOutageMonitor.UserText(ex));")).Should().BeFalse("через хелпер — можно");
        DirectShows.Any(r => r.IsMatch("            return v.GetString() ?? ex.Message;")).Should().BeFalse("это разбор ответа, не показ");
    }

    [Fact]
    public void UzbekOfflineShiftCloseText_HasNoExtraParenthesis()
    {
        var root = SolutionRoot();
        if (root is null)
            return;
        var file = Directory.EnumerateFiles(Path.Combine(root, "NurMarketKassa.Infrastructure"), "CashShiftService.cs", SearchOption.AllDirectories).FirstOrDefault();
        file.Should().NotBeNull();
        File.ReadAllText(file!).Should().NotContain("UnavailableText}))", "2026-12-07: в узбекском тексте закрытия смены офлайн была лишняя «)»");
    }
}
