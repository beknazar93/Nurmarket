using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 4): подтверждение отмены проведённого акта (списания или ревизии). Показывает, что будет отменено, и просит причину —
/// без причины кнопка «Отменить акт» не закрывает окно. Само окно ничего не проводит: причина возвращается в <see cref="Reason"/>, проведение — <see cref="StockActReversal"/>.</summary>
public sealed class StockActCancelDialog : Window
{
    private const int ShownLines = 6;
    private readonly TextBox _reason;
    private readonly TextBlock _error;

    public string Reason { get; private set; } = "";

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static TextBlock Text(string text, double size, bool soft = false, bool bold = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        if (bold)
            t.FontWeight = FontWeight.SemiBold;
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(soft ? "BrushTextSoft" : "BrushText"));
        return t;
    }

    private static string Signed(double delta) => (delta > 0 ? "+" : "−") + ProductActions.Qty(Math.Abs(delta));

    public StockActCancelDialog(IReadOnlyList<InventoryAct> acts)
    {
        Title = T("Отменить акт", "Актыны жокко чыгаруу", "Cancel document", "Belgeyi iptal et", "Hujjatni bekor qilish");
        Width = 560;
        MinWidth = 360;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        var body = new StackPanel { Spacing = 8 };
        foreach (var act in acts.Take(3))
        {
            var when = act.CreatedUtc == DateTime.MinValue ? "" : act.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
            var who = string.IsNullOrWhiteSpace(act.CreatedByName) ? "" : " · " + StaffNames.Show(act.CreatedByName);
            body.Children.Add(Text(T($"Акт от {when}{who}", $"{when}{who} актысы", $"Document of {when}{who}", $"{when}{who} tarihli belge", $"{when}{who} hujjati"), 15, bold: true));
            if (!string.IsNullOrWhiteSpace(act.Note))
                body.Children.Add(Text(act.Note, 12.5, soft: true));
        }
        if (acts.Count > 3)
            body.Children.Add(Text(T($"… и ещё актов: {acts.Count - 3}", $"… дагы актылар: {acts.Count - 3}", $"… and {acts.Count - 3} more documents", $"… ve {acts.Count - 3} belge daha", $"… yana hujjatlar: {acts.Count - 3}"), 12.5, soft: true));

        var lines = acts.SelectMany(StockActReversal.ReversibleLines).ToList();
        body.Children.Add(Text(T($"Товаров в акте: {lines.Count}.", $"Актыдагы товарлар: {lines.Count}.", $"Products in the document: {lines.Count}.", $"Belgedeki ürün: {lines.Count}.", $"Hujjatdagi mahsulotlar: {lines.Count}."), 13));
        foreach (var (_, name, delta) in lines.Take(ShownLines))
            body.Children.Add(Text($"•  {name}: " + T($"акт изменил на {Signed(delta)}, вернётся {Signed(-delta)}", $"акт {Signed(delta)} өзгөрткөн, {Signed(-delta)} кайтарылат",
                $"changed by {Signed(delta)}, will return {Signed(-delta)}", $"{Signed(delta)} değiştirmişti, {Signed(-delta)} geri verilecek", $"{Signed(delta)} ga o'zgartirgan, {Signed(-delta)} qaytariladi"), 12.5, soft: true));
        if (lines.Count > ShownLines)
            body.Children.Add(Text(T($"… и ещё {lines.Count - ShownLines}", $"… дагы {lines.Count - ShownLines}", $"… and {lines.Count - ShownLines} more", $"… ve {lines.Count - ShownLines} tane daha", $"… yana {lines.Count - ShownLines} ta"), 12.5, soft: true));

        // 2026-12-07: отменяет сам сервер (void) — обратный акт больше не создаётся; срок сервера — 7 суток.
        body.Children.Add(Text(T("Сервер вернёт остатки на разницу акта, продажи после акта не затрагиваются. Исходный акт не удаляется — он помечается отменённым. Повторно отменить нельзя. Отменить можно не позже 7 суток после проведения.",
            "Сервер калдыктарды актынын айырмасына кайтарат, актыдан кийинки сатуулар өзгөрбөйт. Баштапкы акт өчүрүлбөйт — жокко чыгарылды деп белгиленет. Кайра жокко чыгарууга болбойт. Өткөрүлгөндөн кийин 7 суткадан кечиктирбей жокко чыгарууга болот.",
            "The server returns the stock by the document's difference; later sales are not affected. The original document is not deleted — it is marked as cancelled. It cannot be cancelled again. Cancellation is possible within 7 days of posting.",
            "Sunucu stoğu belgenin farkı kadar geri verir; belgeden sonraki satışlar etkilenmez. Asıl belge silinmez — iptal edildi olarak işaretlenir. Tekrar iptal edilemez. İşlemeden sonraki 7 gün içinde iptal edilebilir.",
            "Server qoldiqni hujjat farqi miqdorida qaytaradi, hujjatdan keyingi sotuvlarga tegilmaydi. Asl hujjat o'chirilmaydi — bekor qilingan deb belgilanadi. Qayta bekor qilib bo'lmaydi. O'tkazilgandan keyin 7 sutka ichida bekor qilish mumkin."), 12.5, soft: true));

        body.Children.Add(Text(T("Причина отмены (обязательно)", "Жокко чыгаруу себеби (милдеттүү)", "Reason for cancelling (required)", "İptal nedeni (zorunlu)", "Bekor qilish sababi (majburiy)"), 13, bold: true));
        _reason = new TextBox
        {
            Name = "CancelReasonBox",
            MaxLength = StockActReversal.MaxReason,
            MinHeight = 44,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Watermark = T("Например: ошибся в количестве", "Мисалы: санын туура эмес жазгам", "For example: wrong quantity entered", "Örneğin: miktarı yanlış girdim", "Masalan: miqdorni xato kiritgan edim"),
        };
        Avalonia.Automation.AutomationProperties.SetName(_reason, T("Причина отмены", "Жокко чыгаруу себеби", "Reason for cancelling", "İptal nedeni", "Bekor qilish sababi"));
        body.Children.Add(_reason);
        _error = Text(T("Укажите причину отмены.", "Жокко чыгаруу себебин жазыңыз.", "Enter the reason for cancelling.", "İptal nedenini yazın.", "Bekor qilish sababini kiriting."), 12.5);
        _error.Name = "CancelReasonError";
        _error.IsVisible = false;
        _error.Bind(TextBlock.ForegroundProperty, _error.GetResourceObservable("BrushDanger"));
        body.Children.Add(_error);

        var cancel = new Button { Content = T("Не отменять", "Жокко чыгарбоо", "Keep it", "İptal etme", "Bekor qilmaslik"), IsCancel = true, Name = "CancelActKeep" };
        cancel.Classes.Add("modal-cancel");
        cancel.Click += (_, _) => Close(false);
        var confirm = new Button { Content = T("Отменить акт", "Актыны жокко чыгаруу", "Cancel document", "Belgeyi iptal et", "Hujjatni bekor qilish"), Name = "CancelActConfirm" };
        confirm.Classes.Add("modal-primary");
        confirm.Click += (_, _) => Confirm();
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in new Button[] { cancel, confirm })
        {
            b.Margin = new Thickness(10, 0, 0, 6);
            buttons.Children.Add(b);
        }

        Content = new ModalShell
        {
            Margin = new Thickness(16),
            Title = Title,
            Footer = buttons,
            ContentScroll = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = body,
        };
        Opened += (_, _) =>
        {
            this.ClampToScreenHeight();
            _reason.Focus();
        };
    }

    /// <summary>Нажали «Отменить акт»: без причины окно остаётся открытым и показывает подсказку.</summary>
    public void Confirm()
    {
        var text = WriteOffAct.CleanComment(_reason.Text);
        if (text.Length == 0)
        {
            _error.IsVisible = true;
            _reason.Focus();
            return;
        }
        Reason = text;
        Close(true);
    }
}
