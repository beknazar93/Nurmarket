using System.IO;

namespace NurMarketKassa.Services;

/// <summary>2026-12-01 (владелец: «QR-код невозможно настроить»): размер, положение и подпись QR на чеке. Значения по умолчанию = то, что печаталось после правки
/// QR картинкой: средний (модуль 6 точек), по центру, подпись «Электронный чек».</summary>
public static class ReceiptQrSizes
{
    /// <summary>Тестовая ссылка для пробной печати QR и предпросмотра — без секретов.</summary>
    public const string TestUrl = "https://app.nurcrm.kg/r/TEST-QR-0000000000000000";

    /// <summary>0 — маленький, 1 — средний, 2 — большой → модуль QR в точках (203 dpi: 8 точек = 1 мм).</summary>
    public static int ModuleDots(int size) => size switch { 0 => 4, 2 => 8, _ => 6 };

    /// <summary>Размер QR на чеке в графическом режиме (стороны квадрата в точках); раньше был 88 точек (11 мм) — плохо сканировался.</summary>
    public static int GraphicPx(int size) => size switch { 0 => 120, 2 => 240, _ => 176 };

    /// <summary>0 — слева, 1 — по центру, 2 — справа; всё прочее — по центру.</summary>
    public static int Align(int align) => align is 0 or 2 ? align : 1;

    /// <summary>Подпись над QR: null — стандартная «Электронный чек»; пустая строка — без подписи.</summary>
    public static string Caption(string? custom)
    {
        if (custom is null)
            return Tr.T("Электронный чек", "Электрондук чек", "E-receipt", "E-fiş", "Elektron chek");
        var t = custom.Trim();
        return t.Length > 40 ? t[..40] : t;
    }

    /// <summary>Отступ слева для квадрата <paramref name="size"/> на ширине <paramref name="paper"/> по положению.</summary>
    public static int Left(int size, int align, int paper) =>
        Math.Max(0, Align(align) switch { 0 => 0, 2 => paper - size, _ => (paper - size) / 2 });

    /// <summary>Раскладка QR на ленте шириной <paramref name="paperDots"/> точек: масштаб (точек на модуль; 0 — не помещается даже при 3), отступ слева, сторона.
    /// Одна и та же для печати и для предпросмотра в настройках.</summary>
    public static (int scale, int left, int size) Layout(int modules, int moduleDots, int align, int paperDots)
    {
        var scale = modules <= 0 ? 0 : Math.Min(Math.Clamp(moduleDots, 3, 12), paperDots / modules);
        if (scale < 3)
            return (0, 0, 0);
        var size = modules * scale;
        var left = Align(align) switch { 0 => 0, 2 => paperDots - size, _ => (paperDots - size) / 2 };
        return (scale, Math.Max(0, left), size);
    }
}

/// <summary>2026-12-02 («Редактор чека»: отступы и QR прямо в редакторе): «вид ленты» — отступы сверху/снизу (мм) и QR (размер, положение, подпись). Лежит в тех же полях
/// UserPreferences, что и карточка «Отступы и QR чека» на странице «Печать» (одна правда); редактор держит копию, пока не нажато «Сохранить».</summary>
public readonly record struct ReceiptTapeLook(int TopMm, int BottomMm, int QrSize, int QrAlign, string? QrCaption)
{
    /// <summary>Значения по умолчанию (как у новой установки): отступ сверху 0, снизу 8 мм, QR средний по центру, стандартная подпись.</summary>
    public static ReceiptTapeLook Default => new(ReceiptMargins.DefaultTopMm, ReceiptMargins.DefaultBottomMm, 1, 1, null);

    public static ReceiptTapeLook From(UserPreferences p) =>
        new(ReceiptMargins.ClampMm(p.ReceiptTopMarginMm), ReceiptMargins.ClampMm(p.ReceiptBottomMarginMm),
            Math.Clamp(p.ReceiptQrSize, 0, 2), ReceiptQrSizes.Align(p.ReceiptQrAlign), p.ReceiptQrCaption);

    public void ApplyTo(UserPreferences p)
    {
        p.ReceiptTopMarginMm = ReceiptMargins.ClampMm(TopMm);
        p.ReceiptBottomMarginMm = ReceiptMargins.ClampMm(BottomMm);
        p.ReceiptQrSize = Math.Clamp(QrSize, 0, 2);
        p.ReceiptQrAlign = ReceiptQrSizes.Align(QrAlign);
        p.ReceiptQrCaption = QrCaption;
    }
}

/// <summary>2026-12-01 (владелец: «очень большой отступ сверху и снизу чека»): отступы чековой печати в мм (203 dpi: 8 точек = 1 мм).
/// Раньше после последней строки шли LF + «ESC d 3» (около 17 мм) и затем GS V 66 0 (промотка до ножа) — пустого места 20+ мм.
/// Теперь добавочная промотка — настраиваемая, по умолчанию 8 мм (нож у большинства принтеров в 5–8 мм от головки; GS V 66 0 прокручивает ещё и сам).</summary>
public static class ReceiptMargins
{
    public const int MaxMm = 30;
    public const int DefaultTopMm = 0;
    public const int DefaultBottomMm = 8;
    public const int DotsPerMm = 8;

    public static int ClampMm(int mm) => Math.Clamp(mm, 0, MaxMm);

    /// <summary>2026-12-02 («Редактор чека»: отступы прямо в редакторе): значение поля → мм; пустое/нечисловое (null) — не меняет прежнее.</summary>
    public static int Pick(decimal? fieldValue, int previousMm) =>
        fieldValue is { } v ? ClampMm((int)Math.Round(v, MidpointRounding.AwayFromZero)) : ClampMm(previousMm);

    public static int TopMm => ClampMm(UserPreferences.Instance.ReceiptTopMarginMm);
    public static int BottomMm => ClampMm(UserPreferences.Instance.ReceiptBottomMarginMm);

    public static int MmToDots(int mm) => ClampMm(mm) * DotsPerMm;

    /// <summary>ESC J n — подача на n точек (по 255 за команду); 0 — ничего.</summary>
    public static void WriteFeedDots(Stream s, int dots)
    {
        while (dots > 0)
        {
            var n = Math.Min(dots, 255);
            s.Write(new byte[] { 0x1B, 0x4A, (byte)n });
            dots -= n;
        }
    }

    /// <summary>Верхний отступ — сразу после инициализации, до первой строки.</summary>
    public static void WriteTop(Stream s) => WriteFeedDots(s, MmToDots(TopMm));

    /// <summary>Нижний отступ и отрез (GS V 66 0 — сам прокручивает до ножа).</summary>
    public static void WriteBottomAndCut(Stream s)
    {
        WriteFeedDots(s, MmToDots(BottomMm));
        s.Write(new byte[] { 0x1D, 0x56, 0x42, 0x00 });
    }
}
