using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел», М3): цифры полосы «Окупаемость» над каталогом кассы по открытым тушам сервера.
/// <paramref name="LeftKg"/> — остаток на складе, кг; <paramref name="SoldKg"/> — продано, кг (null — сервер не прислал);
/// <paramref name="PurchaseSum"/> / <paramref name="SoldRevenue"/> — закуплено и продано в сомах (null — нет права видеть закупку или сервер не прислал суммы).
/// <paramref name="ExpensesSum"/> — расходы туш (разделка, доставка; expenses_total сервера), входят в затраты; <paramref name="ExpensesKnown"/> — false, если сервер расходы не прислал (процент тогда «без учёта расходов»).
/// </summary>
public sealed record MeatPaybackState(decimal LeftKg, decimal? SoldKg, decimal? PurchaseSum, decimal? SoldRevenue, int CarcassCount, decimal ExpensesSum = 0m, bool ExpensesKnown = true)
{
    /// <summary>Есть обе суммы: можно показывать деньги и индикатор Y/X.</summary>
    public bool HasMoney => PurchaseSum is > 0m && SoldRevenue is not null;

    /// <summary>2026-12-20: затраты = закупка + расходы туш (разделка, доставка). Раньше считали только закупку, и туша в минусе показывала «100 % — окупилась».</summary>
    public decimal TotalCost => (PurchaseSum ?? 0m) + ExpensesSum;

    /// <summary>Доля окупаемости 0…1 (продано / затраты; больше 100 % — полоса полная). Нет денег — 0.</summary>
    public decimal Ratio => HasMoney ? Math.Clamp(SoldRevenue!.Value / TotalCost, 0m, 1m) : 0m;

    /// <summary>Окупаемость в процентах без ограничения сверху (для подписи: 120 % — туша уже окупилась).</summary>
    public decimal Percent => HasMoney ? Math.Round(SoldRevenue!.Value / TotalCost * 100m, 0, MidpointRounding.AwayFromZero) : 0m;
}

/// <summary>
/// 2026-12-20 (М3): чистая логика полосы «Окупаемость». Данные — только то, что прислал сервер (<see cref="MeatCarcassFigures"/>), сами ничего не пересчитываем.
/// Полоса не показывается (<c>null</c>), если туш нет / ни у одной открытой нет цифр продаж. Суммы закупки видны только с правом видеть закупочные цены; без права — одни килограммы.
/// В суммы идут только туши, у которых сервер прислал и закупку, и продажи (иначе доля Y/X сравнивала бы разные наборы туш).
/// </summary>
public static class MeatPayback
{
    public static MeatPaybackState? Compute(IReadOnlyList<MeatCarcassFigures>? carcasses, bool canSeePurchase)
    {
        if (carcasses is null || carcasses.Count == 0)
            return null;
        var open = carcasses.Where(c => c.IsOpen).ToList();
        if (open.Count == 0)
            return null;
        var withSales = open.Where(c => c.SoldKg is not null || c.SoldRevenue is not null).ToList();
        if (withSales.Count == 0)
            return null; // сервер не прислал продажи — полосу не показываем

        var left = open.Sum(c => c.LeftKg ?? 0m);
        decimal? soldKg = withSales.Any(c => c.SoldKg is not null) ? withSales.Sum(c => c.SoldKg ?? 0m) : null;
        decimal? purchase = null, revenue = null;
        var expenses = 0m;
        var expensesKnown = true;
        if (canSeePurchase)
        {
            var money = withSales.Where(c => c.PurchaseSum is > 0m && c.SoldRevenue is not null).ToList();
            if (money.Count > 0)
            {
                purchase = money.Sum(c => c.PurchaseSum!.Value);
                revenue = money.Sum(c => c.SoldRevenue!.Value);
                // 2026-12-20: расходы туш (expenses_total) входят в затраты; если сервер их хоть у одной туши не прислал — подписываем «без учёта расходов»
                expenses = money.Sum(c => c.ExpensesTotal ?? 0m);
                expensesKnown = money.All(c => c.ExpensesTotal is not null);
            }
        }
        if (soldKg is null && revenue is null)
            return null;
        return new MeatPaybackState(left, soldKg, purchase, revenue, open.Count, expenses, expensesKnown);
    }
}

