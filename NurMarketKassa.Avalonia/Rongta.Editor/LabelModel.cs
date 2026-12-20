using System.Text.Json;
using Avalonia;
using Rongta.Scales;

namespace Rongta.Editor;

public enum LabelKind { Field, Text, Line, Box, Image }

/// <summary>Одна часть этикетки. Координаты в точках весов: 8 точек = 1 мм.</summary>
public sealed class LabelItem
{
    public LabelKind Kind { get; set; }
    public RongtaField Field { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    /// <summary>Шрифт весов для полей, высота букв для надписей.</summary>
    public int Size { get; set; }
    /// <summary>Надпись, подпись над полем или заголовок рамки.</summary>
    public string Text { get; set; } = "";
    public byte[]? Picture { get; set; }
    /// <summary>Рисунок, который уже был на весах одним куском. Не двигается.</summary>
    public bool Fixed { get; set; }
}

public sealed class LabelProject
{
    public int W { get; set; } = 448;
    public int H { get; set; } = 320;
    public List<LabelItem> Items { get; set; } = new();

    public LabelProject Clone() => FromJson(ToJson());
    public string ToJson() => JsonSerializer.Serialize(this);

    public static LabelProject FromJson(string json) => JsonSerializer.Deserialize<LabelProject>(json) is { W: >= RongtaLabel.MinWidth and <= RongtaLabel.MaxWidth, H: >= RongtaLabel.MinHeight and <= RongtaLabel.MaxHeight } p
        ? p : throw new RongtaException("Макет повреждён.");
}

/// <summary>Что напечатают весы для одного товара: нужно, чтобы показать этикетку «как на бумаге».</summary>
public sealed record LabelSample(string Name, decimal Price, int Lf, long Code, int ShelfLife, decimal Kg)
{
    /// <summary>2026-12-19: учебный образец (не настоящий товар): его название показывается на языке этикетки.</summary>
    public bool Demo { get; init; }

    public static readonly LabelSample Default = new("Бананы", 120, 14, 14, 15, 0.375m) { Demo = true };

    /// <summary>ШК весов: 21 + код 5 цифр + граммы 5 цифр + контрольная цифра.</summary>
    public string Barcode
    {
        get
        {
            var s = "21" + ((Code == 0 ? Lf : Code) % 100000).ToString("D5") + ((int)(Kg * 1000) % 100000).ToString("D5");
            var sum = s.Select((c, i) => (c - '0') * (i % 2 == 1 ? 3 : 1)).Sum();
            return s + (10 - sum % 10) % 10;
        }
    }

    public string Text(RongtaField f) => f switch
    {
        RongtaField.Barcode => Barcode,
        RongtaField.Name => Demo ? LabelLang.Print(Name) : Name,
        // 2026-12-19: «/Кг» и «Кг» после цены и веса печатают сами весы своим шрифтом (настройки 0x0D, 0x0E), их язык не меняется: на экране показываем как напечатают весы.
        RongtaField.PricePerKg => Price.ToString("0.00").Replace('.', ',') + "/Кг",
        RongtaField.Weight => Kg.ToString("0.000").Replace('.', ',') + "Кг",
        RongtaField.Total => (Price * Kg).ToString("0.00").Replace('.', ','),
        RongtaField.BestBefore => DateTime.Today.AddDays(ShelfLife).ToString("dd-MM-yy"),
        RongtaField.PackedOn => DateTime.Today.ToString("dd-MM-yy"),
        RongtaField.Code => Lf.ToString(),
        RongtaField.PackedAt => "12:30",
        _ => "",
    };
}

public sealed record LabelProblem(string Text, bool Blocks, string Button, Action<LabelDocument> Fix);

/// <summary>Правила этикетки без экрана: размеры, отмена, подсказки, готовые макеты. Проверяется тестами.</summary>
public sealed class LabelDocument
{
    /// <summary>Клетка шрифта весов: ширина, высота.</summary>
    internal static readonly IReadOnlyDictionary<int, (int W, int H)> Fonts = new Dictionary<int, (int, int)>
    {
        [0] = (8, 16), [1] = (8, 24), [2] = (16, 32), [3] = (24, 72), [6] = (32, 32), [9] = (16, 48), [10] = (32, 64),
    };

