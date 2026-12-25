using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-11-06: весы «ШТРИХ РС-200С2» (ЗАО «Штрих-М», сенсорные, встроенный Windows-ПК, pcscale.exe). Обмен — ФАЙЛАМИ в общей папке весов
// (руководство администратора, п. 7.4, 8.1): касса пишет Import\PCScale.txt (CP1251, «<D…» по 34 полей) и флаг-файл Import\PCScale.flz; весы сами забирают
// файл раз в «Обновление» минут либо по кнопке «Импорт данных». Код товара в файле = «Код в ШК» (то же число весы печатают в штрихкоде этикетки).
// На живых весах не проверено — см. ShtrikhPcImportWriter.
public partial class ScalesPluWindow
{
    /// <summary>2026-11-07 (живая проверка 1.17.81, п. 4): предел цены РС-200 при выбранных знаках после запятой — в подсказке окна выгрузки (цена выше — товар не записывается, будет предупреждение).</summary>
    public static string ShtrikhPcPriceLimitHint(int priceDecimals)
    {
        var decimals = Math.Clamp(priceDecimals, 0, 3);
        var max = ScalePriceLimits.FormatMax(ScalePriceLimits.ShtrikhPcMaxUnits, decimals);
        return Tr.T(
            $"Предел цены на весах при {decimals} знаках после запятой — {max} сом: товар с ценой выше не записывается, касса предупредит.",
            $"Таразада үтүрдөн кийин {decimals} белгиде баанын чеги — {max} сом: баасы жогору товар жазылбайт, касса эскертет.",
            $"The price limit on the scale with {decimals} decimals is {max} som: a product priced higher is not written, the till will warn.",
            $"Tartıda virgülden sonra {decimals} hanede fiyat sınırı {max} som: daha pahalı ürün yazılmaz, kasa uyarır.",
            $"Tarozida verguldan keyin {decimals} xonada narx chegarasi — {max} so‘m: narxi yuqori mahsulot yozilmaydi, kassa ogohlantiradi.");
    }

    private static string ShtrikhPcSubtitle() => ShtrikhPcSubtitleBase() + " " + ShtrikhPcPriceLimitHint(ShtrikhPcSettings.Current.PriceDecimals) + " " + Tr.T(
        "Главный экран весов строится из сценария самообслуживания (Shared\\SelfScenario): касса пересоберёт его из выгруженных товаров. Товар без картинки — серая плитка с названием.",
        "Таразанын башкы экраны өзүн-өзү тейлөө сценарийинен курулат (Shared\\SelfScenario): касса аны жүктөлгөн товарлардан кайра түзөт. Сүрөтсүз товар — аты бар боз плитка.",
        "The scale's main screen is built from the self-service scenario (Shared\\SelfScenario): the till rebuilds it from the uploaded goods. A product without a picture is a grey tile with its name.",
        "Tartının ana ekranı self-servis senaryosundan kurulur (Shared\\SelfScenario): kasa onu yüklenen ürünlerden yeniden kurar. Resimsiz ürün adlı gri karodur.",
        "Tarozining bosh ekrani o‘z-o‘ziga xizmat ssenariysidan quriladi (Shared\\SelfScenario): kassa uni yuklangan mahsulotlardan qayta quradi. Rasmsiz mahsulot — nomli kulrang plitka.");

    private static string ShtrikhPcSubtitleBase() => Tr.T(
        "Отмеченные товары касса запишет файлом в общую папку весов (Import\\PCScale.txt) и положит флаг-файл. Весы сами заберут их через «Обновление» минут или сразу — «Система и печать» → «Импорт данных». У каждого товара код на весах — колонка «Код в ШК» (по умолчанию PLU).",
        "Белгиленген товарларды касса таразанын жалпы папкасына файл менен жазып (Import\\PCScale.txt), флаг-файл коёт. Тараза аларды «Обновление» мүнөттөн кийин өзү алат же дароо — «Система и печать» → «Импорт данных». Таразадагы ар бир товардын коду — «ШКдагы код» тилкеси (демейки PLU).",
        "The till writes the ticked goods as a file into the scale's shared folder (Import\\PCScale.txt) and puts a flag file. The scale picks them up itself after “Update” minutes or right away — “System and printing” → “Import data”. Each product's code on the scale is the “Barcode code” column (PLU by default).",
        "Kasa işaretli ürünleri tartının paylaşımlı klasörüne dosya olarak yazar (Import\\PCScale.txt) ve bayrak dosyası koyar. Tartı bunları «Обновление» dakika sonra kendisi alır ya da hemen — «Система и печать» → «Импорт данных». Tartıdaki her ürünün kodu — «Barkod kodu» sütunu (varsayılan PLU).",
        "Kassa belgilangan mahsulotlarni tarozining umumiy papkasiga fayl qilib yozadi (Import\\PCScale.txt) va bayroq-fayl qo‘yadi. Tarozi ularni «Обновление» daqiqadan keyin o‘zi oladi yoki darhol — «Система и печать» → «Import danych». Tarozidagi har bir mahsulot kodi — «ShKdagi kod» ustuni (standart PLU).");

    /// <summary>Строки для файла: код — «Код в ШК» (проверен CheckSendBatch: не чужой товар на кассе, помещается в число знаков кода этикетки), тип — весовой/штучный из карточки.
    /// <paramref name="problems"/> — товары, которые не записываются (⚠ уже стоит в строке таблицы).</summary>
    private (List<ShtrikhPcItem> Items, Dictionary<string, ScaleSentPlu> Written, List<string> RecordIds, int Problems) BuildShtrikhPcItems(List<string> selectedIds, ShtrikhPcSettings settings)
    {
        var byId = NurMarketKassa.Services.CatalogCacheService.Products.ToDictionary(p => p.Id);
        var numbers = PinNumbersForSend(selectedIds);
        var (codes, problems) = CheckSendBatch(selectedIds, numbers, settings.MaxProductCode);
        var items = new List<ShtrikhPcItem>();
        var written = new Dictionary<string, ScaleSentPlu>(StringComparer.Ordinal);
        var ids = new List<string>();
        foreach (var id in selectedIds)
        {
            if (!byId.TryGetValue(id, out var product) || problems.ContainsKey(id) || !codes.TryGetValue(id, out var code) || !numbers.TryGetValue(id, out var plu))
                continue;
            items.Add(new ShtrikhPcItem(code, product.Title, (decimal)LocalCartService.ParsePrice(product.PriceLine), IsPiece: !product.IsWeighted, Barcode: product.Barcode,
                PictureSource: settings.SendPictures && !string.IsNullOrWhiteSpace(product.ImageUrl) ? product.ImageUrl : null));
            ids.Add(id);
            written[id] = new ScaleSentPlu { Plu = plu, Code = code.ToString(CultureInfo.InvariantCulture), Name = product.Title };
        }
        return (items, written, ids, problems.Count);
    }

    /// <summary>Кнопка «Полная выгрузка (с очисткой)…» стоит на месте «Листа кнопок» (у РС-200 кнопки экрана настраиваются на самих весах).</summary>
    private Button? _pcFullButton;

