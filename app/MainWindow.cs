using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TempSweep
{
    /// <summary>
    /// The window. Shell.xaml is its frame: a rail, a page and a bar at the foot. The cards on the page
    /// are built here from what the Brain found, and built again after every look.
    /// </summary>
    public sealed class MainWindow : Window
    {
        static readonly int[] KeepChoices = { 1, 6, 24, 72, 168 };
        static readonly string[] KeepShort = { "1H", "6H", "24H", "3D", "7D" };
        static readonly string[] KeepLabels = { "1 hour", "6 hours", "24 hours", "3 days", "7 days" };

        const double RailClosed = 64, RailMin = 192, RailMax = 360, RailDefault = 208, RailFoldsAt = 140;
        const double NarrowWindow = 900, NarrowSheet = 720;
        const int ItemsPerPage = 8, FoldersPerPage = 12;

        sealed class Screen
        {
            public string Id, Name, Title, Lead, Group;
            public RadioButton Button;
            public TextBlock Side;

            public Screen(string id, string name, string title, string group, string lead)
            {
                Id = id;
                Name = name;
                Title = title;
                Group = group;
                Lead = lead;
            }
        }

        readonly Screen[] screens =
        {
            new Screen("Overview", "Overview", "Overview", null,
                "What is filling {0} and what can go. Rows that are safe start ticked. Untick what you want to keep."),
            new Screen("Temp", "Temp", "Temp Folder", Catalog.Temp,
                "What programs left behind in Temp. Anything in use, or that looks like somebody's work, stays."),
            new Screen("Developer", "Developer", "Developer Caches", Catalog.Developer,
                "Packages and build files. The tools download or build them again when they need them."),
            new Screen("Apps", "Apps", "App Caches", Catalog.Apps,
                "Shader, browser, editor and music caches. Logins, settings and downloads stay."),
            new Screen("Windows", "Windows", "Windows", Catalog.Windows,
                "Settings of Windows that take space on {0}."),
            new Screen("Protected", "Protected", "Protected", Catalog.Untouched,
                "Large, and never cleaned by this app. It is listed so you know where the space went."),
            new Screen("Big", "Big Folders", "Big Folders", null,
                "The largest folders on {0}, whether this app knows them or not. This is only a report."),
            new Screen("Agents", "Agents", "Coding Agents", null,
                "What each coding agent keeps on this PC: programs, extensions, caches and past sessions. This is only a report."),
        };

        sealed class BigLine
        {
            public string Path, Note;
            public long Bytes;
            public bool Grew;
        }

        sealed class RowView
        {
            public Row Row;
            public Border Root, Details;
            public TextBlock About;
            public ToggleButton Head;
            public Glyph Chevron;
        }

        readonly Brain brain;
        readonly DispatcherTimer timer = new DispatcherTimer();
        readonly SlidingPill navPill;
        readonly List<UIElement> railWords = new List<UIElement>();
        readonly List<RowView> rows = new List<RowView>();
        readonly List<FrameworkElement> tracks = new List<FrameworkElement>();

        // Named parts of Shell.xaml.
        readonly Grid shell, rail, readout, bar;
        readonly StackPanel nav, readoutLines, sheet, cards, moment;
        readonly Button rescan, fold, theme, measure, go;
        readonly Ellipse dot;
        readonly ScrollViewer page;
        readonly TextBlock eyebrow, heading, lead, momentValue, momentLine;
        readonly ContentControl notice;
        readonly DriveStrip strip;

        Picture picture;
        List<BigLine> big;
        string bigNote;
        List<Agent> agents;
        string agentNote;
        CheckBox weeklyTick;
        Screen screen;
        int keep;
        string openRow;
        TextBlock heroValue, heroUnit, heroLine;
        long freeBefore;
        bool busy, stoppable, closed, railOpen = true, narrow;
        double railWidth = RailDefault;

        public MainWindow(Brain brain, int keepHours, bool weekly)
        {
            this.brain = brain;
            int index = Array.IndexOf(KeepChoices, keepHours);
            keep = index >= 0 ? index : 2;

            Title = "TempSweep";
            Width = 1160;
            Height = 820;
            MinWidth = 700;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            UseLayoutRounding = true;
            SetResourceReference(BackgroundProperty, "Ground");
            SetResourceReference(ForegroundProperty, "Ink");
            SetResourceReference(FontFamilyProperty, "Prose");
            FontSize = 14;

            shell = (Grid)Look.Xaml("Shell.xaml");
            Content = shell;
            rail = Part<Grid>("Rail");
            readout = Part<Grid>("Readout");
            bar = Part<Grid>("Bar");
            nav = Part<StackPanel>("Nav");
            readoutLines = Part<StackPanel>("ReadoutLines");
            sheet = Part<StackPanel>("Sheet");
            cards = Part<StackPanel>("Cards");
            moment = Part<StackPanel>("Moment");
            rescan = Part<Button>("Rescan");
            fold = Part<Button>("Fold");
            theme = Part<Button>("Theme");
            measure = Part<Button>("Measure");
            go = Part<Button>("Go");
            dot = Part<Ellipse>("Dot");
            page = Part<ScrollViewer>("Page");
            eyebrow = Part<TextBlock>("Eyebrow");
            heading = Part<TextBlock>("Heading");
            lead = Part<TextBlock>("Lead");
            momentValue = Part<TextBlock>("MomentValue");
            momentLine = Part<TextBlock>("MomentLine");
            notice = Part<ContentControl>("Notice");
            strip = Part<DriveStrip>("Strip");
            strip.DriveName = brain.Drive;

            railWords.Add(Part<StackPanel>("Brand"));
            railWords.Add(readoutLines);
            RailContent(rescan, "Rescan", "Rescan", "F5");
            navPill = new SlidingPill(Part<Grid>("NavTrack"), Part<Border>("NavPill"), true);
            foreach (Screen s in screens) AddScreen(s);
            screen = Array.Find(screens, delegate(Screen s) { return s.Id == (weekly ? "Agents" : "Overview"); });
            screen.Button.IsChecked = true;

            rescan.Click += delegate { StartLook(); };
            fold.Click += delegate { ToggleRail(); };
            theme.Click += delegate { FlipTheme(); };
            measure.Click += delegate { if (screen.Id == "Agents") StartAgents(); else StartMeasure(); };
            go.Click += delegate { OnGo(); };
            QuietScroll.Attach(page);
            QuietScroll.Attach(Part<ScrollViewer>("NavScroll"));
            WireEdge(Part<Thumb>("Edge"));

            double saved;
            if (double.TryParse(brain.Memory.Look("rail-width"), out saved)) railWidth = Math.Max(RailMin, Math.Min(RailMax, saved));
            railOpen = brain.Memory.Look("rail") != "closed";
            Look.Changed += OnLookChanged;
            SourceInitialized += delegate { Look.PaintTitleBar(this); FitScreen(); };
            SizeChanged += delegate { FitWindow(); };
            sheet.SizeChanged += delegate { FitTracks(); };
            PreviewKeyDown += OnKey;
            Loaded += delegate
            {
                DrawRail(false);
                DrawThemeButton();
                Show(screen);
                if (weekly) StartAgents();      // the look follows it
                else StartLook();
            };

            timer.Interval = TimeSpan.FromMilliseconds(100);
            timer.Tick += delegate { Tick(); };
        }

        T Part<T>(string name) where T : class { return (T)shell.FindName(name); }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            closed = true;
            brain.Progress.CancelRequested = true;
            timer.Stop();
            Look.Changed -= OnLookChanged;
            brain.Memory.Save();
            base.OnClosing(e);
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.KeyboardDevice.Modifiers != ModifierKeys.None) return;
            if (e.Key == Key.F5) StartLook();
            else if (e.Key == Key.OemOpenBrackets) ToggleRail();
            else if (e.Key == Key.Escape && openRow != null) Open(null);
            else return;
            e.Handled = true;
        }

        void FitScreen()
        {
            Rect area = SystemParameters.WorkArea;
            if (Width > area.Width) { Width = area.Width; Left = area.Left; }
            if (Height > area.Height) { Height = area.Height; Top = area.Top; }
        }

        // --------------------------------------------------------- small pieces

        TextBlock Text(string style, string text, string color)
        {
            TextBlock block = new TextBlock();
            block.Style = (Style)FindResource(style);
            block.Text = style == "Caps" ? text.ToUpperInvariant() : text;
            if (color != null) block.SetResourceReference(TextBlock.ForegroundProperty, color);
            return block;
        }

        static T At<T>(T element, int column) where T : UIElement
        {
            Grid.SetColumn(element, column);
            return element;
        }

        static Grid Columns(params object[] widths)
        {
            Grid grid = new Grid();
            foreach (object width in widths)
            {
                ColumnDefinition column = new ColumnDefinition();
                column.Width = width is GridLength ? (GridLength)width
                    : width is string ? ((string)width == "*" ? new GridLength(1, GridUnitType.Star) : GridLength.Auto)
                    : new GridLength(Convert.ToDouble(width));
                grid.ColumnDefinitions.Add(column);
            }
            return grid;
        }

        static StackPanel Across(params UIElement[] children)
        {
            StackPanel line = new StackPanel();
            line.Orientation = Orientation.Horizontal;
            foreach (UIElement child in children) line.Children.Add(child);
            return line;
        }

        Border Surface(string color, double radius)
        {
            Border box = new Border();
            box.CornerRadius = new CornerRadius(radius);
            box.SetResourceReference(Border.BackgroundProperty, color);
            return box;
        }

        StackPanel AddCard(Panel into)
        {
            Border card = Surface("Card", 20);
            card.Padding = new Thickness(16);
            card.Margin = new Thickness(0, 0, 0, 16);
            StackPanel body = new StackPanel();
            card.Child = body;
            into.Children.Add(card);
            return body;
        }

        Border Chip(string icon, string text, string back, string ink)
        {
            Border chip = Surface(back, 13);
            chip.Height = 26;
            chip.Padding = new Thickness(10, 0, 11, 0);
            chip.HorizontalAlignment = HorizontalAlignment.Right;
            chip.VerticalAlignment = VerticalAlignment.Center;
            TextBlock words = Text("Caps", text, ink);
            chip.Child = words;
            if (icon == null) return chip;
            Glyph mark = new Glyph(icon, 13);
            mark.Margin = new Thickness(0, 0, 6, 0);
            mark.SetResourceReference(Glyph.ForegroundProperty, icon == "Check" ? "Ok" : ink);
            chip.Child = null;
            chip.Child = Across(mark, words);
            return chip;
        }

        Button QuietButton(string icon, string text, string back)
        {
            Button button = new Button();
            button.Style = (Style)FindResource("Quiet");
            button.SetResourceReference(BackgroundProperty, back);
            Glyph mark = new Glyph(icon, 15);
            mark.Margin = new Thickness(0, 0, 8, 0);
            button.Content = Across(mark, Text("Label", text, null));
            AutomationProperties.SetName(button, text);
            return button;
        }

        static void Labelled(Button button, string icon, string text)
        {
            Glyph mark = new Glyph(icon, 16);
            mark.Margin = new Thickness(0, 0, 9, 0);
            TextBlock label = new TextBlock();
            label.Style = (Style)Application.Current.FindResource("Label");
            label.FontSize = 14;
            label.Text = text;
            button.Content = Across(mark, label);
            AutomationProperties.SetName(button, text);
        }

        /// <summary>A thin bar whose filled part is a share of the whole.</summary>
        FrameworkElement Track(double share, string color, double width)
        {
            Border track = Surface("Ground", 3);
            track.Height = 6;
            track.Width = width;
            track.VerticalAlignment = VerticalAlignment.Center;
            Border fill = Surface(color, 3);
            fill.HorizontalAlignment = HorizontalAlignment.Left;
            fill.Width = share <= 0 ? 0 : Math.Max(4, width * Math.Min(1, share));
            track.Child = fill;
            return track;
        }

        static string Mark(State state)
        {
            switch (state)
            {
                case State.Ready: return "Signal";
                case State.YourCall: return "PeachMark";
                case State.InUse: return "LilacMark";
                case State.Refused: return "RoseMark";
                default: return "Ink3";
            }
        }

        // ---------------------------------------------------------------- rail

        TextBlock RailContent(ButtonBase button, string icon, string label, string side)
        {
            Grid line = Columns(40, "*", "Auto");
            Glyph mark = new Glyph(icon, 18);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            TextBlock word = Text("Label", label, null);
            word.Margin = new Thickness(1, 0, 0, 0);
            word.TextTrimming = TextTrimming.CharacterEllipsis;
            TextBlock end = Text("Caps", side ?? "", null);
            end.Margin = new Thickness(6, 0, 12, 0);
            end.Opacity = 0.75;
            line.Children.Add(mark);
            line.Children.Add(At(word, 1));
            line.Children.Add(At(end, 2));
            button.Content = line;
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            railWords.Add(word);
            railWords.Add(end);
            return end;
        }

        void AddScreen(Screen s)
        {
            RadioButton button = new RadioButton();
            button.Style = (Style)FindResource("RailScreen");
            button.GroupName = "screens";
            s.Button = button;
            s.Side = RailContent(button, s.Id, s.Name, "");
            if (s.Id == "Windows") button.Visibility = Visibility.Collapsed;
            button.Checked += delegate
            {
                navPill.MoveTo(button);
                if (!IsLoaded || screen == s) return;
                Show(s);
                if (s.Id == "Big" && big == null) StartMeasure();
                if (s.Id == "Agents" && agents == null) StartAgents();
            };
            nav.Children.Add(button);
        }

        void ToggleRail()
        {
            if (narrow) return;
            railOpen = !railOpen;
            brain.Memory.SetLook("rail", railOpen ? null : "closed");
            DrawRail(true);
        }

        void DrawRail(bool slide)
        {
            bool open = railOpen && !narrow;
            Look.Glide(rail, WidthProperty, open ? railWidth : RailClosed, slide ? 300 : 0, false);
            foreach (UIElement word in railWords)
            {
                Look.Glide(word, OpacityProperty, !open ? 0 : word is TextBlock && ((TextBlock)word).Text.Length < 8 && Grid.GetColumn(word) == 2 ? 0.75 : 1,
                    slide ? 200 : 0, false);
                word.IsHitTestVisible = open;
            }
            // A name beside its icon needs no tooltip.
            foreach (Screen s in screens) ToolTipService.SetIsEnabled(s.Button, !open);
            ToolTipService.SetIsEnabled(rescan, !open);
            ToolTipService.SetIsEnabled(theme, !open);
            ToolTipService.SetIsEnabled(readout, !open);

            Grid line = Columns(40, "*");
            Glyph mark = new Glyph(open ? "RailClose" : "RailOpen", 18);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            line.Children.Add(mark);
            if (open)
            {
                TextBlock word = Text("Label", "Collapse", null);
                word.Margin = new Thickness(1, 0, 0, 0);
                line.Children.Add(At(word, 1));
            }
            fold.Content = line;
            fold.ToolTip = narrow ? "Widen the window to expand the sidebar" : open ? "Collapse  [" : "Expand  [";
            AutomationProperties.SetName(fold, open ? "Collapse sidebar" : "Expand sidebar");
        }

        void WireEdge(Thumb edge)
        {
            double grabbed = 0;
            bool moved = false;
            edge.DragStarted += delegate
            {
                grabbed = Mouse.GetPosition(shell).X - rail.ActualWidth;
                moved = false;
            };
            edge.DragDelta += delegate
            {
                double width = Mouse.GetPosition(shell).X - grabbed;
                if (narrow || !moved && Math.Abs(width - rail.ActualWidth) < 4) return;
                moved = true;
                bool open = width >= RailFoldsAt;
                if (open)
                {
                    railWidth = Math.Max(RailMin, Math.Min(RailMax, width));
                    if (railOpen) { Look.Glide(rail, WidthProperty, railWidth, 0, false); return; }
                }
                if (open == railOpen) return;
                railOpen = open;
                DrawRail(true);
            };
            edge.DragCompleted += delegate
            {
                if (!moved) { ToggleRail(); return; }
                brain.Memory.SetLook("rail", railOpen ? null : "closed");
                brain.Memory.SetLook("rail-width", ((int)railWidth).ToString());
            };
        }

        void FitWindow()
        {
            bool now = ActualWidth < NarrowWindow;
            moment.Visibility = ActualWidth < 780 ? Visibility.Collapsed : Visibility.Visible;
            if (now == narrow) return;
            narrow = now;
            DrawRail(IsLoaded);
        }

        void FitTracks()
        {
            foreach (FrameworkElement track in tracks)
                track.Visibility = sheet.ActualWidth < NarrowSheet ? Visibility.Collapsed : Visibility.Visible;
        }

        void FlipTheme()
        {
            Point from = theme.TranslatePoint(new Point(20, 20), shell);
            Look.Reveal(shell, from, delegate { brain.Memory.SetLook("theme", Look.Flip()); });
        }

        void OnLookChanged()
        {
            DrawThemeButton();
            // The title bar is not part of the page, so it turns when the circle reaches it.
            DispatcherTimer reach = new DispatcherTimer();
            reach.Interval = TimeSpan.FromMilliseconds(Look.Moves ? 200 : 0);
            reach.Tick += delegate { reach.Stop(); if (!closed) Look.PaintTitleBar(this); };
            reach.Start();
        }

        void DrawThemeButton()
        {
            Grid line = (Grid)theme.Content;
            if (line == null) RailContent(theme, "Sun", "Light Mode", null);
            line = (Grid)theme.Content;
            string name = Look.Dark ? "Light Mode" : "Dark Mode";
            ((Glyph)line.Children[0]).Kind = Look.Dark ? "Sun" : "Moon";
            ((TextBlock)line.Children[1]).Text = name;
            theme.ToolTip = name;
            AutomationProperties.SetName(theme, name);
            if (narrow || !railOpen) ((TextBlock)line.Children[1]).Opacity = 0;
        }

        void DrawReadout()
        {
            long free = FreeBytes(), size = DriveBytes();
            bool low = size > 0 && free < size / 10;
            dot.SetResourceReference(Shape.FillProperty, low ? "RailCritical" : "RailSignal");
            readoutLines.Children.Clear();
            readoutLines.Children.Add(Text("Caps", "Drive " + brain.Drive, "RailInk"));
            TextBlock value = Text("Caps", Format.Size(free) + " free", "RailInk");
            value.Margin = new Thickness(0, 6, 0, 0);
            readoutLines.Children.Add(value);
            if (size > 0)
            {
                TextBlock share = Text("Caps", (int)(100.0 * free / size) + "% of " + (size >> 30) + " GB", "RailInk2");
                share.Margin = new Thickness(0, 6, 0, 0);
                readoutLines.Children.Add(share);
            }
            readout.ToolTip = brain.Drive + " has " + Format.Size(free) + " free of " + Format.Size(size);
        }

        // ---------------------------------------------------------------- page

        void Show(Screen next)
        {
            screen = next;
            openRow = null;
            page.ScrollToTop();
            eyebrow.Text = "DRIVE " + brain.Drive;
            heading.Text = next.Title;
            lead.Text = string.Format(next.Lead, brain.Drive);
            Draw();
        }

        void Draw()
        {
            rows.Clear();
            tracks.Clear();
            cards.Children.Clear();
            heroValue = null;
            weeklyTick = null;
            measure.Visibility = screen.Id == "Big" || screen.Id == "Agents" ? Visibility.Visible : Visibility.Collapsed;
            Labelled(measure, "Rescan", (screen.Id == "Big" ? big == null : agents == null) ? "Measure" : "Measure Again");

            if (screen.Id == "Big") DrawBig();
            else if (screen.Id == "Agents") DrawAgents();
            else if (picture == null)
            {
                if (busy) DrawEmpty("Looking At " + brain.Drive, "This takes a few seconds, and longer when the caches are large.");
            }
            else
            {
                if (screen.Group == null) DrawHero();
                foreach (Screen s in screens)
                    if (s.Group != null && (screen.Group == null || screen == s)) DrawGroup(s);
                if (screen.Group == null && picture.AlreadyClean > 0)
                {
                    TextBlock rest = Text("Small", picture.AlreadyClean + (picture.AlreadyClean == 1
                        ? " other known cache is already empty." : " other known caches are already empty."), "Ink3");
                    rest.Margin = new Thickness(16, 0, 0, 0);
                    cards.Children.Add(rest);
                }
            }
            UpdateTotals();
            FitTracks();
            FadeIn(cards);
        }

        static void FadeIn(UIElement element)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = Look.Moves ? 0 : 1;
            Look.Glide(element, OpacityProperty, 1, 260, false);
        }

        void DrawEmpty(string title, string line)
        {
            StackPanel body = AddCard(cards);
            body.Margin = new Thickness(0, 40, 0, 40);
            Grid rings = new Grid();
            string[] colors = { "Nested", "Ground", "Signal" };
            double[] sizes = { 56, 32, 8 };
            for (int i = 0; i < 3; i++)
            {
                Ellipse ring = new Ellipse();
                ring.Width = ring.Height = sizes[i];
                ring.SetResourceReference(Shape.FillProperty, colors[i]);
                rings.Children.Add(ring);
            }
            body.Children.Add(rings);
            TextBlock name = Text("CardTitle", title, null), words = Text("Small", line, "Ink2");
            name.HorizontalAlignment = words.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 16, 0, 0);
            words.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(name);
            body.Children.Add(words);
        }

        // The first card: how much one click gives back, and how everything found divides.
        void DrawHero()
        {
            StackPanel body = AddCard(cards);
            body.Children.Add(Text("Caps", "Ready to clear", "Ink2"));
            heroValue = Text("Numeral", "", null);
            heroUnit = Text("CardTitle", "", null);
            heroUnit.VerticalAlignment = VerticalAlignment.Bottom;
            heroUnit.Margin = new Thickness(7, 0, 0, 3);
            StackPanel number = Across(heroValue, heroUnit);
            number.Margin = new Thickness(0, 5, 0, 0);
            body.Children.Add(number);
            heroLine = Text("Body", "", "Ink2");
            heroLine.Margin = new Thickness(0, 3, 0, 14);
            body.Children.Add(heroLine);

            State[] states = { State.Ready, State.YourCall, State.InUse, State.Refused, State.Report };
            string[] names = { "safe to clear", "your call", "in use", "held back", "never touched" };
            Grid whole = new Grid();
            whole.Height = 12;
            WrapPanel legend = new WrapPanel();
            legend.Margin = new Thickness(0, 10, 0, 0);
            for (int i = 0; i < states.Length; i++)
            {
                long bytes = 0;
                foreach (Row row in picture.Rows) if (row.State == states[i]) bytes += row.Bytes;
                if (bytes == 0) continue;
                ColumnDefinition column = new ColumnDefinition();
                column.Width = new GridLength(bytes, GridUnitType.Star);
                column.MinWidth = 5;
                whole.ColumnDefinitions.Add(column);
                Border part = Surface(Mark(states[i]), 3);
                part.Margin = new Thickness(0, 0, 2, 0);
                whole.Children.Add(At(part, whole.ColumnDefinitions.Count - 1));

                Border key = Surface(Mark(states[i]), 3);
                key.Width = key.Height = 10;
                key.Margin = new Thickness(0, 0, 7, 0);
                StackPanel entry = Across(key, Text("Small", Format.Size(bytes) + " " + names[i], null));
                entry.Margin = new Thickness(0, 0, 20, 4);
                legend.Children.Add(entry);
            }
            body.Children.Add(whole);
            body.Children.Add(legend);

            foreach (string advice in brain.Advice(picture))
            {
                Grid line = Columns("Auto", "*");
                line.Margin = new Thickness(0, 8, 0, 0);
                Glyph mark = new Glyph("Alert", 14);
                mark.VerticalAlignment = VerticalAlignment.Top;
                mark.Margin = new Thickness(0, 2, 8, 0);
                mark.SetResourceReference(Glyph.ForegroundProperty, "Warn");
                TextBlock words = Text("Small", advice, "Ink2");
                words.TextWrapping = TextWrapping.Wrap;
                line.Children.Add(mark);
                line.Children.Add(At(words, 1));
                body.Children.Add(line);
            }
        }

        void DrawGroup(Screen s)
        {
            List<Row> list = new List<Row>();
            foreach (Row row in picture.Rows) if (row.Group == s.Group) list.Add(row);
            if (list.Count == 0)
            {
                if (screen == s) DrawEmpty("Nothing Here", "No row of this kind takes space worth showing.");
                return;
            }

            StackPanel body = AddCard(cards);
            Grid head = Columns("*", "Auto");
            head.Margin = new Thickness(0, 0, 0, 8);
            head.MinHeight = 20;
            TextBlock count = Text("Caps", list.Count.ToString(), null);
            count.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(Across(Text("Caps", s.Title, "Ink2"), count));
            if (s.Group == Catalog.Temp) head.Children.Add(At(KeepTabs(), 1));
            else
            {
                long bytes = 0;
                foreach (Row row in list) bytes += row.Bytes;
                head.Children.Add(At(Text("Small", Format.Size(bytes), "Ink2"), 1));
            }
            body.Children.Add(head);

            // Protected rows have their own scale: one page file would flatten every other bar.
            long largest = 1;
            foreach (Row row in picture.Rows)
                if ((row.State == State.Report) == (s.Group == Catalog.Untouched) && row.Bytes > largest) largest = row.Bytes;
            foreach (Row row in list) body.Children.Add(DrawRow(row, largest));

            if (s.Group == Catalog.Temp)
            {
                TextBlock kept = Text("Small", KeptWords(), "Ink3");
                kept.TextWrapping = TextWrapping.Wrap;
                kept.Margin = new Thickness(12, 10, 12, 0);
                body.Children.Add(kept);
            }
        }

        FrameworkElement KeepTabs()
        {
            Border track = Surface("Nested", 20);
            track.Padding = new Thickness(4);
            Grid inside = new Grid();
            Border pill = Surface("Inverse", 16);
            pill.HorizontalAlignment = HorizontalAlignment.Left;
            StackPanel buttons = Across();
            inside.Children.Add(pill);
            inside.Children.Add(buttons);
            track.Child = inside;
            SlidingPill slider = new SlidingPill(inside, pill, false);
            for (int i = 0; i < KeepChoices.Length; i++)
            {
                int choice = i;
                RadioButton button = new RadioButton();
                button.Style = (Style)FindResource("Tab");
                button.GroupName = "keep";
                button.Content = Text("Caps", KeepShort[i], null);
                button.ToolTip = "Keep anything in Temp that was touched in the last " + KeepLabels[i];
                AutomationProperties.SetName(button, "Keep the last " + KeepLabels[i]);
                button.IsChecked = i == keep;
                if (i == keep) slider.MoveTo(button);
                button.Checked += delegate
                {
                    slider.MoveTo(button);
                    if (choice == keep) return;
                    keep = choice;
                    StartLook();
                };
                buttons.Children.Add(button);
            }
            TextBlock label = Text("Caps", "Keep the last", "Ink2");
            label.Margin = new Thickness(0, 0, 10, 0);
            return Across(label, track);
        }

        string KeptWords()
        {
            ScanResult temp = picture.Temp;
            int recent = temp.Count(Verdict.KeptRecent), used = temp.Count(Verdict.KeptInUse), git = temp.Count(Verdict.KeptGitWork);
            string text = "Temp holds " + Format.Size(temp.TotalBytes()) + ". Staying: " + recent + (recent == 1 ? " item" : " items") +
                          " touched in the last " + KeepLabels[keep] + " (" + Format.Size(temp.Bytes(Verdict.KeptRecent)) + ")";
            if (used > 0) text += ", " + used + " used by a running program";
            if (git == 0) return text + ".";
            List<string> names = new List<string>();
            foreach (Item it in temp.Items) if (it.Verdict == Verdict.KeptGitWork) names.Add(it.Name);
            if (names.Count > 3) names.RemoveRange(3, names.Count - 3);
            return text + ", " + git + " holding git commits that are on no remote: " + string.Join(", ", names.ToArray()) + (git > 3 ? " and more." : ".");
        }

        // ---------------------------------------------------------------- rows

        Border DrawRow(Row row, long largest)
        {
            RowView view = new RowView();
            view.Row = row;
            Border root = new Border();
            root.Style = (Style)FindResource("Row");
            root.Margin = new Thickness(0, 1, 0, 1);
            view.Root = root;

            Grid line = Columns(44, "*");
            if (row.CanClean)
            {
                CheckBox tick = new CheckBox();
                tick.Style = (Style)FindResource("Tick");
                tick.HorizontalAlignment = HorizontalAlignment.Left;
                tick.Margin = new Thickness(12, 0, 0, 0);
                tick.VerticalAlignment = VerticalAlignment.Center;
                tick.IsChecked = brain.Memory.Ticked(row);
                AutomationProperties.SetName(tick, "Clear " + row.Title);
                // Not Click: a screen reader ticks a box without clicking it.
                RoutedEventHandler ticked = delegate
                {
                    brain.Memory.SetTicked(row, tick.IsChecked == true);
                    UpdateTotals();
                };
                tick.Checked += ticked;
                tick.Unchecked += ticked;
                line.Children.Add(tick);
            }

            bool empty = row.CanClean && row.Bytes == 0 && row.Items == 0;
            Grid facts = Columns("*", "Auto", 88, 176, 28);
            facts.Margin = new Thickness(0, 8, 4, 8);
            facts.MinHeight = 28;
            StackPanel words = new StackPanel();
            TextBlock name = Text("Strong", row.Title, row.CanClean && !empty ? null : "Ink2");
            TextBlock about = Text("Small", row.Why.Length > 0 ? row.Why : row.About, "Ink3");
            name.TextTrimming = about.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(name);
            words.Children.Add(about);
            words.VerticalAlignment = VerticalAlignment.Center;
            view.About = about;
            facts.Children.Add(words);
            FrameworkElement track = Track((double)row.Bytes / largest, Mark(row.State), 120);
            track.Margin = new Thickness(20, 0, 0, 0);
            track.Opacity = empty ? 0 : 1;
            tracks.Add(track);
            facts.Children.Add(At(track, 1));
            TextBlock size = Text("Size", empty ? "" : Format.Size(row.Bytes), row.CanClean ? null : "Ink2");
            size.HorizontalAlignment = HorizontalAlignment.Right;
            facts.Children.Add(At(size, 2));
            facts.Children.Add(At(Verdictify(row), 3));
            view.Chevron = new Glyph("Down", 16);
            view.Chevron.HorizontalAlignment = HorizontalAlignment.Right;
            view.Chevron.RenderTransformOrigin = new Point(0.5, 0.5);
            view.Chevron.RenderTransform = new RotateTransform();
            view.Chevron.SetResourceReference(Glyph.ForegroundProperty, "Ink3");
            facts.Children.Add(At(view.Chevron, 4));

            ToggleButton button = new ToggleButton();
            button.Style = (Style)FindResource("RowToggle");
            button.Content = facts;
            AutomationProperties.SetName(button, row.Title + ", " + Format.Size(row.Bytes) + ", " + row.Status);
            button.Checked += delegate { if (openRow != row.Id) Open(row.Id); };
            button.Unchecked += delegate { if (openRow == row.Id) Open(null); };
            view.Head = button;
            line.Children.Add(At(button, 1));

            Border details = new Border();
            details.ClipToBounds = true;
            details.Visibility = Visibility.Collapsed;
            view.Details = details;

            StackPanel stack = new StackPanel();
            stack.Children.Add(line);
            stack.Children.Add(details);
            root.Child = stack;
            rows.Add(view);
            return root;
        }

        Border Verdictify(Row row)
        {
            if (row.Group == Catalog.Agents) return Chip(null, row.Status, "Ground", row.Status.StartsWith("Up", StringComparison.Ordinal) ? "ForecastInk" : "Ink2");
            switch (row.State)
            {
                case State.Ready: return row.Bytes == 0 && row.Items == 0 ? Chip(null, row.Status, "Ground", "Ink3") : Chip("Check", row.Status, "Ground", "Ink2");
                case State.YourCall: return Chip("Eye", row.Status, "Peach", "OnTint");
                case State.InUse: return Chip("Clock", row.Status, "Lilac", "OnTint");
                case State.Refused: return Chip("Link", row.Status, "Rose", "OnTint");
                default: return Chip("Lock", row.Status, "Ground", "Ink2");
            }
        }

        /// <summary>Opens the details of one row and closes the others.</summary>
        void Open(string id)
        {
            openRow = id;
            foreach (RowView view in rows)
            {
                bool open = view.Row.Id == id;
                view.Head.IsChecked = open;
                if (open == (view.Root.Tag != null)) continue;
                view.Root.Tag = open ? "open" : null;
                view.About.Visibility = open ? Visibility.Collapsed : Visibility.Visible;    // the details say it in full
                Look.Glide(view.Chevron.RenderTransform, RotateTransform.AngleProperty, open ? 180 : 0, 220, false);
                Border details = view.Details;
                if (open)
                {
                    details.Child = Details(view.Row);
                    details.Visibility = Visibility.Visible;
                    details.BeginAnimation(HeightProperty, null);
                    details.Measure(new Size(view.Root.ActualWidth, double.PositiveInfinity));
                    double height = details.DesiredSize.Height;
                    details.Height = 0;
                    Look.Glide(details, HeightProperty, height, 240, false, delegate
                    {
                        if (details.Child == null) return;
                        details.BeginAnimation(HeightProperty, null);
                        details.Height = double.NaN;    // from here on it follows its text
                    });
                }
                else
                {
                    details.Height = details.ActualHeight;
                    details.Child = null;
                    details.Visibility = Visibility.Collapsed;
                }
            }
        }

        FrameworkElement Details(Row row)
        {
            StackPanel body = new StackPanel();
            body.Margin = new Thickness(44, 2, 16, 14);
            Paragraph(body, row.Why, null);
            Paragraph(body, row.About, "Ink2");
            string since = brain.SinceCleaned(row);
            if (since != null) Paragraph(body, since, "Ink2");
            Paragraph(body, row.Past, "Ink2");
            if (row.Group == Catalog.Agents)
            {
                body.Children.Add(Paged(row.Paths.Count, ItemsPerPage, delegate(int i) { return AgentFolder(row.Paths[i], row.PathBytes[row.Paths[i]]); }));
                return body;
            }

            foreach (string path in row.Paths)
            {
                Grid line = Columns("*", "Auto");
                line.Margin = new Thickness(0, 8, 0, 0);
                TextBlock where = Text("Data", path, "Ink2");
                where.TextTrimming = TextTrimming.CharacterEllipsis;
                where.ToolTip = path;
                line.Children.Add(where);
                Button open = QuietButton("Folder", "Open Folder", "Ground");
                open.Height = 32;
                open.Margin = new Thickness(12, 0, 0, 0);
                string target = path;
                open.Click += delegate { OpenFolder(target); };
                line.Children.Add(At(open, 1));
                body.Children.Add(line);
            }

            if (row.TempCategory >= 0)
            {
                List<Item> items = new List<Item>();
                foreach (Item it in picture.Temp.Items)
                    if (row.TempCategory == Brain.EditedWork ? it.Verdict == Verdict.KeptEditedWork
                                                             : it.Verdict == Verdict.Delete && (int)it.Category == row.TempCategory) items.Add(it);
                items.Sort(delegate(Item a, Item b) { return b.Bytes.CompareTo(a.Bytes); });
                body.Children.Add(Paged(items.Count, ItemsPerPage, delegate(int i) { return ItemLine(items[i]); }));
            }
            return body;
        }

        void Paragraph(Panel into, string text, string color)
        {
            if (string.IsNullOrEmpty(text)) return;
            TextBlock words = Text("Small", text, color);
            words.TextWrapping = TextWrapping.Wrap;
            words.MaxWidth = 640;
            words.HorizontalAlignment = HorizontalAlignment.Left;
            words.Margin = new Thickness(0, 0, 0, 4);
            into.Children.Add(words);
        }

        FrameworkElement ItemLine(Item item)
        {
            Grid line = Columns(76, "Auto", "*");
            line.Height = 24;
            TextBlock size = Text("Small", Format.Size(item.Bytes), null);
            size.HorizontalAlignment = HorizontalAlignment.Right;
            line.Children.Add(size);
            TextBlock name = Text("Data", Format.Shorten(item.Name, 60), "Ink2");
            name.Margin = new Thickness(14, 0, 0, 0);
            name.ToolTip = item.FullPath;
            line.Children.Add(At(name, 1));
            if (item.Reason.Length > 0 && item.Reason != item.Name)
            {
                TextBlock edited = Text("Small", "edited: " + item.Reason, "Ink3");
                edited.Margin = new Thickness(14, 0, 0, 0);
                edited.TextTrimming = TextTrimming.CharacterEllipsis;
                line.Children.Add(At(edited, 2));
            }
            return line;
        }

        /// <summary>A long list, a page at a time. Every page is as tall as a full one, so the buttons hold still.</summary>
        FrameworkElement Paged(int count, int perPage, Func<int, FrameworkElement> draw)
        {
            StackPanel body = new StackPanel();
            body.Margin = new Thickness(0, 10, 0, 0);
            StackPanel list = new StackPanel();
            body.Children.Add(list);
            int pages = Math.Max(1, (count + perPage - 1) / perPage), at = 0;
            for (int i = 0; i < Math.Min(count, perPage); i++) list.Children.Add(draw(i));
            if (pages == 1) return body;

            TextBlock label = Text("Caps", "1 / " + pages, null);
            label.MinWidth = 52;
            label.TextAlignment = TextAlignment.Center;
            Button back = new Button(), next = new Button();
            back.Style = next.Style = (Style)FindResource("Round");
            back.Content = new Glyph("Left", 15);
            next.Content = new Glyph("Right", 15);
            back.IsEnabled = false;
            AutomationProperties.SetName(back, "Previous page");
            AutomationProperties.SetName(next, "Next page");
            Action<int> turn = delegate(int step)
            {
                list.MinHeight = list.ActualHeight;
                at += step;
                list.Children.Clear();
                for (int i = at * perPage; i < Math.Min(count, (at + 1) * perPage); i++) list.Children.Add(draw(i));
                label.Text = at + 1 + " / " + pages;
                back.IsEnabled = at > 0;
                next.IsEnabled = at < pages - 1;
                FitTracks();
            };
            back.Click += delegate { turn(-1); };
            next.Click += delegate { turn(1); };
            StackPanel foot = Across(back, label, next);
            foot.HorizontalAlignment = HorizontalAlignment.Right;
            foot.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(foot);
            return body;
        }

        static void OpenFolder(string path)
        {
            string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            try { System.Diagnostics.Process.Start(explorer, Directory.Exists(path) ? "\"" + path + "\"" : "/select,\"" + path + "\""); }
            catch { }
        }

        // -------------------------------------------------------------- totals

        long FreeBytes()
        {
            try { return new DriveInfo(brain.Drive + "\\").AvailableFreeSpace; }
            catch { return 0; }
        }

        long DriveBytes()
        {
            try { return new DriveInfo(brain.Drive + "\\").TotalSize; }
            catch { return 0; }
        }

        List<string> TickedIds(out long bytes)
        {
            bytes = 0;
            List<string> ids = new List<string>();
            if (picture == null) return ids;
            foreach (Row row in picture.Rows)
            {
                if (!row.CanClean || !brain.Memory.Ticked(row) || row.Bytes == 0 && row.Items == 0) continue;
                ids.Add(row.Id);
                bytes += row.Bytes;
            }
            return ids;
        }

        // Rows on another drive give nothing back here.
        long Returning(List<string> ids)
        {
            long bytes = 0;
            foreach (Row row in picture.Rows)
                if (ids.Contains(row.Id) && row.Paths.Count > 0 && row.Paths[0].StartsWith(brain.Drive, StringComparison.OrdinalIgnoreCase))
                    bytes += row.Bytes;
            return bytes;
        }

        void UpdateTotals()
        {
            long bytes;
            List<string> ids = TickedIds(out bytes);
            long free = FreeBytes(), back = picture == null ? 0 : Returning(ids);
            if (heroValue != null)
            {
                string[] parts = Format.Size(bytes).Split(' ');
                heroValue.Text = parts[0];
                heroUnit.Text = parts[1] == "bytes" ? "Bytes" : parts[1];
                heroLine.Text = ids.Count == 0 ? "None of the ticked rows holds anything to clear."
                    : "In " + ids.Count + (ids.Count == 1 ? " row. " : " rows. ") + brain.Drive + " would go from " + Format.Size(free) +
                      " free to about " + Format.Size(free + back) + ".";
            }
            if (busy) return;

            strip.Total = DriveBytes();
            strip.SetValue(DriveStrip.LookedProperty, -1.0);
            Look.Glide(strip, DriveStrip.FreeProperty, free, 300, false);
            Look.Glide(strip, DriveStrip.ReturningProperty, back, 300, false);
            momentValue.Text = Format.Size(free) + " free";
            momentLine.Text = back > 0 ? Format.Size(free + back).ToUpperInvariant() + " AFTER" : "";
            momentLine.SetResourceReference(TextBlock.ForegroundProperty, "ForecastInk");
            AutomationProperties.SetName(strip, brain.Drive + " has " + Format.Size(free) + " free, " + Format.Size(free + back) + " after cleaning");
            go.IsEnabled = ids.Count > 0;
            Labelled(go, "Clean", ids.Count == 0 ? "Nothing To Clean" : bytes == 0 ? "Clean Empty Items" : "Clean " + Format.Size(bytes));
            DrawReadout();
        }

        void UpdateNav()
        {
            foreach (Screen s in screens)
            {
                if (s.Group == null) continue;
                long bytes = 0;
                foreach (Row row in picture.Rows) if (row.Group == s.Group) bytes += row.Bytes;
                s.Side.Text = ShortSize(bytes);
                if (s.Id == "Windows") s.Button.Visibility = bytes > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        static string ShortSize(long bytes)
        {
            return bytes < 1 << 20 ? "" : bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0") + " GB" : (bytes >> 20) + " MB";
        }

        // ---------------------------------------------------------------- work

        // The bar is drawn before the work starts on its own thread, so the last run's numbers have to go first.
        void Begin(int phase, long planned, bool canStop)
        {
            brain.Progress.CancelRequested = false;
            brain.Progress.Start(phase);
            Interlocked.Exchange(ref brain.Progress.PlannedBytes, planned);
            SetBusy(true, canStop);
        }

        void SetBusy(bool isBusy, bool canStop)
        {
            busy = isBusy;
            stoppable = isBusy && canStop;
            rescan.IsEnabled = measure.IsEnabled = cards.IsEnabled = !isBusy;
            Look.Glide(sheet, OpacityProperty, isBusy && picture != null ? 0.6 : 1, 200, false);
            dot.BeginAnimation(OpacityProperty, null);
            if (isBusy)
            {
                go.IsEnabled = canStop;
                Labelled(go, canStop ? "Stop" : "Rescan", canStop ? "Stop" : "Looking");
                momentLine.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
                strip.Total = DriveBytes();
                Look.Glide(strip, DriveStrip.FreeProperty, FreeBytes(), 0, false);
                timer.Start();
                if (Look.Moves)
                {
                    DoubleAnimation pulse = new DoubleAnimation(1, 0.25, new Duration(TimeSpan.FromMilliseconds(700)));
                    pulse.AutoReverse = true;
                    pulse.RepeatBehavior = RepeatBehavior.Forever;
                    dot.BeginAnimation(OpacityProperty, pulse);
                }
                Tick();
            }
            else timer.Stop();
        }

        void Tick()
        {
            if (!busy) return;
            Progress p = brain.Progress;
            momentLine.Text = (p.Current ?? "").ToUpperInvariant();
            if (p.Phase == 2)
            {
                long planned = Interlocked.Read(ref p.PlannedBytes), done = Interlocked.Read(ref p.BytesDone);
                momentValue.Text = p.CancelRequested ? "Stopping" : "Cleared " + Format.Size(done);
                strip.SetValue(DriveStrip.LookedProperty, -1.0);
                Look.Glide(strip, DriveStrip.FreeProperty, freeBefore + done, 120, false);
                Look.Glide(strip, DriveStrip.ReturningProperty, Math.Max(0, planned - done), 120, false);
            }
            else
            {
                int total = p.Total, done = p.Done;
                momentValue.Text = total == 0 ? "Looking" : "Looking at " + done + " of " + total;
                strip.SetValue(DriveStrip.LookedProperty, total == 0 ? 0.0 : Math.Min(1.0, (double)done / total));
            }
        }

        async void StartLook()
        {
            if (busy) return;
            Begin(1, 0, false);
            if (picture == null) Draw();
            int hours = KeepChoices[keep];
            Picture result = null;
            string error = null;
            try { result = await Task.Run(() => brain.Look(hours)); }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            if (closed) return;

            if (result != null) picture = result;
            SetBusy(false, false);
            if (error != null) Tell("Rose", "Alert", "The Look Failed", error);
            if (picture != null) UpdateNav();
            string open = openRow;
            Draw();
            if (open != null) Open(open);
            if (screen.Id == "Agents" && agents == null && error == null) StartAgents();    // picked during the look
        }

        async void StartMeasure()
        {
            if (busy || picture == null) return;
            Picture current = picture;
            Begin(1, 0, true);
            if (big == null) Draw();
            List<BigFolder> found = null;
            string error = null;
            try { found = await Task.Run(() => brain.LookAround(current)); }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            if (closed) return;

            bool stopped = brain.Progress.CancelRequested;
            SetBusy(false, false);
            if (found == null) Tell("Rose", "Alert", "Measuring Failed", error);
            else
            {
                big = new List<BigLine>();
                foreach (BigFolder folder in found)
                {
                    BigLine line = new BigLine();
                    line.Path = folder.Path;
                    line.Bytes = folder.Bytes;
                    Memory.Fact? last = brain.Memory.Seen(folder.Path);
                    long grown = last.HasValue ? folder.Bytes - last.Value.Bytes : 0;
                    line.Grew = grown >= 100L * 1024 * 1024;
                    line.Note = folder.Known > 0 ? Format.Size(folder.Known) + " of it is listed here" : "";
                    if (line.Grew)
                        line.Note = "Up " + Format.Size(grown) + " since " + last.Value.Utc.ToLocalTime().ToString("d MMM") +
                                    (line.Note.Length > 0 ? ", and " + line.Note : "");
                    big.Add(line);
                    if (!stopped) brain.Memory.SetSeen(folder.Path, folder.Bytes);
                }
                brain.Memory.Save();
                bigNote = stopped ? "Stopped early, so folders are missing." : "Folders under 500 MB are left out.";
            }
            Draw();
        }

        void DrawBig()
        {
            if (big == null)
            {
                DrawEmpty(busy ? "Measuring " + brain.Drive : "Not Measured Yet",
                    busy ? "This reads the size of every folder and changes nothing. It takes up to a minute."
                         : "Measure to see which folders take the most space.");
                return;
            }
            StackPanel body = AddCard(cards);
            Grid head = Columns("*", "Auto");
            head.Margin = new Thickness(0, 0, 0, 8);
            TextBlock count = Text("Caps", big.Count.ToString(), null);
            count.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(Across(Text("Caps", "Folders", "Ink2"), count));
            head.Children.Add(At(Text("Small", bigNote, "Ink2"), 1));
            body.Children.Add(head);
            body.Children.Add(Paged(big.Count, FoldersPerPage, delegate(int i) { return DrawFolder(big[i], big[0].Bytes); }));
        }

        // -------------------------------------------------------------- agents

        async void StartAgents()
        {
            if (busy) return;
            Begin(1, 0, true);
            if (agents == null) Draw();
            List<Agent> found = null;
            string error = null;
            try { found = await Task.Run(() => brain.MeasureAgents()); }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            if (closed) return;

            bool stopped = brain.Progress.CancelRequested;
            SetBusy(false, false);
            if (found == null) Tell("Rose", "Alert", "Measuring Failed", error);
            else
            {
                // Half a measurement would look like a drop, so it is neither compared nor kept.
                agentNote = stopped ? "Stopped early, so these sizes are too low. They were not kept."
                    : brain.RecordAgents(found) ? null : "The past sizes could not be read or saved, so this reading was not kept. They are in " + brain.AgentHistory + ".";
                agents = found;
                long all = 0;
                foreach (Agent agent in agents) all += agent.Bytes;
                foreach (Screen s in screens) if (s.Id == "Agents") s.Side.Text = ShortSize(all);
            }
            openRow = null;
            Draw();
            if (picture == null) StartLook();
        }

        void DrawAgents()
        {
            if (agents == null)
            {
                DrawEmpty(busy ? "Measuring Your Agents" : "Not Measured Yet",
                    busy ? "This reads the size of every folder they keep and changes nothing."
                         : "Measure to see how much each coding agent keeps on this PC.");
                return;
            }

            long all = 0, change = 0;
            Reading since = null;
            List<Row> list = new List<Row>();
            foreach (Agent agent in agents)
            {
                all += agent.Bytes;
                if (agent.Since != null)
                {
                    change += agent.Change;
                    if (since == null || agent.Since.Utc < since.Utc) since = agent.Since;
                }
                if (agent.Bytes > 0 || agent.Since != null && agent.Since.Bytes > 0) list.Add(AgentRow(agent));
            }

            StackPanel body = AddCard(cards);
            body.Children.Add(Text("Caps", "All agents together", "Ink2"));
            string[] parts = Format.Size(all).Split(' ');
            TextBlock unit = Text("CardTitle", parts[1] == "bytes" ? "Bytes" : parts[1], null);
            unit.VerticalAlignment = VerticalAlignment.Bottom;
            unit.Margin = new Thickness(7, 0, 0, 3);
            StackPanel number = Across(Text("Numeral", parts[0], null), unit);
            number.Margin = new Thickness(0, 5, 0, 0);
            body.Children.Add(number);
            TextBlock line = Text("Body", agentNote ?? (since == null
                ? "This is the first reading. The next one, from tomorrow on, shows what grew."
                : ChangeWords(change) + " since " + Day(since) + "."), "Ink2");
            line.Margin = new Thickness(0, 3, 0, 14);
            line.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(line);
            body.Children.Add(WeeklySwitch());

            if (list.Count == 0)
            {
                DrawEmpty("No Agents Found", "None of the coding agents this app knows keeps anything here.");
                return;
            }
            body = AddCard(cards);
            TextBlock count = Text("Caps", list.Count.ToString(), null);
            count.Margin = new Thickness(8, 0, 0, 0);
            StackPanel head = Across(Text("Caps", "Agents", "Ink2"), count);
            head.Margin = new Thickness(0, 0, 0, 8);
            body.Children.Add(head);
            foreach (Row row in list) body.Children.Add(DrawRow(row, Math.Max(1, agents[0].Bytes)));
        }

        static string Day(Reading reading)
        {
            return reading.Utc.ToLocalTime().ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        }

        static string ChangeWords(long change)
        {
            // A few files always move. Less than this is not worth a word.
            return Math.Abs(change) < 1 << 20 ? "No change" : (change > 0 ? "Up " : "Down ") + Format.Size(Math.Abs(change));
        }

        Row AgentRow(Agent agent)
        {
            Row row = new Row();
            row.Id = "agent-" + agent.Id;
            row.Group = Catalog.Agents;
            row.State = State.Report;
            row.Title = agent.Name;
            row.Bytes = agent.Bytes;
            foreach (KeyValuePair<string, long> part in agent.Paths)
                if (part.Value > 0) { row.Paths.Add(part.Key); row.PathBytes[part.Key] = part.Value; }
            row.Paths.Sort(delegate(string a, string b) { return row.PathBytes[b].CompareTo(row.PathBytes[a]); });

            row.Status = agent.Since != null ? ChangeWords(agent.Change) : agentNote == null ? "First reading" : "Not compared";
            row.About = row.Paths.Count == 0 ? "Nothing is left of it."
                : (row.Paths.Count == 1 ? "All of it in " : "Most of it in ") + System.IO.Path.GetFileName(row.Paths[0]) + ".";
            if (agent.Since != null) row.About = "Since " + Day(agent.Since) + ". " + row.About;
            if (agent.Weeks.Count > 0)
            {
                List<string> weeks = new List<string>();
                foreach (Reading week in agent.Weeks) weeks.Add(Day(week) + ": " + Format.Size(week.Bytes));
                row.Past = "Week by week, newest first. " + string.Join(", ", weeks.ToArray()) + ".";
            }
            return row;
        }

        FrameworkElement AgentFolder(string path, long bytes)
        {
            Grid line = Columns(76, "*", "Auto");
            line.Height = 40;
            TextBlock size = Text("Small", Format.Size(bytes), null);
            size.HorizontalAlignment = HorizontalAlignment.Right;
            size.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(size);
            TextBlock where = Text("Data", path, "Ink2");
            where.Margin = new Thickness(14, 0, 12, 0);
            where.VerticalAlignment = VerticalAlignment.Center;
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            where.ToolTip = path;
            line.Children.Add(At(where, 1));
            Button open = QuietButton("Folder", "Open Folder", "Ground");
            open.Height = 32;
            open.Click += delegate { OpenFolder(path); };
            line.Children.Add(At(open, 2));
            return line;
        }

        // Windows holds the answer, so the tick waits for it instead of remembering its own.
        FrameworkElement WeeklySwitch()
        {
            CheckBox tick = new CheckBox();
            tick.Style = (Style)FindResource("Tick");
            tick.VerticalAlignment = VerticalAlignment.Center;
            tick.Margin = new Thickness(1, 0, 11, 0);
            tick.IsEnabled = false;
            AutomationProperties.SetName(tick, "Open this report every Monday at 10:00");
            StackPanel words = new StackPanel();
            words.Children.Add(Text("Strong", "Open this report every Monday at 10:00", null));
            TextBlock how = Text("Small", "Windows opens the app for it, or as soon as the PC is on again. Nothing keeps running in between.", "Ink3");
            how.TextWrapping = TextWrapping.Wrap;
            words.Children.Add(how);
            Grid line = Columns("Auto", "*");
            line.Children.Add(tick);
            line.Children.Add(At(words, 1));
            weeklyTick = tick;
            ReadSchedule(tick, null);
            return line;
        }

        async void ReadSchedule(CheckBox tick, bool? wanted)
        {
            tick.IsEnabled = false;
            string error = null;
            bool on = false;
            await Task.Run(() =>
            {
                try
                {
                    if (wanted == true) Schedule.TurnOn();
                    if (wanted == false) Schedule.TurnOff();
                }
                catch (Exception ex) { error = ex.GetBaseException().Message; }
                on = Schedule.IsOn();
            });
            if (closed) return;
            if (error != null) Tell("Rose", "Alert", "The Weekly Report Was Not Changed", error);
            if (tick != weeklyTick) return;     // the page was drawn again
            tick.Checked -= OnWeekly;
            tick.Unchecked -= OnWeekly;
            tick.IsChecked = on;
            tick.Checked += OnWeekly;
            tick.Unchecked += OnWeekly;
            tick.IsEnabled = true;
        }

        void OnWeekly(object sender, RoutedEventArgs e)
        {
            CheckBox tick = (CheckBox)sender;
            ReadSchedule(tick, tick.IsChecked == true);
        }

        FrameworkElement DrawFolder(BigLine folder, long largest)
        {
            Border root = new Border();
            root.Style = (Style)FindResource("Row");
            Button button = new Button();
            button.Style = (Style)FindResource("RowHead");
            Grid facts = Columns("*", "Auto", 88, 40);
            facts.Margin = new Thickness(12, 0, 4, 0);
            facts.Height = 50;
            StackPanel words = new StackPanel();
            words.VerticalAlignment = VerticalAlignment.Center;
            TextBlock note = Text("Small", folder.Note, folder.Grew ? "ForecastInk" : "Ink3");
            note.Margin = new Thickness(10, 0, 0, 0);
            words.Children.Add(Across(Text("Strong", System.IO.Path.GetFileName(folder.Path), null), note));
            TextBlock where = Text("Data", System.IO.Path.GetDirectoryName(folder.Path), "Ink3");
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(where);
            facts.Children.Add(words);
            FrameworkElement track = Track((double)folder.Bytes / largest, folder.Grew ? "Forecast" : "Ink3", 200);
            track.Margin = new Thickness(20, 0, 0, 0);
            tracks.Add(track);
            facts.Children.Add(At(track, 1));
            TextBlock size = Text("Size", Format.Size(folder.Bytes), null);
            size.HorizontalAlignment = HorizontalAlignment.Right;
            facts.Children.Add(At(size, 2));
            Glyph mark = new Glyph("Folder", 16);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.SetResourceReference(Glyph.ForegroundProperty, "Ink3");
            facts.Children.Add(At(mark, 3));
            button.Content = facts;
            button.ToolTip = "Open " + folder.Path;
            AutomationProperties.SetName(button, folder.Path + ", " + Format.Size(folder.Bytes));
            button.Click += delegate { OpenFolder(folder.Path); };
            root.Child = button;
            return root;
        }

        async void OnGo()
        {
            if (busy)
            {
                if (!stoppable) return;
                brain.Progress.CancelRequested = true;
                go.IsEnabled = false;
                return;
            }
            long bytes;
            Picture current = picture;
            List<string> ids = TickedIds(out bytes);
            if (ids.Count == 0) return;

            notice.Content = null;
            freeBefore = FreeBytes();
            Begin(current.IsStale ? 1 : 2, bytes, true);
            CleanResult result = null;
            string error = null;
            try { result = await Task.Run(() => brain.Clean(current, ids)); }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            if (closed) return;

            SetBusy(false, false);
            if (result == null) Tell("Rose", "Alert", "Cleaning Failed", error);
            else
            {
                List<string> lines = new List<string>();
                lines.Add(brain.Drive + " now has " + Format.Size(FreeBytes()) + " free.");
                foreach (Row row in current.Rows)
                    if (row.Outcome != null) lines.Add(row.Title + ": " + row.Outcome.TrimEnd('.') + ".");
                Tell(result.Cancelled ? "Peach" : "Lime", result.Cancelled ? "Alert" : "Check",
                    (result.Cancelled ? "Stopped After Clearing " : "Cleared ") + Format.Size(result.BytesFreed), lines.ToArray());
                page.ScrollToTop();
            }
            StartLook();
        }

        /// <summary>A tinted card above the page. It stays until it is closed or the next clean starts.</summary>
        void Tell(string tint, string icon, string title, params string[] lines)
        {
            Border card = Surface(tint, 20);
            card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "OnTint");
            card.Padding = new Thickness(16, 14, 14, 14);
            card.Margin = new Thickness(0, 0, 0, 16);
            Grid line = Columns("Auto", "*", "Auto");
            Glyph mark = new Glyph(icon, 18);
            mark.VerticalAlignment = VerticalAlignment.Top;
            mark.Margin = new Thickness(0, 1, 12, 0);
            line.Children.Add(mark);
            StackPanel words = new StackPanel();
            words.Children.Add(Text("CardTitle", title, null));
            foreach (string text in lines)
            {
                TextBlock said = Text("Small", text, null);
                said.TextWrapping = TextWrapping.Wrap;
                said.Margin = new Thickness(0, 3, 0, 0);
                words.Children.Add(said);
            }
            line.Children.Add(At(words, 1));
            Button close = new Button();
            close.Style = (Style)FindResource("Round");
            close.Background = Brushes.Transparent;
            close.SetResourceReference(ForegroundProperty, "OnTint");
            close.VerticalAlignment = VerticalAlignment.Top;
            close.Content = new Glyph("Close", 16);
            close.Click += delegate { notice.Content = null; };
            AutomationProperties.SetName(close, "Close message");
            line.Children.Add(At(close, 2));
            card.Child = line;
            notice.Content = card;
            FadeIn(card);
        }
    }
}