    private static readonly Dictionary<int, string> FontNames = new() { [0] = "самый мелкий", [1] = "мелкий", [2] = "обычный", [3] = "огромные цифры", [6] = "широкий", [9] = "высокий", [10] = "крупный" }; // 2026-12-19: названия переводятся при показе (SizeName)

    public sealed record FieldInfo(RongtaField Field, string Title, string Caption, int[] Fonts);

    /// <summary>Порядок = порядок в списке на экране.</summary>
    public static readonly IReadOnlyList<FieldInfo> FieldList = new FieldInfo[]
    {
        new(RongtaField.Name, "Название товара", "", new[] { 0, 1, 2, 9, 6, 10 }),
        new(RongtaField.Weight, "Вес", "Вес", new[] { 0, 1, 2, 9, 6, 10 }),
        new(RongtaField.PricePerKg, "Цена за кг", "Цена за кг", new[] { 0, 1, 2, 9, 6, 10 }),
        new(RongtaField.Total, "Сумма к оплате", "", new[] { 2, 9, 6, 10, 3 }),
        new(RongtaField.Barcode, "Штрихкод", "", Array.Empty<int>()),
        new(RongtaField.PackedOn, "Дата упаковки", "Упаковано", new[] { 0, 1, 2, 9, 6 }),
        new(RongtaField.BestBefore, "Годен до", "Годен до", new[] { 0, 1, 2, 9, 6 }),
        new(RongtaField.PackedAt, "Время упаковки", "Время", new[] { 0, 1, 2, 9, 6 }),
        new(RongtaField.Code, "Код товара", "Код", new[] { 0, 1, 2, 9, 6 }),
    };

    public static readonly IReadOnlyList<string> Templates = new[] { "Аккуратная", "Крупная сумма", "С названием магазина", "Только главное" };

    /// <summary>2026-12-19: надписи готовых макетов и подписи частей, которые печатаются на бумаге и переводятся на язык этикетки (русская строка = ключ в таблице перевода).
    /// Свои надписи человека сюда не входят: их программа не трогает.</summary>
    private static readonly string[] PrintTexts = FieldList.Select(f => f.Caption).Where(c => c.Length > 0).Concat(new[] { "Дата", "сом", "ИТОГО, сом", "МОЙ МАГАЗИН" }).Distinct().ToArray();

    /// <summary>Русский ключ печатной надписи, если текст — одна из них на любом из пяти языков; иначе null.</summary>
    private static string? PrintKey(string text) =>
        PrintTexts.FirstOrDefault(k => k == text || LabelLang.Codes.Any(code => Loc.TranslateTo(code, k) == text));

    /// <summary>«Перевести подписи на язык этикетки»: готовые подписи (Упаковано, Время, ИТОГО, сом…) в этом макете меняются на язык этикетки, свои надписи остаются. Возвращает, сколько подписей изменено.</summary>
    public int Relabel()
    {
        var changed = new List<LabelItem>();
        foreach (var i in Project.Items.Where(i => !i.Fixed && i.Kind is LabelKind.Field or LabelKind.Text or LabelKind.Box && i.Text.Length > 0))
            if (PrintKey(i.Text) is { } key && LabelLang.Print(key) is var now && now != i.Text)
            {
                i.Text = now;
                changed.Add(i);
            }
        if (changed.Count > 0)
        {
            foreach (var i in changed)
                KeepInside(i);
            Commit();
        }
        return changed.Count;
    }

