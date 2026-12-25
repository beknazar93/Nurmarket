using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Services;

public enum OwnerScalesCopyResult
{
    Copied,
    /// <summary>Здесь уже есть настройки весов, а согласия на замену нет — ничего не изменено.</summary>
    NeedsReplaceConsent,
    /// <summary>Копировать нечего (или весы для кассы не подключены).</summary>
    Unavailable,
    /// <summary>Не получилось прочитать или записать — настройки кассы не изменены.</summary>
    Failed,
}

/// <summary>Вопрос человеку перед копией настроек весов или включением автоотправки в кассе.</summary>
public sealed record ScalesQuestion(string Title, string Message, string Yes, string No, bool Danger);

/// <summary>2026-12-04 (этап 4 «касса и программа владельца вместе»): настройки весов действующих клиентов лежат в программе владельца. В кассу («Старт», «Мини», «Своё»,
/// весы куплены или идёт льгота) они попадают только копией по кнопке: сначала показываем, что будет скопировано; если в кассе уже есть свои — отдельный вопрос о замене.
/// Автоотправку копия не включает. Папка программы владельца только читается.</summary>
public static class OwnerScalesCopy
{
    /// <summary>Окно с вопросом. Тесты подменяют; в программе — <see cref="PosConfirmDialog"/> (Enter — отказ).</summary>
    public static Func<Window?, ScalesQuestion, Task<bool>> Ask = ShowAsync;

    private static Task<bool> ShowAsync(Window? owner, ScalesQuestion q) =>
        PosConfirmDialog.ShowModalAsync(owner, q.Title, q.Message, q.Yes, q.No, q.Danger ? PosConfirmAccent.Danger : PosConfirmAccent.Primary, enterCancels: true);

    /// <summary>Есть что копировать в эту кассу: весы для кассы подключены, вошёл владелец или администратор (2026-12-04, решение владельца),
    /// и в программе владельца этой компании на этом ПК весы настроены.</summary>
    public static bool Available => TariffGate.ScalesInKassa && EmployeeAccessGate.CurrentUserIsOwnerOrAdmin() && LabelScaleStore.OwnerScales().Count > 0;

    public static string ButtonText => Tr.T("Скопировать из программы владельца…", "Ээсинин программасынан көчүрүү…", "Copy from the owner program…",
        "Sahip programından kopyala…", "Egasi dasturidan nusxalash…");

    public static string CardText => Tr.T(
        "Весы уже настроены в программе владельца на этом компьютере. Скопируйте настройки до первой отправки из кассы: там номера PLU и список товаров, записанных на весы.",
        "Таразалар бул компьютердеги ээсинин программасында жөндөлгөн. Кассадан биринчи жөнөтүүгө чейин жөндөөлөрдү көчүрүп алыңыз: ал жерде PLU номерлери жана таразага жазылган товарлардын тизмеси бар.",
        "The scales are already set up in the owner program on this computer. Copy the settings before the first send from the till: they hold the PLU numbers and the list of goods written to the scales.",
        "Tartılar bu bilgisayardaki sahip programında zaten ayarlı. Kasadan ilk gönderimden önce ayarları kopyalayın: PLU numaraları ve tartıya yazılan ürünlerin listesi orada.",
        "Tarozilar shu kompyuterdagi egasi dasturida sozlangan. Kassadan birinchi yuborishdan oldin sozlamalarni nusxalang: PLU raqamlari va taroziga yozilgan mahsulotlar ro'yxati o'sha yerda.");

