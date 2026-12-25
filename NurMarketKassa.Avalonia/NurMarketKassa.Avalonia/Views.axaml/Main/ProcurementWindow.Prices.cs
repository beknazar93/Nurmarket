using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-19 (ТЗ «ИИ-закупщик», п. 5.1, вкладки 2 и 3): «Сравнение цен» (предложения «дешевле у другого поставщика» и перенос) и «Закупочные цены» (подорожания за 30/90 дней, совет по наценке).
/// Закупочные цены видны только с правом на закупку; без него обе вкладки только объясняют это. Цену продажи окно не меняет — совет по наценке показывается текстом.</summary>
public sealed partial class ProcurementWindow
{
    private int _riseDays = 30;

    private Control NoAccess() => SectionCards.Empty(this, T("Закупочные цены скрыты: у вас нет права на просмотр закупки. Обратитесь к владельцу.", "Сатып алуу баалары жашырылган: сизде закупканы көрүүгө укук жок. Ээсине кайрылыңыз.",
        "Purchase prices are hidden: you have no right to see purchases. Ask the owner.", "Alış fiyatları gizli: satın almayı görme yetkiniz yok. Sahibe başvurun.", "Xarid narxlari yashirilgan: sizda xaridni ko'rish huquqi yo'q. Egasiga murojaat qiling."));

