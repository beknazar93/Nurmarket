using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-04 (этап 3 «касса и программа владельца вместе»): окна кассы о ярлыке программы владельца — выбор на новой установке,
/// «Основное теперь есть в кассе» и переход на «Стандарт». Правила — <see cref="OwnerShortcutFlow"/>, проверка данных владельца — <see cref="OwnerDataProbe"/>.
/// Касса зовёт <see cref="TickAsync"/> по таймеру: тариф может прийти позже (медленный сервер, возврат связи) или смениться при открытой кассе.</summary>
public sealed class OwnerShortcutPrompt
{
    /// <summary>Для тестов: свои «ярлыки».</summary>
    public static IOwnerShortcutHost? HostOverride { get; set; }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string ProgramTitle => T("Программа владельца", "Ээсинин программасы", "Owner app", "Sahip programı", "Egasining dasturi");

    private bool _running, _choiceDismissed, _removalChecked;

    /// <param name="isBusy">Сейчас кассира не прерываем (чек с товарами, оплата, открыто другое окно) — окно покажется в следующий раз.</param>
    public async Task TickAsync(Window kassa, Func<bool> isBusy)
    {
        // 2026-12-10: Android тоже (значок «NurCRM Владелец», OwnerIconHost); без него (Android-тесты, старый запуск) — как раньше, ничего.
        if (_running || AppMode.IsOwner || AppMode.OwnerSectionsInKassa || (OperatingSystem.IsAndroid() && OwnerShortcuts.IconPlatform is null && HostOverride is null))
            return;
        _running = true;
        try
        {
            var host = HostOverride ?? OwnerShortcuts.Host;
            if (!host.Supported)
                return;
            var window = OwnerShortcutFlow.Step(host, OwnerShortcutFlow.ConfirmedPlan(), AppPaths.CompanyKey(CompanyInfoService.LastCompany?.Id),
                EmployeeAccessGate.CurrentUserIsOwnerOrAdmin(), OwnerShortcutFlow.HasUnfinishedReceiving);
            if (window == OwnerShortcutWindow.None || isBusy())
                return;
            if (window == OwnerShortcutWindow.AskChoice && host is OwnerIconHost)
            {
                // 2026-12-10: Android, новая установка на «Стандарте» и выше — оба значка, как было всегда; не спрашиваем
                host.MarkCreated();
                host.ClearChoicePending();
            }
            else if (window == OwnerShortcutWindow.AskChoice)
                await AskChoiceAsync(kassa, host).ConfigureAwait(true);
            else if (window == OwnerShortcutWindow.Upgraded)
                await ShowUpgradeAsync(kassa, host).ConfigureAwait(true);
            else
                await OfferRemovalAsync(kassa, host, isBusy).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // ярлык — удобство: касса из-за него падать не должна
            PosLogger.Log($"Программа владельца: проверка ярлыка не удалась: {ex}", "WARNING");
        }
        finally
        {
            _running = false;
        }
    }

    private static Task<bool?> ShowAsync(Window kassa, OwnerShortcutDialog dialog) => PosDialogHost.ShowAsync(dialog, kassa);

    private static string RemovalTitle => T("Основное теперь есть в кассе", "Негизгилери эми кассада бар", "The essentials are now in the till", "Temel işlevler artık kasada", "Asosiylari endi kassada");

    /// <summary>Новая установка не на «Старте»: «обе программы / только касса».</summary>
    public static OwnerShortcutDialog ChoiceDialog() =>
        new(ProgramTitle,
            T("Установить вместе с кассой программу владельца «NurCRM Владелец» (склад, продажи, финансы, аналитика, зарплата)?\n\nПередумать можно потом: Настройки → Обновления → «Программа владельца».",
                "Касса менен бирге ээсинин «NurCRM Владелец» программасын орнотобузбу (кампа, сатуулар, каржы, аналитика, эмгек акы)?\n\nКийин оюңузду өзгөртсөңүз болот: Жөндөөлөр → Жаңыртуулар → «Ээсинин программасы».",
                "Install the owner app “NurCRM Владелец” together with the till (warehouse, sales, finance, analytics, salary)?\n\nYou can change your mind later: Settings → Updates → “Owner app”.",
                "Kasa ile birlikte «NurCRM Владелец» sahip programı da kurulsun mu (depo, satışlar, finans, analiz, maaş)?\n\nSonra fikrinizi değiştirebilirsiniz: Ayarlar → Güncellemeler → «Sahip programı».",
                "Kassa bilan birga «NurCRM Владелец» egasining dasturi ham o'rnatilsinmi (ombor, sotuvlar, moliya, tahlil, ish haqi)?\n\nKeyin fikringizni o'zgartirishingiz mumkin: Sozlamalar → Yangilanishlar → «Egasining dasturi»."),
            T("Касса и программа владельца", "Касса жана ээсинин программасы", "Till and owner app", "Kasa ve sahip programı", "Kassa va egasining dasturi"),
            T("Только касса", "Касса гана", "Till only", "Yalnızca kasa", "Faqat kassa"));

