using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

// 2026-10-25, ТЗ «оприходование в фоне» (Q1): модель задачи очереди фоновых приходов. Хранится в JSON-файле
// (%APPDATA%\<NurMarketKassa|NurMarketOwner>\background-receipts\queue.json), схема SQLite не затронута.

/// <summary>Статусы задачи. Активные (queued, sending, retry_wait, finishing) держат очередь; done/partial/failed/needs_check — итог.</summary>
public static class ReceivingJobStatus
{
    public const string Queued = "queued";
    public const string Sending = "sending";
    public const string RetryWait = "retry_wait";
    public const string Finishing = "finishing";
    public const string Done = "done";
    public const string Partial = "partial";
    public const string Failed = "failed";
    public const string NeedsCheck = "needs_check";

    public static bool IsActive(string? s) => s is Queued or Sending or RetryWait or Finishing;
    public static bool IsFinal(string? s) => s is Done or Partial or Failed or NeedsCheck;
}

/// <summary>Исход строки: pending — ещё не отправлена; posted — принята сервером; rejected — отказ сервера по существу (4xx);
/// unknown — ответ не дошёл (повторим); check — нужна проверка кассиром (автоматически не повторяется).</summary>
public static class ReceivingLineOutcome
{
    public const string Pending = "pending";
    public const string Posted = "posted";
    public const string Rejected = "rejected";
    public const string Unknown = "unknown";
    public const string Check = "check";
}

/// <summary>Откуда пришла задача.</summary>
public static class ReceivingJobSource
{
    public const string Warehouse = "warehouse";
    public const string Invoice = "invoice";
    public const string Purchases = "purchases";
    /// <summary>2026-10-26 (ТЗ «Склад — массовое добавление», М1): часть большой пачки от BulkReceivingFeeder.</summary>
    public const string Bulk = "bulk";
}

public sealed class JobSupplier
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Inn { get; set; }
    public string? Phone { get; set; }

    public static JobSupplier? From(PurchaseReceivingService.Supplier? s) =>
        s is null ? null : new JobSupplier { Id = s.Id, Name = s.Name, Inn = s.Inn, Phone = s.Phone };

    public PurchaseReceivingService.Supplier ToSupplier() => new(Id, Name, Inn, Phone);
}

/// <summary>Снимок строки приёмки (копия значений ReceivingLineVm — окна передают в очередь копию, а не свои объекты).</summary>
public sealed class JobLine
{
    public string Key { get; set; } = Guid.NewGuid().ToString("N");
    public string? ProductId { get; set; }
    public string Barcode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string Unit { get; set; } = "шт";
    [JsonConverter(typeof(JsonStringEnumConverter))] public ReceivingSource Source { get; set; }
    public double StockBefore { get; set; }
    public double Quantity { get; set; }
    public double PurchasePrice { get; set; }
    /// <summary>2026-11-05 (функция 11): доля доп. расходов прихода на единицу — переживает перезапуск вместе с задачей.</summary>
    public double LandedExtraPerUnit { get; set; }

