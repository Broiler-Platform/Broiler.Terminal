using System.Runtime.Versioning;
using Broiler.Native.Linux.Terminal;

namespace Broiler.Terminal.Linux;

/// <summary>Terminal output attached to the process's standard output.</summary>
[SupportedOSPlatform("linux")]
public static class LinuxTerminal
{
    private const int StandardOutput = 1;
    private static int alternateScreenLease;

    public static bool TryGetSize(out int columns, out int rows)
    {
        EnsureLinux();
        return LinuxTerminalNative.TryGetSize(StandardOutput, out columns, out rows);
    }

    /// <summary>
    /// Opens standard output. Enable alternate-screen output only for a frontend that supports
    /// DEC mode 1049 and cursor addressing. Redirected output always uses plain snapshots.
    /// </summary>
    public static TerminalSession Open(bool alternateScreen = false, bool trueColor = false)
    {
        EnsureLinux();
        Stream output = Console.OpenStandardOutput();
        string? term = Environment.GetEnvironmentVariable("TERM");
        if (!alternateScreen || !LinuxTerminalNative.IsTerminal(StandardOutput)
            || string.IsNullOrEmpty(term) || term == "dumb")
            return TerminalSession.OpenPlain(output);

        if (Interlocked.CompareExchange(ref alternateScreenLease, 1, 0) != 0)
            throw new InvalidOperationException("The standard-output alternate screen already has an owner.");

        try
        {
            return new TerminalSession(output, true, trueColor, ValidateFrame,
                () => Volatile.Write(ref alternateScreenLease, 0));
        }
        catch
        {
            Volatile.Write(ref alternateScreenLease, 0);
            throw;
        }
    }

    private static void ValidateFrame(TerminalFrame frame)
    {
        if (!TryGetSize(out int columns, out int rows))
            throw new IOException("Unable to query the attached terminal's size.");

        if (frame.Columns > columns || frame.Rows > rows)
            throw new ArgumentException($"The frame exceeds the current terminal size of {columns} by {rows} cells.",
                nameof(frame));
    }

    private static void EnsureLinux()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The attached-terminal backend requires Linux.");
    }
}
