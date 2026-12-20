using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-11-30 (задача I, решение владельца): «Весы — отдельное дополнение для тарифа «X»» — окно, которое видит владелец на «Старте», «Мини» и «Своё», пока дополнение не подключено
/// (и льготы нет), при входе в окно «Весы» и нажатии «Отправить товары…». Кнопки: «Подключить» (Маркетплейс → плитка «Весы»), «Ввести ключ» (серийный номер, как у других платных функций —
/// PaidFeatureGate), «Закрыть». Цена — ТОЛЬКО с сервера (каталог тарифов): нет цены — суммы в окне нет. Взвешивание на кассе и «Штрих-код: вес / сумма» бесплатны — сказано в тексте.</summary>
public sealed class ScalesLockedWindow : Window
{
    private readonly TextBlock _price;

    /// <summary>Выбор человека; пока окно не закрыто — Closed.</summary>
    public ScalesGateResult Result { get; private set; } = ScalesGateResult.Closed;

    public Button ConnectButton { get; }
    public Button KeyButton { get; }
    public Button CloseButton { get; }

    public ScalesLockedWindow()
    {
        var title = ScalesGate.LockedTitle();
        Title = title;
        SectionCards.AsModal(this, 540);

        var body = new ThemedText("NurFontBody") { Text = ScalesGate.LockedBody(), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        body.Bind(TextBlock.ForegroundProperty, body.GetResourceObservable("BrushText"));
        _price = new ThemedText("NurFontBody") { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontWeight = Avalonia.Media.FontWeight.SemiBold, Name = "ScalesPriceText" };
        _price.Bind(TextBlock.ForegroundProperty, _price.GetResourceObservable("BrushText"));
        RefreshPrice();
        // Цена с сервера могла ещё не загрузиться (каталог тарифов — публичный запрос, кэш 10 минут): подгружаем и обновляем строку в открытом окне.
        if (!_price.IsVisible)
            ScalesGate.WarmCatalog(RefreshPrice);

        CloseButton = SectionCards.Cancel(Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        CloseButton.Name = "ScalesCloseButton";
        KeyButton = SectionCards.Secondary(Tr.T("Ввести ключ", "Ачкыч киргизүү", "Enter a key", "Anahtar gir", "Kalit kiritish"));
        KeyButton.Name = "ScalesKeyButton";
        ConnectButton = SectionCards.Primary(Tr.T("Подключить", "Туташтыруу", "Connect", "Bağla", "Ulash"), isDefault: true);
        ConnectButton.Name = "ScalesConnectButton";

        CloseButton.Click += (_, _) => Close(false);
        KeyButton.Click += (_, _) =>
        {
            // Тот же ввод серийного номера, что у других платных функций; верный ключ открывает весы и закрывает это окно.
            if (PaidFeatureGate.EnsureUnlocked(PaidFeature.Scales, this))
            {
                Result = ScalesGateResult.Open;
                Close(true);
            }
        };
        ConnectButton.Click += (_, _) =>
        {
            Result = ScalesGateResult.Connect;
            Close(true);
        };

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(body);
        content.Children.Add(_price);
        Content = SectionCards.Shell(title, null, content, SectionCards.Buttons(CloseButton, KeyButton, ConnectButton));
    }

    private void RefreshPrice()
    {
        var sentence = ScalesGate.PriceSentence();
        _price.Text = sentence;
        _price.IsVisible = sentence.Length > 0;
    }
}
