using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (1.18.2, задача 8 «проверка здоровья магазина»): итог проверки одним списком — «Срочно», «Стоит исправить», «К сведению» —
/// и у каждой находки кнопка к исправлению: список товаров на складе, окно «Неотправленное», копия базы. Проверка только читает.</summary>
public sealed class ShopHealthWindow : Window
{
    private readonly Func<ShopHealthInput> _collect;
    private readonly TextBlock _summary = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Name = "HealthSummary" };
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly TextBlock _notice = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false, Name = "HealthNotice" };
    private readonly Button _again;

    /// <summary>Находка, по которой нажали «Показать на складе» или «Открыть „Неотправленное“», — окно закрывается, а склад выполняет переход.</summary>
    public HealthFinding? Chosen { get; private set; }

    /// <summary>Копия базы; подменяется тестами.</summary>
    public Func<string?> Backup { get; set; } = () => DatabaseService.CreateBackup();

    public IReadOnlyList<HealthFinding> Findings { get; private set; } = [];

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string EntryText() => T("Проверка магазина", "Дүкөндү текшерүү", "Shop check", "Mağaza kontrolü", "Do'konni tekshirish");

    public ShopHealthWindow(Func<ShopHealthInput> collect)
    {
        _collect = collect;
        Title = EntryText();
        SectionCards.AsModal(this, 720);

        _summary.Bind(TextBlock.ForegroundProperty, _summary.GetResourceObservable("BrushText"));
        _notice.Bind(TextBlock.ForegroundProperty, _notice.GetResourceObservable("BrushText"));
        var content = new StackPanel { Spacing = 12, Children = { _summary, _notice, _list } };

        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close();
        _again = SectionCards.Secondary(T("Проверить ещё раз", "Кайра текшерүү", "Check again", "Tekrar kontrol et", "Qayta tekshirish"));
        _again.Name = "HealthAgain";
        _again.Click += async (_, _) => await RunAsync();

        var shell = SectionCards.Shell(Title!, T("Только смотрит — ничего не меняет и никуда не отправляет.", "Жөн гана карайт — эч нерсени өзгөртпөйт жана жөнөтпөйт.",
                "It only looks — nothing is changed or sent.", "Yalnızca inceler — hiçbir şeyi değiştirmez veya göndermez.", "Faqat ko'radi — hech narsani o'zgartirmaydi va yubormaydi."),
            content, SectionCards.Buttons(close, _again));
        shell.InitialFocus = close;
        Content = shell;
        Opened += async (_, _) => await RunAsync();
    }

    public async Task RunAsync()
    {
        _again.IsEnabled = false;
        try
        {
            _summary.Text = T("Проверяю…", "Текшерилүүдө…", "Checking…", "Kontrol ediliyor…", "Tekshirilmoqda…");
            var input = _collect();
            Findings = await Task.Run(() => ShopHealth.Check(input)).ConfigureAwait(true);
            Render(input.Products.Count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Проверка магазина не выполнена: {ex}", "WARNING");
            _summary.Text = T("Проверка не выполнена: ", "Текшерүү аткарылган жок: ", "The check failed: ", "Kontrol başarısız: ", "Tekshirish bajarilmadi: ") + ServerOutageMonitor.UserText(ex);
        }
        finally
        {
            _again.IsEnabled = true;
        }
    }

    private void Render(int products)
    {
        _list.Children.Clear();
        var urgent = Findings.Count(f => f.Level == HealthLevel.Urgent);
        var fix = Findings.Count(f => f.Level == HealthLevel.Fix);
        var note = Findings.Count(f => f.Level == HealthLevel.Note);
        var head = Findings.Count == 0
            ? T("Всё в порядке: замечаний нет.", "Баары жайында: эскертүү жок.", "All good: nothing to fix.", "Her şey yolunda: sorun yok.", "Hammasi joyida: kamchilik yo'q.")
            : $"{LevelText(HealthLevel.Urgent)}: {urgent} · {LevelText(HealthLevel.Fix)}: {fix} · {LevelText(HealthLevel.Note)}: {note}";
        _summary.Text = head + "\n" + T($"Проверено товаров: {products}.", $"Текшерилген товарлар: {products}.", $"Products checked: {products}.", $"Kontrol edilen ürün: {products}.", $"Tekshirilgan mahsulotlar: {products}.");
        foreach (var f in Findings)
            _list.Children.Add(Card(f));
    }

    private static string LevelText(HealthLevel level) => level switch
    {
        HealthLevel.Urgent => T("Срочно", "Шашылыш", "Urgent", "Acil", "Shoshilinch"),
        HealthLevel.Fix => T("Стоит исправить", "Оңдоо керек", "Worth fixing", "Düzeltilmeli", "Tuzatish kerak"),
        _ => T("К сведению", "Маалымат үчүн", "For your information", "Bilginize", "Ma'lumot uchun"),
    };

    private Control Card(HealthFinding f)
    {
        var (brush, soft) = f.Level switch
        {
            HealthLevel.Urgent => ("BrushDanger", "BrushDangerSoft"),
            HealthLevel.Fix => ("BrushWarning", "BrushWarningSoft"),
            _ => ("BrushTextSoft", "BrushPanelSoft"),
        };
        var levelText = new TextBlock { Text = LevelText(f.Level), FontSize = 12, FontWeight = FontWeight.SemiBold };
        levelText.Bind(TextBlock.ForegroundProperty, levelText.GetResourceObservable(brush));
        var badge = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3), Child = levelText, HorizontalAlignment = HorizontalAlignment.Left };
        badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable(soft));

        var title = new TextBlock { Text = f.Fix == HealthFix.Backup ? f.Title : $"{f.Title} — {f.Count}", FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("BrushText"));
        var body = new StackPanel { Spacing = 6, Children = { badge, title, Soft(f.Advice) } };
        if (f.Examples.Count > 0)
        {
            var names = string.Join(", ", f.Examples.Select(n => n.Length > 40 ? n[..40] + "…" : n));
            var more = f.Count - f.Examples.Count;
            if (more > 0)
                names += T($" и ещё {more}", $" жана дагы {more}", $" and {more} more", $" ve {more} daha", $" va yana {more} ta");
            body.Children.Add(Soft(names));
        }

        var action = SectionCards.Secondary(f.Fix switch
        {
            HealthFix.Outbox => T("Открыть «Неотправленное»", "«Жөнөтүлбөгөндөрдү» ачуу", "Open “Unsent”", "«Gönderilmeyenler»i aç", "«Yuborilmaganlar»ni ochish"),
            HealthFix.Backup => T("Сделать копию сейчас", "Көчүрмөнү азыр жасоо", "Back up now", "Şimdi yedekle", "Hozir nusxa olish"),
            _ => T("Показать на складе", "Кампада көрсөтүү", "Show in warehouse", "Depoda göster", "Omborda ko'rsatish"),
        });
        action.Name = "HealthFix_" + f.Key.Replace('-', '_');
        Avalonia.Automation.AutomationProperties.SetName(action, $"{action.Content}: {f.Title}");
        action.HorizontalAlignment = HorizontalAlignment.Left;
        action.Click += async (_, _) =>
        {
            if (f.Fix == HealthFix.Backup)
            {
                await BackupAsync(action);
                return;
            }
            Chosen = f;
            Close();
        };
        body.Children.Add(action);

        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12), BorderThickness = new Thickness(1), Child = body };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("BrushPanel"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("BrushBorder"));
        return card;
    }

    private async Task BackupAsync(Button button)
    {
        button.IsEnabled = false;
        var path = await Task.Run(Backup).ConfigureAwait(true);
        _notice.IsVisible = true;
        _notice.Text = path is null
            ? T("Копию сделать не удалось — проверьте свободное место на диске (подробности в журнале).", "Көчүрмө жасалган жок — дисктеги бош орунду текшериңиз (чоо-жайы журналда).",
                "The copy could not be made — check free disk space (details in the log).", "Yedek alınamadı — disk alanını kontrol edin (ayrıntılar günlükte).", "Nusxa olinmadi — diskdagi bo'sh joyni tekshiring (tafsilotlar jurnalda).")
            : T("Копия сделана: ", "Көчүрмө жасалды: ", "Backup made: ", "Yedek alındı: ", "Nusxa olindi: ") + path;
        if (path is null)
            button.IsEnabled = true;
        else
            await RunAsync();
    }

    private static TextBlock Soft(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
        return t;
    }
}
