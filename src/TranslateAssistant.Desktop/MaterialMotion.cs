using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Styling;

namespace TranslateAssistant.Desktop;

internal static class MaterialMotion
{
    // Avalonia 12 的 RenderTransform 属性类型是 ITransform，关键帧需要显式指定插值器。
    private sealed class TransformAnimator : InterpolatingAnimator<ITransform>
    {
        public override ITransform Interpolate(double progress, ITransform from, ITransform to) =>
            TransformOperations.Interpolate((TransformOperations)from, (TransformOperations)to, progress);
    }

    private static readonly SplineEasing EmphasizedDecelerate = new(0.05, 0.7, 0.1, 1.0);
    private static readonly SplineEasing StandardDecelerate = new(0, 0, 0, 1);
    private static readonly ConditionalWeakTable<Visual, CancellationTokenSource> Running = new();
    private static IDisposable? windowLoaded;
    private static IDisposable? windowKeyDown;

    public static bool Reduced
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value)
                foreach (var (target, _) in Running)
                    Cancel(target);
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                foreach (var window in desktop.Windows)
                    ApplyReducedMotionClass(window);
        }
    }

    public static void Register()
    {
        windowLoaded ??= Control.LoadedEvent.AddClassHandler<Window>((window, e) =>
        {
            if (e.Source != window) return;
            ApplyReducedMotionClass(window);
            if (window.Classes.Contains("material") && window.Content is Control content)
                SlideReveal(content, dx: 0, dy: 8, durationMs: 185);
        });
        windowKeyDown ??= InputElement.KeyDownEvent.AddClassHandler<Window>((window, e) =>
        {
            if (e.Handled || window is MainWindow or UpdateInstallerWindow)
                return;
            bool cmd = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && !e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            if (cmd && e.Key == Key.W)
            {
                e.Handled = true;
                window.Close();
                return;
            }
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                e.Source is not TextBox and not ComboBox)
            {
                e.Handled = true;
                window.Close();
            }
        }, RoutingStrategies.Bubble);
    }

    public static void ApplyReducedMotionClass(Window window) =>
        window.Classes.Set("reduced-motion", Reduced);

    public static void Reveal(Visual target, int durationMs = 165) =>
        Play(target, durationMs, 0.35, StandardDecelerate);

    public static void SlideReveal(Visual target, double dx = 0, double dy = 8, int durationMs = 180) =>
        Play(target, durationMs, 0, EmphasizedDecelerate, new Vector(dx, dy));

    public static void PopIn(Visual target, double startScale = 0.96, double dy = 6, int durationMs = 155)
    {
        target.RenderTransformOrigin = RelativePoint.Center;
        Play(target, durationMs, 0, EmphasizedDecelerate, new Vector(0, dy), startScale);
    }

    public static void PageTurn(Visual target, int direction, int durationMs = 125) =>
        Play(target, durationMs, direction == 0 ? 0.78 : 0.72, StandardDecelerate, new Vector(Math.Sign(direction) * 14, 0));

    public static async Task FadeOutAndHideAsync(Visual target, int durationMs = 220, CancellationToken token = default)
    {
        Cancel(target);
        if (Reduced || !target.IsVisible)
        {
            target.IsVisible = false;
            target.Opacity = 1;
            return;
        }
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(durationMs),
            Easing = StandardDecelerate,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, target.Opacity) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 0d) } }
            }
        };
        try
        {
            await animation.RunAsync(target, token);
        }
        catch (OperationCanceledException) { }
        target.IsVisible = false;
        target.Opacity = 1;
    }

    private static void Cancel(Visual target)
    {
        if (Running.Remove(target, out var previous))
        {
            previous.Cancel();
            previous.Dispose();
        }
    }

    private static async void Play(Visual target, int durationMs, double opacity, Easing easing,
        Vector? offset = null, double scale = 1)
    {
        Cancel(target);
        // 最终值作为基础值，取消或完成时由 Avalonia 移除动画层。纯淡入保留控件自身的变换。
        target.Opacity = 1;
        if (offset.HasValue)
            target.RenderTransform = null;
        if (Reduced) return;

        var start = new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, opacity) } };
        var end = new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1d) } };
        if (offset is { } translation && (translation != default || scale != 1))
        {
            var transform = TransformOperations.CreateBuilder(2);
            if (scale != 1) transform.AppendScale(scale, scale);
            transform.AppendTranslate(translation.X, translation.Y);
            var animator = new TransformAnimator();
            var from = new Setter(Visual.RenderTransformProperty, transform.Build());
            var to = new Setter(Visual.RenderTransformProperty, TransformOperations.Identity);
            Animation.SetAnimator(from, animator);
            Animation.SetAnimator(to, animator);
            start.Setters.Add(from);
            end.Setters.Add(to);
        }
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(durationMs),
            Easing = easing,
            Children = { start, end }
        };
        var source = new CancellationTokenSource();
        Running.Add(target, source);
        try
        {
            await animation.RunAsync(target, source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            if (Running.TryGetValue(target, out var current) && current == source)
            {
                Running.Remove(target);
                source.Dispose();
            }
        }
    }
}