    /// <summary>2026-12-03: бонусная строка прихода (закупка 0, себестоимость товара не меняется).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsBonus { get; set; }
    public double SalePrice { get; set; }
    public string OriginalName { get; set; } = "";
    public string OriginalUnit { get; set; } = "";
    public double OriginalPurchasePrice { get; set; }
    public double OriginalSalePrice { get; set; }
    public double OriginalMarkupPercent { get; set; }
    public string? CategoryName { get; set; }
    public bool IsWeight { get; set; }
    /// <summary>2026-11-07 («поштучная продажа» в приёмке): штук в упаковке, которую заведут в карточку НОВОГО товара (0 — обычная строка). Quantity/PurchasePrice/SalePrice такой строки — УПАКОВКИ и цены упаковки.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double PackSaleSize { get; set; } // 0 в файл не пишется — обычные задачи остаются как были
    /// <summary>2026-11-10: название упаковки («Пачка»); null — «упаковка».</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PackName { get; set; }
    /// <summary>2026-11-11 (convert-to-packages): остаток из подтверждения «было → станет», согласие на округление и ключ повтора перевода (тот же при повторе задачи). Не заданы — в файл не пишутся.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? PackConvertExpected { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool PackConvertAllowRounding { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PackConvertKey { get; set; }
    public Dictionary<string, double>? VariantQuantities { get; set; }
    public Dictionary<string, string>? VariantLabels { get; set; }
    /// <summary>2026-11-20: доп. штрихкоды строки (уходят в создание НОВОГО товара). Нет — в файл не пишется.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<NurMarketKassa.Models.Pos.AlternateBarcodeVariant>? ExtraBarcodes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CarcassNote { get; set; } // 2026-11-26: «Брутто 300 кг, выход 75 %, отходы 75 кг» — в примечание прихода
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CarcassSplitTag? CarcassSplit { get; set; } // 2026-12-12: «Учёт мяса» — метка категории туши (запись журнала создаётся при проведении прихода из очереди)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public decimal? CarcassTotal { get; set; } // 2026-12-01: точная сумма закупки «К оплате поставщику» (итог строки в очереди = ей, а не 119 999,99)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? VariantNote { get; set; } // 2026-11-20: разбивка по вкусам объединённого товара
    /// <summary>2026-11-27: оптовая цена строки (0 — не задана, в файл не пишется) и «Срок годности и партия» (раньше в задачу не попадали — при проведении через очередь терялись).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double WholesalePrice { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTime? ExpiresAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTime? ProducedAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? ShelfLifeDays { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LotNo { get; set; }
    /// <summary>2026-12-05 (строгий режим сервера): разрешения пользователя (allow_*) и код отказа сервера по строке — переживают перезапуск вместе с задачей.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool AllowInvalidBarcode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool AllowZeroPrice { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool AllowBelowCost { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RefusalCode { get; set; }

    /// <summary>2026-12-05: сервер отклонил строку из-за правила, которое снимается подтверждением, а подтверждения ещё нет.</summary>
    [JsonIgnore]
    public bool NeedsAllow => Outcome == ReceivingLineOutcome.Rejected && RefusalCode switch
    {
        ProductRefusals.BarcodeChecksum => !AllowInvalidBarcode,
        ProductRefusals.PriceZero => !AllowZeroPrice,
        ProductRefusals.PriceBelowCost => !AllowBelowCost,
        _ => false,
    };

    public string Outcome { get; set; } = ReceivingLineOutcome.Pending;
    public bool StockApplied { get; set; }
    public string? Error { get; set; }
    /// <summary>2026-12-16: приход проведён БЕЗ этой строки (товар не создан / ошибка строки) — в документ она не входила, остаток не прибавлен, строка ждёт кассира («Вернуть строки в приёмку»). В файл — только при true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool LeftOut { get; set; }
    /// <summary>2026-10-26 (М1): номер строки в файле импорта (для «Скачать строки с ошибками»); у обычных приходов null.</summary>
    public int? FileRow { get; set; }

    [JsonIgnore] public bool IsNew => Source != ReceivingSource.Warehouse;
    // 2026-10-28: сумма строки с округлением до копеек по итогу — как в таблице приёмки (ReceivingPricing.LineTotal)
    [JsonIgnore] public double LineTotal => CarcassYield.ExactOrNull(CarcassTotal, ReceivingPricing.LineTotal(Quantity, PurchasePrice)) ?? ReceivingPricing.LineTotal(Quantity, PurchasePrice); // 2026-12-01: «Выход мяса» — точная сумма закупки

