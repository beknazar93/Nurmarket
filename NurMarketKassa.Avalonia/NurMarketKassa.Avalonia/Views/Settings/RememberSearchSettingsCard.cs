using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-03 (просьба владельца): карточка «Поиск на кассе» в «Операциях» — тумблер «Запомнить последний поиск», по умолчанию ВЫКЛ
/// (поведение прежнее). Хранится в UserPreferences.RememberLastSearch на этом компьютере; сам текст — в сохранённом состоянии кассы.</summary>
public sealed class RememberSearchSettingsCard : Border
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>Тумблер (для проверки).</summary>
    public CheckBox Toggle { get; }

    public RememberSearchSettingsCard()
    {
        Classes.Add("SettingsCard");
        Padding = new Thickness(16);
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new ThemedText("NurFontBody") { Text = T("Поиск на кассе", "Кассадагы издөө", "Search at the till", "Kasada arama", "Kassadagi qidiruv"), Classes = { "SettingsCardTitle" } });

        var label = new TextBlock
        {
            Text = T("Запомнить последний поиск", "Акыркы издөөнү эстеп калуу", "Remember the last search", "Son aramayı hatırla", "Oxirgi qidiruvni eslab qolish"),
            FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushText"));
        Toggle = new CheckBox { Name = "RememberLastSearchToggle", Classes = { "ToggleSwitch" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, IsChecked = UserPreferences.Instance.RememberLastSearch };
        Avalonia.Automation.AutomationProperties.SetName(Toggle, label.Text);
        Grid.SetColumn(Toggle, 1);
        stack.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { label, Toggle } });

        var hint = new TextBlock
        {
            Text = T("Включено: набранный в поиске текст не стирается сам после добавления товара и оплаты и остаётся после перезапуска. Он выделен целиком — новый набор заменяет его, скан в поиск не записывается. Стереть: Esc или крестик. Выключено: как раньше.",
                "Күйгүзүлгөн: издөөгө жазылган текст товар кошулгандан жана төлөмдөн кийин өзү өчпөйт, кайра ишке киргизгенде да калат. Ал толугу менен белгиленет — жаңы жазуу аны алмаштырат, скан издөөгө жазылбайт. Өчүрүү: Esc же айкаш белги. Өчүк: мурдагыдай.",
                "On: the text typed in search is not cleared by itself after adding a product or after payment and survives a restart. It is fully selected, so new typing replaces it; a scan is not saved into the search. Clear it with Esc or the cross. Off: as before.",
                "Açık: aramaya yazılan metin ürün eklendikten ve ödemeden sonra kendiliğinden silinmez, yeniden başlatınca da kalır. Tamamı seçilir — yeni yazı onun yerine geçer, barkod okutma aramaya kaydedilmez. Silmek için Esc veya çarpı. Kapalı: eskisi gibi.",
                "Yoqilgan: qidiruvga yozilgan matn tovar qo'shilgach va to'lovdan keyin o'zi o'chmaydi, qayta ishga tushirilganda ham qoladi. U to'liq belgilanadi — yangi yozuv uning o'rnini egallaydi, skan qidiruvga yozilmaydi. O'chirish: Esc yoki xoch belgisi. O'chiq: avvalgidek."),
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(hint);
        Child = stack;

        // Выбор сохраняется сразу, как переключили.
        Toggle.IsCheckedChanged += (_, _) =>
        {
            UserPreferences.Instance.RememberLastSearch = Toggle.IsChecked == true;
            try { UserPreferences.Instance.SaveToDisk(); }
            catch (Exception ex) { PosLogger.Log($"Настройка «Запомнить последний поиск» не сохранена: {ex.Message}", "WARNING"); }
        };
    }
}
