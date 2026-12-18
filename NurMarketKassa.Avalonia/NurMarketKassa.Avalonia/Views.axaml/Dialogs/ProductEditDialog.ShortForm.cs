using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

// 2026-12-04 (1.18.2, задача 4 «короткая форма нового товара», образец — конкуренты: быстрый ввод товара на одном экране). Включается кнопкой в самой форме и запоминается
// (UserPreferences.ShortNewProductForm; по умолчанию выключено — форма как раньше). Остаются название, штрихкод, «без заводского штрихкода», единица / весовой / PLU / количество,
// цены (и НДС, серийники — где они есть); тип товара, опт и скидка, минимальный остаток, горячая клавиша и остальные вкладки — под «Дополнительно» (до закрытия окна).
// Только новый товар: правка существующего и быстрое добавление по скану не меняются. Поля не удаляются, а прячутся: введённое сохраняется.
public partial class ProductEditDialog
{
    private bool _shortExpanded;
    private bool _keyboardRoom; // поле тронули пальцем или нажали кнопку клавиатуры — под экранной клавиатурой нужен запас прокрутки

    private bool ShortFormOffered => _existing is null && !IsQuickAddMode && IsProductKind;

    public bool IsShortForm => ShortFormOffered && !_shortExpanded && UserPreferences.Instance.ShortNewProductForm == true;

    public bool ShowFullForm => !IsQuickAddMode && !IsShortForm;

    public bool ShowShortFormToggle => ShortFormOffered && !IsShortForm;

    /// <summary>В сфере «Автозапчасти» на этой вкладке блок «Автозапчасть» (состояние, ячейка, OEM) — основные поля сферы, в короткой форме она остаётся.
    /// 2026-12-17: то же в сфере «Аптека» (блок «Лекарство»: МНН, форма, дозировка, «по рецепту»).</summary>
    public bool ShowAltBarcodesTab => !IsQuickAddMode && (!IsShortForm || AutoPartsProfile.IsActive || PharmacyProfile.IsActive);

    private void InitShortForm()
    {
        ShortFormOnButton.Content = Tr.T("Короткая форма", "Кыска форма", "Short form", "Kısa form", "Qisqa forma");
        ToolTip.SetTip(ShortFormOnButton, Tr.T("Только основные поля у нового товара. Остальное — под «Дополнительно». Выбор запоминается.",
            "Жаңы товарда негизги талаалар гана. Калганы — «Кошумча» астында. Тандоо эсте калат.",
            "Only the main fields for a new product. The rest is under “More”. The choice is remembered.",
            "Yeni üründe yalnızca temel alanlar. Diğerleri «Ek alanlar» altında. Seçim hatırlanır.",
            "Yangi mahsulotda faqat asosiy maydonlar. Qolgani «Qo'shimcha» ostida. Tanlov eslab qolinadi."));
        ShortFormMoreButton.Content = Tr.T("Дополнительно ▾", "Кошумча ▾", "More ▾", "Ek alanlar ▾", "Qo'shimcha ▾");
        ShortFormOffButton.Content = Tr.T("Всегда полная форма", "Ар дайым толук форма", "Always full form", "Her zaman tam form", "Doim to'liq forma");
        MainTabStack.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<TextBox>(includeSelf: true) is not null
                && (e.Pointer.Type is PointerType.Touch or PointerType.Pen || ScreenProfile.TouchOverride == true))
                OpenKeyboardRoom();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        ApplyMainBottomRoom();
    }

    private void OpenKeyboardRoom()
    {
        _keyboardRoom = true;
        ApplyMainBottomRoom();
    }

    /// <summary>2026-12-04 (живая проверка): запас 240 точек под экранную клавиатуру в короткой форме давал пустую прокрутку, и верхние поля уезжали за край.
    /// В короткой форме запас появляется, только когда клавиатура действительно нужна; в полной — как раньше.</summary>
    private void ApplyMainBottomRoom() => MainTabStack.Margin = new Thickness(0, 0, 0, IsShortForm && !_keyboardRoom ? 0 : 240);

    private void ShortFormOn_Click(object? sender, RoutedEventArgs e)
    {
        _shortExpanded = false;
        UserPreferences.Instance.ShortNewProductForm = true;
        UserPreferences.Instance.SaveToDisk();
        RaiseShortForm();
    }

    private void ShortFormMore_Click(object? sender, RoutedEventArgs e)
    {
        _shortExpanded = true;
        RaiseShortForm();
    }

    private void ShortFormOff_Click(object? sender, RoutedEventArgs e)
    {
        UserPreferences.Instance.ShortNewProductForm = null;
        UserPreferences.Instance.SaveToDisk();
        RaiseShortForm();
    }

    /// <summary>Отступы между полями «Основного» по высоте окна. 2026-12-04 (живая проверка, 1920×1080): короткая форма не помещалась в карточку 820 —
    /// кнопки «Дополнительно» уходили под край; в короткой форме поля плотнее.</summary>
    private void ApplyMainSpacing(double height) => MainTabStack.Spacing = height < 700 ? 6 : height < 820 || IsShortForm ? 10 : 20;

    private void RaiseShortForm()
    {
        ApplyMainSpacing(Bounds.Height);
        ApplyMainBottomRoom();
        OnPropertyChanged(nameof(IsShortForm));
        OnPropertyChanged(nameof(ShowFullForm));
        OnPropertyChanged(nameof(ShowShortFormToggle));
        OnPropertyChanged(nameof(ShowAltBarcodesTab));
        OnPropertyChanged(nameof(ShowVariantsTab));
    }
}
