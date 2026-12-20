using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.ViewModels.Settings;

#nullable enable

namespace NurMarketKassa.AvaloniaHost.Views
{
    // 2026-12-19: часть окна настроек вынесена из PosSettingsWindow.axaml.cs без изменений логики (оптимизация, аудит 19.12).
    public partial class PosSettingsWindow
    {
        /// <summary>Раздел программы владельца (см. <see cref="IOwnerSection"/>): «Закрыть» внизу
        /// списка вкладок закрывала бы раздел — переход в другой раздел и так делается меню слева.</summary>
        public void AsOwnerSection()
        {
            SidebarCloseButton.IsVisible = false;
            _embeddedSection = true; // 2026-10-27 (С-22): закрывает оболочка владельца — вопрос о несохранённом не задаём
        }

        private static readonly List<WeakReference<PosSettingsWindow>> Instances = new();

        /// <summary>2026-10-29: true — окно настроек сейчас на экране (само или разделом программы владельца). Пока так, настройки компании с
        /// сервера (SettingsCloudSync.RefreshCompanyAsync) не применяются: поля страниц читаются при открытии, и «Сохранить» с устаревшим
        /// полем вернул бы на сервер старое значение поверх новой правки владельца; список сотрудников тоже не должен перерисовываться под
        /// руками. Применятся в течение 15 с после закрытия окна / ухода из раздела.</summary>
        public static bool HasUnsavedEdits()
        {
            lock (Instances)
            {
                Instances.RemoveAll(w => !w.TryGetTarget(out _));
                foreach (var w in Instances)
                    if (w.TryGetTarget(out var win) && win.IsEffectivelyVisibleForSync())
                        return true;
            }
            return false;
        }

        // Окно показано само или его содержимое встроено разделом программы владельца и сейчас на экране.
        private bool IsEffectivelyVisibleForSync() => IsVisible || (Content is Avalonia.Visual v && v.IsEffectivelyVisible);

        private string? _dirtyBaseline;
        private bool _closeConfirmed;
        private bool _embeddedSection;

        /// <summary>2026-10-27 (С-22): значения редактируемых полей страниц с кнопкой «Сохранить» (Весы, Печать, Экран).
        /// Язык (применяется сразу) не входит.</summary>
        /// <remarks>2026-11-11 (Д-5, живой показ 1.17.85): «Есть несохранённые изменения» появлялось после простого переключения вкладок «Весов»
        /// (вкладки — тоже переключатели) и после переключателей, которые применяются и сохраняются сразу (правила штрихкода, размытие, режим
        /// отрисовки). Теперь в сравнение входят только поля, которые сохраняет кнопка «Сохранить»: вкладки разделов (класс SectionTab) и всё,
        /// что помечено <see cref="ImmediateSettingClass"/> (сам элемент или его предок), пропускается.</remarks>
        private string SnapshotEditable()
        {
            var languageRadios = LanguageRadios().Select(r => r.Radio).ToList();
            var sb = new System.Text.StringBuilder();
            foreach (var page in new Control[] { _scaleView, _printView, _screenView })
                foreach (var c in page.GetLogicalDescendants())
                {
                    if (IsImmediateSetting(c, page))
                        continue;
                    switch (c)
                    {
                        case TextBox { IsReadOnly: false } tb: sb.Append(tb.Text); break;
                        case Avalonia.Controls.Primitives.ToggleButton tg when !languageRadios.Contains(tg): sb.Append(tg.IsChecked); break;
                        case ComboBox cb: sb.Append(cb.SelectedIndex); break;
                        case Slider sl: sb.Append(sl.Value); break;
                        default: continue;
                    }
                    sb.Append((char)1);
                }
            return sb.ToString();
        }

        /// <summary>2026-11-11 (Д-5): класс элемента настроек, который применяется и сохраняется сразу (без «Сохранить») — в проверку
        /// «несохранённых изменений» не входит вместе со всем содержимым.</summary>
        public const string ImmediateSettingClass = "ImmediateSetting";

