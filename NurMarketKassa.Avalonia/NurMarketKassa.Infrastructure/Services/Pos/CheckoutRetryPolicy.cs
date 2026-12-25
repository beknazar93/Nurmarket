using System.Text.Json.Nodes;
using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services;

/// <summary>2026-12-24 (аудит кассы №11, п. 5, О-2): решения о ПОВТОРЕ оплаты при нехватке остатка — в одном месте (раньше условия жили в окне кассы,
/// в быстром пути оплаты и в <see cref="NegativeStockPolicy"/>). Сам повтор (запрос, окна, PIN) остаётся там, где был; здесь только «что делать».
/// Порядок путей (сверху вниз, каждый — не больше одного раза за оплату):
/// <list type="number">
/// <item>До отправки, быстрый путь: «Продавать без остатка» выключена, а не хватает лишь хвоста округления пачки — флаг allow_negative_stock ставится, только если
///   свежие остатки сервера это подтверждают (<see cref="ShouldCheckPackTail"/> → <see cref="NegativeStockPolicy.PackTailShortageVerifiedAsync"/>).</item>
/// <item>Сервер отказал insufficient_stock, «Продавать без остатка» включена и запреты просрочки/резерва в магазине не включены — тот же чек сразу повторяется
///   с флагом, без вопроса (<see cref="Decide"/> → <see cref="CheckoutRetryAction.AutoRetryIntoMinus"/>).</item>
/// <item>Иначе при insufficient_stock — явное решение: владелец/админ «Продать в минус» или кассир «Продать по PIN владельца», повтор тем же ключом
///   (<see cref="CheckoutRetryAction.AskSaleIntoMinus"/>). Отказ — чек остаётся в кассе.</item>
/// <item>Флаг уже стоял (минус подтверждён), а сервер снова отказал — повторов больше нет (<see cref="CheckoutRetryAction.None"/>), кассиру — что убрать.</item>
/// </list>
/// Отказ insufficient_stock продажу не создаёт и ключ идемпотентности не занимает (ответ бэкенда #0019a), поэтому повтор идёт прежним ключом.</summary>
public static class CheckoutRetryPolicy
{
    /// <summary>Что делать после ответа сервера на оплату.</summary>
    public static CheckoutRetryAction Decide(PosCheckoutResult result, bool allowNegativeAlreadySent) =>
        Decide(result.IsSuccess, result.InsufficientStock, allowNegativeAlreadySent, NegativeStockPolicy.EnabledWithoutPin, NegativeStockPolicy.AutoRetryFlagAllowed); // 2026-12-25 (negative_sale_pin): кассиру — без тихого автоповтора

    /// <summary>То же без статических настроек — для проверок. <paramref name="autoRetryFlagAllowed"/> вызывается только когда нужен (он пишет в журнал).</summary>
    internal static CheckoutRetryAction Decide(bool isSuccess, bool insufficientStock, bool allowNegativeAlreadySent, bool sellWithoutStockEnabled, Func<bool> autoRetryFlagAllowed)
    {
        if (isSuccess || !insufficientStock || allowNegativeAlreadySent)
            return CheckoutRetryAction.None;
        return sellWithoutStockEnabled && autoRetryFlagAllowed() ? CheckoutRetryAction.AutoRetryIntoMinus : CheckoutRetryAction.AskSaleIntoMinus;
    }

    /// <summary>2026-12-25 (ответ бэкенда #0019a, negative_sale_pin): после автоповтора с флагом сервер снова отказал insufficient_stock с <c>pin_required: true</c>
    /// (настройку только что включили, касса её ещё не прочитала) — не общий текст ошибки, а то же решение «Продать по PIN владельца». Один раз: дальше повторов нет.</summary>
    public static CheckoutRetryAction AfterAutoRetry(PosCheckoutResult result) =>
        !result.IsSuccess && result.InsufficientStock && result.StockPinRequired ? CheckoutRetryAction.AskSaleIntoMinus : CheckoutRetryAction.None;

    /// <summary>Путь 1: проверять ли хвост пачки перед отправкой быстрым путём (флаг ещё не стоит, «Продавать без остатка» выключена).</summary>
    // 2026-12-25 (аудит кассы №16, п. 1): магазин требует PIN на продажу кассиром в минус (negative_sale_pin) — флаг за хвост пачки сервер без PIN не примет и потребует PIN владельца
    // из-за округления. Кассиру хвост больше флагом не помечается: чек уходит как есть, дальше решает сервер (обычный отказ → окно PIN). Владелец/админ и магазины без настройки — как раньше.
    public static bool ShouldCheckPackTail(bool allowNegativeRequested, JsonObject body) =>
        !allowNegativeRequested && !NegativeStockPolicy.Enabled && body[NegativeStockPolicy.BodyField] is null && !NegativeStockPolicy.CashierNeedsPin;
}

/// <summary>2026-12-24 (аудит кассы №11, п. 5): действие после отказа оплаты по остатку.</summary>
public enum CheckoutRetryAction
{
    /// <summary>Повтора нет (успех, другой отказ или минус уже подтверждён).</summary>
    None,
    /// <summary>Сразу повторить с allow_negative_stock (настройка «Продавать без остатка» включена).</summary>
    AutoRetryIntoMinus,
    /// <summary>Спросить владельца/админа или PIN владельца, затем повторить тем же ключом.</summary>
    AskSaleIntoMinus,
}
