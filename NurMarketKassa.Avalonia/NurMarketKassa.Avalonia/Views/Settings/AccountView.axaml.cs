using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>Раздел "Аккаунт" в Настройках — тариф, срок действия подписки NurCRM и
/// подключённые доп. услуги (GET /api/users/company/, см. CompanyInfoService).</summary>
public partial class AccountView : UserControl
{
    public AccountView()
    {
        InitializeComponent();
        AddOwnerPinCard(); // 2026-11-06 (Л4-19): опция «PIN владельца при запуске» — только в программе владельца
        AddSpeedAndTariffCards(); // 2026-11-08 (п. 34, п. 32): «Скорость связи» и «Тариф «Своё»» (владелец)
        RenderCompany(CompanyInfoService.LastCompany);
        _ = LoadAsync();
    }

    private void RefreshButton_Click(object? sender, RoutedEventArgs e) => _ = LoadAsync();

    /// <summary>2026-09-13, по просьбе владельца — перенос текущего онлайн-каталога в
    /// автономный (офлайн) режим на этом же ПК (см. MigrateToOfflineDialog). При успехе диалог
    /// уже подготовил (активировал ключ, создал локальный аккаунт, пометил каталог как
    /// сохраняемый) — здесь только обычный выход из NurCRM-сессии, тем же путём, что и кнопка
    /// "Выйти" ниже, чтобы кассир попал на экран входа и вошёл уже автономно.</summary>
    private async void MigrateOfflineButton_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new MigrateToOfflineDialog();
        PosDialogHost.Show(dialog, owner);
        if (!dialog.Completed)
            return;

        var settingsWindow = owner;
        settingsWindow?.Close();

