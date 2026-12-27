using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<ProfileRow> rows = new ObservableCollection<ProfileRow>();
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private readonly string failedId;
        private ProfileStore store;
        private ClaudeInstall claude;
        private State last;
        private bool refreshing, restarting;
        private int ticks;

        // The one message above the list. A message about something that just happened goes before a standing tip.
        private enum Tip { None, Progress, Result, Confirm, Update, Newer, Places, LinkSetup, LinkWait }
        private Tip tip;
        private string result;
        private double stays; // for how many seconds more; a problem stays until it is closed
        private bool again; // the problem is about an update that can be tried again
        private readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.25) };
        private Point pointer;
        private DateTime moved; // when the pointer moved last
        private string linkWaiting; // what to press in Windows' own window, while the user is there
        private readonly Dictionary<string, int> dismissed = new Dictionary<string, int>(); // for how many waiting sub-sessions of a profile the tip was closed

        // The page for a new or changed profile.
        private Profile editing;
        private System.Drawing.Color chosen;
        private bool settingHue;

        // A newer version of this program, when there is one.
        private Updates.Found newer;
        private DateTime nextLook;
        private Task looking; // null when it is not looking for one
        private bool updating, asked; // asked: another program asked this window to close

        /// <summary>"left,top,width,height" of the window that this one takes over from, after an update.</summary>
        internal string Place
        {
            private get
            {
                Rect r = RestoreBounds;
                return string.Join(",", new[] { r.Left, r.Top, r.Width, r.Height }.Select(v => ((int)v).ToString(CultureInfo.InvariantCulture)));
            }
            set
            {
                int n = 0;
                int[] v = (value ?? "").Split(',').Where(x => int.TryParse(x, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n)).Select(x => n).ToArray();
                if (v.Length != 4) return;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = v[0]; Top = v[1]; Width = v[2]; Height = v[3];
            }
        }

        internal MainWindow(string failedId, string problem)
        {
            InitializeComponent();
            this.failedId = failedId;
            if (problem == null) Good(Setup.Take("Message"));
            else if (failedId == null) Bad(problem);
            Theme.Attach(this);
            Theme.Changed += ThemeChanged;
            List.ItemsSource = rows;
            store = ProfileStore.Load();
            claude = ClaudeInstall.Find();
            foreach (Profile p in store.Profiles) rows.Add(new ProfileRow(p, Images.For(p, claude)));
            Height = Math.Min(Math.Max(448, 236 + 68 * rows.Count), Math.Min(660, SystemParameters.WorkArea.Height - 40));
            BuildSwatches();
            ShowTexts();
            ProfileRow failed = rows.FirstOrDefault(r => r.Profile.Id == failedId);
            if (failed != null) failed.Problem(problem);

            clock.Tick += (s, e) => CountDown();
            PreviewMouseMove += (s, e) => { Point at = e.GetPosition(this); if (at != pointer) moved = DateTime.UtcNow; pointer = at; };
            timer.Tick += async (s, e) => await Refresh();
            timer.Interval = TimeSpan.FromSeconds(1);
            Loaded += async (s, e) =>
            {
                AppWindow.Listen(() => Dispatcher.BeginInvoke(new Action(ComeForward)), () => Dispatcher.BeginInvoke(new Action(() => { asked = true; Close(); })));
                await Refresh();
                timer.Start();
                Grant(Setup.Take("Wish"));
                if (Setup.IsInstalledCopy) await Task.Run(() => { Setup.CleanUp(); MyChrome.KeepUp(store.Snapshot()); });
            };
            Closing += (s, e) => { if (work == 0) return; e.Cancel = leaving = true; Hide(); };
            Closed += (s, e) =>
            {
                timer.Stop();
                clock.Stop();
                Theme.Changed -= ThemeChanged;
                if (!asked && !updating) Updates.InstallWaiting(newer);
            };
            Activated += (s, e) => { if (tip == Tip.Newer) Updates.Seen(newer); };
            PreviewKeyDown += Window_KeyDown;
            ImportPage.Back += ShowList;
            ImportPage.Began += Begin;
            ImportPage.Ended += End;
            ChromePage.Back += ShowList;
            ChromePage.Began += Begin;
            ChromePage.Ended += End;
            ChromePage.Resized += MakeRoom;
        }

        private void ComeForward()
        {
            leaving = false;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Theme.Activate(this);
            AppWindow.Answer();
            Grant(Setup.Take("Wish"));
        }

        /// <summary>Does what somebody chose outside this window: in the setup window, or in the message about a new version.</summary>
        private void Grant(string wish)
        {
            if (wish == "links" && claude != null && !Links.ComeHere) SetUpLinks();
            if (wish == "always" && !store.Settings.AutoUpdate) { store.Settings.AutoUpdate = true; store.Save(); }
            if (wish == "always" || wish == "update") UpdateNow();
            if (wish == "show") { result = null; ShowTip(); if (newer == null) LookNow(false); }
        }

        // Closing the window in the middle of something only hides it until that is done. Half a restart would leave profiles
        // closed. When something goes wrong meanwhile, the window comes back and says so.
        private int work;
        private bool leaving, trouble;

        private void Begin() { work++; }

        private void End(bool well)
        {
            if (!well) trouble = true;
            if (--work > 0) return;
            bool bad = trouble, close = leaving;
            leaving = trouble = false;
            if (close && bad) ComeForward();
            else if (close) Close();
        }

        private void ThemeChanged()
        {
            foreach (ProfileRow r in rows) r.Done();
            DrawStrip();
        }

        // ---- reading the real state ------------------------------------------

        private sealed class State
        {
            public ClaudeInstall Claude;
            public string Waiting;
            public bool LinksHere;
            public Dictionary<string, RunningClaude> Open = new Dictionary<string, RunningClaude>();
            public Dictionary<uint, long> Memory = new Dictionary<uint, long>();
            /// <summary>For each open profile: how many imported sub-sessions go under their main chat when it restarts.</summary>
            public Dictionary<string, int> Waits = new Dictionary<string, int>();
        }

        private static readonly ChatReader chats = new ChatReader();

        private static State ReadState(ProfileStore store, bool memory)
        {
            var s = new State { Claude = ClaudeInstall.Find(), LinksHere = Links.ComeHere };
            s.Waiting = ProfileRunner.WaitingUpdate(s.Claude);
            foreach (RunningClaude r in RunningClaude.All())
            {
                Profile p = store.Match(r.Folder);
                if (p != null) s.Open[p.Id] = r;
            }
            if (memory) s.Memory = RunningClaude.MemoryUse(s.Open.Values.Select(r => r.Pid));
            if (SubSessions.Any)
                foreach (KeyValuePair<string, RunningClaude> o in s.Open)
                {
                    int n = SubSessions.Ready(store.Find(o.Key), chats.Read(o.Value.Folder));
                    if (n > 0) s.Waits[o.Key] = n;
                }
            // An extra profile that was opened some other way still gets its own taskbar button.
            if (s.Open.Keys.Any(id => id != Profile.MainId) && !Watcher.IsRunning) Watcher.Ensure();
            return s;
        }

        private async Task Refresh()
        {
            if (refreshing) return;
            if (WindowState != WindowState.Minimized)
            {
                refreshing = true;
                try
                {
                    bool memory = ticks++ % 4 == 0;
                    ProfileStore copy = store.Snapshot();
                    State s = await Task.Run(() => ReadState(copy, memory));
                    if (!memory && last != null) s.Memory = last.Memory;
                    Show(s);
                }
                finally { refreshing = false; }
            }
            if (Updates.On && !updating && DateTime.UtcNow >= nextLook) LookNow(false); // it takes its time, and nothing waits for it
        }

        private void Show(State s)
        {
            bool claudeChanged = (claude == null ? null : claude.Exe) != (s.Claude == null ? null : s.Claude.Exe);
            last = s;
            claude = s.Claude;
            foreach (ProfileRow row in rows)
            {
                if (claudeChanged) row.Change(row.Profile, Images.For(row.Profile, claude));
                RunningClaude r;
                s.Open.TryGetValue(row.Profile.Id, out r);
                long memory = 0;
                if (r != null) s.Memory.TryGetValue(r.Pid, out memory);
                bool old = r != null && claude != null && r.Version != claude.Version;
                row.Update(r != null, memory, old ? r.Version : null);
            }
            if (rows.Any(r => r.Question != null)) Grow();
            if (ImportPage.IsVisible) ImportPage.Tick(claude);
            if (ChromePage.IsVisible) ChromePage.Tick();
            if (s.LinksHere && linkWaiting != null) { linkWaiting = null; Good("Done. Links from your browser now ask which profile they are for."); }
            ShowTexts();
        }

        private void ShowTexts()
        {
            Missing.Visibility = claude == null ? Visibility.Visible : Visibility.Collapsed;
            List.Visibility = claude == null ? Visibility.Collapsed : Visibility.Visible;
            NewButton.IsEnabled = ImportButton.IsEnabled = claude != null;
            ImportButton.Visibility = rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            Hint.Visibility = claude != null && rows.Count == 1 && rows[0].Question == null ? Visibility.Visible : Visibility.Collapsed;
            VersionText.Text = claude == null ? "" : "Claude " + claude.Version + (rows.Count > 1 ? " for all profiles" : "");
            RestartButton.Visibility = rows.Any(r => r.IsOpen) ? Visibility.Visible : Visibility.Hidden;
            RestartButton.IsEnabled = !restarting && !rows.Any(r => r.IsBusy);
            RestartButton.ToolTip = "Closes every open profile, lets Windows finish a waiting Claude update, and opens them again";
            ShowTip();
        }

        // ---- the message above the list ----------------------------------------

        private void ShowTip()
        {
            if (restarting || updating || tip == Tip.Confirm) return;
            bool oldOnes = last != null && claude != null && last.Open.Values.Any(r => r.Version != claude.Version);
            if (result != null) SetTip(Tip.Result, result, again ? "Try again" : null, true);
            else if (linkWaiting != null) SetTip(Tip.LinkWait, linkWaiting, null, true);
            else if (newer != null) // it stays until it is installed, and goes first because it takes seconds and disturbs nothing
            {
                if (tip != Tip.Newer && AppWindow.InFront) Updates.Seen(newer);
                SetTip(Tip.Newer, Offer(newer), "Update", false);
            }
            else if (last != null && last.Waiting != null) SetTip(Tip.Update, "Claude " + last.Waiting + " is downloaded. Windows installs it once every profile is closed.", "Restart all", false);
            else if (oldOnes) SetTip(Tip.Update, "Claude " + claude.Version + " is installed. Restart to use it in every profile.", "Restart all", false);
            else if (Waiting != null)
            {
                int n = last.Waits[Waiting.Profile.Id];
                SetTip(Tip.Places, (n == 1 ? "An imported sub-session goes under its main chat when " : n + " imported sub-sessions go under their main chat when ") + Waiting.Name + " restarts.", "Restart", true);
            }
            else if (last != null && !last.LinksHere && rows.Count > 1 && !store.Settings.HideLinkTip && Setup.IsInstalledCopy)
                SetTip(Tip.LinkSetup, "Google sign-in in an extra profile needs one Windows setting.", "Set up", true);
            else SetTip(Tip.None, null, null, false);
        }

        /// <summary>The first open profile with imported sub-sessions that wait for its next start, unless that tip was closed.</summary>
        private ProfileRow Waiting
        {
            get
            {
                int n, seen;
                return last == null ? null : rows.FirstOrDefault(r => !r.IsBusy && r.Question == null && last.Waits.TryGetValue(r.Profile.Id, out n) && !(dismissed.TryGetValue(r.Profile.Id, out seen) && n <= seen));
            }
        }

        /// <summary>Share: how much of a download is there, from 0 to 1. Without it, a small moving line says that something is going on.</summary>
        private void SetTip(Tip kind, string text, string button, bool canClose, double? share = null)
        {
            tip = kind;
            clock.IsEnabled = kind == Tip.Result && !double.IsInfinity(stays);
            if (kind == Tip.None) FoldNotice();
            else
            {
                folding = false;
                Notice.BeginAnimation(HeightProperty, null);
                Notice.BeginAnimation(OpacityProperty, null);
                Notice.Visibility = Visibility.Visible;
                if (NoticeText.Text != text)
                {
                    NoticeText.Text = text;
                    AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(NoticeText);
                    if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); // it may be gone before somebody finds it
                }
                NoticeButton.Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;
                NoticeButton.Content = button;
                NoticeClose.Visibility = canClose ? Visibility.Visible : Visibility.Collapsed;
                Grow();
            }
            if (share == null) NoticeBar.BeginAnimation(RangeBase.ValueProperty, null);
            else NoticeBar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(share.Value, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 180 : 0)));
            NoticeShare.Text = share == null ? "" : Math.Floor(share.Value * 100) + "%";
            NoticeBar.Visibility = NoticeShare.Visibility = share == null ? Visibility.Collapsed : Visibility.Visible;
            MovingLine.Set(NoticeLine, kind == Tip.Progress && share == null, List.ActualWidth - 110);
        }

        private bool folding;

        /// <summary>Takes the bar away. The list moves up softly, so nobody loses the row they look at.</summary>
        private void FoldNotice()
        {
            if (Notice.Visibility != Visibility.Visible || folding) return;
            Action gone = () => { folding = false; Notice.Visibility = Visibility.Collapsed; NoticeText.Text = ""; Shrink(); };
            if (!SystemParameters.ClientAreaAnimation || !Notice.IsVisible) { gone(); return; }
            folding = true;
            var time = new Duration(TimeSpan.FromMilliseconds(170));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Notice.BeginAnimation(OpacityProperty, new DoubleAnimation(0, time));
            var fold = new DoubleAnimation(Notice.ActualHeight, 0, time) { EasingFunction = ease };
            fold.Completed += (s, e) => { if (folding) gone(); };
            Notice.BeginAnimation(HeightProperty, fold);
        }

        private double grownFrom, grownTo; // the window's height without the bar, and with it

        /// <summary>Makes the window taller when a message or question would push the list out of sight.</summary>
        private void Grow()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (List.Items.Count == 0 || WindowState != WindowState.Normal || VisualTreeHelper.GetChildrenCount(List) == 0) return;
                var view = VisualTreeHelper.GetChild(List, 0) as ScrollViewer;
                double limit = Math.Min(660, SystemParameters.WorkArea.Height - 40);
                if (view == null || view.ScrollableHeight <= 0 || ActualHeight >= limit) return;
                double tall = Math.Min(limit, ActualHeight + view.ScrollableHeight);
                if (Notice.Visibility == Visibility.Visible) { if (grownFrom == 0) grownFrom = ActualHeight; grownTo = tall; }
                Height = tall;
            }));
        }

        /// <summary>Gives back the room that only the bar needed, unless somebody chose another height meanwhile.</summary>
        private void Shrink()
        {
            if (grownFrom == 0 || Notice.Visibility == Visibility.Visible || ListPage.Visibility != Visibility.Visible) return;
            bool same = WindowState == WindowState.Normal && Math.Abs(ActualHeight - grownTo) < 1;
            if (same) Height = grownFrom;
            grownFrom = 0;
            if (same) Grow(); // the list itself may be longer now
        }

        internal void ShowProblem(string text) { Bad(text); if (tip == Tip.Confirm) tip = Tip.None; ShowTip(); }

        private void Good(string text)
        {
            result = text;
            again = false;
            stays = text == null ? 0 : Math.Max(5, Math.Min(10, 4 + text.Length * 0.06)); // long enough to read it at ease
#if DEVTOOLS
            string wish = Environment.GetEnvironmentVariable("CPM_ROOM");
            if (wish != null && text != null) stays = int.Parse(wish);
#endif
        }

        private void Bad(string text) { result = text; again = false; stays = double.PositiveInfinity; }

        /// <summary>Good news goes by itself: after a few seconds in front of the user, later when the window is behind others.</summary>
        private void CountDown()
        {
            if (!Notice.IsVisible || WindowState == WindowState.Minimized || Notice.IsMouseOver || Notice.IsKeyboardFocusWithin) return;
            stays -= AppWindow.InFront ? 0.25 : 0.05;
            if (stays > 0) return;
            if (List.IsMouseOver && DateTime.UtcNow < moved.AddSeconds(1.5)) return; // the row must not move away under a click
            result = null;
            tip = Tip.None;
            ShowTip();
        }

        private void Notice_Click(object sender, RoutedEventArgs e)
        {
            switch (tip)
            {
                case Tip.Update: AskRestart(); break;
                case Tip.Confirm: RestartAll(); break;
                case Tip.Newer: UpdateNow(); break;
                case Tip.Result: UpdateNow(); break; // "Try again"
                case Tip.Places: if (Waiting != null) AskRestart(Waiting); break;
                case Tip.LinkSetup: SetUpLinks(); break;
            }
        }

        private void NoticeClose_Click(object sender, RoutedEventArgs e)
        {
            if (tip == Tip.LinkSetup) { store.Settings.HideLinkTip = true; store.Save(); }
            if (tip == Tip.Places && Waiting != null) dismissed[Waiting.Profile.Id] = last.Waits[Waiting.Profile.Id];
            result = null;
            linkWaiting = null;
            tip = Tip.None;
            ShowTip();
        }

        internal static string Offer(Updates.Found f) { return Program.Name + " " + f.Version + " is ready. " + Updates.About(f); }

        private void SetUpLinks()
        {
            result = null;
            Links.Register();
            bool asks = Links.WindowsAsks; // one question from Windows is enough; its Settings page is the way round
            linkWaiting = asks ? "Windows now asks which app to use. Choose Claude Profile Manager, then Always."
                : "In the Settings window, click CLAUDE, choose Claude Profile Manager and then Set default.";
            ShowTip();
            string page = asks ? Links.SetupLink : Links.SettingsPage;
#if DEVTOOLS
            if (Program.OnlyNoted(page)) return;
#endif
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }

        // ---- newer versions of this program ----------------------------------------

        private async void LookNow(bool wanted) { await LookForNewer(wanted); }

        private Task LookForNewer(bool wanted) { return looking ?? (looking = Look(wanted)); }

        private async Task Look(bool wanted)
        {
            nextLook = DateTime.UtcNow.AddHours(6);
            string problem = null;
            Updates.Found found = null;
            try
            {
                found = await Task.Run(() =>
                {
                    Updates.Found f = Updates.Look();
                    if (f == null || (!wanted && Updates.IsSkipped(f))) return null;
                    if (!wanted) Updates.Prepare(f);
                    return f;
                });
            }
            catch (Exception e)
            {
                if (!Updates.Expected(e)) throw;
                Log.Write("Update: " + e.Message);
                nextLook = DateTime.UtcNow.AddMinutes(20);
                problem = e is System.Net.WebException ? "Could not look for updates. Check your internet connection and try again." : "The update page sent something wrong, so nothing was changed.";
            }
            finally { looking = null; }
            if (found != null) newer = found;
            if (wanted) result = null;
            if (wanted && problem != null) Bad(problem);
            else if (wanted && found == null) Good("You have the newest version, " + Program.Version + ".");
            ShowTip();
        }

        private async void UpdateNow()
        {
            if (updating) return;
            updating = true;
            result = null;
            if (newer == null) // it starts with a message from Windows, so this window has not looked yet
            {
                SetTip(Tip.Progress, "Looking for the new version…", null, false);
                await LookForNewer(false);
                if (newer == null) await LookForNewer(true); // now it also says why there is none
            }
            if (newer != null)
            {
                Updates.Found f = newer;
                SetTip(Tip.Progress, "Downloading version " + f.Version + "…", null, false, 0);
                Native.AllowSetForegroundWindow(-1);
                string place = Place;
                Bad(await Task.Run(() => Updates.Install(f, place, share => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!updating) return;
                    if (share < 1) SetTip(Tip.Progress, "Downloading version " + f.Version + "…", null, false, share);
                    else SetTip(Tip.Progress, "Installing version " + f.Version + "…", null, false);
                })))));
                // Still here, so it did not work.
                if (Updates.IsSkipped(f)) newer = null;
                again = newer != null;
            }
            updating = false;
            tip = Tip.None;
            ShowTip();
        }

        // ---- opening and closing -------------------------------------------------

        private static ProfileRow RowOf(object sender) { return (ProfileRow)((FrameworkElement)sender).DataContext; }

        private void Open_Click(object sender, RoutedEventArgs e) { OpenRow(RowOf(sender)); }

        private async void OpenRow(ProfileRow row)
        {
            if (row.IsBusy || claude == null || restarting) return;
            row.Forget();
            if (!row.IsOpen) row.Working("Opening…");
            ProfileStore copy = store.Snapshot();
            ClaudeInstall c = claude;
            Begin();
            string problem = await Task.Run(() => ProfileRunner.Open(c, copy, row.Profile, null));
            row.Done();
            if (problem != null) row.Problem(problem);
            End(problem == null);
            ticks = 0;
            await Refresh();
        }

        private async void AskClose(ProfileRow row)
        {
            RunningClaude r;
            if (last == null || !last.Open.TryGetValue(row.Profile.Id, out r)) return;
            int sessions = await Task.Run(() => RunningClaude.CodeSessions(r.Folder));
            if (sessions > 0) row.Ask(Sessions(sessions) + " open here. Closing stops what " + (sessions == 1 ? "it is" : "they are") + " doing.", "Close it", () => CloseRow(row));
            else CloseRow(row);
        }

        private static string Sessions(int n) { return n == 1 ? "1 Code session is" : n + " Code sessions are"; }

        private async void CloseRow(ProfileRow row)
        {
            row.Working("Closing…");
            ProfileStore copy = store.Snapshot();
            Begin();
            string problem = await Task.Run(() => ProfileRunner.Close(copy, row.Profile));
            row.Done();
            if (problem != null) row.Problem(problem);
            End(problem == null);
            await Refresh();
        }

        /// <summary>Only a start gives imported sub-sessions their place under their main chat. It is asked first when that would stop something.</summary>
        private async void AskRestart(ProfileRow row)
        {
            RunningClaude r;
            if (last == null || !last.Open.TryGetValue(row.Profile.Id, out r)) return;
            int n = await Task.Run(() => CodeProcess.AtWork(r.Folder, new ChatReader().Read(r.Folder)));
            if (n > 0) { Grow(); row.Ask("Claude is working in " + (n == 1 ? "a chat" : n + " chats") + " here. A restart stops it.", "Restart anyway", () => RestartRow(row)); ShowTip(); }
            else RestartRow(row);
        }

        private async void RestartRow(ProfileRow row)
        {
            if (row.IsBusy || claude == null || restarting) return;
            row.Working("Restarting…");
            ShowTip();
            ProfileStore copy = store.Snapshot();
            ClaudeInstall c = claude;
            Begin();
            string problem = await Task.Run(() => ProfileRunner.Restart(c, copy, row.Profile));
            row.Done();
            if (problem != null) row.Problem(problem);
            else Good("Done. The imported sub-sessions of " + row.Name + " stand under their main chat.");
            End(problem == null);
            ticks = 0;
            await Refresh();
        }

        // ---- all profiles at once --------------------------------------------------

        private void Restart_Click(object sender, RoutedEventArgs e) { AskRestart(); }

        private async void AskRestart()
        {
            if (restarting || last == null) return;
            List<string> folders = last.Open.Values.Select(r => r.Folder).ToList();
            int sessions = await Task.Run(() => folders.Sum(f => RunningClaude.CodeSessions(f)));
            string text = "This closes and reopens " + (folders.Count == 1 ? "the open profile" : "all " + folders.Count + " open profiles") + ".";
            if (sessions > 0) text = Sessions(sessions) + " open. Restarting stops what " + (sessions == 1 ? "it is" : "they are") + " doing.";
            SetTip(Tip.Confirm, text, "Restart now", true);
        }

        private async void RestartAll()
        {
            restarting = true;
            result = null;
            var open = rows.Where(r => r.IsOpen).ToList();
            foreach (ProfileRow r in open) r.Working("Restarting…");
            SetTip(Tip.Progress, "Closing " + ProfileRunner.Count(open.Count) + "…", null, false);
            ShowTexts();
            ProfileStore copy = store.Snapshot();
            List<Profile> profiles = open.Select(r => r.Profile).ToList();
            bool ok = false;
            Begin();
            try
            {
                string text = await Task.Run(() =>
                {
                    return ProfileRunner.RestartAll(copy, profiles, t => Dispatcher.BeginInvoke(new Action(() => { if (restarting) SetTip(Tip.Progress, t, null, false); })), out ok);
                });
                if (ok) Good(text); else Bad(text);
            }
            finally
            {
                restarting = false;
                foreach (ProfileRow r in open) r.Done();
                tip = Tip.None;
                End(ok);
            }
            ticks = 0;
            await Refresh();
        }

        // ---- menus ---------------------------------------------------------------

        private static MenuItem Item(string text, string glyph, Action action)
        {
            var m = new MenuItem { Header = text, Tag = glyph };
            m.Click += (s, e) => action();
            return m;
        }

        private void More_Click(object sender, RoutedEventArgs e) { ShowMenu(RowOf(sender), (FrameworkElement)sender, PlacementMode.Bottom); }

        private void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            var from = e.OriginalSource as FrameworkElement;
            ProfileRow row = from == null ? null : from.DataContext as ProfileRow;
            if (row == null) row = List.SelectedItem as ProfileRow;
            if (row == null) return;
            ShowMenu(row, List, e.CursorLeft < 0 ? PlacementMode.Center : PlacementMode.MousePoint);
        }

        private void ShowMenu(ProfileRow row, FrameworkElement at, PlacementMode where)
        {
            var menu = new ContextMenu { PlacementTarget = at, Placement = where };
            Profile p = row.Profile;
            if (row.IsOpen) { menu.Items.Add(Item("Close", "\uE8BB", () => AskClose(row))); menu.Items.Add(new Separator()); }
            if (rows.Count > 1) menu.Items.Add(Item("Import chats into it", "\uE8B5", () => ShowImport(p)));
            menu.Items.Add(Item("Use my browser", "\uE774", ShowChrome));
            menu.Items.Add(Item(p.IsMain ? "Rename" : "Name and colour", "\uE70F", () => ShowEdit(p)));
            if (!p.IsMain)
            {
                bool on = Shortcuts.OnDesktop(p);
                MenuItem desktop = Item("On the desktop", "\uE7F4", () => Shortcuts.SetDesktop(p, !on));
                desktop.IsChecked = on;
                menu.Items.Add(desktop);
                menu.Items.Add(Item("Open its folder", "\uE838", () => OpenFolder(p.Folder)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Remove", "\uE74D", () => AskRemove(row)));
            }
            foreach (Control c in menu.Items) c.IsEnabled = !row.IsBusy && !restarting;
            menu.IsOpen = true;
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Top };
            MenuItem chrome = Item("Use my browser", "\uE774", ShowChrome);
            chrome.IsEnabled = claude != null;
            menu.Items.Add(chrome);
            MenuItem links = Item("Ask which profile a link is for", "\uE71B", SetUpLinks);
            links.IsChecked = last != null && last.LinksHere;
            menu.Items.Add(links);
            menu.Items.Add(Item("Open the profiles folder", "\uE838", () => OpenFolder(ProfileStore.Root)));
            menu.Items.Add(new Separator());
            if (Updates.On)
            {
                MenuItem check = Item("Check for updates", "\uE895", () => LookNow(true));
                check.IsEnabled = looking == null && !updating;
                menu.Items.Add(check);
                MenuItem auto = Item("Update automatically", "\uE896", () =>
                {
                    store.Settings.AutoUpdate = !store.Settings.AutoUpdate;
                    store.Save();
                    if (store.Settings.AutoUpdate) LookNow(false); // so that it is ready when the window closes
                });
                auto.IsChecked = store.Settings.AutoUpdate;
                menu.Items.Add(auto);
            }
            menu.Items.Add(new MenuItem { Header = "Version " + Program.Version, Tag = "\uE946", IsEnabled = false });
            menu.IsOpen = true;
        }

        private static void OpenFolder(string folder)
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }

        // ---- removing --------------------------------------------------------------

        private void AskRemove(ProfileRow row)
        {
            Grow();
            row.Ask("Remove " + row.Name + " from this PC? Its chats stay in its Claude account. Its sign-in, settings and local Code history go to the Recycle Bin.", "Remove", () => Remove(row));
        }

        private async void Remove(ProfileRow row)
        {
            row.Working(row.IsOpen ? "Closing…" : "Removing…");
            ProfileStore copy = store.Snapshot();
            Profile p = row.Profile;
            Begin();
            string problem = await Task.Run(() =>
            {
                string stuck = ProfileRunner.Close(copy, p);
                if (stuck != null) return stuck;
                try
                {
                    System.Threading.Thread.Sleep(600); // the helpers of a Claude that just closed let go of their files
                    RecycleBin.Move(p.Folder);
                    Shortcuts.Remove(p.Id);
                    SubSessions.Forget(p);
                    if (File.Exists(p.IconFile)) File.Delete(p.IconFile);
                    return null;
                }
                catch (IOException e) { Log.Write("Remove " + p.Id + ": " + e.Message); return "Not removed. Another program still uses its files. Try again in a moment."; }
                catch (UnauthorizedAccessException e) { Log.Write("Remove " + p.Id + ": " + e.Message); return "Not removed. Another program still uses its files. Try again in a moment."; }
            });
            row.Done();
            if (problem != null) { row.Problem(problem); End(false); await Refresh(); return; }
            store.Profiles.Remove(p);
            store.Save();
            rows.Remove(row);
            Log.Write("Removed " + p.Id);
            if (p.Chrome != null && !store.Profiles.Any(x => x.Chrome != null)) await Task.Run(() => MyChrome.SwitchOff(store.Snapshot()));
            Good(row.Name + " is in the Recycle Bin.");
            End(true);
            await Refresh();
        }

        private void Yes_Click(object sender, RoutedEventArgs e)
        {
            ProfileRow row = RowOf(sender);
            Action yes = row.OnYes;
            row.Forget();
            if (yes != null) yes();
        }

        private void No_Click(object sender, RoutedEventArgs e) { RowOf(sender).Forget(); }

        // ---- importing chats --------------------------------------------------------------

        private double heightBefore, heightForPage;

        /// <summary>A page may need more room than the list of profiles. The list gets its old height back afterwards.</summary>
        private void MakeRoom(double wanted)
        {
            if (WindowState != WindowState.Normal) return;
            Rect screen = SystemParameters.WorkArea;
            bool again = heightForPage > 0 && Math.Abs(ActualHeight - heightForPage) < 1; // the page shows more or less now, and nobody chose another height meanwhile
            if (!again) heightBefore = ActualHeight;
            heightForPage = Math.Max(heightBefore, Math.Min(Math.Min(660, wanted), screen.Height - 40));
            Height = heightForPage;
            bool here = Left >= screen.Left && Left < screen.Right && Top >= screen.Top && Top < screen.Bottom;
            if (here && Top + heightForPage > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - heightForPage);
        }

        private void Import_Click(object sender, RoutedEventArgs e) { ShowImport(rows.First(r => !r.Profile.IsMain).Profile); }

        private void ShowImport(Profile target)
        {
            MakeRoom(660);
            ShowPage(ImportPage);
            ImportPage.Open(store, claude, target);
        }

        // ---- the user's own browser --------------------------------------------------------

        private void ShowChrome()
        {
            MakeRoom(ChromePage.HeightFor(store.Profiles.Count));
            ShowPage(ChromePage);
            ChromePage.Open(store, claude);
        }

        // ---- a new profile, or name and colour ------------------------------------------

        private void New_Click(object sender, RoutedEventArgs e) { ShowEdit(null); }

        private void ShowEdit(Profile p)
        {
            editing = p;
            bool main = p != null && p.IsMain;
            EditTitle.Text = p == null ? "New profile" : main ? "Rename" : "Name and colour";
            SaveButton.Content = p == null ? "Create and open" : "Save";
            ColourPart.Visibility = main ? Visibility.Collapsed : Visibility.Visible;
            MainNote.Visibility = main ? Visibility.Visible : Visibility.Collapsed;
            NameProblem.Visibility = Visibility.Collapsed;
            NameBox.Text = p == null ? store.NextName() : p.Name;
            Choose(System.Drawing.ColorTranslator.FromHtml(p == null ? store.NextColour() : p.Colour ?? Palette.Preset[0].Hex));
            ShowPage(EditPage);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { NameBox.Focus(); NameBox.SelectAll(); }));
        }

        private void ShowPage(UIElement page)
        {
            ListPage.Visibility = Visibility.Collapsed;
            page.Visibility = Visibility.Visible;
            if (SystemParameters.ClientAreaAnimation)
                page.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase() });
        }

        private void ShowList()
        {
            EditPage.Visibility = ImportPage.Visibility = ChromePage.Visibility = Visibility.Collapsed;
            ListPage.Visibility = Visibility.Visible;
            if (heightForPage > 0 && Math.Abs(ActualHeight - heightForPage) < 1) Height = heightBefore; // unless somebody chose another height
            heightForPage = 0;
            Shrink();
            ShowTexts();
        }

        private void CancelEdit_Click(object sender, RoutedEventArgs e) { ShowList(); }

        private void BuildSwatches()
        {
            foreach (Palette.Entry c in Palette.Preset)
            {
                System.Drawing.Color colour = System.Drawing.ColorTranslator.FromHtml(c.Hex);
                var b = new RadioButton { Style = (Style)FindResource("Swatch"), Background = new SolidColorBrush(Convert(colour)), GroupName = "Colour", ToolTip = c.Name, Tag = colour };
                AutomationProperties.SetName(b, c.Name);
                b.Checked += (s, e) => Choose(colour);
                Swatches.Children.Add(b);
            }
            var stops = new GradientStopCollection();
            for (int h = 0; h <= 360; h += 15) stops.Add(new GradientStop(Convert(Palette.FromHue(Math.Min(h, 359))), h / 360.0));
            Hue.Background = new LinearGradientBrush(stops, 0);
        }

        private static Color Convert(System.Drawing.Color c) { return Color.FromRgb(c.R, c.G, c.B); }

        private void Choose(System.Drawing.Color colour)
        {
            chosen = colour;
            foreach (RadioButton b in Swatches.Children)
            {
                bool same = ((System.Drawing.Color)b.Tag).ToArgb() == colour.ToArgb();
                if (b.IsChecked != same) b.IsChecked = same;
            }
            settingHue = true;
            Hue.Value = Palette.HueOf(colour);
            settingHue = false;
            Hue.Foreground = new SolidColorBrush(Convert(colour));
            DrawStrip();
        }

        private void Hue_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (settingHue || !IsInitialized) return;
            System.Drawing.Color c = Palette.FromHue(e.NewValue);
            chosen = c;
            foreach (RadioButton b in Swatches.Children) b.IsChecked = false;
            Hue.Foreground = new SolidColorBrush(Convert(c));
            DrawStrip();
        }

        /// <summary>A small piece of taskbar with all profiles, so colours are compared where they will be seen.</summary>
        private void DrawStrip()
        {
            Strip.Background = new SolidColorBrush(Theme.TaskbarDark ? Color.FromRgb(0x1C, 0x1C, 0x1C) : Color.FromRgb(0xEE, 0xF1, 0xF5));
            StripIcons.Children.Clear();
            foreach (ProfileRow r in rows)
                if (editing == null || r.Profile.Id != editing.Id) AddToStrip(r.Icon, false);
                else AddToStrip(Images.Coloured(chosen, claude), true);
            if (editing == null) AddToStrip(Images.Coloured(chosen, claude), true);
        }

        private void AddToStrip(ImageSource icon, bool active)
        {
            Brush light = new SolidColorBrush(Theme.TaskbarDark ? Colors.White : Colors.Black);
            var g = new Grid { Width = 40, Height = 40, Margin = new Thickness(2, 0, 2, 0) };
            if (active) g.Children.Add(new Border { CornerRadius = new CornerRadius(5), Background = light, Opacity = 0.1 });
            var image = new Image { Source = icon, Width = 24, Height = 24, Margin = new Thickness(0, 0, 0, 2) };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            g.Children.Add(image);
            g.Children.Add(new Border
            {
                Width = active ? 16 : 6,
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1),
                Background = active ? (Brush)FindResource("Accent") : light,
                Opacity = active ? 1 : 0.5
            });
            StripIcons.Children.Add(g);
        }

        private void Name_Changed(object sender, TextChangedEventArgs e) { if (NameProblem != null) NameProblem.Visibility = Visibility.Collapsed; }
        private void Name_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Save(); } }
        private void Save_Click(object sender, RoutedEventArgs e) { Save(); }

        private async void Save()
        {
            string name = NameBox.Text.Trim(), problem = store.CheckName(name, editing == null ? null : editing.Id);
            if (problem != null)
            {
                NameProblem.Text = problem;
                NameProblem.Visibility = Visibility.Visible;
                NameBox.Focus();
                return;
            }
            string hex = "#" + chosen.R.ToString("X2") + chosen.G.ToString("X2") + chosen.B.ToString("X2");
            if (editing == null) await Create(name, hex);
            else await Change(editing, name, hex);
        }

        private async Task Create(string name, string hex)
        {
            var p = new Profile { Id = store.NewId(name), Name = name, Colour = hex };
            Directory.CreateDirectory(p.Folder);
            store.Profiles.Add(p);
            store.Save();
            var row = new ProfileRow(p, Images.For(p, claude));
            rows.Add(row);
            ShowList();
            Grow();
            List.ScrollIntoView(row);
            row.Working("Opening…");
            Log.Write("Created " + p.Id);
            ProfileStore copy = store.Snapshot();
            ClaudeInstall c = claude;
            Begin();
            string problem = await Task.Run(() => { Shortcuts.Save(p, c); return ProfileRunner.Open(c, copy, p, null); });
            row.Done();
            if (problem != null) row.Problem(problem);
            End(problem == null);
            ticks = 0;
            await Refresh();
        }

        private async Task Change(Profile old, string name, string hex)
        {
            Profile p = old.Copy();
            p.Name = name;
            if (!p.IsMain) p.Colour = hex;
            ClaudeInstall c = claude;
            Begin();
            // Icon and entries first: saving the list tells the helper to show the new colour in the taskbar.
            if (!p.IsMain) await Task.Run(() => { ProfileIcon.WriteFor(p, c); Shortcuts.Save(p, c); });
            store.Profiles[store.Profiles.IndexOf(old)] = p;
            store.Save();
            rows.First(r => r.Profile.Id == p.Id).Change(p, Images.For(p, c));
            ShowList();
            End(true);
            await Refresh();
        }

        // ---- keyboard ------------------------------------------------------------------

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            bool control = Keyboard.Modifiers == ModifierKeys.Control, list = ListPage.Visibility == Visibility.Visible, import = ImportPage.Visibility == Visibility.Visible;
            if (e.Key == Key.Escape && import) { if (!ImportPage.Working && !ImportPage.ClearSearch()) ShowList(); }
            else if (e.Key == Key.F && control && import) ImportPage.FocusSearch();
            else if (e.Key == Key.Escape && !list) { if (!ChromePage.Working) ShowList(); }
            else if (e.Key == Key.N && control && list && claude != null) ShowEdit(null);
            else if (e.Key == Key.I && control && list && claude != null && rows.Count > 1) Import_Click(null, null);
            else return;
            e.Handled = true;
        }

        private void List_KeyDown(object sender, KeyEventArgs e)
        {
            var row = List.SelectedItem as ProfileRow;
            if (row == null || !(e.OriginalSource is ListBoxItem) || row.IsBusy) return;
            if (e.Key == Key.Enter) OpenRow(row);
            else if (e.Key == Key.F2) ShowEdit(row.Profile);
            else if (e.Key == Key.Delete && !row.Profile.IsMain) AskRemove(row);
            else return;
            e.Handled = true;
        }

        private void List_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            for (var d = e.OriginalSource as DependencyObject; d != null && d != List; d = VisualTreeHelper.GetParent(d))
            {
                if (d is ButtonBase) return;
                var item = d as ListBoxItem;
                if (item != null) { OpenRow((ProfileRow)item.DataContext); return; }
            }
        }

        private void GetClaude_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo("https://claude.com/download") { UseShellExecute = true });
        }
    }
}
