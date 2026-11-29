using System.Text.Json;
using System.Text.Json.Serialization;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся»): сохранённая на этом компьютере копия списка поставщиков компании (со всеми реквизитами)
/// и их последних сводок (долг, предоплата, просрочка, ближайший срок, последняя закупка). Без связи окно «Поставщики» и выбор поставщика в приёмке/закупках работают
/// по этой копии, а когда сеть вернётся — обновляются с сервера (<see cref="SuppliersLoadPolicy"/>). Сервер — истина: копия только запасной вариант с меткой времени.
/// Файл <c>suppliers-snapshot.json</c> (отдельный от прежнего <c>suppliers-cache.json</c> приёмки, который по-прежнему ведёт PurchaseReceivingService): формат
/// расширяемый (Version, неизвестные поля игнорируются), запись атомарная с копией .bak (AtomicFile), привязан к компании (чужая компания копию не видит, при смене
/// компании файл уносится в карантин — CompanyStoreRegistry). Файла нет — всё как раньше (читается только прежний suppliers-cache.json, если он есть).</summary>
public static class SuppliersSnapshotStore
{
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Только для проверок: другой путь файла (null — настоящий в папке данных).</summary>
    internal static string? PathOverride { get; set; }

    public static string FilePath => PathOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "suppliers-snapshot.json");

    // ------------------------------------------------------------------ формат файла (отдельные классы: формат не зависит от записей SupplierInfo/SupplierSummary)

    private sealed class FileModel
    {
        public int Version { get; set; } = CurrentVersion;
        public string CompanyId { get; set; } = "";
        public DateTimeOffset SavedAt { get; set; }
        public List<SupplierRow> Items { get; set; } = new();
        /// <summary>Когда сводки (долги) получены с сервера; null — сводок нет.</summary>
        public DateTimeOffset? SummariesAt { get; set; }
        public List<SummaryRow> Summaries { get; set; } = new();
    }

    private sealed class SupplierRow
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";
        public string Llc { get; set; } = "";
        public string Inn { get; set; } = "";
        public string Okpo { get; set; } = "";
        public string Score { get; set; } = "";
        public string Bik { get; set; } = "";
        public string Address { get; set; } = "";
        public DateTime? CreatedAt { get; set; }
    }

    private sealed class SummaryRow
    {
        public string SupplierId { get; set; } = "";
        public double Debt { get; set; }
        public double Prepayment { get; set; }
        public double Overdue { get; set; }
        public DateTime? NextDue { get; set; }
        public double NextDueAmount { get; set; }
        public DateTime? LastPurchase { get; set; }
    }

    // ------------------------------------------------------------------ чтение

    /// <summary>Сохранённая копия этой компании; null — копии нет (или она чужой компании / нечитаема). Нет нового файла — берётся прежний suppliers-cache.json приёмки
    /// (<see cref="SuppliersSnapshot.FromLegacy"/>): клиенты, у которых он уже есть, видят список без связи сразу после обновления.</summary>
    public static SuppliersSnapshot? Load()
    {
        try
        {
            var file = ReadFile();
            if (file is { Items.Count: > 0 } && SameCompany(file.CompanyId))
                return ToSnapshot(file);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Поставщики: сохранённая копия списка не прочитана ({ex.Message}).", "WARNING");
        }
        return LoadLegacy();
    }

    private static FileModel? ReadFile()
    {
        var text = AtomicFile.ReadAllText(FilePath); // битый файл → .bad, данные из .bak; файла нет — null
        if (text is null)
            return null;
        try
        {
            return JsonSerializer.Deserialize<FileModel>(text, Json);
        }
        catch (JsonException ex)
        {
            PosLogger.Log($"Поставщики: сохранённая копия списка повреждена ({ex.Message}) — читаю прежнюю память приёмки.", "WARNING");
            return null;
        }
    }

    private static SuppliersSnapshot ToSnapshot(FileModel file)
    {
        var items = file.Items.Where(r => !string.IsNullOrWhiteSpace(r.Id) && !string.IsNullOrWhiteSpace(r.Name))
            .Select(r => new SupplierInfo(r.Id, r.Name, r.Phone ?? "", r.Email ?? "", r.Llc ?? "", r.Inn ?? "", r.Okpo ?? "", r.Score ?? "", r.Bik ?? "", r.Address ?? "", r.CreatedAt))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var byId = items.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var summaries = new Dictionary<string, SupplierSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in file.Summaries)
            if (byId.TryGetValue(r.SupplierId ?? "", out var info))
                summaries[info.Id] = new SupplierSummary(info, r.Debt, r.Prepayment, r.Overdue, r.NextDue, r.NextDueAmount, r.LastPurchase, Loaded: true);
        return new SuppliersSnapshot(items, file.SavedAt, summaries, file.SummariesAt, FromLegacy: false);
    }

    /// <summary>Прежняя память приёмки (Id, название, ИНН, телефон): время — по файлу, сводок нет.</summary>
    private static SuppliersSnapshot? LoadLegacy()
    {
        try
        {
            if (PurchaseReceivingService.CachedSuppliers() is not { Count: > 0 } legacy)
                return null;
            var at = File.Exists(PurchaseReceivingService.SuppliersCachePath) ? new DateTimeOffset(File.GetLastWriteTime(PurchaseReceivingService.SuppliersCachePath)) : DateTimeOffset.Now;
            var items = legacy.Select(s => new SupplierInfo(s.Id, s.Name, s.Phone ?? "", "", "", s.Inn ?? "", "", "", "", "", null))
                .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return new SuppliersSnapshot(items, at, new Dictionary<string, SupplierSummary>(StringComparer.OrdinalIgnoreCase), null, FromLegacy: true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Поставщики: прежняя память приёмки не прочитана ({ex.Message}).", "WARNING");
            return null;
        }
    }

    private static bool SameCompany(string? fileCompany)
    {
        var company = PurchaseReceivingService.CurrentCompanyId();
        return string.IsNullOrEmpty(fileCompany) || company.Length == 0 || string.Equals(fileCompany, company, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ запись

    /// <summary>Успешно полученный с сервера список поставщиков — в копию (сводки долгов сохраняются). Пустой список копию не затирает (сбой ответа не должен стереть
    /// хорошую копию). Любая ошибка записи — только в журнал: окно работает и без копии.</summary>
    public static void SaveList(IReadOnlyCollection<SupplierInfo> items)
    {
        if (items.Count == 0)
            return;
        try
        {
            AtomicFile.Update(FilePath, current =>
            {
                var old = Parse(current);
                var keep = old is not null && SameCompany(old.CompanyId) ? old : null;
                var ids = new HashSet<string>(items.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
                var file = new FileModel
                {
                    CompanyId = PurchaseReceivingService.CurrentCompanyId(),
                    SavedAt = DateTimeOffset.Now,
                    Items = items.Select(ToRow).ToList(),
                    SummariesAt = keep?.SummariesAt,
                    Summaries = keep?.Summaries.Where(r => ids.Contains(r.SupplierId)).ToList() ?? new List<SummaryRow>(),
                };
                return JsonSerializer.Serialize(file, Json);
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Поставщики: список не сохранён на диск ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Сводки долгов, полученные с сервера (только <c>Loaded</c>): в копию по id поставщика; сводки остальных остаются прежними.</summary>
    public static void SaveSummaries(IEnumerable<SupplierSummary> summaries)
    {
        var loaded = summaries.Where(s => s.Loaded && !string.IsNullOrWhiteSpace(s.Info.Id)).GroupBy(s => s.Info.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
        if (loaded.Count == 0)
            return;
        try
        {
            AtomicFile.Update(FilePath, current =>
            {
                var old = Parse(current);
                var keep = old is not null && SameCompany(old.CompanyId) ? old : null;
                var file = keep ?? new FileModel { CompanyId = PurchaseReceivingService.CurrentCompanyId(), SavedAt = DateTimeOffset.Now };
                // Список в копии ещё не записан (первая загрузка шла другим путём) — он берётся из самих сводок.
                var known = new HashSet<string>(file.Items.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
                foreach (var s in loaded.Where(s => known.Add(s.Info.Id)))
                    file.Items.Add(ToRow(s.Info));
                var byId = file.Summaries.GroupBy(r => r.SupplierId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
                foreach (var s in loaded)
                    byId[s.Info.Id] = new SummaryRow
                    {
                        SupplierId = s.Info.Id, Debt = s.Debt, Prepayment = s.Prepayment, Overdue = s.Overdue,
                        NextDue = s.NextDue, NextDueAmount = s.NextDueAmount, LastPurchase = s.LastPurchase,
                    };
                file.Summaries = byId.Values.ToList();
                file.SummariesAt = DateTimeOffset.Now;
                return JsonSerializer.Serialize(file, Json);
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Поставщики: сводки долгов не сохранены на диск ({ex.Message}).", "WARNING");
        }
    }

    private static FileModel? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            return JsonSerializer.Deserialize<FileModel>(text, Json);
        }
        catch (JsonException)
        {
            return null; // нечитаемое — перезаписывается целиком (прежняя копия остаётся в .bak)
        }
    }

    private static SupplierRow ToRow(SupplierInfo s) => new()
    {
        Id = s.Id, Name = s.Name, Phone = s.Phone, Email = s.Email, Llc = s.Llc, Inn = s.Inn, Okpo = s.Okpo, Score = s.Score, Bik = s.Bik, Address = s.Address, CreatedAt = s.CreatedAt,
    };

    /// <summary>Только для проверок: убрать копию и прежнюю память приёмки (файлы и .bak) — тест начинает «с нуля».</summary>
    internal static void ResetForTests()
    {
        foreach (var path in new[] { FilePath, PurchaseReceivingService.SuppliersCachePath })
            foreach (var file in new[] { path, path + ".bak", path + ".bad" })
                try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { /* занят — не мешает проверке */ }
    }
}

/// <summary>2026-11-28: сохранённая копия списка поставщиков. <see cref="SavedAt"/> — когда список получен с сервера; <see cref="Summaries"/> — сводки долгов по id поставщика
/// (на время <see cref="SummariesAt"/>; пусто, если их не получали); <see cref="FromLegacy"/> — копия собрана из прежней памяти приёмки (без реквизитов и сводок).</summary>
public sealed record SuppliersSnapshot(IReadOnlyList<SupplierInfo> Items, DateTimeOffset SavedAt, IReadOnlyDictionary<string, SupplierSummary> Summaries,
    DateTimeOffset? SummariesAt, bool FromLegacy);
