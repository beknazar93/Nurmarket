using System.Reflection;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (живая проверка): бралась версия сборки Infrastructure, а она не задана — серверу уходило «kassa/1.0.0» и «owner/1.0.0». Версия программы задана
/// в csproj приложения; на Windows, Linux и Android это сборка с одним именем «NurMarketKassa.Avalonia» — берём её (GetEntryAssembly на Android пуст).</summary>
public static class AppVersionInfo
{
    private const string AppAssemblyName = "NurMarketKassa.Avalonia";
    private static Assembly? _app;

    /// <summary>Сборка программы; в модульных тестах без приложения — эта (Infrastructure).</summary>
    private static Assembly Current
    {
        get
        {
            _app ??= Array.Find(AppDomain.CurrentDomain.GetAssemblies(), a => string.Equals(a.GetName().Name, AppAssemblyName, StringComparison.Ordinal));
            return _app ?? Assembly.GetExecutingAssembly();
        }
    }

    public static Version CurrentVersion => Current.GetName().Version ?? new Version(0, 0, 0, 0);

    public static string CurrentVersionLabel
    {
        get
        {
            var asm = Current;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var i = info.IndexOf('+', StringComparison.Ordinal);
                return i > 0 ? info[..i].Trim() : info.Trim();
            }

            var v = asm.GetName().Version;
            return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }
}