    private const int CaptionSize = 16, CaptionGap = 18, TitleBar = 26, SolidTitle = 36, MaxHistory = 80;
    private readonly List<string> _past = new();
    private readonly List<string> _future = new();
    private string _now;

    public LabelDocument(LabelProject? project = null)
    {
        Project = project ?? Fresh(0, 448, 320);
        _now = Project.ToJson();
    }

    public LabelProject Project { get; private set; }
    public LabelSample Sample { get; set; } = LabelSample.Default;
    public LabelItem? Selected { get; set; }
    public bool CanUndo => _past.Count > 0;
    public bool CanRedo => _future.Count > 0;
    /// <summary>Запомнено новое состояние: пора перерисовать.</summary>
    public event Action? Changed;

    /// <summary>Запомнить шаг для «Отменить».</summary>
    public void Commit()
    {
        var s = Project.ToJson();
        if (s != _now)
        {
            _past.Add(_now);
            if (_past.Count > MaxHistory)
                _past.RemoveAt(0);
            _future.Clear();
            _now = s;
        }
        Changed?.Invoke();
    }

    public void Undo() => Step(_past, _future);
    public void Redo() => Step(_future, _past);

    private void Step(List<string> from, List<string> to)
    {
        if (from.Count == 0)
            return;
        to.Add(_now);
        _now = from[^1];
        from.RemoveAt(from.Count - 1);
        Project = LabelProject.FromJson(_now);
        Selected = null;
        Changed?.Invoke();
    }

    public void Open(LabelProject project)
    {
        Project = project.Clone();
        Selected = null;
        Commit();
    }

    // ---------- части ----------

    public static FieldInfo? Info(RongtaField f) => FieldList.FirstOrDefault(i => i.Field == f);

    public static string NameOf(LabelItem i) => i.Kind switch
    {
        LabelKind.Field => Info(i.Field) is { } info ? Loc.T(info.Title) : Loc.F("Поле {0}", (int)i.Field), // 2026-12-19: названия частей на языке кассы (в тестах Loc пустой, остаётся русский)
        LabelKind.Text => "«" + i.Text + "»",
        LabelKind.Line => Loc.T("Линия"),
        LabelKind.Box => i.Text.Length > 0 ? Loc.F("Рамка «{0}»", i.Text) : Loc.T("Рамка"),
        _ => i.Fixed ? Loc.T("Рисунок с весов") : Loc.T("Картинка"),
    };

    public static string SizeName(LabelItem i) => i.Kind == LabelKind.Text ? (i.Size / 8.0).ToString("0.0").Replace('.', ',') + " " + Loc.T("мм") : Loc.T(FontNames.GetValueOrDefault(i.Size, "особый"));

    public LabelItem? Find(RongtaField f) => Project.Items.FirstOrDefault(i => i.Kind == LabelKind.Field && i.Field == f);

    /// <summary>Сколько места часть занимает на бумаге.</summary>
    public Rect Area(LabelItem i)
    {
        if (i.Kind == LabelKind.Text)
            return new Rect(i.X, i.Y, LabelPainter.TextWidth(i.Text, i.Size), Math.Round(i.Size * .95));
        if (i.Kind != LabelKind.Field)
            return new Rect(i.X, i.Y, i.W, i.H);
        if (i.Field == RongtaField.Barcode)
            return new Rect(i.X, i.Y, 196, 84);
        var (w, h) = FontOf(i);
        var pad = i.Size == 3 ? 0 : h / 8;
        var n = Math.Max(1, Sample.Text(i.Field).Length) * w;
        if (i.Field == RongtaField.Name)
        {
            n = Math.Min(Project.W - 8, n);
            return new Rect((Project.W - n) / 2, i.Y + pad, n, h - 2 * pad);
        }
        return i.Text.Length == 0
            ? new Rect(i.X, i.Y + pad, n, h - 2 * pad)
            : new Rect(i.X, i.Y - CaptionGap, Math.Max(n, LabelPainter.TextWidth(i.Text, CaptionSize)), h - pad + CaptionGap);
    }