        private static bool IsImmediateSetting(Avalonia.LogicalTree.ILogical c, Control page)
        {
            if (c is RadioButton { Classes: var tabClasses } && tabClasses.Contains("SectionTab"))
                return true; // вкладка раздела — переход, а не значение
            if (c is Avalonia.Controls.Primitives.ToggleButton { Classes: var headClasses } && headClasses.Contains("SettingsGroupHeader"))
                return true; // 2026-12-03 (живая проверка): раскрыли «Производительность» и «Закрыть» — спрашивало про несохранённое; заголовок раздела — не значение
            for(var node = c; node is not null && !ReferenceEquals(node, page); node = node.LogicalParent)
                if (node is StyledElement { Classes: var classes } && classes.Contains(ImmediateSettingClass))
                    return true;
            return false;
        }

        /// <summary>2026-11-11 (Д-5): только для тестов окна — есть ли сейчас «несохранённые изменения» (то, о чём спросит закрытие).</summary>
        internal bool HasPendingEditsForTests => _dirtyBaseline is not null && SnapshotEditable() != _dirtyBaseline;

        private void OnSettingsClosing(object? sender, WindowClosingEventArgs e)
        {
            if (_closeConfirmed || _embeddedSection || e.CloseReason != WindowCloseReason.WindowClosing)
                return;
            if (_dirtyBaseline is null || SnapshotEditable() == _dirtyBaseline)
                return;
            e.Cancel = true;
            // вопрос — после выхода из обработчика закрытия (диалог с вложенным циклом внутри Closing не показываем)
            Dispatcher.UIThread.Post(() => _ = AskCloseWithUnsavedAsync(), DispatcherPriority.Background);
        }

        private async Task AskCloseWithUnsavedAsync()
        {
            var leave = await PosDialogs.ConfirmYesNoModalAsync(this,
                Tr.T("Есть несохранённые изменения. Закрыть окно без сохранения?",
                    "Сакталбаган өзгөртүүлөр бар. Терезени сактабай жабасызбы?",
                    "There are unsaved changes. Close the window without saving?",
                    "Kaydedilmemiş değişiklikler var. Pencere kaydetmeden kapatılsın mı?",
                    "Saqlanmagan o'zgarishlar bor. Oynani saqlamasdan yopasizmi?"),
                Tr.T("Настройки", "Жөндөөлөр", "Settings", "Ayarlar", "Sozlamalar"),
                confirmText: Tr.T("Закрыть без сохранения", "Сактабай жабуу", "Close without saving", "Kaydetmeden kapat", "Saqlamasdan yopish"),
                cancelText: Tr.T("Вернуться", "Кайтуу", "Go back", "Geri dön", "Qaytish"),
                danger: true).ConfigureAwait(true);
            if (!leave)
                return;
            _closeConfirmed = true;
            Close();
        }

        /// <summary>Открывает окно настроек сразу на странице "Монитор" (этап 7 бэклога
        /// "Доработки" — кнопка "Открыть настройки" на упрощённом окне проверки второго
        /// монитора ведёт прямиком сюда).</summary>
        internal void NavigateToMonitor() => NavigateTo(3);

        /// <summary>Программа лояльности живёт на вкладке "Операции" (LoyaltyEnabledCheck и т.п.,
        /// см. OperationsSettingsView) — карточка в Маркетплейс → "Доп. функции" ведёт сюда
        /// (2026-09-05: раньше это была статичная заглушка "Скоро", хотя фича уже реализована).</summary>
        internal void NavigateToOperations() => NavigateTo(5);

        /// <summary>Маркетплейс больше не вкладка настроек (2026-09-05, по просьбе
        /// пользователя: "убери маркетплейс из настроек") — открывается отдельным окном поверх
        /// текущего, сразу на вкладке "Доп. функции"; кнопка на странице "Экран" по-прежнему
        /// ведёт сюда же.</summary>
        internal void NavigateToMarketplaceExtras()
        {
            var marketplace = MarketplaceWindow.Open(this);
            marketplace.ShowExtrasTab();
        }

