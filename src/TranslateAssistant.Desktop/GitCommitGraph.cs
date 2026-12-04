using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TranslateAssistant.Desktop;

public sealed class GitCommitGraph : Control
{
    public static readonly StyledProperty<string?> GraphProperty = AvaloniaProperty.Register<GitCommitGraph, string?>(nameof(Graph));
    private const int LaneWidth = 13;
    private const int MaxLanes = 8;

    static GitCommitGraph() => AffectsRender<GitCommitGraph>(GraphProperty);

    public string? Graph
    {
        get => GetValue(GraphProperty);
        set => SetValue(GraphProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Graph is not { Length: > 0 } graph)
            return;
        string[] rows = graph.Split('\n');
        double height = Bounds.Height / rows.Length;
        IBrush[] colors = [App.Brush("ReaderAccent"), App.Brush("ReaderSuccess"), App.Brush("ReaderMuted")];
        int lanes = Math.Min(MaxLanes, Math.Max(1, (int)Bounds.Width / LaneWidth));
        for (int r = 0; r < rows.Length; r++)
        {
            double startY = r * height;
            double endY = (r + 1) * height + 0.4;
            var glyphs = rows[r];
            for (int i = 0; i < Math.Min(glyphs.Length, 2 * lanes - 1); i++)
            {
                double x = 7 + i * (LaneWidth / 2d);
                int lane = i / 2;
                var brush = colors[lane % colors.Length];
                var pen = new Pen(brush, 1.5);
                double halfLane = LaneWidth / 2d;
                switch (glyphs[i])
                {
                    case '|':
                        context.DrawLine(pen, new(x, startY), new(x, endY));
                        break;
                    case '*':
                        context.DrawLine(pen, new(x, startY), new(x, endY));
                        context.DrawEllipse(brush, null, new Point(x, startY + (height / 2)), 3.5, 3.5);
                        break;
                    case '/':
                        context.DrawLine(pen, new(x + halfLane, startY), new(x - halfLane, endY));
                        break;
                    case '\\':
                        context.DrawLine(pen, new(x - halfLane, startY), new(x + halfLane, endY));
                        break;
                    case '_':
                    case '-':
                    case '.':
                        context.DrawLine(pen, new(x - halfLane, startY + (height / 2)), new(x + halfLane, startY + (height / 2)));
                        break;
                }
            }
        }
    }
}
