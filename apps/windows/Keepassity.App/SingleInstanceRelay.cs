// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Keepassity.App;


/// <summary>
/// Minimal cross-process hand-off for "open this .kdbx" requests, used when a
/// second keepassity launch (Explorer double-click / "Open with") should switch
/// the already-running instance instead of doing nothing.
///
/// The running instance owns a tiny hidden top-level window whose title is
/// derived from the executable path; the second instance finds it with
/// FindWindow, verifies the owning process is the same application, and sends
/// the database path with WM_COPYDATA. The receiver validates the payload
/// (signature, size, sender process, existing .kdbx path) before handing the
/// path to the UI. This is the classic Win32 single-instance pattern and needs
/// no new dependency; an in-place activation (AppInstance redirection) would
/// require restructuring the app's launch path and is deliberately not used.
/// </summary>
internal sealed partial class SingleInstanceRelay : IDisposable
{
    private const int WmCopyData = 0x004A;
    private const int GwlWndProc = -4;
    private const uint Magic = 0x4B504458; // 'KPDX'
    private const uint WsPopup = 0x80000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint SmtoBlock = 0x0001;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SendTimeoutMilliseconds = 2000;

    /// <summary>Generous upper bound for a Windows path in UTF-16 bytes.</summary>
    internal const int MaxPayloadBytes = 64 * 1024;

    /// <summary>Maximum path length Windows itself accepts (32767 characters).</summary>
    internal const int MaxPathCharacters = 32767;

    private static readonly Lazy<string> LazyRelayWindowTitle = new(() =>
    {
        string executable = Environment.ProcessPath ?? "keepassity";
        byte[] hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(executable.ToLowerInvariant()));
        // Deliberately does not contain "keepassity": the helper windows must not
        // be mistaken for the main window by the activation fallback.
        return "kdbx-open-relay-" + Convert.ToHexString(hash)[..16].ToLowerInvariant();
    });

    private readonly Action<string> _onDatabasePath;
    // The window procedure holds a raw pointer to this delegate; keep it rooted.
    private readonly SubclassProc _windowProc;
    private IntPtr _window;
    private IntPtr _previousProc;
    private bool _disposed;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SubclassProc(IntPtr hWnd, uint message, IntPtr wParam,
        IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataStruct
    {
        public IntPtr Signature;
        public int Size;
        public IntPtr Data;
    }

    private SingleInstanceRelay(Action<string> onDatabasePath)
    {
        _onDatabasePath = onDatabasePath;
        _windowProc = WindowProc;
    }

    /// <summary>Window title the receiving instance registers for discovery.</summary>
    internal static string RelayWindowTitle => LazyRelayWindowTitle.Value;

    /// <summary>
    /// Creates the hidden relay window for this process. Returns null (and logs)
    /// when the window cannot be created; the app keeps working without IPC.
    /// </summary>
    public static SingleInstanceRelay? TryStart(Action<string> onDatabasePath)
    {
        var relay = new SingleInstanceRelay(onDatabasePath);
        bool created = false;
        try
        {
            created = relay.CreateWindow();
            if (created)
            {
                AppLog.Info("single-instance relay window ready");
                return relay;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("single-instance relay could not be started", ex);
        }
        finally
        {
            // Always release the partially created window, also when logging or
            // window creation threw (CodeQL cs/dispose-not-called-on-throw).
            if (!created)
            {
                relay.Dispose();
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            if (_window != IntPtr.Zero)
            {
                if (_previousProc != IntPtr.Zero)
                {
                    _ = SetWindowLongPtr(_window, GwlWndProc, _previousProc);
                    _previousProc = IntPtr.Zero;
                }
                _ = DestroyWindow(_window);
                _window = IntPtr.Zero;
                AppLog.Info("single-instance relay window closed");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("single-instance relay cleanup failed", ex);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr window, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallWindowProc(IntPtr previousProc, IntPtr window,
        uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className,
        string windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message,
        IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}
