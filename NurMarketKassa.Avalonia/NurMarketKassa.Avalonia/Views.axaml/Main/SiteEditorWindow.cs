using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-05, владелец (снимок витрины NBS): «где редактор сайта??». Раздел программы владельца «Редактор сайта»:
/// весь вид онлайн-витрины одним документом сервера NurCRM (ТЗ-BE-2026-05, п. 5–6): готовые стили, цвета, шрифт и форма,
/// шапка, главный блок, порядок разделов, категории, товары, карточка товара, корзина и заказ, подвал, SEO.
/// Правки уходят в черновик (PATCH showcase/design/draft/ через 0,8 с после изменения), справа — предпросмотр черновика
/// (preview-link), покупатели видят изменения только после «Опубликовать». Есть «Отменить изменения» и история версий.
/// Сервер пускает в редактор только компании с услугой «Онлайн витрина» (иначе 403 feature_disabled — ТЗ часть 12, п. 2.8):
/// тогда раздел показывает нынешний вид витрины (публичный адрес) только для просмотра и говорит, почему сохранять нельзя.
/// 2026-10-05, владелец: «создай несколько тем готовых для сайта как темы и редактор оставь» — сверху галерея «Темы сайта»
/// (Assets/SiteThemes: набор настроек, обложка главного блока, заглушка товара без фото, превью). Тема меняет весь вид, но не
/// тексты, телефон и товары магазина; после неё всё можно подправить ниже и опубликовать.</summary>
public sealed partial class SiteEditorWindow : Window, IOwnerSection, IOwnerSectionExit
{
    private const string DesignPath = "api/main/showcase/design/";

