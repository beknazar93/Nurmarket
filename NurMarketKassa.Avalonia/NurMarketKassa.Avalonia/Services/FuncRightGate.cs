using System;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-07: проверка нового права сотрудника перед действием. Закрывает только явный запрет сервера (<see cref="FuncRights.IsDenied"/>) — с понятным сообщением.</summary>
public static class FuncRightGate
{
    /// <summary>Сообщение об отказе. Стенд проверок подменяет его; в программе — PosAlertDialog.</summary>
    public static Action<Window?, string, string> Alert = (owner, title, text) => PosAlertDialog.Show(owner, title, text, PosAlertKind.Warning);

    /// <summary>true — можно продолжать; false — право явно отключено, сообщение уже показано.</summary>
    public static bool Allow(Window? owner, string code)
    {
        if (!FuncRights.IsDenied(code))
            return true;
        PosLogger.Log($"Право {code} отключено сотруднику — действие не выполняется.", "INFO");
        Alert(owner, Tr.T("Нет доступа", "Укук жок", "No access", "Erişim yok", "Ruxsat yo'q"), FuncRights.DeniedMessage(code));
        return false;
    }
}
