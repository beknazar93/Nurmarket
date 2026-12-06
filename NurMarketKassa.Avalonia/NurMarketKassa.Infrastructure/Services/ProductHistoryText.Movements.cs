using System.Globalization;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Отбор списка движения по виду операции.</summary>
public enum ProductMovementGroup { All, Incoming, Sale, Return, SupplierReturn, WriteOff, Count, Transfer, Edits, Other }

/// <summary>Одна операция для экрана: вид, количество со знаком (null — не показывать) и подробности.</summary>
public sealed record ProductMovementView(string Title, string? Quantity, IReadOnlyList<string> Details);

/// <summary>Продажи и возвраты покупателей за месяц, штуки/кг. <see cref="Complete"/> false — месяц загружен не весь, числа показывать нельзя.
/// <see cref="FromServer"/> — помесячная сводка сервера: есть ещё суммы и приход; null — скрыто правами или не прислано (не ноль).</summary>
public sealed record ProductMonthSales(int Year, int Month, double Sold, double Returned, bool Complete,
    bool FromServer = false, double? SoldSum = null, double? ReturnedSum = null, double? Received = null, double? ReceivedSum = null);

// 2026-12-05 («История товара», этап 2 — движение): подписи операций на 5 языках (как в веб-кабинете), отбор по виду и помесячная сводка.
// Суммы берём только из сводки сервера (monthly); на сервере без неё считаем одно количество по присланным операциям.
public static partial class ProductHistoryText
{
    /// <summary>Сколько месяцев в графике продаж (с текущим).</summary>
    public const int SalesMonths = 12;

    public static ProductMovementGroup GroupOf(string type, string movementType = "") => type switch
    {
        "movement" => movementType switch
        {
            "income" or "receipt_correction" => ProductMovementGroup.Incoming,
            "writeoff" => ProductMovementGroup.WriteOff,
            "inventory" or "adjustment" => ProductMovementGroup.Count,
            "transfer" or "agent_transfer" or "agent_return" or "staff_transfer" or "staff_return" => ProductMovementGroup.Transfer,
            _ => ProductMovementGroup.Other,
        },
        "receipt" or "receive" => ProductMovementGroup.Incoming,
        "sale" => ProductMovementGroup.Sale,
        "return" => ProductMovementGroup.Return,
        "supplier_return" => ProductMovementGroup.SupplierReturn,
        "write_off" => ProductMovementGroup.WriteOff,
        "inventory" or "count_fix" => ProductMovementGroup.Count,
        "transfer_in" or "transfer_out" => ProductMovementGroup.Transfer,
        "manual_edit" or "rename" => ProductMovementGroup.Edits,
        _ => ProductMovementGroup.Other,
    };

    public static string GroupText(ProductMovementGroup group) => group switch
    {
        ProductMovementGroup.All => T("Все операции", "Бардык операциялар", "All operations", "Tüm işlemler", "Barcha amallar"),
        ProductMovementGroup.Incoming => T("Приход", "Кириш", "Incoming", "Giriş", "Kirim"),
        ProductMovementGroup.Sale => T("Продажи", "Сатуулар", "Sales", "Satışlar", "Sotuvlar"),
        ProductMovementGroup.Return => T("Возвраты покупателей", "Сатып алуучулардын кайтаруулары", "Customer returns", "Müşteri iadeleri", "Xaridor qaytarishlari"),
        ProductMovementGroup.SupplierReturn => T("Возвраты поставщику", "Жеткирүүчүгө кайтаруулар", "Supplier returns", "Tedarikçiye iadeler", "Yetkazib beruvchiga qaytarishlar"),
        ProductMovementGroup.WriteOff => T("Списания", "Эсептен чыгаруулар", "Write-offs", "Stoktan düşmeler", "Hisobdan chiqarishlar"),
        ProductMovementGroup.Count => T("Ревизия и корректировки", "Инвентаризация жана оңдоолор", "Stocktaking and corrections", "Sayım ve düzeltmeler", "Inventarizatsiya va tuzatishlar"),
        ProductMovementGroup.Transfer => T("Перемещения", "Жылдыруулар", "Transfers", "Transferler", "Ko'chirishlar"),
        ProductMovementGroup.Edits => T("Правки в карточке", "Карточкадагы оңдоолор", "Card edits", "Kart düzenlemeleri", "Kartochkadagi tahrirlar"),
        _ => T("Другое", "Башка", "Other", "Diğer", "Boshqa"),
    };