    private readonly NurMarketApiClient _api;
    private readonly Grid _root = new() { Margin = new Thickness(24, 16, 24, 20), RowDefinitions = new RowDefinitions("Auto,Auto,*") };
    private readonly TextBlock _title = new() { FontSize = 22, FontWeight = FontWeight.Bold };
    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _banner = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 12), IsVisible = false };
    private readonly TextBlock _bannerText = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _editor = new() { Spacing = 10, Margin = new Thickness(0, 0, 12, 12) };
    private readonly ScrollViewer _editorScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Border _previewBox = new() { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), ClipToBounds = true };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private Button? _publish;
    private Button? _discard;
    private Button? _versionsButton;
    private WebView2Host? _web;
    private CoreWebView2? _core;
    private string? _navigated;

    private JsonObject _draft = new();
    private JsonObject _patch = new();
    // 2026-11-01 (приёмка 1.17.72, В-1): новые ключи cart.telegram.* и shop.info.knowledge.* уходят ОТДЕЛЬНЫМИ PATCH черновика (по группе):
    // если сервер отвергнет такой ключ, это не блокирует сохранение остального черновика. _isoFailed — группы, которые сервер не принял
    // (повторно уходят только после новой правки в этой группе); значения при этом остаются в окне и в _draft.
    private readonly Dictionary<string, JsonObject> _isoPatches = new();
    private readonly HashSet<string> _isoFailed = new();
    private bool _closeConfirmed;
    private string _lang = "ru";
    private string? _slug;
    private bool _locked;
    private bool _saving;

    /// <summary>2026-10-20, доработка п. 9 аудита: правки уходят в черновик на сервере через 0,8 с — пока не ушли (таймер, запрос,
    /// очередь после ошибки), раздел не закрывается ради памяти. Сохранённый черновик не теряется и при закрытии.</summary>
    public bool? HasUnsavedChanges => _saving || _saveTimer.IsEnabled || _patch.Count > 0 || _isoPatches.Values.Any(p => p.Count > 0);
    private bool _hasUnpublished;

    // 2026-11-02 (аудит №2, В3-01): выход из программы владельца с несохранёнными правками сайта — оболочка спрашивает сама (IOwnerSectionExit).
    public async Task<bool> SaveForExitAsync()
    {
        _saveTimer.Stop();
        _isoFailed.Clear();
        await SaveDraftAsync().ConfigureAwait(true);
        return _patch.Count == 0 && !_isoPatches.Values.Any(p => p.Count > 0);
    }

    public void ConfirmExit() => _closeConfirmed = true;
    private int _version;
    private string _publishedAt = "";
    private JsonElement _options;
    private bool _versionsOpen;

    // 2026-10-05, журнал владельца: сразу после открытия раздела и после каждой темы уходил «черновик сохранён (header, hero, …)»
    // без единой правки — поля при построении присылают «изменение» (TextBox — отложенно, ползунок ещё и округляет значение).
    // Правки принимаются только когда редактор построен (_editorReady) и только если значение правда другое.
    private bool _editorReady;

    // 2026-10-27: темы читает SiteThemeCatalog (Services), показ галереи и применение — SiteEditorWindow.Themes.cs.

    /// <summary>Картинки темы, уже загруженные на сервер в этом сеансе (тема → адрес поля → номер картинки):
    /// повторное применение той же темы не плодит копии в медиатеке.</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> UploadedThemeImages = new();

    /// <summary>Названия цветов по адресу поля — для предупреждений сервера («theme.colors.text» → «Текст»).</summary>
    private readonly Dictionary<string, string> _labels = new();

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public SiteEditorWindow()
    {
        _api = App.GetRequiredService<NurMarketApiClient>();
        Title = T("Редактор сайта", "Сайттын редактору", "Website editor", "Web sitesi düzenleyici", "Sayt muharriri");
        Width = 1280;
        Height = 860;
        Use(this, BackgroundProperty, "BrushWindowBackdrop");

        // Шапка: название, состояние черновика и кнопки.
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 12) };
        var titles = new StackPanel { Spacing = 2 };
        _title.Text = Title;
        Use(_title, TextBlock.ForegroundProperty, "BrushText");
        Use(_status, TextBlock.ForegroundProperty, "BrushTextSoft");
        titles.Children.Add(_title);
        titles.Children.Add(_status);
        // 2026-10-07, владелец: «добавь смотреть сайт, адрес https://market.nurcrm.kg/catalog/nurmarket» — адрес витрины с оформлением
        // под строкой состояния, нажатие открывает сайт в браузере.
        _siteLinkText = new ThemedText("NurFontCaption") { TextDecorations = TextDecorations.Underline };
        // 2026-10-19, этап О10 (аудит: ссылка жёлтым текстом по светлому плохо читается; «Смотреть сайт» дважды): адрес — цветом
        // текста с подчёркиванием, без второго «Смотреть сайт:» (кнопка с этим словом справа).
        Use(_siteLinkText, TextBlock.ForegroundProperty, "BrushText");
        _siteLink = new Button { Content = _siteLinkText, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 2, 0, 0),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), IsVisible = false };
        _siteLink.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_slug))
                SiteOrdersWindow.OpenUrl(ShowcaseApiService.DesignCatalogUrl(_slug));
        };
        titles.Children.Add(_siteLink);
        head.Children.Add(titles);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var open = UiKit.Ghost(this, T("Смотреть сайт", "Сайтты көрүү", "View website", "Siteyi gör", "Saytni ko'rish"));
        open.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_slug))
                // 2026-10-07, владелец: «даже после «Опубликовать» не публикуется» (смотрел nurcrm.kg/catalog — там вид прежний).
                // Оформление видно на market.nurcrm.kg — туда и открываем.
                SiteOrdersWindow.OpenUrl(ShowcaseApiService.DesignCatalogUrl(_slug));
        };
        _versionsButton = UiKit.Ghost(this, T("История версий", "Версиялар тарыхы", "Version history", "Sürüm geçmişi", "Versiyalar tarixi"));
        _versionsButton.Click += async (_, _) => await ToggleVersionsAsync().ConfigureAwait(true);
        _discard = UiKit.Ghost(this, T("Отменить изменения", "Өзгөртүүлөрдү жокко чыгаруу", "Discard changes", "Değişiklikleri geri al", "O'zgarishlarni bekor qilish"));
        _discard.Click += async (_, _) => await DiscardAsync().ConfigureAwait(true);
        _publish = UiKit.Primary(this, T("Опубликовать", "Жарыялоо", "Publish", "Yayınla", "E'lon qilish"));
        _publish.Click += async (_, _) => await PublishAsync().ConfigureAwait(true);
        foreach (var b in new[] { open, _versionsButton, _discard, _publish })
        {
            b.Margin = new Thickness(8, 4, 0, 4);
            buttons.Children.Add(b);
        }
        Grid.SetColumn(buttons, 1);
        head.Children.Add(buttons);
        _root.Children.Add(head);
        // 2026-10-19, этап О10 (снимок 1024, ky: строка состояния в 4 строки, адрес сайта обрезан): на окне уже 1180 точек
        // кнопки — второй строкой под состоянием, слева; шире — справа, как было.
        head.RowDefinitions = new RowDefinitions("Auto,Auto");
        SizeChanged += (_, e) =>
        {
            var narrowHead = e.NewSize.Width < 1180;
            Grid.SetRow(buttons, narrowHead ? 1 : 0);
            Grid.SetColumn(buttons, narrowHead ? 0 : 1);
            Grid.SetColumnSpan(buttons, narrowHead ? 2 : 1);
            buttons.HorizontalAlignment = narrowHead ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            buttons.Margin = narrowHead ? new Thickness(-8, 6, 0, 0) : new Thickness(0);
        };

        Use(_banner, Border.BackgroundProperty, "BrushPanel");
        Use(_banner, Border.BorderBrushProperty, "BrushWarning");
        Use(_bannerText, TextBlock.ForegroundProperty, "BrushText");
        _banner.Child = _bannerText;
        Grid.SetRow(_banner, 1);
        _root.Children.Add(_banner);

        // Слева настройки, справа предпросмотр.
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("440,16,*") };
        _editorScroll.Content = _editor;
        body.Children.Add(_editorScroll);
        Use(_previewBox, Border.BorderBrushProperty, "BrushBorder");
        Use(_previewBox, Border.BackgroundProperty, "BrushPanel");
        Grid.SetColumn(_previewBox, 2);
        body.Children.Add(_previewBox);
        Grid.SetRow(body, 2);
        _root.Children.Add(body);
        Content = _root;

        if (OperatingSystem.IsWindows())
        {
            _web = new WebView2Host();
            _web.WebViewReady += core =>
            {
                _core = core;
                // 2026-10-20 (живой аудит владельца: предпросмотр рисовал все 328 товаров ≈ 20 600 элементов, окно готово через ~50 с,
                // дерево UIA всей программы переставало отвечать): в предпросмотре — только первые товары, остальные скрыты (display:none
                // убирает их и из раскладки, и из дерева диктора). На самом сайте покупатели видят всё.
                var script = PreviewLimitScript();
                _ = core.AddScriptToExecuteOnDocumentCreatedAsync(script);
                core.NavigationCompleted += (_, _) => _ = core.ExecuteScriptAsync(script);
                _ = core.ExecuteScriptAsync(script);
            };
            _web.InitializationFailed += message => Dispatcher.UIThread.Post(() => _previewBox.Child = PreviewNote(
                T("Предпросмотр не открылся: ", "Алдын ала көрүү ачылган жок: ", "The preview didn't open: ", "Önizleme açılmadı: ", "Oldindan ko'rish ochilmadi: ") + message));
            _previewBox.Child = _web;
        }
        else
        {
            _previewBox.Child = PreviewNote(T("Как выглядит сайт — кнопка «Смотреть сайт» сверху.", "Сайт кандай көрүнөт — жогорудагы «Сайтты көрүү» баскычы.",
                "To see the website, use “View website” at the top.", "Sitenin görünümü için üstteki «Siteyi gör» düğmesi.", "Sayt ko'rinishi — yuqoridagi «Saytni ko'rish» tugmasi."));
        }

        // Телефон и узкое окно: предпросмотр не помещается — только настройки на всю ширину.
        NarrowLayout.Attach(this, 980, narrow =>
        {
            body.ColumnDefinitions = new ColumnDefinitions(narrow ? "*,0,0" : "440,16,*");
            _previewBox.IsVisible = !narrow;
        });

        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await SaveDraftAsync().ConfigureAwait(true);
        };
        Opened += async (_, _) =>
        {
            Current = this;
            await LoadAsync().ConfigureAwait(true);
            _loadedOnce = true;
            await ApplyPendingThemeAsync().ConfigureAwait(true); // 2026-10-27: пришли из Маркетплейса («Открыть в редакторе сайта»)
        };
        // 2026-11-01 (приёмка 1.17.72, В-1): закрыл окно сам владелец, а правки ещё не ушли в черновик (или сервер отказал) — вопрос, а не молчаливая потеря.
        Closing += async (_, e) =>
        {
            if (_closeConfirmed || e.CloseReason != WindowCloseReason.WindowClosing || !IsVisible || HasUnsavedChanges != true || _locked)
                return;
            e.Cancel = true;
            var save = await ConfirmAsync(T("В редакторе есть несохранённые правки сайта. Сохранить их в черновик перед закрытием?",
                    "Редакторда сакталбаган оңдоолор бар. Жабуудан мурун долбоорго сактайсызбы?", "The editor has unsaved website edits. Save them to the draft before closing?",
                    "Düzenleyicide kaydedilmemiş düzenlemeler var. Kapatmadan önce taslağa kaydedilsin mi?", "Muharrirda saqlanmagan tuzatishlar bor. Yopishdan oldin qoralamaga saqlansinmi?"),
                T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"), T("Отменить", "Жокко чыгаруу", "Discard", "Vazgeç", "Bekor qilish")).ConfigureAwait(true);
            if (save)
            {
                _saveTimer.Stop();
                _isoFailed.Clear(); // владелец просил сохранить — пробуем и группы, которые отклонялись
                await SaveDraftAsync().ConfigureAwait(true);
                if (_patch.Count > 0 || _isoPatches.Values.Any(p => p.Count > 0))
                    return; // не сохранилось (баннер с причиной уже показан) — окно остаётся открытым
            }
            else
            {
                _saveTimer.Stop();
                _patch = new JsonObject();
                _isoPatches.Clear();
                _isoFailed.Clear();
            }
            _closeConfirmed = true;
            Close();
        };
        Closed += (_, _) =>
        {
            _saveTimer.Stop();
            if (ReferenceEquals(Current, this))
                Current = null;
        };
    }

    public void AsOwnerSection()
    {
        _title.IsVisible = false;
        _root.Margin = OwnerSectionLayout.Margin;
    }

    /// <summary>2026-10-20: сколько карточек одного списка (товары, категории) показывает предпросмотр.</summary>
    private const int PreviewItemLimit = 36;

    /// <summary>2026-10-20 (аудит: 328 товаров в предпросмотре — 20 600 элементов): скрипт для страницы предпросмотра. Ищет списки,
    /// где больше <see cref="PreviewItemLimit"/> одинаковых карточек подряд (сетка товаров), прячет лишние и пишет под списком,
    /// сколько показано. Разметку сайта NurCRM не знаем, поэтому признак — «много детей с одним тегом»; следит за догрузкой
    /// (MutationObserver), повторный запуск ничего не дублирует.</summary>
    private static string PreviewLimitScript()
    {
        var note = JsonSerializer.Serialize(T("Предпросмотр: показаны первые {0} из {1}. Все товары — на самом сайте («Смотреть сайт»).",
            "Алдын ала көрүү: {1} ичинен алгачкы {0} көрсөтүлдү. Бардык товарлар — сайттын өзүндө («Сайтты көрүү»).",
            "Preview: showing the first {0} of {1}. All products are on the website itself (“View website”).",
            "Önizleme: {1} öğeden ilk {0} gösteriliyor. Tüm ürünler sitenin kendisinde («Siteyi gör»).",
            "Oldindan ko'rish: {1} tadan birinchi {0} tasi ko'rsatildi. Barcha mahsulotlar — saytning o'zida («Saytni ko'rish»)."));
        return """
            (function () {
              if (window.__nmPreviewLimit) { window.__nmPreviewLimit(); return; }
              var LIMIT =
            """ + PreviewItemLimit.ToString(CultureInfo.InvariantCulture) + ", NOTE = " + note + ";" + """

              var SKIP = { SELECT: 1, OPTGROUP: 1, DATALIST: 1, HEAD: 1, SCRIPT: 1, STYLE: 1, svg: 1, SVG: 1 };
              var timer = 0;
              function apply() {
                timer = 0;
                if (!document.body) return;
                var all = document.body.getElementsByTagName('*'), total = 0;
                for (var i = 0; i < all.length; i++) {
                  var el = all[i];
                  if (SKIP[el.tagName] || el.childElementCount <= LIMIT || el.namespaceURI !== 'http://www.w3.org/1999/xhtml') continue;
                  var counts = {}, best = '', bestN = 0, kids = el.children;
                  for (var k = 0; k < kids.length; k++) {
                    if (kids[k].hasAttribute('data-nm-note')) continue;
                    var t = kids[k].tagName; counts[t] = (counts[t] || 0) + 1;
                    if (counts[t] > bestN) { bestN = counts[t]; best = t; }
                  }
                  if (bestN <= LIMIT || bestN < kids.length * 0.8) continue;
                  var shown = 0;
                  for (var k = 0; k < kids.length; k++) {
                    var c = kids[k];
                    if (c.tagName !== best || c.hasAttribute('data-nm-note')) continue;
                    shown++;
                    if (shown > LIMIT && c.style.display !== 'none') { c.style.display = 'none'; c.setAttribute('data-nm-hidden', '1'); }
                  }
                  if (bestN > total) total = bestN;
                }
                if (!total) return;
                // Подпись — прямо в <body>, вне корня приложения сайта (React/Vue не трогают чужой узел).
                var text = NOTE.replace('{0}', LIMIT).replace('{1}', total);
                var n = document.getElementById('nm-preview-note');
                if (!n) {
                  n = document.createElement('div');
                  n.id = 'nm-preview-note';
                  n.setAttribute('data-nm-note', '1');
                  n.style.cssText = 'position:fixed;left:50%;bottom:12px;transform:translateX(-50%);z-index:2147483647;max-width:90%;padding:8px 14px;'
                    + 'border-radius:10px;background:rgba(17,24,39,.88);color:#fff;font:13px/1.35 sans-serif;text-align:center;pointer-events:none';
                  document.body.appendChild(n);
                }
                if (n.textContent !== text) n.textContent = text;
              }
              function schedule() { if (!timer) timer = setTimeout(apply, 150); }
              window.__nmPreviewLimit = schedule;
              function start() {
                apply();
                new MutationObserver(schedule).observe(document.documentElement, { childList: true, subtree: true });
              }
              if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
            })();
            """;
    }

    private Control PreviewNote(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    // ───────────────────────────────────────────── загрузка, черновик, публикация

    private async Task LoadAsync()
    {
        _status.Text = T("Загружаю вид сайта…", "Сайттын көрүнүшү жүктөлүүдө…", "Loading the website design…", "Site tasarımı yükleniyor…", "Sayt ko'rinishi yuklanmoqda…");
        try
        {
            _slug = (await App.GetRequiredService<ShowcaseApiService>().GetSettingsAsync().ConfigureAwait(true)).Slug;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Редактор сайта: адрес витрины не получен ({ex.Message}).", "WARNING");
        }
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Get, DesignPath, null, null, CancellationToken.None, TimeSpan.FromSeconds(25)).ConfigureAwait(true);
            _draft = ParseObject(data, "draft") ?? new JsonObject();
            _hasUnpublished = data.TryGetProperty("has_unpublished_changes", out var hu) && hu.ValueKind == JsonValueKind.True;
            _version = data.TryGetProperty("version", out var v) && v.TryGetInt32(out var n) ? n : 0;
            _publishedAt = data.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String ? pa.GetString() ?? "" : "";
            _publishLimit = ShowcasePublishLimit.Parse(data); // 2026-12-04: остаток публикаций в этом месяце
            _locked = false;
            _banner.IsVisible = false;
            try
            {
                _options = await _api.RequestAsync(HttpMethod.Get, "api/main/showcase/editor/options/", null, null, CancellationToken.None, TimeSpan.FromSeconds(15)).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Редактор сайта: справочники не получены ({ex.Message}).", "WARNING");
            }
        }
        catch (ApiException ex) when (ex.StatusCode is 403 or 404)
        {
            NurMarketKassa.Services.PosLogger.Log($"SiteEditorWindow: сбой, показанный пользователю: {ex}", "WARNING"); // 2026-11-13 (Н-4): сырой текст — в журнал, на экран — понятный
            // Услуга «Онлайн витрина» не подключена (или сервер старый) — показываем нынешний вид только для просмотра.
            _locked = true;
            var reason = ex.Payload is { } p && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("detail", out var d) ? d.GetString() : NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
            _bannerText.Text = T("Сохранять изменения пока нельзя — сервер NurCRM ответил: «", "Өзгөртүүлөрдү азырынча сактоого болбойт — NurCRM сервери жооп берди: «",
                                 "Changes can't be saved yet — the NurCRM server replied: “", "Değişiklikler henüz kaydedilemiyor — NurCRM sunucusu yanıt verdi: «",
                                 "O'zgarishlarni hozircha saqlab bo'lmaydi — NurCRM serveri javob berdi: «")
                               + reason
                               + T("». Ниже — нынешний вид сайта: какие настройки будут доступны, когда услугу «Онлайн витрина» подключат для вашей компании в NurCRM.",
                                   "». Төмөндө — сайттын азыркы көрүнүшү: NurCRMде компанияңызга «Онлайн витрина» кызматы кошулганда кайсы жөндөөлөр жеткиликтүү болот.",
                                   "”. Below is the current design: these settings become available once the “Online showcase” service is enabled for your company in NurCRM.",
                                   "». Aşağıda sitenin şu anki görünümü: NurCRM'de şirketiniz için «Online vitrin» hizmeti açıldığında bu ayarlar kullanılabilir olacak.",
                                   "». Quyida saytning hozirgi ko'rinishi: NurCRMda kompaniyangiz uchun «Onlayn vitrina» xizmati ulanganda bu sozlamalar ishlaydi.");
            _banner.IsVisible = true;
            PosLogger.Log($"Редактор сайта: сервер не пускает в редактор ({ex.StatusCode}: {reason}).", "WARNING");
            _draft = await LoadPublicDesignAsync().ConfigureAwait(true) ?? new JsonObject();
        }
        catch (Exception ex)
        {
            _status.Text = T("Не удалось загрузить: ", "Жүктөө мүмкүн болгон жок: ", "Couldn't load: ", "Yüklenemedi: ", "Yuklab bo'lmadi: ") + ServerOutageMonitor.FriendlyError(ex);
            PosLogger.Log($"Редактор сайта: вид не загружен ({ex.Message}).", "WARNING");
            return;
        }
        _lang = (Get("languages.default") as JsonValue)?.ToString() is { Length: > 0 } lang ? lang : "ru";
        _patch = new JsonObject();
        _isoPatches.Clear();
        _isoFailed.Clear();
        BuildEditor();
        RefreshState();
        await RefreshPreviewAsync().ConfigureAwait(true);
    }

    private async Task<JsonObject?> LoadPublicDesignAsync()
    {
        if (string.IsNullOrWhiteSpace(_slug))
            return null;
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Get, $"api/main/public/companies/{Uri.EscapeDataString(_slug)}/showcase/design/", null, null,
                CancellationToken.None, TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            return JsonNode.Parse(data.GetRawText()) as JsonObject;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Редактор сайта: публичный вид не получен ({ex.Message}).", "WARNING");
            return null;
        }
    }

    private static JsonObject? ParseObject(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var part) && part.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(part.GetRawText()) as JsonObject
            : null;

    private Button? _siteLink;
    private TextBlock? _siteLinkText;

    private void RefreshState()
    {
        if (_siteLink is not null && _siteLinkText is not null && !string.IsNullOrWhiteSpace(_slug))
        {
            _siteLinkText.Text = ShowcaseApiService.DesignCatalogUrl(_slug).Replace("https://", "");
            ToolTip.SetTip(_siteLink, T("Открыть сайт в браузере", "Сайтты браузерде ачуу", "Open the website in the browser", "Siteyi tarayıcıda aç", "Saytni brauzerda ochish"));
            _siteLink.IsVisible = true;
        }
        var saving = _saving || _saveTimer.IsEnabled;
        if (_locked)
            _status.Text = T("Только просмотр", "Көрүү гана", "View only", "Yalnızca görüntüleme", "Faqat ko'rish");
        else if (saving)
            _status.Text = T("Сохраняю черновик…", "Долбоор сакталууда…", "Saving the draft…", "Taslak kaydediliyor…", "Qoralama saqlanmoqda…");
        else if (_hasUnpublished)
            _status.Text = T("Есть неопубликованные изменения — покупатели их пока не видят. Нажмите «Опубликовать».",
                "Жарыялана элек өзгөртүүлөр бар — кардарлар аларды азырынча көрбөйт. «Жарыялоо» басыңыз.",
                "There are unpublished changes — customers don't see them yet. Press “Publish”.",
                "Yayınlanmamış değişiklikler var — müşteriler henüz görmüyor. «Yayınla»ya basın.",
                "E'lon qilinmagan o'zgarishlar bor — xaridorlar ularni hali ko'rmaydi. «E'lon qilish»ni bosing.");
        else
            _status.Text = T($"Всё опубликовано · версия {_version}", $"Баары жарыяланды · версия {_version}", $"Everything is published · version {_version}",
                $"Her şey yayında · sürüm {_version}", $"Hammasi e'lon qilingan · versiya {_version}")
                + (DateTimeOffset.TryParse(_publishedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? $" · {at.LocalDateTime:dd.MM.yyyy HH:mm}" : "");
        if (!_locked && !saving && _publishLimit is { } limit)
            _status.Text += " · " + PublishLimitNote(limit);
        if (_publish is not null)
            _publish.IsEnabled = !_locked && !saving && _hasUnpublished;
        if (_discard is not null)
            _discard.IsEnabled = !_locked && !saving && _hasUnpublished;
        if (_versionsButton is not null)
            _versionsButton.IsEnabled = !_locked;
    }

    /// <summary>Только просмотр: группы раскрываются, а поля — нет (сохранить всё равно нельзя).</summary>
    // 2026-10-20: root — группа, раскрытая впервые (свёрнутые группы в дереве окна появляются только при раскрытии).
    private void LockInputs(Control? root = null)
    {
        if (!_locked)
            return;
        foreach (var control in (root ?? _editor).GetLogicalDescendants().OfType<Control>())
            if (control is Button { Tag: "swatch" } swatch)
                swatch.Flyout = null; // цвет виден, а палитра не открывается
            else if (control is TextBox or CheckBox or Avalonia.Controls.Slider || (control is Button b && b.Tag as string != "head"))
                control.IsEnabled = false;
    }

    /// <summary>Правка поля: сразу в документ на экране и в очередь черновика; на сервер — через 0,8 с тишины.</summary>
    private void Set(string path, JsonNode? value)
    {
        if (_locked || !_editorReady || JsonNode.DeepEquals(Get(path), value))
            return;
        SetIn(_draft, path, value?.DeepClone());
        if (IsolatedGroup(path) is { } iso)
        {
            if (!_isoPatches.TryGetValue(iso, out var isoPatch))
                _isoPatches[iso] = isoPatch = new JsonObject();
            SetIn(isoPatch, path, value?.DeepClone());
            _isoFailed.Remove(iso); // новая правка в группе — пробуем отправить снова
        }
        else
            SetIn(_patch, path, value?.DeepClone());
        _saveTimer.Stop();
        _saveTimer.Start();
        RefreshState();
    }

    private static void SetIn(JsonObject root, string path, JsonNode? value)
    {
        var parts = path.Split('.');
        var o = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (o[parts[i]] is not JsonObject child)
            {
                child = new JsonObject();
                o[parts[i]] = child;
            }
            o = child;
        }
        o[parts[^1]] = value;
    }

    private JsonNode? Get(string path)
    {
        JsonNode? n = _draft;
        foreach (var part in path.Split('.'))
        {
            if (n is JsonObject o && o.TryGetPropertyValue(part, out var v))
                n = v;
            else
                return null;
        }
        return n;
    }

    private string Str(string path)
    {
        var n = Get(path);
        if (n is JsonObject i18n)
            return i18n[_lang]?.ToString() ?? i18n.FirstOrDefault().Value?.ToString() ?? "";
        return n is JsonValue v ? v.ToString() : "";
    }

    private double? Number(string path) =>
        Get(path) is JsonValue v && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private bool Flag(string path) => Get(path) is JsonValue v && v.ToString().Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>2026-10-27 (аудит редакторов, В-3): текущее сохранение черновика — следующий вызов ждёт его, а не выходит молча.</summary>
    private Task? _saveTask;

    /// <summary>2026-10-27 (аудит редакторов, В-3): раньше правка, сделанная ВО ВРЕМЯ сохранения, оставалась только в очереди
    /// (вызов выходил при _saving, таймер уже остановлен) и уходила на сервер лишь со следующей правкой; «Опубликовать» и «Применить
    /// тему» в это время сохраняли «ничего». Теперь вызов дожидается идущего сохранения, а правки, пришедшие за это время,
    /// догоняются повторным сохранением через 0,8 с после успешного ответа.</summary>
    private async Task SaveDraftAsync()
    {
        while (_saveTask is { IsCompleted: false } running)
            await running.ConfigureAwait(true);
        if (_locked || (_patch.Count == 0 && !_isoPatches.Any(p => p.Value.Count > 0 && !_isoFailed.Contains(p.Key))))
            return;
        var task = SaveDraftCoreAsync();
        _saveTask = task;
        var ok = await task.ConfigureAwait(true);
        await SaveIsolatedAsync().ConfigureAwait(true); // 2026-11-01 (В-1): после основной пачки; отказ по ним основную не трогает
        if (ok && _patch.Count > 0 && !_locked)
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }
    }

    private async Task<bool> SaveDraftCoreAsync()
    {
        var ok = false;
        if (_locked || _saving || _patch.Count == 0)
            return true; // 2026-11-01: пустая основная пачка — не ошибка (могут быть только отдельные группы)
        var patch = _patch;
        _patch = new JsonObject();
        _saving = true;
        RefreshState();
        try
        {
            var data = await _api.RequestAsync(new HttpMethod("PATCH"), DesignPath + "draft/", patch, null, CancellationToken.None, TimeSpan.FromSeconds(25)).ConfigureAwait(true);
            _hasUnpublished = data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("has_unpublished_changes", out var hu) || hu.ValueKind != JsonValueKind.False;
            ShowWarnings(data);
            PosLogger.Log($"Редактор сайта: черновик сохранён ({string.Join(", ", patch.Select(p => p.Key))}).", "INFO");
            ok = true;
            await RefreshPreviewAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Не сохранилось — правки возвращаются в очередь, следующая попытка — со следующей правкой или «Опубликовать».
            foreach (var (key, value) in patch.ToList())
            {
                if (!_patch.ContainsKey(key))
                {
                    patch.Remove(key);
                    _patch[key] = value;
                }
            }
            ShowBanner(T("Черновик не сохранился: ", "Долбоор сакталган жок: ", "The draft wasn't saved: ", "Taslak kaydedilmedi: ", "Qoralama saqlanmadi: ")
                       + ServerTelegramBotApi.DescribeFields(ex), warning: true);
            PosLogger.Log($"Редактор сайта: черновик не сохранён ({ex.Message}).", "WARNING");
        }
        finally
        {
            _saving = false;
            RefreshState();
        }
        return ok;
    }

    private static string? IsolatedGroup(string path) =>
        path.StartsWith("cart.telegram.", StringComparison.Ordinal) ? "cart.telegram"
        : path.StartsWith("shop.info.knowledge", StringComparison.Ordinal) ? "shop.info.knowledge"
        : null;

    private static IEnumerable<string> FlattenKeys(JsonObject o, string prefix = "")
    {
        foreach (var (k, v) in o)
        {
            var path = prefix.Length == 0 ? k : prefix + "." + k;
            if (v is JsonObject child)
                foreach (var inner in FlattenKeys(child, path))
                    yield return inner;
            else
                yield return path;
        }
    }

    /// <summary>2026-11-01 (приёмка 1.17.72, В-1): отдельные PATCH черновика для групп с новыми ключами. Не приняло — группа остаётся в очереди
    /// (значения в окне не трогаем), баннер называет ключи и причину сервера; основной черновик сохраняется дальше как обычно.</summary>
    private async Task SaveIsolatedAsync()
    {
        foreach (var group in _isoPatches.Keys.ToList())
        {
            if (_locked || _isoFailed.Contains(group) || !_isoPatches.TryGetValue(group, out var patch) || patch.Count == 0)
                continue;
            _isoPatches[group] = new JsonObject();
            _saving = true;
            RefreshState();
            try
            {
                var data = await _api.RequestAsync(new HttpMethod("PATCH"), DesignPath + "draft/", patch, null, CancellationToken.None, TimeSpan.FromSeconds(25)).ConfigureAwait(true);
                _hasUnpublished = data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("has_unpublished_changes", out var hu) || hu.ValueKind != JsonValueKind.False;
                ShowWarningsAppend(data);
                PosLogger.Log($"Редактор сайта: черновик сохранён отдельно ({group}).", "INFO");
                await RefreshPreviewAsync().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Возвращаем в очередь то, что не ушло (правки за время запроса уже лежат в новом _isoPatches[group]).
                var current = _isoPatches[group];
                foreach (var (key, value) in patch.ToList())
                    if (!current.ContainsKey(key))
                    {
                        patch.Remove(key);
                        current[key] = value;
                    }
                _isoFailed.Add(group);
                ShowBanner(T("Сервер не принял настройки (", "Сервер жөндөөлөрдү кабыл алган жок (", "The server didn't accept these settings (", "Sunucu bu ayarları kabul etmedi (", "Server bu sozlamalarni qabul qilmadi (")
                           + string.Join(", ", FlattenKeys(current)) + "): "
                           + ServerTelegramBotApi.DescribeFields(ex)
                           + T(". Значения остаются в окне; остальные правки сайта сохраняются.", ". Маанилер терезеде калат; сайттын калган оңдоолору сакталат.",
                               ". The values stay in the window; the other website edits are saved.", ". Değerler pencerede kalır; sitenin diğer düzenlemeleri kaydedilir.", ". Qiymatlar oynada qoladi; saytning qolgan tuzatishlari saqlanadi."),
                    warning: true);
                PosLogger.Log($"Редактор сайта: отдельный черновик ({group}) не сохранён ({SensitiveDataRedactor.Redact(ex.Message)}).", "WARNING");
            }
            finally
            {
                _saving = false;
                RefreshState();
            }
        }
    }

    private void ShowWarnings(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("warnings", out var warnings) || warnings.ValueKind != JsonValueKind.Array || warnings.GetArrayLength() == 0)
        {
            if (!_locked && _isoFailed.Count == 0) // 2026-11-01: ошибку отдельной группы успешная основная пачка не прячет
                _banner.IsVisible = false;
            return;
        }
        var lines = new List<string>();
        foreach (var w in warnings.EnumerateArray())
        {
            var fieldPath = w.TryGetProperty("field", out var f) ? f.GetString() ?? "" : "";
            var againstPath = w.TryGetProperty("against", out var ag) ? ag.GetString() ?? "" : "";
            var field = _labels.TryGetValue(fieldPath, out var fl) ? fl : fieldPath;
            var against = _labels.TryGetValue(againstPath, out var al) ? al : againstPath;
            var code = w.TryGetProperty("code", out var c) ? c.GetString() : "";
            var ratio = w.TryGetProperty("ratio", out var r) && r.TryGetDouble(out var rv) ? rv : 0;
            var min = w.TryGetProperty("min_ratio", out var mr) && mr.TryGetDouble(out var mv) ? mv : 4.5;
            lines.Add(code == "low_contrast"
                ? T($"«{field}» плохо читается на «{against}» (контраст {ratio:0.0} : 1, нужно от {min:0.0}). Сохранено, но покупателям будет трудно читать.",
                    $"«{field}» «{against}» үстүндө начар окулат (контраст {ratio:0.0} : 1, {min:0.0}дөн кем эмес керек). Сакталды, бирок кардарларга окуу кыйын болот.",
                    $"“{field}” is hard to read on “{against}” (contrast {ratio:0.0}:1, {min:0.0} needed). Saved, but customers will struggle to read it.",
                    $"«{field}», «{against}» üzerinde zor okunuyor (kontrast {ratio:0.0}:1, en az {min:0.0}). Kaydedildi ama müşteriler zor okur.",
                    $"«{field}» «{against}» ustida yomon o'qiladi (kontrast {ratio:0.0} : 1, kamida {min:0.0} kerak). Saqlandi, lekin xaridorlarga o'qish qiyin bo'ladi.")
                : $"«{field}»: {code}");
        }
        ShowBanner(string.Join("\n", lines), warning: true);
    }

    // 2026-12-04: сервер ограничивает число публикаций витрины в месяц — показываем остаток и дату, когда снова можно.
    private ShowcasePublishLimit? _publishLimit;

    private string PublishLimitNote(ShowcasePublishLimit limit) => limit.Left > 0
        ? T($"публикаций в этом месяце осталось: {limit.Left} из {limit.Limit}", $"бул айда калган жарыялоолор: {limit.Left} / {limit.Limit}",
            $"publications left this month: {limit.Left} of {limit.Limit}", $"bu ay kalan yayın: {limit.Left} / {limit.Limit}",
            $"bu oyda qolgan e'lonlar: {limit.Left} / {limit.Limit}")
        : T("публикации в этом месяце закончились, снова можно ", "бул айда жарыялоолор түгөндү, кайра болот: ",
            "no publications left this month, available again ", "bu ayki yayın hakkı bitti, yeniden: ", "bu oydagi e'lonlar tugadi, yana mumkin: ") + ResetsText(limit);

    private string ResetsText(ShowcasePublishLimit limit) => limit.ResetsOn is { } day
        ? day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
        : T("в следующем месяце", "кийинки айда", "next month", "gelecek ay", "keyingi oyda");

    private void ShowBanner(string text, bool warning)
    {
        _bannerText.Text = text;
        Use(_banner, Border.BorderBrushProperty, warning ? "BrushWarning" : "BrushSuccess");
        _banner.IsVisible = true;
    }

    /// <summary>2026-10-27 (расследование витрины NBS, Н-4): в черновике стоит тема для другой сферы (например, одежды у продуктового магазина),
    /// и владелец не отвечал на предупреждение об этом в этом сеансе — тогда перед публикацией одна строка в подтверждении. Иначе пусто.</summary>
    private string MisfitPublishNote()
    {
        var sphere = UserPreferences.Instance.MarketSphere;
        if (SiteThemeCatalog.CurrentTheme(Str) is not { } theme || SiteThemeCatalog.Fits(theme, sphere) || string.Equals(_misfitAnswered, theme.Code, StringComparison.OrdinalIgnoreCase))
            return "";
        var forWhom = SiteThemeCatalog.ThemeSphereTitle(theme);
        var shop = MarketSpheres.Profile.ShortTitle.Get();
        return T($"На сайт уйдёт тема «{theme.Name}» для сферы «{forWhom}», а у вас — «{shop}»: баннер и картинки могут не подойти.",
            $"Сайтка «{forWhom}» тармагы үчүн «{theme.Name}» темасы чыгат, ал эми сизде — «{shop}»: баннер жана сүрөттөр ылайыксыз болушу мүмкүн.",
            $"The “{theme.Name}” theme made for the “{forWhom}” type will go live, and yours is “{shop}”: the banner and pictures may not fit.",
            $"Siteye «{forWhom}» türü için «{theme.Name}» teması çıkacak, sizin mağazanız ise «{shop}»: banner ve resimler uymayabilir.",
            $"Saytga «{forWhom}» turi uchun «{theme.Name}» mavzusi chiqadi, sizda esa — «{shop}»: banner va rasmlar mos kelmasligi mumkin.");
    }

    // 2026-10-27 (Н-4): код темы не для сферы, на предупреждение о которой владелец уже ответил в этом сеансе (публикация не переспрашивает).
    private string? _misfitAnswered;

    /// <summary>2026-11-01 (контрольный аудит В2-07): итог — 0 опубликовано, 1 владелец отказался / нечего публиковать, 2 ошибка (сообщение в баннере).</summary>
    private async Task<int> PublishAsync(bool askMisfit = true)
    {
        if (_locked)
            return 1;
        _saveTimer.Stop();
        await SaveDraftAsync().ConfigureAwait(true);
        if (_patch.Count > 0 || _isoPatches.Any(p => p.Value.Count > 0 && !_isoFailed.Contains(p.Key)))
            return 2; // правки не ушли в черновик — баннер с причиной уже показан
        // 2026-11-01 (В-1): часть правок (Telegram / знания помощника) сервер не принял — в публикацию они не попадут; спрашиваем.
        if (_isoFailed.Count > 0)
        {
            var names = string.Join(", ", _isoFailed);
            if (!await ConfirmAsync(T("Часть правок (" + names + ") сервер не принял, на сайт они не попадут. Опубликовать остальное?",
                    "Айрым оңдоолорду (" + names + ") сервер кабыл алган жок, алар сайтка чыкпайт. Калганын жарыялайсызбы?",
                    "The server didn't accept some edits (" + names + "); they won't reach the website. Publish the rest?",
                    "Sunucu bazı düzenlemeleri (" + names + ") kabul etmedi, siteye gitmeyecek. Gerisi yayınlansın mı?",
                    "Server ba'zi tuzatishlarni (" + names + ") qabul qilmadi, ular saytga chiqmaydi. Qolganini e'lon qilasizmi?"),
                    T("Опубликовать", "Жарыялоо", "Publish", "Yayınla", "E'lon qilish"), T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true))
                return 1;
        }
        // Публикацию не блокируем — только предупреждаем; «Отмена» оставляет черновик как есть.
        if (askMisfit && MisfitPublishNote() is { Length: > 0 } misfitNote
            && !await ConfirmAsync(misfitNote + " " + T("Опубликовать всё равно?", "Баары бир жарыялайсызбы?", "Publish anyway?", "Yine de yayınlansın mı?", "Baribir e'lon qilinsinmi?"),
                T("Опубликовать", "Жарыялоо", "Publish", "Yayınla", "E'lon qilish"), T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true))
            return 1;
        _publish!.IsEnabled = false;
        var outcome = 2;
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Post, DesignPath + "publish/", new Dictionary<string, object?>(), null, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("version", out var v) && v.TryGetInt32(out var n))
                _version = n;
            _publishedAt = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("published_at", out var pa) ? pa.GetString() ?? "" : DateTimeOffset.Now.ToString("o");
            _hasUnpublished = false;
            _publishLimit = ShowcasePublishLimit.Parse(data) ?? _publishLimit?.AfterPublish(); // 2026-12-04
            // 2026-10-06, владелец: «редактор сайта вообще не работает» — баннер обещал «покупатели уже видят», а витрина NurCRM
            // оформление пока не читает (ТЗ фронтенду от 05.10). Пишем, что опубликовано на сервере, и почему сайт может быть прежним.
            // 2026-10-20 (аудит: три вида адреса): адрес витрины один — market.nurcrm.kg (ShowcaseApiService.CatalogUrl), без второго nurcrm.kg/catalog.
            var site = string.IsNullOrWhiteSpace(_slug) ? ShowcaseApiService.DesignSiteBase : ShowcaseApiService.DesignCatalogUrl(_slug);
            ShowBanner(T($"Опубликовано (версия {_version}) — новый вид на {site} («Смотреть сайт»).",
                $"Жарыяланды (версия {_version}) — жаңы көрүнүш {site} дарегинде («Сайтты көрүү»).",
                $"Published (version {_version}) — the new look is at {site} (“View website”).",
                $"Yayınlandı (sürüm {_version}) — yeni görünüm {site} adresinde («Siteyi gör»).",
                $"E'lon qilindi (versiya {_version}) — yangi ko'rinish {site} manzilida («Saytni ko'rish»)."), warning: false);
            PosLogger.Log($"Редактор сайта: опубликована версия {_version}.", "INFO");
            outcome = 0;
        }
        catch (Exception ex)
        {
            // 2026-12-04: отказ по месячному лимиту — своими словами и с датой вместо общего «слишком частые запросы».
            var spent = ex is ApiException { StatusCode: 429, Payload: { } payload } ? ShowcasePublishLimit.Parse(payload) : null;
            if (spent is not null)
                _publishLimit = spent;
            var reason = spent is { Left: 0 }
                ? T($"лимит публикаций на этот месяц исчерпан ({spent.Used} из {spent.Limit}). Черновик сохранён, опубликовать можно ",
                    $"бул айдын жарыялоо чеги түгөндү ({spent.Used} / {spent.Limit}). Долбоор сакталды, жарыялоого болот: ",
                    $"this month's publication limit is used up ({spent.Used} of {spent.Limit}). The draft is saved; you can publish ",
                    $"bu ayın yayın sınırı doldu ({spent.Used} / {spent.Limit}). Taslak kaydedildi, yayınlanabilir: ",
                    $"bu oyning e'lon chegarasi tugadi ({spent.Used} / {spent.Limit}). Qoralama saqlandi, e'lon qilish mumkin: ") + ResetsText(spent) + "."
                : ServerTelegramBotApi.DescribeFields(ex);
            ShowBanner(T("Не опубликовано: ", "Жарыяланган жок: ", "Not published: ", "Yayınlanmadı: ", "E'lon qilinmadi: ") + reason, warning: true);
            PosLogger.Log($"Редактор сайта: публикация не прошла ({ex.Message}).", "WARNING");
        }
        RefreshState();
        return outcome;
    }

    private async Task DiscardAsync()
    {
        if (_locked)
            return;
        var ok = await ConfirmAsync(T("Отменить все неопубликованные изменения? Сайт останется таким, как сейчас у покупателей.",
            "Жарыялана элек бардык өзгөртүүлөрдү жокко чыгарасызбы? Сайт кардарлардагыдай калат.",
            "Discard all unpublished changes? The website stays as customers see it now.",
            "Yayınlanmamış tüm değişiklikler geri alınsın mı? Site müşterilerin şu an gördüğü gibi kalır.",
            "E'lon qilinmagan barcha o'zgarishlar bekor qilinsinmi? Sayt xaridorlar hozir ko'rgandek qoladi."),
            // 2026-10-22 (модалки, пакет 4): глаголы, необратимое — красной; «Оставить» вместо «Нет».
            T("Отменить изменения", "Өзгөртүүлөрдү жокко чыгаруу", "Discard changes", "Değişiklikleri geri al", "O'zgarishlarni bekor qilish"),
            T("Оставить", "Калтыруу", "Keep", "Koru", "Qoldirish"), danger: true).ConfigureAwait(true);
        if (!ok)
            return;
        _saveTimer.Stop();
        _patch = new JsonObject();
        _isoPatches.Clear();
        _isoFailed.Clear();
        try
        {
            await _api.RequestAsync(HttpMethod.Post, DesignPath + "discard/", new Dictionary<string, object?>(), null, CancellationToken.None, TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            PosLogger.Log("Редактор сайта: изменения черновика отменены.", "INFO");
        }
        catch (Exception ex)
        {
            ShowBanner(T("Не отменилось: ", "Жокко чыгарылган жок: ", "Not discarded: ", "Geri alınamadı: ", "Bekor qilinmadi: ") + ServerTelegramBotApi.DescribeFields(ex), warning: true);
        }
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task ApplyPresetAsync(string code)
    {
        if (_locked)
            return;
        _saveTimer.Stop();
        await SaveDraftAsync().ConfigureAwait(true);
        try
        {
            await _api.RequestAsync(HttpMethod.Post, DesignPath + "draft/apply-preset/", new Dictionary<string, object?> { ["preset"] = code }, null,
                CancellationToken.None, TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            PosLogger.Log($"Редактор сайта: применён стиль {code}.", "INFO");
            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ShowBanner(T("Стиль не применился: ", "Стиль колдонулган жок: ", "The style wasn't applied: ", "Stil uygulanmadı: ", "Uslub qo'llanmadi: ") + ServerTelegramBotApi.DescribeFields(ex), warning: true);
        }
    }

    /// <summary>Предпросмотр: черновик по ссылке сервера (preview-link), без неё — опубликованный сайт.</summary>
    private async Task RefreshPreviewAsync()
    {
        if (_web is null)
            return;
        string? url = null;
        if (!_locked)
        {
            try
            {
                var data = await _api.RequestAsync(HttpMethod.Post, DesignPath + "preview-link/", new Dictionary<string, object?>(), null,
                    CancellationToken.None, TimeSpan.FromSeconds(15)).ConfigureAwait(true);
                url = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("url", out var u) ? u.GetString() : null;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Редактор сайта: ссылка предпросмотра не получена ({ex.Message}).", "WARNING");
            }
        }
        url ??= string.IsNullOrWhiteSpace(_slug) ? null : ShowcaseApiService.CatalogUrl(_slug);
        if (url is null)
            return;
        if (url == _navigated && _core is not null)
            _core.Reload();
        else
            _web.Navigate(url);
        _navigated = url;
    }

    private async Task ToggleVersionsAsync()
    {
        _versionsOpen = !_versionsOpen;
        BuildEditor();
        if (!_versionsOpen)
            return;
        var host = new StackPanel { Spacing = 6 };
        var card = Card(T("История версий", "Версиялар тарыхы", "Version history", "Sürüm geçmişi", "Versiyalar tarixi"), host, open: true);
        _editor.Children.Insert(0, card);
        host.Children.Add(Hint(T("Загружаю…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…")));
        try
        {
            var data = await _api.RequestAsync(HttpMethod.Get, DesignPath + "versions/", null, null, CancellationToken.None, TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            host.Children.Clear();
            var rows = data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().ToList()
                : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) ? r.EnumerateArray().ToList() : new List<JsonElement>();
            if (rows.Count == 0)
                host.Children.Add(Hint(T("Опубликованных версий пока нет.", "Жарыяланган версиялар азырынча жок.", "No published versions yet.", "Henüz yayınlanmış sürüm yok.", "Hali e'lon qilingan versiyalar yo'q.")));
            foreach (var row in rows.Take(30))
            {
                var n = row.TryGetProperty("version", out var vv) && vv.TryGetInt32(out var vn) ? vn : 0;
                var when = row.TryGetProperty("published_at", out var pa) && DateTimeOffset.TryParse(pa.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                    ? at.LocalDateTime.ToString("dd.MM.yyyy HH:mm") : "";
                var author = row.TryGetProperty("author", out var au) ? au.ToString() : "";
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                line.Children.Add(Label(T($"Версия {n}", $"{n}-версия", $"Version {n}", $"Sürüm {n}", $"{n}-versiya") + $" · {when}" + (author.Length > 0 ? " · " + author : "")));
                var restore = UiKit.Ghost(this, T("Вернуть в черновик", "Долбоорго кайтаруу", "Restore to draft", "Taslağa geri al", "Qoralamaga qaytarish"));
                OwnerSizing.CompactHeight(restore); // 2026-12-25 (волна 2, п. 4): кнопка в строке списка версий — токен NurHeightCompact (было 32 числом)
                restore.Click += async (_, _) =>
                {
                    try
                    {
                        await _api.RequestAsync(HttpMethod.Post, DesignPath + $"versions/{n}/restore/", new Dictionary<string, object?>(), null, CancellationToken.None, TimeSpan.FromSeconds(20)).ConfigureAwait(true);
                        _versionsOpen = false;
                        PosLogger.Log($"Редактор сайта: версия {n} возвращена в черновик.", "INFO");
                        await LoadAsync().ConfigureAwait(true);
                        ShowBanner(T($"Версия {n} — в черновике. Проверьте и нажмите «Опубликовать».", $"{n}-версия долбоордо. Текшерип, «Жарыялоо» басыңыз.",
                            $"Version {n} is in the draft. Check it and press “Publish”.", $"Sürüm {n} taslakta. Kontrol edip «Yayınla»ya basın.",
                            $"{n}-versiya qoralamada. Tekshirib, «E'lon qilish»ni bosing."), warning: false);
                    }
                    catch (Exception ex)
                    {
                        ShowBanner(T("Не вернулось: ", "Кайтарылган жок: ", "Not restored: ", "Geri alınamadı: ", "Qaytarilmadi: ") + ServerTelegramBotApi.DescribeFields(ex), warning: true);
                    }
                };
                Grid.SetColumn(restore, 1);
                line.Children.Add(restore);
                host.Children.Add(line);
            }
        }
        catch (Exception ex)
        {
            host.Children.Clear();
            host.Children.Add(Hint(T("Не загрузилось: ", "Жүктөлгөн жок: ", "Didn't load: ", "Yüklenmedi: ", "Yuklanmadi: ") + ServerOutageMonitor.FriendlyError(ex)));
        }
    }

    /// <summary>2026-10-22 (модалки, пакет 4): вопрос в общей рамке ModalShell (S 512) вместо системной рамки 460 с «Да/Нет»:
    /// кнопки — глаголы, ✕ и Esc — отмена, опасное — красной (Enter его не нажимает, фокус — на отмене).</summary>
    private async Task<bool> ConfirmAsync(string text, string confirmText, string cancelText, bool danger = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        var dialog = new Window { Title = Title };
        SectionCards.AsModal(dialog, 512);
        var label = new ThemedText("NurFontBody") { Text = text, TextWrapping = TextWrapping.Wrap };
        Use(label, TextBlock.ForegroundProperty, "BrushText");
        var yes = danger ? SectionCards.Danger(confirmText) : SectionCards.Primary(confirmText, isDefault: true);
        var no = SectionCards.Cancel(cancelText);
        yes.Click += (_, _) => { tcs.TrySetResult(true); dialog.Close(); };
        no.Click += (_, _) => { tcs.TrySetResult(false); dialog.Close(); };
        dialog.Closed += (_, _) => tcs.TrySetResult(false);
        var shell = SectionCards.Shell(Title, null, label, SectionCards.Buttons(no, yes));
        shell.InitialFocus = danger ? no : yes;
        dialog.Content = shell;
        await dialog.ShowDialog(this).ConfigureAwait(true);
        return await tcs.Task.ConfigureAwait(true);
    }

    // ───────────────────────────────────────────── настройки

    private void BuildEditor()
    {
        _editorReady = false;
        _editor.Children.Clear();
        Dispatcher.UIThread.Post(() => _editorReady = true, DispatcherPriority.Background);

        // Готовые темы — весь вид сайта одним нажатием.
        var themes = Group(T("Темы сайта", "Сайттын темалары", "Website themes", "Site temaları", "Sayt mavzulari"), open: true);
        BuildThemes(themes);

        // Готовые цвета сервера и режим.
        var style = Group(T("Готовые цвета", "Даяр түстөр", "Ready-made colours", "Hazır renkler", "Tayyor ranglar"));
        style.Children.Add(Hint(T("Один щелчок — новые цвета, шрифт и форма. Остальные настройки не меняются.", "Бир басуу — жаңы түстөр, шрифт жана форма. Башка жөндөөлөр өзгөрбөйт.",
            "One click — new colours, font and shapes. Other settings stay the same.", "Tek tıkla yeni renkler, yazı tipi ve şekiller. Diğer ayarlar değişmez.",
            "Bir bosish — yangi ranglar, shrift va shakl. Boshqa sozlamalar o'zgarmaydi.")));
        var presets = new WrapPanel();
        foreach (var (code, name) in Presets())
        {
            var chip = Chip(name, Str("theme.preset") == code);
            chip.Click += async (_, _) => await ApplyPresetAsync(code).ConfigureAwait(true);
            presets.Children.Add(chip);
        }
        style.Children.Add(presets);
        Choice(style, T("Режим", "Режим", "Mode", "Mod", "Rejim"), "theme.mode", new[]
        {
            ("light", T("Светлый", "Жарык", "Light", "Açık", "Yorug'")), ("dark", T("Тёмный", "Караңгы", "Dark", "Koyu", "Qorong'i")),
            ("auto", T("Как в телефоне покупателя", "Кардардын телефонундагыдай", "Follow the customer's phone", "Müşterinin telefonuna göre", "Xaridor telefonidagidek")),
        });

        var colors = Group(T("Цвета", "Түстөр", "Colours", "Renkler", "Ranglar"));
        foreach (var (key, label) in new[]
                 {
                     ("accent", T("Главный цвет — кнопки, выделение", "Негизги түс — баскычтар", "Main colour — buttons, highlights", "Ana renk — düğmeler", "Asosiy rang — tugmalar")),
                     ("accent_text", T("Текст на кнопках", "Баскычтагы текст", "Text on buttons", "Düğme metni", "Tugmadagi matn")),
                     ("background", T("Фон страницы", "Барактын фону", "Page background", "Sayfa arka planı", "Sahifa foni")),
                     ("surface", T("Фон карточек", "Карточкалардын фону", "Card background", "Kart arka planı", "Kartochkalar foni")),
                     ("text", T("Текст", "Текст", "Text", "Metin", "Matn")),
                     ("text_muted", T("Второстепенный текст", "Кошумча текст", "Secondary text", "İkincil metin", "Ikkinchi darajali matn")),
                     ("border", T("Рамки", "Алкактар", "Borders", "Kenarlıklar", "Ramkalar")),
                     ("header_bg", T("Шапка — фон", "Баш бөлүк — фон", "Header — background", "Üst bölüm — arka plan", "Sarlavha — fon")),
                     ("header_text", T("Шапка — текст", "Баш бөлүк — текст", "Header — text", "Üst bölüm — metin", "Sarlavha — matn")),
                     ("price", T("Цена", "Баа", "Price", "Fiyat", "Narx")),
                     ("old_price", T("Старая цена", "Эски баа", "Old price", "Eski fiyat", "Eski narx")),
                     ("badge_new_bg", T("Значок «Новинка»", "«Жаңылык» белгиси", "“New” badge", "«Yeni» rozeti", "«Yangi» belgisi")),
                     ("badge_sale_bg", T("Значок скидки", "Арзандатуу белгиси", "Discount badge", "İndirim rozeti", "Chegirma belgisi")),
                     ("footer_bg", T("Подвал — фон", "Төмөнкү бөлүк — фон", "Footer — background", "Alt bilgi — arka plan", "Pastki qism — fon")),
                     ("footer_text", T("Подвал — текст", "Төмөнкү бөлүк — текст", "Footer — text", "Alt bilgi — metin", "Pastki qism — matn")),
                 })
            ColorField(colors, label, "theme.colors." + key);

        var shape = Group(T("Шрифт и форма", "Шрифт жана форма", "Font and shape", "Yazı tipi ve şekil", "Shrift va shakl"));
        Choice(shape, T("Шрифт", "Шрифт", "Font", "Yazı tipi", "Shrift"), "theme.font.family", Fonts().Select(f => (f, f)).ToArray());
        Slider(shape, T("Размер текста", "Тексттин өлчөмү", "Text size", "Metin boyutu", "Matn o'lchami"), "theme.font.base_size", 13, 18, 1);
        Slider(shape, T("Скругление углов", "Бурчтардын тегеректиги", "Corner rounding", "Köşe yuvarlaklığı", "Burchaklar yumaloqligi"), "theme.radius", 0, 28, 1);
        Choice(shape, T("Тень", "Көлөкө", "Shadow", "Gölge", "Soya"), "theme.shadow", new[]
        {
            ("none", T("Нет", "Жок", "None", "Yok", "Yo'q")), ("soft", T("Мягкая", "Жумшак", "Soft", "Yumuşak", "Yumshoq")), ("strong", T("Заметная", "Байкалаарлык", "Strong", "Belirgin", "Kuchli")),
        });
        Choice(shape, T("Кнопки", "Баскычтар", "Buttons", "Düğmeler", "Tugmalar"), "theme.button_style", new[]
        {
            ("filled", T("Залитые", "Толтурулган", "Filled", "Dolu", "To'ldirilgan")), ("outline", T("Контур", "Контур", "Outline", "Çerçeve", "Kontur")),
            ("soft", T("Мягкие", "Жумшак", "Soft", "Yumuşak", "Yumshoq")),
        });

        var header = Group(T("Шапка сайта", "Сайттын баш бөлүгү", "Website header", "Site üst bölümü", "Sayt sarlavhasi"));
        ImageField(header, T("Логотип", "Логотип", "Logo", "Logo", "Logotip"), "header.logo", "logo");
        Slider(header, T("Высота логотипа", "Логотиптин бийиктиги", "Logo height", "Logo yüksekliği", "Logotip balandligi"), "header.logo_height", 24, 80, 2);
        Toggle(header, T("Показывать название магазина", "Дүкөндүн атын көрсөтүү", "Show the shop name", "Mağaza adını göster", "Do'kon nomini ko'rsatish"), "header.show_name");
        TextField(header, T("Название", "Аталышы", "Name", "Ad", "Nomi"), "header.name", i18n: true);
        TextField(header, T("Слоган под названием", "Аталыштын астындагы ураан", "Slogan under the name", "Ad altındaki slogan", "Nom ostidagi shior"), "header.slogan", i18n: true);
        Choice(header, T("Расположение", "Жайгашуусу", "Layout", "Yerleşim", "Joylashuv"), "header.layout", new[]
        {
            ("logo_left", T("Логотип слева", "Логотип солдо", "Logo on the left", "Logo solda", "Logotip chapda")),
            ("logo_center", T("Логотип по центру", "Логотип ортодо", "Logo in the centre", "Logo ortada", "Logotip markazda")),
        });
        Toggle(header, T("Шапка остаётся сверху при прокрутке", "Жылдырганда баш бөлүк жогоруда калат", "Header stays on top while scrolling", "Kaydırırken üst bölüm sabit kalır", "Aylantirganda sarlavha yuqorida qoladi"), "header.sticky");
        Toggle(header, T("Поиск товаров", "Товар издөө", "Product search", "Ürün arama", "Mahsulot qidirish"), "header.show_search");
        TextField(header, T("Подсказка в поиске", "Издөөдөгү кеңеш", "Search placeholder", "Arama ipucu", "Qidiruvdagi maslahat"), "header.search_placeholder", i18n: true);
        TextField(header, T("Надпись на кнопке корзины", "Себет баскычындагы жазуу", "Cart button text", "Sepet düğmesi metni", "Savat tugmasidagi yozuv"), "header.cart_button.text", i18n: true);
        Toggle(header, T("Полоса объявления над шапкой", "Баш бөлүктүн үстүндөгү кулактандыруу", "Announcement bar above the header", "Üst bölümün üstünde duyuru şeridi", "Sarlavha ustidagi e'lon chizig'i"), "header.announcement.enabled");
        TextField(header, T("Текст объявления", "Кулактандыруунун тексти", "Announcement text", "Duyuru metni", "E'lon matni"), "header.announcement.text", i18n: true);
        ColorField(header, T("Объявление — фон", "Кулактандыруу — фон", "Announcement — background", "Duyuru — arka plan", "E'lon — fon"), "header.announcement.bg");
        ColorField(header, T("Объявление — текст", "Кулактандыруу — текст", "Announcement — text", "Duyuru — metin", "E'lon — matn"), "header.announcement.text_color");

        var hero = Group(T("Главный блок", "Башкы блок", "Main block", "Ana blok", "Asosiy blok"));
        Choice(hero, T("Вид", "Түрү", "Style", "Görünüm", "Ko'rinish"), "hero.style", new[]
        {
            ("card", T("Карточка (как сейчас)", "Карточка (азыркыдай)", "Card (as now)", "Kart (şimdiki gibi)", "Kartochka (hozirgidek)")),
            ("cover", T("Картинка на всю ширину", "Толук туурасы сүрөт", "Full-width picture", "Tam genişlik resim", "To'liq kenglikdagi rasm")),
            ("split", T("Текст и картинка рядом", "Текст жана сүрөт катар", "Text and picture side by side", "Metin ve resim yan yana", "Matn va rasm yonma-yon")),
            ("hidden", T("Не показывать", "Көрсөтпөө", "Hide", "Gösterme", "Ko'rsatmaslik")),
        });
        TextField(hero, T("Заголовок", "Аталыш", "Title", "Başlık", "Sarlavha"), "hero.title", i18n: true);
        TextField(hero, T("Подзаголовок", "Кошумча аталыш", "Subtitle", "Alt başlık", "Kichik sarlavha"), "hero.subtitle", i18n: true);
        ImageField(hero, T("Картинка", "Сүрөт", "Picture", "Resim", "Rasm"), "hero.image", "cover");
        Slider(hero, T("Затемнение картинки", "Сүрөттү караңгылатуу", "Picture darkening", "Resim karartma", "Rasmni qoraytirish"), "hero.overlay", 0, 0.8, 0.05);
        Choice(hero, T("Выравнивание", "Тегиздөө", "Alignment", "Hizalama", "Tekislash"), "hero.align", new[]
        {
            ("left", T("Слева", "Солдо", "Left", "Sol", "Chapda")), ("center", T("По центру", "Ортодо", "Centre", "Orta", "Markazda")),
        });
        Toggle(hero, T("Кнопка в главном блоке", "Башкы блоктогу баскыч", "Button in the main block", "Ana blokta düğme", "Asosiy blokdagi tugma"), "hero.button.enabled");
        TextField(hero, T("Надпись на кнопке", "Баскычтагы жазуу", "Button text", "Düğme metni", "Tugmadagi yozuv"), "hero.button.text", i18n: true);

        var sections = Group(T("Разделы страницы и их порядок", "Барактын бөлүмдөрү жана тартиби", "Page sections and order", "Sayfa bölümleri ve sırası", "Sahifa bo'limlari va tartibi"));
        BuildSections(sections);

        var cats = Group(T("Категории", "Категориялар", "Categories", "Kategoriler", "Toifalar"));
        Choice(cats, T("Вид", "Түрү", "Style", "Görünüm", "Ko'rinish"), "categories.style", new[]
        {
            ("chips", T("Кнопки (как сейчас)", "Баскычтар (азыркыдай)", "Chips (as now)", "Düğmeler (şimdiki gibi)", "Tugmalar (hozirgidek)")),
            ("tiles", T("Плитки с картинками", "Сүрөттүү плиткалар", "Tiles with pictures", "Resimli kutular", "Rasmli plitkalar")),
            ("list", T("Список", "Тизме", "List", "Liste", "Ro'yxat")), ("hidden", T("Не показывать", "Көрсөтпөө", "Hide", "Gösterme", "Ko'rsatmaslik")),
        });
        TextField(cats, T("Заголовок", "Аталыш", "Title", "Başlık", "Sarlavha"), "categories.title", i18n: true);
        Toggle(cats, T("Кнопка «Все»", "«Баары» баскычы", "“All” button", "«Tümü» düğmesi", "«Hammasi» tugmasi"), "categories.show_all");
        Toggle(cats, T("Показывать число категорий", "Категориялардын санын көрсөтүү", "Show the number of categories", "Kategori sayısını göster", "Toifalar sonini ko'rsatish"), "categories.show_count");

        var products = Group(T("Товары", "Товарлар", "Products", "Ürünler", "Mahsulotlar"));
        TextField(products, T("Заголовок", "Аталыш", "Title", "Başlık", "Sarlavha"), "products.title", i18n: true);
        Slider(products, T("Колонок на компьютере", "Компьютерде мамычалар", "Columns on a computer", "Bilgisayarda sütun", "Kompyuterda ustunlar"), "products.columns.desktop", 2, 6, 1);
        Slider(products, T("Колонок на планшете", "Планшетте мамычалар", "Columns on a tablet", "Tablette sütun", "Planshetda ustunlar"), "products.columns.tablet", 2, 4, 1);
        Slider(products, T("Колонок на телефоне", "Телефондо мамычалар", "Columns on a phone", "Telefonda sütun", "Telefonda ustunlar"), "products.columns.mobile", 1, 3, 1);
        Slider(products, T("Товаров на странице", "Бетте товарлар", "Products per page", "Sayfa başına ürün", "Sahifadagi mahsulotlar"), "products.page_size", 12, 120, 12);
        Choice(products, T("Листание", "Барактоо", "Paging", "Sayfalama", "Varaqlash"), "products.pagination", new[]
        {
            ("pages", T("Страницы", "Барактар", "Pages", "Sayfalar", "Sahifalar")), ("load_more", T("Кнопка «Показать ещё»", "«Дагы көрсөтүү» баскычы", "“Show more” button", "«Daha fazla» düğmesi", "«Yana ko'rsatish» tugmasi")),
            ("infinite", T("Подгружать при прокрутке", "Жылдырганда жүктөө", "Load on scroll", "Kaydırınca yükle", "Aylantirganda yuklash")),
        });
        Choice(products, T("Порядок по умолчанию", "Демейки тартип", "Default order", "Varsayılan sıra", "Standart tartib"), "products.default_sort", new[]
        {
            ("default", T("Как в кассе", "Кассадагыдай", "As in the till", "Kasadaki gibi", "Kassadagidek")), ("name_asc", T("По названию А→Я", "Аталышы А→Я", "Name A→Z", "Ada göre A→Z", "Nomi A→Z")),
            ("price_asc", T("Сначала дешёвые", "Адегенде арзандары", "Cheapest first", "Önce ucuzlar", "Avval arzonlari")), ("price_desc", T("Сначала дорогие", "Адегенде кымбаттары", "Most expensive first", "Önce pahalılar", "Avval qimmatlari")),
            ("discount_desc", T("Сначала со скидкой", "Адегенде арзандатуулар", "Discounts first", "Önce indirimliler", "Avval chegirmalilar")),
        });
        Toggle(products, T("Показывать число товаров", "Товарлардын санын көрсөтүү", "Show the number of products", "Ürün sayısını göster", "Mahsulotlar sonini ko'rsatish"), "products.show_count");
        Toggle(products, T("Скрывать товары, которых нет в наличии", "Жок товарларды жашыруу", "Hide out-of-stock products", "Stokta olmayanları gizle", "Mavjud bo'lmaganlarini yashirish"), "products.hide_out_of_stock");
        Toggle(products, T("Скрывать товары без цены", "Баасы жок товарларды жашыруу", "Hide products without a price", "Fiyatsız ürünleri gizle", "Narxsiz mahsulotlarni yashirish"), "products.hide_zero_price");

        var card = Group(T("Карточка товара", "Товардын карточкасы", "Product card", "Ürün kartı", "Mahsulot kartochkasi"));
        Choice(card, T("Вид", "Түрү", "Style", "Görünüm", "Ko'rinish"), "card.template", new[]
        {
            ("compact", T("Компактная", "Компакттуу", "Compact", "Kompakt", "Ixcham")), ("standard", T("Обычная (как сейчас)", "Кадимки (азыркыдай)", "Standard (as now)", "Standart (şimdiki gibi)", "Oddiy (hozirgidek)")),
            ("large", T("Крупная", "Чоң", "Large", "Büyük", "Katta")), ("list", T("Строкой", "Сап менен", "Row", "Satır", "Qator")),
        });
        Choice(card, T("Форма фото", "Сүрөттүн формасы", "Photo shape", "Fotoğraf biçimi", "Rasm shakli"), "card.photo_ratio", new[] { ("1:1", "1:1"), ("4:3", "4:3"), ("3:4", "3:4"), ("16:9", "16:9") });
        Choice(card, T("Фото в карточке", "Карточкадагы сүрөт", "Photo in the card", "Karttaki fotoğraf", "Kartochkadagi rasm"), "card.photo_fit", new[]
        {
            ("contain", T("Целиком", "Толугу менен", "Whole photo", "Tamamı", "To'liq")), ("cover", T("На всю карточку", "Бүт карточкага", "Fill the card", "Kartı doldur", "Butun kartochkaga")),
        });
        Choice(card, T("Где цена", "Баа кайда", "Price position", "Fiyat konumu", "Narx qayerda"), "card.price_position", new[]
        {
            ("photo_corner", T("В углу фото", "Сүрөттүн бурчунда", "Photo corner", "Fotoğraf köşesinde", "Rasm burchagida")),
            ("under_name", T("Под названием", "Аталыштын астында", "Under the name", "Adın altında", "Nom ostida")),
        });
        TextField(card, T("Надпись, когда нет фото", "Сүрөт жок болгондогу жазуу", "Text when there is no photo", "Fotoğraf yokken metin", "Rasm bo'lmaganda yozuv"), "card.placeholder_text", i18n: true);
        foreach (var (key, label) in new[]
                 {
                     ("old_price", T("Старая цена", "Эски баа", "Old price", "Eski fiyat", "Eski narx")),
                     ("discount_badge", T("Значок скидки", "Арзандатуу белгиси", "Discount badge", "İndirim rozeti", "Chegirma belgisi")),
                     ("new_badge", T("Значок «Новинка»", "«Жаңылык» белгиси", "“New” badge", "«Yeni» rozeti", "«Yangi» belgisi")),
                     ("category", T("Категория", "Категория", "Category", "Kategori", "Toifa")),
                     ("unit", T("Единица (шт, кг)", "Бирдик (даана, кг)", "Unit (pcs, kg)", "Birim (adet, kg)", "Birlik (dona, kg)")),
                     ("description", T("Описание", "Сүрөттөмө", "Description", "Açıklama", "Tavsif")),
                     ("add_button", T("Кнопка «В корзину»", "«Себетке» баскычы", "“Add to cart” button", "«Sepete ekle» düğmesi", "«Savatga» tugmasi")),
                     ("quantity_stepper", T("Выбор количества", "Санын тандоо", "Quantity selector", "Adet seçici", "Miqdor tanlash")),
                 })
            Toggle(card, T("Показывать: ", "Көрсөтүү: ", "Show: ", "Göster: ", "Ko'rsatish: ") + label, "card.show." + key);
        Choice(card, T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq"), "card.show.stock", new[]
        {
            ("hidden", T("Не показывать", "Көрсөтпөө", "Hide", "Gösterme", "Ko'rsatmaslik")), ("low_only", T("Только когда мало", "Аз болгондо гана", "Only when low", "Yalnızca azken", "Faqat kam bo'lganda")),
            ("always", T("Всегда", "Дайыма", "Always", "Her zaman", "Doim")),
        });
        Slider(card, T("«Новинка» — сколько дней", "«Жаңылык» — канча күн", "“New” — how many days", "«Yeni» — kaç gün", "«Yangi» — necha kun"), "card.new_badge_days", 1, 60, 1);
        TextField(card, T("Текст значка «Новинка»", "«Жаңылык» белгисинин тексти", "“New” badge text", "«Yeni» rozeti metni", "«Yangi» belgisi matni"), "card.new_badge_text", i18n: true);
        TextField(card, T("Надпись на кнопке «В корзину»", "«Себетке» баскычындагы жазуу", "“Add to cart” button text", "«Sepete ekle» düğme metni", "«Savatga» tugmasidagi yozuv"), "card.add_button_text", i18n: true);
        Toggle(card, T("Тень у карточки", "Карточканын көлөкөсү", "Card shadow", "Kart gölgesi", "Kartochka soyasi"), "card.shadow");
        Toggle(card, T("Рамка у карточки", "Карточканын алкагы", "Card border", "Kart kenarlığı", "Kartochka ramkasi"), "card.border");

        var cart = Group(T("Корзина и заказ", "Себет жана заказ", "Cart and order", "Sepet ve sipariş", "Savat va buyurtma"));
        Choice(cart, T("Корзина", "Себет", "Cart", "Sepet", "Savat"), "cart.style", new[]
        {
            ("drawer", T("Панель сбоку (как сейчас)", "Капталдагы панель (азыркыдай)", "Side panel (as now)", "Yan panel (şimdiki gibi)", "Yon panel (hozirgidek)")),
            ("page", T("Отдельная страница", "Өзүнчө барак", "Separate page", "Ayrı sayfa", "Alohida sahifa")),
        });
        var fieldModes = new[]
        {
            ("required", T("Обязательно", "Милдеттүү", "Required", "Zorunlu", "Majburiy")), ("optional", T("По желанию", "Каалоосу боюнча", "Optional", "İsteğe bağlı", "Ixtiyoriy")),
            ("hidden", T("Не спрашивать", "Сурабоо", "Don't ask", "Sorma", "So'ramaslik")),
        };
        Choice(cart, T("Телефон покупателя", "Кардардын телефону", "Customer phone", "Müşteri telefonu", "Xaridor telefoni"), "cart.fields.phone", fieldModes);
        Choice(cart, T("Имя", "Аты", "Name", "Ad", "Ism"), "cart.fields.name", fieldModes);
        Choice(cart, T("Адрес", "Дарек", "Address", "Adres", "Manzil"), "cart.fields.address", fieldModes);
        Choice(cart, T("Комментарий", "Комментарий", "Comment", "Yorum", "Izoh"), "cart.fields.comment", fieldModes);
        NumberField(cart, T("Минимальная сумма заказа, сом", "Заказдын минималдуу суммасы, сом", "Minimum order, som", "Asgari sipariş, som", "Eng kam buyurtma, so'm"), "cart.min_order_total");
        Toggle(cart, T("Самовывоз", "Өзү алып кетүү", "Pickup", "Gel-al", "Olib ketish"), "cart.delivery.pickup");
        Toggle(cart, T("Доставка", "Жеткирүү", "Delivery", "Teslimat", "Yetkazib berish"), "cart.delivery.delivery");
        // 2026-11-08 (ответ Умара 08.11, п.38 Б-94): «Примерить в магазине»; по умолчанию включено — выключить можно только явным false.
        var tryOn = new CheckBox { Content = T("Разрешить примерку в магазине (товар в резерве на 24 часа, доставка 0)", "Дүкөндө кийип көрүүгө уруксат (товар 24 саат резервде, жеткирүү 0)", "Allow trying on in the store (item held for 24 hours, delivery 0)", "Mağazada denemeye izin ver (ürün 24 saat rezervde, teslimat 0)", "Do'konda kiyib ko'rishga ruxsat (mahsulot 24 soat zaxirada, yetkazib berish 0)"), IsChecked = Get("cart.delivery.try_on") is null || Flag("cart.delivery.try_on") };
        Use(tryOn, CheckBox.ForegroundProperty, "BrushText");
        tryOn.IsCheckedChanged += (_, _) => Set("cart.delivery.try_on", JsonValue.Create(tryOn.IsChecked == true));
        cart.Children.Add(tryOn);
        NumberField(cart, T("Стоимость доставки, сом", "Жеткирүүнүн баасы, сом", "Delivery fee, som", "Teslimat ücreti, som", "Yetkazish narxi, so'm"), "cart.delivery.delivery_fee");
        NumberField(cart, T("Бесплатная доставка от, сом", "Акысыз жеткирүү, сомдон", "Free delivery from, som", "Ücretsiz teslimat, som'dan", "Bepul yetkazish, so'mdan"), "cart.delivery.free_from");
        TextField(cart, T("Где доставляете", "Кайда жеткиресиз", "Delivery areas", "Teslimat bölgeleri", "Qayerga yetkazasiz"), "cart.delivery.zones_text", i18n: true);
        TextField(cart, T("Как оплатить", "Кантип төлөө", "How to pay", "Nasıl ödenir", "Qanday to'lash"), "cart.payment_text", i18n: true);
        Choice(cart, T("Куда приходит заказ", "Заказ кайда келет", "Where orders go", "Sipariş nereye gelir", "Buyurtma qayerga keladi"), "cart.order_channel", new[]
        {
            ("whatsapp", "WhatsApp"), ("server", T("В программу («Заказы с сайта»)", "Программага («Сайттан заказдар»)", "To the app (“Website orders”)", "Programa («Web sitesi siparişleri»)", "Dasturga («Saytdan buyurtmalar»)")),
            ("server_and_whatsapp", T("В программу и WhatsApp", "Программага жана WhatsApp'ка", "App and WhatsApp", "Program ve WhatsApp", "Dastur va WhatsApp")),
        });
        TextField(cart, T("Надпись на кнопке заказа", "Заказ баскычындагы жазуу", "Order button text", "Sipariş düğmesi metni", "Buyurtma tugmasidagi yozuv"), "cart.checkout_button_text", i18n: true);
        TextField(cart, T("Текст после заказа", "Заказдан кийинки текст", "Text after ordering", "Sipariş sonrası metin", "Buyurtmadan keyingi matn"), "cart.success_text", i18n: true);
        BuildTelegramGroup(); // 2026-11-01: Т4 — кнопки Telegram на сайте (SiteEditorWindow.Telegram.cs)
        BuildChatGroup(); // 2026-11-01: ИИ-1/ИИ-2 — «Чат на сайте»: помощник магазина и знания (SiteEditorWindow.Chat.cs)

        var footer = Group(T("Подвал сайта", "Сайттын төмөнкү бөлүгү", "Website footer", "Site alt bilgisi", "Sayt pastki qismi"));
        Toggle(footer, T("Показывать подвал", "Төмөнкү бөлүктү көрсөтүү", "Show the footer", "Alt bilgiyi göster", "Pastki qismni ko'rsatish"), "footer.enabled");
        TextField(footer, T("Адрес магазина", "Дүкөндүн дареги", "Shop address", "Mağaza adresi", "Do'kon manzili"), "footer.address", i18n: true);
        ListField(footer, T("Телефоны (через запятую)", "Телефондор (үтүр менен)", "Phones (comma-separated)", "Telefonlar (virgülle)", "Telefonlar (vergul bilan)"), "footer.phones");
        TextField(footer, T("Часы работы", "Иштөө убактысы", "Opening hours", "Çalışma saatleri", "Ish vaqti"), "footer.hours", i18n: true);
        foreach (var social in new[] { "instagram", "telegram", "whatsapp", "tiktok" })
            TextField(footer, char.ToUpperInvariant(social[0]) + social[1..], "footer.socials." + social, i18n: false);
        TextField(footer, T("Ссылка на карту (2ГИС, Google)", "Картага шилтеме (2ГИС, Google)", "Map link (2GIS, Google)", "Harita bağlantısı (2GIS, Google)", "Xaritaga havola (2GIS, Google)"), "footer.map_url", i18n: false);
        TextField(footer, T("Строка внизу (©)", "Төмөнкү сап (©)", "Bottom line (©)", "Alt satır (©)", "Pastki qator (©)"), "footer.copyright", i18n: true);

        var seo = Group(T("Поиск Google и соцсети", "Google издөө жана соцтармактар", "Google search and social", "Google arama ve sosyal ağlar", "Google qidiruvi va ijtimoiy tarmoqlar"));
        TextField(seo, T("Заголовок в поиске", "Издөөдөгү аталыш", "Title in search", "Aramadaki başlık", "Qidiruvdagi sarlavha"), "seo.title", i18n: true);
        TextField(seo, T("Описание в поиске", "Издөөдөгү сүрөттөмө", "Description in search", "Aramadaki açıklama", "Qidiruvdagi tavsif"), "seo.description", i18n: true, multiline: true);
        ImageField(seo, T("Картинка для ссылки в соцсетях", "Соцтармактагы шилтеме үчүн сүрөт", "Picture for social links", "Sosyal bağlantı resmi", "Ijtimoiy tarmoq havolasi uchun rasm"), "seo.og_image", "og");
        Toggle(seo, T("Показывать сайт в Google", "Сайтты Google'да көрсөтүү", "Show the website in Google", "Siteyi Google'da göster", "Saytni Google'da ko'rsatish"), "seo.indexing");
        LockInputs();
    }

    /// <summary>Галерея тем: превью, название, для какого магазина, «Применить»; нынешняя тема отмечена.</summary>
    // ── 2026-10-06, владелец: «добавь редактор к нашему ИИ звонку» — команды голосом или текстом из Нур Советника ──

    /// <summary>Открытый редактор сайта (раздел программы владельца); null — не открыт.</summary>
    public static SiteEditorWindow? Current { get; private set; }

    private bool _loadedOnce;

    /// <summary>Редактор загрузил черновик с сервера — команды можно выполнять.</summary>
    public bool IsReady => _loadedOnce;

    /// <summary>Похоже на команду редактору сайта (тема, стиль, опубликовать) — для звонка и чата советника.</summary>
    public static bool LooksLikeCommand(string phrase)
    {
        var t = phrase.ToLowerInvariant();
        var site = new[] { "сайт", "витрин", "тем", "стил", "оформлен", "дизайн", "website", "theme", "style", "site", "tema", "stil", "mavzu", "uslub", "sayt" }.Any(t.Contains);
        var publish = new[] { "опублик", "жарыяла", "publish", "yayınla", "e'lon" }.Any(t.Contains);
        return site && (publish || SiteThemeCatalog.MentionsTheme(t) || new[] { "тёмн", "темн", "светл", "dark", "light", "караңгы", "жарык" }.Any(t.Contains));
    }

    // 2026-10-27 (аудит редакторов, В-1): Нур Советник публиковал сайт на ВОПРОС «Как опубликовать сайт?» (слова «сайт» + «опублик»), и черновик
    // сразу видели покупатели. Теперь вопрос только объясняется, а публикация — только по повелительной форме («опубликуй сайт») и после
    // подтверждения в окне; нераспознанная форма («опубликовать сайт») тоже ничего не публикует, а подсказывает, как.

    private static readonly System.Text.RegularExpressions.Regex QuestionWords = new(
        @"\b(как|что|где|почему|зачем|куда|когда|можно|нужно ли|кантип|эмне|кайда|мүмкүнбү|how|what|where|why|when|can|could|should|nasıl|neden|nerede|ne zaman|qanday|nima|qayerda|nega|mumkinmi)\b",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex PublishImperative = new(
        @"(опубликуй|опубликуйте|жарыялагыла|\bжарыяла\b|жарыялаңыз|(?<!to )\bpublish\b|\byayınla\b|\byayınlayın\b|e'lon qil(ing|gin)?\b)",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Фраза — вопрос («Как опубликовать сайт?», «можно ли поставить тему?»): сайт не меняется, владельцу объясняют.</summary>
    public static bool IsQuestion(string phrase)
    {
        var t = phrase.ToLowerInvariant();
        return t.Contains('?') || QuestionWords.IsMatch(t);
    }

    /// <summary>Явная команда публикации: повелительная форма и не вопрос.</summary>
    public static bool IsPublishCommand(string phrase)
    {
        var t = phrase.ToLowerInvariant();
        return !IsQuestion(t) && PublishImperative.IsMatch(t);
    }

    /// <summary>Ответ на вопрос о сайте или на неясную фразу про публикацию — ничего не меняет.</summary>
    public static string PublishHowTo() => T(
        "Это вопрос или неясная команда, поэтому на сайте я ничего не менял. Чтобы опубликовать: откройте «Редактор сайта» и нажмите «Опубликовать» — или скажите «опубликуй сайт»; перед публикацией программа спросит подтверждение. Чтобы поставить тему: «поставь тему Ала-Тоо».",
        "Бул суроо же түшүнүксүз буйрук, ошондуктан сайтта эч нерсени өзгөрткөн жокмун. Жарыялоо үчүн: «Сайттын редакторун» ачып, «Жарыялоо» баскычын басыңыз — же «сайтты жарыяла» деңиз; жарыялоодон мурун программа ырастоону сурайт. Тема коюу үчүн: «Ала-Тоо темасын кой».",
        "This is a question or an unclear command, so I changed nothing on the website. To publish: open the “Website editor” and press “Publish” — or say “publish the website”; the program asks for confirmation first. To set a theme: “set the Ala-Too theme”.",
        "Bu bir soru veya belirsiz bir komut, bu yüzden sitede hiçbir şeyi değiştirmedim. Yayınlamak için: «Web sitesi düzenleyici»yi açıp «Yayınla»ya basın — ya da «siteyi yayınla» deyin; yayından önce program onay ister. Tema için: «Ala-Too temasını koy».",
        "Bu savol yoki tushunarsiz buyruq, shuning uchun saytda hech narsani o'zgartirmadim. E'lon qilish uchun: «Sayt muharriri»ni ochib, «E'lon qilish»ni bosing — yoki «saytni e'lon qil» deng; e'lon qilishdan oldin dastur tasdiq so'raydi. Mavzu uchun: «Ala-Too mavzusini qo'y».");

    /// <summary>Выполнить команду: «поставь тему Ала-Тоо» — тема в черновик (без вопроса: голос — уже подтверждение),
    /// «тёмный стиль» — стиль, «опубликуй сайт» — публикация (только после подтверждения). Ответ — что сделано; null — команда не понята.</summary>
    public async Task<string?> VoiceCommandAsync(string phrase)
    {
        var t = phrase.ToLowerInvariant();
        if (IsQuestion(t))
            return PublishHowTo(); // 2026-10-27 (В-1): вопрос ничего не меняет
        if (_locked)
            return T("Редактор сайта сейчас только для просмотра — сохранять изменения сервер не разрешает.", "Сайттын редактору азыр көрүү үчүн гана — сервер өзгөртүүнү сактоого уруксат бербейт.",
                "The website editor is view-only right now — the server doesn't allow saving.", "Site düzenleyici şu an yalnızca görüntüleme modunda — sunucu kaydetmeye izin vermiyor.",
                "Sayt muharriri hozir faqat ko'rish uchun — server saqlashga ruxsat bermaydi.");
        var done = new List<string>();
        // 2026-10-27: слова тем — из данных (voice_words), самое длинное совпадение первым («тёмный люкс» раньше «тёмн»).
        if (SiteThemeCatalog.FindByWords(t, UserPreferences.Instance.MarketSphere) is { } theme)
        {
            done.Add(await ApplyThemeAsync(theme, confirm: false).ConfigureAwait(true)
                ? T($"Тема «{theme.Name}» поставлена в черновик.", $"«{theme.Name}» темасы долбоорго коюлду.", $"The “{theme.Name}” theme is in the draft.",
                    $"«{theme.Name}» teması taslağa kondu.", $"«{theme.Name}» mavzusi qoralamaga qo'yildi.")
                : T($"Тему «{theme.Name}» поставить не получилось.", $"«{theme.Name}» темасын коюу болбой калды.", $"Couldn't apply the “{theme.Name}” theme.",
                    $"«{theme.Name}» teması uygulanamadı.", $"«{theme.Name}» mavzusini qo'yib bo'lmadi."));
        }
        else if (new[] { "стил", "style", "stil", "uslub" }.Any(t.Contains)
                 && Presets().FirstOrDefault(p => t.Contains(p.Name.ToLowerInvariant()) || t.Contains(p.Code)
                                                  || (p.Code == "dark" && new[] { "тёмн", "темн", "караңгы" }.Any(t.Contains))) is { Code.Length: > 0 } preset)
        {
            await ApplyPresetAsync(preset.Code).ConfigureAwait(true);
            done.Add(T($"Стиль «{preset.Name}» поставлен в черновик.", $"«{preset.Name}» стили долбоорго коюлду.", $"The “{preset.Name}” style is in the draft.",
                $"«{preset.Name}» stili taslağa kondu.", $"«{preset.Name}» uslubi qoralamaga qo'yildi."));
        }
        if (new[] { "опублик", "жарыяла", "publish", "yayınla", "e'lon" }.Any(t.Contains) && !IsPublishCommand(t))
            done.Add(PublishHowTo()); // 2026-10-27 (В-1): «опубликовать сайт» без повелительной формы — не команда
        else if (new[] { "опублик", "жарыяла", "publish", "yayınla", "e'lon" }.Any(t.Contains))
        {
            // 2026-10-27 (В-1): публикация видна покупателям сразу — перед ней всегда окно подтверждения.
            if (!_hasUnpublished && HasUnsavedChanges != true && done.Count == 0) // 2026-11-01 (В2-07): учитываем и отдельные очереди (Telegram, знания)
            {
                done.Add(T("Нечего публиковать — на сайте уже всё опубликовано.", "Жарыялоого эч нерсе жок — сайтта баары жарыяланган.", "Nothing to publish — everything is already live.",
                    "Yayınlanacak bir şey yok — her şey zaten yayında.", "E'lon qiladigan narsa yo'q — hammasi allaqachon e'lon qilingan."));
                return string.Join(" ", done);
            }
            var okPublish = await ConfirmAsync(
                T("Опубликовать сайт? Покупатели сразу увидят текущий черновик.", "Сайтты жарыялайсызбы? Кардарлар азыркы долбоорду дароо көрөт.",
                    "Publish the website? Customers will see the current draft right away.", "Site yayınlansın mı? Müşteriler mevcut taslağı hemen görür.",
                    "Sayt e'lon qilinsinmi? Xaridorlar joriy qoralamani darhol ko'radi.") + (MisfitPublishNote() is { Length: > 0 } voiceNote ? " " + voiceNote : ""),
                T("Опубликовать", "Жарыялоо", "Publish", "Yayınla", "E'lon qilish"), T("Не публиковать", "Жарыялабоо", "Don't publish", "Yayınlama", "E'lon qilmaslik")).ConfigureAwait(true);
            if (!okPublish)
            {
                done.Add(T("Публикация отменена — сайт не менялся.", "Жарыялоо жокко чыгарылды — сайт өзгөргөн жок.", "Publishing cancelled — the website is unchanged.",
                    "Yayın iptal edildi — site değişmedi.", "E'lon qilish bekor qilindi — sayt o'zgarmadi."));
                return string.Join(" ", done);
            }
            var outcome = await PublishAsync(askMisfit: false).ConfigureAwait(true); // предупреждение о теме не той сферы — уже в тексте подтверждения выше
            if (outcome == 1) // 2026-11-01 (В2-07): отказ на вопросе про непринятые правки — не «ошибка»
            {
                done.Add(T("Публикация отменена — сайт не менялся.", "Жарыялоо жокко чыгарылды — сайт өзгөргөн жок.", "Publishing cancelled — the website is unchanged.",
                    "Yayın iptal edildi — site değişmedi.", "E'lon qilish bekor qilindi — sayt o'zgarmadi."));
                return string.Join(" ", done);
            }
            done.Add(outcome != 0
                ? T("Опубликовать не получилось — сообщение в редакторе.", "Жарыялоо болбой калды — билдирүү редактордо.", "Publishing failed — see the editor message.",
                    "Yayınlanamadı — düzenleyicideki mesaja bakın.", "E'lon qilib bo'lmadi — muharrirdagi xabarga qarang.")
                : T($"Опубликовано (версия {_version}); новый вид — на market.nurcrm.kg.", $"Жарыяланды (версия {_version}); жаңы көрүнүш — market.nurcrm.kg дарегинде.",
                    $"Published (version {_version}); the new look is on market.nurcrm.kg.", $"Yayınlandı (sürüm {_version}); yeni görünüm market.nurcrm.kg'de.",
                    $"E'lon qilindi (versiya {_version}); yangi ko'rinish: market.nurcrm.kg."));
        }
        if (done.Count > 0)
            PosLogger.Log($"Редактор сайта: команда Нур Советника выполнена ({done.Count}).", "INFO");
        return done.Count > 0 ? string.Join(" ", done) : null;
    }

    /// <summary>Предупреждения сервера о контрасте после темы — под сообщением о теме (у готовых тем их быть не должно).</summary>
    private void ShowWarningsAppend(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("warnings", out var w) || w.ValueKind != JsonValueKind.Array || w.GetArrayLength() == 0)
            return;
        var text = _bannerText.Text;
        ShowWarnings(data);
        _bannerText.Text = text + "\n" + _bannerText.Text;
    }

    private IEnumerable<(string Code, string Name)> Presets()
    {
        if (_options.ValueKind == JsonValueKind.Object && _options.TryGetProperty("presets", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
        {
            foreach (var p in list.EnumerateArray())
            {
                var code = p.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "";
                var name = p.TryGetProperty("name", out var n) ? (n.ValueKind == JsonValueKind.Object ? (n.TryGetProperty(_lang, out var ln) ? ln.GetString() : n.EnumerateObject().FirstOrDefault().Value.GetString()) : n.GetString()) : code;
                if (code.Length > 0)
                    yield return (code, name ?? code);
            }
            yield break;
        }
        yield return ("classic", T("Классика", "Классика", "Classic", "Klasik", "Klassika"));
        yield return ("dark", T("Тёмный", "Караңгы", "Dark", "Koyu", "Qorong'i"));
        yield return ("minimal", T("Минимализм", "Минимализм", "Minimal", "Minimal", "Minimalizm"));
        yield return ("fresh", T("Свежий", "Жаңы", "Fresh", "Ferah", "Yangi"));
        yield return ("kyrgyz", T("Кыргызский", "Кыргызча", "Kyrgyz", "Kırgız", "Qirg'izcha"));
        yield return ("premium", T("Премиум", "Премиум", "Premium", "Premium", "Premium"));
    }

    private IEnumerable<string> Fonts()
    {
        var list = new List<string>();
        if (_options.ValueKind == JsonValueKind.Object && _options.TryGetProperty("fonts", out var fonts) && fonts.ValueKind == JsonValueKind.Array)
            foreach (var f in fonts.EnumerateArray())
                if ((f.ValueKind == JsonValueKind.Object && f.TryGetProperty("family", out var fam) ? fam.GetString() : f.ValueKind == JsonValueKind.String ? f.GetString() : null) is { Length: > 0 } name)
                    list.Add(name);
        if (list.Count == 0)
            list.AddRange(new[] { "Inter", "Roboto", "Roboto Condensed", "Montserrat", "Nunito", "PT Sans", "Noto Sans" });
        var current = Str("theme.font.family");
        if (current.Length > 0 && !list.Contains(current))
            list.Insert(0, current);
        return list;
    }

    /// <summary>Разделы страницы: включить или выключить и поменять порядок (массив sections сервер заменяет целиком).</summary>
    private void BuildSections(StackPanel host)
    {
        host.Children.Clear();
        if (Get("sections") is not JsonArray sections)
            return;
        for (var i = 0; i < sections.Count; i++)
        {
            if (sections[i] is not JsonObject s)
                continue;
            var index = i;
            var type = s["type"]?.ToString() ?? "";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            var check = new CheckBox { Content = SectionName(type), IsChecked = s["enabled"]?.ToString() == "true", VerticalAlignment = VerticalAlignment.Center };
            Use(check, CheckBox.ForegroundProperty, "BrushText");
            check.IsCheckedChanged += (_, _) =>
            {
                var copy = (JsonArray)sections.DeepClone();
                ((JsonObject)copy[index]!)["enabled"] = check.IsChecked == true;
                Set("sections", copy);
            };
            row.Children.Add(check);
            var up = SmallButton("↑", index > 0);
            up.Click += (_, _) => MoveSection(index, -1, host);
            Grid.SetColumn(up, 1);
            row.Children.Add(up);
            var down = SmallButton("↓", index < sections.Count - 1);
            down.Click += (_, _) => MoveSection(index, 1, host);
            Grid.SetColumn(down, 2);
            row.Children.Add(down);
            host.Children.Add(row);
        }
    }

    private void MoveSection(int index, int delta, StackPanel host)
    {
        if (Get("sections") is not JsonArray sections || index + delta < 0 || index + delta >= sections.Count)
            return;
        var copy = (JsonArray)sections.DeepClone();
        var item = copy[index];
        copy.RemoveAt(index);
        copy.Insert(index + delta, item);
        Set("sections", copy);
        BuildSections(host);
    }

    private Button SmallButton(string text, bool enabled)
    {
        var b = new Button { Content = text, Width = 34, Height = 30, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), IsEnabled = enabled, HorizontalContentAlignment = HorizontalAlignment.Center };
        Use(b, Button.BackgroundProperty, "BrushPanelSoft");
        Use(b, Button.ForegroundProperty, "BrushText");
        return b;
    }

    private static string SectionName(string type) => type switch
    {
        "announcement" => T("Объявление", "Кулактандыруу", "Announcement", "Duyuru", "E'lon"),
        "hero" => T("Главный блок", "Башкы блок", "Main block", "Ana blok", "Asosiy blok"),
        "banners" => T("Рекламные баннеры", "Жарнама баннерлери", "Ad banners", "Reklam bannerları", "Reklama bannerlari"),
        "categories" => T("Категории", "Категориялар", "Categories", "Kategoriler", "Toifalar"),
        "promo_blocks" => T("Блоки акций", "Акция блоктору", "Promotion blocks", "Kampanya blokları", "Aksiya bloklari"),
        "products" => T("Все товары", "Бардык товарлар", "All products", "Tüm ürünler", "Barcha mahsulotlar"),
        "collections" => T("Коллекции", "Коллекциялар", "Collections", "Koleksiyonlar", "Kolleksiyalar"), // 2026-11-08 (п.37, Б-93)
        "featured" => T("Избранные товары", "Тандалган товарлар", "Featured products", "Öne çıkan ürünler", "Tanlangan mahsulotlar"),
        "new_arrivals" => T("Новинки", "Жаңылыктар", "New arrivals", "Yeni gelenler", "Yangiliklar"),
        "on_sale" => T("Со скидкой", "Арзандатуу менен", "On sale", "İndirimde", "Chegirmada"),
        "text" => T("Текст", "Текст", "Text", "Metin", "Matn"),
        "contacts" => T("Контакты", "Байланыштар", "Contacts", "İletişim", "Kontaktlar"),
        _ => type,
    };

    // ───────────────────────────────────────────── поля

    private StackPanel Group(string title, bool open = false)
    {
        var body = new StackPanel { Spacing = 12, Margin = new Thickness(0, 10, 0, 4), IsVisible = open };
        _editor.Children.Add(Card(title, body, open));
        return body;
    }

    private Border Card(string title, StackPanel body, bool open)
    {
        body.IsVisible = open;
        var arrow = new ThemedText("NurFontBody") { Text = open ? "▾" : "▸", VerticalAlignment = VerticalAlignment.Center };
        Use(arrow, TextBlock.ForegroundProperty, "BrushTextSoft");
        var caption = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Use(caption, TextBlock.ForegroundProperty, "BrushText");
        var headRow = new StackPanel { Orientation = Orientation.Horizontal };
        headRow.Children.Add(arrow);
        headRow.Children.Add(caption);
        var head = new Button
        {
            Content = headRow, Tag = "head", Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(2, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Cursor = new Cursor(StandardCursorType.Hand),
        };
        var stack = new StackPanel();
        head.Click += (_, _) =>
        {
            // 2026-10-20 (живой аудит: редактор открывался ~50 с): свёрнутая группа не входит в дерево окна, пока её не раскрыли
            // в первый раз — стили, раскладка и элементы для диктора создаются только для открытых групп.
            if (body.Parent is null)
            {
                _editorReady = false; // как в BuildEditor: первая раскладка полей не считается правкой
                stack.Children.Add(body);
                LockInputs(body);
                Dispatcher.UIThread.Post(() => _editorReady = true, DispatcherPriority.Background);
            }
            body.IsVisible = !body.IsVisible;
            arrow.Text = body.IsVisible ? "▾" : "▸";
        };
        stack.Children.Add(head);
        if (open)
            stack.Children.Add(body);
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), BorderThickness = new Thickness(1), Child = stack };
        Use(card, Border.BackgroundProperty, "BrushPanel");
        Use(card, Border.BorderBrushProperty, "BrushBorder");
        return card;
    }

    private TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Use(t, TextBlock.ForegroundProperty, "BrushText");
        return t;
    }

    private TextBlock Hint(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private StackPanel Field(StackPanel host, string label)
    {
        var field = new StackPanel { Spacing = 5 };
        field.Children.Add(Label(label));
        host.Children.Add(field);
        return field;
    }

    private Button Chip(string text, bool selected)
    {
        var b = new Button
        {
            Content = text, MinHeight = 34, Padding = new Thickness(12, 4), CornerRadius = new CornerRadius(17), FontSize = 13, Margin = new Thickness(0, 0, 6, 6),
            BorderThickness = new Thickness(selected ? 2 : 1), Focusable = false, FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
        };
        // 2026-10-19, этап О10: чип выбора — общий sec-chip (обводка, выбранный тёмно-синий), был бледно-жёлтый с рыжей рамкой.
        b.BorderThickness = new Thickness(1);
        b.Classes.Add("sec-chip");
        UiKit.SetActive(b, selected);
        return b;
    }

    private void Choice(StackPanel host, string label, string path, (string Value, string Label)[] options)
    {
        var field = Field(host, label);
        var wrap = new WrapPanel();
        void Render()
        {
            wrap.Children.Clear();
            var current = Str(path);
            foreach (var (value, text) in options)
            {
                var chip = Chip(text, value == current);
                chip.Click += (_, _) =>
                {
                    Set(path, JsonValue.Create(value));
                    Render();
                };
                wrap.Children.Add(chip);
            }
        }
        Render();
        field.Children.Add(wrap);
    }

    private void Toggle(StackPanel host, string label, string path)
    {
        var check = new CheckBox { Content = label, IsChecked = Flag(path) };
        Use(check, CheckBox.ForegroundProperty, "BrushText");
        check.IsCheckedChanged += (_, _) => Set(path, JsonValue.Create(check.IsChecked == true));
        host.Children.Add(check);
    }

    private void TextField(StackPanel host, string label, string path, bool i18n, bool multiline = false)
    {
        var field = Field(host, label);
        var box = OwnerSizing.ControlHeight(new TextBox { Text = Str(path), VerticalContentAlignment = VerticalAlignment.Center, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap }); // 2026-12-25 (волна 2, п. 4): было MinHeight = 38
        if (multiline)
            box.Height = 76;
        box.TextChanged += (_, _) =>
        {
            var text = box.Text ?? "";
            if (i18n)
                Set(path + "." + _lang, JsonValue.Create(text));
            else
                Set(path, text.Trim().Length == 0 ? null : JsonValue.Create(text.Trim()));
        };
        field.Children.Add(box);
    }

    private void NumberField(StackPanel host, string label, string path)
    {
        var field = Field(host, label);
        var value = Number(path);
        var box = OwnerSizing.ControlHeight(new TextBox { Classes = { "digits" }, Text = value is { } v ? v.ToString("0.##", CultureInfo.InvariantCulture) : "", Watermark = T("не задано", "коюлган эмес", "not set", "ayarlanmadı", "belgilanmagan"), Width = 180, HorizontalAlignment = HorizontalAlignment.Left }); // 2026-12-25 (волна 2, п. 4): было MinHeight = 38
        box.TextChanged += (_, _) =>
        {
            var text = (box.Text ?? "").Replace(',', '.').Replace(" ", "");
            if (text.Length == 0)
                Set(path, null);
            else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0)
                Set(path, JsonValue.Create(d));
        };
        field.Children.Add(box);
    }

    private void ListField(StackPanel host, string label, string path)
    {
        var field = Field(host, label);
        var current = Get(path) is JsonArray arr ? string.Join(", ", arr.Select(x => x?.ToString())) : "";
        var box = OwnerSizing.ControlHeight(new TextBox { Text = current }); // 2026-12-25 (волна 2, п. 4): было MinHeight = 38
        box.TextChanged += (_, _) =>
        {
            var items = (box.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Set(path, new JsonArray(items.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()));
        };
        field.Children.Add(box);
    }

    private void Slider(StackPanel host, string label, string path, double min, double max, double step)
    {
        var field = Field(host, label);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var value = Math.Clamp(Number(path) ?? min, min, max);
        var slider = new Avalonia.Controls.Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = step, IsSnapToTickEnabled = true };
        var shown = new TextBlock { Text = Format(value, step), Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
        Use(shown, TextBlock.ForegroundProperty, "BrushText");
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty)
                return;
            var v = Math.Round(slider.Value / step) * step;
            shown.Text = Format(v, step);
            Set(path, step < 1 ? JsonValue.Create(Math.Round(v, 2)) : JsonValue.Create((int)Math.Round(v)));
        };
        row.Children.Add(slider);
        Grid.SetColumn(shown, 1);
        row.Children.Add(shown);
        field.Children.Add(row);
    }

    private static string Format(double v, double step) => step < 1 ? v.ToString("0.0#", CultureInfo.CurrentCulture) : v.ToString("0", CultureInfo.InvariantCulture);

    private static readonly string[] Palette =
    {
        "#111827", "#374151", "#6B7280", "#9CA3AF", "#E5E7EB", "#FFFFFF",
        "#F7D74F", "#F59E0B", "#F97316", "#EF4444", "#C8102E", "#EC4899",
        "#8B5CF6", "#6366F1", "#3B82F6", "#0EA5E9", "#14B8A6", "#22C55E",
        "#15803D", "#065F46", "#7C2D12", "#F5F6F8", "#FEF3C7", "#181F2B",
    };

    private void ColorField(StackPanel host, string label, string path)
    {
        _labels[path] = label;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        row.Children.Add(Label(label));
        var current = Str(path);
        var swatch = new Button { Tag = "swatch", Width = 34, Height = 30, Padding = new Thickness(0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(8, 0) };
        Use(swatch, Button.BorderBrushProperty, "BrushBorder");
        var box = new TextBox { Text = current, Width = 96, MinHeight = 32, FontFamily = new FontFamily("Consolas, monospace") };
        void Paint(string hex)
        {
            if (Color.TryParse(hex, out var c))
                swatch.Background = new SolidColorBrush(c);
        }
        Paint(current);
        // 2026-10-22 (модалки, пакет 4): клетки палитры 44 px (были 28) — попадать пальцем на моноблоке.
        var palette = new WrapPanel { Width = 6 * 50 };
        var flyout = new Flyout { Content = palette, Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var hex in Palette)
        {
            var cell = new Button { Width = 44, Height = 44, Margin = new Thickness(3), Padding = new Thickness(0), CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.Parse(hex)), BorderThickness = new Thickness(1) };
            Use(cell, Button.BorderBrushProperty, "BrushBorder");
            ToolTip.SetTip(cell, hex);
            cell.Click += (_, _) =>
            {
                box.Text = hex;
                flyout.Hide();
            };
            palette.Children.Add(cell);
        }
        swatch.Flyout = flyout;
        box.TextChanged += (_, _) =>
        {
            var hex = (box.Text ?? "").Trim().ToUpperInvariant();
            if (!hex.StartsWith('#'))
                hex = "#" + hex;
            if (System.Text.RegularExpressions.Regex.IsMatch(hex, "^#[0-9A-F]{6}$"))
            {
                Paint(hex);
                if (hex != Str(path).ToUpperInvariant())
                    Set(path, JsonValue.Create(hex));
            }
        };
        Grid.SetColumn(swatch, 1);
        Grid.SetColumn(box, 2);
        row.Children.Add(swatch);
        row.Children.Add(box);
        host.Children.Add(row);
    }

    /// <summary>Картинка: загрузка на сервер (showcase/media/, multipart file + kind), в документ — номер картинки.</summary>
    private void ImageField(StackPanel host, string label, string path, string kind)
    {
        var field = Field(host, label);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var state = Hint(string.IsNullOrWhiteSpace(Str(path)) && Get(path) is not JsonObject
            ? T("не загружена", "жүктөлгөн эмес", "not uploaded", "yüklenmedi", "yuklanmagan")
            : T("загружена", "жүктөлгөн", "uploaded", "yüklendi", "yuklangan"));
        state.VerticalAlignment = VerticalAlignment.Center;
        var upload = UiKit.Ghost(this, T("Загрузить…", "Жүктөө…", "Upload…", "Yükle…", "Yuklash…"));
        OwnerSizing.ControlHeight(upload, exact: true); // 2026-12-25 (волна 2, п. 4): «Загрузить…» и «Убрать» — токен NurHeightControl (было 34 числом)
        var remove = UiKit.Ghost(this, T("Убрать", "Алып салуу", "Remove", "Kaldır", "Olib tashlash"));
        OwnerSizing.ControlHeight(remove, exact: true);
        remove.Click += (_, _) =>
        {
            Set(path, null);
            state.Text = T("не загружена", "жүктөлгөн эмес", "not uploaded", "yüklenmedi", "yuklanmagan");
        };
        upload.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top is null)
                return;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType(T("Картинки", "Сүрөттөр", "Pictures", "Resimler", "Rasmlar")) { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp" } } },
            }).ConfigureAwait(true);
            var local = await NurMarketKassa.AvaloniaHost.Services.ImportFileBridge.TemporaryPathAsync(files.FirstOrDefault()).ConfigureAwait(true); // 2026-11-05 (А4-06): Android — временная копия
            if (local is null)
                return;
            state.Text = T("загружаю…", "жүктөлүүдө…", "uploading…", "yükleniyor…", "yuklanmoqda…");
            try
            {
                var data = await _api.UploadFileAsync("api/main/showcase/media/", "file", local, new Dictionary<string, string> { ["kind"] = kind }).ConfigureAwait(true);
                var id = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("id", out var idv) ? idv.ToString() : null;
                if (string.IsNullOrWhiteSpace(id))
                    throw new InvalidOperationException(T("сервер не вернул номер картинки", "сервер сүрөттүн номерин кайтарган жок", "the server returned no picture id", "sunucu resim numarası döndürmedi", "server rasm raqamini qaytarmadi"));
                Set(path, JsonValue.Create(id));
                state.Text = T("загружена", "жүктөлгөн", "uploaded", "yüklendi", "yuklangan");
                PosLogger.Log($"Редактор сайта: картинка ({kind}) загружена.", "INFO");
            }
            catch (Exception ex)
            {
                state.Text = T("не загрузилась: ", "жүктөлгөн жок: ", "upload failed: ", "yüklenemedi: ", "yuklanmadi: ") + ServerTelegramBotApi.DescribeFields(ex);
                PosLogger.Log($"Редактор сайта: картинка не загружена ({ex.Message}).", "WARNING");
            }
        };
        row.Children.Add(upload);
        row.Children.Add(remove);
        row.Children.Add(state);
        field.Children.Add(row);
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
