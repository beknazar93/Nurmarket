using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (задача 1.18.2: «Фото товара: удалить фото и сделать главным»; из кассы фото можно было только добавить — неудачный кадр убирали на сайте):
/// все фото товара с сервера, у каждого «Сделать главным» и «Удалить» (с подтверждением). Открывается из «⋯» товара на складе по тому же праву, что загрузка.
/// Окно собрано в коде и на Android-оболочке работает слоем.</summary>
public sealed class ProductPhotosWindow : Window
{
    private const double CardWidth = 184;

    public static string MenuText => Tr.T("Все фото товара", "Товардын бардык сүрөттөрү", "All product photos", "Tüm ürün fotoğrafları", "Mahsulotning barcha rasmlari");
    private static string MakeMainText => Tr.T("Сделать главным", "Негизги кылуу", "Make main", "Ana yap", "Asosiy qilish");
    private static string DeleteText => Tr.T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish");

    private readonly string _productId;
    private readonly string _productName;
    private readonly ICatalogApiService _api;
    private readonly string? _apiBaseUrl;
    private readonly ModalShell _shell;
    private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
    private readonly Button _add;
    private bool _busy;

    /// <summary>Были изменения (удалили, сменили главное, добавили) — склад перечитывает карточку.</summary>
    public bool Changed { get; private set; }

    /// <summary>Фото, как их отдал сервер в последний раз.</summary>
    public IReadOnlyList<ProductPhotoItem> Photos { get; private set; } = [];

    /// <summary>«Добавить фото»: выбор файла и загрузка делает склад (то же окно предпросмотра). true — фото ушло на сервер.</summary>
    public Func<Task<bool>>? UploadRequested { get; set; }

    /// <summary>Подтверждение удаления (в тестах подменяется).</summary>
    public Func<ProductPhotoItem, Task<bool>>? ConfirmDeleteOverride { get; set; }

    /// <summary>Загрузка миниатюры (в тестах подменяется — без сети и кэша).</summary>
    public PhotoPathLoader ThumbLoader { get; set; } = ProductPhotoViewerWindow.DefaultThumbLoader;

    /// <summary>Последнее действие окна — проверки ждут его.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public ProductPhotosWindow(string productName, string productId, ICatalogApiService api, string? apiBaseUrl)
    {
        _productName = productName ?? "";
        _productId = productId;
        _api = api;
        _apiBaseUrl = apiBaseUrl;
        Title = Tr.T("Фото товара", "Товардын сүрөтү", "Product photos", "Ürün fotoğrafları", "Mahsulot rasmlari");
        SectionCards.AsModal(this, 672);
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("BrushTextSoft"));

        var close = SectionCards.Cancel(Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close();
        _add = SectionCards.Secondary(Tr.T("Добавить фото…", "Сүрөт кошуу…", "Add a photo…", "Fotoğraf ekle…", "Rasm qo'shish…"));
        _add.Click += (_, _) => Pending = AddAsync();
        var content = new StackPanel { Spacing = 10, Children = { _status, _cards } };
        _shell = SectionCards.Shell(Title!, _productName, content, SectionCards.Buttons(close, _add));
        Content = _shell;
        Opened += (_, _) =>
        {
            _add.IsVisible = UploadRequested is not null;
            Pending = ReloadAsync();
        };
    }

    private Task ReloadAsync() => RunAsync(() => ProductPhotos.LoadAsync(_api, _productId, _apiBaseUrl), changes: false);

    private async Task AddAsync()
    {
        if (UploadRequested is null || _busy)
            return;
        if (!await UploadRequested().ConfigureAwait(true))
            return;
        Changed = true;
        await ReloadAsync().ConfigureAwait(true);
    }

