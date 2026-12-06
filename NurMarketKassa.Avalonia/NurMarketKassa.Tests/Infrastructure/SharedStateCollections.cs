using System.Text.RegularExpressions;
using FluentAssertions;

namespace NurMarketKassa.Tests.Infrastructure;

// 2026-12-05 (нестабильные прогоны: один раз 145 падений с английскими текстами; EsfNumber, InvoiceLineNumbering, DiscountsAndBonuses падали и проходили при повторе).
// Причина: тесты меняют общее на весь процесс состояние (настройки и язык UserPreferences.Instance, статические подмены вроде PosApp.CatalogApi), а их коллекции
// шли параллельно друг другу и с классами без коллекции: один класс запоминал «прежний язык», уже подменённый соседом, и возвращал его насовсем.
// Эти три коллекции выполняются по одной после параллельных; остальные тесты параллельны, как раньше.

[CollectionDefinition("UserPreferences", DisableParallelization = true)]
public sealed class UserPreferencesSerialCollection;

[CollectionDefinition("CatalogMemoryIndexTests", DisableParallelization = true)]
public sealed class CatalogMemoryIndexSerialCollection;

[CollectionDefinition("ReceivingMarkupSettings", DisableParallelization = true)]
public sealed class ReceivingMarkupSettingsSerialCollection;

// Имитации весов в сети: ответ ждут 1,5 с, а при тысячах параллельных тестов пулу потоков этого не хватало (прогон 05.12: NoReply вместо Rejected).
[CollectionDefinition("ScaleNetworkTests", DisableParallelization = true)]
public sealed class ScaleNetworkSerialCollection;

/// <summary>2026-12-05: сторож — новый тест, меняющий язык или PosApp.CatalogApi, обязан стоять в коллекции без параллельности.</summary>
public sealed class SharedStateIsolationTests
{
    private static readonly Regex Mutation = new(@"\.Language\s*=(?!=)|PosApp\.CatalogApi\s*=(?!=)", RegexOptions.Compiled);

    private static readonly Regex TestClass = new(
        @"((?:^\[[^\n]*\n)*)^(?:public|internal)\s+(?:sealed\s+|static\s+|partial\s+|abstract\s+)*class\s+(\w+)", RegexOptions.Multiline | RegexOptions.Compiled);

    [Fact]
    public void ClassesThatChangeLanguageOrCatalogApi_AreNotRunInParallel()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Tests.csproj")))
            dir = dir.Parent;
        dir.Should().NotBeNull("исходники тестов рядом со сборкой");

        var sources = Directory.EnumerateFiles(dir!.FullName, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(dir.FullName, f), Text: File.ReadAllText(f).Replace("\r\n", "\n")))
            .Where(f => !f.Path.StartsWith("bin", StringComparison.Ordinal) && !f.Path.StartsWith("obj", StringComparison.Ordinal))
            .ToList();
        var serial = sources.SelectMany(f => Regex.Matches(f.Text, @"^\[CollectionDefinition\((?:nameof\()?""?(\w+)[""\)]*\s*,\s*DisableParallelization\s*=\s*true", RegexOptions.Multiline))
            .Select(m => m.Groups[1].Value).ToHashSet();

        var bad = new List<string>();
        foreach (var (path, text) in sources)
        {
            var classes = TestClass.Matches(text);
            for (var i = 0; i < classes.Count; i++)
            {
                var end = i + 1 < classes.Count ? classes[i + 1].Index : text.Length;
                var body = Regex.Replace(text[classes[i].Index..end], "//[^\n]*", "");
                if (!Mutation.IsMatch(body) || classes[i].Groups[2].Value == nameof(SharedStateIsolationTests))
                    continue;
                var collection = Regex.Match(classes[i].Groups[1].Value, @"Collection\((?:nameof\()?""?(\w+)").Groups[1].Value;
                if (!serial.Contains(collection))
                    bad.Add($"{path}: {classes[i].Groups[2].Value}");
            }
        }
        bad.Should().BeEmpty("такие тесты — в коллекции с DisableParallelization (например [Collection(\"UserPreferences\")]) и с возвратом прежнего значения");
    }
}
