using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-25 (сравнение с UMAG, раздел 6, п. 6; модуль Маркетплейса «Касса Плюс»): карточка «Запреты продажи» в «Настройки → Операции» программы владельца.
/// «Товары 18+» (касса спрашивает «Покупателю есть 18») и правила «не продаётся с … до …» (касса не добавляет, обход — PIN владельца/администратора).
/// Цели правила — категории и отдельные товары (поиск по каталогу). Правила — общий ключ настроек магазина (SaleRestrictions → SettingsCloudSync), действуют на всех кассах.
/// Модуль не подключён — карточка скрыта.</summary>
public sealed class SaleRestrictionsSettingsCard : Border
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    protected override Type StyleKeyOverride => typeof(Border);

    private readonly StackPanel _stack = new() { Spacing = 8 };
    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private SaleRestrictionSettings _rules = new();

    public SaleRestrictionsSettingsCard()
    {
        Name = "SaleRestrictionsCard";
        Classes.Add("SettingsCard");
        Padding = new Thickness(16);
        Child = _stack;
        AttachedToVisualTree += (_, _) =>
        {
            TariffGate.PacksChanged += OnModulesChanged;
            Rebuild(reload: true);
        };
        DetachedFromVisualTree += (_, _) => TariffGate.PacksChanged -= OnModulesChanged;
        Rebuild(reload: true);
    }

    private void OnModulesChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() => Rebuild(reload: true));

    private void Rebuild(bool reload)
    {
        IsVisible = SaleRestrictionFeature.IsAvailable;
        if (!IsVisible)
            return;
        if (reload)
            _rules = SaleRestrictions.Parse(UserPreferences.Instance.SaleRestrictionsJson); // своя копия для правки
        _stack.Children.Clear();
        _stack.Children.Add(new ThemedText("NurFontBody") { Text = T("Запреты продажи", "Сатууга тыюулар", "Sale restrictions", "Satış kısıtlamaları", "Sotuv cheklovlari"), Classes = { "SettingsCardTitle" } });
        _stack.Children.Add(Hint(T(
            "Правила действуют на всех кассах магазина. Время — по часам сервера, не по часам компьютера. Обход запрета по часам — только PIN владельца или администратора, каждый обход записывается в «Подозрительные операции».",
            "Эрежелер дүкөндүн бардык кассаларында иштейт. Убакыт — компьютердин эмес, сервердин сааты боюнча. Саат боюнча тыюуну айланып өтүү — ээсинин же администратордун PIN коду менен гана, ар бири «Шектүү операцияларга» жазылат.",
            "The rules apply on all tills of the shop. Time follows the server clock, not the computer clock. A time restriction can be bypassed only with the owner's or administrator's PIN; every bypass is recorded in “Suspicious operations”.",
            "Kurallar mağazanın tüm kasalarında geçerlidir. Saat bilgisayarın değil sunucunun saatine göredir. Saat yasağı yalnızca sahibin veya yöneticinin PIN'i ile aşılır; her aşım «Şüpheli işlemler»e yazılır.",
            "Qoidalar do'konning barcha kassalarida amal qiladi. Vaqt — kompyuter emas, server soati bo'yicha. Soat bo'yicha taqiqni faqat egasi yoki administrator PIN kodi bilan chetlab o'tish mumkin, har biri «Shubhali operatsiyalar»ga yoziladi.")));

        // 18+
        _stack.Children.Add(Subtitle(T("Товары 18+", "18+ товарлар", "18+ products", "18+ ürünler", "18+ mahsulotlar")));
        _stack.Children.Add(Hint(T("При добавлении в чек касса попросит подтвердить возраст одной кнопкой «Покупателю есть 18».",
            "Чекке кошкондо касса жашты «Сатып алуучу 18 жашта» бир баскычы менен ырастоону сурайт.",
            "When added to a receipt, the till asks to confirm the age with one button “Customer is 18+”.",
            "Fişe eklerken kasa yaşı tek düğmeyle «Müşteri 18 yaşında» onaylamayı ister.",
            "Chekka qo'shganda kassa yoshni bitta «Xaridor 18 yoshda» tugmasi bilan tasdiqlashni so'raydi.")));
        _stack.Children.Add(Targets(_rules.AdultCategories, _rules.AdultProducts, "SaleRulesAdult"));

        // По часам
        _stack.Children.Add(Subtitle(T("Не продаётся по часам", "Саат боюнча сатылбайт", "Not sold during hours", "Saatlere göre satılmaz", "Soatlar bo'yicha sotilmaydi")));
        _stack.Children.Add(Hint(T("Например, алкоголь с 23:00 до 08:00. Касса не добавит товар и напишет почему.",
            "Мисалы, спирт ичимдиктери 23:00дөн 08:00гө чейин. Касса товарды кошпойт жана себебин жазат.",
            "For example, alcohol from 23:00 to 08:00. The till will not add the product and will say why.",
            "Örneğin alkol 23:00–08:00 arası. Kasa ürünü eklemez ve nedenini yazar.",
            "Masalan, alkogol 23:00 dan 08:00 gacha. Kassa mahsulotni qo'shmaydi va sababini yozadi.")));
        for (var i = 0; i < _rules.Hours.Count; i++)
            _stack.Children.Add(HoursRow(_rules.Hours[i], i));
        var add = new Button
        {
            Name = "SaleRulesAddHours", MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Left,
            Content = T("+ Правило по часам", "+ Саат боюнча эреже", "+ Time rule", "+ Saat kuralı", "+ Soat qoidasi"),
        };
        add.Click += (_, _) =>
        {
            _rules.Hours.Add(new SaleHoursRule());
            Save();
            Rebuild(reload: false);
        };
        _stack.Children.Add(add);
        _stack.Children.Add(_status);
    }

    private Control HoursRow(SaleHoursRule rule, int index)
    {
        var box = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12) };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("BrushBorder"));
        var inner = new StackPanel { Spacing = 8 };
        var times = new WrapPanel { Orientation = Orientation.Horizontal };
        TextBox TimeBox(string text, string name, Action<string> set)
        {
            var tb = new TextBox { Name = name, Text = text, Width = 90, MinHeight = 44, MaxLength = 5, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
            Avalonia.Automation.AutomationProperties.SetName(tb, name.EndsWith("From", StringComparison.Ordinal) ? T("Время начала запрета", "Тыюунун башталышы", "Restriction start time", "Yasak başlangıç saati", "Taqiq boshlanish vaqti")
                : T("Время конца запрета", "Тыюунун аягы", "Restriction end time", "Yasak bitiş saati", "Taqiq tugash vaqti"));
            tb.LostFocus += (_, _) =>
            {
                if (SaleRestrictions.TryParseTime(tb.Text, out var m))
                {
                    var formatted = SaleRestrictions.FormatTime(m);
                    tb.Text = formatted;
                    set(formatted);
                    Save();
                }
                else
                    ShowStatus(T("Время пишите как 23:00 (часы от 0 до 23, минуты от 0 до 59).", "Убакытты 23:00 түрүндө жазыңыз (саат 0–23, мүнөт 0–59).", "Write the time as 23:00 (hours 0–23, minutes 0–59).",
                        "Saati 23:00 biçiminde yazın (saat 0–23, dakika 0–59).", "Vaqtni 23:00 ko'rinishida yozing (soat 0–23, daqiqa 0–59)."), error: true);
            };
            return tb;
        }
        times.Children.Add(Label(T("С", "Баштап", "From", "Başlangıç", "Dan")));
        times.Children.Add(TimeBox(rule.From, $"SaleRulesHours{index}From", v => rule.From = v));
        times.Children.Add(Label(T("до", "чейин", "to", "bitiş", "gacha")));
        times.Children.Add(TimeBox(rule.To, $"SaleRulesHours{index}To", v => rule.To = v));
        var remove = new Button { MinHeight = 44, Margin = new Thickness(8, 0, 0, 4), Content = T("Удалить правило", "Эрежени өчүрүү", "Delete rule", "Kuralı sil", "Qoidani o'chirish") };
        remove.Click += (_, _) =>
        {
            _rules.Hours.Remove(rule);
            Save();
            Rebuild(reload: false);
        };
        times.Children.Add(remove);
        inner.Children.Add(times);
        inner.Children.Add(Targets(rule.Categories, rule.Products, $"SaleRulesHours{index}"));
        box.Child = inner;
        return box;
    }

    /// <summary>Выбранные категории и товары правила (метки с «✕») и поиск «категория или товар» по каталогу.</summary>
    private Control Targets(List<string> categories, List<SaleRestrictionProduct> products, string name)
    {
        var panel = new StackPanel { Spacing = 6 };
        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in categories.ToList())
            chips.Children.Add(Chip(T("Категория: ", "Категория: ", "Category: ", "Kategori: ", "Toifa: ") + c, () => categories.Remove(c)));
        foreach (var p in products.ToList())
            chips.Children.Add(Chip(T("Товар: ", "Товар: ", "Product: ", "Ürün: ", "Mahsulot: ") + (p.Name.Length > 0 ? p.Name : p.Id), () => products.Remove(p)));
        if (chips.Children.Count == 0)
            chips.Children.Add(Hint(T("Пока ничего не выбрано.", "Азырынча эч нерсе тандалган жок.", "Nothing selected yet.", "Henüz bir şey seçilmedi.", "Hozircha hech narsa tanlanmagan.")));
        panel.Children.Add(chips);

        var search = new TextBox
        {
            Name = name + "Search", MinHeight = 44, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center,
            Watermark = T("Найти категорию или товар", "Категорияны же товарды табуу", "Find a category or product", "Kategori veya ürün bul", "Toifa yoki mahsulotni topish"),
        };
        Avalonia.Automation.AutomationProperties.SetName(search, search.Watermark);
        var results = new WrapPanel { Orientation = Orientation.Horizontal };
        search.TextChanged += (_, _) =>
        {
            results.Children.Clear();
            var q = (search.Text ?? "").Trim();
            if (q.Length < 2)
                return;
            foreach (var c in FindCategories(q).Where(c => !categories.Contains(c, StringComparer.OrdinalIgnoreCase)).Take(4))
                results.Children.Add(Pick("+ " + T("Категория: ", "Категория: ", "Category: ", "Kategori: ", "Toifa: ") + c, () => categories.Add(c)));
            foreach (var (id, title) in FindProducts(q).Where(p => products.All(x => x.Id != p.Id)).Take(6))
                results.Children.Add(Pick("+ " + title, () => products.Add(new SaleRestrictionProduct { Id = id, Name = title })));
            if (results.Children.Count == 0)
                results.Children.Add(Hint(T("Ничего не найдено.", "Эч нерсе табылган жок.", "Nothing found.", "Hiçbir şey bulunamadı.", "Hech narsa topilmadi.")));
        };
        panel.Children.Add(search);
        panel.Children.Add(results);
        return panel;
    }

    private static List<string> FindCategories(string q)
    {
        try
        {
            return NonExchangeableRules.AllCategories().Where(c => c.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Запреты продажи: категории не прочитаны ({ex.GetType().Name}).", "WARNING");
            return new List<string>();
        }
    }

    private static List<(string Id, string Title)> FindProducts(string q)
    {
        try
        {
            return CatalogCacheService.Products.ToArray()
                .Where(p => !string.IsNullOrWhiteSpace(p.Id) && ((p.Title ?? "").Contains(q, StringComparison.CurrentCultureIgnoreCase) || string.Equals(p.Barcode, q, StringComparison.Ordinal)))
                .Take(6).Select(p => (p.Id, p.Title ?? p.Id)).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Запреты продажи: поиск товара не выполнен ({ex.GetType().Name}).", "WARNING");
            return new List<(string, string)>();
        }
    }

    private Control Chip(string text, Action remove)
    {
        var button = new Button { MinHeight = 40, Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(10, 4), Content = text + "  ✕" };
        Avalonia.Automation.AutomationProperties.SetName(button, T("Убрать", "Алып салуу", "Remove", "Kaldır", "Olib tashlash") + " " + text);
        button.Click += (_, _) =>
        {
            remove();
            Save();
            Rebuild(reload: false);
        };
        return button;
    }

    private Control Pick(string text, Action add)
    {
        var button = new Button { MinHeight = 40, Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(10, 4), Content = text };
        Avalonia.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) =>
        {
            add();
            Save();
            Rebuild(reload: false);
        };
        return button;
    }

    private void Save()
    {
        if (SaleRestrictions.Save(_rules))
            ShowStatus(T("Сохранено. На другие кассы правила придут в течение минуты.", "Сакталды. Башка кассаларга эрежелер бир мүнөттүн ичинде жетет.", "Saved. Other tills get the rules within a minute.",
                "Kaydedildi. Kurallar diğer kasalara bir dakika içinde ulaşır.", "Saqlandi. Boshqa kassalarga qoidalar bir daqiqa ichida yetadi."), error: false);
        else
            ShowStatus(T("Не сохранено: правил слишком много.", "Сакталган жок: эрежелер өтө көп.", "Not saved: too many rules.", "Kaydedilmedi: kural çok fazla.", "Saqlanmadi: qoidalar juda ko'p."), error: true);
    }

    private void ShowStatus(string text, bool error)
    {
        _status.Text = text;
        _status.IsVisible = true;
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable(error ? "BrushDanger" : "BrushTextSoft"));
    }

    private static TextBlock Subtitle(string text)
    {
        var t = new ThemedText("NurFontBody") { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushText"));
        return t;
    }

    private static TextBlock Label(string text)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushText"));
        return t;
    }

    private static TextBlock Hint(string text)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
        return t;
    }
}
