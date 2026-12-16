using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-13 (решение владельца по сравнению с Paloma365): автоотправка изменённых товаров на весы. Слушает «каталог изменился»
/// (CatalogCacheService.CatalogChanged: лента товаров, полная загрузка, точечное обновление, правка товара на кассе), склеивает правки 90 с,
/// находит товары, у которых цена, название, единица, PLU или код отличаются от записанного на весах (ScaleSentPlu.Sig), и тихо отправляет
/// ТОЛЬКО их тем же кодом, что кнопка «Отправить на весы» (скрытый экземпляр окна «Весы», ScalesPluWindow.AutoSend.cs). Правила — ScaleAutoSend.cs.
///
/// Один компьютер: файл label-scales.json свой на каждом ПК, поэтому галочка «Отправлять изменения на весы автоматически» включает
/// автоотправку только на этом компьютере (кассе или программе владельца). Включать её на двух компьютерах для одних весов не надо.
///
/// 2026-12-04 (этап 4 «касса и программа владельца вместе»): в кассе служба снова работает — но только на «Старте», «Мини» и «Своё», у кого весы куплены или идёт льгота
/// (<see cref="TariffGate.ScalesInKassa"/>), и только для весов, где автоотправку включили в самой кассе. Пока на тот же адрес пишет программа владельца, касса стоит на паузе.
///
/// Не мешаем: пока открыто окно «Весы» или идёт другая отправка — ждём; чтобы отправить на весы, которые сейчас не выбраны, выбор весов
/// на время отправки переключается и возвращается (если открыты окна настроек — ждём).</summary>
public static class ScaleAutoSendService
{
    private static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(20);

    private static ScaleAutoSendCoordinator? _coordinator;
    private static DispatcherTimer? _timer;
    private static bool _running;
    private static bool _baselined;
    private static bool _closedLogged; // 2026-11-30 (задача I): остановка из-за закрытых «Весов» записана в журнал (одна строка на остановку)
    private static bool _kassaWarned; // 2026-12-04: о неработающей автоотправке кассы предупредили (один раз за запуск)

    /// <summary>2026-11-13: решение координатора — Масса-К включается только после UserPreferences.MassaKVerified (проверена вживую), CAS — не в первой версии.</summary>
    private static bool MassaKVerified => UserPreferences.Instance.MassaKVerified;

    /// <summary>Служба работает в этой программе: в программе владельца; в кассе — только там, где есть весы (<see cref="TariffGate.ScalesInKassa"/>).</summary>
    public static bool IsRunning => _coordinator is not null && TariffGate.ScalesSendingHere;

    /// <summary>Идёт автоотправка (или открыто окно «Весы» / настроек весов) — список весов сейчас лучше не заменять.</summary>
    public static bool ScaleWorkInProgress => _running || BlockingWindowOpen();

    /// <summary>В этой программе есть что отправлять самим. Касса без весов и без включённой здесь галочки не читает каталог и не пишет в файлы весов.</summary>
    private static bool ActiveHere => AppMode.IsOwner || TariffGate.ScalesInKassa && LabelScaleStore.All.Any(EnabledInKassa);

    // 2026-12-05 (решение владельца): в автономном режиме действует и галочка, поставленная до 1.18.0 (в файле 1.17.99 поля autoSendInKassa нет) — программы владельца там нет.
    // Галочка «по умолчанию» (её никто не ставил) и там сама ничего не отправляет. Облачный режим — как был: только включённая здесь после 04.12.
    /// <summary>Галочка автоотправки считается включённой в кассе (без учёта паузы из-за программы владельца).</summary>
    public static bool EnabledInKassa(LabelScaleProfile profile) =>
        profile.AutoSend && (profile.AutoSendInKassa || TariffGate.ScalesAutonomousKassa && !profile.AutoSendByDefault);