    /// <summary>2026-12-05: отбор по виду на сервере — параметры type и movement_type (пара к <see cref="GroupOf"/>); пусто — без параметра.</summary>
    public static (string Types, string MovementTypes) ServerFilter(ProductMovementGroup group) => group switch
    {
        ProductMovementGroup.Incoming => ("receipt,receive,movement", "income,receipt_correction"),
        ProductMovementGroup.Sale => ("sale", ""),
        ProductMovementGroup.Return => ("return", ""),
        ProductMovementGroup.SupplierReturn => ("supplier_return", ""),
        ProductMovementGroup.WriteOff => ("write_off,movement", "writeoff"),
        ProductMovementGroup.Count => ("inventory,count_fix,movement", "inventory,adjustment"),
        ProductMovementGroup.Transfer => ("transfer_in,transfer_out,movement", "transfer,agent_transfer,agent_return,staff_transfer,staff_return"),
        ProductMovementGroup.Edits => ("manual_edit,rename", ""),
        ProductMovementGroup.Other => ("other,movement", "expense,return"),
        _ => ("", ""),
    };

    /// <summary>2026-12-05: вид складского движения по коду movement_type; null — код незнаком (тогда подпись сервера).</summary>
    public static string? StockMovementText(string movementType) => movementType switch
    {
        "income" => T("Приход", "Кириш", "Incoming", "Giriş", "Kirim"),
        "expense" => T("Расход", "Чыгаша", "Outgoing", "Çıkış", "Chiqim"),
        "transfer" => T("Перемещение", "Жылдыруу", "Transfer", "Transfer", "Ko'chirish"),
        "return" => T("Возврат", "Кайтаруу", "Return", "İade", "Qaytarish"),
        "writeoff" => T("Списание", "Эсептен чыгаруу", "Write-off", "Stoktan düşme", "Hisobdan chiqarish"),
        "inventory" => T("Инвентаризация", "Инвентаризация", "Stocktaking", "Sayım", "Inventarizatsiya"),
        "adjustment" => T("Корректировка", "Оңдоо", "Adjustment", "Düzeltme", "Tuzatish"),
        "agent_transfer" => T("Передача агенту", "Агентке берүү", "Handed to agent", "Temsilciye teslim", "Agentga berish"),
        "agent_return" => T("Возврат от агента", "Агенттен кайтаруу", "Returned by agent", "Temsilciden iade", "Agentdan qaytarish"),
        "staff_transfer" => T("Выдача сотруднику", "Кызматкерге берүү", "Handed to staff", "Personele teslim", "Xodimga berish"),
        "staff_return" => T("Возврат от сотрудника", "Кызматкерден кайтаруу", "Returned by staff", "Personelden iade", "Xodimdan qaytarish"),
        "receipt_correction" => T("Исправление приёмки", "Кабыл алууну оңдоо", "Receipt correction", "Giriş düzeltmesi", "Qabulni tuzatish"),
        _ => null,
    };

    public static string MovementText(string type) => type switch
    {
        "sale" => T("Продажа", "Сатуу", "Sale", "Satış", "Sotuv"),
        "return" => T("Возврат от покупателя", "Сатып алуучудан кайтаруу", "Customer return", "Müşteri iadesi", "Xaridor qaytarishi"),
        "receipt" => T("Приёмка от поставщика", "Жеткирүүчүдөн кабыл алуу", "Supplier receipt", "Tedarikçi girişi", "Yetkazib beruvchidan qabul"),
        "supplier_return" => T("Возврат поставщику", "Жеткирүүчүгө кайтаруу", "Return to supplier", "Tedarikçiye iade", "Yetkazib beruvchiga qaytarish"),
        "write_off" => T("Списание", "Эсептен чыгаруу", "Write-off", "Stoktan düşme", "Hisobdan chiqarish"),
        "count_fix" => T("Корректировка остатка", "Калдыкты оңдоо", "Stock correction", "Stok düzeltme", "Qoldiqni tuzatish"),
        "receive" => T("Оприходование", "Киреше кылуу", "Stock-in", "Stok girişi", "Kirim qilish"),
        "inventory" => T("Инвентаризация", "Инвентаризация", "Stocktaking", "Sayım", "Inventarizatsiya"),
        "transfer_in" => T("Перемещение: приход", "Жылдыруу: кирүү", "Transfer in", "Transfer girişi", "Ko'chirish: kirim"),
        "transfer_out" => T("Перемещение: уход", "Жылдыруу: чыгуу", "Transfer out", "Transfer çıkışı", "Ko'chirish: chiqim"),
        "manual_edit" => T("Изменено вручную в карточке", "Карточкада кол менен өзгөртүлдү", "Edited manually in the card", "Kartta elle değiştirildi", "Kartochkada qo'lda o'zgartirildi"),
        "movement" => T("Движение склада", "Кампа кыймылы", "Stock movement", "Stok hareketi", "Ombor harakati"),
        "rename" => T("Переименование", "Атын өзгөртүү", "Renamed", "Yeniden adlandırma", "Nomini o'zgartirish"),
        _ => T("Другая операция", "Башка операция", "Other operation", "Başka işlem", "Boshqa amal"),
    };

