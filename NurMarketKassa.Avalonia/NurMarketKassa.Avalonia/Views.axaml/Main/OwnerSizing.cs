using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, волна 2, п. 4: «разнобой размеров»): высота кнопок и полей окон владельца — по токену темы NurHeightControl (44, в сенсорной
/// теме — как задаёт тема), а не числами 34–42 в каждом окне. Кнопки одной строки получают одну высоту; тема поменяет токен — поменяются все сразу.</summary>
internal static class OwnerSizing
{
    /// <param name="exact">true — и Height по токену (кнопка в строке рядом с другими: одна высота); false — только MinHeight (поле может вырасти).</param>
    public static T ControlHeight<T>(T control, bool exact = false) where T : Control
    {
        control.Bind(Layoutable.MinHeightProperty, control.GetResourceObservable("NurHeightControl"));
        if (exact)
            control.Bind(Layoutable.HeightProperty, control.GetResourceObservable("NurHeightControl"));
        return control;
    }

    /// <summary>Плотная кнопка в строке таблицы — токен NurHeightCompact (36).</summary>
    public static T CompactHeight<T>(T control) where T : Control
    {
        control.Bind(Layoutable.MinHeightProperty, control.GetResourceObservable("NurHeightCompact"));
        control.Bind(Layoutable.HeightProperty, control.GetResourceObservable("NurHeightCompact"));
        return control;
    }
}
