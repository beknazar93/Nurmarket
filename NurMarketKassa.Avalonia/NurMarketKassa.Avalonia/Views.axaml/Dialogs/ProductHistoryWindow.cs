using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-05, «История товара» (сравнение с UMAG, п. 1 и 2): окно из карточки товара и из меню «⋯» склада — касса и программа владельца.
/// «Изменения» — журнал сервера «было → стало»: что, кто, когда, откуда; «Движение» и «Продажи по месяцам» — в ProductHistoryWindow.Movements.cs.
/// Только чтение (GET), страницами по кнопке «Показать ещё».
/// Закупку, наценку и поставщика видит только тот, кому они показаны в карточке товара (<see cref="WarehouseWindow.RevisionShowPurchase"/>).</summary>
public sealed partial class ProductHistoryWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private readonly string _productId;
    private readonly string _unit;
    private readonly bool _money;
    private readonly IProductHistorySource? _source;
    private readonly Func<string?> _unavailable;
    private readonly Dictionary<ProductHistoryRef, IReadOnlyDictionary<string, string>> _names = new();
    private readonly Grid _body = new() { MinHeight = 300 };

    private readonly Feed<ProductChange> _changes = new();
    private readonly HashSet<string> _expanded = new();
    private readonly HistoryPane _changesPane = new("History");

    /// <summary>Загрузка страницами: что уже получено и что сейчас происходит.</summary>
    private sealed class Feed<TRow>
    {
        public readonly List<TRow> Rows = new();
        public int Page;
        public int Received;
        public int Count = -1;
        public bool More;
        public bool Loaded;
        public bool Loading;
        public string? Error;
        public CancellationTokenSource Cts = new();

        /// <summary>Начать заново; идущая загрузка отменяется и в список уже не попадёт.</summary>
        public void Reset()
        {
            Cts.Cancel();
            Cts = new CancellationTokenSource();
            Rows.Clear();
            Page = 0;
            Received = 0;
            Count = -1;
            More = Loaded = Loading = false;
            Error = null;
        }

        public void Take(ProductHistoryPage<TRow> page)
        {
            More = page.HasMore(Received);
            Received += page.Received;
            Count = page.Count;
            Page++;
            Rows.AddRange(page.Rows);
            Loaded = true;
        }
    }

    /// <summary>Список вкладки: строка состояния, прокручиваемые карточки, «Повторить» и «Показать ещё».</summary>
    private sealed class HistoryPane : DockPanel
    {
        public readonly TextBlock Status = new() { FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        public readonly StackPanel List = new() { Spacing = 8, Margin = new Thickness(0, 0, 14, 0) };
        public readonly Button More;
        public readonly Button Retry;
        public readonly TextBlock Footnote = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 14, 4), IsVisible = false };

        public HistoryPane(string name)
        {
            Name = name + "Pane";
            More = SectionCards.Secondary(T("Показать ещё", "Дагы көрсөтүү", "Show more", "Daha fazla göster", "Yana ko'rsatish"));
            More.Name = name + "More";
            Retry = SectionCards.Secondary(T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish"));
            Retry.Name = name + "Retry";
            foreach (var b in new[] { More, Retry })
            {
                b.MinHeight = 44;
                b.HorizontalAlignment = HorizontalAlignment.Center;
                b.IsVisible = false;
                b.Margin = new Thickness(0, 4, 0, 4);
            }
            Status.Bind(TextBlock.ForegroundProperty, Status.GetResourceObservable("BrushTextSoft"));
            Footnote.Bind(TextBlock.ForegroundProperty, Footnote.GetResourceObservable("BrushTextSoft"));
            SetDock(Status, Dock.Top);
            Children.Add(Status);
            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new StackPanel { Children = { List, Retry, More, Footnote } },
            };
            Children.Add(scroll);
        }

        /// <summary>Отбор над списком (не прокручивается).</summary>
        public void AddHeader(Control header)
        {
            SetDock(header, Dock.Top);
            Children.Insert(0, header);
        }

        public void Say(string? text)
        {
            Status.Text = text ?? "";
            Status.IsVisible = !string.IsNullOrEmpty(text);
        }
    }

    public ProductHistoryWindow(string productId, string productName, string unit, bool showMoney, IProductHistorySource? source, Func<string?>? unavailable = null)
    {
        _productId = productId;
        _unit = string.IsNullOrWhiteSpace(unit) ? T("шт", "даана", "pcs", "adet", "dona") : unit;
        _money = showMoney;
        _source = source;
        _unavailable = unavailable ?? (() => null);

        Title = T("История товара", "Товардын тарыхы", "Product history", "Ürün geçmişi", "Mahsulot tarixi");
        SectionCards.AsModal(this, 760);

        var refresh = SectionCards.Secondary(T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        refresh.Name = "HistoryRefresh";
        refresh.Click += (_, _) => Reload();
        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close();

        _changesPane.More.Click += (_, _) => Pending = LoadChangesAsync();
        _changesPane.Retry.Click += (_, _) => Pending = LoadChangesAsync();
        SetupMovements();

        var shell = SectionCards.Shell(Title, productName, BuildContent(), SectionCards.Buttons(refresh, close));
        shell.ContentScroll = ScrollBarVisibility.Disabled;
        Content = shell;

        Opened += (_, _) => Pending = EnsureCurrentAsync();
        Closed += (_, _) =>
        {
            _changes.Cts.Cancel();
            _moves.Cts.Cancel();
            _sales.Cts.Cancel();
        };
    }

    private void Reload()
    {
        _changes.Reset();
        _moves.Reset();
        _sales.Reset();
        _serverMonths = null;
        _serverFilterOff = false;
        _names.Clear();
        Pending = EnsureCurrentAsync();
    }

    /// <summary>Идущая загрузка (для проверок окна).</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>Почему сервер сейчас не спросить; null — можно.</summary>
    private string? Blocked() => _unavailable() ?? (_source is null ? NoServerText() : null);

    internal static string NoServerText() => T("История товара хранится на сервере NurCRM — без подключения к серверу она недоступна.",
        "Товардын тарыхы NurCRM серверинде сакталат — серверге туташуусуз жеткиликсиз.",
        "Product history is kept on the NurCRM server — it is unavailable without a server connection.",
        "Ürün geçmişi NurCRM sunucusunda tutulur — sunucu bağlantısı olmadan kullanılamaz.",
        "Mahsulot tarixi NurCRM serverida saqlanadi — serverga ulanmasdan mavjud emas.");

    public static string OfflineText() => T("Нет связи с сервером. История товара хранится на сервере NurCRM — проверьте интернет и нажмите «Повторить».",
        "Сервер менен байланыш жок. Товардын тарыхы NurCRM серверинде — интернетти текшерип, «Кайталоо» басыңыз.",
        "No connection to the server. Product history is kept on the NurCRM server — check the internet and press “Retry”.",
        "Sunucu bağlantısı yok. Ürün geçmişi NurCRM sunucusunda — interneti kontrol edip «Tekrar dene»ye basın.",
        "Server bilan aloqa yo'q. Mahsulot tarixi NurCRM serverida — internetni tekshirib, «Qayta urinish»ni bosing.");

    internal static string ErrorTextFor(Exception ex) => ex switch
    {
        ApiException { StatusCode: 404 or 405 } => T("Сервер не отдал этот журнал: товара нет на сервере или сервер этого пока не умеет.",
            "Сервер бул журналды берген жок: товар серверде жок же сервер муну азырынча билбейт.",
            "The server didn't return this log: the product isn't on the server, or the server doesn't support it yet.",
            "Sunucu bu günlüğü vermedi: ürün sunucuda yok veya sunucu bunu henüz desteklemiyor.",
            "Server bu jurnalni bermadi: mahsulot serverda yo'q yoki server buni hali qo'llamaydi."),
        OperationCanceledException => ServerAnswerWait.SlowMessage,
        _ => ServerOutageMonitor.FriendlyError(ex),
    };

    // ------------------------------------------------------------------ изменения

    private async Task LoadChangesAsync()
    {
        var feed = _changes;
        if (feed.Loading)
            return;
        if (Blocked() is { } reason)
        {
            feed.Error = reason;
            RenderChanges();
            return;
        }

        var token = feed.Cts.Token;
        feed.Loading = true;
        feed.Error = null;
        RenderChanges();
        try
        {
            // Тем, кто не видит закупку, страница может состоять из одних скрытых правок — тогда сразу берём следующую (не больше пяти за нажатие).
            var visibleBefore = feed.Rows.Count(c => ProductHistoryText.IsVisible(c, _money));
            for (var i = 0; i < 5; i++)
            {
                var next = feed.Page + 1;
                var page = await Task.Run(() => _source!.ChangesAsync(_productId, next, token), token).ConfigureAwait(true);
                if (token.IsCancellationRequested)
                    return;
                var known = feed.Rows.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
                feed.Take(page with { Rows = page.Rows.Where(c => !known.Contains(c.Id)).ToList() }); // новая правка сдвинула страницы — повторы не показываем
                await LoadNamesAsync(page.Rows, token).ConfigureAwait(true);
                if (token.IsCancellationRequested || !feed.More || feed.Rows.Count(c => ProductHistoryText.IsVisible(c, _money)) > visibleBefore)
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"История товара {_productId}: изменения не загружены — {ex.Message}", "WARNING");
            feed.Error = ErrorTextFor(ex);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                feed.Loading = false;
                RenderChanges();
            }
        }
    }

    /// <summary>Названия категорий, брендов и поставщиков вместо кодов; не загрузились — в строке «название не найдено».</summary>
    private async Task LoadNamesAsync(IReadOnlyList<ProductChange> rows, CancellationToken token)
    {
        foreach (var kind in ProductHistoryText.NeededRefs(rows, _money))
        {
            if (_names.ContainsKey(kind))
                continue;
            try
            {
                var names = await Task.Run(() => _source!.NamesAsync(kind, token), token).ConfigureAwait(true);
                _names[kind] = names;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
            {
                PosLogger.Log($"История товара: справочник {kind} не загружен — {ex.Message}", "WARNING");
            }
        }
    }

    private string? NameOf(ProductHistoryRef kind, string id) => _names.TryGetValue(kind, out var map) && map.TryGetValue(id, out var name) ? name : null;

    private void RenderChanges()
    {
        var feed = _changes;
        var pane = _changesPane;
        var visible = feed.Rows.Where(c => ProductHistoryText.IsVisible(c, _money)).ToList();
        pane.List.Children.Clear();
        foreach (var change in visible)
            pane.List.Children.Add(ChangeCard(change));

        pane.Say(feed.Error ?? (feed.Loading ? T("Загружаю журнал изменений…", "Өзгөртүүлөр журналы жүктөлүүдө…", "Loading the change log…", "Değişiklik günlüğü yükleniyor…", "O'zgarishlar jurnali yuklanmoqda…")
            : visible.Count == 0 && feed.Loaded ? T("Изменений в журнале нет.", "Журналда өзгөртүүлөр жок.", "The log has no changes.", "Günlükte değişiklik yok.", "Jurnalda o'zgarishlar yo'q.")
            : null));
        pane.Retry.IsVisible = feed.Error is not null;
        pane.More.IsVisible = feed.Error is null && !feed.Loading && feed.More;
        pane.Footnote.Text = T("Подробный журнал «было → стало» (все поля, удаления, откуда) сервер ведёт с 21.11.2026; раньше — только старые записи, иногда одна «Создан». Изменения остатка — на вкладке «Движение».",
            "«Мурда → азыр» толук журналын (бардык талаалар, өчүрүүлөр, кайдан) сервер 21.11.2026 баштап жүргүзөт; ага чейин — эски жазуулар гана, кээде бирөө: «Түзүлдү». Калдыктын өзгөрүшү — «Кыймыл» өтмөгүндө.",
            "The server keeps the detailed before → after log (all fields, deletions, source) since 21.11.2026; earlier there are only old records, sometimes just “Created”. Stock changes are on the “Movement” tab.",
            "Sunucu ayrıntılı «önce → sonra» günlüğünü (tüm alanlar, silmeler, kaynak) 21.11.2026 tarihinden beri tutar; öncesinde yalnızca eski kayıtlar vardır, bazen tek bir «Oluşturuldu». Stok değişiklikleri «Hareket» sekmesinde.",
            "Server batafsil «avval → keyin» jurnalini (barcha maydonlar, o'chirishlar, manba) 21.11.2026 dan yuritadi; undan oldin faqat eski yozuvlar bor, ba'zan bittagina «Yaratildi». Qoldiq o'zgarishlari — «Harakat» yorlig'ida.");
        pane.Footnote.IsVisible = feed.Loaded;
    }

    private Control ChangeCard(ProductChange c)
    {
        var body = new StackPanel { Spacing = 3 };
        body.Children.Add(Strong(c.At.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Ru) + " · " + ProductHistoryText.OpText(c.Op)));
        var meta = ProductHistoryText.Meta(c, _money);
        if (meta.Length > 0)
            body.Children.Add(Soft(meta));

        var lines = ProductHistoryText.Lines(c, _money, NameOf);
        if (c.Op == "delete" && lines.Count > 0)
            body.Children.Add(Soft(T("Данные на момент удаления:", "Өчүрүлгөн учурдагы маалымат:", "Data at the moment of deletion:", "Silinme anındaki veriler:", "O'chirish paytidagi ma'lumotlar:")));
        // Создание и удаление несут весь товар — сначала первые шесть полей.
        const int shortList = 6;
        var open = _expanded.Contains(c.Id);
        var snapshot = ProductHistoryApi.IsSnapshot(c.Op);
        foreach (var line in snapshot && !open ? lines.Take(shortList) : lines)
            body.Children.Add(Plain(line.Before is null ? $"{line.Label}: {line.After}" : $"{line.Label}: {line.Before} → {line.After}"));
        if (snapshot && lines.Count > shortList)
        {
            var toggle = SectionCards.Ghost(open ? T("▴ Свернуть", "▴ Жыйноо", "▴ Collapse", "▴ Daralt", "▴ Yig'ish")
                : T($"▾ Ещё {lines.Count - shortList}", $"▾ Дагы {lines.Count - shortList}", $"▾ {lines.Count - shortList} more", $"▾ {lines.Count - shortList} daha", $"▾ Yana {lines.Count - shortList}"));
            toggle.MinHeight = 44;
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Click += (_, _) =>
            {
                if (!_expanded.Remove(c.Id))
                    _expanded.Add(c.Id);
                RenderChanges();
            };
            body.Children.Add(toggle);
        }
        return SectionCards.Group(this, body);
    }

    private static TextBlock Text(string text, double size, string brush, FontWeight weight = FontWeight.Normal)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(brush));
        return t;
    }

    private static TextBlock Strong(string text) => Text(text, 14, "BrushText", FontWeight.SemiBold);
    private static TextBlock Plain(string text) => Text(text, 13.5, "BrushText");
    private static TextBlock Soft(string text) => Text(text, 12.5, "BrushTextSoft");

    // ------------------------------------------------------------------ открытие

    /// <summary>Кнопка «История товара» (карточка товара, меню «⋯» склада).</summary>
    public static string ButtonText => T("История товара", "Товардын тарыхы", "Product history", "Ürün geçmişi", "Mahsulot tarixi");

    /// <summary>Окно с данными сервера. Права — как у закупки в карточке товара.</summary>
    internal static ProductHistoryWindow ForProduct(string productId, string name, string unit)
    {
        var services = NurMarketKassa.AvaloniaHost.App.AppHost?.Services;
        var autonomous = services?.GetService<IAutonomousAuthService>() is { IsCurrentSessionAutonomous: true };
        var client = autonomous ? null : services?.GetService<NurMarketApiClient>();
        return new ProductHistoryWindow(productId, name, unit, WarehouseWindow.RevisionShowPurchase, client is null ? null : new ProductHistoryApi(client),
            () => !autonomous && (OfflineModeHelper.UseLocalOperations || OfflineModeHelper.IsServerOutage) ? OfflineText() : null);
    }
}
