using System;
using Avalonia;
using Avalonia.Automation;
using NurMarketKassa.AvaloniaHost.Services;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-11-21: режимы единой вкладки «Ценники и штрихкоды»: «Печать» (прежняя печать), «Редактор» (<see cref="LabelDesignerView"/>), «Шаблоны»
/// (<see cref="LabelTemplatesView"/>). Редактор — платная функция «Редактор этикетки» (входит в тариф «Стандарт», 2026-11-28; иначе вместо него подсказка с вводом кода),
/// остальное — как раньше (право «Печать штрих-кодов», покупка массовой печати — внутри «Печать»).</summary>
public sealed partial class LabelsHubView
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly Border _body = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly ToggleButton[] _modeButtons = new ToggleButton[4];
    private QuickLabelsView? _quick;
    private LabelDesignerView? _designer;
    private LabelTemplatesView? _templates;
    private Border? _editorGate;
    private bool _printNeedsReload;
    // 2026-11-22: было 520 — на окне 1024×600 область под полосой режимов ≈ 412 px, а тело раздувалось до 520: список карточек и нижняя строка страниц уходили за нижний
    // край окна (тест BarcodesPerfLayout 1024×600: низ списка 632 при окне 600). 400: печать на 1024×600 заполняет область (список ≈ 176 px) без прокрутки,
    // прокрутка тела включается только на ещё более низком окне (минимум «Склада» — 550).
    private const double MinBodyHeight = 400;

    /// <summary>Редактор (создаётся при первом показе) — для проверок.</summary>
    public LabelDesignerView? Designer => _designer;

    /// <summary>«Быстрая печать» (создаётся при первом обращении).</summary>
    public QuickLabelsView Quick => _quick ??= new QuickLabelsView { OpenEditorRequested = () => ShowMode(LabelsHubMode.Editor), EditTemplateRequested = EditTemplate };

    /// <summary>Режим «Шаблоны» (создаётся при первом показе).</summary>
    public LabelTemplatesView? TemplatesView => _templates;

    /// <summary>Подпись кнопок режимов — для проверок.</summary>
    public static string ModeText(LabelsHubMode mode) => mode switch
    {
        // 2026-12-03 (задача владельца: объединить «Быструю» и «Подробную» печать): один вход «Печать»; прежняя «Подробная» — переключатель «Все настройки печати» в той же строке.
        LabelsHubMode.Quick => T("Печать", "Басуу", "Print", "Yazdır", "Chop etish"),
        LabelsHubMode.Print => T("Все настройки печати", "Басуунун бардык жөндөөлөрү", "All print settings", "Tüm yazdırma ayarları", "Barcha chop etish sozlamalari"),
        LabelsHubMode.Editor => T("Редактор", "Редактор", "Editor", "Düzenleyici", "Muharrir"),
        _ => T("Шаблоны", "Шаблондор", "Templates", "Şablonlar", "Shablonlar"),
    };

    private const double MinBodyHeightTwoRowBar = 446;

    /// <summary>Подпись переключателя, когда открыты все настройки печати.</summary>
    public static string BackToSimpleText => "← " + T("Простая печать", "Жөнөкөй басуу", "Simple print", "Basit yazdırma", "Oddiy chop etish");

    private Button _shelfButton = null!;

    /// <summary>Кнопка «Ценники на полки» — для проверок.</summary>
    public Button ShelfTagsButton => _shelfButton;

    partial void InitModes()
    {
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
        foreach (var mode in new[] { LabelsHubMode.Quick, LabelsHubMode.Editor, LabelsHubMode.Templates, LabelsHubMode.Print })
        {
            var m = mode;
            var b = new ToggleButton
            {
                Content = ModeText(m), MinHeight = 40, Padding = new Thickness(18, 0), CornerRadius = new CornerRadius(20), FontSize = 14, Focusable = false,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            b.Classes.Add("sec-outline");
            AutomationProperties.SetName(b, ModeText(m));
            b.Margin = new Thickness(m == LabelsHubMode.Print ? 14 : 0, 0, 6, 6);
            b.Click += (_, _) => ShowMode(m == LabelsHubMode.Print && Mode == LabelsHubMode.Print ? LabelsHubMode.Quick : m);
            _modeButtons[(int)m] = b;
            bar.Children.Add(b);
        }
        // 2026-12-03 (задача владельца): отдельное окно «Ценники на полки» — отбор товаров, размер, предпросмотр, печать.
        _shelfButton = new Button
        {
            Name = "ShelfTagsButton", Content = ShelfTagsWindow.WindowTitle + "…", MinHeight = 40, Padding = new Thickness(18, 0), CornerRadius = new CornerRadius(20), FontSize = 14, Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6),
        };
        _shelfButton.Classes.Add("sec-primary");
        _shelfButton.Click += async (_, _) => await OpenShelfTagsAsync().ConfigureAwait(true);
        bar.Children.Add(_shelfButton);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        root.Children.Add(bar);
        // 2026-11-21: на низком окне (800×600: область 344 px под полосой режимов) нижняя строка «Печати» (страницы, «Назад»/«Вперёд») уходила за край и не прокручивалась.
        // Режимы лежат в прокручиваемой области: высота тела — не меньше MinBodyHeight (хватает на панели, карточки и подвал), выше — равна высоте области, прокрутки нет.
        var bodyScroll = new ScrollViewer
        {
            Content = _body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        // 2026-12-03: кнопки режимов с «Ценниками на полки» на узкой области (800×600) встают в два ряда — «Печати» нужна та же высота, что была,
        // иначе «Назад» / «Вперёд» и «Массовая печать» оказывались ниже области без прокрутки.
        bodyScroll.SizeChanged += (_, e) => _body.Height = Math.Max(e.NewSize.Height, bar.DesiredSize.Height > 60 ? MinBodyHeightTwoRowBar : MinBodyHeight);
        Grid.SetRow(bodyScroll, 1);
        root.Children.Add(bodyScroll);
        Content = root;
        _printHost.OpenEditorRequested = () => ShowMode(LabelsHubMode.Editor);
        _printHost.OpenTemplatesRequested = () => ShowMode(LabelsHubMode.Templates); // 2026-12-07: «Шаблоны ценников…» вместо «Массовой печати ценников…»
        ApplyMode();
    }

    partial void ApplyMode()
    {
        if (_body is null)
            return;
        for (var i = 0; i < _modeButtons.Length; i++)
            if (_modeButtons[i] != null)
                _modeButtons[i].IsChecked = i == (int)Mode || i == (int)LabelsHubMode.Quick && Mode == LabelsHubMode.Print;
        if (_modeButtons[(int)LabelsHubMode.Print] is { } all)
        {
            all.Content = Mode == LabelsHubMode.Print ? BackToSimpleText : ModeText(LabelsHubMode.Print);
            AutomationProperties.SetName(all, (string)all.Content!);
        }
        switch (Mode)
        {
            case LabelsHubMode.Quick:
                // 2026-11-27: печать не куплена или нет права — подсказка «Ввести серийный номер» (та же проверка, что у «Подробной печати»), иначе «Быстрая печать».
                if (BarcodePrintTabHost.CanPrint)
                    _body.Child = Quick;
                else
                {
                    _printHost.Refresh();
                    _body.Child = _printHost;
                }
                break;
            case LabelsHubMode.Print:
                if (_printNeedsReload)
                {
                    _printNeedsReload = false;
                    _printHost.View?.ReloadTemplate();
                }
                _body.Child = _printHost;
                break;
            case LabelsHubMode.Editor:
                _body.Child = EditorOrGate();
                _designer?.Reload();
                break;
            default:
                _templates ??= new LabelTemplatesView(EditTemplate, UseTemplateForPrint);
                _body.Child = _templates;
                _templates.Refresh();
                break;
        }
    }

    /// <summary>2026-12-07: шаблон — в редактор на правку (из «Шаблонов» — «Править», из «Печати» — «Расширенный редактор» при выбранном готовом/своём шаблоне).</summary>
    private void EditTemplate(LabelTemplate template, string name)
    {
        ShowMode(LabelsHubMode.Editor);
        _designer?.LoadTemplate(template, T($"Шаблон «{name}» открыт для правки. «Сохранить» сделает его рабочим.", $"«{name}» шаблону оңдоо үчүн ачылды. «Сактоо» аны иштөөчү кылат.",
            $"Template “{name}” is open for editing. “Save” makes it the working one.", $"«{name}» şablonu düzenleme için açıldı. «Kaydet» onu çalışan şablon yapar.", $"«{name}» shabloni tahrirlash uchun ochildi. «Saqlash» uni ishchi qiladi."),
            name); // 2026-11-28: название — в поле «Шаблон» редактора (раньше там оставалось пустое «Шаблон…»)
    }

    /// <summary>2026-12-07 (владелец: «где единый редактор? где шаблоны!»): «Печатать этим» — шаблон становится рабочим, «Печать» переключается на рабочий шаблон и открывается
    /// (раньше открывалась «Все настройки печати», а кнопка «Печать» печатала своей раскладкой по галочкам).</summary>
    private void UseTemplateForPrint(LabelTemplate template)
    {
        template.Item = null;
        LabelTemplateStore.Save(template);
        _printNeedsReload = true;
        _designer?.Reload();
        UseWorkTemplateInQuick();
        ShowMode(LabelsHubMode.Quick);
    }

    private void UseWorkTemplateInQuick()
    {
        _quick?.Flush();
        var settings = QuickLabelSettingsStore.Load();
        settings.TemplateId = QuickLabelSettings.TemplateWork;
        QuickLabelSettingsStore.Save(settings);
        _quick?.Refresh();
    }

    private async System.Threading.Tasks.Task OpenShelfTagsAsync()
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null || !_printHost.Unlock(owner)) // те же право «Печать штрих-кодов» и покупка, что у печати
            return;
        _quick?.Flush();
        _printHost.View?.SaveState();
        await new ShelfTagsWindow().ShowDialog(owner).ConfigureAwait(true);
        _quick?.Refresh();
    }

    private Control EditorOrGate()
    {
        if (PaidFeatureGate.IsUnlocked(PaidFeature.LabelEditor))
        {
            if (_designer is null)
            {
                _designer = new LabelDesignerView();
                // 2026-12-07: «Шаблон сохранён: режим «Печать» печатает по нему» — «Печать» переключается на рабочий шаблон (раньше печатала своей раскладкой по галочкам).
                _designer.TemplateSaved += () =>
                {
                    _printNeedsReload = true;
                    UseWorkTemplateInQuick();
                };
                _designer.PrintRequested += () => ShowMode(LabelsHubMode.Quick); // 2026-12-07: «Печать товаров…» — в «Печать» с этим шаблоном
            }
            return _designer;
        }
        if (_editorGate is not null)
            return _editorGate;
        var title = new TextBlock { Text = T("Редактор ценников и этикеток", "Баа белгилери жана этикеткалар редактору", "Price tag and label editor", "Fiyat etiketi ve etiket düzenleyici", "Narx yorliqlari va etiketka muharriri"), FontSize = 18, FontWeight = FontWeight.Bold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock
        {
            FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            // 2026-11-28: на «Старте» редактор платный, на «Стандарте» входит в тариф (раньше в тексте было «входит в тариф «Старт»»).
            Text = T("Холст в масштабе, перетаскивание элементов, свои надписи, старая цена, скидка, бренд, дата, логотип, шаблоны на все компьютеры магазина. Платная функция «Редактор этикетки» (входит в тариф «Стандарт»): введите серийный номер или подключите её в Маркетплейс.",
                "Масштабдуу холст, элементтерди сүйрөө, өз жазуулар, эски баа, арзандатуу, бренд, дата, логотип, дүкөндүн бардык компьютерлери үчүн шаблондор. Акы төлөнүүчү «Этикетка редактору» функциясы («Стандарт» тарифине кирет): сериялык номерди киргизиңиз же Маркетплейстен туташтырыңыз.",
                "A scaled canvas, dragging elements, your own captions, old price, discount, brand, date, logo, templates for all computers of the store. Paid feature “Label editor” (included in the “Standard” plan): enter the serial number or connect it in Marketplace.",
                "Ölçekli tuval, öğeleri sürükleme, kendi yazılarınız, eski fiyat, indirim, marka, tarih, logo, mağazanın tüm bilgisayarları için şablonlar. Ücretli «Etiket düzenleyici» özelliği («Standart» tarifesine dahil): seri numarasını girin veya Marketplace'ten bağlayın.",
                "Masshtabli tuval, elementlarni sudrash, o'z yozuvlaringiz, eski narx, chegirma, brend, sana, logotip, do'konning barcha kompyuterlari uchun shablonlar. Pullik «Yorliq muharriri» funksiyasi («Standart» tarifiga kiradi): seriya raqamini kiriting yoki Marketpleysda ulang."),
        };
        var button = new Button
        {
            Content = T("Ввести серийный номер", "Сериялык номерди киргизүү", "Enter serial number", "Seri numarası gir", "Seriya raqamini kiritish"),
            HorizontalAlignment = HorizontalAlignment.Center, MinHeight = 44, Padding = new Thickness(18, 0), CornerRadius = new CornerRadius(10), Focusable = false,
        };
        button.Classes.Add("sec-primary");
        button.Click += (_, _) =>
        {
            if (PaidFeatureGate.EnsureUnlocked(PaidFeature.LabelEditor, TopLevel.GetTopLevel(this) as Window))
            {
                _editorGate = null;
                Unlocked?.Invoke();
                ApplyMode();
            }
        };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("BrushText"));
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("BrushTextSoft"));
        _editorGate = new Border
        {
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 14, MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { title, text, button } },
        };
        return _editorGate;
    }
}
