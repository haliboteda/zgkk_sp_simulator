using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;

namespace zgkk_sp_simulator
{
    // 「假的台子」那一页：操作台按钮 + 参数表 + 曲线 + 继电器灯 + 通道表。
    // 算数在 BenchModel，串口在 BoardLink，设置在 BenchSettings；这里只管把它们接到界面上。
    // 所有设置改了立刻生效，自动存进 bench_settings.json。
    public partial class BenchForm : Form
    {
        const double StepSec = 0.05;      // 模型一步最多走多少秒
        const double CurveSpanSec = 60;   // 曲线显示最近多少秒

        readonly string[] cliArgs;
        readonly BenchSettings settings;
        readonly BenchModel model = new BenchModel();
        readonly BoardLink link = new BoardLink();
        readonly Random rnd = new Random();
        readonly List<PointF> history = new List<PointF>();   // (时间 秒, 压力)
        List<ChanRow> rows = new List<ChanRow>();
        readonly List<ParamDef> paramRows = new List<ParamDef>();   // 参数表每一行对应的定义，分组标题行是 null
        Label[] lamps = new Label[0];
        bool loading, dirty, paused;
        // 系统里的串口，键是口的名字。只在界面线程里读写
        readonly Dictionary<string, PortInfo> ports = new Dictionary<string, PortInfo>();
        bool connecting;
        readonly Stopwatch clock = Stopwatch.StartNew();   // 界面定时器不准（50ms 实际常是 60 多），按真正过去的时间走
        DateTime lastWarn = DateTime.MinValue;
        const double WarnHoldSec = 8;
        int tick;

        public BenchForm() : this(new string[0]) { }

        public BenchForm(string[] args)
        {
            cliArgs = args ?? new string[0];
            InitializeComponent();
            settings = BenchSettings.Load();
            RestoreWindow();

            cbBench.Items.AddRange(BenchConfig.BenchNames);
            cbUnit.Items.AddRange(BenchConfig.UnitNames);
            cKind.Items.AddRange(ChanRow.KindNames);
            cFault.Items.AddRange(ChanRow.FaultNames);
            cbSpeed.SelectedIndex = 0;

            model.Event += (msg, warn) => { if (IsHandleCreated) BeginInvoke(new Action(() => ShowStatus(msg, warn))); };
            link.Bubbles = () => model.Bubbles;
            link.RelayBits = () => model.RelayBits;
            link.RelayWritten = model.WriteRelays;
            link.BubbleZeroed = model.ZeroBubbles;

            loading = true;
            cbUnit.SelectedIndex = Math.Max(0, Math.Min(BenchConfig.UnitNames.Length - 1, settings.Unit));
            (settings.Mode == DriveMode.Relay ? rbRelay : settings.Mode == DriveMode.Self ? rbSelf : rbHand).Checked = true;
            model.Mode = settings.Mode;
            cbBench.SelectedIndex = (int)settings.Kind;
            loading = false;
            LoadBench();
        }

        // ---------- 串口 ----------
        // 规矩：凡是要「打开串口」的事（查占用、连接）一律放到后台线程做，界面线程只读注册表。
        // 打开一个串口最坏能卡好几秒（蓝牙口尤其），放在界面线程里整个窗口就僵住了

        private void BenchForm_Load(object sender, EventArgs e)
        {
            // 命令行给了串口号就选中它并自动连接（自动化测试这么用），否则选上次用的
            string cli = cliArgs.FirstOrDefault(a => a.StartsWith("COM", StringComparison.OrdinalIgnoreCase));
            RefreshPorts(cli != null ? cli.ToUpperInvariant() : settings.Port);
            if (cli != null) btnConnect_Click(this, EventArgs.Empty);
            simTimer.Start();
            portPoll.Start();
        }