    /// <summary>Показывает/прячет то, что есть только у РС-200 (вызывается из ApplyBrandVisibility).</summary>
    private void UpdateShtrikhPcExtras()
    {
        if (_pcFullButton is null && KeySheetButton.Parent is Panel panel)
        {
            _pcFullButton = new Button
            {
                Classes = { "SecondaryActionButton" },
                Height = 44,
                Margin = new Avalonia.Thickness(0, 0, 10, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Content = Tr.T("Полная выгрузка (с очисткой)…", "Толук жүктөө (тазалоо менен)…", "Full upload (with clearing)…", "Tam yükleme (temizlemeyle)…", "To‘liq yuklash (tozalash bilan)…"),
            };
            _pcFullButton.Click += async (_, _) => await SendToShtrikhPcAsync(full: true).ConfigureAwait(true);
            panel.Children.Insert(panel.Children.IndexOf(KeySheetButton) + 1, _pcFullButton);
        }
        if (_pcFullButton is not null)
            _pcFullButton.IsVisible = AdvancedOpen && IsShtrikhPc; // 2026-12-03: под «Дополнительно»
        KeySheetButton.IsVisible = AdvancedOpen && !IsShtrikhPc;
    }

    /// <summary>Картинка товара для весов: из кэша миниатюр кассы, иначе скачивание по ссылке товара; затем BMP 288×288. null — фото не получилось.</summary>
    private static async Task<byte[]?> LoadPictureBmpAsync(ShtrikhPcItem item, CancellationToken ct)
    {
        var url = item.PictureSource;
        if (string.IsNullOrWhiteSpace(url))
            return null;
        byte[]? bytes = null;
        var cached = ProductThumbService.TryGetCachedPath(url);
        if (cached is not null)
            bytes = await File.ReadAllBytesAsync(cached, ct).ConfigureAwait(false);
        else if (App.AppHost?.Services is { } services)
        {
            var authApi = services.GetRequiredService<NurMarketKassa.Services.Api.IAuthApiService>();
            var apiBaseUrl = services.GetRequiredService<AppSettings>().ApiBaseUrl;
            bytes = await ProductThumbService.DownloadOriginalAsync(authApi, apiBaseUrl, url, ct).ConfigureAwait(false);
        }
        if (bytes is null)
            return null;
        return await Task.Run(() => ShtrikhPcPictureConverter.ToBmp(bytes), ct).ConfigureAwait(false);
    }

    /// <summary>«Главный экран: N товаров на M экранах (файл …). Чтобы увидеть изменения — «Конфигурация» → «Продолжение работы»…» — итог сценария главного экрана весов.</summary>
    private static string ScenarioSummary(ShtrikhPcScenarioResult? r, bool reloadFlagCreated = false)
    {
        if (r is null || r.Status == ShtrikhPcScenarioStatus.Skipped)
            return "";
        if (r.Status == ShtrikhPcScenarioStatus.Failed)
            return " ⚠ " + Tr.T($"Главный экран весов не обновлён (сценарий не записан: {r.Detail}).", $"Таразанын башкы экраны жаңыртылган жок (сценарий жазылган жок: {r.Detail}).",
                $"The scale's main screen was not updated (the scenario was not written: {r.Detail}).", $"Tartının ana ekranı güncellenmedi (senaryo yazılamadı: {r.Detail}).", $"Tarozining bosh ekrani yangilanmadi (ssenariy yozilmadi: {r.Detail}).");
        var backupRu = r.BackupPath is null ? "" : $" Прежний файл сохранён: {System.IO.Path.GetFileName(r.BackupPath)}.";
        var backupKy = r.BackupPath is null ? "" : $" Мурунку файл сакталды: {System.IO.Path.GetFileName(r.BackupPath)}.";
        var backupEn = r.BackupPath is null ? "" : $" The previous file was saved: {System.IO.Path.GetFileName(r.BackupPath)}.";
        var backupTr = r.BackupPath is null ? "" : $" Önceki dosya kaydedildi: {System.IO.Path.GetFileName(r.BackupPath)}.";
        var backupUz = r.BackupPath is null ? "" : $" Oldingi fayl saqlandi: {System.IO.Path.GetFileName(r.BackupPath)}.";
        return " " + Tr.T($"Главный экран: {r.Products} товаров на {r.Screens} экранах (файл {r.Path}).{backupRu} {ReloadRu(reloadFlagCreated)}",
            $"Башкы экран: {r.Screens} экранда {r.Products} товар (файл {r.Path}).{backupKy} {ReloadKy(reloadFlagCreated)}",
            $"Main screen: {r.Products} products on {r.Screens} screens (file {r.Path}).{backupEn} {ReloadEn(reloadFlagCreated)}",
            $"Ana ekran: {r.Screens} ekranda {r.Products} ürün (dosya {r.Path}).{backupTr} {ReloadTr(reloadFlagCreated)}",
            $"Bosh ekran: {r.Screens} ta ekranda {r.Products} ta mahsulot (fayl {r.Path}).{backupUz} {ReloadUz(reloadFlagCreated)}")
            // 2026-11-12 (ТЗ PC-200, п. 1 и 4.3): самый надёжный способ показать новый экран — выйти из самообслуживания и войти снова.
            + " " + Tr.T("Надёжнее всего: выйдите из самообслуживания (нажать «Вес», затем «Стоимость» — оба за 1 секунду) и войдите снова.",
                "Эң ишенимдүүсү: өз алдынча тейлөөдөн чыгыңыз («Вес», анан «Стоимость» — экөө тең 1 секундда) жана кайра кириңиз.",
                "Most reliable: leave self-service (tap “Вес”, then “Стоимость”, both within 1 second) and enter it again.",
                "En güveniliri: self servisten çıkın («Вес», sonra «Стоимость» — ikisi de 1 saniye içinde) ve yeniden girin.",
                "Eng ishonchlisi: o‘zini-o‘zi xizmatdan chiqing («Вес», so‘ng «Стоимость» — ikkalasi 1 soniyada) va qayta kiring.");
    }

    // 2026-11-06 (Паспорт версий 2.1.3.7, параметры 953/954): с флагом перезагрузки весы сами перечитывают главный экран после загрузки.
    private static string ReloadRu(bool flag) => flag
        ? "Весы перечитают главный экран сами через 1–2 минуты после загрузки (параметр 953); если нет — «Система и печать» → «Конфигурация» → «Продолжение работы»."
        : "Чтобы увидеть изменения: на весах «Система и печать» → «Конфигурация» → «Продолжение работы» (или перезапустите программу весов, если не обновилось).";
    private static string ReloadKy(bool flag) => flag
        ? "Тараза жүктөөдөн кийин 1–2 мүнөттө башкы экранды өзү кайра окуйт (953-параметр); болбосо — «Система и печать» → «Конфигурация» → «Продолжение работы»."
        : "Өзгөрүүнү көрүү үчүн: таразада «Система и печать» → «Конфигурация» → «Продолжение работы» (жаңыланбаса — таразанын программасын кайра иштетиңиз).";
    private static string ReloadEn(bool flag) => flag
        ? "The scale will re-read the main screen by itself 1–2 minutes after loading (parameter 953); if not — “System and printing” → “Configuration” → “Continue work”."
        : "To see the change: on the scale “System and printing” → “Configuration” → “Continue work” (or restart the scale program if it did not update).";
    private static string ReloadTr(bool flag) => flag
        ? "Tartı yüklemeden 1–2 dakika sonra ana ekranı kendisi yeniden okur (parametre 953); olmazsa — «Система и печать» → «Конфигурация» → «Продолжение работы»."
        : "Değişikliği görmek için: tartıda «Система и печать» → «Конфигурация» → «Продолжение работы» (güncellenmediyse tartı programını yeniden başlatın).";
    private static string ReloadUz(bool flag) => flag
        ? "Tarozi yuklangandan 1–2 daqiqa keyin bosh ekranni o‘zi qayta o‘qiydi (953-parametr); bo‘lmasa — «Система и печать» → «Конфигурация» → «Продолжение работы»."
        : "O‘zgarishni ko‘rish uchun: tarozida «Система и печать» → «Конфигурация» → «Продолжение работы» (yangilanmasa — tarozi dasturini qayta ishga tushiring).";

    /// <summary>«Картинки: M из K, без фото: L» — итог картинок выгрузки (для строки состояния и журнала).</summary>
    private static string PictureSummary(ShtrikhPcPictureStats? s)
    {
        if (s is null)
            return "";
        var lateRu = s.TimedOut > 0 ? $", не успели: {s.TimedOut} (догрузятся в следующий раз)" : "";
        var lateKy = s.TimedOut > 0 ? $", үлгүргөн жок: {s.TimedOut} (кийинки жолу жүктөлөт)" : "";
        var lateEn = s.TimedOut > 0 ? $", out of time: {s.TimedOut} (next time)" : "";
        var lateTr = s.TimedOut > 0 ? $", yetişmedi: {s.TimedOut} (sonraki sefer)" : "";
        var lateUz = s.TimedOut > 0 ? $", ulgurmadi: {s.TimedOut} (keyingi safar)" : "";
        var noTileRu = s.Placeholders == 0 && s.NoPhoto > 0 ? $", без фото и без плитки: {s.NoPhoto}" : "";
        var noTileKy = s.Placeholders == 0 && s.NoPhoto > 0 ? $", сүрөтсүз жана плиткасыз: {s.NoPhoto}" : "";
        var noTileEn = s.Placeholders == 0 && s.NoPhoto > 0 ? $", no photo and no tile: {s.NoPhoto}" : "";
        var noTileTr = s.Placeholders == 0 && s.NoPhoto > 0 ? $", fotoğrafsız ve karosuz: {s.NoPhoto}" : "";
        var noTileUz = s.Placeholders == 0 && s.NoPhoto > 0 ? $", rasmsiz va plitkasiz: {s.NoPhoto}" : "";
        return " " + Tr.T($"Картинки: {s.WithPhoto} с фото, {s.Placeholders} заглушек, {s.Failed} не получились{noTileRu}{lateRu}.",
            $"Сүрөттөр: {s.WithPhoto} сүрөт менен, {s.Placeholders} толтургуч, {s.Failed} болгон жок{noTileKy}{lateKy}.",
            $"Pictures: {s.WithPhoto} with photo, {s.Placeholders} placeholders, {s.Failed} failed{noTileEn}{lateEn}.",
            $"Resimler: {s.WithPhoto} fotoğraflı, {s.Placeholders} yer tutucu, {s.Failed} başarısız{noTileTr}{lateTr}.",
            $"Rasmlar: {s.WithPhoto} foto bilan, {s.Placeholders} to‘ldirgich, {s.Failed} chiqmadi{noTileUz}{lateUz}.");
    }

    private async Task SendToShtrikhPcAsync(bool full = false)
    {
        var selectedIds = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        if (selectedIds.Count == 0)
        {
            StatusText.Text = Tr.T("Выберите хотя бы один товар.", "Жок дегенде бир товарды тандаңыз.", "Select at least one product.", "En az bir ürün seçin.", "Kamida bitta mahsulotni tanlang.");
            return;
        }

        var settings = ShtrikhPcSettings.Current;
        if (settings.Folder.Length == 0)
        {
            StatusText.Text = ScaleUi.PcFolderCheckText(ShtrikhPcFolderCheck.NoFolder, "", "");
            return;
        }
        if (full)
        {
            // Полная выгрузка: $$$CLR + только товары кассы. Обычная выгрузка очистку не добавляет.
            var count = selectedIds.Count;
            var ok = await PosDialogHost.ShowAsync(new PosConfirmDialog(
                Tr.T("Полная выгрузка с очисткой базы весов", "Таразанын базасын тазалап толук жүктөө", "Full upload with clearing the scale database", "Tartı veritabanını temizleyerek tam yükleme", "Tarozi bazasini tozalab to‘liq yuklash"),
                Tr.T($"Будет очищена база товаров на весах ($$$CLR) и записаны заново только товары кассы (отмечено: {count}). Товары и картинки, которых нет в кассе, пропадут с весов. Тестовые товары удалятся.",
                     $"Таразадагы товарлар базасы тазаланат ($$$CLR) жана кассанын гана товарлары кайра жазылат (белгиленген: {count}). Кассада жок товарлар жана сүрөттөр таразадан жоголот. Сынак товарлар өчөт.",
                     $"The goods database on the scale will be cleared ($$$CLR) and only the till's goods will be written again (ticked: {count}). Goods and pictures that are not in the till will disappear from the scale. Test goods will be deleted.",
                     $"Tartıdaki ürün veritabanı temizlenecek ($$$CLR) ve yalnızca kasanın ürünleri yeniden yazılacak (işaretli: {count}). Kasada olmayan ürünler ve resimler tartıdan silinecek. Test ürünleri silinecek.",
                     $"Tarozidagi tovarlar bazasi tozalanadi ($$$CLR) va faqat kassa tovarlari qaytadan yoziladi (belgilangan: {count}). Kassada yo‘q tovarlar va rasmlar tarozidan yo‘qoladi. Sinov tovarlari o‘chadi."),
                confirmText: Tr.T("Очистить и выгрузить", "Тазалап жүктөө", "Clear and upload", "Temizle ve yükle", "Tozalab yuklash"),
                accent: PosConfirmAccent.Danger), this).ConfigureAwait(true) == true;
            if (!ok)
                return;
            // 2026-11-19 (ТЗ «Весы РС-200», п. 3): очистку нельзя нажать случайно — второй шаг, слово вводится вручную. Форматы этикеток при этом восстанавливаются (строки <L).
            var word = Tr.T("ОЧИСТИТЬ", "ТАЗАЛОО", "CLEAR", "TEMIZLE", "TOZALASH");
            var typed = await App.GetRequiredService<NurMarketKassa.Core.Contracts.IUserPrompts>().ConfirmWithCodeAsync(
                Tr.T("Подтвердите очистку весов", "Таразаны тазалоону ырастаңыз", "Confirm clearing the scale", "Tartı temizlemeyi onaylayın", "Tarozini tozalashni tasdiqlang"),
                Tr.T($"Введите слово {word}, чтобы очистить товары, картинки и этикетки на весах. Стандартные форматы и «58x40 / 58x30» касса запишет обратно.",
                     $"Таразадагы товарларды, сүрөттөрдү жана этикеткаларды тазалоо үчүн {word} сөзүн киргизиңиз. Стандарттык форматтарды жана «58x40 / 58x30» касса кайра жазат.",
                     $"Type {word} to clear the goods, pictures and labels on the scale. The till writes the standard formats and “58x40 / 58x30” back.",
                     $"Tartıdaki ürünleri, resimleri ve etiketleri temizlemek için {word} yazın. Standart biçimleri ve «58x40 / 58x30» kasa geri yazar.",
                     $"Tarozidagi mahsulotlar, rasmlar va yorliqlarni tozalash uchun {word} so‘zini kiriting. Standart formatlar va «58x40 / 58x30» ni kassa qayta yozadi."),
                t => string.Equals((t ?? "").Trim(), word, StringComparison.OrdinalIgnoreCase)).ConfigureAwait(true);
            if (!typed)
                return;
        }
        settings.ClearBase = full;
        // 2026-11-06: точка расширения — готовый PCScale.txt с сервера NurCRM (GET /api/main/products/scale-export/?format=shtrih_pc200, Умар добавит позже).
        // Пока скачивание не реализовано: касса всегда собирает файл сама (ShtrikhPcSettings.FileSource в окне не выбирается).

        SendButton.IsEnabled = false;
        StatusText.Text = Tr.T("Запись файла в папку весов…", "Файлды таразанын папкасына жазуу…", "Writing the file to the scale folder…", "Dosya tartı klasörüne yazılıyor…", "Fayl tarozi papkasiga yozilmoqda…");
        SetProgress(0, 1);
        try
        {
            var (items, written, recordIds, problemCount) = BuildShtrikhPcItems(selectedIds, settings);
            // Картинки товаров: плитки товаров на весах показывают картинку. Не больше ~2,5 минут на выгрузку, неизменившиеся не перекачиваются.
            var pictureProgress = new Progress<(int Done, int Total)>(p =>
            {
                SetProgress(p.Done, p.Total);
                StatusText.Text = Tr.T($"Картинки товаров: {p.Done} из {p.Total}…", $"Товар сүрөттөрү: {p.Total} ичинен {p.Done}…", $"Product pictures: {p.Done} of {p.Total}…", $"Ürün resimleri: {p.Done} / {p.Total}…", $"Tovar rasmlari: {p.Total} dan {p.Done}…");
            });
            var pictureStep = settings.SendPictures
                ? ShtrikhPcPictures.CreateStep(LoadPictureBmpAsync, ShtrikhPcPictureState.Load(), TimeSpan.FromSeconds(150), TimeSpan.FromSeconds(25), pictureProgress,
                    placeholder: settings.PlaceholderPictures
                        ? new ShtrikhPcPlaceholder(item => ShtrikhPcPlaceholderRenderer.Render(item.Name, item.Code,
                            settings.PlaceholderShowPrice ? ShtrikhPcImportWriter.FormatPrice(item.Price, settings.PriceDecimals, ".") : null), settings.PlaceholderShowPrice)
                        : null)
                : null;
            // 2026-11-12: коды главного экрана — эта отправка + отправленные раньше (при полной выгрузке с очисткой — только эта).
            var screenOrder = ShtrikhPcScreenOrder(written, full);
            var result = await ShtrikhPcImportWriter.WriteAsync(items, settings, overwritePending: false, settings.MaxProductCode, CancellationToken.None, pictureStep, screenOrder).ConfigureAwait(true);
            if (result.Status == ShtrikhPcWriteStatus.PendingNotAccepted)
            {
                // Прежний файл весы ещё не приняли: без подтверждения не затираем.
                // 2026-11-13: автоотправка (_silent) никогда не спрашивает и не затирает: строки — «не отправлено», повтор по очереди (2, 5, 15, 30 минут).
                if (_silent)
                {
                    PosLogger.Log("Автоотправка на весы Штрих РС: предыдущий файл ещё не принят весами — файл не заменён, повтор позже.", "SCALES");
                    foreach (var row in _allRows.Where(r => r.IsSelected))
                        row.SetStatus(NotSentText(), RowState.Warning);
                    StatusText.Text = Tr.T("Предыдущая загрузка ещё не принята весами", "Мурунку жүктөөнү тараза азырынча кабыл алган жок", "The previous upload has not been accepted by the scale yet", "Önceki yükleme henüz tartı tarafından kabul edilmedi", "Oldingi yuklashni tarozi hali qabul qilmadi");
                    return;
                }
                var overwrite = await PosDialogHost.ShowAsync(new PosConfirmDialog(
                    Tr.T("Предыдущая загрузка ещё не принята весами", "Мурунку жүктөөнү тараза азырынча кабыл алган жок", "The previous upload has not been accepted by the scale yet", "Önceki yükleme henüz tartı tarafından kabul edilmedi", "Oldingi yuklashni tarozi hali qabul qilmadi"),
                    Tr.T("В папке весов лежит прежний файл со статусом «не обработан» и флаг-файл. Подождите период «Обновление» на весах или нажмите там «Импорт данных». Заменить файл новым сейчас? Товары из прежнего файла, которых нет в новом, на весы не попадут.",
                         "Таразанын папкасында «иштетилген эмес» абалындагы мурунку файл жана флаг-файл турат. Таразадагы «Обновление» мөөнөтүн күтүңүз же ал жерде «Импорт данных» басыңыз. Файлды азыр жаңысына алмаштырабызбы? Мурунку файлдагы, бирок жаңыда жок товарлар таразага түшпөйт.",
                         "The scale folder holds the previous file marked “not processed” and a flag file. Wait for the scale's “Update” period or press “Import data” there. Replace the file with the new one now? Goods that were in the previous file but not in the new one will not reach the scale.",
                         "Tartı klasöründe «işlenmedi» durumunda önceki dosya ve bayrak dosyası duruyor. Tartıdaki «Обновление» süresini bekleyin veya orada «Импорт данных»a basın. Dosya şimdi yenisiyle değiştirilsin mi? Önceki dosyada olup yenisinde olmayan ürünler tartıya ulaşmaz.",
                         "Tarozi papkasida «qayta ishlanmagan» holatdagi oldingi fayl va bayroq-fayl turibdi. Tarozidagi «Обновление» muddatini kuting yoki u yerda «Import danych» ni bosing. Faylni hozir yangisiga almashtiramizmi? Oldingi faylda bor, yangisida yo‘q mahsulotlar taroziga tushmaydi."),
                    confirmText: Tr.T("Заменить файл", "Файлды алмаштыруу", "Replace the file", "Dosyayı değiştir", "Faylni almashtirish"),
                    accent: PosConfirmAccent.Danger), this).ConfigureAwait(true) == true;
                if (!overwrite)
                {
                    StatusText.Text = Tr.T("Предыдущая загрузка ещё не принята весами — файл не заменён. Подождите период «Обновление» или нажмите на весах «Импорт данных».",
                        "Мурунку жүктөөнү тараза азырынча кабыл алган жок — файл алмаштырылган жок. «Обновление» мөөнөтүн күтүңүз же таразада «Импорт данных» басыңыз.",
                        "The previous upload has not been accepted by the scale yet — the file was not replaced. Wait for the “Update” period or press “Import data” on the scale.",
                        "Önceki yükleme henüz tartı tarafından kabul edilmedi — dosya değiştirilmedi. «Обновление» süresini bekleyin veya tartıda «Импорт данных»a basın.",
                        "Oldingi yuklashni tarozi hali qabul qilmadi — fayl almashtirilmadi. «Обновление» muddatini kuting yoki tarozida «Импорт данных» ni bosing.");
                    foreach (var row in _allRows.Where(r => r.IsSelected))
                        row.SetStatus(NotSentText(), RowState.Warning);
                    return;
                }
                result = await ShtrikhPcImportWriter.WriteAsync(items, settings, overwritePending: true, settings.MaxProductCode, CancellationToken.None, pictureStep, screenOrder).ConfigureAwait(true);
            }

            var rowsById = _allRows.ToDictionary(r => r.Id);
            if (result.Status == ShtrikhPcWriteStatus.Ok)
            {
                foreach (var id in recordIds)
                {
                    if (rowsById.TryGetValue(id, out var row))
                        row.SetStatus(SentText() + " · " + Tr.T("код ", "код ", "code ", "kod ", "kod ") + written[id].Code, RowState.Ok);
                }
                RememberSent(written, Array.Empty<int>());
                PosLogger.Log($"Весы Штрих РС: записано {result.Written} товаров в {result.ImportPath}" + (full ? " (полная выгрузка с очисткой)" : ""), "SCALES");
                if (result.Pictures is { } ps)
                    PosLogger.Log($"Весы Штрих РС: картинки: с картинкой {ps.WithPicture} из {ps.Total} (записано {ps.Written}, не менялись {ps.Unchanged}), без фото {ps.NoPhoto}, не получились {ps.Failed}, не успели {ps.TimedOut}", "SCALES");
                foreach (var warning in result.Warnings)
                    PosLogger.Log($"Весы Штрих РС: {warning}", "SCALES");
                StatusText.Text = Tr.T($"Записано в папку весов: {result.Written} (файл {result.ImportPath}). Весы загрузят товары в течение нескольких минут (по настройке весов «Обновление», параметр 11; на заводе 10 минут) или сразу — «Система и печать» → «Импорт данных».",
                        $"Таразанын папкасына жазылды: {result.Written} (файл {result.ImportPath}). Тараза товарларды бир нече мүнөттө жүктөйт (таразадагы «Обновление» жөндөөсү боюнча, 11-параметр; заводдо 10 мүнөт) же дароо — «Система и печать» → «Импорт данных».",
                        $"Written to the scale folder: {result.Written} (file {result.ImportPath}). The scale will load the goods within a few minutes (per the scale's “Update” setting, parameter 11; 10 minutes from the factory) or right away — “System and printing” → “Import data”.",
                        $"Tartı klasörüne yazıldı: {result.Written} (dosya {result.ImportPath}). Tartı ürünleri birkaç dakika içinde yükler (tartının «Обновление» ayarına göre, parametre 11; fabrikada 10 dakika) ya da hemen — «Система и печать» → «Импорт данных».",
                        $"Tarozi papkasiga yozildi: {result.Written} (fayl {result.ImportPath}). Tarozi mahsulotlarni bir necha daqiqada yuklaydi (tarozidagi «Обновление» sozlamasiga ko‘ra, 11-parametr; zavodda 10 daqiqa) yoki darhol — «Система и печать» → «Import danych».")
                    + PictureSummary(result.Pictures)
                    + ScenarioSummary(result.Scenario, result.ReloadFlags is { Count: > 0 })
                    + (settings.QuickKeys && result.Written > 0 ? Tr.T($" Кнопки быстрого доступа: назначено {Math.Min(result.Written, settings.QuickKeyCount)} (применятся, если на весах в «Импорт» стоит галочка «Конфигурация»).",
                        $" Тез жеткиликтүүлүк баскычтары: {Math.Min(result.Written, settings.QuickKeyCount)} дайындалды («Импорт» ичинде «Конфигурация» белгиси турса колдонулат).",
                        $" Quick-access buttons: {Math.Min(result.Written, settings.QuickKeyCount)} assigned (applied if the scale's “Import” has the “Configuration” box ticked).",
                        $" Hızlı erişim düğmeleri: {Math.Min(result.Written, settings.QuickKeyCount)} atandı (tartıda «Импорт»ta «Конфигурация» işaretliyse uygulanır).",
                        $" Tez kirish tugmalari: {Math.Min(result.Written, settings.QuickKeyCount)} biriktirildi («Импорт» da «Конфигурация» belgisi turganda qo‘llanadi).") : "")
                    + (settings.ClearBase ? Tr.T(" В конце файла команда очистки базы: весы сначала сотрут свои товары.", " Файлдын аягында базаны тазалоо буйругу: тараза адегенде өзүнүн товарларын өчүрөт.", " The file ends with the clear-database command: the scale erases its goods first.", " Dosyanın sonunda veritabanı temizleme komutu var: tartı önce ürünlerini siler.", " Fayl oxirida bazani tozalash buyrug‘i bor: tarozi avval o‘z mahsulotlarini o‘chiradi.") : "")
                    + (_codeReplaceNote.Length > 0 ? _codeReplaceNote : "")
                    + (result.Warnings.Count > 0 ? " ⚠ " + string.Join(" · ", result.Warnings.Take(3)) + (result.Warnings.Count > 3 ? $" (+{result.Warnings.Count - 3})" : "") : "")
                    + (problemCount > 0 ? Tr.T($" Не записано (⚠ в строках): {problemCount}.", $" Жазылган жок (саптарда ⚠): {problemCount}.", $" Not written (⚠ in rows): {problemCount}.", $" Yazılmadı (satırlarda ⚠): {problemCount}.", $" Yozilmadi (qatorlarda ⚠): {problemCount}.") : "");
                // 2026-11-12: файл записан — но покажут ли весы товары? Читаем их настройки (только чтение, до ~3 с) и говорим, что мешает.
                StatusText.Text += await ShtrikhPcScreenWarningAsync(settings).ConfigureAwait(true);
                // 2026-11-12 (ТЗ PC-200, п. 3): ждём, пока весы удалят флаг и поставят «@» (до 5 минут), — в фоне, окно и кнопки свободны.
                _ = WaitForShtrikhPcAcceptanceAsync(settings, StatusText.Text ?? "");
                return;
            }

            foreach (var row in _allRows.Where(r => r.IsSelected))
                row.SetStatus(NotSentText(), RowState.Error);
            StatusText.Text = result.Status switch
            {
                ShtrikhPcWriteStatus.NoFolder => ScaleUi.PcFolderCheckText(ShtrikhPcFolderCheck.NoFolder, "", ""),
                ShtrikhPcWriteStatus.FolderUnavailable => ScaleUi.PcFolderCheckText(ShtrikhPcFolderCheck.NotFound, result.Detail ?? "", settings.Folder),
                ShtrikhPcWriteStatus.NoAccess => ScaleUi.PcFolderCheckText(ShtrikhPcFolderCheck.NoAccess, result.Detail ?? "", settings.Folder),
                ShtrikhPcWriteStatus.NoConnection => ScaleUi.PcFolderCheckText(ShtrikhPcFolderCheck.NoConnection, result.Detail ?? "", settings.Folder),
                ShtrikhPcWriteStatus.BadCredentials => ScaleUi.PcFolderCheckText(ShtrikhPcFolderCheck.BadCredentials, result.Detail ?? "", settings.Folder),
                ShtrikhPcWriteStatus.Unsupported => ScaleUi.PcFolderCheckText(ShtrikhPcFolderCheck.Unsupported, result.Detail ?? "", settings.Folder),
                ShtrikhPcWriteStatus.NothingToWrite => Tr.T("Нечего записывать — исправьте строки с ⚠ (код товара) или выберите товары.", "Жазууга эч нерсе жок — ⚠ белгиси бар саптарды (товар коду) оңдоңуз же товарларды тандаңыз.", "Nothing to write — fix the rows marked ⚠ (item code) or choose goods.", "Yazılacak bir şey yok — ⚠ işaretli satırları (ürün kodu) düzeltin veya ürün seçin.", "Yozish uchun hech narsa yo‘q — ⚠ belgili qatorlarni (tovar kodi) tuzating yoki tovarlarni tanlang.")
                    + (result.Warnings.Count > 0 ? " " + string.Join(" · ", result.Warnings.Take(3)) : ""),
                _ => Tr.T("Не удалось записать файл в папку весов: ", "Файлды таразанын папкасына жазуу мүмкүн болгон жок: ", "Could not write the file to the scale folder: ", "Dosya tartı klasörüne yazılamadı: ", "Faylni tarozi papkasiga yozib bo‘lmadi: ") + result.Detail,
            };
            PosLogger.Log($"Весы Штрих РС: запись в {result.ImportPath} не удалась: {result.Status} {result.Detail}", "SCALES");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Весы Штрих РС: отправка не удалась: {ex}", "SCALES");
            foreach (var row in _allRows.Where(r => r.IsSelected))
                row.SetStatus(NotSentText(), RowState.Error);
            StatusText.Text = Tr.T("Ошибка отправки: ", "Жиберүү катасы: ", "Send error: ", "Gönderme hatası: ", "Yuborish xatosi: ") + ServerOutageMonitor.DeviceFailureText(ex);
        }
        finally
        {
            HideProgress();
            SendButton.IsEnabled = true;
        }
    }

    /// <summary>2026-11-12 (жалоба «отправил — на экране весов не видно»): коды главного экрана весов в порядке списка окна — товары этой отправки (их код в файле) и отправленные
    /// на эти весы раньше (код из «отправлено», если товар ещё в списке). Полная выгрузка с очисткой — null: на экране только эта отправка.</summary>
    private List<long>? ShtrikhPcScreenOrder(IReadOnlyDictionary<string, ScaleSentPlu> written, bool full)
    {
        var hasKeys = _allRows.Any(r => int.TryParse((r.HotkeyText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var k) && k > 0);
        if (full && !hasKeys)
            return null;
        var sent = LabelScaleStore.Active.SentPlus;
        var order = new List<long>();
        // 2026-11-19: колонка «Клавиша» раньше игнорировалась для РС-200 (кнопки шли в порядке списка) — товары с номером кнопки идут первыми по возрастанию номера.
        foreach (var row in _allRows.OrderBy(r => int.TryParse((r.HotkeyText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var k) && k > 0 ? k : int.MaxValue))
        {
            var code = written.TryGetValue(row.Id, out var now) ? now.Code : sent.TryGetValue(row.Id, out var before) ? before.Code : null;
            if (long.TryParse(code, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0)
                order.Add(value);
        }
        return order;
    }

    private CancellationTokenSource? _pcWaitCts;
    private bool _pcWaitHooked;

    /// <summary>2026-11-12 (ТЗ PC-200, п. 3 и прокол 1): ждёт, пока весы примут файл (флаг удалён, во 2-й строке «@»), не дольше 5 минут, и дописывает итог к строке состояния.
    /// Новая отправка или закрытие окна прерывают прежнее ожидание. Только чтение папки весов.</summary>
    private async Task WaitForShtrikhPcAcceptanceAsync(ShtrikhPcSettings settings, string baseText)
    {
        _pcWaitCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pcWaitCts = cts;
        if (!_pcWaitHooked)
        {
            _pcWaitHooked = true;
            Closed += (_, _) => _pcWaitCts?.Cancel();
        }
        StatusText.Text = baseText + " ⏳ " + Tr.T("Ждём, пока весы примут файл (до 5 минут)…", "Тараза файлды кабыл алганча күтөбүз (5 мүнөткө чейин)…", "Waiting for the scale to accept the file (up to 5 minutes)…",
            "Tartının dosyayı kabul etmesi bekleniyor (en fazla 5 dakika)…", "Tarozi faylni qabul qilishini kutyapmiz (5 daqiqagacha)…");
        ShtrikhPcAcceptResult result;
        try
        {
            result = await ShtrikhPcImportWriter.WaitForAcceptanceAsync(settings, ct: cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Весы Штрих РС: ожидание приёма не удалось: {ex.GetType().Name}: {ex.Message}", "SCALES");
            return;
        }
        if (!ReferenceEquals(_pcWaitCts, cts))
            return; // уже идёт новая отправка
        var seconds = ((int)result.Waited.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        PosLogger.Log($"Весы Штрих РС: приём файла — {result.Status} за {seconds} с {result.Detail}", "SCALES");
        var tail = result.Status switch
        {
            ShtrikhPcAcceptStatus.Accepted => " ✓ " + Tr.T($"Весы приняли файл за {seconds} с. Проверьте на весах товар по коду; если его нет — на весах выключен «Импорт товаров» (817): такие строки весы пропускают молча.",
                $"Тараза файлды {seconds} с ичинде кабыл алды. Таразада товарды код менен текшериңиз; жок болсо — таразада «Товарларды импорттоо» (817) өчүк: андай саптарды тараза унчукпай өткөрүп жиберет.",
                $"The scale accepted the file in {seconds} s. Check the product by code on the scale; if it is not there, “Import goods” (817) is off on the scale: the scale silently skips such lines.",
                $"Tartı dosyayı {seconds} sn'de kabul etti. Tartıda ürünü kodla kontrol edin; yoksa tartıda «Ürün içe aktarma» (817) kapalı: tartı bu satırları sessizce atlar.",
                $"Tarozi faylni {seconds} soniyada qabul qildi. Tarozida mahsulotni kod bo‘yicha tekshiring; bo‘lmasa — tarozida «Mahsulotlarni import» (817) o‘chiq: tarozi bunday qatorlarni jimgina o‘tkazib yuboradi."),
            ShtrikhPcAcceptStatus.Timeout => " ⚠ " + Tr.T("Весы не забрали файл за 5 минут (флаг-файл на месте): весы выключены, программа весов закрыта или весы ждут другое имя файла импорта. Нажмите на весах «Система и печать» → «Импорт данных» или проверьте «Настройки весов…».",
                "Тараза файлды 5 мүнөттө алган жок (желек-файл ордунда): тараза өчүк, таразанын программасы жабык же тараза импорттун башка файл атын күтөт. Таразада «Система и печать» → «Импорт данных» басыңыз же «Тараза жөндөөлөрүн…» текшериңиз.",
                "The scale did not pick up the file within 5 minutes (the flag file is still there): the scale is off, its program is closed or it expects another import file name. Press “System and printing” → “Import data” on the scale or check “Scale settings…”.",
                "Tartı dosyayı 5 dakikada almadı (bayrak dosyası duruyor): tartı kapalı, tartı programı kapalı ya da tartı başka bir içe aktarma dosya adı bekliyor. Tartıda «Система и печать» → «Импорт данных»a basın veya «Tartı ayarları…»nı kontrol edin.",
                "Tarozi faylni 5 daqiqada olmadi (bayroq-fayl joyida): tarozi o‘chiq, tarozi dasturi yopiq yoki tarozi boshqa import fayl nomini kutyapti. Tarozida «Система и печать» → «Импорт данных» ni bosing yoki «Tarozi sozlamalari…» ni tekshiring."),
            ShtrikhPcAcceptStatus.FlagGoneNotMarked => " ⚠ " + Tr.T("Флаг-файл исчез, но весы не отметили файл как обработанный («@»): возможно, файл забрал кто-то другой. Повторите отправку.",
                "Желек-файл жоголду, бирок тараза файлды иштетилди деп белгилеген жок («@»): балким, файлды башка бирөө алгандыр. Кайра жөнөтүңүз.",
                "The flag file disappeared but the scale did not mark the file as processed (“@”): someone else may have taken it. Send again.",
                "Bayrak dosyası kayboldu ama tartı dosyayı işlendi olarak işaretlemedi («@»): dosyayı başka biri almış olabilir. Yeniden gönderin.",
                "Bayroq-fayl yo‘qoldi, lekin tarozi faylni qayta ishlangan deb belgilamadi («@»): balki faylni boshqa birov olgandir. Qayta yuboring."),
            _ => " ⚠ " + Tr.T("Не удалось проверить, приняли ли весы файл: папка весов не отвечала (весы перезагружались или пропала сеть). Проверьте товар на весах.",
                "Тараза файлды кабыл алганын текшерүү мүмкүн болгон жок: таразанын папкасы жооп берген жок (тараза кайра жүктөлдү же тармак жоголду). Товарды таразада текшериңиз.",
                "Could not check whether the scale accepted the file: the scale folder did not answer (the scale restarted or the network dropped). Check the product on the scale.",
                "Tartının dosyayı kabul edip etmediği kontrol edilemedi: tartı klasörü yanıt vermedi (tartı yeniden başladı veya ağ koptu). Ürünü tartıda kontrol edin.",
                "Tarozi faylni qabul qilganini tekshirib bo‘lmadi: tarozi papkasi javob bermadi (tarozi qayta ishga tushdi yoki tarmoq uzildi). Mahsulotni tarozida tekshiring."),
        };
        StatusText.Text = baseText + tail;
    }

    /// <summary>2026-11-12: после записи файла читает настройки весов (Config.txt / Export.txt, только чтение) и возвращает « ⚠ …», если весы не заберут файл или не покажут товары
    /// на главном экране (<see cref="ShtrikhPcConfig.ScreenProblems"/>). Не прочитались — пусто (пишется в журнал).</summary>
    private static async Task<string> ShtrikhPcScreenWarningAsync(ShtrikhPcSettings settings)
    {
        try
        {
            var read = await ShtrikhPcConfigIo.ReadFromFolderAsync(settings).ConfigureAwait(true);
            if (read.Status != ShtrikhPcConfigIoStatus.Ok || read.Data is null)
            {
                PosLogger.Log($"Весы Штрих РС: настройки весов для проверки экрана не прочитаны ({read.Status}).", "SCALES");
                return "";
            }
            var problems = ShtrikhPcConfig.ScreenProblems(settings, read.Data);
            foreach (var problem in problems)
                PosLogger.Log($"Весы Штрих РС: экран весов: {problem} (по файлу {read.Path})", "SCALES");
            if (problems.Count == 0)
                return "";
            return " ⚠ " + Tr.T("Товары могут не появиться на экране весов: ", "Товарлар таразанын экранында чыкпашы мүмкүн: ", "The goods may not appear on the scale screen: ", "Ürünler tartı ekranında görünmeyebilir: ", "Tovarlar tarozi ekranida chiqmasligi mumkin: ")
                + string.Join(" · ", problems);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Весы Штрих РС: проверка настроек весов не удалась: {ex.GetType().Name}: {ex.Message}", "SCALES");
            return "";
        }
    }

    /// <summary>«Сохранить файл ▾» у РС-200: файл импорта в выбранную папку/на флешку (ручной «Импорт данных» на весах) или CSV.</summary>
    private void ShowShtrikhPcSaveMenu()
    {
        var usb = new MenuItem { Header = Tr.T("Файл импорта для весов РС-200 (папка / флешка)", "РС-200 таразасы үчүн импорт файлы (папка / флешка)", "Import file for the RS-200 scale (folder / USB stick)", "RS-200 tartı için içe aktarma dosyası (klasör / USB bellek)", "RS-200 tarozisi uchun import fayli (papka / fleshka)") };
        usb.Click += async (_, _) => await SaveShtrikhPcFileAsync().ConfigureAwait(true);
        var csv = new MenuItem { Header = Tr.T("CSV (PLU; название; единица; цена)", "CSV (PLU; аталышы; бирдиги; баасы)", "CSV (PLU; name; unit; price)", "CSV (PLU; ad; birim; fiyat)", "CSV (PLU; nomi; birligi; narxi)") };
        csv.Click += ExportCsv_Click;
        var flyout = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
        flyout.Items.Add(usb);
        flyout.Items.Add(csv);
        flyout.ShowAt(SaveFileButton);
    }

    /// <summary>Сохраняет файл импорта (без флаг-файла) — для ручного импорта на весах: файл кладётся туда, где весы ждут «Файл импорта»
    /// (по умолчанию Shared\Import\PCScale.txt), затем на весах «Система и печать» → «Импорт данных».</summary>
    private async Task SaveShtrikhPcFileAsync()
    {
        var selectedIds = _allRows.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        if (selectedIds.Count == 0)
            selectedIds = _allRows.Select(r => r.Id).ToList();
        if (selectedIds.Count == 0)
        {
            StatusText.Text = Tr.T("Нечего выгружать: весовых товаров нет.", "Чыгарууга эч нерсе жок: салмактуу товарлар жок.", "Nothing to export: there are no weighed products.", "Dışa aktarılacak bir şey yok: tartılı ürün yok.", "Eksport qilish uchun hech narsa yo'q: vaznli mahsulotlar yo'q.");
            return;
        }

        var settings = ShtrikhPcSettings.Current;
        var (items, written, _, problemCount) = BuildShtrikhPcItems(selectedIds, settings);
        var build = ShtrikhPcImportWriter.Build(items, settings, settings.MaxProductCode);
        if (build.Written == 0)
        {
            StatusText.Text = Tr.T("Нечего записывать — исправьте строки с ⚠ (код товара).", "Жазууга эч нерсе жок — ⚠ белгиси бар саптарды (товар коду) оңдоңуз.", "Nothing to write — fix the rows marked ⚠ (item code).", "Yazılacak bir şey yok — ⚠ işaretli satırları (ürün kodu) düzeltin.", "Yozish uchun hech narsa yo‘q — ⚠ belgili qatorlarni (mahsulot kodi) tuzating.");
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.T("Файл импорта для весов РС-200", "РС-200 таразасы үчүн импорт файлы", "Import file for the RS-200 scale", "RS-200 tartı için içe aktarma dosyası", "RS-200 tarozisi uchun import fayli"),
            SuggestedFileName = System.IO.Path.GetFileName(settings.ImportFile.Replace('\\', '/')) is { Length: > 0 } name ? name : "PCScale.txt",
            FileTypeChoices = [new FilePickerFileType("TXT") { Patterns = ["*.txt"] }],
        });
        if (file is null)
            return;
        try
        {
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(ShtrikhPcImportWriter.Encode(build.Text));
        }
        catch (Exception ex)
        {
            StatusText.Text = Tr.T($"Не удалось сохранить файл: {ServerOutageMonitor.FileFailureText(ex)}", $"Файлды сактоо мүмкүн болгон жок: {ServerOutageMonitor.FileFailureText(ex)}", $"Could not save the file: {ServerOutageMonitor.FileFailureText(ex)}", $"Dosya kaydedilemedi: {ServerOutageMonitor.FileFailureText(ex)}", $"Faylni saqlab bo'lmadi: {ServerOutageMonitor.FileFailureText(ex)}");
            return;
        }
        RememberSent(written, Array.Empty<int>());
        PosLogger.Log($"Весы Штрих РС: файл импорта на {build.Written} товаров сохранён вручную", "SCALES");
        StatusText.Text = Tr.T($"Сохранено товаров: {build.Written}. Положите файл на весы как «{settings.ImportFile}» (папка Shared) и нажмите на весах «Система и печать» → «Импорт данных».",
                $"Сакталган товарлар: {build.Written}. Файлды таразага «{settings.ImportFile}» (Shared папкасы) катары коюп, таразада «Система и печать» → «Импорт данных» басыңыз.",
                $"Goods saved: {build.Written}. Put the file on the scale as “{settings.ImportFile}” (the Shared folder) and press “System and printing” → “Import data” on the scale.",
                $"Kaydedilen ürün: {build.Written}. Dosyayı tartıya «{settings.ImportFile}» (Shared klasörü) olarak koyun ve tartıda «Система и печать» → «Импорт данных»a basın.",
                $"Saqlangan mahsulotlar: {build.Written}. Faylni taroziga «{settings.ImportFile}» (Shared papkasi) sifatida qo‘ying va tarozida «Система и печать» → «Импорт данных» ni bosing.")
            + (build.Warnings.Count > 0 ? " ⚠ " + string.Join(" · ", build.Warnings.Take(3)) : "")
            + (problemCount > 0 ? Tr.T($" Не записано (⚠ в строках): {problemCount}.", $" Жазылган жок (саптарда ⚠): {problemCount}.", $" Not written (⚠ in rows): {problemCount}.", $" Yazılmadı (satırlarda ⚠): {problemCount}.", $" Yozilmadi (qatorlarda ⚠): {problemCount}.") : "");
    }

    /// <summary>Пример этикетки РС-200 для первого отмеченного товара: раскладка из Настройки → Весы («Штрих РС-200»), вес 0,144 кг, и как её прочтёт касса.</summary>
    private void UpdateShtrikhPcBarcodeExample(ScalePluRowVm? row)
    {
        var s = ShtrikhPcSettings.Current;
        var code = row is not null && long.TryParse(row.BarcodeCode, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) && c > 0 ? c : 1;
        var example = ScaleBarcodeRules.ShtrikhPcExample(s, code, (decimal)(row?.Price ?? 100));
        var head = Tr.T($"Раскладка весов РС-200: префикс {s.BarcodePrefix}, код {s.CodeLength} зн., «{ShtrikhPcSettings.FormatTitle(s.BarcodeFormat)}»{(s.CodeChecksum ? " + КС" : "")} — те же значения должны стоять на весах (вкладка «Штрих-код»). ",
            $"РС-200 таразасынын жайгашуусу: префикс {s.BarcodePrefix}, код {s.CodeLength} белги, «{ShtrikhPcSettings.FormatTitle(s.BarcodeFormat)}»{(s.CodeChecksum ? " + КС" : "")} — ушул эле маанилер таразада да турушу керек («Штрих-код» өтмөгү). ",
            $"RS-200 layout: prefix {s.BarcodePrefix}, code {s.CodeLength} digits, “{ShtrikhPcSettings.FormatTitle(s.BarcodeFormat)}”{(s.CodeChecksum ? " + КС" : "")} — the same values must be set on the scale (“Barcode” tab). ",
            $"RS-200 düzeni: önek {s.BarcodePrefix}, kod {s.CodeLength} hane, «{ShtrikhPcSettings.FormatTitle(s.BarcodeFormat)}»{(s.CodeChecksum ? " + KS" : "")} — aynı değerler tartıda da olmalı («Штрих-код» sekmesi). ",
            $"RS-200 tartibi: prefiks {s.BarcodePrefix}, kod {s.CodeLength} raqam, «{ShtrikhPcSettings.FormatTitle(s.BarcodeFormat)}»{(s.CodeChecksum ? " + KS" : "")} — xuddi shu qiymatlar tarozida ham bo‘lishi kerak («Штрих-код» varag‘i). ");
        var tail = example is null
            ? "⚠ " + Tr.T($"код {code} не помещается в {s.CodeLength} зн. — увеличьте число знаков кода (на весах и в кассе) или поменяйте «Код в ШК».",
                $"{code} коду {s.CodeLength} белгиге батпайт — коддун белгилерин көбөйтүңүз (таразада жана кассада) же «ШКдагы кодду» өзгөртүңүз.",
                $"code {code} does not fit {s.CodeLength} digits — raise the number of code digits (on the scale and in the till) or change the “Barcode code”.",
                $"{code} kodu {s.CodeLength} haneye sığmıyor — kod hane sayısını artırın (tartıda ve kasada) veya «Barkod kodu»nu değiştirin.",
                $"{code} kodi {s.CodeLength} raqamga sig‘maydi — kod raqamlarini oshiring (tarozida va kassada) yoki «ShKdagi kod»ni o‘zgartiring.")
            : Tr.T($"Для «{row?.Name}» (0,144 кг): {example.Value.Barcode} → касса: {example.Value.Reading}.",
                $"«{row?.Name}» үчүн (0,144 кг): {example.Value.Barcode} → касса: {example.Value.Reading}.",
                $"For “{row?.Name}” (0.144 kg): {example.Value.Barcode} → till: {example.Value.Reading}.",
                $"«{row?.Name}» için (0,144 kg): {example.Value.Barcode} → kasa: {example.Value.Reading}.",
                $"«{row?.Name}» uchun (0,144 kg): {example.Value.Barcode} → kassa: {example.Value.Reading}.");
        var off = s.BarcodeEnabled
            ? ""
            : " ⚠ " + Tr.T("Раскладка РС-200 в кассе выключена — Настройки → Весы → «Штрих-код этикеток».", "РС-200 жайгашуусу кассада өчүк — Жөндөөлөр → Таразалар → «Этикетка штрих-коду».", "The RS-200 layout is off in the till — Settings → Scales → “Label barcode”.", "RS-200 düzeni kasada kapalı — Ayarlar → Tartılar → «Etiket barkodu».", "RS-200 tartibi kassada o‘chiq — Sozlamalar → Tarozilar → «Yorliq shtrix-kodi».");
        var amount = s.ByAmount
            ? " ⚠ " + Tr.T("Формат со стоимостью: цены должны быть загружены в весы (иначе в этикетке 0,00).", "Баасы бар формат: баалар таразага жүктөлгөн болушу керек (болбосо этикеткада 0,00).", "Cost format: prices must be loaded into the scale (otherwise the label shows 0.00).", "Tutarlı biçim: fiyatlar tartıya yüklenmiş olmalı (aksi halde etikette 0,00).", "Narxli format: narxlar taroziga yuklangan bo‘lishi kerak (aks holda yorliqda 0,00).")
            : "";
        BarcodeExampleText.Text = head + tail + off + amount;
    }

    /// <summary>«Штрих-код этикетки…» у РС-200: карточка раскладки (префикс, число знаков, формат, КС) в окне.</summary>
    private async Task ShowShtrikhPcBarcodeSettingsAsync()
    {
        var card = new ShtrikhPcBarcodeCard();
        var window = new Window
        {
            Title = Tr.T("Штрих РС-200: раскладка этикетки", "Штрих РС-200: этикетка жайгашуусу", "Shtrih RS-200: label layout", "Shtrih RS-200: etiket düzeni", "Shtrix RS-200: yorliq tartibi"),
        };
        SectionCards.AsModal(window, 760);
        var done = SectionCards.Primary(Tr.T("Готово", "Даяр", "Done", "Tamam", "Tayyor"), isDefault: true);
        done.IsCancel = true;
        done.Click += (_, _) => window.Close();
        card.IsVisible = true;
        // 2026-11-07 (живая проверка 1.17.81, Б-F1): окно параметров самих весов (Config.txt) открывается и отсюда — раньше его нельзя было открыть из интерфейса вовсе.
        var deviceSettings = SectionCards.Secondary(Tr.T("Настройки весов…", "Тараза жөндөөлөрү…", "Scale settings…", "Tartı ayarları…", "Tarozi sozlamalari…"));
        deviceSettings.Click += async (_, _) => await ScaleUi.OpenBrandSettingsAsync(window, ScaleUi.BrandShtrikhPc).ConfigureAwait(true);
        window.Content = SectionCards.Shell(window.Title ?? "", null, card, SectionCards.Buttons(deviceSettings, done));
        await window.ShowDialog(this).ConfigureAwait(true);
    }
}
