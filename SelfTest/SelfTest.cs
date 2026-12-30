// 脚本模式纯逻辑自测：不碰串口。把字节序列喂进 ScriptBoard，核对应答表；
// 再验 pump 上升/起跳/回座、气泡累计、relay_offline/relay_write_fail/relay_reset_seq。
// 编译时把 simulator 的 ScriptBoard.cs / MiniJson.cs 一起 csc 进来。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using zgkk_sp_simulator;

static class SelfTest
{
    static int pass = 0, fail = 0;

    static void Check(string name, bool ok)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        if (ok) pass++; else fail++;
    }

    static string Hex(byte[] b)
    {
        if (b == null) return "(null)";
        var parts = new List<string>();
        foreach (byte x in b) parts.Add(x.ToString("X2"));
        return string.Join(" ", parts);
    }

    static bool Eq(byte[] a, params int[] exp)
    {
        if (a == null) return false;
        if (a.Length != exp.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != (byte)exp[i]) return false;
        return true;
    }

    // 控制 / 状态文件放哪：run.ps1 传工作区 TMP 下的目录（每次先清空）；不传就用系统临时目录
    static string WorkRoot = Path.GetTempPath();

    static ScriptBoard NewBoard(string tag, Dictionary<string, object> controlOverride = null)
    {
        string dir = Path.Combine(WorkRoot, "zgkk_scripttest_" + tag + "_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var o = new ScriptOptions { Port = "COM9", ControlPath = Path.Combine(dir, "control.json"), StatusPath = Path.Combine(dir, "status.json") };
        var sb = new ScriptBoard(o);
        if (controlOverride != null)
        {
            // 直接改控制文件再 reload，走正式路径
            var ctrl = MiniJson.Parse(File.ReadAllText(sb.ControlPath)) as Dictionary<string, object>;
            foreach (var kv in controlOverride) ctrl[kv.Key] = kv.Value;
            ScriptBoard.WriteJsonAtomic(sb.ControlPath, ctrl);
            sb.ReloadControl();
        }
        return sb;
    }

    static void TestLeak()
    {
        Console.WriteLine("=== 漏压 leak / hyd_leak ===");
        var sb = NewBoard("leak", new Dictionary<string, object> { { "mode", "pump" }, { "step", 1000.0 }, { "leak", 100.0 }, { "hyd_step", 2000.0 }, { "hyd_leak", 50.0 } });
        sb.Handle(0x1205);   // 给压 + 夹紧
        sb.ApplyTicks(2, 0.1);
        Check("给压时一样漏 2x(1000-100)", sb.Adc == 1800);
        Check("夹紧时一样漏 2x(2000-50)", sb.HydAdc == 3900);
        sb.Handle(0x1200);
        sb.ApplyTicks(3, 0.1);
        Check("保压时漏 3x100", sb.Adc == 1500);
        Check("液压保持时漏 3x50", sb.HydAdc == 3750);
    }

    static void TestPump()
    {
        Console.WriteLine("=== 气泵 31 / 32 / 33 ===");
        var u = new PumpUnit();
        Check("上电默认流量 100", u.FlowSet == 100);
        Check("启动回 31 00（还在 200ms 窗口里）", Eq(u.Handle(0x31, 1, 10), 0x31, 0));
        Check("窗口里 K6 吸合、PWM_EN 没拉高", u.Power(10.1) && !u.Enabled(10.1));
        Check("设流量 50 回 32 32", Eq(u.Handle(0x32, 50, 10.1), 0x32, 0x32));
        Check("200ms 后 33 -> 33 05 0B B8（3000 转）", Eq(u.Handle(0x33, 0, 10.3), 0x33, 5, 0x0B, 0xB8));
        Check("运行中再启动回 31 01", Eq(u.Handle(0x31, 1, 10.4), 0x31, 1));
        Check("流量 200 按 100 回", Eq(u.Handle(0x32, 200, 10.5), 0x32, 100));
        Check("越界置位、占空比上限 99%", Eq(u.Handle(0x33, 0, 10.5), 0x33, 7, 0, 60));
        u.Handle(0x32, 0, 10.6);
        Check("全速 6000 转、越界清掉", Eq(u.Handle(0x33, 0, 10.6), 0x33, 5, 0x17, 0x70));
        u.NoFg = true;
        Check("黄线断开：运行、没脉冲、转速 0", Eq(u.Handle(0x33, 0, 10.6), 0x33, 1, 0, 0) && u.Speed(10.6) == 1);
        Check("停止回 31 00", Eq(u.Handle(0x31, 0, 11), 0x31, 0));
        Check("停止后 PWM_EN 立刻低、K6 200ms 后断", !u.Enabled(11.1) && u.Power(11.1) && !u.Power(11.3));
        Check("曲线 20kPa 2.4、57.5kPa 0、抽气 35kPa 0.2", PumpUnit.CurveLpm(20) == 2.4 && PumpUnit.CurveLpm(57.5) == 0 && PumpUnit.CurveLpm(35, true) == 0.2);

        var sb = NewBoard("air");
        var r = sb.FeedStream(new byte[] { 0x32, 0x00, 0x31, 0x01, 0x33 });
        Check("脚本模式成帧：32 00 / 31 01 / 33 三条", r.Count == 3 && Eq(r[0], 0x32, 0) && Eq(r[1], 0x31, 0) && r[2].Length == 4);
        for (int i = 0; i < 3000; i++) sb.StepPump(1, 0.05);
        Check("全速打气停在打进=漏出（45 kPa 附近）：" + sb.PumpKpa.ToString("0.0"), sb.PumpKpa > 43 && sb.PumpKpa < 48);
        byte[] p = sb.Handle(1);
        Check("01 回气路压力", Math.Abs((p[0] << 8 | p[1]) / 32767.0 * 100 - sb.PumpKpa) < 0.1);
        Check("03 回出口流量", sb.Handle(3)[0] > 0);
        sb.WriteStatus(true);
        var st = MiniJson.Parse(File.ReadAllText(sb.StatusPath)) as Dictionary<string, object>;
        Check("状态文件带气泵", st.ContainsKey("pump_kpa") && st.ContainsKey("pump_rpm") && (double)st["pump_flow"] == 0);
    }

    // ---------- 台子页的模型 ----------

    static string lastWarn;

    static BenchModel Bench(BenchKind kind)
    {
        var m = new BenchModel { Kind = kind, Mode = DriveMode.Relay, P = BenchConfig.DefaultParams(kind) };
        m.Event += (msg, warn) => { if (warn) lastWarn = msg; };
        m.ResetAll();
        lastWarn = null;
        return m;
    }

    static bool Run(BenchModel m, double sec, Func<bool> until = null)
    {
        for (double t = 0; t < sec; t += 0.05) { m.Step(0.05); if (until != null && until()) return true; }
        return until == null;
    }

    static void TestDy()
    {
        Console.WriteLine("=== DY 位号 ===");
        Check("DY6=bit5、DY8=bit6、没有 DY7", BenchModel.BitOfDy(6) == 5 && BenchModel.BitOfDy(8) == 6 && BenchModel.BitOfDy(7) < 0);
        var m = Bench(BenchKind.SafetyOnline);
        m.P["dy_supply"] = 8;
        m.WriteRelays(0x40); Run(m, 0.1);
        Check("给压分给 DY8：写 40 就给压", m.Supply && lastWarn == null);
    }

    static void TestFollowStation()
    {
        Console.WriteLine("=== 整定压力跟校验台 ===");
        string f = Path.Combine(WorkRoot, "sim_sync_test.json");
        if (File.Exists(f)) File.Delete(f);
        var st = new StationSync(f);
        Check("没有文件：当没有", !st.Poll());
        File.WriteAllText(f, "{\"set_mpa\":1.");
        Check("写到一半：当没有", !st.Poll());
        File.WriteAllText(f, "{\"set_mpa\":1.5,\"valve\":\"V-1\",\"time\":\"x\"}");
        Check("读到要求整定压力和阀门编号", st.Poll() && st.SetMPa == 1.5 && st.Valve == "V-1");
        Check("没新写就不再报，手改的值不会被盖掉", !st.Poll());
        Check("重新选文件：马上用最近一次的", new StationSync(f).Poll());
        Check("没选文件、路径乱写：不同步也不报错", !new StationSync("").Poll() && !new StationSync("a|<b").Poll());
        var m = Bench(BenchKind.SafetyOffline);
        m.P["set"] = 1; m.P["reseat"] = 0.6;
        Check("起跳 = 要求的，回座按原比例，气源 2 倍", m.FollowStation(1.5) && m.P["set"] == 1.5 && m.P["reseat"] == 0.9 && m.P["src"] == 3);
        m.P["popPct"] = 130;
        Check("实际起跳 130%：要求 1.0 → 1.3 才开", m.FollowStation(1.0) && m.P["set"] == 1.3 && m.P["reseat"] == 0.78);
        m.P["popPct"] = 0;
        Check("填 0 不改", !m.FollowStation(1.0) && m.P["set"] == 1.3);
        File.WriteAllText(f, "{\"set_mpa\":1.6}");
        st = new StationSync(f);
        Check("只有整定压力的旧格式也认", st.Poll() && st.SetMPa == 1.6 && st.Sensors.Count == 0 && st.Jobs.Count == 0);
        Check("旧格式没写类型、自动：都当没有", st.Type == "" && st.Auto == null && st.Run == "");
        File.WriteAllText(f, "{\"type\":\"offline\",\"unit\":\"kgf/cm²\",\"auto\":true,\"test\":\"密封试验·气泡\",\"run\":\"r1\",\"set_mpa\":1.0}");
        st = new StationSync(f);
        Check("阀门类型、单位、自动、测什么", st.Poll() && st.Type == "offline" && st.Unit == "kgf/cm²" && st.Auto == true && st.Test == "密封试验·气泡" && st.Run == "r1");
        File.WriteAllText(f, "{\"set_pa\":-295.0,\"valve\":null}");
        st = new StationSync(f);
        Check("呼吸阀负压；没有阀门编号也行", st.Poll() && st.SetPa == -295 && st.SetMPa == 0 && st.Valve == "");
        using (new FileStream(f, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) Check("校验台正开着写也能读", new StationSync(f).Poll());
        File.WriteAllText(f, "{\"type\":\"offline\",\"run\":\"r2\",\"relay\":{\"supply\":1,\"vent\":2,\"clamp\":3,\"release\":8},\"clamp_min\":4.0,\"pop_pct\":150,\"set_mpa\":1.0,"
            + "\"inputs\":{\"公称通径\":\"50 mm\",\"密封时长\":\"1 分\"},\"sensors\":[{\"op\":\"05\",\"kind\":\"Pressure\",\"from\":0.0,\"to\":2.5,\"invert\":true},{\"op\":\"0A\",\"kind\":\"BubbleReset\",\"from\":null,\"to\":null,\"invert\":false},{\"op\":\"03\",\"kind\":\"Flow\",\"from\":-4.5,\"to\":4.5,\"invert\":false}]}");
        st = new StationSync(f);
        Check("继电器分工、夹紧压力、填的内容", st.Poll() && st.Jobs["dy_release"] == 8 && st.ClampMin == 4 && st.PopPct == 150 && st.Inputs == "公称通径 50 mm，密封时长 1 分");
        var mine = BenchConfig.DefaultRows(BenchKind.SafetyOffline);
        mine.Find(r => r.OpCode == 5).Fault = ChanFault.Silent;
        var rows = StationSync.Merge(mine, st.Sensors);
        var p5 = rows.Find(r => r.OpCode == 5);
        Check("校验台的行照搬、不能改，故障设置留着", rows.Count(r => r.Station) == 3 && p5.To == 2.5 && p5.Invert && p5.Fault == ChanFault.Silent);
        Check("命令码撞了以校验台为准：0A 是气泡置零，不再是声音", rows.Count(r => r.OpCode == 0x0A) == 1 && rows.Find(r => r.OpCode == 0x0A).Kind == ChanKind.BubbleReset);
        Check("校验台没有的压力通道去掉，气泵压力、温度留着", rows.Count(r => r.Kind == ChanKind.Pressure) == 1 && rows.Exists(r => r.Kind == ChanKind.PumpPressure) && rows.Exists(r => r.Kind == ChanKind.Temp));
        var fl = rows.Find(r => r.Kind == ChanKind.Flow);
        Check("流量零点对齐到量程中间", fl.From == -fl.To && fl.To > 0);
        Check("再同步一次结果不变", StationSync.Merge(rows, st.Sensors).Count == rows.Count);
        var hm = Bench(BenchKind.SafetyOffline);
        hm.P["hydMax"] = 10; hm.P["clampMin"] = 9.5;
        Check("液压上限：比要夹到的 110% 低就算不够，值不动", hm.HydMaxTooLow(10.45) && hm.P["hydMax"] == 10 && !hm.HydMaxTooLow(0));
        hm.P["hydMax"] = 11; Check("改大就够了", !hm.HydMaxTooLow(10.45));
        hm.P["hydMax"] = 1; hm.P["dy_clamp"] = 0; Check("没配液压不管", !hm.HydMaxTooLow(10.45));
        File.WriteAllText(f, "{\"type\":\"breath\",\"run\":\"r3\"}");
        Check("还没开始测量：只有类型也认", new StationSync(f).Poll());
        var hold = Bench(BenchKind.SafetyOffline);
        Check("继电器测试：起跳点抬到 150%", hold.FollowStation(1.0, 150) && hold.P["set"] == 1.5 && hold.P["src"] == 2.25);
        var b = Bench(BenchKind.Breath);
        b.P["set"] = 1500; b.P["reseat"] = 1200;
        Check("呼吸阀：起跳取绝对值、气源 4 倍", b.FollowStation(-295) && b.P["set"] == 295 && b.P["reseat"] == 236 && b.P["src"] == 1180);
        Run(b, 0.1); Check("没有压力就换到负压方向", b.Negative);
        b.WriteRelays(0x01); Check("负压方向升到起跳", Run(b, 60, () => b.Open) && b.Pressure < 0);
        b.FollowStation(900); Run(b, 0.05); Check("有压力先不换方向", b.Negative);
        b.WriteRelays(0x02); Check("泄掉以后换到正压", Run(b, 120, () => !b.Negative));
    }

    static void TestOfflineFlow()
    {
        Console.WriteLine("=== 离线台四路全流程 ===");
        var m = Bench(BenchKind.SafetyOffline);
        m.WriteRelays(0x04);
        Check("夹紧升到 10 MPa", Run(m, 10, () => m.Hydraulic >= 10));
        m.WriteRelays(0x00); double hyd = m.Hydraulic; Run(m, 2);
        Check("断开液压输出后保持", m.Hydraulic == hyd);
        for (int i = 1; i <= 3; i++)
        {
            m.WriteRelays(0x01);
            Check("第 " + i + " 次给压到起跳", Run(m, 60, () => m.Open));
            m.WriteRelays(0x02);
            Check("第 " + i + " 次泄压到 0.01 MPa 以下", Run(m, 60, () => m.Pressure < 0.01) && !m.Open);
        }
        m.WriteRelays(0x01);
        Run(m, 60, () => m.Pressure >= m.SealPressure);
        m.WriteRelays(0x00);
        m.P["pipeLeak"] = 0.06;
        Run(m, 5); double p0 = m.Pressure; Run(m, 60);
        Check("管路漏压 0.06 MPa/分：1 分钟掉 " + (p0 - m.Pressure).ToString("0.000"), Math.Abs(p0 - m.Pressure - 0.06) < 0.01);
        m.P["hydLeak"] = 3; hyd = m.Hydraulic; Run(m, 60);
        Check("液压漏压 3 MPa/分", Math.Abs(hyd - m.Hydraulic - 3) < 0.05);
        Check("正常流程没有一条报警", lastWarn == null);
        Check("指示灯：夹住了、继电器断着，夹紧也亮", m.RelayBits == 0 && m.Working(Act.Clamp) && !m.Working(Act.Vent));
        m.WriteRelays(0x02); Check("指示灯：泄压时泄压亮", m.Working(Act.Vent));
        Run(m, 60, () => m.Pressure < 0.005); Check("指示灯：泄空了泄压灭，继电器还通着", !m.Working(Act.Vent) && m.RelayBits == 2);
        m.WriteRelays(0x0A); Run(m, 0.2); Check("回油要几秒：回油亮、夹紧灭", m.Working(Act.Release) && !m.Working(Act.Clamp) && m.Hydraulic > 0);
        Run(m, 10); Check("回完：液压 0，回油灭", m.Hydraulic == 0 && !m.Working(Act.Release));
        m.WriteRelays(0x04); Run(m, 10); m.WriteRelays(0x01); Run(m, 10); m.WriteRelays(0x00); lastWarn = null;
        m.WriteRelays(0x08);
        Check("带压开回油要报警", lastWarn != null && lastWarn.Contains("带压松开"));
    }

    static void TestTwoWay()
    {
        Console.WriteLine("=== 离线台两路（人手夹紧） ===");
        var m = Bench(BenchKind.SafetyOffline);
        m.P["dy_clamp"] = m.P["dy_release"] = 0;
        m.WriteRelays(0x01); Run(m, 1);
        Check("能给压，不误报没夹紧", m.Pressure > 0 && lastWarn == null);
        var self = Bench(BenchKind.SafetyOffline);
        self.P["dy_clamp"] = self.P["dy_release"] = 0; self.Mode = DriveMode.Self;
        Check("「自己走」不等液压，三次起跳做完", Run(self, 200, () => self.Pops >= 3));
    }

    static void TestRelayFaults()
    {
        Console.WriteLine("=== 继电器故障 ===");
        var m = Bench(BenchKind.SafetyOnline);
        m.P["relayFault"] = (int)RelayFault.SupplyDead;
        m.WriteRelays(0x01); Run(m, 3);
        Check("给压阀不动作：压力不涨", m.Pressure == 0);
        m.P["relayFault"] = (int)RelayFault.SupplyStuck;
        Run(m, 1); m.WriteRelays(0x00); double p = m.Pressure; Run(m, 1);
        Check("给压阀关不上：断电还在涨", m.Pressure > p);
        m.P["relayFault"] = (int)RelayFault.VentDead;
        m.WriteRelays(0x02); Run(m, 0.1); p = m.Pressure; Run(m, 3);
        Check("泄压阀不动作：压力不掉", p > 0.05 && Math.Abs(m.Pressure - p) < p * 0.05);
    }

    static void TestBreathPump()
    {
        Console.WriteLine("=== 呼吸阀用气泵供气 ===");
        foreach (bool neg in new[] { false, true })
        {
            var m = Bench(BenchKind.Breath);
            if (neg) m.ToggleDirection();
            m.PumpCommand(0x32, 0); m.PumpCommand(0x31, 1);
            System.Threading.Thread.Sleep(250);
            Check((neg ? "负压" : "正压") + "：气泵打到开启（" + m.PumpRpm + " 转）", Run(m, 120, () => m.Open) && (neg ? m.Pressure < 0 : m.Pressure > 0));
            m.PumpCommand(0x31, 0); Run(m, 5);
            Check("停泵后回座、不再出气", !m.Open && m.PumpLpm == 0);
        }
        var s = Bench(BenchKind.SafetyOnline);
        s.PumpCommand(0x32, 0); s.PumpCommand(0x31, 1); System.Threading.Thread.Sleep(250); Run(s, 60);
        Check("安全阀台子：气泵自己一路，不影响校验压力（" + s.PumpKpa.ToString("0.0") + " kPa）", s.PumpKpa > 40 && s.Pressure == 0);
        var old = new BenchSettings();
        old.Benches[BenchKind.SafetyOnline] = new BenchSetup { Rows = new List<ChanRow> { new ChanRow { Op = "03", Kind = ChanKind.Temp } } };
        old.Benches[BenchKind.SafetyOnline].P["dy_vent"] = 7;
        BenchSetup up = old.Of(BenchKind.SafetyOnline);
        Check("旧设置文件：补上 01，已占用的 03 不动，DY7 改成不用", up.Rows.Count == 2 && up.Rows[1].Op == "01" && up.Rows[0].Kind == ChanKind.Temp && up.P["dy_vent"] == 0);
    }

    static Verdict Judge(params byte[] f) { return CmdAudit.Check(f).Verdict; }

    static Verdict Write(BenchModel m, int bits) { var r = CmdAudit.Check(new byte[] { 0x12, (byte)bits }); m.WriteRelays(bits, r); Run(m, 0.1); lastRec = r; return r.Verdict; }
    static CmdRecord lastRec;

    static void TestAudit()
    {
        Console.WriteLine("=== 上位机命令核对 ===");
        Check("正确的命令都判对", Judge(0x02) == Verdict.Ok && Judge(0x11) == Verdict.Ok && Judge(0x12, 0x7F) == Verdict.Ok && Judge(0x31, 1) == Verdict.Ok && Judge(0x32, 100) == Verdict.Ok && Judge(0x33) == Verdict.Ok);
        Check("12 80 判错（没有 bit7）", Judge(0x12, 0x80) == Verdict.Wrong);
        Check("31 02 判错", Judge(0x31, 2) == Verdict.Wrong);
        Check("32 65 判错（超过 100）", Judge(0x32, 101) == Verdict.Wrong);

        var m = Bench(BenchKind.SafetyOffline);
        Check("没夹紧就给压判错", Write(m, 0x01) == Verdict.Wrong);
        m.ResetAll();
        Check("先夹紧判对", Write(m, 0x04) == Verdict.Ok && lastRec.Meaning.Contains("夹紧"));
        Run(m, 4);
        Check("夹紧后给压判对", Write(m, 0x01) == Verdict.Ok);
        Run(m, 3);
        Check("给压泄压同时导通判错", Write(m, 0x03) == Verdict.Wrong);
        Check("带压开回油判错", Write(m, 0x08) == Verdict.Wrong);
        Check("夹紧和回油同时导通判错", Write(m, 0x0C) == Verdict.Wrong);
        Check("导通没分配的 DY6 判错", Write(m, 0x20) == Verdict.Wrong && lastRec.Problem.Contains("DY6"));
        m.P["relayFault"] = (int)RelayFault.VentDead;
        Check("模拟的阀故障不算校验台的错", Write(m, 0x02) == Verdict.Ok);

        var c = Bench(BenchKind.SafetyOffline); string miss = null; c.Missing += (v, s) => miss = s;
        Write(c, 0x04); Run(c, 0.2); Write(c, 0x00);
        Check("小油缸只夹到 0.8 MPa 也算夹紧", c.Hydraulic < 1.3 && Write(c, 0x01) == Verdict.Ok);
        c.P["hydLeak"] = 60; Run(c, 5);
        Check("给压途中夹紧力掉光、还不断给压：记错", miss != null && miss.Contains("液压只剩"));

        var a = new CmdAudit(null);
        var o = Bench(BenchKind.SafetyOnline);
        o.Missing += a.Missing;
        o.P["dValve"] = 0;   // 阀门卡住不开
        Write(o, 0x01); Run(o, 60, () => a.Wrong > 0);
        Check("超过 120% 还不断给压：记一次错", a.Wrong == 1 && a.LastProblem.Contains("120%"));
        Run(o, 5); Check("同一次给压只记一次", a.Wrong == 1);
        Write(o, 0x02); Run(o, 60);
        Write(o, 0x01); o.SilentFor = 6; Run(o, 0.2);
        Check("给压时 5 秒没有命令：记错", a.Wrong == 2 && a.LastProblem.Contains("5 秒"));

        var p = Bench(BenchKind.Breath);
        var r = CmdAudit.Check(new byte[] { 0x31, 1 }); p.PumpCommand(0x31, 1, r);
        Check("没设流量就启动气泵：注意", r.Verdict == Verdict.Doubt);
        a.Clear(); a.Add(CmdAudit.Check(new byte[] { 2 }));
        Check("正常轮询只计数、不进表", a.Total == 1 && a.Take().Count == 0);
    }

    // 把一串继电器写入在真实气路里走一遍。每步「位图:等到什么」，返回判错的条数
    static int Play(string steps, out string first)
    {
        var a = new CmdAudit(null);
        var m = Bench(BenchKind.SafetyOffline);
        m.Missing += a.Missing;
        foreach (string st in steps.Split(' '))
        {
            int bits = Convert.ToInt32(st.Substring(0, 2), 16);
            var r = CmdAudit.Check(new byte[] { 0x12, (byte)bits });
            m.WriteRelays(bits, r); a.Add(r);
            switch (st.Substring(2))
            {
                case "c": Run(m, 10, () => m.Hydraulic >= 5); break;    // 夹紧
                case "p": Run(m, 60, () => m.Open); Run(m, 0.8); break; // 起跳
                case "s": Run(m, 60, () => m.Pressure >= 0.9); break;   // 升到密封压力
                case "v": Run(m, 90, () => m.Pressure < 0.01); break;   // 泄干净
                case "h": Run(m, 0.4); break;                           // 泄到一半
                case "w": Run(m, 6); break;                             // 等 6 秒
                default: Run(m, 0.2); break;
            }
        }
        first = a.LastProblem;
        return a.Wrong + a.Doubt;
    }

    static void TestOrder()
    {
        Console.WriteLine("=== 动作顺序：流程图的标准顺序不报错，弄错任何一步都要抓到 ===");
        string why;
        Check("标准顺序（断回油→夹紧→泄→三次→密封→泄→松开）", Play("00 04c 00 02v 01p 02v 01p 02v 01p 02v 01s 00w 02v 0Av", out why) == 0);
        Check("密封时补压不报错", Play("00 04c 00 01s 00 01 00 01 00 02v 0A", out why) == 0);
        Check("升压中暂停再继续不报错", Play("04c 00 01 00w 01p 02v", out why) == 0);
        var broken = new Dictionary<string, string>
        {
            { "漏了夹紧", "00 02v 01p 02v" },
            { "两次给压之间漏了泄压", "00 04c 00 01p 00 01p 02v" },
            { "没泄干净就给下一次", "00 04c 00 01p 02h 01p 02v" },
            { "没泄压就松开", "00 04c 00 01p 08" },
            { "先松开后泄压", "00 04c 00 01s 0A 02v" },
            { "回油没断就夹紧", "08 0Cc 00 02v" },
            { "回油没断就给压", "00 04c 08 09" },
            { "开启后不断给压", "00 04c 00 01p 01w 02v" },
            { "泄压时没断给压", "00 04c 00 01p 03v" },
            { "用错一路（DY5）", "00 04c 00 11p 02v" },
        };
        foreach (var kv in broken) { int n = Play(kv.Value, out why); Check("抓到「" + kv.Key + "」：" + why, n > 0); }

        Console.WriteLine("=== 脚本控制的真实气路 ===");
        double t = 100;
        var sb = NewBoard("bench");
        sb.Audit = new CmdAudit(null); sb.Now = () => t;
        var c = MiniJson.Parse(File.ReadAllText(sb.ControlPath)) as Dictionary<string, object>;
        c["mode"] = "bench";
        c["bench"] = new Dictionary<string, object> { { "kind", "offline" }, { "set", 1.6 }, { "reseat", 1.2 }, { "src", 5.0 }, { "range_08", 10.0 } };
        ScriptBoard.WriteJsonAtomic(sb.ControlPath, c); sb.ReloadControl();
        Action<int, double> go = (bits, sec) => { sb.Answer(new byte[] { 0x12, (byte)bits }, new CmdRecord()); for (double e = t + sec; t < e; t += 0.05) sb.Tick(); };
        go(4, 1);
        Check("液压 4 MPa 按 0~10 量程回", Math.Abs(sb.HydAdc / 32767.0 * 10 - sb.Real.Hydraulic) < 0.01 && sb.HydAdc > 10000);
        go(0, 0.2); go(1, 12);
        Check("升到 1.6 起跳", sb.Real.Pops > 0);
        go(2, 1); sb.WriteStatus(true);
        var st = MiniJson.Parse(File.ReadAllText(sb.StatusPath)) as Dictionary<string, object>;
        Check("状态文件带动作顺序：" + st["relay_seq"], (string)st["relay_seq"] == "04 00 01 02");
        ((Dictionary<string, object>)c["bench"])["hand"] = "supply"; c["relay_reset_seq"] = 5.0;
        ScriptBoard.WriteJsonAtomic(sb.ControlPath, c); sb.ReloadControl(); sb.ReloadControl();
        for (double e = t + 3; t < e; t += 0.05) sb.Tick();
        double up = sb.Real.Pressure;
        ((Dictionary<string, object>)c["bench"])["hand"] = "vent";
        ScriptBoard.WriteJsonAtomic(sb.ControlPath, c); sb.ReloadControl();
        for (double e = t + 3; t < e; t += 0.05) sb.Tick();
        Check("人手开关阀：给压上升、泄压下降，动作顺序里没有继电器", up > 0.2 && sb.Real.Pressure < up && sb.Real.Order.Sequence == "");
        Check("状态文件带真实压力和核对结果", st.ContainsKey("real_p") && st.ContainsKey("cmd_problems") && st.ContainsKey("sim_started"));
    }

    // 跟 board_sim.py 逐条比对用：照着文件里的操作走，每一步打印应答和状态（见 compare.py）
    static void Replay(string opsFile, string dir)
    {
        double t = 1000;
        Directory.CreateDirectory(dir);
        var sb = new ScriptBoard(new ScriptOptions { Port = "COM9", ControlPath = Path.Combine(dir, "control.json"), StatusPath = Path.Combine(dir, "status.json") });
        sb.Now = () => t; t += 0.0; sb.ResetClock();
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        using (var w = new StreamWriter(Path.Combine(dir, "cs.txt")))
            foreach (string line in File.ReadAllLines(opsFile))
            {
                string arg = line.Substring(2), reply = "-";
                if (line[0] == 'C') { File.WriteAllText(sb.ControlPath, arg); sb.ReloadControl(); }
                else if (line[0] == 'T') { t += double.Parse(arg, ci); sb.Tick(); }
                else reply = Hex(sb.Handle(int.Parse(arg, ci)));
                w.WriteLine(string.Join("|", reply, sb.RelayBits, sb.Adc, sb.HydAdc, sb.BubbleCount, sb.Pump.FlowSet, sb.Pump.Rpm(t), sb.PumpKpa.ToString("0.000", ci), sb.PumpLpm.ToString("0.000", ci)));
            }
    }

    static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--replay") { Replay(args[1], args[2]); return; }
        if (args.Length > 0) { WorkRoot = args[0]; Directory.CreateDirectory(WorkRoot); }
        Console.WriteLine("=== ScriptBoard 协议应答表 ===");
        var sb = NewBoard("proto");
        // 压力通道 2/5/6/7 都回同一个压力（初值 0 -> 00 00）
        sb.Adc = 0x1234;
        foreach (int c in new[] { 2, 5, 6, 7 })
            Check("压力通道 " + c + " -> 12 34", Eq(sb.Handle(c), 0x12, 0x34));
        // 位移计 4 -> move_adc（这里默认 0）
        Check("位移计 4 -> 00 00", Eq(sb.Handle(4), 0x00, 0x00));
        // 液压 8
        sb.HydAdc = 0x0ABC;
        Check("液压 8 -> 0A BC", Eq(sb.Handle(8), 0x0A, 0xBC));
        // 气泡计数 9 -> 2 字节
        sb.BubbleCount = 0x0102;
        Check("气泡计数 9 -> 01 02", Eq(sb.Handle(9), 0x01, 0x02));
        // 气泡清零 0x10 / 0x0A -> 1 字节 00，并归零
        Check("清零 0x10 -> 00", Eq(sb.Handle(0x10), 0x00));
        Check("清零后计数=0", sb.BubbleCount == 0);
        sb.BubbleCount = 5;
        Check("清零 0x0A -> 00", Eq(sb.Handle(0x0A), 0x00));
        Check("0x0A 清零后计数=0", sb.BubbleCount == 0);
        // 读继电器 0x11 -> 11 <bits&1F>
        sb.RelayBits = 0x1F;
        Check("读继电器 0x11 -> 11 1F", Eq(sb.Handle(0x11), 0x11, 0x1F));
        // 写继电器 0x12 xx -> 12 <bits>，并改状态
        Check("写继电器 0x1205 -> 12 05", Eq(sb.Handle((0x12 << 8) | 0x05), 0x12, 0x05));
        Check("写继电器后 relay_bits=5", sb.RelayBits == 5);
        Check("写继电器取低 7 位（DY1~DY6、DY8）0x12FF -> 12 7F", Eq(sb.Handle((0x12 << 8) | 0xFF), 0x12, 0x7F));
        // 未知命令 -> 00 00
        Check("未知命令 0x44 -> 00 00", Eq(sb.Handle(0x44), 0x00, 0x00));

        Console.WriteLine("=== FeedStream 成帧 ===");
        var sf = NewBoard("frame");
        sf.Adc = 0x00AA;
        // 单独的 00 丢掉；11 00 丢掉不回；0x12 05 回 12 05；0x02 回压力
        var reps = sf.FeedStream(new byte[] { 0x00, 0x11, 0x00, 0x12, 0x05, 0x02 });
        Check("FeedStream 条数=2（11 00 不回）", reps.Count == 2);
        Check("FeedStream[0]=12 05", reps.Count > 0 && Eq(reps[0], 0x12, 0x05));
        Check("FeedStream[1]=00 AA（压力）", reps.Count > 1 && Eq(reps[1], 0x00, 0xAA));
        // 0x11 单发在流尾 -> 回 11
        var rep2 = sf.FeedStream(new byte[] { 0x11 });
        Check("FeedStream 尾部 11 单发 -> 11 xx", rep2.Count == 1 && rep2[0][0] == 0x11);

        Console.WriteLine("=== pump 上升 / 起跳 / 回座 ===");
        var sp = NewBoard("pump", new Dictionary<string, object> {
            { "mode", "pump" }, { "step", 1000.0 }, { "interval_ms", 100.0 },
            { "pop_adc", 5000.0 }, { "reseat_adc", 1000.0 }, { "supply_bit", 0.0 }, { "vent_bit", 1.0 }
        });
        // 给压那一路 DY1 导通
        sp.Handle((0x12 << 8) | 0x01);
        Check("给压后 relay_bits bit0 on", (sp.RelayBits & 1) == 1);
        // 走 3 tick：1000*3 = 3000
        sp.ApplyTicks(3, 0.1);
        Check("pump 上升 3 tick -> 3000", sp.Adc == 3000);
        // 再走 3 tick -> 6000 >= pop 5000 -> 回座到 1000
        sp.ApplyTicks(3, 0.1);
        Check("pump 到 pop 回座 -> 1000", sp.Adc == 1000);
        // 切泄压：DY1 off, DY2(vent bit1) on
        sp.Handle((0x12 << 8) | 0x02);
        sp.ApplyTicks(1, 0.1);
        Check("pump 泄压 1 tick -> 0（1000-1000）", sp.Adc == 0);

        Console.WriteLine("=== manual 模式取 control.adc ===");
        var sm = NewBoard("manual", new Dictionary<string, object> { { "mode", "manual" }, { "adc", 1234.0 } });
        sm.ApplyTicks(1, 0.1);
        Check("manual adc=1234", sm.Adc == 1234);

        Console.WriteLine("=== 气泡累计 ===");
        var bub = NewBoard("bubble", new Dictionary<string, object> {
            { "mode", "manual" }, { "adc", 1000.0 }, { "bubble_per_sec", 10.0 }, { "interval_ms", 100.0 }
        });
        // 10 个/秒 * 0.1s * 10 tick = 10 个
        bub.ApplyTicks(10, 0.1);
        Check("气泡 10/s 过 1s -> 10 个", bub.BubbleCount == 10);
        // adc=0 时不冒泡
        var bub2 = NewBoard("bubble0", new Dictionary<string, object> {
            { "mode", "manual" }, { "adc", 0.0 }, { "bubble_per_sec", 10.0 }, { "interval_ms", 100.0 }
        });
        bub2.ApplyTicks(10, 0.1);
        Check("adc=0 不冒泡 -> 0 个", bub2.BubbleCount == 0);

        Console.WriteLine("=== 液压 clamp/return ===");
        var hy = NewBoard("hyd", new Dictionary<string, object> {
            { "mode", "manual" }, { "hyd_step", 2000.0 }, { "clamp_bit", 2.0 }, { "return_bit", 3.0 }
        });
        hy.Handle((0x12 << 8) | 0x04);  // DY3 = clamp_bit=2
        hy.ApplyTicks(3, 0.1);
        Check("液压夹紧 3 tick -> 6000", hy.HydAdc == 6000);
        hy.Handle((0x12 << 8) | 0x08);  // DY4 = return_bit=3
        hy.ApplyTicks(2, 0.1);
        Check("液压回油 2 tick -> 2000", hy.HydAdc == 2000);

        Console.WriteLine("=== relay_offline ===");
        var off = NewBoard("offline", new Dictionary<string, object> { { "relay_offline", true } });
        off.RelayBits = 0x1F;
        Check("relay_offline 读继电器 -> 00 00", Eq(off.Handle(0x11), 0x00, 0x00));

        Console.WriteLine("=== relay_write_fail ===");
        var wf = NewBoard("writefail", new Dictionary<string, object> { { "relay_write_fail", true } });
        Check("relay_write_fail 写继电器 -> 00 00", Eq(wf.Handle((0x12 << 8) | 0x07), 0x00, 0x00));
        Check("relay_write_fail bits 不变=0", wf.RelayBits == 0);

        Console.WriteLine("=== relay_reset_seq ===");
        var rs = NewBoard("resetseq");
        rs.Handle((0x12 << 8) | 0x1F);
        rs.HydAdc = 12345;
        Check("reset 前 bits=1F", rs.RelayBits == 0x1F);
        // 写入 relay_reset_seq，reload 后清零一次
        var ctrl = MiniJson.Parse(File.ReadAllText(rs.ControlPath)) as Dictionary<string, object>;
        ctrl["relay_reset_seq"] = 1.0;
        ScriptBoard.WriteJsonAtomic(rs.ControlPath, ctrl);
        rs.ReloadControl();
        Check("reset_seq=1 -> bits 清零", rs.RelayBits == 0);
        Check("reset_seq=1 -> hyd 清零", rs.HydAdc == 0);
        // 同一个 seq 再 reload 不再清
        rs.Handle((0x12 << 8) | 0x03);
        rs.ReloadControl();
        Check("同一 seq 不再清零 -> bits=3", rs.RelayBits == 3);
        // 换新 seq -> 再清一次
        ctrl["relay_reset_seq"] = 2.0;
        ScriptBoard.WriteJsonAtomic(rs.ControlPath, ctrl);
        rs.ReloadControl();
        Check("新 seq=2 -> bits 再清零", rs.RelayBits == 0);

        Console.WriteLine("=== 状态文件写出 ===");
        var st = NewBoard("status");
        st.Handle((0x12 << 8) | 0x05);
        st.Adc = 777; st.HydAdc = 888; st.BubbleCount = 9;
        st.WriteStatus(true);
        var status = MiniJson.Parse(File.ReadAllText(st.StatusPath)) as Dictionary<string, object>;
        Check("status.relay_bits=5", status != null && Convert.ToInt32((double)status["relay_bits"]) == 5);
        Check("status.relay_text=0000101", status != null && (string)status["relay_text"] == "0000101");
        Check("status.adc=777", status != null && Convert.ToInt32((double)status["adc"]) == 777);
        Check("status.port=COM9", status != null && (string)status["port"] == "COM9");

        TestLeak();
        TestPump();
        TestDy();
        TestFollowStation();
        TestOfflineFlow();
        TestTwoWay();
        TestRelayFaults();
        TestBreathPump();
        TestAudit();
        TestOrder();

        Console.WriteLine();
        Console.WriteLine("TOTAL pass=" + pass + " fail=" + fail);
        Environment.Exit(fail == 0 ? 0 : 1);
    }
}
