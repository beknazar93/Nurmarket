using System.Text.Json;
using System.Text.Json.Serialization;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>Одни весы с печатью этикеток (2026-09-28, просьба владельца: «каждые весы настраиваются
/// отдельно, со своим IP; разные категории на разные весы; товары на клавиши»).</summary>
public sealed class LabelScaleProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>shtrikh / rongta / tm / ai — как UserPreferences.ScaleBrand.</summary>
    public string Brand { get; set; } = "shtrikh";

    public string Ip { get; set; } = "";
    public int Port { get; set; }

    /// <summary>Пароль администратора (Штрих-ПРИНТ).</summary>
    public string? Password { get; set; }

    /// <summary>2026-11-06: весы РС-200 — логин Windows весов для сетевой папки (папка обмена лежит в <see cref="Ip"/>).</summary>
    public string? PcLogin { get; set; }

    /// <summary>2026-11-06: весы РС-200 — пароль Windows весов, только зашифрованный (WindowsDpapiHelper); файл label-scales.json изолируется по компании.</summary>
    public string? PcPasswordProtected { get; set; }

    /// <summary>Штрих-ПРИНТ: true — напрямую по сети, false — через сервер NurCRM.</summary>
    public bool ShtrikhDirect { get; set; }

    /// <summary>Rongta: «site» (через сайт и RLS1000) или «server» (свой сервер кассы).</summary>
    public string RongtaSource { get; set; } = "site";
    public int RongtaServerPort { get; set; } = 5001;

    /// <summary>Категории товаров этих весов. Пусто — все весовые товары (или отмеченные вручную).</summary>
    public List<string> Categories { get; set; } = new();

    /// <summary>Товары, отмеченные вручную при последней отправке (когда категории не заданы).</summary>
    public List<string> ProductIds { get; set; } = new();

    /// <summary>Клавиша быстрого доступа на весах для товара: id товара → номер клавиши (1–120).
    /// Пишется на весы командой B1h только при прямой отправке на Штрих-ПРИНТ.</summary>
    public Dictionary<string, int> Hotkeys { get; set; } = new();

    /// <summary>2026-09-29 (клиент «Алтымыш ата»: «при каждой отправке ПЛУ меняются»): закреплённый
    /// номер ячейки ПЛУ на этих весах: id товара → номер. Выдаётся товару один раз и больше не
    /// зависит от порядка, поиска и выбора строк (правила — ScalePluPlanner).</summary>
    public Dictionary<string, int> PluNumbers { get; set; } = new();

    /// <summary>2026-09-29: «Код в ШК», который владелец вписал сам (только если он отличается от
    /// кода по умолчанию — PLU/код из карточки). Раньше правка терялась при следующем открытии окна.</summary>
    public Dictionary<string, string> BarcodeCodes { get; set; } = new();

    /// <summary>2026-09-29: что реально записано на весы при последних отправках: id товара →
    /// номер, код и название. По нему при смене номера находятся старая ячейка и клавиши весов.</summary>
    public Dictionary<string, ScaleSentPlu> SentPlus { get; set; } = new();

    /// <summary>2026-11-21 (Rongta, «Стереть старые ячейки»): ячейки, из которых товар переехал на другой номер, но стёрты они ещё не были: номер → название товара.
    /// Заполняется после отправки («Сменился PLU у товаров»), чистится после стирания или когда в ячейку записан другой товар.</summary>
    public Dictionary<int, string> StaleSlots { get; set; } = new();

    /// <summary>2026-09-29: номер ПЛУ брать из карточки товара (галочка «Постоянный PLU» снята).</summary>
    public bool PluFromCatalog { get; set; }

    /// <summary>2026-09-29: откуда закреплены номера при первом запуске после обновления («журнал
    /// 28.09 18:12» / «порядок списка»). null — ещё не закреплялись (тогда окно «Весы» один раз
    /// закрепит их и покажет владельцу, какой PLU у какого товара).</summary>
    public string? PluPinnedFrom { get; set; }

    /// <summary>2026-11-13 (решение владельца по сравнению с Paloma365): «Отправлять изменения на весы автоматически» — тихо, в фоне, с задержкой
    /// 1–2 мин, только изменённые товары (ScaleAutoSendService). Профиль, как и весь файл, свой на каждом компьютере, поэтому галочка
    /// включает автоотправку только на ЭТОМ компьютере (кассе или программе владельца). По умолчанию выключена у всех весов; владелец включает её в окне «Весы» (только марки с прямой отправкой).</summary>
    public bool AutoSend { get; set; }

    /// <summary>2026-12-03 (задача владельца: автоотправка по умолчанию у НОВЫХ установок и новых весов): галочка стоит по умолчанию, владелец её сам не трогал. Такая галочка
    /// ждёт настоящей отправки кнопкой (закреплённых номеров мало) и не считается признаком «весами уже пользовались». У прежних файлов поля нет — всё как было.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoSendByDefault { get; set; }

    /// <summary>2026-12-04 (этап 4): автоотправка ИЗ КАССЫ («Старт», «Мини», «Своё») действует только после отдельного включения здесь. Прежняя галочка в файле кассы
    /// (с 29.11 касса на весы не писала) и галочка «по умолчанию» у новых весов сами ничего не отправляют. В программе владельца поле не используется.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoSendInKassa { get; set; }

    /// <summary>2026-12-04 (этап 4): человек включил автоотправку в кассе, зная, что она включена и в программе владельца на эти же весы. Без этого касса ставит свою на паузу.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoSendDespiteOwner { get; set; }

    /// <summary>2026-11-13: когда была последняя автоотправка (местное время), сколько товаров ушло и чем закончилась (текст ошибки; пусто — успешно).</summary>
    public DateTime? AutoSendAt { get; set; }
    public int AutoSendCount { get; set; }
    public string? AutoSendError { get; set; }

    /// <summary>2026-11-13: когда автоотправка попробует снова после неудачи (для подписи в окне «Весы»).</summary>
    public DateTime? AutoSendRetryAt { get; set; }

    public LabelScaleProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        Brand = Brand,
        Ip = Ip,
        Port = Port,
        Password = Password,
        PcLogin = PcLogin,
        PcPasswordProtected = PcPasswordProtected,
        ShtrikhDirect = ShtrikhDirect,
        RongtaSource = RongtaSource,
        RongtaServerPort = RongtaServerPort,
        Categories = new List<string>(Categories),
        ProductIds = new List<string>(ProductIds),
        Hotkeys = new Dictionary<string, int>(Hotkeys),
        // 2026-09-29: без этих полей «Отмена» в окне настроек весов (Restore) стирала бы номера PLU.
        PluNumbers = new Dictionary<string, int>(PluNumbers),
        BarcodeCodes = new Dictionary<string, string>(BarcodeCodes),
        SentPlus = SentPlus.ToDictionary(kv => kv.Key, kv => new ScaleSentPlu { Plu = kv.Value.Plu, Code = kv.Value.Code, Name = kv.Value.Name, Sig = kv.Value.Sig }),
        StaleSlots = new Dictionary<int, string>(StaleSlots), // 2026-11-21: без этого «Отмена» в окне настроек весов теряла бы список старых ячеек
        PluFromCatalog = PluFromCatalog,
        PluPinnedFrom = PluPinnedFrom,
        AutoSend = AutoSend,
        AutoSendByDefault = AutoSendByDefault,
        AutoSendInKassa = AutoSendInKassa,
        AutoSendDespiteOwner = AutoSendDespiteOwner,
        AutoSendAt = AutoSendAt,
        AutoSendCount = AutoSendCount,
        AutoSendError = AutoSendError,
        AutoSendRetryAt = AutoSendRetryAt,
    };
}

