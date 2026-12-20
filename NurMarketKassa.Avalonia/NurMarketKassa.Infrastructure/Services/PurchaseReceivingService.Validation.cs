using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19: часть приёмки вынесена из PurchaseReceivingService.cs без изменений логики (оптимизация, аудит 19.12).
public sealed partial class PurchaseReceivingService
{
    /// <summary>Проверка перед проведением: названия у новых товаров, количество и обе цены.
    /// Пустой список — можно проводить.
    /// 2026-11-06: <paramref name="requireSalePrice"/> = false — экран сам спросит цены окном «У N позиций нет цены продажи» (ReceivingPricing.MissingSalePrice) и разрешит
    /// «Оставить без цены»; тогда отсутствие цены продажи не ошибка (цена товара не трогается). По умолчанию true — как раньше (массовые загрузки, сканирование).</summary>
    public static List<string> Validate(IReadOnlyList<ReceivingLineVm> lines, bool requireSalePrice = true)
    {
        var problems = new List<string>();
        var newBarcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            // Строка «+ Новый товар» может быть без штрихкода — тогда в сообщении нечем её назвать.
            var label = string.IsNullOrWhiteSpace(line.Barcode)
                ? Tr.T("новый товар", "жаңы товар", "new product", "yeni ürün", "yangi mahsulot")
                : line.Barcode;
            var name = string.IsNullOrWhiteSpace(line.ProductName) ? label : line.ProductName;
            if (string.IsNullOrWhiteSpace(line.ProductName) && !line.IsNew)
                // 2026-11-09: название товара склада можно править, но пустым оно быть не может (в окнах прежнее возвращается само — это страховка).
                problems.Add(Tr.T($"{label}: название товара не может быть пустым",
                    $"{label}: товардын аты бош болбошу керек", $"{label}: the product name cannot be empty",
                    $"{label}: ürün adı boş olamaz", $"{label}: mahsulot nomi bo'sh bo'lmasligi kerak"));
            else if (string.IsNullOrWhiteSpace(line.ProductName))
                problems.Add(Tr.T($"{label}: впишите название нового товара",
                    $"{label}: жаңы товардын атын жазыңыз", $"{label}: enter a name for the new product",
                    $"{label}: yeni ürünün adını girin", $"{label}: yangi mahsulot nomini kiriting"));

            // Штрихкод, вписанный руками у нового товара, не должен совпасть с уже существующим —
            // иначе на складе появятся два товара с одним кодом (2026-09-26).
            if (line.IsNew && !string.IsNullOrWhiteSpace(line.Barcode))
            {
                if (!newBarcodes.Add(line.Barcode))
                    problems.Add(Tr.T($"{name}: штрихкод {line.Barcode} встречается в приёмке дважды",
                        $"{name}: {line.Barcode} штрихкоду кабыл алууда эки жолу кездешет", $"{name}: barcode {line.Barcode} appears twice in this receiving",
                        $"{name}: barkod {line.Barcode} mal kabulde iki kez geçiyor", $"{name}: {line.Barcode} shtrix-kodi qabul qilishda ikki marta uchraydi"));
                // 2026-10-19, ревью: товар строки уже создан прошлой попыткой (ProductId задан, ответ на приход потерялся) — после
                // обновления каталога его штрихкод находит ЭТОТ же товар: это не чужой товар, а приход к нему (повтор не блокируем).
                else if (line.Source is ReceivingSource.Unknown or ReceivingSource.Internet // 2026-11-09: «Из интернета» — тоже новый товар без своей карточки
                         && CatalogCacheService.Products.FirstOrDefault(p =>
                             string.Equals(p.Barcode, line.Barcode, StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(p.Id, line.ProductId, StringComparison.OrdinalIgnoreCase)) is { } owner
                         && string.IsNullOrWhiteSpace(line.ProductId))
                    problems.Add(Tr.T($"{name}: штрихкод {line.Barcode} уже есть у товара «{owner.Title}» — отсканируйте его, чтобы принять",
                        $"{name}: {line.Barcode} штрихкоду «{owner.Title}» товарында мурунтан бар — кабыл алуу үчүн аны сканерлеңиз",
                        $"{name}: barcode {line.Barcode} already belongs to “{owner.Title}” — scan that product to receive it",
                        $"{name}: barkod {line.Barcode} zaten «{owner.Title}» ürününde var — kabul etmek için o ürünü okutun",
                        $"{name}: {line.Barcode} shtrix-kodi «{owner.Title}» mahsulotida allaqachon bor — qabul qilish uchun uni skanerlang"));
            }
            // 2026-10-06 (О-70): количество строки с размерами — сумма по размерам; поправили руками — пусть откроют «Размеры».
            if (line.VariantQuantities is { Count: > 0 } && Math.Abs(line.Quantity - line.VariantTotal) > 0.0005)
                problems.Add(Tr.T($"{name}: принято {line.Quantity:0.###}, а по размерам {line.VariantTotal:0.###} — поправьте в колонке «Размеры»",
                    $"{name}: {line.Quantity:0.###} кабыл алынды, ал эми өлчөмдөр боюнча {line.VariantTotal:0.###} — «Өлчөмдөр» тилкесинде оңдоңуз",
                    $"{name}: received {line.Quantity:0.###}, but {line.VariantTotal:0.###} by size — fix it in the “Sizes” column",
                    $"{name}: {line.Quantity:0.###} kabul edildi, bedenlere göre {line.VariantTotal:0.###} — «Bedenler» sütununda düzeltin",
                    $"{name}: {line.Quantity:0.###} qabul qilindi, o'lchamlar bo'yicha {line.VariantTotal:0.###} — «O'lchamlar» ustunida tuzating"));
            // 2026-10-31 («Не округляй»): больше 3 знаков после запятой не округляем молча — строку не проводим, пока не исправят.
            if (ReceivingLineVm.QuantityTooPrecise(line.Quantity))
                problems.Add($"{name}: {ReceivingLineVm.QuantityPrecisionText}");
            // 2026-11-07 («Принять упаковками»): режим включён, а сколько штук в упаковке — не указано: штуки и цену за штуку считать нечем, строку не проводим.
            if (line.PackNeedsSize)
                problems.Add($"{name}: {line.PackNote}");
            // 2026-11-26 («Выход мяса»): блок включён, а вес или выход не заданы / неверны — вес в продажу посчитать нельзя, строку не проводим
            if (line.CarcassOn && line.CarcassProblem != CarcassYieldProblem.None)
                problems.Add($"{name}: {CarcassYieldTexts.ProblemText(line.CarcassProblem)}");
            // 2026-11-07 («поштучная продажа» в приёмке): упаковку заводят только у НОВОГО товара, штук в упаковке — целое от 2 (как в карточке товара), цена продажи упаковки обязательна
            // (цена штуки = она ÷ штук). Строка, ставшая не-новой (товар нашёлся по штрихкоду), не проводится: у товара с остатком смена единицы остатка искажает склад.
            if (line.PackSale)
            {
                if (!line.CanPackSale)
                    problems.Add($"{name}: {ReceivingLineVm.PackSaleBlockedText}");
                else if (!line.PackNeedsSize && (line.PiecesPerPack < 2 || Math.Abs(line.PiecesPerPack - Math.Round(line.PiecesPerPack)) > 1e-9))
                    problems.Add(Tr.T($"{name}: «Штук в упаковке» — целое число от 2", $"{name}: «Таңгактагы штук саны» — 2ден баштап бүтүн сан",
                        $"{name}: “Pieces in a pack” must be a whole number, 2 or more", $"{name}: «Paketteki adet» 2 veya daha büyük bir tam sayı olmalı", $"{name}: «Qadoqdagi dona soni» 2 dan boshlab butun son bo'lishi kerak"));
                // 2026-11-10 (упаковка у товара склада): остаток пересчитывается из штук в упаковки — только если делится на ЦЕЛЫЕ упаковки (дробный остаток штучного товара
                // сервер не принимает, а округление исказило бы склад), и только при связи с сервером (карточку товара правит PATCH перед приходом).
                if (line.CanPackSale && line.PackSaleConvertsExisting)
                {
                    // 2026-11-11 (convert-to-packages): остаток, который не делится на целые упаковки, здесь больше не блокирует — перед подтверждением окно читает СВЕЖИЙ остаток
                    // и предлагает «Округлить» (allow_rounding) только по явному согласию (ReceivingPackConvertFlow); без согласия сервер ответит not_divisible, строка не проведётся.
                    if (OfflineModeHelper.UseLocalOperations)
                        problems.Add(Tr.T($"{name}: упаковку в карточку товара можно записать только при связи с сервером", $"{name}: таңгакты товардын картасына сервер менен байланышта гана жазууга болот",
                            $"{name}: the pack can be written to the product card only while connected to the server", $"{name}: koli ürün kartına yalnızca sunucuya bağlıyken yazılabilir", $"{name}: qadoqni mahsulot kartasiga faqat server bilan aloqada yozish mumkin"));
                }
                if (line.SalePrice <= 0)
                    problems.Add(Tr.T($"{name}: укажите цену продажи упаковки (цена штуки = она ÷ штук в упаковке)", $"{name}: таңгактын сатуу баасын жазыңыз (даананын баасы = ал ÷ таңгактагы даана)",
                        $"{name}: enter the sale price of the pack (the piece price = it ÷ pieces in a pack)", $"{name}: koli satış fiyatını girin (adet fiyatı = o ÷ koli başına adet)", $"{name}: qadoq sotuv narxini kiriting (dona narxi = u ÷ qadoqdagi dona)"));
            }
            if (line.Quantity <= 0)
                problems.Add(Tr.T($"{name}: не указано количество", $"{name}: саны көрсөтүлгөн эмес",
                    $"{name}: quantity missing", $"{name}: miktar belirtilmedi", $"{name}: miqdor ko'rsatilmagan"));
            // 2026-10-31 («Не округляй»): сервер хранит цену закупки товара с 2 знаками (PATCH с большим числом отклоняет, проверено на NBS 29.10) —
            // 12,345 из файла/накладной молча в 12,35 не превращаем: строка не проводится, пока цену не поправят явно.
            if (line.PurchasePrice > 0 && line.PurchasePrice < 1e9 && Math.Round((decimal)line.PurchasePrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero) != (decimal)line.PurchasePrice)
                problems.Add(Tr.T($"{name}: цена закупки {line.PurchasePrice:0.#########} — не больше {ReceivingPricing.PurchaseDecimals} знаков после запятой (сервер хранит {ReceivingPricing.PurchaseDecimals})",
                    $"{name}: сатып алуу баасы {line.PurchasePrice:0.#########} — үтүрдөн кийин {ReceivingPricing.PurchaseDecimals} цифрадан ашык эмес (сервер {ReceivingPricing.PurchaseDecimals} сактайт)",
                    $"{name}: purchase price {line.PurchasePrice:0.#########} — at most {ReceivingPricing.PurchaseDecimals} decimal places (the server stores {ReceivingPricing.PurchaseDecimals})",
                    $"{name}: alış fiyatı {line.PurchasePrice:0.#########} — virgülden sonra en fazla {ReceivingPricing.PurchaseDecimals} basamak (sunucu {ReceivingPricing.PurchaseDecimals} saklar)",
                    $"{name}: xarid narxi {line.PurchasePrice:0.#########} — verguldan keyin ko'pi bilan {ReceivingPricing.PurchaseDecimals} raqam (server {ReceivingPricing.PurchaseDecimals} saqlaydi)"));
            // 2026-11-11 (ответ Умара): цена продажи больше 9 999 999,999 или закупка больше 9 999 999 999,9999 — сервер такую не примет: не проводим, пока не исправят.
            // «Подозрительно большая» (больше 1 000 000) — только красная пометка в строке, проводить можно.
            if (ServerPriceLimits.SaleExceeds(line.SalePrice))
                problems.Add($"{name}: {ServerPriceLimits.SaleTooBigText}");
            if (ServerPriceLimits.PurchaseExceeds(line.PurchasePrice))
                problems.Add($"{name}: {ServerPriceLimits.PurchaseTooBigText}");
            if (line.PurchasePrice <= 0 && !line.IsBonus) // 2026-12-03: бонус поставщика приходит с закупкой 0
                problems.Add(Tr.T($"{name}: не указана цена закупки", $"{name}: сатып алуу баасы көрсөтүлгөн эмес",
                    $"{name}: purchase price missing", $"{name}: alış fiyatı belirtilmedi", $"{name}: xarid narxi ko'rsatilmagan"));
            if (requireSalePrice && line.SalePrice <= 0)
                problems.Add(Tr.T($"{name}: не указана цена продажи", $"{name}: сатуу баасы көрсөтүлгөн эмес",
                    $"{name}: sale price missing", $"{name}: satış fiyatı belirtilmedi", $"{name}: sotuv narxi ko'rsatilmagan"));
        }

        return problems;
    }

