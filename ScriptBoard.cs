using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace zgkk_sp_simulator
{
    // 脚本控制模式：zgkk 的自动测试用。manual / pump 两种压力的算法跟 SelfTest/board_sim.py 一致（compare.py 逐步比对），bench 是真实气路。
    // 纯逻辑，不碰串口、不碰界面：控制文件读进来、状态文件写出去，命令码进去、应答出来。
    // 串口收发由 BoardLink 在脚本模式下驱动，定时器驱动 Tick()。协议/公式跟 board_sim.py 完全一致。
    public class ScriptBoard
    {
        public const int AdcFullScale = 32767;
        const int CmdRelayRead = 0x11;
        const int CmdRelayWriteLo = 0x1200;
        const int CmdRelayWriteHi = 0x12FF;
        const int RelayMask = 0x7F;     // bit0~bit6 = DY1~DY6、DY8
        const int CmdMovement = 4;
        const int CmdHydraulic = 8;
        const int CmdBubbleCount = 0x09;
        static readonly int[] CmdBubbleReset = { 0x10, 0x0A };
        static readonly int[] PressureCmds = { 2, 5, 6, 7 };

        public readonly string PortName;
        public readonly string ControlPath;
        public readonly string StatusPath;

        // 控制文件内容：键跟 board_sim 一样，值是 MiniJson 解出来的 object（bool/double/string/null…）。
        readonly Dictionary<string, object> control = new Dictionary<string, object>();

        public int RelayBits;
        public int Adc;
        public int HydAdc;
        public int BubbleCount;
        double bubbleCarry;
        public int CmdCount;
        public CmdAudit Audit;      // 不为 null 就把核对结果写进状态文件
        public readonly PumpUnit Pump = new PumpUnit();
        public double PumpKpa, PumpLpm;     // 气泵那条独立气路
        double pumpTick;

        readonly Stopwatch clock = Stopwatch.StartNew();
        public Func<double> Now;            // 现在的秒数；自测里换成假时钟
        readonly string startedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        double lastTick;
        double lastStatus;
        int lastStatusAdc, lastStatusHyd;
        int? lastStatusBits;        // null = 还没写过状态，第一次一定写
        object relayResetSeq;       // 上一次见过的 relay_reset_seq
        bool haveResetSeq;

        public ScriptBoard(ScriptOptions o)
        {
            Now = () => clock.Elapsed.TotalSeconds;
            Flow.Missing += (v, why) => { if (Audit != null) Audit.Missing(v, why); };
            PortName = o.Port;
            ControlPath = o.ControlPath;
            StatusPath = o.StatusPath;

            // board_sim 的默认控制表，从命令行参数建出来；构造时覆盖写 control.json
            control["mode"] = o.Mode;
            control["step"] = o.Step;
            control["interval_ms"] = o.IntervalMs;
            control["bubble_per_sec"] = o.BubblePerSec;
            control["adc"] = o.InitialAdc;
            control["move_adc"] = 0;
            control["pop_adc"] = o.PopAdc;
            control["reseat_adc"] = o.ReseatAdc;
            control["relay_offline"] = false;
            control["relay_write_fail"] = false;
            control["supply_bit"] = 0;
            control["vent_bit"] = 1;
            control["clamp_bit"] = 2;
            control["return_bit"] = 3;
            control["hyd_step"] = 3000;
            control["leak"] = 0;
            control["hyd_leak"] = 0;
            control["pump_full_rpm"] = 6000;
            control["pump_no_fg"] = false;
            control["pump_tank_l"] = 0.5;
            control["pump_leak"] = 0.02;
            control["pump_p_cmd"] = 1;
            control["pump_p_full_kpa"] = 100;
            control["pump_q_cmd"] = 3;
            control["pump_q_full_lpm"] = 5;
            control["stop"] = false;
            WriteJsonAtomic(ControlPath, control);

            Adc = o.InitialAdc;
            lastTick = Now();
        }

        // ---------- 控制表读取辅助：复刻 board_sim 的 Python 取值语义 ----------

        object Raw(string key)
        {
            object v;
            return control.TryGetValue(key, out v) ? v : null;
        }

        // control.get(key, default)：键不存在才用 default，存在就算是 0/false 也用它
        object RawOr(string key, object dflt)
        {
            object v;
            return control.TryGetValue(key, out v) ? v : dflt;
        }

        static bool Truthy(object o)
        {
            if (o == null) return false;
            if (o is bool) return (bool)o;
            if (o is int) return (int)o != 0;           // 自己写的默认值是 int，从文件读回来的是 double
            if (o is double) return (double)o != 0.0;
            if (o is string) return ((string)o).Length > 0;
            return true;
        }

        static double ToD(object o)
        {
            if (o == null) return 0;
            if (o is bool) return (bool)o ? 1 : 0;
            if (o is int) return (int)o;
            if (o is double) return (double)o;
            if (o is string) { double d; return double.TryParse((string)o, NumberStyles.Any, CultureInfo.InvariantCulture, out d) ? d : 0; }
            return 0;
        }

        // Python int()：向 0 截断
        static int ToI(object o) { return (int)ToD(o); }

        // int(control.get(key) or default)
        int IntOr(string key, int dflt) { object v = Raw(key); return Truthy(v) ? ToI(v) : dflt; }

        static int Clamp(int v) { return v < 0 ? 0 : v > AdcFullScale ? AdcFullScale : v; }

        // (relay_bits >> int(control.get(key, default))) & 1 == 1
        bool BitOn(string key, int dflt)
        {
            int b = ToI(RawOr(key, dflt));
            return ((RelayBits >> b) & 1) == 1;
        }

        public string Mode { get { object v = Raw("mode"); return v as string ?? (v == null ? null : v.ToString()); } }
        public bool Stop { get { return Truthy(Raw("stop")); } }

        // ---------- 控制/状态文件 ----------

        public void ReloadControl()
        {
            Dictionary<string, object> data;
            try
            {
                if (!File.Exists(ControlPath)) return;
                string text = File.ReadAllText(ControlPath, Encoding.UTF8);
                data = MiniJson.Parse(text) as Dictionary<string, object>;
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            catch (FormatException) { return; }
            if (data == null) return;
            foreach (var kv in data) control[kv.Key] = kv.Value;

            ApplyPumpSettings();
            ApplyBench();
            object seq = Raw("relay_reset_seq");
            if (seq != null && (!haveResetSeq || !Equals(seq, relayResetSeq)))
            {
                RelayBits = 0;
                HydAdc = 0;
                clampSeen = false;
                Flow.Reset();
                if (Real != null) Real.ResetAll();
                relayResetSeq = seq;
                haveResetSeq = true;
            }
        }

        const double StatusMinInterval = 0.2;

        public void WriteStatus(bool force = false)
        {
            // 继电器或压力变了马上写：上位机读到新值就会动，脚本跟着来读，不能读到旧的
            if (lastStatusBits == null || RelayBits != lastStatusBits.Value || Adc != lastStatusAdc || HydAdc != lastStatusHyd) force = true;
            double now = Now();
            if (!force && (now - lastStatus) < StatusMinInterval) return;
            lastStatus = now;
            lastStatusBits = RelayBits;
            lastStatusAdc = Adc;
            lastStatusHyd = HydAdc;

            var bits = new StringBuilder(7);
            for (int b = 6; b >= 0; b--) bits.Append(((RelayBits >> b) & 1) == 1 ? '1' : '0');

            var status = new Dictionary<string, object>
            {
                { "port", PortName },
                { "relay_bits", RelayBits },
                { "relay_text", bits.ToString() },      // DY8 DY6 DY5..DY1
                { "adc", Adc },
                { "hyd_adc", HydAdc },
                { "move_adc", IntOr("move_adc", 0) },
                { "bubble_count", BubbleCount },
                { "pump_power", RealAir ? Real.PumpPower : Pump.Power(now) },
                { "pump_en", RealAir ? Real.PumpEnabled : Pump.Enabled(now) },
                { "pump_flow", RealAir ? Real.Pump.FlowSet : Pump.FlowSet },
                { "pump_rpm", RealAir ? Real.PumpRpm : Pump.Rpm(now) },
                { "pump_kpa", Math.Round(PumpKpa, 2) },
                { "pump_lpm", Math.Round(PumpLpm, 3) },
                { "cmd_count", CmdCount },
                { "mode", Raw("mode") },
                { "at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) },
            };
            status["sim_started"] = startedAt;
            status["relay_seq"] = RealAir ? Real.Order.Sequence : Flow.Sequence;   // 复位以来写过的继电器位图
            if (RealAir)
            {
                status["real_p"] = Math.Round(Real.Pressure, 4);
                status["real_hyd"] = Math.Round(Real.Hydraulic, 3);
                status["real_open"] = Real.Open;
                status["real_pops"] = Real.Pops;
            }
            if (Audit != null)
            {
                status["cmd_wrong"] = Audit.Wrong;
                status["cmd_doubt"] = Audit.Doubt;
                status["cmd_last_problem"] = Audit.LastProblem;
                status["cmd_problems"] = Audit.Problems;
            }
            WriteJsonAtomic(StatusPath, status);
        }

        // ---------- 压力推进（定时器驱动） ----------

        // board_sim.step_pressure：按真正过去的时间算 tick 数，再逐项推进
        public void Tick()
        {
            int intervalMs = Math.Max(Truthy(Raw("interval_ms")) ? ToI(Raw("interval_ms")) : 100, 10);
            double interval = intervalMs / 1000.0;
            double now = Now();
            if (RealAir) { TickReal(); lastTick = pumpTick = now; return; }
            StepPump(now);
            double elapsed = now - lastTick;
            if (elapsed < interval) return;
            int ticks = (int)(elapsed / interval);
            lastTick = now;
            ApplyTicks(ticks, interval);
        }

        // 把 ticks 步数应用到状态上。测试里直接调它，避免依赖真实时钟。
        public void ApplyTicks(int ticks, double interval)
        {
            StepHydraulic(ticks);

            if (Mode == "manual")
            {
                Adc = Clamp(Truthy(Raw("adc")) ? ToI(Raw("adc")) : 0);
                StepBubbles(interval, ticks);
                return;
            }

            int step = IntOr("step", 900);
            if (step <= 0) step = 900;
            bool rising = BitOn("supply_bit", 0);
            int leak = IntOr("leak", 0);
            if (rising) Adc += (step - leak) * ticks;
            else if (BitOn("vent_bit", 1)) Adc -= step * ticks;
            else Adc -= leak * ticks;
            Adc = Clamp(Adc);

            int pop = IntOr("pop_adc", 0);
            int reseat = IntOr("reseat_adc", 0);
            if (rising && pop > 0 && Adc >= pop) { Adc = Clamp(reseat); Flow.Popped(); }
            Flow.Tick(ticks * interval, StateNow(), -1);

            StepBubbles(interval, ticks);
        }

        void StepHydraulic(int ticks)
        {
            int step = ToI(RawOr("hyd_step", 3000)), leak = IntOr("hyd_leak", 0);
            if (BitOn("clamp_bit", 2)) HydAdc += (step - leak) * ticks;
            else if (BitOn("return_bit", 3)) HydAdc -= step * ticks;
            else HydAdc -= leak * ticks;
            HydAdc = Clamp(HydAdc);
        }

        // board_sim.step_pump：泵往容器里打气，容器按 pump_leak 往外漏，压力停在打进 = 漏出的那一点
        void StepPump(double now)
        {
            ApplyPumpSettings();
            double dt = Math.Min(now - pumpTick, 1.0);
            pumpTick = now;
            StepPump(Pump.Speed(now), dt);
        }

        public void StepPump(double speed, double dt)
        {
            PumpLpm = PumpUnit.CurveLpm(PumpKpa) * speed;
            double tank = Math.Max(DblOr("pump_tank_l", 0.5), 0.01);
            double leak = Math.Max(DblOr("pump_leak", 0), 0) * PumpKpa;
            PumpKpa = Math.Max(0, PumpKpa + (PumpLpm - leak) / 60.0 * 101.325 / tank * dt);
        }

        void ApplyPumpSettings()
        {
            Pump.FullRpm = IntOr("pump_full_rpm", 0);
            Pump.NoFg = Truthy(Raw("pump_no_fg"));
        }

        double DblOr(string key, double dflt) { object v = Raw(key); return Truthy(v) ? ToD(v) : dflt; }

        byte[] PumpAdc(double value, string fullKey, double dflt)
        {
            int v = Clamp((int)(value / DblOr(fullKey, dflt) * AdcFullScale));
            return new[] { (byte)(v >> 8), (byte)v };
        }

        void StepBubbles(double interval, int ticks)
        {
            double perSec = Truthy(Raw("bubble_per_sec")) ? ToD(Raw("bubble_per_sec")) : 0;
            if (perSec > 0 && Adc > 0)
            {
                bubbleCarry += perSec * interval * ticks;
                int whole = (int)bubbleCarry;
                if (whole != 0)
                {
                    bubbleCarry -= whole;
                    BubbleCount += whole;
                }
            }
        }

        // ---------- 命令应答 ----------

        // 收到一条命令码（已成帧），回应答字节。board_sim.handle 1:1。
        public byte[] Handle(int cmd)
        {
            int head = cmd > 0xFF ? cmd >> 8 : cmd;
            if (cmd == CmdRelayRead)
            {
                if (Truthy(Raw("relay_offline"))) return new byte[] { 0x00, 0x00 };
                return new byte[] { 0x11, (byte)(RelayBits & RelayMask) };
            }
            if (cmd >= CmdRelayWriteLo && cmd <= CmdRelayWriteHi)
            {
                if (Truthy(Raw("relay_write_fail"))) return new byte[] { 0x00, 0x00 };
                if (RealAir) return HandleReal(cmd, head);
                RelayBits = cmd & RelayMask;
                return new byte[] { 0x12, (byte)RelayBits };
            }
            if (RealAir) return HandleReal(cmd, head);
            if (PumpUnit.Owns(head) && PumpUnit.IsTwoByte(head) == cmd > 0xFF)
            {
                ApplyPumpSettings();
                return Pump.Handle(head, cmd & 0xFF, Now());
            }
            if (cmd == IntOr("pump_p_cmd", 0)) return PumpAdc(PumpKpa, "pump_p_full_kpa", 100);
            if (cmd == IntOr("pump_q_cmd", 0)) return PumpAdc(PumpLpm, "pump_q_full_lpm", 5);
            if (cmd == CmdMovement)
            {
                int mv = Clamp(ToI(RawOr("move_adc", 0)));
                return new byte[] { (byte)((mv >> 8) & 0xFF), (byte)(mv & 0xFF) };
            }
            if (cmd == CmdHydraulic)
                return new byte[] { (byte)((HydAdc >> 8) & 0xFF), (byte)(HydAdc & 0xFF) };
            if (cmd == CmdBubbleCount)
            {
                int n = Math.Min(BubbleCount, 0xFFFF);
                return new byte[] { (byte)((n >> 8) & 0xFF), (byte)(n & 0xFF) };
            }
            if (Array.IndexOf(CmdBubbleReset, cmd) >= 0)
            {
                BubbleCount = 0;
                bubbleCarry = 0.0;
                return new byte[] { 0x00 };
            }
            if (Array.IndexOf(PressureCmds, cmd) >= 0)
                return new byte[] { (byte)((Adc >> 8) & 0xFF), (byte)(Adc & 0xFF) };
            return new byte[] { 0x00, 0x00 };
        }

        // 真串口走这里：应答，并把一眼能看出的动作错误记进核对记录
        public byte[] Answer(byte[] f, CmdRecord rec)
        {
            int cmd = f.Length == 2 ? f[0] << 8 | f[1] : f[0];
            if (RealAir && f[0] == 0x12 && !Truthy(Raw("relay_offline")) && !Truthy(Raw("relay_write_fail"))) realRec = rec;
            byte[] tx = Handle(cmd);
            realRec = null;
            if (Array.IndexOf(PressureCmds, cmd) >= 0) safeAdc = (int)(0.015 / PressureFull[Array.IndexOf(PressureCmds, cmd)] * AdcFullScale);
            // 写失败的那次没有动作，不算
            if (!RealAir && f[0] == 0x12 && tx[0] == 0x12)
            {
                if (BitOn("clamp_bit", 2)) clampSeen = true;
                foreach (KeyValuePair<Verdict, string> v in Flow.Write(RelayBits, StateNow())) rec.Blame(v.Key, v.Value);
            }
            else if (!CmdAudit.InProtocol(f[0])) rec.Blame(Verdict.Wrong, "协议里没有命令 " + f[0].ToString("X2") + "，回了 00 00");
            return tx;
        }

        static readonly double[] PressureFull = { 1, 2.5, 6, 16 };   // PressureCmds 各路的量程 MPa
        public readonly FlowCheck Flow = new FlowCheck();
        int safeAdc = 197;          // 安全压力 0.01 MPa 折成 AD（放宽到 0.015），按最近读的那一路量程
        bool clampSeen;             // 复位以来夹紧过 = 四路机器

        FlowState StateNow()
        {
            return new FlowState
            {
                Supply = BitOn("supply_bit", 0), Vent = BitOn("vent_bit", 1), Clamp = BitOn("clamp_bit", 2), Release = BitOn("return_bit", 3),
                P = Adc, Safe = safeAdc, Fmt = v => "AD " + v.ToString("0"),
                Hydraulic = clampSeen, Hyd = HydAdc, ClampMin = 1,
            };
        }

        // ---------- 真实气路（mode = "bench"） ----------
        // 压力不按固定步长涨落，由 BenchModel 按孔径、容积算。control.json 的 "bench" 里写要改的参数：
        //   { "kind": "offline" / "online" / "breath", "set": 1.6, "reseat": 1.2, "pipeLeak": 0.3, …, "range_08": 10 }
        // 参数的键见 BenchConfig.Defs，没写的用默认值，改了立刻生效；range_xx = 命令码 xx 那一路的量程上限。kind 一变整台复位。
        // "hand": "supply" / "vent" / "off" = 人自己开关阀（手动校验），继电器写了也不动；不写 hand 就跟继电器走

        public BenchModel Real;
        List<ChanRow> realRows;
        string realKind;
        CmdRecord realRec;
        double realTick;
        readonly Random rnd = new Random();
        public bool RealAir { get { return Mode == "bench" && Real != null; } }

        void ApplyBench()
        {
            if (Mode != "bench") return;
            var o = Raw("bench") as Dictionary<string, object> ?? new Dictionary<string, object>();
            object k;
            string kind = o.TryGetValue("kind", out k) && k is string ? (string)k : "offline";
            BenchKind bk = kind == "breath" ? BenchKind.Breath : kind == "online" ? BenchKind.SafetyOnline : BenchKind.SafetyOffline;
            Dictionary<string, double> p = BenchConfig.DefaultParams(bk);
            List<ChanRow> rows = BenchConfig.DefaultRows(bk);
            foreach (KeyValuePair<string, object> kv in o)
            {
                if (p.ContainsKey(kv.Key)) p[kv.Key] = ToD(kv.Value);
                else if (kv.Key.StartsWith("range_"))
                    foreach (ChanRow r in rows) if (r.Op.Equals(kv.Key.Substring(6), StringComparison.OrdinalIgnoreCase)) r.To = ToD(kv.Value);
            }
            if (Real == null || realKind != kind)
            {
                var m = new BenchModel { Kind = bk, Mode = DriveMode.Relay, P = p, SilentFor = -1 };
                m.ResetAll();
                m.Missing += (v, why) => { if (Audit != null) Audit.Missing(v, why); };
                realKind = kind; realRows = rows; realTick = Now(); Real = m;
            }
            else { Real.P = p; realRows = rows; }
            object h;
            if (o.TryGetValue("hand", out h) && h is string) Real.TurnByHand((string)h == "supply", (string)h == "vent");
            else Real.Mode = DriveMode.Relay;
        }

        public void ResetClock() { lastTick = pumpTick = realTick = Now(); }

        void TickReal()
        {
            double now = Now(), todo = Math.Min(now - realTick, 1);
            realTick = now;
            while (todo > 1e-6) { double dt = Math.Min(0.05, todo); Real.Step(dt); todo -= dt; }
            // 状态文件里照旧给 AD 值，脚本的判断不用改
            Adc = RawOf(5, ChanKind.Pressure); HydAdc = RawOf(8, ChanKind.Hydraulic); BubbleCount = Real.Bubbles;
            PumpKpa = Real.PumpKpa; PumpLpm = Real.PumpLpm;
        }

        ChanRow RowOf(int op) { foreach (ChanRow r in realRows) if (r.OpCode == op) return r; return null; }
        int RawOf(int op, ChanKind kind) { ChanRow r = RowOf(op); return r == null || r.Kind != kind ? 0 : Math.Max(0, r.Raw(Real, 0, rnd)); }

        byte[] HandleReal(int cmd, int head)
        {
            if (cmd >= CmdRelayWriteLo && cmd <= CmdRelayWriteHi)
            {
                RelayBits = cmd & RelayMask;
                Real.WriteRelays(RelayBits, realRec);
                return new byte[] { 0x12, (byte)RelayBits };
            }
            if (PumpUnit.Owns(head)) return Real.PumpCommand(head, cmd & 0xFF, realRec);
            if (Array.IndexOf(CmdBubbleReset, cmd) >= 0) { Real.ZeroBubbles(); BubbleCount = 0; return new byte[] { 0 }; }
            ChanRow r = RowOf(cmd);
            int raw = r == null ? 0 : Math.Max(0, r.Raw(Real, 0, rnd));
            return new[] { (byte)(raw >> 8), (byte)raw };
        }

        // ---------- 成帧 + 应答：纯逻辑版，供自测喂字节序列 ----------

        // 把一串字节按 board_sim.read_command 的规则切成命令、逐条应答。
        // 返回每条命令的应答（null 表示这一帧不回包，比如 0x11 后面紧跟别的字节）。
        // 注意：这是「一次把缓冲里的字节读干净」的离线版，不处理 0x12 分两次到达，自测用整帧喂。
        public List<byte[]> FeedStream(byte[] stream)
        {
            var replies = new List<byte[]>();
            int i = 0;
            while (i < stream.Length)
            {
                int b0 = stream[i++] & 0xFF;
                if (b0 == 0x00) continue;                 // 单独的 00 丢掉不应答
                if (b0 == CmdRelayRead)
                {
                    // 0x11 后面紧跟着还有字节 -> 整条丢掉不应答（现场板子 11 00 不回），把那个填充字节一起吃掉。
                    // 离线版没有帧间间隔的概念，所以测 11 单发时让它落在流尾、测 11 00 时跟一个填充字节。
                    if (i < stream.Length) { i++; continue; }
                    CmdCount++;
                    replies.Add(Handle(CmdRelayRead));
                    continue;
                }
                if (b0 == 0x12 || PumpUnit.IsTwoByte(b0))
                {
                    if (i >= stream.Length) break;         // 只来了第一个字节，不回
                    int b1 = stream[i++] & 0xFF;
                    CmdCount++;
                    replies.Add(Handle((b0 << 8) | b1));
                    continue;
                }
                CmdCount++;
                replies.Add(Handle(b0));
            }
            return replies;
        }

        // ---------- 原子写 JSON ----------

        public static void WriteJsonAtomic(string path, Dictionary<string, object> obj)
        {
            string json = MiniJson.Write(obj);
            string tmp = path + ".tmp";
            // 换文件会撞上正在读它的脚本，读一次只占几毫秒，隔一下再试。界面线程和串口线程都会写，排着来
            lock (fileGate)
                for (int i = 0; i < 10; i++)
                {
                    try
                    {
                        File.WriteAllText(tmp, json, new UTF8Encoding(false));
                        if (File.Exists(path)) File.Replace(tmp, path, null);
                        else File.Move(tmp, path);
                        return;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    System.Threading.Thread.Sleep(5);
                }
        }

        static readonly object fileGate = new object();
    }
}