    public static JobLine From(ReceivingLineVm l) => new()
    {
        ProductId = l.ProductId,
        Barcode = l.Barcode,
        ProductName = l.ProductName,
        Unit = l.Unit,
        Source = l.Source,
        StockBefore = l.StockBefore,
        Quantity = l.Quantity,
        PurchasePrice = l.PurchasePrice,
        LandedExtraPerUnit = l.LandedExtraPerUnit,
        IsBonus = l.IsBonus, // 2026-12-03
        SalePrice = l.SalePrice,
        OriginalName = l.OriginalName,
        OriginalUnit = l.OriginalUnit,
        OriginalPurchasePrice = l.OriginalPurchasePrice,
        OriginalSalePrice = l.OriginalSalePrice,
        OriginalMarkupPercent = l.OriginalMarkupPercent,
        CategoryName = l.CategoryName,
        IsWeight = l.IsWeight,
        PackSaleSize = l.PackSaleSize,
        PackName = string.IsNullOrEmpty(l.PackName) ? null : l.PackName,
        PackConvertExpected = l.PackConvertExpected,
        PackConvertAllowRounding = l.PackConvertAllowRounding,
        PackConvertKey = l.PackConvertKey,
        VariantQuantities = l.VariantQuantities is { Count: > 0 } vq ? new Dictionary<string, double>(vq) : null,
        VariantLabels = l.VariantLabels is { Count: > 0 } vl ? new Dictionary<string, string>(vl) : null,
        ExtraBarcodes = l.ExtraBarcodes.Count > 0 ? l.ExtraBarcodes.ToList() : null, // 2026-11-20
        VariantNote = l.VariantNote.Length > 0 ? l.VariantNote : null, // 2026-11-20
        CarcassNote = l.CarcassNote.Length > 0 ? l.CarcassNote : null, // 2026-11-26
        CarcassTotal = l.CarcassExactTotal, // 2026-12-01
        CarcassSplit = l.CarcassSplit, // 2026-12-12
        WholesalePrice = l.WholesalePrice, // 2026-11-27
        ExpiresAt = l.ExpiresAt,
        ProducedAt = l.ProducedAt,
        ShelfLifeDays = l.ShelfLifeDays,
        LotNo = l.LotNo.Length > 0 ? l.LotNo : null,
        AllowInvalidBarcode = l.AllowInvalidBarcode, // 2026-12-05
        AllowZeroPrice = l.AllowZeroPrice,
        AllowBelowCost = l.AllowBelowCost,
        RefusalCode = l.RefusalCode,
    };

    public ReceivingLineVm ToVm()
    {
        var vm = new ReceivingLineVm
        {
            StockBefore = StockBefore,
            OriginalName = OriginalName,
            OriginalUnit = OriginalUnit,
            OriginalPurchasePrice = OriginalPurchasePrice,
            OriginalSalePrice = OriginalSalePrice,
            OriginalMarkupPercent = OriginalMarkupPercent,
        };
        vm.ProductId = ProductId;
        vm.Barcode = Barcode;
        vm.ProductName = ProductName;
        vm.Unit = Unit;
        vm.Source = Source;
        vm.CategoryName = CategoryName;
        vm.IsWeight = IsWeight;
        if (VariantQuantities is { Count: > 0 })
            vm.SetVariants(new Dictionary<string, double>(VariantQuantities), VariantLabels is null ? new Dictionary<string, string>() : new Dictionary<string, string>(VariantLabels));
        vm.Quantity = Quantity;
        vm.PurchasePrice = PurchasePrice;
        vm.LandedExtraPerUnit = LandedExtraPerUnit;
        vm.IsBonus = IsBonus; // 2026-12-03: повтор из очереди остаётся бонусом (себестоимость товара не затирается)
        vm.SalePrice = SalePrice;
        if (PackSaleSize >= 2)
            vm.SetPackSale(true, PackSaleSize, keepNumbers: true); // 2026-11-07: строка снова «упаковка с поштучной продажей» (возврат в приёмку, повтор задачи); числа уже в упаковках — не пересчитываются (2026-11-10: и цены товара склада из штучных тоже)
        vm.PackName = PackName ?? "";
        vm.PackConvertExpected = PackConvertExpected; // 2026-11-11: повтор задачи — тот же остаток из подтверждения и тот же ключ перевода
        vm.PackConvertAllowRounding = PackConvertAllowRounding;
        vm.PackConvertKey = PackConvertKey;
        if (ExtraBarcodes is { Count: > 0 })
            vm.ExtraBarcodes = ExtraBarcodes.Where(v => !string.IsNullOrWhiteSpace(v.Barcode)).ToList(); // 2026-11-20
        vm.VariantNote = VariantNote ?? ""; // 2026-11-20
        vm.CarcassNote = CarcassNote ?? ""; // 2026-11-26
        vm.CarcassStoredTotal = CarcassTotal; // 2026-12-01
        vm.CarcassSplit = CarcassSplit; // 2026-12-12
        vm.WholesalePrice = WholesalePrice; // 2026-11-27
        vm.ExpiresAt = ExpiresAt;
        vm.ProducedAt = ProducedAt;
        vm.ShelfLifeDays = ShelfLifeDays;
        vm.LotNo = LotNo ?? "";
        vm.AllowInvalidBarcode = AllowInvalidBarcode; // 2026-12-05: после цен и штрихкода — их присвоение снимает разрешения
        vm.AllowZeroPrice = AllowZeroPrice;
        vm.AllowBelowCost = AllowBelowCost;
        vm.RefusalCode = RefusalCode;
        return vm;
    }
}

