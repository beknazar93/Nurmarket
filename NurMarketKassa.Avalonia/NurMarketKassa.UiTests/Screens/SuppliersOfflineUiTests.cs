using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся! Исправь»): без связи окна работают по сохранённой копии списка поставщиков и показывают плашку
/// «Данные из сохранённой копии (нет связи) — обновлено …»; когда связь вернулась — плашка пропадает, список обновляется. Окно «Поставщики» (программа владельца), выбор
/// поставщика в «Закупках» и «Склад → Приёмка»; первый запуск без копии и без связи — понятное состояние с «Повторить». Всё в Avalonia.Headless против поддельного сервера (WireMock):
/// «связи нет» = сервер отвечает ошибкой (500) или заглушки списка нет вовсе; проверяется и то, что плашка не налезает на соседние элементы и текст не обрезан.</summary>
[Collection("UiScenarios")]
public sealed class SuppliersOfflineUiTests : IDisposable
{
    public SuppliersOfflineUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        UiFake.Reset(); // заодно убирает сохранённую копию поставщиков этого сценария
        UiShot.Pump();
    }

    private const string Three = "{\"count\":3,\"results\":[{\"id\":\"sa\",\"full_name\":\"Альфа\",\"phone\":\"+996700000001\",\"inn\":\"11111111111111\"},"
                                 + "{\"id\":\"sb\",\"full_name\":\"Бета\",\"phone\":\"+996700000002\"},{\"id\":\"sc\",\"full_name\":\"Гамма\",\"phone\":\"+996700000003\"}]}";

    private const string Four = "{\"count\":4,\"results\":[{\"id\":\"sa\",\"full_name\":\"Альфа\",\"phone\":\"+996700000001\"},{\"id\":\"sb\",\"full_name\":\"Бета\",\"phone\":\"+996700000002\"},"
                                + "{\"id\":\"sc\",\"full_name\":\"Гамма\",\"phone\":\"+996700000003\"},{\"id\":\"sd\",\"full_name\":\"Дельта новая\",\"phone\":\"+996700000004\"}]}";

    private const string Kpi1500 = "{\"debt\":{\"amount\":\"1500.00\",\"count\":1},\"prepayment\":{\"amount\":\"0\",\"count\":0},\"sale\":{\"amount\":\"0\",\"count\":0}}";
    private const string Kpi0 = "{\"debt\":{\"amount\":\"0\",\"count\":0},\"prepayment\":{\"amount\":\"0\",\"count\":0},\"sale\":{\"amount\":\"0\",\"count\":0}}";

    /// <summary>Сервер как после обрыва: заглушки списка поставщиков нет (ответ — ошибка), остальное по умолчанию.</summary>
    private static void NetworkDown()
    {
        var fake = UiFake.Server;
        fake.Server.ResetMappings();
        fake.StubLogin();
        fake.StubProfile();
        fake.StubProducts();
        fake.Error("GET", "/api/main/clients/", 500, "down");
    }

    /// <summary>Сервер отвечает: список поставщиков, долги и приходы.</summary>
    private static void NetworkUp(string suppliers, string kpiA = Kpi1500)
    {
        var fake = UiFake.Server;
        fake.Server.ResetMappings();
        fake.StubLogin();
        fake.StubProfile();
        fake.StubProducts();
        fake.Json("GET", "/api/main/clients/", 200, suppliers);
        fake.Json("GET", "/api/main/clients/sa/kpis/", 200, kpiA);
        foreach (var id in new[] { "sb", "sc", "sd" })
            fake.Json("GET", $"/api/main/clients/{id}/kpis/", 200, Kpi0);
        fake.Json("GET", "/api/main/clients/sa/deals/", 200, "{\"results\":[]}");
        fake.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"results\":[]}");
    }

    private static void Wait(Func<bool> condition, int ms = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < deadline)
            UiShot.Settle(1, 30);
    }

    private static string Key(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" };

    private static string CopyWord(AppLanguage lang) => lang == AppLanguage.Kyrgyz ? "сакталган көчүрм" : "сохранённой копии";

    private static int Rows(Window w) => w.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible && b.Classes.Contains("sup-row"));

    private static Border? Note(Window w) => w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "SuppliersOfflineNote");

    private static bool NoteShown(Window w) => Note(w) is { IsEffectivelyVisible: true };

    private static string NoteText(Window w) => string.Join(" ", Note(w)?.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "") ?? Array.Empty<string>());

    private static string Digits(string text) => new(text.Where(char.IsDigit).ToArray());

    private static Rect BoundsIn(Visual root, Control c) => new(c.TranslatePoint(default, root) ?? default, c.Bounds.Size);

    /// <summary>2026-12-03 (живая проверка 1.18.2: после приёмки в «Поставщиках» оставался старый долг): долг поставщику записался — открытый список перечитывает
    /// этого поставщика сам, без «Обновить».</summary>
    [AvaloniaFact]
    public async Task SuppliersWindow_DebtJustRecorded_IsReReadWithoutRefresh()
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Reset();
        NetworkUp(Three);
        var window = new SuppliersWindow();
        window.AsOwnerSection();
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768)))
            {
                Wait(() => Rows(window) == 3 && Digits(UiDrive.AllText(window)).Contains("1500"));
                Digits(UiDrive.AllText(window)).Should().Contain("1500");

                NetworkUp(Three, Kpi1500.Replace("1500.00", "2750.00"));
                // то, что делает SupplierDebtRecorder после записи долга по приёмке
                var raised = (Action<string>?)typeof(SupplierDebtRecorder).GetField("DebtRecorded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null);
                raised.Should().NotBeNull("открытый раздел подписан на записанный долг");
                raised!("sa");
                Wait(() => Digits(UiDrive.AllText(window)).Contains("2750"));

                Digits(UiDrive.AllText(window)).Should().Contain("2750").And.NotContain("1500", "старая сумма не остаётся");
                Rows(window).Should().Be(3);
            }
        }
        finally
        {
            window.Close();
        }
    }

    // ------------------------------------------------------------------ окно «Поставщики» (программа владельца)

    [AvaloniaTheory]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    public async Task SuppliersWindow_WhenTheNetworkDrops_ShowsTheSavedCopyWithANote_AndRecoversWhenItReturns(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, lang);
        UiFake.Reset();
        NetworkUp(Three);
        var window = new SuppliersWindow();
        window.AsOwnerSection();
        try
        {
            using (UiShot.Render(window, new UiSize(width, height)))
            {
                Wait(() => Rows(window) == 3 && Note(window) is not null);
                Rows(window).Should().Be(3, "со связью — три поставщика с сервера");
                NoteShown(window).Should().BeFalse("со связью плашки «из копии» нет");
                // долги всех трёх посчитаны и сохранены в копию (запись — после последнего поставщика, а не по мере прихода строк)
                Wait(() => SuppliersSnapshotStore.Load() is { Summaries.Count: 3 } && Digits(UiDrive.AllText(window)).Contains("1500"), 15000);
                SuppliersSnapshotStore.Load()!.Summaries.Should().HaveCount(3, "сводки долгов записаны в копию");
                Digits(UiDrive.AllText(window)).Should().Contain("1500");

                // --- связь пропала: «Обновить» — список из копии, плашка, долги на время копии
                NetworkDown();
                UiDrive.Click(window, UiDrive.ButtonByText(window, "Обновить", "Жаңыртуу"));
                Wait(() => NoteShown(window));
                NoteShown(window).Should().BeTrue("сервер не ответил — плашка «Данные из сохранённой копии»");
                NoteText(window).Should().Contain(CopyWord(lang)).And.MatchRegex(@"\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}", "в плашке время, на которое сохранена копия");
                Wait(() => Rows(window) == 3, 5000);
                Rows(window).Should().Be(3, "список остался на месте");
                Digits(UiDrive.AllText(window)).Should().Contain("1500", "долг поставщику — по копии");
                UiDrive.AllText(window).Should().Contain("Альфа").And.Contain("Бета").And.Contain("Гамма");

                // плашка не налезает на плитки и список, текст не обрезан
                var note = Note(window)!;
                var noteBox = BoundsIn(window, note);
                var firstRow = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("sup-row")).Min(b => BoundsIn(window, b).Top);
                noteBox.Bottom.Should().BeLessThanOrEqualTo(firstRow + 0.5, "плашка выше списка");
                var kpi = window.GetVisualDescendants().OfType<NurMarketKassa.AvaloniaHost.Views.Controls.KpiTileGrid>().First();
                BoundsIn(window, kpi).Bottom.Should().BeLessThanOrEqualTo(noteBox.Top + 0.5, "плашка ниже плиток");
                noteBox.Right.Should().BeLessThanOrEqualTo(width + 0.5, "плашка в пределах окна");
                TextClipChecker.Find(window, "suppliers-offline", Key(lang)).Should().BeEmpty("текст плашки и списка не обрезан");

                // --- связь вернулась: плашка пропадает, список обновился (появился четвёртый поставщик)
                NetworkUp(Four);
                UiDrive.Click(window, UiDrive.ButtonByText(window, "Обновить", "Жаңыртуу"));
                Wait(() => !NoteShown(window) && Rows(window) == 4);
                NoteShown(window).Should().BeFalse("связь вернулась — плашка пропала");
                Rows(window).Should().Be(4, "список обновился с сервера");
                UiDrive.AllText(window).Should().Contain("Дельта новая");
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task SuppliersWindow_FirstRunWithoutNetworkAndWithoutACopy_ShowsAClearStateWithRetry_NotEndlessLoading()
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Reset();
        NetworkDown();
        UiShot.Settle(10, 30); // фоновые загрузки окон прежних сценариев (приёмка, закупки) доделаны и не подложат копию после сброса
        SuppliersSnapshotStore.ResetForTests();
        var window = new SuppliersWindow();
        window.AsOwnerSection();
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768)))
            {
                Wait(() => window.GetVisualDescendants().OfType<Border>().Any(b => b.IsEffectivelyVisible && b.Classes.Contains("state-block") && b.Tag is StateKind.Error or StateKind.Offline), 20000);
                var blocks = window.GetVisualDescendants().OfType<Border>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("state-block")).ToList();
                blocks.Should().ContainSingle("нет копии и нет связи — один понятный блок состояния, а не вечная «Загрузка…»; на экране: " + UiDrive.AllText(window).Replace('\n', '|'));
                blocks[0].Tag.Should().BeOneOf(StateKind.Error, StateKind.Offline);
                NoteShown(window).Should().BeFalse("копии нет — плашки «из копии» тоже нет");
                Rows(window).Should().Be(0);

                // «Повторить» — связь вернулась, список загрузился
                NetworkUp(Three);
                UiDrive.Click(window, UiDrive.ButtonByText(window, StateBlock.RetryText));
                Wait(() => Rows(window) == 3);
                Rows(window).Should().Be(3, "после «Повторить» поставщики загрузились");
                window.GetVisualDescendants().OfType<Border>().Count(b => b.IsEffectivelyVisible && b.Classes.Contains("state-block")).Should().Be(0);
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ выбор поставщика в «Закупках»

    [AvaloniaFact]
    public async Task PurchasesSupplierPicker_FromTheCopy_ShowsAShortNote_AndRecovers_AndNeverShowsEmptyForAFailedLoad()
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Reset();
        NetworkUp(Three);
        var api = TestHost.Services.GetRequiredService<NurMarketApiClient>();
        var picker = new PurchasesSupplierPicker(new SupplierApiService(api)) { MinWidth = 210, Width = 230 };
        var host = new Window { Content = new StackPanel { Margin = new Thickness(20), Children = { picker } } };
        try
        {
            using (UiShot.Render(host, new UiSize(600, 300)))
            {
                TextBlock Note() => picker.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "SuppliersCacheNote");

                await picker.LoadAsync();
                UiShot.Settle(3);
                picker.FromMemory.Should().BeFalse();
                picker.All.Should().HaveCount(3);
                Note().IsEffectivelyVisible.Should().BeFalse("со связью подписи нет");

                NetworkDown();
                await picker.LoadAsync();
                UiShot.Settle(3);
                picker.FromMemory.Should().BeTrue("сервер не ответил — список из сохранённой копии");
                picker.All.Select(s => s.Name).Should().Equal("Альфа", "Бета", "Гамма");
                Note().IsEffectivelyVisible.Should().BeTrue();
                Note().Text.Should().Contain("сохранённой копии");
                var buttonBox = BoundsIn(host, picker.GetVisualDescendants().OfType<Button>().First());
                BoundsIn(host, Note()).Top.Should().BeGreaterThanOrEqualTo(buttonBox.Bottom - 0.5, "подпись под кнопкой, а не поверх неё");
                BoundsIn(host, Note()).Right.Should().BeLessThanOrEqualTo(host.Bounds.Width + 0.5);
                TextClipChecker.Find(host, "picker-offline", "ru").Should().BeEmpty();

                NetworkUp(Four);
                await picker.LoadAsync();
                UiShot.Settle(3);
                picker.FromMemory.Should().BeFalse("связь вернулась — список свежий");
                picker.All.Should().HaveCount(4);
                Note().IsEffectivelyVisible.Should().BeFalse("подпись пропала");
            }

            // Первый запуск без копии и без связи: не «Поставщиков пока нет», а «не загрузился».
            SuppliersSnapshotStore.ResetForTests();
            NetworkDown();
            var fresh = new PurchasesSupplierPicker(new SupplierApiService(api));
            var host2 = new Window { Content = new StackPanel { Margin = new Thickness(20), Children = { fresh } } };
            using (UiShot.Render(host2, new UiSize(600, 300)))
            {
                await fresh.LoadAsync();
                UiShot.Settle(3);
                fresh.All.Should().BeEmpty();
                var note = fresh.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "SuppliersCacheNote");
                note.IsEffectivelyVisible.Should().BeTrue();
                note.Text.Should().Contain("не загрузился");
                NetworkUp(Three);
                await fresh.LoadAsync(); // то же, что делает кнопка «Повторить» в списке
                UiShot.Settle(3);
                fresh.All.Should().HaveCount(3);
                note.IsEffectivelyVisible.Should().BeFalse();
            }
            host2.Close();
        }
        finally
        {
            host.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ «Склад → Приёмка»

    [AvaloniaTheory]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    public async Task WarehouseReceiving_WithoutNetwork_TakesSuppliersFromTheCopy_ShowsTheNote_AndRefreshesWhenTheNetworkReturns(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, lang);
        UiFake.Reset();
        SuppliersSnapshotStore.SaveList(new[]
        {
            new SupplierInfo("sa", "Альфа", "+996700000001", "", "", "", "", "", "", "", null),
            new SupplierInfo("sb", "Бета", "+996700000002", "", "", "", "", "", "", "", null),
        });
        NetworkDown(); // сервер не отдаёт список поставщиков
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
            UiShot.Settle(6);
            TextBlock? Note() => window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "ReceivingSuppliersCacheNote");
            Wait(() => Note() is not null, 20000);
            Note().Should().NotBeNull("подпись про сохранённую копию вставлена в блок «Поставщик» приёмки");
            var vm = (WarehouseViewModel)window.DataContext!;
            await vm.LoadReceivingSuppliersAsync(force: true);
            Wait(() => Note()!.IsEffectivelyVisible, 15000);

            Note()!.IsEffectivelyVisible.Should().BeTrue("нет связи — подпись видна");
            Note()!.Text.Should().Contain(lang == AppLanguage.Kyrgyz ? "сакталган көчүрм" : "сохранённой копии");
            vm.ReceivingSuppliers.Select(s => s.Name).Should().Contain(new[] { "Альфа", "Бета" }, "поставщики для приёмки — из копии");
            vm.ReceivingSuppliersCachedAt.Should().NotBeNull();

            // подпись не налезает на ряд «Поставщик … ＋ … Накладная» и на панель под ним
            var wrap = UiDrive.Find<WrapPanel>(window, "ReceivingSupplierWrap");
            BoundsIn(window, Note()!).Top.Should().BeGreaterThanOrEqualTo(BoundsIn(window, wrap).Bottom - 0.5, "подпись ниже ряда кнопок поставщика");
            BoundsIn(window, Note()!).Right.Should().BeLessThanOrEqualTo(width + 0.5, "подпись в пределах окна");
            TextClipChecker.Find(window, "warehouse-suppliers-offline", Key(lang)).Where(v => (v.Detail ?? "").Contains("ReceivingSuppliersCacheNote")).Should().BeEmpty();

            // связь вернулась: свежий список, подпись исчезла, новый поставщик в списке
            NetworkUp(Four);
            await vm.LoadReceivingSuppliersAsync(force: true);
            Wait(() => !Note()!.IsEffectivelyVisible, 10000);
            Note()!.IsEffectivelyVisible.Should().BeFalse("связь вернулась — подпись пропала");
            vm.ReceivingSuppliers.Select(s => s.Name).Should().Contain("Дельта новая");
            vm.ReceivingSuppliersCachedAt.Should().BeNull();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
