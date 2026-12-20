using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-03 (отзыв клиента: «после другой продажи касса возвращается в отложенный чек, и при спешке его продают вместе с новым»):
/// карточка «Отложенный чек» в «Операциях» — один тумблер, по умолчанию ВЫКЛ (поведение прежнее). Хранится в UserPreferences.HeldReceiptStaysHeld на этом компьютере.</summary>
public sealed class HeldReceiptSettingsCard : Border
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>Тумблер (для проверки).</summary>
    public CheckBox Toggle { get; }

    public HeldReceiptSettingsCard()
    {
        Classes.Add("SettingsCard");
        Padding = new Thickness(16);
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new ThemedText("NurFontBody") { Text = T("Отложенный чек", "Калтырылган чек", "Held receipt", "Bekletilen fiş", "Kutishdagi chek"), Classes = { "SettingsCardTitle" } });

        var label = new TextBlock
        {
            Text = T("Отложенный чек остаётся отложенным, пока не откроют сами", "Калтырылган чек өзүңүз ачканга чейин калтырылган бойдон калат",
                "A held receipt stays held until you open it yourself", "Bekletilen fiş siz açana kadar bekletilmiş kalır", "Kutishdagi chek o'zingiz ochmaguningizcha kutishda qoladi"),
            FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushText"));
        Toggle = new CheckBox { Name = "HeldReceiptStaysHeldToggle", Classes = { "ToggleSwitch" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, IsChecked = UserPreferences.Instance.HeldReceiptStaysHeld };
        Avalonia.Automation.AutomationProperties.SetName(Toggle, label.Text);
        Grid.SetColumn(Toggle, 1);
        stack.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { label, Toggle } });

        var hint = new TextBlock
        {
            Text = T("Включено: после оплаты другого чека касса сама не переходит в отложенный или недобитый чек — открывается пустой. Вернуться можно по вкладке чека или через «Отложенные». Выключено: как раньше.",
                "Күйгүзүлгөн: башка чек төлөнгөндөн кийин касса калтырылган же бүтпөгөн чекке өзү өтпөйт — бош чек ачылат. Чек өтмөгү же «Калтырылгандар» аркылуу кайтууга болот. Өчүк: мурдагыдай.",
                "On: after another receipt is paid the till does not switch to a held or unfinished receipt by itself — an empty one opens. Go back via the receipt tab or “Held receipts”. Off: as before.",
                "Açık: başka bir fiş ödendikten sonra kasa bekletilen veya bitmemiş fişe kendiliğinden geçmez — boş fiş açılır. Fiş sekmesinden veya «Bekleyen fişler»den dönebilirsiniz. Kapalı: eskisi gibi.",
                "Yoqilgan: boshqa chek to'langandan keyin kassa kutishdagi yoki tugallanmagan chekka o'zi o'tmaydi — bo'sh chek ochiladi. Chek yorlig'i yoki «Kutishdagi cheklar» orqali qaytasiz. O'chiq: avvalgidek."),
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(hint);
        Child = stack;

        // Выбор сохраняется сразу, как переключили.
        Toggle.IsCheckedChanged += (_, _) =>
        {
            UserPreferences.Instance.HeldReceiptStaysHeld = Toggle.IsChecked == true;
            try { UserPreferences.Instance.SaveToDisk(); }
            catch (Exception ex) { PosLogger.Log($"Настройка «Отложенный чек остаётся отложенным» не сохранена: {ex.Message}", "WARNING"); }
        };
    }
}
