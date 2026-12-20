using System.Text.Json;
using NurMarketKassa.Models;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>2026-12-12: хранилище журнала туш. Сейчас — локальный файл (<see cref="LocalCarcassStore"/>, решение владельца «сначала локально, без изменения схемы базы»);
/// когда сервер заведёт туши, подключается вторая реализация этого же интерфейса, остальной код не меняется.</summary>
public interface ICarcassStore
{
    /// <summary>Туши текущей компании.</summary>
    IReadOnlyList<CarcassDoc> Load();

    /// <summary>Записать тушу (тот же <see cref="CarcassDoc.Id"/> — обновляется). false — не записалась.</summary>
    bool Save(CarcassDoc doc);

    bool Delete(string id);

    /// <summary>Следующий номер «Туша №N» в этой компании.</summary>
    int NextNumber();
}

/// <summary>Журнал туш в JSON-файле <c>carcasses.json</c> рядом с журналом закупок (<see cref="PurchasesStore.StorageDir"/>, через AppPaths): общий для кассы и программы владельца на этом ПК.
/// Запись атомарная и под межпроцессным замком (<see cref="AtomicFile.Update"/>); файл не читается — туши не пропадают молча: чтение даёт пустой список и запись в журнал программы,
/// а перезапись при нечитаемом файле не делается. Строки — с компанией (как в журнале закупок).</summary>
public sealed class LocalCarcassStore : ICarcassStore
{
    private readonly string? _path;

    public LocalCarcassStore(string? path = null) => _path = path;

    private string FilePath => _path ?? Path.Combine(PurchasesStore.StorageDir, "carcasses.json");

    private static string Company => PurchasesStore.CurrentCompany;

    private static bool Mine(CarcassDoc d) => d.CompanyId.Length == 0 || Company.Length == 0 || string.Equals(d.CompanyId, Company, StringComparison.OrdinalIgnoreCase);

