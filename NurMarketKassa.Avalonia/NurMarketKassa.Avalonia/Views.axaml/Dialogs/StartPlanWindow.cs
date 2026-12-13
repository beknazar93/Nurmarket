using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-13 (аудит 12.12, «Старт» глазами клиента: удобство 7,4, функционал 7,0): экран «Ваш тариф «Старт»: что входит и что можно подключить».
/// Три блока — «Входит бесплатно» (база таблицы тарифа + правила кода: одни весы, сотрудники до 3), «Подключается в Маркетплейсе» (платные строки той же таблицы, цена в месяц ТОЛЬКО с сервера,
/// у каждой кнопка «Подключить» → плитка; плитки нет — «Написать в поддержку»), «Стандарт» (цена из каталога тарифов сервера и «Перейти на «Стандарт»»). Данные — <see cref="StartPlanOverview"/>.
/// Кассир (не владелец и не администратор) видит те же списки, но без кнопок: «Обратитесь к владельцу». Окно только выбирает действие (<see cref="Choice"/>), выполняет его <see cref="ShowAndActAsync"/> после закрытия.</summary>
public sealed class StartPlanWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public enum Kind { None, Connect, Support, Standard }

    /// <summary>Выбор человека: что нажали и (для «Подключить») какую плитку открыть.</summary>
    public sealed record Choice(Kind Kind, string? TileId = null, string? Feature = null, PaidTool? Tool = null);

    /// <summary>Что нажато; пока окно просто закрыто — <see cref="Kind.None"/>.</summary>
    public Choice Chosen { get; private set; } = new(Kind.None);

    /// <summary>Вправе ли вошедший подключать модули и менять тариф (владелец или администратор).</summary>
    public bool MayConnect { get; }

    public Button CloseButton { get; }

    /// <summary>Кнопки «Подключить» / «Написать в поддержку» по порядку строк (для проверок).</summary>
    public IReadOnlyList<Button> OfferButtons => _offerButtons;

    /// <summary>«Перейти на «Стандарт»» — null у кассира.</summary>
    public Button? StandardButton { get; }

    private readonly List<Button> _offerButtons = new();
    private readonly ScrollViewer _scroll;

    /// <summary>Высота списка по умолчанию, px (экран 1024×600 и тесты).</summary>
    public const double DefaultListHeight = 360;

    /// <summary>2026-12-13 (аудит 13.12, С-10): высота списка — доля высоты рабочей области экрана (55 %), не меньше 300 и не больше 620 px; подвал и заголовок остаются на месте.</summary>
    public void FitHeight(double workAreaHeight)
    {
        if (workAreaHeight > 0)
            _scroll.MaxHeight = Math.Clamp(workAreaHeight * 0.55, 300, 620); // 2026-12-13: без Math.Round — проверка «денег в окнах» (это размер, не деньги)
    }

    /// <summary>Тесты подменяют (без реальных окон): «Написать в поддержку» (название, готовый текст) и «Перейти на «Стандарт»».</summary>
    public static Action<Window?, string, string> SupportAction = (owner, name, text) => _ = SupportRequestWindow.ShowAsync(owner, name, text);
    public static Action<Window?> StandardAction = owner => SubscriptionWindow.ShowOrActivate(owner);

    public StartPlanWindow() : this(PaidToolGate.MayConnect())
    {
    }

    public StartPlanWindow(bool mayConnect)
    {
        MayConnect = mayConnect;
        Title = T("Ваш тариф «Старт»", "Сиздин «Старт» тарифиңиз", "Your “Start” plan", "«Start» tarifeniz", "Sizning «Start» tarifingiz");
        SectionCards.AsModal(this, 640);

        var content = new StackPanel { Spacing = 14 };
        content.Children.Add(Section("StartPlanIncludedTitle", T("Входит бесплатно", "Акысыз кирет", "Included free", "Ücretsiz dahil", "Bepul kiradi")));
        var included = new StackPanel { Spacing = 3, Name = "StartPlanIncluded" };
        foreach (var line in StartPlanOverview.Included())
            included.Children.Add(Line("✓ ", line, "BrushSuccess"));
        // 2026-12-13 (аудит 13.12, С-6): то, что таблица числит платным, но сервер не продаёт и работает без оплаты, — здесь с пометкой «пока бесплатно», а не «Платно — цена уточняется»
        foreach (var line in StartPlanOverview.FreeForNow())
            included.Children.Add(Line("✓ ", line + " — " + T("пока бесплатно", "азырынча акысыз", "free for now", "şimdilik ücretsiz", "hozircha bepul"), "BrushSuccess"));
        content.Children.Add(included);

        content.Children.Add(Section("StartPlanOffersTitle", T("Подключается в Маркетплейсе", "Маркетплейстен туташтырылат", "Connect in the Marketplace", "Marketplace'ten bağlanır", "Marketpleysda ulanadi")));
        var offerHint = Soft(MayConnect
            ? T("Цена в месяц добавляется к абонплате. Её называет сервер NurCRM.", "Айлык баа абонплатага кошулат. Аны NurCRM сервери айтат.", "The monthly price is added to the subscription fee. It comes from the NurCRM server.",
                "Aylık fiyat abonelik ücretine eklenir. Fiyatı NurCRM sunucusu bildirir.", "Oylik narx abonent to'loviga qo'shiladi. Uni NurCRM serveri aytadi.")
            : T("Подключает владелец или администратор — обратитесь к владельцу.", "Туташтырууну ээси же администратор жасайт — ээсине кайрылыңыз.", "The owner or an administrator connects features — ask the owner.",
                "Bağlamayı sahip veya yönetici yapar — sahibe başvurun.", "Ulashni egasi yoki administrator qiladi — egasiga murojaat qiling."), "StartPlanOffersHint");
        content.Children.Add(offerHint);
        var offers = new StackPanel { Spacing = 8, Name = "StartPlanOffers" };
        var index = 0;
        foreach (var offer in StartPlanOverview.Offers())
            offers.Children.Add(OfferRow(offer, index++));
        content.Children.Add(offers);

        var standardOnly = StartPlanOverview.StandardOnly();
        if (standardOnly.Count > 0)
        {
            content.Children.Add(Section("StartPlanStandardOnlyTitle", T("Есть только в «Стандарте»", "«Стандартта» гана бар", "Only in “Standard”", "Yalnızca «Standart»ta", "Faqat «Standart»da bor")));
            var only = new StackPanel { Spacing = 3, Name = "StartPlanStandardOnly" };
            foreach (var line in standardOnly)
                only.Children.Add(Line("• ", line, "BrushTextSoft"));
            content.Children.Add(only);
        }

        content.Children.Add(Section("StartPlanStandardTitle", T("Всё сразу — «Стандарт»", "Баары бир убакта — «Стандарт»", "Everything at once — “Standard”", "Hepsi birden — «Standart»", "Hammasi birdan — «Standart»")));
        var standard = Body(T($"В «Стандарте» все функции входят в тариф, сотрудников больше. Цена: {StartPlanOverview.StandardPriceLabel()}.",
            $"«Стандартта» бардык функциялар тарифке кирет, кызматкерлер көбүрөөк. Баасы: {StartPlanOverview.StandardPriceLabel()}.",
            $"In “Standard” every feature is part of the plan and there are more staff. Price: {StartPlanOverview.StandardPriceLabel()}.",
            $"«Standart»ta tüm özellikler tarifeye dahildir, personel sayısı daha fazladır. Fiyat: {StartPlanOverview.StandardPriceLabel()}.",
            $"«Standart»da barcha funksiyalar tarifga kiradi, xodimlar ko'proq. Narx: {StartPlanOverview.StandardPriceLabel()}."), "StartPlanStandardText");
        content.Children.Add(standard);

        CloseButton = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        CloseButton.Name = "StartPlanCloseButton";
        CloseButton.Click += (_, _) => Close(false);

        Control footer;
        if (MayConnect)
        {
            StandardButton = SectionCards.Primary(T("Перейти на «Стандарт»", "«Стандартка» өтүү", "Switch to “Standard”", "«Standart»a geç", "«Standart»ga o'tish"));
            StandardButton.Name = "StartPlanStandardButton";
            StandardButton.Click += (_, _) =>
            {
                Chosen = new Choice(Kind.Standard);
                Close(true);
            };
            footer = SectionCards.Buttons(CloseButton, StandardButton);
        }
        else
        {
            content.Children.Add(Body(T("Обратитесь к владельцу.", "Ээсине кайрылыңыз.", "Ask the owner.", "Sahibe başvurun.", "Egasiga murojaat qiling."), "StartPlanAskOwnerText"));
            footer = SectionCards.Buttons(CloseButton);
        }

        // Список длинный: на 1024×600 окно не должно вылезать за экран — прокрутка внутри, кнопки подвала остаются на месте.
        // 2026-12-13 (аудит 13.12, С-10): 360 px — высота по умолчанию; на экране побольше окно берёт долю высоты рабочей области (FitHeight, вызывает ShowAndActAsync).
        var scroll = _scroll = new ScrollViewer { Content = content, MaxHeight = DefaultListHeight, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Name = "StartPlanScroll" };
        Content = SectionCards.Shell(T("Ваш тариф «Старт»: что входит и что можно подключить", "Сиздин «Старт» тарифиңиз: эмне кирет жана эмнени туташтырса болот",
            "Your “Start” plan: what is included and what you can connect", "«Start» tarifeniz: neler dahil ve neler bağlanabilir", "Sizning «Start» tarifingiz: nima kiradi va nimani ulash mumkin"),
            T("Бесплатна база. Остальное — платные модули Маркетплейса, цена с сервера.", "База акысыз. Калганы — Маркетплейстин акылуу модулдары, баасы серверден.", "The base is free. The rest are paid Marketplace modules, priced by the server.",
                "Temel ücretsizdir. Gerisi Marketplace'in ücretli modülleridir, fiyat sunucudan gelir.", "Baza bepul. Qolgani — Marketpleysning pullik modullari, narx serverdan."),
            scroll, footer);
    }

    private Control OfferRow(StartPlanOverview.Offer offer, int index)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Name = "StartPlanOffer" + index };
        var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Body(offer.Feature, null));
        texts.Children.Add(Soft(offer.Connected ? T("Подключено", "Туташтырылган", "Connected", "Bağlı", "Ulangan") : offer.Price, null));
        grid.Children.Add(texts);
        if (offer.Connected || !MayConnect)
            return grid;
        var support = offer.TileId is null; // плитки нет (сервер модуль не прислал) — подключает NurCRM через поддержку
        var button = SectionCards.Secondary(support
            ? T("Написать в поддержку", "Колдоого жазуу", "Contact support", "Destek ile iletişim", "Yordamga yozish")
            : T("Подключить", "Туташтыруу", "Connect", "Bağla", "Ulash"));
        button.Name = "StartPlanOfferButton" + index;
        button.Margin = new Thickness(12, 0, 0, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Click += (_, _) =>
        {
            Chosen = support ? new Choice(Kind.Support, null, offer.Feature, offer.Tool) : new Choice(Kind.Connect, offer.TileId, offer.Feature, offer.Tool);
            Close(true);
        };
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        _offerButtons.Add(button);
        return grid;
    }

    private static TextBlock Section(string name, string text)
    {
        var block = new TextBlock { Name = name, Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("NurFontSubtitle"));
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("BrushText"));
        return block;
    }

    private static TextBlock Body(string text, string? name)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (name is not null)
            block.Name = name;
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("NurFontBody"));
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("BrushText"));
        return block;
    }

    private static TextBlock Soft(string text, string? name)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (name is not null)
            block.Name = name;
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("NurFontCaption"));
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("BrushTextSoft"));
        return block;
    }

    private static Control Line(string mark, string text, string markBrush)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var m = new TextBlock { Text = mark.Trim() };
        m.Bind(TextBlock.FontSizeProperty, m.GetResourceObservable("NurFontBody"));
        m.Bind(TextBlock.ForegroundProperty, m.GetResourceObservable(markBrush));
        m.Margin = new Thickness(0, 0, 8, 0);
        var t = Body(text, null);
        Grid.SetColumn(t, 1);
        row.Children.Add(m);
        row.Children.Add(t);
        return row;
    }

    /// <summary>Открыть экран и выполнить выбранное после его закрытия: «Подключить» — плитка в Маркетплейсе, «Написать в поддержку» — обращение с готовым текстом, «Перейти на «Стандарт»» — окно «Подписка».
    /// Одна точка входа для Настроек → Аккаунт, полосы тарифа Маркетплейса и конца обучения.</summary>
    public static async Task ShowAndActAsync(Window? owner)
    {
        try
        {
            var window = new StartPlanWindow();
            if (owner?.Screens.ScreenFromWindow(owner) is { } screen)
                window.FitHeight(screen.WorkingArea.Height / Math.Max(screen.Scaling, 1));
            PosLogger.Log("[UI] Экран «Ваш тариф «Старт»»: открыт.", "TARIFF");
            await PosDialogHost.ShowAsync(window, owner).ConfigureAwait(true);
            Act(window.Chosen, owner);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Экран «Ваш тариф «Старт»» не открылся: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Выполнить выбор (отдельно от окна — проверяется тестами без реальных окон).</summary>
    public static void Act(Choice choice, Window? owner)
    {
        switch (choice.Kind)
        {
            case Kind.Connect when choice.TileId is { } tile:
                PaidToolGate.OpenMarketplace(tile);
                break;
            case Kind.Support when choice.Feature is { } name:
                SupportAction(owner, name, choice.Tool is { } tool ? PaidToolGate.SupportText(tool) : PaidToolGate.SupportTextFor(name));
                break;
            case Kind.Standard:
                StandardAction(owner);
                break;
        }
    }
}
