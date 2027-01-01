using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Broiler.Native.Windows.Terminal;

namespace Broiler.Terminal.Windows;

/// <summary>Terminal output attached to the process's Windows standard-output console.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsTerminal
{
    // Delayed wrap keeps a write in the bottom-right cell from scrolling the frame.
    private const ConsoleOutputMode RequiredMode = ConsoleOutputMode.ProcessedOutput
        | ConsoleOutputMode.WrapAtEndOfLine | ConsoleOutputMode.VirtualTerminalProcessing
        | ConsoleOutputMode.DisableNewlineAutoReturn;
    private static int alternateScreenLease;

    public static bool TryGetSize(out int columns, out int rows)
    {
        EnsureWindows();
        columns = rows = 0;
        return WindowsConsoleNative.TryGetOutput(out nint handle, out _)
            && WindowsConsoleNative.TryGetSize(handle, out columns, out rows);
    }

    /// <summary>
    /// Opens standard output. Alternate-screen output requires exclusive access to the console
    /// until disposal. Redirected output or a console that rejects VT mode uses plain snapshots.
    /// </summary>
    public static TerminalSession Open(bool alternateScreen = false, bool trueColor = false)
    {
        EnsureWindows();
        if (!WindowsConsoleNative.TryGetOutput(out nint handle, out _))
            return TerminalSession.OpenPlain(Console.OpenStandardOutput());

        ValueTask Write(string text, CancellationToken cancellationToken)
        {
            WindowsConsoleNative.Write(handle, text, cancellationToken);
            return ValueTask.CompletedTask;
        }

        if (!alternateScreen)
            return new TerminalSession(Write, alternateScreen: false, trueColor: false);

        if (Interlocked.CompareExchange(ref alternateScreenLease, 1, 0) != 0)
            throw new InvalidOperationException("The standard-output alternate screen already has an owner.");

        bool leased = false;
        try
        {
            // Read the original mode after taking the lease, and use that same handle throughout.
            if (!WindowsConsoleNative.TryGetOutput(out nint leasedHandle, out ConsoleOutputMode originalMode)
                || leasedHandle != handle)
                throw new IOException("The Windows standard-output console changed while opening a session.");

            ConsoleOutputMode vtMode = originalMode | RequiredMode;
            bool changedMode = vtMode != originalMode;
            var session = new TerminalSession(Write, alternateScreen: true, trueColor,
                frame => ValidateFrame(handle, frame),
                () => Release(handle, originalMode, changedMode));

            if (changedMode && !WindowsConsoleNative.SetConsoleMode(handle, vtMode))
                return new TerminalSession(Write, alternateScreen: false, trueColor: false);

            leased = true;
            return session;
        }
        finally
        {
            if (!leased)
                Volatile.Write(ref alternateScreenLease, 0);
        }
    }

    private static void ValidateFrame(nint handle, TerminalFrame frame)
    {
        if (!WindowsConsoleNative.TryGetSize(handle, out int columns, out int rows))
            throw new IOException("Unable to query the attached Windows console's size.");

        if (frame.Columns > columns || frame.Rows > rows)
            throw new ArgumentException($"The frame exceeds the current console size of {columns} by {rows} cells.",
                nameof(frame));
    }

    private static void Release(nint handle, ConsoleOutputMode originalMode, bool changedMode)
    {
        try
        {
            if (changedMode && !WindowsConsoleNative.SetConsoleMode(handle, originalMode))
                throw new IOException("Unable to restore the Windows console output mode.",
                    new Win32Exception(Marshal.GetLastPInvokeError()));
        }
        finally
        {
            Volatile.Write(ref alternateScreenLease, 0);
        }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The attached Windows console backend requires Windows.");
    }
}
