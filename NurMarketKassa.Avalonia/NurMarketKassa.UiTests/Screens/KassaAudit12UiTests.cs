using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-24 (независимый аудит кассы №12, дизайн): плашки над окном оплаты свёрнуты в одну главную + «⚠ Ещё предупреждений: N» (У-3);
/// флажок «Рассрочка» — цель 44 px, квадрат на линии подписи; быстрые веса мясного отдела — крупные кнопки.</summary>
[Collection("UiScenarios")]
public sealed class KassaAudit12UiTests
{
    public KassaAudit12UiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    private static Rect R(Control c, Visual root) => new Rect(c.Bounds.Size).TransformToAABB(c.TransformToVisual(root)!.Value);

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Checkout_SeveralWarnings_OneMain_RestFolded_TapExpands(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { Subtotal = 500, TotalDue = 500, LineCount = 1 }, "", "") { IsPrintReceiptEnabled = false };
        vm.PriceChangeNotice = "Цена изменилась: Хлеб 50 → 55";
        vm.BelowCostCheck = _ => "Цена со скидкой ниже закупки";
        var owner = new Window { Width = 1024, Height = 600 };
        owner.Show();
        UiShot.Settle(2);
        var dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
        try
        {
            dialog.DockTo(owner);
            _ = dialog.ShowDialog<bool?>(owner);
            UiShot.Settle(4);
            vm.ErrorMessage = "Сервер не ответил";
            UiShot.Settle(4);

            var more = UiDrive.Find<Button>(dialog, "MoreWarningsButton");
            dialog.ActiveWarningsCount.Should().Be(3, "цена, «ниже закупки», ошибка");
            more.IsEffectivelyVisible.Should().BeTrue();
            (more.Content as string).Should().Contain("2", "две плашки свёрнуты");
            more.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "цель касания");
            // 2026-12-24 (аудит кассы №13, У-4): красная ошибка — главная, видна при жёлтых плашках; цена и «ниже закупки» свёрнуты.
            var error = UiDrive.Find<Control>(dialog, "ErrorText");
            error.IsEffectivelyVisible.Should().BeTrue("ошибка всегда главная — кассир видит, почему оплата не идёт");
            UiDrive.Find<Control>(dialog, "WarnPrice").IsEffectivelyVisible.Should().BeFalse("жёлтые свёрнуты под ошибкой");
            UiDrive.Find<Control>(dialog, "WarnBelowCost").IsEffectivelyVisible.Should().BeFalse("остальные свёрнуты");
            R(error, dialog).Bottom.Should().BeLessThan(R(more, dialog).Top + 1, "ошибка над строкой «Ещё»");
            var pay = UiDrive.Find<Button>(dialog, "PayButton");
            R(pay, dialog).Bottom.Should().BeLessThanOrEqualTo(dialog.Bounds.Height + 1, "«Оплатить» в окне");

            UiDrive.Click(dialog, more);
            UiShot.Settle(4);
            UiDrive.Find<Control>(dialog, "WarnBelowCost").IsEffectivelyVisible.Should().BeTrue("касание раскрывает все плашки");
            UiDrive.Find<Control>(dialog, "WarnPrice").IsEffectivelyVisible.Should().BeTrue();
            error.IsEffectivelyVisible.Should().BeTrue("раскрытие ошибку не прячет");
            R(error, dialog).Top.Should().BeLessThan(R(UiDrive.Find<Control>(dialog, "WarnPrice"), dialog).Top, "порядок разметки = порядок важности: ошибка первая");

            vm.ErrorMessage = "";
            vm.PriceChangeNotice = "";
            vm.BelowCostCheck = _ => null;
            UiShot.Settle(4);
            more.IsVisible.Should().BeFalse("одна плашка или ни одной — строки «Ещё» нет");
        }
        finally
        {
            dialog.Close(false);
            owner.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Checkout_InstallmentCheck_Is44px_BoxOnTextLine()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { Subtotal = 500, TotalDue = 500, LineCount = 1 }, "", "") { IsPrintReceiptEnabled = false };
        var dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
        try
        {
            using var _ = UiShot.Render(dialog, new UiSize(1024, 600));
            var check = UiDrive.Find<CheckBox>(dialog, "InstallmentCheck");
            check.IsVisible = true; // флажок есть только в сферах с рассрочкой — здесь проверяем саму разметку
            for (Visual? p = check.GetVisualParent(); p is Control c && !ReferenceEquals(c, dialog); p = p.GetVisualParent())
                c.IsVisible = true;
            UiShot.Settle(4);

            check.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "цель касания 44 px (было 32 + отступы)");
            var box = check.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "NormalRectangle");
            var text = check.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
            if (box is not null && text is not null && box.Bounds.Height > 0)
                Math.Abs(R(box, check).Center.Y - R(text, check).Center.Y).Should().BeLessThan(3, "квадрат флажка на линии подписи");
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task WeighDialog_QuickWeights_LargeTouchTargets()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dialog = new WeighedProductDialog("Говядина", "650,00 сом", null);
        try
        {
            using var _ = UiShot.Render(dialog);
            var row = UiDrive.Find<Grid>(dialog, "QuickWeightRow");
            var buttons = row.Children.OfType<Button>().ToList();
            buttons.Should().HaveCount(5);
            var body = Application.Current!.FindResource("NurFontBody") is double b ? b : 14;
            buttons.Should().OnlyContain(x => x.Bounds.Height >= 44, "кнопки быстрых весов — сенсорная цель");
            buttons.Should().OnlyContain(x => x.FontSize > body, "быстрые веса крупнее основного текста (главный экран мясного отдела)");
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }
}