        // 重新读一遍系统里的串口，下拉框跟着变；want = 要选中哪个（空 = 保持现在选的）。
        // 然后在后台挨个查占用，查出一个刷一个
        void RefreshPorts(string want = null)
        {
            if (string.IsNullOrEmpty(want)) want = cbPort.SelectedItem as string;
            List<PortInfo> found = PortList.Scan();
            // 上次用的 / 正连着的口系统里没有了，也留一行，标「不存在」
            foreach (string keep in new[] { want, link.IsOpen ? link.PortName : null })
                if (!string.IsNullOrEmpty(keep) && !found.Any(p => p.Name == keep)) found.Add(new PortInfo { Name = keep, Exists = false });
            foreach (PortInfo p in found)
            {
                PortInfo old;
                if (ports.TryGetValue(p.Name, out old)) { p.Free = old.Free; p.Probing = old.Probing; }
            }
            bool same = found.Count == cbPort.Items.Count && found.All(p => cbPort.Items.Contains(p.Name));
            ports.Clear();
            foreach (PortInfo p in found) ports[p.Name] = p;
            if (!same)
            {
                cbPort.BeginUpdate();
                cbPort.Items.Clear();
                foreach (PortInfo p in found) cbPort.Items.Add(p.Name);
                cbPort.EndUpdate();
            }
            if (cbPort.Items.Count > 0 && (cbPort.SelectedItem as string) != want)
                cbPort.SelectedItem = want != null && cbPort.Items.Contains(want) ? want : cbPort.Items[0];
            foreach (PortInfo p in found) Probe(p);
            ShowPortState();
        }

