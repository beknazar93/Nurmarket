using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.PhoneLink;

/// <summary>2026-12-13 (мобилка без интернета): телефон, у которого пропал интернет, но есть связь с этим компьютером по сети магазина, добавляет НОВЫЕ товары через него. Две операции протокола PhoneLink v1
/// (подпись, время, повтор и права проверяет <see cref="PhoneLinkServer"/>; обработчик получает проверенный запрос; работает и в кассе, и в программе владельца):
/// • <c>product_put</c> — «создай товар». Тело: <c>op_id</c> (номер операции телефона, 16–64 символа [A-Za-z0-9_-]; по нему повтор не создаёт второй товар), <c>name</c>, <c>price</c> (&gt; 0), необязательные
///   <c>barcode</c>, <c>alt_barcodes</c> [{barcode,name,quantity}] (до 20), <c>purchase_price</c>, <c>wholesale_price</c>, <c>unit</c> (по умолчанию «шт»), <c>is_weight</c>, <c>plu</c>, <c>category</c>, <c>brand</c>,
///   <c>description</c>, <c>quantity</c> (с 13.12.2026 только 0: остаток через ПК не задаётся — отказ bad_request, остаток оформляется приходом), <c>kind</c> (product | service). Товар сразу записывается в каталог этого компьютера (временный id) и ставится в очередь «Новые товары в фоне»
///   (<see cref="PendingProductQueue"/>, файл pending-products.json): программа сама отправляет его на сервер NurCRM, когда есть связь, тем же путём и с тем же ключом повтора, что товар, заведённый здесь без интернета.
///   Ответ: ok, code <c>queued</c> (принят) или <c>duplicate</c> (этот op_id уже принимали), extra: op_id, state (queued | sent | failed), product_id (когда sent), error (когда failed).
///   Отказы: <c>bad_request</c> (проверка полей, msg — что не так), <c>exists</c> (штрихкод уже есть на этом компьютере, msg — название), <c>queue_full</c>.
/// • <c>product_status</c> — «что с моей операцией». Тело: <c>op_id</c>. Ответ: ok, code <c>ok</c>, extra: op_id, state (queued | sent | failed), product_id, error; либо <c>not_found</c> со state=unknown
///   (такой не принимали или её убрали из «Неотправленного»).
/// Правку существующего товара операция не умеет: только создание.</summary>
public sealed class PhoneProductHandler
{
    public const string OpPut = "product_put";
    public const string OpStatus = "product_status";

    /// <summary>Не больше стольких ждущих отправки товаров с телефонов: дальше <c>queue_full</c> (защита диска и очереди от зацикленного телефона).</summary>
    public const int MaxActive = 500;
    public const int MaxNameLength = 200;
    public const int MaxAltBarcodes = 20;
    public const int MaxBarcodeLength = 64;

    private readonly PendingProductQueue _queue;
    private readonly Func<ProductEditRequest, string> _saveLocal;
    private readonly Func<string, string?> _findExisting;
    private long _accepted;

    /// <param name="queue">Очередь товаров (по умолчанию общая).</param>
    /// <param name="saveLocal">Записать временный товар в каталог этого компьютера, вернуть его временный id (стенд подменяет — базу не трогаем).</param>
    /// <param name="findExisting">Название уже существующего товара с таким штрихкодом на этом компьютере (null — нет).</param>
    public PhoneProductHandler(PendingProductQueue? queue = null, Func<ProductEditRequest, string>? saveLocal = null, Func<string, string?>? findExisting = null)
    {
        _queue = queue ?? PendingProductQueue.Instance;
        _saveLocal = saveLocal ?? (r => LocalProductEditor.SaveLocally(r, null));
        _findExisting = findExisting ?? DefaultFindExisting;
    }

    /// <summary>Сколько товаров принято с телефонов с запуска (для настроек).</summary>
    public long AcceptedCount => Interlocked.Read(ref _accepted);

