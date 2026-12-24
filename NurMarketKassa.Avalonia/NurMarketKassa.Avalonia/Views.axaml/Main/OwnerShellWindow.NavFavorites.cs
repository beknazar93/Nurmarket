using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-04 (1.18.2, задача 3 «поиск по меню, Избранное и Недавние»; поиск раздела уже был — OwnerShellWindow.NavSearch.cs):
/// под пунктами меню — строка «☆ Избранное и недавние»: отмеченные звёздочкой разделы и последние открытые. Звёздочка — прямо в этом списке
/// или правым щелчком (долгим нажатием) по пункту меню. Пока список не открыт, меню выглядит как раньше. Скрытые правами, тарифом и «Разделами меню»
/// пункты в списках не показываются.</summary>
public partial class OwnerShellWindow
{
    private const int NavRecentMax = 6;

    private bool _navFavoritesMode;
    private Button? _navFavoritesToggle;
    private TextBlock? _navFavoritesToggleText;
    private StackPanel? _navFavoritesPanel;
    private readonly List<Control> _navFavoritesHidden = new();
    private bool _navRecentDirty;
    private bool _navRecentSaveWired;

    private static List<string> NavKeys(string? stored) =>
        (stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static bool IsNavFavorite(string key) => NavKeys(UserPreferences.Instance.OwnerNavFavorites).Contains(key, StringComparer.OrdinalIgnoreCase);

    private static string FavoriteActionText(bool isFavorite) => isFavorite
        ? Tr.T("Убрать из избранного", "Тандалмалардан алып салуу", "Remove from favorites", "Favorilerden kaldır", "Sevimlilardan olib tashlash")
        : Tr.T("Добавить в избранное", "Тандалмаларга кошуу", "Add to favorites", "Favorilere ekle", "Sevimlilarga qo'shish");

    private static string NavFavoritesCaption => Tr.T("Избранное", "Тандалмалар", "Favorites", "Favoriler", "Sevimlilar");
    private static string NavRecentCaption => Tr.T("Недавние", "Акыркылар", "Recent", "Son açılanlar", "So'nggilar");

    private void ToggleNavFavorite(string key)
    {
        var list = NavKeys(UserPreferences.Instance.OwnerNavFavorites);
        if (list.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) == 0)
            list.Add(key);
        UserPreferences.Instance.OwnerNavFavorites = list.Count == 0 ? null : string.Join(",", list);
        UserPreferences.Instance.SaveToDisk();
        _navRecentDirty = false; // недавние сохранены этой же записью
        ApplyNavFilter();
    }

