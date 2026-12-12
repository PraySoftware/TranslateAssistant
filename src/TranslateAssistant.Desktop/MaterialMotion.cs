using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Animation.Easings;
using Avalonia.Styling;

namespace TranslateAssistant.Desktop;

internal static class MaterialMotion
{
    public static void Register()
    {
        Control.LoadedEvent.AddClassHandler<Window>((window, e) =>
        {
            if (e.Source == window && window.Classes.Contains("material") && window.Content is Control content)
                Reveal(content);
        });
    }

    public static void Reveal(Visual target)
    {
        var fade = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(165),
            Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, .35) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1d) } }
            }
        };
        _ = fade.RunAsync(target);
    }
}
