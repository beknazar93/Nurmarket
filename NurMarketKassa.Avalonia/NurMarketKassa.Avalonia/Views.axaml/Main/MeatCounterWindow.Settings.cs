using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Вкладки «Наборы» и «Настройки» окна «Мясной отдел» (ТЗ «Мясной отдел», М1/М2/М4, 2026-12-20).</summary>
public sealed partial class MeatCounterWindow
{
    private readonly WrapPanel _categoryList = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<string, CheckBox> _categoryChecks = new(StringComparer.CurrentCultureIgnoreCase);
    private readonly TextBlock _suggestNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox _sums = new() { MinHeight = 48 };
    private readonly CheckBox _paybackShown = new() { MinHeight = 48, Name = "PaybackShownSwitch" };
    private readonly TextBlock _settingsStatus = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
    private bool _categoriesChosen;

    // ------------------------------------------------------------------ «Наборы»

    private readonly StackPanel _setsList = new() { Spacing = 0 };

    private Control BuildSets()
    {
        var box = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 16) };
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Body(Tr.T("Набор — это название и список товаров с весом по умолчанию: «для плова», «для супа», «для шашлыка». В кассе набор открывается одной плиткой, вес каждой строки можно поправить, а в чек товары ложатся отдельными строками со своими ценами и остатками.",
            "Топтом — бул аталышы жана демейки салмагы менен товарлардын тизмеси: «палоо үчүн», «шорпо үчүн», «шашлык үчүн». Касса топтомду бир плитка менен ачат, ар бир саптын салмагын оңдоого болот, ал эми товарлар чекке өз баасы жана калдыгы менен өзүнчө саптар болуп түшөт.",
            "A set is a name and a list of products with a default weight: “for pilaf”, “for soup”, “for kebab”. At the till a set opens with one tile, each line's weight can be adjusted, and the products go into the receipt as separate lines with their own prices and stock.",
            "Set, bir ad ve varsayılan ağırlıklı ürün listesidir: «pilav için», «çorba için», «şiş için». Kasada set tek karoyla açılır, her satırın ağırlığı düzeltilebilir; ürünler fişe kendi fiyat ve stokuyla ayrı satırlar olarak girer.",
            "To'plam — nom va odatiy vazni bilan mahsulotlar ro'yxati: «osh uchun», «sho'rva uchun», «shashlik uchun». Kassada to'plam bitta plitka bilan ochiladi, har bir qator vaznini to'g'rilash mumkin, mahsulotlar chekka o'z narxi va qoldig'i bilan alohida qatorlar bo'lib tushadi.")));

        // 2026-12-20: список наборов (только чтение) — раньше вкладка была абзацем и кнопкой. Редактор по-прежнему открывается существующим окном; список перерисовывается, когда наборы записаны.
        if (_o.ListSets is not null)
        {
            body.Children.Add(_setsList);
            RenderSets();
            Action onChanged = () => Dispatcher.UIThread.Post(RenderSets);
            MeatSets.Changed += onChanged;
            Closed += (_, _) => MeatSets.Changed -= onChanged;
        }

        var open = ActionButton(Tr.T("Править…", "Оңдоо…", "Edit…", "Düzenle…", "Tahrirlash…"), true);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Name = "OpenSetsButton";
        open.IsEnabled = _o.OpenSets is not null;
        open.Click += (_, _) => _o.OpenSets?.Invoke(this);
        body.Children.Add(open);
        if (_o.OpenSets is null)
            body.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("Окно наборов в этой сборке недоступно.", "Бул курамда топтомдор терезеси жеткиликсиз.", "The sets window is not available in this build.", "Set penceresi bu sürümde yok.", "To'plamlar oynasi bu versiyada mavjud emas."),
            }));
        box.Children.Add(Card(Tr.T("Наборы", "Топтомдор", "Sets", "Setler", "To'plamlar"), body));
        return box;
    }

    /// <summary>Список наборов: название (переносится) и справа число товаров. Не прочиталось — запись в журнал и пустой список.</summary>
    private void RenderSets()
    {
        _setsList.Children.Clear();
        IReadOnlyList<MeatSetSummary> sets;
        try
        {
            sets = _o.ListSets?.Invoke() ?? [];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: список наборов не прочитан: {ex.Message}", "WARNING");
            sets = [];
        }
        if (sets.Count == 0)
        {
            _setsList.Children.Add(Soft(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("Наборов пока нет. Нажмите «Править…», чтобы создать первый.", "Топтомдор азырынча жок. Биринчисин түзүү үчүн «Оңдоо…» баскычын басыңыз.", "No sets yet. Press “Edit…” to create the first one.", "Henüz set yok. İlkini oluşturmak için «Düzenle…» düğmesine basın.", "To'plamlar hali yo'q. Birinchisini yaratish uchun «Tahrirlash…» tugmasini bosing."),
            }));
            return;
        }
        foreach (var item in sets)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6) };
            var name = Body(item.Name);
            var count = Soft(new ThemedText("NurFontCaption")
            {
                Text = Tr.T($"Товаров: {item.ProductCount}", $"Товарлар: {item.ProductCount}", $"Products: {item.ProductCount}", $"Ürün: {item.ProductCount}", $"Mahsulotlar: {item.ProductCount}"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            });
            Grid.SetColumn(count, 1);
            grid.Children.Add(name);
            grid.Children.Add(count);
            var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
            line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("BrushBorder"));
            _setsList.Children.Add(line);
        }
    }

    // ------------------------------------------------------------------ «Настройки»

    private Control BuildSettings()
    {
        var page = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 16) };

        var cats = new StackPanel { Spacing = 8 };
        cats.Children.Add(Soft(_suggestNote));
        cats.Children.Add(_categoryList);
        page.Children.Add(Card(Tr.T("Какие товары считать мясными", "Кайсы товарлар эт деп эсептелет", "Which products count as meat", "Hangi ürünler et sayılır", "Qaysi mahsulotlar go'sht hisoblanadi"), cats,
            Tr.T("Отметьте категории, в которых лежит мясо. Только они попадают в отчёт «Мясо».", "Эт жаткан категорияларды белгилеңиз. Алар гана «Эт» отчётуна кирет.", "Tick the categories that hold meat. Only they go into the “Meat” report.", "Etin bulunduğu kategorileri işaretleyin. Yalnızca onlar «Et» raporuna girer.", "Go'sht turgan toifalarni belgilang. Faqat ular «Go'sht» hisobotiga kiradi.")));

        var presets = new StackPanel { Spacing = 8 };
        presets.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = Tr.T("Кнопки суммы, сом", "Сумма баскычтары, сом", "Sum buttons, som", "Tutar düğmeleri, som", "Summa tugmalari, so'm") }));
        presets.Children.Add(_sums);
        // 2026-12-20: поле «Кнопки веса, кг» убрано — окно взвешивания его не читало (значения сохранялись зря); в хранилище свойство остаётся, при сохранении передаётся как было.
        Avalonia.Automation.AutomationProperties.SetName(_sums, Tr.T("Кнопки суммы, сом", "Сумма баскычтары, сом", "Sum buttons, som", "Tutar düğmeleri, som", "Summa tugmalari, so'm"));
        page.Children.Add(Card(Tr.T("Кнопки в окне взвешивания", "Таразалоо терезесиндеги баскычтар", "Buttons in the weighing window", "Tartım penceresindeki düğmeler", "Tortish oynasidagi tugmalar"), presets,
            Tr.T("До 6 значений, через «;» или пробел: 100; 300; 500; 1000; 2000. Показываются в режиме «По сумме».", "6 мааниге чейин, «;» же боштук менен: 100; 300; 500; 1000; 2000. «Сумма боюнча» режиминде көрүнөт.", "Up to 6 values, separated by “;” or a space: 100; 300; 500; 1000; 2000. Shown in “By sum” mode.", "En fazla 6 değer, «;» veya boşlukla: 100; 300; 500; 1000; 2000. «Tutara göre» kipinde gösterilir.", "6 tagacha qiymat, «;» yoki bo'sh joy bilan: 100; 300; 500; 1000; 2000. «Summa bo'yicha» rejimida ko'rsatiladi.")));

        // 2026-12-20: переключатель полосы «Окупаемость» над каталогом кассы (раньше скрыть её можно было только крестиком в самой кассе, вернуть — нигде).
        Avalonia.Automation.AutomationProperties.SetName(_paybackShown, Tr.T("Показывать полосу «Окупаемость» в кассе", "Кассада «Өзүн актоо» тилкесин көрсөтүү", "Show the “Payback” strip in the till", "Kasada «Geri dönüş» şeridini göster", "Kassada «Qoplanish» tasmasini ko'rsatish"));
        _paybackShown.Content = new ThemedText("NurFontBody")
        {
            Text = Tr.T("Показывать полосу «Окупаемость» в кассе", "Кассада «Өзүн актоо» тилкесин көрсөтүү", "Show the “Payback” strip in the till", "Kasada «Geri dönüş» şeridini göster", "Kassada «Qoplanish» tasmasini ko'rsatish"),
            TextWrapping = TextWrapping.Wrap,
        };
        page.Children.Add(Card(Tr.T("Полоса «Окупаемость»", "«Өзүн актоо» тилкеси", "“Payback” strip", "«Geri dönüş» şeridi", "«Qoplanish» tasmasi"), _paybackShown,
            Tr.T("Тонкая полоса над каталогом кассы: сколько мяса на складе, закуплено и продано по открытым тушам.", "Кассанын каталогунун үстүндөгү ичке тилке: ачык союштар боюнча кампада канча эт бар, канча сатып алынды жана сатылды.", "A thin strip above the till catalog: how much meat is in stock, bought and sold for open carcasses.", "Kasa kataloğunun üstündeki ince şerit: açık karkaslar için stokta, alınan ve satılan et miktarı.", "Kassa katalogi ustidagi ingichka tasma: ochiq tushalar bo'yicha omborda qancha go'sht bor, qancha sotib olingan va sotilgan.")));

        var save = ActionButton(Tr.T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"), true);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Name = "SaveSettingsButton";
        save.Click += async (_, _) => await SaveSettingsAsync().ConfigureAwait(true);
        page.Children.Add(save);
        page.Children.Add(Soft(_settingsStatus));

        FillSettings();
        return page;
    }

    /// <summary>Поля настроек из хранилища; категории — из каталога (плюс сохранённые, которых в каталоге уже нет).</summary>
    private void FillSettings()
    {
        _sums.Text = MeatPresetsText.Format(_o.Settings.SumPresets);
        _paybackShown.IsChecked = !_o.Settings.PaybackHidden;
        RefreshCategoryChoices();
    }

    /// <summary>Список категорий для выбора. Выбор сохранён — показываем его. Не сохранён — отмечаем предложение (весовые товары и части туш) и пишем, что это предложение, а не решение:
    /// пока владелец не нажал «Сохранить», в отчёте мясные категории считаются невыбранными.</summary>
    private void RefreshCategoryChoices()
    {
        var saved = _o.Settings.MeatCategories.Select(MeatReportBuilder.Norm).Where(c => c.Length > 0).ToList();
        _categoriesChosen = saved.Count > 0;
        var products = _o.Catalog();
        var names = products.Select(p => MeatReportBuilder.Norm(p.Category)).Where(c => c.Length > 0).Concat(saved)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();

        // Незаписанные отметки владельца при перерисовке не теряем; пока он ничего не трогал, показываем сохранённый выбор или (если выбора нет) предложение.
        var current = _categoryChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        IReadOnlyCollection<string> marked = _categoriesTouched
            ? current
            : _categoriesChosen ? saved : MeatReportBuilder.SuggestCategories(products, _input?.Carcasses?.SelectMany(c => c.Parts).Select(p => p.Name)).ToList();

        _categoryList.Children.Clear();
        _categoryChecks.Clear();
        foreach (var name in names)
        {
            var check = new CheckBox
            {
                Content = new ThemedText("NurFontBody") { Text = name, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 },
                MinHeight = 48,
                MinWidth = 180,
                Margin = new Thickness(0, 0, 12, 4),
                IsChecked = marked.Contains(name, StringComparer.CurrentCultureIgnoreCase),
            };
            Avalonia.Automation.AutomationProperties.SetName(check, name);
            check.IsCheckedChanged += (_, _) => _categoriesTouched = true;
            _categoryChecks[name] = check;
            _categoryList.Children.Add(check);
        }
        if (names.Count == 0)
            _categoryList.Children.Add(Soft(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("В каталоге пока нет категорий — откройте «Склад», каталог загрузится.", "Каталогдо азырынча категориялар жок — «Кампаны» ачыңыз, каталог жүктөлөт.", "There are no categories in the catalog yet — open “Warehouse” and the catalog will load.", "Katalogda henüz kategori yok — «Depo»yu açın, katalog yüklenir.", "Katalogda hali toifalar yo'q — «Ombor»ni oching, katalog yuklanadi."),
            }));

        _suggestNote.IsVisible = !_categoriesChosen && _categoryChecks.Count > 0;
        _suggestNote.Text = Tr.T("Предложение: отмечены категории, где есть весовые товары или части туш. Это ещё не сохранено — проверьте список и нажмите «Сохранить».",
            "Сунуш: салмак менен сатылуучу товарлар же союш бөлүктөрү бар категориялар белгиленди. Бул али сакталган жок — тизмени текшерип, «Сактоо» баскычын басыңыз.",
            "Suggestion: categories with weighed products or carcass parts are ticked. It is not saved yet — check the list and press “Save”.",
            "Öneri: tartılan ürünleri veya karkas parçaları olan kategoriler işaretlendi. Henüz kaydedilmedi — listeyi kontrol edip «Kaydet»e basın.",
            "Taklif: tarozida tortiladigan mahsulotlar yoki tusha bo'laklari bor toifalar belgilandi. Bu hali saqlanmadi — ro'yxatni tekshirib, «Saqlash»ni bosing.");
    }

    /// <summary>Владелец менял отметки (ещё не записанные) — их не затираем предложением.</summary>
    private bool _categoriesTouched;

    private async Task SaveSettingsAsync()
    {
        if (!MeatPresetsText.TryParse(_sums.Text, out var sums, out var sumError, allowFraction: false, max: MeatCounterSettings.MaxAmountPreset))
        {
            _settingsStatus.Text = Tr.T("Кнопки суммы: ", "Сумма баскычтары: ", "Sum buttons: ", "Tutar düğmeleri: ", "Summa tugmalari: ") + sumError;
            return;
        }
        var categories = _categoryChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
        var paybackHidden = _paybackShown.IsChecked != true;
        try
        {
            // 2026-12-20: кнопки веса из окна убраны — записываем те, что уже лежат в хранилище, как были.
            _o.Settings.Save(categories, sums, _o.Settings.WeightPresets);
            if (paybackHidden != _o.Settings.PaybackHidden)
                _o.Settings.SetPaybackHidden(paybackHidden);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: настройки не сохранились: {ex.Message}", "WARNING");
            _settingsStatus.Text = Tr.T("Настройки не сохранились. Подробности — в журнале.", "Жөндөөлөр сакталган жок. Чоо-жайы — журналда.", "The settings were not saved. See the log for details.", "Ayarlar kaydedilmedi. Ayrıntılar günlükte.", "Sozlamalar saqlanmadi. Tafsilotlar — jurnalda.");
            return;
        }
        _categoriesTouched = categories.Count == 0; // сохранили «ничего» — предложением поверх не затираем
        _sums.Text = MeatPresetsText.Format(sums);
        _settingsStatus.Text = Tr.T("Сохранено.", "Сакталды.", "Saved.", "Kaydedildi.", "Saqlandi.")
            + (categories.Count == 0 ? " " + Tr.T("Мясные категории не выбраны — отчёт «Мясо» пустой.", "Эт категориялары тандалган эмес — «Эт» отчёту бош.", "No meat categories chosen — the “Meat” report is empty.", "Et kategorisi seçilmedi — «Et» raporu boş.", "Go'sht toifalari tanlanmagan — «Go'sht» hisoboti bo'sh.") : "");
        RefreshCategoryChoices();
        // другие категории — другой отчёт: перечитываем (2026-12-20: await вместо FireAndForget; LoadAsync сама пишет ошибки в журнал, на всякий случай ловим и здесь)
        try
        {
            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: отчёт после сохранения не обновился: {ex.Message}", "WARNING");
        }
    }
}
