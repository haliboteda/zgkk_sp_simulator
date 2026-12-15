using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace zgkk_sp_simulator
{
    // 脚本控制模式：把 zgkk/Tools/BoardSim/board_sim.py 的状态机 1:1 搬进来。
    // 纯逻辑，不碰串口、不碰界面：控制文件读进来、状态文件写出去，命令码进去、应答出来。
    // 串口收发由 BoardLink 在脚本模式下驱动，定时器驱动 Tick()。协议/公式跟 board_sim.py 完全一致。
    public class ScriptBoard
    {
        public const int AdcFullScale = 32767;
        const int CmdRelayRead = 0x11;
        const int CmdRelayWriteLo = 0x1200;
        const int CmdRelayWriteHi = 0x12FF;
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

        readonly Stopwatch clock = Stopwatch.StartNew();
        double lastTick;
        double lastStatus;
        int? lastStatusBits;        // null = 还没写过状态，第一次一定写
        object relayResetSeq;       // 上一次见过的 relay_reset_seq
        bool haveResetSeq;

        public ScriptBoard(ScriptOptions o)
        {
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
            control["stop"] = false;
            WriteJsonAtomic(ControlPath, control);

            Adc = o.InitialAdc;
            lastTick = clock.Elapsed.TotalSeconds;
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
            if (o is double) return (double)o != 0.0;
            if (o is string) return ((string)o).Length > 0;
            return true;
        }

        static double ToD(object o)
        {
            if (o == null) return 0;
            if (o is bool) return (bool)o ? 1 : 0;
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

            object seq = Raw("relay_reset_seq");
            if (seq != null && (!haveResetSeq || !Equals(seq, relayResetSeq)))
            {
                RelayBits = 0;
                HydAdc = 0;
                relayResetSeq = seq;
                haveResetSeq = true;
            }
        }

        const double StatusMinInterval = 0.2;

        public void WriteStatus(bool force = false)
        {
            if (lastStatusBits == null || RelayBits != lastStatusBits.Value) force = true;
            double now = clock.Elapsed.TotalSeconds;
            if (!force && (now - lastStatus) < StatusMinInterval) return;
            lastStatus = now;
            lastStatusBits = RelayBits;

            var bits = new StringBuilder(5);
            for (int b = 4; b >= 0; b--) bits.Append(((RelayBits >> b) & 1) == 1 ? '1' : '0');

            var status = new Dictionary<string, object>
            {
                { "port", PortName },
                { "relay_bits", RelayBits },
                { "relay_text", bits.ToString() },      // DY5..DY1
                { "adc", Adc },
                { "hyd_adc", HydAdc },
                { "move_adc", IntOr("move_adc", 0) },
                { "bubble_count", BubbleCount },
                { "cmd_count", CmdCount },
                { "mode", Raw("mode") },
                { "at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) },
            };
            WriteJsonAtomic(StatusPath, status);
        }

        // ---------- 压力推进（定时器驱动） ----------

        // board_sim.step_pressure：按真正过去的时间算 tick 数，再逐项推进
        public void Tick()
        {
            int intervalMs = Math.Max(Truthy(Raw("interval_ms")) ? ToI(Raw("interval_ms")) : 100, 10);
            double interval = intervalMs / 1000.0;
            double now = clock.Elapsed.TotalSeconds;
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
            if (rising) Adc += step * ticks;
            else if (BitOn("vent_bit", 1)) Adc -= step * ticks;
            Adc = Clamp(Adc);

            int pop = IntOr("pop_adc", 0);
            int reseat = IntOr("reseat_adc", 0);
            if (rising && pop > 0 && Adc >= pop) Adc = Clamp(reseat);

            StepBubbles(interval, ticks);
        }

        void StepHydraulic(int ticks)
        {
            int step = ToI(RawOr("hyd_step", 3000));
            if (BitOn("clamp_bit", 2)) HydAdc += step * ticks;
            else if (BitOn("return_bit", 3)) HydAdc -= step * ticks;
            HydAdc = Clamp(HydAdc);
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
            if (cmd == CmdRelayRead)
            {
                if (Truthy(Raw("relay_offline"))) return new byte[] { 0x00, 0x00 };
                return new byte[] { 0x11, (byte)(RelayBits & 0x1F) };
            }
            if (cmd >= CmdRelayWriteLo && cmd <= CmdRelayWriteHi)
            {
                if (Truthy(Raw("relay_write_fail"))) return new byte[] { 0x00, 0x00 };
                RelayBits = cmd & 0x1F;
                return new byte[] { 0x12, (byte)RelayBits };
            }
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
                if (b0 == 0x12)
                {
                    if (i >= stream.Length) break;         // 只来了 0x12，不回
                    int b1 = stream[i++] & 0xFF;
                    CmdCount++;
                    replies.Add(Handle((0x12 << 8) | b1));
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
            string tmp = path + ".tmp";
            try
            {
                string json = MiniJson.Write(obj);
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
