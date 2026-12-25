using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>One chat on the import page: a main chat, or a sub-session that stands under one.</summary>
    public sealed class ChatRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        internal event Action ChosenChanged;

        private bool chosen, open;
        private string target;
        private List<ChatRow> below = new List<ChatRow>();

        internal ImportChoice Choice { get; private set; }
        internal Chat Chat { get { return Choice.Chat; } }

        internal ChatRow(ImportChoice choice, string targetName) { Change(choice, targetName); }

        internal void Change(ImportChoice choice, string targetName)
        {
            Choice = choice;
            target = targetName;
            if (!CanChoose) chosen = false;
            Tell();
        }

        // ---- the family --------------------------------------------------------------------

        /// <summary>The chat that this one stands under.</summary>
        internal ChatRow Head { get; private set; }

        /// <summary>The chats above it, the nearest one first.</summary>
        internal IEnumerable<ChatRow> Heads { get { for (ChatRow r = Head; r != null; r = r.Head) yield return r; } }

        /// <summary>This chat and everything under it, on all levels.</summary>
        internal IEnumerable<ChatRow> Family { get { return new[] { this }.Concat(below.SelectMany(b => b.Family)); } }

        private IEnumerable<ChatRow> Free { get { return Family.Where(r => r.CanChoose); } }

        internal void Stand(ChatRow head, List<ChatRow> under)
        {
            if (Head == head && below.SequenceEqual(under)) return;
            Head = head;
            below = under;
            Tell();
        }

        internal bool HasBelow { get { return below.Count > 0; } }
        internal bool IsBusy { get { return State == ImportChoice.Kind.Busy; } }

        internal bool IsOpen
        {
            get { return open; }
            set { open = value; Tell(); }
        }

        /// <summary>The tick of a chat stands for everything under it too: on when all that can go is chosen, null when only a part is.</summary>
        public bool? Box
        {
            get
            {
                int all = Free.Count(), on = Free.Count(r => r.chosen);
                return on == 0 ? false : on == all && CanTick ? (bool?)true : null;
            }
            set { Toggle(); }
        }

        public bool CanTick { get { return CanChoose || HasNew; } }

        internal void Toggle()
        {
            if (!CanTick) return;
            bool on = Box != true;
            foreach (ChatRow r in Free.ToList()) r.Chosen = on;
        }

        /// <summary>It is in both profiles, and something under it is not yet.</summary>
        private bool HasNew { get { return IsShared && Free.Any(); } }

        public Thickness Indent { get { return new Thickness(24 * Math.Min(3, Heads.Count()), 0, 0, 0); } }
        public double RowHeight { get { return Head == null ? 50 : 42; } }
        public Visibility ArrowVisible { get { return HasBelow ? Visibility.Visible : Visibility.Collapsed; } }
        public string Arrow { get { return open ? "\uE70E" : "\uE70D"; } }
        public string Count { get { return Counted(Family.Count() - 1); } }
        public string ArrowSpoken { get { return (open ? "Hide the " : "Show the ") + Count + " of " + Title; } }

        internal static string Counted(int n, string kind = "") { return n + " " + kind + (n == 1 ? "sub-session" : "sub-sessions"); }

        // ---- what it shows -------------------------------------------------------------------

        private ImportChoice.Kind State { get { return Choice.State; } }

        public string Title { get { return Chat.Title; } }
        public bool IsShared { get { return State == ImportChoice.Kind.Shared; } }
        public bool CanChoose { get { return State == ImportChoice.Kind.Free || State == ImportChoice.Kind.Changed; } }

        public bool Chosen
        {
            get { return chosen; }
            set
            {
                value = value && CanChoose;
                if (chosen == value) return;
                chosen = value;
                Tell();
                if (ChosenChanged != null) ChosenChanged();
            }
        }

        public string Detail
        {
            get
            {
                switch (State)
                {
                    case ImportChoice.Kind.Busy: return "Claude is working in it now";
                    case ImportChoice.Kind.Gone: return "Its messages are not on this PC any more";
                    case ImportChoice.Kind.Shared: return "In both profiles \u00B7 " + (HasNew ? Counted(Free.Count(), "new ") : Place + When(Chat.Used, DateTime.Now));
                    case ImportChoice.Kind.Changed: return "Cleared or rewound since the import \u00B7 " + When(Chat.Used, DateTime.Now);
                    default: return Place + When(Chat.Used, DateTime.Now);
                }
            }
        }

        /// <summary>A sub-session is mostly in the folder of its main chat. Then the folder is not said again.</summary>
        private string Place { get { return Head != null && Head.FolderName == FolderName ? "" : FolderName + " \u00B7 "; } }

        public Visibility BoxVisible { get { return IsShared && !HasNew ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility SharedVisible { get { return IsShared && !HasNew ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility OpenVisible { get { return IsShared ? Visibility.Visible : Visibility.Collapsed; } }
        public double Strength { get { return CanChoose || IsShared ? 1 : 0.55; } }
        public string Tip { get { return Chat.Title + (Chat.Folder.Length > 0 ? "\n" + Chat.Folder : ""); } }
        public string OpenTip { get { return "Open in " + target; } }
        public string OpenSpoken { get { return "Open " + Title + " in " + target; } }
        public string Spoken { get { return Title + ", " + Detail + (Head == null ? "" : ", under " + Head.Title) + (HasBelow ? ", " + Count + (open ? ", shown" : ", hidden") : ""); } }

        /// <summary>Claude gives chats without a project a folder of its own; its long name says nothing to people.</summary>
        internal string FolderName
        {
            get
            {
                if (Chat.Folder.Length == 0 || Chat.Folder.IndexOf("scratch-workspaces", StringComparison.OrdinalIgnoreCase) >= 0) return "No folder";
                string name = Path.GetFileName(Chat.Folder.TrimEnd('\\', '/'));
                return string.IsNullOrEmpty(name) ? Chat.Folder : name;
            }
        }

        internal bool Fits(string search)
        {
            CompareInfo c = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            foreach (string word in search.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                if (c.IndexOf(Title, word, loose) < 0 && c.IndexOf(FolderName, word, loose) < 0) return false;
            return true;
        }

        internal static string When(DateTime utc, DateTime now)
        {
            if (utc == DateTime.MinValue) return "never used";
            DateTime t = utc.ToLocalTime();
            int days = (now.Date - t.Date).Days;
            CultureInfo english = CultureInfo.InvariantCulture;
            if (days <= 0) return "Today " + t.ToString("t", CultureInfo.CurrentCulture);
            if (days == 1) return "Yesterday";
            if (days < 7) return t.ToString("dddd", english);
            return t.ToString(t.Year == now.Year ? "d MMM" : "d MMM yyyy", english);
        }

        /// <summary>The chats above show how many are under them and whether those are chosen.</summary>
        private void Tell()
        {
            foreach (ChatRow r in new[] { this }.Concat(Heads))
                if (r.PropertyChanged != null) r.PropertyChanged(r, new PropertyChangedEventArgs(null));
        }
    }
}
