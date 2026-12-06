using System.Globalization;

namespace NurMarketKassa.Core.Application;

/// <summary>2026-12-04 (просьба владельца: «добавь возможность добавить плу весовых товаров в штрих коды и ценники»): внутренний штрихкод ценника весового товара
/// с PLU. EAN-13: <see cref="Prefix"/> + PLU (5 цифр) + 00000 + контрольная цифра. Веса и суммы в нём нет НАМЕРЕННО: касса, узнав такой код, добавляет товар
/// обычным путём — окно взвешивания спрашивает или берёт вес с весов.
/// Нули стоят там, где у этикетки весов значение (раскладка «по PLU» — 5 знаков, «по коду» — 4 знака из них), а <see cref="WeightBarcodeParser"/> нулевое
/// значение отвергает: ни одна настоящая этикетка с весом или суммой под этот вид не подходит, и касса прежней версии не добавит по нему нулевой вес.
/// Своя раскладка весов (<see cref="WeightBarcodeParser.CustomLayouts"/>) на префиксе <see cref="Prefix"/> — код ценника выключен: префикс занят весами.</summary>
public static class PluShelfBarcode
{
    /// <summary>Префикс внутреннего кода ценника (диапазон 20–29 — коды магазина, наружу не уходят). Генератор штрихкодов кассы коды на «2» не создаёт.</summary>
    public const string Prefix = "29";

    /// <summary>Наибольший PLU, помещающийся в код (5 цифр).</summary>
    public const int MaxPlu = 99999;

    /// <summary>true — префикс свободен (своя раскладка весов на нём не настроена).</summary>
    public static bool PrefixAvailable => WeightBarcodeParser.FindCustomLayout(Prefix) is null;

    /// <summary>Код ценника для PLU; null — PLU не помещается (меньше 1 или больше <see cref="MaxPlu"/>) или префикс занят своей раскладкой весов.</summary>
    public static string? Build(int plu)
    {
        if (plu < 1 || plu > MaxPlu || !PrefixAvailable)
            return null;
        var body = Prefix + plu.ToString("00000", CultureInfo.InvariantCulture) + "00000";
        return body + CheckDigit(body);
    }

    /// <summary>Разбор кода ценника: ровно 13 цифр, префикс <see cref="Prefix"/>, пять нулей на месте значения, верная контрольная цифра, PLU больше нуля.</summary>
    public static bool TryParse(string? code, out int plu)
    {
        plu = 0;
        var text = code?.Trim() ?? "";
        if (text.Length != 13 || !text.StartsWith(Prefix, StringComparison.Ordinal) || !text.All(char.IsAsciiDigit))
            return false;
        if (text.AsSpan(7, 5).IndexOfAnyExcept('0') >= 0)
            return false;
        if (text[12] != CheckDigit(text[..12]) || !PrefixAvailable)
            return false;
        plu = int.Parse(text.AsSpan(2, 5), NumberStyles.None, CultureInfo.InvariantCulture);
        return plu > 0;
    }

    private static char CheckDigit(string first12)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
            sum += (first12[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return (char)('0' + (10 - sum % 10) % 10);
    }
}
