using NurMarketKassa.Core.Application;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>Карточка перемещения: маршрут и сопровождение, состав партии, хронология статусов,
/// прикреплённые документы и выгрузка.
///
/// Документ правится прямо здесь и сохраняется по ходу — отдельной кнопки «Сохранить» нет
/// намеренно: перемещение живёт долго (создали утром, отправили днём, приняли вечером), и
/// потерять правки из-за незакрытого окна нельзя.</summary>
public partial class StockTransferDialog : Window
{
    private readonly string _transferId;
    private StockTransferService.Transfer? _transfer;

    public StockTransferDialog() : this(string.Empty) { }

    public StockTransferDialog(string transferId)
    {
        _transferId = transferId;
        InitializeComponent();
        ItemSearchBox.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(ItemSearchBox, size: 36); // 2026-12-13: камера — в поле добавления товара (код + Enter)
        InitializeFileKinds();
        InitDocumentUi(); // 2026-10-31: «Создать документ» (StockTransferDialog.Documents)
        Opened += (_, _) => Reload();
        // 2026-10-06: главный склад и филиалы для «Откуда/Куда» (StockTransferDialog.Branches).
        Opened += async (_, _) => await LoadBranchPlacesAsync();
        // 2026-10-22 (модалки, пакет 3): во время запроса к серверу окно не закрывается (StockTransferDialog.Branches: _serverBusy).
        Closing += (_, e) =>
        {
            if (_serverBusy && !_slowReleased)
                e.Cancel = true;
        };
        Closed += (_, _) => _suggestPause?.Dispose(); // 2026-11-06 (В11): таймер паузы поиска не переживает окно
    }

    private sealed class ItemRow
    {
        public long Id { get; init; }
        public string ProductName { get; init; } = "";
        public string Article { get; init; } = "";
        public string Barcode { get; init; } = "";
        public string QuantityText { get; init; } = "";
    }

    private sealed class LogRow
    {
        public string WhenText { get; init; } = "";
        public string StatusText { get; init; } = "";
        public string EmployeeText { get; init; } = "";
        public string Note { get; init; } = "";
    }

    private sealed class FileRow
    {
        public string FilePath { get; init; } = "";
        public string FileName { get; init; } = "";
        public string KindText { get; init; } = "";
        public string WhenText { get; init; } = "";
    }

    private static string DescribeStatus(string status) => status switch
    {
        StockTransferService.StatusInTransit => Tr.T("В пути", "Жолдо", "In transit", "Yolda", "Yo'lda"),
        StockTransferService.StatusDelivered => Tr.T("Доставлено", "Жеткирилди", "Delivered", "Teslim edildi", "Yetkazildi"),
        StockTransferService.StatusCancelled => Tr.T("Отменено", "Жокко чыгарылды", "Canceled", "İptal edildi", "Bekor qilindi"),
        _ => Tr.T("Создано", "Түзүлдү", "Created", "Oluşturuldu", "Yaratildi"),
    };

    private void InitializeFileKinds()
    {
        FileKindBox.Items.Clear();
        FileKindBox.Items.Add(new ComboBoxItem { Content = Tr.T("Накладная", "Накладная", "Waybill", "İrsaliye", "Yuk xati"), Tag = "invoice" });
        FileKindBox.Items.Add(new ComboBoxItem { Content = Tr.T("Акт приёма-передачи", "Кабыл алуу-өткөрүп берүү акты", "Handover certificate", "Teslim tutanağı", "Qabul-topshirish akti"), Tag = "act" });
        FileKindBox.Items.Add(new ComboBoxItem { Content = Tr.T("Транспортный документ", "Транспорттук документ", "Transport document", "Taşıma belgesi", "Transport hujjati"), Tag = "transport" });
        FileKindBox.Items.Add(new ComboBoxItem { Content = Tr.T("Фото повреждений", "Бузулуулардын сүрөтү", "Damage photo", "Hasar fotoğrafı", "Shikastlanish surati"), Tag = "damage" });
        FileKindBox.SelectedIndex = 0;
    }

    private static string FileKindText(string? kind) => kind switch
    {
        "invoice" => Tr.T("Накладная", "Накладная", "Waybill", "İrsaliye", "Yuk xati"),
        "act" => Tr.T("Акт приёма-передачи", "Кабыл алуу-өткөрүп берүү акты", "Handover certificate", "Teslim tutanağı", "Qabul-topshirish akti"),
        "transport" => Tr.T("Транспортный документ", "Транспорттук документ", "Transport document", "Taşıma belgesi", "Transport hujjati"),
        "damage" => Tr.T("Фото повреждений", "Бузулуулардын сүрөтү", "Damage photo", "Hasar fotoğrafı", "Shikastlanish surati"),
        _ => Tr.T("Документ", "Документ", "Document", "Belge", "Hujjat"),
    };