        // 后台查一个口是不是空着。蓝牙口不查；正连着的不用查；上一次还没查完的不重复查
        void Probe(PortInfo p)
        {
            if (p.Bluetooth || !p.Exists || p.Probing || connecting) return;
            if (link.IsOpen && link.PortName == p.Name) { p.Free = true; return; }
            p.Probing = true;
            string name = p.Name;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                bool free = BoardLink.IsFree(name);
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        PortInfo now;
                        if (!ports.TryGetValue(name, out now)) return;
                        now.Probing = false;
                        if (now.Free == free) return;
                        now.Free = free;
                        // 下拉开着的时候列表是另一个窗口，这样才能让它重画
                        cbPort.BeginUpdate(); cbPort.EndUpdate();
                        ShowPortState();
                    }));
                }
                catch (InvalidOperationException) { }   // 窗口已经关了
            });
        }

        private void cbPort_DropDown(object sender, EventArgs e) { RefreshPorts(); }

        private void cbPort_SelectedIndexChanged(object sender, EventArgs e) { ShowPortState(); }

        PortInfo PortOf(string name)
        {
            PortInfo p;
            return name != null && ports.TryGetValue(name, out p) ? p : new PortInfo { Name = name ?? "", Exists = false };
        }

        bool IsOurs(string name) { return link.IsOpen && link.PortName == name; }

        // 一个口的色点和一句话：绿 = 我们连着；灰 = 空着；红 = 被占着；蓝 = 蓝牙（不查占用）；空心 = 还在查 / 不存在
        Color PortColor(PortInfo p)
        {
            if (IsOurs(p.Name)) return Color.LimeGreen;
            if (!p.Exists) return Color.Transparent;
            if (p.Bluetooth) return Color.DodgerBlue;
            return p.Free == null ? Color.Transparent : p.Free.Value ? Color.Silver : Color.Red;
        }

        string PortNote(PortInfo p)
        {
            if (IsOurs(p.Name)) return "已连接";
            if (!p.Exists) return "系统里没有这个口";
            if (p.Bluetooth) return "蓝牙（不查占用）";
            return p.Kind + " · " + (p.Free == null ? "检查中…" : p.Free.Value ? "空闲" : "被占用");
        }

        private void cbPort_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            PortInfo p = PortOf((string)cbPort.Items[e.Index]);
            bool inBox = (e.State & DrawItemState.ComboBoxEdit) != 0;
            // 框里那一格不要选中时的蓝底（看着像出了错），列表里的照常高亮
            if (inBox) e.Graphics.FillRectangle(cbPort.Enabled ? SystemBrushes.Window : SystemBrushes.Control, e.Bounds); else e.DrawBackground();
            var dot = new Rectangle(e.Bounds.Left + 3, e.Bounds.Top + (e.Bounds.Height - 10) / 2, 10, 10);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color c = PortColor(p);
            if (c == Color.Transparent) e.Graphics.DrawEllipse(Pens.Silver, dot);
            else using (var b = new SolidBrush(c)) e.Graphics.FillEllipse(b, dot);
            bool selected = (e.State & DrawItemState.Selected) != 0 && !inBox;
            bool dim = !cbPort.Enabled || !p.Exists || p.Free == false && !IsOurs(p.Name);
            Color fore = selected ? SystemColors.HighlightText : dim ? Color.Gray : SystemColors.WindowText;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(e.Graphics, p.Name, e.Font, new Rectangle(dot.Right + 4, e.Bounds.Top, 52, e.Bounds.Height), fore, flags);
            if (!inBox) TextRenderer.DrawText(e.Graphics, PortNote(p), e.Font, new Rectangle(dot.Right + 58, e.Bounds.Top, e.Bounds.Width - 75, e.Bounds.Height), selected ? fore : Color.Gray, flags);
        }

        // 连接也在后台做：蓝牙口对面不在线时，打开要等很久才失败
        private void btnConnect_Click(object sender, EventArgs e)
        {
            if (connecting) return;
            if (link.IsOpen) { link.Close(); ShowStatus("串口已断开", false); RefreshPorts(); return; }
            string name = cbPort.SelectedItem as string;
            if (string.IsNullOrEmpty(name)) { ShowStatus("系统里一个串口都没有", true); return; }
            connecting = true;
            btnConnect.Enabled = cbPort.Enabled = false;
            btnConnect.Text = "连接中";
            ShowStatus("正在打开 " + name + (PortOf(name).Bluetooth ? "（蓝牙口，对面不在线的话要等一会儿）" : "") + " …", false);
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                string err = link.Open(name, 1500);
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        connecting = false;
                        btnConnect.Enabled = true;
                        lastWarn = DateTime.MinValue;
                        if (err != null) ShowStatus(err, true);
                        else { settings.Port = name; dirty = true; ShowStatus(name + " 已连接，等校验台发命令", false); }
                        RefreshPorts();
                    }));
                }
                catch (InvalidOperationException) { link.Close(); }   // 还没连上窗口就关了
            });
        }

        // 每秒一次：串口插拔了下拉框跟着变，选中的那个口重查一下占用。下拉开着的时候不动它，免得列表在手底下跳
        private void portPoll_Tick(object sender, EventArgs e)
        {
            if (cbPort.DroppedDown || connecting) return;
            List<PortInfo> found = PortList.Scan();
            bool same = found.All(p => ports.ContainsKey(p.Name)) && ports.Values.All(p => !p.Exists || found.Any(f => f.Name == p.Name));
            if (!same) { RefreshPorts(); return; }
            Probe(PortOf(cbPort.SelectedItem as string));
        }

        void ShowPortState()
        {
            if (connecting) return;
            btnConnect.Text = link.IsOpen ? "断开" : "连接";
            cbPort.Enabled = !link.IsOpen;
            Color c = PortColor(PortOf(cbPort.SelectedItem as string));
            if (c == Color.Transparent) c = Color.Gray;
            if (portState.BackColor != c) portState.BackColor = c;
            cbPort.Invalidate();
        }

        // 旧版页面另起一个进程开：它自己占串口，关掉那个窗口串口就放开了，两页互不牵连
        private void btnOld_Click(object sender, EventArgs e)
        {
            link.Close();
            ShowPortState();
            Process.Start(Application.ExecutablePath, "--old");
            ShowStatus("旧版页面已另开一个窗口；它要用串口，这一页先断开了", false);
        }

        private void BenchForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            simTimer.Stop();
            link.Dispose();
            // 记下窗口的位置和大小；最大化 / 最小化着关的，记的是还原之后的那个框
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            settings.WinX = r.X; settings.WinY = r.Y; settings.WinW = r.Width; settings.WinH = r.Height;
            settings.WinMax = WindowState == FormWindowState.Maximized;
            settings.Save();
        }

        // 窗口放回上次的位置和大小。那块屏幕现在不在了（比如拔了外接屏）就不管，照默认居中
        void RestoreWindow()
        {
            if (settings.WinW <= 0 || settings.WinH <= 0) return;
            var r = new Rectangle(settings.WinX, settings.WinY, Math.Max(MinimumSize.Width, settings.WinW), Math.Max(MinimumSize.Height, settings.WinH));
            var grip = new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 80), 30);   // 标题栏得有一截落在屏幕里，不然拖不回来
            if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(grip))) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = r;
            if (settings.WinMax) WindowState = FormWindowState.Maximized;
        }

        // ---------- 换台子 ----------

        private void cbBench_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (loading) return;
            settings.Kind = (BenchKind)cbBench.SelectedIndex;
            LoadBench();
            dirty = true;
        }

        void LoadBench()
        {
            loading = true;
            model.Kind = settings.Kind;
            BenchSetup setup = settings.Of(model.Kind);
            model.P = setup.P;
            rows = setup.Rows;
            model.ResetAll();
            history.Clear();
            cbUnit.Enabled = !model.IsBreath;
            BuildOps();
            BuildParamGrid();
            BuildChanGrid();
            BuildLamps();
            ShowMode();
            loading = false;
            ShowStatus("台子：" + BenchConfig.BenchNames[(int)model.Kind], false);
        }

        // ---------- 操作台 ----------

        void BuildOps()
        {
            opsPanel.Controls.Clear();
            foreach (Act a in model.Acts) opsPanel.Controls.Add(OpButton(model.ActName(a), a));
            if (model.IsBreath) opsPanel.Controls.Add(OpButton("换方向", "dir"));
            opsPanel.Height = (opsPanel.Controls.Count + 1) / 2 * 46;   // 两个一排，有几排占几排的高度
        }

        Button OpButton(string text, object tag)
        {
            var b = new Button
            {
                Text = text, Tag = tag, Size = new Size(141, 40), Margin = new Padding(0, 0, 6, 6), FlatStyle = FlatStyle.Flat,
                Font = new Font(Font.FontFamily, 12F, FontStyle.Bold), Name = "op_" + tag,
            };
            b.Click += (s, e) => { if (tag is Act) model.Press((Act)tag); else model.ToggleDirection(); };
            return b;
        }

        void ShowOps()
        {
            bool hand = model.Mode == DriveMode.Hand;
            foreach (Button b in opsPanel.Controls)
            {
                b.Enabled = hand;
                bool on = false, hot = false;
                if (b.Tag is Act)
                {
                    Act a = (Act)b.Tag;
                    on = a == Act.Supply ? model.Supply : a == Act.Vent ? model.Vent : a == Act.Clamp && model.Clamp;
                    hot = a == Act.Vent;
                }
                else b.Text = "换方向：" + (model.Negative ? "负压" : "正压");
                b.BackColor = on ? (hot ? Color.OrangeRed : Color.SeaGreen) : SystemColors.Control;
                b.ForeColor = on ? Color.White : SystemColors.ControlText;
            }
        }

        // ---------- 模式 / 单位 / 顶上那排按钮 ----------

        private void mode_CheckedChanged(object sender, EventArgs e)
        {
            if (loading || !((RadioButton)sender).Checked) return;
            model.Mode = rbRelay.Checked ? DriveMode.Relay : rbSelf.Checked ? DriveMode.Self : DriveMode.Hand;
            model.ModeChanged();
            settings.Mode = model.Mode;
            dirty = true;
            ShowMode();
            ShowStatus("模式：" + BenchConfig.ModeNames[(int)model.Mode], false);
        }

        void ShowMode() { lblModeTip.Text = BenchConfig.ModeNames[(int)model.Mode] + "：" + BenchConfig.ModeTips[(int)model.Mode]; }

        private void cbUnit_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (loading) return;
            settings.Unit = cbUnit.SelectedIndex;
            dirty = true;
        }

        private void btnPause_Click(object sender, EventArgs e)
        {
            paused = !paused;
            btnPause.Text = paused ? "继续" : "暂停";
        }

        // 清空数据：曲线、起跳次数、气泡数。压力和按钮状态不动
        private void btnClear_Click(object sender, EventArgs e)
        {
            model.ClearCounters();
            history.Clear();
            ShowStatus("已清空：曲线、起跳次数、气泡数", false);
        }

        // 全部复位：再加上压力归零、松开、按钮全部弹起、继电器状态清掉
        private void btnReset_Click(object sender, EventArgs e)
        {
            model.ResetAll();
            history.Clear();
            ShowStatus("全部复位", false);
        }

        private void btnDefaults_Click(object sender, EventArgs e)
        {
            string name = BenchConfig.BenchNames[(int)model.Kind];
            if (MessageBox.Show(this, "把「" + name + "」的参数、通道表、继电器分工都恢复成默认？", "恢复默认", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            settings.RestoreDefaults(model.Kind);
            LoadBench();
            dirty = true;
        }

        // ---------- 参数表 ----------

        void BuildParamGrid()
        {
            paramGrid.Rows.Clear();
            paramRows.Clear();
            string group = null;
            foreach (ParamDef d in BenchConfig.DefsFor(model))
            {
                if (d.Group != group)
                {
                    group = d.Group;
                    int h = paramGrid.Rows.Add(group, "", "");
                    paramRows.Add(null);
                    DataGridViewRow hr = paramGrid.Rows[h];
                    hr.ReadOnly = true;
                    hr.DefaultCellStyle.BackColor = hr.DefaultCellStyle.SelectionBackColor = Color.FromArgb(228, 231, 235);
                    hr.DefaultCellStyle.SelectionForeColor = Color.Black;
                    hr.DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
                }
                int i = paramGrid.Rows.Add(d.IsDy ? model.ActName(ActOf(d)) : d.Name, "", d.Unit == "P" ? model.PressureUnit : d.Unit);
                paramRows.Add(d);
                if (d.IsDy)
                {
                    var cell = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat };
                    cell.Items.Add("不用");
                    for (int n = 1; n <= 8; n++) cell.Items.Add("DY" + n);
                    paramGrid.Rows[i].Cells[1] = cell;
                }
                ShowParam(i);
            }
            paramGrid.ClearSelection();
        }

        static Act ActOf(ParamDef d) { return (Act)Enum.Parse(typeof(Act), d.Key.Substring(3), true); }

        void ShowParam(int row)
        {
            ParamDef d = paramRows[row];
            double v = model.P[d.Key];
            paramGrid.Rows[row].Cells[1].Value = d.IsDy ? (v >= 1 && v <= 8 ? "DY" + (int)v : "不用") : v.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private void paramGrid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0 || e.ColumnIndex != 1) return;
            ParamDef d = paramRows[e.RowIndex];
            if (d == null) return;
            string text = Convert.ToString(paramGrid.Rows[e.RowIndex].Cells[1].Value).Trim();
            double v;
            if (d.IsDy)
            {
                v = text.StartsWith("DY") ? int.Parse(text.Substring(2)) : 0;
                // 一路 DY 只能管一个动作
                ParamDef clash = v == 0 ? null : paramRows.FirstOrDefault(o => o != null && o != d && o.IsDy && model.P[o.Key] == v);
                if (clash != null)
                {
                    ShowStatus("DY" + v + " 已经给「" + model.ActName(ActOf(clash)) + "」用了，换一路", true);
                    loading = true; ShowParam(e.RowIndex); loading = false;
                    return;
                }
                model.P[d.Key] = v;
                BuildLamps();
            }
            else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v))
                model.P[d.Key] = v;
            else
            {
                ShowStatus("「" + d.Name + "」要填数字", true);
                loading = true; ShowParam(e.RowIndex); loading = false;
                return;
            }
            dirty = true;
        }

        // 下拉和勾选框一改就算数，不用等光标离开那一格
        private void grid_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            var g = (DataGridView)sender;
            if (g.IsCurrentCellDirty && !(g.CurrentCell is DataGridViewTextBoxCell)) g.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }

        private void grid_DataError(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; }

        // ---------- 继电器灯 ----------

        // 8 路一排。分了动作的写着管什么、校验台导通了就亮绿；没分动作的是灰的，不反馈
        void BuildLamps()
        {
            lampPanel.Controls.Clear();
            lamps = new Label[8];
            for (int n = 1; n <= 8; n++)
            {
                Act? act = null;
                foreach (Act a in model.Acts) if (model.DyOf(a) == n) act = a;
                lamps[n - 1] = new Label
                {
                    Text = "DY" + n + (act.HasValue ? " " + model.ActName(act.Value) : ""), Tag = act.HasValue, Name = "lamp" + n,
                    Size = new Size(act.HasValue ? 92 : 46, 24), Margin = new Padding(0, 0, 4, 0), TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = Color.Gainsboro, ForeColor = act.HasValue ? Color.Black : Color.DarkGray,
                };
                lampPanel.Controls.Add(lamps[n - 1]);
            }
        }

        void ShowLamps()
        {
            int bits = model.RelayBits;
            for (int n = 0; n < lamps.Length; n++)
            {
                bool on = (bool)lamps[n].Tag && (bits & (1 << n)) != 0;
                Color c = on ? Color.LimeGreen : Color.Gainsboro;
                if (lamps[n].BackColor != c) lamps[n].BackColor = c;
            }
        }

        // ---------- 通道表 ----------

        void BuildChanGrid()
        {
            chanGrid.Rows.Clear();
            foreach (ChanRow r in rows)
            {
                int i = chanGrid.Rows.Add(r.Op, ChanRow.KindNames[(int)r.Kind], Num(r.From), Num(r.To), r.Invert, ChanRow.FaultNames[(int)r.Fault], "", "", "");
                StyleChanRow(i);
            }
            chanGrid.ClearSelection();
        }

        static string Num(double v) { return v.ToString("0.######", CultureInfo.InvariantCulture); }

        // 没有量程的行（气泡、固定值）把用不上的格子涂灰、锁住
        void StyleChanRow(int i)
        {
            ChanRow r = rows[i];
            bool noFrom = r.Kind == ChanKind.BubbleCount || r.Kind == ChanKind.BubbleReset;
            foreach (int col in new[] { 2, 3 })
            {
                bool off = col == 2 ? noFrom : !r.HasRange;
                DataGridViewCell c = chanGrid.Rows[i].Cells[col];
                c.ReadOnly = off;
                c.Style.BackColor = off ? Color.FromArgb(240, 240, 240) : Color.White;
                c.Style.ForeColor = off ? Color.FromArgb(240, 240, 240) : Color.Black;
            }
        }

        private void chanGrid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0 || e.RowIndex >= rows.Count || e.ColumnIndex > 5) return;
            ChanRow r = rows[e.RowIndex];
            DataGridViewRow g = chanGrid.Rows[e.RowIndex];
            string text = Convert.ToString(g.Cells[e.ColumnIndex].Value).Trim();
            double v;
            switch (e.ColumnIndex)
            {
                case 0:
                    r.Op = text.ToUpperInvariant();
                    if (r.OpCode < 0 || r.OpCode > 0xFF) ShowStatus("命令码要填两位十六进制，比如 02、0A", true);
                    else if (r.OpCode == 0x11 || r.OpCode == 0x12) ShowStatus("11 和 12 是读写继电器的命令，不能当通道用", true);
                    break;
                case 1: r.Kind = (ChanKind)Math.Max(0, Array.IndexOf(ChanRow.KindNames, text)); StyleChanRow(e.RowIndex); break;
                case 2:
                case 3:
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                    {
                        ShowStatus("量程要填数字", true);
                        loading = true; g.Cells[e.ColumnIndex].Value = Num(e.ColumnIndex == 2 ? r.From : r.To); loading = false;
                        return;
                    }
                    if (e.ColumnIndex == 2) r.From = v; else r.To = v;
                    break;
                case 4: r.Invert = Convert.ToBoolean(g.Cells[4].Value); break;
                case 5: r.Fault = (ChanFault)Math.Max(0, Array.IndexOf(ChanRow.FaultNames, text)); break;
            }
            dirty = true;
        }

        private void btnAddRow_Click(object sender, EventArgs e)
        {
            rows.Add(new ChanRow { Op = "0C", Kind = ChanKind.Fixed });
            loading = true; BuildChanGrid(); loading = false;
            dirty = true;
        }

        private void btnDelRow_Click(object sender, EventArgs e)
        {
            if (chanGrid.CurrentCell == null || chanGrid.CurrentCell.RowIndex >= rows.Count) { ShowStatus("先点一下要删的那一行", true); return; }
            chanGrid.EndEdit();
            rows.RemoveAt(chanGrid.CurrentCell.RowIndex);
            loading = true; BuildChanGrid(); loading = false;
            dirty = true;
        }

        // 每一拍：算出每个命令码现在该回什么，换给串口那边；同时把表里后三列刷新
        void ShowChannels()
        {
            int jitter = (int)model.P["jitter"];
            var table = new Dictionary<int, Reply>();
            for (int i = 0; i < rows.Count && i < chanGrid.Rows.Count; i++)
            {
                ChanRow r = rows[i];
                int raw = r.Raw(model, jitter, rnd);
                int op = r.OpCode;
                // 同一个命令码写了两行，前面那一行算数
                if (op >= 0 && op != 0x11 && op != 0x12 && !table.ContainsKey(op))
                    table[op] = new Reply { Raw = Math.Max(0, raw), Silent = raw < 0, BubbleCount = r.Kind == ChanKind.BubbleCount, BubbleReset = r.Kind == ChanKind.BubbleReset };

                string value = r.Kind == ChanKind.Fixed || r.Kind == ChanKind.BubbleReset ? "—"
                    : r.Kind == ChanKind.Pressure ? ShowP(r.Value(model))
                    : r.Value(model).ToString(r.Kind == ChanKind.BubbleCount ? "0" : r.Kind == ChanKind.Lift ? "0.00" : "0.0") + " " + r.Unit(model);
                bool over = r.OverRange(model);
                if (over) value += "  超量程";
                string bytes = raw < 0 ? "" : r.Kind == ChanKind.BubbleReset ? "00" : (raw >> 8).ToString("X2") + " " + (raw & 0xFF).ToString("X2");
                DataGridViewRow g = chanGrid.Rows[i];
                SetCell(g.Cells[6], value, over ? Color.Red : Color.Black);
                SetCell(g.Cells[7], raw < 0 ? "（不回）" : raw.ToString(), r.Fault == ChanFault.Ok ? Color.Black : Color.Red);
                SetCell(g.Cells[8], bytes, Color.Black);
            }
            link.Table = table;
            link.DelayMs = Math.Max(0, (int)model.P["delay"]);
        }

        static void SetCell(DataGridViewCell c, string text, Color color)
        {
            if (!text.Equals(c.Value)) c.Value = text;
            if (c.Style.ForeColor != color) c.Style.ForeColor = color;
        }

        // ---------- 每一拍 ----------

        private void simTimer_Tick(object sender, EventArgs e)
        {
            double real = Math.Min(0.25, clock.Elapsed.TotalSeconds);   // 窗口被拖住之类卡了一下，不一口气补回来
            clock.Restart();
            if (!paused)
            {
                double todo = real * (cbSpeed.SelectedIndex == 2 ? 10 : cbSpeed.SelectedIndex == 1 ? 3 : 1);
                while (todo > 1e-6)
                {
                    double dt = Math.Min(StepSec, todo);
                    model.Step(dt);
                    history.Add(new PointF((float)model.Time, (float)model.Pressure));
                    todo -= dt;
                }
                while (history.Count > 0 && history[0].X < model.Time - CurveSpanSec) history.RemoveAt(0);
            }
            loading = true;        // 下面改表里的格子不是人改的，别当成设置变了
            ShowChannels();
            loading = false;
            ShowReadouts();
            ShowOps();
            ShowLamps();
            curve.Invalidate();
            if (++tick % 10 == 0 && dirty) { dirty = false; settings.Save(); }
        }

        // 按顶上选的单位显示一个压力（呼吸阀一律 Pa）
        string ShowP(double p)
        {
            if (model.IsBreath) return p.ToString("0") + " Pa";
            int u = Math.Max(0, cbUnit.SelectedIndex);
            return (p * BenchConfig.UnitFactor[u]).ToString(BenchConfig.UnitFormat[u]) + " " + BenchConfig.UnitShort[u];
        }

        void ShowReadouts()
        {
            lblPressure.Text = "校验压力 " + ShowP(model.Pressure);
            lblState.Text = model.Open ? "阀门 开启" : "阀门 关闭";
            lblState.BackColor = model.Open ? Color.OrangeRed : Color.Gainsboro;
            lblState.ForeColor = model.Open ? Color.White : Color.Black;
            string rate = model.BubblesPerMin > 0.05 ? "（约 " + model.BubblesPerMin.ToString("0") + " 个/分）" : "";
            lblSecond.Text = (model.IsOffline ? "液压 " + model.Hydraulic.ToString("0.0") + " MPa      " : "")
                + "位移 " + model.Lift.ToString("0.00") + " mm      流量 " + model.Flow.ToString(model.Flow < 10 ? "0.00" : "0") + " m³/h      声音 " + model.Sound.ToString("0")
                + " dB      气体温度 " + model.TempC.ToString("0.0") + " ℃      气泡 " + model.Bubbles + " 个" + rate + "      已起跳 " + model.Pops + " 次";
            lblTraffic.Text = link.IsOpen ? "收 " + link.Received + "  发 " + link.Sent : "串口没连";
        }

        // 底下那一行只放最近一句。红字（有问题）至少留 8 秒，期间普通消息不盖它，免得一闪就没了
        void ShowStatus(string msg, bool warn)
        {
            if (!warn && (DateTime.Now - lastWarn).TotalSeconds < WarnHoldSec) return;
            if (warn) lastWarn = DateTime.Now;
            lblStatus.Text = DateTime.Now.ToString("HH:mm:ss ") + msg;
            lblStatus.ForeColor = warn ? Color.Red : Color.Black;
        }

        // ---------- 曲线 ----------

        private void curve_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int w = curve.ClientSize.Width, h = curve.ClientSize.Height;
            const int left = 8, pad = 10;
            int head = Font.Height + 8;      // 最上面一排留给图例，曲线画在它下面
            Color blue = Color.FromArgb(28, 126, 214);
            double set = model.P["set"], top = set > 0 ? set * 1.25 : 1;
            double lo = model.Negative ? -top : 0, hi = model.Negative ? 0 : top;
            Func<double, float> y = v => (float)(h - pad - (v - lo) / (hi - lo) * (h - pad - head - pad));

            // 参考线：整定、回座、密封。两条压在同一个高度（比如回座和密封都是 0.9）就合成一条，名字写在一起，
            // 不然后画的盖住先画的，只看得见一种颜色，分不清是哪条
            var marks = new List<Tuple<double, string, Color>>
            {
                Tuple.Create(set, "整定", Color.Crimson), Tuple.Create(model.P["reseat"], "回座", Color.DarkOrange), Tuple.Create(model.SealPressure, "密封", Color.SeaGreen),
            };
            for (int i = 0; i < marks.Count; i++)
                for (int j = marks.Count - 1; j > i; j--)
                    if (Math.Abs(y(marks[i].Item1) - y(marks[j].Item1)) < 3)
                    {
                        marks[i] = Tuple.Create(marks[i].Item1, marks[i].Item2 + " = " + marks[j].Item2, marks[i].Item3);
                        marks.RemoveAt(j);
                    }
            foreach (Tuple<double, string, Color> m in marks)
            {
                float yy = y(model.Negative ? -m.Item1 : m.Item1);
                using (var pen = new Pen(m.Item3, 1.6F) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash }) g.DrawLine(pen, left, yy, w, yy);   // 粗细和图例里的线样一样
            }

            // 曲线
            if (history.Count >= 2)
            {
                double t0 = history[history.Count - 1].X - CurveSpanSec;
                var pts = new List<PointF>(history.Count);
                foreach (PointF p in history)
                    if (p.X >= t0) pts.Add(new PointF((float)(left + (p.X - t0) / CurveSpanSec * (w - left)), Math.Max(head, Math.Min(h, y(p.Y)))));
                if (pts.Count >= 2) using (var pen = new Pen(blue, 2F)) g.DrawLines(pen, pts.ToArray());
            }

            // 图例：最上面一排，从左到右是曲线和每条参考线各一项 —— 一小段线样 + 名字 + 数值
            g.FillRectangle(Brushes.White, 0, 0, w, head);
            int x = left;
            x = Legend(g, x, head, blue, false, "校验压力（最近 " + CurveSpanSec.ToString("0") + " 秒）");
            foreach (Tuple<double, string, Color> m in marks)
                x = Legend(g, x, head, m.Item3, true, m.Item2 + " " + ShowP(model.Negative ? -m.Item1 : m.Item1));
            g.DrawLine(Pens.Gainsboro, 0, head, w, head);
        }

        // 画图例里的一项，返回下一项从哪儿开始
        int Legend(Graphics g, int x, int head, Color color, bool dashed, string text)
        {
            using (var pen = new Pen(color, dashed ? 1.6F : 2F))
            {
                if (dashed) pen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
                g.DrawLine(pen, x, head / 2, x + 26, head / 2);
            }
            Size sz = TextRenderer.MeasureText(text, Font);
            TextRenderer.DrawText(g, text, Font, new Point(x + 30, (head - sz.Height) / 2), dashed ? color : Color.Black);
            return x + 30 + sz.Width + 18;
        }
    }
}
