using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace KnockKnock
{
    internal sealed class AlertEventArgs : EventArgs
    {
        public AlertItem Alert { get; private set; }
        public AlertEventArgs(AlertItem alert) { Alert = alert; }
    }

    internal sealed class IndicatorForm : Form
    {
        private sealed class RowLayout
        {
            public AlertItem Alert;
            public string Subtitle;
            public Rectangle Bounds;
            public Rectangle DismissBounds;
            public Point TitlePoint;
            public Point SubtitlePoint;
        }

        private const int MaxVisibleAlerts = 5;
        private readonly Timer pulse = new Timer { Interval = 50 };
        private readonly Stopwatch phase = new Stopwatch();
        private readonly Font titleFont = new Font("Segoe UI", 22, FontStyle.Bold);
        private readonly Font detailFont = new Font("Segoe UI", 18, FontStyle.Regular);
        private readonly Font overflowFont = new Font("Segoe UI", 13, FontStyle.Bold);

        private List<AlertItem> alerts = new List<AlertItem>();
        private readonly List<RowLayout> rows = new List<RowLayout>();
        private string lastSignature = String.Empty;
        private int overflowCount;
        private Rectangle overflowBounds;
        private int hoveredRow = -1;
        private int hoveredDismiss = -1;
        private int borderThickness = 6;
        private int outerPadding = 24;
        private int dismissSize = 32;

        public event EventHandler<AlertEventArgs> AlertActivated;
        public event EventHandler<AlertEventArgs> AlertDismissed;

        public IndicatorForm()
        {
            Text = "Knock Knock";
            AccessibleName = "Knock Knock";
            AccessibleRole = AccessibleRole.PushButton;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = BackgroundAt(0);
            Cursor = Cursors.Hand;
            pulse.Tick += delegate { Invalidate(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST
                return p;
            }
        }

        public int AlertCount { get { return alerts.Count; } }

        internal Rectangle GetRowBoundsForTest(int index)
        {
            return index >= 0 && index < rows.Count ? rows[index].Bounds : Rectangle.Empty;
        }

        internal Rectangle GetDismissBoundsForTest(int index)
        {
            return index >= 0 && index < rows.Count ? rows[index].DismissBounds : Rectangle.Empty;
        }

        internal int BorderThicknessForTest { get { return borderThickness; } }

        public void SetAlerts(IList<AlertItem> next)
        {
            List<AlertItem> list = next != null ? new List<AlertItem>(next) : new List<AlertItem>();
            string sig = String.Join("\u001e", list.Select(a => a.ContentSignature()).ToArray());
            if (sig == lastSignature && (list.Count > 0) == Visible) return;

            alerts = list;
            lastSignature = sig;
            hoveredRow = -1;
            hoveredDismiss = -1;

            if (alerts.Count == 0)
            {
                rows.Clear();
                overflowCount = 0;
                pulse.Stop();
                phase.Reset();
                Hide();
                return;
            }

            Rectangle work = Visible
                ? Screen.FromRectangle(Bounds).WorkingArea
                : Screen.FromPoint(Cursor.Position).WorkingArea;

            ComputeLayout(work);
            UpdateAccessibility();

            int margin = Math.Max(12, outerPadding / 2);
            int x = Math.Max(work.Left + margin, work.Right - Width - margin);
            int y = Math.Max(work.Top + margin, Math.Min(work.Top + margin, work.Bottom - Height - margin));
            Location = new Point(x, y);

            if (!Visible)
            {
                Show();
                phase.Restart();
                pulse.Start();
            }
            Invalidate();
        }

        private void ComputeLayout(Rectangle work)
        {
            rows.Clear();
            overflowCount = 0;
            overflowBounds = Rectangle.Empty;

            Size sampleTitle = TextRenderer.MeasureText("Ay", titleFont);
            outerPadding = Math.Max(20, sampleTitle.Height * 3 / 5);
            dismissSize = Math.Max(28, sampleTitle.Height * 4 / 5);
            borderThickness = Math.Max(6, sampleTitle.Height / 6);
            int titleDetailGap = Math.Max(4, sampleTitle.Height / 6);
            int dismissGap = Math.Max(16, outerPadding * 2 / 3);
            int dividerHeight = Math.Max(2, borderThickness / 3);
            int maxWidth = Math.Max(320, work.Width - outerPadding * 2);
            int maxHeight = Math.Max(140, (int)(work.Height * 0.8));

            int contentWidth = 0;
            var measured = new List<Tuple<AlertItem, string, Size, Size>>();
            int limit = Math.Min(alerts.Count, MaxVisibleAlerts);

            for (int i = 0; i < limit; i++)
            {
                AlertItem item = alerts[i];
                string subtitle = item.BuildSubtitle();
                Size tSize = TextRenderer.MeasureText(item.Title, titleFont);
                Size dSize = String.IsNullOrEmpty(subtitle)
                    ? Size.Empty
                    : TextRenderer.MeasureText(subtitle, detailFont);

                int textW = Math.Max(tSize.Width, dSize.Width);
                int rowW = borderThickness * 2 + outerPadding * 2 + textW + dismissGap + dismissSize;
                if (rowW > contentWidth) contentWidth = rowW;
                measured.Add(Tuple.Create(item, subtitle, tSize, dSize));
            }

            int finalWidth = Math.Min(maxWidth, Math.Max(360, contentWidth));
            int y = borderThickness;
            int shown = 0;

            for (int i = 0; i < measured.Count; i++)
            {
                AlertItem item = measured[i].Item1;
                string subtitle = measured[i].Item2;
                Size tSize = measured[i].Item3;
                Size dSize = measured[i].Item4;

                int rowH = outerPadding * 2 + tSize.Height +
                    (String.IsNullOrEmpty(subtitle) ? 0 : titleDetailGap + dSize.Height);

                if (shown > 0 && y + dividerHeight + rowH + borderThickness > maxHeight)
                    break;

                if (shown > 0) y += dividerHeight;

                var bounds = new Rectangle(borderThickness, y, finalWidth - borderThickness * 2, rowH);
                int dx = bounds.Right - outerPadding - dismissSize;
                int dy = bounds.Top + Math.Max(outerPadding / 2, (rowH - dismissSize) / 2);
                if (String.IsNullOrEmpty(subtitle))
                    dy = bounds.Top + (rowH - dismissSize) / 2;
                else
                    dy = bounds.Top + outerPadding;

                rows.Add(new RowLayout
                {
                    Alert = item,
                    Subtitle = subtitle,
                    Bounds = bounds,
                    DismissBounds = new Rectangle(dx, dy, dismissSize, dismissSize),
                    TitlePoint = new Point(bounds.Left + outerPadding, bounds.Top + outerPadding),
                    SubtitlePoint = new Point(bounds.Left + outerPadding, bounds.Top + outerPadding + tSize.Height + titleDetailGap)
                });

                y += rowH;
                shown++;
            }

            overflowCount = alerts.Count - shown;
            if (overflowCount > 0)
            {
                int footerH = TextRenderer.MeasureText("+9 more", overflowFont).Height + outerPadding;
                y += dividerHeight;
                overflowBounds = new Rectangle(borderThickness, y, finalWidth - borderThickness * 2, footerH);
                y += footerH;
            }

            ClientSize = new Size(finalWidth, y + borderThickness);
        }

        private void UpdateAccessibility()
        {
            if (alerts.Count == 1)
            {
                Text = alerts[0].Title;
                AccessibleName = alerts[0].Title;
                AccessibleDescription = alerts[0].BuildSubtitle();
            }
            else
            {
                Text = String.Format("Knock Knock ({0} alerts)", alerts.Count);
                AccessibleName = Text;
                AccessibleDescription = String.Join("; ", alerts.Select(a => a.Title).ToArray());
            }
        }

        internal static Color BackgroundAt(double wave)
        {
            if (wave < 0) wave = 0;
            if (wave > 1) wave = 1;
            return Color.FromArgb(245 + (int)(10 * wave), 94 + (int)(148 * wave), 39 + (int)(76 * wave));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            double wave = (1 - Math.Cos(phase.Elapsed.TotalSeconds * 2 * Math.PI / 3)) / 2;
            Color bg = BackgroundAt(wave);
            Color ink = Color.FromArgb(26, 23, 18);

            e.Graphics.Clear(bg);
            e.Graphics.SmoothingMode = SmoothingMode.None;

            int dividerHeight = Math.Max(2, borderThickness / 3);
            using (var inkBrush = new SolidBrush(ink))
            using (var hoverRowBrush = new SolidBrush(Color.FromArgb(24, 26, 23, 18)))
            using (var dismissBgBrush = new SolidBrush(Color.FromArgb(28, 26, 23, 18)))
            using (var dismissHoverBrush = new SolidBrush(ink))
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    RowLayout row = rows[i];

                    if (i > 0)
                    {
                        e.Graphics.FillRectangle(inkBrush,
                            borderThickness, row.Bounds.Top - dividerHeight,
                            ClientSize.Width - borderThickness * 2, dividerHeight);
                    }

                    if (i == hoveredRow && i != hoveredDismiss)
                    {
                        e.Graphics.FillRectangle(hoverRowBrush, row.Bounds);
                    }

                    int textMaxW = Math.Max(40, row.DismissBounds.Left - row.TitlePoint.X - outerPadding / 2);
                    var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

                    TextRenderer.DrawText(e.Graphics, row.Alert.Title, titleFont,
                        new Rectangle(row.TitlePoint.X, row.TitlePoint.Y, textMaxW, row.Bounds.Height),
                        ink, flags);

                    if (!String.IsNullOrEmpty(row.Subtitle))
                    {
                        TextRenderer.DrawText(e.Graphics, row.Subtitle, detailFont,
                            new Rectangle(row.SubtitlePoint.X, row.SubtitlePoint.Y, textMaxW, row.Bounds.Height),
                            ink, flags);
                    }

                    bool overDismiss = (i == hoveredDismiss);
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.FillEllipse(overDismiss ? dismissHoverBrush : dismissBgBrush, row.DismissBounds);

                    int pad = Math.Max(7, row.DismissBounds.Width / 4);
                    using (var pen = new Pen(overDismiss ? bg : ink, Math.Max(2.2f, row.DismissBounds.Width / 12f)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        e.Graphics.DrawLine(pen,
                            row.DismissBounds.Left + pad, row.DismissBounds.Top + pad,
                            row.DismissBounds.Right - pad, row.DismissBounds.Bottom - pad);
                        e.Graphics.DrawLine(pen,
                            row.DismissBounds.Right - pad, row.DismissBounds.Top + pad,
                            row.DismissBounds.Left + pad, row.DismissBounds.Bottom - pad);
                    }
                    e.Graphics.SmoothingMode = SmoothingMode.None;
                }

                if (overflowCount > 0 && !overflowBounds.IsEmpty)
                {
                    e.Graphics.FillRectangle(inkBrush,
                        borderThickness, overflowBounds.Top - dividerHeight,
                        ClientSize.Width - borderThickness * 2, dividerHeight);
                    string more = String.Format("+{0} more {1}", overflowCount, overflowCount == 1 ? "alert" : "alerts");
                    TextRenderer.DrawText(e.Graphics, more, overflowFont, overflowBounds, ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            }

            ControlPaint.DrawBorder(e.Graphics, ClientRectangle,
                ink, borderThickness, ButtonBorderStyle.Solid,
                ink, borderThickness, ButtonBorderStyle.Solid,
                ink, borderThickness, ButtonBorderStyle.Solid,
                ink, borderThickness, ButtonBorderStyle.Solid);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int nextRow = -1;
            int nextDismiss = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].DismissBounds.Contains(e.Location))
                {
                    nextRow = i;
                    nextDismiss = i;
                    break;
                }
                if (rows[i].Bounds.Contains(e.Location))
                {
                    nextRow = i;
                    break;
                }
            }
            if (nextRow != hoveredRow || nextDismiss != hoveredDismiss)
            {
                hoveredRow = nextRow;
                hoveredDismiss = nextDismiss;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoveredRow != -1 || hoveredDismiss != -1)
            {
                hoveredRow = -1;
                hoveredDismiss = -1;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            HandleClickAt(e.Location);
        }

        internal void HandleClickAt(Point location)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].DismissBounds.Contains(location))
                {
                    EventHandler<AlertEventArgs> handler = AlertDismissed;
                    if (handler != null) handler(this, new AlertEventArgs(rows[i].Alert));
                    return;
                }
                if (rows[i].Bounds.Contains(location))
                {
                    EventHandler<AlertEventArgs> handler = AlertActivated;
                    if (handler != null) handler(this, new AlertEventArgs(rows[i].Alert));
                    return;
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0021) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE: MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                pulse.Dispose();
                titleFont.Dispose();
                detailFont.Dispose();
                overflowFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
