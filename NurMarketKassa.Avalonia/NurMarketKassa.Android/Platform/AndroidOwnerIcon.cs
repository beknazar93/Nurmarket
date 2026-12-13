using Android.App;
using Android.Content;
using Android.Content.PM;
using NurMarketKassa.Services;

namespace NurMarketKassa.Droid;

/// <summary>2026-12-10, владелец: «на андройде сделай оптимизацию» — на «Старте», «Мини», «Своём» программа владельца не нужна, всё в кассе.
/// Значок «NurCRM Владелец» (OwnerActivity) включается и выключается через PackageManager; сама программа и её данные остаются.
/// Правила — OwnerShortcutFlow / OwnerIconHost (общий код).</summary>
internal sealed class AndroidOwnerIcon : NurMarketKassa.AvaloniaHost.Services.IOwnerIconPlatform
{
    private readonly Context _context;

    public AndroidOwnerIcon(Context context) => _context = context;

    private ComponentName Component => new(_context, Java.Lang.Class.FromType(typeof(OwnerActivity)));

    public bool Enabled
    {
        get
        {
            try
            {
                var state = _context.PackageManager!.GetComponentEnabledSetting(Component);
                // Default — как в манифесте (включён)
                return state is ComponentEnabledState.Default or ComponentEnabledState.Enabled;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Android: состояние значка владельца не прочитано — {ex.Message}", "WARNING");
                return true;
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            _context.PackageManager!.SetComponentEnabledSetting(Component,
                enabled ? ComponentEnabledState.Default : ComponentEnabledState.Disabled, ComponentEnableOption.DontKillApp);
            PosLogger.Log(enabled ? "Android: значок «NurCRM Владелец» включён." : "Android: значок «NurCRM Владелец» скрыт (тариф с разделами в кассе).", "INFO");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: значок владельца не изменён — {ex.Message}", "WARNING");
        }
    }

    public bool FirstInstall
    {
        get
        {
            try
            {
#pragma warning disable CA1422 // GetPackageInfo(string, int) устарел с Android 13, но работает
                var info = _context.PackageManager!.GetPackageInfo(_context.PackageName!, 0);
#pragma warning restore CA1422
                return info is not null && info.FirstInstallTime == info.LastUpdateTime;
            }
            catch
            {
                return false; // не знаем — считаем обновлением: значок не трогаем без вопроса
            }
        }
    }

    internal static bool OwnerProcessRunning(Context context)
    {
        try
        {
            var manager = (ActivityManager?)context.GetSystemService(Context.ActivityService);
            var name = context.PackageName + ":owner";
            return manager?.RunningAppProcesses?.Any(p => p.ProcessName == name) ?? true;
        }
        catch
        {
            return true; // проверить нельзя — как «запущена»: ничего не прячем
        }
    }

    public void Launch()
    {
        try
        {
            var intent = new Intent(_context, typeof(OwnerActivity));
            intent.AddFlags(ActivityFlags.NewTask);
            _context.StartActivity(intent);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: программа владельца не открыта — {ex.Message}", "WARNING");
        }
    }
}
