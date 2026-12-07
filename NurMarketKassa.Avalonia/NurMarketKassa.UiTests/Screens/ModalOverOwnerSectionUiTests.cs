using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (владелец прислал снимок: «баг с модалкой!!!» — окно «Кабинет NurCRM» лежит поверх мастера «Массовая загрузка», от мастера виден узкий край слева).
/// Причина по коду: мастер открывался через Show(владелец-оболочка) и не был модалкой (ModalWindowManager), а разделы программы владельца — отдельные окна того же владельца;
/// пункт меню «Кабинет» (или щелчок по любому разделу) поднимал окно раздела над мастером. Теперь мастер зарегистрирован как модалка (Track), окно «Старой загрузки» из него — тоже,
/// а OwnerShellWindow.OpenSection не открывает (и не создаёт) другой раздел, пока мастер открыт. Тест на настоящих окнах Headless, 1366×768 и 1024×600:
/// владелец мастера — оболочка; мастер и «Старая загрузка» стоят в стеке модалок (последний — верхний); попытка открыть «Кабинет» поверх мастера отклоняется, окно кабинета не создаётся;
/// после закрытия мастера раздел открывается; мастер не больше экрана, поля не налезают, текст не обрезан.</summary>
[Collection("UiScenarios")]
public sealed class ModalOverOwnerSectionUiTests : IDisposable
{
    private const BindingFlags Inst = BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags Stat = BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private static readonly Type ModalManager = typeof(OwnerShellWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.ModalWindowManager")!; // internal — через отражение
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly bool _savedRefresh = BulkImportWizardWindow.RefreshCatalogBeforeCheck;

    public ModalOverOwnerSectionUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        BulkImportWizardWindow.RefreshCatalogBeforeCheck = _savedRefresh;
        BulkImportWizardWindow.CanOpenTransferOverride = null;
        ModalShell.WorkingAreaForTests = null;
    }

    public static IEnumerable<object[]> Sizes()
    {
        yield return [1366, 768];
        yield return [1024, 600];
    }

    private static bool IsTracked(Window w) => ((IEnumerable)ModalManager.GetField("Tracked", Stat)!.GetValue(null)!).Cast<object>().Contains(w);

    private static bool IsOpenModal(Window w) => (bool)ModalManager.GetMethod("IsOpenModal", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [w])!;

    /// <summary>Верхняя модалка стека (последняя в списке).</summary>
    private static Window? TopModal() => ((IEnumerable)ModalManager.GetField("Modals", Stat)!.GetValue(null)!).Cast<Window>().LastOrDefault();

