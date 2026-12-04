using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 3): программа владельца — «☆ Избранное и недавние» под пунктами меню: пока не открыто, пункты на прежних местах;
/// открытые разделы попадают в «Недавние», звёздочка переносит в «Избранное» и запоминается; поиск раздела (был раньше) работает и из этого списка.</summary>
[Collection("UiScenarios")]
public sealed class OwnerNavFavoritesUiTests : IDisposable
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string? _favorites;
    private readonly string? _recent;

    public OwnerNavFavoritesUiTests()
    {
        TestHost.Ensure();
        _favorites = UserPreferences.Instance.OwnerNavFavorites;
        _recent = UserPreferences.Instance.OwnerNavRecent;
        UserPreferences.Instance.OwnerNavFavorites = null;
        UserPreferences.Instance.OwnerNavRecent = null;
    }

    public void Dispose()
    {
        UserPreferences.Instance.OwnerNavFavorites = _favorites;
        UserPreferences.Instance.OwnerNavRecent = _recent;
        UserPreferences.Instance.SaveToDisk();
    }

    private static Dictionary<string, Button> NavButtons(OwnerShellWindow shell) =>
        (Dictionary<string, Button>)typeof(OwnerShellWindow).GetField("_navButtons", Flags)!.GetValue(shell)!;

    private static void OpenColumn(OwnerShellWindow shell, string group)
    {
        typeof(OwnerShellWindow).GetMethod("SelectNavGroup", Flags)!.Invoke(shell, [group]);
        UiShot.Settle(4, 30);
    }

    private static void Press(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(6, 40);
    }

    private static Button Toggle(OwnerShellWindow shell) => shell.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NavFavoritesToggle");

    private static StackPanel? Panel(OwnerShellWindow shell) => shell.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(p => p.Name == "NavFavoritesPanel");

    private static List<string> Rows(OwnerShellWindow shell) =>
        Panel(shell)?.GetVisualDescendants().OfType<Button>().Select(b => b.Tag as string).Where(t => t is not null).Select(t => t!).ToList() ?? [];

    private static Button Row(OwnerShellWindow shell, string tag) => Panel(shell)!.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, tag));

    [AvaloniaFact]
    public async Task Recent_AndFavorites_AreCollected_Remembered_AndOpenSections()
    {
        await TestHost.WarmAsync();
        UiFake.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var shell = new OwnerShellWindow { Width = 1600, Height = 900 };
        try
        {
            shell.Show();
            UiShot.Settle(6, 30);
            OpenColumn(shell, "products");
            var nav = NavButtons(shell);
            var items = (Panel)nav["warehouse"].Parent!;
            var toggle = Toggle(shell);
            toggle.IsEffectivelyVisible.Should().BeTrue();
            items.Children.IndexOf(toggle).Should().BeGreaterThan(items.Children.IndexOf(nav["warehouse"]), "пункты меню остаются на привычных местах — строка под ними");
            (Panel(shell)?.IsVisible ?? false).Should().BeFalse("пока не открыли — меню как раньше");

            Press(Toggle(shell));
            Panel(shell)!.IsEffectivelyVisible.Should().BeTrue();
            nav["warehouse"].IsEffectivelyVisible.Should().BeFalse();
            Rows(shell).Should().BeEmpty();
            UiDrive.AllText(shell).Should().Contain("Нажмите ☆ у раздела");

            // открыли два раздела — они в «Недавних», последний сверху; «Сводка» туда не попадает
            Press(nav["warehouse"]);
            Press(nav["calculator"]);
            Press(nav["overview"]);
            UserPreferences.Instance.OwnerNavRecent.Should().StartWith("calculator,warehouse");
            OpenColumn(shell, "products");
            Press(Toggle(shell));
            Rows(shell).Should().Equal("calculator", "star:calculator", "warehouse", "star:warehouse");

            // звёздочка — в избранное, и это сразу на диске
            Press(Row(shell, "star:warehouse"));
            UserPreferences.Instance.OwnerNavFavorites.Should().Be("warehouse");
            Rows(shell).Should().Equal(new[] { "warehouse", "star:warehouse", "calculator", "star:calculator" }, "избранное — сверху и в «Недавних» не повторяется");
            var file = Directory.GetFiles(Path.Combine(AppPaths.Roaming, AppMode.DataFolderName), "user-settings.json", SearchOption.AllDirectories).First();
            File.ReadAllText(file).Should().Contain("OwnerNavFavorites");

            // из списка раздел открывается так же, как из меню
            Press(Row(shell, "warehouse"));
            shell.OwnedWindows.OfType<WarehouseWindow>().Should().NotBeEmpty();

            // поиск раздела работает и поверх списка; очистили — список вернулся
            var search = shell.FindControl<TextBox>("NavSearchText")!;
            OpenColumn(shell, "products");
            Press(Toggle(shell));
            search.Text = "наценка";
            UiShot.Settle(4, 30);
            Panel(shell)!.IsVisible.Should().BeFalse();
            nav["calculator"].IsEffectivelyVisible.Should().BeTrue();
            search.Text = "";
            UiShot.Settle(4, 30);
            Panel(shell)!.IsEffectivelyVisible.Should().BeTrue();

            // убрали из избранного
            Press(Row(shell, "star:warehouse"));
            UserPreferences.Instance.OwnerNavFavorites.Should().BeNull();

            // выбор группы возвращает обычное меню; правый щелчок по пункту — тоже «в избранное»
            OpenColumn(shell, "products");
            Panel(shell)!.IsVisible.Should().BeFalse();
            nav["warehouse"].IsEffectivelyVisible.Should().BeTrue();
            var item = nav["calculator"].ContextMenu!.Items.OfType<MenuItem>().Single();
            item.Header.Should().Be("Добавить в избранное");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiShot.Settle(4, 30);
            UserPreferences.Instance.OwnerNavFavorites.Should().Be("calculator");
            nav["warehouse"].IsEffectivelyVisible.Should().BeTrue();
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task List_FitsTheColumn(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiFake.Reset();
        UiShot.Setup(theme, lang);
        UserPreferences.Instance.OwnerNavFavorites = "warehouse,supplierreturns";
        UserPreferences.Instance.OwnerNavRecent = "profitcash,salesfinance,restock,warehouse";
        var shell = new OwnerShellWindow { Width = w, Height = h };
        try
        {
            using var _ = UiShot.Render(shell, new UiSize(w, h));
            OpenColumn(shell, "products");
            Press(Toggle(shell));
            var column = shell.FindControl<Control>("NavItemsColumn")!;
            column.IsEffectivelyVisible.Should().BeTrue();
            var panel = Panel(shell)!;
            var buttons = panel.GetVisualDescendants().OfType<Button>().ToList();
            buttons.Should().NotBeEmpty();
            foreach (var button in buttons)
            {
                var origin = button.TranslatePoint(default, column)!.Value;
                (origin.X + button.Bounds.Width).Should().BeLessThanOrEqualTo(column.Bounds.Width + 0.5, $"{button.Tag} не выходит за колонку");
                button.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
                if (((string)button.Tag!).StartsWith("star:"))
                    button.Bounds.Width.Should().BeGreaterThanOrEqualTo(44);
            }
            foreach (var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
            {
                var origin = text.TranslatePoint(default, column)!.Value;
                (origin.X + text.Bounds.Width).Should().BeLessThanOrEqualTo(column.Bounds.Width + 0.5, $"«{text.Text}» не обрезан краем колонки");
            }
            ServiceFormsFitUiTests.Save(shell, $"new1204-owner-favorites-{lang}-{theme}-{w}x{h}.png");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }
}
