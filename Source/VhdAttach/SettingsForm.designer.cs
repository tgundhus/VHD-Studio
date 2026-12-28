namespace VhdAttach {
    partial class SettingsForm {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing) {
            if (disposing && (components != null)) {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent() {
            this.components = new System.ComponentModel.Container();
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(SettingsForm));
            this.buttonCancel = new System.Windows.Forms.Button();
            this.buttonOk = new System.Windows.Forms.Button();
            this.erp = new System.Windows.Forms.ErrorProvider(this.components);
            this.groupContextMenu = new System.Windows.Forms.GroupBox();
            this.groupDefaultAction = new System.Windows.Forms.GroupBox();
            this.labelDefaultVhd = new System.Windows.Forms.Label();
            this.labelDefaultIso = new System.Windows.Forms.Label();
            this.comboDefaultVhd = new System.Windows.Forms.ComboBox();
            this.comboDefaultIso = new System.Windows.Forms.ComboBox();
            this.labelDefaultHint = new System.Windows.Forms.Label();
            this.labelVhdMenu = new System.Windows.Forms.Label();
            this.labelIsoMenu = new System.Windows.Forms.Label();
            this.checkVhdMaintain = new System.Windows.Forms.CheckBox();
            this.checkIsoOpen = new System.Windows.Forms.CheckBox();
            this.checkVhdOpen = new System.Windows.Forms.CheckBox();
            this.checkIsoDetach = new System.Windows.Forms.CheckBox();
            this.checkIsoAttachReadOnly = new System.Windows.Forms.CheckBox();
            this.checkVhdAttachReadOnly = new System.Windows.Forms.CheckBox();
            this.checkVhdDetachDrive = new System.Windows.Forms.CheckBox();
            this.checkVhdDetach = new System.Windows.Forms.CheckBox();
            this.checkVhdAttach = new System.Windows.Forms.CheckBox();
            this.groupAutoAttach = new System.Windows.Forms.GroupBox();
            this.toolVhdOrder = new System.Windows.Forms.ToolStrip();
            this.buttonMoveVhdUp = new System.Windows.Forms.ToolStripButton();
            this.buttonMoveVhdDown = new System.Windows.Forms.ToolStripButton();
            this.buttonVhdReadOnly = new System.Windows.Forms.ToolStripButton();
            this.buttonVhdRemove = new System.Windows.Forms.Button();
            this.buttonVhdAdd = new System.Windows.Forms.Button();
            this.buttonEditAutoAttach = new System.Windows.Forms.Button();
            this.buttonOpenElevated = new System.Windows.Forms.Button();
            this.buttonConfirmImage = new System.Windows.Forms.Button();
            this.listAutoAttach = new System.Windows.Forms.ListView();
            this.columnFileName = ((System.Windows.Forms.ColumnHeader)(new System.Windows.Forms.ColumnHeader()));
            this.columnIdentity = new System.Windows.Forms.ColumnHeader();
            this.columnLastStartup = new System.Windows.Forms.ColumnHeader();
            this.imagesAutoAttach = new System.Windows.Forms.ImageList(this.components);
            this.btnRepairExplorer = new System.Windows.Forms.Button();
            this.btnExplorerDiagnostics = new System.Windows.Forms.Button();
            ((System.ComponentModel.ISupportInitialize)(this.erp)).BeginInit();
            this.groupContextMenu.SuspendLayout();
            this.groupDefaultAction.SuspendLayout();
            this.groupAutoAttach.SuspendLayout();
            this.toolVhdOrder.SuspendLayout();
            this.SuspendLayout();
            // 
            // buttonCancel
            // 
            this.buttonCancel.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right)));
            this.buttonCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel;
            this.buttonCancel.Location = new System.Drawing.Point(548, 529);
            this.buttonCancel.Margin = new System.Windows.Forms.Padding(3, 15, 3, 3);
            this.buttonCancel.Name = "buttonCancel";
            this.buttonCancel.Size = new System.Drawing.Size(100, 28);
            this.buttonCancel.TabIndex = 6;
            this.buttonCancel.Text = "Cancel";
            this.buttonCancel.UseVisualStyleBackColor = true;
            // 
            // buttonOk
            // 
            this.buttonOk.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right)));
            this.buttonOk.DialogResult = System.Windows.Forms.DialogResult.OK;
            this.buttonOk.Location = new System.Drawing.Point(442, 529);
            this.buttonOk.Margin = new System.Windows.Forms.Padding(3, 15, 3, 3);
            this.buttonOk.Name = "buttonOk";
            this.buttonOk.Size = new System.Drawing.Size(100, 28);
            this.buttonOk.TabIndex = 5;
            this.buttonOk.Text = "OK";
            this.buttonOk.UseVisualStyleBackColor = true;
            this.buttonOk.Click += new System.EventHandler(this.buttonOk_Click);
            // 
            // erp
            // 
            this.erp.BlinkStyle = System.Windows.Forms.ErrorBlinkStyle.NeverBlink;
            this.erp.ContainerControl = this;
            this.erp.Icon = ((System.Drawing.Icon)(resources.GetObject("erp.Icon")));
            //
            // groupDefaultAction
            //
            this.groupDefaultAction.Controls.Add(this.labelDefaultVhd);
            this.groupDefaultAction.Controls.Add(this.labelDefaultIso);
            this.groupDefaultAction.Controls.Add(this.comboDefaultVhd);
            this.groupDefaultAction.Controls.Add(this.comboDefaultIso);
            this.groupDefaultAction.Controls.Add(this.labelDefaultHint);
            this.groupDefaultAction.Location = new System.Drawing.Point(12, 12);
            this.groupDefaultAction.Name = "groupDefaultAction";
            this.groupDefaultAction.Size = new System.Drawing.Size(636, 130);
            this.groupDefaultAction.TabIndex = 0;
            this.groupDefaultAction.TabStop = false;
            this.groupDefaultAction.Text = "Default Explorer action (double-click)";
            this.labelDefaultVhd.AutoSize = true;
            this.labelDefaultVhd.Location = new System.Drawing.Point(12, 30);
            this.labelDefaultVhd.Text = "&VHD / VHDX:";
            this.labelDefaultVhd.TabIndex = 0;
            this.comboDefaultVhd.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.comboDefaultVhd.Items.AddRange(new object[] { "Windows default", "Open in VHD Studio", "Attach", "Attach (read-only)", "Maintenance..." });
            this.comboDefaultVhd.Location = new System.Drawing.Point(180, 26);
            this.comboDefaultVhd.Name = "comboDefaultVhd";
            this.comboDefaultVhd.AccessibleName = "Default Explorer action for VHD and VHDX";
            this.comboDefaultVhd.Size = new System.Drawing.Size(438, 24);
            this.comboDefaultVhd.TabIndex = 1;
            this.comboDefaultVhd.SelectedIndexChanged += new System.EventHandler(this.DefaultActionChanged);
            this.labelDefaultIso.AutoSize = true;
            this.labelDefaultIso.Location = new System.Drawing.Point(12, 62);
            this.labelDefaultIso.Text = "&ISO:";
            this.labelDefaultIso.TabIndex = 2;
            this.comboDefaultIso.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.comboDefaultIso.Items.AddRange(new object[] { "Windows default", "Open in VHD Studio", "Attach (read-only)" });
            this.comboDefaultIso.Location = new System.Drawing.Point(180, 58);
            this.comboDefaultIso.Name = "comboDefaultIso";
            this.comboDefaultIso.AccessibleName = "Default Explorer action for ISO";
            this.comboDefaultIso.Size = new System.Drawing.Size(438, 24);
            this.comboDefaultIso.TabIndex = 3;
            this.comboDefaultIso.SelectedIndexChanged += new System.EventHandler(this.DefaultActionChanged);
            this.labelDefaultHint.Location = new System.Drawing.Point(12, 92);
            this.labelDefaultHint.Size = new System.Drawing.Size(606, 34);
            this.labelDefaultHint.Text = "Explorer changes apply to all users and require administrator approval.";
            // 
            // groupContextMenu
            // 
            this.groupContextMenu.Controls.Add(this.labelVhdMenu);
            this.groupContextMenu.Controls.Add(this.labelIsoMenu);
            this.groupContextMenu.Controls.Add(this.checkVhdMaintain);
            this.groupContextMenu.Controls.Add(this.checkIsoOpen);
            this.groupContextMenu.Controls.Add(this.checkVhdOpen);
            this.groupContextMenu.Controls.Add(this.checkIsoDetach);
            this.groupContextMenu.Controls.Add(this.checkIsoAttachReadOnly);
            this.groupContextMenu.Controls.Add(this.checkVhdAttachReadOnly);
            this.groupContextMenu.Controls.Add(this.checkVhdDetachDrive);
            this.groupContextMenu.Controls.Add(this.checkVhdDetach);
            this.groupContextMenu.Controls.Add(this.checkVhdAttach);
            this.groupContextMenu.Location = new System.Drawing.Point(12, 154);
            this.groupContextMenu.Name = "groupContextMenu";
            this.groupContextMenu.Size = new System.Drawing.Size(636, 136);
            this.groupContextMenu.TabIndex = 1;
            this.groupContextMenu.TabStop = false;
            this.groupContextMenu.Text = "Explorer context menu";
            this.labelVhdMenu.AutoSize = true;
            this.labelVhdMenu.Location = new System.Drawing.Point(6, 26);
            this.labelVhdMenu.Text = "VHD / VHDX";
            this.labelIsoMenu.AutoSize = true;
            this.labelIsoMenu.Location = new System.Drawing.Point(430, 26);
            this.labelIsoMenu.Text = "ISO";
            this.checkVhdMaintain.AutoSize = true;
            this.checkVhdMaintain.Location = new System.Drawing.Point(140, 104);
            this.checkVhdMaintain.Name = "checkVhdMaintain";
            this.checkVhdMaintain.Text = "Maintenance...";
            this.checkVhdMaintain.TabIndex = 4;
            this.checkVhdMaintain.UseVisualStyleBackColor = true;
            // 
            // checkIsoOpen
            // 
            this.checkIsoOpen.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left)));
            this.checkIsoOpen.AutoSize = true;
            this.checkIsoOpen.Location = new System.Drawing.Point(430, 50);
            this.checkIsoOpen.Margin = new System.Windows.Forms.Padding(3, 9, 3, 3);
            this.checkIsoOpen.Name = "checkIsoOpen";
            this.checkIsoOpen.Size = new System.Drawing.Size(102, 21);
            this.checkIsoOpen.TabIndex = 6;
            this.checkIsoOpen.Text = "Open in VHD Studio";
            this.checkIsoOpen.UseVisualStyleBackColor = true;
            // 
            // checkVhdOpen
            // 
            this.checkVhdOpen.AutoSize = true;
            this.checkVhdOpen.Location = new System.Drawing.Point(6, 50);
            this.checkVhdOpen.Margin = new System.Windows.Forms.Padding(3, 9, 3, 3);
            this.checkVhdOpen.Name = "checkVhdOpen";
            this.checkVhdOpen.Size = new System.Drawing.Size(65, 21);
            this.checkVhdOpen.TabIndex = 0;
            this.checkVhdOpen.Text = "Open in VHD Studio";
            this.checkVhdOpen.UseVisualStyleBackColor = true;
            // 
            // checkIsoDetach
            // 
            this.checkIsoDetach.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left)));
            this.checkIsoDetach.AutoSize = true;
            this.checkIsoDetach.Location = new System.Drawing.Point(430, 104);
            this.checkIsoDetach.Margin = new System.Windows.Forms.Padding(3, 2, 3, 2);
            this.checkIsoDetach.Name = "checkIsoDetach";
            this.checkIsoDetach.Size = new System.Drawing.Size(112, 21);
            this.checkIsoDetach.TabIndex = 8;
            this.checkIsoDetach.Text = "Detach";
            this.checkIsoDetach.UseVisualStyleBackColor = true;
            // 
            // checkIsoAttachReadOnly
            // 
            this.checkIsoAttachReadOnly.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left)));
            this.checkIsoAttachReadOnly.AutoSize = true;
            this.checkIsoAttachReadOnly.Location = new System.Drawing.Point(430, 77);
            this.checkIsoAttachReadOnly.Name = "checkIsoAttachReadOnly";
            this.checkIsoAttachReadOnly.Size = new System.Drawing.Size(107, 21);
            this.checkIsoAttachReadOnly.TabIndex = 7;
            this.checkIsoAttachReadOnly.Text = "Attach (read-only)";
            this.checkIsoAttachReadOnly.UseVisualStyleBackColor = true;
            // 
            // checkVhdAttachReadOnly
            // 
            this.checkVhdAttachReadOnly.AutoSize = true;
            this.checkVhdAttachReadOnly.Location = new System.Drawing.Point(140, 77);
            this.checkVhdAttachReadOnly.Margin = new System.Windows.Forms.Padding(3, 9, 3, 3);
            this.checkVhdAttachReadOnly.Name = "checkVhdAttachReadOnly";
            this.checkVhdAttachReadOnly.Size = new System.Drawing.Size(144, 21);
            this.checkVhdAttachReadOnly.TabIndex = 2;
            this.checkVhdAttachReadOnly.Text = "Attach (read-only)";
            this.checkVhdAttachReadOnly.UseVisualStyleBackColor = true;
            // 
            // checkVhdDetachDrive
            // 
            this.checkVhdDetachDrive.AutoSize = true;
            this.checkVhdDetachDrive.Location = new System.Drawing.Point(290, 104);
            this.checkVhdDetachDrive.Name = "checkVhdDetachDrive";
            this.checkVhdDetachDrive.Size = new System.Drawing.Size(110, 21);
            this.checkVhdDetachDrive.TabIndex = 5;
            this.checkVhdDetachDrive.Text = "Detach drive";
            this.checkVhdDetachDrive.UseVisualStyleBackColor = true;
            // 
            // checkVhdDetach
            // 
            this.checkVhdDetach.AutoSize = true;
            this.checkVhdDetach.Location = new System.Drawing.Point(6, 104);
            this.checkVhdDetach.Name = "checkVhdDetach";
            this.checkVhdDetach.Size = new System.Drawing.Size(75, 21);
            this.checkVhdDetach.TabIndex = 3;
            this.checkVhdDetach.Text = "Detach";
            this.checkVhdDetach.UseVisualStyleBackColor = true;
            // 
            // checkVhdAttach
            // 
            this.checkVhdAttach.AutoSize = true;
            this.checkVhdAttach.Location = new System.Drawing.Point(6, 77);
            this.checkVhdAttach.Name = "checkVhdAttach";
            this.checkVhdAttach.Size = new System.Drawing.Size(70, 21);
            this.checkVhdAttach.TabIndex = 1;
            this.checkVhdAttach.Text = "Attach";
            this.checkVhdAttach.UseVisualStyleBackColor = true;
            // 
            // groupAutoAttach
            // 
            this.groupAutoAttach.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom) 
            | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.groupAutoAttach.Controls.Add(this.toolVhdOrder);
            this.groupAutoAttach.Controls.Add(this.buttonVhdRemove);
            this.groupAutoAttach.Controls.Add(this.buttonVhdAdd);
            this.groupAutoAttach.Controls.Add(this.buttonEditAutoAttach);
            this.groupAutoAttach.Controls.Add(this.buttonOpenElevated);
            this.groupAutoAttach.Controls.Add(this.buttonConfirmImage);
            this.groupAutoAttach.Controls.Add(this.listAutoAttach);
            this.groupAutoAttach.Location = new System.Drawing.Point(12, 302);
            this.groupAutoAttach.Margin = new System.Windows.Forms.Padding(3, 9, 3, 3);
            this.groupAutoAttach.Name = "groupAutoAttach";
            this.groupAutoAttach.Size = new System.Drawing.Size(636, 215);
            this.groupAutoAttach.TabIndex = 2;
            this.groupAutoAttach.TabStop = false;
            this.groupAutoAttach.Text = "Auto-mount at startup";
            // 
            // toolVhdOrder
            // 
            this.toolVhdOrder.AllowMerge = false;
            this.toolVhdOrder.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.toolVhdOrder.AutoSize = false;
            this.toolVhdOrder.CanOverflow = false;
            this.toolVhdOrder.Dock = System.Windows.Forms.DockStyle.None;
            this.toolVhdOrder.GripStyle = System.Windows.Forms.ToolStripGripStyle.Hidden;
            this.toolVhdOrder.Items.AddRange(new System.Windows.Forms.ToolStripItem[] {
            this.buttonMoveVhdUp,
            this.buttonMoveVhdDown,
            this.buttonVhdReadOnly});
            this.toolVhdOrder.LayoutStyle = System.Windows.Forms.ToolStripLayoutStyle.Flow;
            this.toolVhdOrder.Location = new System.Drawing.Point(374, 27);
            this.toolVhdOrder.Name = "toolVhdOrder";
            this.toolVhdOrder.RenderMode = System.Windows.Forms.ToolStripRenderMode.System;
            this.toolVhdOrder.Size = new System.Drawing.Size(32, 148);
            this.toolVhdOrder.TabIndex = 1;
            // 
            // buttonMoveVhdUp
            // 
            this.buttonMoveVhdUp.DisplayStyle = System.Windows.Forms.ToolStripItemDisplayStyle.Image;
            this.buttonMoveVhdUp.Enabled = false;
            this.buttonMoveVhdUp.Image = global::VhdAttach.Properties.Resources.buttonMoveVhdUp_16;
            this.buttonMoveVhdUp.ImageTransparentColor = System.Drawing.Color.Magenta;
            this.buttonMoveVhdUp.Name = "buttonMoveVhdUp";
            this.buttonMoveVhdUp.Size = new System.Drawing.Size(23, 20);
            this.buttonMoveVhdUp.Text = "Move Up";
            this.buttonMoveVhdUp.ToolTipText = "Move up (Alt+Up)";
            this.buttonMoveVhdUp.Click += new System.EventHandler(this.buttonMoveVhdUp_Click);
            // 
            // buttonMoveVhdDown
            // 
            this.buttonMoveVhdDown.DisplayStyle = System.Windows.Forms.ToolStripItemDisplayStyle.Image;
            this.buttonMoveVhdDown.Enabled = false;
            this.buttonMoveVhdDown.Image = global::VhdAttach.Properties.Resources.buttonMoveVhdDown_16;
            this.buttonMoveVhdDown.ImageTransparentColor = System.Drawing.Color.Magenta;
            this.buttonMoveVhdDown.Name = "buttonMoveVhdDown";
            this.buttonMoveVhdDown.RightToLeftAutoMirrorImage = true;
            this.buttonMoveVhdDown.Size = new System.Drawing.Size(23, 20);
            this.buttonMoveVhdDown.Text = "Move down";
            this.buttonMoveVhdDown.ToolTipText = "Move down (Alt+Down)";
            this.buttonMoveVhdDown.Click += new System.EventHandler(this.buttonMoveVhdDown_Click);
            // 
            // buttonVhdReadOnly
            // 
            this.buttonVhdReadOnly.CheckOnClick = true;
            this.buttonVhdReadOnly.Enabled = false;
            this.buttonVhdReadOnly.DisplayStyle = System.Windows.Forms.ToolStripItemDisplayStyle.Image;
            this.buttonVhdReadOnly.Image = global::VhdAttach.Properties.Resources.buttonVhdReadOnly_16;
            this.buttonVhdReadOnly.ImageTransparentColor = System.Drawing.Color.Magenta;
            this.buttonVhdReadOnly.Margin = new System.Windows.Forms.Padding(0, 8, 0, 2);
            this.buttonVhdReadOnly.Name = "buttonVhdReadOnly";
            this.buttonVhdReadOnly.Size = new System.Drawing.Size(23, 20);
            this.buttonVhdReadOnly.Text = "Read-only";
            this.buttonVhdReadOnly.Click += new System.EventHandler(this.buttonVhdReadOnly_Click);
            // 
            // buttonVhdRemove
            // 
            this.buttonVhdRemove.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left)));
            this.buttonVhdRemove.Enabled = false;
            this.buttonVhdRemove.Location = new System.Drawing.Point(92, 181);
            this.buttonVhdRemove.Name = "buttonVhdRemove";
            this.buttonVhdRemove.Size = new System.Drawing.Size(86, 28);
            this.buttonVhdRemove.TabIndex = 3;
            this.buttonVhdRemove.Text = "&Remove";
            this.buttonVhdRemove.UseVisualStyleBackColor = true;
            this.buttonVhdRemove.Click += new System.EventHandler(this.buttonVhdRemove_Click);
            // 
            // buttonVhdAdd
            // 
            this.buttonVhdAdd.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left)));
            this.buttonVhdAdd.Location = new System.Drawing.Point(6, 181);
            this.buttonVhdAdd.Name = "buttonVhdAdd";
            this.buttonVhdAdd.Size = new System.Drawing.Size(80, 28);
            this.buttonVhdAdd.TabIndex = 2;
            this.buttonVhdAdd.Text = "&Add";
            this.buttonVhdAdd.UseVisualStyleBackColor = true;
            this.buttonVhdAdd.Click += new System.EventHandler(this.buttonVhdAdd_Click);
            //
            // buttonEditAutoAttach
            //
            this.buttonEditAutoAttach.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            this.buttonEditAutoAttach.Enabled = false;
            this.buttonEditAutoAttach.Location = new System.Drawing.Point(184, 181);
            this.buttonEditAutoAttach.Name = "buttonEditAutoAttach";
            this.buttonEditAutoAttach.Size = new System.Drawing.Size(94, 28);
            this.buttonEditAutoAttach.TabIndex = 4;
            this.buttonEditAutoAttach.Text = "Ed&it…";
            this.buttonEditAutoAttach.UseVisualStyleBackColor = true;
            this.buttonEditAutoAttach.Click += new System.EventHandler(this.EditAutoAttach);
            //
            // buttonConfirmImage
            //
            this.buttonConfirmImage.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            this.buttonConfirmImage.Enabled = false;
            this.buttonConfirmImage.Location = new System.Drawing.Point(284, 181);
            this.buttonConfirmImage.Name = "buttonConfirmImage";
            this.buttonConfirmImage.Size = new System.Drawing.Size(146, 28);
            this.buttonConfirmImage.TabIndex = 5;
            this.buttonConfirmImage.Text = "&Confirm image…";
            this.buttonConfirmImage.UseVisualStyleBackColor = true;
            this.buttonConfirmImage.Click += new System.EventHandler(this.buttonConfirmImage_Click);
            //
            // buttonOpenElevated
            //
            this.buttonOpenElevated.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right;
            this.buttonOpenElevated.Location = new System.Drawing.Point(436, 181);
            this.buttonOpenElevated.Name = "buttonOpenElevated";
            this.buttonOpenElevated.Size = new System.Drawing.Size(194, 28);
            this.buttonOpenElevated.TabIndex = 6;
            this.buttonOpenElevated.Text = "Run as administrator…";
            this.buttonOpenElevated.UseVisualStyleBackColor = true;
            this.buttonOpenElevated.Click += new System.EventHandler(this.OpenElevatedOptions);
            // 
            // listAutoAttach
            // 
            this.listAutoAttach.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom) 
            | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.listAutoAttach.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] {
            this.columnFileName,
            this.columnIdentity,
            this.columnLastStartup});
            this.listAutoAttach.FullRowSelect = true;
            this.listAutoAttach.GridLines = true;
            this.listAutoAttach.HeaderStyle = System.Windows.Forms.ColumnHeaderStyle.Nonclickable;
            this.listAutoAttach.HideSelection = false;
            this.listAutoAttach.Location = new System.Drawing.Point(6, 27);
            this.listAutoAttach.Margin = new System.Windows.Forms.Padding(3, 9, 3, 3);
            this.listAutoAttach.MultiSelect = false;
            this.listAutoAttach.Name = "listAutoAttach";
            this.listAutoAttach.ShowItemToolTips = true;
            this.listAutoAttach.Size = new System.Drawing.Size(365, 148);
            this.listAutoAttach.SmallImageList = this.imagesAutoAttach;
            this.listAutoAttach.TabIndex = 0;
            this.listAutoAttach.UseCompatibleStateImageBehavior = false;
            this.listAutoAttach.View = System.Windows.Forms.View.Details;
            this.listAutoAttach.SelectedIndexChanged += new System.EventHandler(this.listAutoAttach_SelectedIndexChanged);
            this.listAutoAttach.ItemActivate += new System.EventHandler(this.EditAutoAttach);
            this.listAutoAttach.PreviewKeyDown += new System.Windows.Forms.PreviewKeyDownEventHandler(this.listAutoAttach_PreviewKeyDown);
            // 
            // columnFileName
            // 
            this.columnFileName.Text = "File name";
            this.columnFileName.Width = 200;
            this.columnIdentity.Text = "Image identity";
            this.columnIdentity.Width = 235;
            this.columnLastStartup.Text = "Last startup";
            this.columnLastStartup.Width = 160;
            // 
            // imagesAutoAttach
            // 
            this.imagesAutoAttach.ColorDepth = System.Windows.Forms.ColorDepth.Depth8Bit;
            this.imagesAutoAttach.ImageSize = new System.Drawing.Size(16, 16);
            this.imagesAutoAttach.TransparentColor = System.Drawing.Color.Transparent;
            //
            // btnRepairExplorer
            //
            this.btnRepairExplorer.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left)));
            this.btnRepairExplorer.Location = new System.Drawing.Point(210, 529);
            this.btnRepairExplorer.Margin = new System.Windows.Forms.Padding(3, 15, 3, 3);
            this.btnRepairExplorer.Name = "btnRepairExplorer";
            this.btnRepairExplorer.Size = new System.Drawing.Size(218, 28);
            this.btnRepairExplorer.TabIndex = 4;
            this.btnRepairExplorer.Text = "Repair &Explorer integration";
            this.btnRepairExplorer.UseVisualStyleBackColor = true;
            this.btnRepairExplorer.Click += new System.EventHandler(this.btnRepairExplorer_Click);
            //
            // btnExplorerDiagnostics
            //
            this.btnExplorerDiagnostics.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            this.btnExplorerDiagnostics.Location = new System.Drawing.Point(12, 529);
            this.btnExplorerDiagnostics.Name = "btnExplorerDiagnostics";
            this.btnExplorerDiagnostics.Size = new System.Drawing.Size(192, 28);
            this.btnExplorerDiagnostics.TabIndex = 3;
            this.btnExplorerDiagnostics.Text = "Explorer &diagnostics…";
            this.btnExplorerDiagnostics.UseVisualStyleBackColor = true;
            this.btnExplorerDiagnostics.Click += new System.EventHandler(this.btnExplorerDiagnostics_Click);
            // 
            // SettingsForm
            // 
            this.AcceptButton = this.buttonOk;
            this.AutoScaleDimensions = new System.Drawing.SizeF(8F, 16F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.CancelButton = this.buttonCancel;
            this.ClientSize = new System.Drawing.Size(660, 569);
            this.Controls.Add(this.groupDefaultAction);
            this.Controls.Add(this.btnExplorerDiagnostics);
            this.Controls.Add(this.btnRepairExplorer);
            this.Controls.Add(this.groupAutoAttach);
            this.Controls.Add(this.groupContextMenu);
            this.Controls.Add(this.buttonCancel);
            this.Controls.Add(this.buttonOk);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog;
            this.Margin = new System.Windows.Forms.Padding(3, 2, 3, 2);
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "SettingsForm";
            this.ShowIcon = false;
            this.ShowInTaskbar = false;
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterParent;
            this.Text = "Options";
            this.Load += new System.EventHandler(this.SettingsForm_Load);
            this.Resize += new System.EventHandler(this.SettingsForm_Resize);
            ((System.ComponentModel.ISupportInitialize)(this.erp)).EndInit();
            this.groupContextMenu.ResumeLayout(false);
            this.groupContextMenu.PerformLayout();
            this.groupDefaultAction.ResumeLayout(false);
            this.groupDefaultAction.PerformLayout();
            this.groupAutoAttach.ResumeLayout(false);
            this.toolVhdOrder.ResumeLayout(false);
            this.toolVhdOrder.PerformLayout();
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.Button buttonCancel;
        private System.Windows.Forms.Button buttonOk;
        private System.Windows.Forms.ErrorProvider erp;
        private System.Windows.Forms.GroupBox groupContextMenu;
        private System.Windows.Forms.GroupBox groupDefaultAction;
        private System.Windows.Forms.Label labelDefaultVhd;
        private System.Windows.Forms.Label labelDefaultIso;
        private System.Windows.Forms.ComboBox comboDefaultVhd;
        private System.Windows.Forms.ComboBox comboDefaultIso;
        private System.Windows.Forms.Label labelDefaultHint;
        private System.Windows.Forms.Label labelVhdMenu;
        private System.Windows.Forms.Label labelIsoMenu;
        private System.Windows.Forms.CheckBox checkVhdMaintain;
        private System.Windows.Forms.CheckBox checkVhdDetachDrive;
        private System.Windows.Forms.CheckBox checkVhdDetach;
        private System.Windows.Forms.CheckBox checkVhdAttach;
        private System.Windows.Forms.GroupBox groupAutoAttach;
        private System.Windows.Forms.Button buttonVhdRemove;
        private System.Windows.Forms.Button buttonVhdAdd;
        private System.Windows.Forms.Button buttonEditAutoAttach;
        private System.Windows.Forms.Button buttonOpenElevated;
        private System.Windows.Forms.Button buttonConfirmImage;
        private System.Windows.Forms.ListView listAutoAttach;
        private System.Windows.Forms.ColumnHeader columnFileName;
        private System.Windows.Forms.ColumnHeader columnIdentity;
        private System.Windows.Forms.ColumnHeader columnLastStartup;
        private System.Windows.Forms.ToolStrip toolVhdOrder;
        private System.Windows.Forms.ToolStripButton buttonMoveVhdUp;
        private System.Windows.Forms.ToolStripButton buttonMoveVhdDown;
        private System.Windows.Forms.ImageList imagesAutoAttach;
        private System.Windows.Forms.CheckBox checkVhdAttachReadOnly;
        private System.Windows.Forms.Button btnRepairExplorer;
        private System.Windows.Forms.Button btnExplorerDiagnostics;
        private System.Windows.Forms.ToolStripButton buttonVhdReadOnly;
        private System.Windows.Forms.CheckBox checkIsoDetach;
        private System.Windows.Forms.CheckBox checkIsoAttachReadOnly;
        private System.Windows.Forms.CheckBox checkVhdOpen;
        private System.Windows.Forms.CheckBox checkIsoOpen;
    }
}
