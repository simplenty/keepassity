// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Keepassity.App;

internal sealed partial class SingleInstanceRelay : IDisposable
{

    private bool CreateWindow()
    {
        _window = CreateWindowEx(WsExToolWindow, "STATIC", RelayWindowTitle, WsPopup,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        if (_window == IntPtr.Zero)
        {
            AppLog.Warn("single-instance relay: hidden window could not be created " +
                        $"(error {Marshal.GetLastPInvokeError()})");
            return false;
        }
        Marshal.SetLastPInvokeError(0);
        _previousProc = SetWindowLongPtr(_window, GwlWndProc,
            Marshal.GetFunctionPointerForDelegate(_windowProc));
        int error = Marshal.GetLastPInvokeError();
        if (_previousProc == IntPtr.Zero && error != 0)
        {
            AppLog.Warn($"single-instance relay: window procedure hook failed (error {error})");
            _ = DestroyWindow(_window);
            _window = IntPtr.Zero;
            return false;
        }
        return true;
    }

    private IntPtr WindowProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (!_disposed && message == WmCopyData)
            {
                if (TryReadOpenRequest(wParam, lParam, out string? databasePath) &&
                    databasePath is not null)
                {
                    AppLog.Info("open request received from another instance");
                    _onDatabasePath(databasePath);
                    return new IntPtr(1);
                }
                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            // A throwing window procedure would take down the process.
            AppLog.Error("single-instance relay: request handling failed", ex);
        }
        return CallWindowProc(_previousProc, hWnd, message, wParam, lParam);
    }

    private static bool TryReadOpenRequest(IntPtr senderWindow, IntPtr lParam,
        out string? databasePath)
    {
        databasePath = null;
        if (senderWindow == IntPtr.Zero || lParam == IntPtr.Zero)
        {
            Reject("the sender window is missing");
            return false;
        }
        _ = GetWindowThreadProcessId(senderWindow, out uint senderProcessId);
        if (senderProcessId == 0 || senderProcessId == (uint)Environment.ProcessId)
        {
            Reject("the sender process is invalid");
            return false;
        }
        if (!IsSameApplication(senderProcessId))
        {
            Reject("the sender process is not keepassity");
            return false;
        }
        CopyDataStruct data = Marshal.PtrToStructure<CopyDataStruct>(lParam);
        if (data.Signature != new IntPtr(Magic))
        {
            Reject("the payload signature is wrong");
            return false;
        }
        if (data.Data == IntPtr.Zero || data.Size <= 0 ||
            data.Size > MaxPayloadBytes || data.Size % 2 != 0)
        {
            Reject("the payload size is invalid");
            return false;
        }
        byte[] payload = new byte[data.Size];
        Marshal.Copy(data.Data, payload, 0, payload.Length);
        string? decoded = DecodePath(payload);
        if (decoded is null ||
            !TryNormalizeDatabasePath(decoded, out string fullPath))
        {
            Reject("the payload is not an existing .kdbx path");
            return false;
        }
        databasePath = fullPath;
        return true;
    }

    private static void Reject(string reason)
    {
        AppLog.Warn($"single-instance relay: ignored an open request ({reason})");
    }

    private static bool IsSameApplication(uint processId)
    {
        string? expectedName = Path.GetFileName(Environment.ProcessPath);
        if (string.IsNullOrEmpty(expectedName))
        {
            return true;
        }
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            string actualName = process.ProcessName + ".exe";
            return string.Equals(actualName, expectedName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            // The process may have exited or the sandbox may deny the query; the
            // payload itself is still validated, so do not drop a valid request.
            AppLog.Warn("single-instance relay: sender process name could not be checked");
            return true;
        }
    }

    private static IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value)
        => IntPtr.Size == 8
            ? SetWindowLongPtr64(window, index, value)
            : new IntPtr(SetWindowLong32(window, index, value.ToInt32()));
}
