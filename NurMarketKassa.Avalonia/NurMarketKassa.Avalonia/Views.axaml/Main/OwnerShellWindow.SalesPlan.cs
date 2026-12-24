using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-05, ТЗ часть 7, п. 2.5 «Прогресс к цели» — сервер выложил `GET/PUT /api/main/sales-targets/` 05.10
/// около 04:30 (владелец: «если бэкенд добавит — сразу применяй»). Карточка «План продаж на месяц» в «Сводке»: цель
/// месяца (задаёт владелец здесь же), продано с 1-го числа (отчёт сервера), сколько нужно в день до конца месяца,
/// успеваем ли при нынешнем темпе и сколько принесла допродажа (журнал recommendations, если есть).</summary>
public partial class OwnerShellWindow
{
    private const string SalesTargetsPath = "api/main/sales-targets/";
    private DateTime _salesPlanAt = DateTime.MinValue;
    private bool _salesPlanUnsupported;
    private bool _salesPlanEditing;

    private static string T5(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private async Task RefreshSalesPlanAsync(bool force = false)
    {
        // 2026-10-05: план продаж — аналитика, на тарифе «Старт» его нет (как «Аналитики» и «ABC»).
        if (!TariffGate.CanUseSalesAnalytics)
        {
            SalesPlanCard.IsVisible = false;
            return;
        }
        if (_salesPlanUnsupported || _salesPlanEditing || (!force && DateTime.UtcNow - _salesPlanAt < TimeSpan.FromMinutes(5)))
            return;
        _salesPlanAt = DateTime.UtcNow;
        var monthStart = new DateTime(ServerClock.Today.Year, ServerClock.Today.Month, 1);
        var month = monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        try
        {
            var api = App.GetRequiredService<NurMarketApiClient>();
            var data = await api.RequestAsync(HttpMethod.Get, SalesTargetsPath, null,
                new Dictionary<string, string> { ["month"] = month }, _cts.Token, TimeSpan.FromSeconds(15)).ConfigureAwait(true); // 2026-11-03 (С-22): токен окна вместо CancellationToken.None — закрытие окна отменяет запрос
            var target = ReadTarget(data);
            var report = await App.SalesApi.MarketSalesReportAsync(monthStart, ServerClock.Today, _cts.Token).ConfigureAwait(true);
            // 2026-12-23 (аудит владельца №3, п. 9): выручка не пришла — «—», а не 0 («Продано 0… Отстаём»)
            // 2026-12-23 (аудит владельца №8, п. 10): деньги плана — decimal (было double)
            decimal? sold = report.ValueKind == JsonValueKind.Object && report.TryGetProperty("cards", out var cards) && cards.ValueKind == JsonValueKind.Object
                && cards.TryGetProperty("revenue", out var rv) && rv.ValueKind is JsonValueKind.Number or JsonValueKind.String
                ? Num(cards, "revenue") : null;
            decimal? upsell = null;
            if (App.AppHost?.Services.GetService(typeof(RecommendationsApi)) is RecommendationsApi rec)
                upsell = (await rec.GetStatsAsync(monthStart, ServerClock.Today).ConfigureAwait(true)) is { } stats ? NurMarketKassa.Services.OwnerJsonMoney.FromDouble(stats.Revenue) : null;
            RenderSalesPlan(monthStart, target, sold, upsell);
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            _salesPlanUnsupported = true;
            SalesPlanCard.IsVisible = false;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Owner app: план продаж не обновлён ({ex.Message}).", "WARNING");
        }
    }

    private static decimal ReadTarget(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object ? NurMarketKassa.Services.OwnerJsonMoney.NumOrNull(data, "revenue_target") ?? 0m : 0m; // 2026-12-23 (аудит №8): decimal, строгий разбор

    internal void RenderSalesPlan(DateTime monthStart, decimal target, decimal? soldOrNull, decimal? upsell)
    {
        SalesPlanCard.IsVisible = true;
        SalesPlanHost.Children.Clear();
        var monthName = monthStart.ToString("MMMM", UiCulture);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 4) };
        head.Children.Add(new TextBlock
        {
            Text = T5($"План продаж на {monthName}", $"{monthName} айына сатуу планы", $"Sales plan for {monthName}", $"{monthName} satış planı", $"{monthName} uchun savdo rejasi"),
            Classes = { "cardTitle" },
        });
        var edit = new Button { Classes = { "link" }, Content = target > 0 ? T5("Изменить", "Өзгөртүү", "Change", "Değiştir", "O'zgartirish") : "" , IsVisible = target > 0 };
        edit.Click += (_, _) => ShowSalesPlanEditor(monthStart, target, soldOrNull, upsell);
        Grid.SetColumn(edit, 1);
        head.Children.Add(edit);
        SalesPlanHost.Children.Add(head);

        if (target <= 0)
        {
            ShowSalesPlanEditor(monthStart, target, soldOrNull, upsell, keepHead: true);
            return;
        }
        if (soldOrNull is not { } sold)
        {
            SalesPlanHost.Children.Add(Line(T5($"План {Money(target)} · продано — (отчёт продаж не загрузился, сравнить не с чем)",
                $"План {Money(target)} · сатылды — (сатуу отчёту жүктөлгөн жок, салыштырууга эч нерсе жок)", $"Plan {Money(target)} · sold — (the sales report did not load, nothing to compare)",
                $"Plan {Money(target)} · satılan — (satış raporu yüklenmedi, karşılaştırılacak bir şey yok)", $"Reja {Money(target)} · sotildi — (savdo hisoboti yuklanmadi, solishtirib bo'lmaydi)"), bold: true));
            return;
        }

        var daysInMonth = DateTime.DaysInMonth(monthStart.Year, monthStart.Month);
        var dayNo = ServerClock.Today.Day;
        var daysLeft = daysInMonth - dayNo + 1;
        // 2026-10-19, этап О10 (аудит: «План 100 %» при реальных 392 %): число — настоящий процент выполнения,
        // полоса заполняется не больше чем до конца (Maximum = 100).
        var percent = sold / target * 100m;
        var expected = NurMarketKassa.Services.OwnerReportRules.PlanForecast(sold, dayNo, daysInMonth, YesterdayShareNow()?.Revenue); // 2026-12-24 (аудит владельца №12, п. 10): сегодняшний день — не целым
        var onTrack = expected >= target;
        var perDay = Math.Max(0m, (target - sold) / Math.Max(1, daysLeft));

        // 2026-10-19, этап О10: «392 %» не разрывается переносом (неразрывный пробел перед %).
        SalesPlanHost.Children.Add(Line(T5($"Продано {Money(sold)} из {Money(target)} ({percent:0}\u00A0%)",
            $"Сатылды {Money(sold)} / {Money(target)} ({percent:0}\u00A0%)", $"Sold {Money(sold)} of {Money(target)} ({percent:0}\u00A0%)",
            $"Satılan {Money(sold)} / {Money(target)} (%{percent:0})", $"Sotildi {Money(sold)} / {Money(target)} ({percent:0}\u00A0%)"), bold: true));
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = (double)Math.Min(100m, percent), Height = 8, CornerRadius = new CornerRadius(4) };
        // 2026-10-18, этап О1 (у цвета одна роль): полоса — цветом текста темы, а не синим акцентом Fluent; «успеваем/отстаём» —
        // обычным текстом (красный/зелёный в сводке — только стрелки изменений и просрочка).
        bar.Bind(ProgressBar.ForegroundProperty, bar.GetResourceObservable("BrushText"));
        SalesPlanHost.Children.Add(bar);
        if (sold >= target)
        {
            // 2026-10-19, этап О10: при перевыполнении — сколько продано сверх плана.
            var over = sold - target;
            SalesPlanHost.Children.Add(Line(over >= 1m
                ? T5($"✓ План выполнен: сверх плана {Money(over)}", $"✓ План аткарылды: пландан ашыкча {Money(over)}", $"✓ Plan reached: {Money(over)} above the plan",
                    $"✓ Plan tamamlandı: planın {Money(over)} üstünde", $"✓ Reja bajarildi: rejadan {Money(over)} ortiq")
                : T5("✓ План выполнен", "✓ План аткарылды", "✓ Plan reached", "✓ Plan tamamlandı", "✓ Reja bajarildi")));
        }
        else
        {
            SalesPlanHost.Children.Add(Line(T5($"Осталось {daysLeft} дн.: нужно {Money(perDay)} в день",
                $"{daysLeft} күн калды: күнүнө {Money(perDay)} керек", $"{daysLeft} days left: {Money(perDay)} a day needed",
                $"{daysLeft} gün kaldı: günde {Money(perDay)} gerekli", $"{daysLeft} kun qoldi: kuniga {Money(perDay)} kerak")));
            SalesPlanHost.Children.Add(Line(onTrack
                ? T5($"✓ Успеваем: при нынешнем темпе будет {Money(expected)}", $"✓ Үлгүрөбүз: ушул темп менен {Money(expected)} болот",
                    $"✓ On track: at this pace {Money(expected)}", $"✓ Yetişiyoruz: bu hızla {Money(expected)}", $"✓ Ulguramiz: shu sur'atda {Money(expected)}")
                : T5($"Отстаём: при нынешнем темпе будет {Money(expected)}", $"Артта калып жатабыз: ушул темп менен {Money(expected)}",
                    $"Behind: at this pace {Money(expected)}", $"Geride: bu hızla {Money(expected)}", $"Orqada: shu sur'atda {Money(expected)}"),
                bold: !onTrack));
        }
        if (upsell is > 0)
            SalesPlanHost.Children.Add(Line(T5($"Допродажа «С этим часто берут»: {Money(upsell.Value)}", $"«Муну менен көп алышат»: {Money(upsell.Value)}",
                $"“Often bought with”: {Money(upsell.Value)}", $"«Bununla sık alınır»: {Money(upsell.Value)}", $"«Bu bilan ko'p olishadi»: {Money(upsell.Value)}")));
    }

    private void ShowSalesPlanEditor(DateTime monthStart, decimal target, decimal? sold, decimal? upsell, bool keepHead = false)
    {
        _salesPlanEditing = true;
        if (!keepHead)
        {
            while (SalesPlanHost.Children.Count > 1)
                SalesPlanHost.Children.RemoveAt(1);
        }
        SalesPlanHost.Children.Add(Line(T5("Сколько хотите продать за месяц? Касса и программа покажут, успеваете ли.",
            "Айына канча сатууну каалайсыз? Программа үлгүрүп жатасызбы — көрсөтөт.", "How much do you want to sell this month? The app will show whether you are on track.",
            "Bu ay ne kadar satmak istiyorsunuz? Program yetişip yetişmediğinizi gösterir.", "Bu oy qancha sotmoqchisiz? Dastur ulgurayapsizmi — ko'rsatadi.")));
        var box = new TextBox { Text = target > 0 ? target.ToString("0", CultureInfo.InvariantCulture) : "", Watermark = "1 500 000", Height = 40, VerticalContentAlignment = VerticalAlignment.Center };
        var save = UiKit.Primary(this, T5("Сохранить план", "Планды сактоо", "Save plan", "Planı kaydet", "Rejani saqlash"));
        save.Height = 40;
        var status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        // 2026-12-23 (аудит владельца №3, п. 9): «Отмена» (и Esc) — вернуть карточку без сохранения; Enter — сохранить. Раньше флаг редактирования снимался
        // только успешным сохранением, и карточка не обновлялась, пока владелец не сохранит.
        var cancel = UiKit.Ghost(this, T5("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        cancel.Height = 40;
        cancel.Name = "SalesPlanCancel";
        cancel.IsVisible = target > 0;
        cancel.Click += (_, _) =>
        {
            _salesPlanEditing = false;
            RenderSalesPlan(monthStart, target, sold, upsell);
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto") };
        row.Children.Add(box);
        Grid.SetColumn(save, 2);
        row.Children.Add(save);
        Grid.SetColumn(cancel, 4);
        row.Children.Add(cancel);
        SalesPlanHost.Children.Add(row);
        SalesPlanHost.Children.Add(status);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && save.IsEnabled)
            {
                e.Handled = true;
                save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            else if (e.Key == Avalonia.Input.Key.Escape && cancel.IsVisible)
            {
                e.Handled = true;
                cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
        };
        save.Click += async (_, _) =>
        {
            var text = new string((box.Text ?? "").Where(c => char.IsDigit(c) || c is '.' or ',').ToArray()).Replace(',', '.');
            if (!decimal.TryParse(text, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value) || value <= 0)
            {
                status.IsVisible = true;
                status.Text = T5("Введите сумму, например 1500000", "Сумманы жазыңыз, мисалы 1500000", "Enter an amount, e.g. 1500000", "Bir tutar girin, ör. 1500000", "Summani kiriting, masalan 1500000");
                return;
            }
            save.IsEnabled = false;
            try
            {
                var month = monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                await App.GetRequiredService<NurMarketApiClient>().RequestAsync(HttpMethod.Put, SalesTargetsPath,
                    new Dictionary<string, object?> { ["month"] = month, ["revenue_target"] = value.ToString("0.00", CultureInfo.InvariantCulture) },
                    new Dictionary<string, string> { ["month"] = month }, _cts.Token, TimeSpan.FromSeconds(15)).ConfigureAwait(true); // 2026-12-23 (аудит владельца №7, п. 10): закрытие окна отменяет запрос
                PosLogger.Log($"Owner app: план продаж на {month} — {value:0} сом.", "INFO");
                _salesPlanEditing = false;
                await RefreshSalesPlanAsync(force: true).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                // окно закрывается — показывать некому
            }
            catch (Exception ex)
            {
                save.IsEnabled = true;
                status.IsVisible = true;
                status.Text = T5("Не сохранилось: ", "Сакталган жок: ", "Not saved: ", "Kaydedilmedi: ", "Saqlanmadi: ") + ServerTelegramBotApi.DescribeFields(ex);
            }
        };
    }

    private TextBlock Line(string text, bool bold = false, bool good = false, bool bad = false)
    {
        var t = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontSmall") { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(good ? "BrushSuccess" : bad ? "BrushDanger" : "BrushText"));
        return t;
    }

    private string Money(double v) => MoneyText.SomWhole(v); // 2026-12-23 (аудит владельца №5, дизайн): деньги — общим форматом MoneyText

    /// <summary>2026-12-23 (аудит владельца №8): деньги плана и долгов — decimal тем же форматом.</summary>
    private static string Money(decimal v) => MoneyText.SomWhole(v);
}
