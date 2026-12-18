using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-10: окно «Скидочные купоны» — выдача (разбор формы, предпросмотр ленты, выдача и печать) и вкладка «Выданные».</summary>
public sealed partial class CouponsWindow
{
    /// <summary>Условный код для предпросмотра: настоящий код появляется только при выдаче.</summary>
    private const string SampleCode = "NMC2ABCDEFGHJ";

    private StackPanel _issuedList = null!;
    private TextBlock _issuedEmpty = null!;
    private TextBlock _issuedNotice = null!;

    // ── разбор формы ───────────────────────────────────────────────────────

    private CouponTemplate CurrentTemplate() => new()
    {
        Title = (_titleBox.Text ?? "").Trim(),
        Text = (_textBox.Text ?? "").Trim(),
        Terms = (_termsBox.Text ?? "").Trim(),
        ShowLogo = _logoCheck.IsChecked == true && !string.IsNullOrWhiteSpace(_logoPath),
        LogoPath = _logoPath,
        ShowStatus = _statusCheck.IsChecked == true,
        Copies = Math.Clamp(_copies.SelectedIndex + 1, 1, 5),
    };

    /// <summary>Читает форму. Ошибка — текст на языке интерфейса и поле, куда поставить курсор.</summary>
    private bool TryReadSpec(out CouponRegistry.IssueSpec spec, out string? error, out Control? field)
    {
        spec = null!;
        error = null;
        field = null;
        if (OrderDiscountHelper.TryParseValue(_valueBox.Text, _percent, out var value) != OrderDiscountHelper.DiscountParse.Ok)
        {
            error = _percent
                ? T("Введите процент скидки числом, например 10.", "Арзандатуу пайызын сан менен жазыңыз, мисалы 10.", "Enter the discount percentage as a number, for example 10.",
                    "İndirim yüzdesini sayıyla girin, örneğin 10.", "Chegirma foizini son bilan kiriting, masalan 10.")
                : T("Введите сумму скидки числом, например 100.", "Арзандатуу суммасын сан менен жазыңыз, мисалы 100.", "Enter the discount amount as a number, for example 100.",
                    "İndirim tutarını sayıyla girin, örneğin 100.", "Chegirma summasini son bilan kiriting, masalan 100.");
            field = _valueBox;
            return false;
        }
        var uses = _uses;
        if (_customUses && !int.TryParse((_customUsesBox.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uses))
        {
            error = T("Своё число применений — целое от 1 до 1000.", "Колдонуунун өз саны — 1ден 1000ге чейинки бүтүн сан.", "A custom number of uses is a whole number from 1 to 1000.",
                "Özel kullanım sayısı 1 ile 1000 arasında bir tam sayıdır.", "O'zingizning qo'llanish soni — 1 dan 1000 gacha butun son.");
            field = _customUsesBox;
            return false;
        }
        decimal? min = null;
        if (!string.IsNullOrWhiteSpace(_minBox.Text))
        {
            if (OrderDiscountHelper.TryParseValue(_minBox.Text, false, out var m) != OrderDiscountHelper.DiscountParse.Ok)
            {
                error = T("Минимальную сумму чека введите числом или оставьте поле пустым.", "Чектин минималдуу суммасын сан менен жазыңыз же талааны бош калтырыңыз.",
                    "Enter the minimum receipt amount as a number or leave the field empty.", "Minimum fiş tutarını sayıyla girin veya boş bırakın.", "Chekning minimal summasini son bilan kiriting yoki maydonni bo'sh qoldiring.");
                field = _minBox;
                return false;
            }
            min = m > 0 ? m : null;
        }
        var days = Validities[Math.Clamp(_validity.SelectedIndex, 0, Validities.Length - 1)].Days;
        if (_personal && _client is null)
        {
            error = T("Для именного купона выберите клиента.", "Жеке купон үчүн кардарды тандаңыз.", "Choose a customer for a personal coupon.", "Kişisel kupon için müşteri seçin.", "Shaxsiy kupon uchun mijozni tanlang.");
            field = _pickClient;
            return false;
        }
        spec = new CouponRegistry.IssueSpec(_percent, value, uses, days > 0 ? days : null, min,
            _personal ? _client!.Id : null, _personal ? _client!.Name : null, _personal ? _client!.Phone : null,
            _personal && _clientLevel != VisitLevel.None ? ClientVisitStatus.Key(_clientLevel) : null);
        error = CouponRegistry.Validate(spec);
        if (error is not null)
        {
            field = _valueBox;
            return false;
        }
        return true;
    }

    // ── предпросмотр ────────────────────────────────────────────────────────

    private void RefreshPreview()
    {
        if (_building)
            return;
        var template = CurrentTemplate();
        var ok = TryReadSpec(out var spec, out _, out _);
        var now = DateTimeOffset.UtcNow;
        if (!ok)
            spec = new CouponRegistry.IssueSpec(_percent, 10, Math.Clamp(_uses, 1, CouponRegistry.MaxUsesLimit), 30, null, null, _client?.Name, null, null);
        var record = new CouponRecord
        {
            Kind = spec.Percent ? CouponRegistry.KindPercent : CouponRegistry.KindSum, Value = spec.Value, MaxUses = spec.MaxUses, MinReceipt = spec.MinReceipt,
            ClientId = _personal ? _client?.Id : null, ClientName = _personal ? _client?.Name : null, ExpiresAt = spec.ValidDays is { } d ? now.AddDays(d).ToUnixTimeMilliseconds() : null,
        };
        var status = _personal && _client is not null && _clientLevel != VisitLevel.None ? ClientVisitStatus.Name(_clientLevel) : null;
        var card = CouponPrint.CardOf(record, SampleCode, record.MaxUses, template, status);
        var lines = CouponPrint.RibbonText(card, CouponPrint.CharWidth).TrimEnd('\n').Split('\n');
        var qrAt = Array.FindIndex(lines, l => l.StartsWith("QR\t", StringComparison.Ordinal));
        string Join(IEnumerable<string> part) => string.Join("\n", part.Select(l => l.StartsWith("LOGO\t", StringComparison.Ordinal)
            ? new string(' ', Math.Max(0, (CouponPrint.CharWidth - 10) / 2)) + T("[ логотип ]", "[ логотип ]", "[ logo ]", "[ logo ]", "[ logotip ]")
            : l));
        _previewTop.Text = Join(lines.Take(Math.Max(0, qrAt)));
        _previewBottom.Text = Join(lines.Skip(qrAt + 1));
        _previewQr.Data = SampleCode;
    }

    // ── выдача ──────────────────────────────────────────────────────────────

    private async Task IssueAsync(bool print)
    {
        ShowError(null);
        _notice.IsVisible = false;
        // 2026-12-10: сервер знает купоны (признак «coupons») — выпуск идёт через него; локальный реестр — запасной путь для старого сервера.
        var api = CouponsApi.ServerMode ? CouponsApi.Default() : null;
        if (api is null && !SettingsWritable())
        {
            ShowError(CanWriteOverride == false || SettingsCloudSync.CompanySettingsLoaded
                ? NoRightText()
                : T("Настройки магазина ещё загружаются с сервера — подождите несколько секунд и повторите.", "Дүкөндүн жөндөөлөрү серверден жүктөлүп жатат — бир нече секунд күтүп, кайталаңыз.",
                    "Shop settings are still loading from the server — wait a few seconds and try again.", "Mağaza ayarları hâlâ sunucudan yükleniyor — birkaç saniye bekleyip tekrar deneyin.",
                    "Do'kon sozlamalari hali serverdan yuklanmoqda — bir necha soniya kutib, qayta urinib ko'ring."));
            return;
        }
        if (!TryReadSpec(out var spec, out var error, out var field))
        {
            ShowError(error, field);
            return;
        }

        if (api is not null)
        {
            await IssueOnServerAsync(api, spec, print).ConfigureAwait(true);
            return;
        }

        var prefs = UserPreferences.Instance;
        var journal = CouponUseJournal.Default;
        // 2026-12-11 (аудит 11.12, блокер 3 и п. 9): журнал читается вне UI-потока; не читается — выдачу не делаем: уборка реестра при выдаче сочла бы все купоны исчерпанными (fail-closed счётчик)
        if (!await Task.Run(() => journal.IsAvailable).ConfigureAwait(true))
        {
            ShowError(CouponUseJournal.UnavailableText());
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var (list, code, record) = CouponRegistry.Issue(CouponRegistry.Parse(prefs.CouponsJson), spec, now, usedOf: journal.UsedCount, salt: CouponRegistry.CompanySalt()); // 2026-12-17: хэш с солью компании
        var json = CouponRegistry.Serialize(list);
        if (!CouponRegistry.Fits(json) || list.Count > CouponRegistry.MaxRecords)
        {
            ShowError(T("Список купонов переполнен. Заблокируйте или дождитесь окончания старых купонов — израсходованные и просроченные убираются при выдаче.",
                "Купондор тизмеси толуп калды. Эски купондорду бөгөттөңүз же аякташын күтүңүз — колдонулуп бүткөн жана мөөнөтү өткөндөрү берүүдө алынып салынат.",
                "The coupon list is full. Block old coupons or wait until they end — spent and expired ones are removed on issue.",
                "Kupon listesi dolu. Eski kuponları engelleyin veya bitmelerini bekleyin — harcanan ve süresi dolanlar verirken kaldırılır.",
                "Kuponlar ro'yxati to'lgan. Eski kuponlarni bloklang yoki tugashini kuting — ishlatilgan va muddati o'tganlari berishda olib tashlanadi."));
            return;
        }
        prefs.CouponsJson = json;
        prefs.SaveToDisk();
        var live = list.Select(r => r.Id).ToArray();
        CouponCodeVault.Default.Save(record.Id, code);
        CouponCodeVault.Default.Prune(live);
        _ = Task.Run(() => journal.Prune(live, now)); // 2026-12-11 (п. 9): уборка журнала — вне UI-потока
        var template = CurrentTemplate();
        template.Save();
        PosLogger.Log($"Скидочный купон выдан: {CouponCode.Mask(code)}, {(spec.Percent ? "процент" : "сумма")}, применений {spec.MaxUses}, {(record.IsPersonal ? "именной" : "на предъявителя")}.", "CART");

        var issuedText = T($"Купон {CouponCode.Mask(code)} выдан: скидка {CouponRegistry.ValueText(record)}, применений: {record.MaxUses}.",
            $"{CouponCode.Mask(code)} купону берилди: арзандатуу {CouponRegistry.ValueText(record)}, колдонуу: {record.MaxUses}.",
            $"Coupon {CouponCode.Mask(code)} issued: discount {CouponRegistry.ValueText(record)}, uses: {record.MaxUses}.",
            $"{CouponCode.Mask(code)} kuponu verildi: indirim {CouponRegistry.ValueText(record)}, kullanım: {record.MaxUses}.",
            $"{CouponCode.Mask(code)} kuponi berildi: chegirma {CouponRegistry.ValueText(record)}, qo'llanish: {record.MaxUses}.");
        if (print)
        {
            var card = CouponPrint.CardOf(record, code, record.MaxUses, template, _personal && _clientLevel != VisitLevel.None ? ClientVisitStatus.Name(_clientLevel) : null);
            var printError = await Task.Run(() => CouponPrint.PrintRibbon(card, template.Copies)).ConfigureAwait(true);
            if (printError is not null)
            {
                ShowError(issuedText + " " + printError + " " + T("Купон сохранён — напечатайте его позже на вкладке «Выданные».", "Купон сакталды — аны кийинчерээк «Берилгендер» өтмөгүндө басып чыгарыңыз.",
                    "The coupon is saved — print it later on the “Issued” tab.", "Kupon kaydedildi — daha sonra «Verilenler» sekmesinde yazdırın.", "Kupon saqlandi — uni keyinroq «Berilganlar» yorlig'ida chop eting."));
                RefreshIssued();
                return;
            }
            issuedText += " " + T("Напечатан.", "Басылды.", "Printed.", "Yazdırıldı.", "Chop etildi.");
        }
        else
            issuedText += " " + T("Напечатать — на вкладке «Выданные».", "Басып чыгаруу — «Берилгендер» өтмөгүндө.", "To print — on the “Issued” tab.", "Yazdırmak için — «Verilenler» sekmesinde.", "Chop etish — «Berilganlar» yorlig'ida.");
        _notice.Text = issuedText;
        _notice.IsVisible = true;
        RefreshIssued();
    }

    /// <summary>Выпуск на сервере (POST promo-codes/issue-coupons/): полный код приходит ТОЛЬКО в этом ответе — печатаем сразу. Для «Напечатать ещё раз» код кладётся в зашифрованный файл этого ПК
    /// (<see cref="CouponCodeVault"/>, не в общие настройки и не открытым текстом); купон, выданный на другом ПК, повторно не печатается — выдайте новый.</summary>
    private async Task IssueOnServerAsync(CouponsApi api, CouponRegistry.IssueSpec spec, bool print)
    {
        var now = DateTimeOffset.UtcNow;
        List<ServerCoupon> issued;
        try
        {
            issued = await api.IssueAsync(spec.Percent, spec.Value, spec.MaxUses, spec.ValidDays is { } d ? now.AddDays(d) : null, spec.MinReceipt,
                spec.ClientId, !string.IsNullOrWhiteSpace(spec.ClientId), spec.VisitStatus is { } vs ? CouponsApi.ServerKey(ClientVisitStatus.FromKey(vs)) : null, 1, Guid.NewGuid().ToString("n")).ConfigureAwait(true);
        }
        catch (ApiException ex)
        {
            PosLogger.Log($"Купоны: выпуск на сервере не удался ({ex.StatusCode}).", "WARNING");
            ShowError(ex.StatusCode == 403
                ? T("Нет права выдавать купоны («Акции» — can_manage_promotions). Обратитесь к владельцу.", "Купон берүүгө укук жок («Акциялар» — can_manage_promotions). Ээсине кайрылыңыз.",
                    "No right to issue coupons (“Promotions” — can_manage_promotions). Ask the owner.", "Kupon verme yetkisi yok («Kampanyalar» — can_manage_promotions). Sahibine başvurun.", "Kupon berish huquqi yo'q («Aksiyalar» — can_manage_promotions). Egasiga murojaat qiling.")
                : ServerOutageMonitor.UserText(ex));
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Купоны: выпуск на сервере не удался ({ex.GetType().Name}).", "WARNING");
            ShowError(ServerOutageMonitor.UserText(ex));
            return;
        }

        if (issued.Count == 0 || issued[0].Code is not { Length: > 0 } code)
        {
            ShowError(T("Сервер не вернул код купона. Проверьте список «Выданные».", "Сервер купондун кодун кайтарган жок. «Берилгендер» тизмесин текшериңиз.",
                "The server returned no coupon code. Check the “Issued” list.", "Sunucu kupon kodunu döndürmedi. «Verilenler» listesini kontrol edin.", "Server kupon kodini qaytarmadi. «Berilganlar» ro'yxatini tekshiring."));
            RefreshIssued();
            return;
        }
        var coupon = issued[0];
        var record = FromServer(coupon);
        CouponCodeVault.Default.Save(coupon.Id, code);
        var template = CurrentTemplate();
        template.Save();
        PosLogger.Log($"Скидочный купон выдан на сервере: {CouponCode.Mask(code)}, {(spec.Percent ? "процент" : "сумма")}, применений {spec.MaxUses}.", "CART");

        var issuedText = T($"Купон {CouponCode.Mask(code)} выдан: скидка {CouponRegistry.ValueText(record)}, применений: {record.MaxUses}.",
            $"{CouponCode.Mask(code)} купону берилди: арзандатуу {CouponRegistry.ValueText(record)}, колдонуу: {record.MaxUses}.",
            $"Coupon {CouponCode.Mask(code)} issued: discount {CouponRegistry.ValueText(record)}, uses: {record.MaxUses}.",
            $"{CouponCode.Mask(code)} kuponu verildi: indirim {CouponRegistry.ValueText(record)}, kullanım: {record.MaxUses}.",
            $"{CouponCode.Mask(code)} kuponi berildi: chegirma {CouponRegistry.ValueText(record)}, qo'llanish: {record.MaxUses}.");
        if (print)
        {
            var card = CouponPrint.CardOf(record, code, record.MaxUses, template, _personal && _clientLevel != VisitLevel.None ? ClientVisitStatus.Name(_clientLevel) : null);
            var printError = await Task.Run(() => CouponPrint.PrintRibbon(card, template.Copies)).ConfigureAwait(true);
            if (printError is not null)
            {
                ShowError(issuedText + " " + printError + " " + T("Купон сохранён — напечатайте его позже на вкладке «Выданные» (только на этом ПК).", "Купон сакталды — аны кийинчерээк «Берилгендер» өтмөгүндө басып чыгарыңыз (ушул ПКда гана).",
                    "The coupon is saved — print it later on the “Issued” tab (on this PC only).", "Kupon kaydedildi — daha sonra «Verilenler» sekmesinde yazdırın (yalnızca bu bilgisayarda).", "Kupon saqlandi — uni keyinroq «Berilganlar» yorlig'ida chop eting (faqat shu kompyuterda)."));
                RefreshIssued();
                return;
            }
            issuedText += " " + T("Напечатан.", "Басылды.", "Printed.", "Yazdırıldı.", "Chop etildi.");
        }
        else
            issuedText += " " + T("Напечатать — на вкладке «Выданные».", "Басып чыгаруу — «Берилгендер» өтмөгүндө.", "To print — on the “Issued” tab.", "Yazdırmak için — «Verilenler» sekmesinde.", "Chop etish — «Berilganlar» yorlig'ida.");
        _notice.Text = issuedText;
        _notice.IsVisible = true;
        RefreshIssued();
    }

    /// <summary>Купон сервера → запись для строки списка и печати (в реестр компании не попадает).</summary>
    internal static CouponRecord FromServer(ServerCoupon c) => new()
    {
        Id = c.Id, Last2 = c.Mask.Length >= 2 ? c.Mask[^2..] : c.Mask, ClientId = c.ClientId, ClientName = c.ClientName, ClientPhone = c.ClientPhone,
        Kind = string.Equals(c.Kind, "amount", StringComparison.OrdinalIgnoreCase) || string.Equals(c.Kind, "sum", StringComparison.OrdinalIgnoreCase) ? CouponRegistry.KindSum : CouponRegistry.KindPercent,
        Value = c.Value, MaxUses = Math.Max(1, c.MaxUses), MinReceipt = c.MinReceipt, ExpiresAt = c.EndsAt?.ToUnixTimeMilliseconds(),
        BlockedAt = CouponsApi.StatusOf(c) == "blocked" ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : null,
        VisitStatus = CouponsApi.ServerLevel(c.VisitStatus) is var level && level != VisitLevel.None ? ClientVisitStatus.Key(level) : null,
        ServerUsed = c.Used, ServerStatus = CouponsApi.StatusOf(c),
    };

    // ── вкладка «Выданные» ──────────────────────────────────────────────────

    private Grid BuildIssuedView()
    {
        _issuedList = new StackPanel { Spacing = 8 };
        _issuedEmpty = SectionCards.Empty(this, T("Купонов пока нет. Выдайте первый на вкладке «Выдать».", "Азырынча купон жок. Биринчисин «Берүү» өтмөгүндө бериңиз.",
            "No coupons yet. Issue the first one on the “Issue” tab.", "Henüz kupon yok. İlkini «Ver» sekmesinde verin.", "Hozircha kupon yo'q. Birinchisini «Berish» yorlig'ida bering."));
        _issuedEmpty.Name = "CouponsEmpty";
        _issuedNotice = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 8), Name = "CouponIssuedNotice" };
        Use(_issuedNotice, TextBlock.ForegroundProperty, "BrushTextSoft");
        var scroll = new ScrollViewer
        {
            Content = new StackPanel { Children = { _issuedEmpty, _issuedList } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(_issuedNotice);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        return grid;
    }

    private void RefreshIssued()
    {
        if (_issuedList is null)
            return;
        if (CouponsApi.ServerMode && CouponsApi.Default() is { } api)
        {
            _ = RefreshIssuedFromServerAsync(api);
            return;
        }
        ShowIssuedRows(CouponRegistry.Parse(UserPreferences.Instance.CouponsJson).OrderByDescending(r => r.CreatedAt).ToList());
    }

    private void ShowIssuedRows(List<CouponRecord> records)
    {
        _issuedList.Children.Clear();
        _issuedEmpty.IsVisible = records.Count == 0;
        foreach (var record in records)
            _issuedList.Children.Add(IssuedRow(record));
    }

    /// <summary>Список с сервера (GET promo-codes/): остаток и состояние считает сервер, счётчик общий для всех касс.</summary>
    private async Task RefreshIssuedFromServerAsync(CouponsApi api)
    {
        try
        {
            var list = await api.ListAsync().ConfigureAwait(true);
            ShowIssuedRows(list.Select(FromServer).ToList());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Купоны: список с сервера не получен ({ex.GetType().Name}).", "WARNING");
            ShowIssuedNotice(ServerOutageMonitor.UserText(ex));
        }
    }

    private Control IssuedRow(CouponRecord r)
    {
        var used = r.ServerUsed ?? CouponUseJournal.Default.UsedCountOrNull(r.Id) ?? 0; // 2026-12-11: журнал не прочитан — для показа 0 (счётчик кассы сам fail-closed)
        var check = r.ServerStatus switch
        {
            "blocked" => new CouponCheck(CouponStatus.Blocked, r, used),
            "expired" => new CouponCheck(CouponStatus.Expired, r, used),
            "exhausted" => new CouponCheck(CouponStatus.Exhausted, r, used),
            _ => CouponRegistry.Check(r, DateTimeOffset.UtcNow, _ => used, null),
        };
        var (statusText, statusBrush) = check.Status switch
        {
            CouponStatus.Blocked => (T("Заблокирован", "Бөгөттөлгөн", "Blocked", "Engelli", "Bloklangan"), "BrushDangerSoft"),
            CouponStatus.Expired => (T("Срок истёк", "Мөөнөтү өттү", "Expired", "Süresi doldu", "Muddati o'tgan"), "BrushPanelSoft"),
            CouponStatus.Exhausted => (T("Использован", "Колдонулду", "Used up", "Kullanıldı", "Ishlatilgan"), "BrushPanelSoft"),
            _ => (T("Действует", "Иштейт", "Active", "Geçerli", "Amalda"), "BrushPanelSoft"),
        };
        var title = new ThemedText("NurFontSubtitle") { Text = $"…{r.Last2}   −{CouponRegistry.ValueText(r)}", FontWeight = FontWeight.SemiBold };
        var who = new ThemedText("NurFontCaption") {
            Text = (r.IsPersonal
                ? (string.IsNullOrWhiteSpace(r.ClientPhone) ? r.ClientName : $"{r.ClientName} · {r.ClientPhone}")
                : T("На предъявителя", "Алып келгенге", "To bearer", "Hamiline", "Taqdim etuvchiga"))
                + (ClientVisitStatus.FromKey(r.VisitStatus) is var level && level != VisitLevel.None ? "  ·  " + ClientVisitStatus.Name(level) : ""),
            TextWrapping = TextWrapping.Wrap,
        };
        Use(who, TextBlock.ForegroundProperty, "BrushTextSoft");
        var left = Math.Max(0, r.MaxUses - used);
        var until = r.ExpiresAt is { } exp
            ? T($"до {DateTimeOffset.FromUnixTimeMilliseconds(exp).ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}", $"{DateTimeOffset.FromUnixTimeMilliseconds(exp).ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} чейин",
                $"until {DateTimeOffset.FromUnixTimeMilliseconds(exp).ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}", $"{DateTimeOffset.FromUnixTimeMilliseconds(exp).ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} tarihine kadar",
                $"{DateTimeOffset.FromUnixTimeMilliseconds(exp).ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} gacha")
            : T("без срока", "мөөнөтсүз", "no expiry", "süresiz", "muddatsiz");
        var details = new ThemedText("NurFontCaption") {
            Text = T($"Осталось {left} из {r.MaxUses} · {until}", $"Калды {left} / {r.MaxUses} · {until}", $"{left} of {r.MaxUses} left · {until}", $"Kalan {left} / {r.MaxUses} · {until}", $"Qoldi {left} / {r.MaxUses} · {until}")
                + (r.MinReceipt is { } min ? " · " + T($"чек от {MoneyText.Som(min)}", $"чек {MoneyText.Som(min)} жана жогору", $"receipt from {MoneyText.Som(min)}", $"fiş {MoneyText.Som(min)} ve üzeri", $"chek {MoneyText.Som(min)} dan") : ""),
            TextWrapping = TextWrapping.Wrap,
        };
        var pill = SectionCards.Pill(this, statusText, statusBrush);

        var block = r.BlockedAt is null
            ? UiKit.Ghost(this, T("Заблокировать", "Бөгөттөө", "Block", "Engelle", "Bloklash"))
            : UiKit.Ghost(this, T("Разблокировать", "Бөгөттөн чыгаруу", "Unblock", "Engeli kaldır", "Blokdan chiqarish"));
        block.Name = "CouponBlock_" + r.Id;
        block.Click += async (_, _) => await ToggleBlockAsync(r).ConfigureAwait(true);
        var reprint = UiKit.Ghost(this, T("Напечатать ещё раз", "Дагы басып чыгаруу", "Print again", "Tekrar yazdır", "Yana chop etish"));
        reprint.Name = "CouponReprint_" + r.Id;
        var hasCode = CouponCodeVault.Default.TryGet(r.Id) is not null;
        reprint.IsEnabled = hasCode && r.BlockedAt is null;
        if (!hasCode)
            ToolTip.SetTip(reprint, T("Код хранится только на ПК, где купон выдан.", "Код купон берилген ПКда гана сакталат.", "The code is kept only on the PC where the coupon was issued.",
                "Kod yalnızca kuponun verildiği bilgisayarda saklanır.", "Kod faqat kupon berilgan kompyuterda saqlanadi."));
        reprint.Click += async (_, _) => await ReprintAsync(r).ConfigureAwait(true);

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(new StackPanel { Children = { title, who } });
        Grid.SetColumn(pill, 1);
        top.Children.Add(pill);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(new Border { Margin = new Thickness(0, 0, 10, 0), Child = block });
        buttons.Children.Add(reprint);
        var body = new StackPanel { Spacing = 6, Children = { top, details, buttons } };
        return SectionCards.Group(this, body);
    }

    private async Task ToggleBlockAsync(CouponRecord r)
    {
        if (r.ServerStatus is not null && CouponsApi.Default() is { } serverApi)
        {
            await ToggleServerBlockAsync(serverApi, r).ConfigureAwait(true);
            return;
        }
        if (!SettingsWritable())
        {
            ShowIssuedNotice(NoRightText());
            return;
        }
        var prefs = UserPreferences.Instance;
        var list = CouponRegistry.Parse(prefs.CouponsJson);
        if (r.BlockedAt is null)
        {
            var ok = await PosConfirmDialog.ShowModalAsync(this,
                T("Заблокировать купон?", "Купон бөгөттөлсүнбү?", "Block the coupon?", "Kupon engellensin mi?", "Kupon bloklansinmi?"),
                T($"Купон …{r.Last2} перестанет работать на всех кассах после обновления настроек.", $"…{r.Last2} купону бардык кассаларда жөндөөлөр жаңырганда иштебей калат.",
                    $"Coupon …{r.Last2} will stop working on all tills once settings update.", $"…{r.Last2} kuponu ayarlar güncellendiğinde tüm kasalarda çalışmayı durduracak.",
                    $"…{r.Last2} kuponi sozlamalar yangilangach barcha kassalarda ishlamay qoladi."),
                T("Заблокировать", "Бөгөттөө", "Block", "Engelle", "Bloklash"), T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                PosConfirmAccent.Danger, enterCancels: true).ConfigureAwait(true);
            if (!ok)
                return;
            CouponRegistry.Block(list, r.Id, DateTimeOffset.UtcNow);
        }
        else
            CouponRegistry.Unblock(list, r.Id);
        prefs.CouponsJson = CouponRegistry.Serialize(list);
        prefs.SaveToDisk();
        ShowIssuedNotice(r.BlockedAt is null
            ? T($"Купон …{r.Last2} заблокирован.", $"…{r.Last2} купону бөгөттөлдү.", $"Coupon …{r.Last2} blocked.", $"…{r.Last2} kuponu engellendi.", $"…{r.Last2} kuponi bloklandi.")
            : T($"Купон …{r.Last2} разблокирован.", $"…{r.Last2} купону бөгөттөн чыгарылды.", $"Coupon …{r.Last2} unblocked.", $"…{r.Last2} kuponunun engeli kaldırıldı.", $"…{r.Last2} kuponi blokdan chiqarildi."));
        RefreshIssued();
    }

    private async Task ToggleServerBlockAsync(CouponsApi api, CouponRecord r)
    {
        var block = r.BlockedAt is null;
        if (block)
        {
            var ok = await PosConfirmDialog.ShowModalAsync(this,
                T("Заблокировать купон?", "Купон бөгөттөлсүнбү?", "Block the coupon?", "Kupon engellensin mi?", "Kupon bloklansinmi?"),
                T($"Купон …{r.Last2} сразу перестанет работать на всех кассах.", $"…{r.Last2} купону бардык кассаларда дароо иштебей калат.", $"Coupon …{r.Last2} will stop working on all tills at once.",
                    $"…{r.Last2} kuponu tüm kasalarda hemen çalışmayı durduracak.", $"…{r.Last2} kuponi barcha kassalarda darhol ishlamay qoladi."),
                T("Заблокировать", "Бөгөттөө", "Block", "Engelle", "Bloklash"), T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                PosConfirmAccent.Danger, enterCancels: true).ConfigureAwait(true);
            if (!ok)
                return;
        }
        try
        {
            if (block)
                await api.BlockAsync(r.Id).ConfigureAwait(true);
            else
                await api.UnblockAsync(r.Id).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowIssuedNotice(ServerOutageMonitor.UserText(ex));
            return;
        }
        ShowIssuedNotice(block
            ? T($"Купон …{r.Last2} заблокирован.", $"…{r.Last2} купону бөгөттөлдү.", $"Coupon …{r.Last2} blocked.", $"…{r.Last2} kuponu engellendi.", $"…{r.Last2} kuponi bloklandi.")
            : T($"Купон …{r.Last2} разблокирован.", $"…{r.Last2} купону бөгөттөн чыгарылды.", $"Coupon …{r.Last2} unblocked.", $"…{r.Last2} kuponunun engeli kaldırıldı.", $"…{r.Last2} kuponi blokdan chiqarildi."));
        RefreshIssued();
    }

    private async Task ReprintAsync(CouponRecord r)
    {
        var code = CouponCodeVault.Default.TryGet(r.Id);
        if (code is null)
        {
            ShowIssuedNotice(T("Код этого купона не сохранён на этом ПК — выдайте такой же купон заново.", "Бул купондун коду бул ПКда сакталган эмес — ушундай эле купонду кайра бериңиз.",
                "This coupon's code is not stored on this PC — issue the same coupon again.", "Bu kuponun kodu bu bilgisayarda saklı değil — aynı kuponu yeniden verin.", "Bu kuponning kodi shu kompyuterda saqlanmagan — xuddi shunday kuponni qayta bering."));
            return;
        }
        var used = r.ServerUsed ?? CouponUseJournal.Default.UsedCountOrNull(r.Id) ?? 0; // 2026-12-11: журнал не прочитан — для показа 0 (счётчик кассы сам fail-closed)
        var template = CouponTemplate.Load();
        var card = CouponPrint.CardOf(r, code, Math.Max(0, r.MaxUses - used), template, ClientVisitStatus.FromKey(r.VisitStatus) is var l && l != VisitLevel.None ? ClientVisitStatus.Name(l) : null);
        var error = await Task.Run(() => CouponPrint.PrintRibbon(card, 1)).ConfigureAwait(true);
        ShowIssuedNotice(error ?? T($"Купон …{r.Last2} напечатан.", $"…{r.Last2} купону басылды.", $"Coupon …{r.Last2} printed.", $"…{r.Last2} kuponu yazdırıldı.", $"…{r.Last2} kuponi chop etildi."));
    }

    private void ShowIssuedNotice(string text)
    {
        _issuedNotice.Text = text;
        _issuedNotice.IsVisible = true;
    }
}
