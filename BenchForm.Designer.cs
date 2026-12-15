namespace zgkk_sp_simulator
{
    partial class BenchForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            this.topBar = new System.Windows.Forms.Panel();
            this.btnOld = new System.Windows.Forms.Button();
            this.btnDefaults = new System.Windows.Forms.Button();
            this.btnReset = new System.Windows.Forms.Button();
            this.btnClear = new System.Windows.Forms.Button();
            this.btnPause = new System.Windows.Forms.Button();
            this.cbSpeed = new System.Windows.Forms.ComboBox();
            this.lblSpeed = new System.Windows.Forms.Label();
            this.cbUnit = new System.Windows.Forms.ComboBox();
            this.lblUnit = new System.Windows.Forms.Label();
            this.rbSelf = new System.Windows.Forms.RadioButton();
            this.rbRelay = new System.Windows.Forms.RadioButton();
            this.rbHand = new System.Windows.Forms.RadioButton();
            this.cbBench = new System.Windows.Forms.ComboBox();
            this.lblBench = new System.Windows.Forms.Label();
            this.portState = new System.Windows.Forms.Label();
            this.btnConnect = new System.Windows.Forms.Button();
            this.cbPort = new System.Windows.Forms.ComboBox();
            this.lblPort = new System.Windows.Forms.Label();
            this.leftPanel = new System.Windows.Forms.Panel();
            this.paramGrid = new System.Windows.Forms.DataGridView();
            this.pName = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.pValue = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.pUnit = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.lblModeTip = new System.Windows.Forms.Label();
            this.opsPanel = new System.Windows.Forms.FlowLayoutPanel();
            this.mainPanel = new System.Windows.Forms.Panel();
            this.chanGrid = new System.Windows.Forms.DataGridView();
            this.cOp = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.cKind = new System.Windows.Forms.DataGridViewComboBoxColumn();
            this.cFrom = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.cTo = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.cInvert = new System.Windows.Forms.DataGridViewCheckBoxColumn();
            this.cFault = new System.Windows.Forms.DataGridViewComboBoxColumn();
            this.cValue = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.cRaw = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.cBytes = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.bottomPanel = new System.Windows.Forms.Panel();
            this.lblStatus = new System.Windows.Forms.Label();
            this.lblTraffic = new System.Windows.Forms.Label();
            this.btnDelRow = new System.Windows.Forms.Button();
            this.btnAddRow = new System.Windows.Forms.Button();
            this.lampPanel = new System.Windows.Forms.FlowLayoutPanel();
            this.curve = new System.Windows.Forms.PictureBox();
            this.readPanel = new System.Windows.Forms.Panel();
            this.lblSecond = new System.Windows.Forms.Label();
            this.lblState = new System.Windows.Forms.Label();
            this.lblPressure = new System.Windows.Forms.Label();
            this.simTimer = new System.Windows.Forms.Timer(this.components);
            this.portPoll = new System.Windows.Forms.Timer(this.components);
            this.topBar.SuspendLayout();
            this.leftPanel.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.paramGrid)).BeginInit();
            this.mainPanel.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.chanGrid)).BeginInit();
            this.bottomPanel.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.curve)).BeginInit();
            this.readPanel.SuspendLayout();
            this.SuspendLayout();
            // 
            // topBar
            // 
            this.topBar.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(36)))), ((int)(((byte)(48)))), ((int)(((byte)(61)))));
            this.topBar.Controls.Add(this.btnOld);
            this.topBar.Controls.Add(this.btnDefaults);
            this.topBar.Controls.Add(this.btnReset);
            this.topBar.Controls.Add(this.btnClear);
            this.topBar.Controls.Add(this.btnPause);
            this.topBar.Controls.Add(this.cbSpeed);
            this.topBar.Controls.Add(this.lblSpeed);
            this.topBar.Controls.Add(this.cbUnit);
            this.topBar.Controls.Add(this.lblUnit);
            this.topBar.Controls.Add(this.rbSelf);
            this.topBar.Controls.Add(this.rbRelay);
            this.topBar.Controls.Add(this.rbHand);
            this.topBar.Controls.Add(this.cbBench);
            this.topBar.Controls.Add(this.lblBench);
            this.topBar.Controls.Add(this.portState);
            this.topBar.Controls.Add(this.btnConnect);
            this.topBar.Controls.Add(this.cbPort);
            this.topBar.Controls.Add(this.lblPort);
            this.topBar.Dock = System.Windows.Forms.DockStyle.Top;
            this.topBar.ForeColor = System.Drawing.Color.White;
            this.topBar.Location = new System.Drawing.Point(0, 0);
            this.topBar.Name = "topBar";
            this.topBar.Size = new System.Drawing.Size(1214, 36);
            this.topBar.TabIndex = 0;
            // 
            // btnOld
            // 
            this.btnOld.ForeColor = System.Drawing.Color.Black;
            this.btnOld.Location = new System.Drawing.Point(1130, 5);
            this.btnOld.Name = "btnOld";
            this.btnOld.Size = new System.Drawing.Size(76, 26);
            this.btnOld.TabIndex = 17;
            this.btnOld.Text = "旧版页面";
            this.btnOld.UseVisualStyleBackColor = true;
            this.btnOld.Click += new System.EventHandler(this.btnOld_Click);
            // 
            // btnDefaults
            // 
            this.btnDefaults.ForeColor = System.Drawing.Color.Black;
            this.btnDefaults.Location = new System.Drawing.Point(1050, 5);
            this.btnDefaults.Name = "btnDefaults";
            this.btnDefaults.Size = new System.Drawing.Size(76, 26);
            this.btnDefaults.TabIndex = 16;
            this.btnDefaults.Text = "恢复默认";
            this.btnDefaults.UseVisualStyleBackColor = true;
            this.btnDefaults.Click += new System.EventHandler(this.btnDefaults_Click);
            // 
            // btnReset
            // 
            this.btnReset.ForeColor = System.Drawing.Color.Firebrick;
            this.btnReset.Location = new System.Drawing.Point(970, 5);
            this.btnReset.Name = "btnReset";
            this.btnReset.Size = new System.Drawing.Size(76, 26);
            this.btnReset.TabIndex = 15;
            this.btnReset.Text = "全部复位";
            this.btnReset.UseVisualStyleBackColor = true;
            this.btnReset.Click += new System.EventHandler(this.btnReset_Click);
            // 
            // btnClear
            // 
            this.btnClear.ForeColor = System.Drawing.Color.Black;
            this.btnClear.Location = new System.Drawing.Point(890, 5);
            this.btnClear.Name = "btnClear";
            this.btnClear.Size = new System.Drawing.Size(76, 26);
            this.btnClear.TabIndex = 14;
            this.btnClear.Text = "清空数据";
            this.btnClear.UseVisualStyleBackColor = true;
            this.btnClear.Click += new System.EventHandler(this.btnClear_Click);
            // 
            // btnPause
            // 
            this.btnPause.ForeColor = System.Drawing.Color.Black;
            this.btnPause.Location = new System.Drawing.Point(832, 5);
            this.btnPause.Name = "btnPause";
            this.btnPause.Size = new System.Drawing.Size(54, 26);
            this.btnPause.TabIndex = 13;
            this.btnPause.Text = "暂停";
            this.btnPause.UseVisualStyleBackColor = true;
            this.btnPause.Click += new System.EventHandler(this.btnPause_Click);
            // 
            // cbSpeed
            // 
            this.cbSpeed.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cbSpeed.FormattingEnabled = true;
            this.cbSpeed.Items.AddRange(new object[] {
            "×1",
            "×3",
            "×10"});
            this.cbSpeed.Location = new System.Drawing.Point(770, 6);
            this.cbSpeed.Name = "cbSpeed";
            this.cbSpeed.Size = new System.Drawing.Size(54, 25);
            this.cbSpeed.TabIndex = 12;
            // 
            // lblSpeed
            // 
            this.lblSpeed.Location = new System.Drawing.Point(734, 6);
            this.lblSpeed.Name = "lblSpeed";
            this.lblSpeed.Size = new System.Drawing.Size(36, 24);
            this.lblSpeed.TabIndex = 11;
            this.lblSpeed.Text = "速度";
            this.lblSpeed.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            // 
            // cbUnit
            // 
            this.cbUnit.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cbUnit.FormattingEnabled = true;
            this.cbUnit.Location = new System.Drawing.Point(606, 6);
            this.cbUnit.Name = "cbUnit";
            this.cbUnit.Size = new System.Drawing.Size(122, 25);
            this.cbUnit.TabIndex = 10;
            this.cbUnit.SelectedIndexChanged += new System.EventHandler(this.cbUnit_SelectedIndexChanged);
            // 
            // lblUnit
            // 
            this.lblUnit.Location = new System.Drawing.Point(570, 6);
            this.lblUnit.Name = "lblUnit";
            this.lblUnit.Size = new System.Drawing.Size(36, 24);
            this.lblUnit.TabIndex = 9;
            this.lblUnit.Text = "单位";
            this.lblUnit.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            // 
            // rbSelf
            // 
            this.rbSelf.Location = new System.Drawing.Point(500, 6);
            this.rbSelf.Name = "rbSelf";
            this.rbSelf.Size = new System.Drawing.Size(66, 24);
            this.rbSelf.TabIndex = 8;
            this.rbSelf.Text = "自己走";
            this.rbSelf.UseVisualStyleBackColor = true;
            this.rbSelf.CheckedChanged += new System.EventHandler(this.mode_CheckedChanged);
            // 
            // rbRelay
            // 
            this.rbRelay.Location = new System.Drawing.Point(420, 6);
            this.rbRelay.Name = "rbRelay";
            this.rbRelay.Size = new System.Drawing.Size(80, 24);
            this.rbRelay.TabIndex = 7;
            this.rbRelay.Text = "跟校验台";
            this.rbRelay.UseVisualStyleBackColor = true;
            this.rbRelay.CheckedChanged += new System.EventHandler(this.mode_CheckedChanged);
            // 
            // rbHand
            // 
            this.rbHand.Checked = true;
            this.rbHand.Location = new System.Drawing.Point(354, 6);
            this.rbHand.Name = "rbHand";
            this.rbHand.Size = new System.Drawing.Size(66, 24);
            this.rbHand.TabIndex = 6;
            this.rbHand.TabStop = true;
            this.rbHand.Text = "我来点";
            this.rbHand.UseVisualStyleBackColor = true;
            this.rbHand.CheckedChanged += new System.EventHandler(this.mode_CheckedChanged);
            // 
            // cbBench
            // 
            this.cbBench.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cbBench.FormattingEnabled = true;
            this.cbBench.Location = new System.Drawing.Point(244, 6);
            this.cbBench.Name = "cbBench";
            this.cbBench.Size = new System.Drawing.Size(102, 25);
            this.cbBench.TabIndex = 5;
            this.cbBench.SelectedIndexChanged += new System.EventHandler(this.cbBench_SelectedIndexChanged);
            // 
            // lblBench
            // 
            this.lblBench.Location = new System.Drawing.Point(208, 6);
            this.lblBench.Name = "lblBench";
            this.lblBench.Size = new System.Drawing.Size(36, 24);
            this.lblBench.TabIndex = 4;
            this.lblBench.Text = "台子";
            this.lblBench.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            // 
            // portState
            // 
            this.portState.BackColor = System.Drawing.Color.Gray;
            this.portState.Location = new System.Drawing.Point(186, 11);
            this.portState.Name = "portState";
            this.portState.Size = new System.Drawing.Size(14, 14);
            this.portState.TabIndex = 3;
            // 
            // btnConnect
            // 
            this.btnConnect.ForeColor = System.Drawing.Color.Black;
            this.btnConnect.Location = new System.Drawing.Point(124, 5);
            this.btnConnect.Name = "btnConnect";
            this.btnConnect.Size = new System.Drawing.Size(56, 26);
            this.btnConnect.TabIndex = 2;
            this.btnConnect.Text = "连接";
            this.btnConnect.UseVisualStyleBackColor = true;
            this.btnConnect.Click += new System.EventHandler(this.btnConnect_Click);
            // 
            // cbPort
            // 
            this.cbPort.DrawMode = System.Windows.Forms.DrawMode.OwnerDrawFixed;
            this.cbPort.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cbPort.DropDownWidth = 250;
            this.cbPort.FormattingEnabled = true;
            this.cbPort.ItemHeight = 19;
            this.cbPort.Location = new System.Drawing.Point(42, 6);
            this.cbPort.Name = "cbPort";
            this.cbPort.Size = new System.Drawing.Size(78, 25);
            this.cbPort.TabIndex = 1;
            this.cbPort.DrawItem += new System.Windows.Forms.DrawItemEventHandler(this.cbPort_DrawItem);
            this.cbPort.DropDown += new System.EventHandler(this.cbPort_DropDown);
            this.cbPort.SelectedIndexChanged += new System.EventHandler(this.cbPort_SelectedIndexChanged);
            // 
            // lblPort
            // 
            this.lblPort.Location = new System.Drawing.Point(8, 6);
            this.lblPort.Name = "lblPort";
            this.lblPort.Size = new System.Drawing.Size(36, 24);
            this.lblPort.TabIndex = 0;
            this.lblPort.Text = "串口";
            this.lblPort.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            // 
            // leftPanel
            // 
            this.leftPanel.Controls.Add(this.paramGrid);
            this.leftPanel.Controls.Add(this.lblModeTip);
            this.leftPanel.Controls.Add(this.opsPanel);
            this.leftPanel.Dock = System.Windows.Forms.DockStyle.Left;
            this.leftPanel.Location = new System.Drawing.Point(0, 36);
            this.leftPanel.Name = "leftPanel";
            this.leftPanel.Padding = new System.Windows.Forms.Padding(6, 6, 3, 6);
            this.leftPanel.Size = new System.Drawing.Size(426, 705);
            this.leftPanel.TabIndex = 1;
            // 
            // paramGrid
            // 
            this.paramGrid.AllowUserToAddRows = false;
            this.paramGrid.AllowUserToDeleteRows = false;
            this.paramGrid.AllowUserToResizeRows = false;
            this.paramGrid.BackgroundColor = System.Drawing.Color.White;
            this.paramGrid.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.paramGrid.ColumnHeadersVisible = false;
            this.paramGrid.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] {
            this.pName,
            this.pValue,
            this.pUnit});
            this.paramGrid.Dock = System.Windows.Forms.DockStyle.Fill;
            this.paramGrid.EditMode = System.Windows.Forms.DataGridViewEditMode.EditOnEnter;
            this.paramGrid.Location = new System.Drawing.Point(6, 136);
            this.paramGrid.MultiSelect = false;
            this.paramGrid.Name = "paramGrid";
            this.paramGrid.RowHeadersVisible = false;
            this.paramGrid.RowTemplate.Height = 23;
            this.paramGrid.ScrollBars = System.Windows.Forms.ScrollBars.Vertical;
            this.paramGrid.Size = new System.Drawing.Size(295, 563);
            this.paramGrid.TabIndex = 2;
            this.paramGrid.CellValueChanged += new System.Windows.Forms.DataGridViewCellEventHandler(this.paramGrid_CellValueChanged);
            this.paramGrid.CurrentCellDirtyStateChanged += new System.EventHandler(this.grid_CurrentCellDirtyStateChanged);
            this.paramGrid.DataError += new System.Windows.Forms.DataGridViewDataErrorEventHandler(this.grid_DataError);
            // 
            // pName
            // 
            this.pName.HeaderText = "名称";
            this.pName.Name = "pName";
            this.pName.ReadOnly = true;
            this.pName.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            this.pName.Width = 136;
            // 
            // pValue
            // 
            this.pValue.HeaderText = "值";
            this.pValue.Name = "pValue";
            this.pValue.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            this.pValue.Width = 78;
            // 
            // pUnit
            // 
            this.pUnit.AutoSizeMode = System.Windows.Forms.DataGridViewAutoSizeColumnMode.Fill;
            this.pUnit.HeaderText = "单位";
            this.pUnit.Name = "pUnit";
            this.pUnit.ReadOnly = true;
            this.pUnit.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            // 
            // lblModeTip
            // 
            this.lblModeTip.Dock = System.Windows.Forms.DockStyle.Top;
            this.lblModeTip.ForeColor = System.Drawing.Color.DimGray;
            this.lblModeTip.Location = new System.Drawing.Point(6, 98);
            this.lblModeTip.Name = "lblModeTip";
            this.lblModeTip.Size = new System.Drawing.Size(295, 38);
            this.lblModeTip.TabIndex = 1;
            this.lblModeTip.Text = "提示";
            // 
            // opsPanel
            // 
            this.opsPanel.Dock = System.Windows.Forms.DockStyle.Top;
            this.opsPanel.Location = new System.Drawing.Point(6, 6);
            this.opsPanel.Name = "opsPanel";
            this.opsPanel.Size = new System.Drawing.Size(295, 92);
            this.opsPanel.TabIndex = 0;
            // 
            // mainPanel
            // 
            this.mainPanel.Controls.Add(this.chanGrid);
            this.mainPanel.Controls.Add(this.bottomPanel);
            this.mainPanel.Controls.Add(this.lampPanel);
            this.mainPanel.Controls.Add(this.curve);
            this.mainPanel.Controls.Add(this.readPanel);
            this.mainPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.mainPanel.Location = new System.Drawing.Point(304, 36);
            this.mainPanel.Name = "mainPanel";
            this.mainPanel.Padding = new System.Windows.Forms.Padding(3, 6, 6, 6);
            this.mainPanel.Size = new System.Drawing.Size(910, 705);
            this.mainPanel.TabIndex = 2;
            // 
            // chanGrid
            // 
            this.chanGrid.AllowUserToAddRows = false;
            this.chanGrid.AllowUserToDeleteRows = false;
            this.chanGrid.AllowUserToResizeRows = false;
            this.chanGrid.BackgroundColor = System.Drawing.Color.White;
            this.chanGrid.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.chanGrid.ColumnHeadersHeight = 26;
            this.chanGrid.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            this.chanGrid.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] {
            this.cOp,
            this.cKind,
            this.cFrom,
            this.cTo,
            this.cInvert,
            this.cFault,
            this.cValue,
            this.cRaw,
            this.cBytes});
            this.chanGrid.Dock = System.Windows.Forms.DockStyle.Fill;
            this.chanGrid.EditMode = System.Windows.Forms.DataGridViewEditMode.EditOnEnter;
            this.chanGrid.Location = new System.Drawing.Point(3, 336);
            this.chanGrid.MultiSelect = false;
            this.chanGrid.Name = "chanGrid";
            this.chanGrid.RowHeadersVisible = false;
            this.chanGrid.RowTemplate.Height = 25;
            this.chanGrid.Size = new System.Drawing.Size(901, 333);
            this.chanGrid.TabIndex = 3;
            this.chanGrid.CellValueChanged += new System.Windows.Forms.DataGridViewCellEventHandler(this.chanGrid_CellValueChanged);
            this.chanGrid.CurrentCellDirtyStateChanged += new System.EventHandler(this.grid_CurrentCellDirtyStateChanged);
            this.chanGrid.DataError += new System.Windows.Forms.DataGridViewDataErrorEventHandler(this.grid_DataError);
            // 
            // cOp
            // 
            this.cOp.HeaderText = "命令码";
            this.cOp.Name = "cOp";
            this.cOp.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            this.cOp.Width = 58;
            // 
            // cKind
            // 
            this.cKind.FlatStyle = System.Windows.Forms.FlatStyle.Flat;
            this.cKind.HeaderText = "接的是";
            this.cKind.Name = "cKind";
            this.cKind.Width = 96;
            // 
            // cFrom
            // 
            this.cFrom.HeaderText = "量程 从";
            this.cFrom.Name = "cFrom";
            this.cFrom.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            this.cFrom.Width = 74;
            // 
            // cTo
            // 
            this.cTo.HeaderText = "到";
            this.cTo.Name = "cTo";
            this.cTo.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            this.cTo.Width = 74;
            // 
            // cInvert
            // 
            this.cInvert.HeaderText = "翻转";
            this.cInvert.Name = "cInvert";
            this.cInvert.Width = 44;
            // 
            // cFault
            // 
            this.cFault.FlatStyle = System.Windows.Forms.FlatStyle.Flat;
            this.cFault.HeaderText = "这一路的状态";
            this.cFault.Name = "cFault";
            this.cFault.Width = 124;
            // 
            // cValue
            // 
            this.cValue.AutoSizeMode = System.Windows.Forms.DataGridViewAutoSizeColumnMode.Fill;
            this.cValue.HeaderText = "现在的物理值";
            this.cValue.Name = "cValue";
            this.cValue.ReadOnly = true;
            this.cValue.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            // 
            // cRaw
            // 
            this.cRaw.HeaderText = "回的原始值";
            this.cRaw.ToolTipText = "可以手改：压力、液压、温度、气泡数、固定值改了就从这个值接着算；位移、流量、声音先回手改的值，阀门一动就恢复";
            this.cRaw.Name = "cRaw";
            this.cRaw.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            this.cRaw.Width = 130;
            // 
            // cBytes
            // 
            this.cBytes.HeaderText = "回的字节";
            this.cBytes.Name = "cBytes";
            this.cBytes.ReadOnly = true;
            this.cBytes.SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable;
            this.cBytes.Width = 76;
            // 
            // bottomPanel
            // 
            this.bottomPanel.Controls.Add(this.lblStatus);
            this.bottomPanel.Controls.Add(this.lblTraffic);
            this.bottomPanel.Controls.Add(this.btnDelRow);
            this.bottomPanel.Controls.Add(this.btnAddRow);
            this.bottomPanel.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.bottomPanel.Location = new System.Drawing.Point(3, 669);
            this.bottomPanel.Name = "bottomPanel";
            this.bottomPanel.Padding = new System.Windows.Forms.Padding(0, 4, 0, 0);
            this.bottomPanel.Size = new System.Drawing.Size(901, 30);
            this.bottomPanel.TabIndex = 4;
            // 
            // lblStatus
            // 
            this.lblStatus.AutoEllipsis = true;
            this.lblStatus.Dock = System.Windows.Forms.DockStyle.Fill;
            this.lblStatus.Location = new System.Drawing.Point(140, 4);
            this.lblStatus.Name = "lblStatus";
            this.lblStatus.Padding = new System.Windows.Forms.Padding(8, 0, 0, 0);
            this.lblStatus.Size = new System.Drawing.Size(601, 26);
            this.lblStatus.TabIndex = 3;
            this.lblStatus.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            // 
            // lblTraffic
            // 
            this.lblTraffic.Dock = System.Windows.Forms.DockStyle.Right;
            this.lblTraffic.ForeColor = System.Drawing.Color.DimGray;
            this.lblTraffic.Location = new System.Drawing.Point(741, 4);
            this.lblTraffic.Name = "lblTraffic";
            this.lblTraffic.Size = new System.Drawing.Size(160, 26);
            this.lblTraffic.TabIndex = 2;
            this.lblTraffic.Text = "收 0  发 0";
            this.lblTraffic.TextAlign = System.Drawing.ContentAlignment.MiddleRight;
            // 
            // btnDelRow
            // 
            this.btnDelRow.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnDelRow.Location = new System.Drawing.Point(70, 4);
            this.btnDelRow.Name = "btnDelRow";
            this.btnDelRow.Size = new System.Drawing.Size(70, 26);
            this.btnDelRow.TabIndex = 1;
            this.btnDelRow.Text = "－ 删一行";
            this.btnDelRow.UseVisualStyleBackColor = true;
            this.btnDelRow.Click += new System.EventHandler(this.btnDelRow_Click);
            // 
            // btnAddRow
            // 
            this.btnAddRow.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnAddRow.Location = new System.Drawing.Point(0, 4);
            this.btnAddRow.Name = "btnAddRow";
            this.btnAddRow.Size = new System.Drawing.Size(70, 26);
            this.btnAddRow.TabIndex = 0;
            this.btnAddRow.Text = "＋ 加一行";
            this.btnAddRow.UseVisualStyleBackColor = true;
            this.btnAddRow.Click += new System.EventHandler(this.btnAddRow_Click);
            // 
            // lampPanel
            // 
            this.lampPanel.Dock = System.Windows.Forms.DockStyle.Top;
            this.lampPanel.Location = new System.Drawing.Point(3, 304);
            this.lampPanel.Name = "lampPanel";
            this.lampPanel.Padding = new System.Windows.Forms.Padding(0, 4, 0, 0);
            this.lampPanel.Size = new System.Drawing.Size(901, 32);
            this.lampPanel.TabIndex = 2;
            this.lampPanel.WrapContents = false;
            // 
            // curve
            // 
            this.curve.BackColor = System.Drawing.Color.White;
            this.curve.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.curve.Dock = System.Windows.Forms.DockStyle.Top;
            this.curve.Location = new System.Drawing.Point(3, 64);
            this.curve.Name = "curve";
            this.curve.Size = new System.Drawing.Size(901, 240);
            this.curve.TabIndex = 1;
            this.curve.TabStop = false;
            this.curve.Paint += new System.Windows.Forms.PaintEventHandler(this.curve_Paint);
            // 
            // readPanel
            // 
            this.readPanel.Controls.Add(this.lblSecond);
            this.readPanel.Controls.Add(this.lblState);
            this.readPanel.Controls.Add(this.lblPressure);
            this.readPanel.Dock = System.Windows.Forms.DockStyle.Top;
            this.readPanel.Location = new System.Drawing.Point(3, 6);
            this.readPanel.Name = "readPanel";
            this.readPanel.Size = new System.Drawing.Size(901, 58);
            this.readPanel.TabIndex = 0;
            // 
            // lblSecond
            // 
            this.lblSecond.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.lblSecond.AutoEllipsis = true;
            this.lblSecond.Font = new System.Drawing.Font("微软雅黑", 10.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.lblSecond.Location = new System.Drawing.Point(0, 33);
            this.lblSecond.Name = "lblSecond";
            this.lblSecond.Size = new System.Drawing.Size(901, 22);
            this.lblSecond.TabIndex = 2;
            this.lblSecond.Text = "位移";
            this.lblSecond.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            // 
            // lblState
            // 
            this.lblState.BackColor = System.Drawing.Color.Gainsboro;
            this.lblState.Font = new System.Drawing.Font("微软雅黑", 10.5F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.lblState.Location = new System.Drawing.Point(330, 4);
            this.lblState.Name = "lblState";
            this.lblState.Size = new System.Drawing.Size(96, 26);
            this.lblState.TabIndex = 1;
            this.lblState.Text = "阀门 关闭";
            this.lblState.TextAlign = System.Drawing.ContentAlignment.MiddleCenter;
            // 
            // lblPressure
            // 
            this.lblPressure.Font = new System.Drawing.Font("微软雅黑", 15.75F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.lblPressure.Location = new System.Drawing.Point(0, 0);
            this.lblPressure.Name = "lblPressure";
            this.lblPressure.Size = new System.Drawing.Size(324, 32);
            this.lblPressure.TabIndex = 0;
            this.lblPressure.Text = "校验压力 0.000 MPa";
            this.lblPressure.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            // 
            // simTimer
            // 
            this.simTimer.Interval = 50;
            this.simTimer.Tick += new System.EventHandler(this.simTimer_Tick);
            // 
            // portPoll
            // 
            this.portPoll.Interval = 1000;
            this.portPoll.Tick += new System.EventHandler(this.portPoll_Tick);
            // 
            // BenchForm
            // 
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;
            this.ClientSize = new System.Drawing.Size(1214, 741);
            this.Controls.Add(this.mainPanel);
            this.Controls.Add(this.leftPanel);
            this.Controls.Add(this.topBar);
            this.Font = new System.Drawing.Font("微软雅黑", 9F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.MinimumSize = new System.Drawing.Size(1230, 600);
            this.Name = "BenchForm";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "zgkk 串口模拟器 · 台子";
            this.FormClosing += new System.Windows.Forms.FormClosingEventHandler(this.BenchForm_FormClosing);
            this.Load += new System.EventHandler(this.BenchForm_Load);
            this.topBar.ResumeLayout(false);
            this.leftPanel.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.paramGrid)).EndInit();
            this.mainPanel.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.chanGrid)).EndInit();
            this.bottomPanel.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.curve)).EndInit();
            this.readPanel.ResumeLayout(false);
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.Panel topBar;
        private System.Windows.Forms.Label lblPort;
        private System.Windows.Forms.ComboBox cbPort;
        private System.Windows.Forms.Button btnConnect;
        private System.Windows.Forms.Label portState;
        private System.Windows.Forms.Label lblBench;
        private System.Windows.Forms.ComboBox cbBench;
        private System.Windows.Forms.RadioButton rbHand;
        private System.Windows.Forms.RadioButton rbRelay;
        private System.Windows.Forms.RadioButton rbSelf;
        private System.Windows.Forms.Label lblUnit;
        private System.Windows.Forms.ComboBox cbUnit;
        private System.Windows.Forms.Label lblSpeed;
        private System.Windows.Forms.ComboBox cbSpeed;
        private System.Windows.Forms.Button btnPause;
        private System.Windows.Forms.Button btnClear;
        private System.Windows.Forms.Button btnReset;
        private System.Windows.Forms.Button btnDefaults;
        private System.Windows.Forms.Button btnOld;
        private System.Windows.Forms.Panel leftPanel;
        private System.Windows.Forms.FlowLayoutPanel opsPanel;
        private System.Windows.Forms.Label lblModeTip;
        private System.Windows.Forms.DataGridView paramGrid;
        private System.Windows.Forms.DataGridViewTextBoxColumn pName;
        private System.Windows.Forms.DataGridViewTextBoxColumn pValue;
        private System.Windows.Forms.DataGridViewTextBoxColumn pUnit;
        private System.Windows.Forms.Panel mainPanel;
        private System.Windows.Forms.Panel readPanel;
        private System.Windows.Forms.Label lblPressure;
        private System.Windows.Forms.Label lblState;
        private System.Windows.Forms.Label lblSecond;
        private System.Windows.Forms.PictureBox curve;
        private System.Windows.Forms.FlowLayoutPanel lampPanel;
        private System.Windows.Forms.DataGridView chanGrid;
        private System.Windows.Forms.DataGridViewTextBoxColumn cOp;
        private System.Windows.Forms.DataGridViewComboBoxColumn cKind;
        private System.Windows.Forms.DataGridViewTextBoxColumn cFrom;
        private System.Windows.Forms.DataGridViewTextBoxColumn cTo;
        private System.Windows.Forms.DataGridViewCheckBoxColumn cInvert;
        private System.Windows.Forms.DataGridViewComboBoxColumn cFault;
        private System.Windows.Forms.DataGridViewTextBoxColumn cValue;
        private System.Windows.Forms.DataGridViewTextBoxColumn cRaw;
        private System.Windows.Forms.DataGridViewTextBoxColumn cBytes;
        private System.Windows.Forms.Panel bottomPanel;
        private System.Windows.Forms.Button btnAddRow;
        private System.Windows.Forms.Button btnDelRow;
        private System.Windows.Forms.Label lblTraffic;
        private System.Windows.Forms.Label lblStatus;
        private System.Windows.Forms.Timer simTimer;
        private System.Windows.Forms.Timer portPoll;
    }
}
