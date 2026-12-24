using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Helpers;
using Xunit.Abstractions;

namespace NurMarketKassa.Tests.Perf;

/// <summary>2026-12-18 (волна 2 аудита, оптимизация): память кэша каталога на 15 000 товаров — храповик. Замер: GC.GetTotalMemory(true) до/после сборки кэша LocalProductRepository
/// (BuildCache: список плиток, индексы штрихкодов и кодов, строки поиска) и после первого поиска (ключи поиска плиток считаются лениво).
/// Предел — базовая цифра × запас; цифры каждого прогона пишутся в вывод теста и в %TEMP%\nurmarket-tests\catalog-memory.txt.</summary>
[Collection(nameof(NurMarketKassa.Tests.Catalog.CatalogMemoryIndexTests))]
public sealed class CatalogMemoryRatchetTests : IDisposable
{
    private const int Count = 15_000;
    private readonly ITestOutputHelper _out;

    public CatalogMemoryRatchetTests(ITestOutputHelper output)
    {
        _out = output;
        LocalProductRepository.Instance.EnsureSchema();
    }

    public void Dispose() => LocalProductRepository.Instance.SyncReplaceAllWithDiff(Array.Empty<CatalogProductTileVm>());

    private static List<CatalogProductTileVm> Build(int count)
    {
        var list = new List<CatalogProductTileVm>(count);
        for (var i = 0; i < count; i++)
        {
            // как в живой базе: GUID-идентификатор, штрихкод, артикул, код, категория/бренд из небольшого набора, ссылка на фото
            var tile = CatalogTestHelper.CreateTile(
                // 2026-12-21: идентификатор детерминированный — со случайным GUID поиск «партия 07777» по части id в каждом третьем прогоне находил вторую плитку (в GUID случайно оказывалась подстрока «07777»)
                new Guid(i, 0x1234, 0x5678, 0x9A, 0xBC, 0xDE, 0xF1, 0x23, 0x45, 0x67, 0x89).ToString(),
                $"Макаронные изделия «Макфа» спагетти высший сорт партия {i:D5} упаковка 450 г",
                "46" + i.ToString("D11"),
                10 + i % 90);
            tile.Category = "Категория " + i % 40;
            tile.Brand = "Бренд " + i % 25;
            tile.Article = "ART-" + i.ToString("D6");
            tile.ProductCode = (100000 + i).ToString();
            tile.ImageUrl = $"https://app.nurcrm.kg/media/products/{tile.Id}.webp";
            list.Add(tile);
        }
        return list;
    }

    private static long Heap()
    {
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        return GC.GetTotalMemory(true);
    }

    [Fact]
    public void CatalogCache_15kProducts_StaysWithinMemoryBudget()
    {
        var repoType = typeof(LocalProductRepository);
        var repo = (LocalProductRepository)Activator.CreateInstance(repoType, nonPublic: true)!; // отдельный экземпляр: общий Instance и настоящая база не трогаются
        var buildCache = repoType.GetMethod("BuildCache", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var start = Heap();
        var tiles = Build(Count);
        var afterTiles = Heap();
        buildCache.Invoke(repo, new object[] { tiles });
        var afterCache = Heap();
        // первый поиск без совпадений (проход по раскладке/транслиту — самый долгий): у каждой плитки считается ключ поиска
        repo.SearchFullCatalogText("zzqqxx", 0, 30);
        var afterSearch = Heap();
        GC.KeepAlive(tiles);
        GC.KeepAlive(repo);

        double Mb(long b) => b / 1024.0 / 1024.0;
        var line = $"15000 товаров: плитки {Mb(afterTiles - start):0.0} МБ; кэш (индексы+строки поиска) +{Mb(afterCache - afterTiles):0.0} МБ; ключи поиска +{Mb(afterSearch - afterCache):0.0} МБ; всего {Mb(afterSearch - start):0.0} МБ";
        _out.WriteLine(line);
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "catalog-memory.txt"), DateTime.Now.ToString("s") + " " + line + Environment.NewLine);
        }
        catch (IOException) { }

        // поиск не сломан экономией: по названию, по штрихкоду, по части id, по артикулу
        repo.SearchFullCatalogText("партия 07777", 0, 30).Should().ContainSingle();
        repo.SearchFullCatalogText(tiles[4242].Barcode!, 0, 30).Should().ContainSingle(t => t.Id == tiles[4242].Id);
        repo.SearchFullCatalogText(tiles[4242].Id[..13], 0, 30).Should().Contain(t => t.Id == tiles[4242].Id);
        repo.SearchFullCatalogText("ART-004242", 0, 30).Should().ContainSingle(t => t.Id == tiles[4242].Id);

        // Предел-«храповик»: база (18.12.2026, этот ПК) — плитки 16,1 МБ, кэш +2,6 МБ, ключи поиска +5,1 МБ; запас ≈ 40–70 %.
        Mb(afterCache - afterTiles).Should().BeLessThan(4.5, "кэш без плиток: " + line);
        Mb(afterSearch - afterCache).Should().BeLessThan(8, "ключи поиска: " + line);
        Mb(afterSearch - start).Should().BeLessThan(32, line);
    }

    /// <summary>Полная пересборка кэша из базы (ResetCache): сколько остаётся в памяти и сколько весит список записей базы, который живёт на время сборки.</summary>
    [Fact]
    public void CatalogCache_RebuildFromDatabase_15kProducts()
    {
        var repo = LocalProductRepository.Instance;
        repo.SyncReplaceAllWithDiff(Build(Count));
        repo.ResetCache();
        var start = Heap();
        var allocBefore = GC.GetTotalAllocatedBytes(true);
        repo.ResetCache();
        var allocated = GC.GetTotalAllocatedBytes(true) - allocBefore;
        var afterRebuild = Heap();
        var loadAll = typeof(LocalProductRepository).GetMethod("LoadAllRecords", BindingFlags.Static | BindingFlags.NonPublic)!;
        var recordsBefore = Heap();
        var records = ((System.Collections.IEnumerable)loadAll.Invoke(null, null)!).Cast<object>().ToList(); // перечисление отдаёт записи по одной — для замера собираем список
        var recordsAfter = Heap();
        GC.KeepAlive(records);
        double Mb(long b) => b / 1024.0 / 1024.0;
        var line = $"пересборка из базы 15000: после {Mb(afterRebuild - start):+0.0;-0.0} МБ к прежнему кэшу; выделено за пересборку {Mb(allocated):0.0} МБ; все записи базы разом (раньше жили списком на время сборки) {Mb(recordsAfter - recordsBefore):0.0} МБ";
        _out.WriteLine(line);
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "nurmarket-tests", "catalog-memory.txt"), DateTime.Now.ToString("s") + " " + line + Environment.NewLine);
        }
        catch (IOException) { }
        // 2026-12-23 (аудит №4 кассы, О-2): настоящий предел — замер этого ПК 34,7 МБ за пересборку (разово 69,4 при параллельных тестах: счётчик общий на процесс), ×3 ≈ 105.
        // Было 5000 — не сработало бы никогда. Все записи базы разом — 13,9 МБ (разово 24,1), ×3 ≈ 42.
        Mb(allocated).Should().BeLessThan(105, line);
        Mb(recordsAfter - recordsBefore).Should().BeLessThan(42, line);
    }
}
