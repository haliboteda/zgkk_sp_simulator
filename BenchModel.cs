using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace zgkk_sp_simulator
{
    public enum BenchKind { SafetyOnline, SafetyOffline, Breath }

    // 谁来按操作台上的按钮：人、校验台的继电器、模拟器自己
    public enum DriveMode { Hand, Relay, Self }

    // 操作台上的动作，也是继电器分工表里的一行。真台子上 DY 还管什么定下来之后在这里加
    public enum Act { Supply, Vent, Clamp, Release }

    // 继电器的毛病，序号跟 BenchConfig.RelayFaultNames 一一对应
    public enum RelayFault { Ok, Offline, WriteFail, SupplyDead, VentDead, SupplyStuck }

    // 一台「假的台子」：一个容积，气从给压孔进、从泄压孔 / 开着的阀门 / 阀座的漏点出，
    // 压力按压缩空气经过固定孔径的流量算。只算数，不碰界面和串口。
    // 除了气泡数和继电器状态（串口线程会碰），其余都只在界面线程里用。
    public class BenchModel
    {
        const double K = 1.4, R = 287, Patm = 101325, Cd = 0.8, Rho0 = 1.2;

        public BenchKind Kind = BenchKind.SafetyOnline;
        public DriveMode Mode = DriveMode.Hand;
        // 全部可调的数，键见 BenchConfig.Defs
        public Dictionary<string, double> P = new Dictionary<string, double>();

        public double Pressure { get; private set; }     // 校验压力：安全阀 MPa、呼吸阀 Pa，负压方向是负数
        public double Hydraulic { get; private set; }    // 液压 MPa（离线台）
        public bool Open { get; private set; }
        public bool Supply { get; private set; }
        public bool Vent { get; private set; }
        public bool Clamp { get; private set; }
        public bool Negative { get; private set; }       // 呼吸阀：负压方向
        public int Pops { get; private set; }
        public double TempC { get { return tempK - 273.15; } }   // 台子腔体里的气体温度
        // 阀门出口温度，温度计那一路回的就是它。校验台安全阀在线可以按温度判开：读数离基值超过判开变化量就算开启，
        // 升降都算（zgkk Sensor_deltaJudge：蒸汽升温、液氮降温）。阀门关着 = 环境温度；一开就朝「排放介质温度」走，
        // 开得越大越接近；关上后慢慢回到环境温度
        public double OutletTempC { get; private set; }
        public double Lift { get; private set; }         // mm
        public double Flow { get; private set; }         // m³/h
        public double Sound { get; private set; }        // dB
        public double Time { get; private set; }

        int bubbles;            // 界面线程加，串口线程读、置零
        volatile int relayBits; // 校验台最近一次写来的继电器状态，哪一位是哪一路见 BitOfDy
        double tempK = 298.15;
        int selfPhase;

        // 气泵：数采板那一头的状态机。泵接在哪条气路上看参数 pumpTo：0 = 自己一条气路，1 = 校验气路（呼吸阀用它供气）
        public readonly PumpUnit Pump = new PumpUnit();
        readonly Stopwatch wall = Stopwatch.StartNew();   // 板子的 200 ms 按真实时间走，不跟模拟速度
        double ownKpa;                                    // 独立气路的压力
        public bool PumpOnTest { get { return V("pumpTo") == 1; } }
        public double PumpKpa { get { return PumpOnTest ? Pressure * Scale / 1000 : ownKpa; } }
        public double PumpLpm { get; private set; }       // 泵出口流量
        public bool PumpPower { get { return Pump.Power(wall.Elapsed.TotalSeconds); } }
        public bool PumpEnabled { get { return Pump.Enabled(wall.Elapsed.TotalSeconds); } }
        public bool PumpWanted { get { return Pump.Wanted(wall.Elapsed.TotalSeconds); } }
        public int PumpRpm { get { return Pump.Rpm(wall.Elapsed.TotalSeconds); } }

        // 给界面的一句话；warn = 校验台或操作有问题
        public event Action<string, bool> Event;

        public bool IsBreath { get { return Kind == BenchKind.Breath; } }
        public bool IsOffline { get { return Kind == BenchKind.SafetyOffline; } }
        // 压力的单位换成 Pa 要乘的数
        public double Scale { get { return IsBreath ? 1 : 1e6; } }
        public string PressureUnit { get { return IsBreath ? "Pa" : "MPa"; } }
        public int Bubbles { get { return Thread.VolatileRead(ref bubbles); } }
        public int RelayBits { get { return relayBits; } }
        public double SealPressure { get { return V("set") * V("sealPct") / 100; } }

        double V(string key) { double v; return P.TryGetValue(key, out v) ? v : 0; }

        public Act[] Acts
        {
            get { return IsOffline ? new[] { Act.Clamp, Act.Release, Act.Supply, Act.Vent } : new[] { Act.Supply, Act.Vent }; }
        }

        public static string DyKey(Act a) { return "dy_" + a.ToString().ToLowerInvariant(); }

        public string ActName(Act a)
        {
            switch (a)
            {
                case Act.Supply: return IsBreath ? "给气" : "给压";
                case Act.Vent: return "泄压";
                case Act.Clamp: return "夹紧";
                default: return "松开";
            }
        }

        // 数采板 V2.0 有 7 路：bit0~bit5 = DY1~DY6、bit6 = DY8，没有 DY7
        public const int RelayMask = 0x7F;
        public static readonly int[] DyNumbers = { 1, 2, 3, 4, 5, 6, 8 };
        public static int BitOfDy(int dy) { return Array.IndexOf(DyNumbers, dy); }

        // 夹紧台是不是继电器控制的液压。只有给压、泄压两路的机器是人手夹紧，不管液压
        public bool HasHydraulic { get { return DyOf(Act.Clamp) > 0; } }

        // 需要多大夹紧压力跟口径、油缸、整定压力有关，模拟器不知道，由参数「至少要夹到」给
        // 液压上限打不到要夹到的压力，校验台会一直等夹紧。clampAt = 校验台夹到多少才停，0 = 不知道，按「至少要夹到」比
        public bool HydMaxTooLow(double clampAt) { return IsOffline && HasHydraulic && V("hydMax") <= Math.Max(clampAt, V("clampMin")); }

        bool releasing;         // 正在回油
        // 指示灯：这个动作现在是不是「在起作用」。夹紧 = 正在加压，或已经夹住（继电器断了、液压还在）；泄压、回油 = 继电器通着而且还有压力可放
        public bool Working(Act a)
        {
            bool on = RelayOn(a, relayBits);
            switch (a)
            {
                case Act.Vent: return on && Math.Abs(Pressure) * Scale > V("safeP") * 1e6 * (IsBreath ? 0.005 : 1);
                case Act.Clamp: return on || HasHydraulic && !RelayOn(Act.Release, relayBits) && Hydraulic > 0 && Hydraulic >= V("clampMin");
                case Act.Release: return on && Hydraulic > 0.01;
                default: return on;
            }
        }
        bool NotClamped { get { return HasHydraulic && Hydraulic < V("clampMin"); } }

        public RelayFault RelayTrouble { get { return (RelayFault)(int)V("relayFault"); } }

        // 这个动作分给了第几路 DY，没分是 0
        public int DyOf(Act a) { return Array.IndexOf(Acts, a) < 0 ? 0 : (int)V(DyKey(a)); }

        bool RelayOn(Act a, int bits) { int b = BitOfDy(DyOf(a)); return b >= 0 && (bits & (1 << b)) != 0; }

        // 压缩空气经过孔径 d(mm) 从 pUp 流向 pDown（绝对压力 Pa）的质量流量 kg/s：
        // 压比够大是音速流（流量只跟上游压力有关），否则亚音速
        static double MassFlow(double dMm, double pUp, double pDown, double tK)
        {
            if (pUp <= pDown || dMm <= 0) return 0;
            double a = Math.PI * dMm * dMm / 4e6, r = pDown / pUp, rc = Math.Pow(2 / (K + 1), K / (K - 1));
            if (r <= rc) return Cd * a * pUp * Math.Sqrt(K / (R * tK)) * Math.Pow(2 / (K + 1), (K + 1) / (2 * (K - 1)));
            return Cd * a * pUp * Math.Sqrt(2 * K / ((K - 1) * R * tK) * (Math.Pow(r, 2 / K) - Math.Pow(r, (K + 1) / K)));
        }

        void Say(string msg, bool warn = false) { Action<string, bool> e = Event; if (e != null) e(msg, warn); }

        public string Fmt(double p) { return p.ToString(IsBreath ? "0" : "0.000") + " " + PressureUnit; }

        // ---------- 操作台 ----------

        // 人按了一下按钮。给压 / 泄压互斥，再按一下同一个 = 停住保压
        public void Press(Act a)
        {
            if (Mode != DriveMode.Hand) return;
            switch (a)
            {
                case Act.Supply:
                    if (NotClamped && !Supply) { Say("还没夹紧，不能给压", true); return; }
                    Supply = !Supply;
                    if (Supply) Vent = false;
                    Say(Supply ? ActName(a) : "停止" + ActName(a) + "（保压）");
                    break;
                case Act.Vent:
                    Vent = !Vent;
                    if (Vent) Supply = false;
                    Say(Vent ? "泄压" : "停止泄压（保压）");
                    break;
                case Act.Clamp:
                    Clamp = !Clamp;
                    Say(Clamp ? "夹紧" : "停止夹紧（液压保持）");
                    break;
                case Act.Release:
                    if (Pressure * Scale > V("safeP") * 1e6) Say("带压松开：校验压力还有 " + Fmt(Pressure) + "（阀门带压放开）", true);
                    Clamp = false; releasing = true;
                    Say("松开");
                    break;
            }
        }

        // 脚本替人开关阀门（手动校验用）：不看继电器
        public void TurnByHand(bool supply, bool vent) { Mode = DriveMode.Hand; Supply = supply; Vent = vent; }

        // 呼吸阀换方向：有压力时不让换
        public void ToggleDirection()
        {
            if (Math.Abs(Pressure) > 50) { Say("还有压力，先泄压再换方向", true); return; }
            Negative = !Negative;
            Say("换方向 → " + (Negative ? "负压" : "正压"));
        }

        // ---------- 校验台发来的 ----------

        // 串口线程：校验台写继电器。状态原样记下，这里只挑毛病（记进 rec）；动作在下一步 Step 里生效
        public void WriteRelays(int newBits, CmdRecord rec = null)
        {
            int old = relayBits;
            relayBits = newBits;
            var on = new List<string>();
            foreach (Act a in Acts) if (RelayOn(a, newBits)) on.Add("DY" + DyOf(a) + " " + ActName(a));
            Say("校验台写继电器 " + newBits.ToString("X2") + "：" + (on.Count == 0 ? "全断" : string.Join("、", on.ToArray())));

            // 挑毛病：一次写里的几条合成一句，免得后一条把前一条盖掉
            var bad = new List<string>();
            int known = 0;
            foreach (Act a in Acts) { int b = BitOfDy(DyOf(a)); if (b >= 0) known |= 1 << b; }
            int stray = newBits & ~known & ~old;
            for (int n = 0; n < DyNumbers.Length; n++)
                if ((stray & (1 << n)) != 0) bad.Add("导通了 DY" + DyNumbers[n] + "，这一路在分工表里没有分配动作");
            foreach (string s in bad) if (rec != null) rec.Blame(Verdict.Wrong, s);
            foreach (KeyValuePair<Verdict, string> v in Order.Write(newBits, StateOf(newBits)))
            {
                bad.Add(v.Value);
                if (rec != null) rec.Blame(v.Key, v.Value);
            }
            if (rec != null)
            {
                rec.Meaning = "写继电器 " + (on.Count == 0 && newBits == 0 ? "全断" : on.Count == 0 ? rec.Meaning.Replace("写继电器：", "") : string.Join("、", on.ToArray()));
            }
            // 下面这些不是校验台的错，只提示
            RelayFault f = RelayTrouble;
            if (f == RelayFault.SupplyDead && RelayOn(Act.Supply, newBits)) bad.Add("故障：给压阀不动作");
            if (f == RelayFault.VentDead && RelayOn(Act.Vent, newBits)) bad.Add("故障：泄压阀不动作");
            if (f == RelayFault.SupplyStuck && RelayOn(Act.Supply, old) && !RelayOn(Act.Supply, newBits)) bad.Add("故障：给压阀关不上");
            if (Mode != DriveMode.Relay && newBits != 0) bad.Add("现在不是「跟校验台」模式，继电器只记不动");
            if (bad.Count > 0) Say("校验台写继电器 " + newBits.ToString("X2") + "：" + string.Join("；", bad.ToArray()), true);
        }

        // ---------- 该断没断 ----------

        public readonly FlowCheck Order = new FlowCheck();   // 动作顺序对不对
        public double SilentFor;             // 多久没收到命令了，界面每一拍写进来；-1 = 不查
        public event Action<Verdict, string> Missing; // 校验台该发命令没发

        public BenchModel() { Order.Missing += (v, why) => { Say(why, true); Action<Verdict, string> e = Missing; if (e != null) e(v, why); }; }

        FlowState StateOf(int bits)
        {
            return new FlowState
            {
                Supply = RelayOn(Act.Supply, bits), Vent = RelayOn(Act.Vent, bits), Clamp = RelayOn(Act.Clamp, bits), Release = RelayOn(Act.Release, bits),
                P = Math.Abs(Pressure), Safe = V("safeP") * 1e6 / Scale, Set = V("set"), Fmt = Fmt,
                Hydraulic = HasHydraulic, Hyd = Hydraulic, ClampMin = V("clampMin"), MustEmpty = IsOffline,
            };
        }

        void Watch(double dt) { if (Mode == DriveMode.Relay) Order.Tick(dt, StateOf(relayBits), SilentFor); }

        bool flowEverSet;   // 板子上电后设过流量没有

        // 串口线程：气泵命令。跟「我来点 / 跟校验台」无关，哪种模式都照做
        public byte[] PumpCommand(int op, int arg, CmdRecord rec = null)
        {
            if (op == PumpUnit.CmdFlow) flowEverSet = true;
            if (op == PumpUnit.CmdRun && arg != 0 && !flowEverSet && rec != null)
                rec.Blame(Verdict.Doubt, "没先设流量就启动，泵按默认的最低速转，几乎不出气");
            bool was = PumpWanted;
            byte[] reply = Pump.Handle(op, arg, wall.Elapsed.TotalSeconds);
            if (op == PumpUnit.CmdFlow)
                Say("气泵占空比设为 " + Pump.Duty + "%" + (arg > 100 ? "：发来的流量 " + arg + " 超过 100，按 100 算" : ""), arg > 100);
            else if (op == PumpUnit.CmdRun && arg == 0) Say("气泵停止");
            else if (op == PumpUnit.CmdRun && !was)
                Say("气泵启动，占空比 " + Pump.Duty + "%" + (Pump.Duty == 99 ? "（最低速，几乎不出气；要快就把流量设小）" : ""));
            return reply;
        }

        // 操作台上的【气泵】：按参数表里的占空比启动 / 停止
        public void PressPump()
        {
            if (Mode != DriveMode.Hand) return;
            if (PumpWanted) { PumpCommand(PumpUnit.CmdRun, 0); return; }
            PumpCommand(PumpUnit.CmdFlow, (int)Math.Min(100, V("pumpPwm")));
            PumpCommand(PumpUnit.CmdRun, 1);
        }

        // 串口线程：校验台发了气泡置零
        public void ZeroBubbles()
        {
            Interlocked.Exchange(ref bubbles, 0);
            Say("收到校验台的气泡置零 → 计数归 0");
        }

        // ---------- 清空 ----------

        // 通道表里手改了原始值：直接改模型里的量，之后从这个值接着算
        public void SetPressure(double p)
        {
            if (IsBreath) Negative = p < 0;
            Pressure = IsBreath ? p : Math.Max(0, p);
            Say("压力手改为 " + Fmt(Pressure));
        }
        // 校验台进了一次测量，要求在 want 起跳（呼吸阀是 Pa，负的 = 负压方向）：阀门按「实际起跳 = 要求的 %」改，回座按原来的比例跟着变，
        // 气源取要求的固定倍数（跟默认参数一样：安全阀 2 倍、呼吸阀 4 倍），至少是起跳的 1.5 倍，总能升到起跳
        // pct > 0 = 这次用它代替「实际起跳 = 要求的 %」
        public bool FollowStation(double want, double pct = 0)
        {
            double v = Math.Round(Math.Abs(want) * (pct > 0 ? pct : V("popPct")) / 100, 6), old = V("set");
            if (!(v > 0)) return false;
            P["reseat"] = Math.Round(old > 0 ? V("reseat") / old * v : v * 0.9, 6);
            P["set"] = v;
            P["src"] = Math.Round(Math.Max(Math.Abs(want) * (IsBreath ? 4 : 2), v * 1.5), 6);
            if (IsBreath) turnTo = want < 0;
            return true;
        }
        bool? turnTo;   // 呼吸阀等着换的方向，压力泄掉才换
        public void SetHydraulic(double p) { Hydraulic = Math.Max(0, p); Say("液压手改为 " + Hydraulic.ToString("0.00") + " MPa"); }
        public void SetTemp(double c) { OutletTempC = c; Say("出口温度手改为 " + c.ToString("0.0") + " ℃（会慢慢回到环境温度）"); }
        public void SetBubbles(int n) { Interlocked.Exchange(ref bubbles, Math.Max(0, Math.Min(65535, n))); Say("气泡数手改为 " + n); }

        // 【气泡 +1】：气泡只由人点，跟压力、阀门都没关系
        public void AddBubble()
        {
            if (Interlocked.Increment(ref bubbles) > 65535) Interlocked.Exchange(ref bubbles, 65535);
            Say("气泡 +1 → " + Bubbles);
        }

        public void ClearCounters() { Pops = 0; Interlocked.Exchange(ref bubbles, 0); }

        public void ResetAll()
        {
            ClearCounters();
            Pressure = 0; Hydraulic = 0; Open = false; Supply = Vent = Clamp = Negative = false;
            Lift = 0; Flow = 0; Time = 0; selfPhase = 0; relayBits = 0;
            Pump.Reset(); ownKpa = 0; PumpLpm = 0; flowEverSet = false;
            Order.Reset();
            tempK = V("tAmb") + 273.15; Sound = V("sBase"); OutletTempC = V("tAmb");
        }

        public void ModeChanged() { Supply = Vent = false; Pops = 0; selfPhase = 0; }

        // ---------- 走一步 ----------

        public void Step(double dt)
        {
            if (turnTo != null && Math.Abs(Pressure) <= 50)
            {
                if (Negative != turnTo) ToggleDirection();
                turnTo = null;
            }
            int bits = relayBits;
            if (Mode == DriveMode.Relay)
            {
                RelayFault f = RelayTrouble;
                Vent = RelayOn(Act.Vent, bits) && f != RelayFault.VentDead;
                // 关不上的给压阀：通过一次电就一直开着，泄压时也在进气
                Supply = f == RelayFault.SupplyStuck ? Supply || RelayOn(Act.Supply, bits)
                    : f != RelayFault.SupplyDead && RelayOn(Act.Supply, bits) && !RelayOn(Act.Vent, bits);
                if (IsOffline)
                {
                    Clamp = RelayOn(Act.Clamp, bits);
                    releasing = RelayOn(Act.Release, bits);
                    if (releasing) Clamp = false;
                }
            }
            else if (Mode == DriveMode.Self) SelfDrive();

            // 回油：液压上限那么高的压力约 3 秒放完
            if (Clamp) releasing = false;
            if (IsOffline && releasing) Hydraulic = Math.Max(0, Hydraulic - Math.Max(1, V("hydMax")) / 3 * dt);
            if (IsOffline && Clamp) Hydraulic = Math.Min(V("hydMax"), Hydraulic + V("hydRise") * dt);
            if (IsOffline) Hydraulic = Math.Max(0, Hydraulic - V("hydLeak") / 60 * dt);

            double set = V("set") * Scale, reseat = V("reseat") * Scale, vol = Math.Max(1e-6, V("vol") / 1000);
            double tAmb = V("tAmb") + 273.15;

            Pump.FullRpm = (int)V("pumpRpm");
            Pump.NoFg = V("pumpFault") == 1;
            Pump.Stalled = V("pumpFault") == 2;
            double pumpSpeed = Pump.Speed(wall.Elapsed.TotalSeconds), pipeLeak = V("pipeLeak") * Scale / 60;
            bool pumpHere = PumpOnTest;
            if (pumpHere) ownKpa = 0;
            else
            {
                PumpLpm = PumpUnit.CurveLpm(ownKpa) * pumpSpeed;
                ownKpa = Math.Max(0, ownKpa + (PumpLpm - V("pumpLeak") * ownKpa) / 60 * Patm / 1000 / Math.Max(0.01, V("pumpTank")) * dt);
            }

            const int n = 20;
            double h = dt / n, sign = Negative ? -1 : 1, g = Math.Abs(Pressure) * Scale, qValve = 0;
            for (int i = 0; i < n; i++)
            {
                double pa = g + Patm;
                double qin = Supply ? MassFlow(V("dIn"), V("src") * Scale + Patm, pa, tAmb) : 0;
                if (pumpHere)
                {
                    // 呼吸阀负压方向：泵反过来抽气，走说明书曲线抽气那一侧
                    PumpLpm = PumpUnit.CurveLpm(g / 1000, Negative) * pumpSpeed;
                    qin += PumpLpm / 60000 * Rho0;
                }
                // 阀瓣抬起来多少，通径就开多少：起跳很快（约 20ms），回座慢一些（约 0.25s），所以回座后压力还会再掉一点
                double liftMax = Math.Max(1e-6, V("lift"));
                Lift += ((Open ? liftMax : 0) - Lift) * Math.Min(1, h / (Open ? 0.02 : 0.25));
                qValve = MassFlow(V("dValve") * Math.Sqrt(Math.Max(0, Lift / liftMax)), pa, Patm, tempK);
                double qout = (Vent ? MassFlow(V("dOut"), pa, Patm, tempK) : 0) + qValve;
                double g2 = Math.Max(0, g + ((qin - qout) * R * tempK / vol - pipeLeak) * h);
                tempK += tempK * (K - 1) / K * (g2 - g) / pa * 0.35;   // 充气发热、放气变冷（打了折：容器壁会吸热）
                tempK += (tAmb - tempK) * h / 6;                        // 慢慢回到环境温度
                g = g2;
                if (!Open && set > 0 && g >= set) { Open = true; Pops++; Say("阀门起跳 @ " + Fmt(g / Scale * sign) + "（第 " + Pops + " 次）"); }
                else if (Open && g <= reseat) { Open = false; Order.Popped(); Say("阀门回座 @ " + Fmt(g / Scale * sign)); }
            }

            Pressure = g / Scale * sign;
            Time += dt;
            Watch(dt);

            // 出口温度：目标 = 环境温度 + (介质温度 − 环境温度) × 开度。往介质那边走按「出口温度响应」，
            // 往回走（关阀后管子自己回温）慢 8 倍。呼吸阀没有这两个参数，就一直是环境温度
            {
                double amb = V("tAmb"), med = P.ContainsKey("mediumT") && !IsBreath ? V("mediumT") : amb;
                double open = Math.Max(0, Math.Min(1, Lift / Math.Max(1e-6, V("lift"))));
                double target = amb + (med - amb) * open;
                double tau = Math.Max(0.05, P.ContainsKey("tRise") ? V("tRise") : 1);
                bool toward = Math.Abs(target - amb) > Math.Abs(OutletTempC - amb) - 1e-9 && open > 0.02;
                if (!toward) tau *= 8;
                OutletTempC += (target - OutletTempC) * Math.Min(1, dt / tau);
            }
            Flow = qValve / Rho0 * 3600;
            Sound = V("sBase") + 22 * Math.Log10(1 + (qValve + (Vent ? 0.002 : 0)) / 0.0004);
        }

        // 自己走：夹紧 → 给压到起跳 → 回座后泄到回座压力的六成 → 再给压……起跳 3 次后升到密封压力停住保压
        void SelfDrive()
        {
            if (HasHydraulic) Clamp = true;
            bool ready = !HasHydraulic || Hydraulic >= V("hydMax") * 0.9;
            double a = Math.Abs(Pressure);
            if (Pops >= 3)
            {
                if (selfPhase == 9) return;
                bool shut = !Open && Lift < V("lift") * 0.02;   // 阀瓣落到底了才算关严，不然补到密封压力又会被漏掉一截
                Vent = false;
                Supply = shut && a < SealPressure;
                if (shut && a >= SealPressure) { selfPhase = 9; Supply = false; Say("三次起跳做完，停在密封压力保压"); }
            }
            else if (selfPhase == 0) { Supply = ready; Vent = false; if (Open) selfPhase = 1; }
            else { Supply = false; Vent = !Open; if (!Open && a < V("reseat") * 0.6) selfPhase = 0; }
        }
    }
}