    /// <summary>Галочка «Отправлять изменения на весы автоматически» действует в этой программе. Касса — только включённая здесь и не на паузе из-за программы владельца.</summary>
    public static bool AutoSendHere(LabelScaleProfile profile) => profile.AutoSend && (AppMode.IsOwner || EnabledInKassa(profile) && !PausedByOwner(profile));

    /// <summary>Касса: галочка включена здесь, но на этот же адрес пишет и программа владельца этого ПК, а человек такое не подтверждал.</summary>
    public static bool PausedByOwner(LabelScaleProfile profile) =>
        !AppMode.IsOwner && !TariffGate.ScalesAutonomousKassa // 2026-12-05: в автономном режиме программа владельца не работает
        && profile is { AutoSend: true, AutoSendInKassa: true, AutoSendDespiteOwner: false } && LabelScaleStore.OwnerAutoSendsTo(profile.Ip);

    /// <summary>Запуск при старте программы (App.axaml.cs). Повторный вызов ничего не делает.
    /// 2026-11-29: отправку цен на весы из кассы убирали; 2026-12-04: в кассе на «Старте», «Мини» и «Своё» она вернулась (решает <see cref="TariffGate.ScalesInKassa"/> на каждом цикле:
    /// тариф и покупка известны только после входа, а служба заводится раньше).</summary>
    public static void Start()
    {
        if (_coordinator is not null)
            return;
        _coordinator = new ScaleAutoSendCoordinator(
            now: () => DateTime.Now,
            profiles: Profiles,
            catalog: CatalogSignatures,
            sentSignatures: SentSignatures,
            sink: new Sink(),
            blocked: Blocked);
        // 2026-11-29: сравнение отпечатков читает каталог и профили весов — делаем его на UI-потоке (лента изменений зовёт CatalogChanged из фонового потока).
        CatalogCacheService.CatalogChanged += () => Dispatcher.UIThread.Post(() =>
        {
            if (ActiveHere)
                _coordinator?.OnCatalogChanged();
        });
        _timer = new DispatcherTimer { Interval = TickEvery };
        _timer.Tick += async (_, _) => await TickSafeAsync().ConfigureAwait(true);
        _timer.Start();
    }

    /// <summary>Только для тестов: остановить службу и забыть координатор (в программе не вызывается).</summary>
    public static void ResetForTests()
    {
        _timer?.Stop();
        _timer = null;
        _coordinator = null;
        _baselined = false;
        _running = false;
        _closedLogged = false;
        _kassaWarned = false;
    }

