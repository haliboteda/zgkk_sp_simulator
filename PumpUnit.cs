using System;

namespace zgkk_sp_simulator
{
    // 数采板 V2.0 的气泵控制（0x31 启停 / 0x32 设流量 / 0x33 查状态）和它带的那台 TGU0352-5D2-X。
    // 协议见 zgkk docs/数采板通信协议.md「气泵 PWM 调速与转速反馈」，气泵见 docs/气泵TGU0352.md。
    // 台子页和脚本控制模式共用这一份。时间由外面传进来（秒），串口线程和界面线程都会调，所以带锁。
    public class PumpUnit
    {
        public const int CmdRun = 0x31, CmdFlow = 0x32, CmdStatus = 0x33;
        const double SwitchDelay = 0.2;   // 启动：K6 吸合后；停止：PWM_EN 拉低后，各等 200 ms

        // 说明书图 3-8 读出来的压力(kPa)-平均流量(L/min)，全速。打气一侧和抽气一侧（真空度取正数）
        static readonly double[] BlowKpa = { 0, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 57.5 };
        static readonly double[] BlowLpm = { 3.74, 3.35, 3.1, 2.8, 2.4, 2.0, 1.65, 1.4, 1.15, 0.95, 0.65, 0.25, 0 };
        static readonly double[] SuckKpa = { 0, 5, 10, 15, 20, 25, 30, 35, 37.5 };
        static readonly double[] SuckLpm = { 3.74, 3.25, 2.7, 2.1, 1.5, 1.1, 0.7, 0.2, 0 };

        public volatile int FullRpm = 6000;   // 全速转速
        public volatile bool NoFg;            // 黄线断开：照样转，但测不到脉冲
        public volatile bool Stalled;         // 泵不转：PWM 有输出，但没气也没脉冲

        readonly object gate = new object();
        bool power, en, outOfRange;
        int flow = 100;                       // 上电默认 100 = 最低速
        double enAt = -1, offAt = -1;         // 到这个时刻 PWM_EN 拉高 / K6 断电；-1 = 没在等

        public static bool IsTwoByte(int op) { return op == CmdRun || op == CmdFlow; }
        public static bool Owns(int op) { return op == CmdRun || op == CmdFlow || op == CmdStatus; }

        void Settle(double now)
        {
            if (enAt >= 0 && now >= enAt) { en = true; enAt = -1; }
            if (offAt >= 0 && now >= offAt) { power = false; offAt = -1; }
        }

        public byte[] Handle(int op, int arg, double now)
        {
            lock (gate)
            {
                Settle(now);
                switch (op)
                {
                    case CmdRun:
                        if (arg == 0)
                        {
                            en = false; enAt = -1;
                            if (power && offAt < 0) offAt = now + SwitchDelay;
                            return new byte[] { CmdRun, 0 };
                        }
                        bool accepted = en;   // 回的是受理那一刻的 PWM_EN，所以刚启动时是 0
                        if (!en && enAt < 0) { power = true; offAt = -1; enAt = now + SwitchDelay; }
                        return new byte[] { CmdRun, (byte)(accepted ? 1 : 0) };
                    case CmdFlow:
                        // 「参数越界」什么时候清，docx 没写；这里假定下一次设合法流量时清
                        outOfRange = arg > 100;
                        flow = Math.Max(0, Math.Min(100, arg));
                        return new byte[] { CmdFlow, (byte)flow };
                    default:
                        int rpm = RpmNow();
                        int stat = (en ? 1 : 0) | (outOfRange ? 2 : 0) | (rpm > 0 ? 4 : 0);
                        return new[] { (byte)CmdStatus, (byte)stat, (byte)(rpm >> 8), (byte)rpm };
                }
            }
        }

        public void Reset() { lock (gate) { power = en = outOfRange = false; flow = 100; enAt = offAt = -1; } }

        // 流量越大占空比越大、泵越慢，占空比上限 99%
        double SpeedNow() { return en && !Stalled ? 1 - Math.Min(flow, 99) / 100.0 : 0; }
        int RpmNow() { return NoFg ? 0 : Math.Max(0, Math.Min(0xFFFF, (int)Math.Round(FullRpm * SpeedNow()))); }

        public bool Power(double now) { lock (gate) { Settle(now); return power; } }
        public bool Enabled(double now) { lock (gate) { Settle(now); return en; } }
        // 已经叫它转了（包括还在 200 ms 上电窗口里的）
        public bool Wanted(double now) { lock (gate) { Settle(now); return en || enAt >= 0; } }
        public int FlowSet { get { lock (gate) return flow; } }
        public int Duty { get { return Math.Min(FlowSet, 99); } }
        public int Rpm(double now) { lock (gate) { Settle(now); return RpmNow(); } }
        public double Speed(double now) { lock (gate) { Settle(now); return SpeedNow(); } }

        // 背压 kpa 下全速能送多少 L/min；转速变了极限压力基本不变、流量按比例变，所以乘转速比例就行
        public static double CurveLpm(double kpa, bool suck = false)
        {
            double[] x = suck ? SuckKpa : BlowKpa, y = suck ? SuckLpm : BlowLpm;
            if (kpa <= 0) return y[0];
            for (int i = 1; i < x.Length; i++)
                if (kpa < x[i]) return y[i - 1] + (y[i] - y[i - 1]) * (kpa - x[i - 1]) / (x[i] - x[i - 1]);
            return 0;
        }
    }
}