        /// <summary>Открыть окно сразу на вкладке "Обновления" — используется значком
        /// "доступно обновление" в шапке кассы (см. MainWindow.NavigateSettingsUpdates).</summary>
        public void SelectUpdatesTab() => NavigateTo(4);

        /// <summary>2026-10-27, жалоба «Нур Советник открывает не ту вкладку»: страница настроек по ключу словаря (screen, updates, operations,
        /// customization, account, employees, keys); false — страницы нет (в программе владельца железо кассы скрыто).</summary>
        public bool SelectNavTab(string tab)
        {
            var (index, button) = tab switch
            {
                "scales" => (0, NavScales), // 2026-11-20: «Весы» — страница Настроек и в программе владельца
                "print" => (1, NavPrint), // 2026-11-11: «Печать» в программе владельца
                "screen" => (2, NavScreen),
                "updates" => (4, NavUpdates),
                "operations" => (5, (Button?)_navButtons[5]),
                "customization" => (6, (Button?)_navButtons[6]),
                "account" => (7, (Button?)_navButtons[7]),
                "employees" => (8, (Button?)_navButtons[8]),
                "keys" => (9, (Button?)_navButtons[9]),
                "ai" => (10, (Button?)_navButtons[10]),
                _ => (-1, (Button?)null),
            };
            if (index is 8 or 10 && !button!.IsVisible && !(index == 10 ? NurMarketKassa.Services.OwnerOnlySettings.Allowed : NurMarketKassa.Services.OwnerOnlySettings.EmployeesAllowed))
            {
                // 2026-11-21: ссылка на «Сотрудники»/«ИИ» в кассе не падает — короткое пояснение, вкладка не меняется.
                AutoApplyNote.Text = NurMarketKassa.Services.OwnerOnlySettings.KassaNote;
                AutoApplyNote.IsVisible = true;
                PinnedSaveBar.IsVisible = true;
                return false;
            }
            if (index < 0 || button is null || !button.IsVisible)
                return false;
            NavigateTo(index);
            return button.Classes.Contains("nav-active");
        }

        private Button? _pageSave;

        /// <summary>2026-10-22 (модалки, пакет 4): закреплённая «Сохранить» внизу окна — ищет на открытой странице её
        /// единственную главную кнопку «Сохранить» (btn-primary с текстом common.save), прячет её и нажимает её же:
        /// обработчик, проверки и «Сохранено» страницы — прежние. Доступность кнопки страницы повторяется внизу.</summary>
        private void BindPinnedSave()
        {
            if (_pageSave is not null)
            {
                _pageSave.PropertyChanged -= PageSave_PropertyChanged;
                _pageSave.IsVisible = true;
                _pageSave = null;
            }
            var saveText = this.TryFindResource("common.save", out var v) ? v as string : null;
            var found = saveText is null || ContentHost.Content is not Control page
                ? new List<Button>()
                : page.GetLogicalDescendants().OfType<Button>()
                    .Where(b => b.Classes.Contains("btn-primary") && Equals(b.Content, saveText)).ToList();
            if (found.Count != 1)
            {
                // 2026-10-22 (аудит новой сборки, П3): страница без «Сохранить» (Операции, Аккаунт, Обновления) — внизу пометка,
                // что переключатели применяются сразу. Если страница ещё не прогрузила текст кнопки, вторая попытка (Loaded) всё исправит.
                // 2026-12-04 (настройки, этап 1, А7): на «Аккаунте» переключать нечего — надпись «применяется сразу» там не нужна.
                var autoApply = found.Count == 0 && ContentHost.Content is Control && !ReferenceEquals(ContentHost.Content, _accountView);
                AutoApplyNote.Text = Tr.T("Изменения применяются сразу — кнопка «Сохранить» не нужна.",
                    "Өзгөрүүлөр дароо колдонулат — «Сактоо» баскычы талап кылынбайт.",
                    "Changes apply immediately — no Save button needed.",
                    "Değişiklikler hemen uygulanır — Kaydet düğmesi gerekmez.",
                    "O'zgarishlar darhol qo'llaniladi — «Saqlash» tugmasi shart emas.");
                AutoApplyNote.IsVisible = autoApply;
                PinnedSaveButton.IsVisible = false;
                PinnedSaveBar.IsVisible = autoApply;
                return;
            }
            AutoApplyNote.IsVisible = false;
            PinnedSaveButton.IsVisible = true;
            _pageSave = found[0];
            _pageSave.IsVisible = false;
            _pageSave.PropertyChanged += PageSave_PropertyChanged;
            PinnedSaveButton.IsEnabled = _pageSave.IsEnabled;
            PinnedSaveBar.IsVisible = true;
        }

