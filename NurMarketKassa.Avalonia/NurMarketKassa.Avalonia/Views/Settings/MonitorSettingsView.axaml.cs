using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

public partial class MonitorSettingsView : UserControl
{
    public MonitorSettingsView()
    {
        InitializeComponent();
    }

    public MonitorSettingsView(MonitorSettingsViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    public MonitorSettingsViewModel? ViewModel => DataContext as MonitorSettingsViewModel;
    public void SaveSettings() => ViewModel?.Save();

    private void Refresh_Click(object? sender, RoutedEventArgs e) => ViewModel?.RefreshScreens();
    private void Preview_Click(object? sender, RoutedEventArgs e) => ViewModel?.Preview();
    private void OpenDisplay_Click(object? sender, RoutedEventArgs e) => ViewModel?.OpenDisplay();
    private void ShowDisplay_Click(object? sender, RoutedEventArgs e) => ViewModel?.ShowDisplay();
    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
            return;
        if (ViewModel.RequiresDisableConfirmation &&
            PosMessageBox.Show(
                TopLevel.GetTopLevel(this) as Window,
                Tr.T("Окно покупателя сейчас открыто. Отключить и закрыть его?", "Сатып алуучунун терезеси азыр ачык. Аны өчүрүп, жабасызбы?", "The customer window is open now. Turn it off and close it?", "Müşteri penceresi şu anda açık. Devre dışı bırakılıp kapatılsın mı?", "Xaridor oynasi hozir ochiq. Uni o'chirib, yopasizmi?"),
                Tr.T("Монитор покупателя", "Сатып алуучунун монитору", "Customer monitor", "Müşteri monitörü", "Xaridor monitori"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                // 2026-10-22 (модалки, пакет 4): глагол «Отключить» вместо «Продолжить».
                MessageBoxResult.OK,
                Tr.T("Отключить", "Өчүрүү", "Turn off", "Devre dışı bırak", "O'chirish"),
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")) != MessageBoxResult.Yes)
            return;
        ViewModel.Save();
    }
    private void CloseDisplay_Click(object? sender, RoutedEventArgs e) => ViewModel?.CloseDisplay();

    /// <summary>Редактор экрана покупателя (2026-09-28). Он сохраняет сам; после сохранения поля
    /// внешнего вида подтягиваются в копию настроек этой страницы — иначе её «Сохранить» вернуло бы
    /// их к прежним значениям.</summary>
    private async void OpenEditor_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        try
        {
            var editor = new CustomerDisplayEditorWindow();
            await editor.ShowDialog<bool?>(owner).ConfigureAwait(true);
            if (editor.Saved)
                ViewModel?.ReloadAppearanceFrom(NurMarketKassa.Services.UserPreferences.Instance.CustomerDisplay);
        }
        catch (Exception ex)
        {
            NurMarketKassa.Services.PosLogger.Log($"Редактор экрана покупателя не открылся: {ex}", "WARNING");
        }
    }
    private void ColumnUp_Click(object? sender, RoutedEventArgs e) =>
        ViewModel?.MoveColumn(TableColumnsList.SelectedItem as MonitorColumnOption, -1);
    private void ColumnDown_Click(object? sender, RoutedEventArgs e) =>
        ViewModel?.MoveColumn(TableColumnsList.SelectedItem as MonitorColumnOption, 1);

    private async void PickAdImage_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var adMediaFilter = new FilePickerFileType(Tr.T("Изображение, GIF или видео", "Сүрөт, GIF же видео", "Image, GIF or video", "Görsel, GIF veya video", "Rasm, GIF yoki video"))
        {
            Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif", "*.mp4", "*.webm"],
        };
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.T("Выберите изображение, GIF или видео для рекламы", "Жарнама үчүн сүрөт, GIF же видео тандаңыз", "Select an image, GIF or video for the ad", "Reklam için görsel, GIF veya video seçin", "Reklama uchun rasm, GIF yoki video tanlang"),
            AllowMultiple = false,
            FileTypeFilter = [adMediaFilter],
        });
        if (files.Count > 0)
        {
            // 2026-11-05 (А4-06): Android — копия в папку данных. 2026-11-06: В4 А5-14 — не вышло (слишком большой/сбой) — прежний выбор не сбрасываем; прежняя копия удаляется.
            var picked = await NurMarketKassa.AvaloniaHost.Services.ImportFileBridge.PermanentPathAsync(files[0], ViewModel.Settings.AdvertisementImagePath).ConfigureAwait(true);
            if (picked is not null)
            {
                ViewModel.Settings.AdvertisementImagePath = picked;
                ViewModel.RaiseSettingsChanged(); // 2026-11-27: поле показывает выбранный файл
            }
        }
    }

    private async void PickBackground_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.T("Выберите фон", "Фонду тандаңыз", "Select a background", "Arka plan seçin", "Fonni tanlang"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });
        if (files.Count > 0)
        {
            // 2026-11-05 (А4-06). 2026-11-06: В4 А5-14 — при сбое прежняя картинка остаётся, прежняя копия удаляется.
            var picked = await NurMarketKassa.AvaloniaHost.Services.ImportFileBridge.PermanentPathAsync(files[0], ViewModel.Settings.BackgroundImagePath).ConfigureAwait(true);
            if (picked is not null)
            {
                ViewModel.Settings.BackgroundImagePath = picked;
                ViewModel.RaiseSettingsChanged(); // 2026-11-27: поле показывает выбранный файл
            }
        }
    }
}
