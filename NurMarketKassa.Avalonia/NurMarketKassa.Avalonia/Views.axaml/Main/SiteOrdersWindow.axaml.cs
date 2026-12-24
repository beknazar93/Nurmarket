using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Заказы с сайта (2026-09-29, владелец: «заказы с сайта тоже должны падать в админку»).
///
/// Сверху — витрина магазина: работает ли, ссылка и куда уходит заказ покупателя. У NurCRM кнопка
/// заказа на витрине открывает WhatsApp на номер витрины и на сервер ничего не пишет — об этом
/// окно говорит прямо, чтобы владелец не ждал здесь заказов из WhatsApp. Ниже — заказы, которые
/// хранит сервер NurCRM (api/main/orders, на сайте — «Закупки»): фильтр по статусу, карточка с
/// товарами и смена статуса «Новый → В процессе → Завершён». Список обновляется сам каждые 30 с,
/// пока окно на экране, и не спрашивает сервер, пока тот просит паузу (429, <see cref="ApiThrottle"/>).</summary>
public partial class SiteOrdersWindow : Window, IOwnerSection, IOwnerSectionExcel
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SettingsInterval = TimeSpan.FromMinutes(5);
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Названия товаров по id — на весь сеанс: в строках заказа сервер отдаёт только id.</summary>
    private static readonly Dictionary<string, string> ProductNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-10-22 (витрина одежды): размеры/цвета товаров из строк заказа (кеш вариантов программы) — остаток выбранного
    /// размера и предупреждение «размер не указан», если у товара есть размеры, а строка пришла без варианта.</summary>
    private static readonly Dictionary<string, List<ProductVariantDto>> ProductVariants = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _variantsLoading = new(StringComparer.OrdinalIgnoreCase);

    private readonly ShowcaseApiService _api;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _cts;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _loading;
    private bool _busy;
    private string _filter = "all";
    // 2026-11-01 (ИИ-3, «Откуда заказ»): all | site | telegram | assistant | other; _originCap — сервер объявил showcase_order_source_detail.
    private string _origin = "all";
    private bool _originCap;
    private List<SiteOrder> _orders = new();
    private string? _selectedId;
    private DateTime? _lastSuccess;
    private DateTime _settingsLoadedAt = DateTime.MinValue;
    private ShowcaseSettings? _settings;
    private int? _productCount;
    private bool _offline;
    private string? _accessError;
    private HashSet<string>? _knownIds;
    private readonly HashSet<string> _arrivedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _namesLoading = new(StringComparer.OrdinalIgnoreCase);

    public SiteOrdersWindow()
    {
        InitializeComponent();
        if (NurMarketKassa.Services.AppMode.IsOwner)
            SectionMinHeight.Track(RootGrid, RootGrid); // 2026-12-23 (аудит владельца №5, п. 1): в программе владельца раздел прокручивается по высоте, когда нижней таблице не хватает места (SectionMinHeight)
        _api = App.GetRequiredService<ShowcaseApiService>();
        _timer = new DispatcherTimer { Interval = RefreshInterval };
        _timer.Tick += async (_, _) =>
        {
            // Спрятанный раздел программы владельца не опрашивает сервер — обновится при показе.
            // 2026-11-01 (Н2-03): и свёрнутое окно не опрашивает сервер и не перерисовывает список.
            if (IsVisible && WindowState != WindowState.Minimized)
                await ReloadAsync(manual: false).ConfigureAwait(true);
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible && _lastSuccess is { } at && DateTime.Now - at > RefreshInterval)
                _ = ReloadAsync(manual: false);
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _cts?.Cancel();
            _lifetime.Cancel();
        };
        EscapeKey.Attach(this);
    }

    private async void Window_Loaded(object? sender, RoutedEventArgs e)
    {
        ApplyTexts();
        RenderAll();
        await ReloadAsync(manual: true).ConfigureAwait(true);
        _timer.Start();
    }

    /// <summary>Раздел программы владельца (см. <see cref="IOwnerSection"/>).</summary>
    public void AsOwnerSection()
    {
        TitleText.IsVisible = false;
        CloseButton.IsVisible = false;
        RefreshButton.Margin = new Thickness(0);
        SubtitleText.Margin = new Thickness(0, 0, 16, 0);
        if (SubtitleText.Parent is Control subtitlePanel)
            subtitlePanel.VerticalAlignment = VerticalAlignment.Center;
        RootGrid.Margin = OwnerSectionLayout.Margin;
    }

    private void ApplyTexts()
    {
        Title = Tr.T("Заказы с сайта", "Сайттан заказдар", "Website orders", "Web sitesi siparişleri", "Saytdan buyurtmalar");
        TitleText.Text = Title;
        // 2026-10-21: шапка говорит, откуда заказы (сайт и Telegram-бот) — эта фраза ушла из длинного текста под витриной (пакет 4, п. 123).
        SubtitleText.Text = Tr.T(
            $"Заказы покупателей с сайта и из Telegram-бота. Список обновляется сам каждые {RefreshInterval.TotalSeconds:0} с.",
            $"Кардарлардын сайттан жана Telegram-боттон заказдары. Тизме ар {RefreshInterval.TotalSeconds:0} с сайын өзү жаңырат.",
            $"Customer orders from the website and the Telegram bot. The list refreshes itself every {RefreshInterval.TotalSeconds:0} s.",
            $"Web sitesinden ve Telegram botundan gelen müşteri siparişleri. Liste her {RefreshInterval.TotalSeconds:0} saniyede kendini yeniler.",
            $"Saytdan va Telegram-botdan xaridorlar buyurtmalari. Ro'yxat har {RefreshInterval.TotalSeconds:0} soniyada o'zi yangilanadi.");
        RefreshButton.Content = Tr.T("Обновить", "Жаңылоо", "Refresh", "Yenile", "Yangilash");
        CloseButton.Content = Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish");
        OpenShowcaseButton.Content = Tr.T("Открыть витрину", "Витринаны ачуу", "Open showcase", "Vitrini aç", "Vitrinani ochish");
        CopyLinkButton.Content = Tr.T("Скопировать ссылку", "Шилтемени көчүрүү", "Copy link", "Bağlantıyı kopyala", "Havolani nusxalash");
        SiteSettingsButton.Content = Tr.T("Настройки сайта", "Сайттын жөндөөлөрү", "Website settings", "Web sitesi ayarları", "Sayt sozlamalari");
    }

    // ------------------------------------------------------------------ загрузка

    private async Task ReloadAsync(bool manual)
    {
        if (_loading || _lifetime.IsCancellationRequested)
            return;
        // Сервер просит паузу (429) — фоновое обновление пропускаем, ручное подождёт внутри запроса.
        if (!manual && ApiThrottle.RemainingBlock > TimeSpan.Zero)
            return;

        _loading = true;
        _cts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _cts = cts;
        LoadingBar.IsVisible = manual || _lastSuccess == null;
        RefreshButton.IsEnabled = false;
        try
        {
            if (manual || _settings == null || DateTime.Now - _settingsLoadedAt > SettingsInterval)
                await LoadSettingsAsync(cts.Token).ConfigureAwait(true);

            // 2026-11-01 (ИИ-3): признак сервера (кэш 10 минут, ошибка = «нет») — чип «Откуда» и фильтр.
            _originCap = await ShowcaseCapabilities.HasAsync(App.GetRequiredService<NurMarketApiClient>(), ShowcaseCapabilities.OrderSourceDetail, cts.Token).ConfigureAwait(true);

            // 2026-09-30: список «Закупок» выключен до доработки NurCRM (ShowcaseApiService.OrdersListEnabled).
            IReadOnlyList<SiteOrder> orders = ShowcaseApiService.OrdersListEnabled
                ? await _api.ListOrdersAsync(cts.Token).ConfigureAwait(true)
                : Array.Empty<SiteOrder>();
            if (_knownIds != null)
            {
                foreach (var order in orders.Where(o => !_knownIds.Contains(o.Id)))
                    _arrivedIds.Add(order.Id);
            }
            _knownIds = orders.Select(o => o.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _orders = orders.ToList();
            _lastSuccess = DateTime.Now;
            _offline = false;
            _accessError = null;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (ApiException ex) when (ex.StatusCode == 401)
        {
            _accessError = SessionEndedText;
            PosLogger.Log($"Заказы с сайта: сессия недействительна: {ex.Message}", "SHOWCASE");
        }
        catch (ApiException ex) when (ex.StatusCode == 403)
        {
            _accessError = Tr.T(
                "Нет доступа к заказам: у этого аккаунта на сайте NurCRM нет права «Заказы / Закупки».",
                "Заказдарга уруксат жок: бул аккаунттун NurCRM сайтында «Заказдар / Сатып алуулар» укугу жок.",
                "No access to orders: this account doesn't have the “Orders / Purchases” permission on the NurCRM website.",
                "Siparişlere erişim yok: bu hesabın NurCRM sitesinde «Siparişler / Satın almalar» yetkisi yok.",
                "Buyurtmalarga ruxsat yo'q: bu akkauntda NurCRM saytida «Buyurtmalar / Xaridlar» huquqi yo'q.");
            PosLogger.Log($"Заказы с сайта: нет доступа ({ex.StatusCode}): {ex.Message}", "SHOWCASE");
        }
        catch (ApiException ex) when (ex.StatusCode == 429)
        {
            UpdatedText.Text = Tr.T("Сервер просит паузу — обновлю чуть позже", "Сервер тыныгуу сурап жатат — бир аздан кийин жаңыртам",
                "The server asked for a pause — will refresh a bit later", "Sunucu ara istedi — biraz sonra yenilenecek",
                "Server tanaffus so'radi — birozdan keyin yangilanadi");
            return;
        }
        catch (Exception ex)
        {
            _offline = true;
            PosLogger.Log($"Заказы с сайта: не загружены: {ex.Message}", "SHOWCASE");
        }
        finally
        {
            _loading = false;
            if (ReferenceEquals(_cts, cts))
            {
                LoadingBar.IsVisible = false;
                RefreshButton.IsEnabled = true;
            }
        }

        RenderAll();
    }

    private async Task LoadSettingsAsync(CancellationToken ct)
    {
        try
        {
            _settings = await _api.GetSettingsAsync(ct).ConfigureAwait(true);
            _settingsLoadedAt = DateTime.Now;
            _productCount = null;
            if (_settings.Slug.Length > 0)
            {
                try
                {
                    _productCount = await _api.CountShowcaseProductsAsync(_settings.Slug, ct).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    PosLogger.Log($"Витрина: число товаров не получено: {ex.Message}", "SHOWCASE");
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Настройки — только для карточки витрины; без них заказы всё равно показываем.
            PosLogger.Log($"Витрина: настройки не получены: {ex.Message}", "SHOWCASE");
        }
    }

    // ------------------------------------------------------------------ отрисовка

    private void RenderAll()
    {
        RenderShowcaseCard();
        RenderFilters();
        RenderList();
        RenderDetail();
        RenderUpdated();
        if (!ShowcaseApiService.OrdersListEnabled)
        {
            // 2026-09-30: только карточка витрины и объяснение — списка заказов пока нет.
            FilterPanel.IsVisible = false;
            OrdersList.IsVisible = false;
            DetailPanel.IsVisible = false;
            LiveDot.IsVisible = false;
            UpdatedText.IsVisible = false;
            // Пояснение — на всю ширину: колонка карточки заказа не нужна.
            if (EmptyText.Parent is Grid listCell && listCell.Parent is Grid split && split.ColumnDefinitions.Count >= 3)
            {
                split.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                split.ColumnDefinitions[2].Width = new GridLength(0);
                foreach (var child in split.Children)
                    if (Grid.GetColumn(child) == 2)
                        child.IsVisible = false;
            }
            EmptyText.MaxWidth = 720;
            EmptyText.IsVisible = true;
            EmptyText.Text = Tr.T(
                "Заказы с витрины сейчас приходят только в WhatsApp на номер витрины — на сервер NurCRM они не записываются, поэтому здесь их пока нет. Как только NurCRM начнёт сохранять заказы с сайта, они появятся в этом разделе.",
                "Витринадан заказдар азыр витринанын номерине WhatsApp аркылуу гана келет — NurCRM серверине жазылбайт, ошондуктан бул жерде азырынча жок. NurCRM сайттан заказдарды сактай баштаганда, алар ушул бөлүмдө пайда болот.",
                "Showcase orders currently arrive only in WhatsApp on the showcase number — they are not saved on the NurCRM server, so they are not here yet. As soon as NurCRM starts saving website orders, they will appear in this section.",
                "Vitrin siparişleri şu anda yalnızca vitrin numarasına WhatsApp üzerinden geliyor — NurCRM sunucusuna kaydedilmiyor, bu yüzden henüz burada yoklar. NurCRM web sitesi siparişlerini kaydetmeye başlar başlamaz bu bölümde görünecekler.",
                "Vitrina buyurtmalari hozircha faqat vitrina raqamiga WhatsApp orqali keladi — NurCRM serveriga yozilmaydi, shuning uchun bu yerda hozircha yo'q. NurCRM saytdan buyurtmalarni saqlashni boshlashi bilan ular shu bo'limda paydo bo'ladi.");
        }
    }

    private void RenderShowcaseCard()
    {
        var connected = ShowcaseApiService.IsShowcaseConnected;
        var slug = _settings?.Slug ?? "";
        var phone = _settings?.ShowcasePhone ?? "";
        var hasLink = connected && slug.Length > 0;

        OpenShowcaseButton.IsVisible = hasLink;
        CopyLinkButton.IsVisible = hasLink;
        ShowcaseLinkText.IsVisible = hasLink;
        ShowcaseLinkText.Text = hasLink ? ShowcaseApiService.CatalogUrl(slug) : "";
        // 2026-10-21: заголовок состояния виден только при проблеме — ниже, когда витрина работает, он прячется (пакет 4, п. 123).
        ShowcaseStateText.IsVisible = true;
        ToolTip.SetTip(ShowcaseHowText, null);

        if (!connected)
        {
            SetDot("BrushWarning");
            ShowcaseStateText.Text = Tr.T("Витрина не подключена", "Витрина туташтырылган эмес", "The showcase is not connected", "Vitrin bağlı değil", "Vitrina ulanmagan");
            ShowcaseHowText.Text = Tr.T(
                "На тарифе «Старт» онлайн-витрина — платная услуга NurCRM, её подключают по заявке. После подключения здесь появится ссылка на витрину магазина, а покупатели смогут оформлять заказы.",
                "«Старт» тарифинде онлайн-витрина — NurCRMдин акылуу кызматы, ал өтүнмө боюнча туташтырылат. Туташтырылгандан кийин бул жерде дүкөндүн витринасынын шилтемеси чыгат, кардарлар заказ бере алышат.",
                "On the “Start” plan the online showcase is a paid NurCRM service, connected on request. Once connected, the link to your store showcase will appear here and customers will be able to place orders.",
                "«Start» tarifesinde çevrimiçi vitrin, talep üzerine bağlanan ücretli bir NurCRM hizmetidir. Bağlandıktan sonra mağaza vitrininin bağlantısı burada görünür ve müşteriler sipariş verebilir.",
                "«Start» tarifida onlayn vitrina — NurCRMning pullik xizmati, u ariza bo'yicha ulanadi. Ulangandan so'ng bu yerda do'kon vitrinasi havolasi chiqadi va xaridorlar buyurtma bera oladi.");
            return;
        }

        if (_settings == null)
        {
            SetDot("BrushTextSoft");
            ShowcaseStateText.Text = Tr.T("Витрина: нет данных", "Витрина: маалымат жок", "Showcase: no data", "Vitrin: veri yok", "Vitrina: ma'lumot yo'q");
            ShowcaseHowText.Text = Tr.T("Сервер NurCRM недоступен — состояние витрины появится, когда связь вернётся.",
                "NurCRM сервери жеткиликсиз — витринанын абалы байланыш калыбына келгенде чыгат.",
                "The NurCRM server is unavailable — the showcase status will appear when the connection is back.",
                "NurCRM sunucusuyla bağlantı yok — vitrin durumu bağlantı geri geldiğinde görünecek.",
                "NurCRM serveri mavjud emas — vitrina holati aloqa tiklanganda chiqadi.");
            return;
        }

        if (slug.Length == 0)
        {
            SetDot("BrushWarning");
            ShowcaseStateText.Text = Tr.T("У витрины нет адреса", "Витринанын дареги жок", "The showcase has no address", "Vitrinin adresi yok", "Vitrinaning manzili yo'q");
            ShowcaseHowText.Text = Tr.T("Задайте адрес в «Настройки сайта» — без него ссылку на витрину собрать нельзя.",
                "«Сайттын жөндөөлөрү» бөлүмүндө дарек коюңуз — ансыз витринанын шилтемесин түзүүгө болбойт.",
                "Set the address in “Website settings” — without it the showcase link can't be built.",
                "Adresi «Web sitesi ayarları» bölümünde belirleyin — o olmadan vitrin bağlantısı oluşturulamaz.",
                "Manzilni «Sayt sozlamalari»da kiriting — usiz vitrina havolasini yasab bo'lmaydi.");
            return;
        }

        SetDot("BrushSuccess");
        ShowcaseStateText.Text = _productCount is { } count
            ? Tr.T($"Витрина работает · товаров на витрине: {count}", $"Витрина иштеп жатат · витринадагы товарлар: {count}",
                $"The showcase is live · products on the showcase: {count}", $"Vitrin yayında · vitrindeki ürünler: {count}",
                $"Vitrina ishlayapti · vitrinadagi mahsulotlar: {count}")
            : Tr.T("Витрина работает", "Витрина иштеп жатат", "The showcase is live", "Vitrin yayında", "Vitrina ishlayapti");

        // 2026-10-05: NurCRM хранит заказы витрины (с сайта и из Telegram-бота) — они в списке ниже.
        // 2026-10-19, этап О10 (аудит: номер «996771830438» без пробелов): номер в тексте — с пробелами, «+996 771 830 438».
        // 2026-10-22 (витрина одежды, проверено по сборке market.nurcrm.kg catalog-Ccmz2ht8.js и заказам NBS): витрина NurCRM
        // заказ на сервер НЕ отправляет — открывает WhatsApp с текстом заказа (без размера и цвета). В списке — заказы из
        // Telegram-бота (и других каналов, которые пишут заказ на сервер). Текст был «заказы с сайта сохраняются на сервере».
        var how = phone.Length > 0
            ? Tr.T($"Заказы из Telegram-бота сохраняются на сервере NurCRM и появляются в списке ниже. Витрина NurCRM пока отправляет заказ покупателя сообщением в WhatsApp на номер {PrettyPhone(phone)} — в этот список он не попадает, а размер и цвет одежды покупатель на витрине пока выбрать не может (передано NurCRM). Под заказ из списка товар сразу резервируется: «Отменить» вернёт его на остаток.",
                $"Telegram-боттон келген заказдар NurCRM серверинде сакталып, төмөнкү тизмеде чыгат. NurCRM витринасы азырынча кардардын заказын WhatsApp'ка {PrettyPhone(phone)} номерине билдирүү менен жөнөтөт — ал бул тизмеге түшпөйт, ал эми кийимдин өлчөмүн жана түсүн кардар витринада азырынча тандай албайт (NurCRMге берилди). Тизмедеги заказ үчүн товар дароо резервделет: «Жокко чыгаруу» аны калдыкка кайтарат.",
                $"Orders from the Telegram bot are saved on the NurCRM server and appear in the list below. The NurCRM showcase still sends a customer's order as a WhatsApp message to {PrettyPhone(phone)} — it doesn't get into this list, and customers can't pick a clothing size and color on the showcase yet (reported to NurCRM). Stock is reserved for an order from the list right away: “Cancel” returns it to stock.",
                $"Telegram botundan gelen siparişler NurCRM sunucusunda saklanır ve aşağıdaki listede görünür. NurCRM vitrini müşterinin siparişini şimdilik {PrettyPhone(phone)} numarasına WhatsApp mesajı olarak gönderiyor — bu listeye düşmez ve müşteri vitrinde giysi bedeni ve rengini henüz seçemez (NurCRM'e iletildi). Listedeki sipariş için stok hemen ayrılır: «İptal» onu stoğa geri verir.",
                $"Telegram-botdan kelgan buyurtmalar NurCRM serverida saqlanadi va quyidagi ro'yxatda chiqadi. NurCRM vitrinasi hozircha xaridor buyurtmasini {PrettyPhone(phone)} raqamiga WhatsApp xabari bilan yuboradi — u bu ro'yxatga tushmaydi, kiyim o'lchami va rangini xaridor vitrinada hozircha tanlay olmaydi (NurCRMga yetkazildi). Ro'yxatdagi buyurtma uchun mahsulot darhol band qilinadi: «Bekor qilish» uni qoldiqqa qaytaradi.")
            : Tr.T("Заказы из Telegram-бота сохраняются на сервере NurCRM и появляются в списке ниже. Номер WhatsApp не задан — витрина NurCRM не сможет отправить заказ покупателя; задайте его в «Настройки сайта».",
                "Telegram-боттон келген заказдар NurCRM серверинде сакталып, төмөнкү тизмеде чыгат. WhatsApp номери коюлган эмес — NurCRM витринасы кардардын заказын жөнөтө албайт; аны «Сайттын жөндөөлөрү» бөлүмүндө коюңуз.",
                "Orders from the Telegram bot are saved on the NurCRM server and appear in the list below. No WhatsApp number is set — the NurCRM showcase can't send a customer's order; set it in “Website settings”.",
                "Telegram botundan gelen siparişler NurCRM sunucusunda saklanır ve aşağıdaki listede görünür. WhatsApp numarası belirlenmemiş — NurCRM vitrini müşterinin siparişini gönderemez; «Web sitesi ayarları»nda belirleyin.",
                "Telegram-botdan kelgan buyurtmalar NurCRM serverida saqlanadi va quyidagi ro'yxatda chiqadi. WhatsApp raqami kiritilmagan — NurCRM vitrinasi xaridor buyurtmasini yubora olmaydi; uni «Sayt sozlamalari»da kiriting.");
        // 2026-10-21 (пакет 4, п. 123; аудит: «длинный текст с WhatsApp в шапке Заказов», «Витрина работает» — и здесь, и в
        // «Настройках сайта»): витрина работает — полоса из ссылки и одной короткой строки; «Витрина работает · товаров: N»,
        // номер WhatsApp и «Скопировать ссылку» — в «Настройках сайта», полный текст — в подсказке строки.
        ShowcaseStateText.IsVisible = false;
        CopyLinkButton.IsVisible = false;
        ToolTip.SetTip(ShowcaseHowText, how);
        var shortHow = phone.Length > 0
            ? Tr.T("Под заказ товар сразу резервируется: «Отменить заказ» вернёт его на остаток.",
                "Заказ үчүн товар дароо резервделет: «Заказды жокко чыгаруу» аны калдыкка кайтарат.",
                "Stock is reserved for an order right away: “Cancel order” returns it to stock.",
                "Sipariş için stok hemen ayrılır: «Siparişi iptal et» onu stoğa geri verir.",
                "Buyurtma uchun mahsulot darhol band qilinadi: «Buyurtmani bekor qilish» uni qoldiqqa qaytaradi.")
            : Tr.T("Номер WhatsApp для связи с покупателями не задан — задайте его в «Настройки сайта».",
                "Кардарлар менен байланыш үчүн WhatsApp номери коюлган эмес — аны «Сайттын жөндөөлөрү» бөлүмүндө коюңуз.",
                "No WhatsApp number for customers is set — set it in “Website settings”.",
                "Müşteriler için WhatsApp numarası belirlenmemiş — «Web sitesi ayarları»nda belirleyin.",
                "Xaridorlar bilan aloqa uchun WhatsApp raqami kiritilmagan — uni «Sayt sozlamalari»da kiriting.");
        if (phone.Length == 0)
            SetDot("BrushWarning");
        var phoneCheck = ShowcaseApiService.CheckShowcasePhone(phone);
        if (phone.Length > 0 && (phoneCheck.Warning ?? phoneCheck.Error) is { } problem)
        {
            SetDot("BrushWarning");
            shortHow = problem + " " + shortHow;
        }
        ShowcaseHowText.Text = shortHow;
    }

    /// <summary>2026-10-19, этап О10: номер для чтения — «+996 771 830 438» (только показ; в настройках хранится как был).</summary>
    internal static string PrettyPhone(string phone)
    {
        var d = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (d.Length == 12 && d.StartsWith("996", StringComparison.Ordinal))
            return $"+996 {d.Substring(3, 3)} {d.Substring(6, 3)} {d.Substring(9, 3)}";
        if (d.Length == 10 && d.StartsWith("0", StringComparison.Ordinal))
            return $"{d.Substring(0, 4)} {d.Substring(4, 3)} {d.Substring(7, 3)}";
        return phone ?? "";
    }

    private void SetDot(string brushKey) => UseBrush(ShowcaseStateDot, Border.BackgroundProperty, brushKey);

    private void RenderFilters()
    {
        var all = _orders.Count;
        var n = _orders.Count(o => o.Status == ShowcaseApiService.StatusNew);
        var p = _orders.Count(o => ShowcaseApiService.IsInProgress(o.Status));
        var c = _orders.Count(o => ShowcaseApiService.IsFinished(o.Status));
        FilterAllButton.Content = Tr.T("Все", "Баары", "All", "Tümü", "Barchasi") + $" · {all}";
        FilterNewButton.Content = Tr.T("Новые", "Жаңылар", "New", "Yeni", "Yangi") + $" · {n}";
        FilterPendingButton.Content = Tr.T("В процессе", "Иштелүүдө", "In progress", "İşlemde", "Jarayonda") + $" · {p}";
        FilterCompletedButton.Content = Tr.T("Завершённые", "Аякталгандар", "Completed", "Tamamlanan", "Yakunlangan") + $" · {c}";
        foreach (var button in new[] { FilterAllButton, FilterNewButton, FilterPendingButton, FilterCompletedButton })
            button.Classes.Set("active", Equals(button.Tag, _filter));
        RenderOriginFilters();
    }

    /// <summary>2026-11-01 (ИИ-3): строка «Откуда: Все · Сайт · Telegram · Помощник» со счётчиками. Видна, если сервер объявил
    /// showcase_order_source_detail или хоть у одного заказа есть source_detail; иначе — как раньше (панель скрыта). Отбор — по уже
    /// загруженному списку (поля source и source_detail приходят в каждом заказе, лишних запросов не нужно).</summary>
    private void RenderOriginFilters()
    {
        var show = _originCap || _orders.Any(o => !string.IsNullOrWhiteSpace(o.SourceDetail));
        OriginPanel.IsVisible = show;
        OriginPanel.Children.Clear();
        if (!show)
        {
            _origin = "all";
            return;
        }
        var title = new TextBlock { Text = Tr.T("Откуда:", "Кайдан:", "From:", "Nereden:", "Qayerdan:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) };
        title.Classes.Add("soft");
        OriginPanel.Children.Add(title);
        void Add(string code, string label, int count)
        {
            if (code != "all" && count == 0 && _origin != code)
                return; // пустые источники не показываем
            var button = new Button { Classes = { "period" }, Tag = "origin:" + code, Content = label + $" · {count}", Margin = new Thickness(0, 0, 8, 6) };
            button.Classes.Set("active", _origin == code);
            button.Click += Filter_Click;
            OriginPanel.Children.Add(button);
        }
        Add("all", Tr.T("Все", "Баары", "All", "Tümü", "Barchasi"), _orders.Count);
        foreach (var code in new[] { "site", "telegram", "assistant", "other" })
            Add(code, OriginLabel(code), _orders.Count(o => OriginOf(o) == code));
    }

    private IEnumerable<SiteOrder> Filtered()
    {
        var byStatus = _filter switch
        {
            "all" => _orders,
            ShowcaseApiService.StatusPending => _orders.Where(o => ShowcaseApiService.IsInProgress(o.Status)),
            ShowcaseApiService.StatusCompleted => _orders.Where(o => ShowcaseApiService.IsFinished(o.Status)),
            _ => _orders.Where(o => o.Status == _filter),
        };
        return _origin == "all" || !OriginPanel.IsVisible ? byStatus : byStatus.Where(o => OriginOf(o) == _origin);
    }

    // ------------------------------------------------------------------ «Откуда заказ» (ИИ-3)

    /// <summary>Группа источника: site (сайт: корзина, кнопка, карточка), telegram (бот), assistant (помощник и чат сайта), other (прочее: голос,
    /// WhatsApp и т.д.). Пусто — сервер не прислал источник. Значения source: showcase | telegram_bot | web_chat | voice_ai | whatsapp …;
    /// source_detail: site_button | site_product | site_cart | site_chat | assistant | chat_handoff | bot_menu | bot_ai (неизвестное — как есть).</summary>
    private static string OriginOf(SiteOrder o)
    {
        var s = (o.Source ?? "").Trim().ToLowerInvariant();
        var d = (o.SourceDetail ?? "").Trim().ToLowerInvariant();
        if (s == "web_chat" || d is "assistant" or "site_chat")
            return "assistant";
        if (s is "telegram_bot" or "telegram" or "bot" or "tg" || (s is "" or "showcase" or "site" or "website" or "web" && IsBotComment(o.Comment)))
            return "telegram";
        if (s is "showcase" or "site" or "website" or "web" || d.StartsWith("site_", StringComparison.Ordinal))
            return "site";
        return s.Length > 0 || d.Length > 0 ? "other" : "";
    }

    private static string OriginLabel(string code) => code switch
    {
        "site" => Tr.T("Сайт", "Сайт", "Website", "Web sitesi", "Sayt"),
        "telegram" => "Telegram",
        "assistant" => Tr.T("Помощник", "Жардамчы", "Assistant", "Asistan", "Yordamchi"),
        "other" => Tr.T("Другое", "Башка", "Other", "Diğer", "Boshqa"),
        _ => "",
    };

    /// <summary>Чип источника заказа: «Сайт», «Сайт → Telegram» (корзина сайта, оформленная в боте), «Telegram», «Помощник»; пусто — источник неизвестен.</summary>
    private static string OriginChipText(SiteOrder o)
    {
        var origin = OriginOf(o);
        if (origin == "telegram" && string.Equals(o.SourceDetail, "site_cart", StringComparison.OrdinalIgnoreCase))
            return Tr.T("Сайт → Telegram", "Сайт → Telegram", "Website → Telegram", "Web sitesi → Telegram", "Sayt → Telegram");
        return OriginLabel(origin);
    }

    /// <summary>Подробно: «корзина сайта», «чат-помощник»…; неизвестный код — как прислал сервер.</summary>
    private static string? DetailText(string? detail) => (detail ?? "").Trim().ToLowerInvariant() switch
    {
        "" => null,
        "site_cart" => Tr.T("корзина сайта", "сайттын себети", "website cart", "site sepeti", "sayt savati"),
        "site_button" => Tr.T("кнопка на сайте", "сайттагы баскыч", "button on the website", "sitedeki düğme", "saytdagi tugma"),
        "site_product" => Tr.T("карточка товара на сайте", "сайттагы товар карточкасы", "product card on the website", "sitedeki ürün kartı", "saytdagi mahsulot kartochkasi"),
        "site_chat" or "assistant" => Tr.T("помощник магазина на сайте", "сайттагы дүкөн жардамчысы", "shop assistant on the website", "sitedeki mağaza asistanı", "saytdagi do'kon yordamchisi"),
        "chat_handoff" => Tr.T("чат сайта продолжен в Telegram", "сайттын чаты Telegram'да уланды", "website chat continued in Telegram", "site sohbeti Telegram'da sürdü", "sayt chati Telegram'da davom etdi"),
        "bot_menu" => Tr.T("меню бота", "боттун менюсу", "bot menu", "bot menüsü", "bot menyusi"),
        "bot_ai" => Tr.T("ИИ-консультант бота", "боттун ЖИ-кеңешчиси", "the bot's AI consultant", "botun yapay zekâ danışmanı", "botning SI maslahatchisi"),
        var other => other,
    };

    /// <summary>2026-11-01 (Н2-03): отпечаток нарисованного списка заказов (см. RenderList).</summary>
    private string? _listSig;

    private void RenderList()
    {
        // 2026-10-20: выбор с клавиатуры — после перестройки списка фокус остаётся на выбранной строке.
        var hadFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused && OrdersList.IsVisualAncestorOf(focused);
        var shown = Filtered().ToList();
        // 2026-11-01 (Н2-03): список пересобирается, только если изменилось то, что на нём нарисовано (заказ, статус, сумма, чип «Откуда»,
        // «Только что», выбор, язык, день) — раньше каждые 30 с заново, даже при тех же данных.
        var sig = string.Join("|", shown.Select(o => $"{o.Id}/{o.Status}/{o.IsNew}/{o.Total}/{o.Items.Count}/{o.CustomerName}/{o.Phone}/{NumberText(o)}/{OriginChipText(o)}/{_arrivedIds.Contains(o.Id)}"))
            + $"#{_selectedId}#{OriginPanel.IsVisible}#{DateTime.Today.DayOfYear}#{Tr.T("r", "k", "e", "t", "u")}";
        if (sig != _listSig || OrdersList.Children.Count != shown.Count)
        {
            _listSig = sig;
            OrdersList.Children.Clear();
            foreach (var order in shown)
                OrdersList.Children.Add(BuildRow(order));
        }
        else
            hadFocus = false;
        if (hadFocus && OrdersList.Children.OfType<Button>().FirstOrDefault(b => b.Tag is string id && string.Equals(id, _selectedId, StringComparison.OrdinalIgnoreCase)) is { } again)
            Dispatcher.UIThread.Post(() => again.Focus(NavigationMethod.Tab), DispatcherPriority.Background);

        EmptyText.IsVisible = shown.Count == 0;
        EmptyText.Text = _accessError
            ?? (_offline && _lastSuccess == null
                ? Tr.T("Сервер NurCRM недоступен. Заказы появятся, когда связь вернётся.",
                    "NurCRM сервери жеткиликсиз. Заказдар байланыш калыбына келгенде чыгат.",
                    "The NurCRM server is unavailable. Orders will appear when the connection is back.",
                    "NurCRM sunucusuyla bağlantı yok. Siparişler bağlantı geri geldiğinde görünecek.",
                    "NurCRM serveri mavjud emas. Buyurtmalar aloqa tiklanganda chiqadi.")
                : _lastSuccess == null
                    ? Tr.T("Загружаю заказы…", "Заказдар жүктөлүүдө…", "Loading orders…", "Siparişler yükleniyor…", "Buyurtmalar yuklanmoqda…")
                    : _orders.Count == 0
                        ? Tr.T("В NurCRM пока нет ни одного заказа.", "NurCRMде азырынча бир да заказ жок.", "There are no orders in NurCRM yet.",
                            "NurCRM'de henüz hiç sipariş yok.", "NurCRMda hozircha birorta ham buyurtma yo'q.")
                        : Tr.T("С этим статусом заказов нет.", "Бул статуста заказ жок.", "No orders with this status.", "Bu durumda sipariş yok.", "Bu holatda buyurtma yo'q."));
    }

    private Control BuildRow(SiteOrder order)
    {
        var row = new Border { Classes = { "orderRow" } };
        row.Classes.Set("isNew", order.IsNew);
        row.Classes.Set("selected", string.Equals(order.Id, _selectedId, StringComparison.OrdinalIgnoreCase));

        var stack = new StackPanel { Spacing = 3 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var number = new TextBlock
        {
            Text = NumberText(order),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        UseBrush(number, TextBlock.ForegroundProperty, "BrushText");
        top.Children.Add(number);

        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (_arrivedIds.Contains(order.Id))
            pills.Children.Add(Pill(Tr.T("Только что", "Жаңы эле", "Just now", "Az önce", "Hozirgina"), "BrushAccent", "BrushAccentForeground"));
        // 2026-11-01 (ИИ-3): чип «Откуда заказ» — только когда сервер отдаёт source_detail (иначе строка выглядит как раньше).
        if (OriginPanel.IsVisible && OriginChipText(order) is { Length: > 0 } originChip)
            pills.Children.Add(Pill(originChip, "BrushInputAlt", "BrushTextSoft"));
        // 2026-11-08 (п.38, Б-94): «Примерка» — заказ с примеркой в магазине.
        if (order.IsTryOn)
            pills.Children.Add(Pill(Tr.T("Примерка", "Кийип көрүү", "Try-on", "Deneme", "Kiyib ko'rish"), "BrushInputAlt", "BrushTextSoft"));
        pills.Children.Add(StatusPill(order.Status));
        Grid.SetColumn(pills, 1);
        top.Children.Add(pills);
        stack.Children.Add(top);

        var who = string.Join(" · ", new[] { order.CustomerName, order.Phone }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (who.Length > 0)
        {
            var whoText = new TextBlock { Text = who, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            UseBrush(whoText, TextBlock.ForegroundProperty, "BrushText");
            stack.Children.Add(whoText);
        }

        var meta = string.Join(" · ", new[]
        {
            OrderDateText(order),
            order.Items.Count > 0
                ? Tr.T($"{order.Items.Count} поз.", $"{order.Items.Count} позиция", order.Items.Count == 1 ? "1 item" : $"{order.Items.Count} items",
                    $"{order.Items.Count} kalem", $"{order.Items.Count} ta pozitsiya")
                : "",
            $"{Money(order.Total)} {Som}",
        }.Where(s => s.Length > 0));
        var metaText = new TextBlock { Text = meta, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        UseBrush(metaText, TextBlock.ForegroundProperty, "BrushTextSoft");
        stack.Children.Add(metaText);

        row.Child = stack;
        // 2026-10-20 (живой аудит: строки заказов — только текст, диктор/UIA и клавиатура выбрать заказ не могут): строка — кнопка
        // без своего оформления (вид даёт Border.orderRow), Tab доходит до неё, Enter/пробел открывают заказ, диктор читает имя.
        var rowButton = new Button
        {
            Content = row,
            Tag = order.Id,
            Margin = new Thickness(0, 0, 0, 8), // отступ строки — у кнопки, рамка строки — без него
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Template = new FuncControlTemplate<Button>((b, _) => new ContentPresenter
            {
                Name = "PART_ContentPresenter",
                [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
                [!ContentPresenter.HorizontalContentAlignmentProperty] = b[!ContentControl.HorizontalContentAlignmentProperty],
            }),
        };
        row.Margin = new Thickness(0);
        Avalonia.Automation.AutomationProperties.SetName(rowButton, string.Join(", ", new[] { NumberText(order), StatusLabel(order.Status), who, meta }.Where(s => !string.IsNullOrWhiteSpace(s))));
        rowButton.Click += (_, _) => Select(order.Id);
        return rowButton;
    }

    /// <summary>2026-11-02 (аудит №2, В-07): заказы с сайта для Excel (все загруженные, без фильтра статуса).</summary>
    public SectionTable? BuildExportTable()
    {
        if (_orders.Count == 0)
            return null;
        var rows = _orders.OrderByDescending(o => o.CreatedAt).Select(o => new object?[]
        {
            NumberText(o), o.CreatedAt?.LocalDateTime, o.CustomerName, o.Phone, StatusLabel(o.Status), OriginChipText(o), o.Items.Count, o.Total,
        }).ToList();
        return new SectionTable(Tr.T("Заказы с сайта", "Сайттан заказдар", "Website orders", "Web sitesi siparişleri", "Saytdan buyurtmalar"), DateTime.Today.ToString("dd.MM.yyyy"),
        [
            new XlColumn("№"),
            new XlColumn(Tr.T("Дата", "Күнү", "Date", "Tarih", "Sana"), XlKind.DateTime),
            new XlColumn(Tr.T("Клиент", "Кардар", "Customer", "Müşteri", "Mijoz")),
            new XlColumn(Tr.T("Телефон", "Телефон", "Phone", "Telefon", "Telefon"), XlKind.Code),
            new XlColumn(Tr.T("Статус", "Статусу", "Status", "Durum", "Holati")),
            new XlColumn(Tr.T("Откуда", "Кайдан", "Source", "Kaynak", "Qayerdan")),
            new XlColumn(Tr.T("Позиций", "Позиция", "Items", "Kalem", "Pozitsiya"), XlKind.Integer),
            new XlColumn(Tr.T("Сумма, сом", "Сумма, сом", "Total, som", "Toplam, som", "Summa, so'm"), XlKind.Money, XlTotal.Sum),
        ], rows);
    }

    private void Select(string id)
    {
        _selectedId = id;
        RenderList();
        RenderDetail();
    }

    private void RenderDetail()
    {
        DetailPanel.Children.Clear();
        var order = _orders.FirstOrDefault(o => string.Equals(o.Id, _selectedId, StringComparison.OrdinalIgnoreCase));
        DetailEmptyText.IsVisible = order == null;
        DetailEmptyText.Text = _orders.Count > 0
            ? Tr.T("Выберите заказ слева — здесь появятся покупатель, товары и кнопки статуса.",
                "Сол жактан заказды тандаңыз — бул жерде кардар, товарлар жана статус баскычтары чыгат.",
                "Select an order on the left to see the customer, items and status buttons here.",
                "Soldan bir sipariş seçin — müşteri, ürünler ve durum düğmeleri burada görünür.",
                "Chapdan buyurtmani tanlang — bu yerda xaridor, mahsulotlar va holat tugmalari chiqadi.")
            : Tr.T("Когда в NurCRM появится заказ, здесь будет его карточка: покупатель, товары и кнопки статуса.",
                "NurCRMде заказ пайда болгондо, бул жерде анын карточкасы чыгат: кардар, товарлар жана статус баскычтары.",
                "When an order appears in NurCRM, its card will be here: customer, items and status buttons.",
                "NurCRM'de bir sipariş göründüğünde kartı burada olacak: müşteri, ürünler ve durum düğmeleri.",
                "NurCRMda buyurtma paydo bo'lganda, bu yerda uning kartochkasi chiqadi: xaridor, mahsulotlar va holat tugmalari.");
        if (order == null)
            return;

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 2) };
        var title = new ThemedText("NurFontTitle")
        {
            Text = Tr.T("Заказ ", "Заказ ", "Order ", "Sipariş ", "Buyurtma ") + NumberText(order),
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap,
        };
        UseBrush(title, TextBlock.ForegroundProperty, "BrushText");
        head.Children.Add(title);
        var pill = StatusPill(order.Status);
        pill.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(pill, 1);
        head.Children.Add(pill);
        DetailPanel.Children.Add(head);

        var stamps = new List<string>();
        if (order.CreatedAt is { } created)
            stamps.Add(Tr.T("создан ", "түзүлгөн ", "created ", "oluşturuldu ", "yaratilgan ") + created.LocalDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
        if (order.UpdatedAt is { } updated && order.CreatedAt is { } c0 && updated - c0 > TimeSpan.FromSeconds(5))
            stamps.Add(Tr.T("изменён ", "өзгөртүлгөн ", "changed ", "değiştirildi ", "o'zgartirilgan ") + updated.LocalDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
        if (stamps.Count > 0)
            DetailPanel.Children.Add(new TextBlock { Text = string.Join(" · ", stamps), Classes = { "soft" }, Margin = new Thickness(0, 0, 0, 12) });

        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 4, 0, 4) };
        var rowIndex = 0;

        void Field(string label, string? value, Control? extra = null)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            fields.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = label, Classes = { "label" } };
            Grid.SetRow(l, rowIndex);
            fields.Children.Add(l);
            var valuePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            valuePanel.Children.Add(new TextBlock { Text = value, Classes = { "value" } });
            if (extra != null)
                valuePanel.Children.Add(extra);
            Grid.SetRow(valuePanel, rowIndex);
            Grid.SetColumn(valuePanel, 1);
            fields.Children.Add(valuePanel);
            rowIndex++;
        }

        Field(Tr.T("Покупатель", "Кардар", "Customer", "Müşteri", "Xaridor"), order.CustomerName);
        Field(Tr.T("Телефон", "Телефон", "Phone", "Telefon", "Telefon"), order.Phone, PhoneButtons(order.Phone));
        Field(Tr.T("Дата заказа", "Заказдын күнү", "Order date", "Sipariş tarihi", "Buyurtma sanasi"), OrderDateText(order));
        Field(Tr.T("Отдел", "Бөлүм", "Department", "Departman", "Bo'lim"), order.Department);
        Field(Tr.T("Получение", "Алуу", "Delivery", "Teslimat", "Olish"), DeliveryText(order.Delivery));
        Field(Tr.T("Адрес", "Дарек", "Address", "Adres", "Manzil"), order.Address);
        Field(Tr.T("Комментарий", "Комментарий", "Comment", "Yorum", "Izoh"), order.Comment);
        Field(Tr.T("Источник", "Булак", "Source", "Kaynak", "Manba"), SourceText(order.Source, order.Comment));
        // 2026-11-01 (ИИ-3): откуда именно — «Сайт → Telegram · корзина сайта»; поле source_detail есть не у всех заказов.
        if (DetailText(order.SourceDetail) is { } detailText)
            Field(Tr.T("Откуда", "Кайдан", "From", "Nereden", "Qayerdan"), OriginChipText(order) is { Length: > 0 } chipText ? $"{chipText} · {detailText}" : detailText);
        DetailPanel.Children.Add(fields);

        // 2026-11-08 (п.38, Б-94): примерка в магазине — товар в резерве до hold_until (время магазина), доставка 0.
        if (TryOnNote(order) is { } tryOn)
        {
            var tryOnText = new TextBlock { Text = tryOn, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
            UseBrush(tryOnText, TextBlock.ForegroundProperty, "BrushWarning");
            DetailPanel.Children.Add(tryOnText);
        }

        DetailPanel.Children.Add(BuildItemsTable(order));

        var actions = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        foreach (var (text, status, accent) in ActionsFor(order.Status))
        {
            var button = new Button
            {
                Content = text,
                Classes = { "period" },
                IsEnabled = !_busy,
                Margin = new Thickness(0, 0, 8, 8),
            };
            button.Classes.Set("accent", accent);
            button.Click += async (_, _) => await ChangeStatusAsync(order, status).ConfigureAwait(true);
            actions.Children.Add(button);
        }
        DetailPanel.Children.Add(actions);
        DetailPanel.Children.Add(new TextBlock
        {
            // 2026-10-05: заказ витрины — правила резерва остатка (PATCH showcase/orders/).
            Text = order.StockReserved
                ? Tr.T("Товар зарезервирован под заказ (снят с остатка). «Выдан» — списание окончательное, «Отменить» — товар вернётся на остаток. Выданный или отменённый заказ изменить нельзя.",
                    "Товар заказ үчүн резервделди (калдыктан алынды). «Берилди» — акыркы чегерүү, «Жокко чыгаруу» — товар калдыкка кайтат. Берилген же жокко чыгарылган заказды өзгөртүүгө болбойт.",
                    "Stock is reserved for the order (taken off stock). “Handed over” makes it final, “Cancel” returns it to stock. A handed-over or canceled order can't be changed.",
                    "Ürün sipariş için ayrıldı (stoktan düşüldü). «Teslim edildi» kesinleştirir, «İptal» stoğa geri verir. Teslim edilen veya iptal edilen sipariş değiştirilemez.",
                    "Mahsulot buyurtma uchun band qilindi (qoldiqdan olindi). «Berildi» — yakuniy hisobdan chiqarish, «Bekor qilish» — mahsulot qoldiqqa qaytadi. Berilgan yoki bekor qilingan buyurtmani o'zgartirib bo'lmaydi.")
                : Tr.T("Выданный или отменённый заказ изменить нельзя.", "Берилген же жокко чыгарылган заказды өзгөртүүгө болбойт.",
                    "A handed-over or canceled order can't be changed.", "Teslim edilen veya iptal edilen sipariş değiştirilemez.",
                    "Berilgan yoki bekor qilingan buyurtmani o'zgartirib bo'lmaydi."),
            Classes = { "soft" },
            TextWrapping = TextWrapping.Wrap,
        });

        _ = LoadProductNamesAsync(order);
        _ = LoadProductVariantsAsync(order);
    }

    /// <summary>2026-11-26: items[].bargain заказа бота-продавца; у обычной строки null.</summary>
    public static string? BargainNote(SiteOrderItem item)
    {
        if (item.Bargain is not { } b)
            return null;
        var agreed = Money(b.AgreedPrice);
        var list = Money(b.ListPrice);
        var discount = NurMarketKassa.Services.MoneyText.Weight(b.DiscountPercent, "0.#");
        return Tr.T($"Цена по торгу: {agreed} сом (в списке {list} сом, скидка {discount} %)",
            $"Соодалашуу баасы: {agreed} сом (тизмеде {list} сом, арзандатуу {discount} %)",
            $"Bargained price: {agreed} som (list price {list} som, discount {discount} %)",
            $"Pazarlık fiyatı: {agreed} som (liste fiyatı {list} som, indirim {discount} %)",
            $"Savdolashilgan narx: {agreed} so'm (ro'yxatda {list} so'm, chegirma {discount} %)");
    }

    /// <summary>2026-10-22 (витрина одежды): строка с размером — «Размер L, Белый · на складе: 3»; без размера у товара с
    /// размерами — предупреждение (витрина NurCRM пока не даёт выбрать размер, его надо уточнить у покупателя).</summary>
    private static (string Text, bool Warning)? VariantNote(SiteOrderItem item)
    {
        ProductVariants.TryGetValue(item.ProductId, out var variants);
        if (item.VariantText.Length > 0 || !string.IsNullOrWhiteSpace(item.VariantId))
        {
            var text = Tr.T("Размер/цвет: ", "Өлчөм/түс: ", "Size/color: ", "Beden/renk: ", "O'lcham/rang: ")
                       + (item.VariantText.Length > 0 ? item.VariantText : "—");
            var v = variants?.FirstOrDefault(x => string.Equals(x.Id, item.VariantId, StringComparison.OrdinalIgnoreCase));
            if (v is not null)
                text += Tr.T(" · на складе: ", " · кампада: ", " · in stock: ", " · stokta: ", " · omborda: ") + Qty(v.Quantity);
            return (text, false);
        }

        if (variants is { Count: > 0 } && variants.Any(x => x.IsActive))
            return (Tr.T("Размер и цвет не указаны — уточните у покупателя",
                "Өлчөмү жана түсү көрсөтүлгөн эмес — кардардан тактаңыз",
                "Size and color not specified — check with the customer",
                "Beden ve renk belirtilmemiş — müşteriye sorun",
                "O'lcham va rang ko'rsatilmagan — xaridordan aniqlang"), true);
        return null;
    }

    private async Task LoadProductVariantsAsync(SiteOrder order)
    {
        var missing = order.Items
            .Where(i => i.ProductId.Length > 0 && !ProductVariants.ContainsKey(i.ProductId) && _variantsLoading.Add(i.ProductId))
            .Select(i => i.ProductId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count == 0)
            return;

        var changed = false;
        foreach (var id in missing)
        {
            try
            {
                var list = await ProductVariantCache.GetAsync(id, TimeSpan.FromSeconds(8)).ConfigureAwait(true);
                if (_lifetime.IsCancellationRequested)
                    return;
                if (list is not null)
                {
                    ProductVariants[id] = list;
                    changed |= list.Count > 0;
                }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Заказы с сайта: размеры товара {id} не получены: {ex.Message}", "SHOWCASE");
            }
            finally
            {
                _variantsLoading.Remove(id);
            }
        }

        if (changed && string.Equals(_selectedId, order.Id, StringComparison.OrdinalIgnoreCase))
            RenderDetail();
    }

    private Control BuildItemsTable(SiteOrder order)
    {
        var box = new StackPanel { Spacing = 0, Margin = new Thickness(0, 8, 0, 0) };
        var caption = new TextBlock
        {
            Text = Tr.T("Товары", "Товарлар", "Items", "Ürünler", "Mahsulotlar"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };
        UseBrush(caption, TextBlock.ForegroundProperty, "BrushText");
        box.Children.Add(caption);

        const string columns = "*,90,120,130";
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), Margin = new Thickness(0, 0, 0, 6) };
        AddCell(header, 0, Tr.T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), soft: true);
        AddCell(header, 1, Tr.T("Кол-во", "Саны", "Qty", "Adet", "Soni"), soft: true, right: true);
        AddCell(header, 2, Tr.T("Цена", "Баасы", "Price", "Fiyat", "Narx"), soft: true, right: true);
        AddCell(header, 3, Tr.T("Сумма", "Сумма", "Amount", "Tutar", "Summa"), soft: true, right: true);
        box.Children.Add(header);

        if (order.Items.Count == 0)
        {
            box.Children.Add(new TextBlock { Text = Tr.T("Строк товаров нет", "Товар саптары жок", "No item lines", "Ürün satırı yok", "Mahsulot qatorlari yo'q"), Classes = { "soft" } });
            return box;
        }

        foreach (var item in order.Items)
        {
            var line = new Border { Padding = new Thickness(0, 7), BorderThickness = new Thickness(0, 1, 0, 0) };
            UseBrush(line, Border.BorderBrushProperty, "BrushBorder");
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
            AddCell(grid, 0, ItemName(item));
            // 2026-10-22 (витрина одежды): под названием — остаток выбранного размера или «размер не указан».
            if (VariantNote(item) is { } note)
            {
                var name = (TextBlock)grid.Children[^1];
                grid.Children.Remove(name);
                var nameBox = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                nameBox.Children.Add(name);
                var noteText = new TextBlock { Text = note.Text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
                UseBrush(noteText, TextBlock.ForegroundProperty, note.Warning ? "BrushWarning" : "BrushTextSoft");
                nameBox.Children.Add(noteText);
                grid.Children.Add(nameBox);
            }
            AddCell(grid, 1, Qty(item.Quantity), right: true);
            AddCell(grid, 2, Money(item.Price), right: true);
            AddCell(grid, 3, Money(item.Total), right: true, bold: true);
            line.Child = grid;
            box.Children.Add(line);
            // 2026-11-26 (торг бота-продавца, Ф2): строка заказа по цене торга — «Цена по торгу: X (в списке Y, скидка Z %)».
            if (BargainNote(item) is { } bargainText)
            {
                var bargainLine = new TextBlock { Text = bargainText, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7) };
                UseBrush(bargainLine, TextBlock.ForegroundProperty, "BrushTextSoft");
                box.Children.Add(bargainLine);
            }
        }

        var totalLine = new Border { Padding = new Thickness(0, 9, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        UseBrush(totalLine, Border.BorderBrushProperty, "BrushBorder");
        var total = new TextBlock
        {
            Text = Tr.T($"Итого: {Qty(order.TotalQuantity)} шт. · {Money(order.Total)} сом",
                $"Жыйынтык: {Qty(order.TotalQuantity)} даана · {Money(order.Total)} сом",
                $"Total: {Qty(order.TotalQuantity)} pcs · {Money(order.Total)} som",
                $"Toplam: {Qty(order.TotalQuantity)} adet · {Money(order.Total)} som",
                $"Jami: {Qty(order.TotalQuantity)} dona · {Money(order.Total)} so'm"),
            FontSize = 15,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        UseBrush(total, TextBlock.ForegroundProperty, "BrushText");
        totalLine.Child = total;
        box.Children.Add(totalLine);
        return box;
    }

    private void AddCell(Grid grid, int column, string text, bool soft = false, bool right = false, bool bold = false)
    {
        var cell = new TextBlock
        {
            Text = text,
            FontSize = soft ? 12 : 13.5,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
            TextWrapping = column == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Margin = new Thickness(column == 0 ? 0 : 8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        UseBrush(cell, TextBlock.ForegroundProperty, soft ? "BrushTextSoft" : "BrushText");
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    private Control? PhoneButtons(string phone)
    {
        var digits = ShowcaseApiService.WhatsAppDigits(phone);
        if (digits.Length < 9)
            return null;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        // 2026-10-19, этап О10: маленькие кнопки обводкой (класс period), не серые залитые.
        var wa = new Button { Content = "WhatsApp", Padding = new Thickness(10, 3), FontSize = 12, MinHeight = 28, Margin = new Thickness(0), Classes = { "period" } };
        ToolTip.SetTip(wa, Tr.T("Написать покупателю в WhatsApp", "Кардарга WhatsApp'та жазуу", "Message the customer on WhatsApp", "Müşteriye WhatsApp'tan yaz", "Xaridorga WhatsApp'da yozish"));
        wa.Click += (_, _) => OpenUrl("https://wa.me/" + digits);
        panel.Children.Add(wa);
        var copy = new Button { Content = Tr.T("Копировать", "Көчүрүү", "Copy", "Kopyala", "Nusxalash"), Padding = new Thickness(10, 3), FontSize = 12, MinHeight = 28, Margin = new Thickness(0), Classes = { "period" } };
        copy.Click += async (_, _) => await CopyAsync(phone).ConfigureAwait(true);
        panel.Children.Add(copy);
        return panel;
    }

    // 2026-10-20 (живой аудит: «Комментарий: Заказ через телеграм-бота», а «Источник: Сайт (витрина)»): наш Телеграм-бот
    // оформляет заказ через публичный адрес витрины (ShowcaseApiService, delivery pickup), и сервер пишет ему source «showcase».
    // Отличить можно только по комментарию, который ставит сам бот: «Заказ через телеграм-бота» или «Телеграм-бот: …».
    private static bool IsBotComment(string? comment)
    {
        var c = (comment ?? "").Trim();
        return c.StartsWith("Заказ через телеграм-бота", StringComparison.OrdinalIgnoreCase) || c.StartsWith("Телеграм-бот:", StringComparison.OrdinalIgnoreCase);
    }

    private static string? SourceText(string? source, string? comment)
    {
        if (IsBotComment(comment))
        {
            var s = (source ?? "").Trim().ToLowerInvariant();
            if (s is "" or "showcase" or "site" or "website" or "web")
                return SourceText("telegram");
        }
        return SourceText(source);
    }

    /// <summary>2026-10-19, этап О10 (аудит: в карточке «Источник: showcase» — слово сервера): откуда заказ — простыми словами.</summary>
    private static string? SourceText(string? source) => (source ?? "").Trim().ToLowerInvariant() switch
    {
        "" => null,
        "showcase" or "site" or "website" or "web" => Tr.T("Сайт (витрина)", "Сайт (витрина)", "Website (showcase)", "Web sitesi (vitrin)", "Sayt (vitrina)"),
        "telegram" or "telegram_bot" or "bot" or "tg" => Tr.T("Телеграм-бот", "Телеграм-бот", "Telegram bot", "Telegram botu", "Telegram bot"),
        "app" or "mobile" or "nurcrm_app" => Tr.T("Приложение NurCRM", "NurCRM тиркемеси", "NurCRM app", "NurCRM uygulaması", "NurCRM ilovasi"),
        "crm" or "manual" => Tr.T("Добавлен в NurCRM", "NurCRMге кошулган", "Added in NurCRM", "NurCRM'de eklendi", "NurCRMda qo'shilgan"),
        _ => source,
    };

    /// <summary>2026-10-20 (живой аудит: «Получение: pickup» — слово сервера): способ получения — простыми словами на языке программы.</summary>
    /// <summary>2026-11-08 (п.38): пометка заказа с примеркой в магазине. Для ready — подсказка кассиру «подготовьте до…» (сервер ready не отменяет);
    /// для new/accepted — предупреждение об автоотмене после срока; закрытый заказ — без подсказок.</summary>
    internal static string? TryOnNote(SiteOrder order)
    {
        if (!order.IsTryOn)
            return null;
        var until = order.HoldUntil is { } h ? h.LocalDateTime.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) : null;
        var head = until == null
            ? Tr.T("Примерка в магазине — товар в резерве, доставка 0.", "Дүкөндө кийип көрүү — товар резервде, жеткирүү 0.",
                "Try on in the store — the item is on hold, delivery 0.", "Mağazada deneme — ürün rezervde, teslimat 0.",
                "Do'konda kiyib ko'rish — mahsulot zaxirada, yetkazish 0.")
            : Tr.T($"Примерка в магазине — товар в резерве до {until}.", $"Дүкөндө кийип көрүү — товар {until} чейин резервде.",
                $"Try on in the store — the item is on hold until {until}.", $"Mağazada deneme — ürün {until} tarihine kadar rezervde.",
                $"Do'konda kiyib ko'rish — mahsulot {until} gacha zaxirada.");
        if (until == null || ShowcaseApiService.IsFinished(order.Status))
            return head;
        return order.Status == ShowcaseApiService.StatusReady
            ? head + " " + Tr.T($"Подготовьте товар до {until}.", $"Товарды {until} чейин даярдаңыз.", $"Have the item ready by {until}.", $"Ürünü {until} tarihine kadar hazırlayın.", $"Mahsulotni {until} gacha tayyorlang.")
            : head + " " + Tr.T("Если не принять и не подготовить до этого времени, сервер отменит заказ сам (проверка раз в 10 минут); «Готов» не отменяется.",
                "Ушул убакытка чейин кабыл албасаңыз же даярдабасаңыз, сервер заказды өзү жокко чыгарат (10 мүнөт сайын текшерет); «Даяр» жокко чыгарылбайт.",
                "If not accepted and prepared by then, the server cancels the order itself (checked every 10 minutes); “Ready” is not canceled.",
                "O zamana kadar kabul edilip hazırlanmazsa sunucu siparişi kendisi iptal eder (10 dakikada bir kontrol); «Hazır» iptal edilmez.",
                "Shu vaqtgacha qabul qilinmasa va tayyorlanmasa, server buyurtmani o'zi bekor qiladi (har 10 daqiqada tekshiradi); «Tayyor» bekor qilinmaydi.");
    }

    private static string? DeliveryText(string? delivery) => (delivery ?? "").Trim().ToLowerInvariant() switch
    {
        "" => null,
        "pickup" or "self_pickup" or "self-pickup" or "selfpickup" or "self" => Tr.T("Самовывоз", "Өзү алып кетүү", "Pickup", "Gel-al", "Olib ketish"),
        "try_on" => Tr.T("Примерка в магазине", "Дүкөндө кийип көрүү", "Try on in the store", "Mağazada deneme", "Do'konda kiyib ko'rish"),
        "delivery" or "courier" or "shipping" => Tr.T("Доставка", "Жеткирүү", "Delivery", "Teslimat", "Yetkazib berish"),
        _ => delivery,
    };

    private static IEnumerable<(string Text, string Status, bool Accent)> ActionsFor(string status)
    {
        var accept = Tr.T("Принять в работу", "Ишке алуу", "Accept", "İşleme al", "Ishga qabul qilish");
        var complete = Tr.T("Завершить", "Аяктоо", "Complete", "Tamamla", "Yakunlash");
        // 2026-10-05: заказы витрины — new → accepted → ready → done, или canceled (вернуть статус назад сервер не даёт).
        var ready = Tr.T("Готов к выдаче", "Берүүгө даяр", "Ready for pickup", "Teslime hazır", "Berishga tayyor");
        var done = Tr.T("Выдан покупателю", "Кардарга берилди", "Handed over", "Müşteriye teslim edildi", "Xaridorga berildi");
        var cancel = Tr.T("Отменить заказ", "Заказды жокко чыгаруу", "Cancel order", "Siparişi iptal et", "Buyurtmani bekor qilish");
        switch (status)
        {
            case ShowcaseApiService.StatusNew:
                yield return (accept, ShowcaseApiService.StatusAccepted, true);
                yield return (cancel, ShowcaseApiService.StatusCanceled, false);
                break;
            case ShowcaseApiService.StatusAccepted:
                yield return (ready, ShowcaseApiService.StatusReady, true);
                yield return (done, ShowcaseApiService.StatusDone, false);
                yield return (cancel, ShowcaseApiService.StatusCanceled, false);
                break;
            case ShowcaseApiService.StatusReady:
                yield return (done, ShowcaseApiService.StatusDone, true);
                yield return (cancel, ShowcaseApiService.StatusCanceled, false);
                break;
            case ShowcaseApiService.StatusDone:
            case ShowcaseApiService.StatusCanceled:
                break;
            case ShowcaseApiService.StatusPending:
                yield return (complete, ShowcaseApiService.StatusCompleted, true);
                yield return (Tr.T("Вернуть в новые", "Жаңыларга кайтаруу", "Back to new", "Yeniye geri al", "Yangilarga qaytarish"), ShowcaseApiService.StatusNew, false);
                break;
            case ShowcaseApiService.StatusCompleted:
                yield return (Tr.T("Вернуть в работу", "Ишке кайтаруу", "Back to in progress", "İşleme geri al", "Ishga qaytarish"), ShowcaseApiService.StatusPending, false);
                break;
            default:
                // Статус, которого нет в схеме сервера, — «Принять» и «Отменить».
                yield return (accept, ShowcaseApiService.StatusAccepted, true);
                yield return (cancel, ShowcaseApiService.StatusCanceled, false);
                break;
        }
    }

    private async Task ChangeStatusAsync(SiteOrder order, string status)
    {
        if (_busy)
            return;
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, NurMarketKassa.Services.FuncRights.ManageOnlineOrders))
            return;
        _busy = true;
        RenderDetail();
        ShowNotice(null, true);
        try
        {
            var updated = await _api.SetOrderStatusAsync(order.Id, status, _lifetime.Token).ConfigureAwait(true);
            var index = _orders.FindIndex(o => string.Equals(o.Id, order.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                _orders[index] = updated;
            ShowcaseApiService.PublishNewOrdersCount(_orders.Count(o => o.IsNew));
            ShowNotice(Tr.T($"Заказ {NumberText(updated)}: «{StatusLabel(updated.Status)}»", $"Буйрутма {NumberText(updated)}: «{StatusLabel(updated.Status)}»",
                $"Order {NumberText(updated)}: “{StatusLabel(updated.Status)}”", $"Sipariş {NumberText(updated)}: «{StatusLabel(updated.Status)}»",
                $"Buyurtma {NumberText(updated)}: «{StatusLabel(updated.Status)}»"), success: true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            ShowNotice(Tr.T("Этого заказа на сервере уже нет — список обновлён.", "Бул заказ серверде жок — тизме жаңыртылды.",
                "This order is no longer on the server — the list has been refreshed.", "Bu sipariş artık sunucuda yok — liste yenilendi.",
                "Bu buyurtma serverda endi yo'q — ro'yxat yangilandi."), success: false);
            _busy = false;
            await ReloadAsync(manual: true).ConfigureAwait(true);
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Заказ {order.Id}: статус не сменён: {ex.Message}", "SHOWCASE");
            ShowNotice(Tr.T("Статус не сменён", "Статус өзгөргөн жок", "Status not changed", "Durum değiştirilmedi", "Holat o'zgarmadi")
                       + ": " + (IsNoConnection(ex)
                           ? Tr.T("нет связи с сервером", "сервер менен байланыш жок", "no connection to the server", "sunucuyla bağlantı yok", "server bilan aloqa yo'q")
                           : NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)), success: false);
        }
        finally
        {
            _busy = false;
        }

        RenderFilters();
        RenderList();
        RenderDetail();
    }

    private async Task LoadProductNamesAsync(SiteOrder order)
    {
        var missing = order.Items
            .Where(i => string.IsNullOrWhiteSpace(i.Name) && i.ProductId.Length > 0 && !ProductNames.ContainsKey(i.ProductId) && _namesLoading.Add(i.ProductId))
            .Select(i => i.ProductId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count == 0)
            return;

        var changed = false;
        foreach (var id in missing)
        {
            try
            {
                // Сначала каталог программы (без запроса), потом карточка товара на сервере.
                var local = LocalProductRepository.Instance.TryGetTileById(id)?.Title;
                if (!string.IsNullOrWhiteSpace(local))
                {
                    ProductNames[id] = local;
                    changed = true;
                    continue;
                }

                var detail = await ApiThrottle.RunBulkAsync(() => App.CatalogApi.ProductsDetailAsync(id, _lifetime.Token), _lifetime.Token).ConfigureAwait(true);
                if (detail is { } d && d.TryGetProperty("name", out var name) && name.ValueKind == System.Text.Json.JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(name.GetString()))
                {
                    ProductNames[id] = name.GetString()!;
                    changed = true;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Заказы с сайта: название товара {id} не получено: {ex.Message}", "SHOWCASE");
            }
            finally
            {
                _namesLoading.Remove(id);
            }
        }

        if (changed && string.Equals(_selectedId, order.Id, StringComparison.OrdinalIgnoreCase))
            RenderDetail();
    }

    private static string ItemName(SiteOrderItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Name))
            return item.Name!;
        if (ProductNames.TryGetValue(item.ProductId, out var name))
            return item.VariantText.Length > 0 ? $"{name} ({item.VariantText})" : name; // 2026-10-22 (витрина одежды)
        return ReadableNames.ProductById(item.ProductId); // 2026-12-05: название из каталога или «Товар без названия», не обрезок служебного кода
    }

    private void RenderUpdated()
    {
        if (_offline)
        {
            UseBrush(LiveDot, Shape.FillProperty, "BrushWarning");
            UpdatedText.Text = _lastSuccess is { } at
                ? Tr.T($"Сервер недоступен · данные на {at:HH:mm}", $"Сервер жеткиликсиз · маалымат {at:HH:mm} боюнча", $"Server unavailable · data as of {at:HH:mm}",
                    $"Sunucu kullanılamıyor · veriler {at:HH:mm} itibarıyla", $"Server mavjud emas · ma'lumotlar {at:HH:mm} holatiga ko'ra")
                : Tr.T("Сервер недоступен", "Сервер жеткиликсиз", "The server is unavailable", "Sunucu kullanılamıyor", "Server mavjud emas");
            return;
        }

        UseBrush(LiveDot, Shape.FillProperty, _accessError != null ? "BrushWarning" : "BrushSuccess");
        UpdatedText.Text = _lastSuccess is { } now
            ? Tr.T($"Обновлено в {now:HH:mm}", $"{now:HH:mm} жаңыртылды", $"Updated at {now:HH:mm}", $"Güncellendi: {now:HH:mm}", $"Yangilandi: {now:HH:mm}")
            : "";
    }

    private void ShowNotice(string? message, bool success)
    {
        NoticeBox.IsVisible = !string.IsNullOrWhiteSpace(message);
        NoticeText.Text = message ?? "";
        NoticeBanner.Apply(NoticeBox, NoticeText, success);
    }

    // ------------------------------------------------------------------ кнопки

    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await ReloadAsync(manual: true).ConfigureAwait(true);

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void Filter_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string filter })
            return;
        if (filter.StartsWith("origin:", StringComparison.Ordinal)) // 2026-11-01 (ИИ-3): чипы «Откуда»
        {
            var origin = filter["origin:".Length..];
            if (origin == _origin)
                return;
            _origin = origin;
            RenderFilters();
            RenderList();
            return;
        }
        if (filter == _filter)
            return;
        _filter = filter;
        RenderFilters();
        RenderList();
    }

    private void OpenShowcase_Click(object? sender, RoutedEventArgs e)
    {
        if (_settings is { Slug.Length: > 0 } s)
            OpenUrl(ShowcaseApiService.CatalogUrl(s.Slug));
    }

    // 2026-10-21: подчёркнутая ссылка на витрину открывает её, как «Открыть витрину» (пакет 4, п. 123).
    private void ShowcaseLink_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e) => OpenShowcase_Click(sender, e);

    private async void CopyLink_Click(object? sender, RoutedEventArgs e)
    {
        if (_settings is { Slug.Length: > 0 } s)
            await CopyAsync(ShowcaseApiService.CatalogUrl(s.Slug)).ConfigureAwait(true);
    }

    private void SiteSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (Owner is OwnerShellWindow shell)
        {
            shell.OpenSiteSettings();
            return;
        }

        // 2026-12-04 (этап 1): окно открывается и из кассы («Доп. функции») — настройки витрины требуют того же права, что и там.
        var permissions = App.AppHost?.Services.GetService(typeof(NurMarketKassa.Core.Contracts.IPermissionService)) as NurMarketKassa.Core.Contracts.IPermissionService;
        if (permissions is not null && !permissions.HasPermission(NurMarketKassa.Core.Contracts.PosPermissions.ViewSettings))
        {
            _ = Views.Dialogs.PosAlertDialog.ShowAsync(this, Tr.T("Маркетплейс", "Маркетплейс", "Marketplace", "Pazaryeri", "Marketpleys"), // 2026-12-11: пункта «Доп. функции» больше нет — заголовок «Маркетплейс»
                PermissionService.DeniedMessage(permissions, NurMarketKassa.Core.Contracts.PosPermissions.ViewSettings), Views.Dialogs.PosAlertKind.Warning);
            return;
        }

        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, NurMarketKassa.Services.FuncRights.ManageSite))
            return;
        new SiteSettingsWindow().Show(this);
    }

    private async Task CopyAsync(string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text).ConfigureAwait(true);
                ShowNotice(Tr.T($"Скопировано: {text}", $"Көчүрүлдү: {text}", $"Copied: {text}", $"Kopyalandı: {text}", $"Nusxalandi: {text}"), success: true);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Заказы с сайта: не скопировано: {ex.Message}", "SHOWCASE");
        }
    }

    // ------------------------------------------------------------------ помощники

    internal static void OpenUrl(string url)
    {
        // 2026-11-06: В4 А5-05 — общий запуск ссылки (на Android — Intent).
        if (!PlatformLauncher.OpenUrl(url))
            PosLogger.Log($"Не открылась ссылка {url}", "WARNING");
    }

    /// <summary>401 — вход в NurCRM больше не действует (а не «нет права»).</summary>
    // 2026-11-06: срок входа в NurCRM — 7 суток от входа по паролю (ответ Умара), а не «вошли с другого устройства»; совет «Выйти» убран — окно «Войти» покажет приложение.
    internal static string SessionEndedText => Tr.T(
        "Срок входа в NurCRM истёк. Войдите заново.",
        "NurCRM кирүүсүнүн мөөнөтү бүттү. Кайра кириңиз.",
        "Your NurCRM sign-in has expired. Please sign in again.",
        "NurCRM oturumunuzun süresi doldu. Lütfen yeniden giriş yapın.",
        "NurCRM kirish muddati tugadi. Qaytadan kiring.");

    /// <summary>Нет связи (а не отказ сервера): сеть, тайм-аут, 5xx.</summary>
    internal static bool IsNoConnection(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or TimeoutException
        || ex is ApiException { StatusCode: null or >= 500 };

    private static string NumberText(SiteOrder order) =>
        order.OrderNumber.Length == 0 ? "—" : order.OrderNumber.StartsWith('№') ? order.OrderNumber : "№" + order.OrderNumber;

    private static string OrderDateText(SiteOrder order)
    {
        if (DateTime.TryParseExact(order.DateOrdered, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        return order.CreatedAt?.LocalDateTime.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? order.DateOrdered;
    }

    internal static string StatusLabel(string status) => status switch
    {
        ShowcaseApiService.StatusNew => Tr.T("Новый", "Жаңы", "New", "Yeni", "Yangi"),
        ShowcaseApiService.StatusPending => Tr.T("В процессе", "Иштелүүдө", "In progress", "İşlemde", "Jarayonda"),
        ShowcaseApiService.StatusCompleted => Tr.T("Завершён", "Аякталды", "Completed", "Tamamlandı", "Yakunlangan"),
        ShowcaseApiService.StatusAccepted => Tr.T("Принят", "Кабыл алынды", "Accepted", "Kabul edildi", "Qabul qilindi"),
        ShowcaseApiService.StatusReady => Tr.T("Готов к выдаче", "Берүүгө даяр", "Ready", "Hazır", "Tayyor"),
        ShowcaseApiService.StatusDone => Tr.T("Выдан", "Берилди", "Handed over", "Teslim edildi", "Berildi"),
        ShowcaseApiService.StatusCanceled => Tr.T("Отменён", "Жокко чыгарылды", "Canceled", "İptal edildi", "Bekor qilindi"),
        "" => "—",
        var other => other,
    };

    private Border StatusPill(string status) => status switch
    {
        // Текст — обычным цветом темы: акцентный на светло-акцентном фоне почти не читался (жёлтый/синий).
        ShowcaseApiService.StatusNew => Pill(StatusLabel(status), "BrushAccentSoft", "BrushText"),
        ShowcaseApiService.StatusPending => Pill(StatusLabel(status), "BrushWarningSoft", "BrushWarning"),
        ShowcaseApiService.StatusCompleted => Pill(StatusLabel(status), "BrushSuccessSoft", "BrushSuccess"),
        ShowcaseApiService.StatusAccepted or ShowcaseApiService.StatusReady => Pill(StatusLabel(status), "BrushWarningSoft", "BrushWarning"),
        ShowcaseApiService.StatusDone => Pill(StatusLabel(status), "BrushSuccessSoft", "BrushSuccess"),
        ShowcaseApiService.StatusCanceled => Pill(StatusLabel(status), "BrushDangerSoft", "BrushDanger"),
        _ => Pill(StatusLabel(status), "BrushInputAlt", "BrushTextSoft"),
    };

    private Border Pill(string text, string backgroundKey, string foregroundKey)
    {
        var pill = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center };
        UseBrush(pill, Border.BackgroundProperty, backgroundKey);
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold };
        UseBrush(label, TextBlock.ForegroundProperty, foregroundKey);
        pill.Child = label;
        return pill;
    }

    private static string Som => Tr.T("сом", "сом", "som", "som", "so'm");

    /// <summary>Сумма без «,00» у целых: 1 250 и 1 250,50.</summary>
    internal static string Money(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.005 ? value.ToString("N0", Ru) : value.ToString("N2", Ru);

    private static string Qty(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.0005 ? value.ToString("N0", Ru) : value.ToString("0.###", Ru);

    /// <summary>Цвет из темы с подпиской — перекрашивается при смене светлой/тёмной темы.</summary>
    /// <remarks>2026-11-01 (Н2-03, как Н-01 в «Сводке»): подписка — от самого элемента, а не от долгоживущего окна. Раньше окно держало
    /// ссылку на каждую строку списка, пересобираемого каждые 30 с, и пересобранные элементы не освобождались до закрытия окна.</remarks>
    private void UseBrush(AvaloniaObject target, AvaloniaProperty property, string resourceKey)
    {
        StyledElement host = target is Control own ? own : this;
        target.Bind(property, host.GetResourceObservable(resourceKey));
    }
}
