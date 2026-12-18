using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Osmium.Sdk;

namespace Osmium.Editor;

public sealed unsafe partial class VulkanViewportHost : HwndHost
{
    private const int GwlpWndProc = -4;
    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonDown = 0x0204;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmMButtonDown = 0x0207;
    private const uint WmMButtonUp = 0x0208;
    private const uint WmMouseWheel = 0x020A;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll")]
    private static partial nint CallWindowProcW(nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint SetCapture(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ScreenToClient(nint hWnd, ref PointNative lpPoint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out PointNative lpPoint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint hWnd, out RectNative lpRect);

    public nint EngineHandle { get; private set; }
    public nint ChildHwnd => _childHwnd;
    public GraphicsBackend RequestedBackend { get; }

    public bool TryGetCursorViewportClient(out float clientX, out float clientY)
    {
        clientX = 0.0f;
        clientY = 0.0f;
        if (_childHwnd == 0) return false;
        if (!GetCursorPos(out PointNative pt)) return false;
        if (!ScreenToClient(_childHwnd, ref pt)) return false;
        if (!GetClientRect(_childHwnd, out RectNative rc)) return false;
        if (pt.X < rc.Left || pt.X >= rc.Right || pt.Y < rc.Top || pt.Y >= rc.Bottom)
        {
            return false;
        }
        clientX = pt.X;
        clientY = pt.Y;
        return true;
    }
    public event Action<int, string>? EngineLog;
    public event Action<float, float, int>? ViewportMouseDown;
    public event Action<float, float, int>? ViewportMouseMove;
    public event Action<float, float, int>? ViewportMouseUp;
    public event Action<float, float, int>? ViewportMouseWheel;

    private NativeExports.LogCallbackDelegate? _logKeepAlive;
    private WndProcDelegate? _subclassProc;
    private nint _origWndProc;
    private nint _childHwnd;

    public VulkanViewportHost(GraphicsBackend backend = GraphicsBackend.Vulkan)
    {
        RequestedBackend = backend;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        byte[] titleUtf8 = "Osmium Editor Viewport\0"u8.ToArray();
        fixed (byte* titlePtr = titleUtf8)
        {
            ViewportDesc desc = new()
            {
                ParentHwnd = hwndParent.Handle,
                Width = (uint)Math.Max(ActualWidth, 640),
                Height = (uint)Math.Max(ActualHeight, 360),
                TitleUtf8 = titlePtr,
                EnableValidation = 1,
                Headless = 0,
                GraphicsBackend = RequestedBackend,
            };
            EngineHandle = NativeExports.osmium_engine_create(&desc);
        }

        if (EngineHandle == 0)
        {
            throw new InvalidOperationException($"Failed to initialize Osmium {RequestedBackend} child viewport.");
        }

        _logKeepAlive = (level, msgPtr, _) =>
        {
            string msg = Marshal.PtrToStringUTF8(msgPtr) ?? string.Empty;
            EngineLog?.Invoke(level, msg);
        };
        NativeExports.osmium_engine_set_log_callback(
            EngineHandle,
            Marshal.GetFunctionPointerForDelegate(_logKeepAlive),
            0);

        _childHwnd = NativeExports.osmium_engine_viewport_hwnd(EngineHandle);
        if (_childHwnd != 0)
        {
            _subclassProc = SubclassWndProc;
            nint newProc = Marshal.GetFunctionPointerForDelegate(_subclassProc);
            _origWndProc = SetWindowLongPtrW(_childHwnd, GwlpWndProc, newProc);
        }

        return new HandleRef(this, _childHwnd);
    }

    private nint SubclassWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmLButtonDown:
                SetCapture(hwnd);
                ViewportMouseDown?.Invoke(GetLowSigned(lParam), GetHighSigned(lParam), 0);
                break;
            case WmLButtonUp:
                ReleaseCapture();
                ViewportMouseUp?.Invoke(GetLowSigned(lParam), GetHighSigned(lParam), 0);
                break;
            case WmRButtonDown:
                SetCapture(hwnd);
                ViewportMouseDown?.Invoke(GetLowSigned(lParam), GetHighSigned(lParam), 1);
                break;
            case WmRButtonUp:
                ReleaseCapture();
                ViewportMouseUp?.Invoke(GetLowSigned(lParam), GetHighSigned(lParam), 1);
                break;
            case WmMButtonDown:
                SetCapture(hwnd);
                ViewportMouseDown?.Invoke(GetLowSigned(lParam), GetHighSigned(lParam), 2);
                break;
            case WmMButtonUp:
                ReleaseCapture();
                ViewportMouseUp?.Invoke(GetLowSigned(lParam), GetHighSigned(lParam), 2);
                break;
            case WmMouseMove:
                ViewportMouseMove?.Invoke(GetLowSigned(lParam), GetHighSigned(lParam), (int)(wParam.ToInt64() & 0xFFFF));
                break;
            case WmMouseWheel:
            {
                PointNative pt = new()
                {
                    X = GetLowSigned(lParam),
                    Y = GetHighSigned(lParam),
                };
                ScreenToClient(hwnd, ref pt);
                short delta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                ViewportMouseWheel?.Invoke(pt.X, pt.Y, delta);
                return 0;
            }
        }

        return _origWndProc != 0
            ? CallWindowProcW(_origWndProc, hwnd, msg, wParam, lParam)
            : 0;
    }

    private static int GetLowSigned(nint lParam) => unchecked((short)(lParam.ToInt64() & 0xFFFF));
    private static int GetHighSigned(nint lParam) => unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        if (_childHwnd != 0 && _origWndProc != 0)
        {
            SetWindowLongPtrW(_childHwnd, GwlpWndProc, _origWndProc);
            _origWndProc = 0;
            _childHwnd = 0;
        }
        if (EngineHandle != 0)
        {
            NativeExports.osmium_engine_destroy(EngineHandle);
            EngineHandle = 0;
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (EngineHandle != 0)
        {
            uint w = (uint)Math.Max(1.0, sizeInfo.NewSize.Width);
            uint h = (uint)Math.Max(1.0, sizeInfo.NewSize.Height);
            NativeExports.osmium_engine_resize(EngineHandle, w, h);
        }
    }
}
