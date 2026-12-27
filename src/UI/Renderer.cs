#if DEVTOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>Only in the developer build: draws every screen in light and dark to picture files, with made-up profiles.</summary>
    internal static class Renderer
    {
        private static string folder;

        public static int Run(string to)
        {
            folder = to;
            Directory.CreateDirectory(folder);
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Startup += (s, e) => app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { try { All(); } catch (Exception x) { File.WriteAllText(Path.Combine(folder, "error.txt"), x.ToString()); } app.Shutdown(); }));
            return app.Run();
        }

        private static void All()
        {
            foreach (bool dark in new[] { true, false })
            {
                Theme.Force(dark);
                string t = dark ? "dark" : "light";
                var w = new MainWindow(null, null);
                w.Left = -4000; w.Top = 0; w.WindowStartupLocation = WindowStartupLocation.Manual; w.ShowActivated = false; w.ShowInTaskbar = false;
                Get<DispatcherTimer>(w, "timer").IsEnabled = false;
                w.Show();
                var rows = (System.Collections.ObjectModel.ObservableCollection<ProfileRow>)Get<object>(w, "rows");
                Get<DispatcherTimer>(w, "timer").Interval = TimeSpan.FromHours(1);
                Pump(700);
                Shot(w, "list-" + t);
                if (rows.Count > 2)
                {
                    rows[1].Update(true, 734003200, null); rows[0].Update(true, 1932735283, null); rows[2].Working("Opening…");
                    Pump(200); Shot(w, "list-states-" + t);
                    rows[2].Done();
                    rows[1].Ask("Remove Profile 2 from this PC? Its chats stay in its Claude account. Its sign-in, settings and local Code history go to the Recycle Bin.", "Remove", null);
                    w.Height = 520; Pump(200); Shot(w, "remove-" + t);
                    rows[1].Problem("Claude closed again right after starting. Try once more; if it stays like this, restart the PC."); Pump(150); Shot(w, "problem-" + t);
                    rows[1].Forget();
                    w.Height = 440;
                }
                Type tips = typeof(MainWindow).GetNestedType("Tip", BindingFlags.NonPublic);
                Action<string, string, string, bool> tip = (k, a, b, c) => Call(w, "SetTip", Enum.Parse(tips, k), a, b, c, null);
                tip("Update", "Claude 20.3200.0 is downloaded. Windows installs it once every profile is closed.", "Restart all", false); Pump(150); Shot(w, "tip-update-" + t);
                tip("Newer", MainWindow.Offer(new Updates.Found { Version = "1.3.0", News = "You can now put the profiles in your own order." }), "Update", false); Pump(150); Shot(w, "tip-newer-" + t);
                Call(w, "SetTip", Enum.Parse(tips, "Progress"), "Downloading version 1.3.0…", null, false, 0.45); Pump(500); Shot(w, "tip-download-" + t);
                tip("Result", "The update could not be downloaded. Check your internet connection and try again.", "Try again", true); Pump(150); Shot(w, "tip-again-" + t);
                tip("Result", "Updated to " + Program.Version + ". " + Program.News, null, true); Pump(150); Shot(w, "tip-updated-" + t);
                tip("LinkSetup", "Google sign-in in an extra profile needs one Windows setting.", "Set up", true); Pump(150); Shot(w, "tip-link-" + t);
                tip("Places", "4 imported sub-sessions go under their main chat when Profile 2 restarts.", "Restart", true); Pump(150); Shot(w, "tip-places-" + t);
                tip("Progress", "Letting Windows finish the update…", null, false); Pump(500); Shot(w, "tip-progress-" + t);
                tip("None", null, null, false);
                Call(w, "ShowEdit", new object[] { null }); Pump(500); Shot(w, "new-" + t);
                Call(w, "ShowEdit", Get<ProfileStore>(w, "store").Profiles[0]); Pump(500); Shot(w, "rename-main-" + t);
                Call(w, "ShowList");
                Call(w, "ShowImport", Get<ProfileStore>(w, "store").Profiles[1]); Pump(900); Shot(w, "import-" + t);
                var page = Get<ImportPage>(w, "ImportPage");
                var chats = Get<List<ChatRow>>(page, "rows");
                chats[0].Chosen = chats[2].Chosen = chats[3].Chosen = true; Pump(150);
                if (chats.Count > 4) chats[4].Change(new ImportChoice { Chat = chats[4].Chat, State = ImportChoice.Kind.Busy }, "Profile 2");
                Pump(150); Shot(w, "import-chosen-" + t);
                Get<TextBox>(page, "Search").Text = "shop"; Pump(150); Shot(w, "import-search-" + t);
                Get<TextBox>(page, "Search").Text = "holiday"; Pump(150); Shot(w, "import-nothing-" + t);
                Get<TextBox>(page, "Search").Text = "";
                typeof(ImportPage).GetProperty("Working", BindingFlags.NonPublic | BindingFlags.Instance).GetSetMethod(true).Invoke(page, new object[] { true });
                Call(page, "Say", "Importing 2 of 3…", false); Pump(450); Shot(w, "import-working-" + t);
                typeof(ImportPage).GetProperty("Working", BindingFlags.NonPublic | BindingFlags.Instance).GetSetMethod(true).Invoke(page, new object[] { false });
                foreach (int i in new[] { 0, 2, 3 }) chats[i].Change(new ImportChoice { Chat = chats[i].Chat, State = ImportChoice.Kind.Shared }, "Profile 2");
                page.GetType().GetField("lastImported", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(page, chats[3]);
                Call(page, "Say", "Done. Write in one profile at a time, and let Claude finish before you switch.", false); Pump(150); Shot(w, "import-done-" + t);
                Call(page, "Say", "2 imported. Claude did not take “Fix the login loop after an update”. Its window in Profile 2 may say why.", true); Pump(150); Shot(w, "import-failed-" + t);
                Families(w, page, chats, t);
                if (Get<ProfileStore>(w, "store").Profiles.Count > 2) { Call(w, "ShowImport", Get<ProfileStore>(w, "store").Profiles[2]); Pump(600); Shot(w, "import-signin-" + t); }
                Call(w, "ShowList");
                Chrome(w, t);
                w.Close();

                foreach (bool un in new[] { false, true })
                {
                    var s = new SetupWindow(un) { Left = -4000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
                    s.Show();
                    if (!un) foreach (string box in new[] { "Auto", "Google" }) Get<CheckBox>(s, box).Visibility = Visibility.Visible;
                    Pump(250); Shot(s, (un ? "uninstall-" : "install-") + t); s.Close();
                }
                ProfileStore store = ProfileStore.Load();
                var fake = store.Profiles.Take(3).Select(p => new RunningClaude { Pid = 1, Folder = p.Folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude"), Exe = "" }).ToList();
                var l = new LinkWindow(ClaudeInstall.Find(), store, fake, "claude://login/google-auth?code=x") { Left = -4000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
                l.Show(); Pump(250); Shot(l, "link-" + t); l.Close();
            }
        }

        /// <summary>Main chats with their sub-sessions on the import page.</summary>
        private static void Families(MainWindow w, ImportPage page, List<ChatRow> chats, string t)
        {
            Func<string, ChatRow> by = title => chats.First(r => r.Title.StartsWith(title));
            var list = Get<ListBox>(page, "List");
            ChatRow gallery = by("Photo gallery"), mails = by("Translate the order");
            foreach (ChatRow r in chats) r.Chosen = false;
            Set(page, "message", null); Call(page, "ShowTexts");
            Action<ChatRow> up = r => { list.ScrollIntoView(chats.Last(x => x.IsOpen || x.Head == null)); Pump(100); list.ScrollIntoView(r); Pump(150); };
            up(gallery); Shot(w, "import-family-" + t);
            gallery.Toggle(); Pump(150); Shot(w, "import-family-ticked-" + t);
            Call(page, "OpenFamily", gallery, true); Pump(100); up(gallery);
            by("Map with all").Chosen = false; Pump(150); Shot(w, "import-family-some-" + t);
            by("Map with all").Chosen = true;
            by("Zoom with").Change(new ImportChoice { Chat = by("Zoom with").Chat, State = ImportChoice.Kind.Busy, Parent = by("Zoom with").Choice.Parent }, "Profile 2"); Call(page, "ShowTexts"); Pump(150); Shot(w, "import-family-busy-" + t);
            Call(page, "Say", Finish(page, 1, 3, true), false); Pump(150); Shot(w, "import-family-done-busy-" + t);
            foreach (ChatRow r in chats) r.Chosen = false;
            Call(page, "OpenFamily", gallery, false); Call(page, "OpenFamily", mails, true); up(mails);
            mails.Toggle(); Pump(150); Shot(w, "import-family-new-" + t);
            Set(page, "atWork", 2); Call(page, "ShowTexts"); Pump(150); Shot(w, "import-family-works-" + t);
            Call(page, "Say", Finish(page, 0, 4, true), false); Pump(150); Shot(w, "import-family-done-" + t);
            foreach (ChatRow r in chats) r.Chosen = false;
            Set(page, "waiting", 4); Call(page, "Say", Finish(page, 0, 4, false), false); Pump(150); Shot(w, "import-family-waits-" + t);
            Call(page, "Say", Finish(page, 1, 3, false), false); Pump(150); Shot(w, "import-family-waits-busy-" + t);
            Set(page, "sure", true); Call(page, "Say", "Claude is working in 2 chats of Profile 2. A restart stops it.", false); Pump(150); Shot(w, "import-family-sure-" + t);
            Set(page, "sure", false); Set(page, "waiting", 0); Set(page, "atWork", 0); Set(page, "message", null);
            Get<TextBox>(page, "Search").Text = "refund"; Pump(150); Shot(w, "import-family-search-" + t);
            Get<TextBox>(page, "Search").Text = ""; Pump(100);
            foreach (ChatRow r in chats) r.Chosen = false;
        }

        private static string Finish(ImportPage page, int left, int under, bool placed) { return (string)page.GetType().GetMethod("Finished", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(page, new object[] { left, under, placed, false }); }

        private static void Chrome(MainWindow w, string t)
        {
            List<Profile> all = Get<ProfileStore>(w, "store").Profiles;
            foreach (Profile p in all) p.Chrome = null;
            Call(w, "ShowChrome"); Pump(1000); Shot(w, "chrome-off-" + t);
            var page = Get<ChromePage>(w, "ChromePage");
            var browsers = Get<List<Browser>>(page, "browsers");
            Browser chrome = browsers[0], brave = browsers[1];
            Action<string, bool> say = (text, bad) => { Set(page, "message", text); Set(page, "messageIsBad", bad); Call(page, "ShowTexts"); Pump(200); };
            Call(page, "Busy", "Downloading Google's connector…", 0.62); Pump(500); Shot(w, "chrome-download-" + t);
            all[0].Chrome = "brave/Profile 1"; Set(page, "lastPicked", all[0]);
            Set(page, "justOn", true); say(all[0].Name + " uses Work in Brave now.", false); Shot(w, "chrome-steps-" + t);
            brave.LetsIn = brave.IsOpen = true; Set(page, "justOn", false); Set(page, "lastPicked", null);
            foreach (Profile p in all) p.Chrome = "brave/Profile 1";
            foreach (ChromeProfile c in brave.Profiles) c.Groups = true;
            say(null, false); Shot(w, "chrome-ready-" + t);
            foreach (ChromeProfile c in brave.Profiles) c.Groups = false;
            say(null, false); Shot(w, "chrome-group-offer-" + t);
            ((TextBlock)page.FindName("FolderText")).Text = @"C:\Users\Anna\.claude-profiles\chrome\Claude tab group"; // the guide shows this picture
            Call(page, "Group_Click", null, null); Pump(300); Shot(w, "chrome-group-" + t);
            foreach (ChromeProfile c in brave.Profiles) c.Groups = true;
            Call(page, "ShowTexts"); Pump(200); Shot(w, "chrome-group-done-" + t);
            if (all.Count > 2) { all[1].Chrome = "chrome/Default"; all[2].Chrome = "chrome/Profile 9"; }
            chrome.LetsIn = true; say(null, false); Shot(w, "chrome-two-" + t);
            Call(page, "Choose", all[0], Get<Dictionary<Profile, Button>>(page, "pickers")[all[0]]); Pump(500); ShotMenu("chrome-menu-" + t);
            Set(page, "nodeMissing", true);
            say("This needs Node.js 22.12 or newer, a free program. Install it, then pick the profile again.", true); Shot(w, "chrome-node-" + t);
            Set(page, "nodeMissing", false); browsers.Clear(); say(null, false); Shot(w, "chrome-none-" + t);
            foreach (Profile p in all) p.Chrome = null;
            Call(w, "ShowList");
        }

        private static void Set(object o, string field, object value) { o.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(o, value); }
        private static T Get<T>(object o, string field) { return (T)o.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o); }
        private static void Call(object o, string method, params object[] args) { o.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(o, args); }

        private static void Pump(int ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); f.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(f);
        }

        /// <summary>The menu that is open now. It is a window of its own. Closes it afterwards.</summary>
        private static void ShotMenu(string name)
        {
            var root = (FrameworkElement)PresentationSource.CurrentSources.Cast<PresentationSource>().Select(s => s.RootVisual).First(v => v != null && v.GetType().Name == "PopupRoot");
            Write(root, null, new Size(root.ActualWidth, root.ActualHeight), new Thickness(), name);
            DependencyObject d = root;
            while (!(d is ContextMenu)) d = VisualTreeHelper.GetChild(d, 0);
            ((ContextMenu)d).IsOpen = false;
        }

        private static void Shot(Window w, string name)
        {
            var root = (FrameworkElement)w.Content;
            Write(root, w.Background, new Size(root.ActualWidth + root.Margin.Left + root.Margin.Right, root.ActualHeight + root.Margin.Top + root.Margin.Bottom), root.Margin, name);
        }

        private static void Write(FrameworkElement root, Brush behind, Size size, Thickness margin, string name)
        {
            const double k = 1.5;
            var v = new DrawingVisual();
            using (DrawingContext c = v.RenderOpen())
            {
                c.DrawRectangle(behind, null, new Rect(size));
                c.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(margin.Left, margin.Top, root.ActualWidth, root.ActualHeight));
            }
            var b = new RenderTargetBitmap((int)(size.Width * k), (int)(size.Height * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
            b.Render(v);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(b));
            using (var fs = File.Create(Path.Combine(folder, name + ".png"))) png.Save(fs);
        }
    }
}
#endif
