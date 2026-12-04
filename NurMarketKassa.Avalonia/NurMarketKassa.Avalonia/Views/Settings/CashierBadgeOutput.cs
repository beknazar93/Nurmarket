using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using SkiaSharp;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-01 (1.18.0): выбор принтера A4 для печати бейджа кассира — список принтеров, «Напечатать» / «Отмена». Принтер по умолчанию выбран заранее.
/// Результат — <see cref="Printer"/> (null — отмена).</summary>
internal sealed class CashierBadgePrinterDialog : Window
{
    private readonly ComboBox _printers = new() { MinHeight = 44, MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Stretch };
    public string? Printer { get; private set; }

    public CashierBadgePrinterDialog(IReadOnlyList<string> printers, string? preferred, string? title = null, string? note = null) // 2026-12-04: заголовок и подсказка — для «Памятки входа»
    {
        Title = title ?? Tr.T("Печать бейджа на A4", "Бейджди A4 барагына басуу", "Print the badge on A4", "Rozeti A4'e yazdır", "Beydjni A4 ga chop etish");
        SectionCards.AsModal(this, 520);
        _printers.ItemsSource = printers;
        _printers.SelectedItem = preferred is not null && printers.Contains(preferred) ? preferred : printers.FirstOrDefault();
        Avalonia.Automation.AutomationProperties.SetName(_printers, Tr.T("Принтер", "Принтер", "Printer", "Yazıcı", "Printer"));
        var label = new TextBlock { Text = Tr.T("Принтер", "Принтер", "Printer", "Yazıcı", "Printer"), FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushTextSoft"));
        var hint = new TextBlock
        {
            Text = note ?? Tr.T("Бумага A4, масштаб 100 %. Бейдж печатается в верхней части листа — вырежьте по пунктирной линии.",
                "A4 кагаз, масштаб 100 %. Бейдж барактын жогорку бөлүгүнө басылат — үзүк сызык боюнча кесиңиз.",
                "A4 paper, 100 % scale. The badge is printed in the upper part of the sheet — cut along the dashed line.",
                "A4 kağıt, %100 ölçek. Rozet sayfanın üst kısmına basılır — kesik çizgi boyunca kesin.",
                "A4 qog'oz, masshtab 100 %. Beydj varaqning yuqori qismiga chop etiladi — uzuq chiziq bo'ylab kesing."),
            FontSize = 13, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        var content = new StackPanel { Spacing = 8, Children = { label, _printers, hint } };
        var cancel = SectionCards.Cancel(Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        cancel.Click += (_, _) => Close();
        var ok = SectionCards.Primary(Tr.T("Напечатать", "Басып чыгаруу", "Print", "Yazdır", "Chop etish"), isDefault: true);
        ok.Click += (_, _) =>
        {
            Printer = _printers.SelectedItem as string;
            Close(Printer is not null);
        };
        Content = SectionCards.Shell(Title!, null, content, SectionCards.Buttons(cancel, ok));
    }
}

/// <summary>2026-12-01 (1.18.0): картинка бейджа в буфер обмена. Windows — точечный рисунок (CF_DIB) и PNG одновременно (WhatsApp/Telegram/Word вставляют как картинку);
/// Linux — файл PNG во временной папке (удаляется при закрытии окна). Android: пункта нет (<see cref="Supported"/> = false).</summary>
internal static class CashierBadgeClipboard
{
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr mem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr mem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr mem);

    private const uint CfDib = 8, GmemMoveable = 0x0002;

    private static IntPtr Alloc(byte[] bytes)
    {
        var h = GlobalAlloc(GmemMoveable, (UIntPtr)bytes.Length);
        if (h == IntPtr.Zero)
            throw new IOException("GlobalAlloc");
        var p = GlobalLock(h);
        Marshal.Copy(bytes, 0, p, bytes.Length);
        GlobalUnlock(h);
        return h;
    }

    /// <summary>DIB 32 бита сверху вниз не понимают старые программы — пишем снизу вверх, BITMAPINFOHEADER (40 байт) + пиксели BGRA.</summary>
    private static byte[] ToDib(byte[] png)
    {
        using var bmp = SKBitmap.Decode(png) ?? throw new IOException("decode");
        using var bgra = bmp.ColorType == SKColorType.Bgra8888 ? bmp.Copy() : bmp.Copy(SKColorType.Bgra8888);
        var w = bgra.Width;
        var h = bgra.Height;
        var pixels = bgra.GetPixelSpan();
        var dib = new byte[40 + w * h * 4];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(w).CopyTo(dib, 4);
        BitConverter.GetBytes(h).CopyTo(dib, 8);
        BitConverter.GetBytes((short)1).CopyTo(dib, 12);
        BitConverter.GetBytes((short)32).CopyTo(dib, 14);
        BitConverter.GetBytes(w * h * 4).CopyTo(dib, 20);
        for (var y = 0; y < h; y++)
            pixels.Slice(y * w * 4, w * 4).CopyTo(dib.AsSpan(40 + (h - 1 - y) * w * 4, w * 4));
        return dib;
    }

    [SupportedOSPlatform("windows")]
    private static bool CopyWindows(byte[] png)
    {
        var dib = Alloc(ToDib(png));
        var pngMem = Alloc(png);
        var opened = false;
        for (var i = 0; i < 10 && !opened; i++) // буфер может быть занят другой программой — несколько коротких попыток
        {
            opened = OpenClipboard(IntPtr.Zero);
            if (!opened)
                System.Threading.Thread.Sleep(40);
        }
        if (!opened)
        {
            GlobalFree(dib);
            GlobalFree(pngMem);
            return false;
        }
        try
        {
            EmptyClipboard();
            var ok = SetClipboardData(CfDib, dib) != IntPtr.Zero;
            if (ok)
                dib = IntPtr.Zero; // владелец — буфер обмена
            var pngFormat = RegisterClipboardFormat("PNG");
            if (pngFormat != 0 && SetClipboardData(pngFormat, pngMem) != IntPtr.Zero)
                pngMem = IntPtr.Zero;
            return ok;
        }
        finally
        {
            CloseClipboard();
            if (dib != IntPtr.Zero) GlobalFree(dib);
            if (pngMem != IntPtr.Zero) GlobalFree(pngMem);
        }
    }

    /// <summary>Копирует PNG; <paramref name="tempFile"/> — путь временного файла (Linux/macOS), его удалит окно при закрытии. false — не вышло.</summary>
    public static async Task<(bool Ok, string? TempFile)> CopyAsync(TopLevel? top, byte[] png)
    {
        if (OperatingSystem.IsWindows())
            return (CopyWindows(png), null);
        if (top?.Clipboard is not { } clipboard || top.StorageProvider is not { } storage)
            return (false, null);
        var path = Path.Combine(Path.GetTempPath(), "nurmarket-badge-" + Guid.NewGuid().ToString("N")[..8] + ".png");
        await File.WriteAllBytesAsync(path, png).ConfigureAwait(true);
        var file = await storage.TryGetFileFromPathAsync(new Uri(path)).ConfigureAwait(true);
        if (file is null)
        {
            try { File.Delete(path); } catch (IOException) { }
            return (false, null);
        }
        var data = new DataObject();
        data.Set(DataFormats.Files, new[] { file });
        await clipboard.SetDataObjectAsync(data).ConfigureAwait(true);
        return (true, path);
    }
}
