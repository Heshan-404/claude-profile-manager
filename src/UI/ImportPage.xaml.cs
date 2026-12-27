using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>Choose Code chats of one profile and put them into another one.</summary>
    public partial class ImportPage : UserControl
    {
        private const string OnlyCode = "Only chats from Claude's Code tab can be imported. Normal chats stay online in their own account.";

        private readonly List<ChatRow> rows = new List<ChatRow>(); // each main chat right before its sub-sessions
        private readonly ObservableCollection<ChatRow> shown = new ObservableCollection<ChatRow>();
        private readonly ChatReader reader = new ChatReader();
        private ProfileStore store;
        private ClaudeInstall claude;
        private Profile from, to;
        private bool reading, loaded;
        private int ticks;
        private Profile notSignedIn;
        private ChatRow lastImported;
        private string message;  // what just happened; stays until something else is chosen
        private bool messageIsBad;
        private int waiting; // imported sub-sessions that go under their main chat when the profile to import into starts again
        private int atWork;  // in how many chats Claude is working there
        private bool sure;   // somebody read that a restart stops that work
        private List<ChatRow> openBefore; // while something is searched: the main chats whose sub-sessions were shown before

        internal event Action Back;
        /// <summary>Work that has to reach its end even when the window is closed meanwhile; true when all of it went well.</summary>
        internal event Action Began;
        internal event Action<bool> Ended;
        /// <summary>An import is running. The page stays until it is done.</summary>
        internal bool Working { get; private set; }

        public ImportPage()
        {
            InitializeComponent();
            List.ItemsSource = shown;
        }

        internal void Open(ProfileStore profiles, ClaudeInstall install, Profile target)
        {
            store = profiles;
            claude = install;
            to = target;
            from = store.Profiles.First(p => p.Id != to.Id); // Main comes first in the list
            Search.Text = "";
            Restart();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Search.Focus()));
        }

        /// <summary>Called every second while the page is shown, so a chat becomes free as soon as Claude has finished in it.</summary>
        internal void Tick(ClaudeInstall install)
        {
            claude = install;
            if (ticks++ % 2 == 1) Read();
        }

        // ---- the two profiles --------------------------------------------------

        private void Restart()
        {
            rows.Clear();
            shown.Clear();
            loaded = false;
            message = null;
            lastImported = null;
            waiting = atWork = 0;
            sure = false;
            notSignedIn = null;
            Fill(FromButton, from, "Import from ");
            Fill(ToButton, to, "Import into ");
            ShowTexts();
            Read();
        }

        private void Fill(Button b, Profile p, string spoken)
        {
            var icon = new Image { Source = Images.For(p, claude), Width = 20, Height = 20 };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            Picker.Fill(b, icon, p.Name, spoken + p.Name);
            b.ToolTip = p.Name;
        }

        private void From_Click(object sender, RoutedEventArgs e) { Choose(FromButton, from, p => { if (p == to) to = from; from = p; }); }
        private void To_Click(object sender, RoutedEventArgs e) { Choose(ToButton, to, p => { if (p == from) from = to; to = p; }); }

        private void Choose(Button at, Profile now, Action<Profile> take)
        {
            var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom, HorizontalOffset = -10 };
            foreach (Profile p in store.Profiles)
            {
                Profile choice = p;
                var item = new MenuItem { Header = p.Name, IsChecked = p.Id == now.Id };
                item.Click += (s, e) => { if (choice.Id == now.Id) return; take(choice); Restart(); };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        private void Swap_Click(object sender, RoutedEventArgs e)
        {
            Profile p = from;
            from = to;
            to = p;
            Restart();
        }

        // ---- reading -------------------------------------------------------------

        private async void Read()
        {
            if (reading || Working) return;
            reading = true;
            Profile f = from, t = to;
            ProfileStore copy = store.Snapshot();
            bool toReady = false;
            int ready = 0, work = 0;
            List<ImportChoice> choices = null;
            try
            {
                choices = await Task.Run(() =>
                {
                    lock (reader)
                    {
                        RunningClaude open = RunningClaude.Of(copy, t);
                        string target = ProfileStore.DataFolder(t, open);
                        toReady = ChatImport.SignedIn(reader, target);
                        List<Chat> there = target == null ? null : reader.Read(target);
                        ready = SubSessions.Ready(t, there);
                        if (open != null) work = CodeProcess.AtWork(open.Folder, there);
                        return ChatImport.Choices(reader, ProfileStore.DataFolder(f, RunningClaude.Of(copy, f)), target);
                    }
                });
            }
            catch (System.IO.IOException e) { Log.Write("Reading the chats: " + e.Message); return; }
            catch (UnauthorizedAccessException e) { Log.Write("Reading the chats: " + e.Message); return; }
            finally { reading = false; }
            if (f != from || t != to) { Read(); return; }
            if (Working) return;
            loaded = true;
            if (waiting > 0 && ready == 0 && message != null && !messageIsBad) message = "Done. " + Placed(waiting); // it was restarted some other way
            waiting = ready;
            atWork = work;
            if (sure && work == 0) { sure = false; message = null; }
            notSignedIn = choices == null ? f : !toReady ? t : null;
            Show(notSignedIn == null ? choices : new List<ImportChoice>());
            ShowTexts();
        }

        /// <summary>The order stays as it was when the page was opened, and new chats come first. Otherwise rows would jump while Claude works.</summary>
        private void Show(List<ImportChoice> choices)
        {
            Dictionary<string, ChatRow> have = rows.ToDictionary(r => r.Chat.Session, StringComparer.OrdinalIgnoreCase);
            Dictionary<ChatRow, int> place = Enumerable.Range(0, rows.Count).ToDictionary(i => rows[i]);
            var under = new List<KeyValuePair<string, ChatRow>>();
            foreach (ImportChoice c in choices)
            {
                ChatRow row;
                if (!have.TryGetValue(c.Chat.Session, out row))
                {
                    row = new ChatRow(c, to.Name);
                    row.ChosenChanged += () => { if (!Working) { message = null; sure = false; ShowTexts(); } };
                    place[row] = -1;
                }
                else if (row.Choice.State != c.State || row.Chat != c.Chat) row.Change(c, to.Name);
                under.Add(new KeyValuePair<string, ChatRow>(c.Parent ?? "", row));
            }
            ILookup<string, ChatRow> below = under.ToLookup(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
            Func<string, List<ChatRow>> sorted = s => below[s].OrderBy(r => place[r]).ToList();
            rows.Clear();
            Action<ChatRow, ChatRow> add = null;
            add = (row, head) =>
            {
                List<ChatRow> l = sorted(row.Chat.Session);
                rows.Add(row);
                row.Stand(head, l);
                foreach (ChatRow r in l) add(r, row);
            };
            foreach (ChatRow r in sorted("")) add(r, null);
            ShowRows();
        }

        // ---- which rows are in sight ----------------------------------------------------------

        /// <summary>A search also finds sub-sessions and shows them with the chats above them.</summary>
        private bool InSight(ChatRow r)
        {
            if (Search.Text.Trim().Length == 0 ? r.Head == null : r.Family.Any(x => x.Fits(Search.Text))) return true;
            return r.Head != null && r.Head.IsOpen && InSight(r.Head);
        }

        /// <summary>Only rows that come or go are touched, so the list does not jump and the keyboard stays where it is.</summary>
        private void ShowRows()
        {
            List<ChatRow> want = rows.Where(InSight).ToList();
            var keep = new HashSet<ChatRow>(want);
            for (int i = shown.Count - 1; i >= 0; i--) if (!keep.Contains(shown[i])) shown.RemoveAt(i);
            for (int i = 0; i < want.Count; i++)
            {
                if (i < shown.Count && shown[i] == want[i]) continue;
                int at = shown.IndexOf(want[i]);
                if (at < 0) shown.Insert(i, want[i]);
                else shown.Move(at, i);
            }
        }

        private void OpenFamily(ChatRow row, bool open)
        {
            bool keyboard = List.IsKeyboardFocusWithin;
            row.IsOpen = open;
            ShowRows();
            if (keyboard && !List.IsKeyboardFocusWithin) ToRow(shown.IndexOf(row));
        }

        // ---- texts -----------------------------------------------------------------

        private List<ChatRow> Selected { get { return rows.Where(r => r.Chosen).ToList(); } }

        /// <summary>How many sub-sessions of the ticked chats cannot go yet.</summary>
        private int Left { get { return rows.Count(r => r.IsBusy && r.Heads.Any(h => h.Box == true)); } }

        private static string Stays(int n, bool main = false)
        {
            return (main ? n == 1 ? "1 chat" : n + " chats" : ChatRow.Counted(n)) + (n == 1 ? " stays for now, because Claude is working in it." : " stay for now, because Claude is working in them.");
        }

        /// <summary>Said before the import, when chosen sub-sessions will have their main chat over there. Only a start gives them their place.</summary>
        private string Moves
        {
            get
            {
                int n = rows.Count(r => r.Chosen && r.Heads.Any(h => h.IsShared || h.Chosen));
                if (n == 0) return null;
                return atWork == 0 ? to.Name + " restarts once at the end, to put the " + (n == 1 ? "sub-session under its main chat." : "sub-sessions under their main chat.")
                    : When(n, "the ");
            }
        }

        private string When(int n, string which) { return "When " + to.Name + " restarts, " + which + (n == 1 ? "sub-session goes under its main chat." : "sub-sessions go under their main chat."); }

        private static string Placed(int n, bool others = false)
        {
            return "The " + (others ? n == 1 ? "other one stands under its" : "others stand under their" : n == 1 ? "sub-session stands under its" : n + " sub-sessions stand under their") + " main chat.";
        }

        /// <summary>
        /// What to know after an import: how many sub-sessions stayed, how many have their main chat over there, and whether they
        /// stand under it already.
        /// </summary>
        private string Finished(int left, int under, bool placed, bool main = false)
        {
            string stays = left > 0 ? Stays(left, main) : null;
            if (under == 0) return "Done. " + (stays ?? "Write in one profile at a time, and let Claude finish before you switch.");
            if (placed) return "Done. " + (stays == null ? Placed(under) + " Write in one profile at a time." : stays + " " + Placed(under, true));
            return "Done. " + (stays == null ? When(under, under == 1 ? "the " : "the " + under + " ") : stays + " " + When(under, "the other "));
        }

        private void ShowTexts()
        {
            int n = Working ? 0 : Selected.Count;
            string title = null, text = null, button = null;
            if (!loaded) title = null;
            else if (notSignedIn != null)
            {
                title = "Nobody is signed in to " + notSignedIn.Name + " yet";
                text = "Open it and sign in. Then its chats can be shared with another profile.";
                button = "Open " + notSignedIn.Name;
            }
            else if (rows.Count == 0) { title = from.Name + " has no Code chats yet"; text = OnlyCode; }
            else if (shown.Count == 0) { title = "No chat found"; text = OnlyCode; }
            Empty.Visibility = title == null ? Visibility.Collapsed : Visibility.Visible;
            EmptyTitle.Text = title ?? "";
            EmptyText.Text = text ?? "";
            EmptyButton.Content = button;
            EmptyButton.Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;

            int left = Left;
            bool restart = !Working && n == 0 && waiting > 0;
            string first = left > 0 ? Stays(left) : null, then = Moves;
            string note = message ?? (first != null || then != null ? (first + " " + then).Trim() : restart ? When(waiting, waiting == 1 ? "an imported " : waiting + " imported ")
                : loaded || rows.Count > 0 ? "An imported chat is one chat in both profiles. Each message uses the account you send it from." : "Reading the chats of " + from.Name + "\u2026");
            if (Note.Text != note) Note.Text = note;
            Note.SetResourceReference(TextBlock.ForegroundProperty, message == null || Working ? "Muted" : messageIsBad ? "Danger" : "Text");

            bool show = !restart && !Working && n == 0 && lastImported != null && message != null;
            GoButton.Content = restart ? sure ? "Restart anyway" : "Restart " + to.Name : show ? "Show " + to.Name : n == 0 ? "Import" : n == 1 ? "Import 1 chat" : "Import " + n + " chats";
            GoButton.IsEnabled = restart || show || n > 0;
            GoButton.Visibility = Working ? Visibility.Hidden : Visibility.Visible;
            FromButton.IsEnabled = ToButton.IsEnabled = SwapButton.IsEnabled = BackButton.IsEnabled = List.IsEnabled = !Working;
            MovingLine.Set(Moving, Working, ActualWidth - 60);
        }

        private void Say(string text, bool bad)
        {
            message = text;
            messageIsBad = bad;
            ShowTexts();
        }

        // ---- importing ---------------------------------------------------------------

        private async void Go_Click(object sender, RoutedEventArgs e)
        {
            List<ChatRow> chosen = Selected;
            if (chosen.Count == 0) { if (waiting > 0) AskRestart(); else if (lastImported != null) Show(lastImported); return; }

            Working = true;
            Began();
            ProfileStore copy = store.Snapshot();
            ClaudeInstall c = claude;
            Profile target = to;
            var failed = new List<ChatRow>();
            var imported = new List<string>();
            int done = 0, all = chosen.Count, left = Left, under = 0;
            string problem = null;
            bool placed = false;
            var busy = new List<ChatRow>();
            try
            {
                Say("Getting " + target.Name + " ready\u2026", false);
                bool justOpened = false;
                problem = await Task.Run(() =>
                {
                    if (RunningClaude.Of(copy, target) != null) return null;
                    justOpened = true;
                    return ProfileRunner.Open(c, copy, target, null);
                });
                if (problem != null) return;
                // Claude takes no chat in which it is working. One that became busy since it was ticked gets a second chance at the end.
                for (int i = 0; i < chosen.Count; i++)
                {
                    ChatRow row = chosen[i];
                    Say(all == 1 ? "Importing\u2026" : "Importing " + (done + failed.Count + 1) + " of " + all + "\u2026", false);
                    int patience = justOpened && done + failed.Count == 0 ? 40000 : 10000; // a Claude that just started needs a moment
                    string[] above = row.Heads.Select(h => h.Chat.Session).ToArray();
                    bool works = false;
                    bool ok = await Task.Run(() =>
                    {
                        works = CodeProcess.WorksIn(row.Chat.Session);
                        if (works || !ChatImport.Import(c, copy, target, row.Chat, patience)) { works = works || CodeProcess.WorksIn(row.Chat.Session); return false; }
                        if (above.Length > 0) SubSessions.Note(target, row.Chat.Session, above);
                        return true;
                    });
                    if (!ok && works) { if (i < all) chosen.Add(row); else busy.Add(row); continue; }
                    if (!ok) { failed.Add(row); continue; }
                    done++;
                    if (row.Heads.Any(h => h.IsShared)) under++;
                    imported.Add(row.Chat.Session);
                    if (!row.Heads.Any(h => imported.Contains(h.Chat.Session))) lastImported = row; // of a family the main chat is shown
                    row.Change(new ImportChoice { Chat = row.Chat, State = ImportChoice.Kind.Shared }, target.Name);
                }
                foreach (ChatRow row in busy) row.Change(new ImportChoice { Chat = row.Chat, State = ImportChoice.Kind.Busy }, target.Name);
                left += busy.Count;

                // Only a start gives the sub-sessions their place. When nobody works or looks there, that is done at once.
                if (under > 0 && await Task.Run(() => CanRestart(copy, target, justOpened, imported)))
                {
                    Say("Restarting " + target.Name + "\u2026", false);
                    problem = await Task.Run(() => ProfileRunner.Restart(c, copy, target));
                    placed = problem == null;
                    if (!placed) problem = "Imported, but " + target.Name + " did not restart. " + problem;
                }
            }
            catch (Win32Exception x) { Log.Write("Import: " + x); problem = "Windows could not start Claude: " + x.Message; }
            finally
            {
                Working = false;
                waiting = placed ? 0 : under;
                sure = false;
                if (problem != null) Say(problem, true);
                else if (failed.Count > 0)
                    Say((done > 0 ? done + " imported. " : "") + "Claude did not take \u201C" + failed[0].Title + "\u201D" + (failed.Count > 1 ? " and " + (failed.Count - 1) + " more" : "")
                        + ". Its window in " + target.Name + " may say why.", true);
                else if (done == 0) Say(Busy(left), false);
                else Say(Finished(left, under, placed, busy.Any(r => r.Head == null)), false);
                Ended(problem == null && failed.Count == 0);
            }
            if (done > 1 && !placed) await Task.Run(() => ChatImport.EndUnused(copy, target, imported));
        }

        private static string Busy(int n) { return "Not imported, because Claude is working in " + (n == 1 ? "it" : "them") + " now. Try again when it has finished."; }

        /// <summary>Nobody is disturbed when this profile restarts now: Claude does not work in it, and its window is not the one in front.</summary>
        private static bool CanRestart(ProfileStore store, Profile target, bool justOpened, List<string> imported)
        {
            RunningClaude open = RunningClaude.Of(store, target);
            if (open == null) return false; // closed meanwhile: the helper gives them their place
            uint front;
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out front);
            return (justOpened || front != open.Pid) && CodeProcess.AtWork(open.Folder, new ChatReader().Read(open.Folder), imported) == 0;
        }

        private async void AskRestart()
        {
            ProfileStore copy = store.Snapshot();
            Profile target = to;
            if (!sure)
            {
                int n = await Task.Run(() => { RunningClaude open = RunningClaude.Of(copy, target); return open == null ? 0 : CodeProcess.AtWork(open.Folder, new ChatReader().Read(open.Folder)); });
                if (Working || target != to) return;
                if (n > 0) { atWork = n; sure = true; Say("Claude is working in " + (n == 1 ? "a chat" : n + " chats") + " of " + target.Name + ". A restart stops it.", false); return; }
            }
            ClaudeInstall c = claude;
            int waited = waiting;
            Working = true;
            Began();
            string problem = null;
            try
            {
                Say("Restarting " + target.Name + "\u2026", false);
                problem = await Task.Run(() => ProfileRunner.Restart(c, copy, target));
            }
            finally
            {
                Working = false;
                sure = false;
                if (problem == null) { waiting = 0; Say("Done. " + Placed(waited), false); }
                else Say(target.Name + " did not restart. " + problem, true);
                Ended(problem == null);
            }
        }

        private async void Show(ChatRow row)
        {
            ProfileStore copy = store.Snapshot();
            ClaudeInstall c = claude;
            Profile target = to;
            Began();
            string problem = await Task.Run(() => ProfileRunner.Open(c, copy, target, ChatImport.LinkTo(row.Chat.Session)));
            if (problem != null) Say(problem, true);
            Ended(problem == null);
        }

        private void Arrow_Click(object sender, RoutedEventArgs e)
        {
            var row = (ChatRow)((FrameworkElement)sender).DataContext;
            OpenFamily(row, !row.IsOpen);
        }

        private void OpenChat_Click(object sender, RoutedEventArgs e) { Show((ChatRow)((FrameworkElement)sender).DataContext); }

        private async void EmptyButton_Click(object sender, RoutedEventArgs e)
        {
            Profile p = notSignedIn;
            if (p == null) return;
            ProfileStore copy = store.Snapshot();
            ClaudeInstall c = claude;
            EmptyButton.IsEnabled = false;
            Began();
            string problem = await Task.Run(() => ProfileRunner.Open(c, copy, p, null));
            EmptyButton.IsEnabled = true;
            if (problem != null) Say(problem, true);
            Ended(problem == null);
        }

        // ---- mouse and keyboard ----------------------------------------------------------

        private void Back_Click(object sender, RoutedEventArgs e) { if (!Working && Back != null) Back(); }

        private void Search_Changed(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (store == null) return;
            bool searching = Search.Text.Trim().Length > 0;
            if (searching != (openBefore != null))
            {
                List<ChatRow> before = openBefore;
                openBefore = searching ? rows.Where(r => r.IsOpen).ToList() : null;
                foreach (ChatRow r in rows) r.IsOpen = before != null && before.Contains(r); // a search shows only what fits, and then the list is as it was
            }
            ShowRows();
            ShowTexts();
        }

        private void Search_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Down || shown.Count == 0) return;
            ToRow(0);
            e.Handled = true;
        }

        private void ToRow(int i)
        {
            List.SelectedIndex = i;
            List.ScrollIntoView(List.SelectedItem);
            List.UpdateLayout();
            var item = List.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
            if (item != null) item.Focus();
        }

        private void Row_Click(object sender, MouseButtonEventArgs e)
        {
            ((ChatRow)((FrameworkElement)sender).DataContext).Toggle();
        }

        private void List_KeyDown(object sender, KeyEventArgs e)
        {
            var row = List.SelectedItem as ChatRow;
            if (row == null || !(e.OriginalSource is ListBoxItem)) return;
            if (e.Key == Key.Space) row.Toggle();
            else if (e.Key == Key.Right && row.HasBelow && !row.IsOpen) OpenFamily(row, true);
            else if (e.Key == Key.Left && row.HasBelow && row.IsOpen) OpenFamily(row, false);
            else if (e.Key == Key.Left && row.Head != null) ToRow(shown.IndexOf(row.Head));
            else if (e.Key == Key.Enter && row.IsShared) Show(row);
            else if (e.Key == Key.Enter && GoButton.IsEnabled) Go_Click(null, null);
            else if (e.Key == Key.Up && List.SelectedIndex == 0) Search.Focus();
            else return;
            e.Handled = true;
        }

        /// <summary>Esc first clears the search. True when there was something to clear.</summary>
        internal bool ClearSearch()
        {
            if (Search.Text.Length == 0) return false;
            Search.Text = "";
            Search.Focus();
            return true;
        }

        internal void FocusSearch() { Search.Focus(); Search.SelectAll(); }
    }
}
