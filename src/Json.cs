using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RouteSplit.V4
{
    /// <summary>
    /// Minimal, dependency-free JSON reader/writer. Objects become
    /// Dictionary&lt;string,object&gt;, arrays List&lt;object&gt;, numbers long/double.
    /// </summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            Parser p = new Parser(text);
            return p.ParseDocument();
        }

        public static string Serialize(object value)
        {
            StringBuilder sb = new StringBuilder(256);
            Write(sb, value, false, 0);
            return sb.ToString();
        }

        public static string Pretty(object value)
        {
            StringBuilder sb = new StringBuilder(512);
            Write(sb, value, true, 0);
            return sb.ToString();
        }

        // ---------------- typed accessors ----------------
        public static Dictionary<string, object> AsDict(object o)
        {
            Dictionary<string, object> d = o as Dictionary<string, object>;
            return d;
        }

        public static List<object> AsList(object o)
        {
            List<object> l = o as List<object>;
            return l;
        }

        public static string Str(Dictionary<string, object> d, string key, string def)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                string s = v as string;
                if (s != null) return s;
                return Convert.ToString(v, CultureInfo.InvariantCulture);
            }
            return def;
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            return Str(d, key, null);
        }

        public static int Int(Dictionary<string, object> d, string key, int def)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                try
                {
                    if (v is long) return (int)(long)v;
                    if (v is double) return (int)(double)v;
                    return Convert.ToInt32(v, CultureInfo.InvariantCulture);
                }
                catch { }
            }
            return def;
        }

        public static long Long(Dictionary<string, object> d, string key, long def)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                try
                {
                    if (v is long) return (long)v;
                    if (v is double) return (long)(double)v;
                    return Convert.ToInt64(v, CultureInfo.InvariantCulture);
                }
                catch { }
            }
            return def;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool def)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                if (v is bool) return (bool)v;
                string s = v as string;
                if (s != null)
                {
                    bool b;
                    if (bool.TryParse(s, out b)) return b;
                    if (s == "1") return true;
                    if (s == "0") return false;
                }
                if (v is long) return (long)v != 0;
            }
            return def;
        }

        public static List<object> List(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v))
            {
                List<object> l = v as List<object>;
                if (l != null) return l;
            }
            return new List<object>();
        }

        public static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v))
            {
                return v as Dictionary<string, object>;
            }
            return null;
        }

        // ---------------- writer ----------------
        private static void Write(StringBuilder sb, object v, bool pretty, int indent)
        {
            if (v == null) { sb.Append("null"); return; }

            string s = v as string;
            if (s != null) { WriteString(sb, s); return; }

            if (v is bool) { sb.Append(((bool)v) ? "true" : "false"); return; }

            if (v is Dictionary<string, object>)
            {
                WriteObject(sb, (Dictionary<string, object>)v, pretty, indent);
                return;
            }
            if (v is IDictionary)
            {
                IDictionary id = (IDictionary)v;
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry e in id)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    NewLine(sb, pretty, indent + 1);
                    WriteString(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(pretty ? ": " : ":");
                    Write(sb, e.Value, pretty, indent + 1);
                }
                if (!first) NewLine(sb, pretty, indent);
                sb.Append('}');
                return;
            }
            if (v is IEnumerable)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in (IEnumerable)v)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    NewLine(sb, pretty, indent + 1);
                    Write(sb, item, pretty, indent + 1);
                }
                if (!first) NewLine(sb, pretty, indent);
                sb.Append(']');
                return;
            }
            if (v is long) { sb.Append(((long)v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is int) { sb.Append(((int)v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is short) { sb.Append(((short)v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is byte) { sb.Append(((byte)v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is ulong) { sb.Append(((ulong)v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is uint) { sb.Append(((uint)v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is DateTime)
            {
                WriteString(sb, ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                return;
            }
            double dbl;
            if (v is double || v is float || v is decimal)
            {
                dbl = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(dbl) || double.IsInfinity(dbl)) { sb.Append("null"); return; }
                sb.Append(dbl.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            throw new InvalidOperationException("Json.Serialize: unsupported type " + v.GetType().FullName);
        }

        private static void WriteObject(StringBuilder sb, Dictionary<string, object> d, bool pretty, int indent)
        {
            sb.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, object> kv in d)
            {
                if (!first) sb.Append(',');
                first = false;
                NewLine(sb, pretty, indent + 1);
                WriteString(sb, kv.Key);
                sb.Append(pretty ? ": " : ":");
                Write(sb, kv.Value, pretty, indent + 1);
            }
            if (!first) NewLine(sb, pretty, indent);
            sb.Append('}');
        }

        private static void NewLine(StringBuilder sb, bool pretty, int indent)
        {
            if (!pretty) return;
            sb.Append('\n');
            for (int i = 0; i < indent; i++) sb.Append("  ");
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        // ---------------- parser ----------------
        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s) { _s = s; }

            public object ParseDocument()
            {
                SkipWs();
                object v = ParseValue();
                SkipWs();
                if (_i < _s.Length) Fail("unexpected trailing characters");
                return v;
            }

            private void Fail(string msg)
            {
                int line = 1, col = 1;
                for (int k = 0; k < _i && k < _s.Length; k++)
                {
                    if (_s[k] == '\n') { line++; col = 1; } else col++;
                }
                throw new FormatException("JSON error at line " + line + ", column " + col + ": " + msg);
            }

            private void SkipWs()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _i++;
                    else break;
                }
            }

            private object ParseValue()
            {
                if (_i >= _s.Length) Fail("unexpected end of input");
                char c = _s[_i];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                if (Match("true")) return true;
                if (Match("false")) return false;
                if (Match("null")) return null;
                Fail("unexpected character '" + c + "'");
                return null;
            }

            private bool Match(string word)
            {
                if (_i + word.Length > _s.Length) return false;
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) return false;
                _i += word.Length;
                return true;
            }

            private Dictionary<string, object> ParseObject()
            {
                Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++; // {
                SkipWs();
                if (_i < _s.Length && _s[_i] == '}') { _i++; return d; }
                while (true)
                {
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != '"') Fail("expected property name");
                    string key = ParseString();
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != ':') Fail("expected ':'");
                    _i++;
                    SkipWs();
                    d[key] = ParseValue();
                    SkipWs();
                    if (_i >= _s.Length) Fail("unexpected end of object");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == '}') { _i++; return d; }
                    Fail("expected ',' or '}'");
                }
            }

            private List<object> ParseArray()
            {
                List<object> l = new List<object>();
                _i++; // [
                SkipWs();
                if (_i < _s.Length && _s[_i] == ']') { _i++; return l; }
                while (true)
                {
                    SkipWs();
                    l.Add(ParseValue());
                    SkipWs();
                    if (_i >= _s.Length) Fail("unexpected end of array");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == ']') { _i++; return l; }
                    Fail("expected ',' or ']'");
                }
            }

            private string ParseString()
            {
                _i++; // opening quote
                StringBuilder sb = new StringBuilder();
                while (true)
                {
                    if (_i >= _s.Length) Fail("unterminated string");
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (_i >= _s.Length) Fail("unterminated escape");
                        char e = _s[_i++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_i + 4 > _s.Length) Fail("bad \\u escape");
                                int code = 0;
                                for (int k = 0; k < 4; k++)
                                {
                                    char h = _s[_i + k];
                                    int hv;
                                    if (h >= '0' && h <= '9') hv = h - '0';
                                    else if (h >= 'a' && h <= 'f') hv = h - 'a' + 10;
                                    else if (h >= 'A' && h <= 'F') hv = h - 'A' + 10;
                                    else { Fail("bad \\u escape"); hv = 0; }
                                    code = (code << 4) + hv;
                                }
                                _i += 4;
                                sb.Append((char)code);
                                break;
                            default: Fail("bad escape '\\" + e + "'"); break;
                        }
                    }
                    else
                    {
                        if (c < 0x20) Fail("control character in string");
                        sb.Append(c);
                    }
                }
            }

            private object ParseNumber()
            {
                int start = _i;
                if (_i < _s.Length && _s[_i] == '-') _i++;
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                bool isFloat = false;
                if (_i < _s.Length && _s[_i] == '.')
                {
                    isFloat = true; _i++;
                    while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                }
                if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
                {
                    isFloat = true; _i++;
                    if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                    while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                }
                string num = _s.Substring(start, _i - start);
                if (num.Length == 0 || num == "-") Fail("bad number");
                if (!isFloat)
                {
                    long lv;
                    if (long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv)) return lv;
                }
                double dv;
                if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) return dv;
                Fail("bad number '" + num + "'");
                return null;
            }
        }
    }

    /// <summary>Small builders to keep JSON payload code readable under C# 5.</summary>
    public static class J
    {
        public static Dictionary<string, object> Obj(params object[] kv)
        {
            if (kv.Length % 2 != 0) throw new ArgumentException("J.Obj requires key/value pairs");
            Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < kv.Length; i += 2)
            {
                d[(string)kv[i]] = kv[i + 1];
            }
            return d;
        }

        public static Dictionary<string, object> Obj()
        {
            return new Dictionary<string, object>(StringComparer.Ordinal);
        }

        public static List<object> Arr(params object[] items)
        {
            return new List<object>(items);
        }

        public static Dictionary<string, object> Put(Dictionary<string, object> d, string key, object value)
        {
            d[key] = value;
            return d;
        }
    }
}
