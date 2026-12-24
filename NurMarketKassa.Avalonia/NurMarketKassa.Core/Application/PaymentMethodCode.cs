namespace NurMarketKassa.Core.Application;

/// <summary>2026-12-22 (повторный аудит программы владельца 22.12): наличные — по КОДУ способа оплаты, а не по подстроке «нал».
/// Раньше в девяти местах было <c>Contains("нал")</c>: подпись «Безналичные» / «безнал» тоже содержит «нал» и попадала в наличные.</summary>
public static class PaymentMethodCode
{
    /// <summary>Способ оплаты — наличные: код сервера <c>cash</c> или русская подпись «наличные»/«нал» (старые чеки кассы). «Безнал…» — не наличные.</summary>
    public static bool IsCash(string? method)
    {
        var key = (method ?? "").Trim().ToLowerInvariant();
        return key is "cash" or "нал" or "наличные" or "наличными" or "наличка" || key.StartsWith("наличн", StringComparison.Ordinal);
    }
}
