using System.Text.RegularExpressions;
using FluentAssertions;
using Rongta.Scales;

namespace NurMarketKassa.Tests.RongtaScales;

/// <summary>2026-12-19: язык этикетки Rongta. Название товара весы печатают своим шрифтом в однобайтовой кодировке (Windows-1251): кыргызские, турецкие и узбекские буквы там не печатаются,
/// поэтому они заменяются на похожие (<see cref="RongtaText.ForScale"/>). Подписи этикетки (Упаковано, Время, ИТОГО, сом…) рисуются картинкой на компьютере: их язык проверяют сквозные
/// тесты (RongtaLabelLanguageUiTests). В тестах весы не нужны: только расчёт байтов записи товара и исходник таблицы переводов.</summary>
public sealed class RongtaLabelLanguageTests
{
    [Theory]
    [InlineData("Нан ңөү", "Нан ноу")]
    [InlineData("Ң Ө Ү", "Н О У")]
    [InlineData("Şeker Çiğ Köfte Üzüm Iğdır ı İ", "Seker Cig Kofte Uzum Igdir i I")]
    [InlineData("Qo‘y go‘shti", "Qoy goshti")]
    [InlineData("Oʻzbek GʻALLA", "Ozbek GALLA")]
    [InlineData("Ma’no", "Ma'no")]
    [InlineData("O'zbek", "O'zbek")]
    [InlineData("Сыр Голландский 45%", "Сыр Голландский 45%")]
    [InlineData("Йогурт Ёлка", "Йогурт Ёлка")]
    [InlineData("Crème brûlée", "Creme brulee")]
    public void Letters_missing_in_scale_font_are_replaced_by_similar_ones(string name, string printed)
    {
        RongtaText.ForScale(name).Should().Be(printed);
    }

    [Theory]
    [InlineData("Ак ңөү")]
    [InlineData("Şeker İçecek")]
    [InlineData("Qo‘y go‘shti")]
    [InlineData("Бананы")]
    public void Item_name_in_the_scale_record_has_no_question_marks(string name)
    {
        var item = new RongtaItem { Name = name, Lf = 5, Code = 5, Price = 10 };
        var record = item.ToV2();
        var nameBytes = record.AsSpan(0, 36).ToArray();
        nameBytes.Should().NotContain((byte)'?', "весы напечатали бы вопросительный знак вместо буквы");
        RongtaItem.FromV2(record)!.Name.Should().Be(RongtaText.ForScale(name));
    }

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

    /// <summary>Печатные надписи этикетки есть в таблице переводов на все четыре языка, и перевод не пустой (для «сом» кыргызский и английский могут совпадать по виду).</summary>
    [Theory]
    [InlineData("Упаковано")]
    [InlineData("Время")]
    [InlineData("Дата")]
    [InlineData("сом")]
    [InlineData("ИТОГО, сом")]
    [InlineData("МОЙ МАГАЗИН")]
    [InlineData("Бананы")]
    [InlineData("Вес")]
    [InlineData("Цена за кг")]
    [InlineData("Годен до")]
    [InlineData("Код")]
    public void Printed_label_texts_are_translated(string ru)
    {
        var root = Root();
        if (root is null)
            return; // исходников рядом нет
        var table = File.ReadAllText(Path.Combine(root, "NurMarketKassa.Avalonia", "Services", "RongtaEditorStrings.cs"));
        var m = Regex.Match(table, @"^\s*\[""" + Regex.Escape(ru) + @"""\]\s*=\s*\(""([^""]+)"",\s*""([^""]+)"",\s*""([^""]+)"",\s*""([^""]+)""\)", RegexOptions.Multiline);
        m.Success.Should().BeTrue($"«{ru}» должна быть в таблице RongtaEditorStrings");
        if (ru != "сом" && ru != "Код")
            m.Groups[1].Value.Should().NotBe(ru, "кыргызский перевод печатной надписи отличается от русского");
        foreach (var g in new[] { 2, 3, 4 })
            Regex.IsMatch(m.Groups[g].Value, "[А-Яа-яЁё]").Should().BeFalse("en, tr и uz без русских букв");
    }
}
