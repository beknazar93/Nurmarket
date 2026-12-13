using Android.Opengl;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.Droid;

/// <summary>2026-12-13 (аудит 13.12, А-9): имя видеокарты Android (GL_VENDOR / GL_RENDERER) для строки «Отрисовка» в журнале — по нему видно Mali/Adreno
/// или программную отрисовку (Android Emulator Host, «llvmpipe», «Software»). Для этого поднимается временный контекст OpenGL ES 2 (экран 1×1 в памяти) в
/// фоновом потоке; общий EGL-дисплей процесса НЕ закрываем (его делит отрисовка Avalonia). Любой сбой — пустая строка.</summary>
internal static class AndroidGpuInfo
{
    public static void Install() => RenderInfo.AndroidGpuNameProvider = Query;

    private static string Query()
    {
        EGLDisplay? display = null;
        EGLContext? context = null;
        EGLSurface? surface = null;
        try
        {
            display = EGL14.EglGetDisplay(EGL14.EglDefaultDisplay);
            var version = new int[2];
            if (display is null || !EGL14.EglInitialize(display, version, 0, version, 1))
                return "";
            var configs = new EGLConfig?[1];
            var count = new int[1];
            var attribs = new[]
            {
                EGL14.EglRenderableType, EGL14.EglOpenglEs2Bit,
                EGL14.EglSurfaceType, EGL14.EglPbufferBit,
                EGL14.EglNone,
            };
            if (!EGL14.EglChooseConfig(display, attribs, 0, configs, 0, 1, count, 0) || count[0] < 1 || configs[0] is null)
                return "";
            context = EGL14.EglCreateContext(display, configs[0], EGL14.EglNoContext, new[] { EGL14.EglContextClientVersion, 2, EGL14.EglNone }, 0);
            surface = EGL14.EglCreatePbufferSurface(display, configs[0], new[] { EGL14.EglWidth, 1, EGL14.EglHeight, 1, EGL14.EglNone }, 0);
            if (context is null || surface is null || !EGL14.EglMakeCurrent(display, surface, surface, context))
                return "";
            var vendor = GLES20.GlGetString(GLES20.GlVendor)?.Trim();
            var renderer = GLES20.GlGetString(GLES20.GlRenderer)?.Trim();
            return string.Join(" ", new[] { vendor, renderer }.Where(x => !string.IsNullOrEmpty(x)));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: видеокарта не определена — {ex.Message}", "WARNING");
            return "";
        }
        finally
        {
            try
            {
                if (display is not null)
                {
                    EGL14.EglMakeCurrent(display, EGL14.EglNoSurface, EGL14.EglNoSurface, EGL14.EglNoContext);
                    if (surface is not null)
                        EGL14.EglDestroySurface(display, surface);
                    if (context is not null)
                        EGL14.EglDestroyContext(display, context);
                }
            }
            catch { /* уборка временного контекста — сбой не важен */ }
        }
    }
}
