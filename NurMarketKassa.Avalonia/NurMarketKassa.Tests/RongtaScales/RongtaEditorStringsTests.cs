using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace NurMarketKassa.Tests.RongtaScales;

/// <summary>2026-12-19: полнота перевода редактора весов Rongta. Каждая русская строка в коде Rongta.Editor (и в данных/сообщениях Rongta.Scales, которые редактор показывает) обязана быть в таблице
/// <c>RongtaEditorStrings</c> с переводом на ky, en, tr, uz — иначе человек на кыргызском увидит русскую надпись. Исходники читаются как текст (проект тестов не ссылается на окно кассы), как в
/// <see cref="RongtaNoWipeTests"/>. Новая надпись без перевода роняет этот тест: добавьте строку в таблицу или, если это печатается на бумажной этикетке, в список <see cref="NotTranslated"/>.</summary>
public sealed class RongtaEditorStringsTests
{
    /// <summary>Остаётся русским нарочно: «/Кг» и «Кг» (их печатают сами весы своим шрифтом, образец на экране показывает как напечатают), названия учебных товаров,
    /// названия языков их же словами, внутренняя ошибка программиста. 2026-12-19: подписи этикетки («Упаковано», «Время», «Дата», «сом», «ИТОГО, сом», «МОЙ МАГАЗИН», образец «Бананы»)
    /// больше не исключения: они переводятся и печатаются на языке этикетки (см. RongtaLabelLanguageTests).</summary>
    private static readonly HashSet<string> NotTranslated = new(StringComparer.Ordinal)
    {
        "/Кг", "Кг", "Русский", "Кыргызча",
        "Помидоры", "Огурцы", "Яблоки Голден", "Картофель", "Морковь", "Лук репчатый", "Капуста", "Мандарины", "Виноград", "Сыр Голландский", "Колбаса докторская",
        "Число не помещается в поле весов.", // ArgumentOutOfRangeException: ошибка программиста, человеку не показывается
    };

    private static string? Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure")) && Directory.Exists(Path.Combine(dir.FullName, "Rongta.Editor")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static string TablePath(string root) => Path.Combine(root, "NurMarketKassa.Avalonia", "Services", "RongtaEditorStrings.cs");

    private const string Q = "\"((?:[^\"\\\\]|\\\\.)*)\"";

    /// <summary>Таблица как есть в исходнике: русская строка → четыре перевода.</summary>
    private static Dictionary<string, string[]> ReadTable(string root)
    {
        var rx = new Regex(@"^\s*\[" + Q + @"\]\s*=\s*\(" + Q + @",\s*" + Q + @",\s*" + Q + @",\s*" + Q + @"\)", RegexOptions.Multiline);
        var table = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (Match m in rx.Matches(File.ReadAllText(TablePath(root))))
            table[Unescape(m.Groups[1].Value)] = Enumerable.Range(2, 4).Select(i => Unescape(m.Groups[i].Value)).ToArray();
        return table;
    }

    private static string Unescape(string s) => s.Replace("\\\"", "\"").Replace("\\\\", "\\");

