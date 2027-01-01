using Broiler.Graphics.Color;
using Broiler.Graphics.Geometry;
using Broiler.Graphics.RenderList;

namespace Broiler.Terminal.Graphics;

/// <summary>Projects Graphics render lists onto a terminal laid out in cell-sized units.</summary>
public sealed class TerminalGraphicsOutput
{
    private readonly TerminalSession terminal;
    private readonly double cellWidth;
    private readonly double cellHeight;

    public TerminalGraphicsOutput(TerminalSession terminal, double cellWidth = 1, double cellHeight = 1)
    {
        ArgumentNullException.ThrowIfNull(terminal);
        if (!double.IsFinite(cellWidth) || cellWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellWidth));
        if (!double.IsFinite(cellHeight) || cellHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellHeight));

        this.terminal = terminal;
        this.cellWidth = cellWidth;
        this.cellHeight = cellHeight;
    }

    /// <summary>Completes projection before writing. Keep the list unchanged until this call returns.</summary>
    public ValueTask PresentAsync(BRenderList list, int columns, int rows,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return terminal.PresentAsync(Project(list, columns, rows), cancellationToken);
    }

    public TerminalFrame Project(BRenderList list, int columns, int rows)
    {
        ArgumentNullException.ThrowIfNull(list);
        list.Validate();
        var frame = new TerminalFrameBuilder(columns, rows);
        var clips = new Stack<BRect>();
        var transforms = new Stack<BPoint>();
        var clip = new BRect(0, 0, columns, rows);
        BPoint offset = default;

        foreach (BRenderCommand command in list.Commands)
        {
            switch (command)
            {
                case BRenderCommand.PushClip push:
                    clips.Push(clip);
                    clip = clip.Intersect(ToCells(push.Rect, offset));
                    break;
                case BRenderCommand.PopClip:
                    clip = clips.Pop();
                    break;
                case BRenderCommand.PushTransform push:
                    BMatrix3x2 transform = push.Transform;
                    if (transform.M11 != 1 || transform.M22 != 1 || transform.M12 != 0 || transform.M21 != 0)
                        throw new NotSupportedException("Terminal projection supports translation transforms.");
                    transforms.Push(offset);
                    offset = new BPoint(offset.X + transform.M31, offset.Y + transform.M32);
                    ValidatePoint(offset);
                    break;
                case BRenderCommand.PopTransform:
                    offset = transforms.Pop();
                    break;
                case BRenderCommand.FillRect fill:
                    Fill(frame, ToCells(fill.Rect, offset).Intersect(clip), fill.Color);
                    break;
                case BRenderCommand.StrokeRect stroke:
                    Stroke(frame, stroke, offset, clip);
                    break;
                case BRenderCommand.FillTriangle triangle:
                    FillTriangle(frame, triangle, offset, clip);
                    break;
                case BRenderCommand.DrawText draw:
                    DrawText(frame, draw, ToCellPoint(draw.Origin, offset), clip);
                    break;
                default:
                    throw new NotSupportedException($"Terminal projection does not support {command.GetType().Name}.");
            }
        }

        return frame.Build();
    }

    private BRect ToCells(BRect rect, BPoint offset)
    {
        BPoint topLeft = ToCellPoint(rect.Location, offset);
        BPoint bottomRight = ToCellPoint(new BPoint(rect.Right, rect.Bottom), offset);
        return BRect.FromLTRB(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
    }

    private static void ValidatePoint(BPoint point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new ArgumentException("Terminal projection requires finite geometry.");
    }

    private static int FirstCenter(double coordinate) => (int)Math.Ceiling(coordinate - 0.5);

    private static void Fill(TerminalFrameBuilder frame, BRect rect, BColor color)
    {
        if (rect.IsEmpty || color.A == 0)
            return;

        var style = new TerminalStyle(Background: ToTerminalColor(color));
        for (int row = FirstCenter(rect.Top); row < FirstCenter(rect.Bottom); row++)
            for (int column = FirstCenter(rect.Left); column < FirstCenter(rect.Right); column++)
                frame.SetCell(column, row, ' ', style);
    }

    private void Stroke(TerminalFrameBuilder frame, BRenderCommand.StrokeRect stroke, BPoint offset, BRect clip)
    {
        if (!double.IsFinite(stroke.Thickness))
            throw new ArgumentException("Terminal projection requires a finite stroke thickness.");

        BRect rect = stroke.Rect;
        if (rect.IsEmpty || stroke.Thickness == 0)
            return;

        double width = Math.Min(rect.Width, stroke.Thickness);
        double height = Math.Min(rect.Height, stroke.Thickness);
        Fill(frame, ToCells(new BRect(rect.Left, rect.Top, rect.Width, height), offset).Intersect(clip), stroke.Color);
        Fill(frame, ToCells(new BRect(rect.Left, rect.Bottom - height, rect.Width, height), offset).Intersect(clip), stroke.Color);
        Fill(frame, ToCells(new BRect(rect.Left, rect.Top, width, rect.Height), offset).Intersect(clip), stroke.Color);
        Fill(frame, ToCells(new BRect(rect.Right - width, rect.Top, width, rect.Height), offset).Intersect(clip), stroke.Color);
    }

    private void FillTriangle(TerminalFrameBuilder frame, BRenderCommand.FillTriangle triangle, BPoint offset, BRect clip)
    {
        if (triangle.Color.A == 0 || clip.IsEmpty)
            return;

        BPoint a = ToCellPoint(triangle.A, offset);
        BPoint b = ToCellPoint(triangle.B, offset);
        BPoint c = ToCellPoint(triangle.C, offset);
        double orientation = Edge(a, b, c);
        if (!double.IsFinite(orientation))
            throw new ArgumentException("Terminal projection requires a finite triangle area.");
        if (orientation == 0)
            return;
        if (orientation < 0)
            (b, c) = (c, b);

        BRect bounds = BRect.FromLTRB(
            Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)),
            Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y))).Intersect(clip);
        var style = new TerminalStyle(Background: ToTerminalColor(triangle.Color));
        for (int row = FirstCenter(bounds.Top); row < FirstCenter(bounds.Bottom); row++)
        {
            for (int column = FirstCenter(bounds.Left); column < FirstCenter(bounds.Right); column++)
            {
                var center = new BPoint(column + 0.5, row + 0.5);
                if (Edge(a, b, center) >= 0 && Edge(b, c, center) >= 0 && Edge(c, a, center) >= 0)
                    frame.SetCell(column, row, ' ', style);
            }
        }
    }

    private BPoint ToCellPoint(BPoint point, BPoint offset)
    {
        var result = new BPoint((point.X + offset.X) / cellWidth, (point.Y + offset.Y) / cellHeight);
        ValidatePoint(result);
        return result;
    }

    private static double Edge(BPoint start, BPoint end, BPoint point) =>
        (end.X - start.X) * (point.Y - start.Y) - (end.Y - start.Y) * (point.X - start.X);

    private static void DrawText(TerminalFrameBuilder frame, BRenderCommand.DrawText draw, BPoint origin, BRect clip)
    {
        if (clip.IsEmpty || draw.Text.Color.A == 0 || origin.Y < 0 || origin.Y >= frame.Rows)
            return;

        int row = (int)Math.Floor(origin.Y);
        double column = Math.Floor(origin.X);
        if (row + 0.5 < clip.Top || row + 0.5 >= clip.Bottom || column >= clip.Right)
            return;

        TerminalColor foreground = ToTerminalColor(draw.Text.Color);
        ReadOnlySpan<char> remaining = draw.Text.Text.AsSpan();
        while (!remaining.IsEmpty && column + 0.5 < clip.Right)
        {
            int length = System.Globalization.StringInfo.GetNextTextElementLength(remaining);
            if (column + 0.5 >= clip.Left)
                frame.SetTextCell((int)column, row, length == 1 ? remaining[0] : '?', foreground);

            remaining = remaining[length..];
            column++;
        }
    }

    private static TerminalColor ToTerminalColor(BColor color)
    {
        if (color.A != 255)
            throw new NotSupportedException("Terminal projection supports opaque paint and transparent no-ops.");

        return new TerminalColor(color.R, color.G, color.B);
    }
}
