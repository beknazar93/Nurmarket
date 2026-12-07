using SkiaSharp;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (1.18.2, задача 6 «памятка входа»): данные памятки нового сотрудника. Пароль сервер отдаёт один раз при создании —
/// памятка живёт только в памяти, пока открыто окно: ни в настройки, ни в журнал, ни во временные файлы программа её не пишет.
/// Намеренно класс, а не record: у record ToString() напечатал бы пароль в любом случайном журнале.</summary>
public sealed class EmployeeMemo
{
    public string Name { get; init; } = "";
    public string Role { get; init; } = "";
    public string Store { get; init; } = "";
    public string StoreAddress { get; init; } = "";
    public string Login { get; init; } = "";
    public string Password { get; init; } = "";
    public string SiteUrl { get; init; } = DefaultSiteUrl;

    /// <summary>QR-бейдж для входа в кассу, если его выпустили из окна памятки; иначе null.</summary>
    public CashierBadgeCard? Badge { get; init; }

    /// <summary>Адрес входа на сайт: тот сервер, с которым работает программа (боевой — app.nurcrm.kg).</summary>
    public static string DefaultSiteUrl => "https://" + (AppPaths.NonProductionHost ?? AppPaths.ProductionHost) + "/";
}

/// <summary>2026-12-04 (1.18.2, задача 6): лист A4 «Памятка входа» — PNG для печати и PDF, всё в памяти (как бейдж кассира).
/// Логин и пароль печатаются моноширинным шрифтом (не спутать l/1 и O/0) и никогда не обрезаются — длинные переносятся по знакам.</summary>
public static class EmployeeMemoSkia
{
    private const float A4W = 595.28f, A4H = 841.89f, Margin = 48f;
    private const uint Ink = 0xFF111827, Soft = 0xFF5B6472, Warn = 0xFF8A1C1C;
    private const int QuietModules = 4;

    internal sealed class Scene
    {
        public float Width = A4W, Height = A4H;
        public readonly List<(string Text, SKRect Box)> Texts = new();
        public SKRect Qr;
        public SKRect Warning;
        public readonly List<Action<SKCanvas>> Ops = new();
    }

    private static SkText T(float pt, bool bold = false, uint color = Ink) => new("Arial", pt, bold, false, false, false, color);

    private static SkText Mono(float pt) => new("Consolas", pt, true, false, false, false, Ink);

    public static string Title() => Tr.T("Памятка входа", "Кирүү эскертмеси", "Sign-in memo", "Giriş notu", "Kirish eslatmasi");

    public static string LoginLabel() => Tr.T("Логин", "Логин", "Login", "Kullanıcı adı", "Login");

    public static string PasswordLabel() => Tr.T("Пароль", "Сырсөз", "Password", "Şifre", "Parol");

    public static string SiteLabel() => Tr.T("Адрес входа", "Кирүү дареги", "Sign-in address", "Giriş adresi", "Kirish manzili");

    public static string WarningText(bool withBadge) =>
        (withBadge
            ? Tr.T("Храните памятку надёжно: здесь пароль и рабочий QR-ключ.", "Эскертмени ишенимдүү сактаңыз: мында сырсөз жана иштеген QR-ачкыч бар.",
                "Keep this memo safe: it holds the password and a working QR key.", "Bu notu güvenle saklayın: içinde şifre ve çalışan QR anahtarı var.",
                "Eslatmani ishonchli saqlang: bu yerda parol va ishlaydigan QR-kalit bor.")
            : Tr.T("Храните памятку надёжно: здесь пароль.", "Эскертмени ишенимдүү сактаңыз: мында сырсөз бар.",
                "Keep this memo safe: it holds the password.", "Bu notu güvenle saklayın: içinde şifre var.", "Eslatmani ishonchli saqlang: bu yerda parol bor."))
        + " " + Tr.T("Не фотографируйте и не пересылайте в общие чаты. Пароль показывается один раз — программа его не хранит. Если памятка потерялась или её увидел посторонний, сразу сообщите владельцу.",
            "Сүрөткө тартпаңыз жана жалпы чаттарга жөнөтпөңүз. Сырсөз бир жолу көрсөтүлөт — программа аны сактабайт. Эскертме жоголсо же аны бөтөн адам көрсө, дароо ээсине айтыңыз.",
            "Do not photograph it or forward it to group chats. The password is shown once — the program does not keep it. If the memo is lost or someone else has seen it, tell the owner at once.",
            "Fotoğrafını çekmeyin ve grup sohbetlerine göndermeyin. Şifre bir kez gösterilir — program onu saklamaz. Not kaybolursa veya başkası görürse hemen sahibine bildirin.",
            "Suratga olmang va umumiy chatlarga yubormang. Parol bir marta ko'rsatiladi — dastur uni saqlamaydi. Eslatma yo'qolsa yoki uni begona odam ko'rsa, darhol egasiga xabar bering.");

