using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using NurMarketKassa.Ui.Shared;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-18 (волна 2 аудита, удобство): в окне оплаты редкий способ «В долг» свёрнут под кнопку «Ещё»; на виду — Наличные, Безналичные, Смешанная.
/// Выбранный «В долг» всегда виден (кнопкой, F3 или стрелками), клавиши F1–F4 и стрелки работают как раньше. Раскладка — 1024×600 и 1366×768, пять языков.</summary>
[Collection("UiScenarios")]
public sealed class PaymentMoreMethodsUiTests
{
    private sealed class Display : ICustomerDisplayService
    {
        public void Show() { }
        public void Hide() { }
        public void UpdateCart(CustomerDisplayCartSnapshot snapshot) { }
        public void SetPaymentStatus(CustomerDisplayPaymentStatus status, string? message = null) { }
        public void SetSelectedBankQrPath(string? qrPath) { }
        public bool ShowsPaymentQrToCustomer => false;
    }

    private sealed class Rig : IDisposable
    {
        public Window Owner = null!;
        public CheckoutDialog Dialog = null!;
        public CheckoutViewModel Vm = null!;

        public static async Task<Rig> OpenAsync(int width, int height, AppLanguage lang, bool withClient = false)
        {
            await TestHost.WarmAsync();
            UiShot.Setup(UiTheme.Light, lang);
            var rig = new Rig();
            rig.Vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { Subtotal = 1234.56, TotalDue = 1234.56, LineCount = 3 }, "", "", null, new Display())
            { IsPrintReceiptEnabled = false };
            // 2026-12-19 (аудит 19.12, п. 5): покупатель выбран в чеке ещё до открытия окна (скан QR клиента) — ряд «Ещё» раскрыт сразу.
            if (withClient)
                rig.Vm.PreselectClient(new ClientOption { Id = "c1", DisplayName = "Асан · +996555000111", Name = "Асан", Phone = "+996555000111" });
            rig.Owner = new Window { Width = width, Height = height };
            rig.Owner.Show();
            UiShot.Settle(2);
            rig.Dialog = new CheckoutDialog(rig.Vm, TestHost.Services.GetRequiredService<IDialogService>());
            rig.Dialog.DockTo(rig.Owner);
            _ = rig.Dialog.ShowDialog<bool?>(rig.Owner);
            rig.Dialog.Activate();
            UiShot.Settle(6);
            return rig;
        }

        public Button More => UiDrive.Find<Button>(Dialog, "PayMoreButton");
        public RadioButton Debt => UiDrive.Find<RadioButton>(Dialog, "PayDebtOption");
        public RadioButton Cash => UiDrive.Find<RadioButton>(Dialog, "PayCashOption");
        public RadioButton Transfer => UiDrive.Find<RadioButton>(Dialog, "PayTransferOption");
        public RadioButton Mixed => UiDrive.Find<RadioButton>(Dialog, "PayMixedOption");

        public void Key_(PhysicalKey key)
        {
            Dialog.KeyPressQwerty(key, RawInputModifiers.None);
            UiShot.Pump();
            Dialog.KeyReleaseQwerty(key, RawInputModifiers.None);
            UiShot.Pump();
        }