    /// <summary>То, что в программе делают глобальные обработчики Opened (регистрация модалки и подгонка под экран) — в Headless они не подключены.</summary>
    private static void AsInProgram(Window w)
    {
        ModalManager.GetMethod("OnOpened", Stat)!.Invoke(null, [w]);
        typeof(OwnerShellWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit")!.GetMethod("OnWindowOpened", Stat)!.Invoke(null, [w]);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Wizard_IsModalOverOwnerSections_CabinetCannotCoverIt(int w, int h)
    {
        await TestHost.WarmAsync();
        UiFake.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        BulkImportWizardWindow.RefreshCatalogBeforeCheck = false;
        ModalShell.WorkingAreaForTests = new Size(w, h);
        BulkImportWizardWindow.ActivateIfOpen().Should().BeFalse("мастер не открыт — раздел можно открывать");

        var shell = new OwnerShellWindow { Width = w, Height = h };
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", Inst, null, [typeof(string), typeof(Func<Window>)], null)!;
        var sections = (IList)typeof(OwnerShellWindow).GetField("_sections", Inst)!.GetValue(shell)!;
        var created = 0;
        Window Cabinet()
        {
            created++;
            return new Window { Title = "Кабинет NurCRM · app.nurcrm.kg", Content = new TextBlock { Text = "Кабинет NurCRM" } };
        }

        BulkImportWizardWindow? wizard = null;
        try
        {
            shell.Show();
            UiShot.Settle(4, 30);

            // «Перенос данных» из меню: владелец мастера — оболочка (как OwnerShellWindow: OpenTransfer(this))
            BulkImportWizardWindow.OpenTransfer(shell);
            UiShot.Settle(6, 30);
            wizard = (BulkImportWizardWindow?)typeof(BulkImportWizardWindow).GetField("_openWizard", Stat)!.GetValue(null);
            wizard.Should().NotBeNull("мастер открылся");
            wizard!.Owner.Should().BeSameAs(shell, "владелец мастера — окно программы владельца");
            IsTracked(wizard).Should().BeTrue("мастер зарегистрирован как модалка (Track) — всегда спереди, остальное затемнено");
            AsInProgram(wizard);
            UiShot.Settle(6, 30);
            IsOpenModal(wizard).Should().BeTrue("после открытия мастер стоит в стеке модалок");
            TopModal().Should().BeSameAs(wizard);

            // размер и читаемость на экране кассы заданного размера
            wizard.Bounds.Width.Should().BeLessThanOrEqualTo(w + 0.5, $"мастер не шире экрана {w}×{h} (был {wizard.Bounds.Width:0})");
            wizard.Bounds.Height.Should().BeLessThanOrEqualTo(h + 0.5, $"мастер не выше экрана {w}×{h} (был {wizard.Bounds.Height:0})");
            wizard.Bounds.Width.Should().BeGreaterThan(560, "мастер не сжат в узкую полосу");
            FormFieldsOverlapUiTests.FindViolations(wizard, "modal-over-section").Select(v => v.Key + " — " + v.Detail).ToList()
                .Should().BeEmpty($"поля и подписи мастера не налезают друг на друга ({w}×{h})");
            TextClipChecker.Find(wizard, "modal-over-section", "ru").Select(v => v.Key + " — " + v.Detail).ToList()
                .Should().BeEmpty($"текст мастера не обрезан ({w}×{h})");

            // меню «Управление → Кабинет» при открытом мастере: кабинет не создаётся и не ложится поверх
            open.Invoke(shell, ["crm", (Func<Window>)Cabinet]);
            UiShot.Settle(4, 30);
            created.Should().Be(0, "кабинет при открытом мастере не создаётся");
            sections.Count.Should().Be(0, "ни один раздел не открылся поверх мастера");
            wizard.IsVisible.Should().BeTrue();
            BulkImportWizardWindow.ActivateIfOpen().Should().BeTrue("мастер выведен вперёд");

            // повторный «Перенос данных» — тот же мастер, второго нет
            BulkImportWizardWindow.OpenTransfer(shell);
            ReferenceEquals(typeof(BulkImportWizardWindow).GetField("_openWizard", Stat)!.GetValue(null), wizard).Should().BeTrue("повторный вход выводит то же окно");

            // «Старая загрузка» из мастера: окно владельца — мастер, оно тоже модалка и сверху; по закрытии мастер снова верхний
            BulkImportWindow.Open(wizard);
            UiShot.Settle(6, 30);
            var old = wizard.OwnedWindows.OfType<BulkImportWindow>().SingleOrDefault();
            old.Should().NotBeNull("«Старая загрузка» открылась как окно мастера");
            IsTracked(old!).Should().BeTrue("окно из модального мастера тоже модалка — иначе оно было бы «фоном» под затемнением");
            AsInProgram(old);
            UiShot.Settle(4, 30);
            TopModal().Should().BeSameAs(old, "верхняя модалка — последнее открытое окно");
            old.Close();
            UiShot.Settle(4, 30);
            IsOpenModal(old).Should().BeFalse();
            IsOpenModal(wizard).Should().BeTrue("мастер остался модалкой");
            TopModal().Should().BeSameAs(wizard);

            // мастер закрыт — раздел открывается как обычно
            wizard.Close();
            UiShot.Settle(6, 30);
            IsOpenModal(wizard).Should().BeFalse();
            BulkImportWizardWindow.ActivateIfOpen().Should().BeFalse();
            open.Invoke(shell, ["crm", (Func<Window>)Cabinet]);
            UiShot.Settle(6, 30);
            created.Should().Be(1, "после закрытия мастера кабинет открывается");
            sections.Count.Should().Be(1);
        }
        finally
        {
            wizard?.Close();
            WindowSingleton.Find("BulkImportWindow")?.Close();
            UiShot.Pump();
            ModalManager.GetMethod("SweepStrayDims", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
            shell.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Мастер, открытый из раздела (склад, «Настройки → Операции»): владелец — раздел; он тоже модалка, а спрятанный владелец не считается «открытым мастером».</summary>
    [AvaloniaFact]
    public async Task Wizard_OwnedBySection_IsModal_AndHiddenOwnerDoesNotBlockNavigation()
    {
        await TestHost.WarmAsync();
        UiFake.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, true);
        BulkImportWizardWindow.RefreshCatalogBeforeCheck = false;
        var section = new Window { Width = 800, Height = 500, Content = new TextBlock { Text = "Склад" } };
        BulkImportWizardWindow? wizard = null;
        try
        {
            section.Show();
            UiShot.Settle(3, 30);
            BulkImportWizardWindow.Open(section);
            UiShot.Settle(6, 30);
            wizard = (BulkImportWizardWindow?)typeof(BulkImportWizardWindow).GetField("_openWizard", Stat)!.GetValue(null);
            wizard.Should().NotBeNull();
            IsTracked(wizard!).Should().BeTrue("мастер из раздела — тоже модалка");
            BulkImportWizardWindow.ActivateIfOpen().Should().BeTrue();
            section.Hide();
            UiShot.Settle(3, 30);
            BulkImportWizardWindow.ActivateIfOpen().Should().BeFalse("владелец-раздел спрятан — мастер не видно, навигацию он не держит");
        }
        finally
        {
            wizard?.Close();
            section.Close();
            UiShot.Pump();
            ModalManager.GetMethod("SweepStrayDims", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        }
    }
}
