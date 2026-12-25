using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, волна 2, п. 3): кнопка «?» в строке над разделом (рядом с «Обновить» и «Excel»; в «Сводке» — там же, у колокольчика).
/// Нажатие — всплывающая подсказка: название раздела, 2–3 предложения «что здесь делать» (<see cref="OwnerSectionHelp"/>) и ссылка на статью базы знаний:
/// «Видеоурок», если в статье есть анимация, иначе «Инструкция». Статьи нет — подсказка без ссылки. Одна реализация на все разделы.</summary>
public partial class OwnerShellWindow
{
    private Button? _sectionHelpButton;

    /// <summary>Ключ раздела, к которому сейчас относится «?» (для проверок).</summary>
    public string? HelpKey { get; private set; }

    private Button EnsureSectionHelpButton()
    {
        if (_sectionHelpButton is { } existing)
            return existing;
        var button = new Button
        {
            Name = "SectionHelpButton",
            Content = new TextBlock { Text = "?", FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            Classes = { "iconBtn" },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            IsVisible = false,
        };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        flyout.Opening += (_, _) => flyout.Content = BuildHelpContent(flyout);
        button.Flyout = flyout;
        CaptionButtons.Children.Insert(0, button);
        _sectionHelpButton = button;
        HookHelpResize();
        return button;
    }

    private void UpdateSectionHelpButton(Section? section)
    {
        var button = EnsureSectionHelpButton();
        var key = section?.Key ?? "overview";
        HelpKey = OwnerSectionHelp.For(key) is null ? null : key;
        var tip = Tr.T("Что здесь делать", "Бул жерде эмне кылуу керек", "What to do here", "Burada ne yapılır", "Bu yerda nima qilish kerak");
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        // В режиме касания — цель 44, как у «Обновить» рядом.
        var touch = NurMarketKassa.AvaloniaHost.Services.ScreenProfile.Current(this).IsTouchMode;
        button.MinWidth = button.MinHeight = touch ? NurMarketKassa.AvaloniaHost.Services.ScreenProfile.TouchTarget : 0;
        PlaceHelpButton();
        button.IsVisible = HelpVisible();
    }

    /// <summary>2026-12-25: в «Сводке» на узком окне (меньше 1280) «?» рядом с кнопками окна сжимал заголовок.
    /// 2026-12-26 (аудит владельца: на 1024 справки и видеоурока «Сводки» не было вовсе): там «?» стоит последним в ряду инструментов
    /// (обновить, период, Советник) — это WrapPanel, на нехватке места кнопка переносится, а не налезает. В разделах — у кнопок окна, как было.</summary>
    private bool HelpVisible() => HelpKey is not null;

    /// <summary>2026-12-26: «?» в ряду инструментов «Сводки» (узкое окно), а не у кнопок окна.</summary>
    private bool HelpInOverviewTools => _activeSection is null && Bounds.Width < 1280;

    private void PlaceHelpButton()
    {
        if (_sectionHelpButton is not { } button)
            return;
        var inTools = HelpInOverviewTools;
        Panel target = inTools ? OverviewTools : CaptionButtons;
        if (ReferenceEquals(button.Parent, target))
            return;
        (button.Parent as Panel)?.Children.Remove(button);
        if (inTools)
        {
            button.Margin = new Thickness(10, 0, 0, 3); // как у соседних кнопок ряда (нижнее поле 3 — общий базис)
            target.Children.Add(button);
        }
        else
        {
            button.Margin = new Thickness(0, 0, 6, 0);
            // на прежнее место: перед колокольчиком (или кнопками окна), после «Обновить» и «Excel» раздела
            Control anchor = _bellButton is { } bell && ReferenceEquals(bell.Parent, CaptionButtons) ? bell : MinimizeCaptionButton;
            target.Children.Insert(Math.Max(0, target.Children.IndexOf(anchor)), button);
        }
    }

    private void HookHelpResize()
    {
        SizeChanged += (_, _) =>
        {
            if (_sectionHelpButton is { } b)
            {
                PlaceHelpButton();
                b.IsVisible = HelpVisible();
            }
        };
    }

    /// <summary>Содержимое подсказки для текущего раздела (публичный — для проверок).</summary>
    public Control BuildHelpContent(Flyout? flyout = null)
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 380, Margin = new Thickness(4) };
        if (HelpKey is not { } key || OwnerSectionHelp.For(key) is not { } entry)
            return panel;
        var title = _activeSection is { } s ? TitleFor(s) : Tr.T("Сводка", "Жыйынтык", "Overview", "Özet", "Umumiy ko'rinish");
        panel.Children.Add(new ThemedText("NurFontBody") { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new ThemedText("NurFontSmall") { Name = "SectionHelpText", Text = entry.Text(), TextWrapping = TextWrapping.Wrap });
        if (entry.ArticleId is { } articleId && KnowledgeBaseWindow.ArticleHasAnimation(articleId) is { } video && TariffGate.CanUseService)
        {
            var text = video
                ? "▶ " + Tr.T("Видеоурок", "Видеосабак", "Video lesson", "Video ders", "Video dars")
                : Tr.T("Инструкция с картинками", "Сүрөттөр менен нускама", "Illustrated guide", "Resimli kılavuz", "Rasmli qo'llanma");
            var link = new Button { Name = "SectionHelpLink", Classes = { "link" }, Content = text, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 4) };
            Avalonia.Automation.AutomationProperties.SetName(link, text);
            link.Click += (_, _) =>
            {
                flyout?.Hide();
                OpenKnowledgeArticle(articleId);
            };
            panel.Children.Add(link);
        }
        return panel;
    }

    /// <summary>Открыть «Базу знаний» на статье раздела (раздел «База знаний» уже открыт — переходит на статью).</summary>
    private void OpenKnowledgeArticle(string articleId)
    {
        OpenSection("kb", () => App.GetRequiredService<KnowledgeBaseWindow>());
        if (_sections.FirstOrDefault(x => x.Key == "kb")?.Window is KnowledgeBaseWindow kb)
            kb.OpenArticle(articleId, articleId);
    }
}
