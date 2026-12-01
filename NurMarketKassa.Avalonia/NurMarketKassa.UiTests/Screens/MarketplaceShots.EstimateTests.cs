using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-01 (1.18.0, страница «Смета» в Маркетплейсе): 8 кадров НАСТОЯЩИХ окон сметы (светлая тема, 1280×720) на вымышленном строймаркете «СТРОЙ-ДОМ»:
/// 1 список смет (статусы «Принята», «Отправлена», «Черновик» и «Цены могли измениться»), 2 редактор с разделами «Стены / Пол / Работа», 3 «Рассчитать материал»: краска на стены комнаты 4×5×2,7 м,
/// проёмы 3,3 м² вычтены, 4 то же для плитки на пол (запас 10 %, упаковка 1,44 м², упаковки вверх), 5 цена «Прораб (опт)», общая скидка и себестоимость с маржой (вид владельца / права на закупку),
/// 6 печать A4 (предпросмотр листа клиента), 7 «Открыть в WhatsApp» (строка состояния; сам WhatsApp в кадр не попадает), 8 «Добавить всё в чек»: вопрос кассиру с тем, что изменилось с момента сметы.
/// Числа считает настоящий код (EstimateCalc / EstimateRules). Окна «закрыта продажей» в смете нет — статус «Принята» ставится после переноса в чек. Включается NURMARKET_MP_SHOTS=1
/// (см. MarketplaceShots), папка estimate. Данные вымышленные (временный файл смет, каталог-заглушка), на диск настоящей кассы ничего не пишется.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceShotsEstimateTests
{
    private const string Folder = "estimate";
    private static readonly UiSize Hd = new(MarketplaceShots.Width, MarketplaceShots.Height);
    private static readonly DateTime Today = new(2026, 12, 1);

    private static int Idx(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => 1, AppLanguage.Uzbek => 2, _ => 0 };

    private static string L(int i, string ru, string ky, string uz) => i switch { 1 => ky, 2 => uz, _ => ru };

    private sealed class Catalog : IEstimateCatalog
    {
        public Dictionary<string, EstimateCatalogInfo> Items { get; } = new();

        public List<EstimateCatalogInfo> Search(string query, int max = 8) =>
            Items.Values.Where(i => i.Id == query || i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Take(max).ToList();

        public EstimateCatalogInfo? Find(string id) => Items.GetValueOrDefault(id);
    }

    private sealed class Till : IEstimateTill
    {
        public Task<bool> AddProductAsync(string productId, decimal quantity) => Task.FromResult(true);

        public bool AddCustomLine(string name, decimal amount) => true;
    }

    private static Catalog MakeCatalog(int i)
    {
        var c = new Catalog();
        c.Items["p1"] = new("p1", L(i, "Краска акриловая белая 10 л", "Акрил боёк ак 10 л", "Akril bo'yoq oq 10 l"), L(i, "банка", "банка", "banka"), 3200m, 3000m, 2500m, 20m, false);
        c.Items["p2"] = new("p2", L(i, "Плитка керамическая 30×60, 1,44 м²", "Керамикалык плитка 30×60, 1,44 м²", "Keramik plitka 30×60, 1,44 m²"), L(i, "уп", "таңгак", "qad."), 1800m, 1700m, 1400m, 40m, false);
        c.Items["p3"] = new("p3", L(i, "Клей плиточный 25 кг", "Плитка желими 25 кг", "Plitka yelimi 25 kg"), L(i, "мешок", "кап", "qop"), 450m, 420m, 350m, 3m, false);
        return c;
    }

    private static EstimateDeps MakeDeps(EstimateStore store, Catalog catalog, bool seeCost, bool till, Func<string, string, Task<bool>>? confirm = null) => new()
    {
        Store = store,
        Catalog = catalog,
        Till = till ? new Till() : null,
        PrintRibbon = _ => Task.FromResult<string?>(null),
        OpenWhatsApp = (_, _) => { },
        CopyText = _ => Task.CompletedTask,
        Confirm = confirm ?? ((_, _) => Task.FromResult(true)),
        CanSeeCost = () => seeCost,
        CanEditNorms = () => true,
        Today = () => Today,
        Buyers = () => Task.FromResult(new List<ClientDocsUi.Buyer>()),
        Cashier = () => L(0, "Айгуль", "Айгуль", "Aygul"),
    };

    /// <summary>Смета «Ремонт комнаты 4×5 м»: количества берутся у настоящего калькулятора (краска на стены с проёмами, плитка на пол), цены — по уровню сметы.</summary>
    private static EstimateDoc BuildMain(EstimateStore store, Catalog catalog, int i, EstimateLevel level, decimal discount)
    {
        var doc = store.Create(d =>
        {
            d.Title = L(i, "Ремонт комнаты 4×5 м", "Бөлмөнү оңдоо 4×5 м", "Xonani ta'mirlash 4×5 m");
            d.ClientName = L(i, "Бакыт Асанов", "Бакыт Асанов", "Bakyt Asanov");
            d.Phone = "0700 123 456";
            d.Address = L(i, "ул. Ленина 5, кв. 12", "Ленин көчөсү 5, 12-кв.", "Lenin ko'chasi 5, 12-xonadon");
            d.Level = level;
            d.DiscountPercent = discount;
        });
        var walls = new EstimateSection { Name = L(i, "Стены", "Дубалдар", "Devorlar") };
        var floor = new EstimateSection { Name = L(i, "Пол", "Пол", "Pol") };
        var work = new EstimateSection { Name = L(i, "Работа", "Иш", "Ish") };
        doc.Sections.AddRange([walls, floor, work]);
        var room = new EstimateCalcInput { Length = 4m, Width = 5m, Height = 2.7m };
        var paint = EstimateCalc.ToLine(EstimateCalc.Run(EstimateCalc.Defaults(EstimateMaterial.Paint) with { Length = 4m, Width = 5m, Height = 2.7m, Openings = 3.3m }), catalog.Items["p1"], level)!;
        paint.SectionId = walls.Id;
        var tile = EstimateCalc.ToLine(EstimateCalc.Run(EstimateCalc.Defaults(EstimateMaterial.Tile) with { Length = room.Length, Width = room.Width }), catalog.Items["p2"], level)!;
        tile.SectionId = floor.Id;
        var job = new EstimateLine
        {
            SectionId = work.Id, Qty = 1m, Unit = L(i, "усл.", "шарт.", "shart."), Price = 15000m, ReservePercent = 0m,
            Name = L(i, "Работа: укладка плитки и покраска стен", "Иш: плитка төшөө жана дубалдарды боёо", "Ish: plitka yotqizish va devorlarni bo'yash"),
        };
        doc.Lines.AddRange([paint, tile, job]);
        store.Save(doc);
        return doc;
    }

    private static EstimateDoc BuildOther(EstimateStore store, Catalog catalog, string title, string client, EstimateStatus status, DateTime created, DateTime until, (string Id, decimal Qty)[] items, decimal work)
    {
        var doc = store.Create(d =>
        {
            d.Title = title;
            d.ClientName = client;
            d.Phone = "0555 000 111";
            d.CreatedAt = created;
            d.PricesAt = created;
            d.ValidUntil = until;
            d.Status = status;
        });
        foreach (var (id, qty) in items)
        {
            var line = new EstimateLine { Qty = qty, ReservePercent = 0m };
            EstimateRules.FillFromCatalog(line, catalog.Items[id], EstimateLevel.Retail);
            doc.Lines.Add(line);
        }
        doc.Lines.Add(new EstimateLine { Name = L(0, "Работа", "Иш", "Ish"), Unit = "усл.", Qty = 1m, Price = work, ReservePercent = 0m });
        store.Save(doc);
        return doc;
    }

    private static void Save(SKBitmap frame, int number, AppLanguage lang) => MarketplaceShots.Save(frame, Folder, number, lang);

    /// <summary>Окно сметы — модальное, в кассе оно стоит над окном кассы; в кадре — над затемнённой нейтральной подложкой (поля окна не чёрные).</summary>
    private static SKBitmap Composite(Window window)
    {
        // подсказка кнопки (мышь осталась над ней после клика) — не часть кадра
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(window, new Avalonia.Point(2, 2));
        UiShot.Settle(6, 40);
        using var back = new SKBitmap(Hd.Width, Hd.Height);
        back.Erase(new SKColor(0xE6, 0xEA, 0xF0));
        using var frame = KbShots.Frame(window, Hd);
        return KbShots.Overlay(back, frame);
    }

    private static void Shoot(Window window, int number, AppLanguage lang)
    {
        using var frame = Composite(window);
        Save(frame, number, lang);
    }

    private static void Close(Window window)
    {
        window.Close();
        UiShot.Pump();
    }

    [AvaloniaFact]
    public async Task Estimate_Frames()
    {
        if (!MarketplaceShots.Want(Folder))
            return;
        await TestHost.WarmAsync();
        var savedStore = UserPreferences.Instance.StoreName;
        var savedArea = ModalShell.WorkingAreaForTests;
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "mp-estimate-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            UserPreferences.Instance.StoreName = "СТРОЙ-ДОМ";
            ModalShell.WorkingAreaForTests = new Avalonia.Size(Hd.Width, Hd.Height);
            HardwareCalcSettings.Use(HardwareCalcSettings.CreateDefault());

            foreach (var lang in MarketplaceShots.Langs)
            {
                var i = Idx(lang);
                UiShot.Setup(UiTheme.Light, lang);
                var clock = Today.AddHours(10);
                var store = new EstimateStore(Path.Combine(dir, "estimates-" + i + ".json"), () => clock);
                var catalog = MakeCatalog(i);
                var cashier = MakeDeps(store, catalog, seeCost: false, till: true);

                // Сметы для списка: «Принята», «Отправлена», «Отправлена, срок прошёл» и главная — черновик.
                clock = Today.AddDays(-7).AddHours(10);
                BuildOther(store, catalog, L(i, "Баня 6×4 м", "Мончо 6×4 м", "Hammom 6×4 m"), L(i, "Омурбек Токтосунов", "Омурбек Токтосунов", "Omurbek Toktosunov"),
                    EstimateStatus.Accepted, clock, clock.AddDays(7), [("p2", 28m), ("p3", 6m)], 22000m);
                clock = Today.AddDays(-12).AddHours(10);
                BuildOther(store, catalog, L(i, "Кухня: плитка и стены", "Ашкана: плитка жана дубалдар", "Oshxona: plitka va devorlar"), L(i, "Нургул Эсенова", "Нургул Эсенова", "Nurgul Esenova"),
                    EstimateStatus.Sent, clock, clock.AddDays(7), [("p1", 3m), ("p2", 11m)], 9000m);
                clock = Today.AddDays(-2).AddHours(10);
                BuildOther(store, catalog, L(i, "Коридор: покраска", "Коридор: боёо", "Yo'lak: bo'yash"), L(i, "Айбек Сыдыков", "Айбек Сыдыков", "Aybek Sidikov"),
                    EstimateStatus.Sent, clock, clock.AddDays(7), [("p1", 4m)], 6000m);
                clock = Today.AddHours(10);
                var main = BuildMain(store, catalog, i, EstimateLevel.Retail, 5m);

                // 1. список смет
                var list = new EstimatesWindow(cashier);
                try
                {
                    using (UiShot.Render(list, Hd)) { }
                    list.Select(main.Id);
                    UiShot.Settle(6);
                    Shoot(list, 1, lang);
                }
                finally { Close(list); }

                // 2. редактор: разделы и позиции, посчитанные калькулятором
                var editor = new EstimateEditorWindow(cashier, main);
                try
                {
                    using (UiShot.Render(editor, Hd)) { }
                    UiShot.Settle(8);
                    Shoot(editor, 2, lang);
                }
                finally { Close(editor); }

                // 3. «Рассчитать материал»: краска на стены комнаты 4×5×2,7 м, проёмы 3,3 м² (окно и дверь) вычтены
                var calc = new EstimateCalcDialog(cashier, main, _ => true, EstimateMaterial.Paint);
                try
                {
                    using (UiShot.Render(calc, Hd)) { }
                    calc.SetField("len", "4"); UiShot.Settle(2);
                    calc.SetField("wid", "5"); UiShot.Settle(2);
                    calc.SetField("hgt", "2,7"); UiShot.Settle(2);
                    calc.SetField("open", "3,3"); UiShot.Settle(2);
                    calc.Link(catalog.Items["p1"]);
                    UiShot.Settle(6);
                    Shoot(calc, 3, lang);
                }
                finally { Close(calc); }

                // 4. то же для плитки на пол: запас 10 %, упаковка 1,44 м², упаковки считаются вверх
                var calcTile = new EstimateCalcDialog(cashier, main, _ => true, EstimateMaterial.Tile);
                try
                {
                    using (UiShot.Render(calcTile, Hd)) { }
                    calcTile.SetField("len", "4"); UiShot.Settle(2);
                    calcTile.SetField("wid", "5"); UiShot.Settle(2);
                    calcTile.SetField("open", ""); UiShot.Settle(2);
                    calcTile.Link(catalog.Items["p2"]);
                    UiShot.Settle(6);
                    Shoot(calcTile, 4, lang);
                }
                finally { Close(calcTile); }

                // 5. цена «Прораб (опт)», общая скидка; владелец (или сотрудник с правом на закупку) видит себестоимость и маржу — клиенту их не печатают
                clock = Today.AddHours(11);
                var foremanDoc = BuildMain(store, catalog, i, EstimateLevel.Foreman, 5m);
                var owner = MakeDeps(store, catalog, seeCost: true, till: true);
                var foreman = new EstimateEditorWindow(owner, foremanDoc);
                try
                {
                    using (UiShot.Render(foreman, Hd)) { }
                    UiShot.Settle(8);
                    Shoot(foreman, 5, lang);
                }
                finally { Close(foreman); }

                // 6. печать: лист A4 для клиента (бланк «Клиентов», без закупки и маржи)
                var print = new EstimatePrintWindow(cashier, main);
                try
                {
                    using (UiShot.Render(print, Hd)) { }
                    // список принтеров в кадре — вымышленный (в окне показываются принтеры этого компьютера)
                    var printers = print.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "EstimatePrinter");
                    printers.ItemsSource = new[] { L(i, "Принтер A4 (офис)", "A4 принтер (кеңсе)", "A4 printer (ofis)") };
                    printers.SelectedIndex = 0;
                    await print.RenderAsync();
                    UiShot.Settle(8);
                    Shoot(print, 6, lang);
                }
                finally { Close(print); }

                // 7. «Открыть в WhatsApp»: чат клиента с готовым текстом, отправляет сам продавец (в кадре — строка состояния окна)
                var whats = new EstimateEditorWindow(cashier, main);
                try
                {
                    using (UiShot.Render(whats, Hd)) { }
                    await whats.OpenWhatsAppAsync();
                    UiShot.Settle(8);
                    Shoot(whats, 7, lang);
                }
                finally { Close(whats); }

                // 8. «Добавить всё в чек»: вопрос кассиру и что изменилось с момента сметы (краска подорожала, плитки осталось меньше нужного)
                var stale = BuildMain(store, catalog, i, EstimateLevel.Retail, 5m);
                stale.Lines.First(l => l.ProductId == "p1").Price = 3000m;
                store.Save(stale);
                catalog.Items["p2"] = catalog.Items["p2"] with { Stock = 10m }; // плитки осталось 10 уп при нужных 16
                var ask = new TaskCompletionSource<bool>();
                (string Message, string Title)? asked = null;
                var withAsk = MakeDeps(store, catalog, seeCost: false, till: true, confirm: (message, title) => { asked = (message, title); return ask.Task; });
                var toCart = new EstimateEditorWindow(withAsk, stale);
                try
                {
                    using (UiShot.Render(toCart, Hd)) { }
                    UiShot.Settle(6);
                    var running = toCart.AddToCartAsync();
                    UiShot.Settle(4);
                    Assert.NotNull(asked);
                    using var baseFrame = Composite(toCart);
                    var dialog = new PosConfirmDialog(asked!.Value.Title, asked.Value.Message,
                        Tr.T("Добавить в чек", "Чекке кошуу", "Add to the receipt", "Fişe ekle", "Chekka qo'shu"), null);
                    try
                    {
                        using var d = KbShots.Frame(dialog);
                        using var over = KbShots.Overlay(baseFrame, d);
                        Save(over, 8, lang);
                    }
                    finally
                    {
                        dialog.Close();
                        UiShot.Pump();
                    }
                    ask.SetResult(false); // кадр снят — «Отмена»: чек и статус сметы не менялись
                    await running;
                }
                finally { Close(toCart); }
            }
        }
        finally
        {
            UserPreferences.Instance.StoreName = savedStore;
            ModalShell.WorkingAreaForTests = savedArea;
            HardwareCalcSettings.Use(null);
            try { Directory.Delete(dir, true); } catch { /* временная папка */ }
        }
    }
}
