using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace zgkk_sp_simulator
{
    // 一个命令码上接的是什么
    // 设置文件里存的是序号：新的只能加在最后，前面的不能动
    public enum ChanKind { Pressure, Hydraulic, Lift, Flow, Sound, Temp, BubbleCount, BubbleReset, Fixed, None, PumpPressure, PumpFlow }

    // 这一路现在的毛病
    public enum ChanFault { Ok, Zero, Full, Silent, Drift }

    // 通道表的一行
    [DataContract]
    public class ChanRow
    {
        [DataMember] public string Op = "";        // 命令码，十六进制
        [DataMember] public ChanKind Kind = ChanKind.Fixed;
        [DataMember] public double From, To;       // 量程；固定值那一行 From 就是要回的数
        [DataMember] public bool Invert;           // 校验台把这只传感器当「翻转」读：满值 - 读数
        [DataMember] public ChanFault Fault = ChanFault.Ok;
        // 位移 / 流量 / 声音是每一拍按阀门状态算的，手改的原始值没法写回模型：先回手改的值，
        // 模型里这一路的值一变（阀门动了）就自己清掉，接着跟模型。不存盘。
        // 其余的（压力、液压、温度、气泡数、固定值）手改时直接改模型，用不到这个
        public int? Manual;
        public bool Station;                       // 从校验台同步来的行，不能改（状态、原始值除外）。不存盘
        public double ManualBase;

        public const int RawMax = 32767;

        public bool IsManual { get { return Manual.HasValue; } }

        // 手改了原始值之后要不要「先回着、阀门一动就恢复」；其余的直接写进模型
        public bool HoldsManual { get { return Kind == ChanKind.Lift || Kind == ChanKind.Flow || Kind == ChanKind.Sound || Kind == ChanKind.PumpPressure || Kind == ChanKind.PumpFlow; } }

        // 原始值换回物理量：Raw() 的反过来（不算抖动和故障）
        public double FromRaw(int raw)
        {
            if (Invert) raw = RawMax - raw;
            double f = Math.Max(0, Math.Min(1, (double)raw / RawMax));
            return From + f * (To - From);
        }

        public static readonly string[] KindNames = { "校验压力", "液压压力", "位移", "流量计", "声音", "温度计", "气泡计数", "气泡置零", "固定值", "-", "气泵压力", "气泵流量" };   // "-" = 这个命令码不接东西
        public static readonly string[] FaultNames = { "正常", "断线（回 0）", "顶到满值", "不回包", "零点漂了 +2%" };

        public int OpCode { get { int v; return int.TryParse(Op, NumberStyles.HexNumber, null, out v) ? v : -1; } }
        public bool HasRange { get { return Kind != ChanKind.BubbleCount && Kind != ChanKind.BubbleReset && Kind != ChanKind.Fixed && Kind != ChanKind.None; } }

        public string Unit(BenchModel m)
        {
            switch (Kind)
            {
                case ChanKind.Pressure: return m.PressureUnit;
                case ChanKind.Hydraulic: return "MPa";
                case ChanKind.Lift: return "mm";
                case ChanKind.Flow: return "m³/h";
                case ChanKind.Sound: return "dB";
                case ChanKind.Temp: return "℃";
                case ChanKind.PumpPressure: return "kPa";
                case ChanKind.PumpFlow: return "L/min";
                case ChanKind.BubbleCount: return "个";
                default: return "";
            }
        }

        public double Value(BenchModel m)
        {
            switch (Kind)
            {
                case ChanKind.Pressure: return m.Pressure;
                case ChanKind.Hydraulic: return m.Hydraulic;
                case ChanKind.Lift: return m.Lift;
                case ChanKind.Flow: return m.Flow;
                case ChanKind.Sound: return m.Sound;
                case ChanKind.Temp: return m.OutletTempC;
                case ChanKind.PumpPressure: return m.PumpKpa;
                case ChanKind.PumpFlow: return m.PumpLpm;
                case ChanKind.BubbleCount: return m.Bubbles;
                default: return 0;
            }
        }

        public bool OverRange(BenchModel m)
        {
            if (!HasRange) return false;
            double v = Value(m);
            return v > Math.Max(From, To) || v < Math.Min(From, To);
        }

        // 回给校验台的原始值；-1 = 这一路不回包。换算是校验台那边线性换算的反过来，见 zgkk docs/数采板通信协议.md
        public int Raw(BenchModel m, int jitter, Random rnd)
        {
            if (Manual.HasValue)
            {
                // 模型里这一路的值变了（阀门动了）就放掉手改的值
                if (Math.Abs(Value(m) - ManualBase) <= Math.Abs(To - From) * 1e-4) return Clamp16(Manual.Value);
                Manual = null;
            }
            if (Fault == ChanFault.Silent) return -1;
            if (Kind == ChanKind.None) return 0;   // 不接东西：回 00 00，跟通道表里没有的命令码一样
            if (Kind == ChanKind.Fixed) return Clamp16((int)Math.Round(From));
            if (Kind == ChanKind.BubbleReset) return 0;
            if (Kind == ChanKind.BubbleCount) return Clamp16(m.Bubbles);
            if (Fault == ChanFault.Zero) return 0;
            if (Fault == ChanFault.Full) return RawMax;
            double f = To == From ? 0 : (Value(m) - From) / (To - From);
            if (Fault == ChanFault.Drift) f += 0.02;
            int raw = (int)Math.Round(Math.Max(0, Math.Min(1, f)) * RawMax);
            if (jitter > 0) raw = Math.Max(0, Math.Min(RawMax, raw + rnd.Next(-jitter, jitter + 1)));
            return Invert ? RawMax - raw : raw;
        }

        static int Clamp16(int v) { return Math.Max(0, Math.Min(0xFFFF, v)); }
    }

    // 参数表里的一行：分组、键、显示名、单位、哪种台子有
    public class ParamDef
    {
        public string Group, Key, Name, Unit;
        public Func<BenchModel, bool> For;
        public bool AllowNegative;
        public string[] Choices;       // 不为 null = 下拉选，存的是第几项
        public bool IsPick { get { return IsDy || Choices != null; } }
        public bool IsDy { get { return Key.StartsWith("dy_"); } }
    }

    // 一种台子的全部设置
    [DataContract]
    public class BenchSetup
    {
        [DataMember] public Dictionary<string, double> P = new Dictionary<string, double>();
        [DataMember] public List<ChanRow> Rows = new List<ChanRow>();
        // 参数表每一行【－】【＋】选的倍数，键是参数的键；没记过的是 1 倍
        [DataMember] public Dictionary<string, double> Mult = new Dictionary<string, double>();
        // 默认通道表的版本。旧的设置文件没有这一项（0），读进来时补上后来加的通道
        [DataMember] public int RowsVer;
    }

    // 整个程序存在 bench_settings.json 里的东西：三种台子各一份，加上上次用的台子 / 模式 / 单位 / 串口
    [DataContract]
    public class BenchSettings
    {
        [DataMember] public BenchKind Kind = BenchKind.SafetyOnline;
        [DataMember] public DriveMode Mode = DriveMode.Hand;
        [DataMember] public int Unit;
        [DataMember] public string Port = "";
        [DataMember] public string SyncFile = "";   // 校验台写整定压力的文件，空 = 不同步，见 StationSync
        // 窗口上次的位置和大小（没最大化时的），WinW = 0 表示还没存过
        [DataMember] public int WinX, WinY, WinW, WinH;
        [DataMember] public bool WinMax;
        [DataMember] public Dictionary<BenchKind, BenchSetup> Benches = new Dictionary<BenchKind, BenchSetup>();

        static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bench_settings.json");
        static readonly DataContractJsonSerializer Json = new DataContractJsonSerializer(typeof(BenchSettings));

        public static BenchSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    using (FileStream f = File.OpenRead(FilePath))
                    {
                        var s = (BenchSettings)Json.ReadObject(f);
                        if (s.Benches == null) s.Benches = new Dictionary<BenchKind, BenchSetup>();
                        return s;
                    }
            }
            catch (Exception ex) { Console.WriteLine("bench_settings.json 读不了，用默认值：" + ex.Message); }
            return new BenchSettings();
        }

        public void Save()
        {
            try { using (FileStream f = File.Create(FilePath)) Json.WriteObject(f, this); }
            catch (Exception ex) { Console.WriteLine("bench_settings.json 没存上：" + ex.Message); }
        }

        // 这种台子的设置；没存过，或者后来的版本多了参数，用默认值补齐
        public BenchSetup Of(BenchKind kind)
        {
            BenchSetup s;
            if (!Benches.TryGetValue(kind, out s) || s == null) Benches[kind] = s = new BenchSetup();
            if (s.P == null) s.P = new Dictionary<string, double>();
            s.P.Remove("bubN"); s.P.Remove("bubVol");   // 旧设置里的「泄漏程度」，已经不用
            foreach (KeyValuePair<string, double> d in BenchConfig.DefaultParams(kind))
                if (!s.P.ContainsKey(d.Key)) s.P[d.Key] = d.Value;
            if (s.Rows == null || s.Rows.Count == 0) s.Rows = BenchConfig.DefaultRows(kind);
            else if (s.RowsVer < 1)
                foreach (ChanRow r in BenchConfig.PumpRows(kind))   // 命令码已经被占用的不动
                    if (!s.Rows.Any(o => o.OpCode == r.OpCode || o.Kind == r.Kind)) s.Rows.Add(r);
            s.RowsVer = 1;
            // 板子没有 DY7；旧设置里选了它的改成不用
            foreach (Act a in Enum.GetValues(typeof(Act)))
                if (s.P[BenchModel.DyKey(a)] == 7) s.P[BenchModel.DyKey(a)] = 0;
            if (s.Mult == null) s.Mult = new Dictionary<string, double>();   // 旧的 json 里没有这一项
            return s;
        }

        public void RestoreDefaults(BenchKind kind) { Benches.Remove(kind); }
    }

    public static class BenchConfig
    {
        public static readonly string[] BenchNames = { "安全阀在线", "安全阀离线", "呼吸阀" };
        public static readonly string[] ModeNames = { "我来点", "跟校验台", "自己走" };
        public static readonly string[] ModeTips =
        {
            "按钮你来点；再点一下同一个按钮 = 停住保压",
            "按钮变灰：校验台的继电器通了哪一路，就等于按着哪个按钮",
            "按钮变灰：模拟器自己连续起跳 3 次，然后停在密封压力保压",
        };

        // 显示单位（只管模拟器自己怎么显示，回给校验台的原始值不变）：名字、从 MPa 换过去乘的数、小数位
        public static readonly string[] UnitNames = { "MPa", "bar", "psi", "kgf/cm²（公斤）" };
        public static readonly string[] UnitShort = { "MPa", "bar", "psi", "kgf/cm²" };
        public static readonly double[] UnitFactor = { 1, 10, 145.038, 10.1972 };
        public static readonly string[] UnitFormat = { "0.000", "0.00", "0.0", "0.00" };

        static bool Any(BenchModel m) { return true; }
        static bool Offline(BenchModel m) { return m.IsOffline; }
        static bool Safety(BenchModel m) { return !m.IsBreath; }

        public static readonly string[] RelayFaultNames = { "正常", "探不到板子", "写不进", "给压阀不动作", "泄压阀不动作", "给压阀关不上" };
        public static readonly string[] PumpToNames = { "自己一路", "校验气路" };
        public static readonly string[] PumpFaultNames = { "正常", "黄线断开", "泵不转" };

        static ParamDef Pick(string group, string key, string name, string[] choices) { return new ParamDef { Group = group, Key = key, Name = name, Unit = "", For = Any, Choices = choices }; }

        static ParamDef D(string group, string key, string name, string unit, Func<BenchModel, bool> f = null, bool neg = false)
        {
            return new ParamDef { Group = group, Key = key, Name = name, Unit = unit, For = f ?? Any, AllowNegative = neg };
        }

        // 参数表的全部行。单位写 "P" 的跟着台子走（MPa / Pa）
        public static readonly ParamDef[] Defs =
        {
            D("气路", "src", "气源压力", "P"),
            D("气路", "vol", "被充容积", "L"),
            D("气路", "dIn", "给压孔径", "mm"),
            D("气路", "dOut", "泄压孔径", "mm"),
            // 漏气只掉压力，不出气泡（气泡由人点【气泡 +1】）：试校验台的自动补压
            D("气路", "pipeLeak", "管路漏压", "P/分"),
            D("气路", "hydMax", "液压上限", "MPa", Offline),
            D("气路", "hydRise", "液压上升速度", "MPa/s", Offline),
            D("气路", "clampMin", "至少要夹到", "MPa", Offline),
            D("气路", "hydLeak", "液压漏压", "MPa/分", Offline),
            D("被测阀门", "set", "整定压力", "P"),
            D("被测阀门", "reseat", "回座压力", "P"),
            // 选了校验台的同步文件才用：130 = 校验台升到 120% 阀门还不开
            D("被测阀门", "popPct", "实际起跳 = 要求的", "%"),
            D("被测阀门", "dValve", "开启后的通径", "mm"),
            D("被测阀门", "lift", "开启高度", "mm"),
            D("被测阀门", "sealPct", "密封压力", "% 整定"),
            // 温度判开用：蒸汽填 180 这类、液氮填 -196，填成和环境温度一样就是空气（温度不变）
            D("被测阀门", "mediumT", "排放介质温度", "℃", Safety, true),
            D("被测阀门", "tRise", "出口温度响应", "秒", Safety),
            D("继电器分工", BenchModel.DyKey(Act.Supply), "给压", ""),
            D("继电器分工", BenchModel.DyKey(Act.Vent), "泄压", ""),
            D("继电器分工", BenchModel.DyKey(Act.Clamp), "夹紧（液压输出）", "", Offline),
            D("继电器分工", BenchModel.DyKey(Act.Release), "松开（液压回油）", "", Offline),
            Pick("继电器分工", "relayFault", "继电器故障", RelayFaultNames),
            Pick("气泵（PWM）", "pumpTo", "气泵接到", PumpToNames),
            D("气泵（PWM）", "pumpPwm", "手动启动占空比", "%"),
            D("气泵（PWM）", "pumpRpm", "全速转速", "r/min"),
            D("气泵（PWM）", "pumpTank", "自己一路的容积", "L"),
            D("气泵（PWM）", "pumpLeak", "自己一路的漏气", "L/min/kPa"),
            Pick("气泵（PWM）", "pumpFault", "气泵故障", PumpFaultNames),
            D("环境和干扰", "tAmb", "环境温度", "℃", null, true),
            D("环境和干扰", "sBase", "环境噪声", "dB"),
            D("环境和干扰", "jitter", "读数抖动", "±个数"),
            D("环境和干扰", "delay", "回包延迟", "ms"),
            D("环境和干扰", "safeP", "人体安全压力", "MPa", Offline),
        };

        public static Dictionary<string, double> DefaultParams(BenchKind kind)
        {
            bool br = kind == BenchKind.Breath;
            // 继电器分工的默认值跟校验台 Sensor_relay.Config 一样：DY1 给压、DY2 泄压、DY3 液压输出、DY4 液压回油
            return new Dictionary<string, double>
            {
                // 安全阀：20 L 的容积配 3 mm 的给压孔，约 9 秒升到 1 MPa；起跳后阀门开着大约半秒，校验台来得及看到位移
                { "src", br ? 6000 : 2.0 }, { "vol", br ? 50 : 20 }, { "dIn", br ? 4 : 3 }, { "dOut", br ? 8 : 6 },
                { "hydMax", 16 }, { "hydRise", 4 },
                { "set", br ? 1500 : 1.0 }, { "reseat", br ? 1200 : 0.9 }, { "dValve", br ? 20 : 6 }, { "lift", 4 },
                { "sealPct", 90 }, { "popPct", 100 },
                { BenchModel.DyKey(Act.Supply), 1 }, { BenchModel.DyKey(Act.Vent), 2 }, { BenchModel.DyKey(Act.Clamp), 3 }, { BenchModel.DyKey(Act.Release), 4 },
                { "mediumT", 25 }, { "tRise", 1 },
                { "tAmb", 25 }, { "sBase", 45 }, { "jitter", 0 }, { "delay", 0 }, { "safeP", 0.01 },
                { "pipeLeak", 0 }, { "hydLeak", 0 }, { "clampMin", 0.1 }, { "relayFault", 0 },
                // 气泵在呼吸阀台子上就是供气的，安全阀台子上单独一路（它最高只有 57.5 kPa）
                { "pumpTo", br ? 1 : 0 }, { "pumpPwm", 0 }, { "pumpRpm", 6000 }, { "pumpTank", 0.5 }, { "pumpLeak", 0.02 }, { "pumpFault", 0 },
            };
        }

        static ChanRow R(string op, ChanKind kind, double from = 0, double to = 0) { return new ChanRow { Op = op, Kind = kind, From = from, To = to }; }

        // 气泵的压力、流量：气泵自己只报转速，这两路是另接的传感器。01、03 跟气泵上位机 PumpTest 的默认一样，
        // 呼吸阀台子的 03 已经是流量计，气泵流量放 04
        public static List<ChanRow> PumpRows(BenchKind kind)
        {
            return new List<ChanRow> { R("01", ChanKind.PumpPressure, 0, 100), R(kind == BenchKind.Breath ? "04" : "03", ChanKind.PumpFlow, 0, 5) };
        }

        // 默认的通道表。压力那几行的命令码和量程照校验台自带的传感器表（02/05/06/07 = 1 / 2.5 / 6 / 16 MPa），现场不一样就改
        public static List<ChanRow> DefaultRows(BenchKind kind)
        {
            if (kind == BenchKind.Breath)
            {
                var b = new List<ChanRow>
                {
                    R("02", ChanKind.Pressure, -10000, 10000), R("05", ChanKind.Pressure, -50000, 50000),
                    R("03", ChanKind.Flow, 0, 100), R("0B", ChanKind.Temp, -50, 150),
                    R("09", ChanKind.BubbleCount), R("10", ChanKind.BubbleReset),
                };
                b.AddRange(PumpRows(kind));
                return b;
            }
            var rows = new List<ChanRow>
            {
                R("02", ChanKind.Pressure, 0, 1), R("05", ChanKind.Pressure, 0, 2.5), R("06", ChanKind.Pressure, 0, 6), R("07", ChanKind.Pressure, 0, 16),
                R("04", ChanKind.Lift, 0, 5), R("09", ChanKind.BubbleCount), R("10", ChanKind.BubbleReset),
                // 声音、温度的量程跟校验台 Sensor_sound（30~130 dB）、Sensor_temperature（-50~200 ℃）一样
                R("0A", ChanKind.Sound, 30, 130), R("0B", ChanKind.Temp, -50, 200),
            };
            if (kind == BenchKind.SafetyOffline) rows.Insert(4, R("08", ChanKind.Hydraulic, 0, 40));
            rows.AddRange(PumpRows(kind));
            return rows;
        }

        public static IEnumerable<ParamDef> DefsFor(BenchModel m) { return Defs.Where(d => d.For(m)); }
    }
}