/// <summary>Один приход в очереди.</summary>
public sealed class ReceivingJob
{
    public string Id { get; set; } = "";
    public string CompanyId { get; set; } = "";
    /// <summary>warehouse | invoice | purchases (<see cref="ReceivingJobSource"/>).</summary>
    public string Source { get; set; } = ReceivingJobSource.Warehouse;
    public DateTime CreatedAt { get; set; }
    public string? Employee { get; set; }
    public JobSupplier? Supplier { get; set; }
    public bool PaidNow { get; set; }
    public Dictionary<string, string>? PaymentFields { get; set; }
    public int DebtDays { get; set; } = 30;
    /// <summary>Имя финишера (шаги после прихода, регистрирует окно: «purchases») и его данные (JSON) — для пакета Q4.</summary>
    public string? Finisher { get; set; }
    public string? FinisherPayload { get; set; }
    public List<JobLine> Lines { get; set; } = new();

    public string Status { get; set; } = ReceivingJobStatus.Queued;
    /// <summary>Сколько автоматических попыток уже не удалось (повторы 5 с … 5 мин; 429, авария и нет входа попыток не тратят).</summary>
    public int Attempts { get; set; }
    /// <summary>UTC. Для retry_wait — когда пробовать снова.</summary>
    public DateTime? NextAttemptAt { get; set; }
    /// <summary>retry_wait: ждём связь с сервером (авария/нет входа), а не расписание повторов.</summary>
    public bool WaitingForServer { get; set; }
    public string? LastError { get; set; }
    /// <summary>Тексты сервиса приёма (уже на языке кассира) — для «Подробнее».</summary>
    public List<string> Errors { get; set; } = new();

    public string? ReceiptId { get; set; }
    public double? ReceiptTotal { get; set; }
    public DateTime? ReceiptAt { get; set; }
    public int Created { get; set; }
    public bool DebtDone { get; set; }
    public bool FinisherDone { get; set; }
    public string? Summary { get; set; }
    public DateTime? FinishedAt { get; set; }
    /// <summary>Подпись состава (поставщик + строки) — защита от двойного нажатия.</summary>
    public string Signature { get; set; } = "";

    // 2026-11-06: офлайн-приход — время приёма и время отправки. Приход, принятый без интернета, остаётся «принятым в 14:32», а не «в 15:10, когда появилась связь».
    /// <summary>Поправка часов «сервер − ПК» (секунды) В МОМЕНТ приёма: время приёма = CreatedAt + поправка, применяется один раз (как sold_at у офлайн-чека).</summary>
    public double? ClockSkewSeconds { get; set; }
    /// <summary>Когда сервер принял приход (первый успех). null — ещё не отправлен.</summary>
    public DateTime? SentAt { get; set; }

    /// <summary>2026-12-16 (случай клиента из России: приход «Отправляется…» 3,5 часа): UTC-время начала идущей попытки (Sending/Finishing). Идёт дольше
    /// <see cref="BackgroundReceivingQueue.SlowAttemptAfter"/> — окна пишут «связь очень медленная», а не вечное «Отправляется…». Вне попытки значения не имеет.</summary>
    public DateTime? AttemptStartedAt { get; set; }

    /// <summary>2026-12-16: попытка идёт слишком долго (сервер отвечает очень медленно или молчит).</summary>
    [JsonIgnore]
    public bool IsSlowAttempt =>
        Status is ReceivingJobStatus.Sending or ReceivingJobStatus.Finishing && AttemptStartedAt is { } started
        && DateTime.UtcNow - started >= BackgroundReceivingQueue.SlowAttemptAfter;

    /// <summary>2026-12-16: подпись «связь очень медленная» вместо бесконечного «Отправляется…».</summary>
    public static string SlowLinkText => Tr.T(
        "Связь с сервером очень медленная — проверьте интернет. Запись не потеряется.",
        "Сервер менен байланыш өтө жай — интернетти текшериңиз. Жазуу жоголбойт.",
        "The connection to the server is very slow — check your internet. The record will not be lost.",
        "Sunucuyla bağlantı çok yavaş — internetinizi kontrol edin. Kayıt kaybolmayacak.",
        "Server bilan aloqa juda sekin — internetni tekshiring. Yozuv yo'qolmaydi.");