    private void Reload()
    {
        _transfer = StockTransferService.Instance.LoadTransfers(limit: 1000)
            .FirstOrDefault(t => t.Id == _transferId);
        if (_transfer is null)
            return;

        NumberText.Text = _transfer.Number;
        StatusText_Set(_transfer.Status);
        CreatedText.Text = _transfer.CreatedAt.ToString("dd.MM.yyyy HH:mm");

        FromBox.Text = _transfer.FromPlaceName;
        ToBox.Text = _transfer.ToPlaceName;
        ResponsibleBox.Text = _transfer.Responsible ?? "";
        CarrierBox.Text = _transfer.Carrier ?? "";
        TrackingBox.Text = _transfer.TrackingNumber ?? "";

        var items = StockTransferService.Instance.LoadItems(_transferId);
        ItemsGrid.ItemsSource = items
            .Select(i => new ItemRow
            {
                Id = i.Id,
                ProductName = i.ProductName,
                Article = i.Article ?? "",
                Barcode = i.Barcode ?? "",
                QuantityText = i.Quantity.ToString("0.###") + (string.IsNullOrWhiteSpace(i.Unit) ? "" : " " + i.Unit),
            })
            .ToList();

        // 2026-11-06 (В11, макет MStock.html): итог партии и что станет после кнопки — внизу карточки.
        SummaryText.Text = TransferSummaryText.Build(items.Count, items.Sum(i => i.Quantity), _transfer.Status);

        WeightBox.Text = _transfer.TotalWeight > 0
            ? MoneyText.Weight(_transfer.TotalWeight) // 2026-11-12 (Д-5): вес с запятой (разбор принимает обе)
            : "";

        LogGrid.ItemsSource = StockTransferService.Instance.LoadLog(_transferId)
            .Select(l => new LogRow
            {
                WhenText = l.At.ToString("dd.MM.yyyy HH:mm"),
                StatusText = DescribeStatus(l.Status),
                EmployeeText = StaffNames.Show(l.Employee) ?? "—", // 2026-12-05
                Note = l.Note ?? "",
            })
            .ToList();

        FilesGrid.ItemsSource = StockTransferService.Instance.LoadAttachments(_transferId)
            .Select(f => new FileRow
            {
                FilePath = f.FilePath,
                FileName = f.FileName,
                KindText = FileKindText(f.Kind),
                WhenText = f.AddedAt.ToString("dd.MM.yyyy HH:mm"),
            })
            .ToList();

        var closed = _transfer.Status is StockTransferService.StatusDelivered or StockTransferService.StatusCancelled;
        ShipButton.IsEnabled = _transfer.Status == StockTransferService.StatusCreated;
        DeliverButton.IsEnabled = _transfer.Status == StockTransferService.StatusInTransit;
        // 2026-10-22 (модалки, пакет 3): одна жёлтая по шагу — видна только кнопка текущего шага («Отправить» у созданного,
        // «Принять» у отправленного); у принятого и отменённого жёлтой нет (раньше обе жёлтые, одна серая выключенная).
        ShipButton.IsVisible = ShipButton.IsEnabled;
        DeliverButton.IsVisible = DeliverButton.IsEnabled;
        CancelTransferButton.IsEnabled = !closed;
        // Состав принятой или отменённой партии уже не меняют (2026-09-25: добавлять и убирать
        // товары можно было и после «Принять»).
        ItemEditPanel.IsEnabled = !closed;
        if (closed)
            SuggestionsBox.IsVisible = false;
        UpdateBranchUi();
    }

    private void StatusText_Set(string status)
    {
        StatusText.Text = DescribeStatus(status);
        StatusBadge.Classes.Set("transit", status == StockTransferService.StatusInTransit);
        StatusBadge.Classes.Set("done", status == StockTransferService.StatusDelivered);
        StatusBadge.Classes.Set("cancelled", status == StockTransferService.StatusCancelled);
    }

    /// <summary>Поля шапки сохраняются, как только из них уходит курсор. Перемещение заполняют
    /// в несколько заходов, и кнопка «Сохранить» здесь только создавала бы риск потерять
    /// введённое.</summary>
    private void Field_Changed(object? sender, RoutedEventArgs e)
    {
        SaveHeader();
        UpdateBranchUi();
    }

