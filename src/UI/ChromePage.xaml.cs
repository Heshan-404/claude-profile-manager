using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>Pick the browser profile in which each Claude profile may work.</summary>
    public partial class ChromePage : UserControl
    {
        private readonly Dictionary<Profile, Button> pickers = new Dictionary<Profile, Button>();
        private ProfileStore store;
        private List<Browser> browsers; // null until they are read
        private bool reading;
        private int ticks;
        private string shown; // what the pickers show now, so they are only drawn again when something changed
        private string message; // what just happened; stays until something else is picked
        private bool messageIsBad, nodeMissing, justOn; // justOn: chats that are open now do not have it yet
        private Profile lastPicked; // its browser profile can be used for all others with one click
        private string groupFor; // the browser profile that the steps for a tab group are shown for
        private readonly DispatcherTimer copied = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        internal event Action Back;
        /// <summary>Work that has to reach its end even when the window is closed meanwhile; true when all of it went well.</summary>
        internal event Action Began;
        internal event Action<bool> Ended;
        /// <summary>It shows more or less now and would like the window to be this high.</summary>
        internal event Action<double> Resized;
        /// <summary>It is getting things ready. The page stays until that is done.</summary>
        internal bool Working { get; private set; }

        public ChromePage()
        {
            InitializeComponent();
            Intro.Text = "Claude Code can work in your own " + MyChrome.Names() + ", signed in as you. It sees only the tabs it opens itself.";
            EmptyText.Text = "Install " + MyChrome.Names() + " and open it once. Its profiles then appear here.";
            FolderText.Text = MyChrome.ExtensionFolder;
            FolderText.ToolTip = MyChrome.ExtensionFolder;
            copied.Tick += (s, e) => { copied.Stop(); CopyButton.Content = CopyExtensions.Content = CopyFolder.Content = "Copy"; };
        }

        /// <summary>High enough for the steps that let Claude into a browser.</summary>
        internal static double HeightFor(int profiles) { return 356 + 46 * profiles; }

        internal void Open(ProfileStore profiles, ClaudeInstall claude)
        {
            store = profiles;
            message = shown = groupFor = null;
            lastPicked = null;
            nodeMissing = justOn = false;
            Picks.Children.Clear();
            pickers.Clear();
            foreach (Profile p in store.Profiles) Picks.Children.Add(Row(p, claude));
            Body.ScrollToTop();
            ShowTexts();
            Read();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => pickers[store.Profiles[0]].Focus()));
        }

        /// <summary>Called every second while the page is shown, so it notices by itself what the user does in the browser.</summary>
        internal void Tick() { if (ticks++ % 2 == 1) Read(); }

        private async void Read()
        {
            if (reading || Working) return;
            reading = true;
            List<Browser> s;
            List<string> picked = store.Profiles.Select(p => p.Chrome).Where(c => c != null).ToList();
            try { s = await Task.Run(() => MyChrome.Look(picked)); }
            finally { reading = false; }
            if (Working) return;
            browsers = s;
            ShowTexts();
        }

        // ---- the pickers -------------------------------------------------------------

        private Grid Row(Profile p, ClaudeInstall claude)
        {
            var g = new Grid { Height = 46 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            var icon = new Image { Source = Images.For(p, claude), Width = 26, Height = 26, HorizontalAlignment = HorizontalAlignment.Left };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var name = new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 1) };
            var picker = new Button { Style = (Style)FindResource("Pick"), VerticalAlignment = VerticalAlignment.Center };
            picker.Click += (s, e) => Choose(p, picker);
            pickers[p] = picker;
            Grid.SetColumn(name, 1);
            Grid.SetColumn(picker, 2);
            g.Children.Add(icon);
            g.Children.Add(name);
            g.Children.Add(picker);
            return g;
        }

        private ChromeProfile Find(string key)
        {
            return key == null || browsers == null ? null : browsers.SelectMany(b => b.Profiles).FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Two profiles of a browser can have the same name. Then the account tells them apart.</summary>
        private static string NameOf(ChromeProfile c)
        {
            return c.Mail.Length > 0 && c.Browser.Profiles.Count(x => x.Name == c.Name) > 1 ? c.Name + " (" + c.Mail + ")" : c.Name;
        }

        private string WithBrowser(ChromeProfile c, string name) { return browsers.Count > 1 ? name + " in " + c.Browser.Name : name; }

        private void FillPickers()
        {
            string now = browsers == null ? "" : string.Join("|", browsers.SelectMany(b => b.Profiles).Select(c => c.Key + "," + NameOf(c) + "," + c.Picture)) + "#" + string.Join("|", store.Profiles.Select(p => p.Chrome));
            if (now == shown) return;
            shown = now;
            foreach (KeyValuePair<Profile, Button> x in pickers)
            {
                ChromeProfile c = Find(x.Key.Chrome);
                bool gone = c == null && x.Key.Chrome != null && browsers != null;
                string text = c != null ? NameOf(c) : gone ? "No longer there" : browsers == null ? "" : "Off";
                Picker.Fill(x.Value, c == null ? null : browsers.Count > 1 ? Icon(c.Browser, 20) : Face(c), text, "Browser profile for " + x.Key.Name + ": " + (c == null ? text : WithBrowser(c, text)));
                x.Value.ToolTip = c == null ? null : WithBrowser(c, c.Name) + (c.Mail.Length > 0 ? "\n" + c.Mail : "");
                x.Value.SetResourceReference(ForegroundProperty, gone ? "Danger" : c == null ? "Muted" : "Text");
            }
        }

        private static Image Icon(Browser b, double size)
        {
            var i = new Image { Source = Images.Of(b.Program), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            return i;
        }

        /// <summary>The round picture of a browser profile. Without one, its first letter in its own colour.</summary>
        private static FrameworkElement Face(ChromeProfile c)
        {
            var b = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
            ImageSource picture = Images.FromFile(c.Picture);
            if (picture != null) { b.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }; return b; }
            b.Background = new SolidColorBrush(Color.FromRgb(c.Colour.R, c.Colour.G, c.Colour.B));
            b.Child = new TextBlock
            {
                Text = c.Name.Substring(0, char.IsHighSurrogate(c.Name[0]) && c.Name.Length > 1 ? 2 : 1).ToUpper(),
                FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = c.Colour.R * 0.3 + c.Colour.G * 0.59 + c.Colour.B * 0.11 > 150 ? Brushes.Black : Brushes.White
            };
            return b;
        }

        private void Choose(Profile p, Button at)
        {
            if (Working || browsers == null) return;
            var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom, HorizontalOffset = -10 };
            foreach (Browser b in browsers)
            {
                if (browsers.Count > 1) menu.Items.Add(new MenuItem { Style = (Style)FindResource("MenuHeading"), Header = Line(Icon(b, 16), b.Name) });
                foreach (ChromeProfile c in b.Profiles)
                {
                    ChromeProfile choice = c;
                    var item = new MenuItem { Header = Line(Face(c), NameOf(c)), IsChecked = Find(p.Chrome) == c };
                    AutomationProperties.SetName(item, WithBrowser(c, NameOf(c)));
                    item.Click += (s, e) => { if (p.Chrome != choice.Key) Take(new List<Profile> { p }, choice); };
                    menu.Items.Add(item);
                }
            }
            menu.Items.Add(new Separator());
            var off = new MenuItem { Header = "Off", IsChecked = p.Chrome == null };
            off.Click += (s, e) => { if (p.Chrome != null) Take(new List<Profile> { p }, null); };
            menu.Items.Add(off);
            menu.IsOpen = true;
        }

        private static StackPanel Line(FrameworkElement icon, string text)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(icon);
            line.Children.Add(new TextBlock { Text = text, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis });
            return line;
        }

        // ---- what a choice does ----------------------------------------------------------

        private async void Take(List<Profile> which, ChromeProfile to)
        {
            if (Working) return;
            Working = true;
            Began();
            message = null;
            nodeMissing = false;
            bool wasOff = which.Any(p => p.Chrome == null);
            string problem = null;
            try
            {
                ProfileStore copy = store.Snapshot();
                if (to != null)
                {
                    Task<string> work = Task.Run(() => MyChrome.SetUp(copy, share => Dispatcher.BeginInvoke(new Action(() => { if (Working) Busy(share < 1 ? "Downloading Google's connector…" : "Getting it ready…", share < 1 ? share : (double?)null); }))));
                    if (await Task.WhenAny(work, Task.Delay(300)) != work && ShareBar.Visibility != Visibility.Visible) Busy("Getting it ready…", null);
                    problem = await work;
                }
                if (problem == null)
                {
                    foreach (Profile p in which) p.Chrome = to == null ? null : to.Key;
                    store.Save();
                    if (to == null && !store.Profiles.Any(p => p.Chrome != null)) await Task.Run(() => MyChrome.SwitchOff(copy));
                }
            }
            finally
            {
                Working = false;
                bool all = which.Count > 1;
                string who = all ? "All profiles" : which[0].Name;
                message = problem ?? (to == null ? who + " no longer uses your browser." : who + (all ? " use " : " uses ") + WithBrowser(to, to.Name) + " now.");
                messageIsBad = problem != null;
                justOn = problem == null && to != null && wasOff;
                nodeMissing = messageIsBad && MyChrome.Node() == null;
                lastPicked = problem == null && to != null ? which[0] : null;
                ShowTexts();
                Read();
                Ended(problem == null);
            }
        }

        private void Busy(string text, double? share)
        {
            Note.Text = text;
            Note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            GoButton.Visibility = Visibility.Collapsed;
            BackButton.IsEnabled = Picks.IsEnabled = false;
            ShareBar.Visibility = ShareText.Visibility = share == null ? Visibility.Collapsed : Visibility.Visible;
            if (share == null) ShareBar.BeginAnimation(RangeBase.ValueProperty, null);
            else ShareBar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(share.Value, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 180 : 0)));
            ShareText.Text = share == null ? "" : Math.Floor(share.Value * 100) + "%";
            MovingLine.Set(Moving, share == null, ActualWidth - 60);
        }

        // ---- texts -------------------------------------------------------------------------

        private void ShowTexts()
        {
            List<Browser> used = (browsers ?? new List<Browser>()).Where(b => store.Profiles.Any(p => Find(p.Chrome) != null && Find(p.Chrome).Browser == b)).ToList();
            bool none = browsers != null && browsers.Count == 0, on = used.Count > 0;
            Empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            Body.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
            FillPickers();
            Browser next = used.FirstOrDefault(b => !b.LetsIn); // with two of them, one after the other
            Steps.Visibility = next != null ? Visibility.Visible : Visibility.Collapsed;
            Ready.Visibility = on && next == null ? Visibility.Visible : Visibility.Collapsed;
            if (next != null && AddressText.Text != next.Address)
            {
                StepsText.Text = "Let Claude into " + next.Name + ", once";
                PasteText.Text = "Paste this address into " + next.Name + ":";
                AddressText.Text = next.Address;
                AddressText.ToolTip = next.Address;
                CopyButton.Content = "Copy";
            }
            string ready = on ? ReadyWords(used) : "";
            if (ReadyText.Text != ready) ReadyText.Text = ready;
            ShowGroup(next == null);

            string note = message ?? (none ? "" : on ? "In a Code chat, ask Claude to use your browser." : "Pick a browser profile to switch it on. The first time, this downloads Google's free connector (2.4 MB).");
            if (message != null && justOn && on) note += next == null ? " Start a new Code chat to work with it." : " Do the two steps above, then start a new Code chat.";
            if (Note.Text != note) Note.Text = note;
            Note.SetResourceReference(TextBlock.ForegroundProperty, message == null ? "Muted" : messageIsBad ? "Danger" : "Text");
            bool forAll = lastPicked != null && store.Profiles.Any(p => p.Chrome != lastPicked.Chrome);
            GoButton.Content = nodeMissing ? "Get Node.js" : "Use for all profiles";
            GoButton.Visibility = nodeMissing || forAll ? Visibility.Visible : Visibility.Collapsed;
            ShareBar.Visibility = ShareText.Visibility = Visibility.Collapsed;
            BackButton.IsEnabled = Picks.IsEnabled = true;
            MovingLine.Set(Moving, false, 0);
        }

        /// <summary>The steps for a named tab group, for one browser profile after the other.</summary>
        private void ShowGroup(bool ready)
        {
            ChromeProfile was = Find(groupFor), without = !ready ? null : store.Profiles.Select(p => Find(p.Chrome)).FirstOrDefault(c => c != null && !c.Groups);
            if (was != null && was.Groups)
            {
                message = "Claude's tabs in " + was.Browser.Name + " now open in a group with a name.";
                messageIsBad = justOn = false;
                groupFor = null;
                Resized(HeightFor(store.Profiles.Count));
            }
            if (without == null) groupFor = null;
            else if (groupFor != null) groupFor = without.Key;
            GroupButton.Visibility = without == null ? Visibility.Collapsed : Visibility.Visible;
            GroupButton.Content = groupFor == null ? "Put Claude's tabs in a named group" : "Hide the steps";
            GroupSteps.Visibility = groupFor == null ? Visibility.Collapsed : Visibility.Visible;
            if (without == null) return;
            OpenText.Text = "Paste this address into " + without.Browser.Name + (without.Browser.Profiles.Count > 1 ? ", in the profile “" + NameOf(without) + "”:" : ":");
            ExtensionsText.Text = without.Browser.Extensions;
        }

        private void Group_Click(object sender, RoutedEventArgs e)
        {
            message = null;
            groupFor = groupFor != null ? null : store.Profiles.Select(p => Find(p.Chrome)).First(c => c != null && !c.Groups).Key;
            ShowTexts();
            Resized(HeightFor(store.Profiles.Count) + (groupFor == null ? 0 : 166));
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => GroupSteps.BringIntoView()));
        }

        private static string ReadyWords(List<Browser> used)
        {
            List<Browser> closed = used.Where(b => !b.IsOpen).ToList();
            bool several = (closed.Count > 0 ? closed : used).Count > 1;
            string names = string.Join(" and ", (closed.Count > 0 ? closed : used).Select(b => b.Name));
            if (closed.Count == 0) return names + (several ? " are ready. Each asks" : " is ready. It asks") + " once after every start whether Claude may use it: click “Allow”.";
            return names + (several ? " are" : " is") + (closed.Count == used.Count ? " ready, but closed. Open " : " closed. Open ") + (several ? "them before Claude needs them, and click “Allow” when they ask." : "it before Claude needs it, and click “Allow” when it asks.");
        }

        private void Go_Click(object sender, RoutedEventArgs e)
        {
            if (nodeMissing) { Visit(MyChrome.NodePage); return; }
            ChromeProfile c = lastPicked == null ? null : Find(lastPicked.Chrome);
            if (c != null) Take(store.Profiles.ToList(), c);
        }

        private void Copy_Click(object sender, RoutedEventArgs e) { Copy(AddressText.Text, CopyButton); }
        private void CopyExtensions_Click(object sender, RoutedEventArgs e) { Copy(ExtensionsText.Text, CopyExtensions); }
        private void CopyFolder_Click(object sender, RoutedEventArgs e) { Copy(FolderText.Text, CopyFolder); }

        private void Copy(string text, Button button)
        {
#if DEVTOOLS
            if (!Program.OnlyNoted("copied " + text)) // tests leave the clipboard alone
#endif
            try { Clipboard.SetDataObject(text, true); }
            catch (ExternalException) { return; } // another program holds the clipboard; the text can still be read here
            CopyButton.Content = CopyExtensions.Content = CopyFolder.Content = "Copy";
            button.Content = "Copied";
            copied.Stop();
            copied.Start();
        }

        private void GetChrome_Click(object sender, RoutedEventArgs e) { Visit("https://www.google.com/chrome/"); }

        private static void Visit(string page)
        {
#if DEVTOOLS
            if (Program.OnlyNoted(page)) return;
#endif
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }

        private void Back_Click(object sender, RoutedEventArgs e) { if (!Working && Back != null) Back(); }
    }
}
