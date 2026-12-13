using NurMarketKassa.Core.Application;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-09-08: раздел "Сотрудники" (Настройки, только для владельца/админа — сама
/// страница Настроек доступна лишь тем, у кого есть ViewSettings) — здесь владелец заводит
/// личные коды доступа сотрудников для 4 защищённых действий (см. EmployeeAccessGate), а также
/// (2026-09-08) управляет реальными сотрудниками/ролями на сервере (app.nurcrm.kg): создание и
/// удаление через CreateEmployeeAsync/DeleteEmployeeAsync/CreateRoleAsync/DeleteRoleAsync.
/// Список сотрудников строится вручную в код-behind (как HotkeyOptionsList/CategoryOptionsList в
/// ProductEditDialog) — правки полей PIN-кодов пишутся напрямую в объекты EmployeeAccessCode
/// "на лету", кнопка "Сохранить" персистит их на диск (это отдельно от серверных операций,
/// которые применяются сразу же, без кнопки "Сохранить").</summary>
public partial class EmployeesSettingsView : UserControl
{
    private List<RoleInfoDto> _roles = new();

    public EmployeesSettingsView()
    {
        InitializeComponent();
        EmployeeSearchBox.Watermark = Tr.T("Поиск: имя, почта, телефон", "Издөө: аты, почта, телефон", "Search: name, email, phone", "Ara: ad, e-posta, telefon", "Qidiruv: ism, email, telefon");
        ApplyMinimalMode();
        RefreshIdleUi();
        RefreshList();
        // 2026-10-18, 6-й/7-й круг (П.3): облако этой компании пришло — список обновить (до этого чужой не показываем).
        // Подписка — только пока страница на экране.
        AttachedToVisualTree += (_, _) => SettingsCloudSync.Applied += OnCloudApplied;
        DetachedFromVisualTree += (_, _) => SettingsCloudSync.Applied -= OnCloudApplied;
        // 2026-11-11 (доступы «с сайта»): открыли «Сотрудники» — сразу перечитать свои доступы (вдруг их только что поменяли на сайте).
        AttachedToVisualTree += (_, _) => AccessSync.Kick("employees");

        // 2026-09-09: офлайн (обычный или автономный режим) — реальных Сотрудников/Ролей на
        // сервере не существует без NurCRM, эти кнопки/карточка только пытались бы дёрнуть
        // IAuthApiService.CreateEmployeeAsync/GetRolesAsync и т.п. (реальный HTTP). Остаются
        // только локальные PIN-коды (EmployeeAccessCode) — они и так полностью офлайновые.
        if (OfflineModeHelper.UseLocalOperations)
        {
            RolesCard.IsVisible = false;
            AddEmployeeButton.IsVisible = false;
            LoadFromWebButton.IsVisible = false;
        }
        else
        {
            _ = LoadRolesAsync();
            // 2026-10-20, аудит программы владельца: здесь 2 карточки, а в «Зарплате» 4 сотрудника — список кодов
            // не подтянут с сайта. При первом показе — только ЧТЕНИЕ списка с сайта: сколько сотрудников не добавлено
            // (без записи; добавляет по-прежнему «Загрузить с сайта» + «Сохранить»).
            if (AppMode.IsOwner)
                AttachedToVisualTree += (_, _) =>
                {
                    if (_siteCheckStarted)
                        return;
                    _siteCheckStarted = true;
                    _ = ShowMissingSiteEmployeesAsync();
                };
        }
    }

    private bool _siteCheckStarted;

    /// <summary>2026-12-11: «Старт», «Мини», «Своё» без модуля «Сотрудники и доступы» — только список и «Добавить сотрудника (до 3)»: без ролей, доступов, поиска и выхода при бездействии.</summary>
    private static bool Minimal => StartStaffLimit.MinimalMode;

    private void ApplyMinimalMode()
    {
        if (!Minimal)
            return;
        RolesCard.IsVisible = false;
        EmployeeSearchBox.IsVisible = false;
        if (IdleTitle.Parent?.Parent is Control idleCard)
            idleCard.IsVisible = false;
        // 2026-12-11: живая проверка — DynamicResource из разметки возвращал «+ Добавить сотрудника»; сначала снимаем привязку к ресурсу.
        AddEmployeeButton.ClearValue(Button.ContentProperty);
        AddEmployeeButton.Content =Tr.T("Добавить сотрудника (до 3)", "Кызматкер кошуу (3кө чейин)", "Add an employee (up to 3)", "Personel ekle (3'e kadar)", "Xodim qo'shish (3 tagacha)");
        // 2026-12-11: живая проверка — подпись из ресурса («+ Добавить сотрудника») ставилась поверх уже после конструктора; ставим ещё раз, когда страница на экране.
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!Minimal)
                return;
            AddEmployeeButton.ClearValue(Button.ContentProperty);
            AddEmployeeButton.Content = Tr.T("Добавить сотрудника (до 3)", "Кызматкер кошуу (3кө чейин)", "Add an employee (up to 3)", "Personel ekle (3'e kadar)", "Xodim qo'shish (3 tagacha)");
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        // Подсказка, где остальное.
        if (AddEmployeeButton.Parent is Panel row && row.Parent is Panel page && !page.Children.OfType<TextBlock>().Any(t => t.Name == "MinimalStaffHint"))
        {
            var hint = new TextBlock
            {
                Name = "MinimalStaffHint", FontSize = 12, TextWrapping = TextWrapping.Wrap,
                // 2026-12-11: про коды доступа здесь больше не пишем — раздел доступов не куплен.
                Text = Tr.T("Роли и права сотрудников подключаются в Маркетплейсе — модуль «Сотрудники и доступы». Права ролей сейчас стандартные.",
                    "Кызматкерлердин ролдору жана укуктары Маркетплейсте туташтырылат — «Кызматкерлер жана жеткиликтүүлүк» модулу. Ролдордун укуктары азыр стандарттуу.",
                    "Staff roles and permissions are connected in the Marketplace — the “Staff and access” module. Role permissions are standard for now.",
                    "Personel rolleri ve yetkileri Marketplace'ten bağlanır — «Personel ve erişim» modülü. Rol yetkileri şimdilik standarttır.",
                    "Xodimlar rollari va huquqlari Marketpleysda ulanadi — «Xodimlar va ruxsatlar» moduli. Rol huquqlari hozircha standart."),
            };
            hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
            page.Children.Insert(page.Children.IndexOf(row) + 1, hint);
        }
    }

    /// <summary>2026-10-20, аудит программы владельца: подсказка «на сайте ещё N сотрудников» — только чтение, список не меняет.</summary>
    private async System.Threading.Tasks.Task ShowMissingSiteEmployeesAsync()
    {
        try
        {
            var authApi = AuthApi;
            if (authApi is null || !EmployeeAccessGate.ListBelongsToCurrentCompany())
                return;
            var employees = await authApi.GetEmployeesAsync();
            if (employees is null || LoadStatusPanel.IsVisible)
                return;
            var codes = UserPreferences.Instance.EmployeeAccessCodes.ToList();
            var missing = employees
                .Where(x => x.Id == null || codes.All(c => c.ServerId != x.Id))
                .Select(x => (x.FullName ?? x.Email ?? x.Phone ?? "").Trim())
                .Where(n => n.Length > 0 && codes.All(c => !string.Equals((c.Name ?? "").Trim(), n, System.StringComparison.OrdinalIgnoreCase)))
                .Distinct(System.StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (missing.Count == 0)
                return;
            var names = string.Join(", ", missing);
            ShowLoadStatus(Tr.T(
                    $"На сайте ещё сотрудников: {missing.Count} ({names}). Нажмите «Загрузить с сайта», чтобы добавить их сюда.",
                    $"Сайтта дагы кызматкерлер бар: {missing.Count} ({names}). Аларды бул жерге кошуу үчүн «Сайттан жүктөө» баскычын басыңыз.",
                    $"More employees on the website: {missing.Count} ({names}). Press “Load from website” to add them here.",
                    $"Sitede başka personel var: {missing.Count} ({names}). Buraya eklemek için «Siteden yükle»ye basın.",
                    $"Saytda yana xodimlar bor: {missing.Count} ({names}). Ularni bu yerga qo'shish uchun «Saytdan yuklash»ni bosing."),
                isError: false);
        }
        catch (System.Exception ex)
        {
            PosLogger.Log($"Сотрудники: проверка списка на сайте не удалась: {ex.Message}", "UI");
        }
    }

    private static IAuthApiService? AuthApi => App.AppHost?.Services.GetService<IAuthApiService>();

    private void EmployeeSearch_TextChanged(object? sender, TextChangedEventArgs e) => RefreshList();

    private void OnCloudApplied() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        RefreshIdleUi();
        RefreshList();
    });

    // ── 2026-11-08 (решение владельца «рабочее время сотрудника»): «Выход при бездействии, минут» ──────────────
    // Общая настройка магазина (UserPreferences.IdleLogoutMinutes → облако, SettingsCloudSync.CompanyKeys). По умолчанию 60, 0 — не выходить.
    // Действует только на кассиров с включённым «Рабочим временем» в карточке сотрудника; владельца/администратора и остальных не касается.

    private void RefreshIdleUi()
    {
        IdleTitle.Text = Tr.T("Выход при бездействии, минут", "Иштебей калганда чыгуу, мүнөт", "Sign out when idle, minutes", "Boşta çıkış, dakika", "Harakatsizlikda chiqish, daqiqa");
        IdleUnit.Text = Tr.T("мин (0 — не выходить)", "мүн (0 — чыкпоо)", "min (0 — never)", "dk (0 — çıkma)", "daq (0 — chiqmaslik)");
        IdleDesc.Text = Tr.T(
            "Только у кассиров с включённым «Рабочим временем» (карточка сотрудника): если они ничего не делают (мышь, клавиши, сканер) столько минут — касса выходит из аккаунта. Открытый чек сохраняется как отложенный, смена не закрывается. Не срабатывает во время оплаты, печати и открытого окна. За минуту касса предупредит. Значение по умолчанию — 60. Настройка общая для всех касс магазина.",
            "Иш убактысы күйгүзүлгөн кассирлер үчүн гана (кызматкердин картасы): алар ушунча мүнөт эч нерсе кылбаса (чычкан, баскычтар, сканер) — касса аккаунттан чыгат. Ачык чек калтырылган катары сакталат, смена жабылбайт. Төлөм, басып чыгаруу жана ачык терезе учурунда иштебейт. Бир мүнөт мурун касса эскертет. Демейки мааниси — 60. Жөндөө дүкөндүн бардык кассалары үчүн жалпы.",
            "Only for cashiers with “Working hours” turned on (employee card): if they do nothing (mouse, keys, scanner) for this many minutes, the till signs out. The open receipt is saved as held, the shift stays open. It does not fire during payment, printing or an open window. The till warns a minute before. Default is 60. The setting is shared by all tills of the shop.",
            "Yalnızca «Çalışma saatleri» açık kasiyerler için (personel kartı): bu kadar dakika hiçbir işlem yapmazlarsa (fare, tuş, tarayıcı) kasa hesaptan çıkar. Açık fiş bekletilen olarak saklanır, vardiya kapanmaz. Ödeme, yazdırma ve açık pencere sırasında çalışmaz. Kasa bir dakika önce uyarır. Varsayılan 60. Ayar mağazanın tüm kasaları için ortaktır.",
            "Faqat «Ish vaqti» yoqilgan kassirlar uchun (xodim kartasi): ular shuncha daqiqa hech narsa qilmasa (sichqoncha, tugmalar, skaner) — kassa akkauntdan chiqadi. Ochiq chek kechiktirilgan sifatida saqlanadi, smena yopilmaydi. To'lov, chop etish va ochiq oyna vaqtida ishlamaydi. Kassa bir daqiqa oldin ogohlantiradi. Standart qiymat — 60. Sozlama do'konning barcha kassalari uchun umumiy.");
        IdleMinutesBox.Text = WorkSchedule.IdleLogoutMinutes().ToString(System.Globalization.CultureInfo.InvariantCulture);
        IdleError.IsVisible = false;
    }

    private void IdleMinutes_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter)
            SaveIdleMinutes();
    }

    private void IdleMinutes_LostFocus(object? sender, RoutedEventArgs e) => SaveIdleMinutes();

    private void SaveIdleMinutes()
    {
        var prefs = UserPreferences.Instance;
        var raw = (IdleMinutesBox.Text ?? "").Trim();
        if (!int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minutes)
            || minutes < 0 || minutes > WorkSchedule.MaxIdleMinutes)
        {
            IdleError.Text = Tr.T($"Введите целое число минут от 0 до {WorkSchedule.MaxIdleMinutes}.", $"0дөн {WorkSchedule.MaxIdleMinutes}ге чейин бүтүн мүнөт санын киргизиңиз.",
                $"Enter a whole number of minutes from 0 to {WorkSchedule.MaxIdleMinutes}.", $"0 ile {WorkSchedule.MaxIdleMinutes} arasında tam dakika girin.",
                $"0 dan {WorkSchedule.MaxIdleMinutes} gacha butun daqiqa kiriting.");
            IdleError.IsVisible = true;
            IdleMinutesBox.Text = WorkSchedule.IdleLogoutMinutes().ToString(System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        IdleError.IsVisible = false;
        IdleMinutesBox.Text = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (WorkSchedule.IdleLogoutMinutes() == minutes)
            return; // значение не изменилось (в том числе «60» при «не меняли») — зря не пишем и в облако не шлём
        prefs.IdleLogoutMinutes = minutes;
        prefs.SaveToDisk();
        PosLogger.Log($"Рабочее время: выход при бездействии — {minutes} мин.", "STAFF");
    }

    private void RefreshList()
    {
        EmployeeListPanel.Children.Clear();
        // 2026-10-18, 7-й круг (3b): пока список другой компании — добавлять в него нельзя (ушло бы не туда).
        var ownList = EmployeeAccessGate.ListBelongsToCurrentCompany();
        var waitTip = ownList
            ? null
            : Tr.T("Подождите загрузки сотрудников этого магазина с сервера.",
                "Бул дүкөндүн кызматкерлери серверден жүктөлгүчө күтө туруңуз.",
                "Wait until this store's employees are loaded from the server.",
                "Bu mağazanın personeli sunucudan yüklenene kadar bekleyin.",
                "Bu do'kon xodimlari serverdan yuklanguncha kuting.");
        AddEmployeeButton.IsEnabled = ownList;
        LoadFromWebButton.IsEnabled = ownList;
        ToolTip.SetTip(AddEmployeeButton, waitTip);
        ToolTip.SetTip(LoadFromWebButton, waitTip);
        // 2026-10-18, 6-й круг (П.3): список другой компании (вход в другой магазин на этом ПК) не показываем, пока не
        // пришло облако этой компании.
        if (!ownList)
        {
            EmployeeListPanel.Children.Add(new TextBlock
            {
                Text = Tr.T("Загрузка сотрудников этого магазина с сервера… Сотрудники других магазинов скрыты.",
                    "Бул дүкөндүн кызматкерлери серверден жүктөлүүдө… Башка дүкөндөрдүн кызматкерлери жашырылган.",
                    "Loading this store's employees from the server… Employees of other stores are hidden.",
                    "Bu mağazanın personeli sunucudan yükleniyor… Diğer mağazaların personeli gizlendi.",
                    "Bu do'kon xodimlari serverdan yuklanmoqda… Boshqa do'konlar xodimlari yashirilgan."),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.Gray,
            });
            return;
        }
        var needle = (EmployeeSearchBox.Text ?? "").Trim();
        foreach (var employee in UserPreferences.Instance.EmployeeAccessCodes.ToList())
        {
            // 2026-10-28: поиск по имени, почте и телефону (телефон — из последнего списка с сервера).
            if (needle.Length > 0)
            {
                var info = EmployeeDirectory.TryGet(employee.ServerId);
                var hay = $"{employee.Name} {employee.Email} {info?.Phone} {info?.RoleName}";
                if (!SearchMatch.Matches(needle, hay)) // 2026-10-29: единый поиск (слова в любом порядке, раскладка)
                    continue;
            }
            EmployeeListPanel.Children.Add(BuildEmployeeRow(employee));
        }
        // 2026-10-19, этап О7: пустой список — подсказка, что делать (раньше было пусто между кнопками и «Сохранить»).
        if (EmployeeListPanel.Children.Count == 0)
        {
            var empty = new Border
            {
                Classes = { "SettingsCard" },
                Padding = new Avalonia.Thickness(16, 14),
                Child = new TextBlock
                {
                    Text = Tr.T("Сотрудников пока нет. Нажмите «Загрузить с сайта» — придут сотрудники из NurCRM, или «+ Добавить сотрудника».",
                        "Азырынча кызматкерлер жок. «Сайттан жүктөө» баскычын басыңыз — NurCRM кызматкерлери келет, же «+ Кызматкер кошуу».",
                        "No employees yet. Press “Load from website” to get employees from NurCRM, or “+ Add employee”.",
                        "Henüz personel yok. NurCRM personelini almak için «Siteden yükle»ye veya «+ Personel ekle»ye basın.",
                        "Hozircha xodimlar yo'q. NurCRM xodimlarini olish uchun «Saytdan yuklash»ni yoki «+ Xodim qo'shish»ni bosing."),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                },
            };
            ((TextBlock)empty.Child).Bind(TextBlock.ForegroundProperty, ((TextBlock)empty.Child).GetResourceObservable("BrushTextSoft"));
            EmployeeListPanel.Children.Add(empty);
        }
    }

    /// <summary>2026-09-08: список показывает только имя + сколько кодов уже заполнено —
    /// подробности (сами коды, удаление) открываются по клику в EmployeeDetailDialog, а не
    /// разворачиваются прямо в списке (по просьбе владельца — раньше все карточки были
    /// развёрнуты сразу).</summary>
    /// <summary>2026-10-22 (аудит 1.17.59, П-Г): эта карточка — владелец/админ, который сейчас в программе (по id на сайте,
    /// по почте или по имени). Коды ему не нужны, поэтому «действия под кодом закрыты» про него не пишем.</summary>
    private static bool IsSignedInOwnerRow(EmployeeAccessCode employee)
    {
        var auth = AuthApi;
        if (!(auth is not null && PermissionService.IsOwnerOrAdmin(auth.UserPayload))) // 2026-11-05: --owner прав не даёт
            return false;
        var id = NurMarketKassa.PosApp.CurrentUserId;
        if (!string.IsNullOrWhiteSpace(id) && string.Equals(employee.ServerId, id, System.StringComparison.OrdinalIgnoreCase))
            return true;
        var name = NurMarketKassa.PosApp.CurrentUserDisplayName;
        return !string.IsNullOrWhiteSpace(name) && string.Equals((employee.Name ?? "").Trim(), name.Trim(), System.StringComparison.OrdinalIgnoreCase);
    }

    private Control BuildEmployeeRow(EmployeeAccessCode employee)
    {
        // 2026-10-18: коды хранятся хэшем — считаем по EmployeeAccessGate.
        var filledCount = EmployeeAccessGate.CountCodes(employee);

        var nameText = new TextBlock
        {
            Text = employee.Name.Length > 0 ? employee.Name : Tr.T("(без имени)", "(аты жок)", "(no name)", "(isimsiz)", "(ismsiz)"),
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
        };
        // 2026-10-18, решение владельца: код короче 6 цифр (задан до правила) — пометка у карточки.
        var shortNote = EmployeeAccessGate.HasShortCode(employee)
            ? Tr.T(" · короткий код — замените на 6 цифр", " · кыска код — 6 цифрага алмаштырыңыз", " · short code — replace with 6 digits",
                " · kısa kod — 6 haneli ile değiştirin", " · qisqa kod — 6 raqamga almashtiring")
            : "";
        // 2026-10-28: роль и телефон из последнего списка с сервера (если он уже загружен).
        var serverInfo = EmployeeDirectory.TryGet(employee.ServerId);
        var infoLine = string.Join(" · ", new[] { serverInfo?.RoleName, serverInfo?.Phone }.Where(x => !string.IsNullOrWhiteSpace(x)));
        // 2026-12-11 (схема «Старт»): раздел доступов не куплен — строки про личные коды в списке нет (остаются роль, телефон, рабочее время).
        var codesLine = Minimal ? "" : (filledCount == 0
                ? (IsSignedInOwnerRow(employee)
                    // 2026-10-22 (аудит 1.17.59, П-Г): у владельца/админа, который сейчас в кассе, кодов нет и не нужно —
                    // он работает без кода; надпись «действия закрыты» его пугала.
                    ? Tr.T("Владелец — работает без личного кода", "Ээси — жеке кодсуз иштейт", "Owner — works without a personal code",
                        "Sahibi — kişisel kod olmadan çalışır", "Egasi — shaxsiy kodsiz ishlaydi")
                    : Tr.T("Личных кодов нет — действия под кодом ему закрыты", "Жеке коддор жок — код менен аракеттер жабык",
                        "No personal codes — code-protected actions are closed", "Kişisel kod yok — kodlu işlemler kapalı",
                        "Shaxsiy kodlar yo'q — kod bilan amallar yopiq"))
                : Tr.T($"Личные коды: {filledCount} из {EmployeeAccessGate.ActionCount}", $"Жеке коддор: {filledCount} / {EmployeeAccessGate.ActionCount}",
                    $"Personal codes: {filledCount} of {EmployeeAccessGate.ActionCount}", $"Kişisel kodlar: {filledCount} / {EmployeeAccessGate.ActionCount}",
                    $"Shaxsiy kodlar: {filledCount} / {EmployeeAccessGate.ActionCount}")) + shortNote;
        var extraLines = (infoLine.Length > 0 ? "\n" + infoLine : "")
            // 2026-11-08: рабочее время кассира (если ограничение включено) — строкой в списке.
            + (WorkSchedule.RuleOf(employee) is { } workRule ? "\n" + WorkSchedule.HoursLine(workRule) : "");
        var subtitleText = new TextBlock
        {
            // 2026-10-18: кодов теперь пять (+ приём оплаты долга) — число берётся из EmployeeAccessGate.
            // 2026-10-19, этап О7: простыми словами, цвет — из темы (в тёмной читается).
            Text = codesLine.Length > 0 ? codesLine + extraLines : extraLines.TrimStart('\n'),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        subtitleText.Bind(TextBlock.ForegroundProperty, subtitleText.GetResourceObservable("BrushTextSoft"));

        var textPanel = new StackPanel { Spacing = 2 };
        textPanel.Children.Add(nameText);
        textPanel.Children.Add(subtitleText);

        var chevron = new TextBlock { Text = "›", FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        chevron.Bind(TextBlock.ForegroundProperty, chevron.GetResourceObservable("BrushTextSoft"));

        var cardContent = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(textPanel, 0);
        Grid.SetColumn(chevron, 1);
        cardContent.Children.Add(textPanel);
        cardContent.Children.Add(chevron);

        var cardButton = new Button
        {
            Content = cardContent,
            Classes = { "SettingsCard" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Avalonia.Thickness(16, 10),
        };
        AutomationProperties.SetName(cardButton, nameText.Text);

        cardButton.Click += (_, _) =>
        {
            async System.Threading.Tasks.Task DeleteOnServer()
            {
                var authApi = AuthApi ?? throw new System.InvalidOperationException("API недоступен.");
                // 2026-10-28, аудит: нельзя удалить самого себя (вошедшего) и владельца — иначе магазин остаётся без входа.
                var me = NurMarketKassa.PosApp.CurrentUserId;
                if (!string.IsNullOrWhiteSpace(me) && string.Equals(employee.ServerId, me, System.StringComparison.OrdinalIgnoreCase))
                    throw new ApiException(Tr.T("Нельзя удалить сотрудника, под которым вы сейчас вошли.", "Азыр кирген кызматкериңизди өчүрүүгө болбойт.",
                        "You cannot delete the employee you are signed in as.", "Şu anda giriş yaptığınız personeli silemezsiniz.", "Hozir kirgan xodimingizni o'chirib bo'lmaydi."), 409);
                // 2026-11-02 (аудит №2, В-10): справочник сотрудников не загружен (нет связи/ошибка) — роль неизвестна, владельца не отличить: отказ, а не молчаливый пропуск проверки.
                if (EmployeeDirectory.TryGet(employee.ServerId) is null)
                    throw new ApiException(Tr.T("Справочник сотрудников не загружен — обновите список и повторите.", "Кызматкерлер тизмеси жүктөлгөн жок — тизмени жаңыртып, кайталаңыз.",
                        "The employee directory is not loaded — refresh the list and try again.", "Personel dizini yüklenmedi — listeyi yenileyip tekrar deneyin.", "Xodimlar ro'yxati yuklanmagan — ro'yxatni yangilab, qayta urinib ko'ring."), 409);
                if (string.Equals(EmployeeDirectory.TryGet(employee.ServerId)?.RoleCode, "owner", System.StringComparison.OrdinalIgnoreCase))
                    throw new ApiException(Tr.T("Владельца магазина удалить нельзя.", "Дүкөндүн ээсин өчүрүүгө болбойт.", "The store owner cannot be deleted.",
                        "Mağaza sahibi silinemez.", "Do'kon egasini o'chirib bo'lmaydi."), 409);
                try
                {
                    await authApi.DeleteEmployeeAsync(employee.ServerId!);
                }
                catch (ApiException ex) when (ex.StatusCode is 400 or 403 or 404 or 429 or >= 500 || EmployeeApiMessages.IsKnownConflict(ex)) // 2026-12-05: 409 last_admin / open_shift
                {
                    throw new ApiException(EmployeeApiMessages.Describe(ex), ex.StatusCode, ex.Payload);
                }
                ConsultantDirectory.Forget();
            }

            // 2026-10-18, повторное ревью: правка карточки повышает версию списка (облако не вернёт старое).
            static string CardState(EmployeeAccessCode e) =>
                System.Text.Json.JsonSerializer.Serialize(EmployeeAccessGate.ToCloudSecure(new[] { e }));
            var before = CardState(employee);
            var dialog = new EmployeeDetailDialog(employee, employee.ServerId != null ? DeleteOnServer : null);
            var owner = TopLevel.GetTopLevel(this) as Window;
            PosDialogHost.Show(dialog, owner);
            // 2026-10-18, ревью безопасности: набранные в карточке коды — сразу в хэш (на UI-потоке, карточка закрыта).
            var typedCodes = EmployeeAccessGate.SecureStoredCodes(new List<EmployeeAccessCode> { employee });

            // 2026-10-18, 6-й круг (П.6): пока карточка была открыта, облако могло заменить объекты списка — удаляем
            // по ссылке, иначе по id на сайте / email / имени; версию повышаем, только если реально удалено.
            var removed = false;
            if (dialog.DeleteRequested)
            {
                var list = UserPreferences.Instance.EmployeeAccessCodes;
                var target = list.FirstOrDefault(x => ReferenceEquals(x, employee))
                             ?? (employee.ServerId != null ? list.FirstOrDefault(x => x.ServerId == employee.ServerId) : null)
                             ?? (!string.IsNullOrWhiteSpace(employee.Email)
                                 ? list.FirstOrDefault(x => string.Equals(x.Email, employee.Email, System.StringComparison.OrdinalIgnoreCase))
                                 : null)
                             ?? (employee.ServerId == null && string.IsNullOrWhiteSpace(employee.Email)
                                 // 7-й круг (3c): по имени — только если такое имя в списке одно
                                 ? (list.Where(x => x.ServerId == null && string.Equals((x.Name ?? "").Trim(), (employee.Name ?? "").Trim(), System.StringComparison.OrdinalIgnoreCase)).ToList()
                                     is { Count: 1 } byName ? byName[0] : null)
                                 : null);
                removed = target != null && list.Remove(target);
            }
            if (removed || (!dialog.DeleteRequested && (typedCodes || CardState(employee) != before)))
                EmployeeAccessGate.MarkCodesChanged();

            RefreshList();
        };

        // 2026-09-21, по просьбе владельца ("клик по сотруднику открывал редактор доступов, как
        // на сайте"): отдельная кнопка-замочек РЯДОМ с карточкой (не ВНУТРИ неё — Button внутри
        // Button в Avalonia не изолирует клик надёжно: нажатие на вложенную кнопку срабатывало
        // ещё и как клик по всей карточке, открывая старый диалог с PIN-кодами вместо нового
        // редактора доступов, живой баг с фото от владельца). Здесь оба — соседние элементы
        // одного и того же внешнего Grid, а не один внутри другого. Доступна только для
        // сотрудников, реально созданных на сервере (ServerId задан).
        var outer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(cardButton, 0);
        outer.Children.Add(cardButton);

        if (Minimal)
        {
            // 2026-12-11: без модуля «Сотрудники и доступы» — без кнопок «Доступы» и «Данные» (права роли стандартные).
        }
        else if (employee.ServerId != null)
        {
            // 2026-10-19, этап О7: подпись «Доступы» вместо одного значка-замка (было непонятно, что это).
            var accessText = Tr.T("Доступы", "Укуктар", "Permissions", "Erişimler", "Huquqlar");
            var accessButton = new Button
            {
                Content = accessText,
                Classes = { "SettingsCard" },
                FontSize = 13,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Avalonia.Thickness(8, 0, 0, 0),
                Padding = new Avalonia.Thickness(16, 0),
            };
            ToolTip.SetTip(accessButton, Tr.T("Что сотруднику можно делать в кассе и на сайте", "Кызматкерге кассада жана сайтта эмне кылууга болот",
                "What the employee may do in the till and on the website", "Personelin kasada ve sitede neler yapabileceği",
                "Xodim kassada va saytda nima qila oladi"));
            AutomationProperties.SetName(accessButton, accessText + ": " + nameText.Text);
            accessButton.Click += (_, _) => _ = OpenAccessEditorAsync(employee);
            // 2026-10-28: «Данные» — имя, телефон, номер, роль сотрудника (PATCH только изменённых полей).
            var dataText = Tr.T("Данные", "Маалымат", "Details", "Bilgiler", "Ma'lumot");
            var dataButton = new Button
            {
                Content = dataText,
                Classes = { "SettingsCard" },
                FontSize = 13,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Avalonia.Thickness(8, 0, 0, 0),
                Padding = new Avalonia.Thickness(16, 0),
            };
            AutomationProperties.SetName(dataButton, dataText + ": " + nameText.Text);
            dataButton.Click += (_, _) => _ = OpenDataEditorAsync(employee);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            // 2026-11-27 (вход кассира по QR): «QR для входа» — только в программе владельца (выпуск/отзыв бейджа, картинка для печати).
            if (AppMode.IsOwner)
            {
                var qrText = Tr.T("QR для входа", "Кирүү үчүн QR", "Sign-in QR", "Giriş QR'ı", "Kirish uchun QR");
                var qrButton = new Button
                {
                    Content = qrText,
                    Classes = { "SettingsCard" },
                    FontSize = 13,
                    FontWeight = Avalonia.Media.FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Margin = new Avalonia.Thickness(8, 0, 0, 0),
                    Padding = new Avalonia.Thickness(16, 0),
                };
                ToolTip.SetTip(qrButton, Tr.T("QR-бейдж: кассир подносит его к сканеру — касса открывается от его имени", "QR-бейдж: кассир аны сканерге жакындатат — касса анын атынан ачылат",
                    "QR badge: the cashier scans it — the till opens in their name", "QR rozet: kasiyer okutur — kasa onun adına açılır", "QR-beydj: kassir uni skanerlaydi — kassa uning nomidan ochiladi"));
                AutomationProperties.SetName(qrButton, qrText + ": " + nameText.Text);
                var serverId = employee.ServerId;
                qrButton.Click += (_, _) =>
                {
                    var w = new CashierBadgeWindow(serverId, employee.Name, employee.Email ?? EmployeeDirectory.TryGet(serverId)?.Email);
                    _ = PosDialogHost.ShowAsync(w, TopLevel.GetTopLevel(this) as Window);
                };
                buttons.Children.Add(qrButton);
            }
            buttons.Children.Add(dataButton);
            buttons.Children.Add(accessButton);
            Grid.SetColumn(buttons, 1);
            outer.Children.Add(buttons);
        }
        else
        {
            // 2026-10-21 (пакет 6, п. 64): у сотрудника только этой кассы (нет на сайте) — та же кнопка, но неактивная и с
            // пояснением: правый край списка ровный, и видно, почему доступы не открываются.
            var accessText = Tr.T("Доступы", "Укуктар", "Permissions", "Erişimler", "Huquqlar");
            var placeholder = new Button
            {
                Content = accessText,
                Classes = { "SettingsCard" },
                FontSize = 13,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Avalonia.Thickness(8, 0, 0, 0),
                Padding = new Avalonia.Thickness(16, 0),
                IsEnabled = false,
            };
            var why = Tr.T("Доступы — у сотрудников с сайта: нажмите «Загрузить с сайта»", "Укуктар — сайттагы кызматкерлерде: «Сайттан жүктөө» басыңыз",
                "Permissions are for employees from the website: press “Load from website”", "Erişimler siteden gelen personel içindir: «Siteden yükle»ye basın",
                "Huquqlar — saytdagi xodimlarda: «Saytdan yuklash»ni bosing");
            ToolTip.SetTip(placeholder, why);
            ToolTip.SetShowOnDisabled(placeholder, true);
            AutomationProperties.SetName(placeholder, accessText + ": " + why);
            Grid.SetColumn(placeholder, 1);
            outer.Children.Add(placeholder);
        }

        return outer;
    }

    /// <summary>Подгружает актуальные доступы сотрудника перед показом редактора — локальная
    /// запись EmployeeAccessCode их не хранит (только ServerId/имя/PIN-коды), поэтому свежий
    /// список запрашивается заново и сотрудник находится по ServerId (тот же приём, что уже
    /// используется в DeleteEmployeeAsync для проверки "правда ли удалилось").</summary>
    private async System.Threading.Tasks.Task OpenAccessEditorAsync(EmployeeAccessCode employee)
    {
        var authApi = AuthApi;
        if (authApi is null || employee.ServerId is null)
            return;

        var owner = TopLevel.GetTopLevel(this) as Window;
        List<EmployeeInfoDto>? employees;
        try
        {
            // 2026-11-03 (С-06/С-15, аудит «зависание при медленном сервере»): не дольше 8 с, а таймаут/«медленно» — понятная строка, не потерянная ошибка.
            employees = await ServerAnswerWait.ForegroundAsync("users/employees", t => authApi.GetEmployeesAsync(t));
        }
        catch (Exception ex) when (ex is ApiException or ServerNotAnsweringException or OperationCanceledException or System.Net.Http.HttpRequestException)
        {
            ShowLoadStatus(ServerOutageMonitor.FriendlyError(ex), isError: true);
            return;
        }

        var match = employees?.FirstOrDefault(e => e.Id == employee.ServerId);
        if (match is null)
        {
            ShowLoadStatus(
                Tr.T("Не удалось загрузить текущие доступы сотрудника с сервера.",
                    "Кызматкердин учурдагы укуктарын серверден жүктөө мүмкүн болгон жок.",
                    "Couldn't load the employee's current permissions from the server.",
                    "Personelin mevcut erişimleri sunucudan yüklenemedi.",
                    "Xodimning joriy huquqlarini serverdan yuklab bo'lmadi."),
                isError: true);
            return;
        }

        // 2026-11-19 (п. 3 владельца): окно само отправляет доступы и показывает «Сохраняю…» / «Сохранены ✓» / ошибку с «Повторить»; PATCH и побочные действия — прежние.
        // 2026-12-07: раздел новых прав — только если сервер прислал их у сотрудника и отдал каталог (старый сервер — окно как раньше).
        var funcRights = EmployeeFuncRightsSection.HasNewRights(match.CanFlags) && await FuncRights.LoadCatalogAsync().ConfigureAwait(true) is { } catalog
            ? EmployeeFuncRightsSection.Create(catalog, match.CanFlags)
            : null;
        var dialog = new EmployeeAccessDialog(employee.Name, match.Access, async flags =>
        {
            // 2026-10-28: на сервер уходят только флаги, которые владелец изменил в окне (раньше - все 23: правка
            // с другого устройства затиралась старым значением).
            var changed = flags.ChangedFields(match.Access).ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
            foreach (var kv in funcRights?.Changes ?? new Dictionary<string, object?>()) // 2026-12-07: новые права — тем же PATCH; null = «как раньше»
                changed[kv.Key] = kv.Value;
            if (changed.Count == 0)
                return;
            await authApi.PatchEmployeeAsync(employee.ServerId, changed);
            ConsultantDirectory.Forget();
            // 2026-11-11 (доступы «с сайта»): касса сотрудника в этой сети перечитает его доступы сейчас, а не через свой такт (~90 с).
            SyncCenter.NoteLocalChange("access");
        }, funcRights);
        PosDialogHost.Show(dialog, owner);
        if (!dialog.Saved)
            return;
        ShowLoadStatus(
            Tr.T($"Доступы «{employee.Name}» обновлены.", $"«{employee.Name}» укуктары жаңыртылды.",
                $"Permissions for “{employee.Name}” updated.", $"«{employee.Name}» için erişimler güncellendi.",
                $"«{employee.Name}» huquqlari yangilandi."),
            isError: false);
    }

    /// <summary>2026-10-28: «Данные сотрудника» - свежая карточка с сервера, форма, PATCH только изменённых полей.</summary>
    private async System.Threading.Tasks.Task OpenDataEditorAsync(EmployeeAccessCode employee)
    {
        var authApi = AuthApi;
        if (authApi is null || employee.ServerId is null)
            return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        EmployeeInfoDto? match;
        try
        {
            // 2026-11-03 (С-06/С-15): не дольше 8 с, таймаут — понятная строка.
            match = (await ServerAnswerWait.ForegroundAsync("users/employees", t => authApi.GetEmployeesAsync(t)))?.FirstOrDefault(e => e.Id == employee.ServerId);
        }
        catch (ApiException ex)
        {
            ShowLoadStatus(EmployeeApiMessages.Describe(ex), isError: true);
            return;
        }
        catch (Exception ex) when (ex is ServerNotAnsweringException or OperationCanceledException or System.Net.Http.HttpRequestException)
        {
            ShowLoadStatus(ServerOutageMonitor.FriendlyError(ex), isError: true);
            return;
        }
        if (match is null)
        {
            ShowLoadStatus(EmployeeApiMessages.Describe(new ApiException("", 404)), isError: true);
            return;
        }

        var dialog = new EditEmployeeDialog(match, _roles);
        if (PosDialogHost.Show(dialog, owner) != true)
            return;
        if (dialog.Changes.Count == 0)
        {
            ShowLoadStatus(Tr.T("Данные не менялись.", "Маалымат өзгөргөн жок.", "Nothing changed.", "Bilgiler değişmedi.", "Ma'lumot o'zgarmadi."), isError: false);
            return;
        }

        try
        {
            var updated = await authApi.PatchEmployeeAsync(employee.ServerId, dialog.Changes);
            // Имя в списке кассы - по ответу сервера (или по новым имени и фамилии).
            var newName = updated?.FullName;
            if (string.IsNullOrWhiteSpace(newName) && (dialog.Changes.ContainsKey("first_name") || dialog.Changes.ContainsKey("last_name")))
                newName = $"{dialog.Changes.GetValueOrDefault("first_name") ?? match.FirstName} {dialog.Changes.GetValueOrDefault("last_name") ?? match.LastName}".Trim();
            if (!string.IsNullOrWhiteSpace(newName) && newName != employee.Name)
            {
                employee.Name = newName;
                EmployeeAccessGate.MarkCodesChanged();
                UserPreferences.Instance.SaveToDisk();
            }
            ConsultantDirectory.Forget();
            RefreshList();
            ShowLoadStatus(Tr.T($"Данные «{employee.Name}» обновлены.", $"«{employee.Name}» маалыматы жаңыртылды.", $"Details of “{employee.Name}” updated.",
                $"«{employee.Name}» bilgileri güncellendi.", $"«{employee.Name}» ma'lumotlari yangilandi."), isError: false);
        }
        catch (ApiException ex)
        {
            ShowLoadStatus(EmployeeApiMessages.Describe(ex), isError: true);
            if (StartStaffLimit.IsServerLimit(ex, out _)) // 2026-12-11 (ответ Умара 11.12): смена роли упёрлась в лимит «Старта» — понятное окно
                await PosAlertDialog.ShowAsync(owner, StartStaffLimit.LimitTitle, StartStaffLimit.ServerLimitText(), PosAlertKind.Warning);
        }
    }

    /// <summary>2026-09-08: создание сотрудника теперь идёт через сервер (форма "Новый
    /// сотрудник" на сайте требует Email/Имя/Фамилию/Роль) — локальная запись без ServerId
    /// добавляется только после успешного ответа сервера, чтобы не плодить "призрачных"
    /// сотрудников, которых нет на сайте.</summary>
    private async void AddEmployee_Click(object? sender, RoutedEventArgs e)
    {
        if (_roles.Count == 0)
        {
            ShowLoadStatus(
                Tr.T(
                    "Сначала создайте хотя бы одну роль (кнопка «+ Добавить роль» выше) — сервер требует роль для нового сотрудника.",
                    "Адегенде кеминде бир роль түзүңүз (жогорудагы «+ Роль кошуу» баскычы) — сервер жаңы кызматкер үчүн роль талап кылат.",
                    "First create at least one role (the “+ Add role” button above) — the server requires a role for a new employee.",
                    "Önce en az bir rol oluşturun (yukarıdaki «+ Rol ekle» düğmesi) — sunucu yeni personel için rol gerektirir.",
                    "Avval kamida bitta rol yarating (yuqoridagi «+ Rol qo'shish» tugmasi) — server yangi xodim uchun rol talab qiladi."),
                isError: true);
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        // 2026-12-11: лимит «Старта» (3 человека: владелец, администратор, кассир) — понятное окно до формы, а не сырая ошибка сервера.
        var existingRoles = StartStaffLimit.Applies ? await ExistingRoleNamesAsync() : new List<string?>();
        if (StartStaffLimit.Check(existingRoles, null) == StartStaffLimit.Verdict.LimitReached)
        {
            await PosAlertDialog.ShowAsync(owner, StartStaffLimit.LimitTitle, StartStaffLimit.LimitText(StartStaffLimit.Verdict.LimitReached), PosAlertKind.Warning);
            return;
        }
        var dialog = new AddEmployeeDialog(_roles, simple: Minimal);
        var confirmed = PosDialogHost.Show(dialog, owner);
        if (confirmed != true)
            return;
        var chosenRole = _roles.FirstOrDefault(r => r.Id == dialog.RoleId)?.Name;
        if (StartStaffLimit.Check(existingRoles, chosenRole) is { } verdict && verdict != StartStaffLimit.Verdict.Allowed)
        {
            await PosAlertDialog.ShowAsync(owner, StartStaffLimit.LimitTitle, StartStaffLimit.LimitText(verdict), PosAlertKind.Warning);
            return;
        }

        AddEmployeeButton.IsEnabled = false;
        try
        {
            var authApi = AuthApi;
            if (authApi is null)
                return;

            var extra = new Dictionary<string, object?>();
            if (dialog.Phone.Length > 0)
                extra["phone_number"] = dialog.Phone;
            if (dialog.TrackNumber.Length > 0)
                extra["track_number"] = dialog.TrackNumber;
            var created = await authApi.CreateEmployeeWithExtrasAsync(dialog.Email, dialog.FirstName, dialog.LastName, dialog.RoleId, dialog.AccessFlags, extra);
            ConsultantDirectory.Forget();
            var name = created?.FullName ?? $"{dialog.FirstName} {dialog.LastName}".Trim();
            UserPreferences.Instance.EmployeeAccessCodes.Add(new EmployeeAccessCode
            {
                Name = name,
                ServerId = created?.Id,
                Email = created?.Email ?? dialog.Email,
            });
            EmployeeAccessGate.MarkCodesChanged(); // 2026-10-18: версия списка для облака
            // 2026-10-18, аудит: пароль сотрудника больше не сохраняется (раньше уходил и в общие настройки
            // компании в облаке, которые читает любой сотрудник) — его показывают один раз в окне ниже.
            UserPreferences.Instance.SaveToDisk();
            RefreshList();

            if (!string.IsNullOrWhiteSpace(created?.Password))
                // 2026-12-04 (1.18.2, задача 6): в том же окне — «Памятка входа» (печать/PDF, QR-бейдж)
                PosDialogHost.Show(new EmployeeCredentialsDialog(created.Email ?? dialog.Email, created.Password, name,
                    _roles.FirstOrDefault(r => r.Id == dialog.RoleId)?.Name ?? "", created.Id), owner);

            ShowLoadStatus(
                Minimal // 2026-12-11: раздел доступов не куплен — про коды не говорим
                ? Tr.T(
                    $"Сотрудник «{name}» создан на сервере.",
                    $"«{name}» кызматкери серверде түзүлдү.",
                    $"Employee “{name}” created on the server.",
                    $"Personel «{name}» sunucuda oluşturuldu.",
                    $"«{name}» xodimi serverda yaratildi.")
                : Tr.T(
                    $"Сотрудник «{name}» создан на сервере. Впишите ему коды доступа и нажмите «Сохранить».",
                    $"«{name}» кызматкери серверде түзүлдү. Ага кирүү коддорун жазып, «Сактоо» баскычын басыңыз.",
                    $"Employee “{name}” created on the server. Enter their access codes and click “Save”.",
                    $"Personel «{name}» sunucuda oluşturuldu. Erişim kodlarını girip «Kaydet»e basın.",
                    $"«{name}» xodimi serverda yaratildi. Uning kirish kodlarini kiriting va «Saqlash»ni bosing."),
                isError: false);
        }
        catch (System.Exception ex) when (StartStaffLimit.IsServerLimit(ex, out _))
        {
            // 2026-12-11 (ответ Умара 11.12): сервер ответил employee_limit_reached — понятное окно вместо строки ошибки.
            ShowLoadStatus(StartStaffLimit.ServerLimitText(), isError: true);
            await PosAlertDialog.ShowAsync(owner, StartStaffLimit.LimitTitle, StartStaffLimit.ServerLimitText(), PosAlertKind.Warning);
        }
        catch (System.Exception ex)
        {
            ShowLoadStatus(
                Tr.T(
                    $"Не удалось создать сотрудника на сервере: {EmployeeApiMessages.Describe(ex)}",
                    $"Кызматкерди серверде түзүү мүмкүн болгон жок: {EmployeeApiMessages.Describe(ex)}",
                    $"Couldn't create the employee on the server: {EmployeeApiMessages.Describe(ex)}",
                    $"Personel sunucuda oluşturulamadı: {EmployeeApiMessages.Describe(ex)}",
                    $"Xodimni serverda yaratib bo'lmadi: {EmployeeApiMessages.Describe(ex)}"),
                isError: true);
        }
        finally
        {
            AddEmployeeButton.IsEnabled = EmployeeAccessGate.ListBelongsToCurrentCompany(); // 2026-10-18: см. RefreshList
        }
    }

    /// <summary>2026-12-11: роли уже заведённых сотрудников — с сервера, а нет ответа — по последнему списку кассы. Нужна для лимита «Старта» (<see cref="StartStaffLimit"/>).</summary>
    private static async System.Threading.Tasks.Task<List<string?>> ExistingRoleNamesAsync()
    {
        try
        {
            if (AuthApi is { } api && await api.GetEmployeesAsync() is { } fromServer)
                // 2026-12-13 (аудит 13.12, С-9): владельца определяем по id, а не по названию роли. Н-4: id — из записи с системной ролью owner, потом из данных компании, потом вошедший (раньше — только вошедший владелец).
                return StartStaffLimit.RoleNames(fromServer.Select(x => ((string?)x.Id, (string?)x.RoleName)),
                    StartStaffLimit.ResolveOwnerId(StartStaffLimit.OwnerIdInStaff(fromServer.Select(x => ((string?)x.Id, (string?)x.RoleCode)))));
        }
        catch (System.Exception ex) when (ex is not System.OutOfMemoryException)
        {
            PosLogger.Log($"Сотрудники: список для проверки лимита не получен ({ex.Message}), берём локальный.", "WARNING");
        }
        return StartStaffLimit.RoleNames(UserPreferences.Instance.EmployeeAccessCodes.Select(x => ((string?)x.ServerId, (string?)EmployeeDirectory.TryGet(x.ServerId)?.RoleName)));
    }

    /// <summary>2026-09-08: подтягивает реальных сотрудников компании с app.nurcrm.kg (раздел
    /// "Сотрудники" на сайте), чтобы владелец не вводил имена вручную. Точный API-эндпоинт не
    /// подтверждён (см. NurMarketApiClient.GetEmployeesAsync) — если сервер ответит не так, как
    /// ожидалось, покажем понятную ошибку вместо тихого "ничего не произошло".</summary>
    private async void LoadFromWeb_Click(object? sender, RoutedEventArgs e)
    {
        LoadFromWebButton.IsEnabled = false;
        LoadStatusPanel.IsVisible = false;
        try
        {
            var authApi = AuthApi;
            if (authApi is null)
                return;

            var employees = await authApi.GetEmployeesAsync();
            if (employees is null)
            {
                ShowLoadStatus(
                    Tr.T(
                        "Не удалось получить список сотрудников с сайта — сервер не ответил ожидаемыми данными. Обратитесь в поддержку.",
                        "Сайттан кызматкерлердин тизмесин алуу мүмкүн болгон жок — сервер күтүлгөн маалыматты кайтарган жок. Колдоо кызматына кайрылыңыз.",
                        "Couldn't load the employee list from the website — the server didn't return the expected data. Contact support.",
                        "Web sitesinden personel listesi alınamadı — sunucu beklenen verileri döndürmedi. Destek ekibine başvurun.",
                        "Saytdan xodimlar ro'yxatini olib bo'lmadi — server kutilgan ma'lumotlarni qaytarmadi. Qo'llab-quvvatlash xizmatiga murojaat qiling."),
                    isError: true);
                return;
            }

            var existingNames = UserPreferences.Instance.EmployeeAccessCodes
                .Select(x => (x.Name ?? "").Trim())
                .Where(n => n.Length > 0)
                .ToHashSet(System.StringComparer.OrdinalIgnoreCase);

            static string SiteName(EmployeeInfoDto x) => (x.FullName ?? x.Email ?? x.Phone ?? "").Trim();
            static bool SameName(string? a, string b) => string.Equals((a ?? "").Trim(), b, System.StringComparison.OrdinalIgnoreCase);

            var added = 0;
            foreach (var employee in employees)
            {
                var name = SiteName(employee);
                if (employee.Id != null && UserPreferences.Instance.EmployeeAccessCodes.Any(x => x.ServerId == employee.Id))
                    continue;
                if (name.Length > 0 && existingNames.Contains(name))
                {
                    // 2026-10-18, аудит: личный код подходит только самому сотруднику (по id/email входа) — карточке,
                    // заведённой вручную с тем же именем, проставляем id и email с сайта, иначе её коды не сработают.
                    // Ревью безопасности: только если имя единственное и на сайте, и среди карточек кассы.
                    var manual = UserPreferences.Instance.EmployeeAccessCodes.Where(x => SameName(x.Name, name)).ToList();
                    if (manual.Count == 1 && manual[0].ServerId == null && employee.Id != null
                        && employees.Count(x => SameName(SiteName(x), name)) == 1)
                    {
                        manual[0].ServerId = employee.Id;
                        manual[0].Email ??= employee.Email;
                        added++;
                    }
                    continue;
                }
                if (name.Length == 0)
                    continue;

                UserPreferences.Instance.EmployeeAccessCodes.Add(new EmployeeAccessCode { Name = name, ServerId = employee.Id, Email = employee.Email });
                existingNames.Add(name);
                added++;
            }

            if (added > 0)
                EmployeeAccessGate.MarkCodesChanged(); // 2026-10-18: версия списка для облака
            RefreshList();
            // 2026-10-18, ревью безопасности: карточки с кодами, не связанные с сотрудником сайта, — их коды никому не
            // подходят (код проверяется по вошедшему кассиру). Показываем владельцу, какие это.
            var unlinked = UserPreferences.Instance.EmployeeAccessCodes
                .Where(x => x.ServerId == null && string.IsNullOrWhiteSpace(x.Email) && EmployeeAccessGate.CountCodes(x) > 0)
                .Select(x => string.IsNullOrWhiteSpace(x.Name) ? "?" : x.Name.Trim())
                .ToList();
            var unlinkedNote = unlinked.Count == 0
                ? ""
                : "\n" + Tr.T(
                    $"Не привязаны к сотрудникам сайта (их коды не сработают): {string.Join(", ", unlinked)}. Имя должно совпадать с сайтом и быть единственным — или удалите карточку и добавьте сотрудника заново.",
                    $"Сайттагы кызматкерлерге байланбаган (коддору иштебейт): {string.Join(", ", unlinked)}. Аты сайттагыдай жана жалгыз болушу керек — же карточканы өчүрүп, кызматкерди кайра кошуңуз.",
                    $"Not linked to website employees (their codes won't work): {string.Join(", ", unlinked)}. The name must match the website and be unique — or delete the card and add the employee again.",
                    $"Sitedeki personele bağlı değil (kodları çalışmaz): {string.Join(", ", unlinked)}. Ad sitedekiyle aynı ve tek olmalı — ya da kartı silip personeli yeniden ekleyin.",
                    $"Saytdagi xodimlarga bog'lanmagan (kodlari ishlamaydi): {string.Join(", ", unlinked)}. Ism saytdagidek va yagona bo'lishi kerak — yoki kartani o'chirib, xodimni qayta qo'shing.");
            ShowLoadStatus(
                (added > 0
                    ? Tr.T(
                        $"Добавлено сотрудников: {added}. Не забудьте нажать «Сохранить».",
                        $"Кошулган кызматкерлер: {added}. «Сактоо» баскычын басууну унутпаңыз.",
                        $"Employees added: {added}. Don't forget to click “Save”.",
                        $"Eklenen personel: {added}. «Kaydet» düğmesine basmayı unutmayın.",
                        $"Qo'shilgan xodimlar: {added}. «Saqlash» tugmasini bosishni unutmang.")
                    : Tr.T(
                        "Новых сотрудников не найдено — все уже добавлены.",
                        "Жаңы кызматкерлер табылган жок — баары мурунтан кошулган.",
                        "No new employees found — all have already been added.",
                        "Yeni personel bulunamadı — herkes zaten eklendi.",
                        "Yangi xodimlar topilmadi — hammasi allaqachon qo'shilgan.")) + unlinkedNote,
                isError: unlinked.Count > 0);
        }
        catch (System.Exception ex)
        {
            ShowLoadStatus(
                Tr.T(
                    $"Ошибка при загрузке сотрудников: {ServerOutageMonitor.FriendlyError(ex)}",
                    $"Кызматкерлерди жүктөөдө ката: {ServerOutageMonitor.FriendlyError(ex)}",
                    $"Error loading employees: {ServerOutageMonitor.FriendlyError(ex)}",
                    $"Personel yüklenirken hata: {ServerOutageMonitor.FriendlyError(ex)}",
                    $"Xodimlarni yuklashda xatolik: {ServerOutageMonitor.FriendlyError(ex)}"),
                isError: true);
        }
        finally
        {
            LoadFromWebButton.IsEnabled = EmployeeAccessGate.ListBelongsToCurrentCompany(); // 2026-10-18: см. RefreshList
        }
    }

    private void ShowLoadStatus(string text, bool isError)
    {
        LoadStatusText.Text = text;
        LoadStatusText.Foreground = ResolveStatusBrush(isError);
        // Показываем/прячем подложку целиком — сам текст внутри неё видим всегда.
        LoadStatusPanel.IsVisible = true;
    }

    private void ShowRolesStatus(string text, bool isError)
    {
        RolesStatusText.Text = text;
        RolesStatusText.Foreground = ResolveStatusBrush(isError);
        RolesStatusText.IsVisible = true;
    }

    private IBrush ResolveStatusBrush(bool isError)
    {
        var key = isError ? "BrushDanger" : "BrushSuccess";
        return Application.Current?.TryFindResource(key, ActualThemeVariant, out var value) == true && value is IBrush brush
            ? brush
            : (isError ? Brushes.Red : Brushes.Green);
    }

    /// <summary>2026-09-08: список ролей компании — грузится сразу при открытии страницы, нужен
    /// и для отображения, и для выбора роли в диалоге создания сотрудника.</summary>
    private async System.Threading.Tasks.Task LoadRolesAsync()
    {
        try
        {
            var authApi = AuthApi;
            if (authApi is null)
                return;

            var roles = await authApi.GetRolesAsync();
            _roles = roles ?? new List<RoleInfoDto>();
            RefreshRolesList();
            if (roles is null)
            {
                ShowRolesStatus(
                    Tr.T(
                        "Не удалось получить роли с сайта — сервер не ответил ожидаемыми данными.",
                        "Сайттан ролдорду алуу мүмкүн болгон жок — сервер күтүлгөн маалыматты кайтарган жок.",
                        "Couldn't load roles from the website — the server didn't return the expected data.",
                        "Web sitesinden roller alınamadı — sunucu beklenen verileri döndürmedi.",
                        "Veb-saytdan rollarni olib bo'lmadi — server kutilgan ma'lumotlarni qaytarmadi."),
                    isError: true);
            }
        }
        catch (System.Exception ex)
        {
            NurMarketKassa.Services.PosLogger.Log($"EmployeesSettingsView: сбой, показанный пользователю: {ex}", "WARNING"); // 2026-11-13 (Н-4): сырой текст — в журнал, на экран — понятный
            ShowRolesStatus(
                Tr.T(
                    $"Ошибка при загрузке ролей: {NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)}",
                    $"Ролдорду жүктөөдө ката: {ServerOutageMonitor.FriendlyError(ex)}",
                    $"Error loading roles: {ServerOutageMonitor.FriendlyError(ex)}",
                    $"Roller yüklenirken hata: {ServerOutageMonitor.FriendlyError(ex)}",
                    $"Rollarni yuklashda xatolik: {ServerOutageMonitor.FriendlyError(ex)}"),
                isError: true);
        }
    }

    private void RefreshRolesList()
    {
        RolesListPanel.Children.Clear();
        foreach (var role in _roles)
            RolesListPanel.Children.Add(BuildRoleRow(role));
        // 2026-10-19, этап О7: роли свёрнуты — в шапке видно, сколько их.
        var title = this.TryFindResource("employees.rolesTitle", out var t) && t is string s ? s : "Роли";
        RolesHeaderText.Text = _roles.Count > 0 ? $"{title} · {_roles.Count}" : title;
    }

    private Control BuildRoleRow(RoleInfoDto role)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 44 };
        var nameText = new TextBlock { Text = role.Name ?? "?", VerticalAlignment = VerticalAlignment.Center };
        // 2026-10-19, этап О7: «Удалить» у роли — маленькая красная обводка (sec-outline danger), строки 44 с разделителем.
        var deleteButton = new Button
        {
            Content = Tr.T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"),
            Classes = { "sec-outline", "danger" },
            MinHeight = 40, // 2026-11-06: В6 цель нажатия 40 (было 32)
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            // 2026-10-18, аудит: роль «Владелец» удалять нельзя — кнопки нет.
            IsVisible = !IsOwnerRole(role),
        };
        AutomationProperties.SetName(deleteButton, Tr.T("Удалить роль", "Ролду өчүрүү", "Delete role", "Rolü sil", "Rolni o'chirish") + " " + (role.Name ?? ""));
        // 2026-10-28: «Изменить» - переименовать роль (PATCH users/roles/custom/{id}/).
        var renameButton = new Button
        {
            Content = Tr.T("Изменить", "Өзгөртүү", "Rename", "Düzenle", "O'zgartirish"),
            Classes = { "sec-outline" },
            MinHeight = 40, // 2026-11-06: В6 цель нажатия 40 (было 32)
            FontSize = 12.5,
            Margin = new Avalonia.Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = !IsOwnerRole(role) && role.Id != null,
        };
        AutomationProperties.SetName(renameButton, Tr.T("Изменить роль", "Ролду өзгөртүү", "Rename role", "Rolü düzenle", "Rolni o'zgartirish") + " " + (role.Name ?? ""));
        renameButton.Click += async (_, _) =>
        {
            var dlg = new SimpleInputDialog(
                Tr.T("Изменить роль", "Ролду өзгөртүү", "Rename role", "Rolü düzenle", "Rolni o'zgartirish"),
                Tr.T($"Новое название роли «{role.Name}»", $"«{role.Name}» ролунун жаңы аты", $"New name for the role “{role.Name}”", $"«{role.Name}» rolünün yeni adı", $"«{role.Name}» rolining yangi nomi"),
                confirmText: Tr.T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"));
            if (PosDialogHost.Show(dlg, TopLevel.GetTopLevel(this) as Window) != true)
                return;
            var newName = dlg.Result.Trim();
            if (newName.Length == 0 || newName == role.Name || AuthApi is not { } api || role.Id is null)
                return;
            renameButton.IsEnabled = false;
            try
            {
                var updated = await api.UpdateRoleAsync(role.Id, newName);
                role.Name = updated?.Name ?? newName;
                RefreshRolesList();
            }
            catch (System.Exception ex)
            {
                ShowRolesStatus(EmployeeApiMessages.DescribeRole(ex), isError: true);
                renameButton.IsEnabled = true;
            }
        };
        var roleButtons = new StackPanel { Orientation = Orientation.Horizontal };
        roleButtons.Children.Add(renameButton);
        roleButtons.Children.Add(deleteButton);
        Grid.SetColumn(nameText, 0);
        Grid.SetColumn(roleButtons, 1);
        row.Children.Add(nameText);
        row.Children.Add(roleButtons);

        deleteButton.Click += async (_, _) =>
        {
            if (role.Id is null || IsOwnerRole(role))
                return;

            // 2026-10-18, аудит: подтверждение — раньше роль удалялась на сайте с одного нажатия.
            var owner = TopLevel.GetTopLevel(this) as Window;
            var roleName = role.Name ?? "?";
            var confirmed = await PosConfirmDialog.ShowModalAsync(owner,
                Tr.T("Удалить роль?", "Ролду өчүрөсүзбү?", "Delete the role?", "Rol silinsin mi?", "Rol o'chirilsinmi?"),
                Tr.T($"Точно удалить роль «{roleName}»? Она будет удалена и на сайте app.nurcrm.kg. Это нельзя отменить.",
                    $"«{roleName}» ролу чын эле өчүрүлсүнбү? Ал app.nurcrm.kg сайтынан да өчүрүлөт. Муну артка кайтарууга болбойт.",
                    $"Really delete the role “{roleName}”? It will also be deleted on app.nurcrm.kg. This cannot be undone.",
                    $"«{roleName}» rolü gerçekten silinsin mi? app.nurcrm.kg sitesinden de silinecek. Bu geri alınamaz.",
                    $"«{roleName}» roli rostdan o'chirilsinmi? U app.nurcrm.kg saytidan ham o'chiriladi. Buni bekor qilib bo'lmaydi."),
                Tr.T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"),
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                PosConfirmAccent.Danger).ConfigureAwait(true);
            if (!confirmed)
                return;

            deleteButton.IsEnabled = false;
            try
            {
                var authApi = AuthApi;
                if (authApi is null)
                    return;

                // 2026-10-28: роль, назначенная сотрудникам, сервер не удаляет - сверяем заранее и называем, кому она назначена.
                var assigned = (await authApi.GetEmployeesAsync())?.Where(x => x.RoleId == role.Id).ToList();
                if (assigned is { Count: > 0 })
                {
                    var who = string.Join(", ", assigned.Take(5).Select(x => x.FullName ?? x.Email ?? "?")) + (assigned.Count > 5 ? "…" : "");
                    ShowRolesStatus(
                        Tr.T($"Роль «{roleName}» назначена сотрудникам ({assigned.Count}): {who}. Сначала переназначьте им другую роль (кнопка «Данные» у сотрудника), потом удалите роль.",
                            $"«{roleName}» ролу кызматкерлерге дайындалган ({assigned.Count}): {who}. Адегенде аларга башка ролду дайындаңыз (кызматкердеги «Маалымат» баскычы), анан ролду өчүрүңүз.",
                            $"The role “{roleName}” is assigned to {assigned.Count} employee(s): {who}. Reassign them to another role first (the employee's “Details” button), then delete the role.",
                            $"«{roleName}» rolü {assigned.Count} personele atanmış: {who}. Önce onlara başka rol atayın (personelin «Bilgiler» düğmesi), sonra rolü silin.",
                            $"«{roleName}» roli {assigned.Count} ta xodimga biriktirilgan: {who}. Avval ularga boshqa rol biriktiring (xodimning «Ma'lumot» tugmasi), keyin rolni o'chiring."),
                        isError: true);
                    deleteButton.IsEnabled = true;
                    return;
                }

                await authApi.DeleteRoleAsync(role.Id);
                _roles.Remove(role);
                RefreshRolesList();
            }
            catch (System.Exception ex)
            {
                var why = EmployeeApiMessages.DescribeRole(ex, deleting: true);
                ShowRolesStatus(
                    Tr.T(
                        $"Не удалось удалить роль: {why}",
                        $"Ролду өчүрүү мүмкүн болгон жок: {why}",
                        $"Couldn't delete the role: {why}",
                        $"Rol silinemedi: {why}",
                        $"Rolni o'chirib bo'lmadi: {why}"),
                    isError: true);
                deleteButton.IsEnabled = true;
            }
        };

        var line = new Border { Child = row, BorderThickness = new Avalonia.Thickness(0, 0, 0, 1), Padding = new Avalonia.Thickness(0, 2) };
        line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("BrushBorder"));
        return line;
    }

    /// <summary>2026-10-18: системная роль «Владелец» (на сайте так и называется) — удалять нельзя.</summary>
    private static bool IsOwnerRole(RoleInfoDto role)
    {
        var name = (role.Name ?? "").Trim();
        return string.Equals(role.Id, "owner", System.StringComparison.OrdinalIgnoreCase)
               || name.Equals("Владелец", System.StringComparison.OrdinalIgnoreCase)
               || name.Equals("Owner", System.StringComparison.OrdinalIgnoreCase)
               || name.Equals("Ээси", System.StringComparison.OrdinalIgnoreCase);
    }

    private async void AddRole_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new SimpleInputDialog(
            Tr.T("Новая роль", "Жаңы роль", "New role", "Yeni rol", "Yangi rol"),
            Tr.T("Название роли", "Ролдун аты", "Role name", "Rol adı", "Rol nomi"),
            // 2026-10-22 (модалки, пакет 4): глагол вместо «OK».
            confirmText: Tr.T("Создать роль", "Роль түзүү", "Create role", "Rol oluştur", "Rol yaratish"));
        var owner = TopLevel.GetTopLevel(this) as Window;
        var confirmed = PosDialogHost.Show(dialog, owner);
        if (confirmed != true)
            return;

        var name = dialog.Result.Trim();
        if (name.Length == 0)
            return;

        AddRoleButton.IsEnabled = false;
        try
        {
            var authApi = AuthApi;
            if (authApi is null)
                return;

            var created = await authApi.CreateRoleAsync(name);
            _roles.Add(created ?? new RoleInfoDto { Name = name });
            RefreshRolesList();
        }
        catch (System.Exception ex)
        {
            ShowRolesStatus(
                Tr.T(
                    $"Не удалось создать роль: {EmployeeApiMessages.DescribeRole(ex)}",
                    $"Ролду түзүү мүмкүн болгон жок: {EmployeeApiMessages.DescribeRole(ex)}",
                    $"Couldn't create the role: {EmployeeApiMessages.DescribeRole(ex)}",
                    $"Rol oluşturulamadı: {EmployeeApiMessages.DescribeRole(ex)}",
                    $"Rolni yaratib bo'lmadi: {EmployeeApiMessages.DescribeRole(ex)}"),
                isError: true);
        }
        finally
        {
            AddRoleButton.IsEnabled = true;
        }
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-10-18, ревью безопасности: набранные коды — в хэш до записи (на UI-потоке).
        EmployeeAccessGate.SecureStoredCodes(UserPreferences.Instance.EmployeeAccessCodes);
        UserPreferences.Instance.SaveToDisk();
        SavedNote.IsVisible = true;
    }
}
