using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ClaudeProfileManager.Core
{
    /// <summary>Takes a few values out of a JSON object and passes over the rest. Claude's own files are large and hold things this program must not touch.</summary>
    internal static class Json
    {
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>The wanted fields of one object, still as they are written there; all of them when no name is given. Null when the object is not complete.</summary>
        public static Dictionary<string, string> Fields(byte[] d, int from, int to, params string[] wanted)
        {
            int i = Skip(d, from, to);
            if (i >= to || d[i] != '{') return null;
            var found = new Dictionary<string, string>();
            i++;
            while (true)
            {
                i = Skip(d, i, to);
                if (i >= to) return null;
                if (d[i] == '}') return found;
                if (d[i] == ',') { i++; continue; }
                int name = i, end = d[i] == '"' ? StringEnd(d, i, to) : -1;
                if (end < 0) return null;
                i = Skip(d, end, to);
                if (i >= to || d[i] != ':') return null;
                int value = Skip(d, i + 1, to);
                i = ValueEnd(d, value, to);
                if (i < 0) return null;
                if (wanted.Length == 0) found[Encoding.UTF8.GetString(d, name + 1, end - name - 2)] = Encoding.UTF8.GetString(d, value, i - value);
                foreach (string w in wanted)
                    if (IsName(d, name + 1, end - 1, w)) { found[w] = Encoding.UTF8.GetString(d, value, i - value); break; }
            }
        }

        public static Dictionary<string, string> Fields(string raw, params string[] wanted)
        {
            byte[] d = Encoding.UTF8.GetBytes(raw);
            return Fields(d, 0, d.Length, wanted);
        }

        /// <summary>The fields of an object that is itself a field. Empty when it is not there.</summary>
        public static Dictionary<string, string> Inside(Dictionary<string, string> fields, string name, params string[] wanted)
        {
            string raw;
            return (fields != null && fields.TryGetValue(name, out raw) ? Fields(raw, wanted) : null) ?? new Dictionary<string, string>();
        }

        private static int Skip(byte[] d, int i, int to)
        {
            while (i < to && (d[i] == ' ' || d[i] == '\n' || d[i] == '\r' || d[i] == '\t')) i++;
            return i;
        }

        /// <summary>The place after the closing quote, or -1.</summary>
        private static int StringEnd(byte[] d, int i, int to)
        {
            for (i++; i < to; i++)
            {
                if (d[i] == '\\') i++;
                else if (d[i] == '"') return i + 1;
            }
            return -1;
        }

        private static int ValueEnd(byte[] d, int i, int to)
        {
            if (i >= to) return -1;
            if (d[i] == '"') return StringEnd(d, i, to);
            if (d[i] != '{' && d[i] != '[')
            {
                while (i < to && d[i] != ',' && d[i] != '}' && d[i] != ']' && d[i] > ' ') i++;
                return i < to ? i : -1;
            }
            int depth = 0;
            while (i < to)
            {
                byte b = d[i];
                if (b == '"')
                {
                    i = StringEnd(d, i, to);
                    if (i < 0) return -1;
                    continue;
                }
                i++;
                if (b == '{' || b == '[') depth++;
                else if ((b == '}' || b == ']') && --depth == 0) return i;
            }
            return -1;
        }

        private static bool IsName(byte[] d, int from, int to, string name)
        {
            if (to - from != name.Length) return false;
            for (int i = 0; i < name.Length; i++) if (d[from + i] != name[i]) return false;
            return true;
        }

        // ---- the values --------------------------------------------------------

        /// <summary>A text, or null when the field is missing or something else.</summary>
        public static string Text(Dictionary<string, string> fields, string name)
        {
            string raw;
            if (fields == null || !fields.TryGetValue(name, out raw) || raw.Length < 2 || raw[0] != '"') return null;
            if (raw.IndexOf('\\') < 0) return raw.Substring(1, raw.Length - 2);
            var sb = new StringBuilder(raw.Length);
            for (int i = 1; i < raw.Length - 1; i++)
            {
                char c = raw[i];
                if (c != '\\') { sb.Append(c); continue; }
                c = raw[++i];
                int code;
                if (c == 'u' && i + 4 < raw.Length && int.TryParse(raw.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) { sb.Append((char)code); i += 4; }
                else sb.Append(c == 'n' ? '\n' : c == 't' ? '\t' : c == 'r' ? '\r' : c == 'b' || c == 'f' ? ' ' : c);
            }
            return sb.ToString();
        }

        public static long Number(Dictionary<string, string> fields, string name)
        {
            string raw;
            double n;
            if (fields == null || !fields.TryGetValue(name, out raw)) return 0;
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? (long)n : 0;
        }

        public static bool True(Dictionary<string, string> fields, string name)
        {
            string raw;
            return fields != null && fields.TryGetValue(name, out raw) && raw == "true";
        }

        /// <summary>Claude writes a time as milliseconds since 1970.</summary>
        public static DateTime Time(Dictionary<string, string> fields, string name)
        {
            long ms = Number(fields, name);
            return ms <= 0 || ms > 253402300799000 ? DateTime.MinValue : Epoch.AddMilliseconds(ms);
        }

        /// <summary>A time that is written out, as in the messages of a chat.</summary>
        public static DateTime WrittenTime(Dictionary<string, string> fields, string name)
        {
            DateTime t;
            const DateTimeStyles utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
            return DateTime.TryParse(Text(fields, name), CultureInfo.InvariantCulture, utc, out t) ? t : DateTime.MinValue;
        }
    }
}
