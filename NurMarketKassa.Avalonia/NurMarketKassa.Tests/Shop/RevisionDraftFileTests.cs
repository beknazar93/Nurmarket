using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-11-28 (аудит «Склад»): файл черновика ревизии (draft.json) — часы подсчёта на 15 000 товаров. Раньше запись шла File.WriteAllText + Move без
/// сброса на диск и без копии: после обрыва питания файл мог остаться пустым/битым, чтение отдавало «черновика нет», и новая ревизия затирала остатки.
/// Теперь запись и чтение — через AtomicFile (временный файл → Flush → Replace с копией .bak); битый файл восстанавливается из .bak, «Бросить» убирает и копию.
/// Папка — временная (DataDirOverride); боевые данные не трогаются.</summary>
[Collection("RevisionDraftFile")]
public sealed class RevisionDraftFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-revdraft-" + Guid.NewGuid().ToString("N"));

    public RevisionDraftFileTests()
    {
        Directory.CreateDirectory(_dir);
        RevisionDraftStore.DataDirOverride = _dir;
    }

    public void Dispose()
    {
        RevisionDraftStore.Delete();
        RevisionDraftStore.DataDirOverride = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { /* антивирус */ }
    }

    private string DraftFile => Path.Combine(_dir, "draft.json");

    private static RevisionDraftDto Draft(int counted)
    {
        var d = new RevisionDraftDto { Id = Guid.NewGuid().ToString("N"), StartedAt = DateTime.Now, StockAt = DateTime.Now, SavedAt = DateTime.Now, Seq = RevisionDraftStore.NextSeq() };
        for (var i = 0; i < counted; i++)
            d.Counts.Add(new RevisionDraftCount { P = "p" + i, F = i + 1, E = i });
        return d;
    }

    [Fact]
    public void Save_then_load_roundtrips_the_counts()
    {
        RevisionDraftStore.Save(Draft(3));
        var back = RevisionDraftStore.Load();
        back.Should().NotBeNull();
        back!.Counts.Should().HaveCount(3);
        RevisionDraftStore.Peek()!.Counted.Should().Be(3);
    }

    [Fact]
    public void Second_save_keeps_the_previous_version_as_bak_copy()
    {
        RevisionDraftStore.Save(Draft(2));
        RevisionDraftStore.Save(Draft(5));
        File.Exists(DraftFile + ".bak").Should().BeTrue("запись идёт через File.Replace с копией прошлой версии");
        Directory.GetFiles(_dir, "*.tmp").Should().BeEmpty("временные файлы записи не остаются");
    }

    [Fact]
    public void Broken_draft_file_is_restored_from_the_bak_copy_instead_of_reading_as_empty()
    {
        RevisionDraftStore.Save(Draft(2));
        RevisionDraftStore.Save(Draft(5));
        // обрыв питания посреди записи: рабочий файл — обрезок
        File.WriteAllText(DraftFile, "{\"Version\":1,\"Id\":\"ab");

        var back = RevisionDraftStore.Load();

        back.Should().NotBeNull("раньше битый draft.json читался как «черновика нет» — часы подсчёта пропадали");
        back!.Counts.Should().HaveCount(2, "из копии .bak — последняя целая запись перед обрывом");
    }

    [Fact]
    public void Empty_draft_file_is_restored_from_the_bak_copy()
    {
        RevisionDraftStore.Save(Draft(4));
        RevisionDraftStore.Save(Draft(6));
        File.WriteAllText(DraftFile, ""); // после сбоя питания NTFS отдаёт файл нулевой длины

        RevisionDraftStore.Load()!.Counts.Should().HaveCount(4);
    }

    [Fact]
    public void Delete_removes_the_bak_copy_too_so_a_discarded_revision_cannot_come_back()
    {
        RevisionDraftStore.Save(Draft(2));
        RevisionDraftStore.Save(Draft(3));
        File.Exists(DraftFile + ".bak").Should().BeTrue();

        RevisionDraftStore.Delete();

        File.Exists(DraftFile).Should().BeFalse();
        File.Exists(DraftFile + ".bak").Should().BeFalse();
        RevisionDraftStore.Load().Should().BeNull();
        // новая ревизия после «Бросить» и случайно битый файл не воскрешают брошенную
        RevisionDraftStore.Save(Draft(1));
        File.WriteAllText(DraftFile, "broken");
        RevisionDraftStore.Load().Should().BeNull("копия .bak от брошенной ревизии убрана");
    }

    [Fact]
    public void Late_older_write_does_not_overwrite_a_newer_draft()
    {
        var older = Draft(1);
        var newer = Draft(7);
        RevisionDraftStore.Save(newer);
        RevisionDraftStore.Save(older); // запоздавшая запись с меньшим номером

        RevisionDraftStore.Load()!.Counts.Should().HaveCount(7);
    }
}