    internal static (int W, int H) FontOf(LabelItem i) => Fonts.TryGetValue(i.Size, out var f) ? f : Fonts[2];

    /// <summary>Вернуть часть внутрь бумаги.</summary>
    public void KeepInside(LabelItem i)
    {
        var a = Area(i);
        double P(double at, double len, double max) => at < 0 ? -at : at + len > max ? Math.Max(-at, max - at - len) : 0;
        if (!(i.Kind == LabelKind.Field && i.Field == RongtaField.Name))
            i.X += (int)Math.Round(P(a.X, a.Width, Project.W));
        i.Y = Math.Max(0, i.Y + (int)Math.Round(P(a.Y, a.Height, Project.H)));
    }

    /// <summary>Рамка везёт с собой всё, что целиком внутри неё.</summary>
    public IReadOnlyList<LabelItem> Riders(LabelItem box)
    {
        if (box.Kind != LabelKind.Box)
            return Array.Empty<LabelItem>();
        var outer = Area(box).Inflate(4);
        return Project.Items.Where(i => i != box && !i.Fixed && !(i.Kind == LabelKind.Field && i.Field == RongtaField.Name) && outer.Contains(Area(i))).ToList();
    }

    public void Move(LabelItem i, int dx, int dy, IReadOnlyList<LabelItem>? riders = null)
    {
        if (i.Fixed)
            return;
        riders ??= Riders(i);
        var (x, y) = (i.X, i.Y);
        if (!(i.Kind == LabelKind.Field && i.Field == RongtaField.Name))
            i.X += dx;
        i.Y += dy;
        KeepInside(i);
        foreach (var r in riders)
        {
            r.X += i.X - x;
            r.Y += i.Y - y;
        }
    }

    public void Add(LabelItem i)
    {
        Project.Items.Add(i);
        Place(i);
        Selected = i;
        Commit();
    }

    public void Toggle(RongtaField f)
    {
        if (Find(f) is { } old)
        {
            Remove(old);
            return;
        }
        Add(new LabelItem { Kind = LabelKind.Field, Field = f, Size = f == RongtaField.Total ? 3 : 2, Text = LabelLang.Print(Info(f)?.Caption ?? ""), Y = 12 }); // 2026-12-19: подпись на языке этикетки
    }

    public void Remove(LabelItem i)
    {
        Project.Items.Remove(i);
        if (Selected == i)
            Selected = null;
        Commit();
    }

    /// <summary>Найти новой части свободное место.</summary>
    private void Place(LabelItem i)
    {
        if (i.Kind == LabelKind.Field && i.Field == RongtaField.Name)
            return;
        var busy = Project.Items.Where(q => q != i && q.Kind != LabelKind.Image).Select(q => Area(q).Inflate(4)).ToList();
        var cap = i.Kind == LabelKind.Field && i.Text.Length > 0 ? CaptionGap : 0;
        for (var y = 8; y < Project.H - 20; y += 8)
            for (var x = 24; x < Project.W - 40; x += 16)
            {
                (i.X, i.Y) = (x, y + cap);
                var a = Area(i);
                if (a.Right <= Project.W - 20 && a.Bottom <= Project.H - 6 && !busy.Any(b => b.Intersects(a)))
                    return;
            }
        (i.X, i.Y) = (24, Project.H / 2);
        KeepInside(i);
    }

    public void Resize(LabelItem i, int step)
    {
        if (i.Kind == LabelKind.Text)
            i.Size = Math.Clamp(i.Size + step * 2, 10, 72);
        else if (i.Kind == LabelKind.Field && Info(i.Field) is { Fonts.Length: > 0 } info)
            i.Size = info.Fonts[Math.Clamp(Math.Max(0, Array.IndexOf(info.Fonts, i.Size)) + step, 0, info.Fonts.Length - 1)];
        else if (i.Kind == LabelKind.Line)
        {
            if (i.W >= i.H)
                i.H = Math.Clamp(i.H + step, 2, 14);
            else
                i.W = Math.Clamp(i.W + step, 2, 14);
        }
        KeepInside(i);
        Commit();
    }

