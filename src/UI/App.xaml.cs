using System.Windows;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            Theme.Start(this);
            DispatcherUnhandledException += (s, e) =>
            {
                Log.Write("Window error: " + e.Exception);
                var main = MainWindow as MainWindow;
                if (main == null) return;
                e.Handled = true;
                main.ShowProblem("Something went wrong: " + e.Exception.Message);
            };
        }
    }
}
