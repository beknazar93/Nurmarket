using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-10-24, ТЗ «Склад — ревизия, приёмка, поставщик, Telegram-группа», пакет Р1: движок ревизии «скан → факт» БЕЗ окна.
// Весь склад сразу (кроме услуг и комплектов) с учётным остатком; пикнул штрихкод → строка найдена (индекс словарём, не перебор);
// факт вводится числом (режим по умолчанию) или «каждый скан = +1»; расхождение = факт − учёт на момент пересчёта; черновик на диске;
// «Применить» — частями по 500 строк существующим актом ревизии (IInventoryApiService.CreateSessionAsync + ApplySessionAsync,
// allow_negative: false), номера актов запоминаются в черновик СРАЗУ после создания — повтор после обрыва не создаёт второй акт.
// Остатки товаров здесь НЕ пишутся: ни денег, ни остатков своей логики нет, только числа для акта.
// Окно (пакет Р2) пользуется только открытым API: RevisionSession / RevisionDraftStore / RevisionActStore.
// Поправка на продажи (ТЗ 2.3): в акт уходит Факт + (учёт сейчас − учёт в момент ввода факта), включена флагом SalesCorrection.
// Не посчитанные позиции в акт НЕ входят (владелец выбрал «не обнулять»).
/// <summary>Сессия ревизии. Все методы изменения — с потока интерфейса (внутри есть замок, но порядок событий рассчитан на один поток).</summary>
public sealed class RevisionSession
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly object _gate = new();
    private readonly List<RevisionRow> _rows = new();
    private readonly Dictionary<string, RevisionRow> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (RevisionRow Row, double Pack)> _byBarcode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (RevisionRow Row, double Pack)> _byAlternate = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RevisionRow> _byArticle = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sized;
    private readonly Func<string, string?>? _external;
    private readonly List<PlanPart> _plan = new();
    private int _counted;
    private int _saveVersion;
    private bool _closed;
    private Task<RevisionApplyResult>? _applyTask;
    private RevisionApplyResult? _doneResult;

    /// <summary>2026-11-05 (функция 9): причины расхождений по товарам (коды <see cref="CycleCountReasons"/>) — уходят в примечание акта на сервере. В черновик не пишутся
    /// (выбираются при завершении ревизии); при обрыве и повторе непроведённые части уйдут без причин, если окно закрыли.</summary>
    public Dictionary<string, string> DifferenceReasons { get; } = new(StringComparer.OrdinalIgnoreCase);

    // 2026-12-06 (ТЗ «Склад лучше UMAG», волна 1): слепая ревизия. Кто из старших открыл расхождения (PIN владельца или бейдж) и факты на тот момент — по ним видно,
    // что пересчитано ПОСЛЕ показа (в примечание акта). В черновик не пишется: после перезапуска окна старший подтверждает заново.
    private Dictionary<string, double?>? _revealSnapshot;

    /// <summary>Кто подтвердил показ расхождений (null — не открывали).</summary>
    public string? BlindApprovedBy { get; private set; }

    /// <summary>Запомнить подтверждение старшего и факты на момент показа. Повторный вызов ничего не меняет.</summary>
    public void MarkDifferencesRevealed(string approver)
    {
        lock (_gate)
        {
            if (_revealSnapshot is not null)
                return;
            BlindApprovedBy = string.IsNullOrWhiteSpace(approver) ? "—" : approver.Trim();
            _revealSnapshot = _rows.Where(r => r.IsCounted).ToDictionary(r => r.ProductId, r => r.Fact, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Сколько позиций посчитано или исправлено после показа расхождений (факт не такой, как был при показе, или считали впервые уже после показа).</summary>
    public int RecountedAfterReveal()
    {
        lock (_gate)
        {
            if (_revealSnapshot is not { } snap)
                return 0;
            return _rows.Count(r => r.IsCounted && (!snap.TryGetValue(r.ProductId, out var was) || was != r.Fact));
        }
    }

    private RevisionSession(RevisionOptions options)
    {
        _sized = new HashSet<string>(options.SizedProductIds ?? [], StringComparer.OrdinalIgnoreCase);
        _external = options.ExternalResolver;
        ChunkSize = Math.Max(1, options.ChunkSize);
        PersistDraft = options.PersistDraft;
        _salesCorrection = options.SalesCorrection ?? true;
        Id = Guid.NewGuid().ToString("N");
        StartedAt = DateTime.Now;
        StockAt = StartedAt;
        UserName = SafeUserName();
    }

    // ------------------------------------------------------------------ создание

    /// <summary>Новая ревизия по всему каталогу. Услуги и комплекты в список не попадают. 15 000 товаров — десятки миллисекунд.</summary>
    public static RevisionSession Start(IEnumerable<CatalogProductTileVm> catalog, RevisionOptions? options = null, DateTime? stockAt = null)
    {
        var s = new RevisionSession(options ?? new RevisionOptions());
        if (stockAt is { } at)
            s.StockAt = at;
        s.Fill(catalog);
        return s;
    }

    /// <summary>Продолжить ревизию из черновика (RevisionDraftStore.Peek() не null). null — черновика нет / он чужого магазина.</summary>
    public static RevisionSession? Restore(IEnumerable<CatalogProductTileVm> catalog, RevisionOptions? options = null, RevisionRestoreReport? report = null)
    {
        var draft = RevisionDraftStore.Load();
        if (draft is null)
            return null;
        options ??= new RevisionOptions();
        options.SalesCorrection ??= draft.SalesCorrection;
        var s = new RevisionSession(options)
        {
            Id = string.IsNullOrEmpty(draft.Id) ? Guid.NewGuid().ToString("N") : draft.Id,
            StartedAt = draft.StartedAt,
            StockAt = draft.StockAt,
            UserName = string.IsNullOrEmpty(draft.User) ? SafeUserName() : draft.User,
        };
        s.Fill(catalog);
        report ??= new RevisionRestoreReport();
        lock (s._gate)
        {
            foreach (var c in draft.Counts)
            {
                if (c.P is null || !s._byId.TryGetValue(c.P, out var row) || row.IsReadOnly)
                {
                    report.MissingProducts++;
                    continue;
                }

                if (!row.IsCounted)
                    s._counted++;
                row.SetCounted(c.F, c.T, c.E);
                report.Restored++;
            }

            if (draft.Plan is { Count: > 0 })
                s._plan.AddRange(draft.Plan.Select(PlanPart.FromDto));
        }

        return s;
    }

    private void Fill(IEnumerable<CatalogProductTileVm> catalog)
    {
        lock (_gate)
        {
            foreach (var tile in catalog)
                AddTile(tile, isAdded: false);
        }
    }

    private RevisionRow? AddTile(CatalogProductTileVm tile, bool isAdded)
    {
        if (string.IsNullOrWhiteSpace(tile.Id) || tile.IsService || tile.IsBundle
            || string.Equals(tile.Kind, "bundle", StringComparison.OrdinalIgnoreCase)
            || _byId.ContainsKey(tile.Id))
            return null;

        var row = new RevisionRow(tile, _sized.Contains(tile.Id), isAdded);
        _rows.Add(row);
        _byId[row.ProductId] = row;

        // Дубль штрихкода — как в ProductCodeLookup: товар с остатком важнее.
        if (row.IndexBarcode.Length > 0
            && (!_byBarcode.TryGetValue(row.IndexBarcode, out var old) || (old.Row.Expected <= 0 && row.Expected > 0)))
            _byBarcode[row.IndexBarcode] = (row, 1);

        if (!string.IsNullOrWhiteSpace(tile.AlternateBarcodesRaw))
        {
            foreach (var alt in tile.AlternateBarcodesRaw.Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                _byAlternate.TryAdd(alt, (row, 1));
        }

        if (tile.AlternateBarcodeVariants is { } variants)
        {
            // Штрихкод упаковки: Quantity — сколько штук в упаковке (подсказка «Упаковка ×12»; в режиме +1 прибавляется столько).
            foreach (var v in variants)
            {
                var code = v.Barcode?.Trim();
                if (!string.IsNullOrEmpty(code))
                    _byAlternate[code] = (row, v.Quantity > 0 ? v.Quantity : 1);
            }
        }

        foreach (var art in new[] { tile.Article?.Trim(), tile.ProductCode?.Trim() })
        {
            if (art is { Length: >= 3 })
                _byArticle.TryAdd(art, row);
        }

        return row;
    }

    /// <summary>Id товаров с размерами из справочника кассы (сфера «Одежда») — для RevisionOptions.SizedProductIds.</summary>
    public static List<string> SizedProductIdsFromIndex()
    {
        try
        {
            return VariantBarcodeIndex.AllVariants().Select(v => v.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Ревизия: справочник размеров не прочитан ({ex.Message}).", "WARNING");
            return [];
        }
    }

    private static string SafeUserName()
    {
        try
        {
            return PosApp.CurrentUserDisplayName ?? "";
        }
        catch
        {
            return "";
        }
    }

    // ------------------------------------------------------------------ свойства

    public string Id { get; private set; }
    public DateTime StartedAt { get; private set; }
    /// <summary>На какой момент взяты остатки каталога («Остатки на 14:05»).</summary>
    public DateTime StockAt { get; private set; }
    public string UserName { get; private set; }
    public int ChunkSize { get; }
    public bool PersistDraft { get; set; }

    private bool _salesCorrection;

    /// <summary>Поправка на продажи (ТЗ 2.3). Менять можно, пока не создан первый акт.</summary>
    public bool SalesCorrection
    {
        get => _salesCorrection;
        set
        {
            if (_salesCorrection == value || IsPostingStarted)
                return;
            _salesCorrection = value;
            ScheduleSave();
        }
    }

    /// <summary>Строки в порядке каталога. Список меняется только добавлением (AddCatalogProduct); не менять снаружи.</summary>
    public IReadOnlyList<RevisionRow> Rows => _rows;

    public int CountedCount => _counted;

    /// <summary>Хоть один акт уже создан на сервере: пересчёт заблокирован, «Применить» только доводит дело до конца.</summary>
    public bool IsPostingStarted
    {
        get
        {
            lock (_gate)
                return _plan.Any(p => p.SessionId is not null);
        }
    }

    /// <summary>Ревизия проведена целиком.</summary>
    public bool IsCompleted => _doneResult is not null;

    public bool IsApplying => _applyTask is { IsCompleted: false };

    /// <summary>Строки менять нельзя (завершена / закрыта / акты уже созданы).</summary>
    public bool IsLocked => _closed || IsCompleted || IsPostingStarted;

    /// <summary>Любое изменение счёта — окно обновляет «Посчитано N из M».</summary>
    public event Action? Changed;

    /// <summary>Часть акта проведена: окно/хозяин обновляют остаток товара в каталоге (RevisionSession.ApplyToLocalCatalog).</summary>
    public Action<string, double>? StockApplied { get; set; }

    // ------------------------------------------------------------------ поиск

    /// <summary>Найти строку по штрихкоду со сканера: основной → доп./упаковка → артикул/код → id → ExternalResolver. Словарь, не перебор: ≤ 1 мс.</summary>
    public RevisionMatch? FindByCode(string? raw)
    {
        var key = ProductCodeLookup.Normalize(raw);
        if (key.Length == 0)
            return null;
        var candidates = ProductCodeLookup.Candidates(key);
        lock (_gate)
        {
            foreach (var c in candidates)
                if (_byBarcode.TryGetValue(c, out var hit))
                    return new RevisionMatch(hit.Row, RevisionMatchKind.Barcode, hit.Pack);
            foreach (var c in candidates)
                if (_byAlternate.TryGetValue(c, out var hit))
                    return new RevisionMatch(hit.Row, RevisionMatchKind.AlternateBarcode, hit.Pack);
            foreach (var c in candidates)
                if (c.Length >= 3 && _byArticle.TryGetValue(c, out var art))
                    return new RevisionMatch(art, RevisionMatchKind.Article, 1);
            foreach (var c in candidates)
                if (_byId.TryGetValue(c, out var byId))
                    return new RevisionMatch(byId, RevisionMatchKind.ProductId, 1);
        }

        if (_external is not null)
        {
            string? id = null;
            try
            {
                id = _external(key);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Ревизия: запасной поиск по коду не сработал ({ex.Message}).", "WARNING");
            }

            if (id is not null)
            {
                lock (_gate)
                    if (_byId.TryGetValue(id, out var ext))
                        return new RevisionMatch(ext, RevisionMatchKind.External, 1);
            }
        }

        return null;
    }

    public RevisionRow? FindById(string? productId)
    {
        if (string.IsNullOrEmpty(productId))
            return null;
        lock (_gate)
            return _byId.TryGetValue(productId, out var row) ? row : null;
    }

    /// <summary>Скан: находит строку; в режиме PlusOne сразу прибавляет 1 (или число в упаковке).</summary>
    public RevisionScanResult Scan(string? raw, RevisionScanMode mode = RevisionScanMode.EnterNumber)
    {
        var code = ProductCodeLookup.Normalize(raw);
        if (code.Length == 0)
            return new RevisionScanResult(RevisionScanStatus.Ignored, null, null, 0, code);
        var match = FindByCode(code);
        if (match is null)
            return new RevisionScanResult(RevisionScanStatus.NotFound, null, null, 0, code);
        var previous = match.Row.Fact;
        if (match.Row.IsReadOnly || IsLocked)
            return new RevisionScanResult(RevisionScanStatus.Locked, match, previous, 0, code);
        if (mode == RevisionScanMode.PlusOne)
        {
            var step = match.PackageQuantity > 0 ? match.PackageQuantity : 1;
            if (!AddFact(match.Row, step))
                return new RevisionScanResult(RevisionScanStatus.Locked, match, previous, 0, code);
            return new RevisionScanResult(RevisionScanStatus.Found, match, previous, step, code);
        }

        return new RevisionScanResult(RevisionScanStatus.Found, match, previous, 0, code);
    }

    /// <summary>Товар, созданный по незнакомому штрихкоду (или появившийся в каталоге): строка с его учётом (у нового — 0).</summary>
    public RevisionRow? AddCatalogProduct(CatalogProductTileVm tile)
    {
        lock (_gate)
        {
            if (_byId.TryGetValue(tile.Id, out var existing))
                return existing;
            return AddTile(tile, isAdded: true);
        }
    }

    // ------------------------------------------------------------------ ввод факта

    private static double Quantize(double v) => Math.Round(v, 3, MidpointRounding.AwayFromZero);

    /// <summary>Записать факт (заменяет прежний). Учёт запоминается на этот момент. false — нельзя (заблокировано, число плохое).</summary>
    public bool SetFact(RevisionRow row, double value, DateTime? now = null)
    {
        if (!IsValidQty(value))
            return false;
        lock (_gate)
        {
            if (IsLockedUnsafe || row.IsReadOnly)
                return false;
            if (!row.IsCounted)
                _counted++;
            row.SetCounted(Quantize(value), now ?? DateTime.Now, row.Expected);
        }

        OnChanged();
        return true;
    }

    /// <summary>Прибавить к факту (товар на двух полках; «+3»). Нельзя уйти ниже нуля.</summary>
    public bool AddFact(RevisionRow row, double delta, DateTime? now = null)
    {
        if (!double.IsFinite(delta))
            return false;
        lock (_gate)
        {
            if (IsLockedUnsafe || row.IsReadOnly)
                return false;
            var next = Quantize((row.Fact ?? 0) + delta);
            if (!IsValidQty(next))
                return false;
            if (!row.IsCounted)
                _counted++;
            row.SetCounted(next, now ?? DateTime.Now, row.Expected);
        }

        OnChanged();
        return true;
    }

    /// <summary>Снять отметку «посчитано» (ошибся при вводе).</summary>
    public bool ClearFact(RevisionRow row)
    {
        lock (_gate)
        {
            if (IsLockedUnsafe || !row.IsCounted)
                return false;
            _counted--;
            row.SetCounted(null, null, row.Expected);
        }

        OnChanged();
        return true;
    }

    /// <summary>Разбор того, что набрали в поле «Факт»: «5» (и «5,5») — заменить, «+3» — прибавить. Пустая строка — ничего.</summary>
    public static bool TryParseEntry(string? text, out double value, out bool isAdd)
    {
        value = 0;
        isAdd = false;
        var t = (text ?? "").Trim().Replace(" ", "").Replace(',', '.');
        if (t.Length == 0)
            return false;
        if (t[0] == '+')
        {
            isAdd = true;
            t = t[1..];
        }
        else if (t[0] == '-' && t.Length > 1)
        {
            // «-2» — убрать лишнее (как «+(-2)»); итог ниже нуля SetFact/AddFact не пропустят.
            isAdd = true;
        }

        return double.TryParse(t, NumberStyles.Float, Inv, out value) && double.IsFinite(value) && Math.Abs(value) <= 1e9;
    }

    /// <summary>Записать то, что набрали в поле «Факт» (разбор TryParseEntry). Возвращает true, если счёт изменился.</summary>
    public bool CommitEntry(RevisionRow row, string? text, DateTime? now = null) =>
        TryParseEntry(text, out var v, out var add) && (add ? AddFact(row, v, now) : SetFact(row, v, now));

    private static bool IsValidQty(double v) => double.IsFinite(v) && v >= 0 && v <= 1e9;

    private bool IsLockedUnsafe => _closed || _doneResult is not null || _plan.Any(p => p.SessionId is not null);

    private void OnChanged()
    {
        Changed?.Invoke();
        ScheduleSave();
    }

    // ------------------------------------------------------------------ учёт из каталога

    /// <summary>Обновить учёт из свежего каталога (после CatalogCacheService.RefreshFromApiAsync): продажи за время ревизии
    /// сдвигают Expected, а ExpectedAtCount посчитанных строк остаётся — на этом держится поправка. Новые товары каталога
    /// добавляются непосчитанными, пропавшие помечаются InCatalog = false.</summary>
    public (int Updated, int Added, int Missing) RefreshExpected(IEnumerable<CatalogProductTileVm> catalog, DateTime? stockAt = null)
    {
        int updated = 0, added = 0, missing = 0;
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tile in catalog)
            {
                if (string.IsNullOrWhiteSpace(tile.Id))
                    continue;
                if (_byId.TryGetValue(tile.Id, out var row))
                {
                    seen.Add(row.ProductId);
                    row.InCatalog = true;
                    if (Math.Abs(row.Expected - tile.Quantity) > 1e-9)
                        updated++;
                    row.Expected = tile.Quantity;
                }
                else if (AddTile(tile, isAdded: false) is { } fresh)
                {
                    seen.Add(fresh.ProductId);
                    added++;
                }
            }

            foreach (var row in _rows)
            {
                if (!seen.Contains(row.ProductId) && row.InCatalog)
                {
                    row.InCatalog = false;
                    missing++;
                }
            }

            if (stockAt is { } at)
                StockAt = at;
        }

        Changed?.Invoke();
        return (updated, added, missing);
    }

    // ------------------------------------------------------------------ списки и итоги

    /// <summary>Строки по фильтру, поиску (слова через пробел — все должны встретиться в названии/штрихкоде/артикуле) и категории.</summary>
    public List<RevisionRow> Filter(RevisionFilter filter = RevisionFilter.All, string? search = null, string? category = null)
    {
        var tokens = (search ?? "").Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cat = category?.Trim();
        var result = new List<RevisionRow>(_rows.Count);
        lock (_gate)
        {
            foreach (var r in _rows)
            {
                switch (filter)
                {
                    case RevisionFilter.Counted when !r.IsCounted:
                    case RevisionFilter.NotCounted when r.IsCounted:
                    case RevisionFilter.WithDifference when !r.HasDifference:
                        continue;
                }

                if (!string.IsNullOrEmpty(cat) && !string.Equals(r.Category, cat, StringComparison.OrdinalIgnoreCase))
                    continue;
                var ok = true;
                foreach (var t in tokens)
                {
                    if (!r.SearchKey.Contains(t, StringComparison.Ordinal))
                    {
                        ok = false;
                        break;
                    }
                }

                if (ok)
                    result.Add(r);
            }
        }

        return result;
    }

    public List<string> Categories()
    {
        lock (_gate)
            return _rows.Select(r => r.Category).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>2026-11-06 (В12, ЖП Н-3): счётчики «Всего / Посчитано / Не посчитано / С расхождением» только по выбранным позициям («Пересчёт дня»: 25 из 15 459).
    /// Деньги и акт это не меняет — они по-прежнему считаются по всей ревизии (<see cref="GetTotals"/>).</summary>
    public (int Total, int Counted, int NotCounted, int WithDifference) GetSubsetCounts(IReadOnlySet<string> ids)
    {
        int total = 0, counted = 0, withDiff = 0;
        lock (_gate)
        {
            foreach (var r in _rows)
            {
                if (!ids.Contains(r.ProductId))
                    continue;
                total++;
                if (!r.IsCounted)
                    continue;
                counted++;
                if (r.HasDifference)
                    withDiff++;
            }
        }
        return (total, counted, total - counted, withDiff);
    }

    /// <summary>Итоги для подвала и окна «Завершить ревизию». Один проход, миллисекунды на 15 000.</summary>
    public RevisionTotals GetTotals()
    {
        int counted = 0, withDiff = 0, readOnly = 0, noCost = 0;
        double shQ = 0, shS = 0, shC = 0, suQ = 0, suS = 0, suC = 0, shN = 0, suN = 0;
        lock (_gate)
        {
            foreach (var r in _rows)
            {
                if (r.IsReadOnly)
                    readOnly++;
                if (!r.IsCounted)
                    continue;
                counted++;
                if (!r.HasDifference)
                    continue;
                withDiff++;
                var d = r.Difference;
                if (!r.HasPurchase)
                    noCost++;
                if (d < 0)
                {
                    shQ += -d;
                    shS += -d * r.SalePrice;
                    shC += -d * r.PurchasePrice;
                    if (!r.HasPurchase)
                        shN += -d * r.SalePrice;
                }
                else
                {
                    suQ += d;
                    suS += d * r.SalePrice;
                    suC += d * r.PurchasePrice;
                    if (!r.HasPurchase)
                        suN += d * r.SalePrice;
                }
            }

            return new RevisionTotals(_rows.Count, counted, withDiff, _rows.Count - counted,
                Math.Round(shQ, 3), Math.Round(shS, 2), Math.Round(shC, 2),
                Math.Round(suQ, 3), Math.Round(suS, 2), Math.Round(suC, 2), readOnly,
                noCost, Math.Round(shN, 2), Math.Round(suN, 2));
        }
    }

    // ------------------------------------------------------------------ что уйдёт в акт

    /// <summary>Сколько отправить в акт по посчитанной строке: Факт + (учёт сейчас − учёт при вводе), не ниже 0, 2 знака.</summary>
    private (double Send, double Correction, RevisionWarningKind? Warn, double Raw) ComputeSend(RevisionRow r)
    {
        var correction = _salesCorrection && r.InCatalog ? Quantize(r.Expected - r.ExpectedAtCount) : 0;
        var raw = Quantize((r.Fact ?? 0) + correction);
        if (raw < 0)
            return (0, correction, RevisionWarningKind.NegativeToZero, raw);
        // 2026-12-23 (аудит №3 кассы, Б-5): остаток на сервере — 3 знака; raw уже квантован до 3 знаков — отправляем как есть (раньше 2 знака: 12,345 уходило как 12,35).
        var send = raw;
        return (send, correction, null, raw);
    }

    private static RevisionWarning MakeWarning(RevisionWarningKind kind, RevisionRow r, double raw, double send)
    {
        var n = r.Name;
        var text = kind switch
        {
            RevisionWarningKind.NegativeToZero => Tr.T(
                $"«{n}»: после поправки на продажи вышло меньше нуля — отправлено 0.",
                $"«{n}»: сатууга оңдоодон кийин нөлдөн аз чыкты — 0 жөнөтүлдү.",
                $"“{n}”: below zero after the sales adjustment — 0 sent.",
                $"“{n}”: satış düzeltmesinden sonra sıfırın altına düştü — 0 gönderildi.",
                $"«{n}»: sotuvlar tuzatishidan keyin noldan kam chiqdi — 0 yuborildi."),
            RevisionWarningKind.RoundedTo2 => Tr.T(
                $"«{n}»: {raw.ToString("0.###", Inv)} округлено до {send.ToString("0.##", Inv)} (сервер принимает 2 знака).",
                $"«{n}»: {raw.ToString("0.###", Inv)} {send.ToString("0.##", Inv)} чейин тегизделди (сервер 2 белги кабыл алат).",
                $"“{n}”: {raw.ToString("0.###", Inv)} rounded to {send.ToString("0.##", Inv)} (the server accepts 2 decimals).",
                $"“{n}”: {raw.ToString("0.###", Inv)} değeri {send.ToString("0.##", Inv)} olarak yuvarlandı (sunucu 2 ondalık kabul eder).",
                $"«{n}»: {raw.ToString("0.###", Inv)} {send.ToString("0.##", Inv)} gacha yaxlitlandi (server 2 xona qabul qiladi)."),
            _ => Tr.T(
                $"«{n}»: товара больше нет в каталоге — строка в акт не вошла.",
                $"«{n}»: товар каталогто калган жок — сап актыга кирген жок.",
                $"“{n}”: the product is no longer in the catalog — the line was left out of the document.",
                $"“{n}”: ürün artık katalogda yok — satır tutanağa girmedi.",
                $"«{n}»: mahsulot endi katalogda yo'q — qator aktga kirmadi."),
        };
        return new RevisionWarning(kind, r.ProductId, n, text);
    }

    /// <summary>Заранее посмотреть, что уйдёт в акт (окно итога): позиции, поправка на продажи, предупреждения. Ничего не меняет.</summary>
    public RevisionPreview Preview()
    {
        var p = new RevisionPreview();
        lock (_gate)
        {
            foreach (var r in _rows)
            {
                if (!r.IsCounted || r.IsReadOnly)
                    continue;
                if (!r.InCatalog)
                {
                    p.Skipped++;
                    p.Warnings.Add(MakeWarning(RevisionWarningKind.MissingProduct, r, 0, 0));
                    continue;
                }

                var (send, corr, warn, raw) = ComputeSend(r);
                if (Math.Abs(corr) > 0.0004)
                    p.SoldDuringCount++;
                if (warn is { } w)
                    p.Warnings.Add(MakeWarning(w, r, raw, send));
                p.Items.Add(new RevisionPlanItem(r, r.Fact ?? 0, corr, send));
            }
        }

        return p;
    }

    // ------------------------------------------------------------------ проведение

    private sealed class PlanPart
    {
        public List<string> Ids { get; set; } = new();
        public List<double> Sent { get; set; } = new();
        public string? SessionId { get; set; }
        public bool Applied { get; set; }
        public DateTime? CreatedAt { get; set; }
        public List<double>? ExpectedAtCreate { get; set; } // 2026-12-23 (аудит №3 кассы, п. 3)
        public bool Fixed { get; set; } // 2026-12-23: количества пересчитаны на разницу — не пересобирать из строк

        public static PlanPart FromDto(RevisionDraftPart d) => new()
        {
            Ids = d.Ids ?? new(),
            Sent = d.Sent ?? new(),
            SessionId = string.IsNullOrEmpty(d.SessionId) ? null : d.SessionId,
            Applied = d.Applied,
            CreatedAt = d.CreatedAt,
            ExpectedAtCreate = d.ExpectedAtCreate,
            Fixed = d.Fixed,
        };

        public RevisionDraftPart ToDto() => new()
        {
            Ids = new List<string>(Ids),
            Sent = new List<double>(Sent),
            SessionId = SessionId,
            Applied = Applied,
            CreatedAt = CreatedAt,
            ExpectedAtCreate = ExpectedAtCreate is null ? null : new List<double>(ExpectedAtCreate),
            Fixed = Fixed,
        };
    }

    /// <summary>2026-12-23 (аудит №3 кассы, п. 3): старый акт ждёт проведения дольше этого срока (или создан не сегодня) — перед проведением сверяем остатки с сервером.</summary>
    public static TimeSpan StaleActAge { get; set; } = TimeSpan.FromHours(4);

    /// <summary>2026-12-23: акт «старый» — создан не сегодня или раньше <see cref="StaleActAge"/>; без даты (черновик до обновления) — старый.</summary>
    public static bool IsStaleAct(DateTime? createdAt, DateTime now) =>
        createdAt is not { } at || at.Date != now.Date || now - at > StaleActAge;

    /// <summary>Проверка перед «Применить»: можно ли ещё передумать (ни один акт не проведён). Брошенные черновики актов на сервере остаются непроведёнными и ничего не меняют.</summary>
    public bool CanAbandonPosting
    {
        get
        {
            lock (_gate)
                return !_plan.Any(p => p.Applied) && _doneResult is null;
        }
    }

    /// <summary>Отказаться от начатой отправки (акты на сервере не проведены): пересчёт снова разблокируется.</summary>
    public bool AbandonPosting()
    {
        lock (_gate)
        {
            if (_plan.Any(p => p.Applied) || _doneResult is not null || IsApplying)
                return false;
            _plan.Clear();
        }

        ScheduleSave();
        return true;
    }

    /// <summary>
    /// «Применить»: акты по 500 строк, каждый — создать + провести (allow_negative: false). Безопасно к повтору:
    /// созданный акт запоминается в черновик сразу; повтор не создаёт его второй раз, а проверяет состояние (GetSessionAsync)
    /// и доводит проведение. Второй вызов, пока идёт первый, возвращает тот же результат. После Done — тот же результат без отправки.
    /// refreshCatalog — обновить каталог перед отправкой (вернуть свежие товары): нужно для поправки на продажи; сбой обновления
    /// останавливает «Применить» (со старым учётом поправка была бы неверной). Вызывается при каждом запуске, пока есть что создавать.
    /// ВАЖНО: после первого await работа идёт на фоновых потоках — события Changed и обратный вызов StockApplied приходят не с потока окна
    /// (окно переводит их на свой поток); IProgress<T> сам возвращается на поток, где создан.
    /// </summary>
    /// <param name="staleRefresh">2026-12-23 (аудит №3 кассы, п. 3): свежие остатки для сверки созданного, но не проведённого акта (если <paramref name="refreshCatalog"/> не задан).</param>
    /// <param name="confirmStale">2026-12-23: вопрос «за это время продано X — пересчитать?» (true — пересчитать на разницу / провести старый акт без сверки; false — остановить).
    /// Не задан — при расхождении отправка останавливается (старый акт молча не проводится).</param>
    public Task<RevisionApplyResult> ApplyAsync(
        IInventoryApiService api,
        Func<CancellationToken, Task<IReadOnlyList<CatalogProductTileVm>>>? refreshCatalog = null,
        IProgress<RevisionApplyProgress>? progress = null,
        CancellationToken ct = default,
        Func<CancellationToken, Task<IReadOnlyList<CatalogProductTileVm>>>? staleRefresh = null,
        Func<RevisionStaleActs, Task<bool>>? confirmStale = null)
    {
        lock (_gate)
        {
            if (_doneResult is { } done)
                return Task.FromResult(done);
            if (_applyTask is { IsCompleted: false } running)
                return running;
            return _applyTask = ApplyCoreAsync(api, refreshCatalog, progress, ct, staleRefresh ?? refreshCatalog, confirmStale);
        }
    }

    private async Task<RevisionApplyResult> ApplyCoreAsync(
        IInventoryApiService api,
        Func<CancellationToken, Task<IReadOnlyList<CatalogProductTileVm>>>? refreshCatalog,
        IProgress<RevisionApplyProgress>? progress,
        CancellationToken ct,
        Func<CancellationToken, Task<IReadOnlyList<CatalogProductTileVm>>>? staleRefresh = null,
        Func<RevisionStaleActs, Task<bool>>? confirmStale = null)
    {
        // Сразу вернуть управление вызывающему: замок _gate держится только на проверке «уже идёт», а refreshCatalog вызывается вне замка.
        await Task.Yield();
        var result = new RevisionApplyResult();
        try
        {
            // 0. 2026-12-23 (аудит №3 кассы, п. 3): созданный, но не проведённый акт (обрыв связи вчера вечером) нёс прежние абсолютные количества: утром «Применить» ставило 20
            // вместо 15 (5 продали за ночь). Теперь перед проведением такого акта — сверка остатков с сервером и вопрос «за это время продано X — пересчитать?».
            if (await CheckStaleActsAsync(api, staleRefresh, confirmStale, progress, ct).ConfigureAwait(false) is { } stopped)
            {
                result.Status = RevisionApplyStatus.Failed;
                result.ErrorMessage = stopped;
                lock (_gate)
                {
                    result.PartsApplied = _plan.Count(p => p.Applied);
                    result.PartsTotal = _plan.Count;
                }
                return result;
            }

            // 1. Свежий учёт — если есть что ещё создавать в акты (для уже созданных актов учёт не нужен).
            if (refreshCatalog is not null && HasUncreatedWork())
            {
                progress?.Report(new RevisionApplyProgress(0, 0, "refresh"));
                IReadOnlyList<CatalogProductTileVm> fresh;
                try
                {
                    fresh = await refreshCatalog(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result.Status = RevisionApplyStatus.Failed;
                    result.ErrorMessage = Tr.T($"Не удалось обновить остатки с сервера: {ex.Message}", $"Серверден калдыктарды жаңыртуу мүмкүн болгон жок: {ex.Message}",
                        $"Could not refresh stock from the server: {ex.Message}", $"Stoklar sunucudan güncellenemedi: {ex.Message}", $"Qoldiqlarni serverdan yangilab bo'lmadi: {ex.Message}");
                    return result;
                }

                RefreshExpected(fresh);
            }

            // 2. План: созданные части остаются как есть, остальное пересобирается из посчитанных строк.
            lock (_gate)
                ReconcilePlan();
            int total;
            lock (_gate)
                total = _plan.Count;
            result.PartsTotal = total;
            if (total == 0)
            {
                result.Status = RevisionApplyStatus.NothingToSend;
                return result;
            }

            // 3. Части по очереди.
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                PlanPart part;
                lock (_gate)
                    part = _plan[i];
                if (part.Applied)
                    continue;

                if (part.SessionId is null)
                {
                    progress?.Report(new RevisionApplyProgress(i + 1, total, "create"));
                    List<InventorySessionItem> items;
                    lock (_gate)
                        items = part.Fixed // 2026-12-23 (п. 3): пересчитано на разницу — как есть
                            ? part.Ids.Select((id, k) => new InventorySessionItem(id, k < part.Sent.Count ? part.Sent[k] : 0)).ToList()
                            : BuildPartItems(part, result.Warnings);
                    if (items.Count == 0)
                    {
                        lock (_gate)
                            part.Applied = true;
                        continue;
                    }

                    var note = Tr.T($"Ревизия из кассы {StartedAt:dd.MM.yyyy HH:mm} ({i + 1}/{total})", $"Кассадан ревизия {StartedAt:dd.MM.yyyy HH:mm} ({i + 1}/{total})",
                        $"Stocktake from the register {StartedAt:dd.MM.yyyy HH:mm} ({i + 1}/{total})", $"Kasadan sayım {StartedAt:dd.MM.yyyy HH:mm} ({i + 1}/{total})",
                        $"Kassadan inventarizatsiya {StartedAt:dd.MM.yyyy HH:mm} ({i + 1}/{total})");
                    // 2026-12-06: слепая ревизия — кто открыл расхождения и сколько позиций пересчитано после показа (короткая приписка, входит и в запасное примечание).
                    if (BlindApprovedBy is not null && RevisionBlindRules.NoteSuffix(BlindApprovedBy, RecountedAfterReveal()) is { Length: > 0 } blindNote)
                        note += ". " + blindNote;
                    var baseNote = note;
                    // 2026-11-05 (функция 9): причины расхождений этой части — в примечание акта (без причин примечание прежнее).
                    if (DifferenceReasons.Count > 0)
                    {
                        string suffix;
                        lock (_gate)
                            suffix = CycleCountReasons.NoteSuffix(items.Select(it => (it.ProductId, _byId.TryGetValue(it.ProductId, out var rr) ? rr : null))
                                .Where(x => x.Item2 is not null && DifferenceReasons.ContainsKey(x.ProductId))
                                .Select(x => (x.Item2!.Name, x.Item2.Difference, (string?)DifferenceReasons[x.ProductId])), maxLength: 150); // 2026-11-05 (ревью п. 16): короче — предел поля примечания на сервере не подтверждён
                        if (suffix.Length > 0)
                            note += ". " + suffix;
                    }
                    string? sessionId;
                    try
                    {
                        sessionId = await api.CreateSessionAsync(note, items, ct).ConfigureAwait(false);
                    }
                    catch (ApiException ex) when (ex.StatusCode == 400 && note != baseNote)
                    {
                        // 2026-11-05 (ревью волн 0–3, п. 16): сервер мог отклонить длинное примечание — создаём акт с прежним коротким (причины остаются в кассе).
                        PosLogger.Log($"Ревизия: примечание с причинами отклонено сервером (400) — акт создаётся без причин.", "WARNING");
                        sessionId = await api.CreateSessionAsync(baseNote, items, ct).ConfigureAwait(false);
                    }
                    if (string.IsNullOrWhiteSpace(sessionId))
                    {
                        result.Status = RevisionApplyStatus.Failed;
                        result.ErrorMessage = Tr.T("Не удалось создать акт ревизии на сервере.", "Серверде ревизия актысын түзүү мүмкүн болгон жок.", "Could not create the stocktake document on the server.", "Sunucuda sayım tutanağı oluşturulamadı.", "Serverda inventarizatsiya aktini yaratib bo'lmadi.");
                        return result;
                    }

                    lock (_gate)
                    {
                        part.SessionId = sessionId;
                        part.CreatedAt = DateTime.Now;
                    }

                    // Номер акта — на диск сразу (до проведения): обрыв после этого места не создаст второй акт.
                    await SaveDraftAsync().ConfigureAwait(false);
                }
                else
                {
                    progress?.Report(new RevisionApplyProgress(i + 1, total, "check"));
                }

                if (!await IsAppliedAsync(api, part.SessionId!, ct).ConfigureAwait(false))
                {
                    progress?.Report(new RevisionApplyProgress(i + 1, total, "apply"));
                    try
                    {
                        await api.ApplySessionAsync(part.SessionId!, allowNegative: false, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Прошлое проведение могло дойти без ответа: смотрим состояние акта (как мобилка).
                        if (!await IsAppliedAsync(api, part.SessionId!, ct).ConfigureAwait(false) && !LooksAlreadyApplied(ex))
                            throw;
                    }
                }

                List<(string Id, double Qty)> posted;
                lock (_gate)
                {
                    part.Applied = true;
                    posted = part.Ids.Select((id, k) => (id, k < part.Sent.Count ? part.Sent[k] : 0)).ToList();
                }

                result.PartsApplied++;
                result.SentRows += posted.Count;
                if (StockApplied is { } onStock)
                {
                    foreach (var (id, qty) in posted)
                    {
                        try
                        {
                            onStock(id, qty);
                        }
                        catch (Exception ex)
                        {
                            PosLogger.Log($"Ревизия: остаток {id} в каталоге не обновлён ({ex.Message}).", "WARNING");
                        }
                    }
                }

                await SaveDraftAsync().ConfigureAwait(false);
            }

            // 4. Всё проведено: локальный акт, черновик убрать.
            lock (_gate)
            {
                result.SessionIds = _plan.Where(p => p.SessionId is not null).Select(p => p.SessionId!).ToList();
                result.PartsApplied = _plan.Count(p => p.Applied);
                result.SentRows = _plan.Sum(p => p.Ids.Count);
            }

            result.SoldDuringCount = Preview().SoldDuringCount;
            result.Status = RevisionApplyStatus.Done;
            _doneResult = result;
            RevisionActRecord act;
            lock (_gate)
                act = BuildAct();
            result.ActFile = await Task.Run(() => RevisionActStore.Save(act)).ConfigureAwait(false);
            lock (_gate)
                _closed = true;
            await Task.Run(RevisionDraftStore.Delete).ConfigureAwait(false);
            Changed?.Invoke();
            return result;
        }
        catch (Exception ex)
        {
            // Остановились: прогресс в черновике, повтор ApplyAsync продолжит.
            result.Status = RevisionApplyStatus.Failed;
            result.ErrorMessage = ex is OperationCanceledException
                ? Tr.T("Отправка остановлена.", "Жөнөтүү токтотулду.", "Sending stopped.", "Gönderim durduruldu.", "Yuborish to'xtatildi.")
                : ex.Message;
            PosLogger.Log($"Ревизия: отправка остановилась на части {result.PartsApplied + 1}: {ex.GetType().Name}: {ex.Message}", "WARNING");
            try
            {
                await SaveDraftAsync().ConfigureAwait(false);
            }
            catch
            {
                // черновик не записался — уже залогировано в RevisionDraftStore
            }

            lock (_gate)
            {
                result.SessionIds = _plan.Where(p => p.SessionId is not null).Select(p => p.SessionId!).ToList();
                result.PartsApplied = _plan.Count(p => p.Applied);
                result.PartsTotal = _plan.Count;
            }

            return result;
        }
    }

    /// <summary>Есть посчитанные строки, которых нет ни в одном созданном акте.</summary>
    private bool HasUncreatedWork()
    {
        lock (_gate)
        {
            var posted = new HashSet<string>(_plan.Where(p => p.SessionId is not null).SelectMany(p => p.Ids), StringComparer.OrdinalIgnoreCase);
            return _rows.Any(r => r.IsCounted && !r.IsReadOnly && r.InCatalog && !posted.Contains(r.ProductId));
        }
    }

    /// <summary>Под _gate. Созданные акты не трогаем; остальное (и новые посчитанные строки) раскладываем заново по ChunkSize.</summary>
    private void ReconcilePlan()
    {
        var kept = _plan.Where(p => p.SessionId is not null || p.Applied || p.Fixed).ToList(); // 2026-12-23: + пересчитанные на разницу
        var posted = new HashSet<string>(kept.SelectMany(p => p.Ids), StringComparer.OrdinalIgnoreCase);
        var pending = _rows.Where(r => r.IsCounted && !r.IsReadOnly && r.InCatalog && !posted.Contains(r.ProductId)).Select(r => r.ProductId).ToList();
        _plan.Clear();
        _plan.AddRange(kept);
        for (var i = 0; i < pending.Count; i += ChunkSize)
            _plan.Add(new PlanPart { Ids = pending.Skip(i).Take(ChunkSize).ToList() });
    }

    /// <summary>Под _gate. Количества по текущему учёту (для ещё не созданной части) — запоминаем в части.</summary>
    private List<InventorySessionItem> BuildPartItems(PlanPart part, List<RevisionWarning> warnings)
    {
        var items = new List<InventorySessionItem>(part.Ids.Count);
        var ids = new List<string>(part.Ids.Count);
        var sent = new List<double>(part.Ids.Count);
        foreach (var id in part.Ids)
        {
            if (!_byId.TryGetValue(id, out var r) || !r.IsCounted || !r.InCatalog)
                continue;
            var (send, _, warn, raw) = ComputeSend(r);
            if (warn is { } w)
                warnings.Add(MakeWarning(w, r, raw, send));
            items.Add(new InventorySessionItem(id, send));
            ids.Add(id);
            sent.Add(send);
        }

        part.Ids = ids;
        part.Sent = sent;
        part.ExpectedAtCreate = ids.Select(id => _byId[id].Expected).ToList(); // 2026-12-23 (п. 3): учёт в момент создания акта
        return items;
    }

    /// <summary>2026-12-23 (аудит №3 кассы, п. 3): перед проведением созданного, но не проведённого акта — сверка остатков с сервером. null — можно продолжать;
    /// иначе текст остановки. Расхождение (продажи/приход после создания акта) или старый акт без учёта на момент создания — вопрос <paramref name="confirm"/>:
    /// «пересчитать» — количества части сдвигаются на разницу (старый акт остаётся непроведённым черновиком на сервере, создаётся новый), «остановить» — ничего не проводится.</summary>
    private async Task<string?> CheckStaleActsAsync(
        IInventoryApiService api,
        Func<CancellationToken, Task<IReadOnlyList<CatalogProductTileVm>>>? fresh,
        Func<RevisionStaleActs, Task<bool>>? confirm,
        IProgress<RevisionApplyProgress>? progress,
        CancellationToken ct)
    {
        List<PlanPart> waiting;
        lock (_gate)
            waiting = _plan.Where(p => p.SessionId is not null && !p.Applied).ToList();
        if (waiting.Count == 0)
            return null;
        var open = new List<PlanPart>();
        // 2026-12-23 (аудит №4 кассы, п. 3, Б-3): «провести» могло дойти без ответа. Если состояние акта не узнать (запрос упал и повтор тоже), а каталог обновился, касса видела
        // «продано X» и предлагала «Пересчитать» — второй акт применял расхождение ещё раз (учёт 20, факт 15 → 10). Теперь сначала исход: повтор запроса состояния,
        // не узнали — остановка «исход неизвестен, не проводите повторно», без вопроса о пересчёте.
        foreach (var p in waiting)
        {
            var state = await AppliedStateAsync(api, p.SessionId!, ct).ConfigureAwait(false);
            if (state is null)
            {
                PosLogger.Log($"Ревизия: состояние акта {p.SessionId} не получено и после повтора — исход прошлого «провести» неизвестен, ничего не проводим и не пересчитываем.", "WARNING");
                return Tr.T("Не удалось узнать у сервера, проведён ли прошлый акт ревизии: связь прервалась. Исход неизвестен — не проводите и не пересчитывайте ревизию повторно. Дождитесь связи и нажмите ещё раз: касса сначала проверит прошлый акт.",
                    "Мурунку ревизия актысы өткөрүлдүбү, серверден билүү мүмкүн болгон жок: байланыш үзүлдү. Натыйжасы белгисиз — ревизияны кайра өткөрбөңүз жана кайра эсептебеңиз. Байланышты күтүп, дагы басыңыз: касса адегенде мурунку актыны текшерет.",
                    "Could not find out from the server whether the previous stocktake document was posted: the connection was lost. The outcome is unknown — do not post or recount the stocktake again. Wait for the connection and press again: the till will check the previous document first.",
                    "Önceki sayım tutanağının işlenip işlenmediği sunucudan öğrenilemedi: bağlantı koptu. Sonuç bilinmiyor — sayımı tekrar işlemeyin ve yeniden hesaplamayın. Bağlantıyı bekleyip tekrar basın: kasa önce önceki tutanağı kontrol edecek.",
                    "Oldingi inventarizatsiya akti o'tkazilganini serverdan bilib bo'lmadi: aloqa uzildi. Natija noma'lum — inventarizatsiyani qayta o'tkazmang va qayta hisoblamang. Aloqani kutib, yana bosing: kassa avval oldingi aktni tekshiradi.");
            }
            if (state == false)
                open.Add(p); // проведённый без ответа — довести как есть (ниже отметится «проведён»)
        }
        if (open.Count == 0)
            return null;
        var now = DateTime.Now;
        var oldest = open.Select(p => p.CreatedAt).OrderBy(d => d ?? DateTime.MinValue).First();
        var aged = open.Any(p => IsStaleAct(p.CreatedAt, now));
        if (fresh is null)
        {
            if (!aged)
                return null; // свежий акт (минуты назад), сверять не с чем — как раньше
            PosLogger.Log("Ревизия: старый акт без сверки остатков не проводится (нет обновления каталога).", "WARNING");
            return Tr.T("Акт ревизии создан давно — перед проведением нужно сверить остатки с сервером. Откройте ревизию заново и повторите.",
                "Ревизия актысы көптөн бери түзүлгөн — өткөрүүдөн мурун калдыктарды сервер менен салыштыруу керек. Ревизияны кайра ачып, кайталаңыз.",
                "The stocktake document was created long ago — the stock must be checked against the server before posting. Reopen the stocktake and retry.",
                "Sayım tutanağı uzun zaman önce oluşturuldu — işlemeden önce stoklar sunucuyla karşılaştırılmalı. Sayımı yeniden açıp tekrar deneyin.",
                "Inventarizatsiya akti ancha oldin yaratilgan — o'tkazishdan oldin qoldiqlarni server bilan solishtirish kerak. Inventarizatsiyani qayta ochib, takrorlang.");
        }
        progress?.Report(new RevisionApplyProgress(0, 0, "refresh"));
        IReadOnlyList<CatalogProductTileVm> list;
        try
        {
            list = await fresh(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Ревизия: сверка старого акта с сервером не удалась ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return Tr.T("Не удалось сверить остатки с сервером перед проведением акта — ничего не проведено. Повторите, когда будет связь.",
                "Актыны өткөрүүдөн мурун калдыктарды сервер менен салыштыруу мүмкүн болгон жок — эч нерсе өткөрүлгөн жок. Байланыш болгондо кайталаңыз.",
                "Could not check the stock against the server before posting — nothing was posted. Retry when there is a connection.",
                "Tutanak işlenmeden önce stoklar sunucuyla karşılaştırılamadı — hiçbir şey işlenmedi. Bağlantı olunca tekrar deneyin.",
                "Aktni o'tkazishdan oldin qoldiqlarni server bilan solishtirib bo'lmadi — hech narsa o'tkazilmadi. Aloqa bo'lganda takrorlang.");
        }
        var byId = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in list)
            if (!string.IsNullOrWhiteSpace(t.Id))
                byId[t.Id] = t.Quantity;
        int changed = 0;
        double sold = 0, added = 0;
        var legacy = false;
        lock (_gate)
        {
            foreach (var p in open)
            {
                if (p.ExpectedAtCreate is not { } was || was.Count != p.Ids.Count)
                {
                    legacy = true;
                    continue;
                }
                for (var k = 0; k < p.Ids.Count; k++)
                {
                    if (!byId.TryGetValue(p.Ids[k], out var q))
                        continue;
                    var d = Quantize(q - was[k]);
                    if (Math.Abs(d) <= 0.0004)
                        continue;
                    changed++;
                    if (d < 0)
                        sold += -d;
                    else
                        added += d;
                }
            }
        }
        if (changed == 0 && !(legacy && aged))
            return null;
        var info = new RevisionStaleActs(oldest, changed, Quantize(sold), Quantize(added), CanRecount: !legacy || changed > 0);
        PosLogger.Log($"Ревизия: акт от {oldest:dd.MM HH:mm} не проведён; с тех пор изменилось позиций {changed} (продано {sold:0.###}, пришло {added:0.###}){(legacy ? ", часть актов без учёта на момент создания" : "")} — вопрос кассиру.", "WARNING");
        var go = false;
        if (confirm is not null)
        {
            try
            {
                go = await confirm(info).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Ревизия: вопрос о старом акте не показан ({ex.GetType().Name}) — отправка остановлена.", "WARNING");
            }
        }
        if (!go)
            return Tr.T("Отправка остановлена: остатки изменились после создания акта. Ничего не проведено.",
                "Жөнөтүү токтотулду: акт түзүлгөндөн кийин калдыктар өзгөрдү. Эч нерсе өткөрүлгөн жок.",
                "Sending stopped: the stock changed after the document was created. Nothing was posted.",
                "Gönderim durduruldu: tutanak oluşturulduktan sonra stoklar değişti. Hiçbir şey işlenmedi.",
                "Yuborish to'xtatildi: akt yaratilgandan keyin qoldiqlar o'zgardi. Hech narsa o'tkazilmadi.");
        lock (_gate)
        {
            foreach (var p in open)
            {
                if (p.ExpectedAtCreate is not { } was || was.Count != p.Ids.Count)
                {
                    PosLogger.Log($"Ревизия: старый акт {p.SessionId} без учёта на момент создания — проводится как есть по решению кассира.", "WARNING");
                    continue;
                }
                var moved = false;
                for (var k = 0; k < p.Ids.Count; k++)
                {
                    if (!byId.TryGetValue(p.Ids[k], out var q) || k >= p.Sent.Count)
                        continue;
                    var d = Quantize(q - was[k]);
                    if (Math.Abs(d) <= 0.0004)
                        continue;
                    p.Sent[k] = Math.Max(0, Quantize(p.Sent[k] + d)); // факт + то, что ушло/пришло после создания акта
                    was[k] = q;
                    moved = true;
                }
                if (!moved)
                    continue;
                PosLogger.Log($"Ревизия: акт {p.SessionId} пересчитан на разницу — старый остаётся непроведённым черновиком на сервере, создаётся новый.", "WARNING");
                p.SessionId = null;
                p.CreatedAt = null;
                p.Fixed = true;
            }
        }
        await SaveDraftAsync().ConfigureAwait(false);
        return null;
    }

    private static async Task<bool> IsAppliedAsync(IInventoryApiService api, string sessionId, CancellationToken ct)
    {
        try
        {
            var info = await api.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
            return info?.IsApplied == true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Состояние неизвестно — считаем «не проведён» и пробуем провести (повторное проведение сервер отклонит).
            PosLogger.Log($"Ревизия: состояние акта {sessionId} не получено ({ex.Message}).", "WARNING");
            return false;
        }
    }

    /// <summary>2026-12-23 (аудит №4, п. 3): проведён ли акт — true/false, null — не узнали (запрос упал дважды подряд).</summary>
    private static async Task<bool?> AppliedStateAsync(IInventoryApiService api, string sessionId, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var info = await api.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
                return info?.IsApplied == true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Ревизия: состояние акта {sessionId} не получено (попытка {attempt}: {ex.Message}).", "WARNING");
                if (attempt == 1)
                    await Task.Delay(TimeSpan.FromMilliseconds(400), ct).ConfigureAwait(false);
            }
        }
        return null;
    }

    private static bool LooksAlreadyApplied(Exception ex) =>
        ex is ApiException && (ex.Message.Contains("уже провед", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("already applied", StringComparison.OrdinalIgnoreCase));

    private RevisionActRecord BuildAct()
    {
        var sentById = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _plan)
            for (var k = 0; k < p.Ids.Count; k++)
                sentById[p.Ids[k]] = k < p.Sent.Count ? p.Sent[k] : 0;

        var act = new RevisionActRecord
        {
            Id = Id,
            StartedAt = StartedAt,
            FinishedAt = DateTime.Now,
            StockAt = StockAt,
            UserName = UserName,
            SalesCorrection = _salesCorrection,
            SessionIds = _plan.Where(p => p.SessionId is not null).Select(p => p.SessionId!).ToList(),
        };
        foreach (var r in _rows)
        {
            act.Rows.Add(new RevisionActRow
            {
                ProductId = r.ProductId,
                Name = r.Name,
                Barcode = r.Barcode,
                Unit = r.Unit,
                Expected = r.ExpectedAtCount,
                Fact = r.Fact,
                Written = r.IsCounted && sentById.TryGetValue(r.ProductId, out var w) ? w : null,
                SalePrice = r.SalePrice,
                PurchasePrice = r.PurchasePrice,
                CountedAt = r.CountedAt,
            });
        }

        return act;
    }

    /// <summary>Обновить остаток товара в каталоге кассы и в её базе — теми же сервисами, что WarehouseViewModel.ApplyCountedStock (для StockApplied).</summary>
    public static void ApplyToLocalCatalog(string productId, double quantity)
    {
        var vm = CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, productId, StringComparison.OrdinalIgnoreCase));
        if (vm is null)
            return;
        StockSyncService.ApplyQuantityToTileOnUi(vm, quantity, vm.MustWeigh);
        CatalogCacheService.PersistProductStock(productId, quantity, vm.MustWeigh);
    }

    // ------------------------------------------------------------------ черновик

    /// <summary>Снимок для записи (только посчитанные строки + план); создаётся на потоке окна за миллисекунды.</summary>
    private RevisionDraftDto Snapshot()
    {
        var dto = new RevisionDraftDto
        {
            Id = Id,
            CompanyId = RevisionDraftStore.CurrentCompany,
            User = UserName,
            StartedAt = StartedAt,
            StockAt = StockAt,
            SavedAt = DateTime.Now,
            SalesCorrection = _salesCorrection,
            Seq = RevisionDraftStore.NextSeq(),
        };
        dto.Counts.Capacity = _counted;
        foreach (var r in _rows)
            if (r.Fact is { } f)
                dto.Counts.Add(new RevisionDraftCount { P = r.ProductId, F = f, E = r.ExpectedAtCount, T = r.CountedAt });
        if (_plan.Count > 0)
            dto.Plan = _plan.Select(p => p.ToDto()).ToList();
        return dto;
    }

    private async void ScheduleSave()
    {
        if (!PersistDraft)
            return;
        var version = ++_saveVersion;
        try
        {
            await Task.Delay(600).ConfigureAwait(true);
            if (version == _saveVersion)
                await SaveDraftAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Ревизия: черновик не записан ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Записать черновик сейчас: снимок под замком, запись файла — на пуле потоков.</summary>
    public Task SaveDraftAsync()
    {
        if (!PersistDraft)
            return Task.CompletedTask;
        RevisionDraftDto? snap;
        lock (_gate)
        {
            if (_closed && _doneResult is null)
                return Task.CompletedTask;
            snap = _doneResult is null ? (_counted == 0 && _plan.Count == 0 ? null : Snapshot()) : null;
        }

        return snap is null ? Task.Run(RevisionDraftStore.Delete) : Task.Run(() => RevisionDraftStore.Save(snap));
    }

    /// <summary>Записать черновик синхронно (закрытие окна).</summary>
    public void SaveDraftNow()
    {
        if (!PersistDraft)
            return;
        RevisionDraftDto? snap;
        lock (_gate)
        {
            if (_closed || _doneResult is not null)
                return;
            snap = _counted == 0 && _plan.Count == 0 ? null : Snapshot();
        }

        if (snap is null)
            RevisionDraftStore.Delete();
        else
            RevisionDraftStore.Save(snap);
    }

    /// <summary>Бросить ревизию («Начать заново»): черновик удаляется. Нельзя, если акты уже созданы на сервере.</summary>
    public bool Discard()
    {
        lock (_gate)
        {
            if (_plan.Any(p => p.SessionId is not null) && _doneResult is null)
                return false;
            _closed = true;
        }

        RevisionDraftStore.Delete();
        return true;
    }
}