    /// <summary>Один цикл службы (раз в 20 секунд).</summary>
    private static async Task TickSafeAsync()
    {
        if (_running || _coordinator is null)
            return;
        _running = true;
        try
        {
            WarnKassaIfStopped();
            if (!ActiveHere)
                return;
            if (!_baselined && CatalogCacheService.Products.Count > 0)
            {
                _baselined = true;
                foreach (var profile in LabelScaleStore.All)
                    BaselineSignatures(profile);
            }
            var started = await _coordinator.TickAsync(CancellationToken.None).ConfigureAwait(true);
            if (started > 0)
            {
                // Когда повторим после неудачи — для подписи в окне «Весы».
                foreach (var profile in LabelScaleStore.All.Where(p => p.AutoSendError is not null))
                    profile.AutoSendRetryAt = _coordinator.QueueOf(profile.Id).RetryAt;
                LabelScaleStore.Save();
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автоотправка на весы: сбой цикла: {ex.Message}", "SCALES");
        }
        finally
        {
            _running = false;
        }
    }

    // ------------------------------------------------------------------ профили, каталог, отпечатки

    /// <summary>Автоотправка у этих весов возможна по марке и способу отправки (Rongta напрямую, Штрих-ПРИНТ напрямую, РС-200, TM-30F).</summary>
    public static bool Supported(LabelScaleProfile profile) =>
        ScaleAutoSendPolicy.Supported(profile.Brand, string.Equals(profile.RongtaSource, "lan", StringComparison.OrdinalIgnoreCase), profile.ShtrikhDirect, MassaKVerified);

    /// <summary>Номера PLU закреплены (была хотя бы одна ручная отправка) — иначе автоотправка молчит: у РС-200 номеров нет, там смотрим на «что на весах».
    /// 2026-12-03: при галочке «по умолчанию» (владелец её не включал) нужна настоящая отправка — одни закреплённые окном номера не повод самим писать на весы.</summary>
    public static bool Prepared(LabelScaleProfile profile) => profile.SentPlus.Count > 0 || !profile.AutoSendByDefault && profile.PluNumbers.Count > 0;

    private static IReadOnlyList<ScaleAutoSendProfile> Profiles() =>
        LabelScaleStore.All.Select(p => new ScaleAutoSendProfile
        {
            Id = p.Id,
            Brand = p.Brand,
            AutoSend = AutoSendHere(p) && ScalesGate.CanSendTo(p), // 2026-12-13 (Н-3): весы, заведённые после обновления на «Старте» без модуля, товары сами не получают
            DirectSend = Supported(p),
            Prepared = Prepared(p),
        }).ToList();

    /// <summary>Весовые товары этих весов: категории весов, а если их нет — отмеченные вручную, а если и их нет — все весовые
    /// (как ScalesPluWindow.ApplyProfileSelection).</summary>
    internal static List<CatalogProductTileVm> CandidatesOf(LabelScaleProfile profile)
    {
        var products = CatalogCacheService.Products;
        var anyMustWeigh = products.Any(p => p.MustWeigh);
        var weighed = products.Where(p => anyMustWeigh ? p.MustWeigh : p.IsWeighted);
        if (profile.Categories.Count > 0)
        {
            var set = new HashSet<string>(profile.Categories, StringComparer.CurrentCultureIgnoreCase);
            return weighed.Where(p => set.Contains((p.Category ?? "").Trim())).ToList();
        }
        if (profile.ProductIds.Count > 0)
        {
            var ids = new HashSet<string>(profile.ProductIds, StringComparer.Ordinal);
            return weighed.Where(p => ids.Contains(p.Id)).ToList();
        }
        return weighed.ToList();
    }

    /// <summary>Отпечаток товара для этих весов: название, цена, единица, весовой, PLU и «Код в ШК» (закреплённый или по умолчанию).</summary>
    public static string SignatureOf(CatalogProductTileVm p, LabelScaleProfile profile)
    {
        var code = profile.BarcodeCodes.TryGetValue(p.Id, out var saved) && !string.IsNullOrWhiteSpace(saved) ? saved : ScalesPluWindow.DefaultBarcodeCode(p);
        return ScaleAutoSendSignature.Of(p.Title, (decimal)LocalCartService.ParsePrice(p.PriceLine), p.Unit, p.IsWeighted, p.Plu, code);
    }

    private static IReadOnlyList<(string Id, string Signature)> CatalogSignatures(string profileId)
    {
        var profile = LabelScaleStore.Find(profileId);
        return profile is null
            ? Array.Empty<(string, string)>()
            : CandidatesOf(profile).Select(p => (p.Id, SignatureOf(p, profile))).ToList();
    }

    private static IReadOnlyDictionary<string, string?> SentSignatures(string profileId)
    {
        var profile = LabelScaleStore.Find(profileId);
        return profile is null
            ? new Dictionary<string, string?>()
            : profile.SentPlus.ToDictionary(kv => kv.Key, kv => kv.Value.Sig, StringComparer.Ordinal);
    }

    /// <summary>Товары, отправленные до автоотправки (отпечатка нет), считаются «уже на весах такими, как сейчас»: иначе первая же
    /// автоотправка переслала бы весь список. Вызывается при старте (каталог загружен) и при включении галочки.</summary>
    public static int BaselineSignatures(LabelScaleProfile profile)
    {
        var stamped = 0;
        foreach (var (id, sent) in profile.SentPlus.Where(kv => kv.Value.Sig is null).ToList())
        {
            if (CatalogCacheService.FindProductById(id) is not { } tile)
                continue;
            sent.Sig = SignatureOf(tile, profile);
            stamped++;
        }
        if (stamped > 0)
            LabelScaleStore.Save();
        return stamped;
    }

    // ------------------------------------------------------------------ когда нельзя мешать

    /// <summary>2026-11-29 (жалоба «автоотправка не работает»): окна, пока открыто которое автоотправка ждёт (идёт ручная работа с весами, выбор весов не трогаем): «Весы», настройки весов,
    /// окна марок, поиск весов, «Проверки перед отправкой», инструкция. Раньше ждали любое окно с «Scale» или «Settings» в имени типа — в том числе раздел «Настройки» программы
    /// владельца (PosSettingsWindow) и оболочку владельца: пока владелец правил цены рядом, отправка молча стояла.</summary>
    private static readonly HashSet<string> BlockingWindowTypes = new(StringComparer.Ordinal)
    {
        nameof(ScalesPluWindow), "ScalesPreflightWindow", "LabelScaleEditWindow", "ScaleConnectionDialog", "ScaleGuideWindow", "ScaleNetworkScanWindow",
        "TmScaleSettingsWindow", "RongtaScaleSettingsWindow", "ShtrikhScaleSettingsWindow", "ShtrikhPcSettingsWindow", "CasScaleSettingsWindow", "MassaKScaleSettingsWindow",
    };

    /// <summary>Окно с таким именем типа блокирует автоотправку (чистая проверка — тест).</summary>
    public static bool WindowBlocksSending(string typeName) => BlockingWindowTypes.Contains(typeName);

    /// <summary>Касса: автоотправку здесь включали, а сейчас она не работает (весы больше не подключены для кассы или на те же весы пишет программа владельца) —
    /// одно сообщение за запуск, чтобы цены на весах не отстали молча.
    /// 2026-12-05 (обновление с 1.17.99): то же — для галочки, поставленной в кассе до 1.18.0 (поля autoSendInKassa в файле нет): касса по ней не шлёт, на весах остаются старые
    /// цены. Галочку сами не включаем. Весы, на которые пишет программа владельца этого ПК, не в счёт.</summary>
    private static void WarnKassaIfStopped()
    {
        if (AppMode.IsOwner || TariffGate.ScalesAutonomousKassa || _kassaWarned || CompanyInfoService.LastCompany is null)
            return;
        var enabled = LabelScaleStore.All.Where(p => p.AutoSend && p.AutoSendInKassa).ToList();
        var before118 = LabelScaleStore.All.FirstOrDefault(p => p is { AutoSend: true, AutoSendByDefault: false, AutoSendInKassa: false }
                                                                && !string.IsNullOrWhiteSpace(p.Ip) && !LabelScaleStore.OwnerAutoSendsTo(p.Ip));
        if (enabled.Count == 0 && before118 is null)
            return;
        string text;
        if (enabled.Count > 0 && !TariffGate.ScalesInKassa)
            text = Tr.T("Автоотправка на весы из кассы остановлена: на вашем тарифе или без дополнения «Весы» касса на весы не отправляет. Цены на весы сами не уходят.",
                "Кассадан таразага автожөнөтүү токтоду: сиздин тарифте же «Тараза» кошумчасы жок касса таразага жөнөтпөйт. Баалар таразага өзү кетпейт.",
                "Auto-send to scales from the till has stopped: on your plan, or without the “Scales” add-on, the till does not send to scales. Prices are not sent by themselves.",
                "Kasadan tartıya otomatik gönderim durdu: tarifenizde veya «Tartılar» eki olmadan kasa tartıya göndermez. Fiyatlar kendiliğinden gitmez.",
                "Kassadan taroziga avtoyuborish to‘xtadi: tarifingizda yoki «Tarozilar» qo‘shimchasisiz kassa taroziga yubormaydi. Narxlar o‘zi ketmaydi.");
        else if (enabled.FirstOrDefault(PausedByOwner) is { } paused)
            text = Tr.T($"Автоотправка из кассы на весы «{paused.Name}» на паузе: она включена и в программе владельца. Выключите её там или подтвердите в окне «Весы» кассы.",
                $"«{paused.Name}» таразасына кассадан автожөнөтүү тыныгууда: ал ээсинин программасында да күйүк. Ал жерден өчүрүңүз же кассанын «Тараза» терезесинде ырастаңыз.",
                $"Auto-send from the till to “{paused.Name}” is paused: it is also on in the owner program. Turn it off there or confirm it in the till's “Scales” window.",
                $"Kasadan «{paused.Name}» tartısına otomatik gönderim duraklatıldı: sahip programında da açık. Orada kapatın veya kasanın «Tartılar» penceresinde onaylayın.",
                $"Kassadan «{paused.Name}» tarozisiga avtoyuborish to‘xtatib turilibdi: u egasi dasturida ham yoqilgan. U yerda o‘chiring yoki kassaning «Tarozilar» oynasida tasdiqlang.");
        else if (before118 is null)
            return;
        else if (TariffGate.ScalesIncludedInPlan && !TariffGate.ScalesInKassa) // 2026-12-16: на «Стандарте» весы снова и в кассе — тогда подсказка «включите галочку в окне „Весы“» (ниже)
            text =Tr.T($"После обновления касса не отправляет цены на весы «{before118.Name}» сама. Настройте весы и автоотправку в программе владельца: Настройки → Весы.",
                $"Жаңыртуудан кийин касса «{before118.Name}» таразасына бааларды өзү жөнөтпөйт. Таразаны жана автожөнөтүүнү ээсинин программасында жөндөңүз: Жөндөөлөр → Тараза.",
                $"After the update the till no longer sends prices to “{before118.Name}” by itself. Set up the scale and auto-send in the owner program: Settings → Scales.",
                $"Güncellemeden sonra kasa «{before118.Name}» tartısına fiyatları kendiliğinden göndermiyor. Tartıyı ve otomatik gönderimi sahip programında ayarlayın: Ayarlar → Tartılar.",
                $"Yangilanishdan so‘ng kassa «{before118.Name}» tarozisiga narxlarni o‘zi yubormaydi. Tarozi va avtoyuborishni egasi dasturida sozlang: Sozlamalar → Tarozilar.");
        else if (TariffGate.ScalesInKassa)
            text = Tr.T($"После обновления автоотправка на весы «{before118.Name}» из кассы выключена. Включите галочку «Отправлять изменения на весы автоматически» в окне «Весы» (Настройки → Весы).",
                $"Жаңыртуудан кийин кассадан «{before118.Name}» таразасына автожөнөтүү өчүк. «Тараза» терезесинде (Жөндөөлөр → Тараза) «Өзгөрүүлөрдү таразага автоматтык жөнөтүү» белгисин коюңуз.",
                $"After the update, auto-send from the till to “{before118.Name}” is off. Tick “Send changes to the scale automatically” in the “Scales” window (Settings → Scales).",
                $"Güncellemeden sonra kasadan «{before118.Name}» tartısına otomatik gönderim kapalı. «Tartılar» penceresinde (Ayarlar → Tartılar) «Değişiklikleri tartıya otomatik gönder» kutusunu işaretleyin.",
                $"Yangilanishdan so‘ng kassadan «{before118.Name}» tarozisiga avtoyuborish o‘chiq. «Tarozilar» oynasida (Sozlamalar → Tarozilar) «O‘zgarishlarni taroziga avtomatik yuborish» belgisini qo‘ying.");
        else
            text = Tr.T("Автоотправка на весы из кассы остановлена: на вашем тарифе или без дополнения «Весы» касса на весы не отправляет. Цены на весы сами не уходят.",
                "Кассадан таразага автожөнөтүү токтоду: сиздин тарифте же «Тараза» кошумчасы жок касса таразага жөнөтпөйт. Баалар таразага өзү кетпейт.",
                "Auto-send to scales from the till has stopped: on your plan, or without the “Scales” add-on, the till does not send to scales. Prices are not sent by themselves.",
                "Kasadan tartıya otomatik gönderim durdu: tarifenizde veya «Tartılar» eki olmadan kasa tartıya göndermez. Fiyatlar kendiliğinden gitmez.",
                "Kassadan taroziga avtoyuborish to‘xtadi: tarifingizda yoki «Tarozilar» qo‘shimchasisiz kassa taroziga yubormaydi. Narxlar o‘zi ketmaydi.");
        if (!NurMarketKassa.ViewModels.Main.MainStatusViewModel.TryShowInfoToast(text, warning: true))
            return; // главное окно ещё не готово — скажем на следующем цикле
        _kassaWarned = true;
        PosLogger.Log(text, "SCALES");
    }

    private static bool BlockingWindowOpen() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
        && desktop.Windows.Any(w => w.IsVisible && WindowBlocksSending(w.GetType().Name));

    /// <summary>Открыто окно «Весы» (идёт ручная работа) или окна настроек весов — выбор весов не трогаем, ждём.</summary>
    private static bool Blocked()
    {
        // 2026-11-30 (задача I): «Весы» — отдельное дополнение на «Старте», «Мини» и «Своё». Не подключено и льготы нет — автоотправка тихо стоит: очередь, галочка в label-scales.json, файлы весов
        // и закреплённые PLU не трогаются; одна строка в журнал на остановку. Подключили (или вышел срок проверки списка) — продолжится сама, накопленные отличия уйдут на весы.
        if (!ScalesGate.IsOpen)
        {
            if (!_closedLogged)
            {
                _closedLogged = true;
                PosLogger.Log($"Автоотправка на весы: тариф «{TariffGate.CurrentPlanDisplayName}», дополнение «Весы» не подключено — отправка остановлена (настройки и очередь сохранены).", "SCALES");
            }
            return true;
        }
        _closedLogged = false;
        if (CatalogCacheService.Products.Count == 0)
            return true; // каталог ещё не загружен — сравнивать не с чем
        return BlockingWindowOpen();
    }

    // ------------------------------------------------------------------ отправка

    private sealed class Sink : IScaleAutoSendSink
    {
        public async Task<ScaleAutoSendResult> SendAsync(string profileId, IReadOnlyList<string> productIds, CancellationToken ct)
        {
            var profile = LabelScaleStore.Find(profileId);
            if (profile is null)
                return new ScaleAutoSendResult(true, 0, null, false);
            PosLogger.Log($"Автоотправка на весы «{profile.Name}»: изменено товаров {productIds.Count}, отправляю.", "SCALES");
            var result = await ScalesPluWindow.RunAutoSendAsync(profile, productIds).ConfigureAwait(true);
            // Профиль мог быть заменён копией (Restore) — берём актуальный.
            profile = LabelScaleStore.Find(profileId) ?? profile;
            profile.AutoSendAt = DateTime.Now;
            profile.AutoSendCount = result.Sent;
            profile.AutoSendError = result.Ok ? null : (result.Error ?? "—");
            profile.AutoSendRetryAt = null; // время повтора проставит TickSafeAsync по очереди
            LabelScaleStore.Save();
            PosLogger.Log(result.Ok
                ? $"Автоотправка на весы «{profile.Name}»: отправлено {result.Sent}."
                : $"Автоотправка на весы «{profile.Name}»: не удалась ({result.Error}), отправлено {result.Sent}" + (result.Retry ? ", повтор позже." : "."), "SCALES");
            return result;
        }
    }
}
