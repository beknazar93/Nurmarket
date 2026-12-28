using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-22 (аудит №2, адаптивность): окно оплаты на экране 1024×600 (рабочая область 1024×560) — без плашки и с плашкой «к оплате другая сумма» (итог сервера),
/// ru и ky. Окно целиком в рабочей области, кнопки подвала видны, поля и подписи не налезают, текст не обрезан; плюс эталон-снимок.
/// Создать эталоны: test-safe.ps1 -Phase ui -UpdateSnapshots -Filter "FullyQualifiedName~Checkout600UiTests".</summary>
[Collection("UiScenarios")]
public sealed class Checkout600UiTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var lang in UiShot.Languages)
        foreach (var serverTotal in new[] { false, true })
            yield return [lang, serverTotal];
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Checkout_1024x600_FitsAndNothingOverlaps_MatchesBaseline(AppLanguage lang, bool serverTotal)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(UiTheme.Light, lang);
        var code = lang == AppLanguage.Kyrgyz ? "ky" : "ru";
        var name = $"checkout-{(serverTotal ? "servertotal" : "plain")}-light-{code}-1024x600";
        var working = new Size(1024, 560); // экран 1024×600 без панели задач
        ModalShell.WorkingAreaForTests = working;
        var owner = new Window { Width = working.Width, Height = working.Height };
        owner.Show();
        UiShot.Pump();
        CheckoutDialog? dialog = null;
        try
        {
            var cartJson = CartJson([("Хлеб «Бородинский» нарезной", 3, 45, 0), ("Стиральный порошок 3 кг", 1, 1250, 0), ("Молоко 3,2 % 1 л", 2, 89, 0)]);
            var totals = CartTotalsCalculator.Calculate(JsonDocument.Parse(cartJson).RootElement);
            var vm = new CheckoutViewModel(totals, "", "") { IsPrintReceiptEnabled = false };
            if (serverTotal)
            {
                // как BasketPanelViewModel: сервер насчитал на 13 сом меньше (акция) — окно по его сумме и плашка с обеими суммами
                var st = totals.TotalDue - 13;
                vm.ServerTotalNotice = BasketPanelViewModel.ServerTotalNotice(totals.TotalDue, st);
                vm.UseServerTotal(st);
            }
            dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
            dialog.DockTo(owner);
            dialog.Show(owner);
            UiShot.Settle(8, 40);
            typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit")!
                .GetMethod("OnWindowOpened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [dialog]);
            UiShot.Settle(10, 40);
            // 2026-12-28: цвет рамки поля ввода переходит плавно (BrushTransition 0,55 с, AppControlStyles), а в Headless переход идёт по кадрам и к снимку не всегда успевает:
            // рамка выходила то темнее, то светлее (0,4–0,75 % расхождения только в полном прогоне). Переходы у рамок выключаем — снимается конечный вид.
            foreach (var frame in dialog.GetVisualDescendants().OfType<Border>().Where(x => x.Name == "PART_BorderElement"))
                frame.Transitions = null;
            dialog.FocusManager?.ClearFocus(); // каретка и выделение суммы «Получено» не должны попадать в снимок
            dialog.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "CashReceivedBox")?.ClearSelection();
            UiShot.Settle(6, 40);

            if (serverTotal)
            {
                vm.HasPriceChangeNotice.Should().BeTrue($"{name}: плашка видна");
                vm.PriceChangeNotice.Should().NotContainEquivalentOf("сервер", "кассиру — без слова «сервер»");
                dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == vm.PriceChangeNotice).Should().BeTrue($"{name}: плашка на экране");
            }
            dialog.Bounds.Height.Should().BeLessThanOrEqualTo(working.Height + 1, $"{name}: окно в рабочей области по высоте");
            dialog.Bounds.Width.Should().BeLessThanOrEqualTo(working.Width + 1, $"{name}: окно в рабочей области по ширине");
            foreach (var b in dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && (b.Classes.Contains("foot-pay") || b.Classes.Contains("foot-cancel"))))
            {
                var r = new Rect(b.Bounds.Size).TransformToAABB(b.TransformToVisual(dialog)!.Value);
                (r.Bottom <= dialog.Bounds.Height + 0.5 && r.Right <= dialog.Bounds.Width + 0.5 && r.Top >= -0.5 && r.Left >= -0.5).Should().BeTrue($"{name}: кнопка подвала в окне: {r}");
            }
            FormFieldsOverlapUiTests.FindViolations(dialog, name).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{name}: поля и подписи не налезают");
            OverlapProbe.Find(dialog).Should().BeEmpty($"{name}: ничего не перекрывается");
            TextClipChecker.Find(dialog, name, code).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{name}: текст не обрезан");

            var problem = UiShot.Shoot(dialog, name);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            try { dialog?.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-24 (аудит №8, п. 3): сумма сервера ВЫШЕ кассовой — справа на плашке «Да, взять X»; на 1024×600 плашка не выше двух строк,
    /// кнопка видна, ничего не налезает и не обрезано; «Оплатить» недоступна до нажатия, после — доступна. Снимок для глаз: %TEMP%\nurmarket-tests\audit8.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Langs))]
    public async Task Checkout_1024x600_HigherServerTotal_ConfirmFits(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(UiTheme.Light, lang);
        var name = $"checkout-serverhigher-{lang}-1024x600";
        var working = new Size(1024, 560);
        ModalShell.WorkingAreaForTests = working;
        var owner = new Window { Width = working.Width, Height = working.Height };
        owner.Show();
        UiShot.Pump();
        CheckoutDialog? dialog = null;
        try
        {
            var cartJson = CartJson([("Хлеб «Бородинский» нарезной", 3, 45, 0), ("Стиральный порошок 3 кг", 1, 1250, 0), ("Молоко 3,2 % 1 л", 2, 89, 0)]);
            var totals = CartTotalsCalculator.Calculate(JsonDocument.Parse(cartJson).RootElement);
            var vm = new CheckoutViewModel(totals, "", "") { IsPrintReceiptEnabled = false, PriceChangeNotice = "Цена изменилась: Молоко 3,2 % 1 л — 89 → 92. Чек обновлён." };
            var st = totals.TotalDue + 13;
            vm.ServerTotalNotice = BasketPanelViewModel.ServerTotalNotice(totals.TotalDue, st);
            vm.UseServerTotal(st);
            dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
            dialog.DockTo(owner);
            dialog.Show(owner);
            UiShot.Settle(8, 40);
            typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit")!
                .GetMethod("OnWindowOpened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [dialog]);
            UiShot.Settle(10, 40);
            dialog.FocusManager?.ClearFocus();
            UiShot.Settle(6, 40);
            var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "audit8");
            Directory.CreateDirectory(dir);
            using (var shot = UiShot.Render(dialog))
            using (var image = SkiaSharp.SKImage.FromBitmap(shot))
            using (var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90))
                File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());

            vm.NeedsServerTotalConfirm.Should().BeTrue();
            vm.CanPay.Should().BeFalse($"{name}: без подтверждения оплата недоступна");
            var confirm = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && Equals(b.Content, vm.ServerTotalConfirmText));
            var notice = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == vm.PriceChangeNotice);
            notice.Bounds.Height.Should().BeLessThanOrEqualTo(notice.FontSize * 2 * 1.45 + 1, $"{name}: плашка не выше двух строк");
            confirm.Bounds.Height.Should().BeGreaterThanOrEqualTo(40, $"{name}: кнопка под палец");
            dialog.Bounds.Height.Should().BeLessThanOrEqualTo(working.Height + 1, $"{name}: окно в рабочей области");
            OverlapProbe.Find(dialog).Should().BeEmpty($"{name}: ничего не перекрывается");
            TextClipChecker.Find(dialog, name, lang == AppLanguage.Kyrgyz ? "ky" : "ru").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{name}: текст не обрезан");

            confirm.Command!.Execute(null);
            UiShot.Settle(4, 40);
            vm.CanPay.Should().BeTrue($"{name}: после «Да, взять» оплата доступна");
            confirm.IsEffectivelyVisible.Should().BeFalse("кнопка подтверждения пропала");
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            try { dialog?.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Langs() => UiShot.Languages.Select(l => new object[] { l });
}
