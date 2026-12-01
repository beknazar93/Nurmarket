using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-01 (1.18.0, страница «Весы» в Маркетплейсе): 7 кадров настоящих окон ПРОГРАММЫ ВЛАДЕЛЬЦА (отправка цен на весы — только там) на вымышленном магазине:
/// 1 «Настройки → Весы» (список весов), 2 «Настройки весов» (марка и адрес), 3 «Инструкция подключения», 4 «Весы» — отмечены товары с PLU, 5 то же окно после отправки («✓ отправлено»),
/// 6 автоотправка (галочка и подпись), 7 окно «Весы — отдельное дополнение» (тариф «Старт»). Включается NURMARKET_MP_SHOTS=1 (см. MarketplaceShots), папка scales.
/// Отправка в кадре 5 идёт на ЗАГЛУШКУ весов TM-30F на этом же компьютере (127.0.0.1, закрытый порт заглушки открывается только на время теста): никакие настоящие весы и данные не задействованы.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceShotsScalesTests
{
    private const string Folder = "scales";
    private static readonly UiSize Frame = new(MarketplaceShots.Width, MarketplaceShots.Height);
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;

    /// <summary>Вымышленные весовые товары: (id, название ru/ky/uz, цена, PLU, категория ru/ky/uz).</summary>
    private static (string Id, string[] Name, int Price, int Plu, string[] Category)[] Goods() =>
    [
        ("w1", ["Сыр Российский", "Орус быштагы", "Rus pishlog'i"], 690, 11, ["Сыры", "Быштактар", "Pishloqlar"]),
        ("w2", ["Колбаса докторская", "Дарыгерлик колбасасы", "Doktorskaya kolbasa"], 540, 12, ["Колбасы", "Колбасалар", "Kolbasalar"]),
        ("w3", ["Курица охлаждённая", "Муздатылган тоок", "Sovutilgan tovuq"], 385, 13, ["Мясо", "Эт", "Go'sht"]),
        ("w4", ["Говядина вырезка", "Уй эти (филе)", "Mol go'shti (file)"], 780, 14, ["Мясо", "Эт", "Go'sht"]),
        ("w5", ["Яблоки Голден", "Алма Голден", "Olma Golden"], 120, 21, ["Фрукты", "Мөмөлөр", "Mevalar"]),
        ("w6", ["Бананы", "Банан", "Banan"], 150, 22, ["Фрукты", "Мөмөлөр", "Mevalar"]),
        ("w7", ["Огурцы свежие", "Жаңы бадыраң", "Yangi bodring"], 110, 31, ["Овощи", "Жашылчалар", "Sabzavotlar"]),
        ("w8", ["Помидоры розовые", "Кызгылт помидор", "Pushti pomidor"], 190, 32, ["Овощи", "Жашылчалар", "Sabzavotlar"]),
    ];

    private static int Idx(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => 1, AppLanguage.Uzbek => 2, _ => 0 };

    /// <summary>Заглушка весов TM-30F: на каждую строку команды отвечает «принято» (как настоящие весы, формат — DahuaTmPricePointTests).</summary>
    private sealed class FakeTmScale : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public FakeTmScale()
        {
            _listener.Start();
            _ = Task.Run(AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    _ = Task.Run(() => Serve(client));
                }
            }
            catch (Exception)
            {
                // тест закончился
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var buffer = new byte[8192];
                var pending = new StringBuilder();
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        var n = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                        if (n == 0)
                            break;
                        pending.Append(Encoding.ASCII.GetString(buffer, 0, n));
                        var text = pending.ToString();
                        int cut;
                        while ((cut = text.IndexOf("\r\n", StringComparison.Ordinal)) >= 0)
                        {
                            await stream.WriteAsync(Encoding.ASCII.GetBytes("0v0001a\r\n\u0003"), _cts.Token).ConfigureAwait(false);
                            text = text[(cut + 2)..];
                        }
                        pending.Clear().Append(text);
                    }
                }
                catch (Exception)
                {
                    // клиент закрыл соединение
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
        }
    }

    private static void WaitFor(Func<bool> condition, int ms = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < deadline)
            UiShot.Settle(1, 40);
    }

    private static void SetPlan(string code, string name)
    {
        LastCompanyProp.SetValue(null, new CompanyDto { Id = "demo-shop", SubscriptionPlanName = name });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null, new PlanLimits(null, null, null), null, null));
    }

    private const string TmIp = "192.168.0.50"; // 2026-12-01: адрес из сети этого ПК — иначе окно пишет «Компьютер не в этой сети (у компьютера: …)» с настоящими адресами ПК

    private static void FillProfiles(AppLanguage lang)
    {
        var i = Idx(lang);
        var main = LabelScaleStore.Active;
        main.Name = new[] { "Мясо и сыры", "Эт жана быштак", "Go'sht va pishloq" }[i];
        main.Brand = "tm";
        main.Ip = TmIp;
        main.Port = 4001;
        main.AutoSend = false;
        LabelScaleStore.Activate(main);

        var veg = LabelScaleStore.Add();
        veg.Name = new[] { "Овощи и фрукты", "Жашылча жана мөмө", "Sabzavot va mevalar" }[i];
        veg.Brand = "rongta";
        veg.Ip = "192.168.0.51";
        veg.Port = 5001;
        veg.RongtaSource = "lan";

        var entrance = LabelScaleStore.Add();
        entrance.Name = new[] { "Весы у входа", "Кирешедеги тараза", "Kirishdagi tarozi" }[i];
        entrance.Brand = "shtrikh";
        entrance.Ip = "192.168.0.52";
        entrance.Port = 1111;
        entrance.ShtrikhDirect = true;
        entrance.Categories = [new[] { "Сыры", "Быштактар", "Pishloqlar" }[i]];

        // 2026-12-01: без этого первое открытие окна «Весы» показывает окно «Номера PLU закреплены» (затемнение в кадре); у настоящих весов оно уже было показано
        foreach (var scale in LabelScaleStore.All)
            scale.PluPinnedFrom = "—";
        LabelScaleStore.Activate(main);
    }

    /// <summary>Вымышленный каталог весовых товаров: PLU по порядку списка (как покажет окно «Весы»).</summary>
    private static void SetCatalog(AppLanguage lang)
    {
        var i = Idx(lang);
        CatalogCacheService.Products.Clear();
        var ordered = Goods().OrderBy(g => g.Name[i], StringComparer.CurrentCultureIgnoreCase).ToList();
        for (var n = 0; n < ordered.Count; n++)
        {
            var g = ordered[n];
            var tile = new CatalogProductTileVm(g.Id, g.Name[i], g.Price + " сом", true) { Unit = "кг", Plu = n + 1, MustWeigh = true, Category = g.Category[i] };
            ProductUnitNormalizer.ApplyToTile(tile);
            CatalogCacheService.Products.Add(tile);
        }
    }

    private static void ScrollPage(Window window, bool toEnd)
    {
        var sv = window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.Extent.Height > s.Viewport.Height + 1).OrderByDescending(s => s.Bounds.Width * s.Bounds.Height).FirstOrDefault();
        if (sv is null)
            return;
        sv.Offset = new Vector(0, toEnd ? sv.Extent.Height : 0);
        UiShot.Settle(4, 40);
    }

    /// <summary>Окно «Весы» при показе (и после отправки) бывает затемнено полупрозрачной вуалью — ждём, пока белая карточка шапки станет светлой (до ~20 с), иначе кадр серый.</summary>
    private static void WaitUndim(Window window)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            using var shot = UiShot.Render(window, Frame);
            long sum = 0;
            var n = 0;
            for (var x = 300; x < 700; x += 20)
                for (var y = 80; y < 100; y += 5)
                {
                    var c = shot.GetPixel(x, y);
                    sum += c.Red + c.Green + c.Blue;
                    n += 3;
                }
            if (sum / n >= 240)
                return;
            UiShot.Settle(5, 100);
        }
        Console.WriteLine("ВНИМАНИЕ: затемнение окна «Весы» не ушло за 20 с");
    }

    private static void Raise(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    /// <summary>Кадр модального окна поверх затемнённого кадра окна-основы — как в программе владельца.</summary>
    private static SKBitmap Over(SKBitmap baseFrame, Window dialog)
    {
        using var d = KbShots.Frame(dialog);
        return KbShots.Overlay(baseFrame, d);
    }

    [AvaloniaFact]
    public async Task Scales_Frames()
    {
        if (!MarketplaceShots.Want(Folder))
            return;
        await TestHost.WarmAsync();
        UiFake.Reset();
        var savedOwner = AppMode.IsOwner;
        var savedCompany = LastCompanyProp.GetValue(null);
        var savedPlanName = UserPreferences.Instance.LastKnownPlanName;
        var savedProducts = CatalogCacheService.Products.ToList();
        var savedGrace = UserPreferences.Instance.ScalesGraceUntil;
        var savedUnlocked = UserPreferences.Instance.ScalesUnlocked;
        var savedWorkingArea = ModalShell.WorkingAreaForTests;
        var savedLockedPrompt = ScalesGate.LockedPrompt;
        using var fake = new FakeTmScale();
        try
        {
            IsOwnerProp.SetValue(null, true);
            UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
                "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"owner@demo.kg\",\"full_name\":\"Демо Владелец\",\"role\":\"owner\",\"can_view_settings\":true}}");
            UiFake.Server.Json("GET", "/api/users/profile/", 200,
                "{\"id\":\"u1\",\"email\":\"owner@demo.kg\",\"full_name\":\"Демо Владелец\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Демо магазин\"}}");
            await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("owner@demo.kg", "12345678");
            ModalShell.WorkingAreaForTests = new Avalonia.Size(Frame.Width, Frame.Height);

            foreach (var lang in MarketplaceShots.Langs)
            {
                UiShot.Setup(UiTheme.Light, lang);
                UiShot.ResetPersistedStateForSnapshots();
                var i = Idx(lang);
                ServerCapabilities.SetPlanForTests(null);
                LastCompanyProp.SetValue(null, savedCompany);
                UserPreferences.Instance.ScalesUnlocked = false;
                UserPreferences.Instance.ScalesGraceUntil = new DateTime(2020, 1, 1);
                try { File.Delete(Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "label-scales.json")); } catch (IOException) { }
                LabelScaleStore.ResetMemory();
                SetCatalog(lang);
                FillProfiles(lang);
                var profile = LabelScaleStore.Active;

                // 1. Настройки → Весы: список весов магазина; 2. «Настройки весов»: марка и адрес
                var settings = TestHost.Services.GetRequiredService<PosSettingsWindow>();
                try
                {
                    settings.Show();
                    UiShot.Settle(4, 40);
                    if (!settings.SelectNavTab("scales"))
                        throw new InvalidOperationException("вкладка «Весы» не открылась");
                    UiShot.Settle(4, 40);
                    var view = settings.GetVisualDescendants().OfType<ScaleSettingsView>().Single();
                    view.ShowSection(1);
                    view.BuildScaleList();
                    UiShot.Settle(6, 40);
                    using var settingsFrame = UiShot.Render(settings, Frame);
                    MarketplaceShots.Save(settingsFrame, Folder, 1, lang);

                    var edit = new LabelScaleEditWindow(LabelScaleStore.All[0]);
                    edit.Show();
                    UiShot.Settle(6, 40);
                    var sv = edit.GetVisualDescendants().OfType<ScrollViewer>().Where(x => x.Extent.Height > x.Viewport.Height + 1).OrderByDescending(x => x.Bounds.Height).FirstOrDefault();
                    if (sv is not null)
                    {
                        sv.Offset = new Vector(0, 285); // выше — серая плашка «в одной сети с компьютером (192.168.0.100/24)» с настоящим адресом этого ПК: она остаётся под подвалом окна
                        UiShot.Settle(4, 40);
                    }
                    using (var f2 = Over(settingsFrame, edit))
                        MarketplaceShots.Save(f2, Folder, 2, lang);
                    edit.Close();
                    UiShot.Pump();
                }
                finally
                {
                    settings.Close();
                    UiShot.Pump();
                }

                // 3–5. Окно «Весы»: «Проверка перед отправкой» (3), отмеченные товары с PLU (4), результат «✓ отправлено» (5)
                LabelScaleStore.Activate(profile);
                var window = new ScalesPluWindow();
                try
                {
                    UiShot.Render(window, Frame).Dispose();
                    UiShot.Settle(10, 100);
                    ScrollPage(window, false);
                    WaitUndim(window);
                    using var f4 = UiShot.Render(window, Frame);
                    MarketplaceShots.Save(f4, Folder, 4, lang);

                    var issues = new List<ScalePreflightIssue>
                    {
                        new(ScalePreflightKind.PriceZero, ScalePreflightSeverity.Error, "d1", new[] { "Груши", "Алмурут", "Nok" }[i], ""),
                        new(ScalePreflightKind.NoPlu, ScalePreflightSeverity.Error, "d2", new[] { "Творог развесной", "Салмак менен сүзмө", "Vaznli tvorog" }[i], ""),
                        new(ScalePreflightKind.AmountOverCeiling, ScalePreflightSeverity.Warning, "d3", new[] { "Икра красная", "Кызыл уылдырык", "Qizil ikra" }[i], "999,99"),
                    };
                    var preflight = new ScalesPreflightWindow(() => issues.ToList(), x => issues.Remove(x));
                    preflight.Show();
                    UiShot.Settle(6, 40);
                    using (var f3 = Over(f4, preflight))
                        MarketplaceShots.Save(f3, Folder, 3, lang);
                    preflight.Close();
                    UiShot.Pump();

                    // отправка идёт на заглушку весов на этом ПК: адрес и порт подменяются только на время отправки (окно уже показало адрес весов)
                    var prefs = UserPreferences.Instance;
                    prefs.TmScaleIp = "127.0.0.1";
                    prefs.TmScalePort = fake.Port;
                    Raise(UiDrive.Find<Button>(window, "SendButton"));
                    var status = UiDrive.Find<TextBlock>(window, "StatusText");
                    WaitFor(() => !string.IsNullOrEmpty(status.Text) && !status.Text.EndsWith("…", StringComparison.Ordinal));
                    UiShot.Settle(10, 100);
                    Console.WriteLine($"[{lang}] статус после отправки: {status.Text}");
                    ScrollPage(window, true);
                    WaitUndim(window);
                    using var f5 = UiShot.Render(window, Frame);
                    MarketplaceShots.Save(f5, Folder, 5, lang);
                }
                finally
                {
                    window.Close();
                    UiShot.Pump();
                    LabelScaleStore.Activate(profile);
                }

                // 6. Автоотправка: изменённый товар уходит тихо (тот же код, что у фоновой автоотправки), в окне — галочка и «последняя автоотправка»
                profile.Ip = "127.0.0.1";
                profile.Port = fake.Port;
                var cheese = CatalogCacheService.Products.First(p => p.Id == "w1");
                var auto = await ScalesPluWindow.RunAutoSendAsync(profile, [cheese.Id]);
                Console.WriteLine($"[{lang}] автоотправка: ок={auto.Ok}, товаров={auto.Sent}, {auto.Error}");
                profile.Ip = TmIp;
                profile.Port = 4001;
                profile.AutoSend = true;
                profile.AutoSendAt = new DateTime(2026, 12, 1, 14, 32, 0);
                profile.AutoSendCount = 1;
                profile.AutoSendError = null;
                profile.AutoSendRetryAt = null;
                LabelScaleStore.Activate(profile);
                var autoWindow = new ScalesPluWindow();
                try
                {
                    UiShot.Render(autoWindow, Frame).Dispose();
                    UiShot.Settle(10, 100);
                    ScrollPage(autoWindow, false);
                    WaitUndim(autoWindow);
                    using var f6 = UiShot.Render(autoWindow, Frame);
                    MarketplaceShots.Save(f6, Folder, 6, lang);
                }
                finally
                {
                    autoWindow.Close();
                    UiShot.Pump();
                }

                // 7. «Весы — отдельное дополнение» (тариф «Старт»), поверх страницы «Настройки → Весы»
                SetPlan("start", "Старт");
                var settingsStart = TestHost.Services.GetRequiredService<PosSettingsWindow>();
                try
                {
                    settingsStart.Show();
                    UiShot.Settle(4, 40);
                    settingsStart.SelectNavTab("scales");
                    UiShot.Settle(4, 40);
                    var view = settingsStart.GetVisualDescendants().OfType<ScaleSettingsView>().Single();
                    view.ShowSection(1);
                    view.BuildScaleList();
                    UiShot.Settle(6, 40);
                    using var startFrame = UiShot.Render(settingsStart, Frame);
                    var locked = new ScalesLockedWindow();
                    try
                    {
                        locked.Show();
                        UiShot.Settle(6, 40);
                        using var f7 = Over(startFrame, locked);
                        MarketplaceShots.Save(f7, Folder, 7, lang);
                    }
                    finally
                    {
                        locked.Close();
                    }
                }
                finally
                {
                    settingsStart.Close();
                    UiShot.Pump();
                    ServerCapabilities.SetPlanForTests(null);
                    LastCompanyProp.SetValue(null, savedCompany);
                }
            }
        }
        finally
        {
            ModalShell.WorkingAreaForTests = savedWorkingArea;
            ScalesGate.LockedPrompt = savedLockedPrompt;
            ServerCapabilities.SetPlanForTests(null);
            LastCompanyProp.SetValue(null, savedCompany);
            UserPreferences.Instance.LastKnownPlanName = savedPlanName;
            UserPreferences.Instance.ScalesGraceUntil = savedGrace;
            UserPreferences.Instance.ScalesUnlocked = savedUnlocked;
            IsOwnerProp.SetValue(null, savedOwner);
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(savedProducts);
            try { File.Delete(Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "label-scales.json")); } catch (IOException) { }
            LabelScaleStore.ResetMemory();
            UiFake.Reset();
        }
    }
}
