using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TempSweep
{
    /// <summary>
    /// The colours, fonts and motion of the window. A flat deep-sea ground without lines, one signal hue
    /// for what is live, amber for what has not happened yet, and four tints that mean something.
    /// Everything else asks for a colour by its role, so the theme can change under it.
    /// </summary>
    public static class Look
    {
        // role, dark, light
        static readonly string[,] Palette =
        {
            { "Ground", "#000C14", "#FBFAF6" },
            { "Card", "#021620", "#F3F0E8" },
            { "Nested", "#08212C", "#E8E4DA" },
            { "Ink", "#F6FBFC", "#001722" },
            { "Ink2", "#A6C0C7", "#39515C" },
            { "Ink3", "#78959E", "#576D76" },
            { "Inverse", "#FBFAF6", "#000C14" },
            { "OnInverse", "#001722", "#F6FBFC" },
            { "Float", "#08212C", "#FFFFFF" },
            { "FloatCard", "#102D38", "#F3F0E8" },
            // The rail is night in both themes.
            { "Rail", "#01121B", "#000C14" },
            { "RailCard", "#14FFFFFF", "#14FFFFFF" },
            { "RailInk", "#F6FBFC", "#F6FBFC" },
            { "RailInk2", "#B3FFFFFF", "#B3FFFFFF" },
            { "RailInverse", "#F6FBFC", "#F6FBFC" },
            { "OnRailInverse", "#000C14", "#000C14" },
            { "RailSignal", "#39D6D7", "#39D6D7" },
            { "RailCritical", "#FF5C75", "#FF5C75" },
            { "Signal", "#39D6D7", "#00727F" },
            { "SignalSoft", "#3839D6D7", "#3000727F" },
            { "OnSignal", "#000C14", "#FBFAF6" },
            { "Ok", "#5EDB81", "#139948" },
            { "Warn", "#FCB953", "#D6810C" },
            { "Critical", "#FF5C75", "#DA2751" },
            { "Forecast", "#F5CB70", "#B07A00" },
            { "ForecastInk", "#F6D389", "#754700" },
            // Tints stay the same in both themes, with dark text on them.
            { "Lime", "#E1ECCB", "#E1ECCB" },
            { "Peach", "#F4DBC0", "#F4DBC0" },
            { "Lilac", "#E5DBFC", "#E5DBFC" },
            { "Rose", "#FFCBD4", "#FFCBD4" },
            { "OnTint", "#001722", "#001722" },
            // The same tints as data marks: bars and legend dots, dark enough to see on paper.
            { "PeachMark", "#F4DBC0", "#C98A4B" },
            { "LilacMark", "#E5DBFC", "#8E78C9" },
            { "RoseMark", "#FFCBD4", "#D8687F" },
        };

        // Shapes from Lucide (lucide.dev, ISC licence), drawn on a 24 by 24 grid.
        static readonly Dictionary<string, string> Shapes = new Dictionary<string, string>
        {
            { "Overview", "M4 3h5a1 1 0 0 1 1 1v7a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-7a1 1 0 0 1 1 -1z M15 3h5a1 1 0 0 1 1 1v3a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-3a1 1 0 0 1 1 -1z M15 12h5a1 1 0 0 1 1 1v7a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-7a1 1 0 0 1 1 -1z M4 16h5a1 1 0 0 1 1 1v3a1 1 0 0 1 -1 1h-5a1 1 0 0 1 -1 -1v-3a1 1 0 0 1 1 -1z" },
            { "Temp", "M16 22h2a2 2 0 0 0 2-2V7l-5-5H6a2 2 0 0 0-2 2v3 M14 2v4a2 2 0 0 0 2 2h4 M2 16a6 6 0 1 0 12 0a6 6 0 1 0 -12 0z M9.5 17.5 8 16.25V14" },
            { "Developer", "M7 11l2-2-2-2 M11 13h4 M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2z" },
            { "Apps", "M4 4h16a2 2 0 0 1 2 2v12a2 2 0 0 1 -2 2h-16a2 2 0 0 1 -2 -2v-12a2 2 0 0 1 2 -2z M10 4v4 M2 8h20 M6 4v4" },
            { "Windows", "M4 3h16a2 2 0 0 1 2 2v10a2 2 0 0 1 -2 2h-16a2 2 0 0 1 -2 -2v-10a2 2 0 0 1 2 -2z M8 21L16 21 M12 17L12 21" },
            { "Protected", "M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z M9 12l2 2 4-4" },
            { "Big", "M22 12L2 12 M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z M6 16L6.01 16 M10 16L10.01 16" },
            { "Agents", "M12 8V4H8 M6 8h12a2 2 0 0 1 2 2v8a2 2 0 0 1 -2 2h-12a2 2 0 0 1 -2 -2v-8a2 2 0 0 1 2 -2z M2 14h2 M20 14h2 M15 13v2 M9 13v2" },
            { "Rescan", "M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8 M21 3v5h-5 M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16 M8 16H3v5" },
            { "RailClose", "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2z M9 3v18 M16 15l-3-3 3-3" },
            { "RailOpen", "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2z M9 3v18 M14 9l3 3-3 3" },
            { "Sun", "M8 12a4 4 0 1 0 8 0a4 4 0 1 0 -8 0z M12 2v2 M12 20v2 M4.93 4.93l1.41 1.41 M17.66 17.66l1.41 1.41 M2 12h2 M20 12h2 M6.34 17.66l-1.41 1.41 M19.07 4.93l-1.41 1.41" },
            { "Moon", "M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z" },
            { "Clean", "M16 22l-1-4 M19 13.99a1 1 0 0 0 1-1V12a2 2 0 0 0-2-2h-3a1 1 0 0 1-1-1V4a2 2 0 0 0-4 0v5a1 1 0 0 1-1 1H6a2 2 0 0 0-2 2v.99a1 1 0 0 0 1 1 M5 14h14l1.973 6.767A1 1 0 0 1 20 22H4a1 1 0 0 1-.973-1.233z M8 22l1-4" },
            { "Stop", "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2z" },
            { "Check", "M20 6 9 17l-5-5" },
            { "Alert", "M21.73 18l-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3 M12 9v4 M12 17h.01" },
            { "Clock", "M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0z M12 6 12 12 16.5 12" },
            { "Lock", "M5 11h14a2 2 0 0 1 2 2v7a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-7a2 2 0 0 1 2 -2z M7 11V7a5 5 0 0 1 10 0v4" },
            { "Link", "M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71 M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71" },
            { "Folder", "M6 14l1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2" },
            { "Down", "M6 9l6 6 6-6" },
            { "Left", "M15 18l-6-6 6-6" },
            { "Right", "M9 18l6-6-6-6" },
            { "Close", "M18 6 6 18 M6 6l12 12" },
            { "Eye", "M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0 M9 12a3 3 0 1 0 6 0a3 3 0 1 0 -6 0z" },
        };

        static readonly Dictionary<string, Geometry> parsed = new Dictionary<string, Geometry>();
        static string choice;       // "dark", "light", or null to follow Windows

        public static bool Dark { get; private set; }

        /// <summary>Raised after the colours changed.</summary>
        public static event Action Changed;

        public static void Load(Application app, string savedTheme)
        {
            choice = savedTheme == "dark" || savedTheme == "light" ? savedTheme : null;
            // The comma list falls back to Windows' own fonts for scripts these do not hold.
            Uri here = new Uri("pack://application:,,,/");
            app.Resources["Display"] = new FontFamily(here, "./fonts/#Figtree, Segoe UI");
            app.Resources["Readout"] = new FontFamily(here, "./fonts/#Figtree Readout, Segoe UI");
            app.Resources["Prose"] = new FontFamily(here, "./fonts/#Mozilla Text, Segoe UI");
            app.Resources["Mono"] = new FontFamily("Cascadia Code, Cascadia Mono, Consolas");
            Paint();
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Xaml("Look.xaml"));
            SystemEvents.UserPreferenceChanged += delegate
            {
                app.Dispatcher.BeginInvoke((Action)delegate { if (choice == null || SystemParameters.HighContrast) Paint(); });
            };
        }

        public static object Xaml(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) return XamlReader.Load(s);
        }

        /// <summary>Switches to the other theme. Returns what to remember: null when Windows already looks like that.</summary>
        public static string Flip()
        {
            choice = Dark ? "light" : "dark";
            if ((choice == "dark") == WindowsIsDark()) choice = null;
            Paint();
            return choice;
        }

        static bool WindowsIsDark()
        {
            try
            {
                object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1);
                return light is int && (int)light == 0;
            }
            catch { return false; }
        }

        static void Paint()
        {
            Dark = choice == null ? WindowsIsDark() : choice == "dark";
            ResourceDictionary res = Application.Current.Resources;
            for (int i = 0; i < Palette.GetLength(0); i++) res[Palette[i, 0]] = Fill(Parse(Palette[i, Dark ? 1 : 2]));
            if (SystemParameters.HighContrast) PaintContrast(res);

            Color ground = ((SolidColorBrush)res["Ground"]).Color;
            LinearGradientBrush fade = new LinearGradientBrush(Color.FromArgb(0, ground.R, ground.G, ground.B), ground, 90);
            fade.GradientStops[1].Offset = 0.35;
            fade.Freeze();
            res["Fade"] = fade;
            res["ShadowDepth"] = Dark ? 0.45 : 0.16;
            if (Changed != null) Changed();
        }

        // In high contrast the colours belong to the user.
        static void PaintContrast(ResourceDictionary res)
        {
            Color back = SystemColors.WindowColor, text = SystemColors.WindowTextColor;
            Dark = back.R + back.G + back.B < 384;
            foreach (string role in "Ground Card Nested Float FloatCard Rail RailCard OnInverse OnRailInverse OnSignal OnTint SignalSoft".Split(' '))
                res[role] = Fill(back);
            foreach (string role in ("Ink Ink2 Ink3 Inverse RailInk RailInk2 RailInverse RailSignal RailCritical Signal Ok Warn Critical " +
                                     "Forecast ForecastInk Lime Peach Lilac Rose PeachMark LilacMark RoseMark").Split(' '))
                res[role] = Fill(text);
            res["Nested"] = Fill(Mix(back, text, 0.2));
        }

        static Color Mix(Color a, Color b, double part)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));
        }

        static Color Parse(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }

        static Brush Fill(Color color)
        {
            SolidColorBrush brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public static Geometry Shape(string name)
        {
            Geometry shape;
            if (!parsed.TryGetValue(name, out shape))
            {
                shape = Geometry.Parse(Shapes[name]);
                shape.Freeze();
                parsed[name] = shape;
            }
            return shape;
        }

        // -------------------------------------------------------------- motion

        /// <summary>False when the user switched off animations in Windows.</summary>
        public static bool Moves { get { return SystemParameters.ClientAreaAnimation; } }

        public static readonly IEasingFunction EaseOut = Eased(new QuinticEase());
        static readonly IEasingFunction SpringEase = Eased(new Spring());

        static IEasingFunction Eased(EasingFunctionBase ease)
        {
            if (!(ease is Spring)) ease.EasingMode = EasingMode.EaseOut;
            ease.Freeze();
            return ease;
        }

        public static void Glide(IAnimatable target, DependencyProperty property, double to, int ms, bool spring)
        {
            Glide(target, property, to, ms, spring, null);
        }

        public static void Glide(IAnimatable target, DependencyProperty property, double to, int ms, bool spring, Action done)
        {
            if (!Moves) ms = 0;
            DoubleAnimation move = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)));
            move.EasingFunction = spring ? SpringEase : EaseOut;
            if (done != null) move.Completed += delegate { done(); };
            target.BeginAnimation(property, move);
        }

        /// <summary>Changes the look under a picture of the old one, which opens as a circle from the given point.</summary>
        public static void Reveal(Grid host, Point from, Action change)
        {
            if (!Moves || host.ActualWidth < 1) { change(); return; }
            DpiScale dpi = VisualTreeHelper.GetDpi(host);
            RenderTargetBitmap before = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(host.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            before.Render(host);
            Image cover = new Image();
            cover.Source = before;
            cover.Stretch = Stretch.None;
            cover.HorizontalAlignment = HorizontalAlignment.Left;
            cover.VerticalAlignment = VerticalAlignment.Top;
            cover.IsHitTestVisible = false;
            Grid.SetColumnSpan(cover, 9);
            Panel.SetZIndex(cover, 99);
            EllipseGeometry hole = new EllipseGeometry(from, 0, 0);
            cover.Clip = new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(new Rect(0, 0, host.ActualWidth, host.ActualHeight)), hole);
            host.Children.Add(cover);
            change();
            double far = Math.Sqrt(host.ActualWidth * host.ActualWidth + host.ActualHeight * host.ActualHeight);
            Glide(hole, EllipseGeometry.RadiusYProperty, far, 700, false);
            Glide(hole, EllipseGeometry.RadiusXProperty, far, 700, false, delegate { host.Children.Remove(cover); });
        }

        // ----------------------------------------------------------- title bar

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll")]
        static extern int SetWindowThemeAttribute(IntPtr window, int attribute, ref long flagsAndMask, int size);

        /// <summary>
        /// Paints Windows' own title bar in the colour of the ground and leaves its name out, since the rail
        /// carries it. The buttons, snapping and the system menu stay Windows' own. Windows 10 ignores the colour.
        /// </summary>
        public static void PaintTitleBar(Window window)
        {
            const int DarkMode = 20, CaptionColor = 35, NonClient = 1;
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero || SystemParameters.HighContrast) return;
            Color c = ((SolidColorBrush)Application.Current.Resources["Ground"]).Color;
            int dark = Dark ? 1 : 0, color = c.R | c.G << 8 | c.B << 16;
            long noNameNoIcon = 3L << 32 | 3L;
            try
            {
                DwmSetWindowAttribute(handle, DarkMode, ref dark, 4);
                DwmSetWindowAttribute(handle, CaptionColor, ref color, 4);
                SetWindowThemeAttribute(handle, NonClient, ref noNameNoIcon, 8);
            }
            catch { }
        }
    }

    /// <summary>The spring a pill moves on: stiffness 350, damping 30, over half a second.</summary>
    public sealed class Spring : EasingFunctionBase
    {
        public const int Ms = 500;

        public Spring() { EasingMode = EasingMode.EaseIn; }

        protected override double EaseInCore(double t)
        {
            const double Decay = 15, Omega = 11.18;     // damping / 2, and the square root of 350 - 15 * 15
            double s = t * Ms / 1000;
            return 1 - Math.Exp(-Decay * s) * (Math.Cos(Omega * s) + Decay / Omega * Math.Sin(Omega * s)) * (1 - t * t * t * t);
        }

        protected override Freezable CreateInstanceCore() { return new Spring(); }
    }

    /// <summary>A line icon in the colour of the text around it.</summary>
    public sealed class Glyph : FrameworkElement
    {
        public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(Glyph),
            new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty KindProperty = DependencyProperty.Register("Kind", typeof(string), typeof(Glyph),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public Glyph()
        {
            Width = Height = 18;
            VerticalAlignment = VerticalAlignment.Center;
        }

        public Glyph(string kind, double size) : this()
        {
            Kind = kind;
            Width = Height = size;
        }

        public string Kind { get { return (string)GetValue(KindProperty); } set { SetValue(KindProperty, value); } }
        public Brush Foreground { get { return (Brush)GetValue(ForegroundProperty); } set { SetValue(ForegroundProperty, value); } }

        protected override void OnRender(DrawingContext dc)
        {
            if (Kind == null) return;
            Pen pen = new Pen(Foreground, Width < 16 ? 2 : 1.75);
            pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
            dc.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));
            dc.DrawGeometry(null, pen, Look.Shape(Kind));
            dc.Pop();
        }
    }

    /// <summary>
    /// The pill under the picked button of a group. It slides when the pick changes, and moves without
    /// a slide when only the layout did.
    /// </summary>
    public sealed class SlidingPill
    {
        readonly Panel track;
        readonly Border pill;
        readonly bool vertical;
        readonly TranslateTransform shift = new TranslateTransform();
        FrameworkElement target;

        public SlidingPill(Panel track, Border pill, bool vertical)
        {
            this.track = track;
            this.pill = pill;
            this.vertical = vertical;
            pill.RenderTransform = shift;
            pill.Visibility = Visibility.Hidden;
            track.SizeChanged += delegate { Place(false); };
        }

        public void MoveTo(FrameworkElement button)
        {
            bool slide = target != null && button != null;
            target = button;
            pill.Visibility = button == null ? Visibility.Hidden : Visibility.Visible;
            Place(slide);
        }

        void Place(bool slide)
        {
            if (target == null || !target.IsDescendantOf(track) || target.ActualWidth == 0) return;
            Point at = target.TranslatePoint(new Point(0, 0), track);
            int ms = slide ? Spring.Ms : 0;
            if (vertical) Look.Glide(shift, TranslateTransform.YProperty, at.Y, ms, true);
            else
            {
                Look.Glide(shift, TranslateTransform.XProperty, at.X, ms, true);
                if (double.IsNaN(pill.Width)) pill.Width = target.ActualWidth;
                Look.Glide(pill, FrameworkElement.WidthProperty, target.ActualWidth, ms, true);
            }
        }
    }

    /// <summary>Gives a scroller a thin thumb that shows itself while it scrolls, and a softer wheel.</summary>
    public static class QuietScroll
    {
        static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached("Offset", typeof(double), typeof(QuietScroll),
            new PropertyMetadata(0.0, delegate(DependencyObject d, DependencyPropertyChangedEventArgs e)
            {
                ((ScrollViewer)d).ScrollToVerticalOffset((double)e.NewValue);
            }));

        public static void Attach(ScrollViewer viewer)
        {
            DispatcherTimer rest = new DispatcherTimer();
            rest.Interval = TimeSpan.FromMilliseconds(900);
            double goal = 0;
            DateTime wheeled = DateTime.MinValue;

            Action<double> show = delegate(double opacity)
            {
                System.Windows.Controls.Primitives.ScrollBar bar =
                    viewer.Template.FindName("PART_VerticalScrollBar", viewer) as System.Windows.Controls.Primitives.ScrollBar;
                if (bar != null) Look.Glide(bar, UIElement.OpacityProperty, opacity, opacity > 0 ? 150 : 400, false);
            };
            rest.Tick += delegate
            {
                System.Windows.Controls.Primitives.ScrollBar bar =
                    viewer.Template.FindName("PART_VerticalScrollBar", viewer) as System.Windows.Controls.Primitives.ScrollBar;
                if (bar != null && bar.IsMouseOver) return;
                rest.Stop();
                show(0);
            };
            viewer.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e)
            {
                if (e.OriginalSource != viewer || e.VerticalChange == 0) return;
                show(1);
                rest.Stop();
                rest.Start();
            };
            viewer.PreviewMouseWheel += delegate(object sender, System.Windows.Input.MouseWheelEventArgs e)
            {
                // A touchpad sends many small steps that are smooth by themselves.
                if (!Look.Moves || Math.Abs(e.Delta) < 120 || e.Delta % 120 != 0) { viewer.BeginAnimation(OffsetProperty, null); return; }
                if ((DateTime.UtcNow - wheeled).TotalMilliseconds > 260) goal = viewer.VerticalOffset;
                wheeled = DateTime.UtcNow;
                goal = Math.Max(0, Math.Min(viewer.ScrollableHeight, goal - e.Delta * 0.8));
                viewer.BeginAnimation(OffsetProperty, null);
                viewer.SetValue(OffsetProperty, viewer.VerticalOffset);
                Look.Glide(viewer, OffsetProperty, goal, 260, false);
                e.Handled = true;
            };
        }
    }
}
