using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Режимы единой вкладки «Ценники и штрихкоды».</summary>
public enum LabelsHubMode { Print, Editor, Templates, Quick /* 2026-11-27: «Быстрая печать» как в Умаге — режим по умолчанию */ }

/// <summary>2026-11-21, владелец: «собери в складе все редакторы в одну вкладку — слишком во многих местах». Содержимое единственной
/// вкладки «Ценники и штрихкоды» Склада: режимы «Печать» (выбор товаров, ценники и штрихкоды, генерация, A4), «Редактор» (визуальный
/// редактор этикетки/ценника) и «Шаблоны». Заглушка: режимы «Редактор» и «Шаблоны» подключаются в LabelsHubView.Modes.cs.</summary>
public sealed partial class LabelsHubView : UserControl
{
    private readonly BarcodePrintTabHost _printHost = new();

    public LabelsHubView()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _printHost.Unlocked += () =>
        {
            Unlocked?.Invoke();
            if (Mode == LabelsHubMode.Quick)
                ApplyMode(); // 2026-11-27: печать куплена серийным номером — вместо подсказки «Быстрая печать»
        };
        Content = _printHost;
        LabelDesignLibrary.MigrateOldPriceTagTemplate(); // 2026-12-07: прежний «Свой» шаблон ценника (окно «Массовая печать» убрано) — в «Мои шаблоны», один раз
        InitModes();
    }

    /// <summary>Печать куплена или активирована серийным номером.</summary>
    public event Action? Unlocked;

    /// <summary>Режим «Печать» (выбор товаров, ценники, штрихкоды).</summary>
    public BarcodePrintTabHost PrintHost => _printHost;

    /// <summary>Текущий режим.</summary>
    public LabelsHubMode Mode { get; private set; } = LabelsHubMode.Quick; // 2026-11-27: по умолчанию «Быстрая печать» (как страница «Печать» Умага); прежняя «Печать» — «Подробная печать»

    /// <summary>Показать режим. Вызывается при каждом показе вкладки (<see cref="Refresh"/>).</summary>
    public void ShowMode(LabelsHubMode mode)
    {
        // 2026-12-07: «Редактор» шаблонов этикеток — при явном запрете права остаёмся в прежнем режиме.
        if (mode == LabelsHubMode.Editor && !NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(TopLevel.GetTopLevel(this) as Window, NurMarketKassa.Services.FuncRights.EditLabelTemplates))
        {
            ApplyMode();
            return;
        }
        if (Mode == LabelsHubMode.Print && mode != LabelsHubMode.Print)
            _printHost.View?.SaveState(); // правки размера/полей в «Печать» — на диск, чтобы редактор открыл тот же шаблон
        SaveDesignerIfLeaving(mode);
        Mode = mode;
        ApplyMode();
    }

    /// <summary>Отмеченные товары — в «Печать»: отмечены и показаны первыми. false — нет права «Печать штрих-кодов» или не куплено.</summary>
    public bool ApplySelection(IReadOnlyList<string> productIds, Window? owner)
    {
        var ok = _printHost.ApplySelection(productIds, owner);
        if (ok)
        {
            Quick.AddItems(productIds.Select(id => (id, (string?)null, 0)).ToList()); // 2026-11-27: товары попадают и в «Быструю печать» (копии — по умолчанию)
            ShowMode(LabelsHubMode.Quick);
        }
        return ok;
    }

    /// <summary>Обновить при показе вкладки.</summary>
    public void Refresh()
    {
        // 2026-11-27: «Подробная печать» (тяжёлая) строится, только если её показывают или печать закрыта подсказкой.
        if (Mode == LabelsHubMode.Print || !BarcodePrintTabHost.CanPrint)
            _printHost.Refresh();
        ApplyMode();
        if (Mode == LabelsHubMode.Quick && BarcodePrintTabHost.CanPrint)
            Quick.Refresh();
        // 2026-12-03: «Изменились цены» («Ценники на полки») отсчитывается с первого захода во вкладку.
        if (!ShelfPriceTracker.HasBaseline && CatalogCacheService.Products.Count > 0)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ShelfPriceTracker.Changed(CatalogCacheService.Products.ToList()), Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Закрытие окна/раздела: остановить таймеры печати.</summary>
    public void Shutdown()
    {
        SaveDesignerIfLeaving(LabelsHubMode.Print); // 2026-11-27: закрытие раздела с несохранёнными правками редактора — как уход из режима
        _printHost.Shutdown();
    }

    /// <summary>2026-11-27 («Ошибка в редактировании штрих кода ценников»): правки «Редактора» (тип и размер штрихкода, шаблон, элементы) не доходили
    /// до печати — кнопка режима «Печать» показывала и печатала прежний шаблон без предупреждения, пока не нажата «Сохранить*». «Печать» свои правки
    /// сохраняет при уходе сама (SaveState), теперь и «Редактор» — так же.</summary>
    private void SaveDesignerIfLeaving(LabelsHubMode next)
    {
        if (Mode == LabelsHubMode.Editor && next != LabelsHubMode.Editor && Designer is { IsDirty: true } designer)
            designer.Save();
    }

    partial void InitModes();

    partial void ApplyMode();
}
