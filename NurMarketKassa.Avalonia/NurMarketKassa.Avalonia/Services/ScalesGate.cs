using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>Что выбрал человек в окне «Весы — отдельное дополнение…».</summary>
public enum ScalesGateResult
{
    /// <summary>Весы доступны (тариф, покупка, ключ или льгота) — можно открывать окно «Весы» и отправлять.</summary>
    Open,
    /// <summary>Закрыто, человек закрыл окно.</summary>
    Closed,
    /// <summary>Закрыто, человек нажал «Подключить» — открыт Маркетплейс на плитке «Весы» (окна настроек над ним закрывает вызывающий код).</summary>
    Connect,
}

/// <summary>2026-11-30 (задача I, решение владельца): «Весы» (отправка цен и PLU на весы, только в программе владельца) входят в «Стандарт»; на «Старте», «Мини» и «Своё» — отдельное дополнение.
/// ОДНА проверка для всех входов: окно «Весы» (ScaleUi.ShowScalesWindow / OpenScalesWindow из окон марок), кнопки «Отправить товары» в списке весов. Правило — <see cref="TariffGate.CanUseScales"/>
/// (по КОДУ тарифа; список дополнений не получен — не закрываем; льгота 30 дней тем, кто уже пользовался). Закрыто — окно с названием тарифа, кнопками «Подключить» (Маркетплейс → плитка «Весы»),
/// «Ввести ключ» и ценой ТОЛЬКО с сервера (решение 21.11: цены берём серверные; нет цены — суммы нет). Взвешивание на кассе и «Штрих-код: вес / сумма» эту проверку не проходят — они бесплатны.</summary>
public static class ScalesGate
{
    /// <summary>Окно блокировки. Тесты подменяют (без реального окна); в программе — <see cref="ScalesLockedWindow"/>.</summary>
    public static Func<Window?, ScalesGateResult> LockedPrompt = ShowLockedWindow;

    /// <summary>«Подключить»: открыть Маркетплейс на плитке «Весы». Тесты подменяют (без реальных окон).</summary>
    public static Action OpenMarketplace = ConnectInMarketplace;

    /// <summary>Сообщить тарифу, как узнать «весы уже настроены» (льгота), — один раз при старте программы.</summary>
    public static void Install()
    {
        TariffGate.ScalesInUseProbe = LabelScaleStore.InUse;
        // 2026-12-13 (аудит 13.12, Н-3): в снимок «до схемы Старт» записывается число уже настроенных весов (один раз) — эти весы без модуля не отнимаем, заведённые позже — закрываем.
        StartSchemeGrandfather.ScalesCountProbe = LabelScaleStore.CountForSnapshot; // 2026-12-13 (п. 1): максимум из списка этой программы и файлов весов кассы и владельца
        StartSchemeGrandfather.RecordScalesCount();
        // 2026-12-11: обучение не говорит о весах, если на «Старте» они не куплены и не настроены (то же правило, что у вкладки «Весы» в Настройках).
        CoachTour.ScalesAvailable = () => !PosSettingsWindow.HideUnboughtScalesTab();
    }

    /// <summary>Весы доступны сейчас (с проверкой срока временного ключа).</summary>
    public static bool IsOpen
    {
        get
        {
            try
            {
                LicenseKeys.ExpireIfDue();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Весы: проверка срока временного доступа не удалась: {ex.Message}", "WARNING");
            }
            return TariffGate.CanUseScales;
        }
    }

    /// <summary>Проверка входа в «Весы». Open — доступно; иначе показано окно блокировки, результат — выбор человека.</summary>
    public static ScalesGateResult Check(Window? owner)
    {
        if (IsOpen)
            return ScalesGateResult.Open;
        PosLogger.Log($"Весы: тариф «{TariffGate.CurrentPlanDisplayName}», дополнение не подключено — вход в «Весы» закрыт, показано окно подключения.", "SCALES");
        var result = LockedPrompt(owner);
        return result == ScalesGateResult.Open && !IsOpen ? ScalesGateResult.Closed : result;
    }

    /// <summary>true — можно открывать окно «Весы» / отправлять.</summary>
    public static bool EnsureAvailable(Window? owner) => Check(owner) == ScalesGateResult.Open;

    // ------------------------------------------------------------------ цена и тарифы — только с сервера

    /// <summary>Цена пакета «scales» из каталога сервера (public/tariffs): подключение и абонплата в месяц. null — каталога нет или цены в нём нет (сумму не показываем и не выдумываем).</summary>
    public static (decimal Once, decimal Monthly)? ServerPrice()
    {
        var pack = TariffApi.CachedCatalog?.Packs.FirstOrDefault(p => string.Equals(p.Code, "scales", StringComparison.OrdinalIgnoreCase));
        if (pack is null || (pack.ActivationFee <= 0 && pack.MonthlyFee <= 0))
            return null;
        return (pack.ActivationFee, pack.MonthlyFee);
    }