    // ---------- подсказки ----------

    public IReadOnlyList<LabelProblem> Problems()
    {
        var all = new List<LabelProblem>();
        var items = Project.Items.Where(i => !i.Fixed).ToList();
        var area = items.ToDictionary(i => i, Area);
        if (Find(RongtaField.Barcode) is null)
            all.Add(new(Loc.T("Нет штрихкода: касса не сможет прочитать этикетку."), false, "Вернуть", d => d.Toggle(RongtaField.Barcode)));
        foreach (var i in items.Where(i => !new Rect(0, 0, Project.W, Project.H).Contains(area[i])))
            all.Add(new(Loc.F("{0}: не помещается.", NameOf(i)), true, "Исправить", d =>
            {
                if (i.Kind is LabelKind.Line or LabelKind.Box or LabelKind.Image)
                    (i.W, i.H) = (Math.Min(i.W, d.Project.W), Math.Min(i.H, d.Project.H));
                else if (area[i].Width > d.Project.W && i.Kind == LabelKind.Field)
                    i.Size = 2;
                d.KeepInside(i);
                d.Commit();
            }));
        for (var x = 0; x < items.Count; x++)
            for (var y = x + 1; y < items.Count; y++)
                if (Touching(items[x], area[items[x]], items[y], area[items[y]]))
                {
                    var second = items[y];
                    all.Add(new(Loc.F("{0} и {1}: налезают друг на друга.", NameOf(items[x]), NameOf(second)), false, "Показать", d => d.Show(second)));
                }
        if (Find(RongtaField.Barcode) is { } bar)
        {
            var a = area[bar];
            if (a.X < 16 || a.Right > Project.W - 12)
                all.Add(new(Loc.T("Штрихкод у самого края: сканер может не прочитать."), false, "Исправить", d =>
                {
                    bar.X = a.X < 16 ? 22 : d.Project.W - 196 - 22;
                    d.Commit();
                }));
            var quiet = new Rect(a.X - 12, a.Y + 2, a.Width + 24, a.Height - 4);
            foreach (var i in items.Where(i => i != bar && i.Kind != LabelKind.Box && quiet.Intersects(area[i]) && !a.Deflate(1).Intersects(area[i])))
                all.Add(new(Loc.F("{0} слишком близко к штрихкоду.", NameOf(i)), false, "Показать", d => d.Show(i)));
        }
        if (Find(RongtaField.Total) is { } sum && area[sum].Right <= Project.W && sum.X + 7 * FontOf(sum).W > Project.W - 4)
            all.Add(new(Loc.T("Сумма от 1000 сом не поместится: сдвиньте её левее."), false, "Исправить", d =>
            {
                sum.X = Math.Max(0, d.Project.W - 7 * FontOf(sum).W - 20);
                d.Commit();
            }));
        return all.OrderByDescending(p => p.Blocks).ToList();
    }

    private void Show(LabelItem i)
    {
        Selected = i;
        Changed?.Invoke();
    }

    private static bool Touching(LabelItem i, Rect a, LabelItem j, Rect b)
    {
        if (!a.Deflate(1).Intersects(b.Deflate(1)))
            return false;
        // Внутри рамки стоять можно, на её заголовке нельзя.
        bool InBox(LabelItem box, Rect outer, Rect inner)
        {
            var top = box.Text.Length == 0 ? 2 : box.H <= SolidTitle ? box.H : TitleBar - 1;
            return inner.X >= outer.X && inner.Right <= outer.Right && inner.Y >= outer.Y + top && inner.Bottom <= outer.Bottom + 1;
        }
        return !(i.Kind == LabelKind.Box && InBox(i, a, b) || j.Kind == LabelKind.Box && InBox(j, b, a));
    }

