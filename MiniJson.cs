using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace zgkk_sp_simulator
{
    // 一个够用的 JSON 读写：控制/状态文件都是扁平对象、标量值（数字/布尔/字符串/null）。
    // 解析结果里对象是 Dictionary<string,object>、数组是 List<object>、数字一律 double。
    // 存在的理由：DataContractJsonSerializer 对「任意键、要跟上一份合并」的控制表很别扭，
    // board_sim 是 self.control.update(data)，缺的键保持原值，必须按字典合并。
    public static class MiniJson
    {
        public static object Parse(string text)
        {
            int i = 0;
            object v = ParseValue(text, ref i);
            SkipWs(text, ref i);
            return v;
        }

        static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON 到头了");
            char c = s[i];
            switch (c)
            {
                case '{': return ParseObject(s, ref i);
                case '[': return ParseArray(s, ref i);
                case '"': return ParseString(s, ref i);
                case 't': Expect(s, ref i, "true"); return true;
                case 'f': Expect(s, ref i, "false"); return false;
                case 'n': Expect(s, ref i, "null"); return null;
                default: return ParseNumber(s, ref i);
            }
        }

        static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; // {
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                SkipWs(s, ref i);
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("对象里缺冒号");
                i++;
                d[key] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("对象没闭合");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; break; }
                throw new FormatException("对象里缺逗号");
            }
            return d;
        }

        static List<object> ParseArray(string s, ref int i)
        {
            var a = new List<object>();
            i++; // [
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return a; }
            while (true)
            {
                a.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("数组没闭合");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; break; }
                throw new FormatException("数组里缺逗号");
            }
            return a;
        }

        static string ParseString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') throw new FormatException("缺引号");
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\')
                {
                    if (i >= s.Length) break;
                    char e = s[i++];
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
                            if (i + 4 <= s.Length)
                            {
                                sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                i += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            throw new FormatException("字符串没闭合");
        }

        static object ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && ("+-0123456789.eE".IndexOf(s[i]) >= 0)) i++;
            string num = s.Substring(start, i - start);
            double d;
            if (!double.TryParse(num, NumberStyles.Any, CultureInfo.InvariantCulture, out d))
                throw new FormatException("数字解析失败：" + num);
            return d;
        }

        static void Expect(string s, ref int i, string word)
        {
            if (i + word.Length > s.Length || s.Substring(i, word.Length) != word)
                throw new FormatException("期望 " + word);
            i += word.Length;
        }

        static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r')) i++;
        }

        // ---------- 写 ----------

        public static string Write(Dictionary<string, object> obj)
        {
            var sb = new StringBuilder();
            WriteObject(sb, obj, 0);
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, object v, int indent)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is string) { WriteString(sb, (string)v); return; }
            if (v is Dictionary<string, object>) { WriteObject(sb, (Dictionary<string, object>)v, indent); return; }
            if (v is IEnumerable<object>)
            {
                sb.Append('[');
                bool first = true;
                foreach (object e in (IEnumerable<object>)v) { if (!first) sb.Append(", "); first = false; WriteValue(sb, e, indent); }
                sb.Append(']');
                return;
            }
            // 数字
            if (v is int || v is long) { sb.Append(Convert.ToInt64(v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is double || v is float)
            {
                double d = Convert.ToDouble(v);
                if (d == Math.Floor(d) && !double.IsInfinity(d))
                    sb.Append(((long)d).ToString(CultureInfo.InvariantCulture)); // 跟 json.dump 对整数的样子一致
                else
                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            WriteString(sb, v.ToString());
        }

        static void WriteObject(StringBuilder sb, Dictionary<string, object> obj, int indent)
        {
            sb.Append("{\n");
            int n = 0;
            string pad = new string(' ', (indent + 1) * 2);
            foreach (var kv in obj)
            {
                if (n++ > 0) sb.Append(",\n");
                sb.Append(pad);
                WriteString(sb, kv.Key);
                sb.Append(": ");
                WriteValue(sb, kv.Value, indent + 1);
            }
            sb.Append('\n');
            sb.Append(new string(' ', indent * 2));
            sb.Append('}');
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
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
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // 脚本模式的命令行参数
    public class ScriptOptions
    {
        public string Port = "COM1";
        public string ControlPath;
        public string StatusPath;
        public string Mode = "pump";
        public int Step = 900;
        public int IntervalMs = 100;
        public double BubblePerSec = 0.0;
        public int InitialAdc = 0;
        public int PopAdc = 0;
        public int ReseatAdc = 0;

        // 没有 --script 就返回 null（照旧走原来的模式）。
        public static ScriptOptions Parse(string[] args)
        {
            if (args == null || Array.IndexOf(args, "--script") < 0) return null;
            var o = new ScriptOptions();
            string dir = null, control = null, status = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string next = i + 1 < args.Length ? args[i + 1] : null;
                if (a.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && !a.StartsWith("--")) o.Port = a.ToUpperInvariant();
                else if (a == "--script") { dir = next; i++; }
                else if (a == "--control") { control = next; i++; }
                else if (a == "--status") { status = next; i++; }
                else if (a == "--mode") { o.Mode = next; i++; }
                else if (a == "--step") { o.Step = ParseInt(next, o.Step); i++; }
                else if (a == "--interval-ms") { o.IntervalMs = ParseInt(next, o.IntervalMs); i++; }
                else if (a == "--bubble-per-sec") { o.BubblePerSec = ParseDouble(next, o.BubblePerSec); i++; }
                else if (a == "--initial-adc") { o.InitialAdc = ParseInt(next, o.InitialAdc); i++; }
                else if (a == "--pop-adc") { o.PopAdc = ParseInt(next, o.PopAdc); i++; }
                else if (a == "--reseat-adc") { o.ReseatAdc = ParseInt(next, o.ReseatAdc); i++; }
            }
            string baseDir = dir ?? ".";
            o.ControlPath = control ?? System.IO.Path.Combine(baseDir, "control.json");
            o.StatusPath = status ?? System.IO.Path.Combine(baseDir, "status.json");
            return o;
        }

        static int ParseInt(string s, int dflt) { int v; return int.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : dflt; }
        static double ParseDouble(string s, double dflt) { double v; return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : dflt; }
    }
}
