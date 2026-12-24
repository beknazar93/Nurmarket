using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// 2026-12-19 («Учёт мяса по тушам», ответ Умара 18–19.12): выбор туши, с которой списать товар строки чека. Первый пункт — «Авто (FIFO)» (сервер сам берёт самую старую тушу), ниже —
/// открытые туши этого товара: номер, дата поступления, остаток веса. Нажатие на пункт сразу закрывает окно (<see cref="Picked"/>: null — «Авто»). Пункты по 52 px (сенсорный экран),
/// окно 512 px, список прокручивается — помещается на 1024×600. Полей ввода нет. Деньги не затрагивает: выбор туши цену и сумму строки не меняет.
/// 2026-12-20 (ТЗ владельца, разделы 3–4): пункт — две строки: «вид — название» и «№ партии · дата · первоначальный вес · остаток»; первоначальный вес не показывается, если сервер его не прислал.
/// Вес строки (<c>lineKg</c>) известен — пункты, где остатка меньше, помечены «не хватает»; нажатие на такую тушу не выбирает её сразу, а показывает «На туше №N осталось X кг» с кнопками
/// «Выбрать другую» / «Оставить эту» (остаток строки тогда спишется по FIFO). Если не хватает на всех открытых тушах — вверху мягкое предупреждение, что сервер может отказать. Разбивки строки на несколько туш нет.
/// </summary>
public sealed class CarcassPickDialog : Window
{
    /// <summary>Выбранная туша; null — «Авто (FIFO)» (после закрытия с результатом true).</summary>
    public ServerCarcass? Picked { get; private set; }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly decimal? _lineKg;
    private readonly StackPanel _warnBox = new() { Spacing = 8, IsVisible = false };
    private readonly TextBlock _warnText = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _warnHint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private ServerCarcass? _pending;

    public CarcassPickDialog(string productTitle, IReadOnlyList<ServerCarcass> carcasses, string? currentCarcassId, decimal? lineKg = null, IReadOnlyDictionary<string, decimal>? reservedKg = null)
    {
        _lineKg = lineKg is > 0m ? lineKg : null;
        // 2026-12-21 (аудит): нехватку считаем с учётом всех строк чека, выбравших ту же тушу (вес этой строки + вес других строк против одного остатка туши)
        var effective = CarcassShortage.WithReserved(carcasses, reservedKg);
        Title = T("Туша", "Союш", "Carcass", "Karkas", "Tusha");
        Width = 512;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        var hint = new ThemedText("NurFontCaption")
        {
            // 2026-12-22 (аудит, удобство): вместо «FIFO» — «по очереди прихода»
            Text = T("Списать с выбранной туши; если на ней не хватит — остаток спишется с других туш по очереди прихода.", "Тандалган союштан чыгарылат; жетишпесе — калганы башка союштардан келген кезек боюнча чыгарылат.",
                "Written off from the chosen carcass; if it is not enough, the rest comes from other carcasses in delivery order.", "Seçilen karkastan düşülür; yetmezse kalanı diğer karkaslardan giriş sırasıyla düşülür.", "Tanlangan tushadan chiqariladi; yetmasa — qolgani boshqa tushalardan kirim navbati bo'yicha."),
            TextWrapping = TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));

        var list = new StackPanel { Spacing = 8 };
        list.Children.Add(Row(T("Авто (по очереди прихода)", "Авто (келген кезек боюнча)", "Auto (delivery order)", "Otomatik (giriş sırası)", "Avto (kirim navbati)"), null, string.IsNullOrWhiteSpace(currentCarcassId), null)); // 2026-12-22: без «FIFO»
        for (var i = 0; i < carcasses.Count; i++)
        {
            var c = carcasses[i];
            list.Children.Add(Row(Heading(c), Details(effective[i], _lineKg) + (reservedKg is not null && reservedKg.TryGetValue(c.Id, out var taken) && taken > 0m ? " · " + CarcassShortage.ReservedText(taken) : ""),
                string.Equals(c.Id, currentCarcassId, StringComparison.OrdinalIgnoreCase), c, effective[i]));
        }

