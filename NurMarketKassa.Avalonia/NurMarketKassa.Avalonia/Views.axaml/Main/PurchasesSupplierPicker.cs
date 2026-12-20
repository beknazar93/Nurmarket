using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Application;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-22 (закупки как в вебе): выбор поставщика с поиском — как «Выберите поставщика 🔍 ▾» и «+» сайта. Кнопка во всю ширину
/// (44 px) с выбранным поставщиком; нажатие — список с поиском по названию и цифрам телефона; рядом «＋» — новый поставщик (SupplierEditDialog,
/// те же реквизиты, что в «Поставщиках»). <see cref="AllowAll"/> — первая строка «Все поставщики» (фильтр истории).</summary>
public sealed class PurchasesSupplierPicker : Grid
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly SupplierApiService _svc;
    private readonly Button _button;
    private readonly TextBlock _text = new() { FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Left };
    private readonly Flyout _flyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search;
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly Button _add;
    private readonly Button _edit; // 2026-12-04 (видео клиента Umag, В8): «✎ Изменить поставщика» на месте
    private bool _showEdit;
    private bool _editing;
    private List<SupplierInfo> _all = new();
    private SupplierInfo? _selected;
    private bool _loading;
    private bool _fromMemory; // 2026-11-06 (Б-5): список взят из памяти кассы (нет связи) — в списке подсказка
    private DateTimeOffset? _cachedAt; // 2026-11-28: когда сохранённая копия получена с сервера (подпись «обновлено …» под кнопкой)
    private bool _loadFailed; // 2026-11-28: списка нет ни с сервера, ни из копии (первый запуск без связи) — в списке «не загрузился» и «Повторить», а не «Поставщиков пока нет»
    private readonly TextBlock _note = new() { FontSize = 12 /* 2026-11-29: 11,5 → 12 — минимальный кегль (AllOwnerSections_NoOverlap_Targets_Fonts) */,TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(2, 3, 0, 0), Name = "SuppliersCacheNote" };

    private Action? _recoveredHook;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DropRecoveredHook();
        base.OnDetachedFromVisualTree(e);
    }

    private void DropRecoveredHook()
    {
        if (_recoveredHook is not null)
        {
            ServerOutageMonitor.Recovered -= _recoveredHook;
            _recoveredHook = null;
        }
    }

    /// <summary>2026-11-07 (память владельца, Б-J1): подписка на статическое ServerOutageMonitor.Recovered — по СЛАБОЙ ссылке на выбор поставщика. Раньше замыкание держало его
    /// (а через родителей — всё окно «Закупки»), если окно закрывали, не отсоединив дерево, и если связь так и не возвращалась (или возвращалась, а подписка оставалась).
    /// Собранный выбор поставщика сам снимает свою подписку при ближайшем событии.</summary>
    private static Action MakeRecoveredHook(WeakReference<PurchasesSupplierPicker> weak)
    {
        Action? hook = null;
        hook = () =>
        {
            if (!weak.TryGetTarget(out var picker))
            {
                ServerOutageMonitor.Recovered -= hook;
                return;
            }

            Avalonia.Threading.Dispatcher.UIThread.Post(async () => { if (picker._fromMemory || picker._loadFailed) await picker.LoadAsync().ConfigureAwait(true); });
        };
        return hook;
    }

    /// <summary>2026-11-06 (Б-5): список поставщиков показан из памяти кассы, а не с сервера.</summary>
    public bool FromMemory => _fromMemory;

    public bool AllowAll { get; init; }

    /// <summary>2026-10-30: поля нового поставщика из накладной (SupplierResolve.Prefill) — «＋» откроет форму уже заполненной.</summary>
    public NurMarketKassa.AvaloniaHost.Views.Dialogs.SupplierResolve.Prefill? CreatePrefill { get; set; }
    public event Action<SupplierInfo?>? Changed;
    /// <summary>2026-12-04 (В8): реквизиты выбранного поставщика изменены здесь же (было, стало). <see cref="Changed"/> не вызывается: поставщик тот же,
    /// цены и товары приёма заново не подставляются.</summary>
    public event Action<SupplierInfo, SupplierInfo>? Edited;
    public SupplierInfo? Selected => _selected;
    public IReadOnlyList<SupplierInfo> All => _all;

    public PurchasesSupplierPicker(SupplierApiService svc)
    {
        _svc = svc;
        ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"); // 2026-12-04: средняя колонка — «✎», скрыта там, где ShowEdit не включён
        RowDefinitions = new RowDefinitions("Auto,Auto"); // 2026-11-28: вторая строка — подпись «из сохранённой копии» (скрыта, пока связь есть)
        Use(_note, TextBlock.ForegroundProperty, "BrushTextSoft");
        Grid.SetRow(_note, 1);
        Grid.SetColumnSpan(_note, 3);
        Children.Add(_note);
        var chevron = new TextBlock { Text = "▾", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Use(_text, TextBlock.ForegroundProperty, "BrushText");
        Use(chevron, TextBlock.ForegroundProperty, "BrushTextSoft");
        var inner = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _text, chevron } };
        Grid.SetColumn(chevron, 1);
        _button = new Button
        {
            Content = inner, Height = 44, MinHeight = 44, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
        };
        _button.Classes.Add("sec-outline");
        Children.Add(_button);

        _add = new Button
        {
            Content = "＋", Width = 44, Height = 44, MinHeight = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            FontSize = 18, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        _add.Classes.Add("sec-outline");
        var addName = T("Новый поставщик", "Жаңы жеткирүүчү", "New supplier", "Yeni tedarikçi", "Yangi yetkazib beruvchi");
        ToolTip.SetTip(_add, addName);
        Avalonia.Automation.AutomationProperties.SetName(_add, addName);
        _add.Click += async (_, _) => await CreateAsync().ConfigureAwait(true);
        Grid.SetColumn(_add, 2);
        Children.Add(_add);

        _edit = new Button
        {
            Content = "✎", Name = "SupplierEditButton", Width = 44, Height = 44, MinHeight = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            FontSize = 17, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsVisible = false,
        };
        _edit.Classes.Add("sec-outline");
        var editName = T("Изменить поставщика", "Жеткирүүчүнү өзгөртүү", "Edit the supplier", "Tedarikçiyi düzenle", "Yetkazib beruvchini tahrirlash");
        ToolTip.SetTip(_edit, editName);
        Avalonia.Automation.AutomationProperties.SetName(_edit, editName);
        _edit.Click += async (_, _) => await EditAsync().ConfigureAwait(true);
        Grid.SetColumn(_edit, 1);
        Children.Add(_edit);

        _search = new TextBox
        {
            Watermark = T("Поиск: название или телефон", "Издөө: аталышы же телефон", "Search: name or phone", "Ara: ad veya telefon", "Qidirish: nomi yoki telefon"),
            Height = 42, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(10), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14.5,
        };
        Avalonia.Automation.AutomationProperties.SetName(_search, _search.Watermark);
        UiKit.OnTypedDebounced(_search, RenderList); // 2026-11-01: пауза 250 мс (список поставщиков)
        _search.KeyDown += (_, e) =>
        {
            // Enter — первый найденный.
            if (e.Key == Key.Enter)
                RenderList(); // 2026-11-01: поиск с паузой — до Enter список мог не успеть обновиться
            if (e.Key == Key.Enter && _list.Children.OfType<Button>().FirstOrDefault() is { } first)
            {
                e.Handled = true;
                Pick(first.Tag as SupplierInfo);
            }
        };
        var scroll = new ScrollViewer { Content = _list, MaxHeight = 320, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var box = new StackPanel { Spacing = 8, Width = 380, Children = { _search, scroll } };
        _flyout.Content = box;
        _button.Flyout = _flyout;
        _flyout.Opened += (_, _) =>
        {
            _search.Text = "";
            RenderList();
            _search.Focus();
        };
        Render();
        Avalonia.Automation.AutomationProperties.SetName(_button, T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi"));
    }

    /// <summary>2026-11-06: открыть список поставщиков (вопрос «Поставщик не выбран» → «Выбрать поставщика»); курсор — в поиск.</summary>
    public void Open()
    {
        _button.Focus();
        _flyout.ShowAt(_button);
    }

    /// <summary>Скрыть «＋» (там, где новый поставщик не нужен).</summary>
    public bool ShowAdd
    {
        get => _add.IsVisible;
        set => _add.IsVisible = value;
    }

    /// <summary>2026-12-04 (В8): показывать «✎» у выбранного поставщика (только с правом менять поставщиков — тем же, что «＋»).</summary>
    public bool ShowEdit
    {
        get => _showEdit;
        set
        {
            _showEdit = value;
            Render();
        }
    }

    public async Task LoadAsync()
    {
        if (_loading)
            return;
        _loading = true;
        Render();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            // 2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся»): единая политика — сервер не ответил за 8 с (или отказал) — сохранённая копия сразу (SuppliersLoadPolicy);
            // раньше копию брали только после 40-секундного ожидания.
            var load = await _svc.ListWithSnapshotAsync(cts.Token).ConfigureAwait(true);
            _all = load.Items;
            _fromMemory = load.FromCache;
            _cachedAt = load.CachedAt;
            _loadFailed = false;
            if (load.FromCache)
            {
                // Связь вернулась — список обновляется сам (подсказка «обновится, когда появится интернет»).
                SubscribeRecovered();
                PosLogger.Log($"Закупки: поставщики взяты из сохранённой копии ({_all.Count}).", "WARNING");
            }
            else
            {
                DropRecoveredHook(); // 2026-11-07: список с сервера получен — ждать «связь вернулась» больше не нужно
                // 2026-11-06 (Б-5): удачный список запоминается в память кассы (и, с 2026-11-28, в полную копию) — без интернета (и при «предохранителе») окно возьмёт его.
                PurchaseReceivingService.RememberSuppliers(_all);
            }
            if (_selected is { } s)
                _selected = _all.FirstOrDefault(x => x.Id == s.Id) ?? s;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закупки: поставщики не загружены ({ex.Message}).", "WARNING");
            // Копии нет вовсе (первый запуск без связи) — список остаётся прежним (или пустым), в нём «не загрузился» и «Повторить»; связь вернётся — загрузится сам.
            _loadFailed = _all.Count == 0;
            if (_loadFailed)
                SubscribeRecovered();
        }
        finally
        {
            _loading = false;
            Render();
        }
    }

    /// <summary>2026-11-28: подписка на «связь вернулась» (по слабой ссылке, см. MakeRecoveredHook) — один раз.</summary>
    private void SubscribeRecovered()
    {
        if (_recoveredHook is not null)
            return;
        _recoveredHook = MakeRecoveredHook(new WeakReference<PurchasesSupplierPicker>(this));
        ServerOutageMonitor.Recovered += _recoveredHook;
    }

    /// <summary>Заполнить список без запроса (стенд снимков, переход из «Пополнения»).</summary>
    public void SetSuppliers(IEnumerable<SupplierInfo> suppliers)
    {
        _all = suppliers.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Render();
    }

    public void Select(string? supplierId, bool raise = true)
    {
        var s = string.IsNullOrEmpty(supplierId) ? null : _all.FirstOrDefault(x => x.Id == supplierId);
        _selected = s;
        Render();
        if (raise)
            Changed?.Invoke(s);
    }

    public void Select(SupplierInfo? s, bool raise = true)
    {
        if (s is not null && _all.All(x => x.Id != s.Id))
            _all = _all.Append(s).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _selected = s;
        Render();
        if (raise)
            Changed?.Invoke(s);
    }

    private void Pick(SupplierInfo? s)
    {
        _flyout.Hide();
        if (s?.Id == _selected?.Id)
            return;
        _selected = s;
        Render();
        Changed?.Invoke(s);
    }

    private void Render()
    {
        if (_edit is not null)
            _edit.IsVisible = _showEdit && _selected is not null && NurMarketKassa.AvaloniaHost.Views.Dialogs.SupplierResolve.CanCreate();
        _text.Text = _selected?.Name
                     ?? (_loading ? T("Загружаю поставщиков…", "Жеткирүүчүлөр жүктөлүүдө…", "Loading suppliers…", "Tedarikçiler yükleniyor…", "Yetkazib beruvchilar yuklanmoqda…")
                         : AllowAll ? T("Все поставщики", "Бардык жеткирүүчүлөр", "All suppliers", "Tüm tedarikçiler", "Barcha yetkazib beruvchilar")
                         : T("Выберите поставщика", "Жеткирүүчүнү тандаңыз", "Choose a supplier", "Tedarikçi seçin", "Yetkazib beruvchini tanlang"));
        Use(_text, TextBlock.ForegroundProperty, _selected is null && !AllowAll ? "BrushTextSoft" : "BrushText");
        _text.FontWeight = _selected is null ? FontWeight.Normal : FontWeight.SemiBold;
        // 2026-11-28: подпись под кнопкой — список из сохранённой копии (нет связи) или не загрузился; со связью скрыта.
        _note.IsVisible = !_loading && (_fromMemory || _loadFailed);
        _note.Text = _fromMemory
            ? T($"Нет связи — список из сохранённой копии ({Stamp(_cachedAt)})", $"Байланыш жок — тизме сакталган көчүрмөдөн ({Stamp(_cachedAt)})",
                $"No connection — the list is from the saved copy ({Stamp(_cachedAt)})", $"Bağlantı yok — liste kayıtlı kopyadan ({Stamp(_cachedAt)})",
                $"Aloqa yo'q — ro'yxat saqlangan nusxadan ({Stamp(_cachedAt)})")
            : _loadFailed
                ? T("Список поставщиков не загрузился — нет связи", "Жеткирүүчүлөр тизмеси жүктөлгөн жок — байланыш жок", "The supplier list didn't load — no connection",
                    "Tedarikçi listesi yüklenemedi — bağlantı yok", "Yetkazib beruvchilar ro'yxati yuklanmadi — aloqa yo'q")
                : "";
    }

    /// <summary>2026-11-28: время копии для подписи: сегодня — «14:05», раньше — «27.11 14:05».</summary>
    private static string Stamp(DateTimeOffset? at) =>
        at?.LocalDateTime is { } t ? (t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("dd.MM HH:mm")) : "—";

    private void RenderList()
    {
        _list.Children.Clear();
        if (_fromMemory)
        {
            var note = new TextBlock
            {
                Text = T($"Список поставщиков из сохранённой копии ({Stamp(_cachedAt)}) — обновится, когда появится интернет.", $"Жеткирүүчүлөр тизмеси сакталган көчүрмөдөн ({Stamp(_cachedAt)}) — интернет пайда болгондо жаңырат.",
                    $"The supplier list is from the saved copy ({Stamp(_cachedAt)}) — it will refresh when the internet is back.", $"Tedarikçi listesi kayıtlı kopyadan ({Stamp(_cachedAt)}) — internet gelince güncellenecek.",
                    $"Yetkazib beruvchilar ro'yxati saqlangan nusxadan ({Stamp(_cachedAt)}) — internet paydo bo'lganda yangilanadi."),
                FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 2, 6, 6),
            };
            Use(note, TextBlock.ForegroundProperty, "BrushTextSoft");
            _list.Children.Add(note);
        }
        // 2026-11-28: списка нет ни с сервера, ни из копии (первый запуск без связи) — понятное состояние с «Повторить», а не «Поставщиков пока нет» (список не пуст — он не загрузился).
        if (_all.Count == 0 && _loadFailed)
        {
            var failed = new TextBlock
            {
                Text = T("Список поставщиков не загрузился — нет связи. Он загрузится сам, когда появится интернет, или нажмите «Повторить».", "Жеткирүүчүлөр тизмеси жүктөлгөн жок — байланыш жок. Интернет пайда болгондо өзү жүктөлөт же «Кайталоо» басыңыз.",
                    "The supplier list didn't load — no connection. It will load by itself when the internet is back, or press “Retry”.", "Tedarikçi listesi yüklenemedi — bağlantı yok. İnternet gelince kendiliğinden yüklenir veya «Tekrar dene»ye basın.",
                    "Yetkazib beruvchilar ro'yxati yuklanmadi — aloqa yo'q. Internet paydo bo'lganda o'zi yuklanadi yoki «Qayta urinish»ni bosing."),
                FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 8),
            };
            Use(failed, TextBlock.ForegroundProperty, "BrushText");
            _list.Children.Add(failed);
            var retry = new Button
            {
                Content = StateBlock.RetryText, MinHeight = 44, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 0, 0, 6), VerticalContentAlignment = VerticalAlignment.Center,
            };
            retry.Classes.Add("sec-outline");
            Avalonia.Automation.AutomationProperties.SetName(retry, StateBlock.RetryText);
            retry.Click += async (_, _) => { await LoadAsync().ConfigureAwait(true); RenderList(); };
            _list.Children.Add(retry);
            return;
        }
        var q = (_search.Text ?? "").Trim();
        var digits = new string(q.Where(char.IsDigit).ToArray());
        if (AllowAll && q.Length == 0)
            _list.Children.Add(Row(null, T("Все поставщики", "Бардык жеткирүүчүлөр", "All suppliers", "Tüm tedarikçiler", "Barcha yetkazib beruvchilar"), ""));
        var shown = _all.Where(s => q.Length == 0 || SearchMatch.Matches(q, s.Name, s.Llc) // 2026-10-29: единый поиск
                                    || (digits.Length >= 3 && new string(s.Phone.Where(char.IsDigit).ToArray()).Contains(digits, StringComparison.Ordinal))).Take(200).ToList();
        foreach (var s in shown)
            _list.Children.Add(Row(s, s.Name, s.Phone));
        if (shown.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = _all.Count == 0
                    ? T("Поставщиков пока нет — нажмите «＋».", "Азырынча жеткирүүчүлөр жок — «＋» басыңыз.", "No suppliers yet — press “＋”.", "Henüz tedarikçi yok — «＋»ya basın.", "Hozircha yetkazib beruvchilar yo'q — «＋» ni bosing.")
                    : T("Не найдено. Проверьте написание или нажмите «＋».", "Табылган жок. Жазылышын текшериңиз же «＋» басыңыз.", "Not found. Check the spelling or press “＋”.", "Bulunamadı. Yazımı kontrol edin veya «＋»ya basın.", "Topilmadi. Yozilishini tekshiring yoki «＋» ni bosing."),
                FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 8),
            };
            Use(empty, TextBlock.ForegroundProperty, "BrushTextSoft");
            _list.Children.Add(empty);
        }
    }

    private Button Row(SupplierInfo? s, string name, string sub)
    {
        var text = new StackPanel { Spacing = 1 };
        var title = new ThemedText("NurFontBody") { Text = name, FontWeight = s?.Id == _selected?.Id ? FontWeight.Bold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        text.Children.Add(title);
        if (sub.Length > 0)
        {
            var phone = new TextBlock { Text = sub, FontSize = 12 };
            Use(phone, TextBlock.ForegroundProperty, "BrushTextSoft");
            text.Children.Add(phone);
        }
        var b = new Button
        {
            Content = text, Tag = s, MinHeight = 44, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(b, name);
        b.Click += (_, _) => Pick(s);
        return b;
    }

    private async Task CreateAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        // 2026-10-30: нет права создавать поставщиков (как в «Поставщики») — подсказка вместо формы; поля из накладной — если заданы CreatePrefill.
        if (!NurMarketKassa.AvaloniaHost.Views.Dialogs.SupplierResolve.CanCreate())
        {
            PosDialogs.Info(owner, NurMarketKassa.AvaloniaHost.Views.Dialogs.SupplierResolve.AskOwnerText, T("Новый поставщик", "Жаңы жеткирүүчү", "New supplier", "Yeni tedarikçi", "Yangi yetkazib beruvchi"));
            return;
        }
        var dialog = CreatePrefill is { } pf
            ? new SupplierEditDialog(_svc, null, _all, new SupplierRequisites(pf.Name, pf.Phone, "", "", pf.Inn, "", pf.Bank, "", pf.Address), pf.Note)
            : new SupplierEditDialog(_svc, null, _all);
        await dialog.ShowDialog(owner).ConfigureAwait(true);
        if (dialog.Saved is not { } created)
            return;
        PosLogger.Log($"Закупки: добавлен поставщик {created.Id}.", "INFO");
        Select(created);
    }

    /// <summary>2026-12-04 (видео клиента Umag, В8): реквизиты выбранного поставщика — тем же окном, что в «Поставщиках». Открываем только по свежему
    /// списку с сервера: у поставщика из черновика или сохранённой копии заполнены не все поля, и сохранение затёрло бы их.</summary>
    private async Task EditAsync()
    {
        if (_editing || _selected is not { } current || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var title = T("Изменить поставщика", "Жеткирүүчүнү өзгөртүү", "Edit the supplier", "Tedarikçiyi düzenle", "Yetkazib beruvchini tahrirlash");
        if (!NurMarketKassa.AvaloniaHost.Views.Dialogs.SupplierResolve.CanCreate())
        {
            PosDialogs.Info(owner, NurMarketKassa.AvaloniaHost.Views.Dialogs.SupplierResolve.AskOwnerText, title);
            return;
        }
        _editing = true;
        _edit.IsEnabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var load = await _svc.ListWithSnapshotAsync(cts.Token).ConfigureAwait(true);
            var fresh = load.FromCache ? null : load.Items.FirstOrDefault(x => x.Id == current.Id);
            if (fresh is null)
            {
                PosDialogs.Info(owner, load.FromCache
                    ? T("Нет связи с сервером. Изменить поставщика можно, когда появится интернет.", "Сервер менен байланыш жок. Жеткирүүчүнү интернет пайда болгондо өзгөртсө болот.",
                        "No connection to the server. You can edit the supplier when the internet is back.", "Sunucuyla bağlantı yok. Tedarikçiyi internet gelince düzenleyebilirsiniz.",
                        "Server bilan aloqa yo'q. Yetkazib beruvchini internet paydo bo'lganda tahrirlash mumkin.")
                    : T("Этого поставщика нет в списке сервера — выберите поставщика заново.", "Бул жеткирүүчү сервердин тизмесинде жок — жеткирүүчүнү кайра тандаңыз.",
                        "This supplier is not in the server list — choose the supplier again.", "Bu tedarikçi sunucu listesinde yok — tedarikçiyi yeniden seçin.",
                        "Bu yetkazib beruvchi server ro'yxatida yo'q — uni qaytadan tanlang."), title);
                return;
            }
            var dialog = new SupplierEditDialog(_svc, fresh, load.Items);
            await dialog.ShowDialog(owner).ConfigureAwait(true);
            if (dialog.Saved is not { } saved || _selected?.Id != current.Id)
                return;
            _all = load.Items.Select(x => x.Id == saved.Id ? saved : x).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            _selected = saved;
            _fromMemory = false;
            _loadFailed = false;
            Render();
            PurchaseReceivingService.RememberSuppliers(_all);
            PosLogger.Log($"Закупки: реквизиты поставщика {saved.Id} изменены из приёма товара.", "INFO");
            Edited?.Invoke(current, saved);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Закупки: поставщик не открыт на изменение ({ex.Message}).", "WARNING");
            PosDialogs.Info(owner, T("Не удалось открыть поставщика: ", "Жеткирүүчүнү ачуу мүмкүн болгон жок: ", "Couldn't open the supplier: ", "Tedarikçi açılamadı: ", "Yetkazib beruvchini ochib bo'lmadi: ") + ServerOutageMonitor.UserText(ex), title);
        }
        finally
        {
            _editing = false;
            _edit.IsEnabled = true;
        }
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) => target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
