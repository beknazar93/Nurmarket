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
    public static void Install() => TariffGate.ScalesInUseProbe = LabelScaleStore.InUse;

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
        if (!TariffGate.CanUseScales)
            return LockedTitle() + ". " + Tr.T("Подключите, чтобы отправлять товары на весы.", "Товарларды таразага жөнөтүү үчүн туташтырыңыз.", "Connect it to send products to the scales.", "Ürünleri teraziye göndermek için bağlayın.", "Mahsulotlarni taroziga yuborish uchun ulang.");
        return UserPreferences.Instance.ScalesUnlocked ? null : TariffGate.ScalesGraceUntilDate is { } until ? GraceNotice(until) : null;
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
            if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                && desktop.Windows.OfType<OwnerShellWindow>().FirstOrDefault() is { } shell)
                shell.OpenMarketplaceItem("scales");
            else
                MarketplaceWindow.Open(null).ShowItem("scales");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Весы: Маркетплейс не открылся: {ex.Message}", "WARNING");
        }
    }
}
