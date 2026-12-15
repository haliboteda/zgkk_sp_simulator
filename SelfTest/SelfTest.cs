// 脚本模式纯逻辑自测：不碰串口。把字节序列喂进 ScriptBoard，核对应答表；
// 再验 pump 上升/起跳/回座、气泡累计、relay_offline/relay_write_fail/relay_reset_seq。
// 编译时把 simulator 的 ScriptBoard.cs / MiniJson.cs 一起 csc 进来。
using System;
using System.Collections.Generic;
using System.IO;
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

    static void Main(string[] args)
    {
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
        Check("写继电器只取低5位 0x12FF -> 12 1F", Eq(sb.Handle((0x12 << 8) | 0xFF), 0x12, 0x1F));
        // 未知命令 -> 00 00
        Check("未知命令 0x33 -> 00 00", Eq(sb.Handle(0x33), 0x00, 0x00));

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
        Check("status.relay_text=00101", status != null && (string)status["relay_text"] == "00101");
        Check("status.adc=777", status != null && Convert.ToInt32((double)status["adc"]) == 777);
        Check("status.port=COM9", status != null && (string)status["port"] == "COM9");

        Console.WriteLine();
        Console.WriteLine("TOTAL pass=" + pass + " fail=" + fail);
        Environment.Exit(fail == 0 ? 0 : 1);
    }
}