    public static bool Matches(ProductMovement m, ProductMovementGroup group) => group == ProductMovementGroup.All || GroupOf(m.Type, m.MovementType) == group;

    /// <summary>Количество без округления «на глаз»: до трёх знаков, как весовой товар.</summary>
    public static string Amount(double value) => Math.Abs(value).ToString("0.###", Ru);

    private static string Signed(double value) => Amount(value) is var a && a == "0" ? a : (value > 0 ? "+" : "−") + a;

    /// <summary>
    /// Что показать по операции. Без права на закупку (<paramref name="showMoney"/> false) цена видна только у продажи и возврата покупателя,
    /// а свободный текст сервера у прихода, возврата поставщику и прочих складских движений скрыт — в нём бывают поставщик и закупочные суммы.
    /// </summary>
    public static ProductMovementView Movement(ProductMovement m, bool showMoney, string unit)
    {
        var salePrice = m.Type is "sale" or "return";
        var openText = showMoney || m.Type is "sale" or "return" or "write_off" or "count_fix" or "inventory" or "manual_edit" or "rename";
        var title = MovementText(m.Type);
        if (m.Type == "movement" && StockMovementText(m.MovementType) is { } stock)
            title += ": " + stock;
        else if (openText && HumanText(m.MovementLabel) is { Length: > 0 } label && !string.Equals(label, title, StringComparison.OrdinalIgnoreCase))
            title += ": " + label;
        if (m.DocNumber.Length > 0 && !Guid.TryParse(m.DocNumber, out _))
            title += " № " + m.DocNumber;

        var details = new List<string>();
        if (m.Type == "rename" && (m.NameBefore.Length > 0 || m.NameAfter.Length > 0))
            details.Add($"«{Cut(m.NameBefore)}» → «{Cut(m.NameAfter)}»");
        // 2026-12-05: у складских документов цена null — сервер её скрыл или не знает: прочерк, а не ноль.
        var documentPriced = m.Type is "receipt" or "supplier_return" or "receive" or "write_off" or "count_fix" or "other" or "transfer_in" or "transfer_out";
        if (salePrice ? m.Price is not null : showMoney && (m.Price is not null || documentPriced))
            details.Add((salePrice ? T("Цена: ", "Баасы: ", "Price: ", "Fiyat: ", "Narx: ")
                : T("Цена в документе: ", "Документтеги баа: ", "Price in the document: ", "Belgedeki fiyat: ", "Hujjatdagi narx: ")) + SumText(m.Price));
        if (m.Before is { } before && m.After is { } after)
            details.Add(T("Остаток: ", "Калдык: ", "Stock: ", "Stok: ", "Qoldiq: ") + $"{before.ToString("0.###", Ru)} → {after.ToString("0.###", Ru)}");
        if (m.IsDefect)
            details.Add(T("брак, остаток не меняется", "жараксыз, калдык өзгөрбөйт", "defective, stock unchanged", "kusurlu, stok değişmez", "brak, qoldiq o'zgarmaydi"));
        if (openText && HumanText(m.Reason) is { Length: > 0 } reason)
            details.Add(T("Причина: ", "Себеби: ", "Reason: ", "Sebep: ", "Sabab: ") + reason);
        var who = string.Join(" · ", new[] { m.User, m.Branch }.Where(x => x.Length > 0));
        if (who.Length > 0)
            details.Add(who);

        return new ProductMovementView(title, m.Type == "rename" || m.Quantity is not { } q ? null : $"{Signed(q)} {unit}", details);
    }

    private static string HumanText(string text) => LooksLikeCode(text) || Guid.TryParse(text, out _) ? "" : Cut(text);

    /// <summary>С какого дня грузить операции для графика: первое число месяца одиннадцать месяцев назад.</summary>
    public static DateTime SalesFrom(DateTime today) => new DateTime(today.Year, today.Month, 1).AddMonths(1 - SalesMonths);

    /// <summary>
    /// Двенадцать месяцев, старые первыми. Строки сервера идут от новых к старым: пока загружено не всё, полными считаются только месяцы,
    /// начавшиеся позже самой старой загруженной операции. Операция продажи/возврата без количества тоже делает месяц неполным.
    /// </summary>
    public static List<ProductMonthSales> Monthly(IReadOnlyCollection<ProductMovement> rows, DateTime today, bool allLoaded)
    {
        DateTime? oldest = rows.Count == 0 ? null : rows.Min(r => r.At.ToLocalTime().DateTime);
        var byMonth = rows.Where(r => r.Type is "sale" or "return").ToLookup(r =>
        {
            var at = r.At.ToLocalTime();
            return new DateTime(at.Year, at.Month, 1);
        });
        var start = SalesFrom(today);
        var list = new List<ProductMonthSales>(SalesMonths);
        for (var i = 0; i < SalesMonths; i++)
        {
            var month = start.AddMonths(i);
            var ops = byMonth[month];
            double Sum(string type) => ops.Where(r => r.Type == type).Sum(r => Math.Abs(r.Quantity ?? 0));
            var complete = (allLoaded || (oldest is { } o && month > o)) && ops.All(r => r.Quantity is not null);
            list.Add(new ProductMonthSales(month.Year, month.Month, Sum("sale"), Sum("return"), complete));
        }
        return list;
    }

    /// <summary>2026-12-05: сумма сервера; null — скрыта или не прислана: прочерк, а не ноль.</summary>
    public static string SumText(double? sum) => sum is { } value ? MoneyText.PriceSom(value) : "—";

    /// <summary>Все месяцы одной строкой. Хоть в одном месяце суммы или прихода нет — нет и итога (null не считается нулём).</summary>
    public static ProductMonthSales Total(IReadOnlyCollection<ProductMonthSales> months)
    {
        static double? All(IEnumerable<double?> parts) => parts.Aggregate((double?)0, (total, part) => total + part);
        return new ProductMonthSales(0, 0, months.Sum(m => m.Sold), months.Sum(m => m.Returned), months.All(m => m.Complete), months.All(m => m.FromServer),
            All(months.Select(m => m.SoldSum)), All(months.Select(m => m.ReturnedSum)), All(months.Select(m => m.Received)), All(months.Select(m => m.ReceivedSum)));
    }

    /// <summary>Что показать по месяцу. Сумма прихода — закупка: без права (<paramref name="showMoney"/> false) прочерк, даже если сервер её прислал.</summary>
    public static string MonthText(ProductMonthSales m, bool showMoney, string unit)
    {
        var sold = $"{Amount(m.Sold)} {unit}";
        var back = $"{Amount(m.Returned)} {unit}";
        if (m.FromServer)
        {
            sold += $" ({SumText(m.SoldSum)})";
            back += $" ({SumText(m.ReturnedSum)})";
        }

        var text = T($"продано {sold} · возвраты {back}", $"сатылды {sold} · кайтаруу {back}", $"sold {sold} · returns {back}", $"satıldı {sold} · iade {back}",
            $"sotildi {sold} · qaytarish {back}");
        if (!m.FromServer)
            return text;
        var received = (m.Received is { } q ? $"{q.ToString("0.###", Ru)} {unit}" : "—") + $" ({SumText(showMoney ? m.ReceivedSum : null)})";
        return text + T($" · приход {received}", $" · кириш {received}", $" · received {received}", $" · giriş {received}", $" · kirim {received}");
    }

    public static string MonthShort(int month) => month switch
    {
        1 => T("янв", "янв", "Jan", "Oca", "Yan"),
        2 => T("фев", "фев", "Feb", "Şub", "Fev"),
        3 => T("мар", "мар", "Mar", "Mar", "Mar"),
        4 => T("апр", "апр", "Apr", "Nis", "Apr"),
        5 => T("май", "май", "May", "May", "May"),
        6 => T("июн", "июн", "Jun", "Haz", "Iyn"),
        7 => T("июл", "июл", "Jul", "Tem", "Iyl"),
        8 => T("авг", "авг", "Aug", "Ağu", "Avg"),
        9 => T("сен", "сен", "Sep", "Eyl", "Sen"),
        10 => T("окт", "окт", "Oct", "Eki", "Okt"),
        11 => T("ноя", "ноя", "Nov", "Kas", "Noy"),
        _ => T("дек", "дек", "Dec", "Ara", "Dek"),
    };
}
