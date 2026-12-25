using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>Asks which open profile a link from the browser is for. One click or Enter, and it is delivered.</summary>
    public partial class LinkWindow : Window
    {
        public sealed class Choice
        {
            internal Profile Profile;
            public ImageSource Icon { get; internal set; }
            public string Name { get; internal set; }
            public string Note { get; internal set; }
        }

        private readonly ClaudeInstall claude;
        private readonly ProfileStore store;
        private readonly string link;
        private bool sending;

        internal LinkWindow(ClaudeInstall claude, ProfileStore store, List<RunningClaude> running, string link)
        {
            InitializeComponent();
            Theme.Attach(this);
            this.claude = claude;
            this.store = store;
            this.link = link;

            LinkKind kind = Links.KindOf(link);
            Question.Text = kind == LinkKind.SignIn ? "Which profile is signing in?" : kind == LinkKind.Connect ? "Which profile is connecting?" : "Open the link in which profile?";
            Detail.Text = kind == LinkKind.SignIn ? "Your browser finished a Claude sign-in. Choose the profile where you started it."
                : kind == LinkKind.Connect ? "Your browser finished connecting an account. Choose the profile where you started it."
                : "Your browser wants to open something in Claude.";

            RunningClaude recent = RunningClaude.LastUsed(running);
            foreach (RunningClaude r in running.OrderBy(x => x == recent ? 0 : 1))
            {
                Profile p = store.Match(r.Folder);
                List.Items.Add(new Choice { Profile = p, Name = p.Name, Icon = Images.For(p, claude), Note = r == recent ? "Used last" : "" });
            }
            Loaded += (s, e) =>
            {
                Theme.Activate(this);
                List.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); // the most likely profile: Enter is enough
            };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
        }

        private void Choose_Click(object sender, RoutedEventArgs e) { Send((Choice)((FrameworkElement)sender).DataContext); }

        private async void Send(Choice choice)
        {
            if (choice == null || sending) return;
            sending = true;
            List.IsEnabled = false;
            Problem.Visibility = Visibility.Collapsed;
            string problem = await Task.Run(() => ProfileRunner.Open(claude, store, choice.Profile, link));
            if (problem == null) { Log.Write("Link given to " + choice.Profile.Id); Close(); return; }
            sending = false;
            List.IsEnabled = true;
            Problem.Text = problem;
            Problem.Visibility = Visibility.Visible;
        }
    }
}
