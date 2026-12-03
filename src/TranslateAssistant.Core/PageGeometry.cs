using System.Text.Json.Serialization;

namespace TranslateAssistant.Core;

public readonly record struct PagePoint(double X, double Y);

public readonly record struct PageSize(double Width, double Height);

public readonly record struct PageViewport(PageRect ScreenBounds)
{
    public PagePoint ToPage(PagePoint screen) => new(
        (screen.X - ScreenBounds.X) / ScreenBounds.Width,
        (screen.Y - ScreenBounds.Y) / ScreenBounds.Height);

    public PagePoint ToScreen(PagePoint page) => new(
        ScreenBounds.X + page.X * ScreenBounds.Width,
        ScreenBounds.Y + page.Y * ScreenBounds.Height);
}

public readonly record struct PageRect(double X, double Y, double Width, double Height)
{
    public static PageRect FullPage => new(0, 0, 1, 1);

    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;
    [JsonIgnore] public double Area => Width * Height;

    public bool Contains(PagePoint point) =>
        point.X >= X && point.X <= Right && point.Y >= Y && point.Y <= Bottom;

    public PageRect Intersect(PageRect other)
    {
        double left = Math.Max(X, other.X);
        double top = Math.Max(Y, other.Y);
        return new PageRect(left, top, Math.Max(0, Math.Min(Right, other.Right) - left),
            Math.Max(0, Math.Min(Bottom, other.Bottom) - top));
    }

    public static PageRect Between(PagePoint first, PagePoint second) => new(
        Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
        Math.Abs(first.X - second.X), Math.Abs(first.Y - second.Y));
}