    /// <summary>Открытый раздел — в начало «Недавних». На диск — вместе с избранным или при закрытии окна: не переписывать настройки на каждый переход.</summary>
    private void RememberRecentNav(string key)
    {
        if (key is "overview" or "exit")
            return;
        var list = NavKeys(UserPreferences.Instance.OwnerNavRecent);
        if (list.Count > 0 && string.Equals(list[0], key, StringComparison.OrdinalIgnoreCase))
            return;
        list.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, key);
        // запас сверх показываемых: часть может быть в избранном или скрыта правами
        UserPreferences.Instance.OwnerNavRecent = string.Join(",", list.Take(NavRecentMax * 3));
        _navRecentDirty = true;
        if (!_navRecentSaveWired)
        {
            _navRecentSaveWired = true;
            Closing += (_, _) =>
            {
                if (!_navRecentDirty)
                    return;
                _navRecentDirty = false;
                UserPreferences.Instance.SaveToDisk();
            };
        }
    }

    private void AttachNavFavoriteMenu(string key, Button button)
    {
        if (key == "exit")
            return;
        var item = new MenuItem();
        item.Click += (_, _) => ToggleNavFavorite(key);
        var menu = new ContextMenu { ItemsSource = new[] { item } };
        menu.Opening += (_, _) => item.Header = FavoriteActionText(IsNavFavorite(key));
        item.Header = FavoriteActionText(IsNavFavorite(key));
        button.ContextMenu = menu;
    }

    private void ShowNavFavorites(bool on)
    {
        _navFavoritesMode = on;
        if (!string.IsNullOrEmpty(NavSearchText.Text))
            NavSearchText.Text = "";
        ApplyNavFilter();
    }

    private void RestoreNavFavoritesHidden()
    {
        foreach (var control in _navFavoritesHidden)
            control.IsVisible = true;
        _navFavoritesHidden.Clear();
    }

    /// <summary>Строка-переключатель под пунктами и сам список; <paramref name="filtering"/> — идёт поиск, тогда показывается только найденное.</summary>
    private void ApplyNavFavorites(bool filtering)
    {
        if (_navFavoritesToggle is null)
        {
            _navFavoritesToggleText = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            _navFavoritesToggle = new Button
            {
                Name = "NavFavoritesToggle", Content = _navFavoritesToggleText, MinHeight = 40, Padding = new Thickness(12, 6), Margin = new Thickness(0, 8, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Focusable = false,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            UseBrush(_navFavoritesToggleText, TextBlock.ForegroundProperty, "BrushTextMuted");
            _navFavoritesToggle.Click += (_, _) => ShowNavFavorites(!_navFavoritesMode);
            _navFavoritesPanel = new StackPanel { Name = "NavFavoritesPanel", Spacing = 2 };
        }
        // Строка и список — всегда в конце списка пунктов: сами пункты остаются на привычных местах. Меню пересобирается (язык, права) — возвращаются.
        if (NavPanel.Children.IndexOf(_navFavoritesPanel!) is var at && (at < 0 || at != NavPanel.Children.Count - 1))
        {
            NavPanel.Children.Remove(_navFavoritesToggle);
            NavPanel.Children.Remove(_navFavoritesPanel!);
            NavPanel.Children.Add(_navFavoritesToggle);
            NavPanel.Children.Add(_navFavoritesPanel!);
        }
        var iconsOnly = OldMenu && UserPreferences.Instance.OwnerSidebarCollapsed; // старый вид «только значки» — подписи не помещаются
        var on = _navFavoritesMode && !filtering && !iconsOnly;
        _navFavoritesToggle.IsVisible = !filtering && !iconsOnly && _navEntries.Count > 0;
        _navFavoritesToggleText!.Text = on
            ? "‹ " + Tr.T("Все разделы", "Бардык бөлүмдөр", "All sections", "Tüm bölümler", "Barcha bo'limlar")
            : "☆ " + Tr.T("Избранное и недавние", "Тандалмалар жана акыркылар", "Favorites and recent", "Favoriler ve son açılanlar", "Sevimlilar va so'nggilar");
        AutomationProperties.SetName(_navFavoritesToggle, _navFavoritesToggleText.Text);
        _navFavoritesPanel!.IsVisible = on;
        _navFavoritesPanel.Children.Clear();
        if (!on)
            return;

        foreach (var child in NavPanel.Children.OfType<Control>().Where(c => c != _navFavoritesToggle && c != _navFavoritesPanel && c.IsVisible).ToList())
        {
            child.IsVisible = false;
            _navFavoritesHidden.Add(child);
        }
        NavGroupTitle.IsVisible = false;

        NavEntry? Entry(string key) => _navEntries.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
        var favorites = NavKeys(UserPreferences.Instance.OwnerNavFavorites).Select(Entry).OfType<NavEntry>().ToList();
        var recent = NavKeys(UserPreferences.Instance.OwnerNavRecent).Where(k => !IsNavFavorite(k)).Select(Entry).OfType<NavEntry>().Take(NavRecentMax).ToList();

        void Caption(string text) => _navFavoritesPanel.Children.Add(new TextBlock { Text = text, Classes = { "navCaption" }, Margin = new Thickness(12, 8, 0, 4) });
        void Hint(string text)
        {
            var hint = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 2, 8, 6) };
            UseBrush(hint, TextBlock.ForegroundProperty, "BrushTextSoft");
            _navFavoritesPanel.Children.Add(hint);
        }

        Caption(NavFavoritesCaption);
        foreach (var entry in favorites)
            _navFavoritesPanel.Children.Add(NavFavoriteRow(entry, true));
        if (favorites.Count == 0)
            Hint(Tr.T("Нажмите ☆ у раздела — он появится здесь.", "Бөлүмдүн жанындагы ☆ баскычын басыңыз — ал ушул жерде пайда болот.",
                "Press ☆ next to a section and it will appear here.", "Bölümün yanındaki ☆ simgesine basın, burada görünür.", "Bo'lim yonidagi ☆ tugmasini bosing — u shu yerda chiqadi."));
        Caption(NavRecentCaption);
        foreach (var entry in recent)
            _navFavoritesPanel.Children.Add(NavFavoriteRow(entry, false));
        if (recent.Count == 0)
            Hint(Tr.T("Здесь будут разделы, которые вы открывали.", "Бул жерде сиз ачкан бөлүмдөр болот.", "Sections you open will be listed here.",
                "Açtığınız bölümler burada listelenir.", "Siz ochgan bo'limlar shu yerda bo'ladi."));
    }

    private Control NavFavoriteRow(NavEntry entry, bool isFavorite)
    {
        var label = new TextBlock { Text = entry.Title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 10, 6, 10) };
        var content = new Panel();
        content.Children.Add(new Border { Classes = { "navBar" } });
        content.Children.Add(label);
        var open = new Button { Content = content, Classes = { "nav" }, MinHeight = 44, Tag = entry.Key };
        open.Classes.Set("active", string.Equals(_activeSection?.Key, entry.Key, StringComparison.OrdinalIgnoreCase));
        AutomationProperties.SetName(open, entry.Title);
        // Тем же действием, что и пункт меню: права, тариф и закрытие выехавшего меню — там.
        open.Click += (_, _) => entry.Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var tip = FavoriteActionText(isFavorite);
        var starText = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontAmount") { Text = isFavorite ? "★" : "☆", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        UseBrush(starText, TextBlock.ForegroundProperty, isFavorite ? "BrushText" : "BrushTextMuted");
        var star = new Button
        {
            Content = starText, Width = 44, Height = 44, MinWidth = 44, Padding = new Thickness(0), Focusable = false, Tag = "star:" + entry.Key,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(star, tip);
        AutomationProperties.SetName(star, tip + " — " + entry.Title);
        star.Click += (_, _) => ToggleNavFavorite(entry.Key);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(open);
        Grid.SetColumn(star, 1);
        row.Children.Add(star);
        return row;
    }
}