    // ---------- размер и готовые макеты ----------

    public static string PaperName(int w, int h) => (w == 448 ? 58 : w / 8) + " × " + h / 8 + " " + Loc.T("мм");

    /// <summary>Перенести макет на другую бумагу, сохранив расположение.</summary>
    public static LabelProject ScaleTo(LabelProject p, int w, int h)
    {
        var q = p.Clone();
        if (q.W == w && q.H == h)
            return q;
        double kx = (double)w / p.W, ky = (double)h / p.H, k = Math.Min(kx, ky);
        int R(double v) => (int)Math.Round(v);
        (q.W, q.H) = (w, h);
        var doc = new LabelDocument(q);
        foreach (var i in q.Items)
        {
            if (i.Fixed)
            {
                (i.W, i.H) = (R(i.W * kx), R(i.H * ky));
                continue;
            }
            (i.X, i.Y) = (R(i.X * kx), R(i.Y * ky));
            if (i.Kind == LabelKind.Box)
                (i.W, i.H) = (R(i.W * kx), Math.Max(8, R(i.H * ky)));
            if (i.Kind == LabelKind.Image)
                (i.W, i.H) = (R(i.W * k), Math.Max(8, R(i.H * k)));
            if (i.Kind == LabelKind.Line)
                (i.W, i.H) = i.W >= i.H ? (R(i.W * kx), i.H) : (i.W, R(i.H * ky));
            if (i.Kind == LabelKind.Text)
                i.Size = Math.Max(10, R(i.Size * Math.Min(1.3, k)));
            if (i.Kind == LabelKind.Field && i.Size == 3 && k < .75)
                i.Size = 9;
            doc.KeepInside(i);
        }
        return q;
    }

    /// <summary>Готовый макет под размер. Для маленькой бумаги части свои, а не сжатые большие.</summary>
    public static LabelProject Fresh(int template, int w, int h)
    {
        if (h < 200 || w < 320)
            return ScaleTo(New(240, 160, F(RongtaField.Name, 0, 0, 1), F(RongtaField.Weight, 22, 36, 1, ""), F(RongtaField.Total, 112, 32, 2), F(RongtaField.Barcode, 22, 72)), w, h);
        if (h < 240)
            return ScaleTo(New(320, 200, F(RongtaField.Name, 0, 0), L(12, 34, 296, 2), F(RongtaField.Weight, 16, 38, 2, ""), F(RongtaField.PricePerKg, 16, 72, 1, ""),
                F(RongtaField.Total, 172, 42, 9), F(RongtaField.Barcode, 16, 108), F(RongtaField.PackedOn, 232, 142, 1, "Дата")), w, h);
        if (w < 448)
            return ScaleTo(New(320, 240, F(RongtaField.Name, 0, 2), L(12, 40, 296, 3), F(RongtaField.Weight, 16, 68), F(RongtaField.PricePerKg, 16, 116, 1),
                F(RongtaField.Total, 148, 60, 3), F(RongtaField.Barcode, 16, 150), F(RongtaField.PackedOn, 228, 176, 1, "Дата")), w, h);
        if (h < 296)
            return ScaleTo(New(448, 240, F(RongtaField.Name, 0, 2), L(22, 40, 406, 3), F(RongtaField.Weight, 24, 68), F(RongtaField.PricePerKg, 24, 114), F(RongtaField.Total, 224, 60, 3),
                T("сом", 380, 110, 18), F(RongtaField.Barcode, 22, 150), F(RongtaField.PackedOn, 262, 164), F(RongtaField.BestBefore, 262, 208)), w, h);
        var p = template switch
        {
            1 => New(448, 320, F(RongtaField.Name, 0, 8), B(22, 52, 406, 112, "ИТОГО, сом"), F(RongtaField.Total, 146, 82, 3), F(RongtaField.Barcode, 22, 208),
                F(RongtaField.Weight, 250, 200), F(RongtaField.PricePerKg, 250, 262)),
            2 => New(448, 320, B(22, 8, 406, 32, "МОЙ МАГАЗИН"), F(RongtaField.Name, 0, 44), L(22, 82, 406, 3), F(RongtaField.Weight, 24, 108), F(RongtaField.PricePerKg, 24, 158),
                B(224, 91, 204, 104, "ИТОГО, сом"), F(RongtaField.Total, 238, 118, 3), L(22, 201, 406, 3), F(RongtaField.Barcode, 22, 216), F(RongtaField.PackedOn, 262, 229), F(RongtaField.BestBefore, 262, 277)),
            3 => New(448, 320, F(RongtaField.Name, 0, 14), L(22, 66, 406, 3), F(RongtaField.Weight, 24, 112), F(RongtaField.Total, 238, 90, 3), T("сом", 386, 140, 18), L(22, 187, 406, 3), F(RongtaField.Barcode, 129, 208)),
            _ => New(448, 320, F(RongtaField.Name, 0, 12), L(22, 65, 406, 3), F(RongtaField.Weight, 24, 96), F(RongtaField.PricePerKg, 24, 150), B(224, 76, 204, 104, "ИТОГО, сом"),
                F(RongtaField.Total, 238, 103, 3), L(22, 187, 406, 3), F(RongtaField.Barcode, 22, 208), F(RongtaField.PackedOn, 262, 217), F(RongtaField.BestBefore, 262, 271)),
        };
        if (h is < 320 and >= 296)
        {
            foreach (var i in p.Items.Where(i => i.Y > 60))
                i.Y -= i.Y >= 187 ? 12 : 5;
            p.H = 296;
        }
        return ScaleTo(p, w, h);
    }

