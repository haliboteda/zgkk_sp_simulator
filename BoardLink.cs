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
        public bool BubbleReset;    // 气泡置零：回 1 个字节 00
    }

    // 占着串口、按数采板的协议应答校验台。协议见 zgkk docs/数采板通信协议.md：
    // 传感器是单字节命令码、回 2 字节；0x11 读继电器回 11 + 状态；0x12 xx 写继电器回 12 + 状态；
    // 气泡置零回 1 字节。校验台读继电器发的是「11 00」，紧跟在 0x11 后面的 00 是填充，不是命令。
    public class BoardLink : IDisposable
    {
        const int CmdRelayRead = 0x11, CmdRelayWrite = 0x12;
        const int FrameGapMs = 100;   // 0x12 后面等数据字节的上限；9600 波特一个字节约 1 ms

        SerialPort port;
        bool lastWasRelayRead;

        // 不为 null = 脚本控制模式：收发完全走 board_sim 的成帧/应答规则，不碰上面那张 Table。
        public volatile ScriptBoard Script;

        public volatile Dictionary<int, Reply> Table = new Dictionary<int, Reply>();
        public volatile int DelayMs;
        public Func<int> Bubbles;               // 现在的气泡数
        public Func<int> RelayBits;             // 现在的继电器状态
        public Action<int> RelayWritten;        // 校验台写了继电器
        public Action BubbleZeroed;             // 校验台发了气泡置零
        public Action<int> UnknownOp;           // 校验台发了通道表里没有的命令码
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
            try { port.DataReceived -= OnData; if (port.IsOpen) port.Close(); } catch { }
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
            if (Script != null) { OnDataScript(sp); return; }
            try
            {
                while (sp.IsOpen && sp.BytesToRead > 0)
                {
                    int b0 = sp.ReadByte();
                    if (b0 < 0) return;
                    bool pad = lastWasRelayRead && b0 == 0x00;
                    lastWasRelayRead = b0 == CmdRelayRead;
                    if (pad) continue;
                    int b1 = 0;
                    if (b0 == CmdRelayWrite)
                    {
                        // 只来了一个 0x12 就不回，也不能把下一帧的头一个字节吞掉
                        sp.ReadTimeout = FrameGapMs;
                        try { b1 = sp.ReadByte(); } catch (TimeoutException) { continue; }
                        if (b1 < 0) return;
                    }
                    Interlocked.Increment(ref Received);
                    Interlocked.Exchange(ref LastRx[b0 & 0xFF], DateTime.UtcNow.Ticks);
                    byte[] tx = Answer(b0, b1);
                    if (tx == null) continue;
                    int delay = DelayMs;
                    if (delay > 0) Thread.Sleep(delay);
                    sp.Write(tx, 0, tx.Length);
                    Interlocked.Increment(ref Sent);
                }
            }
            catch (TimeoutException) { }
            catch (InvalidOperationException) { }   // 读到一半口被关了
            catch (System.IO.IOException) { }
        }

        // 脚本控制模式的收发：1:1 复刻 board_sim.read_command + handle。
        // 单字节命令立即应答；0x11 后面紧跟字节 -> 整条丢掉不回（11 00 不回）；0x12 要等齐第二字节。
        void OnDataScript(SerialPort sp)
        {
            ScriptBoard sb = Script;
            try
            {
                while (sp.IsOpen && sp.BytesToRead > 0)
                {
                    int b0 = sp.ReadByte();
                    if (b0 < 0) return;
                    if (b0 == 0x00) continue;                       // 单独的 00 不是命令，丢掉
                    byte[] frame;
                    if (b0 == CmdRelayRead)
                    {
                        Thread.Sleep(20);                           // 等后面的填充字节（现场板子 11 00）
                        if (sp.IsOpen && sp.BytesToRead > 0) { try { sp.DiscardInBuffer(); } catch { } continue; }
                        frame = new byte[] { (byte)CmdRelayRead };
                    }
                    else if (b0 == CmdRelayWrite)
                    {
                        sp.ReadTimeout = 1000;                      // 两字节分两次到达也等得住
                        int b1;
                        try { b1 = sp.ReadByte(); } catch (TimeoutException) { continue; }
                        if (b1 < 0) return;
                        frame = new byte[] { CmdRelayWrite, (byte)b1 };
                    }
                    else frame = new byte[] { (byte)b0 };

                    Interlocked.Increment(ref Received);
                    Interlocked.Exchange(ref LastRx[frame[0] & 0xFF], DateTime.UtcNow.Ticks);
                    int cmd = frame.Length == 2 ? (frame[0] << 8) | frame[1] : frame[0];
                    sb.CmdCount++;
                    sb.ReloadControl();                             // 收到命令前重读，改了立刻生效
                    byte[] tx = sb.Handle(cmd);
                    if (tx != null) { sp.Write(tx, 0, tx.Length); Interlocked.Increment(ref Sent); }
                    sb.WriteStatus();
                }
            }
            catch (TimeoutException) { }
            catch (InvalidOperationException) { }
            catch (System.IO.IOException) { }
        }

        // null = 不回包
        byte[] Answer(int op, int arg)
        {
            if (op == CmdRelayRead) return new[] { (byte)CmdRelayRead, (byte)RelayBits() };
            if (op == CmdRelayWrite) { RelayWritten(arg); return new[] { (byte)CmdRelayWrite, (byte)arg }; }
            Reply r;
            if (!Table.TryGetValue(op, out r)) { Action<int> u = UnknownOp; if (u != null) u(op); return new byte[] { 0, 0 }; }   // 表里没有的命令码照旧回 00 00
            if (r.Silent) return null;
            if (r.BubbleReset) { BubbleZeroed(); return new byte[] { 0 }; }
            int raw = r.BubbleCount ? Math.Min(0xFFFF, Bubbles()) : r.Raw;
            return new[] { (byte)(raw >> 8), (byte)raw };
        }
    }
}
