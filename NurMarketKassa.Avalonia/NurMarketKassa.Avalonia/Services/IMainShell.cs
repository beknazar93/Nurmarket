namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>Главное окно после входа: касса (MainWindow) или программа владельца
/// (OwnerShellWindow) — см. NurMarketKassa.Services.AppMode и App.ResolveMainShell.</summary>
public interface IMainShell
{
    /// <summary>False — открывать окно нельзя (например, подписка NurCRM не оплачена).</summary>
    Task<bool> InitializeApplicationAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    void PlaceOnPrimaryScreen();

    /// <summary>2026-11-30 (задача H): InitializeApplicationAsync вернул false (подписка истекла) — созданное, но не показанное окно закрывается
    /// тихо: без вопросов «Выйти / Подождать», без записи состояния кассы (оно ещё не загружалось) и со снятием подписок на статические события.</summary>
    void AbandonBeforeShow();
}
