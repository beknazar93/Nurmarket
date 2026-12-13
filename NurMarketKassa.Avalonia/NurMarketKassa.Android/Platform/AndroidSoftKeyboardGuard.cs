using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace NurMarketKassa.Droid;

/// <summary>2026-12-13 (Sunmi T2 Mini: при запуске сама выезжала экранная клавиатура на пол-экрана — курсор ставится в поиск товара): фокус в поле, поставленный
/// программой (запуск, закрытие окна, сканер), курсор оставляет — сканер и USB-клавиатура пишут в поле, — а экранную клавиатуру Android прячет. Клавиатура появляется,
/// когда кассир сам коснулся поля (фокус от касания — NavigationMethod.Pointer). Так же уже работали окна кассы (Shell/Window.HideSoftKeyboard).</summary>
internal static class AndroidSoftKeyboardGuard
{
    private static bool _installed;

    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        InputElement.GotFocusEvent.AddClassHandler<TextBox>(OnTextBoxGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void OnTextBoxGotFocus(TextBox box, GotFocusEventArgs e)
    {
        if (!ReferenceEquals(e.Source, box) || e.NavigationMethod == NavigationMethod.Pointer)
            return;
        // Avalonia просит клавиатуру при смене поля ввода — прячем после этого (следующий проход очереди и ещё раз чуть позже).
        Dispatcher.UIThread.Post(() => HideIfStillUntouched(box), DispatcherPriority.Background);
        DispatcherTimer.RunOnce(() => HideIfStillUntouched(box), TimeSpan.FromMilliseconds(200));
    }

    private static void HideIfStillUntouched(TextBox box)
    {
        // кассир успел коснуться поля — клавиатуру не трогаем
        if (box.IsPointerOver && SyncCenterTouchedRecently())
            return;
        try
        {
            var activity = AndroidBootstrap.CurrentActivity;
            var view = activity?.CurrentFocus ?? activity?.Window?.DecorView;
            if (activity?.GetSystemService(Android.Content.Context.InputMethodService) is Android.Views.InputMethods.InputMethodManager ime
                && view?.WindowToken is { } token)
                ime.HideSoftInputFromWindow(token, Android.Views.InputMethods.HideSoftInputFlags.None);
        }
        catch
        {
            // клавиатуры нет
        }
    }

    private static bool SyncCenterTouchedRecently() => NurMarketKassa.Services.SyncCenter.InputIdle() < TimeSpan.FromMilliseconds(400);
}
