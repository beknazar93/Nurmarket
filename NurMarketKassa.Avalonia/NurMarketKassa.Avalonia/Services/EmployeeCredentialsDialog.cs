using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-09-08: сервер сам генерирует пароль нового сотрудника и возвращает его в ответе
/// на создание (подтверждено — сайт сразу показывает окно "Логин сотрудника" с логином/паролем и
/// кнопками копирования). Этот пароль показывается только один раз, сразу после создания — если
/// его не записать/не скопировать сейчас, потом его взять неоткуда (сервер его больше не
/// показывает). Повторяем то же самое поведение здесь.
/// 2026-12-04 (1.18.2, задача 6): тут же «Памятка входа» — лист с логином, паролем, адресом входа и (по желанию) QR-бейджем:
/// печать A4 или PDF. Пароль живёт только пока открыто окно: ни в настройки, ни в журнал программа его не пишет.</summary>
public sealed class EmployeeCredentialsDialog : Window
{
    private readonly string _login;
    private readonly string _password;
    private readonly string _name;
    private readonly string _role;
    private readonly string? _serverId;
    private CashierBadgeCard? _badge;
    private readonly TextBlock _warning = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notice = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _error;
    private readonly Button _badgeButton;
    private readonly Button _printButton;
    private readonly Button _pdfButton;

    // Подмены для тестов: без настоящего принтера, диалога файла и сервера бейджей.
    public Func<Window, Task<CashierBadgeCard?>>? IssueBadgeOverride { get; set; }
    public Func<Window, Task<string?>>? PickPrinterOverride { get; set; }
    public Func<string, EmployeeMemo, Task<string?>>? PrintOverride { get; set; }
    public Func<string, Task<string?>>? SavePathOverride { get; set; }

    public EmployeeCredentialsDialog(string email, string password, string name = "", string role = "", string? serverId = null)
    {
        _login = email;
        _password = password;
        _name = name;
        _role = role;
        _serverId = serverId;
        Title = Tr.T("Логин сотрудника", "Кызматкердин логини", "Employee login", "Giriş bilgileri", "Xodim logini");
        // 2026-10-22 (модалки, пакет 4): общая рамка ModalShell (S 512) вместо системной: кнопки 44+ px, Esc/✕/Enter —
        // «Готово», цвета темы вместо Gray. Предупреждение «пароль больше не покажется» — подзаголовком.
        SectionCards.AsModal(this, 512);

        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(BuildField(EmployeeMemoSkia.LoginLabel(), email));
        panel.Children.Add(BuildField(EmployeeMemoSkia.PasswordLabel(), password));
        panel.Children.Add(BuildField(EmployeeMemoSkia.SiteLabel(), EmployeeMemo.DefaultSiteUrl));

        _warning.Bind(TextBlock.ForegroundProperty, _warning.GetResourceObservable("BrushTextSoft"));
        _warning.Text = EmployeeMemoSkia.WarningText(false);
        panel.Children.Add(_warning);
        _error = SectionCards.ErrorText(this);
        panel.Children.Add(_error);

        _badgeButton = SectionCards.Secondary(Tr.T("QR-бейдж в памятку…", "Эскертмеге QR-бейдж…", "Add a QR badge…", "Nota QR rozet ekle…", "Eslatmaga QR-beydj…"));
        _badgeButton.Name = "MemoBadgeButton";
        _badgeButton.IsVisible = !string.IsNullOrWhiteSpace(serverId);
        _badgeButton.Click += async (_, _) => await GuardAsync(AddBadgeAsync);
        _printButton = SectionCards.Secondary(Tr.T("Напечатать памятку…", "Эскертмени басып чыгаруу…", "Print the memo…", "Notu yazdır…", "Eslatmani chop etish…"));
        _printButton.Name = "MemoPrintButton";
        // Только Windows: на Linux прямая печать пошла бы через временный PDF-файл, а пароль программа в файлы не пишет — там «Памятка в PDF…».
        _printButton.IsVisible = OperatingSystem.IsWindows();
        _printButton.Click += async (_, _) => await GuardAsync(PrintAsync);
        _pdfButton = SectionCards.Secondary(Tr.T("Памятка в PDF…", "Эскертме PDF'те…", "Memo as PDF…", "Not PDF olarak…", "Eslatma PDF'da…"));
        _pdfButton.Name = "MemoPdfButton";
        _pdfButton.Click += async (_, _) => await GuardAsync(SavePdfAsync);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal }; // кнопки переносятся, а не обрезаются
        foreach (var b in new[] { _badgeButton, _printButton, _pdfButton })
        {
            var cell = new Border { Margin = new Thickness(0, 0, 12, 8), Child = b };
            cell.Bind(IsVisibleProperty, b.GetObservable(IsVisibleProperty));
            actions.Children.Add(cell);
        }
        panel.Children.Add(actions);
        _notice.Name = "MemoNotice";
        _notice.Bind(TextBlock.ForegroundProperty, _notice.GetResourceObservable("BrushTextSoft"));
        panel.Children.Add(_notice);