    private static string? DefaultFindExisting(string code)
    {
        try
        {
            return ProductCodeLookup.FindExact(code)?.Title;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PHONELINK: проверка штрихкода телефона не удалась ({ex.Message}).", "WARNING");
            return null;
        }
    }

    // ------------------------------------------------------------------ product_put

    public Task<PhoneLinkReply> HandlePutAsync(PhoneLinkCall call, CancellationToken ct)
    {
        try
        {
            return Task.FromResult(Put(call));
        }
        catch (InvalidOperationException ex)
        {
            // Файл очереди не записался: товар НЕ принят — телефон оставит его у себя и скажет об этом.
            PosLogger.Log($"PHONELINK: товар с телефона не принят: {ex.Message}", "WARNING");
            return Task.FromResult(PhoneLinkReply.Fail(PhoneLinkCodes.Busy, ex.Message));
        }
    }

    private PhoneLinkReply Put(PhoneLinkCall call)
    {
        if (!TryReadOpId(call.Body, out var opId))
            return Bad(Msg("Не указан номер операции.", "Операциянын номери көрсөтүлгөн эмес.", "The operation number is missing.", "İşlem numarası yok.", "Operatsiya raqami ko'rsatilmagan."));

        // Уже принимали: второй раз не создаём, говорим текущее состояние.
        if (_queue.FindPhoneJob(call.Phone, opId) is { } already)
            return Reply("duplicate", opId, already);

        if (!TryBuild(call.Body, out var request, out var problem))
            return Bad(problem!);

        // Штрихкод (основной и дополнительные) уже есть в каталоге этого компьютера — второй товар не заводим.
        foreach (var code in AllCodes(request!))
        {
            if (_findExisting(code) is { } existing)
                return PhoneLinkReply.Fail(PhoneLinkCodes.Exists, Msg($"Товар с таким штрихкодом уже есть: «{existing}».", $"Мындай штрихкоддогу товар бар: «{existing}».",
                    $"A product with this barcode already exists: “{existing}”.", $"Bu barkodlu ürün zaten var: «{existing}».", $"Bunday shtrixkodli tovar allaqachon bor: «{existing}»."));
        }

        if (_queue.PhoneActiveCount >= MaxActive)
            return PhoneLinkReply.Fail(PhoneLinkCodes.QueueFull, Msg("На компьютере слишком много неотправленных товаров с телефонов. Повторите позже.", "Компьютерде телефондордон келген жөнөтүлбөгөн товарлар өтө көп. Кийинчерээк кайталаңыз.",
                "There are too many unsent products from phones on the computer. Try again later.", "Bilgisayarda telefonlardan gelen çok fazla gönderilmemiş ürün var. Daha sonra tekrar deneyin.", "Kompyuterda telefonlardan kelgan yuborilmagan tovarlar juda ko'p. Keyinroq qayta urinib ko'ring."));

        var (job, created) = _queue.EnqueueFromPhone(request!, call.Phone, opId, PhoneName(call), _saveLocal);
        if (created)
        {
            Interlocked.Increment(ref _accepted);
            PosLogger.Log($"PHONELINK: с телефона «{PhoneName(call)}» принят товар «{request!.Name}» (операция {opId}) — в очереди отправки на сервер.", "WAREHOUSE");
        }
        return Reply(created ? "queued" : "duplicate", opId, job);
    }

    // ------------------------------------------------------------------ product_status

