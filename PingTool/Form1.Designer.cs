namespace PingTool
{
    partial class MainForm
    {
        /// <summary>
        ///  Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        ///  Clean up any resources being used.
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
        ///  Required method for Designer support - do not modify
        ///  the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            lblAddress = new Label();
            cmbAddress = new ComboBox();
            btnStartStop = new Button();
            lblPingResult = new Label();
            lblStats = new Label();
            graphLatency = new LatencyGraph();
            lblInterval = new Label();
            lblTimeout = new Label();
            lblSize = new Label();
            chkAlert = new CheckBox();
            chkSaveLog = new CheckBox();
            chkGroup = new CheckBox();
            lstHosts = new ListView();
            lblProfile = new Label();
            cboProfile = new ComboBox();
            btnSaveProfile = new Button();
            btnDeleteProfile = new Button();
            colHost = new ColumnHeader();
            colLast = new ColumnHeader();
            colAvg = new ColumnHeader();
            colLoss = new ColumnHeader();
            btnAddHost = new Button();
            btnRemoveHost = new Button();
            btnExport = new Button();
            btnIncidents = new Button();
            btnReport = new Button();
            btnTimeline = new Button();
            btnOpenLog = new Button();
            btnImportProfiles = new Button();
            btnExportProfiles = new Button();
            btnNetworkDiagnosis = new Button();
            chkCompact = new CheckBox();
            lblState = new Label();
            lblDiagnosis = new Label();
            chkCompare = new CheckBox();
            numInterval = new NumericUpDown();
            numTimeout = new NumericUpDown();
            numSize = new NumericUpDown();
            lblSlow = new Label();
            lblLoss = new Label();
            lblMos = new Label();
            numMos = new NumericUpDown();
            colMos = new ColumnHeader();
            numSlow = new NumericUpDown();
            numLoss = new NumericUpDown();
            lblDownAfter = new Label();
            numDownAfter = new NumericUpDown();
            ((System.ComponentModel.ISupportInitialize)numSlow).BeginInit();
            ((System.ComponentModel.ISupportInitialize)numLoss).BeginInit();
            ((System.ComponentModel.ISupportInitialize)numMos).BeginInit();
            ((System.ComponentModel.ISupportInitialize)numDownAfter).BeginInit();
            ((System.ComponentModel.ISupportInitialize)numInterval).BeginInit();
            ((System.ComponentModel.ISupportInitialize)numTimeout).BeginInit();
            ((System.ComponentModel.ISupportInitialize)numSize).BeginInit();
            SuspendLayout();
            // 
            // lblAddress
            // 
            lblAddress.AutoSize = true;
            lblAddress.ForeColor = Color.White;
            lblAddress.Location = new Point(30, 20);
            lblAddress.Name = "lblAddress";
            lblAddress.Size = new Size(79, 15);
            lblAddress.TabIndex = 0;
            lblAddress.Text = "Enter &Address";
            // 
            // cmbAddress
            // 
            cmbAddress.FormattingEnabled = true;
            cmbAddress.Location = new Point(30, 45);
            cmbAddress.Name = "cmbAddress";
            cmbAddress.Size = new Size(220, 23);
            cmbAddress.TabIndex = 1;
            cmbAddress.Text = "google.ca";
            // 
            // btnStartStop
            // 
            btnStartStop.Location = new Point(85, 145);
            btnStartStop.Name = "btnStartStop";
            btnStartStop.Size = new Size(100, 32);
            btnStartStop.TabIndex = 3;
            btnStartStop.Text = "&Start";
            btnStartStop.UseVisualStyleBackColor = true;
            btnStartStop.Click += btnStartStop_Click;
            // 
            // lblPingResult
            // 
            lblPingResult.AutoSize = false;
            lblPingResult.Font = new Font("Segoe UI", 32.25F, FontStyle.Bold, GraphicsUnit.Point, 0);
            lblPingResult.ForeColor = Color.Silver;
            lblPingResult.Location = new Point(30, 80);
            lblPingResult.Name = "lblPingResult";
            lblPingResult.Size = new Size(224, 59);
            lblPingResult.TabIndex = 5;
            lblPingResult.Text = "---";
            lblPingResult.TextAlign = ContentAlignment.MiddleCenter;
            // 
            // lblStats
            // 
            lblStats.AutoSize = true;
            lblStats.UseMnemonic = false;   // it shows the address of the host: a "&" in it is a character, not a keyboard shortcut
            lblStats.ForeColor = Color.White;
            lblStats.Location = new Point(30, 190);
            lblStats.Name = "lblStats";
            lblStats.Size = new Size(10, 15);
            lblStats.TabIndex = 6;
            lblStats.Text = "Min - / Avg - / Max - ms\nJitter - ms | Loss 0% (0/0)\n-";
            //
            // graphLatency
            //
            graphLatency.Location = new Point(30, 277);
            graphLatency.Name = "graphLatency";
            graphLatency.Size = new Size(224, 90);
            graphLatency.TabIndex = 7;
            //
            // lblInterval
            //
            lblInterval.AutoSize = true;
            lblInterval.ForeColor = Color.White;
            lblInterval.Location = new Point(30, 367);
            lblInterval.Name = "lblInterval";
            lblInterval.TabIndex = 8;
            lblInterval.Text = "&Interval (ms)";
            //
            // lblTimeout
            //
            lblTimeout.AutoSize = true;
            lblTimeout.ForeColor = Color.White;
            lblTimeout.Location = new Point(114, 367);
            lblTimeout.Name = "lblTimeout";
            lblTimeout.TabIndex = 10;
            lblTimeout.Text = "&Timeout (ms)";
            //
            // lblSize
            //
            lblSize.AutoSize = true;
            lblSize.ForeColor = Color.White;
            lblSize.Location = new Point(198, 367);
            lblSize.Name = "lblSize";
            lblSize.TabIndex = 12;
            lblSize.Text = "Si&ze (bytes)";
            //
            // numInterval
            //
            numInterval.Increment = new decimal(new int[] { 100, 0, 0, 0 });
            numInterval.Location = new Point(30, 385);
            numInterval.Maximum = new decimal(new int[] { 60000, 0, 0, 0 });
            numInterval.Minimum = new decimal(new int[] { 100, 0, 0, 0 });
            numInterval.Name = "numInterval";
            numInterval.Size = new Size(68, 23);
            numInterval.AccessibleName = "Interval (ms)";
            numInterval.TabIndex = 9;
            numInterval.Value = new decimal(new int[] { 1000, 0, 0, 0 });
            //
            // numTimeout
            //
            numTimeout.Increment = new decimal(new int[] { 100, 0, 0, 0 });
            numTimeout.Location = new Point(114, 385);
            numTimeout.Maximum = new decimal(new int[] { 10000, 0, 0, 0 });
            numTimeout.Minimum = new decimal(new int[] { 100, 0, 0, 0 });
            numTimeout.Name = "numTimeout";
            numTimeout.Size = new Size(68, 23);
            numTimeout.AccessibleName = "Timeout (ms)";
            numTimeout.TabIndex = 11;
            numTimeout.Value = new decimal(new int[] { 1000, 0, 0, 0 });
            //
            // numSize
            //
            numSize.Location = new Point(198, 385);
            numSize.Maximum = new decimal(new int[] { 65500, 0, 0, 0 });
            numSize.Minimum = new decimal(new int[] { 1, 0, 0, 0 });
            numSize.Name = "numSize";
            numSize.Size = new Size(72, 23);
            numSize.AccessibleName = "Size (bytes)";
            numSize.TabIndex = 13;
            numSize.Value = new decimal(new int[] { 32, 0, 0, 0 });
            //
            // lblSlow
            //
            lblSlow.AutoSize = true;
            lblSlow.ForeColor = Color.White;
            lblSlow.Location = new Point(30, 420);
            lblSlow.Name = "lblSlow";
            lblSlow.TabIndex = 14;
            lblSlow.Text = "S&low above (ms)";
            //
            // numSlow
            //
            numSlow.AccessibleName = "Slow above (ms)";
            numSlow.Location = new Point(30, 438);
            numSlow.Maximum = new decimal(new int[] { 10000, 0, 0, 0 });
            numSlow.Minimum = new decimal(new int[] { 1, 0, 0, 0 });
            numSlow.Name = "numSlow";
            numSlow.Size = new Size(80, 23);
            numSlow.TabIndex = 15;
            numSlow.Value = new decimal(new int[] { 150, 0, 0, 0 });
            //
            // lblLoss
            //
            lblLoss.AutoSize = true;
            lblLoss.ForeColor = Color.White;
            lblLoss.Location = new Point(125, 420);
            lblLoss.Name = "lblLoss";
            lblLoss.TabIndex = 16;
            lblLoss.Text = "L&oss at least (%)";
            //
            // numLoss
            //
            numLoss.AccessibleName = "Loss at least (%)";
            numLoss.Location = new Point(125, 438);
            numLoss.Maximum = new decimal(new int[] { 100, 0, 0, 0 });
            numLoss.Minimum = new decimal(new int[] { 1, 0, 0, 0 });
            numLoss.Name = "numLoss";
            numLoss.Size = new Size(80, 23);
            numLoss.TabIndex = 17;
            numLoss.Value = new decimal(new int[] { 30, 0, 0, 0 });
            //
            // lblMos
            //
            lblMos.AutoSize = true;
            lblMos.ForeColor = Color.White;
            lblMos.Location = new Point(30, 467);
            lblMos.Name = "lblMos";
            lblMos.TabIndex = 20;
            lblMos.Text = "&MOS below (0 = off)";
            //
            // numMos
            //
            numMos.AccessibleName = "Voice quality (MOS) below, 0 = not used";
            numMos.DecimalPlaces = 1;
            numMos.Increment = new decimal(new int[] { 1, 0, 0, 65536 });
            numMos.Location = new Point(30, 485);
            numMos.Maximum = new decimal(new int[] { 45, 0, 0, 65536 });
            numMos.Minimum = new decimal(new int[] { 0, 0, 0, 0 });
            numMos.Name = "numMos";
            numMos.Size = new Size(80, 23);
            numMos.TabIndex = 21;
            numMos.Value = new decimal(new int[] { 0, 0, 0, 0 });
            //
            // chkSaveLog
            //
            chkSaveLog.AutoSize = true;
            chkSaveLog.ForeColor = Color.White;
            chkSaveLog.Location = new Point(30, 539);
            chkSaveLog.Name = "chkSaveLog";
            chkSaveLog.TabIndex = 23;
            chkSaveLog.Text = "Sa&ve the log to disk (daily CSV per host)";
            //
            // chkGroup
            //
            chkGroup.AutoSize = true;
            chkGroup.ForeColor = Color.White;
            chkGroup.Location = new Point(30, 563);
            chkGroup.Name = "chkGroup";
            chkGroup.TabIndex = 24;
            chkGroup.Text = "Tell the tar&gets of one outage as one alert";
            chkGroup.UseVisualStyleBackColor = true;
            //
            // lblDownAfter
            //
            // Two lines, so that the unit fits in the narrow column: "Down after" over "(pings)" (the label of the next column is at 125).
            // It starts where the packet size box above it ends (385 + 23).
            lblDownAfter.AutoSize = false;
            lblDownAfter.ForeColor = Color.White;
            lblDownAfter.Location = new Point(225, 408);
            lblDownAfter.Size = new Size(75, 30);
            lblDownAfter.TextAlign = ContentAlignment.BottomLeft;
            lblDownAfter.Name = "lblDownAfter";
            lblDownAfter.TabIndex = 18;
            lblDownAfter.Text = "Dow&n after (pings)";
            //
            // numDownAfter
            //
            numDownAfter.AccessibleName = "Down after (consecutive failed pings)";
            numDownAfter.Location = new Point(225, 438);
            numDownAfter.Maximum = new decimal(new int[] { 20, 0, 0, 0 });
            numDownAfter.Minimum = new decimal(new int[] { 1, 0, 0, 0 });
            numDownAfter.Name = "numDownAfter";
            numDownAfter.Size = new Size(60, 23);
            numDownAfter.TabIndex = 19;
            numDownAfter.Value = new decimal(new int[] { 3, 0, 0, 0 });
            //
            // chkAlert
            //
            chkAlert.AutoSize = true;
            chkAlert.Checked = true;
            chkAlert.CheckState = CheckState.Checked;
            chkAlert.ForeColor = Color.White;
            chkAlert.Location = new Point(30, 515);
            chkAlert.Name = "chkAlert";
            chkAlert.TabIndex = 22;
            chkAlert.Text = "Al&ert on outage / slowdown / recovery";
            chkAlert.UseVisualStyleBackColor = true;
            //
            // lstHosts
            //
            lstHosts.Columns.AddRange(new ColumnHeader[] { colHost, colLast, colAvg, colLoss, colMos });
            lstHosts.FullRowSelect = true;
            lstHosts.HideSelection = false;
            lstHosts.Location = new Point(300, 52);
            lstHosts.MultiSelect = false;
            lstHosts.ShowItemToolTips = true;
            lstHosts.Name = "lstHosts";
            lstHosts.Size = new Size(300, 218);
            lstHosts.AccessibleName = "Monitored targets";
            lstHosts.TabIndex = 28;
            lstHosts.UseCompatibleStateImageBehavior = false;
            lstHosts.View = View.Details;
            lstHosts.SelectedIndexChanged += lstHosts_SelectedIndexChanged;
            //
            // colHost
            //
            colHost.Text = "Host";
            colHost.Width = 100;
            //
            // colLast
            //
            colLast.Text = "Last";
            colLast.Width = 60;
            //
            // colAvg
            //
            colAvg.Text = "Avg";
            colAvg.Width = 50;
            //
            // colLoss
            //
            colLoss.Text = "Loss";
            colLoss.Width = 45;
            //
            // colMos
            //
            colMos.Text = "MOS";
            colMos.Width = 42;
            //
            // btnAddHost
            //
            btnAddHost.Location = new Point(300, 328);
            btnAddHost.Name = "btnAddHost";
            btnAddHost.Size = new Size(140, 28);
            btnAddHost.TabIndex = 30;
            btnAddHost.Text = "A&dd address";
            btnAddHost.UseVisualStyleBackColor = true;
            btnAddHost.Click += btnAddHost_Click;
            //
            // btnRemoveHost
            //
            btnRemoveHost.Location = new Point(460, 328);
            btnRemoveHost.Name = "btnRemoveHost";
            btnRemoveHost.Size = new Size(140, 28);
            btnRemoveHost.TabIndex = 31;
            btnRemoveHost.Text = "&Remove selected";
            btnRemoveHost.UseVisualStyleBackColor = true;
            btnRemoveHost.Click += btnRemoveHost_Click;
            //
            // btnExport
            //
            btnExport.Location = new Point(300, 362);
            btnExport.Name = "btnExport";
            btnExport.Size = new Size(146, 28);
            btnExport.TabIndex = 32;
            btnExport.Text = "E&xport CSV...";
            btnExport.UseVisualStyleBackColor = true;
            btnExport.Click += btnExport_Click;
            //
            // btnIncidents
            //
            btnIncidents.Location = new Point(454, 362);
            btnIncidents.Name = "btnIncidents";
            btnIncidents.Size = new Size(146, 28);
            btnIncidents.TabIndex = 33;
            btnIncidents.Text = "Incidents (0)";
            btnIncidents.UseVisualStyleBackColor = true;
            btnIncidents.Click += btnIncidents_Click;
            //
            // btnReport
            //
            btnReport.Location = new Point(300, 424);
            btnReport.Name = "btnReport";
            btnReport.Size = new Size(300, 28);
            btnReport.TabIndex = 35;
            btnReport.Text = "Save diagnostic re&port (HTML)...";
            btnReport.UseVisualStyleBackColor = true;
            btnReport.Click += btnReport_Click;
            //
            // btnTimeline
            //
            btnTimeline.Location = new Point(300, 456);
            btnTimeline.Name = "btnTimeline";
            btnTimeline.Size = new Size(146, 28);
            btnTimeline.TabIndex = 36;
            btnTimeline.Text = "Session timeline...";
            btnTimeline.UseVisualStyleBackColor = true;
            btnTimeline.Click += btnTimeline_Click;
            //
            // btnOpenLog
            //
            btnOpenLog.Location = new Point(454, 456);
            btnOpenLog.Name = "btnOpenLog";
            btnOpenLog.Size = new Size(146, 28);
            btnOpenLog.TabIndex = 37;
            btnOpenLog.Text = "Open a log...";
            btnOpenLog.UseVisualStyleBackColor = true;
            btnOpenLog.Click += btnOpenLog_Click;
            //
            // btnImportProfiles
            //
            btnImportProfiles.Location = new Point(300, 488);
            btnImportProfiles.Name = "btnImportProfiles";
            btnImportProfiles.Size = new Size(146, 28);
            btnImportProfiles.TabIndex = 38;
            btnImportProfiles.Text = "Import pro&files...";
            btnImportProfiles.UseVisualStyleBackColor = true;
            btnImportProfiles.Click += btnImportProfiles_Click;
            //
            // btnExportProfiles
            //
            btnExportProfiles.Location = new Point(454, 488);
            btnExportProfiles.Name = "btnExportProfiles";
            btnExportProfiles.Size = new Size(146, 28);
            btnExportProfiles.TabIndex = 39;
            btnExportProfiles.Text = "Export profiles...";
            btnExportProfiles.UseVisualStyleBackColor = true;
            btnExportProfiles.Click += btnExportProfiles_Click;
            //
            // btnNetworkDiagnosis
            //
            btnNetworkDiagnosis.Location = new Point(300, 590);
            btnNetworkDiagnosis.Name = "btnNetworkDiagnosis";
            btnNetworkDiagnosis.Size = new Size(300, 28);
            btnNetworkDiagnosis.TabIndex = 40;
            btnNetworkDiagnosis.Text = "Net&work diagnosis...";
            btnNetworkDiagnosis.UseVisualStyleBackColor = true;
            btnNetworkDiagnosis.Click += btnNetworkDiagnosis_Click;
            //
            // chkCompact
            //
            chkCompact.AutoSize = true;
            chkCompact.ForeColor = Color.White;
            chkCompact.Location = new Point(125, 19);
            chkCompact.Name = "chkCompact";
            chkCompact.TabIndex = 2;
            chkCompact.Text = "&Compact (on top)";
            chkCompact.UseVisualStyleBackColor = true;
            chkCompact.CheckedChanged += chkCompact_CheckedChanged;
            //
            // lblState
            //
            lblState.AutoSize = true;
            lblState.ForeColor = Color.Silver;
            lblState.Location = new Point(195, 154);
            lblState.Name = "lblState";
            lblState.TabIndex = 4;
            lblState.Text = "";
            //
            // lblDiagnosis
            //
            lblDiagnosis.AutoSize = false;
            lblDiagnosis.UseMnemonic = false;   // it names the targets (an address with a "&" in it): shown as they are
            lblDiagnosis.ForeColor = Color.Silver;
            lblDiagnosis.Location = new Point(300, 276);
            lblDiagnosis.Name = "lblDiagnosis";
            lblDiagnosis.Size = new Size(300, 46);
            lblDiagnosis.TabIndex = 29;
            lblDiagnosis.Text = "";
            //
            // chkCompare
            //
            chkCompare.AutoSize = true;
            chkCompare.ForeColor = Color.White;
            chkCompare.Location = new Point(300, 394);
            chkCompare.Name = "chkCompare";
            chkCompare.TabIndex = 34;
            chkCompare.Text = "Compare all &hosts on one graph";
            chkCompare.UseVisualStyleBackColor = true;
            chkCompare.CheckedChanged += chkCompare_CheckedChanged;
            //
            // lblProfile
            //
            lblProfile.AutoSize = true;
            lblProfile.ForeColor = Color.White;
            lblProfile.Location = new Point(300, 2);
            lblProfile.Name = "lblProfile";
            lblProfile.TabIndex = 25;
            lblProfile.Text = "Profile";
            //
            // cboProfile
            //
            cboProfile.Location = new Point(300, 20);
            cboProfile.Name = "cboProfile";
            cboProfile.Size = new Size(126, 23);
            cboProfile.AccessibleName = "Monitoring profile";
            cboProfile.TabIndex = 25;
            cboProfile.SelectionChangeCommitted += cboProfile_SelectionChangeCommitted;
            //
            // btnSaveProfile
            //
            btnSaveProfile.Location = new Point(430, 19);
            btnSaveProfile.Name = "btnSaveProfile";
            btnSaveProfile.Size = new Size(84, 25);
            btnSaveProfile.TabIndex = 26;
            btnSaveProfile.Text = "Save";
            btnSaveProfile.UseVisualStyleBackColor = true;
            btnSaveProfile.Click += btnSaveProfile_Click;
            //
            // btnDeleteProfile
            //
            btnDeleteProfile.Location = new Point(519, 19);
            btnDeleteProfile.Name = "btnDeleteProfile";
            btnDeleteProfile.Size = new Size(81, 25);
            btnDeleteProfile.TabIndex = 27;
            btnDeleteProfile.Text = "Delete";
            btnDeleteProfile.UseVisualStyleBackColor = true;
            btnDeleteProfile.Click += btnDeleteProfile_Click;
            //
            // MainForm
            //
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = Color.FromArgb(64, 64, 64);
            ClientSize = new Size(620, 625);
            Controls.Add(chkCompare);
            Controls.Add(lblDiagnosis);
            Controls.Add(lblState);
            Controls.Add(chkCompact);
            Controls.Add(btnDeleteProfile);
            Controls.Add(btnSaveProfile);
            Controls.Add(cboProfile);
            Controls.Add(lblProfile);
            Controls.Add(btnExportProfiles);
            Controls.Add(btnNetworkDiagnosis);
            Controls.Add(btnImportProfiles);
            Controls.Add(btnOpenLog);
            Controls.Add(btnTimeline);
            Controls.Add(btnReport);
            Controls.Add(btnIncidents);
            Controls.Add(btnExport);
            Controls.Add(btnRemoveHost);
            Controls.Add(btnAddHost);
            Controls.Add(lstHosts);
            Controls.Add(numMos);
            Controls.Add(lblMos);
            Controls.Add(chkSaveLog);
            Controls.Add(chkGroup);
            Controls.Add(chkAlert);
            Controls.Add(numDownAfter);
            Controls.Add(lblDownAfter);
            Controls.Add(numLoss);
            Controls.Add(lblLoss);
            Controls.Add(numSlow);
            Controls.Add(lblSlow);
            Controls.Add(numSize);
            Controls.Add(numTimeout);
            Controls.Add(numInterval);
            Controls.Add(lblSize);
            Controls.Add(lblTimeout);
            Controls.Add(lblInterval);
            Controls.Add(graphLatency);
            Controls.Add(lblStats);
            Controls.Add(lblPingResult);
            Controls.Add(btnStartStop);
            Controls.Add(cmbAddress);
            Controls.Add(lblAddress);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            Name = "MainForm";
            StartPosition = FormStartPosition.CenterScreen;
            Text = "PingTool";
            ((System.ComponentModel.ISupportInitialize)numInterval).EndInit();
            ((System.ComponentModel.ISupportInitialize)numTimeout).EndInit();
            ((System.ComponentModel.ISupportInitialize)numSize).EndInit();
            ((System.ComponentModel.ISupportInitialize)numSlow).EndInit();
            ((System.ComponentModel.ISupportInitialize)numLoss).EndInit();
            ((System.ComponentModel.ISupportInitialize)numMos).EndInit();
            ((System.ComponentModel.ISupportInitialize)numDownAfter).EndInit();
            ResumeLayout(false);
            PerformLayout();
        }

        #endregion

        private Label lblAddress;
        private ComboBox cmbAddress;
        private Button btnStartStop;
        private Label lblPingResult;
        private Label lblStats;
        private LatencyGraph graphLatency;
        private Label lblInterval;
        private Label lblTimeout;
        private Label lblSize;
        private CheckBox chkAlert;
        private CheckBox chkSaveLog;
        private CheckBox chkGroup;
        private ListView lstHosts;
        private ColumnHeader colHost;
        private ColumnHeader colLast;
        private ColumnHeader colAvg;
        private ColumnHeader colLoss;
        private Button btnAddHost;
        private Button btnRemoveHost;
        private Button btnExport;
        private Button btnIncidents;
        private Button btnReport;
        private Button btnTimeline;
        private Button btnOpenLog;
        private Button btnImportProfiles;
        private Button btnExportProfiles;
        private Button btnNetworkDiagnosis;
        private Label lblProfile;
        private ComboBox cboProfile;
        private Button btnSaveProfile;
        private Button btnDeleteProfile;
        private CheckBox chkCompact;
        private Label lblState;
        private Label lblDiagnosis;
        private CheckBox chkCompare;
        private NumericUpDown numInterval;
        private NumericUpDown numTimeout;
        private NumericUpDown numSize;
        private Label lblSlow;
        private Label lblLoss;
        private Label lblMos;
        private NumericUpDown numMos;
        private ColumnHeader colMos;
        private NumericUpDown numSlow;
        private NumericUpDown numLoss;
        private Label lblDownAfter;
        private NumericUpDown numDownAfter;
    }
}
