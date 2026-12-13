using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-13 (аудит 12.12, «Старт» глазами клиента): данные экрана «Ваш тариф «Старт»: что входит и что можно подключить».
/// Своих правил и цен здесь нет: «входит бесплатно» — строки базы <see cref="PlanMatrix"/> (та же таблица, что в Настройки → Аккаунт) и правила кода (одни весы, сотрудники до 3);
/// «подключается» — платные строки той же таблицы с ценой ТОЛЬКО с сервера (users/func-modules/, public/modules) и плиткой Маркетплейса, куда ведёт кнопка; «Стандарт» — цена из каталога тарифов сервера.</summary>
public static class StartPlanOverview
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Платная возможность: <paramref name="Price"/> — «+N сом/мес» или «Платно — цена уточняется»; <paramref name="TileId"/> — плитка Маркетплейса (null — плитки нет, подключает NurCRM через поддержку);
    /// <paramref name="Tool"/> — инструмент с замком для текста обращения (если есть); <paramref name="Connected"/> — уже подключено в компании.</summary>
    public sealed record Offer(string Feature, string Price, string? TileId, PaidTool? Tool, bool Connected);

    /// <summary>Правило «одни весы бесплатно» (<see cref="TariffGate.ScalesOneFreePlan"/>, <see cref="PaidTool.MultiScales"/>): настройка, отправка товаров с PLU, продажа по штрихкоду весов.</summary>
    public static string OneScaleText => T("Одни весы: настройка, отправка товаров с PLU, продажа по штрихкоду весов", "Бир тараза: жөндөө, товарларды PLU менен жөнөтүү, тараза штрихкоду менен сатуу",
        "One scale: setup, sending products with PLU, selling by the scale barcode", "Tek tartı: ayar, ürünleri PLU ile gönderme, tartı barkoduyla satış", "Bitta tarozi: sozlash, mahsulotlarni PLU bilan yuborish, tarozi shtrix-kodi bo'yicha sotish");

    /// <summary>«Входит бесплатно»: база из таблицы тарифа, одни весы и лимит сотрудников.</summary>
    public static IReadOnlyList<string> Included()
    {
        var rows = PlanMatrix.Rows();
        var list = rows.Where(r => r.Kind == PlanMatrix.Kind.Base).Select(r => r.Feature).ToList();
        list.Add(OneScaleText);
        foreach (var staff in rows.Where(r => r.Kind == PlanMatrix.Kind.Text))
            list.Add(staff.Feature + ": " + staff.StartText);
        return list;
    }

    /// <summary>Плитка Маркетплейса для строки: карточка модуля сервера (func:…), потом местная плитка (module:…), потом плитка инструмента; null — плитки нет.</summary>
    public static string? TileFor(PlanMatrix.Row row)
    {
        foreach (var module in row.Modules)
            if (FuncModuleIds.IsFunc(module) && FuncModules.Snapshot?.Item(module) is not null)
                return "func:" + module;
        foreach (var card in row.Cards)
            if (PaidTools.RuleOf(card) == PaidTools.CardRule.Module)
                return "module:" + card;
        foreach (var tool in row.Tools)
            if (PaidTools.HasMarketplaceTile(tool))
                return PaidTools.TileOf(tool);
        return null;
    }

    /// <summary>2026-12-13 (аудит 13.12, С-6): строка таблицы платная, но продавать нечего: модуль нужен только как плитка Маркетплейса, а сервер его не предлагает
    /// (<see cref="PaidTools.CardBuyable"/>), и закрытых инструментов у строки нет — функция открыта (<see cref="PaidTools.CardOpen"/>), называть её платной нельзя.</summary>
    public static bool IsFreeForNow(PlanMatrix.Row row) =>
        row.Kind == PlanMatrix.Kind.Paid && row.Tools.Length == 0 && row.Cards.Length > 0
        && row.Modules.All(m => row.Cards.Contains(m))
        && row.Cards.All(c => PaidTools.RuleOf(c) == PaidTools.CardRule.Module && !PaidTools.CardBuyable(c));

    /// <summary>«Подключается в Маркетплейсе»: платные строки таблицы в её порядке (без тех, что пока работают бесплатно — они в <see cref="FreeForNow"/>).</summary>
    public static IReadOnlyList<Offer> Offers() => PlanMatrix.Rows().Where(r => r.Kind == PlanMatrix.Kind.Paid && !IsFreeForNow(r))
        .Select(r => new Offer(r.Feature, PlanMatrix.PriceLabel(r), TileFor(r), r.Tools.Length > 0 ? r.Tools[0] : null, PlanMatrix.RowConnected(r))).ToList();

    /// <summary>2026-12-13 (аудит 13.12, С-6): «Входит бесплатно (пока)» — платные по таблице строки, которые сервер не продаёт и которые работают без оплаты.</summary>
    public static IReadOnlyList<string> FreeForNow() =>
        PlanMatrix.Rows().Where(IsFreeForNow).Select(r => r.Feature).ToList();

    /// <summary>«Только в «Стандарте»»: функции, у которых отдельного модуля нет.</summary>
    public static IReadOnlyList<string> StandardOnly() =>
        PlanMatrix.Rows().Where(r => r.Kind == PlanMatrix.Kind.StandardOnly).Select(r => r.Feature).ToList();

    /// <summary>Цена «Стандарта» в месяц из каталога тарифов сервера; null — каталога или цены нет.</summary>
    public static decimal? StandardPrice => TariffApi.CachedCatalog?.Plan(TariffGate.PlanCodeStandard)?.Price is { } p && p > 0 ? p : null;

    /// <summary>«3600 сом/мес» (цена с сервера) или «цена — в окне «Подписка»», если каталога нет.</summary>
    public static string StandardPriceLabel() => StandardPrice is { } p
        ? PlanMatrix.MonthlyLabel(p)
        : T("цена — в окне «Подписка»", "баасы — «Жазылуу» терезесинде", "the price is in the “Subscription” window", "fiyat «Abonelik» penceresinde", "narx — «Obuna» oynasida");
}
