using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-20 (ответ Умара 19.12): «Закрыть тушу» и «Удалить» в окне «Мясной отдел» — подставные данные, сервера нет.
/// (1) Без права кнопок нет (и без блока вовсе). (2) С правом — у выбранной открытой туши обе, у закрытой только «Удалить». (3) Без связи кнопки неактивны с пояснением «Нужна связь с сервером».
/// (4) «Закрыть»: подтверждение → 409 carcass_not_empty → «Осталось N кг…» → «Списать остаток и закрыть» → повтор с write_off_rest:true → список перечитан; «Отмена» ничего не шлёт.
/// (5) stock_mismatch → «Открыть ревизию»; 403 → «Нет права закрывать туши»; «Удалить» — подтверждение «необратимо». (6) Окно с кнопками и все окна-вопросы не налезают и не обрезаны на 1024×768 и 1366×768 в пяти языках.</summary>
[Collection("UiScenarios")]
public sealed class MeatCarcassActionsUiTests
{
    private static readonly UiSize[] Sizes = [new(1024, 768), new(1366, 768)];
    private static readonly DateTime Today = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Local);

    public MeatCarcassActionsUiTests() => TestHost.Ensure();

    private static readonly MeatProductInfo[] Products = [new("p1", "Говядина лопатка на кости длинное название для проверки", "Мясо", true, 42.5m, 420m)];

    private static MeatCarcassFigures Carcass(bool open = true) => new(
        "c1", "Т-17", "Говяжья туша", Today.Date, open, 210m, 88_000m, 150m, 120_000m, 70_000m, open ? 48m : 0m, 12m, 5_000m, 5.7m, 37_000m,
        [new("Вырезка", 6m, MeatZone.Pulp), new("Лопатка без кости", 40m, MeatZone.Pulp), new("Окорок на кости", 60m, MeatZone.OnBone), new("Кости", 38m, MeatZone.BonesFatLoss)]);

    /// <summary>Подставной «сервер» и «диалоги»: что спросили, что ответили, сколько раз загрузили отчёт.</summary>
    private sealed class Probe
    {
        public bool CanManage = true;
        public bool Online = true;
        public bool CarcassOpen = true;
        public readonly Queue<MeatCarcassOutcome> CloseAnswers = new();
        public MeatCarcassOutcome DeleteAnswer = MeatCarcassOutcome.Success;
        public readonly List<bool> CloseCalls = [];
        public readonly List<string> DeleteCalls = [];
        public readonly List<(string Title, string Message, string Confirm, string? Cancel, bool Danger)> Asked = [];
        public readonly List<(string Title, string Message)> Told = [];
        public readonly Queue<bool> Yes = new();
        public int Loads;
        public int Refreshes;
        public int RevisionOpens;
        public bool RevisionOk = true;
        public bool WithRevision = true;
    }

    private static MeatCounterWindow Create(Probe p)
    {
        var settings = new MemoryMeatSettings();
        settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        var ui = new MeatCarcassUi(
            () => p.CanManage,
            () => p.Online,
            (_, writeOff, _) =>
            {
                p.CloseCalls.Add(writeOff);
                return Task.FromResult(p.CloseAnswers.Count > 0 ? p.CloseAnswers.Dequeue() : MeatCarcassOutcome.Success);
            },
            (id, _) =>
            {
                p.DeleteCalls.Add(id);
                return Task.FromResult(p.DeleteAnswer);
            },
            () =>
            {
                p.Refreshes++;
                return Task.CompletedTask;
            },
            p.WithRevision ? () =>
            {
                p.RevisionOpens++;
                return p.RevisionOk;
            } : null,
            (_, title, message, confirm, cancel, danger) =>
            {
                p.Asked.Add((title, message, confirm, cancel, danger));
                return Task.FromResult(p.Yes.Count > 0 && p.Yes.Dequeue());
            },
            (_, title, message) =>
            {
                p.Told.Add((title, message));
                return Task.CompletedTask;
            });
        var options = new MeatCounterOptions(
            () => true, () => true, settings, () => Products,
            (_, _) =>
            {
                p.Loads++;
                return Task.FromResult(new MeatReportInput(Products, [new("p1", "Говядина лопатка на кости длинное название для проверки", 25.5m, 14_000m, 420m)], 18, ["Мясо"], [Carcass(p.CarcassOpen)], true));
            },
            () => Today,
            _ => { },
            ui);
        return new MeatCounterWindow(options);
    }

    private static T? ByName<T>(Window w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static void Show(Window w, UiSize? size = null)
    {
        using (UiShot.Render(w, size ?? new UiSize(1366, 768))) { }
        UiShot.Settle(8);
    }

    private static void SelectCarcass(Window w)
    {
        var card = w.GetVisualDescendants().OfType<Button>().First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains("Т-17")));
        card.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(4);
    }

    private static void Click(Window w, string name)
    {
        ByName<Button>(w, name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(10);
    }

    private static bool Visible(Window w, string name) => ByName<Button>(w, name) is { IsEffectivelyVisible: true };

    // ------------------------------------------------------------------ права и связь

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Buttons_are_hidden_without_the_right(bool noUiAtAll)
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe { CanManage = false };
        MeatCounterWindow window;
        if (noUiAtAll)
        {
            var settings = new MemoryMeatSettings();
            settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
            window = new MeatCounterWindow(new MeatCounterOptions(() => true, () => true, settings, () => Products,
                (_, _) => Task.FromResult(new MeatReportInput(Products, [], 0, ["Мясо"], [Carcass()], true)), () => Today, _ => { }));
        }
        else
            window = Create(probe);
        try
        {
            Show(window);
            SelectCarcass(window);
            Visible(window, "CloseCarcassButton").Should().BeFalse("без права кнопки «Закрыть тушу» нет");
            Visible(window, "DeleteCarcassButton").Should().BeFalse("без права кнопки «Удалить» нет");
            window.GetVisualDescendants().OfType<CarcassSchemeControl>().Should().NotBeEmpty("сама схема туши видна и без права");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void With_the_right_an_open_carcass_has_both_buttons_and_a_closed_one_only_delete()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var open = new Probe();
        var window = Create(open);
        try
        {
            Show(window);
            Visible(window, "CloseCarcassButton").Should().BeFalse("пока туша не выбрана, кнопок нет");
            SelectCarcass(window);
            Visible(window, "CloseCarcassButton").Should().BeTrue();
            Visible(window, "DeleteCarcassButton").Should().BeTrue();
            ByName<Button>(window, "CloseCarcassButton")!.IsEnabled.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var closed = new Probe { CarcassOpen = false };
        window = Create(closed);
        try
        {
            Show(window);
            SelectCarcass(window);
            Visible(window, "CloseCarcassButton").Should().BeFalse("закрытую тушу закрывать не нужно");
            Visible(window, "DeleteCarcassButton").Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Offline_the_buttons_are_disabled_with_an_explanation_and_send_nothing()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe { Online = false };
        var window = Create(probe);
        try
        {
            Show(window);
            SelectCarcass(window);
            var close = ByName<Button>(window, "CloseCarcassButton")!;
            close.IsEnabled.Should().BeFalse();
            ByName<Button>(window, "DeleteCarcassButton")!.IsEnabled.Should().BeFalse();
            ToolTip.GetTip(close).Should().Be("Нужна связь с сервером.");
            ByName<TextBlock>(window, "CarcassActionsNote")!.IsEffectivelyVisible.Should().BeTrue("подсказка видна и без мыши (касание)");
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            probe.Asked.Should().BeEmpty();
            probe.CloseCalls.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ закрытие

    [AvaloniaFact]
    public void Close_asks_first_and_cancel_sends_nothing()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe();
        probe.Yes.Enqueue(false);
        var window = Create(probe);
        try
        {
            Show(window);
            SelectCarcass(window);
            Click(window, "CloseCarcassButton");
            probe.Asked.Should().ContainSingle().Which.Message.Should().Contain("Т-17");
            probe.CloseCalls.Should().BeEmpty("без подтверждения запроса нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Close_of_a_non_empty_carcass_asks_about_the_rest_and_repeats_with_write_off_rest_true()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe();
        probe.Yes.Enqueue(true); // «Закрыть тушу?»
        probe.Yes.Enqueue(true); // «Списать остаток и закрыть»
        probe.CloseAnswers.Enqueue(new MeatCarcassOutcome(MeatCarcassResult.NotEmpty, MeatCarcassActions.NotEmptyText(48m, [new("Лопатка", 30m), new("Рёбра", 18m)]), 48m, [new("Лопатка", 30m), new("Рёбра", 18m)]));
        probe.CloseAnswers.Enqueue(MeatCarcassOutcome.Success);
        var window = Create(probe);
        try
        {
            Show(window);
            var loadsBefore = probe.Loads;
            SelectCarcass(window);
            Click(window, "CloseCarcassButton");

            probe.CloseCalls.Should().Equal(false, true);
            probe.Asked.Should().HaveCount(2);
            probe.Asked[1].Message.Should().Contain("Осталось 48 кг").And.Contain("Лопатка — 30 кг");
            probe.Asked[1].Confirm.Should().Be("Списать остаток и закрыть");
            probe.Asked[1].Cancel.Should().BeNull("«Отмена» — по умолчанию");
            probe.Refreshes.Should().Be(1, "список туш для чека перечитан");
            probe.Loads.Should().BeGreaterThan(loadsBefore, "отчёт перезагружен");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Declining_the_write_off_leaves_the_carcass_untouched()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe();
        probe.Yes.Enqueue(true);
        probe.Yes.Enqueue(false);
        probe.CloseAnswers.Enqueue(new MeatCarcassOutcome(MeatCarcassResult.NotEmpty, MeatCarcassActions.NotEmptyText(5m, []), 5m, []));
        var window = Create(probe);
        try
        {
            Show(window);
            SelectCarcass(window);
            Click(window, "CloseCarcassButton");
            probe.CloseCalls.Should().Equal(false);
            probe.Refreshes.Should().Be(0);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stock_mismatch_offers_to_open_the_stock_count(bool revisionCanOpen)
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe { WithRevision = revisionCanOpen, RevisionOk = true };
        probe.Yes.Enqueue(true); // закрыть?
        probe.Yes.Enqueue(true); // открыть ревизию
        probe.CloseAnswers.Enqueue(new MeatCarcassOutcome(MeatCarcassResult.StockMismatch, MeatCarcassActions.StockMismatchText()));
        var window = Create(probe);
        try
        {
            Show(window);
            SelectCarcass(window);
            Click(window, "CloseCarcassButton");
            if (revisionCanOpen)
            {
                probe.Asked.Should().HaveCount(2);
                probe.Asked[1].Message.Should().Be("Остаток на складе меньше, чем в туше — сначала проведите ревизию.");
                probe.Asked[1].Confirm.Should().Be("Открыть ревизию");
                probe.RevisionOpens.Should().Be(1);
                probe.Told.Should().BeEmpty();
            }
            else
            {
                probe.Asked.Should().ContainSingle("кнопки «Открыть ревизию» нет — только сообщение");
                probe.Told.Should().ContainSingle().Which.Message.Should().Contain("сначала проведите ревизию");
            }
            probe.CloseCalls.Should().ContainSingle().Which.Should().BeFalse("после stock_mismatch повтор не идёт");
            probe.Refreshes.Should().Be(0);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Forbidden_close_tells_there_is_no_right()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe();
        probe.Yes.Enqueue(true);
        probe.CloseAnswers.Enqueue(new MeatCarcassOutcome(MeatCarcassResult.Denied, MeatCarcassActions.DeniedText(true)));
        var window = Create(probe);
        try
        {
            Show(window);
            SelectCarcass(window);
            Click(window, "CloseCarcassButton");
            probe.Told.Should().ContainSingle().Which.Message.Should().StartWith("Нет права закрывать туши");
            probe.Refreshes.Should().Be(0);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ удаление

    [AvaloniaFact]
    public void Delete_warns_that_it_cannot_be_undone_and_refreshes_the_list()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe();
        probe.Yes.Enqueue(true);
        var window = Create(probe);
        try
        {
            Show(window);
            var loadsBefore = probe.Loads;
            SelectCarcass(window);
            Click(window, "DeleteCarcassButton");
            probe.Asked.Should().ContainSingle();
            probe.Asked[0].Message.Should().Contain("необратимо");
            probe.Asked[0].Danger.Should().BeTrue("опасное действие — красная кнопка");
            probe.DeleteCalls.Should().Equal("c1");
            probe.Refreshes.Should().Be(1);
            probe.Loads.Should().BeGreaterThan(loadsBefore);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Delete_cancelled_sends_nothing_and_a_carcass_in_use_is_explained()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var probe = new Probe();
        probe.Yes.Enqueue(false);
        var window = Create(probe);
        try
        {
            Show(window);
            SelectCarcass(window);
            Click(window, "DeleteCarcassButton");
            probe.DeleteCalls.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var inUse = new Probe { DeleteAnswer = new MeatCarcassOutcome(MeatCarcassResult.InUse, MeatCarcassActions.InUseText()) };
        inUse.Yes.Enqueue(true);
        window = Create(inUse);
        try
        {
            Show(window);
            SelectCarcass(window);
            Click(window, "DeleteCarcassButton");
            inUse.Told.Should().ContainSingle().Which.Message.Should().Contain("только закрыть");
            inUse.Refreshes.Should().Be(0, "ничего не изменилось");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ раскладка

    public static IEnumerable<object[]> LanguageMatrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }.Select(l => new object[] { l });

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    [AvaloniaTheory]
    [MemberData(nameof(LanguageMatrix))]
    public void Window_with_the_carcass_buttons_fits_online_and_offline(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var found = new List<string>();
        foreach (var online in new[] { true, false })
            foreach (var size in Sizes)
            {
                var window = Create(new Probe { Online = online });
                try
                {
                    Show(window, size);
                    SelectCarcass(window);
                    var slider = window.GetVisualDescendants().OfType<Slider>().FirstOrDefault();
                    if (slider is not null)
                        slider.Value = 1d;
                    UiShot.Settle(6);
                    var scope = $"meat-carcass-actions-{(online ? "online" : "offline")}|{size.Width}x{size.Height}";
                    found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail));
                    found.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
                }
                finally
                {
                    window.Close();
                    UiShot.Pump();
                }
            }
        found.Should().BeEmpty("кнопки «Закрыть тушу» и «Удалить» не налезают на схему и не обрезаны (" + Code(lang) + "):\n" + string.Join("\n", found.Take(20)));
    }

    [AvaloniaTheory]
    [MemberData(nameof(LanguageMatrix))]
    public void Question_and_message_dialogs_fit(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var title = "Т-17 · Говяжья туша";
        var longParts = new MeatCarcassLeftPart[]
        {
            new("Лопатка говяжья без кости (длинное название)", 30.25m), new("Рёбра говяжьи", 18m), new("Вырезка", 6.5m), new("Окорок на кости", 12m),
            new("Грудинка", 8m), new("Голяш", 5m), new("Обрезь на фарш", 4.75m),
        };
        var cases = new (string Name, Func<Window> Make)[]
        {
            ("close-ask", () => new PosConfirmDialog(MeatCounterWindow.CloseTitle, MeatCounterWindow.CloseAskText(title), MeatCounterWindow.CloseTitle)),
            ("not-empty", () => new PosConfirmDialog(MeatCounterWindow.CloseTitle, MeatCarcassActions.NotEmptyText(84.5m, longParts), MeatCounterWindow.WriteOffAndCloseLabel, null, PosConfirmAccent.Danger)),
            ("stock-mismatch", () => new PosConfirmDialog(MeatCounterWindow.CloseTitle, MeatCarcassActions.StockMismatchText(), MeatCounterWindow.OpenRevisionLabel)),
            ("delete-ask", () => new PosConfirmDialog(MeatCounterWindow.DeleteTitle, MeatCounterWindow.DeleteAskText(title), MeatCounterWindow.DeleteLabel, null, PosConfirmAccent.Danger)),
            ("denied", () => new PosAlertDialog(MeatCounterWindow.CloseTitle, MeatCarcassActions.DeniedText(true), PosAlertKind.Error)),
            ("in-use", () => new PosAlertDialog(MeatCounterWindow.DeleteTitle, MeatCarcassActions.InUseText(), PosAlertKind.Error)),
            ("no-answer", () => new PosAlertDialog(MeatCounterWindow.CloseTitle, MeatCarcassActions.NoAnswerText(), PosAlertKind.Error)),
        };
        var found = new List<string>();
        foreach (var size in Sizes)
            foreach (var (name, make) in cases)
            {
                var dialog = make();
                try
                {
                    using (UiShot.Render(dialog, size)) { }
                    UiShot.Settle(6);
                    var scope = $"meat-carcass-dialog-{name}|{size.Width}x{size.Height}";
                    found.AddRange(FormFieldsOverlapUiTests.FindViolations(dialog, scope).Select(v => v.Detail));
                    found.AddRange(TextClipChecker.Find(dialog, scope, Code(lang)).Select(v => v.Detail));
                }
                finally
                {
                    dialog.Close();
                    UiShot.Pump();
                }
            }
        found.Should().BeEmpty("окна-вопросы по туше не налезают и не обрезаны (" + Code(lang) + "):\n" + string.Join("\n", found.Take(20)));
    }
}
