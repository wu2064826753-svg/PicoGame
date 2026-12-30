using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ABiasMaterials
{
    // Render only the backdrop. The actual controls live in a sibling presenter.
    public sealed class FrostedGlassLayer : Grid
    {
        public static readonly DependencyProperty TargetElementProperty = DependencyProperty.Register(
            nameof(TargetElement), typeof(FrameworkElement), typeof(FrostedGlassLayer),
            new PropertyMetadata(null, (d, e) => ((FrostedGlassLayer)d).ConnectSource()));
        public static readonly DependencyProperty BlurRadiusProperty = Register(nameof(BlurRadius), 28d);
        public static readonly DependencyProperty CornerRadiusProperty = Register(nameof(CornerRadius), 0d);
        public static readonly DependencyProperty GlassTintProperty = Register<Brush>(nameof(GlassTint), null);
        public static readonly DependencyProperty RimBrushProperty = Register<Brush>(nameof(RimBrush), null);
        public static readonly DependencyProperty TopHighlightBrushProperty = Register<Brush>(nameof(TopHighlightBrush), null);
        public static readonly DependencyProperty ShadowOpacityProperty = Register(nameof(ShadowOpacity), 0d);

        private static DependencyProperty Register<T>(string name, T value) =>
            DependencyProperty.Register(name, typeof(T), typeof(FrostedGlassLayer),
                new PropertyMetadata(value, (d, e) => ((FrostedGlassLayer)d).UpdateSurface()));

        public FrameworkElement TargetElement { get => (FrameworkElement)GetValue(TargetElementProperty); set => SetValue(TargetElementProperty, value); }
        public double BlurRadius { get => (double)GetValue(BlurRadiusProperty); set => SetValue(BlurRadiusProperty, value); }
        public double CornerRadius { get => (double)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
        public Brush GlassTint { get => (Brush)GetValue(GlassTintProperty); set => SetValue(GlassTintProperty, value); }
        public Brush RimBrush { get => (Brush)GetValue(RimBrushProperty); set => SetValue(RimBrushProperty, value); }
        public Brush TopHighlightBrush { get => (Brush)GetValue(TopHighlightBrushProperty); set => SetValue(TopHighlightBrushProperty, value); }
        public double ShadowOpacity { get => (double)GetValue(ShadowOpacityProperty); set => SetValue(ShadowOpacityProperty, value); }

        private readonly VisualBrush sample = new VisualBrush
        {
            ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AutoLayoutContent = false
        };
        private readonly BlurEffect blur = new BlurEffect
        {
            KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance
        };
        private readonly DropShadowEffect shadow = new DropShadowEffect
        {
            Color = Color.FromRgb(18, 12, 8), BlurRadius = 44, ShadowDepth = 14, Direction = 270
        };
        private readonly Grid outside = new Grid();
        private readonly Border plate = new Border { Background = Brushes.Black };
        private readonly Grid inside = new Grid();
        private readonly Rectangle backing = new Rectangle();
        private readonly Border film = new Border();
        private readonly Rectangle highlight = new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Top };
        private FrameworkElement source;
        private Window owner;
        private bool queued;
        private double bleed;
        private Rect lastBounds = Rect.Empty;
        private bool clipReady;
        private Rect lastClipBounds;
        private double lastClipRadius;

        public FrostedGlassLayer()
        {
            IsHitTestVisible = false;
            plate.Effect = shadow;
            outside.Children.Add(plate);
            Children.Add(outside);
            backing.Fill = sample;
            backing.Effect = blur;
            inside.Children.Add(backing);
            inside.Children.Add(film);
            inside.Children.Add(highlight);
            inside.Opacity = 0;
            Children.Add(inside);
            UpdateSurface();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SizeChanged += OnSizeChanged;
            IsVisibleChanged += (s, e) => UpdateVisibility();
        }

        private void UpdateSurface()
        {
            bleed = Math.Ceiling(BlurRadius) + 8;
            blur.Radius = BlurRadius;
            backing.Margin = new Thickness(-bleed);
            shadow.Opacity = ShadowOpacity;
            outside.Visibility = ShadowOpacity > 0 ? Visibility.Visible : Visibility.Collapsed;
            plate.CornerRadius = film.CornerRadius = new CornerRadius(CornerRadius);
            film.Background = GlassTint;
            film.BorderBrush = RimBrush;
            film.BorderThickness = new Thickness(RimBrush == null ? 0 : 1);
            highlight.Fill = TopHighlightBrush;
            highlight.Margin = new Thickness(CornerRadius, RimBrush == null ? 0 : 1, CornerRadius, 0);
            lastBounds = Rect.Empty;
            UpdateClips();
            QueueSample();
        }

        private void UpdateClips()
        {
            var bounds = new Rect(RenderSize);
            if (clipReady && bounds == lastClipBounds && CornerRadius == lastClipRadius) return;
            clipReady = true;
            lastClipBounds = bounds;
            lastClipRadius = CornerRadius;
            var clip = new RectangleGeometry(bounds, CornerRadius, CornerRadius);
            inside.Clip = clip;
            // Cut out the opaque shadow caster, even when the native desktop shows through.
            bounds.Inflate(64, 64);
            outside.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds), clip);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            owner = Window.GetWindow(this);
            if (owner == null) return;
            owner.SizeChanged += OnWindowSizeChanged;
            owner.LayoutUpdated += OnLayoutUpdated;
            ConnectSource();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (owner == null) return;
            owner.SizeChanged -= OnWindowSizeChanged;
            owner.LayoutUpdated -= OnLayoutUpdated;
            owner = null;
            ConnectSource();
        }

        private void ConnectSource()
        {
            if (source != null) source.IsVisibleChanged -= OnSourceVisibilityChanged;
            source = owner == null ? null : TargetElement;
            if (source != null) source.IsVisibleChanged += OnSourceVisibilityChanged;
            UpdateVisibility();
        }

        private void OnSourceVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateVisibility();

        private void UpdateVisibility()
        {
            bool show = IsVisible && source?.IsVisible == true;
            backing.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            sample.Visual = show ? source : null;
            lastBounds = Rect.Empty;
            if (show)
            {
                if (!TrySyncSample()) QueueSample();
            }
            else
            {
                inside.Opacity = 0;
            }
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateClips();
            if (!TrySyncSample()) QueueSample();
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!TrySyncSample()) QueueSample();
        }

        private void OnLayoutUpdated(object sender, EventArgs e)
        {
            if (!TrySyncSample()) QueueSample();
        }

        private bool IsLayoutValid()
        {
            return owner != null && source != null && sample.Visual != null &&
                   IsMeasureValid && IsArrangeValid &&
                   source.IsMeasureValid && source.IsArrangeValid &&
                   ActualWidth > 0 && ActualHeight > 0 &&
                   source.ActualWidth > 0 && source.ActualHeight > 0 &&
                   Window.GetWindow(this) == owner && Window.GetWindow(source) == owner &&
                   owner.IsAncestorOf(this) && owner.IsAncestorOf(source);
        }

        private bool TrySyncSample()
        {
            if (!IsLayoutValid()) return false;
            UpdateClips();
            if (!TryGetChangedBounds(out Rect bounds))
            {
                if (!lastBounds.IsEmpty) inside.Opacity = 1;
                return true;
            }
            lastBounds = bounds;
            bounds.Inflate(bleed, bleed);
            sample.Viewbox = bounds;
            inside.Opacity = 1;
            return true;
        }

        private bool TryGetChangedBounds(out Rect bounds)
        {
            bounds = Rect.Empty;
            if (!IsLayoutValid()) return false;

            bounds = TransformToVisual(source).TransformBounds(new Rect(RenderSize));
            return lastBounds.IsEmpty || Math.Abs(bounds.X - lastBounds.X) >= .5 ||
                   Math.Abs(bounds.Y - lastBounds.Y) >= .5 || Math.Abs(bounds.Width - lastBounds.Width) >= .5 ||
                   Math.Abs(bounds.Height - lastBounds.Height) >= .5;
        }

        private void QueueSample()
        {
            if (queued || sample.Visual == null || Dispatcher.HasShutdownStarted) return;
            queued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                queued = false;
                TrySyncSample();
            }));
        }
    }

    // A Border alone does not clip the DataGrid's square header and scrollbar corners.
    public sealed class TableGlass : Border
    {
        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            Clip = new RectangleGeometry(new Rect(RenderSize), CornerRadius.TopLeft, CornerRadius.TopLeft);
        }
    }
}
