using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-12-21: подставляет Tr.T в <see cref="PackStockText"/> (Core слов на 5 языках сам не знает). Вызывается один раз при загрузке сборки — по образцу PharmacyProfile.WireHub.</summary>
internal static class PackStockTextBinding
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Wire() => PackStockText.Localizer = Tr.T;
}
