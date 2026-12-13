using Application = Avalonia.Application;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using System;
using System.Windows;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;

#nullable disable

namespace NurMarketKassa.AvaloniaHost.Views
{
    public partial class LoginWindow : Window
    {
        private readonly LoginViewModel _viewModel;
        private bool _passwordVisible;
        private bool _suppressPasswordSync;
        private bool _enteringMain;

        /// <summary>Parameterless ctor required by Avalonia XAML runtime loader / designer.</summary>
        public LoginWindow() : this(ResolveService<LoginViewModel>())
        {
        }

        private static T ResolveService<T>() where T : notnull
        {
            var sp = App.AppHost?.Services
                ?? throw new InvalidOperationException($"{typeof(T).Name} requires running AppHost DI.");
            return sp.GetRequiredService<T>();
        }

        private bool _narrowLoginLayout;

        private void ApplyNarrowLoginLayout()
        {
            var w = Bounds.Width;
            if (w <= 0)
                return;
            var narrow = _narrowLoginLayout ? w < 800 : w < 760;
            if (narrow == _narrowLoginLayout)
                return;
            _narrowLoginLayout = narrow;
            foreach (var child in MainLayout.Children.OfType<Control>())
            {
                // Колонка 0 — картинка и название, колонка 2 — форма входа (сохранена в Tag до первой смены).
                child.Tag ??= Grid.GetColumn(child);
                var column = (int)child.Tag;
                if (column == 0)
                    child.IsVisible = !narrow;
                else if (column == 2)
                {
                    Grid.SetColumn(child, narrow ? 0 : 2);
                    Grid.SetColumnSpan(child, narrow ? 3 : 1);
                }
            }
        }

        public LoginWindow(LoginViewModel viewModel)
        {
            InitializeComponent();
            EnsureHeroImage(UserPreferences.Instance.DarkTheme); // 2026-12-12: картинка слева — только для текущей темы (память)

            _viewModel = viewModel;
            DataContext = _viewModel;
            _viewModel.LoginSuccess += OnLoginSuccess;
            _viewModel.CredentialsClearRequested += ClearCredentialControls;
            // 2026-11-13 (ответ Умара, п. 5): 409 device_slot_taken — «На этом логине уже работает другая касса… Войти здесь и отключить ту?». Enter = «Отмена» (чужую кассу не отключаем случайно).
            _viewModel.ConfirmReplaceDevice = info => PosConfirmDialog.ShowModalAsync(this, DeviceSlotPrompt.Title, DeviceSlotPrompt.Message(info),
                DeviceSlotPrompt.ConfirmText, DeviceSlotPrompt.CancelText, PosConfirmAccent.Danger, enterCancels: true);

            // auth.dat is consumed by the background service. UI inputs always
            // start empty and are not involved in automatic authentication.
            ClearCredentialControls();

            // "Запомнить меня" по умолчанию включена — касса стоит на одном
            // рабочем месте, и кассиру не нужно логиниться заново после каждого
            // перезапуска приложения. Кассир может явно снять галочку сам.
            _viewModel.RememberMe = true;
            RememberMeCheckBox.IsChecked = true;

            // 2026-10-04, Android (вертикальный телефон): левая половина с картинкой не помещается рядом с
            // формой — на узком окне её прячем, форма входа — на всю ширину.
            if (OperatingSystem.IsAndroid())
                SizeChanged += (_, _) => ApplyNarrowLoginLayout();

            // Программа владельца входит через это же окно: заголовок про кассу и автономный
            // вход (без сервера) ей не подходят (2026-09-27).
            if (AppMode.IsOwner)
            {
                FormTitleText.Text = Tr.T("Вход в программу владельца", "Ээсинин программасына кирүү", "Sign in to the owner program", "Sahip programına giriş", "Ega dasturiga kirish");
                SecureTitleText.Text = Tr.T("Вход владельца или администратора", "Ээсинин же администратордун кирүүсү", "Owner or administrator sign-in", "Sahip veya yönetici girişi", "Ega yoki administrator kirishi");
                WorkOfflineLink.IsVisible = false;
            }

            // 2026-11-27: вход кассира по QR-бейджу со сканера (LoginWindow.Badge.cs).
            AttachBadgeScanner();

            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        /// <summary>2026-09-17: не своя экранная клавиатура — пользователь уже один раз
        /// (2026-09-15, см. MainWindow.ToggleKeyboard) явно попросил вернуть системную
        /// клавиатуру Windows вместо самодельной, та же логика применяется и здесь.</summary>
        private void ToggleKeyboardButton_Click(object sender, RoutedEventArgs e) =>
            App.GetRequiredService<IOperatingSystemKeyboardService>().ShowSystemKeyboard();

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (UserPreferences.Instance.Fullscreen)
                CanResize = false;
            FullscreenHelper.ApplyToMainWindow(this); // 2026-10-27: + повторная проверка режима после показа

            UpdateEmailValidIcon();
            UpdateThemeButtons(UserPreferences.Instance.DarkTheme);
        }