    private void SaveHeader()
    {
        if (_transfer is null)
            return;

        var from = EnsurePlace(FromBox.Text);
        var to = EnsurePlace(ToBox.Text);

        // Пусто или не число — ноль, то есть «вес не указан»: запятую принимаем наравне с точкой.
        if (!double.TryParse(WeightBox.Text?.Replace(',', '.').Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out var weight) || weight < 0)
            weight = 0;

        DatabaseService.Instance.WithConnection(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE StockTransfers SET from_place_id = $from, to_place_id = $to, "
                + "responsible = $responsible, carrier = $carrier, tracking_number = $tracking, "
                + "total_weight = $weight WHERE id = $id;";
            command.Parameters.AddWithValue("$weight", weight);
            command.Parameters.AddWithValue("$from", (object?)from ?? System.DBNull.Value);
            command.Parameters.AddWithValue("$to", (object?)to ?? System.DBNull.Value);
            command.Parameters.AddWithValue("$responsible", (object?)NullIfEmpty(ResponsibleBox.Text) ?? System.DBNull.Value);
            command.Parameters.AddWithValue("$carrier", (object?)NullIfEmpty(CarrierBox.Text) ?? System.DBNull.Value);
            command.Parameters.AddWithValue("$tracking", (object?)NullIfEmpty(TrackingBox.Text) ?? System.DBNull.Value);
            command.Parameters.AddWithValue("$id", _transferId);
            command.ExecuteNonQuery();
        });
    }

    /// <summary>Склад-отправитель и склад-получатель вводятся текстом: своего справочника складов
    /// в кассе нет, а заставлять кладовщика сначала заводить справочник — верный способ, чтобы
    /// разделом не пользовались. Новое название заводится в справочнике само, при первом вводе.</summary>
    private static string? EnsurePlace(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return null;

        var existing = StockTransferService.Instance.LoadPlaces()
            .FirstOrDefault(p => string.Equals(p.Name, trimmed, System.StringComparison.OrdinalIgnoreCase));
        return existing?.Id ?? StockTransferService.Instance.AddPlace(trimmed, "warehouse", null);
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Живой поиск. Показывается с двух букв: с одной в каталоге на сотню товаров
    /// совпадает почти всё, и список подсказок только мешает. Сканер в это поле пишет быстро и
    /// заканчивает переводом строки — подсказки при этом мелькнут и уступят место обычному
    /// добавлению по Enter.</summary>
    private void ItemSearch_TextChanged(object? sender, TextChangedEventArgs e) =>
        // 2026-11-06 (В11, шаг 7): подсказки ищутся по каталогу (до 15 000 товаров) после паузы 200 мс с последней буквы, а не на каждую.
        (_suggestPause ??= new SearchPause(UpdateSuggestions, 200)).Trigger();

    private SearchPause? _suggestPause;

    private void UpdateSuggestions()
    {
        var query = ItemSearchBox.Text?.Trim() ?? "";
        if (query.Length < 2)
        {
            SuggestionsBox.IsVisible = false;
            SuggestionsPanel.ItemsSource = null;
            return;
        }

        var matches = SearchMatch.Products(CatalogCacheService.Products, query) // 2026-10-29: единый поиск
            .OrderBy(p => p.Title, System.StringComparer.CurrentCultureIgnoreCase)
            .Take(6)
            .ToList();
        // 2026-10-21: точный код (доп. штрихкод, 12 ↔ 13 цифр, размер, артикул) — первой подсказкой, тем же поиском, что
        // касса (склад не находит товар по скану).
        if (query.Length >= 4 && ProductCodeLookup.FindLocal(query)?.Product is { } exact)
        {
            matches.RemoveAll(p => string.Equals(p.Id, exact.Id, System.StringComparison.OrdinalIgnoreCase));
            matches.Insert(0, exact);
        }

        SuggestionsPanel.ItemsSource = matches;
        SuggestionsBox.IsVisible = matches.Count > 0;
    }

    private void Suggestion_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: NurMarketKassa.Models.Pos.CatalogProductTileVm product } && ReadQuantity() is { } quantity)
        {
            if (FractionProblem(product, quantity) is { } fraction)
            {
                ShowWarning(product.Title + ": " + fraction);
                return;
            }
            AddProductToTransfer(product, quantity);
        }
    }

    /// <summary>Выбор из всего каталога списком — тем же окном, что собирает комплекты. Нужен,
    /// когда штрихкода нет под рукой, а название вспоминается с трудом: список показывает всё
    /// сразу и позволяет отметить несколько товаров за раз.</summary>
    private async void PickFromList_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new BundleItemPickerDialog(CatalogCacheService.Products, []);
        var confirmed = await dialog.ShowDialog<bool?>(this);
        if (confirmed != true || dialog.Result.Count == 0)
            return;

        if (ReadQuantity() is not { } quantity)
            return;
        foreach (var product in dialog.Result)
        {
            if (FractionProblem(product, quantity) is { } fraction)
            {
                ShowWarning(product.Title + ": " + fraction);
                continue;
            }
            AddProductToTransfer(product, quantity, reloadAfter: false);
        }

        Reload();
    }

    /// <summary>2026-11-02 (аудит №2, С2-18): пустое поле — 1; «−5», «абв», 0 — не молча 1, а понятное сообщение (null — нельзя добавлять).</summary>
    private double? ReadQuantity()
    {
        var text = ItemQuantityBox.Text?.Trim() ?? "";
        if (text.Length == 0)
            return 1;
        if (!double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out var quantity) || quantity <= 0 || double.IsInfinity(quantity))
        {
            ShowWarning(Tr.T($"Количество «{text}» не подходит: впишите число больше нуля.", $"«{text}» саны туура келбейт: нөлдөн чоң сан жазыңыз.", $"The quantity “{text}” is not valid: enter a number above zero.",
                $"«{text}» miktarı geçersiz: sıfırdan büyük bir sayı yazın.", $"«{text}» miqdori yaroqsiz: noldan katta son yozing."));
            return null;
        }
        return quantity;
    }

    /// <summary>Дробное количество у штучного товара — сообщение вместо молчаливого принятия; null — всё в порядке.</summary>
    private static string? FractionProblem(NurMarketKassa.Models.Pos.CatalogProductTileVm product, double quantity) =>
        UnitCatalog.QuantityProblem(quantity, product.Unit, product.ServerIsWeight == true);

    private void AddProductToTransfer(NurMarketKassa.Models.Pos.CatalogProductTileVm product, double quantity, bool reloadAfter = true)
    {
        StockTransferService.Instance.AddItem(_transferId, product.Id, product.Title,
            product.Article, product.Barcode, quantity, product.Unit, 0);

        ItemSearchBox.Text = "";
        ItemQuantityBox.Text = "1";
        SuggestionsBox.IsVisible = false;
        SuggestionsPanel.ItemsSource = null;

        if (reloadAfter)
            Reload();
    }

    private void ItemSearch_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            AddItem_Click(sender, new RoutedEventArgs());
    }

    private async void AddItem_Click(object? sender, RoutedEventArgs e)
    {
        var query = ItemSearchBox.Text?.Trim() ?? "";
        if (query.Length == 0)
            return;
        ShowWarning(null);

        if (ReadQuantity() is not { } quantity)
            return;

        // Ищем сначала по штрихкоду — кладовщик чаще сканирует, чем печатает название.
        // 2026-10-21: тем же поиском, что касса (ProductCodeLookup: доп. штрихкод, 12 ↔ 13 цифр, размер, весовая
        // этикетка, артикул), а код, которого нет на этом компьютере, — ещё и на сервере (склад не находит товар по скану).
        var product = ProductCodeLookup.FindLocal(query)?.Product;
        if (product is null)
        {
            // 2026-11-02 (аудит №2, С2-18): по названию нашлось несколько товаров — не берём первый попавшийся: точное совпадение названия, иначе просим выбрать из списка подсказок
            var byTitle = SearchMatch.Products(CatalogCacheService.Products, query).ToList();
            product = byTitle.Count == 1 ? byTitle[0]
                : byTitle.FirstOrDefault(p => string.Equals(p.Title?.Trim(), query, System.StringComparison.CurrentCultureIgnoreCase));
            if (product is null && byTitle.Count > 1)
            {
                UpdateSuggestions();
                ShowWarning(Tr.T($"Найдено товаров: {byTitle.Count}. Выберите нужный из списка под полем поиска.", $"Табылган товарлар: {byTitle.Count}. Издөө талаасынын астындагы тизмеден тандаңыз.",
                    $"Products found: {byTitle.Count}. Pick the right one from the list under the search box.", $"Bulunan ürün: {byTitle.Count}. Arama kutusunun altındaki listeden seçin.", $"Topilgan mahsulotlar: {byTitle.Count}. Qidiruv maydoni ostidagi ro'yxatdan tanlang."));
                return;
            }
        }
        if (product is null && NurMarketKassa.AvaloniaHost.ViewModels.WarehouseViewModel.LooksLikeCode(query))
        {
            ItemSearchBox.Text = "";
            product = (await ProductCodeLookup.FindOnServerAsync(query).ConfigureAwait(true)).Hit?.Product;
        }

        if (product is null)
        {
            StockTransferService.Instance.AddItem(_transferId, null, query, null, null, quantity, null, 0);
        }
        else if (FractionProblem(product, quantity) is { } fractionProblem)
        {
            ShowWarning(product.Title + ": " + fractionProblem);
            return;
        }
        else
        {
            StockTransferService.Instance.AddItem(_transferId, product.Id, product.Title,
                product.Article, product.Barcode, quantity, product.Unit, 0);
        }

        ItemSearchBox.Text = "";
        ItemQuantityBox.Text = "1";
        Reload();
    }

    private void RemoveItem_Click(object? sender, RoutedEventArgs e)
    {
        if (ItemsGrid.SelectedItem is ItemRow row)
        {
            StockTransferService.Instance.RemoveItem(row.Id, _transferId);
            Reload();
        }
    }

    // 2026-10-06: между главным складом и филиалами «Отправить» и «Отменить» идут через сервер (StockTransferDialog.Branches).
    private async void Ship_Click(object? sender, RoutedEventArgs e) => await ShipAsync();

    private void Deliver_Click(object? sender, RoutedEventArgs e) => ChangeStatus(StockTransferService.StatusDelivered, DeliverNote());

    private async void CancelTransfer_Click(object? sender, RoutedEventArgs e) => await CancelTransferAsync();

    private void ChangeStatus(string status, string? note = null)
    {
        StockTransferService.Instance.ChangeStatus(_transferId, status,
            App.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().CurrentUserDisplayName, note);
        Reload();
        // 2026-10-31: «Отправить» — накладная (и по настройке акт с транспортным документом) создаются сами и прикладываются (StockTransferDialog.Documents).
        if (status == StockTransferService.StatusInTransit)
            _ = AutoDocumentsOnShipAsync();
    }

    private async void Attach_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.T("Выберите документ", "Документти тандаңыз", "Select a document", "Belge seçin", "Hujjatni tanlang"),
            AllowMultiple = true,
        });

        if (files.Count == 0)
            return;

        var kind = (FileKindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "other";
        foreach (var file in files)
        {
            var path = await NurMarketKassa.AvaloniaHost.Services.ImportFileBridge.TemporaryPathAsync(file).ConfigureAwait(true); // 2026-11-05 (А4-06): Android — копия из content://
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                StockTransferService.Instance.AttachFile(_transferId, path, kind);
        }
        Reload();
    }

    private void OpenFile_Click(object? sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not FileRow row || !File.Exists(row.FilePath))
            return;

        // 2026-11-06: В4 А5-05 — общий запуск файла (Process.Start не работает на Android).
        PlatformLauncher.OpenFile(row.FilePath);
    }

    private async void ExportCsv_Click(object? sender, RoutedEventArgs e) => await ExportAsync("csv");

    /// <summary>Настоящий .xlsx — через ту же библиотеку OpenXml, что и отчёты аналитики: Excel
    /// на кассе обычно не установлен, но файл должен открываться у бухгалтера без вопросов.
    /// Отдельными листами идут шапка документа, состав партии и хронология статусов.</summary>
    private async void ExportExcel_Click(object? sender, RoutedEventArgs e) => await ExportOfficeAsync(toWord: false);

    /// <summary>Word — это бумажная накладная: маршрут, таблица состава, итоги и строки для
    /// подписей отправителя и получателя. Её печатают и отдают водителю.</summary>
    private async void ExportWord_Click(object? sender, RoutedEventArgs e) => await ExportOfficeAsync(toWord: true);

    private async System.Threading.Tasks.Task ExportOfficeAsync(bool toWord)
    {
        if (_transfer is null)
            return;

        var extension = toWord ? "docx" : "xlsx";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = toWord
                ? Tr.T("Сохранить накладную в Word", "Накладнойду Word форматында сактоо", "Save the waybill to Word", "İrsaliyeyi Word olarak kaydet", "Yuk xatini Word formatida saqlash")
                : Tr.T("Сохранить перемещение в Excel", "Жылышууну Excel форматында сактоо", "Save the transfer to Excel", "Transferi Excel olarak kaydet", "Ko'chirishni Excel formatida saqlash"),
            SuggestedFileName = StockTransferExportService.SuggestTransferFileName(_transfer, UserPreferences.Instance.StoreName, extension),
            FileTypeChoices = [new FilePickerFileType(toWord ? "Word" : "Excel") { Patterns = [$"*.{extension}"] }],
        });

        // 2026-11-05 (А3-05): Android — без локального пути: временный файл + копия через OpenWriteAsync
        var path = file is null ? null : ExportFileBridge.PathFor(file);
        if (file is null || string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            var items = StockTransferService.Instance.LoadItems(_transferId);
            var log = StockTransferService.Instance.LoadLog(_transferId);
            var status = DescribeStatus(_transfer.Status);
            var shop = UserPreferences.Instance.StoreName;

            await System.Threading.Tasks.Task.Run(() =>
            {
                if (toWord)
                    StockTransferExportService.ExportTransferToWord(path!, _transfer, items, status, shop);
                else
                    StockTransferExportService.ExportTransferToExcel(path!, _transfer, items, log, status, DescribeStatus, shop);
            }).ConfigureAwait(true);
            await ExportFileBridge.CompleteAsync(file, path!).ConfigureAwait(true);
        }
        catch (System.Exception ex)
        {
            PosLogger.Log($"Выгрузка перемещения не удалась: {ex}", "WARNING");
        }
    }

    /// <summary>Выгрузка состава партии в CSV — для программ, которые понимают только текст.
    ///
    /// Разделитель «;» и числа с десятичной ЗАПЯТОЙ, как у выгрузки PLU весов: Excel с русскими
    /// настройками Windows открывает такой файл сразу по колонкам. Раньше количество писалось с
    /// точкой («1.5»), и Excel превращал его в дату «01.май».</summary>
    private async System.Threading.Tasks.Task ExportAsync(string format)
    {
        if (_transfer is null)
            return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.T("Сохранить выгрузку", "Файлды сактоо", "Save export", "Dışa aktarımı kaydet", "Eksportni saqlash"),
            SuggestedFileName = StockTransferExportService.SuggestTransferFileName(_transfer, UserPreferences.Instance.StoreName, format),
        });

        var path = file is null ? null : ExportFileBridge.PathFor(file); // 2026-11-05 (А3-05)
        if (file is null || string.IsNullOrWhiteSpace(path))
            return;

        var separator = format == "csv" ? ";" : "\t";
        var text = new StringBuilder();
        text.AppendLine(string.Join(separator,
            Tr.T("Документ", "Документ", "Document", "Belge", "Hujjat"), _transfer.Number));
        text.AppendLine(string.Join(separator,
            Tr.T("Маршрут", "Багыты", "Route", "Güzergah", "Yo'nalish"),
            _transfer.FromPlaceName, "→", _transfer.ToPlaceName));
        text.AppendLine(string.Join(separator,
            Tr.T("Статус", "Абалы", "Status", "Durum", "Holat"), DescribeStatus(_transfer.Status)));
        text.AppendLine();
        text.AppendLine(string.Join(separator,
            Tr.T("Название", "Аталышы", "Name", "Ad", "Nomi"),
            Tr.T("Код", "Коду", "Code", "Kod", "Kod"),
            Tr.T("Штрихкод", "Штрихкод", "Barcode", "Barkod", "Shtrix-kod"),
            Tr.T("Количество", "Саны", "Quantity", "Miktar", "Miqdor"),
            Tr.T("Ед. изм.", "Бирдик", "Unit", "Birim", "Birlik")));

        var ru = CultureInfo.GetCultureInfo("ru-RU");
        foreach (var item in StockTransferService.Instance.LoadItems(_transferId))
        {
            text.AppendLine(string.Join(separator,
                CsvCell(item.ProductName, separator), CsvCell(item.Article ?? "", separator), CsvCell(item.Barcode ?? "", separator),
                item.Quantity.ToString("0.###", ru), CsvCell(item.Unit ?? "", separator)));
        }

        // UTF-8 с меткой порядка байтов: без неё Excel открывает кириллицу знаками вопроса.
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        await ExportFileBridge.CompleteAsync(file, path).ConfigureAwait(true);
    }

    /// <summary>Экранирование ячейки CSV: разделитель, кавычки или перенос строки в названии товара
    /// иначе сдвинули бы все колонки вправо.</summary>
    private static string CsvCell(string value, string separator) =>
        value.Contains(separator, StringComparison.Ordinal) || value.IndexOfAny(['"', '\n', '\r']) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
