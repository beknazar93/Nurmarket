using System;
using System.Linq;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-11 (замечание владельца: «местные плитки тоже слабые — без инструкции и конкретного „что внутри“»): единая схема страницы для всех плиток-функций (тест MarketplaceFullPageTests):
// «Что делает» (2–4 предложения), «Что внутри» (≥3 пункта: где в кассе), «Как начать» (3–6 шагов), «Для кого», демонстрация. Здесь — то, чего не хватало у местных плиток (по их прежнему тексту и коду).
// Для плиток без записи в MarketplaceDemos «Что внутри» и третий шаг не придумываются — только то, что уже проверено в MarketplaceContent.Features.cs и в окнах.
internal static class MarketplacePageFill
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    internal static void Apply(MarketplaceItem item)
    {
        switch (item.Id)
        {
            case "shiftstats":
                Add3(item,
                    T("Нажмите любую плитку (возвраты, списания, расход, долги, скидки) — откроется список операций смены; те же суммы печатаются в X/Z-отчёте.",
                        "Каалаган плитканы (кайтаруулар, эсептен чыгаруулар, чыгым, карыздар, арзандатуулар) басыңыз — сменанын операциялар тизмеси ачылат; ушул эле суммалар X/Z-отчётто басылат.",
                        "Press any tile (returns, write-offs, expenses, debts, discounts) — the list of the shift's operations opens; the same totals print in the X/Z report.",
                        "Herhangi bir kutuya (iadeler, fireler, gider, borçlar, indirimler) basın — vardiya işlemleri listesi açılır; aynı tutarlar X/Z raporunda basılır.",
                        "Istalgan plitkani (qaytarishlar, hisobdan chiqarishlar, xarajat, qarzlar, chegirmalar) bosing — smena operatsiyalari ro'yxati ochiladi; xuddi shu summalar X/Z-hisobotda chop etiladi."));
                break;
            case "language":
                Add3(item,
                    T("Язык касса меняет сразу, без перезапуска; вернуть прежний можно там же — в Настройки → Экран.",
                        "Касса тилди дароо, кайра иштетпей өзгөртөт; мурункуну ошол эле жерден — Жөндөөлөр → Экран — кайтарса болот.",
                        "The till switches the language at once, with no restart; you can go back in the same place — Settings → Screen.",
                        "Kasa dili hemen, yeniden başlatmadan değiştirir; eskisine aynı yerden — Ayarlar → Ekran — dönebilirsiniz.",
                        "Kassa tilni darhol, qayta ishga tushirmasdan o'zgartiradi; avvalgisiga o'sha joydan — Sozlamalar → Ekran — qaytish mumkin."));
                break;
        }
    }

    private static void Add3(MarketplaceItem item, string step)
    {
        if (item.HowTo.Count < 3)
            item.HowTo = item.HowTo.Append(step).ToList();
    }
}
