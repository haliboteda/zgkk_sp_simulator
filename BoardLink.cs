using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Threading;
using Microsoft.Win32;

namespace zgkk_sp_simulator
{
    // 系统里的一个串口
    public class PortInfo
    {
        public string Name;         // COM3
        public string Kind = "";    // 蓝牙 / 虚拟串口 / USB 转串口 / 板载串口
        public bool Bluetooth;
        public bool Exists = true;  // false = 上次用过、现在系统里没有了
        public bool? Free;          // null = 还没查出来；蓝牙口不查，一直是 null
        public bool Probing;
    }

    public static class PortList
    {
        // 系统现在有哪些串口。从注册表读（和设备管理器同一个来源），瞬间读完，不碰设备本身。
        // 注册表里每个口记着它的驱动设备名，蓝牙的是 \Device\BthModem0 这种，靠它认出蓝牙口。
        // 蓝牙口不能拿「打开试试」去查占用：对面的设备不在线时，打开会卡住好几秒甚至更久
        public static List<PortInfo> Scan()
        {
            var list = new List<PortInfo>();
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM"))
                {
                    if (k != null)
                        foreach (string dev in k.GetValueNames())
                        {
                            string name = (k.GetValue(dev) as string ?? "").Trim().TrimEnd('\0').ToUpperInvariant();
                            if (!name.StartsWith("COM")) continue;
                            string d = dev.ToLowerInvariant();
                            bool bt = d.Contains("bth") || d.Contains("bluetooth");
                            list.Add(new PortInfo
                            {
                                Name = name, Bluetooth = bt,
                                Kind = bt ? "蓝牙" : d.Contains("com0com") || d.Contains("vspd") || d.Contains("virtual") ? "虚拟串口"
                                    : d.Contains("\\serial") ? "板载串口" : "USB 转串口",
                            });
                        }
                }
            }
            catch (Exception ex) { Console.WriteLine("读串口列表失败：" + ex.Message); }
            list.Sort((x, y) => Number(x.Name) - Number(y.Name));
            return list;
        }