/// <summary>2026-09-28: список весов с печатью этикеток — файл label-scales.json рядом с
/// user-settings.json (как CustomThemeStore). Прежние одиночные настройки (ScaleBrand,
/// ScaleNetworkIp/TmScaleIp/RongtaScaleIp, порты, пароль, способ отправки) НЕ заменены: они —
/// «выбранные сейчас» весы. Выбор весов (Activate) переписывает в них адрес и способ этих весов,
/// поэтому окна марок, проверка связи и отправка работают как раньше; после правки полей
/// CaptureActive записывает их обратно в профиль. Первый профиль собирается из прежних настроек.</summary>
public static partial class LabelScaleStore
{
    private const string FileName = "label-scales.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class FileModel
    {
        public string? ActiveId { get; set; }
        public List<LabelScaleProfile> Scales { get; set; } = new();
    }

    private static FileModel? _model;

    /// <summary>Список или выбранные весы изменились.</summary>
    public static event Action? Changed;

    private static FileModel Model => _model ??= Load();

    public static IReadOnlyList<LabelScaleProfile> All => Model.Scales;

    public static LabelScaleProfile Active =>
        Model.Scales.FirstOrDefault(s => s.Id == Model.ActiveId) ?? Model.Scales[0];

    public static LabelScaleProfile? Find(string? id) => Model.Scales.FirstOrDefault(s => s.Id == id);