        public void Dispose()
        {
            Dialog.Close();
            Owner.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Debt_IsUnderMore_Collapsed_ThenOpenedByButton_AndStaysVisibleWhenSelected()
    {
        using var rig = await Rig.OpenAsync(1366, 768, AppLanguage.Russian);
        rig.Cash.IsEffectivelyVisible.Should().BeTrue();
        rig.Transfer.IsEffectivelyVisible.Should().BeTrue();
        rig.Mixed.IsEffectivelyVisible.Should().BeTrue();
        rig.More.IsEffectivelyVisible.Should().BeTrue();
        rig.Debt.IsEffectivelyVisible.Should().BeFalse("«В долг» — редкий способ, свёрнут под «Ещё»");

        UiDrive.Click(rig.Dialog, rig.More);
        UiShot.Settle(3, 15);
        rig.Debt.IsEffectivelyVisible.Should().BeTrue("«Ещё» раскрывает ряд");
        rig.More.Classes.Should().Contain("open");

        UiDrive.Click(rig.Dialog, rig.Debt);
        UiShot.Settle(3, 15);
        rig.Vm.IsDebt.Should().BeTrue();
        rig.Debt.IsChecked.Should().BeTrue("выбранный способ из «Ещё» виден как выбранный");

        // «Ещё» при выбранном «В долг» ряд не прячет — выбранный способ всегда на виду.
        UiDrive.Click(rig.Dialog, rig.More);
        UiShot.Settle(3, 15);
        rig.Debt.IsEffectivelyVisible.Should().BeTrue();
        rig.Vm.IsDebt.Should().BeTrue();

        // Ушли на «Наличные» — ряд закрывается (его не раскрывали кнопкой повторно, а «Ещё» нажали дважды: открыто-закрыто).
        UiDrive.Click(rig.Dialog, rig.Cash);
        UiShot.Settle(3, 15);
        rig.Vm.IsCash.Should().BeTrue();
        rig.Debt.IsEffectivelyVisible.Should().BeFalse();
        rig.More.Classes.Should().NotContain("open");
    }

    /// <summary>2026-12-19 (аудит 19.12, п. 5): покупатель уже выбран в чеке — «В долг» нужна именно с клиентом, ряд «Ещё» раскрыт сразу (без клика); кнопкой его можно свернуть. Без клиента — свёрнут (см. тест выше).</summary>
    [AvaloniaFact]
    public async Task Debt_IsVisibleImmediately_WhenClientIsAlreadySelected_AndMoreCanStillCollapseIt()
    {
        using var rig = await Rig.OpenAsync(1366, 768, AppLanguage.Russian, withClient: true);
        rig.Vm.HasSelectedClient.Should().BeTrue();
        rig.Debt.IsEffectivelyVisible.Should().BeTrue("клиент выбран — «В долг» на виду сразу, без «Ещё»");
        rig.More.Classes.Should().Contain("open");
        rig.Cash.IsEffectivelyVisible.Should().BeTrue();
        rig.Transfer.IsEffectivelyVisible.Should().BeTrue();
        rig.Mixed.IsEffectivelyVisible.Should().BeTrue();

        UiDrive.Click(rig.Dialog, rig.More);
        UiShot.Settle(3, 15);
        rig.Debt.IsEffectivelyVisible.Should().BeFalse("кассир сам свернул ряд кнопкой «Ещё»");
    }

    /// <summary>2026-12-19: клиента выбрали уже в открытом окне (поиск клиента) — ряд раскрывается сам; клиента убрали — сворачивается обратно (выбран не «В долг»).</summary>
    [AvaloniaFact]
    public async Task Debt_RowOpensWhenClientGetsSelected_AndClosesWhenClientIsCleared()
    {
        using var rig = await Rig.OpenAsync(1366, 768, AppLanguage.Russian);
        rig.Debt.IsEffectivelyVisible.Should().BeFalse("клиента нет — как раньше, свёрнуто");

        rig.Vm.PreselectClient(new ClientOption { Id = "c2", DisplayName = "Бек · +996555000222", Name = "Бек", Phone = "+996555000222" });
        UiShot.Settle(3, 15);
        rig.Debt.IsEffectivelyVisible.Should().BeTrue("клиент выбран — ряд «Ещё» раскрылся");

        rig.Vm.ClearClientCommand.Execute(null);
        UiShot.Settle(3, 15);
        rig.Vm.HasSelectedClient.Should().BeFalse();
        rig.Debt.IsEffectivelyVisible.Should().BeFalse("клиента убрали, «В долг» не выбран — ряд свернулся");
    }

    [AvaloniaFact]
    public async Task HotKeys_F1toF4_AndArrows_WorkAsBefore_F3OpensDebtRow()
    {
        using var rig = await Rig.OpenAsync(1366, 768, AppLanguage.Russian);
        rig.Key_(PhysicalKey.F2);
        rig.Vm.IsTransfer.Should().BeTrue("F2 — безналичные");
        rig.Key_(PhysicalKey.F3);
        rig.Vm.IsDebt.Should().BeTrue("F3 — «В долг», хотя он под «Ещё»");
        rig.Debt.IsEffectivelyVisible.Should().BeTrue("выбранный по F3 способ сразу виден");
        rig.Key_(PhysicalKey.F4);
        rig.Vm.IsMixed.Should().BeTrue("F4 — смешанная");
        rig.Key_(PhysicalKey.F1);
        rig.Vm.IsCash.Should().BeTrue("F1 — наличные");

        // Стрелки идут в прежнем порядке: Наличные → Безналичные → В долг → Смешанная.
        rig.Transfer.Focus(NavigationMethod.Directional);
        UiShot.Pump();
        rig.Key_(PhysicalKey.ArrowRight);
        rig.Vm.IsTransfer.Should().BeTrue("от «Наличных» стрелка вправо — «Безналичные»");
        rig.Key_(PhysicalKey.ArrowRight);
        rig.Vm.IsDebt.Should().BeTrue();
        rig.Key_(PhysicalKey.ArrowRight);
        rig.Vm.IsMixed.Should().BeTrue();
        rig.Key_(PhysicalKey.ArrowLeft);
        rig.Vm.IsDebt.Should().BeTrue();
    }

    public static IEnumerable<object[]> Layouts()
    {
        foreach (var (w, h) in new[] { (1024, 640), (1366, 768) })
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
                yield return new object[] { w, h, lang };
    }

    [AvaloniaTheory]
    [MemberData(nameof(Layouts))]
    public async Task Layout_MethodTilesAndMoreRow_NoOverlap_NotClipped_Targets44(int width, int height, AppLanguage lang)
    {
        using var rig = await Rig.OpenAsync(width, height, lang);
        var tag = $"{width}x{height} {lang}";
        var code = lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };
        var scroll = UiDrive.Find<ScrollViewer>(rig.Dialog, "ContentScroll");
        Rect In(Control c) => new Rect(c.Bounds.Size).TransformToAABB(c.TransformToVisual(scroll)!.Value);

        void Check(string scope, params Control[] controls)
        {
            foreach (var c in controls)
            {
                var r = In(c);
                r.Height.Should().BeGreaterThanOrEqualTo(43.5, $"цель касания по высоте {scope} {tag}");
                r.Left.Should().BeGreaterThanOrEqualTo(-0.5, $"{scope} не за левым краем {tag}");
                r.Right.Should().BeLessThanOrEqualTo(scroll.Bounds.Width + 0.5, $"{scope} не за правым краем {tag}");
            }
            for (var i = 0; i < controls.Length; i++)
                for (var j = i + 1; j < controls.Length; j++)
                {
                    var inter = In(controls[i]).Intersect(In(controls[j]));
                    (inter.Width > 0.5 && inter.Height > 0.5).Should().BeFalse($"плитки {i} и {j} не налезают ({scope} {tag})");
                }
            FormFieldsOverlapUiTests.FindViolations(rig.Dialog, scope).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{tag}: поля и подписи не налезают ({scope})");
            OverlapProbe.Find(rig.Dialog).Should().BeEmpty($"{tag}: ничего не перекрывается ({scope})");
            TextClipChecker.Find(rig.Dialog, scope, code).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{tag}: текст не обрезан ({scope})");
        }

        Check("pay-methods-collapsed", rig.Cash, rig.Transfer, rig.Mixed, rig.More);

        UiDrive.Click(rig.Dialog, rig.More);
        UiShot.Settle(4, 15);
        Check("pay-methods-open", rig.Cash, rig.Transfer, rig.Mixed, rig.More, rig.Debt);

        UiDrive.Click(rig.Dialog, rig.Debt);
        UiShot.Settle(6, 15);
        rig.Vm.IsDebt.Should().BeTrue(tag);
        Check("pay-methods-debt-selected", rig.Cash, rig.Transfer, rig.Mixed, rig.More, rig.Debt);
    }
}
