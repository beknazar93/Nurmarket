using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Rongta.Scales;

namespace NurMarketKassa.Tests.RongtaScales;

/// <summary>2026-12-19, ЗАПРЕТ ВЛАДЕЛЬЦА «на весах ничего не стирать» (редактор весов Rongta от Умара): в кассе нет ни одного пути, который очищает список товаров на весах — команда 01
/// «очистить», запись всего списка (WriteGoodsAsync), полный возврат копии (он тоже сначала очищает), «заменить всё». Разрешены цены (WritePricesAsync), кнопки (WriteKeysAsync),
/// настройки, этикетка и безопасный возврат копии (RestoreSafeAsync). Проверяется тремя способами: открытый интерфейс связи с весами, список сборок с доступом к закрытым членам и тексты кода
/// редактора и окон кассы, которые его вызывают.</summary>
public sealed class RongtaNoWipeTests
{
    private static readonly string[] Forbidden = ["WriteGoodsAsync", "SendGoodsAsync", "PutGoodsAsync", "ClearGoods", "RestoreAsync(", "ReplaceAll"];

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

    [Fact]
    public void Public_session_api_has_no_way_to_clear_or_replace_goods()
    {
        var names = typeof(RongtaV2Session).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => m.Name).ToList();
        names.Should().NotContain(["WriteGoodsAsync", "RestoreAsync", "PutGoodsAsync"]);
        names.Where(n => n.Contains("Clear", StringComparison.OrdinalIgnoreCase) || n.Contains("Replace", StringComparison.OrdinalIgnoreCase)).Should().BeEmpty();
        names.Should().Contain(["WritePricesAsync", "WriteKeysAsync", "WriteSettingsAsync", "WriteLabelAsync", "BackupAsync", "RestoreSafeAsync"]);
        typeof(RongtaV1Session).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => m.Name)
            .Should().NotContain(n => n.StartsWith("Write", StringComparison.Ordinal), "старые весы здесь только читаются");
    }

    [Fact]
    public void Only_the_test_assemblies_can_reach_the_internal_wipe_methods()
    {
        typeof(RongtaV2Session).Assembly.GetCustomAttributes<InternalsVisibleToAttribute>().Select(a => a.AssemblyName)
            .Should().BeEquivalentTo(["NurMarketKassa.Tests", "NurMarketKassa.UiTests"]);
        typeof(RongtaV2Session).GetMethod("WriteGoodsAsync", BindingFlags.NonPublic | BindingFlags.Instance).Should().NotBeNull("метод остаётся только для тестов, но закрыт");
        typeof(RongtaV2Session).GetMethod("WriteGoodsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.IsAssembly.Should().BeTrue();
    }

    [Fact]
    public void Editor_and_kassa_windows_never_mention_the_wipe_commands()
    {
        var root = Root();
        if (root is null)
            return; // исходников рядом нет (запуск из упакованной сборки)
        var files = Directory.EnumerateFiles(Path.Combine(root, "Rongta.Editor"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)).ToList();
        var app = Path.Combine(root, "NurMarketKassa.Avalonia");
        files.AddRange(Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bRongta\.(Editor|Scales)\b|\bRongtaEditorWindow\b")));
        files.Should().Contain(f => f.EndsWith("RongtaEditorWindow.cs", StringComparison.Ordinal), "проверка видит окно кассы с редактором");
        var hits = new List<string>();
        foreach (var file in files)
            foreach (var (line, n) in File.ReadLines(file).Select((l, i) => (l, i + 1)))
            {
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal) || line.TrimStart().StartsWith("///", StringComparison.Ordinal) || line.TrimStart().StartsWith('*'))
                    continue;
                foreach (var word in Forbidden)
                    if (line.Contains(word, StringComparison.Ordinal))
                        hits.Add($"{Path.GetFileName(file)}:{n} «{word}»");
            }
        hits.Should().BeEmpty("в редакторе и окнах кассы не должно быть путей, которые стирают товары на весах (запрет владельца 19.12.2026)");
    }
}
