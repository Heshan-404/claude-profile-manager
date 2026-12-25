using System;
using System.Linq;
using System.Security;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// A message from Windows in the corner of the screen, for the time when no window of this program is open. Windows also keeps
    /// it in its own list. A click comes back as one of this program's own links, so it still works when the helper has ended.
    /// </summary>
    internal static class Notice
    {
        /// <summary>Every button is its text and the link that it opens. <paramref name="link"/> is for a click beside the buttons.</summary>
        public static void Show(string title, string text, string link, params string[][] buttons)
        {
            string xml = "<toast activationType=\"protocol\" launch=\"" + Safe(link) + "\"><visual><binding template=\"ToastGeneric\"><text>" + Safe(title) + "</text><text>" + Safe(text)
                + "</text></binding></visual><actions>"
                + string.Concat(buttons.Select(b => "<action activationType=\"protocol\" content=\"" + Safe(b[0]) + "\" arguments=\"" + Safe(b[1]) + "\"/>"))
                + "</actions><audio silent=\"true\"/></toast>";
#if DEVTOOLS
            if (Program.OnlyNoted(xml)) return;
            if (Environment.GetEnvironmentVariable("CPM_REMINDER") != null) xml = xml.Replace("<toast ", "<toast scenario=\"reminder\" "); // seen also while Windows is told not to disturb
#endif
            Try(() =>
            {
                object content = Activator.CreateInstance(Find("Windows.Data.Xml.Dom.XmlDocument"));
                content.GetType().GetMethod("LoadXml", new[] { typeof(string) }).Invoke(content, new object[] { xml });
                object message = Activator.CreateInstance(Find("Windows.UI.Notifications.ToastNotification"), content);
                message.GetType().GetProperty("Tag").SetValue(message, "one", null); // a newer message takes the place of an older one
                object sender = Manager.GetMethod("CreateToastNotifier", new[] { typeof(string) }).Invoke(null, new object[] { Program.Identity });
                sender.GetType().GetMethod("Show").Invoke(sender, new[] { message });
            });
        }

        /// <summary>Takes this program's messages out of Windows' list.</summary>
        public static void Clear()
        {
#if DEVTOOLS
            if (Program.OnlyNoted("clear")) return;
#endif
            Try(() =>
            {
                object list = Manager.GetProperty("History").GetValue(null, null);
                list.GetType().GetMethod("Clear", new[] { typeof(string) }).Invoke(list, new object[] { Program.Identity });
            });
        }

        // The old compiler that is part of Windows does not know these newer parts of Windows, so they are looked up by name.
        private static Type Manager { get { return Find("Windows.UI.Notifications.ToastNotificationManager"); } }
        private static Type Find(string name) { return Type.GetType(name + ", " + name.Substring(0, name.LastIndexOf('.')) + ", ContentType=WindowsRuntime", true); }

        private static void Try(Action action)
        {
            try { action(); }
            catch (Exception e) { Log.Write("Message from Windows: " + (e.InnerException ?? e).Message); } // whatever it is, the window says the same when it opens
        }

        private static string Safe(string text) { return SecurityElement.Escape(text); }
    }
}
