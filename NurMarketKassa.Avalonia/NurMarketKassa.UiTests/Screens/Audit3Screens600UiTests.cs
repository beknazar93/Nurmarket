using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-23 (аудит №3 кассы, п. 10): эталоны 1024×600 (рабочая область 1024×560), ru и ky — возврат, закрытие смены, оплата долга, «Возврат без связи»
/// с длинными названиями (п. 7) и окно PIN владельца с проверкой на сервере (п. 8: «Проверяю PIN…» и ошибка в том же окне). Окно целиком в рабочей области,
/// поля не налезают, плюс снимок. Создать эталоны: test-safe.ps1 -Phase ui -UpdateSnapshots -Filter "FullyQualifiedName~Audit3Screens600UiTests".</summary>
[Collection("UiScenarios")]
public sealed class Audit3Screens600UiTests
{
    private static readonly Size Working = new(1024, 560); // экран 1024×600 без панели задач
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static IEnumerable<object[]> Cases()
    {
        foreach (var screen in new[] { "return-sale", "close-shift", "pay-debt", "offline-return" })
        foreach (var lang in UiShot.Languages)
            yield return [screen, lang];
    }

    private static Window Create(string screen) => screen switch
    {
        "return-sale" => new ReturnSaleDialog(),
        "close-shift" => new CloseShiftDialog(),
        "pay-debt" => PayDebtWithClient(),
        "offline-return" => OfflineReturnWithLongNames(),
        _ => throw new ArgumentOutOfRangeException(nameof(screen)),
    };

    /// <summary>Как DebtPaymentMethodUiTests: выбран клиент и один непогашенный чек — видны сумма и выбор способа оплаты.</summary>
    private static PayDebtDialog PayDebtWithClient()
    {
        var dialog = new PayDebtDialog();
        typeof(PayDebtDialog).GetProperty("SelectedClient", Any)!.SetValue(dialog, new ClientOption { Id = "c-1", DisplayName = "Нан · 099980" });
        dialog.DebtSales.Add(new DebtSaleRow
        {
            Id = "sale-1", DealId = "deal-1", Number = "1001", DateDisplay = "24.11.2026 13:55", FirstItemName = "Хлеб",
            Amount = 320, AmountDisplay = "320,00 сом", AmountToPayText = "320.00", SaleRemaining = 320, CreatedAt = new DateTimeOffset(2026, 11, 24, 13, 55, 0, TimeSpan.Zero),
        });
        return dialog;
    }

    /// <summary>«Возврат без связи» с чеком из памяти кассы, где у строк длинные названия (п. 7: поле количества уезжало за край).</summary>
    private static Window OfflineReturnWithLongNames()
    {
        var type = typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.OfflineOperationsWindow")!;
        var mode = Enum.Parse(type.GetNestedType("Mode", Any)!, "Return");
        var w = (Window)Activator.CreateInstance(type, Any, null, [mode, null], null)!;
        var sale = new OfflineSaleSnapshot
        {
            SaleRef = "local-1", IsLocal = true, ReceiptNumber = "2105", Method = "cash", Total = 1690, LinesTotal = 1690, PaidCash = 1690,
            CreatedAt = new DateTimeOffset(2026, 12, 23, 10, 15, 0, TimeSpan.Zero),
            Lines =
            [
                new OfflineSaleLine { Key = "0", Name = "Стиральный порошок «Ариэль» автомат горная свежесть 4,5 кг (большая пачка)", Quantity = 1, UnitPrice = 1250, LineTotal = 1250 },
                new OfflineSaleLine { Key = "1", Name = "Сыр российский весовой, нарезка ломтиками, упаковка с застёжкой", Quantity = 2.2, UnitPrice = 200, LineTotal = 440 },
            ],
        };
        type.GetField("_sales", Any)!.SetValue(w, new List<OfflineSaleSnapshot> { sale });
        var list = (ListBox)type.GetField("_salesList", Any)!.GetValue(w)!;
        list.ItemsSource = new[] { (string)type.GetMethod("SaleTitle", Any)!.Invoke(w, [sale])! };
        list.SelectedIndex = 0;
        return w;
    }

    private static void FitToScreen(Window dialog) =>
        typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit")!
            .GetMethod("OnWindowOpened", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [dialog]);

