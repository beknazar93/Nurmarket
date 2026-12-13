using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.UiTests.Harness;

/// <summary>2026-11-21: строки «Склад → Приёмка» — карточки (объединение с «Массовым добавлением»). Поиск карточки строки и её полей по тегу (name / qty / pieces / purchase / markup / sale / barcode / category) для тестов.</summary>
public static class RcvCards
{
    /// <summary>Внешняя рамка карточки: рамка с <see cref="BulkScanRow"/> в DataContext, чей родитель уже не карточка (вложенные рамки наследуют DataContext).</summary>
    public static bool IsCard(Border b) => b.DataContext is BulkScanRow && b.GetVisualParent()?.DataContext is not BulkScanRow;

    public static List<Border> Cards(Visual root) => root.GetVisualDescendants().OfType<Border>().Where(b => IsCard(b) && b.IsEffectivelyVisible && b.Bounds.Height > 0).ToList();

    /// <summary>Карточка строки. Список виртуализирован: нет карточки в видимой части — список прокручивается, пока она не построится.</summary>
    public static Border Card(Visual root, ReceivingLineVm line)
    {
        Border? Find() => root.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => IsCard(b) && b.DataContext is BulkScanRow r && ReferenceEquals(r.Line, line));
        var found = Find();
        if (found is not null)
            return found;
        var scroll = root.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "ReceivingCardsScroll");
        if (scroll is not null)
            for (var y = 0.0; y <= scroll.Extent.Height + 1; y += 60)
            {
                scroll.Offset = new Vector(0, y);
                UiShot.Settle(2);
                found = Find();
                if (found is not null)
                    return found;
            }
        throw new InvalidOperationException("Карточка строки не построена (список виртуализирован, прокрутка не помогла).");
    }

    private static TextBox? Visible(Border card, string tag) =>
        card.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => Equals(t.Tag, tag) && t.IsEffectivelyVisible);

    /// <summary>2026-12-11: «›» строки — раскрыть редкие поля (как нажатие мышью). Уже раскрытая строка остаётся раскрытой.</summary>
    public static void Expand(Border card)
    {
        if (card.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Tag, "rcv-more") && b.IsEffectivelyVisible) is { } more && Equals(more.Content, "›"))
        {
            more.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(3);
        }
    }

    /// <summary>Поле строки по тегу. 2026-12-11: редкие поля (оптовая цена, «шт/упак.», штрихкод нового товара) видны, только когда строка раскрыта, — тест раскрывает строку «›», как кассир.</summary>
    public static TextBox Field(Visual root, ReceivingLineVm line, string tag) => FieldOrNull(root, line, tag)
        ?? throw new InvalidOperationException($"В строке нет видимого поля «{tag}» (даже после «›»).");

    public static TextBox? FieldOrNull(Visual root, ReceivingLineVm line, string tag)
    {
        var card = Card(root, line);
        if (Visible(card, tag) is { } direct)
            return direct;
        Expand(card);
        return Visible(card, tag);
    }

    /// <summary>2026-12-11: раскрыть панель «Параметры ▾» окна склада (там наценка для всех, способ приёма, «Подробнее», «Убрать», «Очистить список» и др.), как нажатие мышью.</summary>
    public static void OpenParams(Visual root)
    {
        var panel = root.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "ReceivingParamsPanel");
        if (panel is { IsVisible: false } && root.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ReceivingParamsButton") is { } button)
        {
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
        }
    }

    /// <summary>2026-12-11: раскрыть все видимые строки «›».</summary>
    public static void ExpandAll(Visual root)
    {
        foreach (var card in Cards(root))
            Expand(card);
        UiShot.Settle(3);
    }
}