        private void PageSave_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsEnabledProperty && sender is Button b)
                PinnedSaveButton.IsEnabled = b.IsEnabled;
        }

        private void PinnedSave_Click(object? sender, RoutedEventArgs e)
        {
            if (_pageSave is null)
                return;
            // 2026-11-21 («Сохранить» в Настройках → Весы «не работает»): страница пишет «Настройки сохранены» в свою карточку внизу страницы
            // (SaveStatusText), а на вкладках «Весы с этикетками» / «Штрих-код» она за прокруткой или скрыта (у владельца) — нажатие выглядело пустым.
            // Результат страницы показываем и в закреплённой строке рядом с кнопкой.
            var status = (ContentHost.Content as Control)?.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "SaveStatusText");
            if (status is not null)
                status.Text = "";
            _pageSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!string.IsNullOrWhiteSpace(status?.Text))
            {
                AutoApplyNote.Text = status.Text;
                AutoApplyNote.IsVisible = true;
            }
        }

        /// <summary>Страница настроек под ширину окна: узко — колонки столбиком (SettingsReflow).</summary>
        private void ReflowPage() =>
            NurMarketKassa.AvaloniaHost.Views.Settings.SettingsReflow.Apply(ContentHost.Content as Control, ContentHost.Bounds.Width);

        private void NavigateTo(int index)
        {
            using var trCapture = Tr.BeginCapture(); // 2026-11-01 (Р-6): страницы, строящиеся при первом показе, тоже запоминаются — на время метода
            ContentHost.Content = index switch
            {
                0 => _scaleView,
                1 => _printView,
                2 => _screenView,
                3 => _monitorView,
                4 => _updatesView,
                5 => _operationsView,
                6 => _customizationView,
                7 => _accountView,
                8 when _employeesView is not null => _employeesView,
                9 => _keysView,
                10 when _aiView is not null => _aiView, // 2026-11-21: в кассе вкладки «ИИ» нет (раньше ?? создавало её лениво)
                _ => _scaleView
            };

            Dispatcher.UIThread.Post(ReflowPage, DispatcherPriority.Loaded);
            BindPinnedSave();
            // 2026-10-22 (модалки, пакет 4): повтор после загрузки страницы — если текст её «Сохранить» (DynamicResource)
            // ещё не подставился при первом поиске. Повторный вызов безопасен: та же кнопка находится снова.
            Dispatcher.UIThread.Post(BindPinnedSave, DispatcherPriority.Loaded);

            for (int i = 0; i < _navButtons.Length; i++)
            {
                if (i == index)
                    _navButtons[i].Classes.Add("nav-active");
                else
                    _navButtons[i].Classes.Remove("nav-active");
            }
            // 2026-11-01: ряд вкладок может прокручиваться — выбранная вкладка не должна уйти за край.
            if (index >= 0 && index < _navButtons.Length)
            {
                var activeTab = _navButtons[index];
                Dispatcher.UIThread.Post(() => activeTab.BringIntoView(), DispatcherPriority.Loaded);
            }
        }
    }
}
