using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.PhoneLink;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-13 (мобилка без интернета: товары через ПК): окно «Неотправленное» показывает товар, присланный телефоном («С телефона «Имя»»), в ждущем и в отказанном состоянии — на 5 языках и двух размерах
/// окна без обрезки текста и налезания полей; карточка «Телефон…» в Настройках → Печать: в программе владельца про товары без интернета (приём включается там же, накопителя сканов нет), в кассе — как раньше
/// плюс одна фраза про товары. Очередь — во временной папке, настоящие данные и сервер не трогаются; порт в этих проверках не открывается.</summary>
[Collection("UiScenarios")]
public sealed class PhoneProductViaPcUiTests : IDisposable
{
    private const BindingFlags NonPublic = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private static readonly UiSize[] Sizes = [new(1024, 600), new(1366, 768)];
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly Func<bool> _savedScannerOpen = PhoneLinkHost.ScannerOpenCheck;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-ui-phone-products-" + Guid.NewGuid().ToString("N"));

    public PhoneProductViaPcUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_dir);
        PendingProductQueue.DataDirOverride = _dir;
        PendingProductQueue.CompanyIdOverride = "co-ui-phone-products";
        PendingProductQueue.ToastOverride = (_, _) => { };
        PendingProductQueue.SaveLocalOverride = (_, realId) => realId;
        PendingProductQueue.DeleteLocalOverride = _ => { };
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true); // ничего не отправляется: записи остаются в очереди
    }

    public void Dispose()
    {
        // 2026-12-24 (аудит кассы №9, задача 2): очередь — общий синглтон; записи «Redmi Айбека/Старт» оставались в памяти после теста,
        // и снимок «Неотправленное» в общем прогоне показывал их (380x484 вместо пустого 380x194). Забываем задачи, пока папка теста ещё подменена.
        PendingProductQueue.Instance.DiscardAllForAccountSwitch();
        IsOwnerProp.SetValue(null, _savedIsOwner);
        PhoneLinkHost.ScannerOpenCheck = _savedScannerOpen;
        ServerOutageMonitor.ResetForTests();
        PendingProductQueue.DataDirOverride = null;
        PendingProductQueue.CompanyIdOverride = null;
        PendingProductQueue.ToastOverride = null;
        PendingProductQueue.SaveLocalOverride = null;
        PendingProductQueue.DeleteLocalOverride = null;
        try { Directory.Delete(_dir, true); } catch { /* не мешает */ }
    }

    public static IEnumerable<object[]> Matrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }
            .SelectMany(l => Sizes.Select(s => new object[] { l, s.Width, s.Height }));

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.English => "en", AppLanguage.Turkish => "tr", AppLanguage.Uzbek => "uz", _ => "ru" };

    private static PhoneLinkCall Call(string opId, string name) => new()
    {
        Op = PhoneProductHandler.OpPut,
        Phone = "phone-ui-0001",
        PhoneName = "Redmi Айбека",
        Body = new JsonObject { ["op_id"] = opId, ["name"] = name, ["price"] = 120, ["barcode"] = "4601234567" + opId[^3..] },
    };

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Outbox_ShowsPhoneProducts_WaitingAndRejected_WithoutClipping(AppLanguage lang, int w, int h)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var queue = PendingProductQueue.Instance;
        var handler = new PhoneProductHandler(queue, _ => "tmp-" + Guid.NewGuid().ToString("N")[..6], _ => null);
        (await handler.HandlePutAsync(Call("op-ui-waiting-0001", "Молоко 1 л"), CancellationToken.None)).Ok.Should().BeTrue();
        (await handler.HandlePutAsync(Call("op-ui-rejected-001", "Сахар"), CancellationToken.None)).Ok.Should().BeTrue();
        // второй товар сервер «не принял»: так выглядит запись после отказа (воркер в этой проверке не работает)
        var jobs = (List<PendingProductJob>)typeof(PendingProductQueue).GetField("_jobs", NonPublic)!.GetValue(queue)!;
        lock (typeof(PendingProductQueue).GetField("_sync", NonPublic)!.GetValue(queue)!)
        {
            var failed = jobs.Single(j => j.PhoneOpId == "op-ui-rejected-001");
            failed.Status = PendingProductStatus.Failed;
            failed.LastError = "Товар с таким штрихкодом уже существует.";
        }

        var items = new ProductOutboxSource(queue).Snapshot().ToList();
        items.Should().HaveCount(2);
        items.Should().OnlyContain(i => i.Subtitle != null && i.Subtitle.Contains("Redmi Айбека"), "у каждой записи с телефона есть пометка «С телефона «Имя»»");
        items.Single(i => i.Status == OutboxStatus.Error).Hint.Should().NotBeNullOrWhiteSpace();

        var window = (OutboxWindow)Activator.CreateInstance(typeof(OutboxWindow), nonPublic: true)!;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(6);
            typeof(OutboxWindow).GetField("_access", NonPublic)!.SetValue(window, new OutboxAccess(true, "Владелец"));
            typeof(OutboxWindow).GetMethod("ApplySnapshot", NonPublic)!.Invoke(window, new object[] { items });
            UiShot.Settle(6);
            using var shot = UiShot.Render(window, new UiSize(w, h));
            var tag = $"{lang} {w}x{h}";

            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
            texts.Should().Contain(t => t.Contains("Молоко 1 л"), $"название товара видно ({tag})");
            texts.Should().Contain(t => t.Contains("Redmi Айбека"), $"видно, с какого телефона пришёл товар ({tag})");
            texts.Should().Contain(t => t.Contains("Товар с таким штрихкодом уже существует."), $"причина отказа сервера видна ({tag})");
            window.Bounds.Width.Should().BeLessThanOrEqualTo(w + 0.5);
            TextClipChecker.Find(window, "outbox-phone-product", Code(lang)).Should().BeEmpty($"текст не обрезан ({tag})");
            FormFieldsOverlapUiTests.FindViolations(window, "outbox-phone-product").Should().BeEmpty($"поля и кнопки не налезают ({tag})");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static string AllText(Control root) =>
        string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? ""));

    /// <summary>Три случая карточки «Телефон…»: программа владельца, касса без «Касса Плюс» (на «Старте» — только товары без интернета, «Подключить телефон» есть), касса с «Касса Плюс» (как раньше + фраза про товары).</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SettingsCard_OwnerAndStartWithoutKassaPlus_AreAboutProducts_KassaPlusAddsScanner(AppLanguage lang, int w, int h)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var tag = $"{lang} {w}x{h}";
        var productsTitle = Tr.T("Телефон: товары без интернета", "Телефон: интернетсиз товарлар", "Phone: products without internet", "Telefon: internetsiz ürünler", "Telefon: internetsiz tovarlar");
        var productsToggle = Tr.T("Принимать товары с телефонов", "Телефондордон товарларды кабыл алуу", "Accept products from phones", "Telefonlardan ürün kabul et", "Telefonlardan tovarlarni qabul qilish");
        var scannerTitle = Tr.T("Телефон как сканер", "Телефон сканер катары", "Phone as a scanner", "Telefon tarayıcı olarak", "Telefon skaner sifatida");
        var scannerToggle = Tr.T("Принимать сканы с телефонов", "Телефондордон сканерлөөнү кабыл алуу", "Accept scans from phones", "Telefonlardan taramaları kabul et", "Telefonlardan skanerlashni qabul qilish");
        var buffer = Tr.T("Накопитель сканов…", "Скан топтогуч…", "Scan collector…", "Okutma biriktirici…", "Skan to'plagich…");
        var connect = Tr.T("Подключить телефон", "Телефонду туташтыруу", "Connect a phone", "Telefonu bağla", "Telefonni ulash");
        var tillProducts = Tr.T("Если у телефона пропал интернет", "Телефондо интернет жоголсо", "If the phone loses the internet", "Telefonun interneti kesilirse", "Telefonda internet o'chib qolsa");
        foreach (var (owner, kassaPlus) in new[] { (true, false), (false, false), (false, true) })
        {
            IsOwnerProp.SetValue(null, owner);
            PhoneLinkHost.ScannerOpenCheck = () => kassaPlus;
            var card = new PhoneLinkSettingsView();
            var window = new Window { Content = new ScrollViewer { Content = card }, Width = w, Height = h };
            var mode = owner ? "владелец" : kassaPlus ? "касса + Касса Плюс" : "касса без Касса Плюс (Старт)";
            try
            {
                using var _ = UiShot.Render(window, new UiSize(w, h));
                UiShot.Settle(4);
                var text = AllText(card);
                text.Should().Contain(connect, $"«Подключить телефон» есть во всех случаях ({tag}, {mode})");
                if (!owner && kassaPlus)
                {
                    text.Should().Contain(scannerTitle, $"с «Касса Плюс» карточка как раньше ({tag})");
                    text.Should().Contain(scannerToggle);
                    text.Should().Contain(tillProducts, "и фраза про товары без интернета");
                }
                else
                {
                    text.Should().Contain(productsTitle, $"{mode}: карточка про товары ({tag})");
                    text.Should().Contain(productsToggle);
                    text.Should().NotContain(scannerTitle).And.NotContain(scannerToggle, "телефон-сканер в чек без «Касса Плюс» не предлагается");
                    text.Should().NotContain(buffer, "накопителя сканов нет");
                }
                TextClipChecker.Find(window, "phone-card-" + (owner ? "owner" : kassaPlus ? "plus" : "start"), Code(lang)).Should().BeEmpty($"текст не обрезан ({tag}, {mode})");
                FormFieldsOverlapUiTests.FindViolations(window, "phone-card").Should().BeEmpty($"поля и кнопки не налезают ({tag}, {mode})");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    private static readonly Dictionary<AppLanguage, string> KassaWord = new()
    {
        [AppLanguage.Russian] = "касс", [AppLanguage.Kyrgyz] = "касса", [AppLanguage.English] = "till", [AppLanguage.Turkish] = "kasa", [AppLanguage.Uzbek] = "kassa",
    };

    /// <summary>Окно «Подключить телефон» в программе владельца и в кассе без «Касса Плюс» не говорит про «кассу» и сканы в чек (кроме названия раздела мобильного приложения «Связь с кассой», которое надо найти в телефоне);
    /// в кассе с «Касса Плюс» — прежний текст.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task PairWindow_IsNeutral_ForOwnerAndStart_AndKeepsTillTextWithKassaPlus(AppLanguage lang, int w, int h)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var tag = $"{lang} {w}x{h}";
        var type = typeof(PhoneLinkHost).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.PhoneLinkPairWindow", throwOnError: true)!;
        var menuName = Tr.T("«Связь с кассой»", "«Касса менен байланыш»", "“Till link”", "«Kasa bağlantısı»", "«Kassa bilan aloqa»");
        foreach (var (owner, kassaPlus) in new[] { (true, false), (false, false), (false, true) })
        {
            IsOwnerProp.SetValue(null, owner);
            PhoneLinkHost.ScannerOpenCheck = () => kassaPlus;
            var window = (Window)Activator.CreateInstance(type, nonPublic: true)!;
            try
            {
                using var _ = UiShot.Render(window, new UiSize(w, h));
                UiShot.Settle(4);
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").Where(t => t.Length > 0).ToList();
                var word = KassaWord[lang];
                var withWord = texts.Where(t => t.Contains(word, StringComparison.OrdinalIgnoreCase) && !t.Contains(menuName)).ToList();
                if (kassaPlus)
                    withWord.Should().NotBeEmpty($"с «Касса Плюс» окно прежнее — про кассу ({tag})");
                else
                    withWord.Should().BeEmpty($"владелец/«Старт»: без слова «касса» ({tag}, владелец={owner}): {string.Join(" | ", withWord)}");
                TextClipChecker.Find(window, "phone-pair-" + (owner ? "owner" : kassaPlus ? "plus" : "start"), Code(lang)).Should().BeEmpty($"текст не обрезан ({tag})");
                FormFieldsOverlapUiTests.FindViolations(window, "phone-pair").Should().BeEmpty($"поля не налезают ({tag})");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    private static string Line(byte[] key, string op, string phone, JsonObject body)
    {
        var bodyText = body.ToJsonString();
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = PhoneLinkProtocol.Base64UrlEncode(Guid.NewGuid().ToByteArray());
        return JsonSerializer.Serialize(new { v = 1, op, phone, ts, nonce, body = bodyText, sig = PhoneLinkProtocol.Sign(key, op, phone, ts, nonce, bodyText) });
    }

    private static async Task<JsonElement> SendAsync(int port, string line)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var reply = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        return JsonDocument.Parse(reply!).RootElement.Clone();
    }

    /// <summary>Сквозная проверка настоящего хоста: «Старт» без «Касса Плюс» — товары с телефона принимаются, скан в чек получает отказ (till_inactive); с «Касса Плюс» скан доходит до поиска товара.</summary>
    [AvaloniaFact]
    public async Task Host_StartWithoutKassaPlus_AcceptsProducts_RefusesScans_KassaPlusAllowsBoth()
    {
        IsOwnerProp.SetValue(null, false);
        var owner = new object();
        var wasEnabled = PhoneLinkHost.Pairing.Enabled;
        PhoneLinkHost.Pairing.SetEnabled(true);
        PhoneLinkHost.Attach(owner, _ => Task.FromResult(true), (_, _) => Task.FromResult(PhoneScanHandler.EnqueueResult.Added));
        const string phone = "phone-ui-host-0001";
        try
        {
            if (!PhoneLinkHost.IsListening)
                return; // порта на машине теста нет — сквозную проверку не сделать
            var key = PhoneLinkHost.BeginPairingKey();
            PhoneLinkProtocol.TryBase64UrlDecode(key, out var keyBytes).Should().BeTrue();
            (await SendAsync(PhoneLinkHost.Port, Line(keyBytes, "hello", phone, new JsonObject { ["name"] = "Redmi Старт" }))).GetProperty("ok").GetBoolean().Should().BeTrue();

            PhoneLinkHost.ScannerOpenCheck = () => false; // «Старт», «Касса Плюс» не куплен
            var scan = await SendAsync(PhoneLinkHost.Port, Line(keyBytes, "scan", phone, new JsonObject { ["code"] = "4601234567890", ["seq"] = 1 }));
            scan.GetProperty("ok").GetBoolean().Should().BeFalse();
            scan.GetProperty("code").GetString().Should().Be(PhoneLinkCodes.TillInactive, "сканы в чек без покупки не принимаются");
            var put = await SendAsync(PhoneLinkHost.Port, Line(keyBytes, PhoneProductHandler.OpPut, phone, new JsonObject { ["op_id"] = "op-ui-host-start-0001", ["name"] = "Хлеб Старт", ["price"] = 40, ["barcode"] = "4601234567011" }));
            put.GetProperty("ok").GetBoolean().Should().BeTrue("товары с телефона принимаются на любом тарифе");
            put.GetProperty("code").GetString().Should().Be("queued");
            PendingProductQueue.Instance.FindPhoneJob(phone, "op-ui-host-start-0001").Should().NotBeNull();

            PhoneLinkHost.ScannerOpenCheck = () => true; // «Касса Плюс» куплен
            var scan2 = await SendAsync(PhoneLinkHost.Port, Line(keyBytes, "scan", phone, new JsonObject { ["code"] = "4601234567891", ["seq"] = 2 }));
            scan2.GetProperty("code").GetString().Should().NotBe(PhoneLinkCodes.TillInactive, "с «Касса Плюс» скан доходит до поиска товара");
            var put2 = await SendAsync(PhoneLinkHost.Port, Line(keyBytes, PhoneProductHandler.OpPut, phone, new JsonObject { ["op_id"] = "op-ui-host-plus-00001", ["name"] = "Молоко Плюс", ["price"] = 90, ["barcode"] = "4601234567028" }));
            put2.GetProperty("code").GetString().Should().Be("queued");
        }
        finally
        {
            foreach (var p in PhoneLinkHost.Pairing.Phones().Where(p => p.Id == phone).ToList())
                PhoneLinkHost.Pairing.Revoke(p.Id);
            PhoneLinkHost.Detach(owner);
            PhoneLinkHost.Pairing.SetEnabled(wasEnabled);
        }
    }

    [AvaloniaFact]
    public void Owner_program_accepts_phones_but_not_scans()
    {
        IsOwnerProp.SetValue(null, true);
        PhoneLinkHost.Supported.Should().BeTrue("программа владельца принимает телефоны (товары без интернета)");
        PhoneLinkHost.ScannerSupported.Should().BeFalse("сканы в чек — только касса");
        IsOwnerProp.SetValue(null, false);
        PhoneLinkHost.Supported.Should().Be(!OperatingSystem.IsAndroid());
        PhoneLinkHost.ScannerSupported.Should().Be(!OperatingSystem.IsAndroid());
    }
}