    /// <summary>Время приёма (местное): часы ПК в момент «Оприходовать» плюс запомненная поправка ServerClock. Перезапуск его не меняет.</summary>
    [JsonIgnore]
    public DateTime ReceivedAt => ServerClock.SoldAt(new DateTimeOffset(CreatedAt), ClockSkewSeconds, DateTimeOffset.MaxValue).LocalDateTime;

    /// <summary>Приход отправлен заметно позже приёма (был без связи).</summary>
    [JsonIgnore] public bool WasDelayed => SentAt is { } s && s - ReceivedAt > TimeSpan.FromMinutes(2);

    // 2026-10-26 (ТЗ «Склад — массовое добавление», М1): подача пачки частями. Все поля необязательные — старый queue.json читается как раньше.
    /// <summary>Общий номер пачки (BulkReceivingFeeder) и номер этой части в ней; у обычных приходов null.</summary>
    public string? BatchId { get; set; }
    public int? BatchPart { get; set; }
    /// <summary>Имя крючка «подготовка» (RegisterPreparer): воркер вызывает его до PostAsync. null — без подготовки.</summary>
    public string? Preparer { get; set; }
    /// <summary>Готовая задача bulk хранится сжатой: строки сброшены, остались счётчики (queue.json не раздувается).</summary>
    public int CompactedLineCount { get; set; }
    public int CompactedPostedCount { get; set; }
    public double CompactedTotal { get; set; }

    [JsonIgnore] public ReceivingPostState State { get; set; } = new();

    /// <summary>2026-10-29: сервер отказал по существу (4xx с JSON) — остались только отклонённые строки, ничего не ждёт повтора. «Повторить» тут не поможет:
    /// данные нужно исправить (вернуть строки в приёмку). Для сети/5xx строки остаются в ожидании, и это свойство ложно.</summary>
    [JsonIgnore]
    public bool IsRejectedByServer =>
        Status is ReceivingJobStatus.Failed or ReceivingJobStatus.Partial
        && Lines.Any(l => l.Outcome == ReceivingLineOutcome.Rejected)
        && !Lines.Any(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown or ReceivingLineOutcome.Check);

    /// <summary>2026-12-05 (строгий режим сервера): приход отклонён как повторная накладная и ждёт ответа кассира «провести ещё раз?».</summary>
    [JsonIgnore]
    public bool NeedsDuplicateDecision =>
        Status is ReceivingJobStatus.Failed or ReceivingJobStatus.Partial
        && State.Duplicate is not null && !State.AllowDuplicate && State.ReceiptOutcome == ReceivingReceiptOutcome.Rejected
        && Lines.Any(l => l.Outcome == ReceivingLineOutcome.Rejected);

    /// <summary>2026-12-05: есть строки, которые сервер примет только с разрешения пользователя (штрихкод, цена 0, ниже закупки).</summary>
    [JsonIgnore]
    public bool NeedsAllowDecision => Status is ReceivingJobStatus.Failed or ReceivingJobStatus.Partial && Lines.Any(l => l.NeedsAllow);

    /// <summary>2026-12-05: задача ждёт ответа пользователя («такая накладная уже есть» или «сохранить всё равно»).</summary>
    [JsonIgnore]
    public bool NeedsDecision => NeedsDuplicateDecision || NeedsAllowDecision;

    /// <summary>Состояние повторов (<see cref="ReceivingPostState"/>) одной строкой JSON — для файла очереди.</summary>
    public string? StateData
    {
        get => State.ToJson();
        set => State = ReceivingPostState.FromJson(value);
    }

    // ------------------------------------------------------------------ для окон (в файл не пишется)

