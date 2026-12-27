using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace zgkk_sp_simulator
{
    public enum Verdict { Ok, Doubt, Wrong }

    // 上位机发来的一条命令和核对结果。Rx 为空 = 不是某一条命令的问题，是该发没发（比如到压了还不断给压）
    public class CmdRecord
    {
        public DateTime Time = DateTime.Now;
        public string Rx = "", Tx = "", Meaning = "", Problem = "";
        public Verdict Verdict;
        public bool Poll;      // 读传感器、读继电器、查气泵：一直在轮询的

        public void Blame(Verdict v, string why)
        {
            if (string.IsNullOrEmpty(why)) return;
            if (v > Verdict) Verdict = v;
            Problem += (Problem.Length > 0 ? "；" : "") + why;
        }

        public string VerdictText { get { return Verdict == Verdict.Wrong ? "错" : Verdict == Verdict.Doubt ? "注意" : "对"; } }
    }

    // 核对上位机（zgkk 校验台、气泵上位机）发来的命令对不对，记下来给界面看，并写日志文件。
    // 这里判的是字节（协议出处 zgkk docs/数采板通信协议.md）；动作该不该做由 BenchModel 判，结果并进同一条记录。
    public class CmdAudit
    {
        readonly object gate = new object();
        readonly List<CmdRecord> fresh = new List<CmdRecord>();
        readonly string logDir;       // null = 不写文件
        public volatile bool KeepPolls;   // 没问题的轮询要不要也显示、写进日志
        public int Total, Wrong, Doubt;
        public string LastProblem = "";
        readonly List<string> problems = new List<string>();   // 最近的几条，写进状态文件
        public List<object> Problems { get { lock (gate) return problems.ConvertAll(s => (object)s); } }

        public CmdAudit(string logDir) { this.logDir = logDir; }

        public static string Hex(byte[] b)
        {
            if (b == null) return "";
            var s = new StringBuilder();
            foreach (byte x in b) s.Append(s.Length > 0 ? " " : "").Append(x.ToString("X2"));
            return s.ToString();
        }

        // 一条完整的命令只看字节：是什么意思、有没有写错
        public static CmdRecord Check(byte[] f)
        {
            var r = new CmdRecord { Rx = Hex(f) };
            int op = f[0], arg = f.Length > 1 ? f[1] : 0;
            switch (op)
            {
                case 0x11: r.Meaning = "读继电器"; r.Poll = true; break;
                case 0x12:
                    r.Meaning = "写继电器：" + RelayText(arg);
                    if ((arg & 0x80) != 0) r.Blame(Verdict.Wrong, "bit7 没有对应的继电器，应为 0");
                    break;
                case PumpUnit.CmdRun:
                    r.Meaning = arg == 0 ? "气泵停止" : "气泵启动";
                    if (arg > 1) r.Blame(Verdict.Wrong, "启停只能是 01 或 00，发来 " + arg.ToString("X2"));
                    break;
                case PumpUnit.CmdFlow:
                    r.Meaning = "气泵流量设为 " + arg + "（占空比 " + Math.Min(arg, 99) + "%）";
                    if (arg > 100) r.Blame(Verdict.Wrong, "流量只能是 0~100，板子会按 100 算");
                    break;
                case PumpUnit.CmdStatus: r.Meaning = "查气泵状态"; r.Poll = true; break;
                case 0x10: r.Meaning = "气泡计数清零"; break;
                default: r.Meaning = "读通道 " + op.ToString("X2"); r.Poll = true; break;
            }
            return r;
        }

        // 协议里有的单字节命令：01~09 通道、0A 旧板气泡清零、10 新板气泡清零
        public static bool InProtocol(int op) { return op >= 1 && op <= 0x0A || op == 0x10 || op == 0x11 || op == 0x12 || PumpUnit.Owns(op); }

        static string RelayText(int bits)
        {
            var on = new List<string>();
            for (int i = 0; i < BenchModel.DyNumbers.Length; i++) if ((bits >> i & 1) == 1) on.Add("DY" + BenchModel.DyNumbers[i]);
            return on.Count == 0 ? "全断" : string.Join("、", on.ToArray());
        }

        public void Add(CmdRecord r)
        {
            lock (gate)
            {
                if (r.Rx.Length > 0) Total++;
                if (r.Verdict == Verdict.Wrong) Wrong++;
                if (r.Verdict == Verdict.Doubt) Doubt++;
                if (r.Verdict != Verdict.Ok)
                {
                    LastProblem = (r.Rx.Length > 0 ? r.Rx + "：" : "") + r.Problem;
                    problems.Add(r.Time.ToString("HH:mm:ss.fff") + " " + r.VerdictText + " " + LastProblem);
                    if (problems.Count > 20) problems.RemoveAt(0);
                }
                if (r.Poll && r.Verdict == Verdict.Ok && !KeepPolls) return;
                fresh.Add(r);
                if (fresh.Count > 2000) fresh.RemoveAt(0);
                Log(r);
            }
        }

        // 不成一条命令的字节
        public void Garbage(byte[] rx, string why)
        {
            var r = new CmdRecord { Rx = Hex(rx), Meaning = "不成命令，没回" };
            r.Blame(Verdict.Wrong, why);
            Add(r);
        }

        // 该发没发
        public void Missing(Verdict v, string why)
        {
            var r = new CmdRecord { Meaning = "没有收到该发的命令" };
            r.Blame(v, why);
            Add(r);
        }

        // 界面每一拍来取一次新记录
        public List<CmdRecord> Take() { lock (gate) { var l = new List<CmdRecord>(fresh); fresh.Clear(); return l; } }

        public void Clear() { lock (gate) { Total = Wrong = Doubt = 0; LastProblem = ""; problems.Clear(); fresh.Clear(); } }

        public string LogDir { get { return logDir; } }

        void Log(CmdRecord r)
        {
            if (logDir == null) return;
            try
            {
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "命令_" + r.Time.ToString("yyyyMMdd") + ".log"),
                    string.Join(" | ", r.Time.ToString("HH:mm:ss.fff"), r.VerdictText, r.Rx, r.Tx, r.Meaning, r.Problem) + "\r\n", Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