    internal static Scene BuildScene(EmployeeMemo m, float scale = 1f)
    {
        var s = new Scene();
        const float w = A4W - 2 * Margin;
        var y = Margin;

        void Line(string text, SkText st, float gap, float x = Margin, float width = w)
        {
            foreach (var line in SkiaText.Wrap(text, width, st))
            {
                var lw = SkiaText.Measure(line, st);
                var lh = SkiaText.LineHeight(st);
                var top = y;
                var left = x;
                s.Texts.Add((line, new SKRect(left, top, left + lw, top + lh)));
                s.Ops.Add(cv => SkiaText.Draw(cv, line, left, top, st));
                y += lh;
            }
            y += gap;
        }

        void Field(string label, string value, SkText st)
        {
            Line(label, T(11f, false, Soft), 1f);
            Line(value, st, 12f);
        }

        var store = string.IsNullOrWhiteSpace(m.Store) ? "NurCRM" : m.Store.Trim();
        Line(store, T(13f, true, Soft), 1f);
        if (!string.IsNullOrWhiteSpace(m.StoreAddress))
            Line(m.StoreAddress.Trim(), T(11f, false, Soft), 1f);
        y += 10f;
        Line(Title(), T(24f, true), 12f);
        if (!string.IsNullOrWhiteSpace(m.Name))
            Line(m.Name.Trim(), T(18f, true), 2f);
        if (!string.IsNullOrWhiteSpace(m.Role))
            Line(m.Role.Trim(), T(12f, false, Soft), 2f);
        y += 12f;

        Field(LoginLabel(), m.Login, Mono(17f));
        Field(PasswordLabel(), m.Password, Mono(21f));
        Field(SiteLabel(), m.SiteUrl, T(14f, true));

        if (m.Badge is { } badge)
        {
            y += 4f;
            Line(Tr.T("QR для входа в кассу", "Кассага кирүү үчүн QR", "QR for signing in to the till", "Kasaya giriş için QR", "Kassaga kirish uchun QR"), T(13f, true), 6f);
            var matrix = CashierBadgeSkia.Matrix(badge.Code);
            var total = matrix.GetLength(0) + 2 * QuietModules;
            var cell = Math.Max(1f / scale, MathF.Floor(170f * scale / total) / scale);
            var side = cell * total;
            var qy = y;
            s.Qr = new SKRect(Margin, qy, Margin + side, qy + side);
            s.Ops.Add(cv =>
            {
                using var white = new SKPaint { Color = SKColors.White };
                using var black = new SKPaint { Color = SKColors.Black, IsAntialias = false };
                cv.DrawRect(new SKRect(Margin, qy, Margin + side, qy + side), white);
                var n = matrix.GetLength(0);
                for (var my = 0; my < n; my++)
                    for (var mx = 0; mx < n; mx++)
                        if (matrix[mx, my])
                            cv.DrawRect(new SKRect(Margin + (mx + QuietModules) * cell, qy + (my + QuietModules) * cell,
                                Margin + (mx + QuietModules + 1) * cell, qy + (my + QuietModules + 1) * cell), black);
            });
            // справа от QR — срок и подсказка
            var textX = Margin + side + 16f;
            var textW = A4W - Margin - textX;
            y = qy + 14f;
            Line(CashierBadgeSkia.ValidityText(badge.ValidUntil), T(12f, true), 8f, textX, textW);
            Line(CashierBadgeSkia.HintText(), T(11f, false, Soft), 0f, textX, textW);
            y = Math.Max(y, qy + side) + 12f;
        }

        y += 6f;
        var boxTop = y;
        y += 12f;
        Line(WarningText(m.Badge is not null), T(12f, true, Warn), 0f, Margin + 14f, w - 28f);
        y += 12f;
        var box = new SKRect(Margin, boxTop, A4W - Margin, y);
        s.Warning = box;
        s.Ops.Add(cv =>
        {
            using var p = new SKPaint { Color = new SKColor(Warn), StrokeWidth = 1.2f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            cv.DrawRoundRect(box, 8f, 8f, p);
        });
        return s;
    }

    private static void DrawScene(SKCanvas cv, Scene s)
    {
        cv.Clear(SKColors.White);
        foreach (var op in s.Ops)
            op(cv);
    }

    /// <summary>PNG страницы A4 — для печати через драйвер Windows/CUPS.</summary>
    public static byte[] RenderPng(EmployeeMemo memo, int dpi = 200)
    {
        var scale = dpi / 72f;
        var s = BuildScene(memo, scale);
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

    /// <summary>PDF памятки: одна страница A4. На диск попадает только если человек сам выбрал «Сохранить PDF».</summary>
    public static byte[] CreatePdf(EmployeeMemo memo)
    {
        var s = BuildScene(memo);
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

    /// <summary>Печать A4 выбранным принтером. Блокирующая — из Task.Run. Возвращает текст ошибки или null; пароль и QR в журнал не пишутся.</summary>
    public static string? Print(string printer, EmployeeMemo memo)
    {
        try
        {
            var error = ClientDocPrint.Print(printer, Title(), new[] { RenderPng(memo) });
            if (error is null)
                PosLogger.Log("Памятка входа сотрудника отправлена на печать.", "STAFF");
            return error;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Памятка входа: печать не удалась ({ex.GetType().Name}).", "PRINTER");
            return Tr.T("Не удалось напечатать: ", "Басып чыгаруу мүмкүн болгон жок: ", "Could not print: ", "Yazdırılamadı: ", "Chop etib bo'lmadi: ") + ServerOutageMonitor.PrintFailureText(ex);
        }
    }
}
