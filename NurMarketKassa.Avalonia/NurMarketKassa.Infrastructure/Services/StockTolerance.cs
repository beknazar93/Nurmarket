namespace NurMarketKassa.Services;

/// <summary>2026-12-24 (аудит №8, п. 8): допуски сравнения остатков — в одном месте (раньше 1e-6, 0,0005 и 0,5 / штук в пачке были числами в разных файлах:
/// NegativeStockPolicy, StockSyncService, MainViewModelRegistration). Значения прежние; менять — только здесь и с проверкой тестов остатка.</summary>
public static class StockTolerance
{
    /// <summary>Остатки «равны» (одинаковое число после пересчёта; обычный товар без пачек).</summary>
    public const double Exact = 1e-6;

    /// <summary>Половина тысячной: сервер хранит остаток с 3 знаками, разница меньше — округление, а не изменение.</summary>
    public const double Thousandth = 0.0005;

    /// <summary>Хвост пачки «поштучно из упаковки»: меньше полштуки (в пачках) — округление списания сервера до 0,001 пачки, а не нехватка.</summary>
    public static double PieceTail(double quantityInPackage) => quantityInPackage > 0 ? 0.5 / quantityInPackage : Exact;
}
