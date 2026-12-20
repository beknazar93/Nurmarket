using System;
using System.Collections.Generic;
using System.Linq;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-01 (1.18.0, «максимально лучшее описание» страниц Маркетплейса, как у «Баллов»): запись «дополнений» к карточке функции — бейджи, плашка «как работает в двух словах»,
// требования, «Похожие» по смыслу, «Что внутри», кадры настоящих окон (карусель и «Как это работает»). Применяются в конце сборки каталога (MarketplaceContent.Enrich → Apply) к
// ЛЮБОЙ карточке с таким Id — в том числе к общей «Модуль», которую соберёт MarketplaceModules.Append, когда сервер заведёт модуль (богатство страницы не пропадёт).
// Кадры лежат в Assets/marketplace/<MediaFolder>/slide-N[.ky|.uz].webp (1280×720); подписи и все тексты — Tr.T на 5 языках. Для en/tr показывается русский кадр.
// Содержимое по функциям — отдельные файлы MarketplaceExtras.<Функция>.cs.

/// <summary>Один кадр: номер файла slide-N и подпись («Все весы магазина в одном списке») на языке программы.</summary>
public sealed record MarketplaceFrame(int Number, string Caption);

/// <summary>Дополнения к карточке. Пустое поле — карточка остаётся как была.</summary>
public sealed class MarketplaceExtra
{
    /// <summary>Строка пользы под названием (если нужно заменить).</summary>
    public string? Tagline { get; init; }
    /// <summary>До 3 бейджей в шапке.</summary>
    public IReadOnlyList<string> Facts { get; init; } = [];
    /// <summary>Плашка (i): «Работает автоматически…» / «Как включить» — вместо текста о цене (цена остаётся в «Цене и условиях»).</summary>
    public string? AutoNote { get; init; }
    public IReadOnlyList<string> Requirements { get; init; } = [];
    /// <summary>Id карточек «Похожие» (витрины, а не модуля: «scales», «module:plu_catalog», «estimate»).</summary>
    public IReadOnlyList<string> Related { get; init; } = [];
    /// <summary>«Что внутри» — 3–6 конкретных пунктов.</summary>
    public IReadOnlyList<string> Inside { get; init; } = [];
    /// <summary>Кадры настоящих окон: идут и в карусель под шапкой, и в «Как это работает».</summary>
    public IReadOnlyList<MarketplaceFrame> Frames { get; init; } = [];
    /// <summary>Убрать старый GIF «Как это работает» (его заменяют кадры) — у «Весов» старый GIF показывает отправку с кассы, которой больше нет.</summary>
    public bool ReplaceOldMedia { get; init; }
    /// <summary>Плашка дописывается ПОСЛЕ прежней, а не заменяет её (у «Весов» прежняя плашка — предупреждение о льготе и тарифе, его терять нельзя).</summary>
    public bool KeepNote { get; init; }
}

public static partial class MarketplaceExtras
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Дополнения по Id карточки; null — у функции их нет. Id модуля — «module:код».</summary>
    public static MarketplaceExtra? For(string id) => id switch
    {
        "scales" => Scales(),
        "module:plu_catalog" => PluCatalog(),
        "estimate" => Estimate(),
        _ => null,
    };

    /// <summary>Id карточек, у которых есть дополнения (для теста полноты).</summary>
    // 2026-12-19: карточка убрана по решению владельца (неправильная): «module:carcass_yield» из дополнений удалена.
    public static readonly string[] Ids = ["scales", "module:plu_catalog", "estimate"];

    /// <summary>Применить дополнения к собранной карточке (вызывает MarketplaceContent.Enrich в конце сборки каталога).</summary>
    public static void Apply(MarketplaceItem item)
    {
        if (For(item.Id) is not { } x)
            return;
        if (!string.IsNullOrWhiteSpace(x.Tagline))
            item.Tagline = x.Tagline;
        if (x.Facts.Count > 0)
            item.KeyFacts = x.Facts.Take(3).ToList();
        if (!string.IsNullOrWhiteSpace(x.AutoNote))
            item.Note = x.KeepNote && !string.IsNullOrWhiteSpace(item.Note) ? item.Note + "\n" + x.AutoNote : x.AutoNote;
        if (x.Requirements.Count > 0)
            item.Requirements = x.Requirements;
        if (x.Related.Count > 0)
            item.RelatedIds = x.Related;
        if (x.Inside.Count > 0)
            item.Features = x.Inside;
        if (x.Frames.Count > 0)
        {
            item.Slides = x.Frames.Select(f => new MarketplaceSlide("slide-" + f.Number, f.Caption)).ToList();
            item.Steps = item.Slides;
        }
        if (x.ReplaceOldMedia)
            item.Demo = null;
    }
}