    /// <summary>2026-11-07: цена ШТУКИ упаковки с поштучной продажей = цена продажи упаковки ÷ штук в упаковке, до копеек (как кнопка «Авто» в карточке товара).</summary>
    public static double PackPieceSalePrice(ReceivingLineVm line) =>
        line.PackSaleSize >= 2 ? (double)Math.Round((decimal)line.SalePrice / (decimal)line.PackSaleSize, 2, MidpointRounding.AwayFromZero) : 0;

    /// <summary>2026-11-11 (Умар включил convert-to-packages на боевом): товар склада → упаковки ОДНОЙ атомарной операцией сервера (под блокировкой товара, без окна гонки с продажами):
    /// expected_quantity — остаток из подтверждения, ключ повтора — из строки (тот же при повторе очередью). Цену упаковки сервер считает сам (цена × штук) — сверяем после.
    /// Отказ по существу — понятная причина, строка не проводится (приход упаковок к остатку в штуках не прибавится). already_has_packages — свежая карточка: упаковка того же размера
    /// (прошлая попытка дошла) — проводим, другого — нет. 404/405 — сервер не умеет: прежний путь (чтение + PATCH) и предупреждение. Сеть/5xx — исключение (очередь повторит тем же ключом).</summary>
    private static async Task<bool> ConvertToPacksAsync(ReceivingLineVm line, Action<string> addError, CancellationToken ct)
    {
        var outcome = await ReceivingPackConvert.ConvertAsync(Api, line, ct).ConfigureAwait(false);
        var per = line.PiecesPerPack;
        switch (outcome.Kind)
        {
            case ReceivingPackConvert.Kind.Ok:
            {
                var expectedPrice = line.OriginalSalePrice > 0 ? Math.Round(line.OriginalSalePrice * per, 2, MidpointRounding.AwayFromZero) : 0;
                PosLogger.Log($"Приёмка: товар {line.ProductId} переведён в упаковки по {per:0.###} шт сервером (convert-to-packages), остаток {line.PackConvertStockSeen:0.###} → {(outcome.NewQuantity is { } q ? q.ToString("0.###", CultureInfo.InvariantCulture) : "?")}" +
                              (line.PackConvertAllowRounding ? " (с округлением по согласию кассира)" : "") + ".", "STOCK");
                if (outcome.NewPrice is { } serverPrice && expectedPrice > 0 && Math.Abs(serverPrice - expectedPrice) > 0.005)
                    PosLogger.Log($"Приёмка: цена упаковки товара {line.ProductId} после перевода {serverPrice:0.00}, ожидали {expectedPrice:0.00} (цена штуки × {per:0.###}) — дальше приход запишет цену строки.", "WARNING");
                if (!line.PackConvertAllowRounding && outcome.NewQuantity is { } nq && line.ConvertedStock is { } want && Math.Abs(nq - want) > 0.0005)
                    PosLogger.Log($"Приёмка: остаток товара {line.ProductId} после перевода {nq:0.###} упак., ожидали {want:0.###}.", "WARNING");
                RefreshProductLater(line.ProductId);
                return true;
            }
            case ReceivingPackConvert.Kind.NotSupported:
                PosLogger.Log($"Приёмка: сервер не знает convert-to-packages (код {outcome.Status}) — товар {line.ProductId} переводим прежним способом (чтение остатка + PATCH).", "WARNING");
                if (!await ConvertExistingToPackSaleAsync(line, addError, ct).ConfigureAwait(false))
                    return false;
                addError(ReceivingPackConvert.FallbackWarning(line));
                return true;
            case ReceivingPackConvert.Kind.AlreadyHasPackages:
                // Повтор после обрыва (сервер без повтора ответа) или упаковку завели в другом месте: та же упаковка — переводить нечего, приход упаковок можно.
                if (await ReceivingPackConvert.ReadFreshAsync(Api, line.ProductId!, ct).ConfigureAwait(false) is { PackSize: > 0 } fresh && Math.Abs(fresh.PackSize - per) < 1e-9)
                {
                    PosLogger.Log($"Приёмка: у товара {line.ProductId} упаковка по {per:0.###} шт уже есть (прошлая попытка дошла) — второй раз не переводим.", "STOCK");
                    return true;
                }
                addError(ReceivingPackConvert.Describe(outcome, line));
                RefreshProductLater(line.ProductId);
                return false;
            default:
                PosLogger.Log($"Приёмка: сервер отказал в переводе товара {line.ProductId} в упаковки: {outcome.Kind} ({outcome.Status}) {outcome.ServerMessage}", "WARNING");
                addError(ReceivingPackConvert.Describe(outcome, line));
                if (outcome.Kind is ReceivingPackConvert.Kind.StockChanged or ReceivingPackConvert.Kind.NegativeStock) // 2026-11-11: и остаток в минусе
                    RefreshProductLater(line.ProductId); // перечитать карточку: следующее подтверждение покажет новый остаток
                return false;
        }
    }

