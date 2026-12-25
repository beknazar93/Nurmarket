#if !NURANDROID
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-19: кнопка «Редактор весов Rongta (новые весы RLS1100C)» в окне «Весы» (модуль «Весы и этикетки»): открывает готовый редактор от Умара — этикетка мышкой, цены, кнопки, настройки
/// (<see cref="RongtaEditorWindow"/>). Показывается только при выбранной марке Rongta. Кнопка создаётся здесь, а не в ScalesPluWindow.axaml (разметку окна в тот момент правил другой исполнитель).
/// Прежняя отправка товаров на весы Rongta (RongtaUdpScaleService, «Отправить на весы») этим не меняется.</summary>
public partial class ScalesPluWindow
{
    private Button? _rongtaEditorButton;

    /// <summary>Создаёт кнопку при первом вызове (в панель справа от «Как подключить») и показывает её только для Rongta. Вызывается из ApplyBrandVisibility.</summary>
    private void UpdateRongtaEditorButton()
    {
        if (_rongtaEditorButton is null)
        {
            if (GuideButton.Parent is not Panel host)
                return;
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 300, TextAlignment = TextAlignment.Center };
            _rongtaEditorButton = new Button { Margin = new Thickness(0, 0, 0, 6), Content = label };
            _rongtaEditorButton.Classes.Add("SecondaryActionButton");
            _rongtaEditorButton.Click += (_, _) => OpenRongtaEditorAsync().FireAndForget("весы Rongta: редактор");
            host.Children.Add(_rongtaEditorButton);
        }
        ((TextBlock)_rongtaEditorButton.Content!).Text = Tr.T("Редактор весов Rongta (новые весы RLS1100C)", "Rongta таразасынын редактору (жаңы RLS1100C таразалары)", "Rongta scale editor (new RLS1100C scales)",
            "Rongta tartı düzenleyicisi (yeni RLS1100C tartılar)", "Rongta tarozi muharriri (yangi RLS1100C tarozilari)");
        ToolTip.SetTip(_rongtaEditorButton, Tr.T(
            "Найти новые весы Rongta в сети, нарисовать этикетку мышкой, поменять цены, кнопки и настройки. Перед каждой записью касса сама сохраняет копию весов; товары на весах не удаляются.",
            "Тармактан жаңы Rongta таразаларын табуу, этикетканы чычкан менен тартуу, баалар, баскычтар жана жөндөөлөрдү өзгөртүү. Ар бир жазуудан мурун касса таразанын көчүрмөсүн өзү сактайт; таразадагы товарлар өчүрүлбөйт.",
            "Find new Rongta scales on the network, draw the label with the mouse, change prices, keys and settings. Before every write the till saves a copy of the scale; goods on the scale are not deleted.",
            "Ağdaki yeni Rongta tartıları bulun, etiketi fareyle çizin, fiyatları, tuşları ve ayarları değiştirin. Her yazmadan önce kasa tartının kopyasını kaydeder; tartıdaki ürünler silinmez.",
            "Tarmoqdagi yangi Rongta tarozilarini toping, yorliqni sichqoncha bilan chizing, narxlar, tugmalar va sozlamalarni o‘zgartiring. Har bir yozishdan oldin kassa tarozining nusxasini saqlaydi; tarozidagi mahsulotlar o‘chirilmaydi."));
        _rongtaEditorButton.IsVisible = IsRongta;
    }

    private async Task OpenRongtaEditorAsync()
    {
        var window = new RongtaEditorWindow();
        await window.ShowDialog(this).ConfigureAwait(true);
    }
}
#else
namespace NurMarketKassa.AvaloniaHost.Views;

public partial class ScalesPluWindow
{
    // 2026-12-19: Android — редактор весов Rongta не подключён (Rongta.Editor в проект Android не входит).
    private void UpdateRongtaEditorButton()
    {
    }
}
#endif
