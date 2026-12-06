using SkiaSharp;
using ZXing;

namespace NurMarketKassa.Services;

/// <summary>2026-12-01 (1.18.0, просьба владельца): данные бейджа кассира для печати и PDF. Только то, что видно на бумаге: код QR (случайный ключ, не пароль),
/// имя, роль, магазин и срок. Пароля сотрудника и PIN здесь нет и быть не может.</summary>
public record CashierBadgeCard(string Code, string Name, string Role, string Store, DateTimeOffset? ValidUntil);

/// <summary>2026-12-05: «QR для подтверждения удалений» — тот же бейдж без новых данных, отличается только подсказкой внизу (не «на экране входа»).</summary>
public sealed record RemovalApprovalBadgeCard(string Code, string Name, string Role, string Store, DateTimeOffset? ValidUntil)
    : CashierBadgeCard(Code, Name, Role, Store, ValidUntil);

/// <summary>Формат листа бейджа: A4 (карточка с линией обрезки) или узкая чековая лента.</summary>
public enum CashierBadgeFormat { A4, Ribbon }

/// <summary>2026-12-01: рисует бейдж кассира на SkiaSharp — PNG (для печати через драйвер Windows и буфера обмена) и PDF (SKDocument, без новых библиотек).
/// Сцена (<see cref="Scene"/>) отдельно от рисования — тест проверяет, что имя, роль, магазин и QR на месте и длинное имя не вылезает за лист.
/// Ничего не пишет на диск и в журнал: код живёт только в памяти.</summary>
public static class CashierBadgeSkia
{
    private const float MmToPt = 72f / 25.4f;
    private const float A4W = 595.28f, A4H = 841.89f;
    private const uint Ink = 0xFF111827, Soft = 0xFF5B6472;
    private const int QuietModules = 4;

    internal sealed class Scene
    {
        public float Width, Height;
        public readonly List<(string Text, SKRect Box)> Texts = new();
        public SKRect Qr;
        public int Modules;
        public readonly List<Action<SKCanvas>> Ops = new();
    }

    private static SkText T(float pt, bool bold = false, uint color = Ink, bool italic = false) => new("Arial", pt, bold, italic, false, false, color);

    /// <summary>Ширина ленты в мм по настройкам чековой печати: 58 или 80.</summary>
    public static int RibbonMm(int paperWidthMm) => paperWidthMm >= 80 ? 80 : 58;

    internal static string HintText() =>
        Tr.T("Поднесите к сканеру на экране входа", "Кирүү экранындагы сканерге жакындатыңыз", "Hold it to the scanner on the sign-in screen", "Giriş ekranındaki tarayıcıya tutun", "Kirish ekranidagi skanerga yaqinlashtiring");

    internal static string ApprovalHintText() =>
        Tr.T("Подтверждение удалений: отсканируйте в окне кода", "Өчүрүүнү ырастоо: код терезесинде сканерлеңиз", "Removal approval: scan in the code window", "Silme onayı: kod penceresinde okutun", "O'chirishni tasdiqlash: kod oynasida skanerlang");

    private static string HintFor(CashierBadgeCard card) => card is RemovalApprovalBadgeCard ? ApprovalHintText() : HintText();