        /// <summary>2026-11-03 (С-03): отменяется при закрытии окна входа — загрузка компании и запуск кассы больше не идут с CancellationToken.None.</summary>
        private readonly CancellationTokenSource _closedCts = new();

        private void OnClosed(object sender, EventArgs e)
        {
            try { _closedCts.Cancel(); } catch (ObjectDisposedException) { }
            _viewModel.ClearCredentialInputs();
            _viewModel.LoginSuccess -= OnLoginSuccess;
            _viewModel.CredentialsClearRequested -= ClearCredentialControls;
            _viewModel.ConfirmReplaceDevice = null;
        }

        private async Task OnLoginSuccess()
        {
            if (_enteringMain)
                return;

            _enteringMain = true;
            try
            {
                var userId = App.CurrentUserId;

                // 2026-09-09: автономный (офлайн) вход — своего "аккаунта" на сервере нет вообще,
                // поэтому здесь нельзя дёргать ни загрузку компании (сетевой вызов, которого
                // никогда не будет), ни AccountCatalogIsolation.PrepareForAuthenticatedUser (эта
                // защита считает локальный email "новым" пользователем и СТИРАЕТ локальный
                // каталог товаров — реальный баг, пойманный на живом тесте: обычный локальный
                // каталог обнулился после первого автономного входа), ни фоновую синхронизацию с
                // сервером (SyncService.Start — тоже вся про NurCRM).
                var isAutonomous = App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous;
                if (!isAutonomous)
                {
                    RememberLoginForBadge(); // 2026-11-27: вход кассира с бейджем — сохранить для входа по QR
                    _viewModel.SetLoadingStatus(Tr.T("Загрузка компании…", "Компания жүктөлүүдө…", "Loading company…", "Şirket yükleniyor…", "Kompaniya yuklanmoqda…"));
                    await CompanyInfoService.RefreshAsync(App.AuthApi, _closedCts.Token).ConfigureAwait(true);
                    App.AuditDb.LogEvent("auth", "login", new { userId }, userId);

                    // Разделение данных — ДО очистки каталога и до запуска синхронизации:
                    // сначала под рабочими путями должен оказаться набор нужной компании,
                    // и только потом кто-то начнёт в него писать.
                    AccountDataIsolation.SwitchTo(CompanyInfoService.LastCompany?.Id);
                    await AccountDataIsolation.EnsureAccountDataLoadedAsync(new Progress<string>(s => _viewModel.SetLoadingStatus(s))).ConfigureAwait(true); // 2026-10-29: «Загружаем данные аккаунта…» до открытия главного окна
                    AccountCatalogIsolation.PrepareForAuthenticatedUser("", userId);
                    App.GetRequiredService<SyncService>().Start();
                    NurMarketKassa.Services.Lan.LanSyncService.Instance.Start();
                }

                // 2026-10-23 (аудит, круг 8, В-1): после входа через окно входа id и имя кассира лежат только в сессии —
                // без этой синхронизации PosApp остаётся пустым, меню ☰ показывает «—», а следующий SyncToSession
                // затирал и сессию. Ставим ДО записи IsOfflineBootstrap ниже, чтобы она не перетёрлась из сессии.
                NurMarketKassa.App.SyncFromSession(App.GetRequiredService<IAppSession>());

                // 2026-09-09: PosApp.IsOfflineBootstrap управляет OfflineModeHelper.UseLocalOperations,
                // который уже используется по всему приложению (PosCheckoutService, CashShiftService,
                // ShiftStateService, CatalogCacheService) — включив его, автономный режим бесплатно
                // получает всю готовую офлайн-логику продаж/смен/каталога, без отдельных Local*ApiService.
                // 2026-09-10: ВАЖНО — здесь нужен именно NurMarketKassa.App (мост к PosApp), а не
                // голое "App": внутри пространства имён NurMarketKassa.AvaloniaHost.Views неквалифи-
                // цированное имя App резолвится в объемлющее NurMarketKassa.AvaloniaHost.App (свой
                // собственный, НЕСВЯЗАННЫЙ IsOfflineBootstrap в App.axaml.cs) — запись в него молча
                // никуда не долетала, из-за чего OfflineModeHelper.UseLocalOperations оставался false
                // всю автономную сессию (тот самый баг "у тебя ничего не поменялось").
                NurMarketKassa.App.IsOfflineBootstrap = isAutonomous || _viewModel.IsOfflineMode;
                NurMarketKassa.App.OfflineBootstrapMessage = isAutonomous
                    ? Tr.T("Автономный режим — работа без интернета.", "Автономдук режим — интернетсиз иштөө.", "Offline mode — working without internet.", "Çevrimdışı mod — internetsiz çalışma.", "Oflayn rejim — internetsiz ishlash.")
                    : _viewModel.IsOfflineMode
                        ? Tr.T("Нет связи с сервером. Используются локальные данные.", "Сервер менен байланыш жок. Жергиликтүү маалыматтар колдонулууда.", "No connection to the server. Using local data.", "Sunucuyla bağlantı yok. Yerel veriler kullanılıyor.", "Server bilan aloqa yo'q. Mahalliy ma'lumotlar ishlatilmoqda.")
                        : null;

                _viewModel.SetLoadingStatus(Tr.T("Загрузка кассы…", "Касса жүктөлүүдө…", "Loading the till…", "Kasa yükleniyor…", "Kassa yuklanmoqda…"));
                var mainWindow = App.ResolveMainShell();
                var shell = (IMainShell)mainWindow;
                var progress = new Progress<string>(status =>
                {
                    if (!string.IsNullOrWhiteSpace(status))
                        _viewModel.SetLoadingStatus(status);
                });

                var canOpen = await shell.InitializeApplicationAsync(progress, _closedCts.Token)
                    .ConfigureAwait(true);
                if (!canOpen)
                {
                    // 2026-11-30 (задача H): подписка истекла — остаёмся на экране входа с понятным текстом (раньше окно-«ошибка» и закрытие программы).
                    // Данные, сохранённый вход и вход в память не трогаем: после продления можно войти снова, не перезапуская программу.
                    if (StayOnLoginWhenSubscriptionBlocked(shell))
                        return;
#if NURANDROID
                    // 2026-10-04, Android-касса: своё время жизни (окна-слои), см. NurMarketKassa.AndroidDesktopLifetime.
                    if (Application.Current?.ApplicationLifetime is NurMarketKassa.IClassicDesktopStyleApplicationLifetime __shutdownDesk)
#else
                    if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime __shutdownDesk)
#endif
                        __shutdownDesk.Shutdown();
                    else
                        Close();
                    return;
                }

#if NURANDROID
                if (Application.Current?.ApplicationLifetime is NurMarketKassa.IClassicDesktopStyleApplicationLifetime __desk) __desk.MainWindow = mainWindow;
#else
                if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime __desk) __desk.MainWindow = mainWindow;
#endif
                shell.PlaceOnPrimaryScreen();
                mainWindow.Show();
                Close();
            }
            catch (Exception ex)
            {
                NurMarketKassa.Services.PosLogger.Log($"LoginWindow: сбой, показанный пользователю: {ex}", "WARNING"); // 2026-11-13 (Н-4): сырой текст — в журнал, на экран — понятный
                _enteringMain = false;
                _viewModel.ReportError(Tr.T("Не удалось загрузить кассу: ", "Кассаны жүктөө мүмкүн болгон жок: ", "Couldn't load the till: ", "Kasa yüklenemedi: ", "Kassani yuklab bo'lmadi: ") + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex));
            }
        }

        /// <summary>2026-11-30 (задача H): оболочка отказала во входе из-за истёкшей подписки (<see cref="SubscriptionLoginGate"/>) — остаёмся на экране входа с текстом причины:
        /// не закрываемся (раньше — Shutdown), не стираем сохранённый вход и данные. true — отказ был по подписке и обработан.</summary>
        private bool StayOnLoginWhenSubscriptionBlocked(IMainShell shell)
        {
            if (SubscriptionLoginGate.TakePending() is not { } notice)
                return false;
            shell.AbandonBeforeShow();
            _enteringMain = false;
            _viewModel.ReportError(notice);
            return true;
        }

        private void UpdateEmailValidIcon()
        {
            var username = _viewModel.Username;
            EmailValidIcon.IsVisible = !string.IsNullOrWhiteSpace(username) && username.Contains('@') && username.Contains('.')
                    ;
        }

        private void EmailBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _viewModel.Username = EmailBox.Text;
            UpdateEmailValidIcon();
        }

        private void PasswordBox_PasswordChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressPasswordSync || _passwordVisible)
                return;

            _viewModel.Password = PasswordBox.Text;
        }

        private void VisiblePasswordBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressPasswordSync || !_passwordVisible)
                return;

            _viewModel.Password = VisiblePasswordBox.Text;
        }

        private void RememberMeCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
                return;
            _viewModel.RememberMe = RememberMeCheckBox.IsChecked == true;
        }

        private void ClearCredentialControls()
        {
            _suppressPasswordSync = true;
            try
            {
                EmailBox.Text = "";
                PasswordBox.Text = "";
                VisiblePasswordBox.Text = "";
            }
            finally
            {
                _suppressPasswordSync = false;
            }
        }

        private void FluentField_GotFocus(object sender, GotFocusEventArgs e)
        {
            AnimateFieldBorder(GetFieldBorder(sender), true);
        }

        private void FluentField_LostFocus(object sender, RoutedEventArgs e)
        {
            AnimateFieldBorder(GetFieldBorder(sender), false);
        }

        private Border GetFieldBorder(object sender)
        {
            if (sender == EmailBox || sender == VisiblePasswordBox)
                return sender == EmailBox ? EmailFieldBorder : PasswordFieldBorder;

            if (sender == PasswordBox)
                return PasswordFieldBorder;

            return null;
        }

        private void AnimateFieldBorder(Border border, bool focused)
        {
            if (border == null) return;
            var key = focused ? "BrushFocus" : "BrushBorder";
            border.BorderBrush =
                Application.Current?.TryFindResource(key, ActualThemeVariant, out var value) == true
                && value is IBrush brush
                    ? brush
                    : focused ? Brushes.Gold : Brushes.Gray;
        }

        private void LightThemeButton_Click(object sender, RoutedEventArgs e) =>
            SetLoginTheme(dark: false);

        private void DarkThemeButton_Click(object sender, RoutedEventArgs e) =>
            SetLoginTheme(dark: true);

        private void SetLoginTheme(bool dark)
        {
            App.ApplyTheme(dark);

            var preferences = UserPreferences.Instance;
            preferences.DarkTheme = dark;
            preferences.SaveToDisk();

            UpdateThemeButtons(dark);
            EmailFieldBorder.BorderBrush = ThemeBrush("BrushBorder", Brushes.Gray);
            PasswordFieldBorder.BorderBrush = ThemeBrush("BrushBorder", Brushes.Gray);
        }

        private void UpdateThemeButtons(bool dark)
        {
            LightThemeButton.Classes.Set("selected", !dark);
            DarkThemeButton.Classes.Set("selected", dark);
            LightHeroImage.IsVisible = !dark;
            DarkHeroImage.IsVisible = dark;
            EnsureHeroImage(dark);
        }

        /// <summary>2026-12-12 (память Android, цель Sunmi T2 Mini): раньше обе картинки слева (светлая и тёмная, по ~6 МБ после распаковки) грузились разметкой,
        /// хотя видна одна. Теперь — только картинка текущей темы; вторая — при первом переключении темы. Не загрузилась — остаётся фон панели, как раньше без картинки.</summary>
        private void EnsureHeroImage(bool dark)
        {
            var image = dark ? DarkHeroImage : LightHeroImage;
            if (image.Source is not null)
                return;
            try
            {
                using var stream = Avalonia.Platform.AssetLoader.Open(new Uri(dark
                    ? "avares://NurMarketKassa.Avalonia/Assets/login-hero-dark.webp"
                    : "avares://NurMarketKassa.Avalonia/Assets/left-banner.webp"));
                image.Source = new Avalonia.Media.Imaging.Bitmap(stream);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Окно входа: картинка не загружена — {ex.Message}", "WARNING");
            }
        }

        private IBrush ThemeBrush(string key, IBrush fallback) =>
            Application.Current?.TryFindResource(key, ActualThemeVariant, out var value) == true
            && value is IBrush brush
                ? brush
                : fallback;

        private void TogglePasswordButton_Click(object sender, RoutedEventArgs e)
        {
            SetPasswordVisible(!_passwordVisible);
        }

        private void SetPasswordVisible(bool show)
        {
            _passwordVisible = show;
            TogglePasswordIcon.Text = show ? "\uED1A" : "\uE7B3";

            _suppressPasswordSync = true;
            try
            {
                if (show)
                {
                    VisiblePasswordBox.Text = PasswordBox.Text;
                    PasswordBox.IsVisible = false;
                    VisiblePasswordBox.IsVisible = true;
                    VisiblePasswordBox.Focus();
                    VisiblePasswordBox.SelectAll();
                }
                else
                {
                    PasswordBox.Text = VisiblePasswordBox.Text;
                    VisiblePasswordBox.IsVisible = false;
                    PasswordBox.IsVisible = true;
                    PasswordBox.Focus();
                    PasswordBox.SelectAll();
                }

                _viewModel.Password = show ? VisiblePasswordBox.Text : PasswordBox.Text;
            }
            finally
            {
                _suppressPasswordSync = false;
            }
        }

        private async void AdminSupport_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;

            OverlayGrid.Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0));
            OverlayGrid.IsHitTestVisible = true;

            try
            {
                var support = new AdminSupportWindow();
                // Используем await вместо GetAwaiter().GetResult()
                await support.ShowDialog(this);
            }
            finally
            {
                // Блок finally гарантирует, что затемнение снимется, 
                // даже если внутри окна произойдет ошибка
                OverlayGrid.Background = Brushes.Transparent;
                OverlayGrid.IsHitTestVisible = false;
            }
        }

        private void EmailBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Return) return;

            if (_passwordVisible)
                VisiblePasswordBox.Focus();
            else
                PasswordBox.Focus();
        }

        private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return && _viewModel.LoginCommand.CanExecute(null))
                _viewModel.LoginCommand.Execute(null);
        }

        private void VisiblePasswordBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return && _viewModel.LoginCommand.CanExecute(null))
                _viewModel.LoginCommand.Execute(null);
        }

        private async void ExitButton_Click(object sender, RoutedEventArgs e) =>
            await ConfirmAndExitAsync();

        // Fullscreen login (SystemDecorations.None, see OnLoaded) has no native
        // window chrome, so minimize/close only exist if the login screen itself
        // offers them.
        // 2026-11-11: окно на весь экран сворачивается как с панели задач (без промежуточного «окна с рамкой», см. WindowRestoreGuard.Minimize).
        private void MinimizeWindowButton_Click(object sender, RoutedEventArgs e) =>
            NurMarketKassa.AvaloniaHost.Services.WindowRestoreGuard.Minimize(this);

        private async void CloseWindowButton_Click(object sender, RoutedEventArgs e) =>
            await ConfirmAndExitAsync();

        private async Task ConfirmAndExitAsync()
        {
            var confirmed = await ExitConfirmationDialog.ConfirmExitAsync(this);
            if (!confirmed)
                return;

            // 2026-11-06: неотправленные приходы и новые товары — вопрос до закрытия, пока окно входа живо (журнал: «Cannot access a disposed object… IServiceProvider» при выходе с экрана входа).
            if (!await NurMarketKassa.AvaloniaHost.Views.BackgroundReceiptsHost.ConfirmUnsentBeforeExitAsync(this))
                return;

            ShutdownApplication();
        }

        private static void ShutdownApplication()
        {
            App.ExitWithoutLoginRedirect = true;
#if NURANDROID
            if (Application.Current?.ApplicationLifetime is NurMarketKassa.IClassicDesktopStyleApplicationLifetime desktop) // 2026-10-04: Android-касса
#else
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
#endif
                desktop.Shutdown();
            else
                Environment.Exit(0);
        }
    }
}
