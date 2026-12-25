using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>One line in the list. What it shows always comes from what is really running.</summary>
    public sealed class ProfileRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        private string status = "Closed", question, yes;
        private bool open, busy;
        private ImageSource icon;
        internal Action OnYes;

        internal Profile Profile { get; private set; }

        internal ProfileRow(Profile profile, ImageSource icon)
        {
            Profile = profile;
            this.icon = icon;
        }

        internal void Change(Profile profile, ImageSource newIcon)
        {
            Profile = profile;
            icon = newIcon;
            Tell();
        }

        public string Name { get { return Profile.Name; } }
        public ImageSource Icon { get { return icon; } }
        public string Status { get { return status; } }
        public bool IsOpen { get { return open; } }
        public bool IsBusy { get { return busy; } }
        public bool Animate { get { return busy && SystemParameters.ClientAreaAnimation; } }
        public bool CanAct { get { return !busy; } }
        public string ActionText { get { return open ? "Show" : "Open"; } }

        public string ActionSpoken { get { return ActionText + " " + Name; } }
        public string MoreSpoken { get { return "More for " + Name; } }
        public string Spoken { get { return Name + ", " + status; } }

        public string Question { get { return question; } }
        public Visibility QuestionVisible { get { return question == null ? Visibility.Collapsed : Visibility.Visible; } }
        public Brush QuestionBrush { get { return (Brush)Application.Current.Resources[yes == null ? "Danger" : "Text"]; } }
        public string YesText { get { return yes; } }
        public Visibility YesVisible { get { return yes == null ? Visibility.Collapsed : Visibility.Visible; } }
        public string NoText { get { return yes == null ? "OK" : "Cancel"; } }

        internal void Working(string text)
        {
            busy = true;
            status = text;
            question = null;
            Tell();
        }

        internal void Done() { busy = false; Tell(); }

        /// <summary>The state that was just read from Windows. While this row is working, its own text stays.</summary>
        internal void Update(bool isOpen, long memory, string oldVersion)
        {
            open = isOpen;
            if (!busy)
            {
                if (!isOpen) status = "Closed";
                else if (oldVersion != null) status = "Open, still on Claude " + oldVersion;
                else status = memory > 0 ? "Open, uses " + Size(memory) + " memory" : "Open";
            }
            Tell();
        }

        internal void Ask(string text, string yesText, Action onYes)
        {
            question = text;
            yes = yesText;
            OnYes = onYes;
            Tell();
        }

        internal void Problem(string text) { Ask(text, null, null); }
        internal void Forget() { question = null; Tell(); }

        internal static string Size(long bytes)
        {
            double mb = bytes / 1048576.0;
            return mb >= 1000 ? (mb / 1024).ToString("0.0") + " GB" : Math.Round(mb).ToString("0") + " MB";
        }

        private void Tell()
        {
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(null)); // null = everything
        }
    }
}
