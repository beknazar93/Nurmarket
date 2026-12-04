using FluentAssertions;
using NurMarketKassa.Services.PhoneLink;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-04: накопитель сканов с телефона — повтор кода, сохранение на диск, частичное снятие, испорченный файл. Папка — временная.</summary>
public sealed class PhoneScanBufferTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-phonebuf-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, PhoneScanBuffer.FileName);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { /* антивирус */ }
    }

    [Fact]
    public void Same_code_counts_up_newest_first_and_survives_restart_but_collecting_does_not()
    {
        var buffer = new PhoneScanBuffer(File_) { Collecting = true };
        buffer.Add("111", "Вода").Should().BeTrue();
        buffer.Add("222", null).Should().BeTrue();
        buffer.Add("111", null).Should().BeTrue();
        buffer.Add("  ", "пусто").Should().BeFalse();

        buffer.Items.Select(i => (i.Code, i.Name, i.Count)).Should().Equal(("111", "Вода", 2), ("222", "", 1));
        buffer.Total.Should().Be(3);

        var after = new PhoneScanBuffer(File_);
        after.Items.Select(i => (i.Code, i.Count)).Should().Equal(("111", 2), ("222", 1));
        after.Collecting.Should().BeFalse("после перезапуска сканы снова идут в чек");
    }

    [Fact]
    public void Remove_takes_only_what_was_moved_and_reset_turns_collecting_off()
    {
        var buffer = new PhoneScanBuffer(File_);
        for (var i = 0; i < 3; i++)
            buffer.Add("111", "Вода");
        buffer.Add("222", "Сок");
        var changes = 0;
        buffer.Changed += () => changes++;

        buffer.Remove(new[] { ("111", 2), ("222", 5), ("нет такого", 1) }); // сканы, пришедшие во время переноса, остаются

        buffer.Items.Select(i => (i.Code, i.Count)).Should().Equal(("111", 1));
        buffer.Collecting = true;
        buffer.Reset();
        buffer.Collecting.Should().BeFalse();
        buffer.Total.Should().Be(1, "накопленное осталось на диске");
        buffer.Clear();
        new PhoneScanBuffer(File_).Items.Should().BeEmpty();
        changes.Should().BeGreaterThan(0);
    }

    /// <summary>2026-12-04 (живая проверка): касса и программа владельца работают с одним файлом одновременно — сканы не теряются и не переносятся дважды.</summary>
    [Fact]
    public void Two_programs_on_one_file_lose_nothing_and_do_not_transfer_twice()
    {
        var till = new PhoneScanBuffer(File_);
        var owner = new PhoneScanBuffer(File_);
        till.Add("111", "Вода");
        owner.Total.Should().Be(1, "владелец видит накопленное кассой");

        var seen = owner.Items;
        using (var transfer = owner.TryBeginTransfer())
        {
            transfer.Should().NotBeNull();
            till.TryBeginTransfer().Should().BeNull("переносит только одна программа за раз");
            till.Add("111", null);  // сканы, пришедшие во время переноса
            till.Add("222", "Сок");
            owner.Remove(seen.Select(i => (i.Code, i.Count))).Should().BeTrue();
        }
        till.Items.Select(i => (i.Code, i.Count)).Should().BeEquivalentTo(new[] { ("222", 1), ("111", 1) });
        using var next = till.TryBeginTransfer();
        next.Should().NotBeNull("замок отпущен");
        till.Total.Should().Be(2);
    }

    [Fact]
    public void Another_company_does_not_see_and_does_not_clear_the_scans()
    {
        var company = "a";
        var buffer = new PhoneScanBuffer(File_, () => company);
        buffer.Add("111", "Вода");
        company = "b";
        buffer.Items.Should().BeEmpty("чужая компания");
        buffer.Add("111", "Другой товар");
        buffer.Total.Should().Be(1);
        buffer.Remove(new[] { ("111", 5) });
        buffer.Add("222", null);
        buffer.Clear().Should().BeTrue();
        company = "a";
        buffer.Items.Select(i => (i.Code, i.Name, i.Count)).Should().Equal(("111", "Вода", 1));
    }

    [Fact]
    public void Changes_of_the_other_program_are_noticed()
    {
        var owner = new PhoneScanBuffer(File_);
        var changes = 0;
        Action changed = () => Interlocked.Increment(ref changes);
        owner.Changed += changed;
        try
        {
            owner.CheckExternal().Should().BeFalse("ничего не менялось");
            new PhoneScanBuffer(File_).Add("111", null);
            // таймер мог успеть раньше нас — важно, что подписчик узнал
            owner.CheckExternal();
            Volatile.Read(ref changes).Should().BeGreaterThan(0);
            owner.Total.Should().Be(1);
        }
        finally
        {
            owner.Changed -= changed;
        }
    }

    [Fact]
    public void Broken_file_does_not_break_the_till()
    {
        Directory.CreateDirectory(_dir);
        System.IO.File.WriteAllText(File_, "{не json");
        var buffer = new PhoneScanBuffer(File_);

        buffer.Items.Should().BeEmpty();
        buffer.Add("111", null).Should().BeTrue();
        new PhoneScanBuffer(File_).Total.Should().Be(1);
    }
}