    private static string Describe(IEnumerable<LabelScaleProfile> scales) => string.Join("\n", scales.Select(s =>
    {
        var address = string.IsNullOrWhiteSpace(s.Ip)
            ? Tr.T("адрес не задан", "дареги жазылган эмес", "no address", "adres yok", "manzil yo‘q")
            : s.Port > 0 ? $"{s.Ip}:{s.Port}" : s.Ip;
        var goods = s.Categories.Count > 0
            ? string.Join(", ", s.Categories)
            : Tr.T("все весовые или отмеченные", "бардык салмактуулар же белгиленгендер", "all weighed or ticked", "tüm tartılılar veya işaretliler", "barcha vaznli yoki belgilangan");
        return $"• {s.Name} — {ScaleUi.LabelBrandTitle(s.Brand)}, {address}\n   "
               + Tr.T($"товары: {goods}; отправлено на весы: {s.SentPlus.Count}", $"товарлар: {goods}; таразага жөнөтүлгөнү: {s.SentPlus.Count}",
                   $"goods: {goods}; sent to the scale: {s.SentPlus.Count}", $"ürünler: {goods}; tartıya gönderilen: {s.SentPlus.Count}",
                   $"mahsulotlar: {goods}; taroziga yuborilgan: {s.SentPlus.Count}");
    }));