    [JsonIgnore] public bool IsActive => ReceivingJobStatus.IsActive(Status);
    [JsonIgnore] public bool IsFinal => ReceivingJobStatus.IsFinal(Status);
    // 2026-10-26 (М1): у сжатой готовой задачи bulk строк нет — берём счётчики.
    [JsonIgnore] public int LineCount => Lines.Count > 0 ? Lines.Count : CompactedLineCount;
    [JsonIgnore] public int PostedCount => Lines.Count > 0 ? Lines.Count(l => l.Outcome == ReceivingLineOutcome.Posted) : CompactedPostedCount;
    [JsonIgnore] public double Total => Lines.Count > 0 ? Lines.Sum(l => l.LineTotal) : CompactedTotal;
    /// <summary>Задача другой компании — ждёт, пока в неё войдут (проставляет Snapshot).</summary>
    [JsonIgnore] public bool ForeignCompany { get; set; }
    /// <summary>Есть замечания (цены/размеры/долг) при том, что приход проведён.</summary>
    [JsonIgnore] public bool HasWarnings => Errors.Count > 0;

    /// <summary>Откуда: «Склад» / «Накладная» / «Закупки».</summary>
    [JsonIgnore]
    public string SourceText => Source switch
    {
        ReceivingJobSource.Invoice => Tr.T("Накладная", "Накладная", "Invoice", "İrsaliye", "Yuk xati"),
        ReceivingJobSource.Purchases => Tr.T("Закупки", "Сатып алуулар", "Purchases", "Alımlar", "Xaridlar"),
        // 2026-10-26 (М1): те же слова, что у вкладки склада «Массовое добавление».
        ReceivingJobSource.Bulk => Tr.T("Массовое добавление", "Массалык кошуу", "Bulk add", "Toplu ekleme", "Ommaviy qo'shish"),
        _ => Tr.T("Склад", "Кампа", "Warehouse", "Depo", "Ombor"),
    };

    /// <summary>Статус для строки списка «Приходы в фоне» (раздел 3 п. 6 ТЗ).</summary>
    [JsonIgnore]
    public string StatusText
    {
        get
        {
            if (ForeignCompany && !IsFinal)
                return Tr.T("другая компания — войдите в неё", "башка компания — ага кириңиз", "another company — sign in to it", "başka şirket — ona giriş yapın", "boshqa kompaniya — unga kiring");
            switch (Status)
            {
                case ReceivingJobStatus.Queued:
                    return Tr.T("в очереди", "кезекте", "queued", "sırada", "navbatda") + ReceivedSuffix;
                case ReceivingJobStatus.Sending when IsSlowAttempt:
                case ReceivingJobStatus.Finishing when IsSlowAttempt:
                    return SlowLinkText; // 2026-12-16
                case ReceivingJobStatus.Sending:
                    return Tr.T("отправляется…", "жөнөтүлүүдө…", "sending…", "gönderiliyor…", "yuborilmoqda…");
                case ReceivingJobStatus.Finishing:
                    return Tr.T("завершается…", "аякталууда…", "finishing…", "tamamlanıyor…", "yakunlanmoqda…");
                case ReceivingJobStatus.RetryWait when WaitingForServer:
                    return Tr.T("ждёт связь с сервером", "сервер менен байланышты күтүүдө", "waiting for the server connection", "sunucu bağlantısı bekleniyor", "server aloqasi kutilmoqda") + ReceivedSuffix;
                case ReceivingJobStatus.RetryWait:
                    var left = NextAttemptAt is { } at ? Math.Max(0, (int)Math.Ceiling((at - DateTime.UtcNow).TotalSeconds)) : 0;
                    var n = Math.Min(Attempts + 1, BackgroundReceivingQueue.MaxRetries);
                    return Tr.T($"повтор через {left} с (попытка {n} из {BackgroundReceivingQueue.MaxRetries})",
                        $"{left} с кийин кайталоо ({n}/{BackgroundReceivingQueue.MaxRetries}-аракет)",
                        $"retry in {left} s (attempt {n} of {BackgroundReceivingQueue.MaxRetries})",
                        $"{left} sn sonra tekrar (deneme {n}/{BackgroundReceivingQueue.MaxRetries})",
                        $"{left} soniyadan keyin qayta urinish ({n}/{BackgroundReceivingQueue.MaxRetries}-urinish)");
                case ReceivingJobStatus.Done:
                    var at2 = (FinishedAt ?? CreatedAt).ToString("HH:mm", CultureInfo.InvariantCulture);
                    // 2026-11-06: офлайн-приход — оба времени: «принят 14:32 · отправлен 15:10».
                    // 2026-11-06 (живой тест, В-3): «принят … · отправлен …» и когда задержка меньше 2 минут, но больше 30 секунд (в «Неотправленном» было «принят 13:47»,
                    // а после досылки стояло только «оприходован 13:49»); обычная отправка за секунды — прежнее «оприходован».
                    if (WasDelayed || (SentAt is { } sentAt && sentAt - ReceivedAt > TimeSpan.FromSeconds(30)))
                    {
                        var rcv = ReceivedAt.ToString("HH:mm", CultureInfo.InvariantCulture);
                        var snt = SentAt!.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
                        return Tr.T($"принят {rcv} · отправлен {snt}", $"кабыл алынды {rcv} · жөнөтүлдү {snt}", $"received {rcv} · sent {snt}", $"kabul {rcv} · gönderildi {snt}", $"qabul qilindi {rcv} · yuborildi {snt}");
                    }
                    return Tr.T($"оприходован {at2}", $"кабыл алынды {at2}", $"received {at2}", $"kabul edildi {at2}", $"qabul qilindi {at2}");
                case ReceivingJobStatus.Partial:
                    return Tr.T($"частично: принято {PostedCount} из {LineCount}", $"жарым-жартылай: {PostedCount}/{LineCount} кабыл алынды",
                        $"partial: {PostedCount} of {LineCount} received", $"kısmen: {PostedCount}/{LineCount} kabul edildi", $"qisman: {LineCount} tadan {PostedCount} tasi qabul qilindi");
                case ReceivingJobStatus.NeedsCheck:
                    return Tr.T("нужна проверка: ", "текшерүү керек: ", "needs checking: ", "kontrol gerekli: ", "tekshirish kerak: ") + (ReceivingServerMessages.Humanize(LastError) ?? "");
                default:
                    return Tr.T("ошибка: ", "ката: ", "error: ", "hata: ", "xato: ") + (ReceivingServerMessages.Humanize(LastError) ?? "");
            }
        }
    }

