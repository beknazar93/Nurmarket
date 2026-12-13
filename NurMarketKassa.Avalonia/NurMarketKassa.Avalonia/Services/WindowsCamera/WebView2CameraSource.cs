using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Microsoft.Web.WebView2.Core;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов» для Windows): источник кадров на WebView2 + getUserMedia.
/// Страница сканера (<see cref="Page"/>) лежит в программе и отдаётся самому окну по условному адресу https://nurmarket-camera.local/ (https нужен браузеру
/// для доступа к камере) — интернет не нужен, наружу страница не ходит (чужие адреса запрещены). Доступ к камере выдаётся программно, только этой странице.
/// Видео показывает сам WebView2; кадры (серые, ≤ 800 px, ~6 в секунду, по одному — следующий после «next») страница шлёт в C# сообщением,
/// разбор — в окне (ZXing, в фоне). Выключение камеры: страница на «stop» и «about:blank» останавливает дорожки видео (track.stop()).</summary>
internal sealed class WebView2CameraSource : ICameraScanSource
{
    internal const string HostName = "nurmarket-camera.local";
    private const string PageUrl = "https://" + HostName + "/scan.html";

    private readonly WebView2Host _host = new() { MinHeight = 120 };
    private CoreWebView2? _web;
    private bool _pageReady;
    private bool _wantStart;
    private string? _startId;
    private bool _disposed;

    public Control Preview => _host;

    public event Action<CameraFrame>? FrameReceived;
    public event Action<IReadOnlyList<CameraDeviceInfo>, string?>? DevicesChanged;
    public event Action? Started;
    public event Action<CameraProblem, string?>? Failed;

    public WebView2CameraSource()
    {
        _host.WebViewReady += OnReady;
        _host.InitializationFailed += OnInitFailed;
    }

    public void Start(string? deviceId)
    {
        _startId = deviceId;
        _wantStart = true;
        if (_pageReady)
            Send("start|" + (deviceId ?? ""));
    }

    public void RequestNextFrame() => Send("next");

    private void Send(string message)
    {
        if (_disposed || _web is null)
            return;
        try { _web.PostWebMessageAsString(message); }
        catch (Exception ex) { PosLogger.Log($"Камера-сканер: сообщение странице не ушло ({ex.GetType().Name}).", "WARNING"); }
    }