    /// <summary>«Основное теперь есть в кассе» с кнопкой «Убрать ярлык».</summary>
    public static OwnerShortcutDialog RemovalDialog() =>
        new(RemovalTitle,
            T("Склад, сотрудники и бывшие «Доп. функции» (итог дня, перенос данных, калькуляция и другое) открываются прямо в кассе: подключаются и открываются плитками в Маркетплейсе (меню ☰ → «Маркетплейс»).\n\nПлатные отчёты, ИИ, бот и редактор сайта есть только в программе владельца: если пользуетесь ими, оставьте ярлык.\n\n«Убрать ярлык» убирает только ярлык, данные программы владельца остаются. Вернуть: Настройки → Обновления → «Программа владельца».",
                "Кампа, кызматкерлер жана мурунку «Кошумча функциялар» (күндүн жыйынтыгы, маалымат которуу, калькуляция ж.б.) түз эле кассада ачылат: Маркетплейстеги плиткалар аркылуу кошулат жана ачылат (☰ менюсу → «Маркетплейс»).\n\nАкы төлөнүүчү отчёттор, ИИ, бот жана сайт редактору ээсинин программасында гана бар: аларды колдонсоңуз, энбелгини калтырыңыз.\n\n«Энбелгини алып салуу» энбелгини гана алып салат, ээсинин программасынын маалыматтары калат. Кайтаруу: Жөндөөлөр → Жаңыртуулар → «Ээсинин программасы».",
                "Warehouse, employees and the former “Extra tools” (day summary, data transfer, pricing calculator and more) open right in the till: they are connected and opened as tiles in the Marketplace (☰ menu → “Marketplace”).\n\nPaid reports, AI, the bot and the website editor exist only in the owner app: keep the shortcut if you use them.\n\n“Remove shortcut” removes only the shortcut; the owner app data stays. To bring it back: Settings → Updates → “Owner app”.",
                "Depo, çalışanlar ve eski «Ek işlevler» (gün özeti, veri aktarımı, hesaplama ve diğerleri) doğrudan kasada açılır: Pazaryerindeki kutucuklarla bağlanır ve açılır (☰ menüsü → «Pazaryeri»).\n\nÜcretli raporlar, yapay zekâ, bot ve site düzenleyici yalnızca sahip programında: kullanıyorsanız kısayolu bırakın.\n\n«Kısayolu kaldır» yalnızca kısayolu kaldırır, sahip programının verileri kalır. Geri getirmek: Ayarlar → Güncellemeler → «Sahip programı».",
                "Ombor, xodimlar va avvalgi «Qo'shimcha funksiyalar» (kun yakuni, ma'lumot ko'chirish, kalkulyatsiya va boshqalar) to'g'ridan-to'g'ri kassada ochiladi: Marketpleysdagi kartochkalar orqali ulanadi va ochiladi (☰ menyusi → «Marketpleys»).\n\nPullik hisobotlar, SI, bot va sayt muharriri faqat egasining dasturida bor: ulardan foydalansangiz, yorliqni qoldiring.\n\n«Yorliqni olib tashlash» faqat yorliqni olib tashlaydi, egasining dasturi ma'lumotlari qoladi. Qaytarish: Sozlamalar → Yangilanishlar → «Egasining dasturi»."),
            T("Убрать ярлык", "Энбелгини алып салуу", "Remove shortcut", "Kısayolu kaldır", "Yorliqni olib tashlash"),
            T("Оставить", "Калтыруу", "Keep it", "Kalsın", "Qoldirish"));

    /// <summary>Тариф стал «Стандарт» и выше.</summary>
    public static OwnerShortcutDialog UpgradeDialog(bool created)
    {
        var text = T("Тариф изменён: склад, продажи, финансы и зарплата теперь в программе владельца «NurCRM Владелец».",
            "Тариф өзгөрдү: кампа, сатуулар, каржы жана эмгек акы эми ээсинин «NurCRM Владелец» программасында.",
            "Your plan has changed: warehouse, sales, finance and salary are now in the owner app “NurCRM Владелец”.",
            "Tarifeniz değişti: depo, satışlar, finans ve maaş artık «NurCRM Владелец» sahip programında.",
            "Tarif o'zgardi: ombor, sotuvlar, moliya va ish haqi endi «NurCRM Владелец» egasining dasturida.");
        if (created)
            text += "\n\n" + T("Ярлык «NurCRM Владелец» добавлен на этот компьютер.", "«NurCRM Владелец» энбелгиси бул компьютерге кошулду.",
                "The “NurCRM Владелец” shortcut has been added to this computer.", "«NurCRM Владелец» kısayolu bu bilgisayara eklendi.",
                "«NurCRM Владелец» yorlig'i bu kompyuterga qo'shildi.");
        return new OwnerShortcutDialog(ProgramTitle, text,
                T("Открыть программу владельца", "Ээсинин программасын ачуу", "Open owner app", "Sahip programını aç", "Egasining dasturini ochish"),
                T("Позже", "Кийинчерээк", "Later", "Daha sonra", "Keyinroq"));
    }

