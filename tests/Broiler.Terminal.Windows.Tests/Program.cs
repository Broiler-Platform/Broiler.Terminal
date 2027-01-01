using Broiler.Graphics.Geometry;
using Broiler.Graphics.RenderList;
using Broiler.Graphics.Text;
using Broiler.Native.Windows.Terminal;
using Broiler.Terminal;
using Broiler.Terminal.Graphics;
using Broiler.Terminal.Windows;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("The Windows console smoke test requires Windows.");
    return 1;
}

var commands = new BRenderList();
commands.DrawText(new BTextRun("Hello"), new BPoint(0, 0));

if (args is ["--redirected"])
{
    Check(Console.IsOutputRedirected, "Redirect stdout when running this check.");
    Check(!WindowsTerminal.TryGetSize(out _, out _), "Redirected output reported a console size.");
    await using var redirected = WindowsTerminal.Open(alternateScreen: true);
    await new TerminalGraphicsOutput(redirected).PresentAsync(commands, 5, 1);
    return 0;
}

Check(WindowsConsoleNative.TryGetOutput(out nint handle, out ConsoleOutputMode original),
    "Run the smoke test in an attached Windows console.");
Check(WindowsTerminal.TryGetSize(out int columns, out int rows), "The console did not report its size.");

await using (var terminal = WindowsTerminal.Open(alternateScreen: true))
{
    Check(WindowsConsoleNative.TryGetOutput(out nint leasedHandle, out ConsoleOutputMode active)
        && leasedHandle == handle
        && active.HasFlag(ConsoleOutputMode.VirtualTerminalProcessing | ConsoleOutputMode.DisableNewlineAutoReturn),
        "The console did not enter VT mode with delayed wrap.");

    try
    {
        await using TerminalSession second = WindowsTerminal.Open(alternateScreen: true);
        throw new Exception("A second alternate-screen session acquired the lease.");
    }
    catch (InvalidOperationException)
    {
        // The first session still owns the console.
    }

    var output = new TerminalGraphicsOutput(terminal);
    await output.PresentAsync(commands, Math.Min(columns, 1000), Math.Min(rows, 1000));
}

Check(WindowsConsoleNative.TryGetOutput(out nint restoredHandle, out ConsoleOutputMode restored)
    && restoredHandle == handle && restored == original, "The original console mode was not restored.");

await using (WindowsTerminal.Open(alternateScreen: true))
{
    // Opening again verifies that the first session released its lease.
}

Console.WriteLine("Passed Windows console detection, VT presentation, and mode restoration checks.");
return 0;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}
