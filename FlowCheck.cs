using System;
using System.Collections.Generic;

namespace zgkk_sp_simulator
{
    // 写继电器那一刻台子的样子
    public struct FlowState
    {
        public bool Supply, Vent, Clamp, Release;
        public double P, Safe, Set;        // 同一个单位的绝对值；Set = 0 表示不知道整定压力
        public Func<double, string> Fmt;
        public bool Hydraulic;             // 夹紧台归继电器管
        public double Hyd, ClampMin;
        public bool MustEmpty;             // 每次给压前要泄干净（离线台；XT 泄到复位百分比就行）
        public bool Loose { get { return Hydraulic && Hyd < ClampMin; } }
    }

    // 核对继电器动作的先后顺序。规则只照 zgkk docs/ai/pages/ZGKK系统流程图.md 3.3.1 / 3.3.2 写，
    // 不看上位机代码：两边各写各的，才能互相验证。台子页、脚本控制模式共用。
    public class FlowCheck
    {
        const double OverRatio = 1.2;                          // 开启上限
        const double OverHoldSec = 2, SilentSec = 5, PopHoldSec = 5;
        const double ZeroRatio = 0.02;                         // 残留在这以内允许置零后再给压

        FlowState last;
        bool popped;          // 阀门开启过，还没泄压
        bool venting;         // 泄过压，还没泄干净
        double overFor, looseFor, popFor;
        bool overTold, looseTold, silentTold, popTold;
        readonly List<string> seq = new List<string>();

        public event Action<Verdict, string> Missing;          // 该发没发

        // 从上一次复位到现在写过的继电器位图，连着重复的只记一次
        public string Sequence { get { lock (seq) return string.Join(" ", seq.ToArray()); } }

        public void Reset()
        {
            last = new FlowState(); popped = venting = false;
            overFor = looseFor = popFor = 0; overTold = looseTold = silentTold = popTold = false;
            lock (seq) seq.Clear();
        }

        // 阀门开启后压力回落了（上位机就是靠回落判开启的）。没停给压会反复开启，计时不重来
        public void Popped() { if (!last.Vent) popped = true; }

        // 校验台写了一次继电器：返回不对的地方
        public List<KeyValuePair<Verdict, string>> Write(int bits, FlowState s)
        {
            var bad = new List<KeyValuePair<Verdict, string>>();
            Action<string> wrong = t => bad.Add(new KeyValuePair<Verdict, string>(Verdict.Wrong, t));
            lock (seq)
            {
                string b = bits.ToString("X2");
                if (seq.Count == 0 || seq[seq.Count - 1] != b) seq.Add(b);
                if (seq.Count > 1000) seq.RemoveAt(0);
            }
            NoteEmpty(s);
            bool supply = s.Supply && !last.Supply;
            if (s.Supply && s.Vent) wrong("给压和泄压同时导通");
            if (s.Clamp && s.Release) wrong("液压输出和液压回油同时导通");
            if (s.Release && !last.Release && s.P > s.Safe)
                wrong("带压松开：校验压力 " + s.Fmt(s.P) + " 高于安全压力就开了液压回油");
            if (supply && s.Loose) wrong("还没夹紧就给压：液压 " + s.Hyd.ToString("0.00") + "，至少要 " + s.ClampMin.ToString("0.##"));
            if (supply && s.Release) wrong("液压回油还开着就给压");
            if (supply && popped) wrong("上一次开启后没有泄压就又给压");
            else if (supply && venting && s.MustEmpty)
                bad.Add(new KeyValuePair<Verdict, string>(Verdict.Doubt, "没泄干净就又给压：还有 " + s.Fmt(s.P)));
            if (supply && s.Set > 0 && s.P > s.Set * OverRatio) wrong("校验压力 " + s.Fmt(s.P) + " 已经超过整定压力的 120% 还开给压");
            if (s.Vent) { popped = false; venting = true; NoteEmpty(s); }
            last = s;
            return bad;
        }

        void NoteEmpty(FlowState s) { if (s.P <= Math.Max(s.Safe, s.Set * ZeroRatio)) venting = false; }

        // 每一拍：给压开着的时候该断没断。silentFor 小于 0 = 不查通信
        public void Tick(double dt, FlowState s, double silentFor)
        {
            NoteEmpty(s);
            if (!s.Supply) { overFor = looseFor = popFor = 0; overTold = looseTold = silentTold = popTold = false; return; }
            Hold(s.Set > 0 && s.P > s.Set * OverRatio, dt, OverHoldSec, ref overFor, ref overTold,
                () => "校验压力 " + s.Fmt(s.P) + " 超过整定压力 " + s.Fmt(s.Set) + " 的 120% 已经 " + OverHoldSec + " 秒，给压还没断（先看两边的整定压力填得一不一样）");
            Hold(s.Loose, dt, OverHoldSec, ref looseFor, ref looseTold,
                () => "液压只剩 " + s.Hyd.ToString("0.00") + "（至少要 " + s.ClampMin.ToString("0.##") + "）已经 " + OverHoldSec + " 秒，给压还没断");
            Hold(popped, dt, PopHoldSec, ref popFor, ref popTold, () => "阀门开启、压力回落已经 " + PopHoldSec + " 秒，给压还没断");
            if (silentFor <= SilentSec) silentTold = false;
            else if (!silentTold) { silentTold = true; Miss("给压开着，已经 " + SilentSec + " 秒没收到任何命令"); }
        }

        void Hold(bool now, double dt, double limit, ref double time, ref bool told, Func<string> why)
        {
            if (!now) { time = 0; told = false; return; }
            time += dt;
            if (time > limit && !told) { told = true; Miss(why()); }
        }

        void Miss(string why) { Action<Verdict, string> e = Missing; if (e != null) e(Verdict.Wrong, why); }
    }
}
