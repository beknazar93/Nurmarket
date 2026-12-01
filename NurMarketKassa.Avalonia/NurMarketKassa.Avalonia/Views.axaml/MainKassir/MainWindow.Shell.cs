using NurMarketKassa.AvaloniaHost.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>Касса как главное окно после входа (см. IMainShell). PlaceOnPrimaryScreen у кассы
/// внутренний — наружу отдаётся через явную реализацию.</summary>
public partial class MainWindow : IMainShell
{
    void IMainShell.PlaceOnPrimaryScreen() => PlaceOnPrimaryScreen();

    /// <summary>2026-11-30 (задача H): окно не показано (вход отклонён — подписка истекла) — закрыть без вопросов и без сохранения состояния.</summary>
    void IMainShell.AbandonBeforeShow()
    {
        if (_windowDisposed)
            return;
        _abandonedBeforeShow = true;
        _allowMainWindowClose = true;
        try
        {
            Close();
        }
        finally
        {
            _allowMainWindowClose = false;
        }
    }
}
