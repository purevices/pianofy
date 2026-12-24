using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pianofy;

/// <summary>A spring that settles with a hint of overshoot. Does nothing when Windows animations are turned off.</summary>
public sealed class Spring : EasingFunctionBase
{
    public Spring() => EasingMode = EasingMode.EaseIn;
    protected override Freezable CreateInstanceCore() => new Spring();
    protected override double EaseInCore(double t) => t >= 1 || !SystemParameters.ClientAreaAnimation ? 1
        : 1 - Math.Exp(-7 * t) * (Math.Cos(6 * t) + 7.0 / 6 * Math.Sin(6 * t));
}

/// <summary>A bordered box whose rounded corners also cut off what is inside it.</summary>
public sealed class Card : Border
{
    protected override Size ArrangeOverride(Size size)
    {
        size = base.ArrangeOverride(size);
        if (Child is { } child)
            child.Clip = new RectangleGeometry(new(child.RenderSize), CornerRadius.TopLeft - 1, CornerRadius.TopLeft - 1);
        return size;
    }
}

/// <summary>A row of radio buttons with one pill that slides to the chosen one.</summary>
public sealed class Segments : StackPanel
{
    public static readonly DependencyProperty PillProperty = Register<Brush?>(nameof(Pill), null);
    static readonly DependencyProperty LeftProperty = Register(nameof(Left), 0.0), PillWidthProperty = Register(nameof(PillWidth), 0.0);
    static DependencyProperty Register<T>(string name, T value) => DependencyProperty.Register(name, typeof(T), typeof(Segments),
        new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Pill { get => (Brush?)GetValue(PillProperty); set => SetValue(PillProperty, value); }
    double Left => (double)GetValue(LeftProperty);
    double PillWidth => (double)GetValue(PillWidthProperty);
    Rect target;

    public Segments()
    {
        Orientation = Orientation.Horizontal;
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => MovePill()));
    }

    protected override Size ArrangeOverride(Size size)
    {
        size = base.ArrangeOverride(size);
        MovePill();
        return size;
    }

    void MovePill()
    {
        if (InternalChildren.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true) is not { } chosen) return;
        var to = LayoutInformation.GetLayoutSlot(chosen);
        if (to.Width == 0 || to == target) return;
        bool jump = target.Width == 0;
        target = to;
        foreach (var (property, value) in new[] { (LeftProperty, to.X), (PillWidthProperty, to.Width) })
            BeginAnimation(property, new DoubleAnimation(value, TimeSpan.FromMilliseconds(jump ? 0 : 420)) { EasingFunction = new Spring() });
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (PillWidth > 0) dc.DrawRoundedRectangle(Pill, null, new(Left, 0, PillWidth, ActualHeight), ActualHeight / 2, ActualHeight / 2);
    }
}
