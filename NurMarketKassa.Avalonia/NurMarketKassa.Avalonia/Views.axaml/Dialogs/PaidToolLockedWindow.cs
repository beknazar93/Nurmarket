using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-11 (решение владельца): окно «подключите» для платных инструментов кассы (склад, оплата долга, X-отчёт, «Сотрудники») на «Старте», «Мини» и «Своё».
/// Название, что делает, цена ТОЛЬКО с сервера (нет цены — «Платно» без суммы). Кнопки: «Подключить» (Маркетплейс → плитка инструмента) и «Закрыть»; 2026-12-12: нет плитки — «Написать в поддержку», кассиру — только «Закрыть» и «Обратитесь к владельцу». Образец — <see cref="ScalesLockedWindow"/>.</summary>
public sealed class PaidToolLockedWindow : Window
{
    /// <summary>Нажато «Подключить».</summary>
    public bool ConnectChosen { get; private set; }

    /// <summary>2026-12-12 (аудит 12.12): нажато «Написать в поддержку» (плитки инструмента в Маркетплейсе нет).</summary>
    public bool SupportChosen { get; private set; }

    /// <summary>2026-12-12: что показывает окно вместо прежнего «Подключить» всегда: «Подключить» / «Написать в поддержку» / «Обратитесь к владельцу» (кассиру).</summary>
    public PaidTools.ConnectAction Action { get; }

    /// <summary>«Подключить» или «Написать в поддержку» (одна кнопка, подпись по <see cref="Action"/>); у кассира кнопки нет — null.</summary>
    public Button? ConnectButton { get; }
    public Button CloseButton { get; }

    public PaidToolLockedWindow(PaidTool tool) : this(tool, PaidToolGate.MayConnect())
    {
    }

    public PaidToolLockedWindow(PaidTool tool, bool mayConnect)
    {
        Action = PaidTools.ActionFor(tool, mayConnect);
        var title = PaidToolGate.LockedTitle(tool);
        Title = title;
        SectionCards.AsModal(this, 540);

        var body = new TextBlock { Text = PaidToolGate.LockedBody(tool), TextWrapping = Avalonia.Media.TextWrapping.Wrap, Name = "PaidToolBodyText" };
        body.Bind(TextBlock.ForegroundProperty, body.GetResourceObservable("BrushText"));
        body.Bind(TextBlock.FontSizeProperty, body.GetResourceObservable("NurFontBody")); // 2026-12-13 (аудит 12.12, п. 11): размер из темы, на сенсоре растёт
        var price = new TextBlock { Text = PaidToolGate.PriceSentence(tool), TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontWeight = Avalonia.Media.FontWeight.SemiBold, Name = "PaidToolPriceText" };
        price.Bind(TextBlock.ForegroundProperty, price.GetResourceObservable("BrushText"));
        price.Bind(TextBlock.FontSizeProperty, price.GetResourceObservable("NurFontBody"));

        CloseButton = SectionCards.Cancel(Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        CloseButton.Name = "PaidToolCloseButton";
        CloseButton.Click += (_, _) => Close(false);

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(body);
        content.Children.Add(price);
        if (Action == PaidTools.ConnectAction.AskOwner)
        {
            // 2026-12-12 (аудит 12.12): подключает модули только владелец или администратор — кассиру одна кнопка «Закрыть».
            var ask = new TextBlock { Text = Tr.T("Обратитесь к владельцу.", "Ээсине кайрылыңыз.", "Ask the owner.", "Sahibe başvurun.", "Egasiga murojaat qiling."), TextWrapping = Avalonia.Media.TextWrapping.Wrap, Name = "PaidToolAskOwnerText" };
            ask.Bind(TextBlock.ForegroundProperty, ask.GetResourceObservable("BrushText"));
            ask.Bind(TextBlock.FontSizeProperty, ask.GetResourceObservable("NurFontBody"));
            content.Children.Add(ask);
            Content = SectionCards.Shell(title, null, content, SectionCards.Buttons(CloseButton));
            return;
        }

        var support = Action == PaidTools.ConnectAction.Support;
        ConnectButton = SectionCards.Primary(support
            ? Tr.T("Написать в поддержку", "Колдоого жазуу", "Contact support", "Destek ile iletişim", "Yordamga yozish")
            : Tr.T("Подключить", "Туташтыруу", "Connect", "Bağla", "Ulash"), isDefault: true);
        ConnectButton.Name = support ? "PaidToolSupportButton" : "PaidToolConnectButton";
        ConnectButton.Click += (_, _) =>
        {
            if (support)
                SupportChosen = true;
            else
                ConnectChosen = true;
            Close(!support);
        };
        Content = SectionCards.Shell(title, null, content, SectionCards.Buttons(CloseButton, ConnectButton));
    }
}