    /// <summary>Цена для плитки Маркетплейса: с сервера; нет серверной цены — «Платно» без суммы.</summary>
    public static MarketplacePrice PriceForTile() => ServerPrice() switch
    {
        { Once: > 0 } p => new MarketplacePrice(p.Once, MarketplacePricePeriod.OneTime, p.Monthly > 0 ? p.Monthly : null),
        { } p => new MarketplacePrice(p.Monthly, MarketplacePricePeriod.PerMonth),
        _ => new MarketplacePrice(null),
    };

    /// <summary>Фраза про цену («Подключение 1500 сом + 400 сом/мес.») или пусто, если серверной цены нет.</summary>
    public static string PriceSentence()
    {
        if (ServerPrice() is not { } p)
            return "";
        var once = $"{p.Once:0.##}";
        var month = $"{p.Monthly:0.##}";
        if (p.Once > 0 && p.Monthly > 0)
            return Tr.T($"Подключение {once} сом + {month} сом/мес.", $"Туташтыруу {once} сом + айына {month} сом.", $"Connection {once} som + {month} som/mo.", $"Bağlantı {once} som + aylık {month} som.", $"Ulash {once} so'm + oyiga {month} so'm.");
        if (p.Once > 0)
            return Tr.T($"Подключение {once} сом.", $"Туташтыруу {once} сом.", $"Connection {once} som.", $"Bağlantı {once} som.", $"Ulash {once} so'm.");
        return Tr.T($"{month} сом/мес.", $"Айына {month} сом.", $"{month} som/mo.", $"Aylık {month} som.", $"Oyiga {month} so'm.");
    }

