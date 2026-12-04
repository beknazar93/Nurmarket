using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 6 «памятка входа»): окно после создания сотрудника — логин, пароль, адрес, предупреждение, PDF/печать и QR-бейдж.
/// Пароль не попадает в файлы программы и в журнал; файл появляется только по «Памятка в PDF…».</summary>
[Collection("UiScenarios")]
public sealed class EmployeeMemoUiTests : IDisposable
{
    private const string Login = "novyi.kassir@example.kg";
    private const string Password = "Zk9#memo-Secret";
    private const string Code = "NMBADGE:v1:a1b2c3d4e5f6:00112233445566778899aabbccddeeff";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "memo-" + Guid.NewGuid().ToString("N"));

    public EmployeeMemoUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        ModalShell.WorkingAreaForTests = null;
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static EmployeeCredentialsDialog Create(string? serverId = "emp-77") => new(Login, Password, "Новый Кассир", "Кассир", serverId);

    private static void Press(Window w, string name)
    {
        var button = UiDrive.Find<Button>(w, name);
        button.IsEffectivelyVisible.Should().BeTrue(name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(8, 30);
    }

    /// <summary>Все файлы данных программы (временный корень тестов) — ни в одном нет пароля.</summary>
    private static void NoPasswordInProgramData()
    {
        var root = AppPaths.DataRootOverride;
        root.Should().NotBeNullOrEmpty("тесты идут только с временной папкой данных");
        foreach (var file in Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories))
        {
            byte[] bytes;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }
            catch (IOException) { continue; }
            System.Text.Encoding.UTF8.GetString(bytes).Should().NotContain(Password, file);
        }
    }

    [AvaloniaFact]
    public async Task Pdf_print_and_badge_work_and_the_password_stays_out_of_program_data()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dlg = Create();
        var pdf = Path.Combine(_folder, "memo.pdf");
        string? suggested = null;
        var printed = new List<(string Printer, EmployeeMemo Memo)>();
        dlg.SavePathOverride = name => { suggested = name; return Task.FromResult<string?>(pdf); };
        dlg.PickPrinterOverride = _ => Task.FromResult<string?>("Тестовый принтер");
        dlg.PrintOverride = (printer, memo) => { printed.Add((printer, memo)); return Task.FromResult<string?>(null); };
        dlg.IssueBadgeOverride = _ => Task.FromResult<CashierBadgeCard?>(new CashierBadgeCard(Code, "Новый Кассир", "Кассир", "Магазин", null));
        try
        {
            using var _ = UiShot.Render(dlg);
            UiShot.Settle(6, 20);
            var text = string.Join("|", UiDrive.AllText(dlg));
            text.Should().Contain("повторно этот пароль не показывается").And.Contain("Храните памятку надёжно");
            dlg.GetVisualDescendants().OfType<TextBox>().Select(t => t.Text).Should().Contain(new[] { Login, Password, EmployeeMemo.DefaultSiteUrl });
            Directory.GetFiles(_folder).Should().BeEmpty("без «Памятка в PDF» файлов нет");

            Press(dlg, "MemoPrintButton");
            printed.Should().ContainSingle();
            printed[0].Memo.Password.Should().Be(Password);
            printed[0].Memo.Badge.Should().BeNull();
            UiDrive.Find<TextBlock>(dlg, "MemoNotice").Text.Should().Contain("отправлена на печать");

            Press(dlg, "MemoBadgeButton");
            dlg.Memo().Badge!.Code.Should().Be(Code);
            string.Join("|", UiDrive.AllText(dlg)).Should().Contain("QR-ключ");

            Press(dlg, "MemoPdfButton");
            suggested.Should().Be("pamyatka-Новый_Кассир.pdf");
            File.Exists(pdf).Should().BeTrue();
            UiDrive.Find<TextBlock>(dlg, "MemoNotice").Text.Should().Contain("храните надёжно");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
        dlg.Memo().Badge.Should().BeNull("после закрытия окна QR-код не держим");
        UserPreferences.Instance.SaveToDisk();
        NoPasswordInProgramData();
    }

    [AvaloniaFact]
    public async Task Printer_error_is_shown_in_the_window_and_no_badge_button_without_server_id()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dlg = Create(serverId: null);
        dlg.PickPrinterOverride = _ => Task.FromResult<string?>("Тестовый принтер");
        dlg.PrintOverride = (_, _) => throw new InvalidOperationException("принтер выключен");
        try
        {
            using var _ = UiShot.Render(dlg);
            UiShot.Settle(6, 20);
            UiDrive.Find<Button>(dlg, "MemoBadgeButton").IsVisible.Should().BeFalse();
            Press(dlg, "MemoPrintButton");
            string.Join("|", UiDrive.AllText(dlg)).Should().Contain("принтер выключен");
            UiDrive.Find<Button>(dlg, "MemoPrintButton").IsEnabled.Should().BeTrue("можно попробовать ещё раз");
            dlg.IsVisible.Should().BeTrue("окно с паролем не пропадает");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Memo_window_fits_and_nothing_overlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => Create(), "memo", theme, lang, new UiSize(w, h));
    }
}
