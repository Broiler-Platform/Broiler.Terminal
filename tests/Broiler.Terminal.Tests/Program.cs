using System.Text;
using Broiler.Graphics.Color;
using Broiler.Graphics.Geometry;
using Broiler.Graphics.RenderList;
using Broiler.Graphics.Text;
using Broiler.Terminal;
using Broiler.Terminal.Graphics;
using Broiler.Terminal.Linux;

if (args is ["--attached"] && OperatingSystem.IsLinux())
{
    await using var terminal = LinuxTerminal.Open(alternateScreen: true, trueColor: true);
    if (LinuxTerminal.TryGetSize(out int columns, out int rows))
        Check(columns == 12 && rows == 4, "Expected the test PTY dimensions.");
    var output = new TerminalGraphicsOutput(terminal);
    await output.PresentAsync(TextFrame("Hi"), 12, 4);
    await output.PresentAsync(TextFrame("Hi"), 12, 4);
    await output.PresentAsync(TextFrame("Bye"), 12, 4);
    return;
}

using var stream = new MemoryStream();
await using var plain = TerminalSession.OpenPlain(stream);
var graphics = new TerminalGraphicsOutput(plain);
var commands = new BRenderList();
commands.FillRect(new BRect(0, 0, 6, 2), BColor.Blue);
commands.PushTransform(BMatrix3x2.Translation(1, 0));
commands.PushClip(new BRect(0, 0, 4, 1));
commands.DrawText(new BTextRun("A\x1b漢BC", BFontStyle.Default, BColor.White), new BPoint(0, 0));
commands.PopClip();
commands.PopTransform();
commands.FillTriangle(new BPoint(0, 1), new BPoint(3, 1), new BPoint(0, 3), BColor.Red);

TerminalFrame projected = graphics.Project(commands, 6, 2);
Check(projected[1, 0] == new TerminalCell('A',
    new TerminalStyle(new TerminalColor(255, 255, 255), new TerminalColor(0, 0, 255))),
    "Text must preserve the filled background.");
Check(projected[0, 1].Style.Background == new TerminalColor(255, 0, 0), "Triangle failed to paint.");
Check(projected[5, 0].Character == ' ', "Text escaped its clip.");

await graphics.PresentAsync(commands, 6, 2);
Check(Encoding.ASCII.GetString(stream.ToArray()) == " A??B \n      \n", "Unexpected plain snapshot.");

var builder = new TerminalFrameBuilder(1, 1);
builder.SetCell(0, 0, 'X');
TerminalFrame snapshot = builder.Build();
builder.SetCell(0, 0, 'Y');
Check(snapshot[0, 0].Character == 'X', "Changing the builder changed a published frame.");

var unsupported = new BRenderList();
unsupported.FillRoundedRect(new BRect(0, 0, 6, 2), BColor.Blue, 1, 1);
long existingLength = stream.Length;
try
{
    await graphics.PresentAsync(unsupported, 6, 2);
    throw new Exception("Expected unsupported drawing to fail.");
}
catch (NotSupportedException)
{
    Check(stream.Length == existingLength, "Rejected drawing modified the destination.");
}

using var interrupted = new InterruptedOutput();
await using (var vt = new TerminalSession(interrupted, alternateScreen: true, trueColor: false))
{
    await vt.PresentAsync(snapshot);
    interrupted.InterruptNextWrite = true;
    try
    {
        await vt.PresentAsync(builder.Build());
        throw new Exception("Expected partial write failure.");
    }
    catch (IOException)
    {
        // The failure happened after bytes reached the destination.
    }

    long retryStart = interrupted.Length;
    await vt.PresentAsync(builder.Build());
    string retry = Encoding.ASCII.GetString(interrupted.ToArray().AsSpan((int)retryStart));
    Check(retry.Contains("\x1b[2J") && retry.Contains('Y'), "Partial write did not trigger a full repaint.");
}

Console.WriteLine("Passed projection, immutable snapshot, plain output, and interrupted-write recovery checks.");

static BRenderList TextFrame(string text)
{
    var list = new BRenderList();
    list.DrawText(new BTextRun(text, BFontStyle.Default, BColor.Red), new BPoint(0, 0));
    return list;
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

sealed class InterruptedOutput : MemoryStream
{
    public bool InterruptNextWrite { get; set; }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (!InterruptNextWrite)
            return base.WriteAsync(buffer, cancellationToken);

        InterruptNextWrite = false;
        Write(buffer.Span[..3]);
        return ValueTask.FromException(new IOException("Scripted partial write."));
    }
}
