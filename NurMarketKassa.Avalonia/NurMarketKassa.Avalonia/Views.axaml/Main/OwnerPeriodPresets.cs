using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, волна 2, п. 2: «фильтры с готовыми периодами»): общие подписи и границы готовых периодов отчётов владельца —
/// «Вчера» и «3 месяца» (набор как у UMAG и в «Закупках» волны 1), чтобы отчёты добавляли их одной строкой, а не своей копией подписей и дат.</summary>
public static class OwnerPeriodPresets
{
    public const string Yesterday = "yesterday";
    public const string Quarter = "quarter";

    public static string Label(string key) => key switch
    {
        Yesterday => Tr.T("Вчера", "Кечээ", "Yesterday", "Dün", "Kecha"),
        Quarter => Tr.T("3 месяца", "3 ай", "3 months", "3 ay", "3 oy"),
        _ => key,
    };

    /// <summary>Границы периода (обе даты включительно) от «сегодня» — по часам сервера или окна, как принято в отчёте.</summary>
    public static (DateTime From, DateTime To) Bounds(string key, DateTime today) => key switch
    {
        Yesterday => (today.Date.AddDays(-1), today.Date.AddDays(-1)),
        Quarter => (today.Date.AddDays(-89), today.Date),
        _ => (today.Date, today.Date),
    };
}
