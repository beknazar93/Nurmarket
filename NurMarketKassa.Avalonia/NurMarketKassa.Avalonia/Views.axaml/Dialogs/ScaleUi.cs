using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-09-28: общее для окон «Поиск весов в сети», «Настройки весов Rongta» и
/// «Настройки весов TM-30F»: строительные блоки карточек (как в ShtrikhScaleSettingsWindow),
/// сверка примера штрих-кода с кассой, запись IP в настройки нужной марки и открытие окна
/// настроек по марке.</summary>
// 2026-09-28: partial — проверка адреса и связи по марке вынесена в ScaleUi.Connection.cs
// (редизайн Настройки → Весы и окна «Весы»: одна проверка на оба места).
internal static partial class ScaleUi
{
    public const string BrandShtrikh = "shtrikh";
    public const string BrandRongta = "rongta";
    public const string BrandAi = "ai";
    public const string BrandTm = "tm";
    /// <summary>2026-11-06: весы «Штрих РС-200С2» — обмен файлами через общую папку весов (не сеть по протоколу).</summary>
    public const string BrandShtrikhPc = "shtrikhpc";
    /// <summary>2026-11-13: весы CAS (CL5000J/CL3000 по сети, остальные CL — файл для CL-Works). Настройки — CasScaleSettings (локально).</summary>
    public const string BrandCas = "cas";
    /// <summary>2026-11-13: весы с печатью этикеток АО «Масса-К» (серии R и SL) — обмен по TCP 5001 (MassaKProtocol).</summary>
    public const string BrandMassaK = "massak";

    public static string L(string ru, string ky, string en, string tr, string uz) => OwnerPath(Tr.T(ru, ky, en, tr, uz));

    /// <summary>2026-11-11: подсказки «Настройки → Весы» в программе владельца заменялись на «Товары → Весы» (раздел меню ☰).
    /// 2026-11-20, владелец: «весы в настройки засунь» — «Весы» снова страница Настроек и у владельца, пункт меню убран, так что
    /// путь «Настройки → Весы» верен в обеих программах и текст не меняется. Метод оставлен: его зовут десятки подписей окон весов.</summary>
    public static string OwnerPath(string text) => text;

    // ------------------------------------------------------------------ блоки разметки

    public static Border Card(string title, string? hint, out StackPanel body)
    {
        body = new StackPanel { Spacing = 10 };
        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(new TextBlock { Text = title, Classes = { "cardTitle" } });
        if (!string.IsNullOrWhiteSpace(hint))
            root.Children.Add(new TextBlock { Text = hint, Classes = { "hint" } });
        root.Children.Add(body);
        return new Border { Classes = { "card" }, Child = root };
    }

    /// <summary>2026-10-22 (модалки, пакет 3): primary — жёлтая; в окне весов она одна (главное действие: «Сохранить» у Rongta/TM-30F),
    /// остальные — обводкой (btn-ok). Высота 44 — в стилях окон.</summary>
    public static Button MakeButton(string text, bool primary, EventHandler<RoutedEventArgs> onClick)
    {
        // 2026-11-13 (Д-7): общие кнопки программы — nur-primary / nur-secondary (PosDialogStyles); прежние имена оставлены рядом
        // для окон, где ещё есть местный стиль btn-ok («Поиск весов в сети»).
        var button = new Button { Content = text, Classes = { primary ? "nur-primary" : "nur-secondary", primary ? "btn-primary" : "btn-ok" } };
        button.Click += onClick;
        return button;
    }

