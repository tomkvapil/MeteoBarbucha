using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using MeteoBarbucha.Core.Models;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.Controls
{
    public readonly struct SkiaViewportState
    {
        public double ZoomLevel { get; }
        public double PanX { get; }
        public double PanY { get; }
        public double ViewportWidth { get; }
        public double ViewportHeight { get; }
        public Point? HoverScreenPoint { get; }
        public GeoPoint? HoverWorldCoordinate { get; }

        public SkiaViewportState(
            double zoomLevel,
            double panX,
            double panY,
            double viewportWidth,
            double viewportHeight,
            Point? hoverScreenPoint,
            GeoPoint? hoverWorldCoordinate)
        {
            ZoomLevel = zoomLevel;
            PanX = panX;
            PanY = panY;
            ViewportWidth = viewportWidth;
            ViewportHeight = viewportHeight;
            HoverScreenPoint = hoverScreenPoint;
            HoverWorldCoordinate = hoverWorldCoordinate;
        }
    }

    public readonly struct GeoBounds
    {
        public double MinLon { get; }
        public double MaxLon { get; }
        public double MinLat { get; }
        public double MaxLat { get; }

        public bool IsValid => MaxLon > MinLon && MaxLat > MinLat;

        public GeoBounds(double minLon, double maxLon, double minLat, double maxLat)
        {
            MinLon = minLon;
            MaxLon = maxLon;
            MinLat = minLat;
            MaxLat = maxLat;
        }

        public static GeoBounds CzechiaDefault => new GeoBounds(12.00, 18.90, 48.50, 51.10);
    }

    public sealed class ViewportPointerEventArgs : EventArgs
    {
        public Point ScreenPoint { get; }
        public Point ContentPoint { get; }
        public GeoPoint? WorldCoordinate { get; }
        public double ZoomLevel { get; }

        public ViewportPointerEventArgs(Point screenPoint, Point contentPoint, GeoPoint? worldCoordinate, double zoomLevel)
        {
            ScreenPoint = screenPoint;
            ContentPoint = contentPoint;
            WorldCoordinate = worldCoordinate;
            ZoomLevel = zoomLevel;
        }
    }

    /// <summary>
    /// Reusable GPU-accelerated SkiaSharp viewport control for Avalonia 11.
    /// Supports 60fps wheel-zoom, drag-pan, world-coordinate hover readout, click detection,
    /// custom SKCanvas vector render delegates, and disposal-safe SKBitmap rendering.
    /// </summary>
    public class SkiaViewportControl : Control, IDisposable
    {
        private static readonly CultureInfo CzechCulture = CultureInfo.GetCultureInfo("cs-CZ");
        private const double DragThresholdPx = 4.5;

        public static readonly StyledProperty<double> ZoomLevelProperty =
            AvaloniaProperty.Register<SkiaViewportControl, double>(nameof(ZoomLevel), 1.0, coerce: CoerceZoom);

        public static readonly StyledProperty<double> MinZoomProperty =
            AvaloniaProperty.Register<SkiaViewportControl, double>(nameof(MinZoom), 1.0);

        public static readonly StyledProperty<double> MaxZoomProperty =
            AvaloniaProperty.Register<SkiaViewportControl, double>(nameof(MaxZoom), 12.0);

        public static readonly StyledProperty<bool> IsZoomPanEnabledProperty =
            AvaloniaProperty.Register<SkiaViewportControl, bool>(nameof(IsZoomPanEnabled), true);

        public static readonly StyledProperty<bool> RequireCtrlForWheelZoomProperty =
            AvaloniaProperty.Register<SkiaViewportControl, bool>(nameof(RequireCtrlForWheelZoom), false);

        public static readonly StyledProperty<bool> InvalidateOnHoverProperty =
            AvaloniaProperty.Register<SkiaViewportControl, bool>(nameof(InvalidateOnHover), false);

        public static readonly StyledProperty<GeoPoint?> HoverWorldCoordinateProperty =
            AvaloniaProperty.Register<SkiaViewportControl, GeoPoint?>(nameof(HoverWorldCoordinate), null);

        public static readonly StyledProperty<string> HoverReadoutTextProperty =
            AvaloniaProperty.Register<SkiaViewportControl, string>(nameof(HoverReadoutText), "");

        public static readonly StyledProperty<GeoBounds?> WorldBoundsProperty =
            AvaloniaProperty.Register<SkiaViewportControl, GeoBounds?>(nameof(WorldBounds), null);

        private readonly object _renderLock = new object();
        private SKBitmap _bitmap;
        private SKImage _cachedImage;
        private bool _ownsBitmap;
        private Action<SKCanvas, SKRect, SkiaViewportState> _renderCallback;
        private Func<Point, Size, SkiaViewportState, GeoPoint?> _screenToWorldConverter;
        private bool _disposed;

        private double _panX;
        private double _panY;
        private bool _isPointerDown;
        private bool _isDragging;
        private bool _suppressTransformEvents;
        private Point _pointerDownPos;
        private double _dragStartPanX;
        private double _dragStartPanY;
        private Point? _lastHoverPoint;

        public double ZoomLevel
        {
            get => GetValue(ZoomLevelProperty);
            set => SetValue(ZoomLevelProperty, value);
        }

        public double MinZoom
        {
            get => GetValue(MinZoomProperty);
            set => SetValue(MinZoomProperty, value);
        }

        public double MaxZoom
        {
            get => GetValue(MaxZoomProperty);
            set => SetValue(MaxZoomProperty, value);
        }

        public bool IsZoomPanEnabled
        {
            get => GetValue(IsZoomPanEnabledProperty);
            set => SetValue(IsZoomPanEnabledProperty, value);
        }

        /// <summary>
        /// When true (used inside vertical ScrollViewers such as Synoptic Evropa), plain mouse wheel
        /// scrolls the parent ScrollViewer smoothly while Ctrl+Wheel zooms the chart.
        /// </summary>
        public bool RequireCtrlForWheelZoom
        {
            get => GetValue(RequireCtrlForWheelZoomProperty);
            set => SetValue(RequireCtrlForWheelZoomProperty, value);
        }

        /// <summary>
        /// When true, pointer hover & exit trigger lightweight visual invalidation so interactive
        /// map renderers can draw a floating value tooltip right under the cursor.
        /// </summary>
        public bool InvalidateOnHover
        {
            get => GetValue(InvalidateOnHoverProperty);
            set => SetValue(InvalidateOnHoverProperty, value);
        }

        public GeoPoint? HoverWorldCoordinate
        {
            get => GetValue(HoverWorldCoordinateProperty);
            private set => SetValue(HoverWorldCoordinateProperty, value);
        }

        public string HoverReadoutText
        {
            get => GetValue(HoverReadoutTextProperty);
            private set => SetValue(HoverReadoutTextProperty, value);
        }

        public GeoBounds? WorldBounds
        {
            get => GetValue(WorldBoundsProperty);
            set => SetValue(WorldBoundsProperty, value);
        }

        public double PanX => _panX;
        public double PanY => _panY;

        public Action<SKCanvas, SKRect, SkiaViewportState> RenderCallback
        {
            get
            {
                lock (_renderLock) return _renderCallback;
            }
            set
            {
                lock (_renderLock) _renderCallback = value;
                InvalidateVisual();
            }
        }

        public Func<Point, Size, SkiaViewportState, GeoPoint?> ScreenToWorldConverter
        {
            get => _screenToWorldConverter;
            set => _screenToWorldConverter = value;
        }

        public event EventHandler<ViewportPointerEventArgs> ViewportClicked;
        public event EventHandler<ViewportPointerEventArgs> ViewportHoverChanged;
        public event EventHandler<double> ZoomChanged;
        public event EventHandler<(double Zoom, double NormPanX, double NormPanY)> ViewTransformChanged;

        static SkiaViewportControl()
        {
            AffectsRender<SkiaViewportControl>(ZoomLevelProperty);
            ClipToBoundsProperty.OverrideDefaultValue<SkiaViewportControl>(true);
        }

        public SkiaViewportControl()
        {
            try { Cursor = new Cursor(StandardCursorType.Cross); } catch { }
        }

        private static double CoerceZoom(AvaloniaObject sender, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return 1.0;

            var ctrl = (SkiaViewportControl)sender;
            double min = Math.Max(0.25, ctrl.MinZoom);
            double max = Math.Max(min, ctrl.MaxZoom);
            return Math.Clamp(value, min, max);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ZoomLevelProperty)
            {
                ClampPan();
                ZoomChanged?.Invoke(this, ZoomLevel);
                InvalidateVisual();
            }
        }

        /// <summary>
        /// Safely assigns an SKBitmap for rendering. If the previous bitmap was owned, it is disposed
        /// under the render lock so no in-flight draw operation can ever access a disposed bitmap.
        /// </summary>
        public void SetBitmap(SKBitmap bitmap, bool takeOwnership = false)
        {
            SKBitmap oldOwned = null;
            SKImage oldImage = null;
            SKImage newImage = null;
            bool valid = IsBitmapValid(bitmap);
            if (valid)
            {
                try { newImage = SKImage.FromBitmap(bitmap); }
                catch { newImage = null; }
            }

            lock (_renderLock)
            {
                if (_disposed)
                {
                    if (newImage != null)
                        try { newImage.Dispose(); } catch { }
                    if (takeOwnership && valid)
                        bitmap.Dispose();
                    return;
                }

                if (_ownsBitmap && _bitmap != null && !ReferenceEquals(_bitmap, bitmap))
                    oldOwned = _bitmap;
                oldImage = _cachedImage;

                _bitmap = valid ? bitmap : null;
                _cachedImage = newImage;
                _ownsBitmap = _bitmap != null && takeOwnership;
            }

            if (oldImage != null)
            {
                try { oldImage.Dispose(); } catch { }
            }
            if (oldOwned != null)
            {
                try { oldOwned.Dispose(); } catch { }
            }

            InvalidateVisual();
        }

        public void ClearBitmap()
        {
            SetBitmap(null, false);
        }

        public void ZoomIn(double factor = 1.25)
        {
            if (!IsZoomPanEnabled) return;
            var center = new Point(Bounds.Width * 0.5, Bounds.Height * 0.5);
            SetZoomAroundPoint(ZoomLevel * factor, center);
        }

        public void ZoomOut(double factor = 1.25)
        {
            if (!IsZoomPanEnabled) return;
            var center = new Point(Bounds.Width * 0.5, Bounds.Height * 0.5);
            SetZoomAroundPoint(ZoomLevel / factor, center);
        }

        public void ResetView()
        {
            _panX = 0;
            _panY = 0;
            ZoomLevel = Math.Max(1.0, MinZoom);
            InvalidateVisual();
            RaiseViewTransformChanged();
        }

        public void SetZoomAroundPoint(double targetZoom, Point anchorScreenPoint)
        {
            double oldZoom = ZoomLevel;
            double newZoom = CoerceZoom(this, targetZoom);
            if (Math.Abs(newZoom - oldZoom) < 1e-5)
                return;

            double scaleRatio = newZoom / oldZoom;
            _panX = anchorScreenPoint.X - (anchorScreenPoint.X - _panX) * scaleRatio;
            _panY = anchorScreenPoint.Y - (anchorScreenPoint.Y - _panY) * scaleRatio;
            ZoomLevel = newZoom;
            ClampPan();
            InvalidateVisual();
            RaiseViewTransformChanged();
        }

        public (double Zoom, double NormPanX, double NormPanY) GetNormalizedTransform()
        {
            double w = Bounds.Width > 1 ? Bounds.Width : 1.0;
            double h = Bounds.Height > 1 ? Bounds.Height : 1.0;
            return (ZoomLevel, _panX / w, _panY / h);
        }

        /// <summary>
        /// Applies a synchronized zoom/pan transform from a sibling viewport without firing
        /// ViewTransformChanged back (prevents feedback loops in Multi-view).
        /// </summary>
        public void ApplySyncedTransform(double targetZoom, double normPanX, double normPanY)
        {
            _suppressTransformEvents = true;
            try
            {
                double newZoom = CoerceZoom(this, targetZoom);
                double w = Bounds.Width > 1 ? Bounds.Width : 0.0;
                double h = Bounds.Height > 1 ? Bounds.Height : 0.0;
                if (w > 0 && h > 0)
                {
                    _panX = normPanX * w;
                    _panY = normPanY * h;
                }
                else
                {
                    _panX = 0;
                    _panY = 0;
                }
                ZoomLevel = newZoom;
                ClampPan();
                InvalidateVisual();
            }
            finally
            {
                _suppressTransformEvents = false;
            }
        }

        private void RaiseViewTransformChanged()
        {
            if (_suppressTransformEvents) return;
            var t = GetNormalizedTransform();
            ViewTransformChanged?.Invoke(this, t);
        }

        public Point ScreenToContentPoint(Point screenPoint)
        {
            double z = Math.Max(0.01, ZoomLevel);
            return new Point((screenPoint.X - _panX) / z, (screenPoint.Y - _panY) / z);
        }

        public GeoPoint? ResolveWorldCoordinate(Point screenPoint)
        {
            var size = Bounds.Size;
            if (size.Width <= 1 || size.Height <= 1)
                return null;

            var state = BuildState(screenPoint, null);
            if (_screenToWorldConverter != null)
                return _screenToWorldConverter(screenPoint, size, state);

            if (WorldBounds.HasValue && WorldBounds.Value.IsValid)
            {
                var wb = WorldBounds.Value;
                var contentPt = ScreenToContentPoint(screenPoint);
                double nx = contentPt.X / size.Width;
                double ny = contentPt.Y / size.Height;
                if (nx < 0 || nx > 1 || ny < 0 || ny > 1)
                    return null;

                double lon = wb.MinLon + nx * (wb.MaxLon - wb.MinLon);
                double lat = wb.MaxLat - ny * (wb.MaxLat - wb.MinLat);
                return new GeoPoint((float)lon, (float)lat);
            }

            return null;
        }

        public static string FormatCoordinateCzech(GeoPoint? coord)
        {
            if (!coord.HasValue)
                return "";

            double lat = coord.Value.Lat;
            double lon = coord.Value.Lon;
            string latHem = lat >= 0 ? "°N" : "°S";
            string lonHem = lon >= 0 ? "°E" : "°W";
            return string.Format(
                CzechCulture,
                "{0:0.00}{1}  {2:0.00}{3}",
                Math.Abs(lat), latHem, Math.Abs(lon), lonHem);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (!IsZoomPanEnabled)
                return;

            // Inside vertical ScrollViewers (e.g. Synoptic 6-chart grid), let plain wheel scroll the page
            // smoothly and reserve Ctrl+Wheel for zooming individual maps.
            if (RequireCtrlForWheelZoom && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
                return;

            double deltaY = e.Delta.Y;
            if (Math.Abs(deltaY) < 1e-6)
                return;

            double factor = Math.Pow(1.18, deltaY);
            Point pos = e.GetPosition(this);
            SetZoomAroundPoint(ZoomLevel * factor, pos);
            UpdateHover(pos);
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsLeftButtonPressed)
            {
                if (e.ClickCount >= 2 && IsZoomPanEnabled)
                {
                    ResetView();
                    e.Handled = true;
                    return;
                }

                _isPointerDown = true;
                _isDragging = false;
                _pointerDownPos = e.GetPosition(this);
                _dragStartPanX = _panX;
                _dragStartPanY = _panY;
                e.Pointer.Capture(this);
                e.Handled = true;
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            Point pos = e.GetPosition(this);

            if (_isPointerDown && IsZoomPanEnabled)
            {
                double dx = pos.X - _pointerDownPos.X;
                double dy = pos.Y - _pointerDownPos.Y;

                if (!_isDragging && (dx * dx + dy * dy) >= DragThresholdPx * DragThresholdPx)
                    _isDragging = true;

                if (_isDragging)
                {
                    _panX = _dragStartPanX + dx;
                    _panY = _dragStartPanY + dy;
                    ClampPan();
                    InvalidateVisual();
                    RaiseViewTransformChanged();
                }
            }

            UpdateHover(pos);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_isPointerDown)
                return;

            Point pos = e.GetPosition(this);
            bool wasDrag = _isDragging;
            _isPointerDown = false;
            _isDragging = false;

            if (Equals(e.Pointer.Captured, this))
                e.Pointer.Capture(null);

            if (!wasDrag)
            {
                GeoPoint? world = ResolveWorldCoordinate(pos);
                ViewportClicked?.Invoke(this, new ViewportPointerEventArgs(pos, ScreenToContentPoint(pos), world, ZoomLevel));
            }
            e.Handled = true;
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _lastHoverPoint = null;
            HoverWorldCoordinate = null;
            HoverReadoutText = "";
            ViewportHoverChanged?.Invoke(this, new ViewportPointerEventArgs(default, default, null, ZoomLevel));
            if (InvalidateOnHover)
                InvalidateVisual();
        }

        private void UpdateHover(Point pos)
        {
            _lastHoverPoint = pos;
            GeoPoint? world = ResolveWorldCoordinate(pos);
            HoverWorldCoordinate = world;
            HoverReadoutText = FormatCoordinateCzech(world);
            ViewportHoverChanged?.Invoke(this, new ViewportPointerEventArgs(pos, ScreenToContentPoint(pos), world, ZoomLevel));
            if (InvalidateOnHover)
                InvalidateVisual();
        }

        private void ClampPan()
        {
            double w = Bounds.Width;
            double h = Bounds.Height;
            if (w <= 0 || h <= 0)
                return;

            double z = ZoomLevel;
            if (z <= 1.0001)
            {
                _panX = 0;
                _panY = 0;
                return;
            }

            double minPanX = w - w * z;
            double minPanY = h - h * z;
            _panX = Math.Clamp(_panX, minPanX, 0);
            _panY = Math.Clamp(_panY, minPanY, 0);
        }

        private SkiaViewportState BuildState(Point? hoverPoint, GeoPoint? worldCoord)
        {
            return new SkiaViewportState(
                ZoomLevel,
                _panX,
                _panY,
                Bounds.Width,
                Bounds.Height,
                hoverPoint,
                worldCoord);
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return;

            var state = BuildState(_lastHoverPoint, HoverWorldCoordinate);
            context.Custom(new SkiaViewportDrawOperation(this, bounds, state));
        }

        private void RenderIntoSkia(SKCanvas canvas, SKRect rect, SkiaViewportState state)
        {
            lock (_renderLock)
            {
                if (_disposed)
                    return;

                canvas.Save();
                canvas.ClipRect(rect);

                if (_renderCallback != null)
                {
                    // Render callback receives full viewport state so vector renderers can
                    // progressively add district/ORP layers at higher zoom levels without pixelation.
                    _renderCallback(canvas, rect, state);
                }
                else if (_cachedImage != null)
                {
                    canvas.Translate((float)state.PanX, (float)state.PanY);
                    canvas.Scale((float)state.ZoomLevel, (float)state.ZoomLevel);

                    SKRect dest = ComputeAspectFitRect(_cachedImage.Width, _cachedImage.Height, rect);
                    var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                    canvas.DrawImage(_cachedImage, dest, sampling);
                }
                else if (IsBitmapValid(_bitmap))
                {
                    canvas.Translate((float)state.PanX, (float)state.PanY);
                    canvas.Scale((float)state.ZoomLevel, (float)state.ZoomLevel);

                    SKRect dest = ComputeAspectFitRect(_bitmap.Width, _bitmap.Height, rect);
                    var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                    using (var image = SKImage.FromBitmap(_bitmap))
                    {
                        if (image != null)
                            canvas.DrawImage(image, dest, sampling);
                    }
                }

                canvas.Restore();
            }
        }

        private static SKRect ComputeAspectFitRect(int bmpW, int bmpH, SKRect target)
        {
            if (bmpW <= 0 || bmpH <= 0 || target.Width <= 0 || target.Height <= 0)
                return target;

            float scale = Math.Min(target.Width / bmpW, target.Height / bmpH);
            float w = bmpW * scale;
            float h = bmpH * scale;
            float left = target.Left + (target.Width - w) * 0.5f;
            float top = target.Top + (target.Height - h) * 0.5f;
            return new SKRect(left, top, left + w, top + h);
        }

        public static bool IsBitmapValid(SKBitmap bitmap)
        {
            if (bitmap == null)
                return false;

            try
            {
                return bitmap.Handle != IntPtr.Zero && !bitmap.IsNull && bitmap.Width > 0 && bitmap.Height > 0;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _isPointerDown = false;
            _isDragging = false;
        }

        /// <summary>
        /// Renders the current viewport content directly into an external SKCanvas (used by benchmarks/tests).
        /// </summary>
        public void RenderFrameForTest(SKCanvas canvas, SKRect rect)
        {
            RenderIntoSkia(canvas, rect, BuildState(null, null));
        }

        public void Dispose()
        {
            SKBitmap toDispose = null;
            SKImage imageToDispose = null;
            lock (_renderLock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                _renderCallback = null;
                if (_ownsBitmap && _bitmap != null)
                    toDispose = _bitmap;
                imageToDispose = _cachedImage;
                _cachedImage = null;
                _bitmap = null;
                _ownsBitmap = false;
            }

            if (imageToDispose != null)
            {
                try { imageToDispose.Dispose(); } catch { }
            }
            if (toDispose != null)
            {
                try { toDispose.Dispose(); } catch { }
            }
        }

        private sealed class SkiaViewportDrawOperation : ICustomDrawOperation
        {
            private readonly SkiaViewportControl _owner;
            private readonly SkiaViewportState _state;

            public Rect Bounds { get; }

            public SkiaViewportDrawOperation(SkiaViewportControl owner, Rect bounds, SkiaViewportState state)
            {
                _owner = owner;
                Bounds = bounds;
                _state = state;
            }

            public void Dispose() { }

            public bool HitTest(Point p) => Bounds.Contains(p);

            public bool Equals(ICustomDrawOperation other) => false;

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature == null)
                    return;

                using (var lease = leaseFeature.Lease())
                {
                    SKCanvas canvas = lease.SkCanvas;
                    if (canvas == null)
                        return;

                    var skRect = new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height);
                    _owner.RenderIntoSkia(canvas, skRect, _state);
                }
            }
        }
    }
}
