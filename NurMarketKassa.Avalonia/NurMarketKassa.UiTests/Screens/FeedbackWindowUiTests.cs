using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 7): «Сообщить об ошибке / предложить функцию» — вход в окне «Тех. поддержка», предпросмотр всего текста,
/// копирование и WhatsApp только по кнопке (в тестах подменены), обращения в журнал поддержки не создаются.</summary>
[Collection("UiScenarios")]
public sealed class FeedbackWindowUiTests : IDisposable
{
    public FeedbackWindowUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose() => ModalShell.WorkingAreaForTests = null;

    private static void Press(Window w, string name)
    {
        UiDrive.Find<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(6, 20);
    }

    [AvaloniaFact]
    public async Task Preview_copy_and_whatsapp_use_exactly_the_shown_text()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var requestsBefore = SupportRequestJournal.Load().Count;
        var window = new FeedbackWindow();
        var opened = new List<string>();
        var copied = new List<string>();
        window.OpenOverride = url => { opened.Add(url); return true; };
        window.CopyOverride = text => { copied.Add(text); return Task.CompletedTask; };
        try
        {
            using var _ = UiShot.Render(window);
            UiShot.Settle(6, 20);

            Press(window, "FeedbackWhatsApp");
            opened.Should().BeEmpty("пустое описание не отправляем");
            string.Join("|", UiDrive.AllText(window)).Should().Contain("Напишите хотя бы одну фразу");

            UiDrive.Find<TextBox>(window, "FeedbackDescription").Text = "Не печатается чек, телефон покупателя +996 555 123 456";
            UiShot.Settle(6, 20);
            var preview = UiDrive.Find<TextBlock>(window, "FeedbackPreview").Text!;
            preview.Should().Contain("Не печатается чек").And.Contain("Сфера:").And.Contain("Сообщение об ошибке").And.NotContain("555 123");

            UiDrive.Find<RadioButton>(window, "FeedbackIdea").IsChecked = true;
            UiShot.Settle(6, 20);
            preview = UiDrive.Find<TextBlock>(window, "FeedbackPreview").Text!;
            preview.Should().Contain("Предложение");

            opened.Should().BeEmpty("без нажатия кнопки ничего не открывается");
            Press(window, "FeedbackCopy");
            copied.Should().Equal(preview);
            Press(window, "FeedbackWhatsApp");
            opened.Should().ContainSingle();
            Uri.UnescapeDataString(opened[0].Split("?text=")[1]).Should().Be(preview);
            SupportRequestJournal.Load().Count.Should().Be(requestsBefore, "окно само ничего не отправляет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Support_window_has_the_entry_button()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new RemoteSupportWindow();
        try
        {
            using var _ = UiShot.Render(window);
            UiShot.Settle(6, 20);
            UiDrive.Find<Button>(window, "FeedbackEntryButton").IsEffectivelyVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Feedback_window_fits_and_nothing_overlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new FeedbackWindow(), "feedback", theme, lang, new UiSize(w, h), after: window =>
        {
            UiDrive.Find<TextBox>(window, "FeedbackDescription").Text = string.Join(" ", Enumerable.Repeat("Не печатается чек после оплаты.", 6));
            return Task.CompletedTask;
        });
    }
}