    private Border PanelCard(Control content)
    {
        var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), Child = content };
        PanelLook(b);
        return b;
    }

    private static string Day(DateTime? at) => at is { } d ? d.ToString("dd.MM.yyyy") : "";

    // ------------------------------------------------------------------ «Сравнение цен»

    private void RenderComparison()
    {
        var snap = _snapshot!;
        if (!_canSeePurchase())
        {
            _content.Children.Add(NoAccess());
            return;
        }
        _content.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T($"Цены берутся из ваших приходов (не старше {snap.Settings.PriceFreshDays} дн.) и из цен, вписанных вручную. Предлагаем перенести, только если дешевле не меньше чем на {Q(snap.Settings.MovePercent)} % и {MoneyText.Som(snap.Settings.MoveMinSum)}, а срок поставки и минимальная сумма подходят.",
                $"Баалар кирешелериңизден ({snap.Settings.PriceFreshDays} күндөн эски эмес) жана кол менен жазылган баалардан алынат. Арзаныраак болсо гана которууну сунуштайбыз: кеминде {Q(snap.Settings.MovePercent)} % жана {MoneyText.Som(snap.Settings.MoveMinSum)}, жеткирүү мөөнөтү жана минималдуу сумма туура келсе.",
                $"Prices come from your receipts (not older than {snap.Settings.PriceFreshDays} d) and from prices entered by hand. We suggest moving only if it is cheaper by at least {Q(snap.Settings.MovePercent)} % and {MoneyText.Som(snap.Settings.MoveMinSum)}, and delivery time and minimum sum fit.",
                $"Fiyatlar girişlerinizden ({snap.Settings.PriceFreshDays} günden eski olmayan) ve elle girilenlerden alınır. Yalnızca en az %{Q(snap.Settings.MovePercent)} ve {MoneyText.Som(snap.Settings.MoveMinSum)} daha ucuzsa, teslimat süresi ve asgari tutar uygunsa taşımayı öneririz.",
                $"Narxlar kirimlaringizdan ({snap.Settings.PriceFreshDays} kundan eski emas) va qo'lda yozilganlardan olinadi. Faqat kamida {Q(snap.Settings.MovePercent)} % va {MoneyText.Som(snap.Settings.MoveMinSum)} arzon bo'lsa, yetkazish muddati va minimal summa mos kelsa ko'chirishni taklif qilamiz."),
        }));
        var offers = snap.MoveOffers(_sessions);
        foreach (var offer in offers.Take(20))
        {
            var box = new StackPanel { Spacing = 4 };
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            head.Children.Add(Strong(new ThemedText("NurFontSubtitle")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = T($"Перенести {offer.Count} товаров к «{offer.SupplierName}»: экономия {MoneyText.Som(offer.TotalSaving)}", $"{offer.Count} товарды «{offer.SupplierName}» жеткирүүчүсүнө которуу: үнөмдөө {MoneyText.Som(offer.TotalSaving)}",
                    $"Move {offer.Count} items to “{offer.SupplierName}”: save {MoneyText.Som(offer.TotalSaving)}", $"{offer.Count} ürünü «{offer.SupplierName}» firmasına taşı: {MoneyText.Som(offer.TotalSaving)} tasarruf", $"{offer.Count} ta mahsulotni «{offer.SupplierName}» ga ko'chirish: {MoneyText.Som(offer.TotalSaving)} tejam"),
            }));
            var move = SectionCards.Primary(T("Перенести", "Которуу", "Move", "Taşı", "Ko'chirish"));
            move.Margin = new Thickness(12, 0, 0, 0);
            AutomationProperties.SetName(move, T("Перенести товары к поставщику", "Товарларды жеткирүүчүгө которуу", "Move the items to the supplier", "Ürünleri tedarikçiye taşı", "Tovarlarni yetkazib beruvchiga ko'chirish") + " " + offer.SupplierName);
            move.Click += (_, _) =>
            {
                var moved = snap.ApplyMove(offer, _sessions);
                SetStatus(T($"Перенесено строк: {moved}. Проверьте заказы во вкладке «Что заказать» — черновики ещё не сохранены.", $"Которулган саптар: {moved}. «Эмнени заказ берүү» өтмөгүндө заказдарды текшериңиз — долбоорлор али сакталган жок.",
                    $"Lines moved: {moved}. Check the orders in the “What to order” tab — drafts are not saved yet.", $"Taşınan satır: {moved}. «Ne sipariş edilecek» sekmesinde siparişleri kontrol edin — taslaklar henüz kaydedilmedi.", $"Ko'chirilgan qatorlar: {moved}. «Nima buyurtma qilish» yorlig'ida buyurtmalarni tekshiring — qoralamalar hali saqlanmadi."));
                KeepScroll(Render);
            };
            Grid.SetColumn(move, 1);
            head.Children.Add(move);
            box.Children.Add(head);
            foreach (var a in offer.Items)
                box.Children.Add(Colored(new ThemedText("NurFontBody")
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = T($"{a.ProductName}: {MoneyText.Som(a.CurrentPrice)} → {MoneyText.Som(a.TargetPrice)} (цена от {Day(a.TargetPriceAt)}), экономия {MoneyText.Som(a.Saving)} ({Q(Math.Round(a.SavingPercent, 1))} %)",
                        $"{a.ProductName}: {MoneyText.Som(a.CurrentPrice)} → {MoneyText.Som(a.TargetPrice)} ({Day(a.TargetPriceAt)} баасы), үнөмдөө {MoneyText.Som(a.Saving)} ({Q(Math.Round(a.SavingPercent, 1))} %)",
                        $"{a.ProductName}: {MoneyText.Som(a.CurrentPrice)} → {MoneyText.Som(a.TargetPrice)} (price of {Day(a.TargetPriceAt)}), saves {MoneyText.Som(a.Saving)} ({Q(Math.Round(a.SavingPercent, 1))} %)",
                        $"{a.ProductName}: {MoneyText.Som(a.CurrentPrice)} → {MoneyText.Som(a.TargetPrice)} ({Day(a.TargetPriceAt)} fiyatı), tasarruf {MoneyText.Som(a.Saving)} (%{Q(Math.Round(a.SavingPercent, 1))})",
                        $"{a.ProductName}: {MoneyText.Som(a.CurrentPrice)} → {MoneyText.Som(a.TargetPrice)} ({Day(a.TargetPriceAt)} dagi narx), tejam {MoneyText.Som(a.Saving)} ({Q(Math.Round(a.SavingPercent, 1))} %)"),
                }, "BrushText"));
            _content.Children.Add(PanelCard(box));
        }

        // Остальные подсказки: дешевле, но везёт дольше / не хватит до мин. суммы / цена устарела.
        var others = _sessions.SelectMany(s => s.Rows.Where(r => r.Qty > 0 && r.Advice is { } a && a.Kind != PriceAdviceKind.Move).Select(r => (s, r))).Take(40).ToList();
        if (others.Count > 0)
        {
            _content.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = T("Подсказки", "Кеңештер", "Hints", "İpuçları", "Maslahatlar"), Margin = new Thickness(0, 6, 0, 0) }));
            foreach (var (s, r) in others)
                _content.Children.Add(Soft(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, Text = $"{r.Name} ({s.Supplier.Name}): {r.Advice!.Text}" }));
        }
        if (offers.Count == 0 && others.Count == 0)
            _content.Children.Add(SectionCards.Empty(this, T("Выгодных предложений нет: у других поставщиков не дешевле или экономия мелкая. Цены накапливаются из ваших приходов — чем больше приходов, тем точнее сравнение.",
                "Пайдалуу сунуштар жок: башка жеткирүүчүлөрдө арзан эмес же үнөмдөө майда. Баалар кирешелериңизден топтолот — киреше көп болсо, салыштыруу так болот.",
                "No good offers: other suppliers are not cheaper or the saving is small. Prices accumulate from your receipts — the more receipts, the more accurate the comparison.",
                "Avantajlı teklif yok: diğer tedarikçiler daha ucuz değil veya tasarruf küçük. Fiyatlar girişlerinizden birikir — ne kadar çok giriş, o kadar doğru karşılaştırma.",
                "Foydali takliflar yo'q: boshqa yetkazib beruvchilar arzon emas yoki tejam kichik. Narxlar kirimlaringizdan to'planadi — kirim ko'p bo'lsa, solishtirish aniqroq.")));
    }

    // ------------------------------------------------------------------ «Закупочные цены»

    private void RenderPrices()
    {
        var snap = _snapshot!;
        if (!_canSeePurchase())
        {
            _content.Children.Add(NoAccess());
            return;
        }
        var periods = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var days in new[] { 30, 90 })
        {
            var d = days;
            var b = SectionCards.Secondary(T($"{d} дней", $"{d} күн", $"{d} days", $"{d} gün", $"{d} kun"));
            b.Margin = new Thickness(0, 0, 8, 4);
            b.FontWeight = _riseDays == d ? FontWeight.Bold : FontWeight.Normal;
            b.Click += (_, _) =>
            {
                _riseDays = d;
                Render();
            };
            periods.Children.Add(b);
        }
        _content.Children.Add(periods);
        var rises = _riseDays == 30 ? snap.Rises30 : snap.Rises90;
        _content.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T($"Показываем товары, у которых закупочная цена выросла не меньше чем на {Q(snap.Settings.RisePercent)} % и {MoneyText.Som(snap.Settings.RiseMinSum)}, и «ползучий» рост (несколько повышений подряд). Цена продажи сама не меняется — вы решаете.",
                $"Сатып алуу баасы кеминде {Q(snap.Settings.RisePercent)} % жана {MoneyText.Som(snap.Settings.RiseMinSum)} өскөн товарларды, ошондой эле «акырындап» өсүүнү (удаа бир нече жолу кымбаттоо) көрсөтөбүз. Сатуу баасы өзү өзгөрбөйт — чечимди сиз кабыл аласыз.",
                $"We show products whose purchase price rose by at least {Q(snap.Settings.RisePercent)} % and {MoneyText.Som(snap.Settings.RiseMinSum)}, and “creeping” rises (several increases in a row). The selling price does not change by itself — you decide.",
                $"Alış fiyatı en az %{Q(snap.Settings.RisePercent)} ve {MoneyText.Som(snap.Settings.RiseMinSum)} artan ürünleri ve «sürekli» artışı (art arda birkaç zam) gösteriyoruz. Satış fiyatı kendiliğinden değişmez — karar sizin.",
                $"Xarid narxi kamida {Q(snap.Settings.RisePercent)} % va {MoneyText.Som(snap.Settings.RiseMinSum)} oshgan mahsulotlarni hamda «sekin» o'sishni (ketma-ket bir necha qimmatlashish) ko'rsatamiz. Sotuv narxi o'zi o'zgarmaydi — qaror sizniki."),
        }));
        if (rises.Count == 0)
        {
            _content.Children.Add(SectionCards.Empty(this, T("Подорожаний за этот срок нет.", "Бул мөөнөттө кымбаттоо жок.", "No price rises in this period.", "Bu dönemde zam yok.", "Bu davrda qimmatlashish yo'q.")));
            return;
        }
        foreach (var rise in rises.Take(150))
        {
            var box = new StackPanel { Spacing = 2 };
            box.Children.Add(Strong(new ThemedText("NurFontBody") { Text = $"{rise.ProductName} · {rise.SupplierName}", TextWrapping = TextWrapping.Wrap }));
            box.Children.Add(Colored(new ThemedText("NurFontBody") { Text = rise.Text + " · " + Day(rise.At), TextWrapping = TextWrapping.Wrap }, "BrushWarning"));
            if (rise.CreepText.Length > 0)
                box.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = rise.CreepText, TextWrapping = TextWrapping.Wrap }));
            if (_riseDays == 30 && snap.Markups.TryGetValue(rise.ProductId, out var markup))
                box.Children.Add(Colored(new ThemedText("NurFontCaption") { Text = markup.Text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold }, "BrushText"));
            _content.Children.Add(PanelCard(box));
        }
    }
}
