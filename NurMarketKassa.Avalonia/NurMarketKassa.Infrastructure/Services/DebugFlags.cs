namespace NurMarketKassa.Services;

/// <summary>2026-12-28: переменные среды для проверки, открывающие платное, — только в отладочной сборке; в выпускной (Release) их как будто нет.</summary>
internal static class DebugFlags
{
    public static bool IsOn(string variable)
    {
#if DEBUG
        return System.Environment.GetEnvironmentVariable(variable) == "1";
#else
        return false;
#endif
    }
}
