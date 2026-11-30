using System;
using System.Collections.Generic;
using System.Text;

namespace RouteSplit.V4
{
    public sealed class ImportItem
    {
        public string Type;      // domain | ip | process
        public string Value;
        public string Gateway;   // MainGateway | SecondaryGateway
        public bool Enabled = true;
        public string Source;
    }

    public sealed class ImportResult
    {
        public readonly List<ImportItem> Items = new List<ImportItem>();
        public readonly List<string> Invalid = new List<string>();
        public int TotalLines;
    }

    /// <summary>
    /// Generic text/CSV/JSON import parser for targets and exclusions.
    /// </summary>
    public static class Imports
    {
        private static readonly string[] TypeWords = new string[] { "domain", "host", "域名", "ip", "cidr", "process", "exe", "进程" };
        private static readonly string[] GatewayWords = new string[] { "main", "primary", "secondary", "backup", "main gateway", "secondary gateway", "主", "次", "主网关", "次网关", "1", "2" };

        public static ImportResult Parse(string text)
        {
            return Parse(text, Rules.GatewaySecondary);
        }

        public static ImportResult Parse(string text, string defaultGateway)
        {
            ImportResult result = new ImportResult();
            if (string.IsNullOrEmpty(text)) return result;
            text = text.TrimStart('\uFEFF');
            string trimmed = text.TrimStart();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                ParseJson(trimmed, defaultGateway, result);
                return result;
            }

            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                result.TotalLines++;
                string value;
                string gwHint;
                string typeHint;
                if (!ParseLine(line, out value, out typeHint, out gwHint))
                {
                    continue;
                }
                if (!AddValue(result, value, typeHint, gwHint, defaultGateway, "导入"))
                {
                    if (result.Invalid.Count < 60) result.Invalid.Add("行 " + (i + 1) + ": " + line.Trim());
                }
            }
            return result;
        }

        private static bool ParseLine(string rawLine, out string value, out string typeHint, out string gwHint)
        {
            value = null;
            typeHint = null;
            gwHint = null;
            string line = rawLine.Trim();
            if (line.Length == 0) return false;
            if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal)
                || line.StartsWith(";", StringComparison.Ordinal) || line.StartsWith("!", StringComparison.Ordinal)) return false;

            // strip inline comments: " # ..." / " // ..." / "\t#" / " ;#"
            int hash = line.IndexOf(" #", StringComparison.Ordinal);
            if (hash > 0) line = line.Substring(0, hash).Trim();
            int slashComment = line.IndexOf(" //", StringComparison.Ordinal);
            if (slashComment > 0) line = line.Substring(0, slashComment).Trim();
            if (line.Length == 0) return false;

            // hosts format: "0.0.0.0 domain" or "1.2.3.4 domain"
            string[] tokens = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2 && Rules.IsIpv4(tokens[0]) && tokens[1].IndexOf('.') > 0)
            {
                value = tokens[1];
                typeHint = "domain";
                return true;
            }

            char sep = line.IndexOf('\t') >= 0 ? '\t' : (line.IndexOf(';') >= 0 ? ';' : (line.IndexOf(',') >= 0 ? ',' : '\0'));
            if (sep != '\0')
            {
                string[] fields = line.Split(sep);
                List<string> parts = new List<string>();
                for (int i = 0; i < fields.Length; i++)
                {
                    string f = fields[i].Trim();
                    if (f.Length > 0) parts.Add(f);
                }
                if (parts.Count == 0) return false;
                if (parts.Count >= 2 && IsWord(parts[0], TypeWords))
                {
                    if (parts.Count >= 3 && IsWord(parts[2], GatewayWords)) gwHint = parts[2];
                    else if (parts.Count >= 2 && IsWord(parts[1], GatewayWords) && IsWord(parts[0], GatewayWords)) { }
                    value = parts[1];
                    typeHint = NormalizeTypeWord(parts[0]);
                    return true;
                }
                if (parts.Count >= 2 && IsWord(parts[1], GatewayWords))
                {
                    value = parts[0];
                    gwHint = parts[1];
                    return true;
                }
                value = parts[0];
                return true;
            }

            value = line;
            return true;
        }

        private static bool AddValue(ImportResult result, string value, string typeHint, string gwHint, string defaultGateway, string source)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string gateway = Rules.NormalizeGateway(gwHint, defaultGateway);
            string type = string.IsNullOrEmpty(typeHint) ? Rules.Classify(value) : NormalizeTypeWord(typeHint);
            string normalized;
            if (type == "process")
            {
                normalized = value.Trim().Trim('"');
                if (normalized.Length == 0) return false;
            }
            else if (type == "ip")
            {
                uint net;
                int prefix;
                if (!Rules.TryParseCidr(value.Trim(), out net, out prefix)) return false;
                normalized = prefix == 32 ? Rules.UintToIp(net) : Rules.UintToIp(net) + "/" + prefix;
            }
            else if (type == "domain")
            {
                normalized = Rules.NormalizeDomain(value);
                if (!Rules.ValidateDomainPattern(normalized)) return false;
            }
            else
            {
                return false;
            }

            for (int i = 0; i < result.Items.Count; i++)
            {
                ImportItem it = result.Items[i];
                if (string.Equals(it.Type, type, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(it.Value, normalized, StringComparison.OrdinalIgnoreCase)) return true;
            }
            result.Items.Add(new ImportItem
            {
                Type = type,
                Value = normalized,
                Gateway = gateway ?? Rules.GatewaySecondary,
                Enabled = true,
                Source = source
            });
            return true;
        }

        private static bool IsWord(string s, string[] words)
        {
            for (int i = 0; i < words.Length; i++) if (string.Equals(s, words[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string NormalizeTypeWord(string s)
        {
            string v = (s ?? "").Trim().ToLowerInvariant();
            if (v == "domain" || v == "host" || v == "域名") return "domain";
            if (v == "ip" || v == "cidr" || v == "网段") return "ip";
            if (v == "process" || v == "exe" || v == "进程") return "process";
            return v;
        }

        private static void ParseJson(string text, string defaultGateway, ImportResult result)
        {
            try
            {
                object root = Json.Parse(text);
                List<object> array = Json.AsList(root);
                if (array != null)
                {
                    AddJsonArray(result, array, defaultGateway);
                    return;
                }
                Dictionary<string, object> obj = Json.AsDict(root);
                if (obj == null) return;
                bool any = false;
                if (obj.ContainsKey("domains"))
                {
                    any = true;
                    List<object> domains = Json.List(obj, "domains");
                    for (int i = 0; i < domains.Count; i++)
                    {
                        Dictionary<string, object> d = Json.AsDict(domains[i]);
                        if (d != null)
                        {
                            string dom = Json.Str(d, "domain");
                            bool enabled = Json.Bool(d, "enabled", true);
                            if (enabled) AddValue(result, dom, "domain", null, defaultGateway, "JSON");
                        }
                        else if (domains[i] is string)
                        {
                            AddValue(result, (string)domains[i], "domain", null, defaultGateway, "JSON");
                        }
                    }
                }
                if (obj.ContainsKey("targets"))
                {
                    any = true;
                    List<object> targets = Json.List(obj, "targets");
                    for (int i = 0; i < targets.Count; i++)
                    {
                        Dictionary<string, object> t = Json.AsDict(targets[i]);
                        if (t == null) continue;
                        if (!Json.Bool(t, "enabled", true)) continue;
                        string type = Json.Str(t, "type", "domain");
                        string val = Json.Str(t, "value");
                        string gw = Json.Str(t, "resolveGateway");
                        if (string.Equals(type, "domain", StringComparison.OrdinalIgnoreCase)) type = "domain";
                        if (string.Equals(type, "ip", StringComparison.OrdinalIgnoreCase)) type = "ip";
                        if (string.Equals(type, "process", StringComparison.OrdinalIgnoreCase))
                        {
                            val = Json.Str(t, "processPath", val);
                            type = "process";
                        }
                        AddValue(result, val, type, gw, defaultGateway, "JSON");
                    }
                }
                string[] ruleKeys = new string[] { "rules", "wildcard_rules", "wildcards", "patterns", "items" };
                for (int k = 0; k < ruleKeys.Length; k++)
                {
                    if (!obj.ContainsKey(ruleKeys[k])) continue;
                    any = true;
                    List<object> rules = Json.List(obj, ruleKeys[k]);
                    for (int i = 0; i < rules.Count; i++)
                    {
                        Dictionary<string, object> r = Json.AsDict(rules[i]);
                        if (r != null)
                        {
                            if (!Json.Bool(r, "enabled", true)) continue;
                            string val = Json.Str(r, "pattern");
                            if (string.IsNullOrEmpty(val)) val = Json.Str(r, "domain");
                            if (string.IsNullOrEmpty(val)) val = Json.Str(r, "value");
                            AddValue(result, val, "domain", Json.Str(r, "gateway"), defaultGateway, "JSON");
                        }
                        else if (rules[i] is string)
                        {
                            AddValue(result, (string)rules[i], "domain", null, defaultGateway, "JSON");
                        }
                    }
                }
                if (!any)
                {
                    if (result.Invalid.Count < 60) result.Invalid.Add("JSON 结构不包含可导入的 domains/targets/rules 数组");
                }
            }
            catch (Exception ex)
            {
                if (result.Invalid.Count < 60) result.Invalid.Add("JSON 解析失败: " + ex.Message);
            }
        }

        private static void AddJsonArray(ImportResult result, List<object> array, string defaultGateway)
        {
            for (int i = 0; i < array.Count; i++)
            {
                Dictionary<string, object> d = Json.AsDict(array[i]);
                if (d != null)
                {
                    string val = Json.Str(d, "value");
                    if (string.IsNullOrEmpty(val)) val = Json.Str(d, "domain");
                    if (string.IsNullOrEmpty(val)) val = Json.Str(d, "pattern");
                    AddValue(result, val, Json.Str(d, "type"), Json.Str(d, "gateway"), defaultGateway, "JSON");
                }
                else if (array[i] is string)
                {
                    AddValue(result, (string)array[i], null, null, defaultGateway, "JSON");
                }
            }
        }
    }
}