    /// <summary>Подгружает каталог тарифов в фоне (public/tariffs, без входа, кэш 10 минут), чтобы цена с сервера появилась в окне и на плитке; <paramref name="done"/> — на потоке интерфейса.</summary>
    public static void WarmCatalog(Action? done = null)
    {
        try
        {
            if (TariffApi.CachedCatalog is not null)
                return;
            _ = App.GetRequiredService<TariffApi>().GetCatalogAsync().ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && done is not null)
                    Dispatcher.UIThread.Post(done);
            }, TaskScheduler.Default);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Весы: каталог тарифов не подгружен: {ex.Message}", "DEBUG");
        }
    }

    // ------------------------------------------------------------------ тексты

    /// <summary>Название тарифа для окон — на языке программы («Старт», «Мини», «Своё», «Стандарт»); по каталогу сервера, если он уже есть.</summary>
    public static string PlanLabel()
    {
        var code = TariffGate.CurrentPlanCode;
        return code switch
        {
            TariffGate.PlanCodeStart => Tr.T("Старт", "Старт", "Start", "Start", "Start"),
            TariffGate.PlanCodeMini => Tr.T("Мини", "Мини", "Mini", "Mini", "Mini"),
            TariffGate.PlanCodeCustom => Tr.T("Своё", "Өзүмдүкү", "Custom", "Özel", "O'zimniki"),
            TariffGate.PlanCodeStandard => Tr.T("Стандарт", "Стандарт", "Standard", "Standart", "Standart"),
            _ => TariffGate.CurrentPlanDisplayName,
        };
    }

    public static string LockedTitle()
    {
        var plan = PlanLabel();
        return Tr.T($"Весы — отдельное дополнение для тарифа «{plan}»", $"Тараза — «{plan}» тарифи үчүн өзүнчө кошумча",
            $"Scales — a separate add-on for the “{plan}” plan", $"Tartı — «{plan}» tarifesi için ayrı bir ek", $"Tarozi — «{plan}» tarifi uchun alohida qo'shimcha");
    }

    public static string LockedBody() => Tr.T(
        "Отправка цен и PLU на весы с этикетками входит в тариф «Стандарт». На вашем тарифе её нужно подключить отдельно. Взвешивание на кассе и вкладка «Штрих-код: вес / сумма» работают бесплатно.",
        "Этикеткалуу таразаларга баа жана PLU жөнөтүү «Стандарт» тарифине кирет. Сиздин тарифте аны өзүнчө туташтыруу керек. Кассада тартуу жана «Штрих-код: салмак / сумма» өтмөгү акысыз иштейт.",
        "Sending prices and PLU to label scales is included in the “Standard” plan. On your plan it has to be connected separately. Weighing at the till and the “Barcode: weight / amount” tab work for free.",
        "Etiketli tartılara fiyat ve PLU gönderimi «Standart» tarifesine dahildir. Tarifenizde ayrıca bağlanması gerekir. Kasada tartım ve «Barkod: ağırlık / tutar» sekmesi ücretsiz çalışır.",
        "Yorliqli tarozilarga narx va PLU yuborish «Standart» tarifiga kiradi. Tarifingizda uni alohida ulash kerak. Kassada tortish va «Shtrix-kod: vazn / summa» bo'limi bepul ishlaydi.");

    /// <summary>Плашка льготы: «Весы станут платными — подключите дополнение до дд.мм».</summary>
    public static string GraceNotice(DateTime until)
    {
        var d = until.ToString("dd.MM.yyyy");
        return Tr.T($"Весы станут платными — подключите дополнение до {d}. До этой даты отправка работает.",
            $"Тараза акылуу болот — кошумчаны {d} чейин туташтырыңыз. Ошол күнгө чейин жөнөтүү иштейт.",
            $"Scales will become a paid add-on — connect it by {d}. Sending works until then.",
            $"Tartı ücretli olacak — eki {d} tarihine kadar bağlayın. O tarihe kadar gönderim çalışır.",
            $"Tarozi pullik bo'ladi — qo'shimchani {d} gacha ulang. Shu sanagacha yuborish ishlaydi.");
    }

    /// <summary>Что показать плашкой на странице весов: льгота идёт — «станут платными…»; закрыто — «отдельное дополнение…»; иначе null.</summary>
    public static string? NoticeText()
    {
        if (TariffGate.ScalesIncludedInPlan || TariffGate.ScalesAutonomousKassa) // 2026-12-05: автономной кассе дополнение не предлагаем
            return null;
        if (TariffGate.ScalesOneFreePlan) // 2026-12-12: на «Старте» одни весы бесплатны; плашка про «несколько весов», пока модуль не подключён
        {
            if (TariffGate.ScalesMultiOpen)
                return null;
            var notice = OneFreeNotice(LabelScaleStore.All.Count > TariffGate.ScalesFreeCountOnStart);
            return LabelScaleStore.All.Count > TariffGate.ScalesSendLimit ? notice + " " + OverLimitText() : notice; // 2026-12-13 (Н-3): весы, заведённые после обновления, товары не получают
        }
        if (!TariffGate.CanUseScales)
            return LockedTitle() + ". " + Tr.T("Подключите, чтобы отправлять товары на весы.", "Товарларды таразага жөнөтүү үчүн туташтырыңыз.", "Connect it to send products to the scales.", "Ürünleri teraziye göndermek için bağlayın.", "Mahsulotlarni taroziga yuborish uchun ulang.");
        return UserPreferences.Instance.ScalesUnlocked ? null : TariffGate.ScalesGraceUntilDate is { } until ? GraceNotice(until) : null;
    }

    /// <summary>2026-12-12 (решение владельца): плашка на «Старте» — одни весы бесплатно, несколько — в модуле «Этикетки и весы». <paramref name="hasSeveral"/> — несколько весов уже настроены раньше: они продолжают работать.</summary>
    public static string OneFreeNotice(bool hasSeveral)
    {
        var text = Tr.T("На «Старте» одни весы работают без подключения. Несколько весов — в модуле «Этикетки и весы».",
            "«Старт» тарифинде бир тараза туташтырбай эле иштейт. Бир нече тараза — «Этикеткалар жана тараза» модулунда.",
            "On “Start” one scale works without connecting. Several scales are in the “Labels and scales” module.",
            "«Start» tarifesinde tek tartı bağlamadan çalışır. Birden çok tartı «Etiketler ve tartı» modülündedir.",
            "«Start» tarifida bitta tarozi ulanmasdan ishlaydi. Bir nechta tarozi — «Yorliqlar va tarozi» modulida.");
        if (!hasSeveral)
            return text;
        return text + " " + Tr.T("Уже настроенные у вас весы продолжают работать.", "Мурда жөндөлгөн таразаларыңыз иштей берет.",
            "The scales you already set up keep working.", "Önceden kurduğunuz tartılar çalışmaya devam eder.", "Oldin sozlangan tarozilaringiz ishlashda davom etadi.");
    }

    /// <summary>2026-12-12: можно ли добавить ещё одни весы. Первые — всегда; на «Старте» второе и следующие — окно платной функции «Несколько весов» (цена только с сервера через <see cref="PaidToolGate"/>).</summary>
    public static bool EnsureCanAddScale(Window? owner)
    {
        if (TariffGate.CanAddScale(LabelScaleStore.All.Count))
            return true;
        // 2026-12-13 (аудит 13.12, С-4): тариф/список дополнений ещё не загружен (нет связи при первом запуске) — окно «подключите» не показываем (замок «открыт»), но и вторые весы не добавляем: просим дождаться связи.
        if (PaidTools.IsOpen(PaidTool.MultiScales))
        {
            PosMessageBox.Show(owner, Tr.T("Тариф ещё не загружен — проверьте интернет. Вторые весы можно добавить после загрузки тарифа.",
                "Тариф али жүктөлө элек — интернетти текшериңиз. Экинчи таразаны тариф жүктөлгөндөн кийин кошсо болот.",
                "The plan has not loaded yet — check the internet. A second scale can be added once the plan has loaded.",
                "Tarife henüz yüklenmedi — interneti kontrol edin. İkinci tartı, tarife yüklendikten sonra eklenebilir.",
                "Tarif hali yuklanmadi — internetni tekshiring. Ikkinchi tarozini tarif yuklangandan keyin qo'shish mumkin."),
                Tr.T("Весы", "Тараза", "Scales", "Tartı", "Tarozi"));
            return false;
        }
        return PaidToolGate.Ensure(PaidTool.MultiScales, owner);
    }

    /// <summary>2026-12-13 (аудит 13.12, Н-3): можно ли отправлять товары на эти весы. На «Старте» без модуля «Этикетки и весы» — только на первые N весов списка (N — число весов в снимке «до схемы», минимум одни);
    /// заведённые позже (во время пробы) не получают товары, пока модуль не подключён. Настройки весов не стираются.</summary>
    public static bool CanSendTo(LabelScaleProfile? profile)
    {
        if (profile is null || TariffGate.ScalesSendLimit == int.MaxValue)
            return true;
        var all = LabelScaleStore.All;
        for (var i = 0; i < all.Count; i++)
            if (ReferenceEquals(all[i], profile) || string.Equals(all[i].Id, profile.Id, StringComparison.Ordinal))
                return TariffGate.CanSendToScale(i);
        return true;
    }

    /// <summary>Плашка/окно: эти весы заведены после обновления на «Старте» — отправка на них в модуле «Этикетки и весы».</summary>
    public static string OverLimitText() => Tr.T(
        "На «Старте» без модуля «Этикетки и весы» товары отправляются только на весы, настроенные до обновления. Эти весы заведены позже — подключите модуль, и отправка заработает; настройки сохранены.",
        "«Старт» тарифинде «Этикеткалар жана тараза» модулусуз товарлар жаңыртуудан мурун жөнделген таразаларга гана жөнөтүлөт. Бул тараза кийин кошулган — модулду туташтырыңыз, жөнөтүү иштейт; жөндөөлөр сакталган.",
        "On “Start” without the “Labels and scales” module, products are sent only to scales set up before the update. These scales were added later — connect the module and sending will work; the settings are kept.",
        "«Start» tarifesinde «Etiketler ve tartı» modülü olmadan ürünler yalnızca güncellemeden önce kurulan tartılara gönderilir. Bu tartı sonradan eklendi — modülü bağlayın, gönderim çalışır; ayarlar korunur.",
        "«Start» tarifida «Yorliqlar va tarozi» modulisiz mahsulotlar faqat yangilanishdan oldin sozlangan tarozilarga yuboriladi. Bu tarozi keyin qo'shilgan — modulni ulang, yuborish ishlaydi; sozlamalar saqlangan.");

    /// <summary>Ручная отправка: можно ли слать на выбранные сейчас весы; нет — одно сообщение, отправка не начинается.</summary>
    public static bool EnsureCanSendToActive(Window? owner)
    {
        if (CanSendTo(LabelScaleStore.Active))
            return true;
        PosMessageBox.Show(owner, OverLimitText(), Tr.T("Весы", "Тараза", "Scales", "Tartı", "Tarozi"));
        return false;
    }

    // ------------------------------------------------------------------ действия

    private static ScalesGateResult ShowLockedWindow(Window? owner)
    {
        var window = new ScalesLockedWindow();
        PosDialogHost.Show(window, owner);
        if (window.Result == ScalesGateResult.Connect)
            OpenMarketplace();
        return window.Result;
    }

    /// <summary>«Подключить»: Маркетплейс → Доп. функции на плитке «Весы» (в программе владельца — разделом; весы только там).</summary>
    public static void ConnectInMarketplace()
    {
        try
        {
            // 2026-12-12: на «Старте» докупается модуль «Этикетки и весы» (плитка модуля), если сервер его прислал; иначе — прежняя плитка «Весы».
            // 2026-12-16 (решение владельца: весы в кассе — модулем «Этикетки и весы»): и на «Мини»/«Своё» ведём на плитку модуля, если сервер его прислал; иначе — прежняя плитка «Весы».
            var tile = PaidTools.HasMarketplaceTile(PaidTool.MultiScales) ? PaidTools.TileOf(PaidTool.MultiScales) : "scales";
            if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                && desktop.Windows.OfType<OwnerShellWindow>().FirstOrDefault() is { } shell)
                shell.OpenMarketplaceItem(tile);
            else
                MarketplaceWindow.Open(null).ShowItem(tile);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Весы: Маркетплейс не открылся: {ex.Message}", "WARNING");
        }
    }
}