    private static List<CarcassDoc> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new List<CarcassDoc>();
        try
        {
            return JsonSerializer.Deserialize<List<CarcassDoc>>(text) ?? new List<CarcassDoc>();
        }
        catch (JsonException ex)
        {
            PosLogger.Log($"Туши: журнал не разобран ({ex.Message}).", "WARNING");
            throw;
        }
    }

    public IReadOnlyList<CarcassDoc> Load()
    {
        try
        {
            var read = AtomicFile.TryRead(FilePath, attempts: 3, pauseMs: 100);
            return Parse(read.Text).Where(Mine).OrderByDescending(d => d.Arrived).ThenByDescending(d => d.Number).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Туши: журнал не прочитан ({ex.GetType().Name}).", "WARNING");
            return Array.Empty<CarcassDoc>();
        }
    }

    public bool Save(CarcassDoc doc)
    {
        if (_path is null && PurchasesStore.ReadOnly)
            return true; // стенд проверки: ничего не писать на диск
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            AtomicFile.Update(FilePath, text =>
            {
                var all = Parse(text);
                doc.CompanyId = Company;
                var replaced = all.RemoveAll(d => string.Equals(d.Id, doc.Id, StringComparison.OrdinalIgnoreCase) && Mine(d));
                // 2026-12-13 (аудит Т-5): номер новой туши проверяется ВНУТРИ межпроцессного замка файла — касса и программа владельца на одном ПК не получат один «Туша №N»
                // (раньше проверка шла вне замка и два процесса могли записать один номер).
                if (replaced == 0 && all.Any(d => Mine(d) && d.Number == doc.Number))
                    doc.Number = all.Where(Mine).Select(d => d.Number).DefaultIfEmpty(0).Max() + 1;
                all.Add(doc);
                return JsonSerializer.Serialize(all);
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Туши: «{doc.Title}» не записана в журнал ({ex.Message}).", "ERROR");
            return false;
        }
    }

    public bool Delete(string id)
    {
        if (_path is null && PurchasesStore.ReadOnly)
            return true;
        try
        {
            AtomicFile.Update(FilePath, text =>
            {
                var all = Parse(text);
                return all.RemoveAll(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase) && Mine(d)) > 0 ? JsonSerializer.Serialize(all) : null;
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Туши: туша не удалена из журнала ({ex.Message}).", "ERROR");
            return false;
        }
    }

    public int NextNumber() => Load().Select(d => d.Number).DefaultIfEmpty(0).Max() + 1;
}

/// <summary>Журнал туш: общая точка входа для приёмки и окон. <see cref="Store"/> подменяется в проверках (и позже — серверной реализацией).</summary>
public static class CarcassJournal
{
    private static readonly object Gate = new();

    public static ICarcassStore Store { get; set; } = new LocalCarcassStore();

    /// <summary>Тот же журнал изменился (туша появилась, расход записан) — окна обновляются.</summary>
    public static event Action? Changed;

    /// <summary>2026-12-13 (аудит Н-5): туша записана под другим номером, чем в окне разделки (старый, новый). Может прийти не из потока окна.</summary>
    public static event Action<int, int>? NumberChanged;

    private static void RaiseNumberChanged(int asked, int actual)
    {
        try
        {
            NumberChanged?.Invoke(asked, actual);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Туши: обработчик смены номера упал ({ex.Message}).", "WARNING");
        }
    }

    public static void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Туши: обработчик изменения журнала упал ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Приход проведён: строки с меткой туши превращаются в запись журнала (по id туши — повтор после обрыва не задваивает, строки той же туши заменяются). Ошибки журнал не роняют (приход уже на сервере).</summary>
    public static void OnReceiptPosted(string receiptId, string receiptNumber, DateTime? receiptAt, string supplierId, string supplierName, IEnumerable<ReceivingLineVm> lines)
    {
        try
        {
            var tagged = lines.Where(l => l.CarcassSplit is not null && l.Quantity > 0 && !string.IsNullOrWhiteSpace(l.ProductId)).ToList();
            if (tagged.Count == 0)
                return;
            foreach (var group in tagged.GroupBy(l => l.CarcassSplit!.CarcassId))
            {
                var posted = group.Select(l => new CarcassPostedLine(l.CarcassSplit!, l.ProductId ?? "", l.ProductName, l.Unit, ToDecimal(l.Quantity)));
                var doc = CarcassCalc.BuildDoc(posted, supplierId, supplierName, receiptId, receiptNumber, receiptAt ?? DateTime.Now);
                if (doc is null)
                    continue;
                lock (Gate)
                {
                    var existing = Store.Load().FirstOrDefault(d => string.Equals(d.Id, doc.Id, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null)
                    {
                        doc.Number = existing.Number;
                        doc.At = existing.At; // повтор после обрыва: туша осталась той же, дата и расходы не меняются
                        // 2026-12-18: вид, название и дата поступления — как в журнале (их могли поправить в карточке); пустое заполняется из метки
                        if (existing.Kind.Length > 0 || existing.Name.Length > 0)
                        {
                            doc.Kind = existing.Kind;
                            doc.KindText = existing.KindText;
                            doc.Name = existing.Name;
                        }
                        doc.ArrivedAt = existing.ArrivedAt ?? doc.ArrivedAt;
                        doc.Expenses = existing.Expenses;
                        // 2026-12-13 (аудит Т-2): второй приход той же туши (часть строк прошла позже) не затирает запись — строки других приходов остаются; свои строки (тот же приход) заменяются.
                        var older = existing.Lines.Where(l => !string.Equals(l.ReceiptId.Length > 0 ? l.ReceiptId : existing.ReceiptId, receiptId, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (older.Count > 0)
                        {
                            foreach (var l in older.Where(l => l.ReceiptId.Length == 0))
                                l.ReceiptId = existing.ReceiptId;
                            doc.Lines.InsertRange(0, older);
                            doc.ReceiptId = existing.ReceiptId;
                            doc.ReceiptNumber = existing.ReceiptNumber; // первый приход остаётся «основным», остальные — по ReceiptId строк
                        }
                    }
                    else if (Store.Load().Any(d => d.Number == doc.Number))
                        doc.Number = Store.NextNumber(); // номер успели занять (две приёмки подряд) — берём следующий
                    if (Store.Save(doc))
                    {
                        PosLogger.Log($"Туши: {doc.Title} записана в журнал ({doc.Lines.Count} кат., {doc.Gross} кг, приход {receiptNumber}).", "STOCK");
                        // 2026-12-13 (аудит Н-5): номер при записи сменился (№N занят другой программой) — метки строк и окно должны показать новый, а не старый
                        var asked = group.Select(l => l.CarcassSplit!.Number).FirstOrDefault();
                        if (asked != 0 && asked != doc.Number)
                        {
                            foreach (var l in group)
                                l.CarcassSplit = l.CarcassSplit! with { Number = doc.Number };
                            PosLogger.Log($"Туши: номер №{asked} был занят — записана как №{doc.Number}.", "WARNING");
                            RaiseNumberChanged(asked, doc.Number);
                        }
                    }
                }
            }
            RaiseChanged();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Туши: журнал после прихода {receiptId} не записан ({ex.Message}).", "WARNING");
        }
    }

    private static decimal ToDecimal(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) >= 1e9 ? 0m : Math.Round((decimal)value, 3, MidpointRounding.AwayFromZero);

    /// <summary>Дописать расход туши (разделка, доставка…). false — сумма не больше нуля или журнал не записан.</summary>
    public static bool AddExpense(string carcassId, decimal amount, string comment)
    {
        amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0 || amount > 9_999_999_999m)
            return false;
        lock (Gate)
        {
            var doc = Store.Load().FirstOrDefault(d => string.Equals(d.Id, carcassId, StringComparison.OrdinalIgnoreCase));
            if (doc is null)
                return false;
            doc.Expenses.Add(new CarcassExpense { Amount = amount, Comment = (comment ?? "").Trim(), At = DateTime.Now });
            var ok = Store.Save(doc);
            if (ok)
                RaiseChanged();
            return ok;
        }
    }

    /// <summary>2026-12-18 (ТЗ владельца): поправить вид, название и дату поступления туши (карточка). false — туши нет в журнале или журнал не записан.</summary>
    public static bool UpdateInfo(string carcassId, string kind, string kindText, string name, DateTime? arrivedAt)
    {
        lock (Gate)
        {
            var doc = Store.Load().FirstOrDefault(d => string.Equals(d.Id, carcassId, StringComparison.OrdinalIgnoreCase));
            if (doc is null)
                return false;
            doc.Kind = kind ?? "";
            doc.KindText = CarcassKinds.CleanKindText(doc.Kind, kindText);
            doc.Name = CarcassKinds.CleanName(name);
            doc.ArrivedAt = arrivedAt?.Date;
            var ok = Store.Save(doc);
            if (ok)
                RaiseChanged();
            return ok;
        }
    }

    public static bool RemoveExpense(string carcassId, string expenseId)
    {
        lock (Gate)
        {
            var doc = Store.Load().FirstOrDefault(d => string.Equals(d.Id, carcassId, StringComparison.OrdinalIgnoreCase));
            if (doc is null || doc.Expenses.RemoveAll(x => x.Id == expenseId) == 0)
                return false;
            var ok = Store.Save(doc);
            if (ok)
                RaiseChanged();
            return ok;
        }
    }
}