    public static WrapPanel ButtonRow(params Control[] buttons)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(0, 0, 8, 6);
            row.Children.Add(b);
        }
        return row;
    }

    public static Grid Row(string label, Control editor, int labelWidth = 240)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{labelWidth},*") };
        grid.Children.Add(new TextBlock { Text = label, Classes = { "label" }, Margin = new Thickness(0, 0, 12, 0) });
        Grid.SetColumn(editor, 1);
        editor.HorizontalAlignment = editor is TextBox ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        grid.Children.Add(editor);
        return grid;
    }

    public static TextBlock Text(string text, string cssClass = "label") =>
        new() { Text = text, Classes = { cssClass }, TextWrapping = TextWrapping.Wrap };

    public static IBrush ThemeBrush(Control scope, string key, IBrush fallback) =>
        Application.Current?.TryFindResource(key, scope.ActualThemeVariant, out var value) == true && value is IBrush brush
            ? brush
            : fallback;

    /// <summary>2026-10-22 (модалки, пакет 3): цвет темы ПРИВЯЗКОЙ — меняется вместе с темой (<see cref="ThemeBrush"/> читает
    /// его один раз: после смены светлой/тёмной темы текст и рамки окон весов оставались прежнего цвета). Нет ключа в теме —
    /// запасной цвет. Повторный вызов для того же свойства заменяет прежнюю привязку (смена «ошибка / не ошибка»).</summary>
    public static T Themed<T>(Control scope, T target, AvaloniaProperty property, string key, IBrush fallback) where T : AvaloniaObject
    {
        target.Bind(property, scope.GetResourceObservable(key, v => v as IBrush ?? fallback));
        return target;
    }

    // ------------------------------------------------------------------ сверка штрих-кода с кассой

    /// <summary>Как касса сейчас разбирает весовые штрих-коды (настройка компании).</summary>
    public static string CompanyFormatText()
    {
        var isCode = string.Equals(WeightBarcodeParser.Layout, "code", StringComparison.OrdinalIgnoreCase);
        var mode = WeightBarcodeParser.Mode?.ToLowerInvariant() ?? "auto";
        var modeText = mode switch
        {
            "weight" => L("по весу", "салмак боюнча", "by weight", "ağırlığa göre", "vazn bo‘yicha"),
            "amount" => L("по сумме", "сумма боюнча", "by amount", "tutara göre", "summa bo‘yicha"),
            _ => L("авто (префикс 25 — сумма, остальные 20–29 — вес)", "авто (25 префикси — сумма, калган 20–29 — салмак)", "auto (prefix 25 = amount, other 20–29 = weight)", "otomatik (25 öneki = tutar, diğer 20–29 = ağırlık)", "avto (25 prefiksi — summa, qolgan 20–29 — vazn)"),
        };
        return L("Касса ждёт (сайт → Весы → Настройки): раскладка ", "Касса күтөт (сайт → Таразалар → Жөндөөлөр): ", "The till expects (website → Scales → Settings): layout ", "Kasa bekliyor (site → Tartılar → Ayarlar): düzen ", "Kassa kutadi (sayt → Tarozilar → Sozlamalar): tartib ")
               + (isCode
                   ? L("«по коду» — 2 цифры префикса + код 6 + значение 4 + контрольная", "«код боюнча» — 2 префикс + код 6 + маани 4 + текшерүү", "“by code” — 2-digit prefix + code 6 + value 4 + check", "“koda göre” — 2 önek + kod 6 + değer 4 + kontrol", "«kod bo‘yicha» — 2 prefiks + kod 6 + qiymat 4 + nazorat")
                   : L("«по PLU» — 2 цифры префикса + PLU 5 + значение 5 + контрольная", "«PLU боюнча» — 2 префикс + PLU 5 + маани 5 + текшерүү", "“by PLU” — 2-digit prefix + PLU 5 + value 5 + check", "“PLU’ya göre” — 2 önek + PLU 5 + değer 5 + kontrol", "«PLU bo‘yicha» — 2 prefiks + PLU 5 + qiymat 5 + nazorat"))
               + L(", режим ", ", режим ", ", mode ", ", mod ", ", rejim ") + modeText
               + L(". Префикс — 20…29.", ". Префикс — 20…29.", ". Prefix 20…29.", ". Önek 20…29.", ". Prefiks 20…29.");
        // 2026-11-21: единицу суммы сюда больше не добавляем — её фраза и так стоит под выбором «Цифры в тыйынах / в сомах» (AmountUnitPicker); раньше
        // текст (в том числе «Внимание: на сайте стоит…») выводился в окне дважды подряд.
    }

    /// <summary>2026-11-05: фраза о единице суммы в штрихкоде — «в тыйынах (7680 = 76,80 сом)» / «в сомах (768 = 768 сом)» — для текущей
    /// единицы кассы (локальная ?? с сайта).</summary>
    public static string AmountUnitSentence()
    {
        var prefs = UserPreferences.Instance;
        var unit = WeightBarcodeParser.AmountUnit;
        var local = prefs.ScaleBarcodeAmountUnitLocal is not null;
        var tiyin = !string.Equals(unit, WeightBarcodeParser.UnitSom, StringComparison.OrdinalIgnoreCase);
        var main = tiyin
            ? L("Сумма в штрихкоде — в тыйынах (7680 = 76,80 сом).", "Штрих-коддогу сумма — тыйын менен (7680 = 76,80 сом).", "The amount in the barcode is in tiyin (7680 = 76.80 som).", "Barkoddaki tutar tiyin cinsinden (7680 = 76,80 som).", "Shtrix-koddagi summa — tiyinda (7680 = 76,80 so‘m).")
            : L("Сумма в штрихкоде — в сомах (768 = 768 сом).", "Штрих-коддогу сумма — сом менен (768 = 768 сом).", "The amount in the barcode is in som (768 = 768 som).", "Barkoddaki tutar som cinsinden (768 = 768 som).", "Shtrix-koddagi summa — so‘mda (768 = 768 so‘m).");
        var src = local
            ? L(" Выбрано на этой кассе (важнее сайта).", " Ушул кассада тандалган (сайттан маанилүү).", " Chosen on this till (overrides the website).", " Bu kasada seçildi (siteden önemli).", " Shu kassada tanlangan (saytdan ustun).")
            // 2026-11-21: без технического имени настройки (scale_barcode_amount_unit) — владельцу оно ничего не говорит
            : L(" Взято с сайта.", " Сайттан алынды.", " Taken from the website.", " Siteden alındı.", " Saytdan olingan.");
        // 2026-11-06 (аудит №5, Л5-02 / А5-01): единица на кассе нужна ТОЛЬКО для чтения цифр этикетки. Суммы весовых строк в чеке сервер округляет по единице компании с сайта —
        // если они разные, кассир должен знать, что на деньги чека выбор кассы не влияет, а настройку сайта стоит поправить.
        var serverUnit = WeightBarcodeParser.ResolveAmountUnit(null, prefs.ScaleBarcodeAmountUnit);
        var differs = local && !string.Equals(serverUnit, unit, StringComparison.OrdinalIgnoreCase);
        // 2026-11-06: В4 Н-2 — в предупреждении было техническое слово «tiyin»/«som» с сайта; теперь — «в тыйынах» / «в сомах» на языке интерфейса.
        var serverWord = NurMarketKassa.AvaloniaHost.Services.ScaleBarcodeRules.UnitWord(serverUnit);
        var warn = differs
            // 2026-11-21: короче и один раз (были две фразы подряд и повтор в окне); смысл тот же — выбор здесь читает этикетку, суммы чека считает сервер по сайту
            ? L($" Внимание: на сайте «{serverWord}» — по ней сервер считает суммы чека. Здесь выбор только для чтения этикетки; поправьте единицу на сайте.",
                $" Көңүл буруңуз: сайтта «{serverWord}» — сервер чектин суммасын ушуга жараша эсептейт. Бул жерде тандоо этикетканы окуу үчүн гана; сайттагы бирдикти оңдоңуз.",
                $" Note: the website has “{serverWord}” — the server totals the receipt by it. The choice here only reads the label; fix the unit on the website.",
                $" Dikkat: sitede «{serverWord}» ayarlı — sunucu fiş tutarını buna göre hesaplar. Buradaki seçim yalnızca etiketi okur; birimi sitede düzeltin.",
                $" Diqqat: saytda «{serverWord}» — server chek summasini shunga ko‘ra hisoblaydi. Bu yerdagi tanlov faqat yorliqni o‘qish uchun; saytdagi birlikni tuzating.")
            : "";
        return main + src + warn;
    }

    /// <summary>2026-11-05: выбор единицы суммы в штрихкоде этикетки — «в тыйынах» / «в сомах» / «как на сайте». Работает для любой марки весов
    /// (TM-30F, Rongta, Штрих-М, AI): хотфикс — у клиента TM-30F на сайте стояло «som», а весы печатают сумму в тыйынах (76800 = 768,00 сом).
    /// Выбор хранится на этой кассе и важнее сайта; <paramref name="onChanged"/> — перерисовать примеры/сверку.</summary>
    public static Control AmountUnitPicker(Control scope, Action? onChanged, string buttonClass = "btn-ok")
    {
        var root = new StackPanel { Spacing = 6 };
        root.Children.Add(new TextBlock
        {
            Text = L("Единица суммы в штрихкоде этикетки (если весы печатают сумму):", "Этикетка штрих-кодундагы сумманын бирдиги (тараза сумманы басса):", "Amount unit in the label barcode (if the scale prints the amount):", "Etiket barkodundaki tutar birimi (tartı tutar basıyorsa):", "Yorliq shtrix-kodidagi summa birligi (tarozi summani chop etsa):"),
            Classes = { "label" },
            TextWrapping = TextWrapping.Wrap,
        });
        var status = new TextBlock { Classes = { "hint" }, TextWrapping = TextWrapping.Wrap };
        root.Children.Add(status);
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        root.Children.Add(row);

        void Rebuild()
        {
            status.Text = AmountUnitSentence();
            row.Children.Clear();
            var current = WeightBarcodeParser.AmountUnit;
            Button Add(string text, Action act)
            {
                var b = new Button { Content = text, Classes = { buttonClass }, Margin = new Thickness(0, 0, 8, 6) };
                b.Click += (_, _) => { act(); Rebuild(); onChanged?.Invoke(); };
                row.Children.Add(b);
                return b;
            }
            var tiyinOn = !string.Equals(current, WeightBarcodeParser.UnitSom, StringComparison.OrdinalIgnoreCase);
            Add((tiyinOn ? "✓ " : "") + L("Цифры в тыйынах (7680 = 76,80 сом)", "Сандар тыйын менен (7680 = 76,80 сом)", "Digits in tiyin (7680 = 76.80 som)", "Haneler tiyin (7680 = 76,80 som)", "Raqamlar tiyinda (7680 = 76,80 so‘m)"),
                () => NurMarketKassa.AvaloniaHost.Services.ScaleBarcodeRules.SetLocalUnit(WeightBarcodeParser.UnitTiyin));
            Add((!tiyinOn ? "✓ " : "") + L("Цифры в сомах (768 = 768 сом)", "Сандар сом менен (768 = 768 сом)", "Digits in som (768 = 768 som)", "Haneler som (768 = 768 som)", "Raqamlar so‘mda (768 = 768 so‘m)"),
                () => NurMarketKassa.AvaloniaHost.Services.ScaleBarcodeRules.SetLocalUnit(WeightBarcodeParser.UnitSom));
            if (UserPreferences.Instance.ScaleBarcodeAmountUnitLocal is not null)
                Add(L("Как на сайте", "Сайттагыдай", "Same as the website", "Site ile aynı", "Saytdagidek"), () => UserPreferences.Instance.SetLocalScaleAmountUnit(null));
        }
        Rebuild();

        // 2026-11-06: В4 Н-1 — ряд кнопок не перерисовывался после смены языка и когда единицу меняли в другом месте (кнопка «Цифры в тыйынах» под
        // предупреждением о нереальной сумме). Теперь: смена языка — сразу; смену единицы извне подхватывает проверка раз в 400 мс, пока ряд на экране.
        string State() => (UserPreferences.Instance.ScaleBarcodeAmountUnitLocal ?? "") + "|" + WeightBarcodeParser.AmountUnit;
        var shown = State();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            var now = State();
            if (now == shown)
                return;
            shown = now;
            Rebuild();
        };
        void OnLanguage() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { shown = State(); Rebuild(); });
        root.AttachedToVisualTree += (_, _) =>
        {
            Tr.LanguageChanged -= OnLanguage;
            Tr.LanguageChanged += OnLanguage;
            shown = State();
            timer.Start();
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            Tr.LanguageChanged -= OnLanguage;
            timer.Stop();
        };
        return root;
    }

    /// <summary>Разбирает пример тем же WeightBarcodeParser, что и скан этикетки, и сверяет, что
    /// касса получит ИМЕННО тот код и то значение, которые весы хотели напечатать.</summary>
    public static (bool Ok, string Message) VerifyWithKassa(string? sample, long code, bool isWeight, int grams, decimal amountSom)
    {
        if (string.IsNullOrEmpty(sample) || sample.Length != 13 || !sample.All(char.IsDigit))
        {
            return (false, L("это не EAN-13 из 13 цифр — касса такой штрих-код как весовой не разбирает",
                "бул 13 сандан турган EAN-13 эмес — касса аны салмактуу катары окубайт",
                "this is not a 13-digit EAN-13 — the till does not parse it as a weight barcode",
                "bu 13 haneli EAN-13 değil — kasa bunu tartı barkodu olarak çözmez",
                "bu 13 raqamli EAN-13 emas — kassa uni vaznli shtrix-kod sifatida o‘qimaydi"));
        }
        if (sample[0] != '2')
        {
            return (false, L($"штрих-код начинается с «{sample[..2]}», а касса ждёт префикс 20–29",
                $"штрих-код «{sample[..2]}» менен башталат, касса 20–29 префиксин күтөт",
                $"the barcode starts with “{sample[..2]}”, the till expects prefix 20–29",
                $"barkod “{sample[..2]}” ile başlıyor, kasa 20–29 öneki bekler",
                $"shtrix-kod «{sample[..2]}» bilan boshlanadi, kassa 20–29 prefiksini kutadi"));
        }
        if (!WeightBarcodeParser.TryParse(sample, out var parsed))
        {
            return (false, L("касса не смогла разобрать этот штрих-код (значение 0 или ошибка контрольной цифры)",
                "касса бул штрих-кодду окуй алган жок (маани 0 же текшерүү цифрасы туура эмес)",
                "the till could not parse this barcode (zero value or bad check digit)",
                "kasa bu barkodu çözemedi (değer 0 veya kontrol hanesi hatalı)",
                "kassa bu shtrix-kodni o‘qiy olmadi (qiymat 0 yoki nazorat raqami xato)"));
        }

        var problems = new List<string>();
        var width = parsed.ProductCode.Length;
        var expectedCode = width >= 18 ? code : code % (long)Math.Pow(10, width);
        if (!long.TryParse(parsed.ProductCode, NumberStyles.Integer, CultureInfo.InvariantCulture, out var gotCode) || gotCode != expectedCode)
        {
            problems.Add(L($"касса прочтёт код товара {parsed.ProductCode} вместо {code} — длина кода на весах не совпадает с раскладкой компании",
                $"касса товар кодун {code} ордуна {parsed.ProductCode} деп окуйт — таразадагы коддун узундугу компаниянын раскладкасына дал келбейт",
                $"the till reads item code {parsed.ProductCode} instead of {code} — the code length on the scale does not match the company layout",
                $"kasa ürün kodunu {code} yerine {parsed.ProductCode} okur — tartıdaki kod uzunluğu şirket düzeniyle uyuşmuyor",
                $"kassa tovar kodini {code} o‘rniga {parsed.ProductCode} deb o‘qiydi — tarozidagi kod uzunligi kompaniya tartibiga mos emas"));
        }

        var gotWeight = parsed.Kind == NurMarketKassa.Core.Domain.WeightBarcodeValueKind.Weight;
        if (gotWeight != isWeight)
        {
            problems.Add(isWeight
                ? L("весы печатают ВЕС, а касса примет число как СУММУ (режим компании/префикс 25)",
                    "тараза САЛМАКТЫ басат, касса санды СУММА катары кабыл алат (компаниянын режими/25 префикси)",
                    "the scale prints WEIGHT but the till takes the number as AMOUNT (company mode / prefix 25)",
                    "tartı AĞIRLIK basar, kasa sayıyı TUTAR sayar (şirket modu / 25 öneki)",
                    "tarozi VAZNNI chop etadi, kassa sonni SUMMA deb qabul qiladi (kompaniya rejimi / 25 prefiks)")
                : L("весы печатают СУММУ, а касса примет число как ВЕС (режим компании/префикс не 25)",
                    "тараза СУММАНЫ басат, касса санды САЛМАК катары кабыл алат (компаниянын режими/префикс 25 эмес)",
                    "the scale prints AMOUNT but the till takes the number as WEIGHT (company mode / prefix not 25)",
                    "tartı TUTAR basar, kasa sayıyı AĞIRLIK sayar (şirket modu / önek 25 değil)",
                    "tarozi SUMMANI chop etadi, kassa sonni VAZN deb qabul qiladi (kompaniya rejimi / prefiks 25 emas)"));
        }
        else if (isWeight && Math.Abs(parsed.Value - grams / 1000.0) > 0.0005)
        {
            problems.Add(L($"касса прочтёт {MoneyText.Weight(parsed.Value, "0.000")} кг вместо {MoneyText.Weight(grams / 1000.0, "0.000")} кг — единица веса на весах другая",
                $"касса {MoneyText.Weight(grams / 1000.0, "0.000")} кг ордуна {MoneyText.Weight(parsed.Value, "0.000")} кг окуйт — таразадагы салмак бирдиги башка",
                $"the till reads {MoneyText.Weight(parsed.Value, "0.000")} kg instead of {MoneyText.Weight(grams / 1000.0, "0.000")} kg — the scale uses another weight unit",
                $"kasa {MoneyText.Weight(grams / 1000.0, "0.000")} kg yerine {MoneyText.Weight(parsed.Value, "0.000")} kg okur — tartının ağırlık birimi farklı",
                $"kassa {MoneyText.Weight(grams / 1000.0, "0.000")} kg o‘rniga {MoneyText.Weight(parsed.Value, "0.000")} kg o‘qiydi — tarozidagi vazn birligi boshqa"));
        }
        else if (!isWeight && Math.Abs(parsed.Value - (double)amountSom) > 0.005)
        {
            problems.Add(L($"касса прочтёт {MoneyText.Amount(parsed.Value)} сом вместо {MoneyText.Amount(amountSom)} — единица суммы (тыйын/сом) или длина поля не совпадает",
                $"касса {MoneyText.Amount(amountSom)} ордуна {MoneyText.Amount(parsed.Value)} сом окуйт — сумманын бирдиги (тыйын/сом) же талаанын узундугу дал келбейт",
                $"the till reads {MoneyText.Amount(parsed.Value)} som instead of {MoneyText.Amount(amountSom)} — amount unit (tiyin/som) or field length differs",
                $"kasa {MoneyText.Amount(amountSom)} yerine {MoneyText.Amount(parsed.Value)} som okur — tutar birimi (tiyin/som) veya alan uzunluğu farklı",
                $"kassa {MoneyText.Amount(amountSom)} o‘rniga {MoneyText.Amount(parsed.Value)} so‘m o‘qiydi — summa birligi (tiyin/so‘m) yoki maydon uzunligi mos emas"));
        }

        if (problems.Count > 0)
            return (false, string.Join("; ", problems));

        var product = LocalCartService.FindByEmbeddedCode(parsed.ProductCode);
        var what = product?.Title ?? L("товар с кодом ", "коду бар товар ", "item with code ", "kodlu ürün ", "kodli tovar ") + parsed.ProductCode.TrimStart('0');
        var value = gotWeight
            // 2026-11-13 (Д-5/Д-7, решение координатора): вес и сумма в окнах весов — общим форматтером MoneyText (запятая, «1 265,00»), а не культурой потока (выходила точка).
            ? MoneyText.Weight(parsed.Value, "0.000") + L(" кг", " кг", " kg", " kg", " kg")
            : MoneyText.Amount(parsed.Value) + L(" сом", " сом", " som", " som", " so‘m");
        return (true, L("Касса прочитает: ", "Касса окуйт: ", "The till reads: ", "Kasa okur: ", "Kassa o‘qiydi: ") + what + " · " + value
                      + (product is null ? L(" (товара с таким кодом в каталоге кассы нет — это только пример)", " (мындай коддуу товар кассанын каталогунда жок — бул мисал гана)", " (no item with this code in the till catalog — just an example)", " (kasa kataloğunda bu kodla ürün yok — yalnızca örnek)", " (kassa katalogida bunday kodli tovar yo‘q — faqat namuna)") : ""));
    }

    // ------------------------------------------------------------------ IP в настройки марки

    public static string BrandTitle(string brand) => brand switch
    {
        BrandRongta => "Rongta",
        BrandTm => "TM-30F (Dahua)", // 2026-09-28: это весы Dahua (TM-A/TM-F), не JHScale
        BrandAi => L("AI весы", "AI тараза", "AI scales", "AI tartı", "AI tarozi"),
        BrandShtrikhPc => L("Штрих РС-200", "Штрих РС-200", "Shtrih RS-200", "Shtrih RS-200", "Shtrix RS-200"),
        BrandMassaK => L("Масса-К", "Масса-К", "Massa-K", "Massa-K", "Massa-K"), // 2026-11-13
        BrandCas => "CAS", // 2026-11-13
        _ => L("Штрих-М", "Штрих-М", "Shtrih-M", "Shtrih-M", "Shtrix-M"),
    };

    /// <summary>Записывает найденный адрес в настройки выбранной марки и сохраняет файл.</summary>
    public static void ApplyIpToBrand(string brand, string ip)
    {
        var prefs = UserPreferences.Instance;
        switch (brand)
        {
            case BrandRongta:
                prefs.RongtaScaleIp = ip;
                break;
            case BrandTm:
                prefs.TmScaleIp = ip;
                break;
            case BrandMassaK:
                prefs.MassaKScaleIp = ip; // 2026-11-13
                break;
            case BrandCas:
                // 2026-11-13: CAS — IP в CasScaleSettings (локально, не в общих настройках)
                var cas = NurMarketKassa.Services.Hardware.CasScaleSettings.Current;
                cas.Ip = ip;
                NurMarketKassa.Services.Hardware.CasScaleSettings.Save(cas);
                break;
            case BrandShtrikhPc:
                break; // 2026-11-06: у РС-200 нет IP — только папка обмена (ShtrikhPcSettings.Folder)
            default:
                // Штрих-М: тот же адрес, что в Настройки → Весы → «Сетевые весы» и ScaleConnectionDialog.
                prefs.ScaleNetworkIp = ip;
                break;
        }
        prefs.SaveToDisk();
    }

    /// <summary>IP весов марки из настроек. Для Rongta при пустом поле — общий ScaleNetworkIp,
    /// если марка выбрана Rongta (раньше адрес Rongta хранился там).</summary>
    public static string IpOf(string brand)
    {
        var prefs = UserPreferences.Instance;
        return brand switch
        {
            BrandRongta => !string.IsNullOrWhiteSpace(prefs.RongtaScaleIp) ? prefs.RongtaScaleIp!
                : prefs.ScaleBrand == BrandRongta ? prefs.ScaleNetworkIp ?? "" : "",
            BrandTm => prefs.TmScaleIp ?? "",
            BrandMassaK => prefs.MassaKScaleIp ?? "", // 2026-11-13
            BrandCas => NurMarketKassa.Services.Hardware.CasScaleSettings.Current.Ip, // 2026-11-13
            // 2026-11-06: у весов РС-200 вместо IP — папка обмена (она же показывается в строке адреса и сверяется при «Проверить связь»)
            BrandShtrikhPc => NurMarketKassa.Services.Hardware.ShtrikhPcSettings.Current.Folder,
            _ => prefs.ScaleNetworkIp ?? "",
        };
    }

    // ------------------------------------------------------------------ открыть окна

    /// <summary>2026-11-07 (живая проверка 1.17.81, Б-F1): какое окно «Настройки весов» открывает марка — чистая функция (для проверки в тестах). У AI-весов окна нет (null).
    /// Единая точка входа: Настройки → Весы → «Настройки весов…», окно «Весы» и «Формат штрих-кода на самих весах…» берут окно отсюда.</summary>
    public static Type? SettingsWindowTypeFor(string brand) => brand switch
    {
        BrandRongta => typeof(RongtaScaleSettingsWindow),
        BrandTm => typeof(TmScaleSettingsWindow),
        BrandMassaK => typeof(MassaKScaleSettingsWindow), // 2026-11-13
        BrandCas => typeof(CasScaleSettingsWindow), // 2026-11-13: окно собрано в коде (CasScaleSettingsWindow.cs)
        BrandAi => null,
        // 2026-11-06: РС-200 — полное окно параметров конфигурации (Config.txt); пошаговая инструкция подключения открывается кнопкой на вкладке «Подключение»
        BrandShtrikhPc => typeof(ShtrikhPcSettingsWindow),
        _ => typeof(ShtrikhScaleSettingsWindow),
    };

    /// <summary>Окно настроек весов выбранной марки. Для AI-весов отдельного окна нет.</summary>
    public static async Task OpenBrandSettingsAsync(Window owner, string brand, bool masterTab = false)
    {
        var window = SettingsWindowTypeFor(brand) is { } windowType ? (Window)Activator.CreateInstance(windowType)! : null;
        if (window is null)
        {
            await PosAlertDialog.ShowAsync(owner, BrandTitle(brand), L(
                "У AI-весов нет общего протокола: настройки делаются в их собственной программе. Касса готовит для неё файл в окне «Весы».",
                "AI таразаларда жалпы протокол жок: жөндөөлөр алардын өз программасында жасалат. Касса ал үчүн «Таразалар» терезесинде файл даярдайт.",
                "AI scales have no common protocol: they are configured in their own software. The till prepares a file for it in the “Scales” window.",
                "AI tartıların ortak protokolü yok: ayarlar kendi programlarında yapılır. Kasa onun için «Tartı» penceresinde dosya hazırlar.",
                "AI tarozilarning umumiy protokoli yo‘q: sozlamalar ularning o‘z dasturida qilinadi. Kassa u uchun «Tarozi» oynasida fayl tayyorlaydi.")).ConfigureAwait(true);
            return;
        }
        if (masterTab)
        {
            // 2026-11-19 (п. 4 владельца): открыть окно марки на вкладке «Для мастера» (если она есть у этой марки)
            window.Opened += (_, _) =>
            {
                var tabs = window.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
                var master = tabs?.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == MasterTabTitle);
                if (tabs is not null && master is not null)
                    tabs.SelectedItem = master;
            };
        }
        await window.ShowDialog(owner).ConfigureAwait(true);
    }

    /// <summary>Открывает «Поиск весов в сети». Возвращает true, если какой-то адрес записали.</summary>
    public static async Task<bool> OpenScanAsync(Window owner, string? preferredBrand = null)
    {
        var window = new ScaleNetworkScanWindow(preferredBrand);
        await window.ShowDialog(owner).ConfigureAwait(true);
        return window.AnyAddressApplied;
    }

    /// <summary>2026-11-30 (задача I): окно «Весы» из списка весов / панели настройки — с той же проверкой входа, что у <see cref="OpenScalesWindow"/>. false — не открыто (дополнение не подключено).</summary>
    public static bool ShowScalesWindow(Window? owner)
    {
        if (NurMarketKassa.AvaloniaHost.Services.ScalesGate.Check(owner) != NurMarketKassa.AvaloniaHost.Services.ScalesGateResult.Open)
            return false;
        var window = App.GetRequiredService<ScalesPluWindow>();
        if (owner is not null)
            window.Show(owner);
        else
            window.Show();
        return true;
    }

    /// <summary>Открывает окно «Весы» (выгрузка товаров) с нужной маркой. Если окно настроек
    /// само открыто из «Весов» — просто переключает там марку и закрывается.</summary>
    public static void OpenScalesWindow(Window current, string brand)
    {
        // 2026-11-29 (решение владельца: «из кассы убери настройки и отправки на весы»): из кассы окно «Весы» (отправка цен/PLU) не открывается.
        // 2026-12-04 (этап 4): кроме «Старта», «Мини» и «Своё», где весы куплены или идёт льгота. 2026-12-04: в кассе — только владельцу и администратору.
        if (!TariffGate.ScalesSetupHere)
            return;
        // 2026-11-30 (задача I): «Весы» — отдельное дополнение на «Старте», «Мини» и «Своё»: одна проверка входа (окно «Весы — отдельное дополнение…»). «Подключить» — окна настроек закрываем,
        // чтобы Маркетплейс был виден; «Закрыть» / не подключено — ничего не меняем (марка не переписывается).
        var gate = NurMarketKassa.AvaloniaHost.Services.ScalesGate.Check(current);
        if (gate != NurMarketKassa.AvaloniaHost.Services.ScalesGateResult.Open)
        {
            if (gate == NurMarketKassa.AvaloniaHost.Services.ScalesGateResult.Connect)
                current.Close();
            return;
        }
        var prefs = UserPreferences.Instance;
        prefs.ScaleBrand = brand;
        prefs.SaveToDisk();

        if (current.Owner is ScalesPluWindow scales)
        {
            scales.ReloadBrandFromPreferences();
            current.Close();
            return;
        }

        var owner = current.Owner as Window;
        var window = App.GetRequiredService<ScalesPluWindow>();
        current.Close();
        if (owner is not null)
            window.Show(owner);
        else
            window.Show();
    }
}
