using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Controls;

/// <summary>
/// Renders the month-view event lanes without expanding every segment into a WPF control tree.
/// One instance is hosted by each month day cell.
/// </summary>
public sealed class MonthEventLayer : FrameworkElement
{
    internal const double LanePitch = 16;
    internal const double BarTopOffset = 1;
    internal const double BarHeight = 15;
    private const double CornerRadius = 2;
    private const double TodoIndicatorSize = 12;
    private const double TodoIndicatorGap = 3;

    private static readonly ConcurrentDictionary<string, Brush> BrushCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Typeface EventTypeface = new(
        new FontFamily("Meiryo UI"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

    private static readonly Typeface TodoTypeface = new(
        new FontFamily("Meiryo UI"),
        FontStyles.Normal,
        FontWeights.Bold,
        FontStretches.Normal);

    private static readonly Pen NormalBorderPen = CreateFrozenPen("#64748B", 1);
    private static readonly Pen SelectedBorderPen = CreateFrozenPen("#1D4ED8", 2);
    private static readonly Pen TodoBorderPen = CreateFrozenPen("#475569", 1);
    private static readonly Pen KeyboardFocusPen = CreateFrozenPen("#111827", 1);
    private static readonly Brush TodoCheckBrush = ResolveBrush("#DC2626");

    private readonly HashSet<CalendarEventSegment> _observedSegments = [];
    private readonly Dictionary<CalendarEventSegment, MonthEventSegmentAutomationPeer> _automationPeers =
        new(ReferenceEqualityComparer.Instance);
    private IList<CalendarEventSegment>? _subscribedSegments;
    private INotifyCollectionChanged? _subscribedCollection;
    private CalendarEventSegment? _toolTipSegment;
    private ToolTip? _activeEventToolTip;
    private int _keyboardSegmentIndex = -1;
    private readonly System.Windows.Threading.DispatcherTimer _toolTipOpenTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(800)
    };
    private readonly System.Windows.Threading.DispatcherTimer _toolTipCloseTimer;

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IList<CalendarEventSegment>),
        typeof(MonthEventLayer),
        new FrameworkPropertyMetadata(
            null,
            FrameworkPropertyMetadataOptions.AffectsRender,
            OnSegmentsChanged));

    public static readonly DependencyProperty EventFontSizeProperty = DependencyProperty.Register(
        nameof(EventFontSize),
        typeof(double),
        typeof(MonthEventLayer),
        new FrameworkPropertyMetadata(
            12d,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public MonthEventLayer()
    {
        SnapsToDevicePixels = true;
        Focusable = true;
        _toolTipCloseTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _toolTipOpenTimer.Tick += (_, _) => OpenEventToolTip();
        _toolTipCloseTimer.Tick += (_, _) => CloseEventToolTip();
        Loaded += MonthEventLayer_Loaded;
        Unloaded += MonthEventLayer_Unloaded;
    }

    public IList<CalendarEventSegment>? Segments
    {
        get => (IList<CalendarEventSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public double EventFontSize
    {
        get => (double)GetValue(EventFontSizeProperty);
        set => SetValue(EventFontSizeProperty, value);
    }

    public event EventHandler<MonthEventSegmentInvokedEventArgs>? SegmentInvoked;

    protected override AutomationPeer OnCreateAutomationPeer() => new MonthEventLayerAutomationPeer(this);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var segments = GetAccessibleSegments();
        if (segments.Length == 0) return;

        if (e.Key is Key.Down or Key.Right or Key.Up or Key.Left)
        {
            var delta = e.Key is Key.Down or Key.Right ? 1 : -1;
            var targetIndex = _keyboardSegmentIndex < 0
                ? delta > 0 ? 0 : segments.Length - 1
                : _keyboardSegmentIndex + delta;
            if (targetIndex < 0 || targetIndex >= segments.Length)
                return;
            _keyboardSegmentIndex = targetIndex;
            SegmentInvoked?.Invoke(this, new MonthEventSegmentInvokedEventArgs(segments[_keyboardSegmentIndex], false));
            InvalidateVisual();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space)
        {
            if (_keyboardSegmentIndex < 0) _keyboardSegmentIndex = 0;
            SegmentInvoked?.Invoke(this, new MonthEventSegmentInvokedEventArgs(segments[_keyboardSegmentIndex], true));
            e.Handled = true;
        }
    }

    internal void InvokeAutomationSegment(CalendarEventSegment segment, bool activate = true)
    {
        if (IsAccessibleSegment(segment))
            SegmentInvoked?.Invoke(this, new MonthEventSegmentInvokedEventArgs(segment, activate));
    }

    internal void RemoveAutomationSelection(CalendarEventSegment segment)
    {
        if (IsAccessibleSegment(segment) && segment.IsSelected)
            SegmentInvoked?.Invoke(this, new MonthEventSegmentInvokedEventArgs(segment, false, isSelected: false));
    }

    internal MonthEventSegmentAutomationPeer[] GetAccessibleAutomationPeers()
    {
        var segments = GetAccessibleSegments();
        var current = new HashSet<CalendarEventSegment>(segments, ReferenceEqualityComparer.Instance);
        foreach (var stale in _automationPeers.Keys.Where(segment => !current.Contains(segment)).ToArray())
            _automationPeers.Remove(stale);

        return segments.Select(segment =>
        {
            if (!_automationPeers.TryGetValue(segment, out var peer))
            {
                peer = new MonthEventSegmentAutomationPeer(this, segment);
                _automationPeers.Add(segment, peer);
            }
            return peer;
        }).ToArray();
    }

    internal bool IsAccessibleSegment(CalendarEventSegment segment) =>
        GetAccessibleSegments().Any(candidate => ReferenceEquals(candidate, segment));

    private void NotifyAutomationTreeChanged()
    {
        if (FrameworkElementAutomationPeer.CreatePeerForElement(this) is MonthEventLayerAutomationPeer peer)
        {
            var provider = peer.Provider;
            if (provider is null)
            {
                return;
            }

            AutomationInteropProvider.RaiseStructureChangedEvent(
                provider,
                new StructureChangedEventArgs(StructureChangeType.ChildrenInvalidated, []));
        }
    }

    internal CalendarEventSegment[] GetAccessibleSegments() => Segments?
        .Where(segment => segment.IsVisible && segment.Event is not null
            && segment.Lane >= 0 && segment.Lane * LanePitch < RenderSize.Height)
        .OrderBy(segment => segment.Lane).ToArray() ?? [];

    public CalendarEventSegment? HitTestSegment(Point point)
    {
        var segments = Segments;
        if (segments is null
            || point.X < 0
            || point.X >= RenderSize.Width
            || point.Y < 0
            || point.Y >= RenderSize.Height)
        {
            return null;
        }

        var lane = (int)(point.Y / LanePitch);
        if (lane < 0 || lane >= segments.Count)
        {
            return null;
        }

        var laneOffset = point.Y - lane * LanePitch;
        if (laneOffset < BarTopOffset || laneOffset >= BarTopOffset + BarHeight)
        {
            return null;
        }

        CalendarEventSegment? segment = segments[lane];
        if (segment.Lane != lane)
        {
            segment = segments.FirstOrDefault(candidate => candidate.Lane == lane);
        }

        return segment?.Event is null ? null : segment;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (RenderSize.Width <= 0 || RenderSize.Height <= 0)
        {
            return;
        }

        // Keep the whole cell hit-testable while avoiding child UIElements.
        drawingContext.DrawRectangle(
            Brushes.Transparent,
            null,
            new Rect(new Point(0, 0), RenderSize));

        var segments = Segments;
        if (segments is null || segments.Count == 0)
        {
            return;
        }

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var segment in segments)
        {
            if (!segment.IsVisible)
            {
                continue;
            }

            var top = segment.Lane * LanePitch + BarTopOffset;
            if (top >= RenderSize.Height)
            {
                continue;
            }

            DrawSegment(drawingContext, segment, top, pixelsPerDip);
        }

        if (IsKeyboardFocusWithin)
        {
            var keyboardSegments = GetAccessibleSegments();
            if (_keyboardSegmentIndex >= 0 && _keyboardSegmentIndex < keyboardSegments.Length)
            {
                var top = keyboardSegments[_keyboardSegmentIndex].Lane * LanePitch + BarTopOffset;
                drawingContext.DrawRectangle(null, KeyboardFocusPen, new Rect(0.5, top + 0.5,
                    Math.Max(0, RenderSize.Width - 1), Math.Max(0, BarHeight - 1)));
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _toolTipCloseTimer.Stop();

        var segment = HitTestSegment(e.GetPosition(this));
        if (ReferenceEquals(_toolTipSegment, segment))
        {
            return;
        }

        CloseEventToolTip();
        _toolTipSegment = segment;
        if (string.IsNullOrWhiteSpace(segment?.ToolTipText))
        {
            return;
        }

        _toolTipOpenTimer.Start();
    }

    private void OpenEventToolTip()
    {
        _toolTipOpenTimer.Stop();
        var segment = _toolTipSegment;
        if (segment is null || !IsMouseOver || Mouse.LeftButton != MouseButtonState.Released ||
            !ReferenceEquals(segment, HitTestSegment(Mouse.GetPosition(this))))
        {
            CloseEventToolTip();
            return;
        }

        var eventToolTip = new ToolTip
        {
            Content = segment.ToolTipText,
            ContentTemplate = (DataTemplate)FindResource("EventDetailsToolTipTemplate"),
            PlacementTarget = this,
            Placement = PlacementMode.Mouse,
            StaysOpen = true
        };
        eventToolTip.MouseEnter += (_, _) => _toolTipCloseTimer.Stop();
        eventToolTip.MouseLeave += (_, _) => _toolTipCloseTimer.Start();
        _activeEventToolTip = eventToolTip;
        ToolTip = eventToolTip;
        eventToolTip.IsOpen = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_activeEventToolTip is null)
            CloseEventToolTip();
        else
            _toolTipCloseTimer.Start();
        base.OnMouseLeave(e);
    }

    private void CloseEventToolTip()
    {
        _toolTipOpenTimer.Stop();
        _toolTipCloseTimer.Stop();
        if (_activeEventToolTip is not null)
        {
            _activeEventToolTip.IsOpen = false;
            _activeEventToolTip = null;
        }

        ToolTip = null;
        _toolTipSegment = null;
    }

    private void DrawSegment(
        DrawingContext drawingContext,
        CalendarEventSegment segment,
        double top,
        double pixelsPerDip)
    {
        var clipHeight = Math.Min(BarHeight, Math.Max(0, RenderSize.Height - top));
        if (clipHeight <= 0)
        {
            return;
        }

        drawingContext.PushClip(new RectangleGeometry(
            new Rect(0, top, RenderSize.Width, clipHeight)));

        try
        {
            var pen = segment.IsSelected ? SelectedBorderPen : NormalBorderPen;
            var borderThickness = pen.Thickness;
            var left = segment.IsWeekSegmentStart ? 0 : -CornerRadius;
            var right = segment.IsWeekSegmentEnd ? RenderSize.Width : RenderSize.Width + CornerRadius;
            var radius = segment.IsWeekSegmentStart || segment.IsWeekSegmentEnd ? CornerRadius : 0;

            var shapeRect = new Rect(
                left + borderThickness / 2,
                top + borderThickness / 2,
                Math.Max(0, right - left - borderThickness),
                Math.Max(0, BarHeight - borderThickness));

            if (shapeRect.Width <= 0 || shapeRect.Height <= 0)
            {
                return;
            }

            drawingContext.DrawRoundedRectangle(
                ResolveBrush(segment.DisplayColor),
                pen,
                shapeRect,
                radius,
                radius);

            if (!segment.ShowText)
            {
                return;
            }

            var contentLeft = borderThickness + (segment.Lane == 0 ? 26 : 2);
            if (segment.ShowTodoIndicator)
            {
                DrawTodoIndicator(drawingContext, segment, contentLeft, top, pixelsPerDip);
                contentLeft += TodoIndicatorSize + TodoIndicatorGap;
            }

            DrawEventText(drawingContext, segment, contentLeft, top, borderThickness, pixelsPerDip);
        }
        finally
        {
            drawingContext.Pop();
        }
    }

    private static void DrawTodoIndicator(
        DrawingContext drawingContext,
        CalendarEventSegment segment,
        double left,
        double top,
        double pixelsPerDip)
    {
        var indicatorTop = top + (BarHeight - TodoIndicatorSize) / 2;
        var indicatorRect = new Rect(
            left + TodoBorderPen.Thickness / 2,
            indicatorTop + TodoBorderPen.Thickness / 2,
            TodoIndicatorSize - TodoBorderPen.Thickness,
            TodoIndicatorSize - TodoBorderPen.Thickness);

        drawingContext.DrawRectangle(Brushes.White, TodoBorderPen, indicatorRect);

        if (string.IsNullOrEmpty(segment.TodoCheckGlyph))
        {
            return;
        }

        var checkText = new FormattedText(
            segment.TodoCheckGlyph,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            TodoTypeface,
            11,
            TodoCheckBrush,
            pixelsPerDip);

        drawingContext.DrawText(checkText, new Point(left - 1, indicatorTop - 2));
    }

    private void DrawEventText(
        DrawingContext drawingContext,
        CalendarEventSegment segment,
        double left,
        double top,
        double borderThickness,
        double pixelsPerDip)
    {
        var availableWidth = RenderSize.Width - left - borderThickness - 2;
        if (availableWidth <= 0 || string.IsNullOrEmpty(segment.DisplayText))
        {
            return;
        }

        var fontSize = double.IsFinite(EventFontSize) && EventFontSize > 0
            ? EventFontSize
            : 12d;

        var text = new FormattedText(
            segment.DisplayText,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            EventTypeface,
            fontSize,
            ResolveBrush(segment.DisplayForegroundColor),
            pixelsPerDip)
        {
            MaxTextWidth = availableWidth,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };

        var textTop = top + Math.Max(0, (BarHeight - text.Height) / 2);
        drawingContext.DrawText(text, new Point(left, textTop));
    }

    private static void OnSegmentsChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs e)
    {
        var layer = (MonthEventLayer)dependencyObject;
        layer.DetachSubscriptions();
        if (layer.IsLoaded)
        {
            layer.AttachSubscriptions();
        }

        layer.CloseEventToolTip();
        layer.InvalidateVisual();
        layer.NotifyAutomationTreeChanged();
    }

    private void MonthEventLayer_Loaded(object sender, RoutedEventArgs e)
    {
        AttachSubscriptions();
        InvalidateVisual();
    }

    private void MonthEventLayer_Unloaded(object sender, RoutedEventArgs e)
    {
        DetachSubscriptions();
        CloseEventToolTip();
    }

    private void AttachSubscriptions()
    {
        var segments = Segments;
        if (segments is null || ReferenceEquals(_subscribedSegments, segments))
        {
            return;
        }

        DetachSubscriptions();

        _subscribedSegments = segments;
        if (segments is INotifyCollectionChanged collection)
        {
            _subscribedCollection = collection;
            collection.CollectionChanged += Segments_CollectionChanged;
        }

        RebuildSegmentSubscriptions();
    }

    private void DetachSubscriptions()
    {
        if (_subscribedCollection is not null)
        {
            _subscribedCollection.CollectionChanged -= Segments_CollectionChanged;
        }

        foreach (var segment in _observedSegments)
        {
            segment.PropertyChanged -= Segment_PropertyChanged;
        }

        _observedSegments.Clear();
        _subscribedCollection = null;
        _subscribedSegments = null;
    }

    private void Segments_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildSegmentSubscriptions();
        CloseEventToolTip();
        InvalidateVisual();
        NotifyAutomationTreeChanged();
    }

    private void RebuildSegmentSubscriptions()
    {
        foreach (var segment in _observedSegments)
        {
            segment.PropertyChanged -= Segment_PropertyChanged;
        }

        _observedSegments.Clear();

        if (_subscribedSegments is null)
        {
            return;
        }

        foreach (var segment in _subscribedSegments)
        {
            if (_observedSegments.Add(segment))
            {
                segment.PropertyChanged += Segment_PropertyChanged;
            }
        }
    }

    private void Segment_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName == nameof(CalendarEventSegment.IsSelected))
        {
            InvalidateVisual();
            (FrameworkElementAutomationPeer.CreatePeerForElement(this) as MonthEventLayerAutomationPeer)
                ?.RaiseSelectionChanged(sender as CalendarEventSegment);
        }
    }

    private static Pen CreateFrozenPen(string color, double thickness)
    {
        var pen = new Pen(ResolveBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    private static Brush ResolveBrush(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Brushes.Transparent;
        }

        return BrushCache.GetOrAdd(value, static colorText =>
        {
            try
            {
                if (ColorConverter.ConvertFromString(colorText) is not Color color)
                {
                    return Brushes.Transparent;
                }

                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
            catch (FormatException)
            {
                return Brushes.Transparent;
            }
            catch (NotSupportedException)
            {
                return Brushes.Transparent;
            }
        });
    }
}

public sealed class MonthEventSegmentInvokedEventArgs(CalendarEventSegment segment, bool activate, bool isSelected = true) : EventArgs
{
    public CalendarEventSegment Segment { get; } = segment;
    public bool Activate { get; } = activate;
    public bool IsSelected { get; } = isSelected;
}

internal sealed class MonthEventLayerAutomationPeer(MonthEventLayer owner) : FrameworkElementAutomationPeer(owner), ISelectionProvider
{
    protected override string GetClassNameCore() => nameof(MonthEventLayer);
    protected override string GetNameCore() => AutomationProperties.GetName(Owner) is { Length: > 0 } name ? name : "月表示の予定";
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
    public bool CanSelectMultiple => false;
    public bool IsSelectionRequired => false;
    public IRawElementProviderSimple[] GetSelection() => owner.GetAccessibleAutomationPeers()
        .Where(peer => peer.IsSelected)
        .Select(ProviderFromPeer)
        .ToArray();

    internal IRawElementProviderSimple Provider => ProviderFromPeer(this);

    internal void RaiseSelectionChanged(CalendarEventSegment? segment)
    {
        if (segment is null) return;
        var peer = owner.GetAccessibleAutomationPeers().FirstOrDefault(candidate => ReferenceEquals(candidate.Segment, segment));
        if (peer is null) return;
        peer.RaiseAutomationEvent(segment.IsSelected
            ? AutomationEvents.SelectionItemPatternOnElementSelected
            : AutomationEvents.SelectionItemPatternOnElementRemovedFromSelection);
        RaiseAutomationEvent(AutomationEvents.SelectionPatternOnInvalidated);
    }
    public override object? GetPattern(PatternInterface patternInterface) => patternInterface == PatternInterface.Selection ? this : null;

    protected override List<AutomationPeer>? GetChildrenCore()
    {
        var children = owner.GetAccessibleAutomationPeers()
            .Cast<AutomationPeer>()
            .ToList();
        return children is { Count: > 0 } ? children : null;
    }
}

internal sealed class MonthEventSegmentAutomationPeer(MonthEventLayer owner, CalendarEventSegment segment) : FrameworkElementAutomationPeer(owner), IInvokeProvider, ISelectionItemProvider
{
    protected override string GetClassNameCore() => "CalendarEvent";
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
    internal CalendarEventSegment Segment => segment;
    protected override string GetNameCore() => $"{segment.Date:yyyy年M月d日} {segment.Event?.Title}".Trim();
    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;
    protected override List<AutomationPeer>? GetChildrenCore() => null;
    protected override Rect GetBoundingRectangleCore()
    {
        if (!owner.IsAccessibleSegment(segment) || !owner.IsVisible)
            return Rect.Empty;
        try
        {
            var top = segment.Lane * MonthEventLayer.LanePitch + MonthEventLayer.BarTopOffset;
            var topLeft = owner.PointToScreen(new Point(0, top));
            var bottomRight = owner.PointToScreen(new Point(owner.RenderSize.Width, top + MonthEventLayer.BarHeight));
            return new Rect(topLeft, bottomRight);
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }
    }
    protected override bool IsOffscreenCore() => GetBoundingRectangleCore().IsEmpty;
    public bool IsSelected => segment.IsSelected;
    public IRawElementProviderSimple SelectionContainer => ProviderFromPeer(FrameworkElementAutomationPeer.CreatePeerForElement(owner)!);
    public void AddToSelection() => Select();
    public void RemoveFromSelection() => owner.RemoveAutomationSelection(segment);
    public void Select() => owner.InvokeAutomationSegment(segment, activate: false);
    public override object? GetPattern(PatternInterface patternInterface) => patternInterface switch
    {
        PatternInterface.Invoke => this,
        PatternInterface.SelectionItem => this,
        _ => null
    };
    void IInvokeProvider.Invoke() => owner.InvokeAutomationSegment(segment);
}
