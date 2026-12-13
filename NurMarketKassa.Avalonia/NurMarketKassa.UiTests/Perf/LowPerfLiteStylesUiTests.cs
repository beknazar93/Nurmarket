using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Perf;

/// <summary>2026-12-12 (Sunmi T2 Mini медленный): в режиме слабого устройства у кнопок и полей ввода нет плавных переходов (LowPerformanceLive.SyncLiteStyles) —
/// фокус поля и нажатие кнопки меняют вид одним кадром, а не серией кадров по 60 в секунду. Тест считает, сколько РАЗНЫХ видов кадра прошло за ~0,8 с после
/// фокуса поля и после нажатия кнопки: с переходами — десятки, без — один-два.</summary>
[Collection("UiScenarios")]
public sealed class LowPerfLiteStylesUiTests : IDisposable
{
    public LowPerfLiteStylesUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        LowPerformanceLive.SyncLiteStyles(false);
        UserPreferences.Instance.LowPerformanceMode = false;
    }

    private static string Look(TextBox box, Button button)
    {
        var border = box.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_BorderElement");
        var brush = (border?.BorderBrush as ISolidColorBrush)?.Color.ToString() ?? "-";
        var back = (border?.Background as ISolidColorBrush)?.Color.ToString() ?? "-";
        return $"{brush}|{back}|{button.RenderTransform?.ToString()}|{(button.RenderTransform as ITransform)?.Value}";
    }

    /// <summary>Сколько разных видов кадра прошло за ~0,9 с после фокуса поля и нажатия кнопки.</summary>
    private static int DistinctLooks(bool lite)
    {
        UserPreferences.Instance.LowPerformanceMode = lite;
        LowPerformanceLive.SyncLiteStyles(lite);
        var box = new TextBox { Width = 200 };
        var button = new Button { Content = "OK", Width = 100 };
        var panel = new StackPanel { Children = { box, button } };
        var window = new Window { Width = 400, Height = 300, Content = panel };
        window.Show();
        for (var i = 0; i < 6; i++) { Thread.Sleep(20); UiShot.Pump(); }
        var seen = new HashSet<string> { Look(box, button) };
        box.Focus();
        ((Avalonia.Controls.IPseudoClasses)button.Classes).Set(":pressed", true);
        for (var i = 0; i < 60; i++)
        {
            Thread.Sleep(15);
            UiShot.Pump();
            seen.Add(Look(box, button));
        }
        window.Close();
        UiShot.Pump();
        return seen.Count;
    }

    [AvaloniaFact]
    public void LiteStyles_RemoveButtonAndFieldTransitions()
    {
        var normal = DistinctLooks(false);
        var lite = DistinctLooks(true);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "nurmarket-tests", "kassa-cost.txt"), $"LiteStyles: разных кадров после фокуса поля и нажатия кнопки — обычный {normal}, слабое устройство {lite}{Environment.NewLine}");
        normal.Should().BeGreaterThan(5, "в обычном режиме фокус и нажатие идут плавным переходом — много промежуточных кадров");
        lite.Should().BeLessThanOrEqualTo(3, "в режиме слабого устройства вид меняется сразу");
        LowPerformanceLive.LiteStylesApplied.Should().BeTrue();
        LowPerformanceLive.SyncLiteStyles(false);
        LowPerformanceLive.LiteStylesApplied.Should().BeFalse("при выключении режима стиль снимается");
    }
}
