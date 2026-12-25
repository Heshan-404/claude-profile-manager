using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>Installs, updates or removes the program. The same file is the installer and the program.</summary>
    public partial class SetupWindow : Window
    {
        private readonly bool uninstall;
        private bool finished, working;

        internal SetupWindow(bool uninstall)
        {
            InitializeComponent();
            Theme.Attach(this);
            this.uninstall = uninstall;
            var icons = new IconBitmapDecoder(new Uri("pack://application:,,,/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Logo.Source = icons.Frames.OrderByDescending(f => f.PixelWidth).First();
            Closing += (s, e) => { if (working) e.Cancel = true; };
            Closed += (s, e) => { if (uninstall && finished) Setup.DeleteProgram(); };

            if (uninstall)
            {
                int extra = ProfileStore.Load().Profiles.Count(p => !p.IsMain);
                Heading.Text = "Remove Claude Profile Manager?";
                Body.Text = "Claude itself and your main profile stay exactly as they are.";
                if (extra > 0)
                {
                    Also.Content = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 19, Text = "Also move " + (extra == 1 ? "the extra profile" : "the " + extra + " extra profiles") + " to the Recycle Bin, with sign-in, settings and local Code history" };
                    Also.Visibility = Visibility.Visible;
                }
                Go.Style = (Style)FindResource("Risky");
                Go.Content = "Remove";
                Small.Visibility = Visibility.Collapsed;
                return;
            }
            string old = Setup.InstalledVersion;
            Heading.Text = Program.Name;
            Body.Text = "Use several Claude accounts side by side. Every profile has its own sign-in, its own chats and its own colour in the taskbar.";
            Go.Content = old == null ? "Install" : old == Program.Version ? "Install again" : (Updates.IsNewer(old, Program.Version) ? "Go back to " : "Update to ") + Program.Version;
            // Everything that needs the user's yes is asked here, so nothing comes up later.
            Auto.Visibility = Updates.Known ? Visibility.Visible : Visibility.Collapsed;
            Auto.IsChecked = ProfileStore.Load().Settings.AutoUpdate;
            Google.Visibility = Links.ComeHere ? Visibility.Collapsed : Visibility.Visible;
            Google.IsChecked = old == null;
            Small.Text = (old == null ? "It installs for you only and needs no administrator rights." : "Version " + old + " is installed. Your profiles stay as they are.")
                + " This is an unofficial tool, not made by Anthropic. It uses the Claude app that is installed on this PC and does not change it.";
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) { Close(); }

        private async void Go_Click(object sender, RoutedEventArgs e)
        {
            if (finished) { Close(); return; }
            Problem.Visibility = Visibility.Collapsed;
            object label = Go.Content;
            working = true;
            Go.IsEnabled = Cancel.IsEnabled = Also.IsEnabled = Auto.IsEnabled = Google.IsEnabled = false;
            Go.Content = uninstall ? "Removing…" : "Installing…";
            bool also = Also.IsChecked == true, google = Google.IsVisible && Google.IsChecked == true;
            bool? auto = Auto.IsVisible ? Auto.IsChecked : null;
            string problem = await Task.Run(() => uninstall ? Remove(also) : Install(auto, google));
            working = false;
            Go.IsEnabled = Cancel.IsEnabled = Also.IsEnabled = Auto.IsEnabled = Google.IsEnabled = true;
            if (problem != null)
            {
                Go.Content = label;
                Problem.Text = problem;
                Problem.Visibility = Visibility.Visible;
                return;
            }
            if (!uninstall) { Process.Start(new ProcessStartInfo(Setup.InstalledExe) { UseShellExecute = false }); Close(); return; }
            finished = true;
            Heading.Text = "Removed";
            Body.Text = also || ProfileStoreIsEmpty() ? "Claude Profile Manager is gone from this PC." : "Claude Profile Manager is gone. Your extra profiles are still in " + ProfileStore.Root + ", so they come back if you install it again.";
            Also.Visibility = Cancel.Visibility = Visibility.Collapsed;
            Go.Style = (Style)FindResource("Plain");
            Go.Content = "Close";
        }

        private static bool ProfileStoreIsEmpty() { return ProfileStore.Load().Profiles.All(p => p.IsMain); }

        private static string Install(bool? auto, bool google)
        {
            try
            {
                Setup.Install();
                if (auto != null)
                {
                    ProfileStore store = ProfileStore.Load();
                    store.Settings.AutoUpdate = auto.Value;
                    store.Save();
                }
                Setup.Leave("Wish", google ? "links" : null); // the window asks Windows as soon as it is there
                return null;
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)) throw;
                Log.Write("Install: " + e);
                return "Not installed. " + e.Message;
            }
        }

        private static string Remove(bool alsoProfiles)
        {
            try
            {
                ProfileStore store = ProfileStore.Load();
                if (alsoProfiles)
                {
                    var open = RunningClaude.All().Select(r => store.Match(r.Folder)).Where(p => p != null && !p.IsMain).Select(p => p.Name).ToList();
                    if (open.Count > 0) return "Close " + string.Join(", ", open) + " first.";
                }
                AppWindow.AskToQuit(5000);
                Setup.Uninstall(alsoProfiles);
                return null;
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)) throw;
                Log.Write("Uninstall: " + e);
                return "Not removed completely. " + e.Message;
            }
        }
    }
}
