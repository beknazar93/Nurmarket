using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Main.Controls;

/// <summary>
/// 2026-11-28 (просьба владельца: «в каталоге с весовыми товарами отображать PLU»; кассир не знает PLU и название весового товара — смотрит по фото и набирает PLU на весах):
/// заметный бейдж «PLU 12» на плитке или в строке товара. DataContext — CatalogProductTileVm. Виден только когда включён модуль «PLU весовых товаров в каталоге»
/// (<see cref="PluCatalogFeature"/>) И товар весовой с PLU; у остального — не виден и места не занимает (IsVisible = false), то есть без модуля вёрстка прежняя.
/// Вид: акцентный фон темы и контрастный текст (BrushAccent / BrushAccentForeground — как счётчик фильтра), кегль 13 жирным, высота не меньше 22.
/// Включение и выключение модуля в Маркетплейсе (TariffGate.PacksChanged) перерисовывает уже показанные плитки без перезапуска.
/// Бейдж не принимает нажатия (IsHitTestVisible = false): нажатие по плитке, как и раньше, кладёт товар в чек.
/// </summary>
public sealed class PluBadge : Border
{
    private readonly TextBlock _text;
    private CatalogProductTileVm? _vm;

    /// <summary>Модуль включили или выключили (или сменился набор модулей) — уже показанные бейджи пересчитывают видимость. Приходит в потоке окна.</summary>
    private static event Action? FeatureChanged;

    static PluBadge()
    {
        // Одна подписка на всё приложение: событие приходит из любого потока, бейджи — в потоке окна.
        TariffGate.PacksChanged += () => Dispatcher.UIThread.Post(() => FeatureChanged?.Invoke());
    }

    public PluBadge()
    {
        IsVisible = false;
        IsHitTestVisible = false;
        MinHeight = 22;
        Padding = new Thickness(7, 2);
        CornerRadius = new CornerRadius(6);
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushAccent"));
        _text = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _text.Bind(TextBlock.ForegroundProperty, _text.GetResourceObservable("BrushAccentForeground"));
        Child = _text;
        DataContextChanged += (_, _) => Rebind();
        AttachedToVisualTree += (_, _) => { FeatureChanged += Update; Rebind(); };
        DetachedFromVisualTree += (_, _) => { FeatureChanged -= Update; Unhook(); };
    }

    /// <summary>Подпись сейчас (для тестов): пусто, если бейдж не показан.</summary>
    public string ShownText => IsVisible ? _text.Text ?? "" : "";

    /// <summary>Класс соседнего элемента (в той же панели), который уступает место, пока бейдж виден: на плитке «Классики» PLU стоит на месте значка «Весовой» (PLU и так говорит, что товар
    /// весовой). Бейдж скрылся — соседу возвращается прежняя видимость (ClearValue), то есть решает его собственный стиль. Не задан — соседи не трогаются.</summary>
    public string? ReplacesSiblingClass { get; set; }

    /// <summary>Класс ближайшей рамки-предка (например «tb-quick» — быстрая плитка раскладки «Таблица», высота которой задана стилем), которой, пока бейдж виден, ставится класс <see cref="ShownClass"/>:
    /// стиль плитки выше на высоту бейджа. Бейдж скрылся — класс снимается и плитка прежняя.</summary>
    public string? MarksAncestorClass { get; set; }

    /// <summary>Класс, который бейдж ставит предку (<see cref="MarksAncestorClass"/>) на время показа.</summary>
    public const string ShownClass = "plu-shown";

    private void Unhook()
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmChanged;
        _vm = null;
    }

    private void Rebind()
    {
        Unhook();
        _vm = DataContext as CatalogProductTileVm;
        if (_vm is not null)
            _vm.PropertyChanged += OnVmChanged;
        Update();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CatalogProductTileVm.PluBadgeText) or nameof(CatalogProductTileVm.HasPluBadge) or null or "")
            Dispatcher.UIThread.Post(Update); // свойство товара могли поменять в фоне (синхронизация каталога)
    }

    private void Update()
    {
        // Сначала дешёвая проверка самого товара: у большинства плиток PLU нет, и настройки модуля не читаем.
        var text = _vm is { HasPluBadge: true } && PluCatalogFeature.IsAvailable ? _vm.PluBadgeText : "";
        _text.Text = text;
        IsVisible = text.Length > 0;
        if (!string.IsNullOrEmpty(MarksAncestorClass))
            foreach (var ancestor in this.GetVisualAncestors())
                if (ancestor is Border box && box.Classes.Contains(MarksAncestorClass))
                {
                    box.Classes.Set(ShownClass, IsVisible);
                    break;
                }
        if (!string.IsNullOrEmpty(ReplacesSiblingClass) && Parent is Panel panel)
        {
            // 2026-12-26 (К2): обложка знает, что бейдж виден, — стиль сдвигает буквы-заглушку, чтобы бейдж на них не налезал.
            panel.Classes.Set(PluOnClass, IsVisible);
            foreach (var sibling in panel.Children)
                if (!ReferenceEquals(sibling, this) && sibling.Classes.Contains(ReplacesSiblingClass))
                {
                    if (IsVisible)
                        sibling.IsVisible = false;
                    else
                        sibling.ClearValue(IsVisibleProperty);
                }
        }
    }

    /// <summary>2026-12-26 (К2): класс панели-обложки, пока бейдж виден (см. стиль tile-mono в CatalogPanelView).</summary>
    public const string PluOnClass = "plu-on";
}
