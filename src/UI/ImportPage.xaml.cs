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
            List<ImportChoice> choices = null;
            try
            {
                choices = await Task.Run(() =>
                {
                    lock (reader)
                    {
                        string target = ProfileStore.DataFolder(t, RunningClaude.Of(copy, t));
                        toReady = ChatImport.SignedIn(reader, target);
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
                    row.ChosenChanged += () => { if (!Working) { message = null; ShowTexts(); } };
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

        private static string Stays(int n) { return ChatRow.Counted(n) + (n == 1 ? " stays for now, because Claude is working in it." : " stay for now, because Claude is working in them."); }

        /// <summary>What to know after an import of which so many sub-sessions stayed and so many have their main chat over there.</summary>
        private string Finished(int left, int under)
        {
            string text = "Done. " + (left > 0 ? Stays(left) : under > 0 ? "Write in one profile at a time." : "Write in one profile at a time, and let Claude finish before you switch.");
            if (under == 0) return text;
            return text + (left > 0 ? under == 1 ? " The other one stands under its" : " The others stand under their" : under == 1 ? " The sub-session stands under its" : " The sub-sessions stand under their")
                + " main chat after the next start of " + to.Name + ".";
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
            string note = message ?? (left > 0 ? Stays(left)
                : loaded || rows.Count > 0 ? "An imported chat is one chat in both profiles. Each message uses the account you send it from." : "Reading the chats of " + from.Name + "\u2026");
            if (Note.Text != note) Note.Text = note;
            Note.SetResourceReference(TextBlock.ForegroundProperty, message == null || Working ? "Muted" : messageIsBad ? "Danger" : "Text");

            bool show = !Working && n == 0 && lastImported != null && message != null;
            GoButton.Content = show ? "Show " + to.Name : n == 0 ? "Import" : n == 1 ? "Import 1 chat" : "Import " + n + " chats";
            GoButton.IsEnabled = show || n > 0;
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
            if (chosen.Count == 0) { if (lastImported != null) Show(lastImported); return; }

            Working = true;
            Began();
            ProfileStore copy = store.Snapshot();
            ClaudeInstall c = claude;
            Profile target = to;
            var failed = new List<ChatRow>();
            var imported = new List<string>();
            int done = 0, left = Left, under = 0;
            string problem = null;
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
                foreach (ChatRow row in chosen)
                {
                    Say(chosen.Count == 1 ? "Importing\u2026" : "Importing " + (done + failed.Count + 1) + " of " + chosen.Count + "\u2026", false);
                    int patience = justOpened && done + failed.Count == 0 ? 40000 : 10000; // a Claude that just started needs a moment
                    string[] above = row.Heads.Select(h => h.Chat.Session).ToArray();
                    bool ok = await Task.Run(() =>
                    {
                        if (!ChatImport.Import(c, copy, target, row.Chat, patience)) return false;
                        if (above.Length > 0) SubSessions.Note(target, row.Chat.Session, above);
                        return true;
                    });
                    if (!ok) { failed.Add(row); continue; }
                    done++;
                    if (row.Heads.Any(h => h.IsShared)) under++;
                    imported.Add(row.Chat.Session);
                    if (!row.Heads.Any(h => imported.Contains(h.Chat.Session))) lastImported = row; // of a family the main chat is shown
                    row.Change(new ImportChoice { Chat = row.Chat, State = ImportChoice.Kind.Shared }, target.Name);
                }
            }
            catch (Win32Exception x) { Log.Write("Import: " + x); problem = "Windows could not start Claude: " + x.Message; }
            finally
            {
                Working = false;
                if (problem != null) Say(problem, true);
                else if (failed.Count > 0)
                    Say((done > 0 ? done + " imported. " : "") + "Claude did not take \u201C" + failed[0].Title + "\u201D" + (failed.Count > 1 ? " and " + (failed.Count - 1) + " more" : "")
                        + ". Its window in " + target.Name + " may say why.", true);
                else Say(Finished(left, under), false);
                Ended(problem == null && failed.Count == 0);
            }
            if (done > 1) await Task.Run(() => ChatImport.EndUnused(copy, target, imported));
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