    private async Task AskChoiceAsync(Window kassa, IOwnerShortcutHost host)
    {
        if (_choiceDismissed)
            return; // закрыли без ответа — спросим при следующем запуске
        var answer = await ShowAsync(kassa, ChoiceDialog()).ConfigureAwait(true);
        if (answer is null)
        {
            _choiceDismissed = true;
            return;
        }
        if (answer == true)
        {
            if (!host.Create())
                return; // не получилось — выбор остаётся несделанным
            host.WriteNote(OwnerShortcutFlow.RemovalOfferedNote, "chosen");
        }
        else
            host.Remove();
        host.ClearChoicePending();
    }

    private static async Task ShowUpgradeAsync(Window kassa, IOwnerShortcutHost host)
    {
        var created = host.ReadNote(OwnerShortcutFlow.UpgradeNote) == OwnerShortcutFlow.UpgradeCreated;
        var draft = OwnerShortcutFlow.HasUnfinishedReceiving();
        host.WriteNote(OwnerShortcutFlow.UpgradeNote, null); // один раз
        if (draft)
            await PosAlertDialog.ShowAsync(kassa, T("Незаконченная приёмка", "Бүтпөгөн кабыл алуу", "Unfinished receiving", "Bitmemiş mal kabul", "Tugallanmagan qabul"),
                T("В кассе есть незаконченная приёмка. Черновик останется в кассе: в программу владельца он сам не перейдёт. Черновик не удалён.",
                    "Кассада бүтпөгөн кабыл алуу бар. Долбоор кассада калат: ээсинин программасына өзү өтпөйт. Долбоор өчүрүлгөн жок.",
                    "There is an unfinished receiving in the till. The draft stays in the till: it does not move to the owner app by itself. The draft is not deleted.",
                    "Kasada bitmemiş bir mal kabul var. Taslak kasada kalır: sahip programına kendiliğinden geçmez. Taslak silinmedi.",
                    "Kassada tugallanmagan qabul bor. Qoralama kassada qoladi: egasining dasturiga o'zi o'tmaydi. Qoralama o'chirilmadi."),
                PosAlertKind.Warning).ConfigureAwait(true);
        if (!host.Installed)
            return;
        if (await ShowAsync(kassa, UpgradeDialog(created)).ConfigureAwait(true) == true)
            OwnerShortcuts.LaunchOwner();
    }

    private async Task OfferRemovalAsync(Window kassa, IOwnerShortcutHost host, Func<bool> isBusy)
    {
        if (_removalChecked)
            return; // в этот запуск уже проверяли: есть неотправленное или проверить нельзя — в следующий раз
        if (await Task.Run(OwnerDataProbe.Check).ConfigureAwait(true) is var state && state != OwnerDataState.Clean)
        {
            _removalChecked = true;
            PosLogger.Log($"Программа владельца: убрать ярлык не предлагаем ({state}).", "INFO");
            return;
        }
        if (isBusy())
            return;
        _removalChecked = true;
        var title = RemovalTitle;
        var answer = ShowAsync(kassa, RemovalDialog());
        host.WriteNote(OwnerShortcutFlow.RemovalOfferedNote, "shown"); // один раз: окно уже на экране
        if (await answer.ConfigureAwait(true) != true)
            return;
        // пока окно было открыто, программу владельца могли открыть — проверяем ещё раз
        if (await Task.Run(OwnerDataProbe.Check).ConfigureAwait(true) == OwnerDataState.Clean)
        {
            host.Remove();
            if (!host.OwnShortcutInstalled)
                return;
        }
        await PosAlertDialog.ShowAsync(kassa, title,
            T("Ярлык не убран: в программе владельца есть неотправленные операции или черновик приёмки, она сейчас открыта, или это не удалось проверить. Убрать позже: Настройки → Обновления → «Программа владельца».",
                "Энбелги алынган жок: ээсинин программасында жөнөтүлбөгөн операциялар же кабыл алуу долбоору бар, ал азыр ачык, же текшерүү мүмкүн болгон жок. Кийин алып салуу: Жөндөөлөр → Жаңыртуулар → «Ээсинин программасы».",
                "The shortcut was not removed: the owner app has unsent operations or a receiving draft, it is open now, or this could not be checked. Remove it later: Settings → Updates → “Owner app”.",
                "Kısayol kaldırılmadı: sahip programında gönderilmemiş işlemler veya mal kabul taslağı var, program şu an açık ya da kontrol edilemedi. Daha sonra: Ayarlar → Güncellemeler → «Sahip programı».",
                "Yorliq olib tashlanmadi: egasining dasturida yuborilmagan amallar yoki qabul qoralamasi bor, dastur hozir ochiq yoki tekshirib bo'lmadi. Keyinroq: Sozlamalar → Yangilanishlar → «Egasining dasturi»."),
            PosAlertKind.Warning).ConfigureAwait(true);
    }
}
