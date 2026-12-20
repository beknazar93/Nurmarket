using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (владелец: «если открыть другую накладную и нажать ценники, выходит вместе со старыми товарами, которые печатали ранее»): печать этикеток и ценников
/// из накладной — отдельным окном поверх неё. Раньше позиции ДОБАВЛЯЛИСЬ в общий список «Штрихкоды → Печать» склада, который живёт, пока открыт склад, — товары
/// прошлых накладных оставались в нём. Теперь здесь только товары этой накладной с её количествами; свой список «Печати» не трогается, после закрытия человек
/// остаётся в той же накладной. Вид печати — тот же <see cref="QuickLabelsView"/>: настройки, шаблон, принтер и права общие.
/// 2026-12-04 (владелец): тем же окном открывается печать отмеченных на «Складе → Товары» — свой заголовок и пояснение (<see cref="PickedTitle"/>).</summary>
public sealed class ReceiptLabelsWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string WindowTitle => T("Этикетки и ценники из накладной", "Накладнойдон этикеткалар жана баа белгилери", "Labels and price tags from the delivery",
        "İrsaliyeden etiketler ve fiyat etiketleri", "Yuk xatidan yorliq va narx yorliqlari");

    public static string OwnListText => T("Здесь только товары этой накладной. Ваш список в «Штрихкоды → Печать» не меняется.",
        "Бул жерде ушул накладнойдун товарлары гана. «Штрих-коддор → Басуу» тизмеңиз өзгөрбөйт.",
        "Only the products of this delivery are here. Your list in “Barcodes → Print” is not changed.",
        "Burada yalnızca bu irsaliyenin ürünleri var. «Barkodlar → Yazdır» listeniz değişmez.",
        "Bu yerda faqat shu yuk xatining mahsulotlari. «Shtrix-kodlar → Chop etish» ro'yxatingiz o'zgarmaydi.");

    /// <summary>2026-12-04: заголовок для товаров, выбранных на «Складе → Товары».</summary>
    public static string PickedTitle(int count) => T($"Этикетки и ценники: выбранные товары ({count})", $"Этикеткалар жана баа белгилери: тандалган товарлар ({count})",
        $"Labels and price tags: selected products ({count})", $"Etiketler ve fiyat etiketleri: seçili ürünler ({count})", $"Yorliq va narx yorliqlari: tanlangan mahsulotlar ({count})");

    public static string PickedListText => T("Здесь только выбранные товары. Ваш список в «Штрихкоды → Печать» не меняется.",
        "Бул жерде тандалган товарлар гана. «Штрих-коддор → Басуу» тизмеңиз өзгөрбөйт.",
        "Only the selected products are here. Your list in “Barcodes → Print” is not changed.",
        "Burada yalnızca seçili ürünler var. «Barkodlar → Yazdır» listeniz değişmez.",
        "Bu yerda faqat tanlangan mahsulotlar. «Shtrix-kodlar → Chop etish» ro'yxatingiz o'zgarmaydi.");

    public QuickLabelsView View { get; }

    /// <summary>Какая накладная (заголовок окна) — для проверок.</summary>
    public string Heading { get; }

    public ReceiptLabelsWindow(IReadOnlyList<(string ProductId, string? Barcode, int Copies)> items, string? caption, string? listNote = null)
    {
        Heading = string.IsNullOrWhiteSpace(caption) ? WindowTitle : caption!;
        Title = Heading;
        Width = 1100;
        Height = 720;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));

        View = new QuickLabelsView();
        View.HideEditorButton(); // редактор — режим вкладки склада, здесь переходить некуда
        View.AddItems(items);

        var title = new TextBlock { Text = Heading, FontSize = 19, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("BrushText"));
        AutomationProperties.SetAutomationId(title, "ReceiptLabelsHeading");
        var note = new ThemedText("NurFontCaption") { Text = listNote ?? OwnListText, TextWrapping = TextWrapping.Wrap };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushTextSoft"));
        var close = new Button
        {
            Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true, MinHeight = 44, Padding = new Thickness(18, 0), VerticalAlignment = VerticalAlignment.Top,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        close.Classes.Add("sec-outline");
        AutomationProperties.SetAutomationId(close, "ReceiptLabelsClose");
        close.Click += (_, _) => Close();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new StackPanel { Spacing = 2, Children = { title, note } });
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(16) };
        root.Children.Add(head);
        Grid.SetRow(View, 1);
        root.Children.Add(View);
        Content = root;

        Opened += (_, _) => this.FitToKassaScreen();
        Closed += (_, _) => View.Flush(); // настройки, изменённые прямо перед закрытием, — на диск
    }

    /// <summary>Открыть поверх <paramref name="from"/>: те же право «Печать штрих-кодов» и покупка, что у вкладки печати.</summary>
    public static async Task OpenAsync(Window? from, IReadOnlyList<(string ProductId, string? Barcode, int Copies)> items, string? caption, string? listNote = null)
    {
        try
        {
            if (!BarcodePrintAccess.Ensure(from) || !PaidFeatureGate.EnsureUnlocked(PaidFeature.BulkPriceTag, from))
                return;
            await PosDialogHost.ShowDialogOnce(new ReceiptLabelsWindow(items, caption, listNote), PosDialogHost.ResolveOwner(from)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Receipt labels window failed: {ex}", "ERROR");
            PosDialogs.Error(from, T("Не удалось открыть печать этикеток. Подробности в журнале приложения.", "Этикетка басуу терезеси ачылган жок. Толук маалымат колдонмонун журналында.",
                    "Couldn't open label printing. See the app log.", "Etiket yazdırma açılamadı. Ayrıntılar uygulama günlüğünde.", "Yorliq chop etish ochilmadi. Batafsil ma'lumot ilova jurnalida."),
                WindowTitle);
        }
    }
}
