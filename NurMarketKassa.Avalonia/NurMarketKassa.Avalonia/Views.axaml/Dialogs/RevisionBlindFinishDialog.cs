using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>Что выбрал кассир в окне «Завершить ревизию» при слепой ревизии.</summary>
internal enum RevisionBlindChoice
{
    /// <summary>Закрыли окно / «Назад».</summary>
    Back,
    /// <summary>«Передать на проверку»: подсчёт в черновик, расхождения увидит старший.</summary>
    Handoff,
    /// <summary>«Показать расхождения»: PIN владельца или бейдж старшего.</summary>
    Reveal,
}

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 1 «слепая ревизия»): окно «Завершить ревизию» у кассира при слепой ревизии. Только «посчитано / не посчитано» — ни учётных остатков,
/// ни числа расхождений, ни денег. Три кнопки: «Передать на проверку» (подсчёт сохраняется, расхождения увидит старший), «Показать расхождения» (PIN владельца или бейдж старшего)
/// и «Назад». Само окно ничего не считает и не проверяет PIN — только возвращает выбор в <see cref="Choice"/>.</summary>
internal sealed class RevisionBlindFinishDialog : Window
{
    public RevisionBlindChoice Choice { get; private set; } = RevisionBlindChoice.Back;

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static TextBlock Text(string text, double size, bool soft = false, bool bold = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        if (bold)
            t.FontWeight = FontWeight.SemiBold;
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(soft ? "BrushTextSoft" : "BrushText"));
        return t;
    }

    public RevisionBlindFinishDialog(RevisionTotals totals)
    {
        Title = T("Завершить ревизию", "Ревизияны аякташ", "Finish the stocktake", "Sayımı bitir", "Inventarizatsiyani yakunlash");
        Width = 560;
        MinWidth = 360;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Text(T($"Посчитано {ReportFormat.Integer(totals.Counted)} из {ReportFormat.Integer(totals.Total)} позиций.",
            $"Саналды {ReportFormat.Integer(totals.Counted)} / {ReportFormat.Integer(totals.Total)} позиция.",
            $"Counted {ReportFormat.Integer(totals.Counted)} of {ReportFormat.Integer(totals.Total)} items.",
            $"{ReportFormat.Integer(totals.Counted)} / {ReportFormat.Integer(totals.Total)} kalem sayıldı.",
            $"{ReportFormat.Integer(totals.Counted)} / {ReportFormat.Integer(totals.Total)} pozitsiya sanaldi."), 15, bold: true));
        body.Children.Add(Text(T($"Не посчитано: {ReportFormat.Integer(totals.NotCounted)}.", $"Саналган жок: {ReportFormat.Integer(totals.NotCounted)}.",
            $"Not counted: {ReportFormat.Integer(totals.NotCounted)}.", $"Sayılmayan: {ReportFormat.Integer(totals.NotCounted)}.", $"Sanalmagan: {ReportFormat.Integer(totals.NotCounted)}."), 13));
        body.Children.Add(Text(T("Ревизия слепая: учёт и расхождения не показываются. Передайте подсчёт на проверку — его откроет владелец или администратор. Либо откройте расхождения сами по PIN владельца или бейджу старшего.",
            "Ревизия сокур: эсеп жана айырмалар көрсөтүлбөйт. Саноону текшерүүгө бериңиз — аны ээси же администратор ачат. Же айырмаларды ээсинин PIN коду же улуунун бейджи менен өзүңүз ачыңыз.",
            "The stocktake is blind: the book quantity and differences are not shown. Hand the count over for review — the owner or an administrator will open it. Or open the differences yourself with the owner PIN or a senior's badge.",
            "Sayım kör: sistem miktarı ve farklar gösterilmez. Sayımı kontrole verin — sahip veya yönetici açar. Ya da farkları sahip PIN'i veya yetkili rozetiyle kendiniz açın.",
            "Inventarizatsiya ko'r: hisob va farqlar ko'rsatilmaydi. Hisobni tekshiruvga topshiring — uni egasi yoki administrator ochadi. Yoki farqlarni egasining PIN kodi yoki katta xodim beydji bilan o'zingiz oching."), 12.5, soft: true));

        var handoff = new Button { Content = T("Передать на проверку", "Текшерүүгө берүү", "Hand over for review", "Kontrole ver", "Tekshiruvga topshirish") };
        handoff.Classes.Add("modal-primary");
        handoff.Click += (_, _) => Finish(RevisionBlindChoice.Handoff);
        var reveal = new Button { Content = T("Показать расхождения (PIN)", "Айырмаларды көрсөтүү (PIN)", "Show differences (PIN)", "Farkları göster (PIN)", "Farqlarni ko'rsatish (PIN)") };
        reveal.Classes.Add("modal-cancel");
        reveal.Click += (_, _) => Finish(RevisionBlindChoice.Reveal);
        var back = new Button { Content = T("Назад", "Артка", "Back", "Geri", "Orqaga"), IsCancel = true };
        back.Classes.Add("modal-cancel");
        back.Click += (_, _) => Finish(RevisionBlindChoice.Back);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in new Button[] { back, reveal, handoff })
        {
            b.Margin = new Thickness(10, 0, 0, 6);
            buttons.Children.Add(b);
        }

        Content = new ModalShell
        {
            Margin = new Thickness(16),
            Title = Title,
            Footer = buttons,
            ContentScroll = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = body,
        };
        Opened += (_, _) => this.ClampToScreenHeight();
    }

    private void Finish(RevisionBlindChoice choice)
    {
        Choice = choice;
        Close(choice != RevisionBlindChoice.Back);
    }
}