    public static string DefaultName(int number) =>
        Tr.T($"Весы {number}", $"Тараза {number}", $"Scale {number}", $"Tartı {number}", $"Tarozi {number}");

    /// <summary>Новые весы (марка — как у выбранных сейчас, порт — по умолчанию марки).</summary>
    public static LabelScaleProfile Add()
    {
        var number = Model.Scales.Count + 1;
        while (Model.Scales.Any(s => s.Name == DefaultName(number)))
            number++;
        var brand = Active.Brand;
        var profile = new LabelScaleProfile
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Name = DefaultName(number),
            Brand = brand,
            Port = DefaultPort(brand),
            Password = brand == "shtrikh" ? "0030" : null,
            ShtrikhDirect = Active.ShtrikhDirect,
            // 2026-12-03 (задача владельца): у новых весов автоотправка изменений включена сразу (раньше, с 13.11, — выключена); действует только после первой отправки кнопкой и только у марок с прямой отправкой.
            AutoSend = true,
            AutoSendByDefault = true,
        };
        Model.Scales.Add(profile);
        Persist();
        return profile;
    }

    public static int DefaultPort(string brand) => brand switch
    {
        "tm" => 4001,
        "rongta" => 5001,
        "massak" => 5001, // 2026-11-13: весы Масса-К — TCP 5001
        "ai" => 0,
        "shtrikhpc" => 0, // 2026-11-06: РС-200 — общая папка, порта нет
        "cas" => CasProtocol.DefaultPort, // 2026-11-13: CAS — 20304 (как у CL-Works)
        _ => 1111,
    };

    /// <summary>Удаляет весы (последние не удаляются). Если удалили выбранные — выбираются первые.</summary>
    public static void Delete(string id)
    {
        if (Model.Scales.Count <= 1)
            return;
        Model.Scales.RemoveAll(s => s.Id == id);
        if (Model.ActiveId == id)
            Activate(Model.Scales[0]);
        else
            Persist();
    }

    /// <summary>Делает весы выбранными: их адрес, порт, пароль и способ отправки — в прежние
    /// настройки марки (UserPreferences), марка — в ScaleBrand. Сохраняет оба файла.</summary>
    public static void Activate(LabelScaleProfile profile)
    {
        var prefs = UserPreferences.Instance;
        prefs.ScaleBrand = profile.Brand;
        switch (profile.Brand)
        {
            case "tm":
                prefs.TmScaleIp = profile.Ip;
                if (profile.Port is > 0 and <= 65535)
                    prefs.TmScalePort = profile.Port;
                break;
            case "massak":
                // 2026-11-13: весы Масса-К (серии R/SL)
                prefs.MassaKScaleIp = profile.Ip;
                if (profile.Port is > 0 and <= 65535)
                    prefs.MassaKScalePort = profile.Port;
                break;
            case "rongta":
                prefs.RongtaScaleIp = profile.Ip;
                if (profile.Port is > 0 and <= 65535)
                    prefs.RongtaScalePort = profile.Port;
                // 2026-09-30: «lan» — касса сама пишет товары на весы (протокол Dahua, порт 4001).
                prefs.RongtaDataSource = profile.RongtaSource is "server" or "lan" ? profile.RongtaSource : "site";
                if (profile.RongtaServerPort is > 0 and <= 65535)
                    prefs.RongtaServerPort = profile.RongtaServerPort;
                break;
            case "shtrikhpc":
                // 2026-11-06: у весов РС-200 в поле Ip хранится путь общей папки обмена (ShtrikhPcSettings.Folder)
                var pc = ShtrikhPcSettings.Current;
                pc.Folder = profile.Ip ?? "";
                pc.Login = profile.PcLogin ?? "";
                pc.Password = WindowsDpapiHelper.UnprotectFromBase64(profile.PcPasswordProtected);
                ShtrikhPcSettings.Save(pc);
                break;
            case "cas":
                // 2026-11-13: CAS — адрес и порт в CasScaleSettings (модель и остальное — общие для кассы, не в профиле)
                var cas = CasScaleSettings.Current;
                cas.Ip = profile.Ip ?? "";
                if (profile.Port is > 0 and <= 65535)
                    cas.Port = profile.Port;
                CasScaleSettings.Save(cas);
                break;
            case "shtrikh":
                prefs.ScaleNetworkIp = profile.Ip;
                if (profile.Port is > 0 and <= 65535)
                    prefs.ScaleLanPort = profile.Port;
                if (!string.IsNullOrWhiteSpace(profile.Password))
                    prefs.ScaleLanPassword = profile.Password;
                prefs.ShtrikhDirectLan = profile.ShtrikhDirect;
                break;
        }
        if (!_persistenceDisabled)
            prefs.SaveToDisk();
        Model.ActiveId = profile.Id;
        Persist();
    }

    /// <summary>Записывает текущие прежние настройки (их правят панель и окна марок) в выбранные весы.</summary>
    public static void CaptureActive()
    {
        CaptureInto(Active);
        Persist();
    }

    private static void CaptureInto(LabelScaleProfile profile)
    {
        var prefs = UserPreferences.Instance;
        profile.Brand = NormalizeBrand(prefs.ScaleBrand);
        switch (profile.Brand)
        {
            case "tm":
                profile.Ip = prefs.TmScaleIp ?? "";
                profile.Port = prefs.TmScalePort;
                break;
            case "massak":
                profile.Ip = prefs.MassaKScaleIp ?? "";
                profile.Port = prefs.MassaKScalePort;
                break;
            case "rongta":
                profile.Ip = !string.IsNullOrWhiteSpace(prefs.RongtaScaleIp) ? prefs.RongtaScaleIp! : "";
                profile.Port = prefs.RongtaScalePort;
                profile.RongtaSource = prefs.RongtaDataSource is "server" or "lan" ? prefs.RongtaDataSource : "site";
                profile.RongtaServerPort = prefs.RongtaServerPort;
                break;
            case "shtrikhpc":
                var pcNow = ShtrikhPcSettings.Current;
                profile.Ip = pcNow.Folder;
                profile.PcLogin = pcNow.Login;
                profile.PcPasswordProtected = string.IsNullOrEmpty(pcNow.Password) ? null : WindowsDpapiHelper.ProtectToBase64(pcNow.Password);
                profile.Port = 0;
                break;
            case "cas":
                var casNow = CasScaleSettings.Current;
                profile.Ip = casNow.Ip;
                profile.Port = casNow.Port;
                break;
            case "shtrikh":
                profile.Ip = prefs.ScaleNetworkIp ?? "";
                profile.Port = prefs.ScaleLanPort;
                profile.Password = prefs.ScaleLanPassword;
                profile.ShtrikhDirect = prefs.ShtrikhDirectLan;
                break;
            default:
                profile.Ip = "";
                profile.Port = 0;
                break;
        }
    }

    /// <summary>«Отмена» в окне настроек весов: вернуть сохранённую копию и её адрес в настройки.
    /// 2026-11-29 (жалоба «изменения цены весовых товаров при включённой галочке автоотправки не работают»): раньше профиль целиком заменялся снимком, сделанным при ОТКРЫТИИ окна, —
    /// если за время, пока окно было открыто, владелец поставил галочку «Отправлять изменения на весы автоматически» (кнопка «Отправить на весы» в этом окне открывает окно «Весы»)
    /// или отправил товары, закрытие крестиком/«Отменой» тихо снимало галочку и откатывало отпечатки отправленных товаров и номера PLU. Теперь откатываются только то, что правит само
    /// окно настроек: название, категории, марка и адрес/порт/пароль/способ отправки; всё остальное (AutoSend и подпись последней автоотправки, отправленные товары, PLU, коды, клавиши) остаётся из живого профиля.</summary>
    public static void Restore(LabelScaleProfile snapshot)
    {
        var index = Model.Scales.FindIndex(s => s.Id == snapshot.Id);
        if (index < 0)
            return;
        var live = Model.Scales[index];
        live.Name = snapshot.Name;
        live.Brand = snapshot.Brand;
        live.Ip = snapshot.Ip;
        live.Port = snapshot.Port;
        live.Password = snapshot.Password;
        live.PcLogin = snapshot.PcLogin;
        live.PcPasswordProtected = snapshot.PcPasswordProtected;
        live.ShtrikhDirect = snapshot.ShtrikhDirect;
        live.RongtaSource = snapshot.RongtaSource;
        live.RongtaServerPort = snapshot.RongtaServerPort;
        live.Categories = new List<string>(snapshot.Categories);
        Activate(live);
    }

    /// <summary>2026-11-29: забыть список весов в памяти (смена компании: файл label-scales.json унесён в «_previous», а в памяти оставались весы прежней компании —
    /// с их галочкой автоотправки, номерами PLU и отправленными товарами; первое же сохранение записало бы их в папку новой компании). Следующее обращение прочитает файл заново.</summary>
    public static void ResetMemory() => _model = null;

    /// <summary>Имя, категории, отмеченные товары, клавиши — сохранить файл.</summary>
    public static void Save() => Persist();

    /// <summary>2026-11-30 (задача I, «Весы» — отдельное дополнение; льгота тем, кто уже пользовался): весы на этом ПК уже настроены — у какого-либо профиля задан адрес, ИЛИ включена автоотправка,
    /// ИЛИ есть отправленные товары. Смотрим файл label-scales.json этой программы и (в программе владельца) файл кассы на этом же ПК: до 1.18.0 отправку на весы вели из кассы, и у тех,
    /// кто ею пользовался, файл лежит в папке кассы — иначе они остались бы без льготы только из-за переноса функции в программу владельца.</summary>
    public static bool InUse()
    {
        try
        {
            if (Model.Scales.Any(IsConfigured))
                return true;
            if (AppMode.IsOwner)
            {
                var kassa = Path.Combine(NurMarketKassa.Services.AppPaths.Roaming, "NurMarketKassa", FileName);
                if (File.Exists(kassa) && FileShowsConfiguredScales(File.ReadAllText(kassa)))
                    return true;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Весы: настроены ли они — файл не прочитан ({ex.Message}).", "WARNING");
        }
        return false;
    }

    /// <summary>2026-12-13 (аудит 13.12, п. 1): сколько весов записать в снимок «как было до схемы «Старт»»: максимум из списка этой программы и файлов label-scales.json кассы и владельца
    /// (до 1.18.0 весы вели из кассы, потом из программы владельца — у обеих файлы свои, а снимок теперь у каждой программы тоже свой). Чужие файлы только читаются, ничего не меняется.</summary>
    public static int CountForSnapshot()
    {
        var count = Model.Scales.Count;
        foreach (var folder in new[] { "NurMarketKassa", "NurMarketOwner" })
        {
            try
            {
                var path = FilePath(folder);
                if (File.Exists(path) && JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path), Json)?.Scales is { } scales)
                    count = Math.Max(count, scales.Count);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Весы: число весов для снимка — файл {folder} не прочитан ({ex.Message}).", "WARNING");
            }
        }
        return count;
    }

    // 2026-12-03: галочка «по умолчанию» у новых весов не значит, что весами пользовались (иначе льготу получили бы все).
    private static bool IsConfigured(LabelScaleProfile s) => !string.IsNullOrWhiteSpace(s.Ip) || s is { AutoSend: true, AutoSendByDefault: false } || s.SentPlus?.Count > 0;

    /// <summary>Текст label-scales.json: есть ли весы с адресом, автоотправкой или отправленными товарами (чистая проверка — тест).</summary>
    public static bool FileShowsConfiguredScales(string json)
    {
        var model = JsonSerializer.Deserialize<FileModel>(json, Json);
        return model?.Scales is { } scales && scales.Any(IsConfigured);
    }

    /// <summary>2026-09-29: коды этикеток, записанные на все весы, — в запасной поиск кассы по
    /// весовому штрих-коду (ScaleLabelCodeRegistry). Вызывается после отправки товаров.</summary>
    public static void PublishLabelCodes()
    {
        ScaleLabelCodeRegistry.Replace(Model.Scales
            .SelectMany(s => s.SentPlus)
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value.Code))
            .Select(kv => (kv.Value.Code!, kv.Key)));
    }

    private static string NormalizeBrand(string? brand) => brand is "rongta" or "tm" or "ai" or "shtrikhpc" or "massak" or "cas" ? brand : "shtrikh";

    // ------------------------------------------------------------------ файл

    private static string FilePath(string folder) =>
        Path.Combine(NurMarketKassa.Services.AppPaths.Roaming, folder, FileName);

    private static FileModel Load()
    {
        var newInstall = false;
        try
        {
            var path = FilePath(AppMode.DataFolderName);
            newInstall = !File.Exists(path) && !(AppMode.IsOwner && File.Exists(FilePath("NurMarketKassa")) && FileShowsConfiguredScales(File.ReadAllText(FilePath("NurMarketKassa"))));
            if (File.Exists(path))
            {
                var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path), Json);
                if (model is not null && model.Scales.Count > 0)
                    return Normalize(model);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Список весов не прочитался: {ex.Message}", "WARNING");
        }

        // Файла ещё нет — первые весы из прежних настроек (ничего не теряется).
        var first = new LabelScaleProfile { Id = Guid.NewGuid().ToString("N")[..10], Name = DefaultName(1) };
        CaptureInto(first);
        // 2026-12-03: новая установка (ни файла, ни прежнего адреса весов) — автоотправка включена по умолчанию; у кого весы уже были настроены или файл не прочитался — как раньше.
        if (newInstall && string.IsNullOrWhiteSpace(first.Ip))
            first.AutoSend = first.AutoSendByDefault = true;
        return new FileModel { ActiveId = first.Id, Scales = { first } };
    }

    /// <summary>Поля, которых нет в файлах прежних версий (вынесено из Load 2026-12-04 — так же читается файл программы владельца).</summary>
    private static FileModel Normalize(FileModel model)
    {
        foreach (var s in model.Scales)
        {
            s.Brand = NormalizeBrand(s.Brand);
            s.Categories ??= new();
            s.ProductIds ??= new();
            s.Hotkeys ??= new();
            // 2026-09-29: файл от прежней версии — полей закреплённых PLU в нём нет.
            s.PluNumbers ??= new();
            s.BarcodeCodes ??= new();
            s.SentPlus ??= new();
            s.StaleSlots ??= new(); // 2026-11-21
            if (string.IsNullOrWhiteSpace(s.Id))
                s.Id = Guid.NewGuid().ToString("N")[..10];
        }
        return model;
    }

    /// <summary>Стенд снимков (без экрана) выставляет true отражением: ничего не пишется на диск.</summary>
#pragma warning disable CS0649 // выставляется стендом отражением
    private static bool _persistenceDisabled;
#pragma warning restore CS0649

    private static void Persist()
    {
        if (_persistenceDisabled)
        {
            Changed?.Invoke();
            return;
        }
        try
        {
            var path = FilePath(AppMode.DataFolderName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Сначала во временный файл, затем подмена — чтобы сбой питания не оставил полфайла.
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Model, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Список весов не сохранился: {ex.Message}", "WARNING");
        }
        Changed?.Invoke();
    }
}
