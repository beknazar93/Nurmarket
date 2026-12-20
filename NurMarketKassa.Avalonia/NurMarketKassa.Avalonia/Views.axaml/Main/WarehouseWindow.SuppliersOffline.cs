using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся»): «Склад → Приёмка» без связи берёт список поставщиков из сохранённой копии (SuppliersLoadPolicy), а под строкой
/// «Поставщик …» стоит подпись «Нет связи — список поставщиков из сохранённой копии (обновлено …)»; список не загрузился совсем — «Поставщики не загрузились — нет связи»
/// с кнопкой «Повторить». Связь вернулась — список обновляется сам, подпись исчезает. Подпись вставляется программно в колонку поставщика (разметка окна не менялась).</summary>
public partial class WarehouseWindow
{
    private TextBlock? _suppliersCacheNote;
    private Button? _suppliersRetry;

    private void InitSuppliersOffline()
    {
        if (_suppliersCacheNote is not null)
            return; // повторная загрузка окна — подпись уже есть
        var note = new ThemedText("NurFontCaption") { Name = "ReceivingSuppliersCacheNote", TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 2) };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushTextSoft"));
        var retry = new Button
        {
            Content = StateBlock.RetryText, MinHeight = 40, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center, IsVisible = false,
        };
        retry.Classes.Add("sec-outline");
        Avalonia.Automation.AutomationProperties.SetName(retry, StateBlock.RetryText);
        retry.Click += async (_, _) => await _viewModel.LoadReceivingSuppliersAsync(force: true).ConfigureAwait(true);
        // 2026-11-29 (интеграция 1.17.99, WarehouseOwnerLayoutTests 1440×750 ×1,25): «Повторить» — в ряду «Поставщик … ＋ … Накладная», а под рядом только подпись
        // (короткая при сбое): два отдельных ряда (подпись + кнопка 40 px) отнимали у таблицы приёмки на низком окне ~70 точек.
                retry.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        // 2026-12-11: ряд «Поставщик» теперь наверху вместе со сканом (WarehouseWindow.ReceivingParams.cs) — «Повторить» встаёт в тот же ряд, сразу за «＋», а не отдельной строкой над списком.
        var retryAt = ReceivingToolsWrap.Children.IndexOf(ReceivingNewSupplierButton) + 1;
        ReceivingToolsWrap.Children.Insert(retryAt > 0 ? retryAt : ReceivingToolsWrap.Children.Count, retry);
        var at = ReceivingSupplierBlock.Children.IndexOf(ReceivingSupplierWrap) + 1;
        ReceivingSupplierBlock.Children.Insert(at, note);
        _suppliersCacheNote = note;
        _suppliersRetry = retry;

        void Update()
        {
            var cached = _viewModel.ReceivingSuppliersCachedAt?.LocalDateTime;
            var failed = _viewModel.ReceivingSuppliersFailed;
            note.IsVisible = cached is not null || failed;
            retry.IsVisible = failed;
            note.Text = cached is { } t
                ? Tr.T($"Нет связи — список поставщиков из сохранённой копии (обновлено {t:dd.MM.yyyy HH:mm}). Приход сохранится и уйдёт на сервер, когда появится интернет; нового поставщика без связи создать нельзя.",
                    $"Байланыш жок — жеткирүүчүлөр тизмеси сакталган көчүрмөдөн (жаңыртылган: {t:dd.MM.yyyy HH:mm}). Кириш сакталат да, интернет пайда болгондо серверге кетет; байланышсыз жаңы жеткирүүчү түзүү мүмкүн эмес.",
                    $"No connection — the supplier list is from the saved copy (updated {t:dd.MM.yyyy HH:mm}). The delivery will be saved and sent when the internet is back; a new supplier can't be created without a connection.",
                    $"Bağlantı yok — tedarikçi listesi kayıtlı kopyadan (güncelleme: {t:dd.MM.yyyy HH:mm}). Giriş kaydedilir ve internet gelince sunucuya gider; bağlantısız yeni tedarikçi oluşturulamaz.",
                    $"Aloqa yo'q — yetkazib beruvchilar ro'yxati saqlangan nusxadan (yangilangan: {t:dd.MM.yyyy HH:mm}). Kirim saqlanadi va internet paydo bo'lganda serverga ketadi; aloqasiz yangi yetkazib beruvchi yaratib bo'lmaydi.")
                : failed
                    // 2026-11-29: короче (одна строка на обычном окне) — «Повторить» теперь рядом, в ряду поставщика
                    ? Tr.T("Поставщики не загрузились (нет связи) — загрузятся сами. Приход можно сохранить «Без поставщика».",
                        "Жеткирүүчүлөр жүктөлгөн жок (байланыш жок) — өзү жүктөлөт. Киришти «Жеткирүүчүсүз» сактаса болот.",
                        "Suppliers didn't load (no connection) — they will load by themselves. The delivery can be saved “No supplier”.",
                        "Tedarikçiler yüklenemedi (bağlantı yok) — kendiliğinden yüklenecek. Giriş «Tedarikçisiz» kaydedilebilir.",
                        "Yetkazib beruvchilar yuklanmadi (aloqa yo'q) — o'zi yuklanadi. Kirimni «Yetkazib beruvchisiz» saqlash mumkin.")
                    : "";
        }

        PropertyChangedEventHandler changed = (_, e) =>
        {
            if (e.PropertyName is nameof(WarehouseViewModel.ReceivingSuppliersCachedAt) or nameof(WarehouseViewModel.ReceivingSuppliersFailed))
                Dispatcher.UIThread.Post(Update);
        };
        _viewModel.PropertyChanged += changed;

        // Связь вернулась, а на экране копия (или пусто) — список обновляется сам. Подписка снимается при закрытии окна.
        Action recovered = () => Dispatcher.UIThread.Post(async () =>
        {
            if (_viewModel.ReceivingSuppliersCachedAt is not null || _viewModel.ReceivingSuppliersFailed)
                await _viewModel.LoadReceivingSuppliersAsync(force: true).ConfigureAwait(true);
        });
        ServerOutageMonitor.Recovered += recovered;
        Closed += (_, _) =>
        {
            ServerOutageMonitor.Recovered -= recovered;
            _viewModel.PropertyChanged -= changed;
        };
        Update();
    }
}
