using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Rongta.Editor;
using Rongta.Scales;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-19: этикетка весов Rongta печатается на выбранном языке клиента. Подписи (Упаковано, Время, ИТОГО, сом, МОЙ МАГАЗИН) рисуются на компьютере одной картинкой и уходят
/// на весы битами, поэтому буквы ү ө ң, ş ğ ı İ ç ö ü, o‘ g‘ печатаются шрифтом кассы, а не шрифтом весов (ему доступна только Windows-1251). Здесь проверяется язык подписей в готовых макетах,
/// «перевести подписи» в открытом макете, хранение выбора и то, что нужные буквы действительно рисуются. На весы тесты ничего не пишут.</summary>
[Collection("UiScenarios")]
public sealed class RongtaLabelLanguageUiTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rongta-lang-" + Guid.NewGuid().ToString("N")[..8]);

    public RongtaLabelLanguageUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_folder);
        Loc.TranslateTo = RongtaEditorStrings.LookupFor;
        Loc.KassaLanguage = RongtaEditorStrings.KassaLanguage;
        LabelLang.Choice = LabelLang.Auto;
    }

    public void Dispose()
    {
        Loc.TranslateTo = (_, s) => s;
        Loc.KassaLanguage = () => "ru";
        LabelLang.Choice = LabelLang.Auto;
        try { Directory.Delete(_folder, true); } catch { /* временная папка */ }
    }

    private static IEnumerable<string> Texts(LabelDocument d) => d.Project.Items.Where(i => i.Kind != LabelKind.Image).Select(i => i.Text).Where(t => t.Length > 0);

    [AvaloniaFact]
    public async Task Ready_template_prints_in_the_till_language_by_default()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Kyrgyz);
        var d = new LabelDocument(LabelDocument.Fresh(2, 448, 320)); // «С названием магазина»
        Texts(d).Should().Contain(["МЕНИН ДҮКӨНҮМ", "ЖЫЙЫНТЫК, сом", "Таңгакталган", "Мөөнөтү", "Салмак"]);
        Texts(d).Should().NotContain(["МОЙ МАГАЗИН", "ИТОГО, сом", "Упаковано"]);
        d.Sample.Text(RongtaField.Name).Should().Be("Банан", "учебное название тоже на языке этикетки");
        // «/Кг» и «Кг» печатают сами весы: на экране они остаются как напечатают весы
        d.Sample.Text(RongtaField.PricePerKg).Should().EndWith("/Кг");
    }

    [AvaloniaTheory]
    [InlineData("ru", "МОЙ МАГАЗИН", "ИТОГО, сом", "Упаковано")]
    [InlineData("ky", "МЕНИН ДҮКӨНҮМ", "ЖЫЙЫНТЫК, сом", "Таңгакталган")]
    [InlineData("en", "MY SHOP", "TOTAL, som", "Packed")]
    [InlineData("tr", "MAĞAZAM", "TOPLAM, som", "Paketlendi")]
    [InlineData("uz", "MENING DO‘KONIM", "JAMI, so‘m", "Qadoqlangan")]
    public async Task Chosen_label_language_wins_over_the_till_language(string lang, string shop, string total, string packed)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        LabelLang.Choice = lang;
        var d = new LabelDocument(LabelDocument.Fresh(2, 448, 320));
        Texts(d).Should().Contain([shop, total, packed]);
        d.Toggle(RongtaField.PackedAt); // новая часть тоже на языке этикетки
        d.Find(RongtaField.PackedAt)!.Text.Should().Be(LabelLang.Print("Время"));
    }

    [AvaloniaTheory]
    [InlineData("ru")]
    [InlineData("ky")]
    [InlineData("en")]
    [InlineData("tr")]
    [InlineData("uz")]
    public async Task Ready_templates_fit_every_paper_in_every_label_language(string lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        LabelLang.Choice = lang;
        foreach (var (w, h) in new[] { (448, 320), (448, 296), (448, 240), (448, 480), (400, 320), (320, 240), (320, 200), (240, 160) })
            for (var t = 0; t < 4; t++)
                new LabelDocument(LabelDocument.Fresh(t, w, h)).Problems().Select(p => p.Text).Should().BeEmpty($"{lang}: макет {t}, бумага {w}x{h}");
    }

    [AvaloniaFact]
    public async Task Relabel_translates_ready_captions_but_not_own_texts_and_can_be_undone()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        LabelLang.Choice = "ru";
        var d = new LabelDocument(LabelDocument.Fresh(2, 448, 320));
        d.Add(new LabelItem { Kind = LabelKind.Text, Text = "Скидка!", X = 24, Y = 290, Size = 16 });
        var before = d.Project.ToJson();
        var art = d.ToScale().Image.ToArray();

        d.Relabel().Should().Be(0, "язык тот же: менять нечего");
        LabelLang.Choice = "ky";
        d.Relabel().Should().BeGreaterThan(4);
        Texts(d).Should().Contain(["МЕНИН ДҮКӨНҮМ", "ЖЫЙЫНТЫК, сом", "Таңгакталган", "Скидка!"]);
        d.ToScale().Image.Should().NotEqual(art, "картинка для весов теперь с кыргызскими подписями");

        LabelLang.Choice = "tr"; // перевод с любого языка на любой, а не только с русского
        d.Relabel().Should().BeGreaterThan(4);
        Texts(d).Should().Contain(["MAĞAZAM", "TOPLAM, som", "Paketlendi", "Скидка!"]);

        d.Undo();
        d.Undo();
        d.Project.ToJson().Should().Be(before, "«Отменить» возвращает прежние подписи");
    }

    [AvaloniaFact]
    public async Task Label_language_is_kept_next_to_the_layouts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var options = new RongtaEditorOptions { DataFolder = _folder };
        var hub = new ScaleHub(options);
        hub.LabelLanguage.Should().Be(LabelLang.Auto, "по умолчанию как в кассе");
        hub.LabelLanguage = "uz";
        LabelLang.Choice = LabelLang.Auto; // как после перезапуска
        new ScaleHub(options).LabelLanguage.Should().Be("uz");
        hub.LabelLanguage = "xx";
        hub.LabelLanguage.Should().Be(LabelLang.Auto, "незнакомый код = как в кассе");
        await hub.DisposeAsync();
    }

    /// <summary>Подписи рисуются шрифтом кассы, а не шрифтом весов: буквы ү ө ң (ky), ş ğ ı İ ç ö ü (tr), o‘ g‘ (uz) должны быть в шрифте. Пустая клетка (нет буквы)
    /// одинакова у любых отсутствующих знаков, поэтому каждая буква сверяется с заведомо отсутствующим знаком U+FFFF и с соседними буквами.</summary>
    [AvaloniaFact]
    public async Task Special_letters_are_drawn_on_the_label()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        static byte[] Draw(string text) => new LabelDocument(new LabelProject
        {
            W = 448, H = 160, Items = { new LabelItem { Kind = LabelKind.Text, Text = text, X = 8, Y = 40, Size = 56 } },
        }).ToScale().Image;
        var missing = Draw("\uFFFF");
        var seen = new List<byte[]>();
        foreach (var letter in new[] { "ң", "ө", "ү", "Ң", "Ө", "Ү", "ş", "ğ", "ı", "İ", "ç", "ö", "ü", "‘", "ʻ", "Ş", "Ğ", "Ç" })
        {
            var bits = Draw(letter);
            bits.Should().NotEqual(missing, $"буква «{letter}» должна рисоваться, а не быть пустой клеткой");
            bits.Should().Contain(b => b != 0, $"буква «{letter}» оставляет след на этикетке");
            seen.Add(bits);
        }
        // «ş» и «s», «ү» и «у» не одно и то же
        Draw("ş").Should().NotEqual(Draw("s"));
        Draw("ү").Should().NotEqual(Draw("у"));
        Draw("ң").Should().NotEqual(Draw("н"));
        Draw("ө").Should().NotEqual(Draw("о"));
    }
}
