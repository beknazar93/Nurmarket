#nullable enable

namespace NurMarketKassa.Services;

/// <summary>2026-12-12: тексты «Туш» на 5 языках (общие для окна разделения, списка и карточки).</summary>
public static class CarcassTexts
{
    private static string W(decimal v) => MoneyText.Weight(v);

    public static string Title(int number) => Tr.T($"Туша №{number}", $"Союш №{number}", $"Carcass №{number}", $"Karkas №{number}", $"Tusha №{number}");

    /// <summary>2026-12-18 (ТЗ владельца): подпись вида животного по коду на 5 языках; «Другое» со своим текстом показывает текст; неизвестный код (из будущего) — как есть; пусто — пусто.</summary>
    public static string KindLabel(string? kind, string? kindText = null)
    {
        var custom = (kindText ?? "").Trim();
        return (kind ?? "") switch
        {
            "" => custom,
            "bull" => Tr.T("Бык", "Бука", "Bull", "Boğa", "Buqa"),
            "cow" => Tr.T("Корова", "Уй", "Cow", "İnek", "Sigir"),
            "calf" => Tr.T("Телёнок", "Музоо", "Calf", "Buzağı", "Buzoq"),
            "yak" => Tr.T("Як", "Кутас", "Yak", "Yak", "Qo'tos"),
            "horse" => Tr.T("Лошадь", "Жылкы", "Horse", "At", "Ot"),
            "ram" => Tr.T("Баран", "Кочкор", "Ram", "Koç", "Qo'chqor"),
            "goat" => Tr.T("Коза", "Эчки", "Goat", "Keçi", "Echki"),
            "chicken" => Tr.T("Курица", "Тоок", "Chicken", "Tavuk", "Tovuq"), // 2026-12-22
            CarcassKinds.Other => custom.Length > 0 ? custom : Tr.T("Другое", "Башка", "Other", "Diğer", "Boshqa"),
            var unknown => custom.Length > 0 ? custom : unknown,
        };
    }

    /// <summary>2026-12-18: единое название туши везде — «Туша №N · Корова · Алай» (пустые части пропускаются).</summary>
    public static string Title(int number, string? kind, string? kindText, string? name)
    {
        var text = Title(number);
        var k = KindLabel(kind, kindText);
        if (k.Length > 0)
            text += " · " + k;
        var n = (name ?? "").Trim();
        return n.Length > 0 ? text + " · " + n : text;
    }

    /// <summary>2026-12-18: дата поступления для списка и карточки: выбранная вручную (другой день, чем приход) — только дата; иначе дата и время прихода, как раньше.</summary>
    public static string ArrivedText(CarcassDoc doc) =>
        doc.ArrivedAt is { } a && a.Date != doc.At.Date ? a.ToString("dd.MM.yyyy") : doc.At.ToString("dd.MM.yyyy HH:mm");

    public static string Status(bool soldOut) => soldOut
        ? Tr.T("Распродана", "Сатылып бүттү", "Sold out", "Satıldı", "Sotilib bo'ldi")
        : Tr.T("В продаже", "Сатууда", "On sale", "Satışta", "Sotuvda");

    /// <summary>«Куплено 250 кг · разделено 210 кг · отходы 40 кг (16 %)».</summary>
    public static string Balance(decimal gross, decimal divided, decimal waste, decimal wastePercent) =>
        Tr.T($"Куплено {W(gross)} кг · разделено {W(divided)} кг · отходы {W(waste)} кг ({W(wastePercent)} %)",
            $"Сатып алынды {W(gross)} кг · бөлүндү {W(divided)} кг · калдык {W(waste)} кг ({W(wastePercent)} %)",
            $"Bought {W(gross)} kg · divided {W(divided)} kg · waste {W(waste)} kg ({W(wastePercent)} %)",
            $"Alınan {W(gross)} kg · bölünen {W(divided)} kg · fire {W(waste)} kg (%{W(wastePercent)})",
            $"Sotib olindi {W(gross)} kg · bo'lindi {W(divided)} kg · chiqindi {W(waste)} kg ({W(wastePercent)} %)");

    public static string Problem(CarcassProblem p) => p switch
    {
        CarcassProblem.NoGross => Tr.T("Укажите вес туши (кг)", "Союштун салмагын жазыңыз (кг)", "Enter the carcass weight (kg)", "Karkasın ağırlığını yazın (kg)", "Tusha vaznini kiriting (kg)"),
        CarcassProblem.GrossPrecision or CarcassProblem.LinePrecision => Tr.T("Вес — не больше 3 знаков после запятой", "Салмак — үтүрдөн кийин 3 цифрадан ашык эмес", "Weight — at most 3 decimal places", "Ağırlık — virgülden sonra en fazla 3 basamak", "Vazn — verguldan keyin ko'pi bilan 3 raqam"),
        CarcassProblem.TooBig => Tr.T("Слишком большое число — проверьте, не штрихкод ли это", "Сан өтө чоң — штрихкод эмеспи, текшериңиз", "The number is too big — check that it is not a barcode", "Sayı çok büyük — barkod olmadığını kontrol edin", "Son juda katta — shtrixkod emasligini tekshiring"),
        CarcassProblem.NoPrice => Tr.T("Укажите цену закупки за кг", "1 кг сатып алуу баасын жазыңыз", "Enter the purchase price per kg", "Kilo başına alış fiyatını yazın", "1 kg xarid narxini kiriting"),
        CarcassProblem.NoLines => Tr.T("Отметьте хотя бы одну категорию из строк приёмки", "Кабыл алуу саптарынан жок дегенде бир категорияны белгилеңиз", "Tick at least one category from the receiving rows", "Mal kabul satırlarından en az bir kategori işaretleyin", "Qabul qatorlaridan kamida bitta kategoriyani belgilang"),
        CarcassProblem.LineWeight => Tr.T("У категории укажите вес, кг", "Категориянын салмагын жазыңыз, кг", "Enter the category weight, kg", "Kategorinin ağırlığını yazın, kg", "Kategoriya vaznini kiriting, kg"),
        CarcassProblem.LinePieceWeight => Tr.T("У штучного товара укажите вес одной штуки, кг", "Даана товарда бир даананын салмагын жазыңыз, кг", "For a piece product enter the weight of one piece, kg", "Adetli üründe bir adedin ağırlığını yazın, kg", "Donali tovarda bitta donaning vaznini kiriting, kg"),
        CarcassProblem.LinePieceCount => Tr.T("Веса не хватает даже на одну штуку — проверьте вес штуки", "Салмак бир даанага да жетпейт — даананын салмагын текшериңиз", "The weight is not enough even for one piece — check the piece weight", "Ağırlık bir adede bile yetmiyor — adet ağırlığını kontrol edin", "Vazn bitta donaga ham yetmaydi — dona vaznini tekshiring"),
        CarcassProblem.DividedOverGross => Tr.T("Сумма весов категорий больше веса туши", "Категориялардын салмактарынын суммасы союштун салмагынан чоң", "The category weights add up to more than the carcass weight", "Kategori ağırlıklarının toplamı karkas ağırlığından fazla", "Kategoriyalar vaznlari yig'indisi tusha vaznidan katta"),
        _ => "",
    };

    public static string IncompleteSales(string note) => note;
}