    public Task<PhoneLinkReply> HandleStatusAsync(PhoneLinkCall call, CancellationToken ct)
    {
        if (!TryReadOpId(call.Body, out var opId))
            return Task.FromResult(Bad(Msg("Не указан номер операции.", "Операциянын номери көрсөтүлгөн эмес.", "The operation number is missing.", "İşlem numarası yok.", "Operatsiya raqami ko'rsatilmagan.")));
        if (_queue.FindPhoneJob(call.Phone, opId) is { } job)
            return Task.FromResult(Reply("ok", opId, job));
        return Task.FromResult(PhoneLinkReply.Fail(PhoneLinkCodes.NotFound,
            Msg("Такой операции нет: её не принимали или убрали из «Неотправленного».", "Мындай операция жок: ал кабыл алынган эмес же «Жөнөтүлбөгөндөрдөн» алынып салынган.",
                "No such operation: it was not accepted or was removed from “Unsent”.", "Böyle bir işlem yok: kabul edilmedi veya «Gönderilmeyenler»den kaldırıldı.", "Bunday operatsiya yo'q: u qabul qilinmagan yoki «Yuborilmaganlar»dan olib tashlangan."),
            new JsonObject { ["op_id"] = opId, ["state"] = "unknown" }));
    }

    // ------------------------------------------------------------------ разбор и проверка тела

    private static string Msg(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Отказ по проверке полей. Признак invalid=1 отличает его от «операция не поддерживается» старой версии программы: телефон показывает msg, а не молча обходит ПК.</summary>
    private static PhoneLinkReply Bad(string msg) => PhoneLinkReply.Fail(PhoneLinkCodes.BadRequest, msg, new JsonObject { ["invalid"] = "1" });

    private static string PhoneName(PhoneLinkCall call) => string.IsNullOrWhiteSpace(call.PhoneName) ? "—" : call.PhoneName.Trim();

    private static bool TryReadOpId(JsonObject body, out string opId)
    {
        opId = Str(body, "op_id") ?? "";
        if (opId.Length < 16 || opId.Length > 64)
            return false;
        foreach (var c in opId)
        {
            var ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok)
                return false;
        }
        return true;
    }

    /// <summary>Описание состояния для ответа: queued (ждёт связи/очереди), sent (создан на сервере), failed (сервер отказал, текст в error).</summary>
    public static string StateOf(PendingProductJob job) => job.Status switch
    {
        PendingProductStatus.Sent => "sent",
        PendingProductStatus.Failed => "failed",
        _ => "queued",
    };

