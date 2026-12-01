// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Keepassity.App;

internal sealed partial class SingleInstanceRelay : IDisposable
{

    /// <summary>
    /// Sends an open request to the running instance for the same executable.
    /// Returns true only when the request was delivered and accepted.
    /// </summary>
    internal static bool TryForward(string databasePath, out string outcome)
    {
        outcome = "not sent";
        if (!TryNormalizeDatabasePath(databasePath, out string fullPath))
        {
            outcome = "the database path is invalid";
            return false;
        }
        IntPtr target = FindWindow(null, RelayWindowTitle);
        if (target == IntPtr.Zero)
        {
            outcome = "no running instance answered";
            return false;
        }
        _ = GetWindowThreadProcessId(target, out uint targetProcessId);
        if (targetProcessId == 0 || targetProcessId == (uint)Environment.ProcessId)
        {
            outcome = "the relay window has an unexpected owner";
            return false;
        }
        if (!IsSameApplication(targetProcessId))
        {
            outcome = "the relay window belongs to another application";
            return false;
        }
        byte[]? payload = EncodePath(fullPath);
        if (payload is null)
        {
            outcome = "the database path is too long";
            return false;
        }
        IntPtr buffer = Marshal.AllocHGlobal(payload.Length);
        IntPtr senderWindow = IntPtr.Zero;
        try
        {
            Marshal.Copy(payload, 0, buffer, payload.Length);
            // WM_COPYDATA expects wParam to identify a window owned by the
            // sending process. A hidden STATIC window is enough for that; the
            // receiver only uses it to check the sender process.
            senderWindow = CreateWindowEx(WsExToolWindow, "STATIC",
                "kdbx-open-sender", WsPopup, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            if (senderWindow == IntPtr.Zero)
            {
                outcome = "the sender window could not be created";
                return false;
            }
            var data = new CopyDataStruct
            {
                Signature = new IntPtr(Magic),
                Size = payload.Length,
                Data = buffer,
            };
            IntPtr structPointer = Marshal.AllocHGlobal(Marshal.SizeOf<CopyDataStruct>());
            try
            {
                Marshal.StructureToPtr(data, structPointer, false);
                IntPtr sent = SendMessageTimeout(target, WmCopyData, senderWindow,
                    structPointer, SmtoBlock | SmtoAbortIfHung, SendTimeoutMilliseconds,
                    out IntPtr messageResult);
                if (sent == IntPtr.Zero)
                {
                    outcome = $"the receiver did not answer (error {Marshal.GetLastPInvokeError()})";
                    return false;
                }
                if (messageResult == IntPtr.Zero)
                {
                    outcome = "the running instance rejected the request";
                    return false;
                }
                outcome = "the running instance received the path";
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(structPointer);
            }
        }
        finally
        {
            if (senderWindow != IntPtr.Zero)
            {
                _ = DestroyWindow(senderWindow);
            }
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Encodes a path as UTF-16LE bytes, or null when it is unusable.</summary>
    internal static byte[]? EncodePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
        if (fullPath.Length > MaxPathCharacters)
        {
            return null;
        }
        byte[] payload = Encoding.Unicode.GetBytes(fullPath);
        return payload.Length is > 0 and <= MaxPayloadBytes ? payload : null;
    }

    /// <summary>Decodes a UTF-16LE payload, or null when it is malformed.</summary>
    internal static string? DecodePath(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0 || payload.Length > MaxPayloadBytes ||
            payload.Length % 2 != 0)
        {
            return null;
        }
        string decoded = Encoding.Unicode.GetString(payload);
        return decoded.IndexOf('\0') >= 0 ? null : decoded;
    }

    /// <summary>
    /// Validates a candidate path for the open hand-off: absolute path, at most
    /// the Windows path limit, an existing .kdbx file.
    /// </summary>
    internal static bool TryNormalizeDatabasePath(string? candidate, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate) ||
            candidate.Length > MaxPathCharacters ||
            candidate.IndexOf('\0') >= 0)
        {
            return false;
        }
        try
        {
            fullPath = Path.GetFullPath(candidate);
        }
        catch
        {
            return false;
        }
        return fullPath.EndsWith(".kdbx", StringComparison.OrdinalIgnoreCase) &&
               File.Exists(fullPath);
    }
}