        static int Number(string name) { int n; return int.TryParse(name.Substring(3), out n) ? n : 9999; }
    }

    // 一个命令码该回什么。界面线程每一拍算好一整张表换上去，串口线程只查表，两边不用抢锁
    public class Reply
    {
        public int Raw;             // 2 字节的值，高字节在前
        public bool Silent;         // 这一路不回包
        public bool BubbleCount;    // 回当时的气泡数（置零之后马上读也要是 0，所以不用表里的旧值）
        public string Text = "";    // 接的是什么、现在多少，写进核对记录
        public bool BubbleReset;    // 气泡置零：回 1 个字节 00
    }

    // 占着串口、按数采板的协议应答校验台。协议见 zgkk docs/数采板通信协议.md：
    // 传感器是单字节命令码、回 2 字节；0x11 读继电器回 11 + 状态；0x12 xx 写继电器回 12 + 状态；
    // 气泵 0x31 / 0x32 是两字节命令、0x33 查状态回 4 字节，交给 PumpUnit。气泡置零回 1 字节。发来的每一条都过一遍 CmdAudit。
    public class BoardLink : IDisposable
    {
        const int CmdRelayRead = 0x11, CmdRelayWrite = 0x12;
        const int FrameGapMs = 100;   // 0x12 后面等数据字节的上限；9600 波特一个字节约 1 ms

        SerialPort port;
        public CmdAudit Audit = new CmdAudit(null);
        public long LastCommand;                // 最后一条命令的时间（DateTime.UtcNow.Ticks），0 = 还没收到过

        // 不为 null = 脚本控制模式：收发完全走 board_sim 的成帧/应答规则，不碰上面那张 Table。
        public volatile ScriptBoard Script;

        public volatile Dictionary<int, Reply> Table = new Dictionary<int, Reply>();
        public volatile int DelayMs;
        public volatile RelayFault Fault;       // 继电器的毛病，这里只管「回得不对」的两种，阀不动作的在 BenchModel
        public Func<int, int, CmdRecord, byte[]> PumpCommand;   // 气泵命令（命令码、第二字节）→ 应答
        public Func<int> Bubbles;               // 现在的气泡数
        public Func<int> RelayBits;             // 现在的继电器状态
        public Action<int, CmdRecord> RelayWritten;   // 校验台写了继电器；做得不对的地方记进这条记录
        public Action BubbleZeroed;             // 校验台发了气泡置零
        // 每个命令码最后一次收到的时间（DateTime.UtcNow.Ticks），界面拿它让那一行亮一下
        public readonly long[] LastRx = new long[256];
        public long Received, Sent;             // 收发了多少条，界面上显示用

        public bool IsOpen { get { return port != null && port.IsOpen; } }
        public string PortName { get { return port == null ? "" : port.PortName; } }

        // 打不开返回原因；成功返回 null。
        // 被占着的话在 busyWaitMs 之内隔一会儿再试：我们自己后台查占用时也会把口打开一瞬间，正好撞上就会误报被占
        public string Open(string name, int busyWaitMs = 0)
        {
            Close();
            DateTime until = DateTime.Now.AddMilliseconds(busyWaitMs);
            while (true)
            {
                try
                {
                    var p = new SerialPort(name, 9600, Parity.None, 8, StopBits.One);
                    p.Open();
                    p.DataReceived += OnData;
                    p.ErrorReceived += OnError;
                    LastCommand = 0;
                    port = p;
                    return null;
                }
                catch (UnauthorizedAccessException)
                {
                    if (DateTime.Now >= until) return name + " 被别的程序占着";
                    Thread.Sleep(150);
                }
                catch (Exception ex) { return name + " 打不开：" + ex.Message; }
            }
        }

        public void Close()
        {
            if (port == null) return;
            try { port.DataReceived -= OnData; port.ErrorReceived -= OnError; if (port.IsOpen) port.Close(); } catch { }
            port = null;
        }

        public void Dispose() { Close(); }

        // 这个口现在能不能用：true = 空着；false = 被占着（包括被自己占着）
        public static bool IsFree(string name)
        {
            try { using (var probe = new SerialPort(name)) probe.Open(); return true; }
            catch (UnauthorizedAccessException) { return false; }
            catch { return true; }   // 口不存在：没人占
        }

        // 一次事件里可能有好几条命令，读到缓冲区空为止
        void OnData(object sender, SerialDataReceivedEventArgs e)
        {
            SerialPort sp = (SerialPort)sender;
            ScriptBoard sb = Script;
            try
            {
                while (sp.IsOpen && sp.BytesToRead > 0)
                {
                    byte[] f = ReadFrame(sp, sb != null ? 1000 : FrameGapMs);   // 脚本模式跟 board_sim.py 一样等 1 秒
                    if (f == null) continue;
                    Interlocked.Increment(ref Received);
                    Interlocked.Exchange(ref LastRx[f[0]], DateTime.UtcNow.Ticks);
                    Interlocked.Exchange(ref LastCommand, DateTime.UtcNow.Ticks);
                    CmdRecord rec = CmdAudit.Check(f);
                    // 一问一答：还没回，后面又来了字节
                    if (sp.BytesToRead > 0) rec.Blame(Verdict.Wrong, "没等应答就又发了 " + sp.BytesToRead + " 个字节");
                    byte[] tx;
                    if (sb != null)
                    {
                        sb.CmdCount++;
                        sb.ReloadControl();                             // 收到命令前重读，改了立刻生效
                        tx = sb.Answer(f, rec);
                    }
                    else
                    {
                        tx = Answer(f[0], f.Length > 1 ? f[1] : 0, rec);
                        if (tx != null && DelayMs > 0) Thread.Sleep(DelayMs);
                    }
                    rec.Tx = tx == null ? "（不回）" : CmdAudit.Hex(tx);
                    Audit.Add(rec);
                    // 先写状态再回：上位机收到应答就会动，测试脚本看到它动了再来读状态，不能读到旧的
                    if (sb != null) sb.WriteStatus();
                    if (tx != null) { sp.Write(tx, 0, tx.Length); Interlocked.Increment(ref Sent); }
                }
            }
            catch (TimeoutException) { }
            catch (InvalidOperationException) { }   // 读到一半口被关了
            catch (System.IO.IOException) { }
        }

        // 取一条命令；不成命令的（真板子不会应答）记成错，返回 null
        byte[] ReadFrame(SerialPort sp, int gapMs)
        {
            int b0 = sp.ReadByte();
            if (b0 < 0) return null;
            if (b0 == 0x00) { Audit.Garbage(new byte[] { 0 }, "单独的 00 不是命令"); return null; }
            if (b0 == CmdRelayRead)
            {
                // 11 后面紧跟着别的字节，真板子整条不回（11 00 就是这样）
                Thread.Sleep(20);
                int n = sp.BytesToRead;
                if (n == 0) return new[] { (byte)b0 };
                var all = new byte[n + 1];
                all[0] = (byte)b0;
                n = sp.Read(all, 1, n);
                Array.Resize(ref all, n + 1);
                Audit.Garbage(all, "读继电器只发 1 个字节 11，后面多了 " + n + " 个，真板子不回");
                return null;
            }
            if (b0 == CmdRelayWrite || PumpUnit.IsTwoByte(b0))
            {
                // 只来了头一个字节就不回，也不能把下一帧的头一个字节吞掉
                sp.ReadTimeout = gapMs;
                try
                {
                    int b1 = sp.ReadByte();
                    return b1 < 0 ? null : new[] { (byte)b0, (byte)b1 };
                }
                catch (TimeoutException) { Audit.Garbage(new[] { (byte)b0 }, b0.ToString("X2") + " 是两字节命令，少了第二个字节"); return null; }
            }
            return new[] { (byte)b0 };
        }

        void OnError(object sender, SerialErrorReceivedEventArgs e)
        {
            if (e.EventType == SerialError.Frame || e.EventType == SerialError.RXParity)
                Audit.Garbage(null, "字节收坏了，查上位机的波特率 / 校验位（要 9600、8、N、1）");
        }

        // null = 不回包
        byte[] Answer(int op, int arg, CmdRecord rec)
        {
            if (op == CmdRelayRead) return Fault == RelayFault.Offline ? new byte[2] : new[] { (byte)CmdRelayRead, (byte)RelayBits() };
            if (op == CmdRelayWrite)
            {
                if (Fault == RelayFault.Offline || Fault == RelayFault.WriteFail) return new byte[2];
                arg &= BenchModel.RelayMask;
                RelayWritten(arg, rec);
                return new[] { (byte)CmdRelayWrite, (byte)arg };
            }
            if (PumpUnit.Owns(op)) return PumpCommand(op, arg, rec);
            Reply r;
            if (!Table.TryGetValue(op, out r))
            {
                rec.Blame(CmdAudit.InProtocol(op) ? Verdict.Doubt : Verdict.Wrong,
                    CmdAudit.InProtocol(op) ? "通道表里没配 " + op.ToString("X2") + "，回了 00 00" : "协议和通道表里都没有命令 " + op.ToString("X2") + "，回了 00 00");
                return new byte[] { 0, 0 };
            }
            rec.Poll = !r.BubbleReset;
            rec.Meaning = r.BubbleReset ? "气泡计数清零" : "读通道 " + op.ToString("X2") + "：" + r.Text;
            if (r.Silent) return null;
            if (r.BubbleReset) { BubbleZeroed(); return new byte[] { 0 }; }
            int raw = r.BubbleCount ? Math.Min(0xFFFF, Bubbles()) : r.Raw;
            return new[] { (byte)(raw >> 8), (byte)raw };
        }
    }
}