    private static PhoneLinkReply Reply(string code, string opId, PendingProductJob job)
    {
        var extra = new JsonObject { ["op_id"] = opId, ["state"] = StateOf(job) };
        if (job.Status == PendingProductStatus.Sent && !string.IsNullOrEmpty(job.RealId))
            extra["product_id"] = job.RealId;
        if (job.Status == PendingProductStatus.Failed)
            extra["error"] = Clip(job.LastError ?? "", 300);
        return PhoneLinkReply.Success(code, null, extra);
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private static string? Str(JsonObject body, string name) =>
        body[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null;

    private static double? Num(JsonObject body, string name)
    {
        if (body[name] is not JsonValue v)
            return null;
        if (v.TryGetValue<double>(out var d))
            return d;
        if (v.TryGetValue<string>(out var s))
            return double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        // Число, созданное в коде как int/long/decimal (не из разобранного текста), как double не читается — берём его запись в JSON.
        return double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fromJson) ? fromJson : null;
    }

    private static bool HasControl(string s) => s.Any(char.IsControl);

    private static IEnumerable<string> AllCodes(ProductEditRequest r)
    {
        if (!string.IsNullOrWhiteSpace(r.Barcode))
            yield return r.Barcode!;
        if (r.KnownAlternateBarcodeVariants is { } alts)
            foreach (var a in alts)
                yield return a.Barcode;
    }

    /// <summary>Собрать <see cref="ProductEditRequest"/> нового товара из тела и проверить поля. false — problem объясняет, что не так.</summary>
    internal static bool TryBuild(JsonObject body, out ProductEditRequest? request, out string? problem)
    {
        request = null;
        problem = null;
        var name = Str(body, "name") ?? "";
        if (name.Length == 0 || name.Length > MaxNameLength || HasControl(name))
        {
            problem = Msg("Название товара: от 1 до 200 символов.", "Товардын аталышы: 1ден 200 белгиге чейин.", "Product name: 1 to 200 characters.", "Ürün adı: 1 ile 200 karakter.", "Tovar nomi: 1 dan 200 belgigacha.");
            return false;
        }
        var kind = (Str(body, "kind") ?? "product").ToLowerInvariant();
        if (kind is not ("product" or "service"))
        {
            problem = Msg("Вид товара не поддерживается (только товар и услуга).", "Товардын түрү колдоого алынбайт (товар жана кызмат гана).", "This kind of item is not supported (product or service only).",
                "Bu ürün türü desteklenmiyor (yalnızca ürün ve hizmet).", "Tovar turi qo'llab-quvvatlanmaydi (faqat tovar va xizmat).");
            return false;
        }
        var price = Num(body, "price");
        if (price is null || double.IsNaN(price.Value) || double.IsInfinity(price.Value) || price.Value <= 0)
        {
            problem = Msg("Укажите цену продажи больше нуля.", "Сатуу баасын нөлдөн чоң кылып көрсөтүңүз.", "Enter a selling price above zero.", "Sıfırdan büyük bir satış fiyatı girin.", "Noldan katta sotuv narxini kiriting.");
            return false;
        }
        var purchase = Num(body, "purchase_price");
        var wholesale = Num(body, "wholesale_price");
        var quantity = Num(body, "quantity") ?? 0;
        if (purchase is < 0 || wholesale is < 0 || quantity < 0 || double.IsNaN(quantity) || quantity > 9_999_999
            || (purchase is { } pp && (double.IsNaN(pp) || double.IsInfinity(pp))) || (wholesale is { } ww && (double.IsNaN(ww) || double.IsInfinity(ww))))
        {
            problem = Msg("Цена закупки, оптовая цена и остаток — числа от нуля.", "Сатып алуу баасы, дүң баасы жана калдык — нөлдөн баштап сандар.", "Purchase price, wholesale price and stock must be numbers from zero.",
                "Alış fiyatı, toptan fiyat ve stok sıfırdan başlayan sayılar olmalı.", "Xarid narxi, ulgurji narx va qoldiq noldan boshlanadigan sonlar bo'lishi kerak.");
            return false;
        }
        // 2026-12-13 (аудит П-1): телефон не задаёт начальный остаток — это был бы остаток без прихода (деньги без документа) под входом ПК, а прав сотрудника телефон не передаёт.
        // Остаток появляется только приходом. У услуги остатка нет, её число молча обнуляется (как и раньше).
        if (kind == "product" && quantity > 0)
        {
            problem = Msg("Остаток через компьютер не задаётся: сохраните товар с остатком 0, а количество оформите приходом.",
                "Калдык компьютер аркылуу коюлбайт: товарды 0 калдык менен сактаңыз, ал эми санын кирешеде жазыңыз.",
                "Stock cannot be set through the computer: save the product with stock 0 and enter the quantity with a goods receipt.",
                "Stok bilgisayar üzerinden girilemez: ürünü 0 stokla kaydedin, miktarı mal kabulüyle girin.",
                "Qoldiq kompyuter orqali kiritilmaydi: tovarni 0 qoldiq bilan saqlang, miqdorni esa kirim orqali rasmiylashtiring.");
            return false;
        }
        // Предел цен сервера (продажа/опт 9 999 999,999, закупка 9 999 999 999,9999): выше сервер не примет — говорим сразу.
        if (ServerPriceLimits.ProductPriceProblem(price, wholesale, purchase) is { } limit)
        {
            problem = limit;
            return false;
        }

        var barcode = Str(body, "barcode");
        if (!string.IsNullOrEmpty(barcode) && (barcode.Length > MaxBarcodeLength || HasControl(barcode)))
        {
            problem = Msg("Штрихкод слишком длинный или с лишними символами.", "Штрихкод өтө узун же ашыкча белгилери бар.", "The barcode is too long or has stray characters.", "Barkod çok uzun veya fazla karakter içeriyor.", "Shtrixkod juda uzun yoki ortiqcha belgilar bor.");
            return false;
        }
        var unit = Str(body, "unit");
        if (string.IsNullOrEmpty(unit))
            unit = "шт";
        if (unit.Length > 16 || HasControl(unit))
        {
            problem = Msg("Единица измерения слишком длинная.", "Өлчөө бирдиги өтө узун.", "The unit is too long.", "Ölçü birimi çok uzun.", "O'lchov birligi juda uzun.");
            return false;
        }
        var isWeight = body["is_weight"] is JsonValue wv && wv.TryGetValue<bool>(out var w) && w;
        int? plu = null;
        if (Num(body, "plu") is { } pluNum && pluNum >= 1 && pluNum <= 99_999 && Math.Abs(pluNum - Math.Floor(pluNum)) < 1e-9)
            plu = (int)pluNum;

        var alts = new List<AlternateBarcodeVariant>();
        if (body["alt_barcodes"] is JsonArray arr)
        {
            if (arr.Count > MaxAltBarcodes)
            {
                problem = Msg($"Дополнительных штрихкодов не больше {MaxAltBarcodes}.", $"Кошумча штрихкоддор {MaxAltBarcodes}тен ашпашы керек.", $"No more than {MaxAltBarcodes} additional barcodes.",
                    $"En fazla {MaxAltBarcodes} ek barkod.", $"Qo'shimcha shtrixkodlar {MaxAltBarcodes} tadan oshmasligi kerak.");
                return false;
            }
            foreach (var node in arr)
            {
                if (node is not JsonObject o)
                    continue;
                var code = Str(o, "barcode") ?? "";
                if (code.Length == 0)
                    continue;
                if (code.Length > MaxBarcodeLength || HasControl(code) || code.Contains(',') || code.Contains(';'))
                {
                    problem = Msg("Дополнительный штрихкод слишком длинный или с лишними символами.", "Кошумча штрихкод өтө узун же ашыкча белгилери бар.", "An additional barcode is too long or has stray characters.",
                        "Ek barkod çok uzun veya fazla karakter içeriyor.", "Qo'shimcha shtrixkod juda uzun yoki ortiqcha belgilar bor.");
                    return false;
                }
                var altName = Str(o, "name");
                alts.Add(new AlternateBarcodeVariant { Barcode = code, Name = string.IsNullOrWhiteSpace(altName) ? null : Clip(altName, 255), Quantity = Math.Max(0, Num(o, "quantity") ?? 0) });
            }
        }

        double? markup = purchase is > 0 ? Math.Round((price.Value - purchase.Value) / purchase.Value * 100.0, 2) : 0;
        request = new ProductEditRequest
        {
            Name = name,
            Barcode = string.IsNullOrEmpty(barcode) ? null : barcode,
            AlternateBarcodes = alts.Count == 0 ? null : string.Join("\n", alts.Select(a => a.Barcode)),
            KnownAlternateBarcodeVariants = alts.Count == 0 ? null : alts,
            CategoryName = EmptyToNull(Clip(Str(body, "category") ?? "", 120)),
            BrandName = EmptyToNull(Clip(Str(body, "brand") ?? "", 120)),
            Description = EmptyToNull(Clip(Str(body, "description") ?? "", 2000)),
            Unit = unit,
            IsWeight = isWeight,
            Plu = isWeight ? plu : null,
            Quantity = kind == "service" ? 0 : quantity,
            PurchasePrice = purchase ?? 0,
            MarkupPercent = markup,
            Price = price,
            WholesalePrice = wholesale,
            Kind = kind,
            IsNew = true,
        };
        return true;
    }

    private static string? EmptyToNull(string s) => s.Length == 0 ? null : s;
}
