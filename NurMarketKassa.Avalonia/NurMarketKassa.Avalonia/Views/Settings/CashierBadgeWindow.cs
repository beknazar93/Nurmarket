using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-11-27 (вход кассира по QR): «Сотрудники» → «QR для входа» в программе владельца. Выпустить бейдж (прежний
/// перестаёт работать), срок действия по желанию, PIN по желанию («QR + PIN»), отозвать, сохранить картинку бейджа (PNG) для печати.
/// Код показывается ОДИН раз — в реестре магазина (UserPreferences.CashierBadgesJson → облако → все кассы) только его хэш.</summary>
internal sealed class CashierBadgeWindow : Window
{
    private readonly string _employeeId;
    private readonly string _name;
    private readonly string? _login;
    // 2026-12-05 (просьба владельца): то же окно выпускает «QR для подтверждения удалений» — свой реестр, только локальная схема, войти по такому QR нельзя.
    private readonly bool _approval;
    private readonly TextBlock _status = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _validity = new() { MinHeight = 44, MinWidth = 220 };
    private readonly TextBox _pin;
    private readonly TextBlock _error;
    private readonly ReceiptQrView _qr = new() { Size = 220, Dark = Brushes.Black, Light = Brushes.White };
    private readonly Border _qrFrame;
    private readonly TextBlock _qrHint = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly Button _revoke;
    private readonly Button _save;
    // 2026-12-01 (1.18.0): «Напечатать…» и «Отправить…» — A4 / чековая лента / PDF / картинка в буфер. Активны только пока QR выпущен и показан в окне.
    private readonly Button _print;
    private readonly Button _send;
    private readonly TextBlock _notice = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private MenuItem? _openFolderItem;
    private DateTimeOffset? _issuedUntil;
    private string? _lastSavedPath;
    private string? _clipboardTemp;
    private string? _code;

    // Подмены для проверок (настоящий принтер, диалог файла и буфер обмена в тестах не нужны); в программе — null.
    internal static Func<Window, Task<string?>>? PickPrinterOverride;
    internal static Func<string, string, Task<string?>>? SavePathOverride;
    internal static Func<CashierBadgeCard, Task<string?>>? PrintRibbonOverride;
    internal static Func<string, CashierBadgeCard, Task<string?>>? PrintA4Override;
    internal static Func<byte[], Task<bool>>? CopyImageOverride;
    private TextBlock? _about;
    private string? _aboutLocal;
    // 2026-11-28 (ответ Умара 28.11, бейджи на сервере): сервер объявил badge_login — выпуск/отзыв идут на сервер (users/employees/{id}/badges/), реестр кассы не пишется.
    private bool _serverMode;
    private bool _serverLoaded;
    private CashierBadgeServer.ServerBadge? _serverActive;

    private static readonly (int Days, Func<string> Text)[] Validities =
    {
        (0, () => Tr.T("Бессрочно", "Мөөнөтсүз", "No expiry", "Süresiz", "Muddatsiz")),
        (30, () => Tr.T("30 дней", "30 күн", "30 days", "30 gün", "30 kun")),
        (90, () => Tr.T("90 дней", "90 күн", "90 days", "90 gün", "90 kun")),
        (365, () => Tr.T("1 год", "1 жыл", "1 year", "1 yıl", "1 yil")),
    };

    /// <summary>2026-12-04 (1.18.2, задача 6): бейдж, выпущенный в этом окне и не отозванный, — его забирает «Памятка входа», открывшая окно. Живёт только в памяти.</summary>
    public CashierBadgeCard? IssuedCard { get; private set; }

    /// <summary>Реестр, с которым работает окно: бейджи входа или «QR для подтверждения удалений» (<see cref="_approval"/>).</summary>
    private string? RegistryJson
    {
        get => _approval ? UserPreferences.Instance.RemovalApprovalBadgesJson : UserPreferences.Instance.CashierBadgesJson;
        set
        {
            if (_approval)
                UserPreferences.Instance.RemovalApprovalBadgesJson = value;
            else
                UserPreferences.Instance.CashierBadgesJson = value;
        }
    }

    public CashierBadgeWindow(string employeeId, string name, string? login) : this(employeeId, name, login, removalApproval: false)
    {
    }

    // 2026-12-05: «QR для подтверждения удалений» — отдельной перегрузкой, прежний конструктор из трёх параметров остаётся (его создают и тесты через Activator).
    public CashierBadgeWindow(string employeeId, string name, string? login, bool removalApproval)
    {
        _approval = removalApproval;
        _employeeId = employeeId;
        _name = string.IsNullOrWhiteSpace(name) ? (login ?? "") : name.Trim();
        _login = login;
        Title = removalApproval
            ? Tr.T("QR для подтверждения удалений", "Өчүрүүнү ырастоо үчүн QR", "Removal approval QR", "Silme onayı QR'ı", "O'chirishni tasdiqlash QR'i")
            : Tr.T("QR для входа", "Кирүү үчүн QR", "Sign-in QR", "Giriş QR'ı", "Kirish uchun QR");
        SectionCards.AsModal(this, 780); // 2026-11-27 (живая проверка 1.17.97, D6): после выпуска QR внизу 4 кнопки — при 640 «Выпустить QR» обрезалась справа

        foreach (var v in Validities)
            _validity.Items.Add(v.Text());
        _validity.SelectedIndex = 0;
        Avalonia.Automation.AutomationProperties.SetName(_validity, Tr.T("Срок действия", "Мөөнөтү", "Valid for", "Geçerlilik", "Amal qilish muddati"));

        _pin = SectionCards.Field(new TextBox
        {
            PasswordChar = '●',
            MaxLength = CashierBadgeRegistry.PinMaxLength,
            MinWidth = 160,
            Watermark = Tr.T("PIN (необязательно)", "PIN (милдеттүү эмес)", "PIN (optional)", "PIN (isteğe bağlı)", "PIN (ixtiyoriy)"),
        });
        Avalonia.Automation.AutomationProperties.SetName(_pin, Tr.T("PIN бейджа", "Бейдждин PIN-коду", "Badge PIN", "Rozet PIN'i", "Beydj PIN-kodi"));
        _error = SectionCards.ErrorText(this);

        _qrFrame = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(12), Padding = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Left, Child = _qr, IsVisible = false,
        };
        Avalonia.Automation.AutomationProperties.SetName(_qrFrame, Tr.T("QR-бейдж кассира", "Кассирдин QR-бейджи", "Cashier QR badge", "Kasiyer QR rozeti", "Kassir QR-beydji"));
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("BrushText"));
        _qrHint.Bind(TextBlock.ForegroundProperty, _qrHint.GetResourceObservable("BrushTextSoft"));

        var about = new TextBlock
        {
            Text = Tr.T("Кассир подносит QR к сканеру на экране входа кассы — касса открывается от его имени, с его правами. В QR нет пароля: это случайный ключ, касса хранит только его отпечаток. Первый раз на каждой кассе (и снова, только если истечёт вход NurCRM) кассир один раз вводит пароль. Потерял бейдж — нажмите «Отозвать».",
                "Кассир кассанын кирүү экранында QR'ды сканерге жакындатат — касса анын атынан, анын укуктары менен ачылат. QR'да сырсөз жок: бул кокус ачкыч, касса анын изин гана сактайт. Ар бир кассада биринчи жолу (жана NurCRM кирүүсүнүн мөөнөтү бүтсө гана кайра) кассир сырсөздү бир жолу киргизет. Бейджди жоготсо — «Жокко чыгаруу» басыңыз.",
                "The cashier holds the QR to the scanner on the till's sign-in screen — the till opens in their name, with their rights. The QR holds no password: it is a random key, the till keeps only its fingerprint. The first time on each till (and again only if the NurCRM sign-in expires) the cashier enters the password once. Badge lost — press “Revoke”.",
                "Kasiyer QR'ı kasa giriş ekranında tarayıcıya tutar — kasa onun adına, onun yetkileriyle açılır. QR'da şifre yok: rastgele bir anahtardır, kasa yalnızca parmak izini saklar. Her kasada ilk kez (ve yalnızca NurCRM girişinin süresi dolarsa yeniden) kasiyer şifreyi bir kez girer. Rozet kaybolursa «İptal et»e basın.",
                "Kassir QR'ni kassaning kirish ekranida skanerga yaqinlashtiradi — kassa uning nomidan, uning huquqlari bilan ochiladi. QR'da parol yo'q: bu tasodifiy kalit, kassa faqat uning izini saqlaydi. Har bir kassada birinchi marta (va faqat NurCRM kirish muddati tugasa qayta) kassir parolni bir marta kiritadi. Beydj yo'qolsa — «Bekor qilish»ni bosing."),
            FontSize = 13, TextWrapping = TextWrapping.Wrap,
        };
        if (_approval)
            about.Text = Tr.T("Этим QR вы подтверждаете удаление товара из чека на кассе кассира: отсканируйте его в окне кода или PIN. Войти в кассу по нему нельзя. Касса проверяет QR на сервере NurCRM — нужна связь, и вы должны оставаться администратором или владельцем. Храните как ключ; PIN защитит, если QR сфотографируют. Потеряли — нажмите «Отозвать».",
                "Бул QR менен кассирдин кассасында чектен товарды өчүрүүнү ырастайсыз: аны код же PIN терезесинде сканерлеңиз. Ал менен кассага кирүүгө болбойт. Касса QR'ды NurCRM серверинде текшерет — байланыш керек жана сиз администратор же ээси бойдон калышыңыз керек. Ачкыч катары сактаңыз; QR сүрөткө тартылса PIN коргойт. Жоготсоңуз — «Жокко чыгаруу» басыңыз.",
                "With this QR you approve removing an item from a receipt on a cashier's till: scan it in the code or PIN window. It cannot sign in to the till. The till checks the QR on the NurCRM server — a connection is needed and you must still be an administrator or the owner. Keep it like a key; a PIN protects you if the QR is photographed. Lost — press “Revoke”.",
                "Bu QR ile kasiyerin kasasında fişten ürün silmeyi onaylarsınız: kod veya PIN penceresinde okutun. Bununla kasaya giriş yapılamaz. Kasa QR'ı NurCRM sunucusunda doğrular — bağlantı gerekir ve hâlâ yönetici veya sahip olmalısınız. Anahtar gibi saklayın; QR fotoğraflanırsa PIN korur. Kaybolursa «İptal et»e basın.",
                "Bu QR bilan kassir kassasida chekdan mahsulot o'chirishni tasdiqlaysiz: uni kod yoki PIN oynasida skanerlang. U bilan kassaga kirib bo'lmaydi. Kassa QR'ni NurCRM serverida tekshiradi — aloqa kerak va siz hali ham administrator yoki egasi bo'lishingiz kerak. Kalit kabi saqlang; QR suratga olinsa PIN himoya qiladi. Yo'qolsa — «Bekor qilish»ni bosing.");
        about.Bind(TextBlock.ForegroundProperty, about.GetResourceObservable("BrushTextSoft"));
        _about = about;

        var options = new WrapPanel { Orientation = Orientation.Horizontal };
        options.Children.Add(Labeled(Tr.T("Срок действия", "Мөөнөтү", "Valid for", "Geçerlilik", "Amal qilish muddati"), _validity));
        options.Children.Add(Labeled(Tr.T("PIN после QR (4–8 цифр)", "QR'дан кийин PIN (4–8 сан)", "PIN after QR (4–8 digits)", "QR'dan sonra PIN (4–8 hane)", "QR'dan keyin PIN (4–8 raqam)"), _pin));

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(_status);
        content.Children.Add(about);
        content.Children.Add(options);
        content.Children.Add(_error);
        content.Children.Add(_qrFrame);
        content.Children.Add(_qrHint);

        // 2026-12-01 (1.18.0): действия с готовым бейджем — отдельным рядом (в подвале шесть кнопок не помещаются); WrapPanel переносит их, а не обрезает.
        _save = SectionCards.Secondary(Tr.T("Сохранить картинку", "Сүрөттү сактоо", "Save image", "Resmi kaydet", "Rasmni saqlash"));
        _save.Click += async (_, _) => await GuardAsync(SavePngAsync);
        _print = SectionCards.Secondary(Tr.T("Напечатать…", "Басып чыгаруу…", "Print…", "Yazdır…", "Chop etish…"));
        _send = SectionCards.Secondary(Tr.T("Отправить…", "Жөнөтүү…", "Send…", "Gönder…", "Yuborish…"));
        _print.Flyout = BuildPrintMenu();
        _send.Flyout = BuildSendMenu();
        var outputs = new WrapPanel { Orientation = Orientation.Horizontal }; // 2026-12-01: отступы — в обёртках, а не в Margin кнопок (иначе DesiredSize кнопки шире её рамки)
        foreach (var b in new[] { _save, _print, _send })
            outputs.Children.Add(new Border { Margin = new Thickness(0, 0, 12, 8), Child = b });
        content.Children.Add(outputs);
        _notice.Bind(TextBlock.ForegroundProperty, _notice.GetResourceObservable("BrushTextSoft"));
        content.Children.Add(_notice);

        var issue = SectionCards.Primary(Tr.T("Выпустить QR", "QR чыгаруу", "Issue QR", "QR oluştur", "QR chiqarish"));
        issue.Click += async (_, _) => await IssueAsync();
        _revoke = SectionCards.Danger(Tr.T("Отозвать", "Жокко чыгаруу", "Revoke", "İptal et", "Bekor qilish"));
        _revoke.Click += async (_, _) => await RevokeAsync();
        var close = SectionCards.Cancel(Tr.T("Готово", "Даяр", "Done", "Tamam", "Tayyor"));
        close.Click += (_, _) => Close();

        Content = SectionCards.Shell(Title!, _name, content, SectionCards.Buttons(close, _revoke, issue));
        RefreshOutputs();
        _serverMode = !_approval && CashierBadgeServer.IssueSupported;
        if (_serverMode)
        {
            _aboutLocal = about.Text;
            about.Text = Tr.T("Кассир подносит QR к сканеру на экране входа кассы — касса открывается от его имени, с его правами. QR проверяет сервер NurCRM, поэтому бейдж работает на любой кассе компании сразу после выпуска, а отозванный перестаёт работать сразу везде. В QR нет пароля: это случайный ключ, он показывается один раз. Потерял бейдж — нажмите «Отозвать».",
                "Кассир кассанын кирүү экранында QR'ды сканерге жакындатат — касса анын атынан, анын укуктары менен ачылат. QR'ды NurCRM сервери текшерет, ошондуктан бейдж чыгарылган замат компаниянын каалаган кассасында иштейт, ал эми жокко чыгарылганы дароо баардык жерде токтойт. QR'да сырсөз жок: бул кокус ачкыч, ал бир жолу көрсөтүлөт. Бейджди жоготсо — «Жокко чыгаруу» басыңыз.",
                "The cashier holds the QR to the scanner on the till's sign-in screen — the till opens in their name, with their rights. The NurCRM server checks the QR, so the badge works on any till of the company right after issuing, and a revoked one stops working everywhere at once. The QR holds no password: it is a random key shown once. Badge lost — press “Revoke”.",
                "Kasiyer QR'ı kasa giriş ekranında tarayıcıya tutar — kasa onun adına, onun yetkileriyle açılır. QR'ı NurCRM sunucusu doğrular; bu yüzden rozet oluşturulduktan hemen sonra şirketin her kasasında çalışır, iptal edilen ise her yerde anında durur. QR'da şifre yok: bir kez gösterilen rastgele bir anahtardır. Rozet kaybolursa «İptal et»e basın.",
                "Kassir QR'ni kassaning kirish ekranida skanerga yaqinlashtiradi — kassa uning nomidan, uning huquqlari bilan ochiladi. QR'ni NurCRM serveri tekshiradi, shuning uchun beydj chiqarilgan zahoti kompaniyaning istalgan kassasida ishlaydi, bekor qilingani esa hamma joyda darhol to'xtaydi. QR'da parol yo'q: bu bir marta ko'rsatiladigan tasodifiy kalit. Beydj yo'qolsa — «Bekor qilish»ni bosing.");
            _ = LoadServerStatusAsync();
        }
        RefreshStatus();
        Closed += (_, _) =>
        {
            _code = null; // код живёт только пока открыто окно
            if (_clipboardTemp is not null)
                try { File.Delete(_clipboardTemp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }

    /// <summary>2026-11-28: действующий бейдж сотрудника на сервере (GET users/employees/{id}/badges/). 404 — сервер этот адрес не знает: окно работает по-старому (реестр кассы).</summary>
    private async Task LoadServerStatusAsync()
    {
        try
        {
            var list = await CashierBadgeServer.ListAsync(App.GetRequiredService<NurMarketApiClient>(), _employeeId);
            _serverActive = list.Where(b => b.IsActive).OrderByDescending(b => b.CreatedAt ?? DateTimeOffset.MinValue).FirstOrDefault();
            _serverLoaded = true;
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            _serverMode = false; // старый сервер — прежняя схема
            if (_about is not null && _aboutLocal is not null)
                _about.Text = _aboutLocal;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"QR-бейджи: список с сервера не получен ({ex.GetType().Name}).", "STAFF");
            _serverLoaded = true; // статус неизвестен — окно не зависает, выпускать можно
        }
        RefreshStatus();
    }

    private static Control Labeled(string label, Control field)
    {
        var t = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
        return new StackPanel { Margin = new Thickness(0, 0, 16, 0), Children = { t, field } };
    }

    private void RefreshStatus()
    {
        if (_serverMode)
        {
            RefreshServerStatus();
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var active = CashierBadgeRegistry.ActiveFor(CashierBadgeRegistry.Parse(RegistryJson), _employeeId, now);
        _revoke.IsVisible = active is not null;
        if (active is null)
        {
            _status.Text = Tr.T("Действующего QR-бейджа нет.", "Иштеп жаткан QR-бейдж жок.", "No active QR badge.", "Geçerli QR rozet yok.", "Amaldagi QR-beydj yo'q.");
            return;
        }
        var created = DateTimeOffset.FromUnixTimeMilliseconds(active.CreatedAt).ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        var until = active.ExpiresAt is { } exp
            ? DateTimeOffset.FromUnixTimeMilliseconds(exp).ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : null;
        var pin = active.RequiresPin
            ? Tr.T(", с PIN", ", PIN менен", ", with PIN", ", PIN'li", ", PIN bilan")
            : "";
        _status.Text = until is null
            ? Tr.T($"QR-бейдж действует: выпущен {created}, бессрочно{pin}.", $"QR-бейдж иштейт: {created} чыгарылган, мөөнөтсүз{pin}.", $"QR badge is active: issued {created}, no expiry{pin}.",
                $"QR rozet geçerli: {created} oluşturuldu, süresiz{pin}.", $"QR-beydj amalda: {created} da chiqarilgan, muddatsiz{pin}.")
            : Tr.T($"QR-бейдж действует: выпущен {created}, до {until}{pin}.", $"QR-бейдж иштейт: {created} чыгарылган, {until} чейин{pin}.", $"QR badge is active: issued {created}, until {until}{pin}.",
                $"QR rozet geçerli: {created} oluşturuldu, {until} tarihine kadar{pin}.", $"QR-beydj amalda: {created} da chiqarilgan, {until} gacha{pin}.");
    }

    /// <summary>2026-11-28: статус по данным сервера. Бейджи, выпущенные раньше в самой кассе (реестр магазина), серверу неизвестны — подсказка «перевыпустите».</summary>
    private void RefreshServerStatus()
    {
        if (!_serverLoaded)
        {
            _revoke.IsVisible = false;
            _status.Text = Tr.T("Проверяю QR-бейдж на сервере…", "QR-бейдж серверде текшерилүүдө…", "Checking the QR badge on the server…", "QR rozet sunucuda kontrol ediliyor…", "QR-beydj serverda tekshirilmoqda…");
            return;
        }
        _revoke.IsVisible = _serverActive is not null;
        if (_serverActive is null)
        {
            _status.Text = Tr.T("Действующего QR-бейджа нет.", "Иштеп жаткан QR-бейдж жок.", "No active QR badge.", "Geçerli QR rozet yok.", "Amaldagi QR-beydj yo'q.");
            if (CashierBadgeRegistry.ActiveFor(CashierBadgeRegistry.Parse(UserPreferences.Instance.CashierBadgesJson), _employeeId, DateTimeOffset.UtcNow) is not null)
                _status.Text += "\n" + Tr.T("Бейдж, выпущенный раньше в кассе, серверу неизвестен и по серверной схеме не работает — перевыпустите его кнопкой «Выпустить QR».",
                    "Мурда кассада чыгарылган бейдж серверге белгисиз жана сервердик схема боюнча иштебейт — аны «QR чыгаруу» баскычы менен кайра чыгарыңыз.",
                    "A badge issued earlier in the till is unknown to the server and does not work under the server scheme — reissue it with the “Issue QR” button.",
                    "Daha önce kasada oluşturulan rozet sunucu tarafından bilinmiyor ve sunucu şemasında çalışmaz — «QR oluştur» düğmesiyle yeniden oluşturun.",
                    "Avval kassada chiqarilgan beydj serverga noma'lum va server sxemasida ishlamaydi — uni «QR chiqarish» tugmasi bilan qayta chiqaring.");
            return;
        }
        var created = _serverActive.CreatedAt is { } c ? c.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "?";
        var until = _serverActive.ExpiresAt is { } exp ? exp.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : null;
        var pin = _serverActive.RequirePin
            ? Tr.T(", с PIN", ", PIN менен", ", with PIN", ", PIN'li", ", PIN bilan")
            : "";
        _status.Text = until is null
            ? Tr.T($"QR-бейдж действует: выпущен {created}, бессрочно{pin}.", $"QR-бейдж иштейт: {created} чыгарылган, мөөнөтсүз{pin}.", $"QR badge is active: issued {created}, no expiry{pin}.",
                $"QR rozet geçerli: {created} oluşturuldu, süresiz{pin}.", $"QR-beydj amalda: {created} da chiqarilgan, muddatsiz{pin}.")
            : Tr.T($"QR-бейдж действует: выпущен {created}, до {until}{pin}.", $"QR-бейдж иштейт: {created} чыгарылган, {until} чейин{pin}.", $"QR badge is active: issued {created}, until {until}{pin}.",
                $"QR rozet geçerli: {created} oluşturuldu, {until} tarihine kadar{pin}.", $"QR-beydj amalda: {created} da chiqarilgan, {until} gacha{pin}.");
    }

    /// <summary>Общие настройки магазина получены и их можно менять (владелец/администратор) — иначе реестр не трогаем.</summary>
    private bool CanWrite()
    {
        if (!SettingsCloudSync.CompanySettingsLoaded)
        {
            SectionCards.ShowError(_error, Tr.T("Настройки магазина ещё загружаются с сервера — подождите несколько секунд и повторите.", "Дүкөндүн жөндөөлөрү серверден жүктөлүп жатат — бир нече секунд күтүп, кайталаңыз.",
                "Shop settings are still loading from the server — wait a few seconds and try again.", "Mağaza ayarları hâlâ sunucudan yükleniyor — birkaç saniye bekleyip tekrar deneyin.", "Do'kon sozlamalari hali serverdan yuklanmoqda — bir necha soniya kutib, qayta urinib ko'ring."));
            return false;
        }
        if (!SettingsCloudSync.CompanySettingsWritable)
        {
            SectionCards.ShowError(_error, Tr.T("Выпускать QR-бейджи может только владелец или администратор.", "QR-бейджтерди ээси же администратор гана чыгара алат.",
                "Only the owner or an administrator can issue QR badges.", "QR rozetleri yalnızca sahip veya yönetici oluşturabilir.", "QR-beydjlarni faqat egasi yoki administrator chiqara oladi."));
            return false;
        }
        return true;
    }

    private async Task IssueAsync()
    {
        SectionCards.ShowError(_error, null);
        if (!_serverMode && !CanWrite()) // серверная схема: права проверяет сервер (владелец, администратор, «Редактирование сотрудников»)
            return;
        var pin = (_pin.Text ?? "").Trim();
        if (pin.Length > 0 && !CashierBadgeRegistry.IsValidPin(pin))
        {
            SectionCards.ShowError(_error, Tr.T("PIN — от 4 до 8 цифр (или оставьте поле пустым).", "PIN — 4төн 8ге чейин сан (же талааны бош калтырыңыз).",
                "PIN must be 4 to 8 digits (or leave it empty).", "PIN 4 ile 8 hane arası olmalı (veya boş bırakın).", "PIN — 4 dan 8 gacha raqam (yoki maydonni bo'sh qoldiring)."), _pin);
            return;
        }
        if (_serverMode)
        {
            await IssueServerAsync(pin);
            return;
        }
        var prefs = UserPreferences.Instance;
        var now = DateTimeOffset.UtcNow;
        var current = CashierBadgeRegistry.Parse(RegistryJson);
        if (CashierBadgeRegistry.ActiveFor(current, _employeeId, now) is not null)
        {
            var ok = await PosConfirmDialog.ShowModalAsync(this,
                Tr.T("Выпустить новый QR?", "Жаңы QR чыгарылсынбы?", "Issue a new QR?", "Yeni QR oluşturulsun mu?", "Yangi QR chiqarilsinmi?"),
                Tr.T("Прежний QR-бейдж этого сотрудника перестанет работать на всех кассах.", "Бул кызматкердин мурунку QR-бейджи бардык кассаларда иштебей калат.",
                    "This employee's previous QR badge will stop working on all tills.", "Bu personelin önceki QR rozeti tüm kasalarda çalışmayı durduracak.", "Bu xodimning oldingi QR-beydji barcha kassalarda ishlamay qoladi."),
                Tr.T("Выпустить", "Чыгаруу", "Issue", "Oluştur", "Chiqarish"),
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                PosConfirmAccent.Danger, enterCancels: true);
            if (!ok)
                return;
        }
        var days = Validities[Math.Clamp(_validity.SelectedIndex, 0, Validities.Length - 1)].Days;
        var (list, code, record) = CashierBadgeRegistry.Issue(current, _employeeId, _name, _login, now,
            days > 0 ? TimeSpan.FromDays(days) : null, pin.Length > 0 ? pin : null);
        RegistryJson = CashierBadgeRegistry.Serialize(list);
        prefs.SaveToDisk();
        _pin.Text = "";
        PosLogger.Log($"{(_approval ? "QR для подтверждения удалений" : "QR-бейдж")} выпущен (бейдж {CashierBadgeCode.Mask(record.Id)}, срок {(days > 0 ? days + " дн." : "бессрочно")}, PIN {(record.RequiresPin ? "да" : "нет")}).", "STAFF");

        _code = code;
        _qr.Data = code;
        _qrFrame.IsVisible = true;
        _issuedUntil = days > 0 ? DateTimeOffset.UtcNow.AddDays(days) : null;
        IssuedCard = Card();
        RefreshOutputs();
        _qrHint.Text = Tr.T("QR показан один раз: сохраните картинку и распечатайте (или покажите кассиру). Потеряли — выпустите новый. Кассы получат бейдж при следующем обновлении настроек (вход или до минуты).",
            "QR бир жолу көрсөтүлөт: сүрөттү сактап, басып чыгарыңыз (же кассирге көрсөтүңүз). Жоготсоңуз — жаңысын чыгарыңыз. Кассалар бейджди жөндөөлөр кийинки жаңыртылганда алат (кирүүдө же бир мүнөткө чейин).",
            "The QR is shown once: save the image and print it (or show it to the cashier). Lost — issue a new one. Tills receive the badge at the next settings update (sign-in or within a minute).",
            "QR bir kez gösterilir: resmi kaydedip yazdırın (veya kasiyere gösterin). Kaybolursa yenisini oluşturun. Kasalar rozeti bir sonraki ayar güncellemesinde alır (girişte veya bir dakika içinde).",
            "QR bir marta ko'rsatiladi: rasmni saqlab, chop eting (yoki kassirga ko'rsating). Yo'qolsa — yangisini chiqaring. Kassalar beydjni sozlamalar keyingi yangilanganda oladi (kirishda yoki bir daqiqagacha).");
        if (_approval)
            _qrHint.Text = Tr.T("QR показан один раз: сохраните картинку или распечатайте. Потеряли — выпустите новый. Подтверждать им можно, когда настройки уйдут на сервер (обычно до минуты).",
                "QR бир жолу көрсөтүлөт: сүрөттү сактаңыз же басып чыгарыңыз. Жоготсоңуз — жаңысын чыгарыңыз. Жөндөөлөр серверге жөнөтүлгөндө (адатта бир мүнөткө чейин) ырастоого болот.",
                "The QR is shown once: save the image or print it. Lost — issue a new one. It can approve once the settings reach the server (usually within a minute).",
                "QR bir kez gösterilir: resmi kaydedin veya yazdırın. Kaybolursa yenisini oluşturun. Ayarlar sunucuya ulaşınca (genellikle bir dakika içinde) onay verebilir.",
                "QR bir marta ko'rsatiladi: rasmni saqlang yoki chop eting. Yo'qolsa — yangisini chiqaring. Sozlamalar serverga yetgach (odatda bir daqiqagacha) tasdiqlash mumkin.");
        RefreshStatus();
    }

    private async Task RevokeAsync()
    {
        SectionCards.ShowError(_error, null);
        if (_serverMode)
        {
            await RevokeServerAsync();
            return;
        }
        if (!CanWrite())
            return;
        var ok = await PosConfirmDialog.ShowModalAsync(this,
            Tr.T("Отозвать QR-бейдж?", "QR-бейдж жокко чыгарылсынбы?", "Revoke the QR badge?", "QR rozet iptal edilsin mi?", "QR-beydj bekor qilinsinmi?"),
            _approval ? Tr.T("Этим QR больше нельзя будет подтверждать удаления.", "Бул QR менен өчүрүүнү ырастоого болбой калат.", "This QR will no longer approve removals.",
                "Bu QR artık silmeyi onaylayamayacak.", "Bu QR endi o'chirishni tasdiqlay olmaydi.")
            : Tr.T("По этому QR больше нельзя будет войти ни на одной кассе (кассы узнают при следующем обновлении настроек). Вход паролем остаётся.",
                "Бул QR менен эч бир кассага кирүүгө болбой калат (кассалар жөндөөлөр кийинки жаңыртылганда билет). Сырсөз менен кирүү калат.",
                "No till will accept this QR any more (tills learn of it at the next settings update). Password sign-in stays.",
                "Bu QR ile artık hiçbir kasaya girilemeyecek (kasalar bir sonraki ayar güncellemesinde öğrenir). Şifreyle giriş kalır.",
                "Bu QR bilan endi hech bir kassaga kirib bo'lmaydi (kassalar sozlamalar keyingi yangilanganda biladi). Parol bilan kirish qoladi."),
            Tr.T("Отозвать", "Жокко чыгаруу", "Revoke", "İptal et", "Bekor qilish"),
            Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
            PosConfirmAccent.Danger, enterCancels: true);
        if (!ok)
            return;
        var prefs = UserPreferences.Instance;
        var list = CashierBadgeRegistry.Parse(RegistryJson);
        if (CashierBadgeRegistry.Revoke(list, _employeeId, DateTimeOffset.UtcNow))
        {
            RegistryJson = CashierBadgeRegistry.Serialize(list);
            prefs.SaveToDisk();
            PosLogger.Log("QR-бейдж сотрудника отозван.", "STAFF");
        }
        _code = null;
        IssuedCard = null;
        _qr.Data = null;
        _qrFrame.IsVisible = false;
        RefreshOutputs();
        _qrHint.Text = "";
        RefreshStatus();
    }

    /// <summary>2026-11-28: выпуск через сервер (POST users/employees/{id}/badges/): срок и PIN — в теле, код приходит один раз. Прежний действующий бейдж сотрудника сервер отзывает сам.
    /// 404 на адресе — сервер бейджей не знает: окно переходит на прежнюю схему и просит нажать ещё раз.</summary>
    private async Task IssueServerAsync(string pin)
    {
        if (_serverActive is not null)
        {
            var ok = await PosConfirmDialog.ShowModalAsync(this,
                Tr.T("Выпустить новый QR?", "Жаңы QR чыгарылсынбы?", "Issue a new QR?", "Yeni QR oluşturulsun mu?", "Yangi QR chiqarilsinmi?"),
                Tr.T("Прежний QR-бейдж этого сотрудника перестанет работать на всех кассах.", "Бул кызматкердин мурунку QR-бейджи бардык кассаларда иштебей калат.",
                    "This employee's previous QR badge will stop working on all tills.", "Bu personelin önceki QR rozeti tüm kasalarda çalışmayı durduracak.", "Bu xodimning oldingi QR-beydji barcha kassalarda ishlamay qoladi."),
                Tr.T("Выпустить", "Чыгаруу", "Issue", "Oluştur", "Chiqarish"),
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                PosConfirmAccent.Danger, enterCancels: true);
            if (!ok)
                return;
        }
        var days = Validities[Math.Clamp(_validity.SelectedIndex, 0, Validities.Length - 1)].Days;
        try
        {
            var (badge, code) = await CashierBadgeServer.IssueAsync(App.GetRequiredService<NurMarketApiClient>(), _employeeId,
                days > 0 ? DateTimeOffset.UtcNow.AddDays(days) : null, pin.Length > 0 ? pin : null);
            _pin.Text = "";
            PosLogger.Log($"QR-бейдж выпущен на сервере (срок {(days > 0 ? days + " дн." : "бессрочно")}, PIN {(pin.Length > 0 ? "да" : "нет")}).", "STAFF");
            _code = code;
            _qr.Data = code;
            _qrFrame.IsVisible = true;
            _issuedUntil = days > 0 ? DateTimeOffset.UtcNow.AddDays(days) : null;
            IssuedCard = Card();
            RefreshOutputs();
            _qrHint.Text = Tr.T("QR показан один раз: сохраните картинку и распечатайте (или покажите кассиру). Потеряли — выпустите новый. Бейдж уже работает на всех кассах компании.",
                "QR бир жолу көрсөтүлөт: сүрөттү сактап, басып чыгарыңыз (же кассирге көрсөтүңүз). Жоготсоңуз — жаңысын чыгарыңыз. Бейдж компаниянын бардык кассаларында иштейт.",
                "The QR is shown once: save the image and print it (or show it to the cashier). Lost — issue a new one. The badge already works on every till of the company.",
                "QR bir kez gösterilir: resmi kaydedip yazdırın (veya kasiyere gösterin). Kaybolursa yenisini oluşturun. Rozet şirketin tüm kasalarında şimdiden çalışır.",
                "QR bir marta ko'rsatiladi: rasmni saqlab, chop eting (yoki kassirga ko'rsating). Yo'qolsa — yangisini chiqaring. Beydj kompaniyaning barcha kassalarida allaqachon ishlaydi.");
            _serverActive = badge is { IsActive: true } ? badge : null;
            _serverLoaded = true;
            RefreshStatus();
            _ = LoadServerStatusAsync(); // свежий статус (срок, PIN) с сервера
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            _serverMode = false;
            if (_about is not null && _aboutLocal is not null)
                _about.Text = _aboutLocal;
            RefreshStatus();
            SectionCards.ShowError(_error, Tr.T("Сервер не поддерживает выпуск бейджей — нажмите «Выпустить QR» ещё раз (бейдж будет только для касс этого магазина).",
                "Сервер бейджтерди чыгарууну колдобойт — «QR чыгаруу» баскычын дагы бир жолу басыңыз (бейдж бул дүкөндүн кассалары үчүн гана болот).",
                "The server does not support issuing badges — press “Issue QR” again (the badge will work only on this shop's tills).",
                "Sunucu rozet oluşturmayı desteklemiyor — «QR oluştur»a yeniden basın (rozet yalnızca bu mağazanın kasalarında çalışır).",
                "Server beydj chiqarishni qo'llab-quvvatlamaydi — «QR chiqarish»ni yana bosing (beydj faqat shu do'kon kassalarida ishlaydi)."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"QR-бейдж: выпуск на сервере не удался ({ex.GetType().Name}).", "STAFF");
            SectionCards.ShowError(_error, CashierBadgeServer.IssueErrorMessage(ex));
        }
    }

    /// <summary>2026-11-28: отзыв на сервере (DELETE users/employees/{id}/badges/{badge_id}/) — сразу на всех кассах.</summary>
    private async Task RevokeServerAsync()
    {
        if (_serverActive is not { } active)
            return;
        var ok = await PosConfirmDialog.ShowModalAsync(this,
            Tr.T("Отозвать QR-бейдж?", "QR-бейдж жокко чыгарылсынбы?", "Revoke the QR badge?", "QR rozet iptal edilsin mi?", "QR-beydj bekor qilinsinmi?"),
            Tr.T("По этому QR больше нельзя будет войти ни на одной кассе — сразу. Вход паролем остаётся.",
                "Бул QR менен эч бир кассага кирүүгө болбой калат — дароо. Сырсөз менен кирүү калат.",
                "No till will accept this QR any more — immediately. Password sign-in stays.",
                "Bu QR ile artık hiçbir kasaya girilemeyecek — hemen. Şifreyle giriş kalır.",
                "Bu QR bilan endi hech bir kassaga kirib bo'lmaydi — darhol. Parol bilan kirish qoladi."),
            Tr.T("Отозвать", "Жокко чыгаруу", "Revoke", "İptal et", "Bekor qilish"),
            Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
            PosConfirmAccent.Danger, enterCancels: true);
        if (!ok)
            return;
        try
        {
            await CashierBadgeServer.RevokeAsync(App.GetRequiredService<NurMarketApiClient>(), _employeeId, active.Id);
            PosLogger.Log("QR-бейдж сотрудника отозван на сервере.", "STAFF");
            _serverActive = null;
            _code = null;
            IssuedCard = null;
            _qr.Data = null;
            _qrFrame.IsVisible = false;
            RefreshOutputs();
            _qrHint.Text = "";
            RefreshStatus();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"QR-бейдж: отзыв на сервере не удался ({ex.GetType().Name}).", "STAFF");
            SectionCards.ShowError(_error, CashierBadgeServer.IssueErrorMessage(ex));
        }
    }

    /// <summary>Картинка бейджа 600×760: QR, имя сотрудника, подпись. Код в картинке — тот же ключ, храните её как ключ.</summary>
    private async Task SavePngAsync()
    {
        if (_code is null)
            return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.T("Сохранить QR-бейдж", "QR-бейджди сактоо", "Save QR badge", "QR rozeti kaydet", "QR-beydjni saqlash"),
                SuggestedFileName = "badge-" + SafeName(_name) + ".png",
                DefaultExtension = "png",
                FileTypeChoices = new[] { new FilePickerFileType("PNG") { Patterns = new[] { "*.png" } } },
            });
            if (file is null)
                return;
            await using var stream = await file.OpenWriteAsync();
            RenderBadge(_code, _name, _approval).Save(stream);
            PosLogger.Log("QR-бейдж сохранён картинкой.", "STAFF");
            RememberSaved(file.TryGetLocalPath());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SectionCards.ShowError(_error, Tr.T("Не удалось сохранить картинку: ", "Сүрөттү сактоо мүмкүн болгон жок: ", "Could not save the image: ", "Resim kaydedilemedi: ", "Rasmni saqlab bo'lmadi: ") + ServerOutageMonitor.FileFailureText(ex));
        }
    }

    // ───────── 2026-12-01 (1.18.0): «Напечатать…» и «Отправить…» ─────────

    private static string T5(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Любое действие с бейджем — под защитой: ошибка принтера/диска/буфера — понятное сообщение под полем, а не окно «Произошла ошибка в программе».</summary>
    private async Task GuardAsync(Func<Task> action)
    {
        SectionCards.ShowError(_error, null);
        ShowNotice(null);
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"QR-бейдж: действие не удалось ({ex.GetType().Name}).", "STAFF");
            SectionCards.ShowError(_error, T5("Не удалось выполнить действие с бейджем: ", "Бейдж менен аракет аткарылган жок: ", "Could not complete the badge action: ", "Rozet işlemi tamamlanamadı: ", "Beydj bilan amalni bajarib bo'lmadi: ") + ServerOutageMonitor.UserText(ex));
        }
    }

    private void ShowNotice(string? text)
    {
        _notice.Text = text ?? "";
        _notice.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private MenuItem Item(string header, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await GuardAsync(action);
        Avalonia.Automation.AutomationProperties.SetName(item, header);
        return item;
    }

    private MenuFlyout BuildPrintMenu()
    {
        var menu = new MenuFlyout();
        var a4 = Item(T5("Лист A4 (с линией обрезки)", "A4 барагы (кесүү сызыгы менен)", "A4 sheet (with a cut line)", "A4 sayfa (kesim çizgisiyle)", "A4 varaq (kesish chizig'i bilan)"), PrintA4Async);
        a4.IsVisible = ClientDocPrint.DirectPrintSupported;
        menu.Items.Add(a4);
        menu.Items.Add(Item(T5("Чековая лента (58/80 мм)", "Чек лентасы (58/80 мм)", "Receipt tape (58/80 mm)", "Fiş şeridi (58/80 mm)", "Chek lentasi (58/80 mm)"), PrintRibbonAsync));
        return menu;
    }

    private MenuFlyout BuildSendMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item(T5("Сохранить как PDF — лист A4", "PDF катары сактоо — A4 барагы", "Save as PDF — A4 sheet", "PDF olarak kaydet — A4 sayfa", "PDF sifatida saqlash — A4 varaq"), () => SavePdfAsync(CashierBadgeFormat.A4)));
        menu.Items.Add(Item(T5("Сохранить как PDF — чековая лента", "PDF катары сактоо — чек лентасы", "Save as PDF — receipt tape", "PDF olarak kaydet — fiş şeridi", "PDF sifatida saqlash — chek lentasi"), () => SavePdfAsync(CashierBadgeFormat.Ribbon)));
        var copy = Item(T5("Скопировать картинку (для WhatsApp, Telegram)", "Сүрөттү көчүрүү (WhatsApp, Telegram үчүн)", "Copy the image (for WhatsApp, Telegram)", "Resmi kopyala (WhatsApp, Telegram için)", "Rasmni nusxalash (WhatsApp, Telegram uchun)"), CopyImageAsync);
        copy.IsVisible = CashierBadgeClipboard.Supported;
        menu.Items.Add(copy);
        _openFolderItem = Item(T5("Открыть папку с сохранённым файлом", "Сакталган файлы бар папканы ачуу", "Open the folder with the saved file", "Kaydedilen dosyanın klasörünü aç", "Saqlangan fayl papkasini ochish"), () => { OpenFolder(); return Task.CompletedTask; });
        _openFolderItem.IsEnabled = false;
        menu.Items.Add(_openFolderItem);
        return menu;
    }

    /// <summary>Кнопки действий активны только пока QR выпущен и показан (серверный ключ не восстановить); без него — подсказка «Сначала выпустите QR».</summary>
    private void RefreshOutputs()
    {
        var on = _code is not null;
        var need = T5("Сначала выпустите QR", "Адегенде QR чыгарыңыз", "Issue a QR first", "Önce QR oluşturun", "Avval QR chiqaring");
        _save.IsEnabled = _print.IsEnabled = _send.IsEnabled = on;
        void Tip(Button b, string enabledTip)
        {
            ToolTip.SetTip(b, on ? enabledTip : need);
            ToolTip.SetShowOnDisabled(b, true);
        }
        Tip(_save, T5("Картинка PNG с QR, именем и подписью", "QR, аты жана жазуусу бар PNG сүрөт", "PNG image with the QR, name and caption", "QR, ad ve açıklamalı PNG resim", "QR, ism va izohli PNG rasm"));
        Tip(_print, T5("Лист A4 с линией обрезки или чековая лента", "Кесүү сызыгы бар A4 барагы же чек лентасы", "A4 sheet with a cut line or receipt tape", "Kesim çizgili A4 sayfa veya fiş şeridi", "Kesish chizig'i bilan A4 varaq yoki chek lentasi"));
        Tip(_send, T5("PDF, картинка в буфер обмена, папка с файлом", "PDF, буферге сүрөт, файлы бар папка", "PDF, image to the clipboard, folder with the file", "PDF, panoya resim, dosyanın klasörü", "PDF, buferga rasm, fayl papkasi"));
        if (!on)
            ShowNotice(null);
        if (!on)
        {
            _lastSavedPath = null;
            if (_openFolderItem is not null)
                _openFolderItem.IsEnabled = false;
        }
    }

    /// <summary>Что видно на бумаге: имя, роль (из списка сотрудников сервера), магазин, срок и код QR. Пароля и PIN нет.</summary>
    internal CashierBadgeCard? Card()
    {
        if (_code is null)
            return null;
        var card = new CashierBadgeCard(_code, _name, EmployeeDirectory.TryGet(_employeeId)?.RoleName ?? "", UserPreferences.Instance.StoreName ?? "", _issuedUntil);
        return _approval ? new RemovalApprovalBadgeCard(card.Code, card.Name, card.Role, card.Store, card.ValidUntil) : card;
    }

    private void RememberSaved(string? localPath)
    {
        _lastSavedPath = localPath;
        if (_openFolderItem is not null)
            _openFolderItem.IsEnabled = !string.IsNullOrEmpty(localPath) && !OperatingSystem.IsAndroid();
    }

    internal async Task PrintA4Async()
    {
        if (Card() is not { } card)
            return;
        string? printer;
        if (PickPrinterOverride is { } pick)
            printer = await pick(this);
        else
        {
            var list = ClientDocPrint.Printers();
            if (list.Count == 0)
            {
                SectionCards.ShowError(_error, T5("Принтеры не найдены — сохраните PDF (Отправить… → Сохранить как PDF) и напечатайте его.", "Принтерлер табылган жок — PDF'ти сактап (Жөнөтүү… → PDF катары сактоо), басып чыгарыңыз.",
                    "No printers found — save a PDF (Send… → Save as PDF) and print it.", "Yazıcı bulunamadı — PDF kaydedip (Gönder… → PDF olarak kaydet) yazdırın.", "Printerlar topilmadi — PDF saqlab (Yuborish… → PDF sifatida saqlash), chop eting."));
                return;
            }
            var dialog = new CashierBadgePrinterDialog(list, ClientDocPrint.DefaultPrinter());
            await PosDialogHost.ShowAsync(dialog, this);
            printer = dialog.Printer;
        }
        if (printer is null)
            return;
        ShowNotice(T5("Печатаю…", "Басылууда…", "Printing…", "Yazdırılıyor…", "Chop etilmoqda…"));
        var docName = (_approval ? T5("QR для подтверждения удалений ", "Өчүрүүнү ырастоо QR'ы ", "Removal approval QR ", "Silme onayı QR'ı ", "O'chirishni tasdiqlash QR'i ")
            : T5("Бейдж кассира ", "Кассирдин бейджи ", "Cashier badge ", "Kasiyer rozeti ", "Kassir beydji ")) + _name;
        var error = PrintA4Override is { } o ? await o(printer, card) : await Task.Run(() => CashierBadgePrint.PrintA4(printer, docName, card));
        Finish(error, T5("Отправлено на печать (лист A4).", "Басууга жөнөтүлдү (A4 барагы).", "Sent to the printer (A4 sheet).", "Yazdırmaya gönderildi (A4 sayfa).", "Chop etishga yuborildi (A4 varaq)."));
    }

    internal async Task PrintRibbonAsync()
    {
        if (Card() is not { } card)
            return;
        ShowNotice(T5("Печатаю…", "Басылууда…", "Printing…", "Yazdırılıyor…", "Chop etilmoqda…"));
        var error = PrintRibbonOverride is { } o ? await o(card) : await Task.Run(() => CashierBadgePrint.PrintRibbon(card));
        Finish(error, T5("Отправлено на чековую ленту.", "Чек лентасына жөнөтүлдү.", "Sent to the receipt printer.", "Fiş yazıcısına gönderildi.", "Chek printeriga yuborildi."));
    }

    private void Finish(string? error, string okText)
    {
        if (error is null)
            ShowNotice(okText);
        else
        {
            ShowNotice(null);
            SectionCards.ShowError(_error, error);
        }
    }

    internal async Task SavePdfAsync(CashierBadgeFormat format)
    {
        if (Card() is not { } card)
            return;
        var suggested = "badge-" + SafeName(_name) + (format == CashierBadgeFormat.Ribbon ? "-ribbon" : "-a4") + ".pdf";
        string? path;
        if (SavePathOverride is { } pick)
            path = await pick(suggested, "pdf");
        else
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T5("Сохранить бейдж как PDF", "Бейджди PDF катары сактоо", "Save the badge as PDF", "Rozeti PDF olarak kaydet", "Beydjni PDF sifatida saqlash"),
                SuggestedFileName = suggested,
                DefaultExtension = "pdf",
                FileTypeChoices = new[] { new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" } } },
            });
            if (file is null)
                return;
            var bytes = CashierBadgeSkia.CreatePdf(card, format, UserPreferences.Instance.ReceiptPaperWidthMm);
            await using (var stream = await file.OpenWriteAsync())
                await stream.WriteAsync(bytes);
            RememberSaved(file.TryGetLocalPath());
            PosLogger.Log("QR-бейдж сохранён в PDF.", "STAFF");
            ShowNotice(T5("PDF сохранён. Файл содержит рабочий QR — храните его как ключ.", "PDF сакталды. Файлда иштеген QR бар — аны ачкыч катары сактаңыз.", "PDF saved. The file holds a working QR — keep it like a key.", "PDF kaydedildi. Dosyada çalışan QR var — anahtar gibi saklayın.", "PDF saqlandi. Faylda ishlaydigan QR bor — uni kalit kabi saqlang."));
            return;
        }
        if (path is null)
            return;
        await File.WriteAllBytesAsync(path, CashierBadgeSkia.CreatePdf(card, format, UserPreferences.Instance.ReceiptPaperWidthMm));
        RememberSaved(path);
        ShowNotice(T5("PDF сохранён. Файл содержит рабочий QR — храните его как ключ.", "PDF сакталды. Файлда иштеген QR бар — аны ачкыч катары сактаңыз.", "PDF saved. The file holds a working QR — keep it like a key.", "PDF kaydedildi. Dosyada çalışan QR var — anahtar gibi saklayın.", "PDF saqlandi. Faylda ishlaydigan QR bor — uni kalit kabi saqlang."));
    }

    internal async Task CopyImageAsync()
    {
        if (Card() is not { } card)
            return;
        var png = CashierBadgeSkia.RenderPng(card, CashierBadgeFormat.A4, dpi: 150);
        bool ok;
        if (CopyImageOverride is { } o)
            ok = await o(png);
        else
        {
            var (done, temp) = await CashierBadgeClipboard.CopyAsync(GetTopLevel(this), png);
            ok = done;
            if (temp is not null)
                _clipboardTemp = temp;
        }
        if (ok)
            ShowNotice(T5("Картинка скопирована — вставьте её (Ctrl+V) в WhatsApp или Telegram.", "Сүрөт көчүрүлдү — аны WhatsApp же Telegram'га коюңуз (Ctrl+V).", "The image is copied — paste it (Ctrl+V) into WhatsApp or Telegram.", "Resim kopyalandı — WhatsApp veya Telegram'a yapıştırın (Ctrl+V).", "Rasm nusxalandi — uni WhatsApp yoki Telegram'ga qo'ying (Ctrl+V)."));
        else
            SectionCards.ShowError(_error, T5("Не удалось скопировать картинку — сохраните её и отправьте файлом.", "Сүрөттү көчүрүү мүмкүн болгон жок — аны сактап, файл катары жөнөтүңүз.", "Could not copy the image — save it and send it as a file.", "Resim kopyalanamadı — kaydedip dosya olarak gönderin.", "Rasmni nusxalab bo'lmadi — uni saqlab, fayl sifatida yuboring."));
    }

    internal void OpenFolder()
    {
        if (string.IsNullOrEmpty(_lastSavedPath))
            return;
        if (!PlatformLauncher.Reveal(_lastSavedPath))
            ShowNotice(T5("Файл сохранён здесь: ", "Файл бул жерге сакталды: ", "The file is saved here: ", "Dosya buraya kaydedildi: ", "Fayl bu yerga saqlandi: ") + _lastSavedPath);
    }

    internal static string SafeName(string name)
    {
        var chars = name.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (Array.IndexOf(Path.GetInvalidFileNameChars(), chars[i]) >= 0 || chars[i] == ' ')
                chars[i] = '_';
        var s = new string(chars);
        return s.Length == 0 ? "cashier" : s;
    }

    internal static RenderTargetBitmap RenderBadge(string code, string name, bool removalApproval = false)
    {
        const int w = 600, h = 760, qrSize = 480;
        var rtb = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
        using var ctx = rtb.CreateDrawingContext();
        ctx.FillRectangle(Brushes.White, new Rect(0, 0, w, h));
        var hints = new System.Collections.Generic.Dictionary<ZXing.EncodeHintType, object>
        {
            [ZXing.EncodeHintType.MARGIN] = 0,
            [ZXing.EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.M,
        };
        var m = new ZXing.QrCode.QRCodeWriter().encode(code, ZXing.BarcodeFormat.QR_CODE, 0, 0, hints);
        var cell = Math.Floor((double)qrSize / m.Width);
        var size = cell * m.Width;
        var left = (w - size) / 2;
        const double top = 40;
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
                if (m[x, y])
                    ctx.FillRectangle(Brushes.Black, new Rect(left + x * cell, top + y * cell, cell, cell));
        var title = new FormattedText(name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Bold), 34, Brushes.Black) { MaxTextWidth = w - 40, TextAlignment = TextAlignment.Center };
        ctx.DrawText(title, new Point(20, top + size + 30));
        var caption = new FormattedText(removalApproval
                ? Tr.T("Подтверждение удалений NurCRM", "NurCRM өчүрүүнү ырастоо", "NurCRM removal approval", "NurCRM silme onayı", "NurCRM o'chirishni tasdiqlash")
                : Tr.T("Вход в кассу NurCRM", "NurCRM кассасына кирүү", "NurCRM till sign-in", "NurCRM kasa girişi", "NurCRM kassasiga kirish"),
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 22, Brushes.DimGray) { MaxTextWidth = w - 40, TextAlignment = TextAlignment.Center };
        ctx.DrawText(caption, new Point(20, top + size + 82));
        return rtb;
    }
}
