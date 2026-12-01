using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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

/// <summary>2026-12-01 (владелец: «при взятии в долг клиент может дать переводом и наличным — добавь выбор при частичной оплате»): в окне оплаты «В долг» выбор «Наличные / Безнал» для внесённой
/// суммы виден без настроек, по умолчанию «Наличные», переключается; подписи и поля не обрезаются и не налезают друг на друга (1024×600 и 1366×768, ru/ky/uz).</summary>
[Collection("UiScenarios")]
public sealed class DebtPrepaymentChoiceUiTests
{
    public static IEnumerable<object[]> Cases() =>
        new (int W, int H, AppLanguage L)[]
        {
            (1024, 600, AppLanguage.Russian), (1024, 600, AppLanguage.Kyrgyz), (1024, 600, AppLanguage.Uzbek),
            (1366, 768, AppLanguage.Russian), (1366, 768, AppLanguage.Kyrgyz), (1366, 768, AppLanguage.Uzbek),
        }.Select(c => new object[] { c.W, c.H, c.L });

    private sealed class Display : ICustomerDisplayService
    {
        public void Show() { }
        public void Hide() { }
        public void UpdateCart(CustomerDisplayCartSnapshot snapshot) { }
        public void SetPaymentStatus(CustomerDisplayPaymentStatus status, string? message = null) { }
        public void SetSelectedBankQrPath(string? qrPath) { }
        public bool ShowsPaymentQrToCustomer => false;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task DebtMode_ShowsCashOrNonCashChoice_DefaultCash_NoClipOrOverlap(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var savedChoice = UserPreferences.Instance.DebtPrepaymentChooseMethod;
        var tag = $"{width}x{height} {lang}";
        Window? owner = null;
        CheckoutDialog? dialog = null;
        try
        {
            UserPreferences.Instance.DebtPrepaymentChooseMethod = false; // прежняя настройка ничего не решает
            var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { Subtotal = 1234.56, TotalDue = 1234.56, LineCount = 3 }, "", "", null, new Display());
            vm.IsPrintReceiptEnabled = false;
            owner = new Window { Width = width, Height = height };
            owner.Show();
            UiShot.Settle(2);
            dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
            dialog.DockTo(owner);
            _ = dialog.ShowDialog<bool?>(owner);
            UiShot.Settle(3);
            vm.PreselectClient(new ClientOption { Id = "c1", DisplayName = "Асан · +996555000111", Name = "Асан", Phone = "+996555000111" });
            vm.IsDebt = true;
            vm.DebtCashReceived = "300";
            UiShot.Settle(8);

            var radios = dialog.GetVisualDescendants().OfType<RadioButton>().Where(r => r.GroupName == "DebtPrepay").ToList();
            radios.Should().HaveCount(2, $"{tag}: два способа предоплаты");
            radios.Should().OnlyContain(r => r.IsEffectivelyVisible, $"{tag}: выбор виден без настроек");
            radios.Count(r => r.IsChecked == true).Should().Be(1, tag);
            radios[0].IsChecked.Should().BeTrue($"{tag}: по умолчанию — «Наличные» (первый)");
            vm.IsDebtPrepaymentCash.Should().BeTrue(tag);

            radios[1].IsChecked = true;
            UiShot.Settle(4);
            vm.IsDebtPrepaymentNonCash.Should().BeTrue($"{tag}: выбор «Безнал» доходит до модели");
            vm.NonCashReceivedForApi.Should().Be("300.00", tag);

            TextClipChecker.Find(dialog, "debt-prepay-choice", lang == AppLanguage.Kyrgyz ? "ky" : lang == AppLanguage.Uzbek ? "uz" : "ru")
                .Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{tag}: текст не обрезан");
            FormFieldsOverlapUiTests.FindViolations(dialog, "debt-prepay-choice").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{tag}: поля и подписи не налезают");
        }
        finally
        {
            dialog?.Close();
            owner?.Close();
            UiShot.Pump();
            UserPreferences.Instance.DebtPrepaymentChooseMethod = savedChoice;
        }
    }
}
