using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class MeteogramDialog : Form
    {
        private static readonly CultureInfo CsCz = CultureInfo.GetCultureInfo("cs-CZ");

        private readonly ForecastResult _result;
        private readonly GeoGridPoint _point;
        private readonly string _regionCode;

        private readonly TabControl _tabs;
        private readonly TabPage _tabZeroIso;
        private readonly ZeroIsothermView _zeroIsoView;
        private readonly Panel _canvas;
        private readonly CheckBox _chkBand;
        private readonly CheckBox _chkSpaghetti;
        private readonly CheckBox _chkChmiObs;
        private readonly ComboBox _cmbSoundingModel;
        private readonly Button _btnOpenSounding;

        private ChmiStationObservation _nearestStation;
        private double _nearestStationDistKm;
        private int _hoverStepIdx = -1;
        private Point _hoverMousePt;

        private static readonly Color[] Palette = new Color[]
        {
            Color.FromArgb(37, 99, 235),
            Color.FromArgb(220, 38, 38),
            Color.FromArgb(16, 185, 129),
            Color.FromArgb(245, 158, 11),
            Color.FromArgb(139, 92, 246),
            Color.FromArgb(236, 72, 153),
            Color.FromArgb(20, 184, 166),
            Color.FromArgb(249, 115, 22),
            Color.FromArgb(71, 85, 105),
            Color.FromArgb(132, 204, 22),
            Color.FromArgb(14, 116, 144),
            Color.FromArgb(190, 24, 93)
        };

        public MeteogramDialog(ForecastResult result, GeoGridPoint point, string regionCode, string initialModelId = null)
        {
            _result = result;
            _point = point;
            _regionCode = regionCode;

            var paramInfo = CzechData.GetParameterInfo(result.Parameter);
            Text = string.Format(
                CsCz,
                "Bodový graf: Meteogram / Nulová izoterma — {0} ({1:0.00}° N, {2:0.00}° E, {3})",
                paramInfo.DisplayName, point.Latitude, point.Longitude, regionCode);
            Size = new Size(1080, 680);
            MinimumSize = new Size(860, 500);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 42,
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(12, 6, 12, 6)
            };

            _chkBand = new CheckBox
            {
                Text = "Pásmo P10–P90 + medián",
                Checked = true,
                Location = new Point(12, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _chkBand.CheckedChanged += (s, e) => _canvas.Invalidate();

            _chkSpaghetti = new CheckBox
            {
                Text = "Jednotlivé modely (spaghetti)",
                Checked = true,
                Location = new Point(200, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _chkSpaghetti.CheckedChanged += (s, e) => _canvas.Invalidate();

            _chkChmiObs = new CheckBox
            {
                Text = "Měření stanice ČHMÚ",
                Checked = ChmiOpenDataService.IsParameterSupported(result.Parameter),
                Enabled = ChmiOpenDataService.IsParameterSupported(result.Parameter),
                Location = new Point(410, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(6, 95, 70),
                Cursor = Cursors.Hand
            };
            _chkChmiObs.CheckedChanged += async (s, e) =>
            {
                if (_chkChmiObs.Checked && _nearestStation == null)
                    await EnsureNearestStationLoadedAsync();
                _canvas.Invalidate();
            };

            var lblSnd = new Label
            {
                Text = "Sondáž:",
                Location = new Point(595, 12),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold)
            };

            _cmbSoundingModel = new ComboBox
            {
                Location = new Point(652, 8),
                Width = 195,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            foreach (var m in result.Models)
                _cmbSoundingModel.Items.Add(m);
            if (_cmbSoundingModel.Items.Count > 0)
            {
                _cmbSoundingModel.SelectedIndex = 0;
                if (!string.IsNullOrEmpty(initialModelId))
                {
                    for (int i = 0; i < _cmbSoundingModel.Items.Count; i++)
                    {
                        var mi = _cmbSoundingModel.Items[i] as WeatherModelInfo;
                        if (mi != null && mi.Id == initialModelId) { _cmbSoundingModel.SelectedIndex = i; break; }
                    }
                }
            }

            _btnOpenSounding = new Button
            {
                Text = "🌡 Termodiagram",
                Location = new Point(854, 7),
                Size = new Size(140, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Enabled = _cmbSoundingModel.Items.Count > 0,
                Cursor = Cursors.Hand
            };
            _btnOpenSounding.FlatAppearance.BorderSize = 0;
            _btnOpenSounding.Click += (s, e) =>
            {
                var selModel = _cmbSoundingModel.SelectedItem as WeatherModelInfo;
                if (selModel == null) return;
                using (var dlg = new ThermodiagramDialog(_result, _point, _regionCode, selModel.DisplayName, selModel.Id))
                    dlg.ShowDialog(this);
            };

            topBar.Controls.AddRange(new Control[] { _chkBand, _chkSpaghetti, _chkChmiObs, lblSnd, _cmbSoundingModel, _btnOpenSounding });

            _canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            typeof(Panel).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, _canvas, new object[] { true });
            _canvas.Paint += OnCanvasPaint;
            _canvas.Resize += (s, e) => _canvas.Invalidate();
            _canvas.MouseMove += OnCanvasMouseMove;
            _canvas.MouseLeave += (s, e) => { _hoverStepIdx = -1; _canvas.Invalidate(); };

            _tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9.0f, FontStyle.Bold)
            };

            var tabMeteo = new TabPage("📈 Meteogram (ansámbl + ČHMÚ)") { BackColor = Color.White };
            tabMeteo.Controls.Add(_canvas);
            tabMeteo.Controls.Add(topBar);

            _tabZeroIso = new TabPage("❄ Nulová izoterma (1000–500 hPa | Tw 0 °C | CCL)") { BackColor = Color.White };
            _zeroIsoView = new ZeroIsothermView(_result, _point, _regionCode);
            if (!string.IsNullOrEmpty(initialModelId))
                _zeroIsoView.SelectModelById(initialModelId);
            _tabZeroIso.Controls.Add(_zeroIsoView);

            _tabs.TabPages.Add(tabMeteo);
            _tabs.TabPages.Add(_tabZeroIso);
            _tabs.SelectedIndexChanged += async (s, e) =>
            {
                try
                {
                    if (_tabs.SelectedTab == _tabZeroIso && !IsDisposed && !Disposing)
                        await _zeroIsoView.EnsureLoadedAsync();
                }
                catch
                {
                }
            };

            Controls.Add(_tabs);

            Shown += async (s, e) =>
            {
                try
                {
                    if (_chkChmiObs.Checked)
                        await EnsureNearestStationLoadedAsync();
                }
                catch
                {
                }
            };
        }

        private async Task EnsureNearestStationLoadedAsync()
        {
            try
            {
                List<ChmiStationObservation> pool = _result.ChmiStations;
                if (pool == null || pool.Count == 0)
                {
                    pool = await ChmiOpenDataService.FetchObservationsAsync(_result.Parameter, null);
                    if (pool != null && pool.Count > 0)
                        _result.ChmiStations = pool;
                }
                double dist;
                _nearestStation = ChmiOpenDataService.FindNearestStation(pool, _point.Latitude, _point.Longitude, 55.0, out dist);
                _nearestStationDistKm = dist;
                _canvas.Invalidate();
            }
            catch
            {
            }
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            int left = 72, right = _canvas.Width - 24, top = 50, bottom = _canvas.Height - 126;
            int maxLen = _result.TimeSteps != null ? _result.TimeSteps.Count : 0;
            if (maxLen < 2 || e.X < left || e.X > right || e.Y < top || e.Y > bottom)
            {
                if (_hoverStepIdx != -1) { _hoverStepIdx = -1; _canvas.Invalidate(); }
                return;
            }

            double frac = (double)(e.X - left) / Math.Max(1, right - left);
            int idx = (int)Math.Round(frac * (maxLen - 1));
            idx = Math.Max(0, Math.Min(maxLen - 1, idx));
            _hoverMousePt = e.Location;
            _hoverStepIdx = idx;
            _canvas.Invalidate();
        }

        private double? GetStationStepValue(int stepIdx)
        {
            if (!_chkChmiObs.Checked || _nearestStation == null || _result.TimeSteps == null || stepIdx < 0 || stepIdx >= _result.TimeSteps.Count)
                return null;

            double? v;
            if (!_nearestStation.HourlyValues.TryGetValue(_result.TimeSteps[stepIdx], out v) || !v.HasValue)
                return null;

            bool isWind = (_result.Parameter == WeatherParameter.WindSpeed10m || _result.Parameter == WeatherParameter.WindGusts10m);
            return (isWind && !_result.WindInMs) ? Math.Round(v.Value * 3.6, 2) : v.Value;
        }

        private void OnCanvasPaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            int w = _canvas.Width;
            int h = _canvas.Height;

            var paramInfo = CzechData.GetParameterInfo(_result.Parameter);
            string unit = string.IsNullOrEmpty(_result.Unit) ? paramInfo.Unit : _result.Unit;
            string stInfo = (_chkChmiObs.Checked && _nearestStation != null)
                ? string.Format(CsCz, "  |  Stanice ČHMÚ: {0} ({1:0.0} km)", _nearestStation.Name, _nearestStationDistKm)
                : "";
            string title = string.Format(
                CsCz,
                "{0} ({1})  |  Bod: {2:0.00}° N, {3:0.00}° E ({4}){5}",
                paramInfo.DisplayName, unit, _point.Latitude, _point.Longitude, _regionCode, stInfo);

            using (var titleFont = new Font("Segoe UI", 10.8f, FontStyle.Bold))
            using (var axisFont = new Font("Segoe UI", 8.2f))
            using (var legFont = new Font("Segoe UI", 8.3f, FontStyle.Bold))
            using (var darkBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
            using (var mutedBrush = new SolidBrush(Color.FromArgb(100, 116, 139)))
            using (var gridPen = new Pen(Color.FromArgb(226, 232, 240), 1f))
            {
                g.DrawString(title, titleFont, darkBrush, 24, 12);

                int left = 72, top = 50, right = w - 24, bottom = h - 126;
                if (right <= left + 40 || bottom <= top + 40) return;

                double minVal = double.MaxValue;
                double maxVal = double.MinValue;
                int maxLen = 0;

                foreach (var m in _result.Models)
                {
                    double?[] series;
                    if (_point.ModelSeries.TryGetValue(m.Id, out series) && series != null)
                    {
                        if (series.Length > maxLen) maxLen = series.Length;
                        for (int i = 0; i < series.Length; i++)
                        {
                            double? ev = WeatherService.GetEffectiveGridPointValue(_result, _point, m.Id, i);
                            if (ev.HasValue)
                            {
                                if (ev.Value < minVal) minVal = ev.Value;
                                if (ev.Value > maxVal) maxVal = ev.Value;
                            }
                        }
                    }
                }

                for (int i = 0; i < maxLen; i++)
                {
                    double? sv = GetStationStepValue(i);
                    if (sv.HasValue && _result.ActiveComparisonMode == ComparisonMode.StandardValues)
                    {
                        if (sv.Value < minVal) minVal = sv.Value;
                        if (sv.Value > maxVal) maxVal = sv.Value;
                    }
                }

                if (maxLen < 2 || minVal == double.MaxValue)
                {
                    g.DrawString("Časová řada není pro tento bod k dispozici.", titleFont, mutedBrush, left, top + 20);
                    return;
                }

                if (Math.Abs(maxVal - minVal) < 0.5)
                {
                    minVal = Math.Floor(minVal - 1);
                    maxVal = Math.Ceiling(maxVal + 1);
                }
                else
                {
                    double pad = (maxVal - minVal) * 0.1;
                    maxVal += pad;
                    if (_result.ActiveComparisonMode == ComparisonMode.StandardValues && minVal >= 0 && minVal - pad < 0)
                        minVal = 0;
                    else
                        minVal -= pad;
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
                    string lbl = val.ToString("0.0", CsCz);
                    SizeF sz = g.MeasureString(lbl, axisFont);
                    g.DrawString(lbl, axisFont, mutedBrush, plot.Left - sz.Width - 6, py - sz.Height / 2f);
                }

                // Zero reference line in delta mode
                if (_result.ActiveComparisonMode != ComparisonMode.StandardValues && minVal < 0 && maxVal > 0)
                {
                    float yZero = plot.Bottom - (float)((0.0 - minVal) / (maxVal - minVal) * plot.Height);
                    using (var zPen = new Pen(Color.FromArgb(148, 163, 184), 1.3f) { DashStyle = DashStyle.Dash })
                        g.DrawLine(zPen, plot.Left, yZero, plot.Right, yZero);
                }

                int xStep = Math.Max(1, maxLen / 8);
                for (int i = 0; i < maxLen; i += xStep)
                {
                    float px = plot.Left + (float)i / (maxLen - 1) * plot.Width;
                    g.DrawLine(gridPen, px, plot.Top, px, plot.Bottom);
                    if (i < _result.TimeSteps.Count)
                    {
                        string tLbl = _result.TimeSteps[i].Replace("T", " ");
                        if (tLbl.Length > 10 && tLbl.Contains(" ")) tLbl = tLbl.Substring(5);
                        g.DrawString(tLbl, axisFont, mutedBrush, px - 24, plot.Bottom + 4);
                    }
                }

                // Compute P10–P90 band + Median
                var p10Pts = new List<PointF>();
                var p90Pts = new List<PointF>();
                var medPts = new List<PointF>();
                var stepVals = new List<double>(_result.Models.Count);

                for (int i = 0; i < maxLen; i++)
                {
                    stepVals.Clear();
                    foreach (var m in _result.Models)
                    {
                        double? ev = WeatherService.GetEffectiveGridPointValue(_result, _point, m.Id, i);
                        if (ev.HasValue) stepVals.Add(ev.Value);
                    }
                    if (stepVals.Count >= 2)
                    {
                        float px = plot.Left + (float)i / (maxLen - 1) * plot.Width;
                        double p10 = EnsembleStats.ComputePercentile(stepVals, 10.0).Value;
                        double p50 = EnsembleStats.ComputePercentile(stepVals, 50.0).Value;
                        double p90 = EnsembleStats.ComputePercentile(stepVals, 90.0).Value;

                        float y10 = plot.Bottom - (float)((p10 - minVal) / (maxVal - minVal) * plot.Height);
                        float y50 = plot.Bottom - (float)((p50 - minVal) / (maxVal - minVal) * plot.Height);
                        float y90 = plot.Bottom - (float)((p90 - minVal) / (maxVal - minVal) * plot.Height);
                        p10Pts.Add(new PointF(px, y10));
                        p90Pts.Add(new PointF(px, y90));
                        medPts.Add(new PointF(px, y50));
                    }
                }

                if (_chkBand.Checked && p10Pts.Count >= 2)
                {
                    var bandPoly = new PointF[p10Pts.Count + p90Pts.Count];
                    for (int i = 0; i < p90Pts.Count; i++)
                        bandPoly[i] = p90Pts[i];
                    for (int i = 0; i < p10Pts.Count; i++)
                        bandPoly[p90Pts.Count + i] = p10Pts[p10Pts.Count - 1 - i];

                    using (var bandBrush = new SolidBrush(Color.FromArgb(52, 59, 130, 246)))
                    {
                        g.FillPolygon(bandBrush, bandPoly);
                    }
                }

                // Individual spaghetti model lines
                if (_chkSpaghetti.Checked)
                {
                    for (int mi = 0; mi < _result.Models.Count; mi++)
                    {
                        var m = _result.Models[mi];
                        Color col = Palette[mi % Palette.Length];
                        using (var pen = new Pen(col, 1.75f))
                        {
                            PointF? prev = null;
                            for (int i = 0; i < maxLen; i++)
                            {
                                double? ev = WeatherService.GetEffectiveGridPointValue(_result, _point, m.Id, i);
                                if (!ev.HasValue) { prev = null; continue; }
                                float px = plot.Left + (float)i / (maxLen - 1) * plot.Width;
                                double frac = (ev.Value - minVal) / (maxVal - minVal);
                                float py = plot.Bottom - (float)(frac * plot.Height);
                                PointF cur = new PointF(px, py);
                                if (prev.HasValue)
                                    g.DrawLine(pen, prev.Value, cur);
                                prev = cur;
                            }
                        }
                    }
                }

                // Bold Median (P50) curve
                if (_chkBand.Checked && medPts.Count >= 2)
                {
                    using (var medPen = new Pen(Color.FromArgb(15, 23, 42), 2.6f) { DashStyle = DashStyle.Dash })
                    {
                        g.DrawLines(medPen, medPts.ToArray());
                    }
                }

                // Live ČHMÚ station observed curve (emerald line + circular points)
                bool drewStation = false;
                if (_chkChmiObs.Checked && _nearestStation != null && _result.ActiveComparisonMode == ComparisonMode.StandardValues)
                {
                    using (var obsPen = new Pen(Color.FromArgb(5, 150, 105), 2.8f))
                    using (var obsBrush = new SolidBrush(Color.FromArgb(6, 95, 70)))
                    using (var whitePen = new Pen(Color.White, 1.2f))
                    {
                        PointF? prev = null;
                        for (int i = 0; i < maxLen; i++)
                        {
                            double? sv = GetStationStepValue(i);
                            if (!sv.HasValue) { prev = null; continue; }
                            float px = plot.Left + (float)i / (maxLen - 1) * plot.Width;
                            double frac = (sv.Value - minVal) / (maxVal - minVal);
                            float py = plot.Bottom - (float)(frac * plot.Height);
                            PointF cur = new PointF(px, py);
                            if (prev.HasValue)
                                g.DrawLine(obsPen, prev.Value, cur);
                            g.FillEllipse(obsBrush, cur.X - 3.5f, cur.Y - 3.5f, 7f, 7f);
                            g.DrawEllipse(whitePen, cur.X - 3.5f, cur.Y - 3.5f, 7f, 7f);
                            prev = cur;
                            drewStation = true;
                        }
                    }
                }

                // Warning threshold line
                double? th = _result.WarningThreshold;
                if (_result.ActiveComparisonMode == ComparisonMode.StandardValues && th.HasValue && th.Value >= minVal && th.Value <= maxVal)
                {
                    double frac = (th.Value - minVal) / (maxVal - minVal);
                    float wy = plot.Bottom - (float)(frac * plot.Height);
                    using (var warnPen = new Pen(Color.FromArgb(220, 38, 38), 1.8f) { DashStyle = DashStyle.DashDot })
                    {
                        g.DrawLine(warnPen, plot.Left, wy, plot.Right, wy);
                    }
                }

                // Interactive hover crosshair & tooltip
                if (_hoverStepIdx >= 0 && _hoverStepIdx < maxLen)
                {
                    float hx = plot.Left + (float)_hoverStepIdx / (maxLen - 1) * plot.Width;
                    using (var hPen = new Pen(Color.FromArgb(100, 116, 139), 1.2f) { DashStyle = DashStyle.Dot })
                        g.DrawLine(hPen, hx, plot.Top, hx, plot.Bottom);

                    DrawHoverReadout(g, plot, _hoverStepIdx, unit, axisFont, legFont);
                }

                // Bottom legend
                int lx = left;
                int ly = bottom + 26;
                if (_chkBand.Checked && medPts.Count >= 2)
                {
                    string medLbl = "Medián (P50) + pásmo P10–P90";
                    SizeF msz = g.MeasureString(medLbl, legFont);
                    using (var bandB = new SolidBrush(Color.FromArgb(90, 59, 130, 246)))
                    using (var medP = new Pen(Color.FromArgb(15, 23, 42), 2f) { DashStyle = DashStyle.Dash })
                    {
                        g.FillRectangle(bandB, lx, ly + 2, 18, 12);
                        g.DrawLine(medP, lx, ly + 8, lx + 18, ly + 8);
                    }
                    g.DrawString(medLbl, legFont, darkBrush, lx + 22, ly);
                    lx += (int)msz.Width + 32;
                }

                if (drewStation && _nearestStation != null)
                {
                    string stLbl = "● ČHMÚ měření (" + _nearestStation.Name + ")";
                    SizeF ssz = g.MeasureString(stLbl, legFont);
                    using (var stBrush = new SolidBrush(Color.FromArgb(6, 95, 70)))
                        g.DrawString(stLbl, legFont, stBrush, lx, ly);
                    lx += (int)ssz.Width + 28;
                }

                for (int mi = 0; mi < _result.Models.Count; mi++)
                {
                    var m = _result.Models[mi];
                    bool derived = _result.ModelNotes != null && _result.ModelNotes.ContainsKey(m.Id) && !m.Id.StartsWith("meteologix_", StringComparison.OrdinalIgnoreCase);
                    string lbl = EnsembleStats.FormatModelNameWithRun(_result, m.Id, m.DisplayName, false) + (derived ? " *" : "");
                    Color col = Palette[mi % Palette.Length];
                    SizeF sz = g.MeasureString(lbl, legFont);
                    if (lx + 24 + sz.Width > right)
                    {
                        lx = left;
                        ly += 20;
                    }
                    using (var b = new SolidBrush(col))
                    {
                        g.FillRectangle(b, lx, ly + 5, 14, 5);
                    }
                    g.DrawString(lbl, legFont, darkBrush, lx + 18, ly);
                    lx += (int)sz.Width + 24;
                }
            }
        }

        private void DrawHoverReadout(Graphics g, Rectangle plot, int idx, string unit, Font rowFont, Font boldFont)
        {
            var lines = new List<string>();
            string ts = (idx < _result.TimeSteps.Count) ? _result.TimeSteps[idx].Replace("T", " ") : ("Krok " + idx);
            lines.Add("Čas: " + ts);

            double? obsVal = GetStationStepValue(idx);
            if (obsVal.HasValue && _nearestStation != null && _result.ActiveComparisonMode == ComparisonMode.StandardValues)
                lines.Add("● ČHMÚ (" + _nearestStation.Name + "): " + obsVal.Value.ToString("0.0", CsCz) + " " + unit);

            var vals = new List<double>();
            foreach (var m in _result.Models)
            {
                double? ev = WeatherService.GetEffectiveGridPointValue(_result, _point, m.Id, idx);
                if (ev.HasValue) vals.Add(ev.Value);
            }
            if (vals.Count >= 2)
            {
                double p10 = EnsembleStats.ComputePercentile(vals, 10.0).Value;
                double p50 = EnsembleStats.ComputePercentile(vals, 50.0).Value;
                double p90 = EnsembleStats.ComputePercentile(vals, 90.0).Value;
                lines.Add(string.Format(CsCz, "Medián: {0:0.0}  (P10–P90: {1:0.0} .. {2:0.0}) {3}", p50, p10, p90, unit));
            }

            int shown = 0;
            foreach (var m in _result.Models)
            {
                double? ev = WeatherService.GetEffectiveGridPointValue(_result, _point, m.Id, idx);
                if (!ev.HasValue) continue;
                string mLabel = EnsembleStats.FormatModelNameWithRun(_result, m.Id, m.DisplayName, false);
                lines.Add(mLabel + ": " + ev.Value.ToString("0.0", CsCz) + " " + unit);
                if (++shown >= 8) break;
            }

            float maxW = 0;
            foreach (string ln in lines)
            {
                SizeF sz = g.MeasureString(ln, boldFont);
                if (sz.Width > maxW) maxW = sz.Width;
            }
            float boxW = maxW + 18f;
            float boxH = lines.Count * 17f + 10f;
            float bx = _hoverMousePt.X + 16f;
            if (bx + boxW > plot.Right - 4) bx = _hoverMousePt.X - boxW - 14f;
            float by = Math.Max(plot.Top + 6f, Math.Min(plot.Bottom - boxH - 6f, _hoverMousePt.Y - 12f));

            using (var bg = new SolidBrush(Color.FromArgb(242, 15, 23, 42)))
            using (var border = new Pen(Color.FromArgb(100, 116, 139), 1f))
            using (var white = new SolidBrush(Color.White))
            using (var emerald = new SolidBrush(Color.FromArgb(110, 231, 183)))
            {
                g.FillRectangle(bg, bx, by, boxW, boxH);
                g.DrawRectangle(border, bx, by, boxW, boxH);
                float ty = by + 5f;
                for (int i = 0; i < lines.Count; i++)
                {
                    Brush br = lines[i].StartsWith("●") ? emerald : white;
                    Font fn = (i == 0 || lines[i].StartsWith("●") || lines[i].StartsWith("Medián")) ? boldFont : rowFont;
                    g.DrawString(lines[i], fn, br, bx + 8f, ty);
                    ty += 17f;
                }
            }
        }
    }
}
