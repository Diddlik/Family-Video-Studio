using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace FamilyVideoStudio.Desktop.Controls;

public sealed class MpvVideoHost : NativeControlHost
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsClipSiblings = 0x04000000;
    private const int WsClipChildren = 0x02000000;
    private const int SsBlackRect = 0x00000004; // empty monitor stays black, not white

    public nint HostHwnd { get; private set; }

    public event Action<nint>? HwndReady;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (OperatingSystem.IsWindows())
        {
            var hwnd = CreateWindowExW(
                0,
                "STATIC",
                "",
                WsChild | WsVisible | WsClipSiblings | WsClipChildren | SsBlackRect,
                0, 0, 640, 360,
                parent.Handle,
                0,
                GetModuleHandleW(null),
                0);
            HostHwnd = hwnd;
            HwndReady?.Invoke(hwnd);
            return new PlatformHandle(hwnd, "HWND");
        }
        return base.CreateNativeControlCore(parent);
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (OperatingSystem.IsWindows() && control.Handle != 0)
        {
            DestroyWindow(control.Handle);
            HostHwnd = 0;
            return;
        }
        base.DestroyNativeControlCore(control);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? moduleName);
}
