using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Basket;

/// <summary>2026-11-29 (жалоба «товар долго лежит в корзине — в редких случаях трудно удалить»): команда удаления строки ОДНА на все строки и занята, пока открыто окно причины
/// удаления / кода доступа. Нажатие «удалить» в это время молча пропадало. Теперь кассир видит подсказку, а в журнал пишется строка [CART]; после закрытия окна команда свободна.</summary>
[Collection("Wave5Database")]
public sealed class CartLineRemoveBusyTests
{
    [Fact]
    public async Task RemoveCommand_WhileReasonWindowIsOpen_IsBusy_AndTheNextClickGetsAMessageInsteadOfSilence()
    {
        using var h = new BasketVmHarness();
        var prefs = UserPreferences.Instance;
        var (savedAsk, savedThreshold) = (prefs.AskCartRemovalReason, prefs.CartRemovalReasonThreshold);
        prefs.AskCartRemovalReason = true;
        prefs.CartRemovalReasonThreshold = 0;
        var window = new TaskCompletionSource<CartRemovalReasonAnswer?>();
        h.Vm.AskRemovalReason = _ => window.Task; // окно «Убрать из чека?» открыто и ещё не закрыто
        try
        {
            h.AddProduct("p1", "Хлеб", 50);
            h.AddProduct("p2", "Молоко", 120);
            var lines = h.Vm.Lines.ToList();
            lines.Should().HaveCount(2);

            h.Vm.RemoveLineCommand.Execute(lines[0]);
            h.Vm.RemoveLineCommand.CanExecute(lines[1]).Should().BeFalse("команда удаления одна на все строки и занята, пока открыто окно причины");

            lines[1].RemoveBusyNotice.Should().NotBeNull("у каждой строки есть обработчик «команда занята»");
            h.Vm.CartMessage = "";
            lines[1].RemoveBusyNotice!();
            h.Vm.CartMessage.Should().Contain("Удаление занято", "кассир видит, что нужно сделать, а не молчание");

            window.SetResult(null); // окно закрыли («Оставить»)
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!h.Vm.RemoveLineCommand.CanExecute(lines[1]) && DateTime.UtcNow < until)
                await Task.Delay(20);
            h.Vm.RemoveLineCommand.CanExecute(lines[1]).Should().BeTrue("после закрытия окна команда свободна");
            h.Cart.Items.Should().HaveCount(2, "«Оставить» — строки на месте");
        }
        finally
        {
            window.TrySetResult(null);
            prefs.AskCartRemovalReason = savedAsk;
            prefs.CartRemovalReasonThreshold = savedThreshold;
        }
    }

    [Fact]
    public void BusyNotice_InAllFiveLanguages_IsFilledIn()
    {
        using var h = new BasketVmHarness();
        h.AddProduct("p1", "Хлеб", 50);
        var line = h.Vm.Lines.Single();
        var saved = UserPreferences.Instance.Language;
        try
        {
            var seen = new HashSet<string>();
            foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = language;
                h.Vm.CartMessage = "";
                line.RemoveBusyNotice!();
                h.Vm.CartMessage.Should().NotBeNullOrWhiteSpace();
                seen.Add(h.Vm.CartMessage).Should().BeTrue($"текст на {language} отличается от других языков");
            }
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }
}