    /// <summary>Что будет скопировано (первый вопрос).</summary>
    internal static ScalesQuestion PreviewQuestion() => new(
        Tr.T("Скопировать настройки весов в кассу?", "Тараза жөндөөлөрүн кассага көчүрөсүзбү?", "Copy the scale settings to the till?", "Tartı ayarları kasaya kopyalansın mı?", "Tarozi sozlamalari kassaga nusxalansinmi?"),
        Tr.T("Из программы владельца на этом компьютере будет скопировано:", "Бул компьютердеги ээсинин программасынан көчүрүлөт:", "This will be copied from the owner program on this computer:", "Bu bilgisayardaki sahip programından şunlar kopyalanacak:", "Shu kompyuterdagi egasi dasturidan quyidagilar nusxalanadi:")
        + "\n" + Describe(LabelScaleStore.OwnerScales()) + "\n\n"
        + Tr.T("А также порты, пароли весов, номера PLU и формат этикетки на весах. Правила чтения штрих-кода на кассе и весы у кассы (кабель) не меняются. Автоотправка в кассе останется выключенной. В программе владельца ничего не изменится.",
            "Ошондой эле порттор, таразанын сырсөздөрү, PLU номерлери жана таразадагы этикетканын форматы. Кассада штрих-код окуу эрежелери жана кассанын жанындагы тараза (кабель) өзгөрбөйт. Кассада автожөнөтүү өчүк бойдон калат. Ээсинин программасында эч нерсе өзгөрбөйт.",
            "Also the ports, scale passwords, PLU numbers and the label format on the scale. The till's barcode reading rules and the scale at the till (cable) do not change. Auto-send stays off in the till. Nothing changes in the owner program.",
            "Ayrıca portlar, tartı parolaları, PLU numaraları ve tartıdaki etiket biçimi. Kasadaki barkod okuma kuralları ve kasa tartısı (kablo) değişmez. Kasada otomatik gönderim kapalı kalır. Sahip programında hiçbir şey değişmez.",
            "Shuningdek portlar, tarozi parollari, PLU raqamlari va tarozidagi yorliq formati. Kassadagi shtrix-kod o'qish qoidalari va kassa yonidagi tarozi (kabel) o'zgarmaydi. Kassada avtoyuborish o'chiq qoladi. Egasi dasturida hech narsa o'zgarmaydi."),
        Tr.T("Скопировать", "Көчүрүү", "Copy", "Kopyala", "Nusxalash"),
        Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), false);

    /// <summary>Второй вопрос — только когда в кассе уже есть свои настройки весов.</summary>
    internal static ScalesQuestion ReplaceQuestion() => new(
        Tr.T("В кассе уже есть настройки весов", "Кассада тараза жөндөөлөрү бар", "The till already has scale settings", "Kasada zaten tartı ayarları var", "Kassada tarozi sozlamalari bor"),
        Tr.T("Сейчас в кассе:", "Азыр кассада:", "In the till now:", "Şu anda kasada:", "Hozir kassada:")
        + "\n" + Describe(LabelScaleStore.All) + "\n\n"
        + Tr.T("Заменить их настройками из программы владельца? Прежний список весов кассы сохранится на этом компьютере запасной копией.",
            "Аларды ээсинин программасындагы жөндөөлөр менен алмаштырасызбы? Кассанын мурунку тараза тизмеси бул компьютерде запас көчүрмө катары сакталат.",
            "Replace them with the settings from the owner program? The till's previous list of scales is kept on this computer as a backup copy.",
            "Sahip programındaki ayarlarla değiştirilsin mi? Kasanın önceki tartı listesi bu bilgisayarda yedek olarak saklanır.",
            "Ularni egasi dasturidagi sozlamalar bilan almashtirasizmi? Kassaning avvalgi tarozilar ro‘yxati shu kompyuterda zaxira nusxa sifatida saqlanadi."),
        Tr.T("Заменить", "Алмаштыруу", "Replace", "Değiştir", "Almashtirish"),
        Tr.T("Не заменять", "Алмаштырбоо", "Keep mine", "Değiştirme", "Almashtirmaslik"), true);

    /// <summary>Копирует. Если здесь уже есть настройки весов, без <paramref name="replaceConfirmed"/> ничего не меняется.</summary>
    public static OwnerScalesCopyResult Copy(bool replaceConfirmed)
    {
        if (!Available)
            return OwnerScalesCopyResult.Unavailable;
        if (!replaceConfirmed && LabelScaleStore.HasOwnSettings())
            return OwnerScalesCopyResult.NeedsReplaceConsent;
        // пока человек отвечал на вопросы, могла начаться отправка — список весов под ней не меняем
        if (ScaleAutoSendService.ScaleWorkInProgress || LabelScaleStore.ReplaceWithOwnerScales() is not { } backup)
            return OwnerScalesCopyResult.Failed;
        PosLogger.Log($"Весы: настройки скопированы из программы владельца в кассу (весов: {LabelScaleStore.All.Count}), автоотправка в кассе выключена"
                      + (backup.Length > 0 ? $"; прежний список — {Path.GetFileName(backup)}." : "."), "SCALES");
        return OwnerScalesCopyResult.Copied;
    }

    /// <summary>Кнопка «Скопировать из программы владельца…». true — скопировано.</summary>
    public static async Task<bool> RunAsync(Window? owner)
    {
        if (!Available)
            return false;
        if (ScaleAutoSendService.ScaleWorkInProgress)
        {
            MainStatusViewModel.TryShowInfoToast(Tr.T("Сейчас идёт работа с весами — повторите через минуту.", "Азыр тараза менен иш жүрүп жатат — бир мүнөттөн кийин кайталаңыз.",
                "The scales are busy now — try again in a minute.", "Tartılar şu anda meşgul — bir dakika sonra deneyin.", "Hozir tarozilar band — bir daqiqadan keyin urinib ko‘ring."), warning: true);
            return false;
        }
        if (!await Ask(owner, PreviewQuestion()).ConfigureAwait(true))
            return false;
        var replace = false;
        if (LabelScaleStore.HasOwnSettings())
        {
            if (!await Ask(owner, ReplaceQuestion()).ConfigureAwait(true))
                return false;
            replace = true;
        }
        var copied = Copy(replace) == OwnerScalesCopyResult.Copied;
        MainStatusViewModel.TryShowInfoToast(copied
            ? Tr.T("Настройки весов скопированы. Автоотправка в кассе выключена.", "Тараза жөндөөлөрү көчүрүлдү. Кассада автожөнөтүү өчүк.", "Scale settings copied. Auto-send is off in the till.",
                "Tartı ayarları kopyalandı. Kasada otomatik gönderim kapalı.", "Tarozi sozlamalari nusxalandi. Kassada avtoyuborish o‘chiq.")
            : Tr.T("Настройки весов не скопированы — в кассе ничего не изменилось.", "Тараза жөндөөлөрү көчүрүлгөн жок — кассада эч нерсе өзгөргөн жок.", "Scale settings were not copied — nothing changed in the till.",
                "Tartı ayarları kopyalanmadı — kasada hiçbir şey değişmedi.", "Tarozi sozlamalari nusxalanmadi — kassada hech narsa o‘zgarmadi."), warning: !copied);
        return copied;
    }

    /// <summary>Вопрос перед включением автоотправки в кассе. <paramref name="ownerSends"/> — на эти же весы она включена в программе владельца этого ПК.</summary>
    internal static ScalesQuestion KassaAutoSendQuestion(LabelScaleProfile profile, bool ownerSends)
    {
        var text = Tr.T($"Касса будет сама отправлять изменённые цены и товары на весы «{profile.Name}», пока она открыта. Включайте автоотправку для одних весов только в одной программе на одном компьютере: проверьте, что она выключена в программе владельца и на других компьютерах. Иначе две программы будут писать на весы по очереди и могут перепутать товары и цены.",
            $"Касса ачык турганда өзгөргөн баалар менен товарларды «{profile.Name}» таразасына өзү жөнөтөт. Бир таразага автожөнөтүүнү бир компьютердеги бир программада гана күйгүзүңүз: ал ээсинин программасында жана башка компьютерлерде өчүк экенин текшериңиз. Болбосо эки программа таразага кезек менен жазып, товарлар менен бааларды чаташтырышы мүмкүн.",
            $"While it is open, the till will send changed prices and goods to the scale “{profile.Name}” by itself. Turn auto-send for one scale on in one program on one computer only: check that it is off in the owner program and on other computers. Otherwise two programs will write to the scale in turn and may mix up goods and prices.",
            $"Kasa açıkken değişen fiyat ve ürünleri «{profile.Name}» tartısına kendiliğinden gönderir. Bir tartı için otomatik gönderimi yalnızca bir bilgisayardaki tek bir programda açın: sahip programında ve diğer bilgisayarlarda kapalı olduğunu kontrol edin. Aksi halde iki program tartıya sırayla yazar ve ürün ile fiyatları karıştırabilir.",
            $"Kassa ochiq turganda o'zgargan narx va mahsulotlarni «{profile.Name}» tarozisiga o'zi yuboradi. Bitta tarozi uchun avtoyuborishni faqat bitta kompyuterdagi bitta dasturda yoqing: u egasi dasturida va boshqa kompyuterlarda o'chiqligini tekshiring. Aks holda ikki dastur taroziga navbat bilan yozib, mahsulot va narxlarni chalkashtirishi mumkin.");
        if (ownerSends)
            text = Tr.T($"Сейчас автоотправка на эти весы ({profile.Ip}) включена и в программе владельца на этом компьютере. Лучше сначала выключите её там: Настройки → Весы → «Отправить товары» → снять галочку.",
                       $"Азыр бул таразага ({profile.Ip}) автожөнөтүү ушул компьютердеги ээсинин программасында да күйүк. Адегенде аны ошол жерден өчүргөнүңүз оң: Жөндөөлөр → Тараза → «Товарларды жөнөтүү» → белгини алып салуу.",
                       $"Auto-send to this scale ({profile.Ip}) is currently also on in the owner program on this computer. Better turn it off there first: Settings → Scales → “Send goods” → untick the box.",
                       $"Bu tartıya ({profile.Ip}) otomatik gönderim şu anda bu bilgisayardaki sahip programında da açık. Önce orada kapatın: Ayarlar → Tartılar → «Ürünleri gönder» → işareti kaldırın.",
                       $"Hozir bu taroziga ({profile.Ip}) avtoyuborish shu kompyuterdagi egasi dasturida ham yoqilgan. Avval uni o'sha yerda o'chirganingiz ma'qul: Sozlamalar → Tarozilar → «Tovarlarni yuborish» → belgini olib tashlang.")
                   + "\n\n" + text;
        return new ScalesQuestion(
            Tr.T("Включить автоотправку из кассы?", "Кассадан автожөнөтүүнү күйгүзөсүзбү?", "Turn on auto-send from the till?", "Kasadan otomatik gönderim açılsın mı?", "Kassadan avtoyuborish yoqilsinmi?"),
            text,
            ownerSends
                ? Tr.T("Всё равно включить", "Баары бир күйгүзүү", "Turn on anyway", "Yine de aç", "Baribir yoqish")
                : Tr.T("Включить", "Күйгүзүү", "Turn on", "Aç", "Yoqish"),
            Tr.T("Не включать", "Күйгүзбөө", "Leave off", "Açma", "Yoqmaslik"),
            ownerSends);
    }
}
