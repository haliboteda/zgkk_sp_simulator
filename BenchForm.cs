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
    public partial class BenchForm : Form, IMessageFilter
    {
        // 表格里的输入框只有换格子 / 回车才提交；点曲线、读数、空白处这些拿不到焦点的地方，输入框一直开着、值不算数。
        // 所以在窗口任何地方按下鼠标，只要不是点在正在输入的那个框里，就先把输入的值提交。
        // 只管文字框：下拉框选了就生效，而且它的列表是另一个窗口，在这里提交会把列表关掉
        public bool PreFilterMessage(ref Message m)
        {
            const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_NCLBUTTONDOWN = 0x00A1;
            if (m.Msg != WM_LBUTTONDOWN && m.Msg != WM_RBUTTONDOWN && m.Msg != WM_NCLBUTTONDOWN) return false;
            foreach (DataGridView g in new[] { paramGrid, chanGrid })
            {
                var box = g.EditingControl as TextBox;
                if (box == null || !g.IsCurrentCellInEditMode) continue;
                if (box.RectangleToScreen(box.ClientRectangle).Contains(Cursor.Position)) continue;
                g.EndEdit();
                // 点在表格外面：表格交出焦点，不然（EditOnEnter）它又把这一格打开，光标还在闪，看着像没采纳
                if (!g.RectangleToScreen(g.ClientRectangle).Contains(Cursor.Position) && g.ContainsFocus) ActiveControl = null;
            }
            return false;   // 只是顺手提交，这一下点击照常交给被点的控件
        }

        const double StepSec = 0.05;      // 模型一步最多走多少秒
        const double CurveSpanSec = 60;   // 曲线显示最近多少秒

        readonly string[] cliArgs;
        readonly BenchSettings settings;
        readonly BenchModel model = new BenchModel();
        readonly BoardLink link = new BoardLink();
        readonly CmdAudit audit = new CmdAudit(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs"));
        readonly Random rnd = new Random();
        readonly List<PointF> history = new List<PointF>();   // (时间 秒, 压力)
        readonly List<PointF> pumpHistory = new List<PointF>();   // (时间 秒, 气泵那条独立气路的压力 kPa)
        List<ChanRow> rows = new List<ChanRow>();
        readonly List<ParamDef> paramRows = new List<ParamDef>();   // 参数表每一行对应的定义，分组标题行是 null
        Label[] lamps = new Label[0];
        Label pumpLamp;
        bool loading, dirty, paused;
        // 系统里的串口，键是口的名字。只在界面线程里读写
        readonly Dictionary<string, PortInfo> ports = new Dictionary<string, PortInfo>();
        bool connecting;
        readonly Stopwatch clock = Stopwatch.StartNew();   // 界面定时器不准（50ms 实际常是 60 多），按真正过去的时间走
        DateTime lastWarn = DateTime.MinValue;
        const double WarnHoldSec = 8;
        int tick;

        // 脚本控制模式：串口应答全由 ScriptBoard 出，物理模型不参与。--script 缺省时这两个都是 null，一切照旧。
        readonly ScriptOptions scriptOpt;
        readonly ScriptBoard scriptBoard;

        public BenchForm() : this(new string[0]) { }

        public BenchForm(string[] args)
        {
            cliArgs = args ?? new string[0];
            scriptOpt = ScriptOptions.Parse(cliArgs);
            if (scriptOpt != null) { scriptBoard = new ScriptBoard(scriptOpt); link.Script = scriptBoard; scriptBoard.WriteStatus(true); }
            InitializeComponent();
            AddStepColumns();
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
            link.PumpCommand = model.PumpCommand;
            link.Audit = audit;
            if (scriptBoard != null) scriptBoard.Audit = audit;
            model.Missing += audit.Missing;
            BuildLogPanel();
            BuildSync();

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
            if (scriptBoard != null)
            {
                Text = "ZGKK 校验台模拟器 — 脚本控制";
                lblModeTip.Text = "脚本控制：串口应答全由 control.json 驱动，状态写回 status.json，这一页只读显示，不用人点。";
                RefreshPorts(scriptOpt.Port);
                btnConnect_Click(this, EventArgs.Empty);
                simTimer.Start();
                return;
            }
            string cli = cliArgs.FirstOrDefault(a => a.StartsWith("COM", StringComparison.OrdinalIgnoreCase));
            RefreshPorts(cli != null ? cli.ToUpperInvariant() : settings.Port);
            if (cli != null) btnConnect_Click(this, EventArgs.Empty);
            simTimer.Start();
            Application.AddMessageFilter(this);
            // 切到别的窗口、或者键盘把焦点移出表格，也算离开输入框
            Deactivate += (s, ev) => { paramGrid.EndEdit(); chanGrid.EndEdit(); };
            paramGrid.Leave += (s, ev) => paramGrid.EndEdit();
            chanGrid.Leave += (s, ev) => chanGrid.EndEdit();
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
            Application.RemoveMessageFilter(this);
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
            mults = setup.Mult;
            model.P = setup.P;
            rows = setup.Rows;
            model.ResetAll();
            ClearHistory();
            foreach (ChanRow r in rows) r.Station = false;
            ShowLocks();
            syncPanel.Enabled = scriptBoard == null;
            BuildOps();
            BuildParamGrid();
            BuildChanGrid();
            BuildLamps();
            ShowMode();
            loading = false;
            ShowStatus("台子：" + BenchConfig.BenchNames[(int)model.Kind], false);
            ApplyConfig();
            ApplyStation();
        }

        // ---------- 操作台 ----------

        void BuildOps()
        {
            opsPanel.Controls.Clear();
            // 夹紧台不归继电器管的机器（两路）没有液压，夹紧 / 松开不用按
            foreach (Act a in model.Acts)
                if (model.HasHydraulic || a != Act.Clamp && a != Act.Release) opsPanel.Controls.Add(OpButton(model.ActName(a), a));
            opsPanel.Controls.Add(OpButton("气泵", "pump"));
            opsPanel.Controls.Add(OpButton("气泡 +1", "bubble"));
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
            b.Click += (s, e) => { if (tag is Act) model.Press((Act)tag); else if ((string)tag == "pump") model.PressPump(); else if ((string)tag == "bubble") model.AddBubble(); else model.ToggleDirection(); };
            return b;
        }

        void ShowOps()
        {
            bool hand = model.Mode == DriveMode.Hand;
            foreach (Button b in opsPanel.Controls)
            {
                if (b.Tag as string == "bubble") continue;   // 气泡哪种模式都由人点
                b.Enabled = hand;
                bool on = false, hot = false;
                if (b.Tag is Act)
                {
                    Act a = (Act)b.Tag;
                    on = a == Act.Supply ? model.Supply : a == Act.Vent ? model.Vent : a == Act.Clamp && model.Clamp;
                    hot = a == Act.Vent;
                }
                else if ((string)b.Tag == "pump") on = model.PumpWanted;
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

        void ClearHistory() { history.Clear(); pumpHistory.Clear(); }

        // 清空数据：曲线、起跳次数、气泡数。压力和按钮状态不动
        private void btnClear_Click(object sender, EventArgs e)
        {
            model.ClearCounters();
            ClearHistory();
            ShowStatus("已清空：曲线、起跳次数、气泡数", false);
        }

        // 全部复位：再加上压力归零、松开、按钮全部弹起、继电器状态清掉
        private void btnReset_Click(object sender, EventArgs e)
        {
            model.ResetAll();
            ClearHistory();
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
                    int h = paramGrid.Rows.Add(group, "", "", "", "", "");
                    paramRows.Add(null);
                    DataGridViewRow hr = paramGrid.Rows[h];
                    NoStepButtons(hr);
                    hr.ReadOnly = true;
                    hr.DefaultCellStyle.BackColor = hr.DefaultCellStyle.SelectionBackColor = Color.FromArgb(228, 231, 235);
                    hr.DefaultCellStyle.SelectionForeColor = Color.Black;
                    hr.DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
                }
                int i = paramGrid.Rows.Add(d.IsDy ? model.ActName(ActOf(d)) : d.Name, "－", "", "＋", "", d.Unit.StartsWith("P") ? model.PressureUnit + d.Unit.Substring(1) : d.Unit);
                if (!d.IsPick) paramGrid.Rows[i].Cells[MultCol] = MultCell(d);
                paramRows.Add(d);
                if (d.IsPick)
                {
                    var cell = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat };
                    cell.Items.AddRange(d.IsDy ? new[] { "不用" }.Concat(BenchModel.DyNumbers.Select(n => "DY" + n)).ToArray() : d.Choices);
                    paramGrid.Rows[i].Cells[ValCol] = cell;
                    NoStepButtons(paramGrid.Rows[i]);   // 下拉本来就能用鼠标选
                }
                else StepTip(i);
                ShowParam(i);
                if (Locked(d.Key)) LockParam(i);
            }
            paramGrid.ClearSelection();
        }

        static Act ActOf(ParamDef d) { return (Act)Enum.Parse(typeof(Act), d.Key.Substring(3), true); }

        void ShowParam(int row)
        {
            ParamDef d = paramRows[row];
            double v = model.P[d.Key];
            paramGrid.Rows[row].Cells[ValCol].Value = d.IsDy ? (BenchModel.BitOfDy((int)v) >= 0 ? "DY" + (int)v : "不用")
                : d.Choices != null ? d.Choices[Math.Max(0, Math.Min(d.Choices.Length - 1, (int)v))] : v.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private void paramGrid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0) return;
            if (e.ColumnIndex == MultCol) { MultChanged(e.RowIndex); return; }
            if (e.ColumnIndex != ValCol) return;
            ParamDef d = paramRows[e.RowIndex];
            if (d == null) return;
            string text = Convert.ToString(paramGrid.Rows[e.RowIndex].Cells[ValCol].Value).Trim();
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
                BuildOps();
            }
            else if (d.Choices != null) model.P[d.Key] = Math.Max(0, Array.IndexOf(d.Choices, text));
            else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v))
            {
                model.P[d.Key] = v;
                if (d.Key == "popPct") ApplyStation();
            }
            else
            {
                ShowStatus("「" + d.Name + "」要填数字", true);
                loading = true; ShowParam(e.RowIndex); loading = false;
                return;
            }
            dirty = true;
        }

        // ---------- 参数表的【－】【＋】 ----------
        // 列：名称 | － | 值 | ＋ | 倍数 | 单位。点一下就在值上加 / 减「倍数」这么多，跟参数是什么无关；
        // 按住不放过 0.4 秒开始按同样的量连续改。每一行的倍数各记各的，存在 bench_settings.json（三种台子各一份）

        const int MinusCol = 1, ValCol = 2, PlusCol = 3, MultCol = 4;
        static readonly double[] MultChoices = { 0.1, 1, 10, 100, 1000 };
        readonly Timer repeat = new Timer();
        int repeatRow = -1, repeatDir;
        Dictionary<string, double> mults = new Dictionary<string, double>();

        static string MultLabel(double m) { return m.ToString("0.#", CultureInfo.InvariantCulture); }

        DataGridViewComboBoxCell MultCell(ParamDef d)
        {
            var c = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat };
            foreach (double m in MultChoices) c.Items.Add(MultLabel(m));
            c.Value = MultLabel(MultOf(d));
            return c;
        }

        // 没选过、或者记的是旧版本的选项（2、5、50），按 1
        double MultOf(ParamDef d) { double m; return d != null && mults.TryGetValue(d.Key, out m) && MultChoices.Contains(m) ? m : 1; }

        void StepTip(int row)
        {
            string tip = "－＋ 点一下加减 " + MultLabel(MultOf(paramRows[row])) + "，右边下拉选；按住不放连续改";
            foreach (int c in new[] { MinusCol, ValCol, PlusCol, MultCol }) paramGrid.Rows[row].Cells[c].ToolTipText = tip;
        }

        void MultChanged(int row)
        {
            ParamDef d = paramRows[row];
            if (d == null || d.IsPick) return;
            string text = Convert.ToString(paramGrid.Rows[row].Cells[MultCol].Value);
            int idx = Array.FindIndex(MultChoices, x => MultLabel(x) == text);
            if (idx < 0) return;
            mults[d.Key] = MultChoices[idx];
            StepTip(row);
            dirty = true;
            ShowStatus("「" + d.Name + "」－＋ 一次加减 " + text, false);
        }

        void AddStepColumns()
        {
            Func<string, DataGridViewButtonColumn> col = name => new DataGridViewButtonColumn
            {
                Name = name, Width = 28, FlatStyle = FlatStyle.Flat, SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter, Font = new Font(Font, FontStyle.Bold) },
            };
            paramGrid.Columns.Insert(MinusCol, col("pMinus"));
            paramGrid.Columns.Insert(PlusCol, col("pPlus"));
            var mc = new DataGridViewComboBoxColumn { Name = "pMult", Width = 60, FlatStyle = FlatStyle.Flat, SortMode = DataGridViewColumnSortMode.NotSortable };
            paramGrid.Columns.Insert(MultCol, mc);
            pName.Width = 124;
            pValue.Width = 66;
            paramGrid.CellMouseDown += paramGrid_CellMouseDown;
            paramGrid.CellMouseUp += (s, e) => repeat.Stop();
            paramGrid.MouseLeave += (s, e) => repeat.Stop();
            repeat.Tick += (s, e) =>
            {
                repeat.Interval = 80;
                if (!StepParam(repeatRow, repeatDir)) repeat.Stop();
            };
        }

        // 分组标题行、继电器下拉行不要按钮：换成空的、只读的格子
        static void NoStepButtons(DataGridViewRow r)
        {
            foreach (int c in new[] { MinusCol, PlusCol, MultCol })
            {
                r.Cells[c] = new DataGridViewTextBoxCell { Value = "" };
                r.Cells[c].ReadOnly = true;
            }
        }

        private void paramGrid_CellMouseDown(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.RowIndex < 0 || (e.ColumnIndex != MinusCol && e.ColumnIndex != PlusCol)) return;
            if (!(paramGrid.Rows[e.RowIndex].Cells[e.ColumnIndex] is DataGridViewButtonCell)) return;
            paramGrid.EndEdit();   // 值那一格正在敲的先算数，再在它上面加减
            repeatRow = e.RowIndex;
            repeatDir = e.ColumnIndex == PlusCol ? 1 : -1;
            if (!StepParam(repeatRow, repeatDir)) return;
            repeat.Interval = 400;
            repeat.Start();
        }

        // 这一行的参数加（dir=1）/ 减（dir=-1）选定的倍数；到了 0 的下限返回 false（不用再连续按了）
        bool StepParam(int row, int dir)
        {
            if (row < 0 || row >= paramRows.Count) return false;
            ParamDef d = paramRows[row];
            if (d == null || d.IsPick || Locked(d.Key)) return false;
            double v = Math.Round(model.P[d.Key] + dir * MultOf(d), 6);   // 去掉 0.1+0.2 那种尾巴
            bool floor = !d.AllowNegative && v <= 0;
            if (floor) v = 0;
            if (v == model.P[d.Key]) return false;
            model.P[d.Key] = v;
            loading = true; ShowParam(row); loading = false;
            dirty = true;
            if (d.Key == "popPct") ApplyStation();
            return !floor;
        }

        // 下拉和勾选框一改就算数，不用等光标离开那一格
        private void grid_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            var g = (DataGridView)sender;
            if (g.IsCurrentCellDirty && !(g.CurrentCell is DataGridViewTextBoxCell) && !(g.CurrentCell is DataGridViewButtonCell)) g.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }

        private void grid_DataError(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; }

        // ---------- 继电器灯 ----------

        // 7 路一排（板子没有 DY7），最后一格是气泵。分了动作的写着管什么、校验台导通了就亮绿；没分动作的是灰的，不反馈
        // 指示灯：颜色 = 这个动作现在起没起作用（BenchModel.Working），● = 继电器通着。每 50 ms 刷新，只看不点
        readonly ToolTip lampTip = new ToolTip();
        void BuildLamps()
        {
            lampPanel.Controls.Clear();
            lamps = new Label[BenchModel.DyNumbers.Length];
            for (int i = 0; i < lamps.Length; i++)
            {
                int n = BenchModel.DyNumbers[i];
                Act? act = null;
                foreach (Act a in model.Acts) if (model.DyOf(a) == n) act = a;
                lamps[i] = new Label
                {
                    Text = "DY" + n + (act.HasValue ? " " + model.ActName(act.Value) : ""), Tag = act, Name = "lamp" + n,
                    Size = new Size(act.HasValue ? 100 : 52, 24), Margin = new Padding(0, 0, 4, 0), TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = Color.Gainsboro, ForeColor = act.HasValue ? Color.Black : Color.DarkGray,
                };
                lampTip.SetToolTip(lamps[i], "指示灯，不能点。" + (act.HasValue ? "绿 = 正在" + model.ActName(act.Value) + (act == Act.Clamp ? "或已经夹住" : "") + "，灰 = 没有" : "没分配动作，橙 = 校验台却通了这一路") + "。带 ● = 这一路继电器现在通着");
                lampPanel.Controls.Add(lamps[i]);
            }
            pumpLamp = new Label
            {
                Name = "lampPump", AutoSize = false, Size = new Size(400, 24), Margin = new Padding(8, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 0, 0, 0), BackColor = Color.Gainsboro,
            };
            lampPanel.Controls.Add(pumpLamp);
        }

        void ShowLamps()
        {
            int bits = model.RelayBits;
            for (int n = 0; n < lamps.Length; n++)
            {
                bool on = (bits & (1 << n)) != 0;
                var act = (Act?)lamps[n].Tag;
                Color c = act.HasValue ? (model.Working(act.Value) ? Color.LimeGreen : Color.Gainsboro) : on ? Color.Orange : Color.Gainsboro;
                string text = (on ? "● " : "") + "DY" + BenchModel.DyNumbers[n] + (act.HasValue ? " " + model.ActName(act.Value) : "");
                if (lamps[n].Text != text) lamps[n].Text = text;
                if (lamps[n].BackColor != c) lamps[n].BackColor = c;
            }
            // K6 吸合、PWM_EN 还没拉高的 200 ms 里是黄的
            bool en = model.PumpEnabled;
            Color pc = en ? Color.LimeGreen : model.PumpPower ? Color.Khaki : Color.Gainsboro;
            if (pumpLamp.BackColor != pc) pumpLamp.BackColor = pc;
            pumpLamp.Text = "气泵 " + (en ? "运行" : "停") + "  占空比 " + model.Pump.Duty + "%  " + model.PumpRpm + " r/min  "
                + model.PumpLpm.ToString("0.00") + " L/min  " + model.PumpKpa.ToString("0.00") + " kPa" + (model.PumpOnTest ? "（校验气路）" : "");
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
            bool noFrom = r.Kind == ChanKind.BubbleCount || r.Kind == ChanKind.BubbleReset || r.Kind == ChanKind.None;
            foreach (int col in new[] { 2, 3 })
            {
                bool off = col == 2 ? noFrom : !r.HasRange;
                DataGridViewCell c = chanGrid.Rows[i].Cells[col];
                c.ReadOnly = off;
                c.Style.BackColor = off ? Color.FromArgb(240, 240, 240) : Color.White;
                c.Style.ForeColor = off ? Color.FromArgb(240, 240, 240) : Color.Black;
            }
            foreach (int col in new[] { 0, 1, 4 })
            {
                chanGrid.Rows[i].Cells[col].ReadOnly = r.Station;
                chanGrid.Rows[i].Cells[col].Style.ForeColor = r.Station ? Color.Gray : Color.Black;
            }
            if (r.Station) foreach (int col in new[] { 2, 3 })
            {
                chanGrid.Rows[i].Cells[col].ReadOnly = true;
                if (r.HasRange) chanGrid.Rows[i].Cells[col].Style.ForeColor = Color.Gray;
            }
            for (int col = 0; col < 5; col++) chanGrid.Rows[i].Cells[col].ToolTipText = r.Station ? LockTip : "";
            chanGrid.Rows[i].Cells[7].ReadOnly = r.Kind == ChanKind.BubbleReset || r.Kind == ChanKind.None;   // 置零只回 1 字节 00、「-」固定回 00 00，都没有可改的值
        }

        private void chanGrid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0 || e.RowIndex >= rows.Count || (e.ColumnIndex > 5 && e.ColumnIndex != 7)) return;
            ChanRow r = rows[e.RowIndex];
            DataGridViewRow g = chanGrid.Rows[e.RowIndex];
            string text = Convert.ToString(g.Cells[e.ColumnIndex].Value).Trim();
            double v;
            switch (e.ColumnIndex)
            {
                case 7:
                    // 手改原始值 = 改一次，不锁：能写回模型的就换算成物理量改模型，之后从这个值接着算；
                    // 位移 / 流量 / 声音写不回去，先回着这个值，阀门一动就恢复。空着或填错就当没改
                    {
                        int iv;
                        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv) || iv < 0 || iv > 0xFFFF)
                        {
                            if (text.Length > 0) ShowStatus("原始值要填 0~65535 的整数", true);
                            r.Manual = null;
                            return;
                        }
                        string what = "通道 " + r.Op + " 原始值改成 " + iv;
                        switch (r.Kind)
                        {
                            case ChanKind.Pressure: model.SetPressure(r.FromRaw(iv)); break;
                            case ChanKind.Hydraulic: model.SetHydraulic(r.FromRaw(iv)); break;
                            case ChanKind.Temp: model.SetTemp(r.FromRaw(iv)); break;
                            case ChanKind.BubbleCount: model.SetBubbles(iv); break;
                            case ChanKind.Fixed:
                                r.From = iv;
                                loading = true; g.Cells[2].Value = Num(iv); loading = false;
                                ShowStatus(what, false);
                                break;
                            case ChanKind.BubbleReset:
                            case ChanKind.None: return;
                            default:
                                r.Manual = iv; r.ManualBase = r.Value(model);
                                ShowStatus(what + "，阀门一动就恢复跟模型走", false);
                                break;
                        }
                    }
                    break;
                case 0:
                    r.Op = text.ToUpperInvariant();
                    if (r.OpCode < 0 || r.OpCode > 0xFF) ShowStatus("命令码要填两位十六进制，比如 02、0A", true);
                    else if (IsBoardCommand(r.OpCode)) ShowStatus("11、12 是继电器命令，31、32、33 是气泵命令，不能当通道用", true);
                    break;
                case 1: r.Kind = (ChanKind)Math.Max(0, Array.IndexOf(ChanRow.KindNames, text)); r.Manual = null; StyleChanRow(e.RowIndex); break;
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

        static bool IsBoardCommand(int op) { return op == 0x11 || op == 0x12 || PumpUnit.Owns(op); }

        private void btnAddRow_Click(object sender, EventArgs e)
        {
            rows.Add(new ChanRow { Op = "0C", Kind = ChanKind.None });   // 新加的行先不接东西，自己再选
            loading = true; BuildChanGrid(); loading = false;
            dirty = true;
        }

        private void btnDelRow_Click(object sender, EventArgs e)
        {
            if (chanGrid.CurrentCell == null || chanGrid.CurrentCell.RowIndex >= rows.Count) { ShowStatus("先点一下要删的那一行", true); return; }
            if (rows[chanGrid.CurrentCell.RowIndex].Station) { ShowStatus("这一路是从校验台同步来的，不能删；要删先点【不同步】", true); return; }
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
                bool manual = r.IsManual;   // Raw() 里阀门动了会把它清掉，所以放在后面取
                int op = r.OpCode;
                // 同一个命令码写了两行，前面那一行算数
                if (op >= 0 && !IsBoardCommand(op) && !table.ContainsKey(op))
                    table[op] = new Reply { Raw = Math.Max(0, raw), Silent = raw < 0, BubbleCount = r.Kind == ChanKind.BubbleCount, BubbleReset = r.Kind == ChanKind.BubbleReset };

                string value = manual ? "手改的值（阀门一动就恢复）"
                    : r.Kind == ChanKind.Fixed || r.Kind == ChanKind.BubbleReset || r.Kind == ChanKind.None ? "—"
                    : r.Kind == ChanKind.Pressure ? ShowP(r.Value(model))
                    : r.Value(model).ToString(r.Kind == ChanKind.BubbleCount ? "0" : r.Kind == ChanKind.Lift || r.Kind == ChanKind.PumpPressure || r.Kind == ChanKind.PumpFlow ? "0.00" : "0.0") + " " + r.Unit(model);
                Reply mine;
                if (table.TryGetValue(op, out mine) && mine.Text.Length == 0) mine.Text = ChanRow.KindNames[(int)r.Kind] + (value == "—" ? "" : " " + value);
                bool over = !manual && r.OverRange(model);
                if (over) value += "  超量程";
                string bytes = raw < 0 ? "" : r.Kind == ChanKind.BubbleReset ? "00" : (raw >> 8).ToString("X2") + " " + (raw & 0xFF).ToString("X2");
                DataGridViewRow g = chanGrid.Rows[i];
                SetCell(g.Cells[6], value, manual ? Color.RoyalBlue : over ? Color.Red : Color.Black);
                // 正在手改这一格时别拿算出来的值把人正在敲的字盖掉
                bool editingRaw = chanGrid.IsCurrentCellInEditMode && chanGrid.CurrentCell != null
                    && chanGrid.CurrentCell.RowIndex == i && chanGrid.CurrentCell.ColumnIndex == 7;
                if (!editingRaw)
                    SetCell(g.Cells[7], raw < 0 ? "（不回）" : raw.ToString(), manual ? Color.RoyalBlue : r.Fault == ChanFault.Ok ? Color.Black : Color.Red);
                SetCell(g.Cells[8], bytes, Color.Black);
                // 刚收到这一路的命令：命令码、接的是两格亮绿
                bool hot = op >= 0 && op <= 0xFF && DateTime.UtcNow.Ticks - System.Threading.Interlocked.Read(ref link.LastRx[op]) < RxFlashTicks;
                foreach (int c in new[] { 0, 1 })
                {
                    DataGridViewCellStyle st = g.Cells[c].Style;
                    Color want = hot ? Color.LimeGreen : Color.Empty;
                    if (st.BackColor != want) { st.BackColor = want; st.SelectionBackColor = hot ? Color.LimeGreen : Color.Empty; }
                }
            }
            link.Table = table;
            link.Fault = model.RelayTrouble;
            link.DelayMs = Math.Max(0, (int)model.P["delay"]);
        }

        const long RxFlashTicks = 600 * TimeSpan.TicksPerMillisecond;   // 收到一次亮多久

        // ---------- 上位机命令核对 ----------

        readonly DataGridView logGrid = new DataGridView();
        readonly Label logTitle = new Label();
        readonly CheckBox logProblems = new CheckBox();
        const int LogKeep = 500;

        void BuildLogPanel()
        {
            var panel = new Panel { Name = "logPanel", Dock = DockStyle.Bottom, Padding = new Padding(0, 4, 0, 0) };
            var bar = new Panel { Dock = DockStyle.Top, Height = 28 };
            logTitle.Dock = DockStyle.Fill; logTitle.TextAlign = ContentAlignment.MiddleLeft; logTitle.Font = new Font(Font, FontStyle.Bold); logTitle.Name = "logTitle";
            logProblems.Text = "只看有问题的"; logProblems.Dock = DockStyle.Right; logProblems.Width = 104; logProblems.Name = "logProblems";
            logProblems.CheckedChanged += (s, e) => { foreach (DataGridViewRow r in logGrid.Rows) r.Visible = LogShown((CmdRecord)r.Tag); };
            var polls = new CheckBox { Text = "显示轮询", Dock = DockStyle.Right, Width = 80, Name = "logPolls" };
            polls.CheckedChanged += (s, e) => audit.KeepPolls = polls.Checked;
            var clear = new Button { Text = "清空", Dock = DockStyle.Right, Width = 54, Name = "logClear" };
            clear.Click += (s, e) => { audit.Clear(); logGrid.Rows.Clear(); };
            var open = new Button { Text = "日志文件夹", Dock = DockStyle.Right, Width = 84, Name = "logOpen" };
            open.Click += (s, e) => { System.IO.Directory.CreateDirectory(audit.LogDir); Process.Start(audit.LogDir); };
            bar.Controls.AddRange(new Control[] { logTitle, logProblems, polls, clear, open });

            logGrid.Name = "logGrid"; logGrid.Dock = DockStyle.Fill; logGrid.ReadOnly = true;
            logGrid.AllowUserToAddRows = logGrid.AllowUserToDeleteRows = logGrid.AllowUserToResizeRows = false;
            logGrid.RowHeadersVisible = false; logGrid.MultiSelect = true; logGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            logGrid.BackgroundColor = Color.White; logGrid.BorderStyle = BorderStyle.FixedSingle; logGrid.RowTemplate.Height = 22;
            logGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing; logGrid.ColumnHeadersHeight = 24;
            Action<string, int> col = (text, width) =>
            {
                var c = new DataGridViewTextBoxColumn { HeaderText = text, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable };
                if (width == 0) c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                logGrid.Columns.Add(c);
            };
            col("时间", 92); col("发来", 70); col("回", 92); col("意思", 230); col("核对", 46); col("哪里不对", 0);
            logGrid.CellToolTipTextNeeded += (s, e) => { if (e.RowIndex >= 0) e.ToolTipText = ((CmdRecord)logGrid.Rows[e.RowIndex].Tag).Problem; };

            panel.Controls.Add(logGrid);
            panel.Controls.Add(bar);
            curve.Height = 200;
            mainPanel.Controls.Add(panel);
            mainPanel.Controls.SetChildIndex(panel, 1);   // 停在通道表下面、最底下那一行上面
            // 通道表和核对表平分剩下的高度
            Action fit = () => panel.Height = Math.Max(90, (mainPanel.ClientSize.Height - readPanel.Height - curve.Height - lampPanel.Height - bottomPanel.Height - 12) / 2);
            mainPanel.Resize += (s, e) => fit();
            fit();
        }

        bool LogShown(CmdRecord r) { return !logProblems.Checked || r.Verdict != Verdict.Ok; }

        void ShowLog()
        {
            string title = "上位机命令核对   共 " + audit.Total + " 条，错 " + audit.Wrong + "，注意 " + audit.Doubt;
            if (logTitle.Text != title) logTitle.Text = title;
            Color tc = audit.Wrong > 0 ? Color.Red : audit.Doubt > 0 ? Color.DarkOrange : Color.Green;
            if (logTitle.ForeColor != tc) logTitle.ForeColor = tc;
            List<CmdRecord> fresh = audit.Take();
            if (fresh.Count == 0) return;
            // 往上翻着看的时候不拽回最底下
            bool follow = logGrid.Rows.Count == 0 || logGrid.Rows[logGrid.Rows.Count - 1].Displayed || logGrid.Rows.GetLastRow(DataGridViewElementStates.Displayed) < 0;
            foreach (CmdRecord r in fresh)
            {
                DataGridViewRow g = logGrid.Rows[logGrid.Rows.Add(r.Time.ToString("HH:mm:ss.fff"), r.Rx, r.Tx, r.Meaning, r.VerdictText, r.Problem)];
                g.Tag = r;
                g.Visible = LogShown(r);
                if (r.Verdict != Verdict.Ok) g.DefaultCellStyle.ForeColor = r.Verdict == Verdict.Wrong ? Color.Red : Color.DarkOrange;
            }
            while (logGrid.Rows.Count > LogKeep) logGrid.Rows.RemoveAt(0);
            int last = logGrid.Rows.GetLastRow(DataGridViewElementStates.Visible);
            if (follow && last >= 0) logGrid.FirstDisplayedScrollingRowIndex = last;
        }

        static void SetCell(DataGridViewCell c, string text, Color color)
        {
            if (!text.Equals(c.Value)) c.Value = text;
            if (c.Style.ForeColor != color) c.Style.ForeColor = color;
        }

        // ---------- 每一拍 ----------

        private void simTimer_Tick(object sender, EventArgs e)
        {
            if (scriptBoard != null) { ScriptTick(); return; }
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
                    pumpHistory.Add(new PointF((float)model.Time, model.PumpOnTest ? 0 : (float)model.PumpKpa));
                    todo -= dt;
                }
                while (history.Count > 0 && history[0].X < model.Time - CurveSpanSec) { history.RemoveAt(0); pumpHistory.RemoveAt(0); }
            }
            long lastCmd = System.Threading.Interlocked.Read(ref link.LastCommand);
            model.SilentFor = lastCmd == 0 ? 0 : (DateTime.UtcNow.Ticks - lastCmd) / (double)TimeSpan.TicksPerSecond;
            ShowLog();
            loading = true;        // 下面改表里的格子不是人改的，别当成设置变了
            ShowChannels();
            loading = false;
            ShowReadouts();
            ShowOps();
            ShowLamps();
            curve.Invalidate();
            if (++tick % 2 == 0 && station.Poll()) OnStation();   // 100 ms 看一次文件变没变
            if (tick % 10 == 0) MarkHydMax();
            if (tick % 10 == 0 && dirty) { dirty = false; settings.Save(); }
        }

        // 液压上限不够：那一行标红、底下提示一次，值不动，等人改。改够了自己恢复
        bool hydLow;
        void MarkHydMax()
        {
            int row = paramRows.FindIndex(d => d != null && d.Key == "hydMax");
            if (row < 0) { hydLow = false; return; }
            double at = Following ? station.ClampAt : 0, need = Math.Max(at, model.P["clampMin"]);
            bool low = model.HydMaxTooLow(at);
            string why = "液压上限 " + model.P["hydMax"].ToString("0.###") + " MPa 不够：要夹到 " + need.ToString("0.###") + " MPa，校验台会一直等夹紧。请把液压上限改大";
            loading = true;
            DataGridViewRow g = paramGrid.Rows[row];
            g.Cells[0].Value = low ? "液压上限 不够" : "液压上限";
            foreach (int c in new[] { 0, ValCol })
            {
                g.Cells[c].Style.ForeColor = low ? Color.White : Color.Black;
                g.Cells[c].Style.BackColor = low ? Color.Red : Color.Empty;
                g.Cells[c].ToolTipText = low ? why : "";
            }
            loading = false;
            if (low && !hydLow) ShowStatus(why, true);
            hydLow = low;
        }

        // ---------- 跟校验台同步 ----------

        // 选了文件就同步，没选（或点【不同步】）就不同步
        StationSync station = new StationSync("");
        readonly Panel syncPanel = new Panel { Name = "syncPanel", Dock = DockStyle.Top, Height = 100 };
        readonly TextBox syncPath = new TextBox { Name = "syncPath", ReadOnly = true, Location = new Point(76, 3) };
        readonly Label syncNote = new Label { Name = "syncNote", Location = new Point(0, 32), Height = 64, AutoEllipsis = true };

        void BuildSync()
        {
            var pick = new Button { Name = "syncPick", Text = "选择…", Size = new Size(64, 26) };
            var off = new Button { Name = "syncOff", Text = "不同步", Size = new Size(64, 26) };
            pick.Click += (s, e) => PickSync();
            off.Click += (s, e) => UseSync("");
            syncPanel.Controls.AddRange(new Control[] { new Label { Text = "同步文件", Location = new Point(0, 6), Size = new Size(74, 22) }, syncPath, pick, off, syncNote });
            Action fit = () =>
            {
                off.Location = new Point(syncPanel.ClientSize.Width - 68, 2);
                pick.Location = new Point(off.Left - 68, 2);
                syncPath.Width = Math.Max(40, pick.Left - syncPath.Left - 4);
                syncNote.Width = syncPanel.ClientSize.Width;
            };
            syncPanel.Resize += (s, e) => fit();
            leftPanel.Controls.Add(syncPanel);
            leftPanel.Controls.SetChildIndex(syncPanel, 1);   // 停在模式说明和参数表中间
            fit();
            UseSync(settings.SyncFile);
        }

        void PickSync()
        {
            using (var d = new OpenFileDialog { Title = "选校验台 exe 同目录的 " + StationSync.FileName, Filter = "同步文件|*.json", FileName = StationSync.FileName, CheckFileExists = false })   // 校验台没进过测量时还没有这个文件
            {
                if (station.On) try { d.InitialDirectory = System.IO.Path.GetDirectoryName(settings.SyncFile); } catch (ArgumentException) { }
                if (d.ShowDialog(this) == DialogResult.OK) UseSync(d.FileName);
            }
        }

        void UseSync(string file)
        {
            settings.SyncFile = syncPath.Text = file ?? "";
            syncPath.SelectionStart = syncPath.Text.Length;   // 路径长，露出后半截
            dirty = true;
            station = new StationSync(settings.SyncFile);
            syncNote.Text = station.On ? "跟校验台：等校验台进测量" : "没选文件，台子、单位、整定压力都用手选手填的";
            stationRun = null;
            Unlock();
        }

        string stationRun;

        // 校验台写了一次：新开始一次测量就换台子、模式、单位、参数，之后手改的照样算数；同一次测量里只更新「测什么」
        void OnStation()
        {
            if (station.Run.Length > 0 && station.Run == stationRun) { ShowSyncNote(); return; }
            stationRun = station.Run;
            // 自动 = 继电器说了算；人升压时继电器不动，得在这里点。「自己走」是人特意选的，手动时不改
            if (station.Auto == true) rbRelay.Checked = true;
            else if (station.Auto == false && model.Mode == DriveMode.Relay) rbHand.Checked = true;
            int unit = Array.IndexOf(BenchConfig.UnitShort, station.Unit);
            if (unit >= 0) cbUnit.SelectedIndex = unit;
            int kind = Array.IndexOf(TypeNames, station.Type);
            if (kind >= 0 && kind != cbBench.SelectedIndex)
            {
                int bits = model.RelayBits;
                cbBench.SelectedIndex = kind;                    // 换台子会全部复位，里面会照新台子改参数
                if (bits != 0) model.WriteRelays(bits);          // 校验台这时可能已经发过继电器，状态不能丢
            }
            else
            {
                ApplyConfig();
                ApplyStation();
            }
            ShowSyncNote();
        }

        // ---------- 同步来的不能改 ----------
        // 台子、单位、整定压力、继电器分工、至少要夹到、传感器通道以校验台为准，要改去校验台改；
        // 气源、孔径、回座、故障这些校验台没有的，照样能改。想让阀门不按要求起跳，改「实际起跳 = 要求的 %」

        const string LockTip = "跟校验台同步，不能在这里改；要手填先点【不同步】";

        // 收到过这种台子的数据
        bool Following { get { return station.On && stationRun != null && Array.IndexOf(TypeNames, station.Type) == (int)model.Kind; } }
        static readonly string[] TypeNames = { "online", "offline", "breath" };   // 顺序同 BenchKind

        bool Locked(string key)
        {
            return Following && (key == "set" ? station.SetMPa > 0 || station.SetPa != 0 : key == "clampMin" ? station.ClampMin > 0 : station.Jobs.ContainsKey(key));
        }

        void LockParam(int row)
        {
            foreach (DataGridViewCell cell in paramGrid.Rows[row].Cells)
            {
                cell.ReadOnly = true;
                cell.Style.ForeColor = Color.Gray;
                cell.ToolTipText = LockTip;
            }
        }

        void ShowLocks()
        {
            cbBench.Enabled = !Following;
            cbUnit.Enabled = !model.IsBreath && !(Following && Array.IndexOf(BenchConfig.UnitShort, station.Unit) >= 0);
        }

        void Unlock()
        {
            if (rows == null || model.P == null || !model.P.ContainsKey("set")) return;   // 窗口刚建，还没载入台子
            foreach (ChanRow r in rows) r.Station = false;
            Rebuild();
        }

        void Rebuild()
        {
            loading = true;
            BuildOps();
            BuildParamGrid();
            BuildChanGrid();
            BuildLamps();
            loading = false;
            ShowLocks();
        }

        // 传感器通道、继电器分工、夹紧压力：换成校验台的
        void ApplyConfig()
        {
            if (!Following) return;
            if (station.Sensors.Count > 0)
            {
                List<ChanRow> merged = StationSync.Merge(rows, station.Sensors);
                rows.Clear();
                rows.AddRange(merged);
            }
            foreach (KeyValuePair<string, double> kv in station.Jobs) model.P[kv.Key] = kv.Value;
            if (station.ClampMin > 0) model.P["clampMin"] = station.ClampMin;
            dirty = true;
            Rebuild();
        }

        string stationAsk = "";
        readonly ToolTip syncTip = new ToolTip();
        void ShowSyncNote()
        {
            syncNote.Text = "跟校验台：" + (station.Test.Length > 0 ? station.Test : "测量") + (station.Auto == null ? "" : station.Auto.Value ? "，自动" : "，手动") + (stationAsk.Length > 0 ? "\r\n" + stationAsk : "") + (station.Inputs.Length > 0 ? "\r\n" + station.Inputs : "");
            syncTip.SetToolTip(syncNote, syncNote.Text);
        }

        void ApplyStation()
        {
            stationAsk = "";
            double want = model.IsBreath ? station.SetPa : station.SetMPa;
            if (want == 0 || !model.FollowStation(want, station.PopPct)) return;
            string ask = "要求 " + ShowP(want) + (station.PopPct > 0 ? "，起跳点抬到 " + station.PopPct + "%（这次不该起跳）" : "");
            loading = true;
            for (int i = 0; i < paramRows.Count; i++)
                if (paramRows[i] != null && (paramRows[i].Key == "set" || paramRows[i].Key == "reseat" || paramRows[i].Key == "src")) ShowParam(i);
            loading = false;
            dirty = true;
            stationAsk = ask;
            ShowSyncNote();
            ShowStatus("跟校验台：" + (station.Valve.Length > 0 ? "阀门 " + station.Valve + "，" : "") + ask + "，阀门 " + ShowP(model.P["set"]) + " 起跳、" + ShowP(model.P["reseat"]) + " 回座，气源 " + ShowP(model.P["src"]), false);
        }

        // 脚本控制模式的每一拍：重读控制文件、推进压力、写状态、把活值贴到界面上（只读，不需要人点）。
        // control.stop=true 就关口退出进程。
        void ScriptTick()
        {
            scriptBoard.ReloadControl();
            if (scriptBoard.Stop)
            {
                simTimer.Stop();
                link.Close();
                ShowStatus("control.stop=true，退出", false);
                BeginInvoke(new Action(() => { try { Close(); } catch { } Application.Exit(); }));
                return;
            }
            scriptBoard.Tick();
            ShowLog();
            scriptBoard.WriteStatus();          // 节流到 0.2s，继电器一变强写

            lblPressure.Text = scriptBoard.RealAir ? "真实气路 " + scriptBoard.Real.Fmt(scriptBoard.Real.Pressure) : "脚本控制  压力 ADC " + scriptBoard.Adc;
            lblState.Text = "mode " + (scriptBoard.Mode ?? "");
            lblState.BackColor = Color.Gainsboro; lblState.ForeColor = Color.Black;
            var bits = "";
            for (int b = 6; b >= 0; b--) bits += ((scriptBoard.RelayBits >> b) & 1) == 1 ? '1' : '0';
            lblSecond.Text = "继电器 " + bits + "(DY8 DY6..DY1)      液压 ADC " + scriptBoard.HydAdc
                + "      气泡 " + scriptBoard.BubbleCount + "      气泵 占空比 " + scriptBoard.Pump.Duty + "% " + scriptBoard.PumpLpm.ToString("0.00") + " L/min " + scriptBoard.PumpKpa.ToString("0.0") + " kPa      命令数 " + scriptBoard.CmdCount;
            lblTraffic.Text = link.IsOpen ? "收 " + link.Received + "  发 " + link.Sent : "串口没连";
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
            lblSecond.Text = (model.IsOffline ? "液压 " + model.Hydraulic.ToString("0.0") + " MPa      " : "")
                + "位移 " + model.Lift.ToString("0.00") + " mm      流量 " + model.Flow.ToString(model.Flow < 10 ? "0.00" : "0") + " m³/h      声音 " + model.Sound.ToString("0")
                + " dB      出口温度 " + model.OutletTempC.ToString("0.0") + " ℃      腔体气温 " + model.TempC.ToString("0.0") + " ℃      气泡 " + model.Bubbles + " 个      已起跳 " + model.Pops + " 次";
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
            Action<List<PointF>, Color, Func<double, float>> line = (data, color, yOf) =>
            {
                if (data.Count < 2) return;
                double t0 = data[data.Count - 1].X - CurveSpanSec;
                var pts = new List<PointF>(data.Count);
                foreach (PointF p in data)
                    if (p.X >= t0) pts.Add(new PointF((float)(left + (p.X - t0) / CurveSpanSec * (w - left)), Math.Max(head, Math.Min(h, yOf(p.Y)))));
                if (pts.Count >= 2) using (var pen = new Pen(color, 2F)) g.DrawLines(pen, pts.ToArray());
            };
            // 气泵自己一路的压力有自己的刻度：整个高度 = 60 kPa（泵最高 57.5）。没用过气泵就不画
            Color purple = Color.FromArgb(132, 94, 194);
            bool showPump = pumpHistory.Any(p => p.Y > 0.01F);
            if (showPump) line(pumpHistory, purple, v => (float)(h - pad - v / 60 * (h - pad - head - pad)));
            line(history, blue, y);

            // 图例：最上面一排，从左到右是曲线和每条参考线各一项 —— 一小段线样 + 名字 + 数值
            g.FillRectangle(Brushes.White, 0, 0, w, head);
            int x = left;
            x = Legend(g, x, head, blue, false, "校验压力（最近 " + CurveSpanSec.ToString("0") + " 秒）");
            foreach (Tuple<double, string, Color> m in marks)
                x = Legend(g, x, head, m.Item3, true, m.Item2 + " " + ShowP(model.Negative ? -m.Item1 : m.Item1));
            if (showPump) x = Legend(g, x, head, purple, false, "气泵压力 " + model.PumpKpa.ToString("0.0") + " kPa（满格 60）");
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