    /// <summary>2026-11-06: « · принят 14:32» у ещё не отправленного прихода (время приёма не пропадает, пока ждём связь).</summary>
    [JsonIgnore]
    private string ReceivedSuffix
    {
        get
        {
            var rcv = ReceivedAt.ToString("HH:mm", CultureInfo.InvariantCulture);
            return Tr.T($" · принят {rcv}", $" · кабыл алынды {rcv}", $" · received {rcv}", $" · kabul {rcv}", $" · qabul qilindi {rcv}");
        }
    }

    public ReceivingJob Clone()
    {
        var copy = JsonSerializer.Deserialize<ReceivingJob>(JsonSerializer.Serialize(this))!;
        return copy;
    }
}

/// <summary>Что принять в очередь. Lines — копируются (окно может сразу очистить свой список).</summary>
public sealed record ReceivingJobRequest(
    string Source,
    IReadOnlyList<ReceivingLineVm> Lines,
    PurchaseReceivingService.Supplier? Supplier,
    bool PaidNow,
    string? Employee,
    int DebtDays = 30,
    IReadOnlyDictionary<string, string>? PaymentFields = null,
    string? Finisher = null,
    string? FinisherPayload = null,
    // 2026-10-26 (М1): подача пачки частями — номер пачки/части, крючок подготовки, номера строк файла (параллельно Lines).
    string? BatchId = null,
    int? BatchPart = null,
    string? Preparer = null,
    IReadOnlyList<int?>? FileRows = null,
    // 2026-10-30 (нумерация закупок): номер и дата накладной поставщика («Номер накладной поставщика» в шапке приёмки / из импорта накладной).
    string? SupplierDocNumber = null,
    DateTime? SupplierDocDate = null,
    // 2026-11-26 (ТОП-15 п. 4): номер ЭСФ поставщика (поле «№ ЭСФ» в шапке приёма товара).
    string? EsfNumber = null,
    // 2026-12-04 (В12): комментарий кассира к приходу (поле «Комментарий» в шапке приёма товара).
    string? UserComment = null);

/// <summary>Итог шага после прихода, который выполняет окно-источник (пакет Q4: деньги закупки). Done=false — повторить позже.</summary>
public sealed record FinisherResult(bool Done, string? Text = null, IReadOnlyList<string>? Errors = null);
