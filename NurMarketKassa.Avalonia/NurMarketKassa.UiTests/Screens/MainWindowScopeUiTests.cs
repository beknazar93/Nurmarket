using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-28 (память): «Выйти» и новый вход создают новое окно кассы в том же хосте служб. Прежнее окно после закрытия обязано уйти из памяти:
/// модели окна (transient IDisposable) не должны оставаться в корневом контейнере. Окно берётся тем же путём, что в программе (App.CreateMainWindow).</summary>
[Collection("UiScenarios")]
public sealed class MainWindowScopeUiTests
{
    [AvaloniaFact]
    public async Task ClosedMainWindow_AfterRelogin_IsCollected()
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        // Вопрос «Какой у вас магазин?» первого запуска ждёт загрузки компании до 30 с и на это время держит окно — это ожидание, а не утечка: выключаем.
        var askSphere = UserPreferences.Instance.MarketSphereChoicePending;
        UserPreferences.Instance.MarketSphereChoicePending = false;
        var first = OpenAndClose();
        // Второй вход: новое окно забирает себе статические «последнее окно» (SyncCenter.ShiftRefresher, сообщения смены).
        var second = OpenAndClose();
        await TestHost.QuiesceAsync();
        UserPreferences.Instance.MarketSphereChoicePending = askSphere;

        for (var i = 0; i < 100 && first.IsAlive; i++)
        {
            // разовые таймеры окна (проверка полного экрана через 1,5 с) срабатывают только когда поток интерфейса отпущен — ждём через await
            await Task.Delay(50);
            UiShot.Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        first.IsAlive.Should().BeFalse("закрытое окно кассы держит память после нового входа" + (first.Target is { } held ? ": " + HeapPath.Find(held) : ""));
        second.Should().NotBeNull();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndClose()
    {
        var create = typeof(NurMarketKassa.AvaloniaHost.App).GetMethod("CreateMainWindow", BindingFlags.NonPublic | BindingFlags.Static)!;
        var window = (MainWindow)create.Invoke(null, null)!;
        window.Show();
        UiShot.Settle(8, 40);
        // как NavigateToLoginAsync при «Выйти»: закрытие без вопроса о смене
        typeof(MainWindow).GetField("_allowMainWindowClose", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, true);
        window.Close();
        UiShot.Pump();
        return new WeakReference(window);
    }
}
