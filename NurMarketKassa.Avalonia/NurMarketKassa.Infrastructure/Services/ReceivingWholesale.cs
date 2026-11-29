using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

/// <summary>2026-11-27 (владелец: «при приёмке добавь возможность добавлять оптовую цену тоже»): когда в строке приёмки сразу показано поле «Оптовая цена».
/// Поле необязательное (пусто — оптовая цена товара не меняется). Показывается сразу: в режиме «Опт» сферы «Базар», когда оптовая цена в строке уже задана
/// и когда кассир нажал «+ Опт. цена» (запоминается до перезапуска кассы — следующие строки уже с полем). Иначе — компактная кнопка «+ Опт. цена».</summary>
public static class ReceivingWholesale
{
    private static volatile bool _sessionOn;

    /// <summary>Кассир уже раскрывал поле оптовой цены в этом сеансе — у новых строк оно сразу открыто.</summary>
    public static bool SessionOn
    {
        get => _sessionOn;
        set => _sessionOn = value;
    }

    /// <summary>Показывать поле оптовой цены строки сразу (без кнопки «+ Опт. цена»).</summary>
    public static bool ShowField(ReceivingLineVm line) => line.WholesalePrice > 0 || _sessionOn || BazaarModules.WholesaleMode;

    /// <summary>Подпись поля.</summary>
    public static string Label => Tr.T("Оптовая цена", "Көтөрмө баасы", "Wholesale price", "Toptan fiyat", "Ulgurji narx");

    /// <summary>Подпись кнопки, раскрывающей поле.</summary>
    public static string AddText => Tr.T("+ Опт. цена", "+ Көтөрмө баа", "+ Wholesale", "+ Toptan fiyat", "+ Ulgurji narx");

    /// <summary>Подсказка к полю и кнопке.</summary>
    public static string Hint => Tr.T("Необязательно. Оптовая цена товара запишется при «Оприходовать»; пусто — оптовая цена товара не изменится.",
        "Милдеттүү эмес. Товардын көтөрмө баасы «Кабыл алуу» басылганда жазылат; бош болсо — өзгөрбөйт.",
        "Optional. The product's wholesale price is saved when you post the receipt; empty — the wholesale price is left unchanged.",
        "İsteğe bağlı. Ürünün toptan fiyatı «Kaydet» ile yazılır; boşsa değişmez.",
        "Majburiy emas. Mahsulotning ulgurji narxi «Kirim qilish» bosilganda yoziladi; bo'sh bo'lsa — o'zgarmaydi.");
}
