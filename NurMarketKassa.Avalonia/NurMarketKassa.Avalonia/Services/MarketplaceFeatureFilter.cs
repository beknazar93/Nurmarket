using System;
using System.Collections.Generic;
using System.Linq;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>Отбор по состоянию в списке «Функции» Маркетплейса.</summary>
public enum FeatureStatusFilter { All, Installed, NotInstalled, Free, Paid }

/// <summary>2026-12-18 (владелец: «в Маркетплейс в Функции добавь фильтр»): отбор плиток-функций — поиск по названию и описанию, состояние (все / установленные / не установленные / бесплатные / платные)
/// и раздел (группа плиток: «Склад и печать» и т. д.). Условия сочетаются (И). Только логика, без экрана — чтобы проверять без окна; рисует панель MarketplaceStoreView.
/// «Бесплатные» — плитка без цены (не «Скоро» и не «Цена уточняется»); «Платные» — у плитки есть цена; «Установленные» — состояние «Установлено/Включено/Входит в программу».</summary>
public static class MarketplaceFeatureFilter
{
    /// <summary>Функция или услуга (темы и виды кассы — не «Функции»).</summary>
    public static bool IsFeature(MarketplaceItem i) => i.Kind is MarketplaceKind.Feature or MarketplaceKind.Service;

    public static bool IsInstalled(MarketplaceItem i) => i.Status == MarketplaceStatus.Installed;

    public static bool IsPaid(MarketplaceItem i) => i.Price is not null && !i.IsComingSoon;

    /// <summary>Без цены: не «Скоро», не платная и цена не «уточняется» (PriceUnknown).</summary>
    public static bool IsFree(MarketplaceItem i) => i.Price is null && !i.IsComingSoon && i.Status != MarketplaceStatus.Paid && !i.PriceUnknown;

    // 2026-12-18: фильтр на всех вкладках (владелец)
    public static bool PassesStatus(MarketplaceItem i, FeatureStatusFilter status) => status switch
    {
        FeatureStatusFilter.Installed => IsInstalled(i),
        FeatureStatusFilter.NotInstalled => !IsInstalled(i),
        FeatureStatusFilter.Free => IsFree(i),
        FeatureStatusFilter.Paid => IsPaid(i),
        _ => true,
    };

    public static bool Passes(MarketplaceItem i, string? query, FeatureStatusFilter status, MarketplaceGroup? group)
    {
        if (!IsFeature(i))
            return false;
        if (group is { } g && i.Group != g)
            return false;
        return PassesStatus(i, status) && (string.IsNullOrWhiteSpace(query) || i.Matches(query)); // 2026-12-18: фильтр на всех вкладках (владелец)
    }

    public static List<MarketplaceItem> Apply(IEnumerable<MarketplaceItem> items, string? query, FeatureStatusFilter status, MarketplaceGroup? group) =>
        items.Where(i => Passes(i, query, status, group)).ToList();

    /// <summary>Разделы, в которых есть функции (для выпадающего списка), в порядке витрины.</summary>
    public static List<MarketplaceGroup> Groups(IEnumerable<MarketplaceItem> items) =>
        items.Where(IsFeature).Select(i => i.Group).Distinct().OrderBy(g => (int)g).ToList();
}
