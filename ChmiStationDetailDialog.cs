using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class ChmiStationDetailDialog : Form
    {
        private readonly ForecastResult _result;
        private readonly ChmiStationObservation _station;
        private readonly Action _openMeteogramCallback;
        private readonly Panel _canvas;
        private readonly List<KeyValuePair<DateTime, double>> _series = new List<KeyValuePair<DateTime, double>>();
        private int _hoverIdx = -1;
        private Point _hoverMousePt;

        public ChmiStationDetailDialog(
            ForecastResult result,
            ChmiStationObservation station,
            Action openMeteogramCallback)
        {
            _result = result;
            _station = station;
            _openMeteogramCallback = openMeteogramCallback;

            var cz = CultureInfo.GetCultureInfo("cs-CZ");
            var paramInfo = CzechData.GetParameterInfo(result.Parameter);
            string unit = string.IsNullOrEmpty(result.Unit) ? paramInfo.Unit : result.Unit;
            bool isWind = (result.Parameter == WeatherParameter.WindSpeed10m || result.Parameter == WeatherParameter.WindGusts10m);
            double scale = (isWind && !result.WindInMs) ? 3.6 : 1.0;

            if (station.RecentSeries != null)
            {
                foreach (var kv in station.RecentSeries)
                    _series.Add(new KeyValuePair<DateTime, double>(kv.Key, Math.Round(kv.Value * scale, 1)));
            }

            string sourceLabel = station.IsNetatmo ? "Stanice Netatmo" : "Stanice ČHMÚ";
            Text = string.Format(
                cz,
                "{0}: {1} ({2}) — {3}",
                sourceLabel, station.Name, station.RegionCode, paramInfo.DisplayName);
            Size = new Size(940, 620);
            MinimumSize = new Size(740, 490);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // Top summary header & KPI cards
            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 126,
                BackColor = Color.FromArgb(248, 250, 252),
                Padding = new Padding(16, 10, 16, 10)
            };

            string airTempNote = (station.CurrentTempC.HasValue && result.Parameter != WeatherParameter.Temperature2mMax && result.Parameter != WeatherParameter.Temperature2mMin)
                ? string.Format(cz, "   |   Teplota T2m: {0:0.0} °C", station.CurrentTempC.Value)
                : "";

            var lblStation = new Label
            {
                Text = string.Format(
                    cz,
                    "{0}: {1}  ({2})   |   ID: {3}   |   Výška: {4:0} m n. m.   |   {5:0.00}° N, {6:0.00}° E{7}",
                    sourceLabel, station.Name, station.RegionCode, station.Wsi, station.Elevation, station.Latitude, station.Longitude, airTempNote),
                Font = new Font("Segoe UI", 9.3f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(16, 10),
                AutoSize = true
            };

            string curValStr = station.CurrentValue.HasValue
                ? FormatStationVal(station.CurrentValue.Value * scale, result.Parameter, unit, cz)
                : "N/A";
            string curSubStr = "Měření k " + station.ObservedAtLocal.ToString("dd.MM.yyyy HH:mm", cz);

            string minValStr = station.ObservedMin.HasValue
                ? FormatStationVal(station.ObservedMin.Value * scale, result.Parameter, unit, cz)
                : "—";
            string minSubStr = station.ObservedMinAtLocal.HasValue && station.ObservedMinAtLocal.Value != DateTime.MinValue
                ? "Dosaženo v " + station.ObservedMinAtLocal.Value.ToString("HH:mm", cz)
                : "Minimum v řadě";

            string maxValStr = station.ObservedMax.HasValue
                ? FormatStationVal(station.ObservedMax.Value * scale, result.Parameter, unit, cz)
                : "—";
            string maxSubStr = station.ObservedMaxAtLocal.HasValue && station.ObservedMaxAtLocal.Value != DateTime.MinValue
                ? "Dosaženo v " + station.ObservedMaxAtLocal.Value.ToString("HH:mm", cz)
                : "Maximum v řadě";

            var cardCur = CreateKpiCard("AKTUÁLNÍ HODNOTA", curValStr, curSubStr, Color.FromArgb(6, 95, 70), Color.FromArgb(236, 253, 245), new Point(16, 40));
            var cardMin = CreateKpiCard("MINIMUM (MĚŘENO)", minValStr, minSubStr, Color.FromArgb(29, 78, 216), Color.FromArgb(239, 246, 255), new Point(242, 40));
            var cardMax = CreateKpiCard("MAXIMUM (MĚŘENO)", maxValStr, maxSubStr, Color.FromArgb(185, 28, 28), Color.FromArgb(254, 242, 242), new Point(468, 40));

            var btnModelCompare = new Button
            {
                Text = "Porovnat s modely (Meteogram)",
                Location = new Point(696, 46),
                Size = new Size(196, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Enabled = _openMeteogramCallback != null,
                Cursor = Cursors.Hand
            };
            btnModelCompare.FlatAppearance.BorderSize = 0;
            btnModelCompare.Click += (s, e) =>
            {
                Close();
                if (_openMeteogramCallback != null)
                    _openMeteogramCallback();
            };

            var btnClose = new Button
            {
                Text = "Zavřít",
                Location = new Point(696, 86),
                Size = new Size(196, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat
            };
            btnClose.Click += (s, e) => Close();

            topPanel.Controls.AddRange(new Control[] { lblStation, cardCur, cardMin, cardMax, btnModelCompare, btnClose });

            _canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            typeof(Panel).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, _canvas, new object[] { true });
            _canvas.Paint += OnCanvasPaint;
            _canvas.Resize += (s, e) => _canvas.Invalidate();
            _canvas.MouseMove += OnCanvasMouseMove;
            _canvas.MouseLeave += (s, e) => { _hoverIdx = -1; _canvas.Invalidate(); };

            Controls.Add(_canvas);
            Controls.Add(topPanel);
        }

        private static string FormatStationVal(double val, WeatherParameter param, string unit, CultureInfo cz)
        {
            if (param == WeatherParameter.WinterRoadIndex)
                return WinterRoadCalculator.GetShortLabel(val);
            return val.ToString("0.0", cz) + " " + unit;
        }

        private static Panel CreateKpiCard(string title, string bigVal, string subText, Color accent, Color bg, Point loc)
        {
            var p = new Panel
            {
                Location = loc,
                Size = new Size(216, 74),
                BackColor = bg,
                BorderStyle = BorderStyle.FixedSingle
            };
            p.Controls.Add(new Label
            {
                Text = title,
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                ForeColor = accent,
                Location = new Point(10, 6),
                AutoSize = true
            });
            p.Controls.Add(new Label
            {
                Text = bigVal,
                Font = new Font("Segoe UI", 14.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(9, 23),
                AutoSize = true
            });
            p.Controls.Add(new Label
            {
                Text = subText,
                Font = new Font("Segoe UI", 8.0f),
                ForeColor = Color.FromArgb(71, 85, 105),
                Location = new Point(10, 52),
                AutoSize = true
            });
            return p;
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            int left = 64, right = _canvas.Width - 28, top = 42, bottom = _canvas.Height - 54;
            if (_series.Count < 2 || e.X < left || e.X > right || e.Y < top || e.Y > bottom)
            {
                if (_hoverIdx != -1) { _hoverIdx = -1; _canvas.Invalidate(); }
                return;
            }
            double frac = (double)(e.X - left) / Math.Max(1, right - left);
            DateTime tStart = _series[0].Key;
            DateTime tEnd = _series[_series.Count - 1].Key;
            double totalMin = Math.Max(1.0, (tEnd - tStart).TotalMinutes);
            DateTime targetDt = tStart.AddMinutes(frac * totalMin);
            int bestIdx = 0;
            double bestDiff = double.MaxValue;
            for (int i = 0; i < _series.Count; i++)
            {
                double diff = Math.Abs((_series[i].Key - targetDt).TotalMinutes);
                if (diff < bestDiff) { bestDiff = diff; bestIdx = i; }
            }
            _hoverIdx = bestIdx;
            _hoverMousePt = e.Location;
            _canvas.Invalidate();
        }

        private void OnCanvasPaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var cz = CultureInfo.GetCultureInfo("cs-CZ");

            int w = _canvas.Width;
            int h = _canvas.Height;
            var paramInfo = CzechData.GetParameterInfo(_result.Parameter);
            string unit = string.IsNullOrEmpty(_result.Unit) ? paramInfo.Unit : _result.Unit;

            string chartSubtitle = _station.IsNetatmo
                ? "Průběh měření Netatmo (průběžně sbíráno při automatické aktualizaci) — " + paramInfo.DisplayName
                : "Průběh naměřených hodnot ze stanice (10minutové kroky OpenData ČHMÚ) — " + paramInfo.DisplayName;

            using (var titleFont = new Font("Segoe UI", 10.5f, FontStyle.Bold))
            using (var axisFont = new Font("Segoe UI", 8.2f))
            using (var boldFont = new Font("Segoe UI", 8.4f, FontStyle.Bold))
            using (var darkBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
            using (var mutedBrush = new SolidBrush(Color.FromArgb(100, 116, 139)))
            using (var gridPen = new Pen(Color.FromArgb(226, 232, 240), 1f))
            {
                g.DrawString(chartSubtitle, titleFont, darkBrush, 24, 12);

                int left = 64, top = 42, right = w - 28, bottom = h - 54;
                if (right <= left + 60 || bottom <= top + 60) return;

                if (_series.Count < 2)
                {
                    string singleMsg = _station.IsNetatmo
                        ? "Stanice Netatmo má zatím 1 aktuální snímek (" + _station.ObservedAtLocal.ToString("dd.MM. HH:mm", cz) + "). Při zapnuté volbě „Auto 10 min“ se křivka bude automaticky doplňovat."
                        : "Podrobná 10minutová časová řada není pro tuto stanici k dispozici.";
                    g.DrawString(singleMsg, titleFont, mutedBrush, left, top + 24);
                    return;
                }

                double minVal = double.MaxValue, maxVal = double.MinValue;
                int minPtIdx = 0, maxPtIdx = 0;
                for (int i = 0; i < _series.Count; i++)
                {
                    double v = _series[i].Value;
                    if (v < minVal) { minVal = v; minPtIdx = i; }
                    if (v > maxVal) { maxVal = v; maxPtIdx = i; }
                }

                if (Math.Abs(maxVal - minVal) < 0.6)
                {
                    minVal = Math.Floor(minVal - 1.0);
                    maxVal = Math.Ceiling(maxVal + 1.0);
                }
                else
                {
                    double pad = (maxVal - minVal) * 0.14;
                    maxVal += pad;
                    if (minVal >= 0 && minVal - pad < 0) minVal = 0;
                    else minVal -= pad;
                }

                Rectangle plot = new Rectangle(left, top, right - left, bottom - top);
                g.DrawRectangle(gridPen, plot);

                int yTicks = 5;
                for (int i = 0; i <= yTicks; i++)
                {
                    double frac = (double)i / yTicks;
                    float py = plot.Bottom - (float)(frac * plot.Height);
                    double val = minVal + frac * (maxVal - minVal);
                    g.DrawLine(gridPen, plot.Left, py, plot.Right, py);
                    string lbl = val.ToString("0.0", cz);
                    SizeF sz = g.MeasureString(lbl, axisFont);
                    g.DrawString(lbl, axisFont, mutedBrush, plot.Left - sz.Width - 6, py - sz.Height / 2f);
                }

                if (minVal < 0 && maxVal > 0)
                {
                    float yZero = plot.Bottom - (float)((0.0 - minVal) / (maxVal - minVal) * plot.Height);
                    using (var zPen = new Pen(Color.FromArgb(59, 130, 246), 1.3f) { DashStyle = DashStyle.Dash })
                        g.DrawLine(zPen, plot.Left, yZero, plot.Right, yZero);
                }

                DateTime tStart = _series[0].Key;
                DateTime tEnd = _series[_series.Count - 1].Key;
                double totalSpanMin = Math.Max(1.0, (tEnd - tStart).TotalMinutes);

                var pts = new PointF[_series.Count];
                for (int i = 0; i < _series.Count; i++)
                {
                    double fracX = (_series[i].Key - tStart).TotalMinutes / totalSpanMin;
                    float px = plot.Left + (float)(fracX * plot.Width);
                    float py = plot.Bottom - (float)((_series[i].Value - minVal) / (maxVal - minVal) * plot.Height);
                    pts[i] = new PointF(px, py);
                }

                // Draw clean proportional X-axis labels including exact start & end timestamps
                int xLabels = 8;
                for (int k = 0; k <= xLabels; k++)
                {
                    double frac = (double)k / xLabels;
                    float gx = plot.Left + (float)(frac * plot.Width);
                    DateTime tickDt = tStart.AddMinutes(frac * totalSpanMin);
                    g.DrawLine(gridPen, gx, plot.Top, gx, plot.Bottom);
                    string tStr = tickDt.ToString("HH:mm", cz);
                    g.DrawString(tStr, axisFont, k == xLabels ? darkBrush : mutedBrush, gx - 16, plot.Bottom + 6);
                }

                Color curveColor = _station.IsNetatmo ? Color.FromArgb(109, 40, 217) : Color.FromArgb(6, 95, 70);
                Color areaColor = _station.IsNetatmo ? Color.FromArgb(36, 139, 92, 246) : Color.FromArgb(36, 16, 185, 129);

                // Soft fill under curve
                var fillPts = new PointF[pts.Length + 2];
                for (int i = 0; i < pts.Length; i++) fillPts[i] = pts[i];
                fillPts[pts.Length] = new PointF(pts[pts.Length - 1].X, plot.Bottom);
                fillPts[pts.Length + 1] = new PointF(pts[0].X, plot.Bottom);
                using (var areaBrush = new SolidBrush(areaColor))
                    g.FillPolygon(areaBrush, fillPts);

                using (var linePen = new Pen(curveColor, 2.4f))
                    g.DrawLines(linePen, pts);

                // Highlight Min, Max, Current markers (anchor Teď to exact ObservedAtLocal / current value)
                DrawExtremumMarker(g, pts[minPtIdx], "Min " + _series[minPtIdx].Value.ToString("0.0", cz), Color.FromArgb(29, 78, 216), boldFont, true);
                DrawExtremumMarker(g, pts[maxPtIdx], "Max " + _series[maxPtIdx].Value.ToString("0.0", cz), Color.FromArgb(185, 28, 28), boldFont, false);
                int lastIdx = pts.Length - 1;
                DrawExtremumMarker(g, pts[lastIdx], "Aktuální " + _series[lastIdx].Value.ToString("0.0", cz), curveColor, boldFont, false);

                if (_hoverIdx >= 0 && _hoverIdx < pts.Length)
                {
                    float hx = pts[_hoverIdx].X;
                    using (var hPen = new Pen(Color.FromArgb(100, 116, 139), 1.2f) { DashStyle = DashStyle.Dot })
                        g.DrawLine(hPen, hx, plot.Top, hx, plot.Bottom);
                    using (var hBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
                        g.FillEllipse(hBrush, pts[_hoverIdx].X - 4.5f, pts[_hoverIdx].Y - 4.5f, 9f, 9f);

                    string tip = string.Format(
                        cz,
                        "{0:dd.MM. HH:mm}  |  {1:0.0} {2}",
                        _series[_hoverIdx].Key, _series[_hoverIdx].Value, unit);
                    SizeF tsz = g.MeasureString(tip, boldFont);
                    float bx = _hoverMousePt.X + 14f;
                    if (bx + tsz.Width + 16f > plot.Right) bx = _hoverMousePt.X - tsz.Width - 26f;
                    float by = Math.Max(plot.Top + 6f, Math.Min(plot.Bottom - 28f, _hoverMousePt.Y - 12f));
                    using (var bg = new SolidBrush(Color.FromArgb(240, 15, 23, 42)))
                    using (var wb = new SolidBrush(Color.White))
                    {
                        g.FillRectangle(bg, bx, by, tsz.Width + 14f, tsz.Height + 6f);
                        g.DrawString(tip, boldFont, wb, bx + 7f, by + 3f);
                    }
                }
            }
        }

        private static void DrawExtremumMarker(Graphics g, PointF pt, string text, Color col, Font font, bool below)
        {
            using (var br = new SolidBrush(col))
            using (var whitePen = new Pen(Color.White, 1.5f))
            {
                g.FillEllipse(br, pt.X - 4.5f, pt.Y - 4.5f, 9f, 9f);
                g.DrawEllipse(whitePen, pt.X - 4.5f, pt.Y - 4.5f, 9f, 9f);
                SizeF sz = g.MeasureString(text, font);
                float tx = Math.Max(68f, Math.Min(920f - sz.Width - 36f, pt.X - sz.Width / 2f));
                float ty = below ? (pt.Y + 6f) : (pt.Y - sz.Height - 5f);
                using (var bg = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
                    g.FillRectangle(bg, tx - 2f, ty, sz.Width + 4f, sz.Height);
                g.DrawString(text, font, br, tx, ty);
            }
        }
    }
}
