using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class ZoomablePictureBox : Control
    {
        private Image _image;
        private float _zoom = 1.0f;
        private PointF _panNorm = PointF.Empty; // Normalized offset relative to drawn image size
        private bool _dragging;
        private Point _lastMouse;
        private Point _mouseDownPos;
        private string _hoverOverlayText;
        private Point _hoverMousePos;

        public event Action<PointF?> ImageMouseMoved;
        public event Action<PointF> ImageClicked;
        public event Action<float, PointF> ViewChanged;
        public event Action<int> WheelScrollRequested;

        public bool RequireCtrlForWheelZoom { get; set; }
        public bool ShowCzechDetailOverlay { get; set; }
        public float Zoom { get { return _zoom; } }
        public PointF PanNorm { get { return _panNorm; } }

        public Image Image
        {
            get { return _image; }
            set
            {
                _image = value;
                Invalidate();
            }
        }

        public ZoomablePictureBox()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            BackColor = Color.FromArgb(245, 248, 252);
            Cursor = Cursors.Hand;
        }

        public void ResetView(bool notify = true)
        {
            _zoom = 1.0f;
            _panNorm = PointF.Empty;
            Invalidate();
            if (notify && ViewChanged != null)
                ViewChanged(_zoom, _panNorm);
        }

        public void SetView(float zoom, PointF panNorm, bool notify = false)
        {
            _zoom = Math.Max(0.8f, Math.Min(8.0f, zoom));
            _panNorm = panNorm;
            Invalidate();
            if (notify && ViewChanged != null)
                ViewChanged(_zoom, _panNorm);
        }

        public void ZoomBy(float factor, bool notify = true)
        {
            float newZoom = Math.Max(0.8f, Math.Min(8.0f, _zoom * factor));
            if (Math.Abs(newZoom - _zoom) < 0.001f) return;
            _zoom = newZoom;
            Invalidate();
            if (notify && ViewChanged != null)
                ViewChanged(_zoom, _panNorm);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _lastMouse = e.Location;
                _mouseDownPos = e.Location;
                if (!RequireCtrlForWheelZoom)
                    Focus();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && _image != null)
            {
                float drawW, drawH;
                GetDrawnSize(out drawW, out drawH);
                if (drawW > 0 && drawH > 0)
                {
                    _panNorm.X += (e.X - _lastMouse.X) / drawW;
                    _panNorm.Y += (e.Y - _lastMouse.Y) / drawH;
                }
                _lastMouse = e.Location;
                Invalidate();
                if (ViewChanged != null)
                    ViewChanged(_zoom, _panNorm);
            }
            if (ImageMouseMoved != null)
                ImageMouseMoved(ScreenToImage(e.Location));
        }

        public void SetHoverOverlay(string text, Point mousePos)
        {
            if (_hoverOverlayText == text && _hoverMousePos == mousePos)
                return;
            _hoverOverlayText = text;
            _hoverMousePos = mousePos;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverOverlayText = null;
            Invalidate();
            if (ImageMouseMoved != null)
                ImageMouseMoved(null);
        }

        public PointF? ScreenToImage(Point mouse)
        {
            if (_image == null || Width <= 0 || Height <= 0)
                return null;

            float drawW, drawH;
            GetDrawnSize(out drawW, out drawH);

            float x = (Width - drawW) / 2f + _panNorm.X * drawW;
            float y = (Height - drawH) / 2f + _panNorm.Y * drawH;

            float scale = drawW / _image.Width;
            float imgX = (mouse.X - x) / scale;
            float imgY = (mouse.Y - y) / scale;

            if (imgX < 0 || imgY < 0 || imgX > _image.Width || imgY > _image.Height)
                return null;
            return new PointF(imgX, imgY);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = false;
                if (Math.Abs(e.X - _mouseDownPos.X) <= 4 && Math.Abs(e.Y - _mouseDownPos.Y) <= 4)
                {
                    PointF? pt = ScreenToImage(e.Location);
                    if (pt.HasValue && ImageClicked != null)
                        ImageClicked(pt.Value);
                }
            }
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            ResetView(true);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var hme = e as HandledMouseEventArgs;
            if (hme != null) hme.Handled = true;

            if (RequireCtrlForWheelZoom && (ModifierKeys & Keys.Control) == 0)
            {
                if (WheelScrollRequested != null)
                    WheelScrollRequested(e.Delta);
                return;
            }

            base.OnMouseWheel(e);
            if (_image == null) return;

            float factor = e.Delta > 0 ? 1.18f : (1.0f / 1.18f);
            float newZoom = Math.Max(0.8f, Math.Min(8.0f, _zoom * factor));
            if (Math.Abs(newZoom - _zoom) < 0.001f) return;

            float drawW, drawH;
            GetDrawnSize(out drawW, out drawH);
            if (drawW > 0 && drawH > 0)
            {
                float dx = (e.X - Width / 2f) / drawW;
                float dy = (e.Y - Height / 2f) / drawH;
                float invRatio = _zoom / newZoom;
                _panNorm.X = _panNorm.X + dx * (invRatio - 1f);
                _panNorm.Y = _panNorm.Y + dy * (invRatio - 1f);
            }

            _zoom = newZoom;
            Invalidate();
            if (ViewChanged != null)
                ViewChanged(_zoom, _panNorm);
        }

        private void GetDrawnSize(out float drawW, out float drawH)
        {
            if (_image == null || Width <= 0 || Height <= 0)
            {
                drawW = 0;
                drawH = 0;
                return;
            }
            float scaleX = (float)Width / _image.Width;
            float scaleY = (float)Height / _image.Height;
            float baseScale = Math.Min(scaleX, scaleY);
            drawW = _image.Width * baseScale * _zoom;
            drawH = _image.Height * baseScale * _zoom;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.Clear(BackColor);
            if (_image == null) return;

            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.SmoothingMode = SmoothingMode.HighQuality;

            float drawW, drawH;
            GetDrawnSize(out drawW, out drawH);

            float x = (Width - drawW) / 2f + _panNorm.X * drawW;
            float y = (Height - drawH) / 2f + _panNorm.Y * drawH;

            e.Graphics.DrawImage(_image, x, y, drawW, drawH);

            if (ShowCzechDetailOverlay && _zoom >= 1.35f && _image.Width == MapRenderer.MapWidth && _image.Height == MapRenderer.MapHeight)
            {
                DrawZoomDetailOverlay(e.Graphics, x, y, drawW / _image.Width);
            }

            if (!string.IsNullOrEmpty(_hoverOverlayText))
            {
                using (var font = new Font("Segoe UI", 9f, FontStyle.Bold))
                using (var bg = new SolidBrush(Color.FromArgb(225, 15, 23, 42)))
                using (var border = new Pen(Color.FromArgb(96, 165, 250), 1f))
                using (var fg = new SolidBrush(Color.White))
                {
                    SizeF sz = e.Graphics.MeasureString(_hoverOverlayText, font);
                    int bw = (int)Math.Ceiling(sz.Width) + 12;
                    int bh = (int)Math.Ceiling(sz.Height) + 6;
                    // Position away from cursor so pointer never obscures values (flip left/down near edges)
                    int bx = _hoverMousePos.X + 16;
                    if (bx + bw > Width - 4)
                        bx = _hoverMousePos.X - bw - 14;
                    bx = Math.Max(4, Math.Min(Width - bw - 4, bx));

                    int by = _hoverMousePos.Y - bh - 14;
                    if (by < 4)
                        by = _hoverMousePos.Y + 20;
                    by = Math.Max(4, Math.Min(Height - bh - 4, by));
                    e.Graphics.FillRectangle(bg, bx, by, bw, bh);
                    e.Graphics.DrawRectangle(border, bx, by, bw, bh);
                    e.Graphics.DrawString(_hoverOverlayText, font, fg, bx + 6, by + 3);
                }
            }
        }

        private void DrawZoomDetailOverlay(Graphics g, float imgOriginX, float imgOriginY, float scale)
        {
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle inner = MapRenderer.GetMapInnerRect();
            RectangleF clipRect = new RectangleF(
                imgOriginX + inner.Left * scale,
                imgOriginY + inner.Top * scale,
                inner.Width * scale,
                inner.Height * scale);
            clipRect.Intersect(new RectangleF(0, 0, Width, Height));
            if (clipRect.Width < 20 || clipRect.Height < 20)
                return;

            Region prevClip = g.Clip;
            g.SetClip(clipRect);

            // Reserve regional capital areas so district labels never collide with them
            var occupied = new List<RectangleF>();
            foreach (var r in CzechData.Regions)
            {
                if (string.IsNullOrEmpty(r.CapitalCity)) continue;
                PointF mp = MapRenderer.LatLonToMapPixel(r.Latitude, r.Longitude);
                float sx = imgOriginX + mp.X * scale;
                float sy = imgOriginY + mp.Y * scale;
                occupied.Add(new RectangleF(sx - 36f, sy - 26f, 72f, 44f));
            }

            // 1) Crisp vector ORP borders at higher zoom (>= 1.6x) for sharper detail
            if (_zoom >= 1.6f)
            {
                using (var orpBorderPen = new Pen(Color.FromArgb(95, 51, 65, 85), 0.75f))
                {
                    for (int r = 0; r < CzechGeoData.OrpPolygons.Length; r++)
                    {
                        float[] ring = CzechGeoData.OrpPolygons[r];
                        int n = ring.Length / 2;
                        if (n < 3) continue;
                        var pts = new PointF[n];
                        bool anyVisible = false;
                        for (int i = 0; i < n; i++)
                        {
                            PointF mp = MapRenderer.LatLonToMapPixel(ring[i * 2 + 1], ring[i * 2]);
                            float sx = imgOriginX + mp.X * scale;
                            float sy = imgOriginY + mp.Y * scale;
                            pts[i] = new PointF(sx, sy);
                            if (!anyVisible && clipRect.Contains(sx, sy))
                                anyVisible = true;
                        }
                        if (anyVisible)
                            g.DrawPolygon(orpBorderPen, pts);
                    }
                }
            }

            // 2) Okresní města (visible from Zoom >= 1.35x)
            var districts = OrpCatalog.GetDistrictTowns();
            using (var distFont = new Font("Segoe UI", _zoom >= 2.2f ? 8.3f : 7.8f, FontStyle.Bold))
            using (var distDot = new SolidBrush(Color.FromArgb(30, 58, 138)))
            using (var whiteRim = new Pen(Color.White, 1.4f))
            using (var pillBg = new SolidBrush(Color.FromArgb(205, 255, 255, 255)))
            using (var distText = new SolidBrush(Color.FromArgb(15, 23, 42)))
            {
                DrawTownLayer(g, districts, imgOriginX, imgOriginY, scale, clipRect, occupied, distFont, distDot, whiteRim, pillBg, distText, 3.0f);
            }

            // 3) Další ORP města (visible from Zoom >= 2.25x)
            bool showOrpTowns = (_zoom >= 2.25f);
            if (showOrpTowns)
            {
                var orps = OrpCatalog.GetSecondaryOrpTowns();
                using (var orpFont = new Font("Segoe UI", 7.5f, FontStyle.Regular))
                using (var orpDot = new SolidBrush(Color.FromArgb(71, 85, 105)))
                using (var whiteRim = new Pen(Color.White, 1.1f))
                using (var pillBg = new SolidBrush(Color.FromArgb(185, 255, 255, 255)))
                using (var orpText = new SolidBrush(Color.FromArgb(51, 65, 85)))
                {
                    DrawTownLayer(g, orps, imgOriginX, imgOriginY, scale, clipRect, occupied, orpFont, orpDot, whiteRim, pillBg, orpText, 2.3f);
                }
            }

            g.Clip = prevClip;

            // Subtle top-right zoom LOD indicator pill
            string lodBadge = string.Format(
                CultureInfo.GetCultureInfo("cs-CZ"),
                "{0:0.0}× • {1}",
                _zoom,
                showOrpTowns ? "okresní města + ORP" : "okresní města");
            using (var bFont = new Font("Segoe UI", 7.6f, FontStyle.Bold))
            using (var bBg = new SolidBrush(Color.FromArgb(205, 15, 23, 42)))
            using (var bFg = new SolidBrush(Color.White))
            {
                SizeF bsz = g.MeasureString(lodBadge, bFont);
                float bx = Math.Max(6f, Width - bsz.Width - 16f);
                float by = 6f;
                g.FillRectangle(bBg, bx, by, bsz.Width + 10f, bsz.Height + 4f);
                g.DrawString(lodBadge, bFont, bFg, bx + 5f, by + 2f);
            }
        }

        private static void DrawTownLayer(
            Graphics g,
            List<OrpAreaInfo> towns,
            float imgOriginX,
            float imgOriginY,
            float scale,
            RectangleF clipRect,
            List<RectangleF> occupied,
            Font font,
            Brush dotBrush,
            Pen rimPen,
            Brush pillBg,
            Brush textBrush,
            float dotRadius)
        {
            for (int i = 0; i < towns.Count; i++)
            {
                var town = towns[i];
                PointF mp = MapRenderer.LatLonToMapPixel(town.CenterLat, town.CenterLon);
                float sx = imgOriginX + mp.X * scale;
                float sy = imgOriginY + mp.Y * scale;
                if (sx < clipRect.Left + 4 || sx > clipRect.Right - 4 || sy < clipRect.Top + 4 || sy > clipRect.Bottom - 4)
                    continue;

                SizeF sz = g.MeasureString(town.Name, font);
                RectangleF lblBox = new RectangleF(sx + dotRadius + 2f, sy - sz.Height / 2f, sz.Width + 4f, sz.Height);
                if (lblBox.Right > clipRect.Right - 2f)
                    lblBox.X = sx - dotRadius - 2f - lblBox.Width;

                bool collides = false;
                for (int j = 0; j < occupied.Count; j++)
                {
                    if (occupied[j].IntersectsWith(lblBox))
                    {
                        collides = true;
                        break;
                    }
                }

                g.FillEllipse(dotBrush, sx - dotRadius, sy - dotRadius, dotRadius * 2f, dotRadius * 2f);
                g.DrawEllipse(rimPen, sx - dotRadius, sy - dotRadius, dotRadius * 2f, dotRadius * 2f);

                if (!collides)
                {
                    occupied.Add(lblBox);
                    g.FillRectangle(pillBg, lblBox);
                    g.DrawString(town.Name, font, textBrush, lblBox.X + 2f, lblBox.Y);
                }
            }
        }
    }
}