        var closeButton = SectionCards.Primary(Tr.T("Готово", "Даяр", "Done", "Tamam", "Tayyor"), isDefault: true);
        closeButton.IsCancel = true;
        closeButton.Click += (_, _) => Close(true);

        var shell = SectionCards.Shell(Title,
            Tr.T(
                "Запишите или скопируйте — повторно этот пароль не показывается.",
                "Жазып алыңыз же көчүрүңүз — бул сырсөз кайра көрсөтүлбөйт.",
                "Save or copy it now — this password won't be shown again.",
                "Not alın veya kopyalayın — bu şifre bir daha gösterilmeyecek.",
                "Yozib oling yoki nusxalang — bu parol boshqa ko'rsatilmaydi."),
            panel, SectionCards.Buttons(closeButton));
        shell.InitialFocus = closeButton;
        Content = shell;
        Closed += (_, _) => _badge = null;
    }

    /// <summary>Что попадёт на лист: то, что видно в окне, плюс магазин из настроек чека.</summary>
    public EmployeeMemo Memo() => new()
    {
        Name = _name,
        Role = _role,
        Store = UserPreferences.Instance.StoreName ?? "",
        StoreAddress = UserPreferences.Instance.StoreAddress ?? "",
        Login = _login,
        Password = _password,
        Badge = _badge,
    };

    /// <summary>Действия памятки под защитой: ошибка принтера/диска — сообщение в окне, а не «Произошла ошибка в программе» (окно с паролем не теряется).</summary>
    private async Task GuardAsync(Func<Task> action)
    {
        SectionCards.ShowError(_error, null);
        ShowNotice(null);
        _badgeButton.IsEnabled = _printButton.IsEnabled = _pdfButton.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Памятка входа: действие не удалось ({ex.GetType().Name}).", "STAFF");
            SectionCards.ShowError(_error, Tr.T("Не удалось выполнить: ", "Аткарылган жок: ", "Could not complete: ", "Tamamlanamadı: ", "Bajarib bo'lmadi: ") + ServerOutageMonitor.UserText(ex));
        }
        finally
        {
            _badgeButton.IsEnabled = _printButton.IsEnabled = _pdfButton.IsEnabled = true;
        }
    }

    private void ShowNotice(string? text)
    {
        _notice.Text = text ?? "";
        _notice.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    /// <summary>Выпуск бейджа — обычным окном «QR для входа» (те же права, сроки, PIN и подтверждения); выпущенный там код попадает в памятку.</summary>
    private async Task AddBadgeAsync()
    {
        CashierBadgeCard? card;
        if (IssueBadgeOverride is { } issue)
            card = await issue(this);
        else
        {
            var window = new CashierBadgeWindow(_serverId!, _name, _login);
            await PosDialogHost.ShowAsync(window, this);
            card = window.IssuedCard;
        }
        if (card is null)
            return;
        _badge = card;
        _warning.Text = EmployeeMemoSkia.WarningText(true);
        ShowNotice(Tr.T("QR-бейдж добавлен в памятку — напечатайте её или сохраните в PDF.", "QR-бейдж эскертмеге кошулду — аны басып чыгарыңыз же PDF'ке сактаңыз.",
            "The QR badge is added to the memo — print it or save it as PDF.", "QR rozet nota eklendi — yazdırın veya PDF olarak kaydedin.", "QR-beydj eslatmaga qo'shildi — chop eting yoki PDF'ga saqlang."));
    }

    private async Task PrintAsync()
    {
        string? printer;
        if (PickPrinterOverride is { } pick)
            printer = await pick(this);
        else
        {
            var list = ClientDocPrint.Printers();
            if (list.Count == 0)
            {
                SectionCards.ShowError(_error, Tr.T("Принтеры не найдены — сохраните PDF и напечатайте его.", "Принтерлер табылган жок — PDF'ти сактап, басып чыгарыңыз.",
                    "No printers found — save the PDF and print it.", "Yazıcı bulunamadı — PDF'i kaydedip yazdırın.", "Printerlar topilmadi — PDF'ni saqlab, chop eting."));
                return;
            }
            var dialog = new CashierBadgePrinterDialog(list, ClientDocPrint.DefaultPrinter(),
                Tr.T("Печать памятки входа", "Кирүү эскертмесин басып чыгаруу", "Print the sign-in memo", "Giriş notunu yazdır", "Kirish eslatmasini chop etish"),
                Tr.T("Бумага A4. На листе пароль — заберите его из принтера сразу.", "A4 кагаз. Баракта сырсөз бар — аны принтерден дароо алыңыз.",
                    "A4 paper. The sheet holds the password — take it from the printer at once.", "A4 kağıt. Sayfada şifre var — yazıcıdan hemen alın.", "A4 qog'oz. Varaqda parol bor — uni printerdan darhol oling."));
            await PosDialogHost.ShowAsync(dialog, this);
            printer = dialog.Printer;
        }
        if (printer is null)
            return;
        ShowNotice(Tr.T("Печатаю…", "Басылууда…", "Printing…", "Yazdırılıyor…", "Chop etilmoqda…"));
        var memo = Memo();
        var error = PrintOverride is { } print ? await print(printer, memo) : await Task.Run(() => EmployeeMemoSkia.Print(printer, memo));
        if (error is null)
            ShowNotice(Tr.T("Памятка отправлена на печать.", "Эскертме басууга жөнөтүлдү.", "The memo is sent to the printer.", "Not yazdırmaya gönderildi.", "Eslatma chop etishga yuborildi."));
        else
        {
            ShowNotice(null);
            SectionCards.ShowError(_error, error);
        }
    }

    private async Task SavePdfAsync()
    {
        var suggested = "pamyatka-" + CashierBadgeWindow.SafeName(string.IsNullOrWhiteSpace(_name) ? "sotrudnik" : _name) + ".pdf";
        var done = Tr.T("PDF сохранён. В файле пароль — храните надёжно и удалите, когда он больше не нужен.",
            "PDF сакталды. Файлда сырсөз бар — ишенимдүү сактаңыз жана керексиз болгондо өчүрүңүз.",
            "PDF saved. The file holds the password — keep it safe and delete it when no longer needed.",
            "PDF kaydedildi. Dosyada şifre var — güvenle saklayın, gerekmeyince silin.",
            "PDF saqlandi. Faylda parol bor — ishonchli saqlang va kerak bo'lmaganda o'chiring.");
        if (SavePathOverride is { } pick)
        {
            if (await pick(suggested) is not { } path)
                return;
            await File.WriteAllBytesAsync(path, EmployeeMemoSkia.CreatePdf(Memo()));
        }
        else
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.T("Сохранить памятку как PDF", "Эскертмени PDF катары сактоо", "Save the memo as PDF", "Notu PDF olarak kaydet", "Eslatmani PDF sifatida saqlash"),
                SuggestedFileName = suggested,
                DefaultExtension = "pdf",
                FileTypeChoices = new[] { new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" } } },
            });
            if (file is null)
                return;
            var bytes = EmployeeMemoSkia.CreatePdf(Memo());
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
        }
        PosLogger.Log("Памятка входа сотрудника сохранена в PDF.", "STAFF");
        ShowNotice(done);
    }

    private Grid BuildField(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };

        var caption = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        caption.Bind(TextBlock.ForegroundProperty, caption.GetResourceObservable("BrushTextSoft"));
        Grid.SetColumnSpan(caption, 2);
        var valueBox = SectionCards.Field(new TextBox { Text = value, IsReadOnly = true });
        Avalonia.Automation.AutomationProperties.SetName(valueBox, label);
        Grid.SetRow(valueBox, 1);

        var copyText = Tr.T("Копировать", "Көчүрүү", "Copy", "Kopyala", "Nusxalash");
        var copyButton = SectionCards.Secondary(copyText);
        Avalonia.Automation.AutomationProperties.SetName(copyButton, copyText + ": " + label);
        copyButton.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetRow(copyButton, 1);
        Grid.SetColumn(copyButton, 1);
        copyButton.Click += async (_, _) =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is IClipboard c)
            {
                await c.SetTextAsync(value);
                // 2026-10-22 (модалки, пакет 4): видно, что скопировано.
                copyButton.Content = Tr.T("Скопировано ✓", "Көчүрүлдү ✓", "Copied ✓", "Kopyalandı ✓", "Nusxalandi ✓");
            }
        };

        grid.Children.Add(caption);
        grid.Children.Add(valueBox);
        grid.Children.Add(copyButton);
        return grid;
    }
}
