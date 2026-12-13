using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Controls;

/// <summary>
/// Embeds a native WebView2 (Chromium/Edge) surface into the Avalonia visual tree
/// via <see cref="NativeControlHost"/>. WebView2 is a Win32 child window, not an
/// Avalonia control, so it cannot be hosted any other way on this platform.
/// </summary>
public sealed class WebView2Host : NativeControlHost
{
    private CoreWebView2Controller? _controller;
    private CoreWebView2Environment? _environment;
    private string? _pendingUrl;

    public event Action<CoreWebView2>? WebViewReady;
    public event Action<string>? InitializationFailed;

    public void Navigate(string url)
    {
        if (_controller?.CoreWebView2 is { } webView)
            webView.Navigate(url);
        else
            _pendingUrl = url;
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _destroyed = false; // 2026-10-27: хост могли прикрепить заново после Destroy
        _ = InitializeAsync(handle.Handle);
        return handle;
    }

    private async System.Threading.Tasks.Task InitializeAsync(IntPtr hwnd)
    {
        try
        {
            var userDataFolder = Path.Combine(
                NurMarketKassa.Services.AppPaths.Roaming,
                NurMarketKassa.Services.AppMode.DataFolderName, "WebView2");
            Directory.CreateDirectory(userDataFolder);

            _environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder)
                .ConfigureAwait(true);
            _controller = await _environment.CreateCoreWebView2ControllerAsync(hwnd).ConfigureAwait(true);
            // 2026-10-27 (утечки дескрипторов): окно закрыли, пока WebView2 создавался, — контроллер появился уже после Destroy и никто бы его не закрыл.
            if (_destroyed)
            {
                try { _controller.Close(); } catch { }
                _controller = null;
                return;
            }
            _controller.Bounds = PhysicalBounds();
            _controller.IsVisible = true;

            if (!string.IsNullOrWhiteSpace(_pendingUrl))
                _controller.CoreWebView2.Navigate(_pendingUrl);

            WebViewReady?.Invoke(_controller.CoreWebView2);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"WebView2 init failed: {ex}", "ERROR");
            InitializationFailed?.Invoke(ex.Message);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_controller is not null)
            _controller.Bounds = PhysicalBounds();
    }

    /// <summary>2026-12-12: граница WebView2 задаётся в физических пикселях, а Bounds хоста — в независимых от экрана (при масштабе 125–150 % видео занимало бы лишь часть окна).</summary>
    private System.Drawing.Rectangle PhysicalBounds()
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        return new System.Drawing.Rectangle(0, 0, (int)Math.Round(Bounds.Width * scale), (int)Math.Round(Bounds.Height * scale));
    }

    private bool _destroyed;

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _destroyed = true;
        try
        {
            _controller?.Close();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"WebView2 dispose failed: {ex}", "WARNING");
        }
        _controller = null;
        base.DestroyNativeControlCore(control);
    }
}
