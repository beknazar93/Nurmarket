using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-04 (отзывы клиентов): карточка «Простая касса» в «Экране» — тумблер (по умолчанию ВЫКЛ, обычная касса не меняется)
/// и «Настроить кнопки». Переключается сразу, выбранный вид кассы не стирается и вернётся после выключения.</summary>
public sealed class SimpleKassaSettingsCard : Border
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>Тумблер (для проверки).</summary>
    public CheckBox Toggle { get; }

    public SimpleKassaSettingsCard()
    {
        Classes.Add("SettingsCard");
        Classes.Add(NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow.ImmediateSettingClass); // применяется сразу, без «Сохранить»
        Padding = new Thickness(16);
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new ThemedText("NurFontBody") { Text = SimpleKassaActions.ModeTitle, Classes = { "SettingsCardTitle" } });

        var label = new TextBlock
        {
            Text = T("Облегчённый вид с крупными кнопками", "Чоң баскычтуу жеңилдетилген көрүнүш", "A lighter view with large buttons",
                "Büyük düğmeli sade görünüm", "Katta tugmali yengil ko'rinish"),
            FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushText"));
        Toggle = new CheckBox { Name = "SimpleKassaToggle", Classes = { "ToggleSwitch" }, VerticalAlignment = VerticalAlignment.Center, IsChecked = UserPreferences.Instance.SimpleKassa?.Enabled == true };
        Avalonia.Automation.AutomationProperties.SetName(Toggle, SimpleKassaActions.ModeTitle);
        Grid.SetColumn(Toggle, 1);
        stack.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { label, Toggle } });

        var hint = new TextBlock
        {
            Text = T("Чек таблицей и крупные кнопки: быстрые товары, количество, +, −, изменить товар, отложка, удалить, оплата. Остальное — в «Доп. функциях». Набор, порядок, клавиши (F1–F12) и «Мою панель» можно настроить. Вернуться: кнопка «Обычная касса» вверху.",
                "Чек таблица түрүндө жана чоң баскычтар: ыкчам товарлар, саны, +, −, товарды өзгөртүү, кийинкиге, өчүрүү, төлөө. Калганы — «Кошумча функцияларда». Топтомду, тартипти, клавишаларды (F1–F12) жана «Менин панелимди» ыңгайласа болот. Кайтуу: жогорудагы «Кадимки касса» баскычы.",
                "The receipt as a table and large buttons: quick products, quantity, +, −, change item, hold, delete, pay. Everything else is under “More”. The set, order, keys (F1–F12) and “My panel” can be customised. To go back: the “Standard register” button at the top.",
                "Fiş tablo halinde ve büyük düğmeler: hızlı ürünler, miktar, +, −, ürünü değiştir, beklet, sil, ödeme. Gerisi «Ek işlevler»de. Düğmeler, sıra, tuşlar (F1–F12) ve «Panelim» ayarlanabilir. Geri dönmek için üstteki «Normal kasa» düğmesi.",
                "Chek jadval ko'rinishida va katta tugmalar: tezkor mahsulotlar, miqdor, +, −, mahsulotni o'zgartirish, kechiktirish, o'chirish, to'lov. Qolgani «Qo'shimcha»da. To'plam, tartib, klavishalar (F1–F12) va «Mening panelim» sozlanadi. Qaytish: yuqoridagi «Odatiy kassa» tugmasi."),
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(hint);

        var setup = new Button { Name = "SimpleKassaSetupButton", Content = SimpleKassaActions.SetupTitle, MinHeight = 44, Padding = new Thickness(16, 0), VerticalContentAlignment = VerticalAlignment.Center };
        setup.Classes.Add("modal-secondary");
        Avalonia.Automation.AutomationProperties.SetName(setup, SimpleKassaActions.SetupTitle);
        setup.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                _ = SimpleKassaSetupWindow.OpenAsync(owner);
        };
        stack.Children.Add(setup);
        Child = stack;

        Toggle.IsCheckedChanged += (_, _) => Apply(Toggle.IsChecked == true);
    }

    private static void Apply(bool on)
    {
        try
        {
            App.GetRequiredService<MainWindowHostBridge>().Window?.SetSimpleKassa(on);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Простая касса» не переключилась: {ex}", "WARNING");
        }
    }
}
