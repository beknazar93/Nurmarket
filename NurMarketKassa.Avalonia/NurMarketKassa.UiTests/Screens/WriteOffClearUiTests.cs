using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-27 (жалоба владельца: «в списании после добавления товара по ошибке нельзя удалить и очистить»): «Склад → Списание» — товар, выбранный по ошибке, убирается кнопкой «✕»
/// или клавишей Del, «↶ Вернуть» / Ctrl+Z возвращает его с количеством; без товара «✕» и «Списать» недоступны; другой выбранный товар сбрасывает «Вернуть»; кнопки ≥ 44 px, поля не налезают
/// друг на друга и подсказка не обрезана на 800×600 и 1366×768 (ru / ky / uz). Форма списания — на ОДИН товар (акт на сервере один), поэтому «очистить список» = убрать этот товар.</summary>
[Collection("UiScenarios")]
public sealed class WriteOffClearUiTests
{
    public static IEnumerable<object[]> Matrix()
    {
        foreach (var (w, h) in new[] { (800, 600), (1366, 768) })
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek })
            yield return [w, h, lang];
    }

    private static Button ById(Window w, string id) =>
        w.GetVisualDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == id);

    private static (WarehouseWindow window, WarehouseViewModel vm) Open(int w, int h, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        using var _ = UiShot.Render(window, new UiSize(w, h));
        UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "WriteOffTabItem");
        UiShot.Settle(10);
        return (window, (WarehouseViewModel)window.DataContext!);
    }

    private static CatalogProductTileVm Product(string id, string title) => new(id, title, "100 сом", false) { Barcode = "46000000" + id };

    private static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
    {
        w.KeyPress(key, mods, physical, null);
        w.KeyRelease(key, mods, physical, null);
        UiShot.Settle(6);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task AddedByMistake_CanBeRemoved_AndBroughtBack_WithoutOverlap(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        var (window, vm) = Open(w, h, lang);
        var tag = $"{w}×{h} {lang}";
        try
        {
            var clear = ById(window, "writeoff-clear");
            var undo = ById(window, "writeoff-undo");

            // пусто: убирать нечего, вернуть нечего, «Списать» недоступна
            vm.HasWriteOffSelection.Should().BeFalse(tag);
            clear.IsEffectivelyEnabled.Should().BeFalse($"без товара «✕» недоступна ({tag})");
            undo.IsEffectivelyVisible.Should().BeFalse(tag);
            vm.WriteOffCommand.CanExecute(null).Should().BeFalse(tag);

            // добавили товар по ошибке
            vm.WriteOffPickCommand.Execute(Product("11", "Сок яблочный 1 л"));
            vm.WriteOffQuantity = 7;
            UiShot.Settle(6);
            vm.WriteOffProductName.Should().Be("Сок яблочный 1 л");
            clear.IsEffectivelyEnabled.Should().BeTrue($"товар выбран — «✕» доступна ({tag})");
            clear.Bounds.Width.Should().BeGreaterThanOrEqualTo(44, "кнопка под палец");
            clear.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "кнопка под палец");

            // подсказка про клавиши видна и не обрезана, поля формы не налезают друг на друга
            UiDrive.AllText(window).Should().Contain(WarehouseWindow.WriteOffKeysHintText, tag);
            FormFieldsOverlapUiTests.FindViolations(window, "writeoff-clear").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"поля списания не налезают ({tag})");
            TextClipChecker.Find(window, "writeoff-clear", lang.ToString()).Where(v => v.Key.Contains("✕") || v.Key.Contains("Del")).Should().BeEmpty($"подсказка не обрезана ({tag})");

            // «✕» — товар убран, форма как новая
            UiDrive.Click(window, clear);
            UiShot.Settle(6);
            vm.HasWriteOffSelection.Should().BeFalse(tag);
            vm.WriteOffProductName.Should().BeEmpty(tag);
            vm.WriteOffBarcode.Should().BeEmpty(tag);
            vm.WriteOffQuantity.Should().Be(1, tag);
            clear.IsEffectivelyEnabled.Should().BeFalse(tag);
            vm.WriteOffCommand.CanExecute(null).Should().BeFalse($"нечего списывать ({tag})");
            undo.IsEffectivelyVisible.Should().BeTrue($"после «убрать» появилась «Вернуть» ({tag})");
            undo.Bounds.Width.Should().BeGreaterThanOrEqualTo(44);
            undo.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            FormFieldsOverlapUiTests.FindViolations(window, "writeoff-undo").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"кнопки не налезают ({tag})");

            // «↶» — товар и количество на месте
            UiDrive.Click(window, undo);
            UiShot.Settle(6);
            vm.WriteOffProductName.Should().Be("Сок яблочный 1 л", tag);
            vm.WriteOffQuantity.Should().Be(7, tag);
            vm.CanUndoWriteOffClear.Should().BeFalse(tag);
            undo.IsEffectivelyVisible.Should().BeFalse(tag);
            vm.WriteOffCommand.CanExecute(null).Should().BeTrue(tag);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Delete_RemovesTheProduct_CtrlZ_BringsItBack_AndAnotherPickForgetsUndo()
    {
        await TestHost.WarmAsync();
        var (window, vm) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            vm.WriteOffPickCommand.Execute(Product("21", "Хлеб"));
            UiShot.Settle(6);
            ById(window, "writeoff-clear").Focus(); // фокус не в поле ввода — как после клика по подсказке поиска
            UiShot.Settle(4);

            Press(window, Key.Delete, PhysicalKey.Delete);
            vm.HasWriteOffSelection.Should().BeFalse("Del убрал товар");

            Press(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            vm.WriteOffProductName.Should().Be("Хлеб", "Ctrl+Z вернул товар");

            // убрали, выбрали другой — «Вернуть» прежний больше не предлагается
            vm.ClearWriteOffSelection().Should().BeTrue();
            vm.WriteOffPickCommand.Execute(Product("22", "Молоко"));
            vm.CanUndoWriteOffClear.Should().BeFalse();
            vm.UndoClearWriteOffSelection().Should().BeFalse("товар уже выбран — возвращать нечего");
            vm.WriteOffProductName.Should().Be("Молоко");

            // в поле ввода Del правит текст, а не убирает товар
            var qty = UiDrive.Find<TextBox>(window, "WriteOffQuantityBox");
            qty.Focus();
            UiShot.Settle(4);
            Press(window, Key.Delete, PhysicalKey.Delete);
            vm.HasWriteOffSelection.Should().BeTrue("в поле «Количество» Del не трогает товар");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Clear_IsNoOp_WhenNothingSelected_AndTheProductNameFromAnUnknownBarcodeCanBeCleared()
    {
        await TestHost.WarmAsync();
        var (window, vm) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            vm.ClearWriteOffSelection().Should().BeFalse();
            vm.UndoClearWriteOffSelection().Should().BeFalse();
            vm.WriteOffClearCommand.CanExecute(null).Should().BeFalse();

            // скан неизвестного кода кладёт в поле «товара» сам код без товара — его тоже можно убрать
            vm.WriteOffProductName = "4600000099999";
            vm.HasWriteOffSelection.Should().BeTrue();
            vm.WriteOffClearCommand.CanExecute(null).Should().BeTrue();
            vm.ClearWriteOffSelection().Should().BeTrue();
            vm.WriteOffProductName.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
