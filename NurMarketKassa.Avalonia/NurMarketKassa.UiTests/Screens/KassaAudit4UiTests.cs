using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-23 (независимый аудит кассы №4): окно PIN после трёх неверных попыток не закрывается молча (п. 10, У-2);
/// «Поштучно» принимает только целые штуки (п. 5, Б-5).</summary>
[Collection("UiScenarios")]
public sealed class KassaAudit4UiTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static TextBlock Block(Window w, string name) => w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == name);

    private static void Confirm(PasswordPromptDialog d, string pin)
    {
        d.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PasswordBox").Text = pin;
        typeof(PasswordPromptDialog).GetMethod("TryConfirm", Any)!.Invoke(d, null);
        UiShot.Settle(3, 20);
    }

    [AvaloniaFact]
    public async Task OwnerPin_ThreeWrong_SaysAttemptsAreOver_AndWaitsForCancel()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var calls = 0;
        var dialog = new PasswordPromptDialog("PIN владельца", "Введите PIN владельца.", _ => false);
        typeof(PasswordPromptDialog).GetMethod("UseServerCheck", Any)!.Invoke(dialog,
            [(Func<string, Task<CodeCheckReply>>)(_ => { calls++; return Task.FromResult(new CodeCheckReply(false, "Неверный PIN.", true)); }), 3]);
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        UiShot.Pump();
        var shown = dialog.ShowDialog<bool?>(owner);
        try
        {
            UiShot.Settle(4, 20);
            Confirm(dialog, "1111");
            Confirm(dialog, "2222");
            dialog.IsVisible.Should().BeTrue("две ошибки — можно ввести ещё раз");
            Confirm(dialog, "3333");
            calls.Should().Be(3);
            dialog.IsVisible.Should().BeTrue("после третьей ошибки окно не закрывается молча");
            Block(dialog, "ErrorText").IsVisible.Should().BeTrue();
            Block(dialog, "ErrorText").Text.Should().Contain("Попытки закончились");
            UiDrive.Find<Button>(dialog, "ConfirmButton").IsEnabled.Should().BeFalse("четвёртой попытки нет");
            Confirm(dialog, "4444");
            calls.Should().Be(3, "после трёх ошибок PIN на сервер больше не уходит");

            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "CancelButton"));
            UiShot.Settle(4, 20);
            dialog.IsVisible.Should().BeFalse();
            (await shown).Should().NotBe(true, "PIN не принят");
        }
        finally
        {
            try { dialog.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task PieceMode_FractionalPieces_AreRefused_WholeAreAccepted()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var pack = new ProductPackageOption { Id = "pk-a4-" + Guid.NewGuid().ToString("N")[..6], QuantityInPackage = 20, PieceUnitPrice = 15 };
        var dialog = new PackageChoiceDialog("Сигареты", "300.00 сом", 5, pack);
        var owner = new Window { Width = 1024, Height = 600 };
        owner.Show();
        UiShot.Pump();
        var shown = dialog.ShowDialog<bool?>(owner);
        try
        {
            UiShot.Settle(4, 20);
            dialog.GetVisualDescendants().OfType<RadioButton>().First(r => r.Name == "PieceOption").IsChecked = true;
            UiShot.Settle(2, 20);
            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "NextButton"));
            UiShot.Settle(3, 20);
            dialog.IsPieceMode.Should().BeTrue();

            dialog.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "QuantityBox").Text = "2,5";
            UiShot.Settle(2, 20);
            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "OkButton"));
            UiShot.Settle(3, 20);
            dialog.IsVisible.Should().BeTrue("2,5 штуки не принимаются — в чек ушло бы 2, а на экране 37,50");
            Block(dialog, "QuantityErrorText").IsVisible.Should().BeTrue();
            Block(dialog, "QuantityErrorText").Text.Should().Contain("целое");

            dialog.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "QuantityBox").Text = "3";
            UiShot.Settle(2, 20);
            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "OkButton"));
            UiShot.Settle(4, 20);
            (await shown).Should().Be(true);
            dialog.Quantity.Should().Be(3);
        }
        finally
        {
            try { dialog.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }
}