    private static IEnumerable<string> SourceFiles(string root)
    {
        static bool Real(string f) => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar);
        return Directory.EnumerateFiles(Path.Combine(root, "Rongta.Editor"), "*.cs", SearchOption.AllDirectories).Where(Real)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "Rongta.Scales"), "*.cs", SearchOption.AllDirectories).Where(Real));
    }

    /// <summary>Строковые литералы с русскими буквами, без комментариев. В интерполированной строке каждое «{выражение}» заменено на «{0}», «{1}»… по порядку, как ключи таблицы.</summary>
    private static List<(string File, int Line, string Text)> RussianLiterals(string file)
    {
        var src = File.ReadAllText(file);
        var found = new List<(string, int, string)>();
        var (i, line) = (0, 1);
        var name = Path.GetFileName(file);
        while (i < src.Length)
        {
            var c = src[i];
            if (c == '\n')
                line++;
            if (src.AsSpan(i).StartsWith("//"))
            {
                while (i < src.Length && src[i] != '\n')
                    i++;
                continue;
            }
            if (src.AsSpan(i).StartsWith("/*"))
            {
                var end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                line += src.Skip(i).Take(end - i).Count(x => x == '\n');
                i = end + 2;
                continue;
            }
            if (c == '\'')
            {
                i++;
                while (src[i] != '\'')
                    i += src[i] == '\\' ? 2 : 1;
                i++;
                continue;
            }
            if (c == '"' || c == '$' && i + 1 < src.Length && src[i + 1] == '"')
            {
                var interpolated = c == '$';
                var start = line;
                i += interpolated ? 2 : 1;
                var sb = new StringBuilder();
                var slot = 0;
                while (src[i] != '"')
                {
                    if (interpolated && src[i] == '{' && src[i + 1] == '{')
                    {
                        sb.Append("{{");
                        i += 2;
                    }
                    else if (interpolated && src[i] == '{')
                    {
                        for (var depth = 1; ++i < src.Length && depth > 0;)
                        {
                            if (src[i] == '{')
                                depth++;
                            else if (src[i] == '}')
                                depth--;
                            else if (src[i] == '"')
                                for (i++; src[i] != '"'; i += src[i] == '\\' ? 2 : 1)
                                {
                                }
                        }
                        sb.Append('{').Append(slot++).Append('}');
                    }
                    else if (src[i] == '\\')
                    {
                        sb.Append(src, i, 2);
                        i += 2;
                    }
                    else
                        sb.Append(src[i++]);
                }
                i++;
                var text = sb.ToString();
                if (Regex.IsMatch(text, "[А-Яа-яЁё]"))
                    found.Add((name, start, text));
                continue;
            }
            i++;
        }
        return found;
    }

    [Fact]
    public void Every_translation_has_four_languages_and_keeps_placeholders()
    {
        var root = Root();
        if (root is null)
            return; // исходников рядом нет (запуск из упакованной сборки)
        var table = ReadTable(root);
        table.Count.Should().BeGreaterThan(250, "таблица читается целиком");
        var bad = new List<string>();
        foreach (var (ru, t) in table)
        {
            var slots = Regex.Matches(ru, @"\{\d\}").Select(m => m.Value).OrderBy(x => x).ToList();
            for (var n = 0; n < 4; n++)
            {
                var lang = new[] { "ky", "en", "tr", "uz" }[n];
                if (string.IsNullOrWhiteSpace(t[n]))
                    bad.Add($"«{ru}»: пусто ({lang})");
                else if (!Regex.Matches(t[n], @"\{\d\}").Select(m => m.Value).OrderBy(x => x).SequenceEqual(slots))
                    bad.Add($"«{ru}»: места под значения не совпадают ({lang})");
                else if (Regex.IsMatch(t[n], "[А-Яа-яЁё]") && n != 0)
                    bad.Add($"«{ru}»: русские буквы в переводе ({lang})"); // для кыргызского русские буквы — норма, там своя кириллица
            }
            if (t[0].Contains("чыгым", StringComparison.Ordinal))
                bad.Add($"«{ru}»: «чыгым» в кыргызском (нужно «чыгыш»)");
        }
        bad.Should().BeEmpty();
    }

    [Fact]
    public void Every_russian_text_of_the_editor_is_in_the_table()
    {
        var root = Root();
        if (root is null)
            return;
        var table = ReadTable(root);
        var missing = new List<string>();
        var files = SourceFiles(root).ToList();
        files.Should().Contain(f => f.EndsWith("LabelPage.cs", StringComparison.Ordinal)).And.Contain(f => f.EndsWith("RongtaSettings.cs", StringComparison.Ordinal));
        foreach (var file in files)
            foreach (var (name, line, text) in RussianLiterals(file))
            {
                if (NotTranslated.Contains(text) || table.ContainsKey(text))
                    continue;
                // «Цена не поменялась у кодов: » — начало сообщения, список кодов дописывается; в таблице стоит полный шаблон.
                if (text.EndsWith(": ", StringComparison.Ordinal) && table.Keys.Any(k => k.StartsWith(text, StringComparison.Ordinal)))
                    continue;
                missing.Add($"{name}:{line} «{text}»");
            }
        missing.Should().BeEmpty("каждая видимая надпись редактора должна быть в RongtaEditorStrings.cs с переводом на ky, en, tr, uz (или в NotTranslated, если это печатается на бумаге)");
    }
}