    /// <summary>2026-11-11: точечно перечитать товар в каталоге кассы (в фоне, только в программе — на стендах хоста нет и базу не трогаем).</summary>
    private static void RefreshProductLater(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId) || CatalogCacheService.SharedRefreshProducts is null)
            return;
        Task.Run(async () =>
        {
            try { await CatalogCacheService.RefreshProductsAsync(new[] { productId }).ConfigureAwait(false); }
            catch (Exception ex) { PosLogger.Log($"Приёмка: товар {productId} не перечитан после перевода в упаковки: {ex.Message}", "WARNING"); }
        }).FireAndForget("приход: фоновая задача"); // 2026-12-17: ошибка фона — в журнал
    }

    /// <summary>2026-11-10: товар склада → «упаковка с поштучной продажей» перед приходом. Свежая карточка с сервера: упаковка того же размера уже есть (прошлая попытка дошла) — ничего
    /// не меняем; иначе остаток (штуки или упаковки прежнего размера) пересчитывается в упаковки по <see cref="ReceivingLineVm.PiecesPerPack"/> — только если делится на ЦЕЛЫЕ
    /// упаковки — и одним PATCH уходят packages_input (как окно товара), остаток и цены упаковки. false — строку не проводить (причина уже в <paramref name="addError"/>).</summary>
    private static async Task<bool> ConvertExistingToPackSaleAsync(ReceivingLineVm line, Action<string> addError, CancellationToken ct)
    {
        var per = line.PiecesPerPack;
        if (await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } card)
        {
            addError(Tr.T($"{line.ProductName}: сервер не вернул карточку товара — упаковку не записали, строка не проведена. Попробуйте ещё раз.",
                $"{line.ProductName}: сервер товардын картасын кайтарган жок — таңгак жазылган жок, сап өткөрүлгөн жок. Кайра аракет кылыңыз.",
                $"{line.ProductName}: the server did not return the product card — the pack was not written, the line was not posted. Try again.",
                $"{line.ProductName}: sunucu ürün kartını döndürmedi — koli yazılmadı, satır işlenmedi. Tekrar deneyin.",
                $"{line.ProductName}: server mahsulot kartasini qaytarmadi — qadoq yozilmadi, qator o'tkazilmadi. Qayta urinib ko'ring."));
            return false;
        }
        var stock = Num(card, "quantity");
        double cardPer = 0;
        if (card.TryGetProperty("packages", out var pkgs) && pkgs.ValueKind == JsonValueKind.Array)
            foreach (var pkg in pkgs.EnumerateArray())
                if (pkg.ValueKind == JsonValueKind.Object && Num(pkg, "quantity_in_package") is > 0 and var q && Num(pkg, "piece_unit_price") > 0)
                {
                    cardPer = q; // касса, как и чтение каталога (ProductCatalogMapper), берёт первую упаковку
                    break;
                }
        if (cardPer > 0 && Math.Abs(cardPer - per) < 1e-9)
        {
            PosLogger.Log($"Приёмка: у товара {line.ProductId} упаковка по {per:0.###} шт уже есть (прошлая попытка дошла) — карточку не меняем.", "STOCK");
            return true;
        }
        if (!ReceivingPacks.TryConvertStock(stock, cardPer, per, out var newStock))
        {
            var pieces = stock * (cardPer > 0 ? cardPer : 1);
            addError(Tr.T($"{line.ProductName}: остаток на сервере сейчас {pieces:0.###} шт — не делится на упаковки по {per:0.###} шт. Упаковку не записали, строка не проведена: поправьте остаток (ревизия) или «шт в упак.».",
                $"{line.ProductName}: сервердеги калдык азыр {pieces:0.###} даана — {per:0.###} даанадан таңгакка бөлүнбөйт. Таңгак жазылган жок, сап өткөрүлгөн жок: калдыкты (ревизия) же «даана/таңгакты» оңдоңуз.",
                $"{line.ProductName}: the stock on the server is now {pieces:0.###} pcs — it does not divide into packs of {per:0.###}. The pack was not written, the line was not posted: fix the stock (stocktake) or “pcs/pack”.",
                $"{line.ProductName}: sunucudaki stok şu an {pieces:0.###} adet — {per:0.###} adetlik kolilere bölünmüyor. Koli yazılmadı, satır işlenmedi: stoğu (sayım) veya «adet/koli»yi düzeltin.",
                $"{line.ProductName}: serverdagi qoldiq hozir {pieces:0.###} dona — {per:0.###} donalik qadoqlarga bo'linmaydi. Qadoq yozilmadi, qator o'tkazilmadi: qoldiqni (inventarizatsiya) yoki «dona/qadoq»ni tuzating."));
            return false;
        }
        var fields = new Dictionary<string, object?>
        {
            ["packages_input"] = CatalogApiService.PackagesInput(line.PackName, per, line.Unit, PackPieceSalePrice(line)),
            ["purchase_price"] = Math.Round(line.PurchasePrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero), // за упаковку
        };
        if (line.SalePrice > 0)
        {
            fields["price"] = line.SalePrice; // за упаковку
            if (ReceivingPricing.MarkupPercent(line.PurchasePrice, line.SalePrice) is { } markup)
                fields["markup_percent"] = markup;
        }
        if (Math.Abs(newStock - stock) > 0.0005)
            fields["quantity"] = newStock;
        if (Math.Abs(stock - line.StockBefore) > 0.0005)
            PosLogger.Log($"Приёмка: остаток товара {line.ProductId} изменился с начала приёмки ({line.StockBefore:0.###} → {stock:0.###}) — пересчитан свежий.", "STOCK");
        line.ApplyAllows(fields); // 2026-12-05
        await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
        PosLogger.Log($"Приёмка: товар {line.ProductId} переведён на упаковку по {per:0.###} шт (было {(cardPer > 0 ? $"упаковка по {cardPer:0.###}" : "штуки")}), остаток {stock:0.###} → {newStock:0.###}.", "STOCK");
        return true;
    }

    /// <summary>2026-11-06 (жалоба «Орук маркет», приход №48): уходит ли цена продажи строки в товар при приходе БЕЗ поставщика (прямой PATCH товара). Только если цена есть (> 0) и она
    /// новая (новый товар), изменена в этом приходе, либо закупка изменилась / есть доп. расходы / товар из общей базы (цена пишется вместе с закупкой, чтобы сервер не пересчитал её
    /// от наценки сам). «Оставить без цены» (0) и нетронутая цена существующего товара в PATCH не попадают.</summary>
    public static bool ShouldWriteSalePrice(ReceivingLineVm line) =>
        line.SalePrice > 0 && (line.IsNew || line.Source == ReceivingSource.GlobalBase || line.LandedExtraPerUnit > 0
                               || Math.Abs(line.SalePrice - line.OriginalSalePrice) > 0.004
                               || (!line.IsBonus && Math.Abs(line.PurchasePrice - line.OriginalPurchasePrice) > 0.00005)); // 2026-12-03: у бонуса закупка карточки не меняется

    /// <summary>2026-10-31: дробное количество у НОВОГО штучного товара («2,5 шт») — ошибка строки, как в карточке товара и массовом добавлении
    /// (UnitCatalog.QuantityProblem). В Validate не входит: массовое сканирование и загрузка из файла проверяют это сами. «кг» (весовой), «л», «м» — можно.</summary>
    public static List<string> FractionalProblems(IReadOnlyList<ReceivingLineVm> lines)
    {
        var problems = new List<string>();
        foreach (var line in lines)
        {
            if (!line.IsNew || line.Quantity <= 0 || UnitCatalog.QuantityProblem(line.Quantity, line.Unit, line.IsWeight) is not { } problem)
                continue;
            var name = string.IsNullOrWhiteSpace(line.ProductName) ? (string.IsNullOrWhiteSpace(line.Barcode) ? "—" : line.Barcode) : line.ProductName;
            problems.Add($"{name}: {problem}");
        }
        return problems;
    }

    /// <summary>2026-11-07 (живой тест, Б-П1): цена продажи и наценка, введённые владельцем, уходят В СТРОКУ прихода (sale_price, markup_percent — поля из ТЗ Умару п. 13, в ответах GET они уже есть).
    /// Раньше строка шла только с закупкой, и сервер записывал в накладную цену и наценку ПО СТАРОЙ КАРТОЧКЕ (закупка 40 × 1,2 = 48 / 20 %, хотя введено 60 / 50 %), а введённая цена уходила
    /// в товар отдельным PATCH уже после прихода. Сервер, не знающий этих полей, их пропускает (как document_number) — тогда накладную дополняет журнал кассы (ReceiptMarkupLog, см. ReceiptPriceView).
    /// Цена не задана («Оставить без цены», 0) — полей нет, цена товара не трогается. Наценка — от закупки по накладной, как в журнале (ReceiptMarkupLog.FromLine).</summary>
    /// <summary>2026-11-21 (ответ Умара 20.11): строка идёт с единицей продажи (sale_unit_id), а не в базовых единицах.</summary>
    internal static bool UsesSaleUnit(ReceivingLineVm l) => !string.IsNullOrWhiteSpace(l.SaleUnitId) && l.SaleUnitFactor > 0 && double.IsFinite(l.SaleUnitFactor);

    /// <summary>2026-11-21: количество и закупка для тела прихода. Есть единица продажи — упаковки и цена ЗА УПАКОВКУ (Quantity ÷ коэффициент, PurchasePrice × коэффициент; сумма строки та же), сервер сам умножит.
    /// Нет — базовые единицы и цена за единицу, как раньше. Смешивать нельзя: упаковки без sale_unit_id сервер принял бы за штуки.</summary>
    internal static (double Qty, double Price) ServerQtyPrice(ReceivingLineVm l) =>
        UsesSaleUnit(l) ? (l.Quantity / l.SaleUnitFactor, l.PurchasePrice * l.SaleUnitFactor) : (l.Quantity, l.PurchasePrice);

    /// <summary>2026-11-21 (ответ Умара 21.11, п. 6; миграция 0200): название варианта/вкуса строки прихода для items[].variant_name (до 128 знаков) из разбивки объединённого товара накладной
    /// («Асу: Клубничный 10, Лимонный 5» → «Клубничный ×10, Лимонный ×5», как сервер подписывает слитые варианты); у обычной строки — null (поле не отправляется). name_snapshot остаётся названием товара.</summary>
    internal static string? VariantNameOf(ReceivingLineVm l)
    {
        var note = (l.VariantNote ?? "").Trim();
        if (note.Length == 0)
            return null;
        var prefix = (l.ProductName ?? "").Trim() + ": ";
        var body = prefix.Length > 2 && note.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? note[prefix.Length..]
            : note.IndexOf(": ", StringComparison.Ordinal) is var colon and >= 0 ? note[(colon + 2)..] : note;
        var parts = body.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0)
            .Select(p => System.Text.RegularExpressions.Regex.Match(p, @"^(.*\S)\s+(\d+(?:[.,]\d+)?)$") is { Success: true } m ? $"{m.Groups[1].Value} ×{m.Groups[2].Value}" : p).ToList();
        var text = string.Join(", ", parts);
        if (text.Length > 128)
        {
            var cut = text.LastIndexOf(", ", 126, StringComparison.Ordinal);
            text = cut > 0 ? text[..cut] : text[..128].TrimEnd();
        }
        return text.Length > 0 ? text : null;
    }

    private static Dictionary<string, object?> WithVariantName(Dictionary<string, object?> item, ReceivingLineVm l)
    {
        if (VariantNameOf(l) is { } variant)
            item["variant_name"] = variant;
        return item;
    }

    private static Dictionary<string, object?> WithSaleUnit(Dictionary<string, object?> item, ReceivingLineVm l)
    {
        if (UsesSaleUnit(l))
            item["sale_unit_id"] = l.SaleUnitId!.Trim();
        return item;
    }

    private static Dictionary<string, object?> WithEnteredSalePrice(Dictionary<string, object?> item, ReceivingLineVm l)
    {
        if (l.SalePrice > 0)
        {
            item["sale_price"] = l.SalePrice;
            if (ReceivingPricing.MarkupPercent(l.PurchasePrice, l.SalePrice) is { } markup)
                item["markup_percent"] = markup;
        }
        ServerStock.ApplyReceiptBatchFields(item, l.ExpiresAt, l.ProducedAt, l.ShelfLifeDays, l.LotNo); // 2026-11-19 (склад К-5): срок и № партии — только при признаке сервера
        return item;
    }
}
