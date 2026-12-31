using System.Globalization;

namespace Broiler.Terminal;

public readonly record struct TerminalColor(byte Red, byte Green, byte Blue);

public readonly record struct TerminalStyle(TerminalColor? Foreground = null, TerminalColor? Background = null);

public readonly record struct TerminalCell(char Character, TerminalStyle Style);

/// <summary>An immutable snapshot of a fixed-size cell surface.</summary>
public sealed class TerminalFrame
{
    internal const int MaximumDimension = 1000;
    private readonly TerminalCell[] cells;

    internal TerminalFrame(int columns, int rows, TerminalCell[] cells)
    {
        Columns = columns;
        Rows = rows;
        this.cells = cells;
    }

    public int Columns { get; }
    public int Rows { get; }

    public TerminalCell this[int column, int row]
    {
        get
        {
            if ((uint)column >= (uint)Columns || (uint)row >= (uint)Rows)
                throw new ArgumentOutOfRangeException((uint)column >= (uint)Columns ? nameof(column) : nameof(row));

            return cells[row * Columns + column];
        }
    }

    internal ReadOnlySpan<TerminalCell> GetRow(int row) => cells.AsSpan(row * Columns, Columns);
}

/// <summary>Single-writer builder with a printable ASCII cell profile.</summary>
public sealed class TerminalFrameBuilder
{
    private readonly TerminalCell[] cells;

    public TerminalFrameBuilder(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, TerminalFrame.MaximumDimension);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, TerminalFrame.MaximumDimension);
        Columns = columns;
        Rows = rows;
        cells = new TerminalCell[columns * rows];
        Array.Fill(cells, new TerminalCell(' ', default));
    }

    public int Columns { get; }
    public int Rows { get; }

    public void SetCell(int column, int row, char character, TerminalStyle style = default)
    {
        if ((uint)column >= (uint)Columns || (uint)row >= (uint)Rows)
            return;

        cells[row * Columns + column] = new TerminalCell(
            character is >= ' ' and <= '~' ? character : '?', style);
    }

    /// <summary>Writes a glyph while preserving the cell's existing background.</summary>
    public void SetTextCell(int column, int row, char character, TerminalColor? foreground)
    {
        if ((uint)column >= (uint)Columns || (uint)row >= (uint)Rows)
            return;

        TerminalColor? background = cells[row * Columns + column].Style.Background;
        SetCell(column, row, character, new TerminalStyle(foreground, background));
    }

    /// <summary>Projects each extended grapheme to one cell. Unsupported graphemes appear as '?'.</summary>
    public void WriteText(int column, int row, string text, TerminalStyle style = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if ((uint)row >= (uint)Rows || column >= Columns)
            return;

        ReadOnlySpan<char> remaining = text;
        while (!remaining.IsEmpty && column < Columns)
        {
            int length = StringInfo.GetNextTextElementLength(remaining);
            SetCell(column++, row, length == 1 ? remaining[0] : '?', style);
            remaining = remaining[length..];
        }
    }

    public TerminalFrame Build() => new(Columns, Rows, (TerminalCell[])cells.Clone());
}
