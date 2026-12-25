using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace ClaudeProfileManager.UI
{
    /// <summary>Light, dark and high contrast, following Windows also while the window is open.</summary>
    internal static class Theme
    {
        // name, light, dark. Text on its background keeps at least 4.5:1.
        private static readonly string[,] Colours =
        {
            { "Bg", "#F6F8F8", "#1B1D1E" }, { "Raised", "#FFFFFF", "#272B2C" }, { "Field", "#FFFFFF", "#131515" },
            { "Line", "#D8DEDE", "#363C3D" }, { "FieldLine", "#8A9695", "#5E6869" }, { "Fill", "#E5EAEA", "#2F3536" },
            { "Text", "#152020", "#F1F4F4" }, { "Muted", "#55605F", "#A8B1B2" },
            { "Accent", "#0F766E", "#5BD3C1" }, { "OnAccent", "#FFFFFF", "#062622" },
            { "Soft", "#DCF0ED", "#1E3533" }, { "OnSoft", "#0D3B37", "#D5F3EE" },
            { "Danger", "#B3261E", "#FF9F94" }, { "OnDanger", "#FFFFFF", "#3A0E09" }
        };

        private static Application app;

        public static bool Dark { get; private set; }
        /// <summary>The taskbar can be dark while programs are light, and the other way round.</summary>
        public static bool TaskbarDark { get; private set; }
        public static event Action Changed;

        public static void Start(Application application)
        {
            app = application;
            Read();
            Apply();
            SystemEvents.UserPreferenceChanged += (s, e) => app.Dispatcher.BeginInvoke(new Action(() => { Read(); Apply(); }));
        }

        private static void Read()
        {
            Dark = Setting("AppsUseLightTheme") == 0;
            TaskbarDark = Setting("SystemUsesLightTheme") == 0;
        }

        private static int Setting(string name)
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name, 1);
            return v is int ? (int)v : 1;
        }

#if DEVTOOLS
        public static void Force(bool dark) { Dark = TaskbarDark = dark; Apply(); }
#endif

        private static void Apply()
        {
            ResourceDictionary r = app.Resources;
            for (int i = 0; i < Colours.GetLength(0); i++) r[Colours[i, 0]] = Brush(Colours[i, Dark ? 2 : 1]);
            if (SystemParameters.HighContrast)
            {
                foreach (string k in new[] { "Bg", "Raised", "Field", "Fill", "Soft" }) r[k] = SystemColors.WindowBrush;
                foreach (string k in new[] { "Text", "Muted", "Line", "FieldLine", "OnSoft" }) r[k] = SystemColors.WindowTextBrush;
                r["Danger"] = r["Accent"] = SystemColors.HighlightBrush;
                r["OnDanger"] = r["OnAccent"] = SystemColors.HighlightTextBrush;
            }
            foreach (Window w in app.Windows) Dress(w);
            if (Changed != null) Changed();
        }

        private static SolidColorBrush Brush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        /// <summary>Gives the title bar the colour of the window. Windows 10 only knows light and dark, which is fine too.</summary>
        public static void Dress(Window w)
        {
            IntPtr h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int dark = Dark ? 1 : 0;
            DwmSetWindowAttribute(h, 20, ref dark, 4);
            if (SystemParameters.HighContrast) return;
            Color c = ((SolidColorBrush)app.Resources["Bg"]).Color;
            int bg = c.R | (c.G << 8) | (c.B << 16);
            DwmSetWindowAttribute(h, 35, ref bg, 4);
        }

        public static void Attach(Window w)
        {
            w.Title = Program.Title;
            w.SourceInitialized += (s, e) => Dress(w);
#if DEVTOOLS
            if (!Core.ProfileStore.TestOnly) return;
            w.WindowStartupLocation = WindowStartupLocation.Manual; // tests run beside the screen and never take the keyboard
            w.Left = -4000;
            w.Top = 0;
            w.ShowActivated = w.ShowInTaskbar = w.Topmost = false;
#endif
        }

        public static void Activate(Window w)
        {
#if DEVTOOLS
            if (Core.ProfileStore.TestOnly) return;
#endif
            w.Activate();
        }
    }
}
