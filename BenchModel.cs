using System;
using System.Collections.Generic;
using System.Threading;

namespace zgkk_sp_simulator
{
    public enum BenchKind { SafetyOnline, SafetyOffline, Breath }

    // 谁来按操作台上的按钮：人、校验台的继电器、模拟器自己
    public enum DriveMode { Hand, Relay, Self }

    // 操作台上的动作，也是继电器分工表里的一行。真台子上 DY 还管什么定下来之后在这里加
    public enum Act { Supply, Vent, Clamp, Release }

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
        public double TempC { get { return tempK - 273.15; } }
        public double Lift { get; private set; }         // mm
        public double Flow { get; private set; }         // m³/h
        public double Sound { get; private set; }        // dB
        public double BubblesPerMin { get; private set; }
        public double Time { get; private set; }

        int bubbles;            // 串口线程读、置零
        double bubbleAcc;
        volatile bool bubbleZeroed;
        volatile int relayBits; // 校验台最近一次写来的继电器状态，bit n = DY n+1
        double tempK = 298.15;
        int selfPhase;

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

        // 这个动作分给了第几路 DY（1~8），没分是 0
        public int DyOf(Act a) { return Array.IndexOf(Acts, a) < 0 ? 0 : (int)V(DyKey(a)); }

        bool RelayOn(Act a, int bits) { int dy = DyOf(a); return dy >= 1 && dy <= 8 && (bits & (1 << (dy - 1))) != 0; }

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
                    if (IsOffline && Hydraulic < 1 && !Supply) { Say("还没夹紧，不能给压", true); return; }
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
                    Clamp = false; Hydraulic = 0;
                    Say("松开");
                    break;
            }
        }

        // 呼吸阀换方向：有压力时不让换
        public void ToggleDirection()
        {
            if (Math.Abs(Pressure) > 50) { Say("还有压力，先泄压再换方向", true); return; }
            Negative = !Negative;
            Say("换方向 → " + (Negative ? "负压" : "正压"));
        }

        // ---------- 校验台发来的 ----------

        // 串口线程：校验台写继电器。状态原样记下，这里只挑毛病；动作在下一步 Step 里生效
        public void WriteRelays(int newBits)
        {
            int old = relayBits;
            relayBits = newBits;
            var on = new List<string>();
            foreach (Act a in Acts) if (RelayOn(a, newBits)) on.Add("DY" + DyOf(a) + " " + ActName(a));
            Say("校验台写继电器 " + newBits.ToString("X2") + "：" + (on.Count == 0 ? "全断" : string.Join("、", on.ToArray())));

            // 挑毛病：一次写里的几条合成一句，免得后一条把前一条盖掉
            var bad = new List<string>();
            int known = 0;
            foreach (Act a in Acts) { int dy = DyOf(a); if (dy >= 1) known |= 1 << (dy - 1); }
            int stray = newBits & ~known & ~old;
            for (int n = 0; n < 8; n++)
                if ((stray & (1 << n)) != 0) bad.Add("导通了 DY" + (n + 1) + "，这一路在分工表里没有分配动作");
            if (RelayOn(Act.Supply, newBits) && RelayOn(Act.Vent, newBits)) bad.Add("给压和泄压同时导通（按泄压算）");
            if (IsOffline)
            {
                // 离线台的安全规则，出处 zgkk docs/ai/pages/ZGKK系统流程图.md 3.3.2
                if (RelayOn(Act.Release, newBits) && RelayOn(Act.Clamp, newBits)) bad.Add("违反安全规则：液压输出和液压回油同时导通");
                if (RelayOn(Act.Release, newBits) && !RelayOn(Act.Release, old) && Pressure * Scale > V("safeP") * 1e6)
                    bad.Add("违反安全规则：校验压力 " + Fmt(Pressure) + " 高于人体安全压力时打开了液压回油（阀门带压放开）");
                if (RelayOn(Act.Supply, newBits) && !RelayOn(Act.Supply, old) && Hydraulic < 1) bad.Add("还没夹紧（液压 " + Hydraulic.ToString("0.0") + " MPa）就给压了");
            }
            if (Mode != DriveMode.Relay && newBits != 0) bad.Add("现在不是「跟校验台」模式，继电器只记不动");
            if (bad.Count > 0) Say("校验台写继电器 " + newBits.ToString("X2") + "：" + string.Join("；", bad.ToArray()), true);
        }

        // 串口线程：校验台发了气泡置零
        public void ZeroBubbles()
        {
            Interlocked.Exchange(ref bubbles, 0);
            bubbleZeroed = true;
            Say("收到校验台的气泡置零 → 计数归 0");
        }

        // ---------- 清空 ----------

        public void ClearCounters() { Pops = 0; Interlocked.Exchange(ref bubbles, 0); bubbleAcc = 0; }

        public void ResetAll()
        {
            ClearCounters();
            Pressure = 0; Hydraulic = 0; Open = false; Supply = Vent = Clamp = Negative = false;
            Lift = 0; Flow = 0; Time = 0; selfPhase = 0; relayBits = 0;
            tempK = V("tAmb") + 273.15; Sound = V("sBase");
        }

        public void ModeChanged() { Supply = Vent = false; Pops = 0; selfPhase = 0; }

        // ---------- 走一步 ----------

        public void Step(double dt)
        {
            int bits = relayBits;
            if (Mode == DriveMode.Relay)
            {
                Vent = RelayOn(Act.Vent, bits);
                Supply = RelayOn(Act.Supply, bits) && !Vent;
                if (IsOffline)
                {
                    Clamp = RelayOn(Act.Clamp, bits);
                    if (RelayOn(Act.Release, bits)) { Clamp = false; Hydraulic = 0; }
                }
            }
            else if (Mode == DriveMode.Self) SelfDrive();

            if (IsOffline && Clamp) Hydraulic = Math.Min(V("hydMax"), Hydraulic + V("hydRise") * dt);

            double set = V("set") * Scale, reseat = V("reseat") * Scale, vol = Math.Max(1e-6, V("vol") / 1000);
            double tAmb = V("tAmb") + 273.15, bubVol = Math.Max(0.01, V("bubVol"));
            // 「密封压力下每分钟 N 个气泡」折算成一个小孔：流量跟孔径的平方成正比，用 1mm 孔的流量反推
            double need = V("bubN") / 60 * bubVol * 1e-6 * Rho0, refFlow = MassFlow(1, SealPressure * Scale + Patm, Patm, tAmb);
            double dLeak = V("bubN") > 0 && refFlow > 0 ? Math.Sqrt(need / refFlow) : 0;
            if (bubbleZeroed) { bubbleZeroed = false; bubbleAcc = 0; }

            const int n = 20;
            double h = dt / n, sign = Negative ? -1 : 1, g = Math.Abs(Pressure) * Scale, qValve = 0, qLeak = 0;
            for (int i = 0; i < n; i++)
            {
                double pa = g + Patm;
                double qin = Supply ? MassFlow(V("dIn"), V("src") * Scale + Patm, pa, tAmb) : 0;
                // 阀瓣抬起来多少，通径就开多少：起跳很快（约 20ms），回座慢一些（约 0.25s），所以回座后压力还会再掉一点
                double liftMax = Math.Max(1e-6, V("lift"));
                Lift += ((Open ? liftMax : 0) - Lift) * Math.Min(1, h / (Open ? 0.02 : 0.25));
                qValve = MassFlow(V("dValve") * Math.Sqrt(Math.Max(0, Lift / liftMax)), pa, Patm, tempK);
                qLeak = Open || Lift > liftMax * 0.02 ? 0 : MassFlow(dLeak, pa, Patm, tempK);
                double qout = (Vent ? MassFlow(V("dOut"), pa, Patm, tempK) : 0) + qValve + qLeak;
                double g2 = Math.Max(0, g + (qin - qout) * R * tempK / vol * h);
                tempK += tempK * (K - 1) / K * (g2 - g) / pa * 0.35;   // 充气发热、放气变冷（打了折：容器壁会吸热）
                tempK += (tAmb - tempK) * h / 6;                        // 慢慢回到环境温度
                g = g2;
                bubbleAcc += qLeak / Rho0 * 1e6 * h / bubVol;           // 漏出来的气（常压下的体积）÷ 一个气泡的体积
                if (!Open && set > 0 && g >= set) { Open = true; Pops++; Say("阀门起跳 @ " + Fmt(g / Scale * sign) + "（第 " + Pops + " 次）"); }
                else if (Open && g <= reseat) { Open = false; Say("阀门回座 @ " + Fmt(g / Scale * sign)); }
            }
            int whole = (int)bubbleAcc;
            if (whole > 0) { bubbleAcc -= whole; if (Interlocked.Add(ref bubbles, whole) > 65535) Interlocked.Exchange(ref bubbles, 65535); }

            Pressure = g / Scale * sign;
            Time += dt;
            BubblesPerMin = qLeak / Rho0 * 1e6 / bubVol * 60;
            Flow = (qValve + qLeak) / Rho0 * 3600;
            Sound = V("sBase") + 22 * Math.Log10(1 + (qValve + qLeak * 50 + (Vent ? 0.002 : 0)) / 0.0004);
        }

        // 自己走：夹紧 → 给压到起跳 → 回座后泄到回座压力的六成 → 再给压……起跳 3 次后升到密封压力停住保压
        void SelfDrive()
        {
            if (IsOffline) Clamp = true;
            bool ready = !IsOffline || Hydraulic >= V("hydMax") * 0.9;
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
