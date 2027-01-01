using System.Globalization;
using System.Text;

namespace Broiler.Terminal;

/// <summary>Serializes frame presentation and owns any alternate-screen changes.</summary>
public sealed class TerminalSession : IAsyncDisposable
{
    private readonly Func<string, CancellationToken, ValueTask> send;
    private readonly bool alternateScreen;
    private readonly bool trueColor;
    private readonly Action<TerminalFrame>? validateTarget;
    private readonly Action? release;
    private readonly SemaphoreSlim gate = new(1);
    private TerminalFrame? committed;
    private bool screenMayBeActive;
    private bool disposed;

    internal TerminalSession(Stream output, bool alternateScreen, bool trueColor,
        Action<TerminalFrame>? validateTarget = null, Action? release = null)
        : this(CreateStreamSender(output), alternateScreen, trueColor, validateTarget, release)
    {
    }

    internal TerminalSession(Func<string, CancellationToken, ValueTask> send, bool alternateScreen, bool trueColor,
        Action<TerminalFrame>? validateTarget = null, Action? release = null)
    {
        this.send = send;
        this.alternateScreen = alternateScreen;
        this.trueColor = trueColor;
        this.validateTarget = validateTarget;
        this.release = release;
    }

    /// <summary>Writes complete ASCII snapshots with LF separators. The caller owns the stream.</summary>
    public static TerminalSession OpenPlain(Stream output) => new(output, false, false);

    public async ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            validateTarget?.Invoke(frame);
            string update = alternateScreen ? EncodeVt(frame) : EncodePlain(frame);
            if (update.Length == 0)
                return;

            // A write or flush can fail after modifying the terminal. Retry with a full repaint.
            committed = null;
            screenMayBeActive = alternateScreen;
            await send(update, cancellationToken).ConfigureAwait(false);
            committed = frame;
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
                return;

            disposed = true;
            committed = null;
            try
            {
                if (screenMayBeActive)
                    await send("\x1b[0m\x1b[?1049l", CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                release?.Invoke();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static Func<string, CancellationToken, ValueTask> CreateStreamSender(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
            throw new ArgumentException("The terminal output stream must be writable.", nameof(output));

        return async (text, cancellationToken) =>
        {
            await output.WriteAsync(Encoding.ASCII.GetBytes(text), cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        };
    }

    private static string EncodePlain(TerminalFrame frame)
    {
        var text = new StringBuilder((frame.Columns + 1) * frame.Rows);
        for (int row = 0; row < frame.Rows; row++)
        {
            for (int column = 0; column < frame.Columns; column++)
                text.Append(frame[column, row].Character);
            text.Append('\n');
        }

        return text.ToString();
    }

    private string EncodeVt(TerminalFrame frame)
    {
        var text = new StringBuilder();
        bool full = committed is null || committed.Columns != frame.Columns || committed.Rows != frame.Rows;
        if (full)
        {
            // DECSET is retried when an earlier write could have stopped before screen entry.
            if (committed is null)
                text.Append("\x1b[?1049h");
            text.Append("\x1b[0m\x1b[2J");
        }

        TerminalStyle style = default;
        for (int row = 0; row < frame.Rows; row++)
        {
            if (!full && frame.GetRow(row).SequenceEqual(committed!.GetRow(row)))
                continue;

            AppendPosition(text, row);
            for (int column = 0; column < frame.Columns; column++)
            {
                TerminalCell cell = frame[column, row];
                if (trueColor && cell.Style != style)
                {
                    text.Append("\x1b[0m");
                    AppendColor(text, cell.Style.Foreground, "38");
                    AppendColor(text, cell.Style.Background, "48");
                    style = cell.Style;
                }
                text.Append(cell.Character);
            }
        }

        // Absolute cursor movement cancels the pending wrap after a full-width final row.
        if (text.Length != 0)
            text.Append("\x1b[0m\x1b[H");

        return text.ToString();
    }

    private static void AppendPosition(StringBuilder text, int row) =>
        text.Append(CultureInfo.InvariantCulture, $"\x1b[{row + 1};1H");

    private static void AppendColor(StringBuilder text, TerminalColor? color, string selector)
    {
        if (color is { } rgb)
            text.Append(CultureInfo.InvariantCulture, $"\x1b[{selector};2;{rgb.Red};{rgb.Green};{rgb.Blue}m");
    }
}
