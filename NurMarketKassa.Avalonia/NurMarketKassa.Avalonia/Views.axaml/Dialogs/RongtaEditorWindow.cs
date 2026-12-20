#if !NURANDROID
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using Rongta.Editor;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-19 (редактор весов Rongta от Умара, 19.12.2026): окно с готовым экраном <see cref="RongtaEditorView"/> — найти новые весы (RLS1100C, прошивка RONGTA_PV2), нарисовать этикетку мышкой,
/// поменять цены, кнопки и настройки. ЗАПРЕТ ВЛАДЕЛЬЦА «на весах ничего не стирать»: очистки и «заменить всё» в этом окне нет вообще (запись всего списка товаров в Rongta.Scales закрыта) —
/// только цены, кнопки, настройки и этикетка, каждая запись после автоматической копии весов; новые товары на весы не добавляются. Старые весы (прошивка LB1) здесь только читаются:
/// запись на них — прежний RongtaUdpScaleService, его это окно не трогает. Открывается из окна «Весы» (ScalesPluWindow.RongtaEditor.cs). Android: окно не подключено (условие NURANDROID).</summary>
public sealed class RongtaEditorWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Сам редактор: тесты открывают его страницы.</summary>
    public RongtaEditorView Editor { get; }

    /// <summary>Настройки по умолчанию: копии, макеты и адрес весов — в папке данных кассы (AppPaths, не Environment.GetFolderPath); товары для «Взять цены из кассы» — весовые товары кассы.</summary>
    public static RongtaEditorOptions CreateOptions() => new()
    {
        DataFolder = Path.Combine(AppPaths.KassaLocal, "rongta"),
        LoadCatalog = LoadCatalogAsync,
    };

    public RongtaEditorWindow() : this(CreateOptions())
    {
    }

    public RongtaEditorWindow(RongtaEditorOptions options)
    {
        // Выключатель анимаций кассы («режим слабого устройства» и системная настройка Windows); перевод надписей редактора — таблица кассы.
        Rongta.Editor.Motion.ReduceMotion = () => ModalMotion.ReduceMotion;
        Loc.Translate = RongtaEditorStrings.Lookup;
        Loc.TranslateTo = RongtaEditorStrings.LookupFor; // 2026-12-19: подписи на бумажной этикетке — на выбранном языке этикетки (по умолчанию язык кассы)
        Loc.KassaLanguage = RongtaEditorStrings.KassaLanguage;

        var title = T("Редактор весов Rongta (новые весы RLS1100C)", "Rongta таразасынын редактору (жаңы RLS1100C таразалары)", "Rongta scale editor (new RLS1100C scales)",
            "Rongta tartı düzenleyicisi (yeni RLS1100C tartılar)", "Rongta tarozi muharriri (yangi RLS1100C tarozilari)");
        Title = title;
        Width = 1180;
        Height = 780;
        MinWidth = 800;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        Editor = new RongtaEditorView(options);

        var close = new Button { Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true, MinWidth = 120 };
        close.Classes.Add("modal-cancel");
        close.Click += (_, _) => Close();

        var hint = new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 640,
            Text = T("Перед каждой записью касса сама сохраняет копию весов. Товары на весах не удаляются и не добавляются: меняются цены, кнопки, настройки и этикетка.",
                "Ар бир жазуудан мурун касса таразанын көчүрмөсүн өзү сактайт. Таразадагы товарлар өчүрүлбөйт жана кошулбайт: баалар, баскычтар, жөндөөлөр жана этикетка өзгөрөт.",
                "Before every write the till saves a copy of the scale itself. Goods on the scale are neither deleted nor added: prices, keys, settings and the label change.",
                "Her yazmadan önce kasa tartının kopyasını kendisi kaydeder. Tartıdaki ürünler silinmez ve eklenmez: fiyatlar, tuşlar, ayarlar ve etiket değişir.",
                "Har bir yozishdan oldin kassa tarozining nusxasini o‘zi saqlaydi. Tarozidagi tovarlar o‘chirilmaydi va qo‘shilmaydi: narxlar, tugmalar, sozlamalar va yorliq o‘zgaradi."),
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));

        Content = new ModalShell
        {
            Margin = new Thickness(16),
            Title = title,
            ContentScroll = ScrollBarVisibility.Disabled,
            ScreenHeightShare = 1.0,
            Hint = hint,
            Footer = close,
            Content = Editor,
        };
        Opened += (_, _) => this.FitToKassaScreen();
        // Связь с весами закрываем при закрытии окна (редактору нужно «поздороваться» и «попрощаться» с весами).
        Closed += (_, _) => Editor.Hub.DisposeAsync().AsTask().FireAndForget("весы Rongta: закрытие связи");
    }

    /// <summary>Весовые товары кассы с кодом PLU — для кнопки «Взять цены из кассы». Состав как по умолчанию в окне «Весы»: помеченные «весовыми на сайте», а если таких нет — все в кг.
    /// Код на весах — закреплённый номер ячейки, под которым касса уже отправляла товар (LabelScaleStore.SentPlus), иначе PLU карточки; у кого нет ни того ни другого, товара в списке нет
    /// (номера не выдумываем). Цена — из кассы, как пришла с сервера. Читается в потоке экрана: список товаров кассы живёт там.</summary>
    private static Task<IReadOnlyList<Rongta.Scales.RongtaItem>> LoadCatalogAsync(CancellationToken ct) =>
        Dispatcher.UIThread.InvokeAsync(() => BuildCatalog(CatalogCacheService.Products.ToList(), LabelScaleStore.Active.SentPlus,
            UserPreferences.Instance.RongtaLanShelfLifeDays), DispatcherPriority.Normal, ct).GetTask();

    public static IReadOnlyList<Rongta.Scales.RongtaItem> BuildCatalog(IReadOnlyList<NurMarketKassa.Models.Pos.CatalogProductTileVm> products,
        IReadOnlyDictionary<string, NurMarketKassa.Services.Hardware.ScaleSentPlu> sent, int shelfLifeDays)
    {
        var anyMustWeigh = products.Any(p => p.MustWeigh);
        var items = new List<Rongta.Scales.RongtaItem>();
        foreach (var p in products.Where(p => anyMustWeigh ? p.MustWeigh : p.IsWeighted))
        {
            var plu = sent.TryGetValue(p.Id, out var s) && s.Plu > 0 ? s.Plu : p.Plu ?? 0;
            if (plu is < 1 or > 999999 || string.IsNullOrWhiteSpace(p.Title))
                continue;
            items.Add(new Rongta.Scales.RongtaItem
            {
                Name = p.Title,
                Lf = plu,
                Code = plu,
                Price = decimal.Round((decimal)LocalCartService.ParsePrice(p.PriceLine), 2),
                ShelfLifeDays = Math.Clamp(shelfLifeDays, 0, 999),
            });
        }
        return items;
    }
}
#endif