        // 2026-12-20: предупреждения о нехватке (до оплаты; остаток из кэша может отставать до 3 минут — окончательно решает сервер)
        var allWarn = _lineKg is { } need && CarcassShortage.Evaluate(need, effective, null) is { AllShort: true } all
            ? new ThemedText("NurFontCaption") { Text = CarcassShortage.AllShortText(need, all.TotalLeftKg), TextWrapping = TextWrapping.Wrap, Name = "AllShortWarning" }
            : null;
        allWarn?.Bind(TextBlock.ForegroundProperty, allWarn.GetResourceObservable("BrushWarning"));
        _warnText.Name = "PickedShortWarning";
        _warnText.Bind(TextBlock.ForegroundProperty, _warnText.GetResourceObservable("BrushWarning"));
        _warnHint.Bind(TextBlock.ForegroundProperty, _warnHint.GetResourceObservable("BrushTextSoft"));
        var another = new Button { Content = CarcassShortage.AnotherLabel(), MinHeight = 44, Name = "PickAnotherButton" };
        another.Classes.Add("modal-primary");
        another.Click += (_, _) =>
        {
            _pending = null;
            _warnBox.IsVisible = false;
        };
        var keep = new Button { Content = CarcassShortage.KeepLabel(), MinHeight = 44, Name = "KeepShortButton" };
        keep.Classes.Add("modal-cancel");
        keep.Click += (_, _) =>
        {
            Picked = _pending;
            Close(true);
        };
        _warnBox.Children.Add(_warnText);
        _warnBox.Children.Add(_warnHint);
        _warnBox.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, Children = { another, keep } });
        another.Margin = new Thickness(0, 0, 10, 8);
        keep.Margin = new Thickness(0, 0, 10, 8);

        var cancel = new Button { Content = T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), IsCancel = true, MinHeight = 44 };
        cancel.Classes.Add("modal-cancel");
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel } };

        // 2026-12-21 (аудит, 1024×600): подсказка и предупреждения закреплены сверху, список туш занимает остаток высоты и прокручивается сам (раньше фиксированные 320 px + предупреждения выталкивали «Отмена» за экран)
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") }; // (в Avalonia 11.2 у Grid нет RowSpacing — отступы полями)
        hint.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(hint);
        var allRow = allWarn ?? (Control)new Panel { IsVisible = false };
        allRow.Margin = new Thickness(0, 0, 0, 8);
        _warnBox.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(allRow, 1);
        body.Children.Add(allRow);
        Grid.SetRow(_warnBox, 2);
        body.Children.Add(_warnBox);
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = list };
        Grid.SetRow(scroll, 3);
        body.Children.Add(scroll);
        Content = new ModalShell
        {
            Margin = new Thickness(16), Title = Title, Subtitle = productTitle, Footer = buttons, ContentScroll = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = body,
        };
    }

    /// <summary>«Бык — Алмаз» (вид и название из label/title); сервер не прислал — «№ 12».</summary>
    public static string Heading(ServerCarcass c) =>
        !string.IsNullOrWhiteSpace(c.Label) ? c.Label!.Trim() : T($"№ {c.Number}", $"№ {c.Number}", $"No. {c.Number}", $"No. {c.Number}", $"№ {c.Number}");

    /// <summary>«№ 12 · 15.12.2026 · начальный вес 210 кг · остаток 84,5 кг» (+ «не хватает», если остатка меньше веса строки). Нет данных — части нет.</summary>
    public static string Details(ServerCarcass c, decimal? lineKg = null)
    {
        var kg = T("кг", "кг", "kg", "kg", "kg");
        var parts = new List<string> { T($"№ {c.Number}", $"№ {c.Number}", $"No. {c.Number}", $"No. {c.Number}", $"№ {c.Number}") };
        if (c.Date is { } date)
            parts.Add(date.ToString("dd.MM.yyyy"));
        if (c.InitialKg is { } initial)
            parts.Add(T("начальный вес", "баштапкы салмагы", "initial weight", "ilk ağırlık", "boshlang'ich vazn") + " " + MoneyText.Weight(initial, "0.###") + " " + kg);
        if (c.RemainingKg is { } left)
            parts.Add(T("остаток", "калдык", "left", "kalan", "qoldiq") + " " + MoneyText.Weight(left, "0.###") + " " + kg);
        if (lineKg is { } need && c.RemainingKg is { } rest && rest < need)
            parts.Add(T("не хватает", "жетишпейт", "not enough", "yetmiyor", "yetmaydi"));
        return string.Join(" · ", parts);
    }

    /// <summary>«№ 12 · 15.12.2026 · остаток 84,5 кг» (одной строкой; вид и название — отдельно, <see cref="Heading"/>).</summary>
    public static string Describe(ServerCarcass c)
    {
        var parts = new List<string> { T($"№ {c.Number}", $"№ {c.Number}", $"No. {c.Number}", $"No. {c.Number}", $"№ {c.Number}") };
        if (c.Date is { } date)
            parts.Add(date.ToString("dd.MM.yyyy"));
        if (c.RemainingKg is { } kg)
            parts.Add(T("остаток", "калдык", "left", "kalan", "qoldiq") + " " + MoneyText.Weight(kg, "0.###") + " " + T("кг", "кг", "kg", "kg", "kg"));
        return string.Join(" · ", parts);
    }

    private Button Row(string text, string? details, bool current, ServerCarcass? carcass, ServerCarcass? effective = null)
    {
        var body = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(new ThemedText("NurFontSubtitle") { Text = (current ? "✓ " : "") + text, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(details))
            body.Children.Add(new ThemedText("NurFontCaption") { Text = details, TextWrapping = TextWrapping.Wrap });
        var button = new Button
        {
            MinHeight = 52, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center,
            FontWeight = current ? FontWeight.Bold : FontWeight.SemiBold, // 2026-12-19: размер — токен темы у текста (храповик FontSize)
            Padding = new Thickness(12, 6),
            Content = body,
        };
        button.Classes.Add(current ? "modal-primary" : "modal-cancel");
        button.Click += (_, _) =>
        {
            // 2026-12-20: туши не хватает под вес строки — сначала предупреждение, а не молчаливый выбор
            if (carcass is not null && _lineKg is { } need && CarcassShortage.Evaluate(need, [effective ?? carcass], effective ?? carcass) is { PickedShort: true, PickedLeftKg: { } left })
            {
                _pending = carcass;
                _warnText.Text = CarcassShortage.PickedShortText(carcass.Number, left);
                _warnHint.Text = CarcassShortage.PickedShortHint();
                _warnBox.IsVisible = true;
                return;
            }
            Picked = carcass;
            Close(true);
        };
        return button;
    }
}
