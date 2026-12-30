using System;
using System.Collections.Generic;
using System.IO;

namespace zgkk_sp_simulator
{
    // 读校验台（Debug 版）写的小文件：传感器通道、继电器分工、这次测量填的内容。所有机型共用一个。只读不写。写的那一头是 zgkk equipmentApp/Utils/SimSync.cs。
    public class StationSync
    {
        public const string FileName = "sim_sync.json";   // 在校验台 exe 同目录

        readonly string path;
        DateTime seen;

        public double SetMPa { get; private set; }     // 安全阀，0 = 这次不是安全阀
        public double SetPa { get; private set; }      // 呼吸阀，传感器一侧，负的 = 负压方向，0 = 这次不是呼吸阀
        public double PopPct { get; private set; }     // 这次起跳点定在要求的百分之几（继电器测试不该起跳），0 = 没写，用参数表里的
        public double ClampMin { get; private set; }   // 所需夹紧压力 MPa，0 = 没写
        public double ClampAt { get; private set; }    // 校验台夹到多少才停（所需的 110%），0 = 没写
        // 校验台的传感器列表，一个命令码一行。From / To 是 NaN = 没写量程，用模拟器自己的
        public List<ChanRow> Sensors { get; private set; }
        public Dictionary<string, double> Jobs { get; private set; }   // dy_supply 等 → 哪一路 DY，空 = 校验台没配继电器
        public string Inputs { get; private set; }     // 填的其他内容，只用来显示
        public string Valve { get; private set; }
        public string Type { get; private set; }       // offline / online / breath，对应「台子」；空 = 没写
        public string Unit { get; private set; }       // MPa、bar、psi、kgf/cm²、Pa、kPa
        public string Test { get; private set; }       // 这次测什么，只用来显示
        public bool? Auto { get; private set; }        // true = 校验台自动控继电器，false = 人升压
        public string Run { get; private set; }        // 同一次测量里不变：只有「测什么」变了的时候不重设参数

        // path 空 = 不同步
        public StationSync(string path) { this.path = path ?? ""; Valve = Type = Unit = Test = Run = Inputs = ""; Sensors = new List<ChanRow>(); Jobs = new Dictionary<string, double>(); }

        public bool On { get { return path.Length > 0; } }

        static double Num(Dictionary<string, object> d, string key) { object v; return d.TryGetValue(key, out v) && v is double ? (double)v : 0; }

        static string Str(Dictionary<string, object> d, string key) { object v; return d.TryGetValue(key, out v) && v is string ? (string)v : ""; }

        static List<ChanRow> ReadSensors(Dictionary<string, object> d)
        {
            var list = new List<ChanRow>();
            object o;
            if (!d.TryGetValue("sensors", out o) || !(o is List<object>)) return list;
            foreach (object one in (List<object>)o)
            {
                var s = one as Dictionary<string, object>;
                ChanKind kind;
                if (s == null || !Enum.TryParse(Str(s, "kind"), out kind)) continue;
                object from, to, inv;
                s.TryGetValue("from", out from); s.TryGetValue("to", out to); s.TryGetValue("invert", out inv);
                var r = new ChanRow { Op = Str(s, "op"), Kind = kind, Invert = inv is bool && (bool)inv, From = from is double ? (double)from : double.NaN, To = to is double ? (double)to : double.NaN, Station = true };
                if (r.OpCode > 0) list.Add(r);
            }
            return list;
        }

        // 换上校验台的传感器：命令码以校验台为准，已有的「这一路的状态」留着；校验台没有的、又不撞命令码和种类的行（气泵压力之类）留着
        public static List<ChanRow> Merge(List<ChanRow> mine, List<ChanRow> station)
        {
            var rows = new List<ChanRow>();
            foreach (ChanRow s in station)
            {
                ChanRow old = mine.Find(r => r.OpCode == s.OpCode && r.Kind == s.Kind) ?? mine.Find(r => r.Kind == s.Kind);
                var row = new ChanRow { Op = s.Op, Kind = s.Kind, Invert = s.Invert, From = s.From, To = s.To, Station = true };
                if (old != null && old.OpCode == s.OpCode) row.Fault = old.Fault;
                if (double.IsNaN(row.From) || double.IsNaN(row.To)) { row.From = old == null ? 0 : old.From; row.To = old == null ? 1 : old.To; }
                else if (s.Kind == ChanKind.Flow)
                {
                    // 校验台流量计的读数不是 m³/h，量程没法直接用：满量程用模拟器自己的，零点位置跟校验台对齐
                    double full = old != null && old.To > 0 ? old.To : 100;
                    row.To = full;
                    row.From = s.To == 0 ? 0 : full * s.From / s.To;
                }
                rows.Add(row);
            }
            foreach (ChanRow r in mine)
                if (!r.Station && !station.Exists(s => s.OpCode == r.OpCode || s.Kind == r.Kind)) rows.Add(r);
            return rows;
        }

        // true = 校验台新写了一次。文件没有、写到一半、内容不对，都当没有，下次再看
        public bool Poll()
        {
            if (!On) return false;
            try
            {
                DateTime t = File.GetLastWriteTimeUtc(path);
                if (t == seen || !File.Exists(path)) return false;
                string text;
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))   // 不挡校验台写
                using (var r = new StreamReader(f)) text = r.ReadToEnd();
                var d = MiniJson.Parse(text) as Dictionary<string, object>;
                if (d == null) return false;
                double mpa = Num(d, "set_mpa"), pa = Num(d, "set_pa");
                string type = Str(d, "type");
                if (!(mpa > 0) && pa == 0 && type.Length == 0) return false;
                seen = t;
                SetMPa = Math.Max(0, mpa); SetPa = pa; PopPct = Num(d, "pop_pct"); ClampMin = Num(d, "clamp_min"); ClampAt = Num(d, "clamp_at");
                object auto;
                Valve = Str(d, "valve"); Type = type; Unit = Str(d, "unit"); Test = Str(d, "test"); Run = Str(d, "run");
                Auto = d.TryGetValue("auto", out auto) && auto is bool ? (bool?)auto : null;
                Sensors = ReadSensors(d);
                Jobs = new Dictionary<string, double>();
                object o;
                if (d.TryGetValue("relay", out o) && o is Dictionary<string, object>)
                    foreach (string job in new[] { "supply", "vent", "clamp", "release" }) Jobs["dy_" + job] = Num((Dictionary<string, object>)o, job);
                var said = new List<string>();
                if (d.TryGetValue("inputs", out o) && o is Dictionary<string, object>)
                    foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)o) said.Add(kv.Key + " " + kv.Value);
                Inputs = string.Join("，", said.ToArray());
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (FormatException) { return false; }
            catch (ArgumentException) { return false; }       // 路径不成样子
            catch (NotSupportedException) { return false; }
        }
    }
}