        var bridge = NurMarketKassa.AvaloniaHost.App.GetRequiredService<MainWindowHostBridge>();
        if (bridge.Window is { } mainWindow)
            await mainWindow.LogoutAsync().ConfigureAwait(true);
    }

    /// <summary>Раздел "Выйти" был отдельным пунктом главного меню — по просьбе пользователя
    /// перенесён сюда, в Аккаунт, и убран из меню (см. SideMenuView). Сама логика выхода
    /// (закрытие смены, переход на экран входа) остаётся в MainWindow.LogoutAsync — здесь
    /// только вызов через bridge, т.к. этот UserControl не владеет окном MainWindow напрямую.</summary>
    private async void LogoutButton_Click(object? sender, RoutedEventArgs e)
    {
        var settingsWindow = TopLevel.GetTopLevel(this) as Window;
        settingsWindow?.Close();

        var bridge = NurMarketKassa.AvaloniaHost.App.GetRequiredService<MainWindowHostBridge>();
        if (bridge.Window is { } mainWindow)
        {
            await mainWindow.LogoutAsync().ConfigureAwait(true);
            return;
        }

        // 2026-09-29, владелец: «выйти из учётной записи» в программе владельца — теперь только
        // здесь (внизу меню вместо него «Выйти на рабочий стол»). Окна кассы у владельца нет —
        // раньше эта кнопка у него ничего не делала.
#if NURANDROID
        // 2026-10-04, Android-касса: окна там — слои, время жизни своё (NurMarketKassa.AndroidDesktopLifetime).
        if (Avalonia.Application.Current?.ApplicationLifetime is NurMarketKassa.IClassicDesktopStyleApplicationLifetime desktop
#else
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
#endif
            && desktop.MainWindow is OwnerShellWindow ownerShell)
            await ownerShell.SignOutAsync().ConfigureAwait(true);
    }

    /// <summary>Карточка «Вход в кассу» — из того, что касса уже знает: ответ сервера на вход
    /// (логин, имя, роль) и текущая сессия (касса, смена). Сеть не нужна.</summary>
    private void RenderLogin()
    {
        var session = App.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();
        var user = App.GetRequiredService<NurMarketApiClient>().UserPayload;

        string? Read(string name) =>
            user.ValueKind == System.Text.Json.JsonValueKind.Object
            && user.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
            && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString()!.Trim()
                : null;

        var lastLogin = UserPreferences.Instance.LastLoginEmail;
        LoginText.Text = Read("email") ?? (string.IsNullOrWhiteSpace(lastLogin) ? "—" : lastLogin);
        CashierNameText.Text = string.IsNullOrWhiteSpace(session.CurrentUserDisplayName) ? "—" : session.CurrentUserDisplayName;
        RoleText.Text = Read("role_display") ?? Read("role") ?? "—";
        CashboxText.Text = string.IsNullOrWhiteSpace(session.PosCashboxDisplayName) ? "—" : session.PosCashboxDisplayName;
        ShiftText.Text = string.IsNullOrWhiteSpace(session.ActiveShiftId)
            ? Tr.T("не открыта", "ачылган эмес", "not open", "açık değil", "ochilmagan")
            // 2026-12-05: вместо «№» с обрезком служебного номера — когда смена открыта (если касса это уже знает)
            : Tr.T("открыта", "ачык", "open", "açık", "ochiq")
              + (NurMarketKassa.Core.Contracts.ShiftAgeWarning.Get(session.ActiveShiftId) is { } openedAt ? " · " + ReadableNames.Shift(openedAt) : "");
    }

    private async Task LoadAsync()
    {
        try
        {
            RenderLogin();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"AccountView login card failed: {ex.Message}", "WARNING");
        }

        RefreshButton.IsEnabled = false;
        LoadingOrErrorText.IsVisible = true;
        LoadingOrErrorText.Text = Tr.T("Загрузка...", "Жүктөлүүдө...", "Loading...", "Yükleniyor...", "Yuklanmoqda...");
        try
        {
            var status = await CompanyInfoService.RefreshAsync(App.AuthApi).ConfigureAwait(true);
            try
            {
                await CurrentPlanPrice.RefreshAsync(App.GetRequiredService<BillingApi>(), force: true).ConfigureAwait(true); // 2026-12-28: цена тарифа магазина
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Цена тарифа: служба оплаты недоступна: {ex.Message}", "DEBUG");
            }
            RenderCompany(CompanyInfoService.LastCompany);
            LoadingOrErrorText.IsVisible = status is null && CompanyInfoService.LastCompany is null;
            if (LoadingOrErrorText.IsVisible)
                LoadingOrErrorText.Text = Tr.T(
                    "Не удалось загрузить данные аккаунта — нет связи с сервером.",
                    "Аккаунт маалыматын жүктөө мүмкүн болгон жок — сервер менен байланыш жок.", "Couldn't load account data — no connection to the server.", "Hesap verileri yüklenemedi — sunucuyla bağlantı yok.", "Hisob ma'lumotlarini yuklab bo'lmadi — server bilan aloqa yo'q.");
        }
        catch (Exception ex)
        {
            LoadingOrErrorText.IsVisible = true;
            LoadingOrErrorText.Text = Tr.T("Ошибка: ", "Ката: ", "Error: ", "Hata: ", "Xato: ") + ServerOutageMonitor.FriendlyError(ex);
            PosLogger.Log($"AccountView load failed: {ex}", "WARNING");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private void RenderCompany(CompanyDto? company)
    {
        if (company is null)
        {
            CompanyNameText.Text = Tr.T("—", "—", "—", "—", "—");
            CompanyInnText.Text = "";
            PlanNameText.Text = Tr.T("—", "—", "—", "—", "—");
            PlanPriceText.Text = "";
            ExpiryDatesText.Text = "";
            ExpiryStatusBadge.IsVisible = false;
            ServicesList.Items.Clear();
            return;
        }

        CompanyNameText.Text = string.IsNullOrWhiteSpace(company.Name) ? Tr.T("Без названия", "Аталышы жок", "Untitled", "Adsız", "Nomsiz") : company.Name;
        CompanyInnText.Text = string.IsNullOrWhiteSpace(company.Inn) ? "" : $"{Tr.T("ИНН", "ИНН", "TIN", "VKN", "STIR")}: {company.Inn}";
        // 2026-10-21: компания теперь строкой карточки «Вход» — пустой ИНН не оставляет пустую строку (пакет 3, п. 141).
        CompanyInnText.IsVisible = CompanyInnText.Text.Length > 0;

        // 2026-11-21 (ответ Умара 21.11): название тарифа — на языке интерфейса (capabilities.plan names / name), «custom» везде «Своё»; нет ответа — как приходит в профиле компании.
        PlanNameText.Text = ServerCapabilities.Plan is { } serverPlan && !string.IsNullOrWhiteSpace(serverPlan.LocalizedName())
            ? serverPlan.LocalizedName()
            : string.IsNullOrWhiteSpace(company.SubscriptionPlanName)
                ? Tr.T("Не определён", "Аныкталган эмес", "Not defined", "Tanımlanmamış", "Aniqlanmagan")
                : company.SubscriptionPlanName;
        // 2026-12-28: цена этого магазина — из billing/config (subscription_plan.price отдаёт базовую, «Старт Обычный» 1 300 вместо 1 600); нет — как раньше.
        var ownPrice = CurrentPlanPrice.For(ServerCapabilities.Plan?.Code ?? TariffGate.PlanCodeByName(company.SubscriptionPlanName))
            ?.ToString(CultureInfo.InvariantCulture) ?? company.SubscriptionPlanPrice;
        PlanPriceText.Text = string.IsNullOrWhiteSpace(ownPrice)
            ? ""
            // 2026-10-20, живая проверка: «3500.00 сом / мес.» — сумма видом кассы: «3 500,00 сом / мес.».
            : $"{PlanPriceShown(ownPrice)} {Tr.T("/ мес.", "/ ай", "/ mo.", "/ ay", "/ oy")}";
        // 2026-11-21 (ответ Умара 21.11): «Мини» — 14 дней пробного при регистрации (public/tariffs trial_days), показываем рядом с тарифом.
        if (ServerCapabilities.Plan is { Code: "mini" } && TariffApi.CachedCatalog?.Plan("mini")?.TrialDays is { } trialDays)
        {
            var trial = Tr.T($"пробный период при регистрации — {trialDays} дн.", $"катталууда сыноо мөөнөтү — {trialDays} күн", $"trial period at sign-up — {trialDays} days", $"kayıtta deneme süresi — {trialDays} gün", $"ro'yxatdan o'tishda sinov muddati — {trialDays} kun");
            PlanPriceText.Text = PlanPriceText.Text.Length > 0 ? PlanPriceText.Text + " · " + trial : trial;
        }
        PlanPriceText.IsVisible = PlanPriceText.Text.Length > 0; // 2026-10-21: без цены — без пустой строки в карточке (пакет 3, п. 141)

        RenderExpiry(company.StartDate, company.EndDate);
        RenderServices(company);
        RenderPlanCompare(company.SubscriptionPlanName);
    }

    /// <summary>2026-10-20: цена тарифа «3 500,00 сом»; не число с сервера — как пришло, с «сом».</summary>
    private static string PlanPriceShown(string price)
    {
        var shown = MoneyText.SomFromText(price);
        return shown == price.Trim() ? $"{shown} {MoneyText.Currency}" : shown;
    }

    /// <summary>2026-10-05, владелец: «добавь в тарифе Старт описание Стандарта и сравнение в аккаунте». Строки — те же
    /// ограничения, что в программе (TariffGate, меню кассы и программы владельца).</summary>
    private void RenderPlanCompare(string? planName)
    {
        var isStart = string.Equals(planName?.Trim(), TariffGate.StartPlanName, StringComparison.OrdinalIgnoreCase);
        // 2026-12-11 (владелец про «Своё»: «абонплата 500 начинается, остальное собирается вручную, после сборки образуется абонплата»): на «Своё» карточка тоже есть — основа + подключённые функции + итог, столбец «Своё» в таблице.
        var isCustom = !isStart && (TariffGate.PlanCodeByName(planName) == TariffGate.PlanCodeCustom || TariffGate.CurrentPlanCode == TariffGate.PlanCodeCustom);
        PlanCompareCard.IsVisible = isStart || isCustom;
        PlanCompareHost.Children.Clear();
        if (!isStart && !isCustom)
            return;

        var text = ThemeBrush("BrushText", Brushes.Black);
        var soft = ThemeBrush("BrushTextSoft", Brushes.Gray);
        var ok = ThemeBrush("BrushSuccess", Brushes.Green);
        if (isCustom)
        {
            var basePrice = CustomPlanBuild.BasePrice(TariffApi.CachedCatalog);
            var connectedItems = PlanMatrix.ConnectedModuleItems();
            PlanCompareHost.Children.Add(new ThemedText("NurFontSubtitle") {
                Text = Tr.T("Тариф «Своё» — основа и функции по вашему выбору", "«Өзүмдүкү» тарифи — негиз жана өзүңүз тандаган функциялар",
                    "The “Custom” plan — a base plus the features you choose", "«Özel» tarife — temel ve seçtiğiniz özellikler", "«O'zimniki» tarifi — asos va o'zingiz tanlagan funksiyalar"),
                FontWeight = FontWeight.SemiBold, Foreground = text, TextWrapping = TextWrapping.Wrap,
            });
            PlanCompareHost.Children.Add(new ThemedText("NurFontCaption") { Text = CustomPlanBuild.BaseTitle(basePrice), FontWeight = FontWeight.SemiBold, Foreground = text, TextWrapping = TextWrapping.Wrap });
            PlanCompareHost.Children.Add(new ThemedText("NurFontCaption") { Text = CustomPlanBuild.BaseContents, Foreground = soft, TextWrapping = TextWrapping.Wrap });
            PlanCompareHost.Children.Add(new ThemedText("NurFontCaption") {
                Text = Tr.T("Ваша абонплата: ", "Абонплатаңыз: ", "Your subscription fee: ", "Abonelik ücretiniz: ", "Abonent to'lovingiz: ") + CustomPlanBuild.TotalLine(CustomPlanBuild.Calc(basePrice, connectedItems), connectedItems.Count),
                FontWeight = FontWeight.SemiBold, Foreground = text, TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            PlanCompareHost.Children.Add(new ThemedText("NurFontSubtitle") {
                Text = Tr.T("Тариф «Стандарт» — всё для управления магазином", "«Стандарт» тарифи — дүкөндү башкаруу үчүн баары",
                    "The “Standard” plan — everything to run the shop", "«Standart» tarifesi — mağazayı yönetmek için her şey", "«Standart» tarifi — do'konni boshqarish uchun hammasi"),
                FontWeight = FontWeight.SemiBold, Foreground = text, TextWrapping = TextWrapping.Wrap,
            });
            PlanCompareHost.Children.Add(new ThemedText("NurFontCaption") {
                // 2026-12-11 (решения владельца 11.12): «Старт» = только база; всё остальное — платные модули Маркетплейса.
                // 2026-12-13 (аудит 12.12): прежний перечень базы устарел (не было X-отчёта, внесения/изъятия, «Расхода», «Списания», весов) — полный список теперь на экране «Ваш тариф «Старт»» (тот же источник, что таблица ниже).
                Text = Tr.T("Сейчас у вас «Старт»: бесплатна база, остальное подключается платными модулями в Маркетплейсе; «Стандарт» включает всё сразу. Что именно входит и что можно подключить — на отдельном экране.",
                    "Азыр сизде «Старт»: база акысыз, калганы Маркетплейстеги акылуу модулдар менен туташтырылат; «Стандарт» баарын дароо камтыйт. Эмне кирерин жана эмнени туташтырса болорун өзүнчө экрандан караңыз.",
                    "You are on “Start”: the base is free, the rest is connected as paid modules in the Marketplace; “Standard” includes all of it at once. What exactly is included and what you can connect is on a separate screen.",
                    "Şu an «Start» tarifesindesiniz: temel ücretsizdir, gerisi Marketplace'te ücretli modüllerle bağlanır; «Standart» hepsini birden içerir. Nelerin dahil olduğu ve nelerin bağlanabileceği ayrı bir ekranda.",
                    "Hozir sizda «Start»: baza bepul, qolgani Marketpleysdagi pullik modullar bilan ulanadi; «Standart» hammasini birdan o'z ichiga oladi. Nima kirishi va nimani ulash mumkinligi alohida ekranda."),
                Foreground = soft, TextWrapping = TextWrapping.Wrap,
            });
            var planButton = new Button
            {
                Name = "StartPlanButton",
                Content = Tr.T("Что входит в «Старт» и что подключить", "«Старт» ичине эмне кирет жана эмнени туташтыруу", "What “Start” includes and what to connect", "«Start» neleri içerir ve neler bağlanır", "«Start» nimani o'z ichiga oladi va nimani ulash"),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            planButton.Classes.Add("btn-secondary");
            planButton.Click += async (_, _) => await NurMarketKassa.AvaloniaHost.Views.Dialogs.StartPlanWindow.ShowAndActAsync(TopLevel.GetTopLevel(this) as Window);
            PlanCompareHost.Children.Add(planButton);
        }

        // 2026-12-11: таблица строится из PlanMatrix — того же источника, что замки (PaidTools + база); цены только с сервера («+N сом/мес» или «Платно — цена уточняется»).
        // На «Своё» добавлен столбец «Своё» = база + «по выбору» (PlanMatrix.CustomCell).
        var rows = PlanMatrix.Rows();

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(isCustom ? "*,Auto,Auto,Auto" : "*,Auto,Auto"), Margin = new Avalonia.Thickness(0, 4, 0, 0) };
        void Cell(string value, int row, int col, bool head = false, IBrush? brush = null)
        {
            var cell = new ThemedText("NurFontCaption") {
                Text = value, TextWrapping = TextWrapping.Wrap,
                FontWeight = head ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = brush ?? (head ? text : soft),
                HorizontalAlignment = col == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center,
                MinWidth = col == 0 ? 0 : 110,
                MaxWidth = col == 0 ? double.PositiveInfinity : 190, // 2026-12-11: длинные подписи («Платно — цена уточняется», сотрудники) переносятся
                TextAlignment = col == 0 ? TextAlignment.Left : TextAlignment.Center,
                Margin = new Avalonia.Thickness(col == 0 ? 0 : 8, 3, 0, 3),
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            grid.Children.Add(cell);
        }

        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell(Tr.T("Возможность", "Мүмкүнчүлүк", "Feature", "Özellik", "Imkoniyat"), 0, 0, head: true);
        Cell(Tr.T("Старт", "Старт", "Start", "Start", "Start"), 0, 1, head: true);
        Cell(Tr.T("Стандарт", "Стандарт", "Standard", "Standart", "Standart"), 0, 2, head: true);
        if (isCustom)
            Cell(Tr.T("Своё", "Өзүмдүкү", "Custom", "Özel", "O'zimniki"), 0, 3, head: true);
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var standard = PlanMatrix.StandardCell(rows[i]);
            Cell(rows[i].Feature, i + 1, 0, brush: text);
            Cell(PlanMatrix.StartCell(rows[i]), i + 1, 1, brush: rows[i].Kind == PlanMatrix.Kind.Base ? ok : null);
            Cell(standard, i + 1, 2, brush: standard == "✓" ? ok : text);
            if (isCustom)
            {
                var custom = PlanMatrix.CustomCell(rows[i]);
                Cell(custom, i + 1, 3, brush: custom.StartsWith('✓') ? ok : null);
            }
        }
        PlanCompareHost.Children.Add(grid);

        PlanCompareHost.Children.Add(new ThemedText("NurFontCaption") {
            // 2026-12-11: без «Доп. функций» — пункт убран, функции подключаются плитками Маркетплейса.
            // 2026-12-11: на «Своё» — «основа + выбранные функции = абонплата», подключение после оплаты (делает сервер).
            Text = isCustom
                ? Tr.T("Функции подключаются в Маркетплейсе (включаются после оплаты), цена в месяц добавляется к основе — вместе это ваша абонплата «Своё». Что нужно собрать сразу — «Собрать тариф «Своё»» в Маркетплейсе.",
                    "Функциялар Маркетплейстен туташтырылат (төлөмдөн кийин күйөт), айлык баасы негизге кошулат — бардыгы сиздин «Өзүмдүкү» абонплатаңыз. Бардыгын бирден чогултуу — Маркетплейстеги «Өзүмдүкү тарифин түзүү».",
                    "Features are connected in the Marketplace (switched on after payment); the monthly price is added to the base — together that is your “Custom” subscription fee. To build everything at once, use “Build the Custom plan” in the Marketplace.",
                    "Özellikler Marketplace'ten bağlanır (ödemeden sonra açılır), aylık fiyat temele eklenir — birlikte «Özel» abonelik ücretiniz olur. Hepsini bir seferde oluşturmak için Marketplace'teki «Özel tarifeyi oluştur» düğmesini kullanın.",
                    "Funksiyalar Marketpleysda ulanadi (to'lovdan keyin yoqiladi), oylik narx asosga qo'shiladi — birgalikda bu sizning «O'zimniki» abonent to'lovingiz. Hammasini birdan yig'ish uchun Marketpleysdagi «O'zimniki tarifini yig'ish» tugmasidan foydalaning.")
                : Tr.T("Функция подключается в Маркетплейсе, цена в месяц добавляется к абонплате. "
                        + "Перейти на «Стандарт» целиком можно через NurCRM.",
                "Функция Маркетплейстен туташтырылат, айлык баасы абонплатага кошулат. "
                + "«Стандартка» толугу менен NurCRM аркылуу өтсө болот.",
                "A feature is connected in the Marketplace; its monthly price is added to the subscription fee. "
                + "You can switch to “Standard” entirely through NurCRM.",
                "Özellik Marketplace'ten bağlanır, aylık fiyatı abonelik ücretine eklenir. "
                + "«Standart»a tamamen NurCRM üzerinden geçebilirsiniz.",
                "Funksiya Marketpleysda ulanadi, oylik narxi abonent to'loviga qo'shiladi. "
                + "«Standart»ga to'liq NurCRM orqali o'tish mumkin."),
            Foreground = soft, TextWrapping = TextWrapping.Wrap,
        });

        // 2026-12-11 (решение владельца): льгота «по старым условиям» на «Старте» не действует — клиенту прямо говорим, что у него закрылось.
        // 2026-12-11 (вечер): только на «Старте» — на «Мини» и «Своё» льгота сохраняется.
        if (StartPlanPolicy.StrictStart && PlanMatrix.LegacyClosedModules() is { Length: > 0 } closed)
            PlanCompareHost.Children.Add(new ThemedText("NurFontCaption") {
                Text = Tr.T($"Льгота «по старым условиям» на «Старте» не действует. Платными стали: {closed}. Подключите нужное в Маркетплейсе — цена в месяц добавится к абонплате.",
                    $"«Эски шарттар боюнча» жеңилдиги «Стартта» иштебейт. Акылуу болду: {closed}. Керектүүсүн Маркетплейстен туташтырыңыз — айлык баасы абонплатага кошулат.",
                    $"The “old terms” benefit does not apply on “Start”. These became paid: {closed}. Connect what you need in the Marketplace — the monthly price is added to the subscription fee.",
                    $"«Eski koşullar» avantajı «Start»ta geçerli değil. Ücretli oldu: {closed}. İhtiyacınız olanı Marketplace'ten bağlayın — aylık fiyat abonelik ücretine eklenir.",
                    $"«Eski shartlar» imtiyozi «Start»da amal qilmaydi. Pullik bo'lganlar: {closed}. Kerakligini Marketpleysdan ulang — oylik narx abonent to'loviga qo'shiladi."),
                Foreground = ThemeBrush("BrushWarning", Brushes.DarkOrange), TextWrapping = TextWrapping.Wrap,
            });
    }

    private void RenderExpiry(string? startDateRaw, string? endDateRaw)
    {
        var start = TryParseDate(startDateRaw);
        var end = TryParseDate(endDateRaw);

        ExpiryDatesText.Text = start is null && end is null
            ? Tr.T("Даты не указаны.", "Даталар көрсөтүлгөн эмес.", "No dates specified.", "Tarihler belirtilmedi.", "Sanalar ko'rsatilmagan.")
            : Tr.T(
                $"С {FormatDate(start)} по {FormatDate(end)}",
                $"{FormatDate(start)} — {FormatDate(end)}", $"From {FormatDate(start)} to {FormatDate(end)}", $"{FormatDate(start)} – {FormatDate(end)}", $"{FormatDate(start)} — {FormatDate(end)}");

        if (end is null)
        {
            ExpiryStatusBadge.IsVisible = false;
            return;
        }

        var remaining = end.Value - DateTimeOffset.Now;
        string statusText;
        string bgKey, borderKey, fgKey;
        if (remaining <= TimeSpan.Zero)
        {
            statusText = Tr.T("Подписка истекла", "Жазылуу мөөнөтү бүттү", "Subscription expired", "Abonelik sona erdi", "Obuna muddati tugadi");
            (bgKey, borderKey, fgKey) = ("BrushDangerSoft", "BrushDanger", "BrushDanger");
        }
        else if (remaining.TotalDays <= 3)
        {
            var days = (int)Math.Ceiling(remaining.TotalDays);
            statusText = Tr.T($"Истекает через {days} дн.", $"{days} күндөн кийин бүтөт",
                $"Expires in {days} days", $"{days} gün içinde sona erer", $"{days} kundan keyin tugaydi");
            (bgKey, borderKey, fgKey) = ("BrushWarningSoft", "BrushWarning", "BrushWarning");
        }
        else
        {
            statusText = Tr.T("Активна", "Активдүү", "Active", "Aktif", "Faol");
            (bgKey, borderKey, fgKey) = ("BrushSuccessSoft", "BrushSuccess", "BrushSuccess");
        }

        ExpiryStatusBadge.IsVisible = true;
        // 2026-10-21: «Активна» была серой — кисть искалась до показа раздела (у ещё не показанного окна нет светлой/тёмной
        // темы, ThemeBrush давал запасной серый). Теперь кисти — ресурсами темы, как DynamicResource (пакет 3, п. 141).
        ExpiryStatusBadge.Bind(Border.BackgroundProperty, ExpiryStatusBadge.GetResourceObservable(bgKey));
        ExpiryStatusBadge.Bind(Border.BorderBrushProperty, ExpiryStatusBadge.GetResourceObservable(borderKey));
        ExpiryStatusText.Text = statusText;
        ExpiryStatusText.Bind(TextBlock.ForegroundProperty, ExpiryStatusText.GetResourceObservable(fgKey));
    }

    /// <summary>2026-12-11 (решение владельца): «Подключённые доп. услуги» — реально подключённые модули (включены, цена в месяц с сервера, срок «до …») и старые дополнения, пока они активны;
    /// на «Стандарте» входящие в тариф модули помечены «входит в тариф». Нет ничего — «Ничего не подключено» и ссылка в Маркетплейс. Прежний список «Документы / WhatsApp / Instagram / Telegram / Витрина» (can_view_*) убран:
    /// это права каналов, а не подключённые услуги.</summary>
    private void RenderServices(CompanyDto company)
    {
        ServicesList.Items.Clear();
        var connected = PlanMatrix.ConnectedServices();
        if (connected.Count == 0)
        {
            ServicesList.Items.Add(new ThemedText("NurFontCaption") { Text = PlanMatrix.NothingConnected, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            var link = new Button
            {
                Content = Tr.T("Открыть Маркетплейс", "Маркетплейсти ачуу", "Open the Marketplace", "Marketplace'i aç", "Marketpleysni ochish"),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            link.Classes.Add("btn-secondary");
            link.Click += (_, _) => PaidToolGate.ConnectInMarketplace("");
            ServicesList.Items.Add(link);
            return;
        }

        foreach (var service in connected)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new ThemedText("NurFontBody") { Text = "✅", VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new ThemedText("NurFontCaption") {
                Text = service.Detail.Length > 0 ? service.Name + " — " + service.Detail : service.Name,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            });
            ServicesList.Items.Add(row);
        }
    }

    private static DateTimeOffset? TryParseDate(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt
            : null;

    private static string FormatDate(DateTimeOffset? dt) =>
        dt?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "—";

    // 2026-10-21: светлая/тёмная — по приложению: у ещё не показанного раздела своей нет, и цвета успеха/текста
    // (словари Light/Dark) не находились — таблица «Старт/Стандарт» и «Активна» выходили запасными серыми (пакет 3, п. 141).
    private static IBrush ThemeBrush(string key, IBrush fallback) =>
        Avalonia.Application.Current is { } app
        && app.TryFindResource(key, app.ActualThemeVariant, out var value)
        && value is IBrush brush
            ? brush
            : fallback;
}
