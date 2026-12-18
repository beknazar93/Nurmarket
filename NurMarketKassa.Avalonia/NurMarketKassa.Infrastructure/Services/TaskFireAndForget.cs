namespace NurMarketKassa.Services;

/// <summary>2026-12-17 (аудит: тихие фоновые ошибки): фоновые задачи без await (<c>_ = Foo();</c>, <c>_ = Task.Run(...)</c>) при падении исчезали бесследно — в журнал не попадало ничего.
/// <see cref="FireAndForget"/> ведёт себя так же (никто не ждёт, поведение не меняется), но если задача упала, пишет в журнал строку «Фоновая задача … упала» (WARNING — уходит и в отчёт для поддержки).
/// Отмену (OperationCanceledException) за ошибку не считает.</summary>
public static class TaskFireAndForgetExtensions
{
    /// <param name="where">Что это за задача — коротко, для журнала («продажа: срок долга», «синхронизация: досылка»).</param>
    public static void FireAndForget(this Task task, string where)
    {
        if (task is null)
            return;
        if (task.IsCompleted)
        {
            LogIfFaulted(task, where);
            return;
        }
        _ = task.ContinueWith(t => LogIfFaulted(t, where), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void LogIfFaulted(Task t, string where)
    {
        if (!t.IsFaulted)
            return;
        try
        {
            var ex = t.Exception?.GetBaseException();
            if (ex is OperationCanceledException)
                return;
            PosLogger.Log($"Фоновая задача «{where}» упала: {ex?.GetType().Name}: {ex?.Message}", "WARNING");
        }
        catch
        {
            // журнал не должен ронять фоновую задачу
        }
    }
}