    private void OnInitFailed(string message)
    {
        if (_disposed)
            return;
        // Нет Evergreen Runtime: «Couldn't find a compatible Webview2 Runtime installation» / 0x80070002.
        var noRuntime = message.Contains("Runtime", StringComparison.OrdinalIgnoreCase) || message.Contains("0x80070002", StringComparison.OrdinalIgnoreCase)
            || message.Contains("WebView2", StringComparison.OrdinalIgnoreCase);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Failed?.Invoke(noRuntime ? CameraProblem.NoRuntime : CameraProblem.Failed, message));
    }

    private void OnReady(CoreWebView2 web)
    {
        if (_disposed)
            return;
        _web = web;
        try
        {
            var s = web.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.IsStatusBarEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsBuiltInErrorPageEnabled = false;
            web.AddWebResourceRequestedFilter("https://" + HostName + "/*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += OnResource;
            web.PermissionRequested += OnPermission;
            web.NavigationStarting += (_, e) =>
            {
                if (!_disposed && !IsOwnUri(e.Uri))
                    e.Cancel = true; // страница сканера никуда не уходит
            };
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.WebMessageReceived += OnMessage;
            web.Navigate(PageUrl);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Камера-сканер: страница не открылась: {ex}", "WARNING");
            Failed?.Invoke(CameraProblem.Failed, ex.Message);
        }
    }

    private static bool IsOwnUri(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && string.Equals(u.Host, HostName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Камера — только нашей странице; всё остальное (микрофон, геопозиция…) — отказ.</summary>
    private void OnPermission(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        var ok = e.PermissionKind == CoreWebView2PermissionKind.Camera && IsOwnUri(e.Uri);
        e.State = ok ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        e.Handled = true;
    }

    private void OnResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_web is null)
            return;
        var own = Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u) && string.Equals(u.AbsolutePath, "/scan.html", StringComparison.OrdinalIgnoreCase);
        var body = own ? Encoding.UTF8.GetBytes(Page) : [];
        e.Response = _web.Environment.CreateWebResourceResponse(new MemoryStream(body), own ? 200 : 404, own ? "OK" : "Not Found",
            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed)
            return;
        string msg;
        try { msg = e.TryGetWebMessageAsString(); }
        catch { return; }
        if (string.IsNullOrEmpty(msg))
            return;
        try
        {
            if (msg.StartsWith("f|", StringComparison.Ordinal))
                OnFrame(msg);
            else if (msg == "ready")
            {
                _pageReady = true;
                if (_wantStart)
                    Send("start|" + (_startId ?? ""));
            }
            else if (msg == "ok")
                Started?.Invoke();
            else if (msg.StartsWith("dev|", StringComparison.Ordinal))
                OnDevices(msg[4..]);
            else if (msg.StartsWith("err|", StringComparison.Ordinal))
                OnError(msg[4..]);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Камера-сканер: сообщение страницы не разобрано ({ex.GetType().Name}).", "WARNING");
        }
    }

    /// <summary>f|ширина|высота|base64(яркость).
    /// 2026-12-13 (аудит К-2): заголовок читаем здесь (UI-поток), а разбор base64 (~480 КБ текста, ~6 раз в секунду) — в фоне, в буфер из ArrayPool (не новый массив на каждый кадр).
    /// Готовый кадр возвращается на UI-поток; буфер отдаёт обратно тот, кто разобрал кадр (<see cref="CameraFrame.Release"/>).</summary>
    private void OnFrame(string msg)
    {
        var p1 = msg.IndexOf('|', 2);
        var p2 = p1 < 0 ? -1 : msg.IndexOf('|', p1 + 1);
        if (p2 < 0 || !int.TryParse(msg.AsSpan(2, p1 - 2), out var w) || !int.TryParse(msg.AsSpan(p1 + 1, p2 - p1 - 1), out var h))
        {
            RequestNextFrame();
            return;
        }
        if (w < 16 || h < 16 || w > 4096 || h > 4096)
        {
            RequestNextFrame();
            return;
        }
        var size = w * h;
        var start = p2 + 1;
        _ = Task.Run(() =>
        {
            var luma = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
            var ok = false;
            try
            {
                ok = Convert.TryFromBase64Chars(msg.AsSpan(start), luma.AsSpan(0, size), out var written) && written == size;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Камера-сканер: кадр не разобран ({ex.GetType().Name}).", "WARNING");
            }
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!ok || _disposed)
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(luma);
                    if (!_disposed)
                        RequestNextFrame();
                    return;
                }
                // 2026-12-13 (аудит Н-6): на кадры никто не подписан — буфер сразу в пул (раньше его подбирал сборщик мусора, а пул работал впустую)
                if (FrameReceived is not { } handler)
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(luma);
                    return;
                }
                handler(new CameraFrame(luma, w, h, () => System.Buffers.ArrayPool<byte>.Shared.Return(luma)));
            });
        });
    }

    private void OnDevices(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<CameraDeviceInfo>();
        if (doc.RootElement.TryGetProperty("list", out var arr))
            foreach (var item in arr.EnumerateArray())
                list.Add(new CameraDeviceInfo(item.GetProperty("id").GetString() ?? "", item.GetProperty("name").GetString() ?? ""));
        var cur = doc.RootElement.TryGetProperty("cur", out var c) ? c.GetString() : null;
        DevicesChanged?.Invoke(list, cur);
    }

    /// <summary>err|имя ошибки браузера|сообщение.</summary>
    private void OnError(string text)
    {
        var parts = text.Split('|', 2);
        var name = parts[0];
        var detail = parts.Length > 1 ? parts[1] : "";
        var problem = name switch
        {
            "NotAllowedError" or "SecurityError" or "PermissionDeniedError" => CameraProblem.Denied,
            "NotFoundError" or "DevicesNotFoundError" or "OverconstrainedError" => CameraProblem.NoCamera,
            "NotReadableError" or "TrackStartError" or "AbortError" => CameraProblem.Busy,
            _ => CameraProblem.Failed,
        };
        Failed?.Invoke(problem, name + ": " + detail);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            // Освобождаем камеру сразу: страница останавливает дорожки на «stop», «about:blank» уничтожает её; сам WebView2 закроется вместе с окном.
            _web?.PostWebMessageAsString("stop");
            _web?.Navigate("about:blank");
        }
        catch { /* окно уже закрывается */ }
        _host.WebViewReady -= OnReady;
        _host.InitializationFailed -= OnInitFailed;
    }

    /// <summary>Страница сканера. Видео — на весь экран окна WebView2; кадры — серые, длинная сторона ≤ 800 px, ~6 в секунду, по одному (ждём «next», запасной срок 2 с).</summary>
    internal const string Page = """
<!DOCTYPE html>
<html><head><meta charset="utf-8"><title>camera</title>
<style>
html,body{margin:0;height:100%;background:#000;overflow:hidden}
video{width:100%;height:100%;object-fit:contain;background:#000;display:block}
</style></head>
<body><video id="v" autoplay muted playsinline></video><canvas id="c" style="display:none"></canvas>
<script>
(function () {
  var MAX = 800, EVERY = 150;
  var v = document.getElementById('v'), c = document.getElementById('c');
  var ctx = c.getContext('2d', { willReadFrequently: true });
  var stream = null, timer = 0, ready = true, lastSent = 0, gen = 0;
  function post(s) { try { window.chrome.webview.postMessage(s); } catch (e) { } }
  function stop() {
    gen++;
    if (timer) { clearInterval(timer); timer = 0; }
    if (stream) { stream.getTracks().forEach(function (t) { try { t.stop(); } catch (e) { } }); stream = null; }
    try { v.srcObject = null; } catch (e) { }
  }
  async function devices() {
    var all = await navigator.mediaDevices.enumerateDevices();
    return all.filter(function (d) { return d.kind === 'videoinput'; }).map(function (d) { return { id: d.deviceId, name: d.label }; });
  }
  async function open(id) {
    var video = { width: { ideal: 1280 }, height: { ideal: 720 } };
    if (id) video.deviceId = { exact: id };
    return navigator.mediaDevices.getUserMedia({ video: video, audio: false });
  }
  async function start(id) {
    stop();
    var my = gen;
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { post('err|Failed|mediaDevices unavailable'); return; }
    try {
      var before = await devices();
      if (before.length === 0) { post('err|NotFoundError|no videoinput'); return; }
      try { stream = await open(id); }
      catch (e) { if (id && (e.name === 'OverconstrainedError' || e.name === 'NotFoundError')) stream = await open(''); else throw e; }
      if (my !== gen) { stream.getTracks().forEach(function (t) { t.stop(); }); stream = null; return; }
      var track = stream.getVideoTracks()[0];
      track.onended = function () { if (my === gen) post('err|NotFoundError|track ended'); };
      v.srcObject = stream;
      await v.play();
      var list = await devices();
      var cur = (track.getSettings() || {}).deviceId || '';
      post('dev|' + JSON.stringify({ cur: cur, list: list }));
      post('ok');
      ready = true; lastSent = 0;
      timer = setInterval(grab, EVERY);
    } catch (e) { post('err|' + (e && e.name ? e.name : 'Failed') + '|' + (e && e.message ? e.message : '')); }
  }
  function grab() {
    var now = Date.now();
    if (!stream || !v.videoWidth || v.paused) return;
    if (!ready && now - lastSent < 2000) return;
    var s = Math.min(1, MAX / Math.max(v.videoWidth, v.videoHeight));
    var w = Math.max(16, Math.round(v.videoWidth * s)), h = Math.max(16, Math.round(v.videoHeight * s));
    c.width = w; c.height = h;
    ctx.drawImage(v, 0, 0, w, h);
    var px = ctx.getImageData(0, 0, w, h).data, gray = new Uint8Array(w * h);
    for (var i = 0, p = 0; i < gray.length; i++, p += 4) gray[i] = (px[p] * 77 + px[p + 1] * 150 + px[p + 2] * 29) >> 8;
    ready = false; lastSent = now;
    var r = new FileReader();
    r.onload = function () { var d = String(r.result); post('f|' + w + '|' + h + '|' + d.substring(d.indexOf(',') + 1)); };
    r.readAsDataURL(new Blob([gray]));
  }
  window.chrome.webview.addEventListener('message', function (e) {
    var m = String(e.data);
    if (m === 'next') ready = true;
    else if (m === 'stop') stop();
    else if (m.indexOf('start|') === 0) start(m.substring(6));
  });
  window.addEventListener('pagehide', stop);
  post('ready');
})();
</script></body></html>
""";
}