    private async Task DeleteAsync(ProductPhotoItem photo)
    {
        if (_busy)
            return;
        var confirmed = ConfirmDeleteOverride is not null
            ? await ConfirmDeleteOverride(photo).ConfigureAwait(true)
            : await PosConfirmDialog.ShowModalAsync(this,
                Tr.T("Удалить фото?", "Сүрөт өчүрүлсүнбү?", "Delete the photo?", "Fotoğraf silinsin mi?", "Rasm o'chirilsinmi?"),
                photo.IsPrimary && Photos.Count > 1
                    ? Tr.T($"«{_productName}»: фото удалится с сервера и с сайта, вернуть его нельзя. Это главное фото — главным станет следующее.",
                        $"«{_productName}»: сүрөт серверден жана сайттан өчөт, кайтарууга болбойт. Бул негизги сүрөт — кийинкиси негизги болот.",
                        $"“{_productName}”: the photo is removed from the server and the website and can't be restored. It is the main photo — the next one becomes main.",
                        $"«{_productName}»: fotoğraf sunucudan ve siteden silinir, geri alınamaz. Bu ana fotoğraf — sıradaki ana fotoğraf olur.",
                        $"«{_productName}»: rasm serverdan va saytdan o'chadi, qaytarib bo'lmaydi. Bu asosiy rasm — keyingisi asosiy bo'ladi.")
                    : Tr.T($"«{_productName}»: фото удалится с сервера и с сайта, вернуть его нельзя.",
                        $"«{_productName}»: сүрөт серверден жана сайттан өчөт, кайтарууга болбойт.",
                        $"“{_productName}”: the photo is removed from the server and the website and can't be restored.",
                        $"«{_productName}»: fotoğraf sunucudan ve siteden silinir, geri alınamaz.",
                        $"«{_productName}»: rasm serverdan va saytdan o'chadi, qaytarib bo'lmaydi."),
                DeleteText, Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), PosConfirmAccent.Danger, enterCancels: true).ConfigureAwait(true);
        if (!confirmed)
            return;
        await RunAsync(() => ProductPhotos.DeleteAsync(_api, _productId, photo, _apiBaseUrl), changes: true).ConfigureAwait(true);
        PosLogger.Log($"Склад: фото товара «{_productName}» — удаление фото {photo.Id}.", "STOCK");
    }

    private Task MakeMainAsync(ProductPhotoItem photo)
    {
        PosLogger.Log($"Склад: фото товара «{_productName}» — главным назначается {photo.Id}.", "STOCK");
        return RunAsync(() => ProductPhotos.MakePrimaryAsync(_api, _productId, photo.Id, _apiBaseUrl), changes: true);
    }

    private async Task RunAsync(Func<Task<IReadOnlyList<ProductPhotoItem>>> action, bool changes)
    {
        if (_busy)
            return;
        _busy = true;
        _cards.IsEnabled = false;
        _add.IsEnabled = false;
        ShowStatus(Tr.T("Связываюсь с сервером…", "Сервер менен байланышуудамын…", "Talking to the server…", "Sunucuyla bağlantı kuruluyor…", "Server bilan bog'lanilmoqda…"));
        try
        {
            Photos = await action().ConfigureAwait(true);
            Changed |= changes;
            Render();
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            var why = ex is ApiException api ? ServerOutageMonitor.FriendlyError(api)
                : Tr.T("нет связи с сервером", "сервер менен байланыш жок", "no connection to the server", "sunucuyla bağlantı yok", "server bilan aloqa yo'q");
            PosLogger.Log($"Склад: фото товара «{_productName}» — не получилось ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            Render();
            ShowStatus(Tr.T($"Не получилось: {why}", $"Болбой койду: {why}", $"It didn't work: {why}", $"Olmadı: {why}", $"Bo'lmadi: {why}"));
        }
        finally
        {
            _busy = false;
            _cards.IsEnabled = true;
            _add.IsEnabled = true;
        }
    }

    private void ShowStatus(string? text)
    {
        _status.Text = text ?? "";
        _status.IsVisible = !string.IsNullOrEmpty(text);
    }

    private void Render()
    {
        _cards.Children.Clear();
        foreach (var photo in Photos)
            _cards.Children.Add(Card(photo));
        ShowStatus(Photos.Count == 0
            ? Tr.T("У товара нет фото. Нажмите «Добавить фото…».", "Товарда сүрөт жок. «Сүрөт кошуу…» баскычын басыңыз.", "The product has no photos. Press “Add a photo…”.",
                "Ürünün fotoğrafı yok. «Fotoğraf ekle…» düğmesine basın.", "Mahsulotda rasm yo'q. «Rasm qo'shish…» tugmasini bosing.")
            : null);
    }

    private Control Card(ProductPhotoItem photo)
    {
        var image = new Image { Height = 132, Stretch = Stretch.Uniform };
        var frame = new Border { Height = 132, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = image };
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("BrushPanelSoft"));
        _ = LoadImageAsync(image, photo);

        var label = photo.IsPrimary
            ? "★ " + Tr.T("Главное", "Негизги", "Main", "Ana", "Asosiy")
            : photo.IsCameraReference
                ? Tr.T("Снимок камеры", "Камеранын сүрөтү", "Camera shot", "Kamera çekimi", "Kamera surati")
                : Tr.T("В галерее", "Галереяда", "In gallery", "Galeride", "Galereyada");
        var pill = SectionCards.Pill(this, label, photo.IsPrimary ? "BrushAccentSoft" : "BrushPanelSoft", photo.IsPrimary ? "BrushText" : "BrushTextSoft");
        pill.HorizontalAlignment = HorizontalAlignment.Left;

        var column = new StackPanel { Spacing = 6, Children = { frame, pill } };
        var main = SectionCards.Secondary(MakeMainText);
        main.Tag = "photo-main";
        main.IsEnabled = !photo.IsPrimary && !photo.IsCameraReference;
        main.Click += (_, _) => Pending = MakeMainAsync(photo);
        var delete = SectionCards.Secondary(DeleteText);
        delete.Tag = "photo-delete";
        delete.Click += (_, _) => Pending = DeleteAsync(photo);
        foreach (var b in new[] { main, delete })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.MinHeight = 44;
            b.MinWidth = 0;
            column.Children.Add(b);
        }

        var card = new Border { Width = CardWidth, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = column };
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable(photo.IsPrimary ? "BrushAccent" : "BrushBorder"));
        return card;
    }

    private async Task LoadImageAsync(Image target, ProductPhotoItem photo)
    {
        try
        {
            var path = await ThumbLoader(new ViewerPhoto(photo.Url, photo.ThumbUrl, null), CancellationToken.None).ConfigureAwait(true);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                await using var stream = File.OpenRead(path);
                target.Source = Bitmap.DecodeToWidth(stream, 360, BitmapInterpolationMode.HighQuality);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Фото товара: миниатюра не показана ({ex.GetType().Name}).", "DEBUG");
        }
    }
}
