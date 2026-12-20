using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-03 (задача «правка цены на кассе по праву сотрудника»): новая цена товара в этом чеке. Цена на складе не меняется.
/// ShowDialog → true и <see cref="Price"/>; Esc / «Отмена» — ничего не менять. Enter сканера окно не принимает (штрихкод не станет ценой).</summary>
public sealed class LinePriceDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string ActionText => T("Изменить цену товара", "Товардын баасын өзгөртүү", "Change the product price", "Ürün fiyatını değiştir", "Mahsulot narxini o'zgartirish");

    private readonly TextBox _box;
    private readonly Button _ok;
    private readonly TextBlock _error = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly double _current;

    /// <summary>Новая цена (после «Изменить»).</summary>
    public decimal Price { get; private set; }

    /// <summary>Поле цены (для проверки).</summary>
    public TextBox PriceBox => _box;

    /// <param name="was">Цена товара до ручной правки этой строки; null — строку ещё не меняли.</param>
    public LinePriceDialog(string title, double currentPrice, double? was)
    {
        _current = currentPrice;
        Title = ActionText;
        Width = 512;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        var name = Text(title, 15, "BrushText", FontWeight.SemiBold);
        var now = Text(T($"Сейчас в чеке: {MoneyText.Som(currentPrice)}", $"Азыр чекте: {MoneyText.Som(currentPrice)}", $"Now on the receipt: {MoneyText.Som(currentPrice)}",
            $"Fişte şimdi: {MoneyText.Som(currentPrice)}", $"Hozir chekda: {MoneyText.Som(currentPrice)}")
            + (was is { } w ? " · " + ReceiptSnapshotCartEditor.ManualPriceNote(w) : ""), 13, "BrushTextSoft");
        _box = new TextBox
        {
            Name = "LinePriceBox", Text = (was ?? currentPrice).ToString("0.##", System.Globalization.CultureInfo.CurrentCulture), FontSize = 22, FontWeight = FontWeight.Bold,
            Height = 52, MaxLength = 12, VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (was is null)
            _box.Text = currentPrice.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        _box.Classes.Add(NumericFocus.FieldClass);
        Avalonia.Automation.AutomationProperties.SetName(_box, T("Новая цена", "Жаңы баа", "New price", "Yeni fiyat", "Yangi narx"));
        _box.TextChanged += (_, _) => Validate();
        var hint = Text(T("Цена меняется только в этом чеке, на складе остаётся прежней. Кто, когда и на сколько изменил — записывается в журнал.",
            "Баа ушул чекте гана өзгөрөт, кампада мурдагыдай калат. Ким, качан жана канчага өзгөрткөнү журналга жазылат.",
            "The price changes on this receipt only; the stock price stays. Who changed it, when and by how much is logged.",
            "Fiyat yalnızca bu fişte değişir, depodaki fiyat aynı kalır. Kimin, ne zaman, ne kadar değiştirdiği günlüğe yazılır.",
            "Narx faqat shu chekda o'zgaradi, ombordagi narx o'zgarmaydi. Kim, qachon va qancha o'zgartirgani jurnalga yoziladi."), 12.5, "BrushTextSoft");
        _error.Bind(TextBlock.ForegroundProperty, _error.GetResourceObservable("BrushDanger"));

        var cancel = new Button { Name = "LinePriceCancel", Content = T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), IsCancel = true };
        cancel.Classes.Add("modal-cancel");
        cancel.Click += (_, _) => Close(false);
        _ok = new Button { Name = "LinePriceApply", Content = T("Изменить", "Өзгөртүү", "Change", "Değiştir", "O'zgartirish"), IsDefault = true };
        _ok.Classes.Add("modal-primary");
        _ok.Click += (_, _) =>
        {
            if (Value is not { } v)
                return;
            Price = v;
            Close(true);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, _ok } };

        Content = new ModalShell
        {
            Margin = new Avalonia.Thickness(16), Title = ActionText, Footer = buttons, InitialFocus = _box,
            Content = new StackPanel { Spacing = 8, Children = { name, now, _box, _error, hint } },
        };
        ScannerEnterGuard.Attach(this);
        Opened += (_, _) =>
        {
            _box.Focus();
            _box.SelectAll();
        };
        Validate();
    }

    private TextBlock Text(string text, double size, string brush, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(brush));
        return t;
    }

    private decimal? Value =>
        CheckoutValidation.TryParseAmount(_box.Text ?? "", out var v, 2) == CheckoutValidation.AmountParse.Ok && v > 0 && !ServerPriceLimits.LineUnitPriceExceeds(v) ? (decimal)v : null;

    private void Validate()
    {
        var ok = Value is { } v && Math.Abs((double)v - _current) >= 0.005;
        _ok.IsEnabled = ok;
        var bad = Value is null;
        _error.Text = bad ? T("Введите цену больше нуля (до 2 знаков после запятой).", "Нөлдөн чоң баа киргизиңиз (үтүрдөн кийин 2 белгиге чейин).", "Enter a price above zero (up to 2 decimals).",
            "Sıfırdan büyük bir fiyat girin (virgülden sonra en çok 2 hane).", "Noldan katta narx kiriting (verguldan keyin 2 xonagacha).") : "";
        _error.IsVisible = bad;
    }
}
