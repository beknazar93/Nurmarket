using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public partial class HotkeySettingsWindow : Window, INotifyPropertyChanged
{
    private readonly PosHotkeyService _hotkeys;
    private string _errorText = "";

    public HotkeySettingsWindow() : this(new PosHotkeyService()) { }

    public HotkeySettingsWindow(PosHotkeyService hotkeys)
    {
        _hotkeys = hotkeys;
        Rows = new ObservableCollection<HotkeyRow>(
            PosHotkeyService.Definitions.Where(d => d.Action != PosHotkeyAction.ToggleCustomerDisplay || CustomerDisplayGate.Available).Select(definition => // 2026-12-11: не куплен «Касса Плюс» — строки «Экран покупателя» нет (сохранённая клавиша остаётся)
                new HotkeyRow(
                    definition.Action,
                    definition.Title,
                    definition.Description,
                    _hotkeys.GetGesture(definition.Action))));
        InitializeComponent();
        DataContext = this;
        // Tunnel: поле ввода само забирает Delete/Backspace, Ctrl+A и т.п. раньше обычного
        // обработчика — перехватываем нажатие до него.
        AddHandler(KeyDownEvent, OnGestureKeyDown, RoutingStrategies.Tunnel);
    }

    public ObservableCollection<HotkeyRow> Rows { get; }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (_errorText == value) return;
            _errorText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ErrorText)));
        }
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    // 2026-10-24 (аудит круга 8, С-7, П-10): свои TitleBar_PointerPressed/Minimize_Click убраны — шапку и ✕ даёт ModalShell.

    private void OnGestureKeyDown(object? sender, KeyEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is not TextBox { Tag: PosHotkeyAction action })
            return;
        // Tab — к следующему полю, Esc — закрыть окно, Delete/Backspace — снять назначение.
        if (!PosHotkeyService.TryCapture(e, out var gesture, out var error))
            return;

        e.Handled = true;
        if (error is not null)
        {
            ErrorText = error;
            return;
        }

        Rows.First(x => x.Action == action).Gesture = gesture ?? "";
        ErrorText = "";
    }

    private void Reset_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var definition in PosHotkeyService.Definitions)
            if (Rows.FirstOrDefault(x => x.Action == definition.Action) is { } row)
                row.Gesture = definition.DefaultGesture;
        ErrorText = "";
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        var values = Rows.ToDictionary(x => x.Action, x => x.Gesture);
        values.TryAdd(PosHotkeyAction.ToggleCustomerDisplay, _hotkeys.GetGesture(PosHotkeyAction.ToggleCustomerDisplay)); // 2026-12-11: скрытая строка сохраняет прежнюю клавишу
        if (!_hotkeys.Save(values, out var error))
        {
            ErrorText = error ?? Tr.T("Не удалось сохранить комбинации.", "Айкалыштарды сактоо мүмкүн болгон жок.", "Could not save the key combinations.", "Tuş kombinasyonları kaydedilemedi.", "Tugmalar kombinatsiyalarini saqlab bo'lmadi.");
            return;
        }

        Close(true);
    }
}

public sealed class HotkeyRow : INotifyPropertyChanged
{
    private string _gesture;

    public HotkeyRow(PosHotkeyAction action, string title, string description, string gesture)
    {
        Action = action;
        Title = title;
        Description = description;
        _gesture = gesture;
    }

    public PosHotkeyAction Action { get; }
    public string Title { get; }
    public string Description { get; }
    public string Gesture
    {
        get => _gesture;
        set
        {
            if (_gesture == value) return;
            _gesture = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Gesture)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
        }
    }

    /// <summary>Как комбинацию видит кассир: «Num +», «Ctrl + Enter», «не назначено».</summary>
    public string Display => PosHotkeyService.Display(_gesture);

    public event PropertyChangedEventHandler? PropertyChanged;
}
