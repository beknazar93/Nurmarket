using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-19 (ТЗ «ИИ-закупщик», п. 5.1, вкладка 4): «Настройки» — по поставщику срок поставки, «заказываю раз в X дней» и мин. сумма; общие: период продаж, страховой запас, пороги цен,
/// утренний сбор. Свои настройки модуля лежат в procurement-settings.json; срок поставки и мин. сумма — те же, что у «Рекомендуемого заказа» (shop-automation.json), чтобы не вводить дважды.
/// Подписи над полями, поля в WrapPanel — не налезают друг на друга. Сохраняется только по кнопке.</summary>
public sealed partial class ProcurementWindow
{
    private sealed class SupplierEdit
    {
        public required ProcurementSupplier Supplier;
        public required TextBox Lead;
        public required TextBox Every;
        public required TextBox MinSum;
    }

    private static Control Cell(string label, Control field, double minWidth = 180)
    {
        var cell = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 8), MinWidth = minWidth };
        cell.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = label, TextWrapping = TextWrapping.Wrap }));
        cell.Children.Add(field);
        return cell;
    }

    private static TextBox NumBox(double value, string name)
    {
        var box = new TextBox { Text = Q(value), MinHeight = 44, HorizontalContentAlignment = HorizontalAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center, MinWidth = 120 };
        box.Classes.Add("num");
        AutomationProperties.SetName(box, name);
        box.GotFocus += (_, _) => box.SelectAll();
        return box;
    }

    private static bool TryNum(TextBox box, out double value)
    {
        var t = (box.Text ?? "").Trim().Replace(" ", "").Replace(',', '.');
        if (t.Length == 0)
        {
            value = 0;
            return true;
        }
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= 0 && value < 1e9;
    }

    private void RenderSettings()
    {
        var snap = _snapshot!;
        var st = snap.Settings.Clone();
        _content.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = T("Общие настройки", "Жалпы жөндөөлөр", "General settings", "Genel ayarlar", "Umumiy sozlamalar") }));
        var general = new WrapPanel { Orientation = Orientation.Horizontal };
        var period = new ComboBox { MinHeight = 44, MinWidth = 140, ItemsSource = new[] { 14, 28, 56 }.Select(d => T($"{d} дней", $"{d} күн", $"{d} days", $"{d} gün", $"{d} kun")).ToList() };
        period.SelectedIndex = st.PeriodDays == 14 ? 0 : st.PeriodDays == 56 ? 2 : 1;
        AutomationProperties.SetName(period, T("Период продаж для расчёта", "Эсептөө үчүн сатуу мөөнөтү", "Sales period for the calculation", "Hesap için satış dönemi", "Hisob uchun sotuv davri"));
        general.Children.Add(Cell(T("Период продаж для расчёта", "Эсептөө үчүн сатуу мөөнөтү", "Sales period for the calculation", "Hesap için satış dönemi", "Hisob uchun sotuv davri"), period));
        var every = NumBox(st.DefaultOrderEveryDays, T("Заказываю раз в, дней (по умолчанию)", "Канча күндө бир заказ (демейки)", "Order every, days (default)", "Kaç günde bir sipariş (varsayılan)", "Necha kunda bir buyurtma (odatiy)"));
        general.Children.Add(Cell(T("Заказываю раз в, дней (по умолчанию)", "Канча күндө бир заказ (демейки)", "Order every, days (default)", "Kaç günde bir sipariş (varsayılan)", "Necha kunda bir buyurtma (odatiy)"), every));
        var safety = NumBox(st.SafetyDays, T("Страховой запас, дней", "Сактык запас, күн", "Safety stock, days", "Emniyet stoku, gün", "Xavfsizlik zaxirasi, kun"));
        general.Children.Add(Cell(T("Страховой запас, дней", "Сактык запас, күн", "Safety stock, days", "Emniyet stoku, gün", "Xavfsizlik zaxirasi, kun"), safety));
        var rise = NumBox(st.RisePercent, T("Порог подорожания, %", "Кымбаттоо чеги, %", "Price rise threshold, %", "Zam eşiği, %", "Qimmatlashish chegarasi, %"));
        general.Children.Add(Cell(T("Порог подорожания, %", "Кымбаттоо чеги, %", "Price rise threshold, %", "Zam eşiği, %", "Qimmatlashish chegarasi, %"), rise));
        var riseSum = NumBox(st.RiseMinSum, T("Минимальная прибавка, сом", "Минималдуу кошумча, сом", "Minimum increase, som", "Asgari artış, som", "Minimal qo'shimcha, so'm"));
        general.Children.Add(Cell(T("Минимальная прибавка, сом", "Минималдуу кошумча, сом", "Minimum increase, som", "Asgari artış, som", "Minimal qo'shimcha, so'm"), riseSum));
        var move = NumBox(st.MovePercent, T("Экономия для переноса, %", "Которуу үчүн үнөмдөө, %", "Saving to suggest a move, %", "Taşıma için tasarruf, %", "Ko'chirish uchun tejam, %"));
        general.Children.Add(Cell(T("Экономия для переноса, %", "Которуу үчүн үнөмдөө, %", "Saving to suggest a move, %", "Taşıma için tasarruf, %", "Ko'chirish uchun tejam, %"), move));
        var moveSum = NumBox(st.MoveMinSum, T("Экономия для переноса, сом", "Которуу үчүн үнөмдөө, сом", "Saving to suggest a move, som", "Taşıma için tasarruf, som", "Ko'chirish uchun tejam, so'm"));
        general.Children.Add(Cell(T("Экономия для переноса, сом", "Которуу үчүн үнөмдөө, сом", "Saving to suggest a move, som", "Taşıma için tasarruf, som", "Ko'chirish uchun tejam, so'm"), moveSum));
        _content.Children.Add(general);
        var morning = new CheckBox
        {
            Content = T("Утром собирать черновики заказов сам", "Эртең менен заказдардын долбоорлорун өзү чогултсун", "Collect draft orders by itself in the morning", "Sabahları taslak siparişleri kendisi topla", "Ertalab buyurtma qoralamalarini o'zi yig'sin"),
            IsChecked = st.MorningCollect, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center,
        };
        _content.Children.Add(morning);

        _content.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = T("Поставщики", "Жеткирүүчүлөр", "Suppliers", "Tedarikçiler", "Yetkazib beruvchilar"), Margin = new Thickness(0, 8, 0, 0) }));
        var edits = new List<SupplierEdit>();
        foreach (var sup in snap.Suppliers.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Take(80))
        {
            var box = new StackPanel { Spacing = 4 };
            box.Children.Add(Strong(new ThemedText("NurFontBody") { Text = sup.Name, TextWrapping = TextWrapping.Wrap }));
            box.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = sup.Phone.Length > 0 ? T($"WhatsApp: {sup.Phone}", $"WhatsApp: {sup.Phone}", $"WhatsApp: {sup.Phone}", $"WhatsApp: {sup.Phone}", $"WhatsApp: {sup.Phone}")
                    : T("Телефона нет — заказ откроется в WhatsApp без номера. Телефон меняется в «Закупки → Поставщики».", "Телефону жок — заказ WhatsAppта номерсиз ачылат. Телефон «Сатып алуулар → Жеткирүүчүлөр» бөлүмүндө өзгөртүлөт.",
                        "No phone — the order opens in WhatsApp without a number. Change the phone in “Purchases → Suppliers”.", "Telefon yok — sipariş WhatsApp'ta numarasız açılır. Telefon «Satın alma → Tedarikçiler» bölümünde değiştirilir.", "Telefon yo'q — buyurtma WhatsApp'da raqamsiz ochiladi. Telefon «Xaridlar → Yetkazib beruvchilar» bo'limida o'zgartiriladi."),
            }));
            var fields = new WrapPanel { Orientation = Orientation.Horizontal };
            var lead = NumBox(sup.LeadDays, T("Срок поставки, дней", "Жеткирүү мөөнөтү, күн", "Delivery time, days", "Teslimat süresi, gün", "Yetkazish muddati, kun") + " " + sup.Name);
            var ev = NumBox(sup.OrderEveryDays, T("Заказываю раз в, дней", "Канча күндө бир заказ", "Order every, days", "Kaç günde bir sipariş", "Necha kunda bir buyurtma") + " " + sup.Name);
            var min = NumBox(sup.MinOrderSum, T("Минимальная сумма заказа, сом", "Заказдын минималдуу суммасы, сом", "Minimum order sum, som", "Asgari sipariş tutarı, som", "Minimal buyurtma summasi, so'm") + " " + sup.Name);
            fields.Children.Add(Cell(T("Срок поставки, дней", "Жеткирүү мөөнөтү, күн", "Delivery time, days", "Teslimat süresi, gün", "Yetkazish muddati, kun"), lead, 150));
            fields.Children.Add(Cell(T("Заказываю раз в, дней", "Канча күндө бир заказ", "Order every, days", "Kaç günde bir sipariş", "Necha kunda bir buyurtma"), ev, 150));
            fields.Children.Add(Cell(T("Минимальная сумма заказа, сом", "Заказдын минималдуу суммасы, сом", "Minimum order sum, som", "Asgari sipariş tutarı, som", "Minimal buyurtma summasi, so'm"), min, 200));
            box.Children.Add(fields);
            edits.Add(new SupplierEdit { Supplier = sup, Lead = lead, Every = ev, MinSum = min });
            _content.Children.Add(PanelCard(box));
        }
        if (edits.Count == 0)
            _content.Children.Add(SectionCards.Empty(this, T("Список поставщиков не загружен.", "Жеткирүүчүлөрдүн тизмеси жүктөлгөн жок.", "The supplier list is not loaded.", "Tedarikçi listesi yüklenmedi.", "Yetkazib beruvchilar ro'yxati yuklanmagan.")));

        var save = SectionCards.Primary(T("Сохранить настройки", "Жөндөөлөрдү сактоо", "Save settings", "Ayarları kaydet", "Sozlamalarni saqlash"));
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Click += (_, _) =>
        {
            if (!TryNum(every, out var ed) || !TryNum(safety, out var sf) || !TryNum(rise, out var rp) || !TryNum(riseSum, out var rs) || !TryNum(move, out var mp) || !TryNum(moveSum, out var ms)
                || edits.Any(e => !TryNum(e.Lead, out _) || !TryNum(e.Every, out _) || !TryNum(e.MinSum, out _)))
            {
                SetStatus(T("Проверьте числа: везде нужны цифры (дробную часть можно писать через запятую).", "Сандарды текшериңиз: бардык жерде сандар керек (бөлчөк бөлүгүн үтүр менен жазса болот).",
                    "Check the numbers: digits are needed everywhere (a fraction may be written with a comma).", "Sayıları kontrol edin: her yerde rakam gerekir (kesir virgülle yazılabilir).", "Raqamlarni tekshiring: hamma joyda raqam kerak (kasr qismini vergul bilan yozish mumkin)."));
                return;
            }
            SaveSettings(snap, st, period.SelectedIndex, ed, sf, rp, rs, mp, ms, morning.IsChecked == true, edits);
        };
        _content.Children.Add(save);
    }

    private void SaveSettings(ProcurementSnapshot snap, ProcurementSettings st, int periodIndex, double every, double safety, double rise, double riseSum, double move, double moveSum, bool morning, List<SupplierEdit> edits)
    {
        st.PeriodDays = periodIndex == 0 ? 14 : periodIndex == 2 ? 56 : 28;
        st.DefaultOrderEveryDays = (int)Math.Round(every);
        st.SafetyDays = safety;
        st.RisePercent = rise;
        st.RiseMinSum = riseSum;
        st.MovePercent = move;
        st.MoveMinSum = moveSum;
        st.MorningCollect = morning;
        var rules = new List<(string Id, int Lead, double Min)>();
        foreach (var e in edits)
        {
            TryNum(e.Lead, out var lead);
            TryNum(e.Every, out var ev);
            TryNum(e.MinSum, out var min);
            var leadDays = Math.Clamp((int)Math.Round(lead), 0, 90);
            var everyDays = Math.Clamp((int)Math.Round(ev), 1, 90);
            if (everyDays != st.OrderEveryOf(e.Supplier.Id))
                st.SupplierOrderEveryDays[e.Supplier.Id] = everyDays;
            if (leadDays != e.Supplier.LeadDays || Math.Abs(min - e.Supplier.MinOrderSum) > 0.004)
                rules.Add((e.Supplier.Id, leadDays, min));
        }
        ProcurementSettingsStore.Save(st);
        if (rules.Count > 0)
            ShopAutomationSettings.Update(d =>
            {
                foreach (var (id, leadDays, min) in rules)
                {
                    if (!d.Suppliers.TryGetValue(id, out var rule))
                        d.Suppliers[id] = rule = new SupplierPlanRule();
                    rule.LeadDays = leadDays;
                    rule.MinOrderSum = min;
                }
            });
        ProcurementDataLoader.Invalidate();
        SetStatus(T("Настройки сохранены. Нажмите «Собрать заказы» во вкладке «Что заказать» — план пересчитается по новым значениям.", "Жөндөөлөр сакталды. «Эмнени заказ берүү» өтмөгүндө «Заказдарды чогултуу» басыңыз — план жаңы маанилер боюнча кайра эсептелет.",
            "Settings saved. Press “Collect orders” in the “What to order” tab — the plan is recalculated with the new values.", "Ayarlar kaydedildi. «Ne sipariş edilecek» sekmesinde «Siparişleri topla»ya basın — plan yeni değerlerle yeniden hesaplanır.", "Sozlamalar saqlandi. «Nima buyurtma qilish» yorlig'ida «Buyurtmalarni yig'ish»ni bosing — reja yangi qiymatlar bo'yicha qayta hisoblanadi."));
    }
}
