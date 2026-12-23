using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TempSweep
{
    /// <summary>
    /// The whole drive as a row of bars, each the same share of it. Tall bars are used, low ones are free,
    /// and the amber ones are what the ticked rows would give back. While the app looks around, the bars
    /// show how far it got.
    /// </summary>
    public sealed class DriveStrip : FrameworkElement
    {
        const double BarWidth = 3, Gap = 2, Top = 9, Base = 29, FreeHeight = 6, LabelTop = 32;

        static DependencyProperty Register(string name, Type type, object start)
        {
            return DependencyProperty.Register(name, type, typeof(DriveStrip),
                new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));
        }

        public static readonly DependencyProperty TotalProperty = Register("Total", typeof(double), 0.0);
        public static readonly DependencyProperty FreeProperty = Register("Free", typeof(double), 0.0);
        public static readonly DependencyProperty ReturningProperty = Register("Returning", typeof(double), 0.0);
        public static readonly DependencyProperty LookedProperty = Register("Looked", typeof(double), -1.0);
        static readonly DependencyProperty UsedBrushProperty = Register("UsedBrush", typeof(Brush), null);
        static readonly DependencyProperty SoftBrushProperty = Register("SoftBrush", typeof(Brush), null);
        static readonly DependencyProperty FreeBrushProperty = Register("FreeBrush", typeof(Brush), null);
        static readonly DependencyProperty AfterBrushProperty = Register("AfterBrush", typeof(Brush), null);
        static readonly DependencyProperty AfterInkProperty = Register("AfterInk", typeof(Brush), null);

        Typeface face;

        public DriveStrip()
        {
            SetResourceReference(UsedBrushProperty, "Signal");
            SetResourceReference(SoftBrushProperty, "SignalSoft");
            SetResourceReference(FreeBrushProperty, "Ink3");
            SetResourceReference(AfterBrushProperty, "Forecast");
            SetResourceReference(AfterInkProperty, "ForecastInk");
        }

        /// <summary>Size of the drive in bytes.</summary>
        public double Total { get { return (double)GetValue(TotalProperty); } set { SetValue(TotalProperty, value); } }
        public string DriveName { get; set; }

        protected override void OnRender(DrawingContext dc)
        {
            double width = ActualWidth, total = Total;
            if (width < 20 || total <= 0) return;
            Brush used = (Brush)GetValue(UsedBrushProperty), soft = (Brush)GetValue(SoftBrushProperty);
            Brush free = (Brush)GetValue(FreeBrushProperty), after = (Brush)GetValue(AfterBrushProperty);

            int count = (int)((width + Gap) / (BarWidth + Gap));
            double step = (width + Gap) / count;
            double looked = (double)GetValue(LookedProperty);
            double returning = (double)GetValue(ReturningProperty);
            int full = Clamp(Math.Round(count * (1 - (double)GetValue(FreeProperty) / total)), 0, count);
            int back = returning <= 0 ? 0 : Clamp(Math.Round(count * returning / total), 1, full);

            for (int i = 0; i < count; i++)
            {
                bool isUsed = i < full;
                double height = isUsed ? Base - Top : FreeHeight;
                Brush brush = !isUsed ? free : looked >= 0 ? (i < looked * full ? used : soft) : i >= full - back ? after : used;
                if (!isUsed) dc.PushOpacity(0.55);
                dc.DrawRoundedRectangle(brush, null, new Rect(i * step, Base - height, BarWidth, height), 1, 1);
                if (!isUsed) dc.Pop();
            }

            double now = Math.Min(width - 1, Math.Max(1, full * step - Gap / 2)), then = (full - back) * step - Gap / 2;
            FormattedText nowText = Label("NOW", free);
            FormattedText endText = Label(Format.Size((long)total).ToUpperInvariant(), free);
            Mark(dc, now, used, 4.5);
            dc.DrawText(Label(DriveName, free), new Point(0, LabelTop));
            if (width > 200) dc.DrawText(endText, new Point(width - endText.Width, LabelTop));
            double nowLeft = now - (back > 0 && looked < 0 ? 4 : nowText.Width / 2);
            if (nowLeft > 30 && nowLeft + nowText.Width < width - endText.Width - 10) dc.DrawText(nowText, new Point(nowLeft, LabelTop));
            if (back > 0 && looked < 0)
            {
                FormattedText afterText = Label("AFTER", (Brush)GetValue(AfterInkProperty));
                double left = Math.Min(then - 2, nowLeft - 12 - afterText.Width);
                if (left > 30) dc.DrawText(afterText, new Point(left, LabelTop));
                Mark(dc, then, after, 3);
            }
        }

        static void Mark(DrawingContext dc, double x, Brush brush, double radius)
        {
            dc.DrawRectangle(brush, null, new Rect(x - 1, radius, 2, Base + 2 - radius));
            dc.DrawEllipse(brush, null, new Point(x, radius), radius, radius);
        }

        static int Clamp(double value, int low, int high) { return (int)Math.Max(low, Math.Min(high, value)); }

        FormattedText Label(string text, Brush brush)
        {
            if (face == null)
                face = new Typeface((FontFamily)FindResource("Readout"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            return new FormattedText(text ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 10.5, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
    }
}