    internal static string ValidityText(DateTimeOffset? until) =>
        until is { } u
            ? Tr.T("Действует до ", "Мөөнөтү: ", "Valid until ", "Geçerlilik: ", "Amal qilish muddati: ") + u.ToLocalTime().ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)
            : Tr.T("Бессрочно", "Мөөнөтсүз", "No expiry", "Süresiz", "Muddatsiz");

    internal static bool[,] Matrix(string code) // 2026-12-04: тот же QR — на памятке входа (EmployeeMemoSkia)
    {
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.MARGIN] = 0,
            [EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.M,
        };
        var m = new ZXing.QrCode.QRCodeWriter().encode(code, BarcodeFormat.QR_CODE, 0, 0, hints);
        var r = new bool[m.Width, m.Height];
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
                r[x, y] = m[x, y];
        return r;
    }

    /// <summary>Содержимое карточки сверху вниз внутри ширины <paramref name="cardW"/> от точки (x0, y0); возвращает нижнюю границу.
    /// <paramref name="scale"/> — пикселей на пункт (для PNG; QR подгоняется под целое число пикселей на модуль, чтобы край был чётким).</summary>
    private static float Compose(Scene s, CashierBadgeCard c, float x0, float y0, float cardW, float pad, float qrSize, float k, float scale)
    {
        var w = cardW - 2 * pad;
        var y = y0 + pad;

        void Center(string text, SkText st, int maxLines, float gap)
        {
            foreach (var line in SkiaText.Wrap(text, w, st, maxLines))
            {
                var lw = SkiaText.Measure(line, st);
                var lh = SkiaText.LineHeight(st);
                var x = x0 + pad + (w - lw) / 2f;
                var top = y;
                s.Texts.Add((line, new SKRect(x, top, x + lw, top + lh)));
                s.Ops.Add(cv => SkiaText.Draw(cv, line, x, top, st));
                y += lh;
            }
            y += gap;
        }

        var store = string.IsNullOrWhiteSpace(c.Store) ? "NurCRM" : c.Store.Trim();
        Center(store, T(13f * k, true, Soft), 2, 6f * k);
        Center(c.Name, T(22f * k, true), 3, 2f * k);
        if (!string.IsNullOrWhiteSpace(c.Role))
            Center(c.Role.Trim(), T(13f * k, false, Soft), 1, 8f * k);
        else
            y += 6f * k;

        var matrix = Matrix(c.Code);
        var total = matrix.GetLength(0) + 2 * QuietModules;
        var cell = Math.Max(1f / scale, MathF.Floor(Math.Min(qrSize, w) * scale / total) / scale);
        var side = cell * total;
        var qx = x0 + (cardW - side) / 2f;
        var qy = y;
        s.Qr = new SKRect(qx, qy, qx + side, qy + side);
        s.Modules = matrix.GetLength(0);
        s.Ops.Add(cv =>
        {
            using var white = new SKPaint { Color = SKColors.White };
            using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };
            cv.DrawRect(new SKRect(qx, qy, qx + side, qy + side), white);
            var n = matrix.GetLength(0);
            for (var my = 0; my < n; my++)
                for (var mx = 0; mx < n; mx++)
                    if (matrix[mx, my])
                        cv.DrawRect(new SKRect(qx + (mx + QuietModules) * cell, qy + (my + QuietModules) * cell,
                            qx + (mx + QuietModules + 1) * cell, qy + (my + QuietModules + 1) * cell), black);
        });
        y += side + 8f * k;

        Center(ValidityText(c.ValidUntil), T(11f * k, true), 1, 4f * k);
        Center(HintFor(c), T(10.5f * k, false, Soft, italic: true), 3, 2f * k);
        return y + pad;
    }

    internal static Scene BuildScene(CashierBadgeCard card, CashierBadgeFormat format, int ribbonMm = 58, float scale = 1f)
    {
        var s = new Scene();
        if (format == CashierBadgeFormat.A4)
        {
            s.Width = A4W;
            s.Height = A4H;
            const float cardW = 340f, margin = 14f; // карточка ≈120 мм, у верхней части листа; вокруг — линия обрезки
            var x0 = (A4W - cardW) / 2f;
            var y0 = 48f;
            var bottom = Compose(s, card, x0, y0, cardW, 24f, 250f, 1f, scale);
            var frame = new SKRect(x0 - margin, y0 - margin, x0 + cardW + margin, bottom + margin);
            s.Ops.Insert(0, cv =>
            {
                using var p = new SKPaint { Color = new SKColor(0xFF8A93A0), StrokeWidth = 1f, Style = SKPaintStyle.Stroke, IsAntialias = true, PathEffect = SKPathEffect.CreateDash(new[] { 6f, 4f }, 0) };
                cv.DrawRect(frame, p);
            });
            return s;
        }
        var mm = RibbonMm(ribbonMm);
        var pageW = mm * MmToPt;
        var pad = 3f * MmToPt;
        var bottomY = Compose(s, card, 0, 0, pageW, pad, pageW - 2 * pad, 0.62f, scale);
        var cutY = bottomY + 2f;
        s.Ops.Add(cv =>
        {
            using var p = new SKPaint { Color = new SKColor(0xFF8A93A0), StrokeWidth = 0.8f, Style = SKPaintStyle.Stroke, IsAntialias = true, PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0) };
            cv.DrawLine(pad, cutY, pageW - pad, cutY, p);
        });
        s.Width = pageW;
        s.Height = cutY + pad;
        return s;
    }

    private static void DrawScene(SKCanvas cv, Scene s)
    {
        cv.Clear(SKColors.White);
        foreach (var op in s.Ops)
            op(cv);
    }

    /// <summary>PNG бейджа: A4 — страница целиком (как «картинка страницы» для печати), лента — по высоте содержимого.</summary>
    public static byte[] RenderPng(CashierBadgeCard card, CashierBadgeFormat format, int ribbonMm = 58, int dpi = 200)
    {
        var scale = dpi / 72f;
        var s = BuildScene(card, format, ribbonMm, scale);
        using var bmp = new SKBitmap(new SKImageInfo((int)Math.Ceiling(s.Width * scale), (int)Math.Ceiling(s.Height * scale), SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var cv = new SKCanvas(bmp))
        {
            cv.Scale(scale);
            DrawScene(cv, s);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>PDF бейджа (SKDocument): одна страница A4 или узкая лента 58/80 мм по высоте содержимого.</summary>
    public static byte[] CreatePdf(CashierBadgeCard card, CashierBadgeFormat format, int ribbonMm = 58)
    {
        var s = BuildScene(card, format, ribbonMm, 1f);
        using var stream = new SKDynamicMemoryWStream();
        using (var doc = SKDocument.CreatePdf(stream))
        {
            var cv = doc.BeginPage(s.Width, s.Height);
            DrawScene(cv, s);
            doc.EndPage();
            doc.Close();
        }
        using var data = stream.DetachAsData();
        return data.ToArray();
    }

    /// <summary>Строки чековой ленты для ESC/POS (родной QR принтера — строка «QR&lt;TAB&gt;код»): магазин, имя, роль, QR, срок, подсказка. Ширина — по настройкам чековой печати (знаков в строке).</summary>
    public static string RibbonText(CashierBadgeCard card, int charWidth)
    {
        var w = Math.Clamp(charWidth, 20, 56);
        var sb = new System.Text.StringBuilder();
        static string Wrap(string text, int width)
        {
            var lines = new List<string>();
            var cur = "";
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var w2 = word;
                while (w2.Length > width)
                {
                    if (cur.Length > 0) { lines.Add(cur); cur = ""; }
                    lines.Add(w2[..width]);
                    w2 = w2[width..];
                }
                var cand = cur.Length == 0 ? w2 : cur + " " + w2;
                if (cand.Length <= width) cur = cand;
                else { lines.Add(cur); cur = w2; }
            }
            if (cur.Length > 0) lines.Add(cur);
            return string.Join("\n", lines.Select(l => new string(' ', Math.Max(0, (width - l.Length) / 2)) + l));
        }
        if (!string.IsNullOrWhiteSpace(card.Store))
            sb.Append(Wrap(card.Store.Trim(), w)).Append('\n');
        sb.Append('\n').Append(Wrap(card.Name, w)).Append('\n');
        if (!string.IsNullOrWhiteSpace(card.Role))
            sb.Append(Wrap(card.Role.Trim(), w)).Append('\n');
        sb.Append('\n').Append("QR\t").Append(card.Code).Append('\n');
        sb.Append(Wrap(ValidityText(card.ValidUntil), w)).Append('\n');
        sb.Append(Wrap(HintFor(card), w)).Append('\n');
        return sb.ToString();
    }
}