    private static LabelProject New(int w, int h, params LabelItem[] items) => new() { W = w, H = h, Items = items.ToList() };
    private static LabelItem F(RongtaField f, int x, int y, int font = 2, string? caption = null) =>
        new() { Kind = LabelKind.Field, Field = f, X = x, Y = y, Size = font, Text = LabelLang.Print(caption ?? Info(f)?.Caption ?? "") }; // 2026-12-19: подписи готовых макетов — на языке этикетки
    private static LabelItem T(string t, int x, int y, int size) => new() { Kind = LabelKind.Text, Text = LabelLang.Print(t), X = x, Y = y, Size = size };
    private static LabelItem L(int x, int y, int w, int h) => new() { Kind = LabelKind.Line, X = x, Y = y, W = w, H = h };
    private static LabelItem B(int x, int y, int w, int h, string title) => new() { Kind = LabelKind.Box, X = x, Y = y, W = w, H = h, Text = LabelLang.Print(title) };

    // ---------- весы ----------

    public RongtaLabel ToScale() => new(Project.W, Project.H, LabelPainter.Art(this),
        Project.Items.Where(i => i.Kind == LabelKind.Field).Select(i => new RongtaLabelField(i.Field, i.Field == RongtaField.Name ? 0 : i.X, i.Y, i.Size)).ToList());

    /// <summary>Этикетка с весов: поля отдельно, все линии и подписи одной картинкой.</summary>
    public static LabelProject FromScale(RongtaLabel l)
    {
        var p = new LabelProject { W = l.Width, H = l.Height };
        if (l.Image.Any(b => b != 0))
            p.Items.Add(new LabelItem { Kind = LabelKind.Image, Fixed = true, W = RongtaLabel.MaxWidth, H = l.Height, Picture = LabelPainter.ToPng(l.Image, l.Height) });
        p.Items.AddRange(l.Fields.Select(f => new LabelItem { Kind = LabelKind.Field, Field = f.Field, X = f.X, Y = f.Y, Size = f.Font }));
        return p;
    }
}