/// <summary>
/// 2026-12-20 (М3): кэш цифр туш для полосы «Окупаемость» — сервер не спрашиваем на каждую перерисовку (3 минуты, как список туш для выбора в чеке). Источник — тот же ответ GET api/main/carcasses/ (<see cref="MeatCarcassSource"/>).
/// Модуль «Мясной отдел» или «Учёт мяса по тушам» выключен, нет связи, 403 — данных нет, полоса скрыта и ошибок кассиру нет (причина — в журнал).
/// </summary>
public static class MeatPaybackFeed
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(3);
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim Loading = new(1, 1);
    private static IReadOnlyList<MeatCarcassFigures>? _items;
    private static DateTime _loadedAtUtc = DateTime.MinValue;
    private static string _account = "";
    private static int _version; // 2026-12-20: растёт при Invalidate — загрузка, начатая до сброса, свежей не считается

    /// <summary>Цифры обновились (или пропали) — полоса перерисуется.</summary>
    public static event Action? Updated;

    /// <summary>Последние полученные цифры; null — данных нет.</summary>
    public static IReadOnlyList<MeatCarcassFigures>? Cached
    {
        get
        {
            lock (Gate)
                return string.Equals(_account, ServerCapabilities.AccountKey(), StringComparison.Ordinal) ? _items : null;
        }
    }

    /// <summary>Перечитать цифры, если они устарели (или <paramref name="force"/>). Идёт одна загрузка за раз.</summary>
    public static async Task RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        if (!MeatCounterFeature.IsAvailable || !ServerCarcasses.IsAvailable)
        {
            Clear();
            return;
        }
        lock (Gate)
        {
            if (!force && string.Equals(_account, ServerCapabilities.AccountKey(), StringComparison.Ordinal) && DateTime.UtcNow - _loadedAtUtc < Ttl)
                return;
        }
        if (!await Loading.WaitAsync(0, ct).ConfigureAwait(false))
            return;
        try
        {
            var account = ServerCapabilities.AccountKey();
            int version;
            lock (Gate)
                version = _version;
            var loaded = await MeatCarcassSource.LoadAsync(ct).ConfigureAwait(false);
            lock (Gate)
            {
                _items = loaded;
                _account = account;
                _loadedAtUtc = version == _version ? DateTime.UtcNow : DateTime.MinValue;
            }
            Updated?.Invoke();
        }
        finally
        {
            Loading.Release();
        }
    }

    /// <summary>2026-12-20: цифры устарели (оплачен чек) — следующий <see cref="RefreshAsync"/> перечитает их, не дожидаясь 3 минут. Показанное пока остаётся на экране.</summary>
    public static void Invalidate()
    {
        lock (Gate)
        {
            _version++;
            _loadedAtUtc = DateTime.MinValue;
        }
    }

    private static void Clear()
    {
        var had = false;
        lock (Gate)
        {
            had = _items is not null;
            _items = null;
            _loadedAtUtc = DateTime.MinValue;
        }
        if (had)
            Updated?.Invoke();
    }

    /// <summary>Только для тестов: подставить цифры без запроса (null — стереть).</summary>
    internal static void SetForTests(IReadOnlyList<MeatCarcassFigures>? items)
    {
        lock (Gate)
        {
            _items = items;
            _account = ServerCapabilities.AccountKey();
            _loadedAtUtc = DateTime.UtcNow;
        }
        Updated?.Invoke();
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _items = null;
            _account = "";
            _loadedAtUtc = DateTime.MinValue;
        }
        Updated = null;
    }
}