    private static void AssertFits(Window dialog, string name)
    {
        dialog.Bounds.Height.Should().BeLessThanOrEqualTo(Working.Height + 1, $"{name}: окно в рабочей области по высоте");
        dialog.Bounds.Width.Should().BeLessThanOrEqualTo(Working.Width + 1, $"{name}: окно в рабочей области по ширине");
        foreach (var c in dialog.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox && c.IsEffectivelyVisible && c.Bounds.Width > 1))
        {
            if (c.TransformToVisual(dialog) is not { } m)
                continue;
            var r = new Rect(c.Bounds.Size).TransformToAABB(m);
            r.Right.Should().BeLessThanOrEqualTo(dialog.Bounds.Width + 0.5, $"{name}: {c.GetType().Name} «{c.Name}» не выходит за правый край: {r}");
        }
        FormFieldsOverlapUiTests.FindViolations(dialog, name).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{name}: поля и подписи не налезают");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Screen_1024x600_FitsAndMatchesBaseline(string screen, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiFake.Reset();
        UiFake.Server.Json("GET", "/api/main/clients/", 200, "{\"count\":0,\"next\":null,\"previous\":null,\"results\":[]}");
        UiFake.Server.Json("GET", "/api/main/clients/debtors/", 200, "[]");
        UiShot.Setup(UiTheme.Light, lang);
        var code = lang == AppLanguage.Kyrgyz ? "ky" : "ru";
        var name = $"a3-{screen}-light-{code}-1024x600";
        ModalShell.WorkingAreaForTests = Working;
        var owner = new Window { Width = Working.Width, Height = Working.Height };
        owner.Show();
        UiShot.Pump();
        Window? dialog = null;
        try
        {
            dialog = Create(screen);
            // «Возврат» открывается развёрнутым (WindowState=Maximized) — на кассе он занимает рабочую область; в Headless экран 1920×1280, поэтому размер задаём сами.
            var maximized = dialog.WindowState == WindowState.Maximized;
            if (maximized)
            {
                dialog.WindowState = WindowState.Normal;
                dialog.Width = Working.Width;
                dialog.Height = Working.Height;
            }
            dialog.Show(owner);
            UiShot.Settle(8, 40);
            if (maximized)
            {
                dialog.WindowState = WindowState.Normal;
                dialog.Width = Working.Width;
                dialog.Height = Working.Height;
                UiShot.Settle(4, 40);
            }
            FitToScreen(dialog);
            UiShot.Settle(10, 40);
            dialog.FocusManager?.ClearFocus(); // каретка не должна попадать в снимок
            UiShot.Settle(4, 40);

            if (screen == "offline-return")
            {
                var qty = dialog.GetVisualDescendants().OfType<TextBox>().Where(t => t.Classes.Contains("digits") && t.IsEffectivelyVisible).ToList();
                qty.Should().HaveCount(2, $"{name}: у каждой строки чека — поле количества");
            }
            AssertFits(dialog, name);

            var problem = UiShot.Shoot(dialog, name);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            try { dialog?.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ п. 8: цепочка PIN владельца в одном окне

    private static PasswordPromptDialog PinDialog(Func<string, Task<CodeCheckReply>> check)
    {
        var dialog = new PasswordPromptDialog(
            Tr.T("PIN владельца", "Ээсинин PIN коду", "Owner PIN", "Sahip PIN'i", "Egasining PIN kodi"),
            Tr.T("Чек старше 7 суток. Введите PIN владельца, чтобы провести продажу.", "Чек 7 күндөн эски. Сатууну өткөрүү үчүн ээсинин PIN кодун киргизиңиз.",
                "The receipt is older than 7 days. Enter the owner PIN to post the sale.", "Fiş 7 günden eski. Satışı işlemek için sahip PIN'ini girin.",
                "Chek 7 kundan eski. Sotuvni o'tkazish uchun egasining PIN kodini kiriting."),
            _ => false);
        typeof(PasswordPromptDialog).GetMethod("UseServerCheck", Any)!.Invoke(dialog, [check, 3]);
        return dialog;
    }

    private static void Confirm(PasswordPromptDialog d, string pin)
    {
        d.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PasswordBox").Text = pin;
        typeof(PasswordPromptDialog).GetMethod("TryConfirm", Any)!.Invoke(d, null);
        UiShot.Settle(3, 20);
    }

    private static TextBlock Block(Window w, string name) => w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == name);

    public static IEnumerable<object[]> Langs() => UiShot.Languages.Select(l => new object[] { l });

    [AvaloniaTheory]
    [MemberData(nameof(Langs))]
    public async Task OwnerPin_CheckingThenError_InTheSameWindow_OneMessage(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(UiTheme.Light, lang);
        var code = lang == AppLanguage.Kyrgyz ? "ky" : "ru";
        ModalShell.WorkingAreaForTests = Working;
        var owner = new Window { Width = Working.Width, Height = Working.Height };
        owner.Show();
        UiShot.Pump();
        var calls = 0;
        var answer = new TaskCompletionSource<CodeCheckReply>();
        var dialog = PinDialog(_ => { calls++; return answer.Task; });
        try
        {
            dialog.Show(owner);
            UiShot.Settle(6, 30);
            FitToScreen(dialog);
            // 2026-12-28: рамка и фон поля меняются 0,55 с — снимок ловил середину перехода и зависел от загрузки ПК; в снимке переходы выключены.
            foreach (var frame in dialog.GetVisualDescendants().OfType<Border>().Where(x => x.Name == "PART_BorderElement")) frame.Transitions = null;
            UiShot.Settle(4, 30);

            // пустой ввод — подсказка, сервер не спрашиваем
            Confirm(dialog, "");
            calls.Should().Be(0, "пустой PIN на сервер не уходит");
            Block(dialog, "ErrorText").IsVisible.Should().BeTrue();

            Confirm(dialog, "1234");
            calls.Should().Be(1);
            ((bool)typeof(PasswordPromptDialog).GetProperty("IsChecking", Any)!.GetValue(dialog)!).Should().BeTrue();
            Block(dialog, "StatusText").IsVisible.Should().BeTrue("«Проверяю PIN…» — в том же окне");
            Block(dialog, "ErrorText").IsVisible.Should().BeFalse("во время проверки старой ошибки нет");
            UiDrive.Find<Button>(dialog, "ConfirmButton").IsEnabled.Should().BeFalse("повторное нажатие не шлёт второй запрос");
            Confirm(dialog, "1234");
            calls.Should().Be(1, "пока идёт проверка, второй запрос не уходит");
            dialog.FocusManager?.ClearFocus();
            UiShot.Settle(2, 30);
            AssertFits(dialog, $"pin-checking-{code}");
            UiShot.Shoot(dialog, $"a3-pin-checking-light-{code}-1024x600").Should().BeNull();

            var wrong = Tr.T("Неверный PIN. Осталось попыток: 2.", "PIN туура эмес. Калган аракет: 2.", "Wrong PIN. Attempts left: 2.", "Yanlış PIN. Kalan deneme: 2.", "PIN noto'g'ri. Qolgan urinishlar: 2.");
            answer.SetResult(new CodeCheckReply(false, wrong, true));
            UiShot.Settle(6, 30);
            dialog.IsVisible.Should().BeTrue("неверный PIN — окно остаётся, можно ввести ещё раз");
            Block(dialog, "StatusText").IsVisible.Should().BeFalse();
            Block(dialog, "ErrorText").IsVisible.Should().BeTrue();
            Block(dialog, "ErrorText").Text.Should().Be(wrong, "одно сообщение об ошибке — в этом же окне, без второго окна");
            UiDrive.Find<Button>(dialog, "ConfirmButton").IsEnabled.Should().BeTrue();
            dialog.FocusManager?.ClearFocus();
            UiShot.Settle(2, 30);
            AssertFits(dialog, $"pin-wrong-{code}");
            UiShot.Shoot(dialog, $"a3-pin-wrong-light-{code}-1024x600").Should().BeNull();

            // верный PIN закрывает окно
            answer = new TaskCompletionSource<CodeCheckReply>();
            Confirm(dialog, "4321");
            answer.SetResult(CodeCheckReply.Accepted);
            UiShot.Settle(6, 30);
            dialog.IsVisible.Should().BeFalse("PIN принят — окно закрыто");
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            try { dialog.Close(); } catch { /* уже закрыто */ }
            owner.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task OwnerPin_LateAnswerAfterCancel_ConfirmsNothing()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var answer = new TaskCompletionSource<CodeCheckReply>();
        var dialog = PinDialog(_ => answer.Task);
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        UiShot.Pump();
        var shown = dialog.ShowDialog<bool?>(owner);
        UiShot.Settle(4, 20);
        Confirm(dialog, "1234");
        dialog.Close(false); // кассир нажал «Отмена», пока сервер думал
        UiShot.Settle(2, 20);
        answer.SetResult(CodeCheckReply.Accepted);
        UiShot.Settle(4, 20);
        dialog.IsVisible.Should().BeFalse();
        shown.IsCompleted.Should().BeTrue();
        var result = await shown;
        owner.Close();
        UiShot.Pump();
        result.Should().NotBe(true, "поздний ответ «верно» после отмены ничего не подтверждает");
    }
}
