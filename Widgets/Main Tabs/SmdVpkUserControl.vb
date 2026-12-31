Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Globalization
Imports System.IO
Imports System.Reflection
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Web.Script.Serialization
Imports System.Windows.Forms

' VPK viewer for the original Crowbar-style SMD Tools window.
' The VPK parser is the embedded ValvePak helper (NDJSON over stdio).
Public Class SmdVpkUserControl
	Inherits SmdToolBase

	Private Class VpkEntryData
		Public Path As String = ""
		Public Name As String = ""
		Public Kind As String = ""
		Public Size As Long
		Public Stored As Long
		Public Crc32 As String = ""
		Public Archive As Integer
		Public Offset As Long
	End Class

	Private Class VpkFolderData
		Public Name As String = ""
		Public FullPath As String = ""
		Public ReadOnly ChildFolders As New Dictionary(Of String, VpkFolderData)(StringComparer.OrdinalIgnoreCase)
		Public ReadOnly Files As New List(Of VpkEntryData)()
		Public TotalSize As Long
		Public TotalCount As Integer
	End Class

	Private Class AnimationSoundEventData
		Public StartFrame As Double
		Public DurationFrames As Double
		Public Name As String = ""
		Public Relevance As String = ""
		Public Files As New List(Of String)()
	End Class

	Private Const ImgFolder As Integer = 0
	Private Const ImgRoot As Integer = 1
	Private Const ImgGeneric As Integer = 2
	Private Const ImgText As Integer = 3
	Private Const ImgImage As Integer = 4
	Private Const ImgScript As Integer = 5
	Private Const ImgArchive As Integer = 6

	Private txtVpk As TextBox
	Private lblInfo As Label
	Private txtSearch As TextBox
	Private btnClearSearch As Button
	Private btnBack As Button
	Private btnForward As Button
	Private btnUp As Button
	Private splitMain As SplitContainer
	Private treeDirs As TreeView
	Private listFiles As ListView
	Private icons As ImageList
	Private btnExtractSel As Button
	Private btnExtractAll As Button
	Private btnVerify As Button
	Private btnPreview As Button
	Private btnSaveAs As Button
	Private btnAdvanced As Button
	Private btnDecompile As Button
	Private chkAnimationAudio As CheckBox
	Private fileMenu As ContextMenuStrip
	Private treeMenu As ContextMenuStrip
	Private sortCol As Integer = 0
	Private sortAsc As Boolean = True

	Private ReadOnly _js As New JavaScriptSerializer()
	Private ReadOnly _entries As New List(Of VpkEntryData)()
	Private ReadOnly _foldersByPath As New Dictionary(Of String, VpkFolderData)(StringComparer.OrdinalIgnoreCase)
	Private ReadOnly _folderNodes As New Dictionary(Of String, TreeNode)(StringComparer.OrdinalIgnoreCase)
	Private ReadOnly _backStack As New List(Of String)()
	Private ReadOnly _forwardStack As New List(Of String)()
	Private _rootFolder As VpkFolderData
	Private _meta As Dictionary(Of String, Object)
	Private _vpkPath As String = ""
	Private _sourceVpkPath As String = ""
	Private _isVpkMod As Boolean
	Private _currentDir As String = ""
	Private _loaded As Boolean
	Private _buildingTree As Boolean
	Private _syncingTree As Boolean
	Private _loading As Boolean
	Private _suppressSearch As Boolean
	Private _showingSearch As Boolean

	Public Sub New()
		MyBase.New()
		BuildUi()
	End Sub

	Private Shared Function MakeFolderBitmap(ByVal root As Boolean) As Bitmap
		Dim bmp As New Bitmap(16, 16, Drawing.Imaging.PixelFormat.Format32bppArgb)
		Using g As Graphics = Graphics.FromImage(bmp)
			g.SmoothingMode = SmoothingMode.AntiAlias
			g.Clear(Color.Transparent)
			Using br As New SolidBrush(Color.FromArgb(247, 205, 92))
				g.FillRectangle(br, 1, 3, 6, 3)
				g.FillRectangle(br, 2, 5, 12, 9)
			End Using
			Using pen As New Pen(Color.FromArgb(190, 146, 48))
				g.DrawRectangle(pen, 2, 5, 12, 9)
				g.DrawLine(pen, 1, 3, 6, 3)
			End Using
			Using br As New SolidBrush(Color.FromArgb(255, 232, 151))
				g.FillRectangle(br, 3, 6, 10, 2)
			End Using
			If root Then
				Using pen As New Pen(Color.FromArgb(74, 132, 181))
					g.DrawLine(pen, 5, 10, 11, 10)
					g.DrawLine(pen, 5, 12, 11, 12)
				End Using
			End If
		End Using
		Return bmp
	End Function

	Private Shared Function MakeFileBitmap(ByVal accent As Color) As Bitmap
		Dim bmp As New Bitmap(16, 16, Drawing.Imaging.PixelFormat.Format32bppArgb)
		Using g As Graphics = Graphics.FromImage(bmp)
			g.SmoothingMode = SmoothingMode.AntiAlias
			g.Clear(Color.Transparent)
			Using br As New SolidBrush(Color.White)
				Dim pts As Point() = {New Point(3, 1), New Point(10, 1), New Point(13, 4), New Point(13, 15), New Point(3, 15)}
				g.FillPolygon(br, pts)
			End Using
			Using pen As New Pen(Color.FromArgb(112, 128, 144))
				Dim pts As Point() = {New Point(3, 1), New Point(10, 1), New Point(13, 4), New Point(13, 15), New Point(3, 15)}
				g.DrawPolygon(pen, pts)
				g.DrawLine(pen, 10, 1, 10, 4)
				g.DrawLine(pen, 10, 4, 13, 4)
			End Using
			Using br As New SolidBrush(accent)
				g.FillRectangle(br, 5, 7, 6, 2)
				g.FillRectangle(br, 5, 11, 5, 1)
			End Using
		End Using
		Return bmp
	End Function

	Private Sub BuildUi()
		Me.SuspendLayout()

		icons = New ImageList()
		icons.ColorDepth = ColorDepth.Depth32Bit
		icons.ImageSize = New Size(16, 16)
		icons.Images.Add(MakeFolderBitmap(False))
		icons.Images.Add(MakeFolderBitmap(True))
		icons.Images.Add(MakeFileBitmap(Color.FromArgb(105, 139, 173)))
		icons.Images.Add(MakeFileBitmap(Color.FromArgb(63, 144, 202)))
		icons.Images.Add(MakeFileBitmap(Color.FromArgb(224, 142, 54)))
		icons.Images.Add(MakeFileBitmap(Color.FromArgb(74, 163, 107)))
		icons.Images.Add(MakeFileBitmap(Color.FromArgb(155, 106, 184)))

		' File selection.
		Dim gFile As GroupBox = AddGroup(Me, "VPK 文件", 12, 12, 760, 58)
		AddLabel(gFile, "VPK 文件：", 14, 26)
		txtVpk = New TextBox()
		txtVpk.Location = New Point(132, 23)
		txtVpk.Size = New Size(290, 22)
		txtVpk.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
		AddHandler txtVpk.KeyDown, AddressOf OnVpkKeyDown
		gFile.Controls.Add(txtVpk)

		chkAnimationAudio = New CheckBox()
		chkAnimationAudio.Text = "同时导出动作音频"
		chkAnimationAudio.AutoSize = False
		chkAnimationAudio.Location = New Point(432, 25)
		chkAnimationAudio.Size = New Size(188, 20)
		chkAnimationAudio.Anchor = AnchorStyles.Top Or AnchorStyles.Right
		chkAnimationAudio.UseVisualStyleBackColor = True
		chkAnimationAudio.Enabled = False
		gFile.Controls.Add(chkAnimationAudio)

		Dim btnBrowse As New Button()
		btnBrowse.Text = "浏览..."
		btnBrowse.Location = New Point(636, 22)
		btnBrowse.Size = New Size(64, 23)
		btnBrowse.Anchor = AnchorStyles.Top Or AnchorStyles.Right
		btnBrowse.UseVisualStyleBackColor = True
		AddHandler btnBrowse.Click, AddressOf OnBrowseVpk
		gFile.Controls.Add(btnBrowse)

		Dim btnOpen As New Button()
		btnOpen.Text = "打开"
		btnOpen.Location = New Point(706, 22)
		btnOpen.Size = New Size(43, 23)
		btnOpen.Anchor = AnchorStyles.Top Or AnchorStyles.Right
		btnOpen.UseVisualStyleBackColor = True
		AddHandler btnOpen.Click, AddressOf OnOpenVpk
		gFile.Controls.Add(btnOpen)

		' Package summary.
		lblInfo = New Label()
		lblInfo.AutoSize = False
		lblInfo.Location = New Point(16, 78)
		lblInfo.Size = New Size(752, 18)
		lblInfo.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
		lblInfo.AutoEllipsis = True
		lblInfo.Text = "尚未打开 VPK 文件。"
		Me.Controls.Add(lblInfo)

		' Navigation and search toolbar, aligned to the left edge of the split view.
		btnBack = New Button()
		btnBack.Text = "后退"
		btnBack.Location = New Point(12, 99)
		btnBack.Size = New Size(52, 24)
		btnBack.UseVisualStyleBackColor = True
		btnBack.Enabled = False
		AddHandler btnBack.Click, AddressOf OnBack
		Me.Controls.Add(btnBack)

		btnForward = New Button()
		btnForward.Text = "前进"
		btnForward.Location = New Point(69, 99)
		btnForward.Size = New Size(52, 24)
		btnForward.UseVisualStyleBackColor = True
		btnForward.Enabled = False
		AddHandler btnForward.Click, AddressOf OnForward
		Me.Controls.Add(btnForward)

		btnUp = New Button()
		btnUp.Text = "上级"
		btnUp.Location = New Point(126, 99)
		btnUp.Size = New Size(52, 24)
		btnUp.UseVisualStyleBackColor = True
		btnUp.Enabled = False
		AddHandler btnUp.Click, AddressOf OnGoUp
		Me.Controls.Add(btnUp)

		Dim lblSearch As New Label()
		lblSearch.Text = "搜索："
		lblSearch.AutoSize = True
		lblSearch.Location = New Point(190, 104)
		Me.Controls.Add(lblSearch)

		txtSearch = New TextBox()
		txtSearch.Location = New Point(228, 100)
		txtSearch.Size = New Size(472, 22)
		txtSearch.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
		txtSearch.Enabled = False
		AddHandler txtSearch.TextChanged, AddressOf OnSearchChanged
		Me.Controls.Add(txtSearch)

		btnClearSearch = New Button()
		btnClearSearch.Text = "清除"
		btnClearSearch.Location = New Point(706, 99)
		btnClearSearch.Size = New Size(66, 24)
		btnClearSearch.Anchor = AnchorStyles.Top Or AnchorStyles.Right
		btnClearSearch.UseVisualStyleBackColor = True
		btnClearSearch.Enabled = False
		AddHandler btnClearSearch.Click, AddressOf OnClearSearch
		Me.Controls.Add(btnClearSearch)

		' Directory tree and folder contents.
		splitMain = New SplitContainer()
		splitMain.Location = New Point(12, 132)
		splitMain.Size = New Size(760, 300)
		splitMain.Anchor = AnchorStyles.Top Or AnchorStyles.Bottom Or AnchorStyles.Left Or AnchorStyles.Right
		splitMain.SplitterWidth = 5
		splitMain.FixedPanel = FixedPanel.Panel1
		splitMain.Panel1MinSize = 150
		splitMain.Panel2MinSize = 320
		splitMain.SplitterDistance = 230
		AddHandler splitMain.SplitterMoved, AddressOf OnSplitterMoved
		Me.Controls.Add(splitMain)

		treeDirs = New TreeView()
		treeDirs.Dock = DockStyle.Fill
		treeDirs.BorderStyle = BorderStyle.FixedSingle
		treeDirs.HideSelection = False
		treeDirs.ShowLines = True
		treeDirs.ShowPlusMinus = True
		treeDirs.ShowRootLines = True
		treeDirs.FullRowSelect = True
		treeDirs.LabelEdit = False
		treeDirs.ShowNodeToolTips = True
		treeDirs.PathSeparator = "/"
		treeDirs.ImageList = icons
		treeDirs.ImageIndex = ImgRoot
		treeDirs.SelectedImageIndex = ImgRoot
		AddHandler treeDirs.AfterSelect, AddressOf OnTreeAfterSelect
		AddHandler treeDirs.NodeMouseClick, AddressOf OnTreeNodeMouseClick
		AddHandler treeDirs.NodeMouseDoubleClick, AddressOf OnTreeNodeDoubleClick
		splitMain.Panel1.Controls.Add(treeDirs)

		listFiles = New ListView()
		listFiles.Dock = DockStyle.Fill
		listFiles.BorderStyle = BorderStyle.FixedSingle
		listFiles.View = View.Details
		listFiles.FullRowSelect = True
		listFiles.HideSelection = False
		listFiles.MultiSelect = True
		listFiles.GridLines = False
		listFiles.ShowItemToolTips = True
		listFiles.SmallImageList = icons
		listFiles.Columns.Add("Name", 170, HorizontalAlignment.Left)
		listFiles.Columns.Add("Size (bytes)", 96, HorizontalAlignment.Right)
		listFiles.Columns.Add("Count", 58, HorizontalAlignment.Right)
		listFiles.Columns.Add("Type", 96, HorizontalAlignment.Left)
		listFiles.Columns.Add("Extensions", 96, HorizontalAlignment.Left)
		listFiles.Columns.Add("Archive", 58, HorizontalAlignment.Left)
		AddHandler listFiles.ItemActivate, AddressOf OnFileActivate
		AddHandler listFiles.SelectedIndexChanged, AddressOf OnSelectionChanged
		AddHandler listFiles.ColumnClick, AddressOf OnColumnClick
		AddHandler listFiles.MouseDown, AddressOf OnListMouseDown
		AddHandler listFiles.Resize, AddressOf OnListResize
		splitMain.Panel2.Controls.Add(listFiles)
		AdjustColumnWidths()

		' File and folder context menus.
		fileMenu = New ContextMenuStrip()
		fileMenu.Items.Add("内置预览", Nothing, AddressOf OnPreviewSelected)
		fileMenu.Items.Add("反编译 / 导出 Source 2 资源...", Nothing, AddressOf OnDecompileSelected)
		fileMenu.Items.Add("用系统程序打开", Nothing, AddressOf OnOpenAdvancedViewer)
		fileMenu.Items.Add("另存为...", Nothing, AddressOf OnSaveSelectedAs)
		fileMenu.Items.Add("-")
		fileMenu.Items.Add("提取选中...", Nothing, AddressOf OnExtractSelected)
		fileMenu.Items.Add("复制 VPK 内路径", Nothing, AddressOf OnCopyPath)
		fileMenu.Items.Add("复制 CRC32", Nothing, AddressOf OnCopyCrc)
		fileMenu.Items.Add("属性", Nothing, AddressOf OnFileProperties)
		listFiles.ContextMenuStrip = fileMenu

		treeMenu = New ContextMenuStrip()
		treeMenu.Items.Add("提取此文件夹...", Nothing, AddressOf OnTreeExtractFolder)
		treeMenu.Items.Add("复制文件夹路径", Nothing, AddressOf OnTreeCopyPath)
		treeMenu.Items.Add("-")
		treeMenu.Items.Add("展开全部", Nothing, AddressOf OnTreeExpandAll)
		treeMenu.Items.Add("折叠全部", Nothing, AddressOf OnTreeCollapseAll)
		treeMenu.Items.Add("刷新", Nothing, AddressOf OnTreeRefresh)
		treeDirs.ContextMenuStrip = treeMenu

		' Action buttons.
		btnExtractSel = New Button()
		btnExtractSel.Text = "提取选中..."
		btnExtractSel.Location = New Point(12, 444)
		btnExtractSel.Size = New Size(100, 26)
		btnExtractSel.Anchor = AnchorStyles.Bottom Or AnchorStyles.Left
		btnExtractSel.UseVisualStyleBackColor = True
		btnExtractSel.Enabled = False
		AddHandler btnExtractSel.Click, AddressOf OnExtractSelected
		Me.Controls.Add(btnExtractSel)

		btnExtractAll = New Button()
		btnExtractAll.Text = "全部提取..."
		btnExtractAll.Location = New Point(120, 444)
		btnExtractAll.Size = New Size(100, 26)
		btnExtractAll.Anchor = AnchorStyles.Bottom Or AnchorStyles.Left
		btnExtractAll.UseVisualStyleBackColor = True
		btnExtractAll.Enabled = False
		AddHandler btnExtractAll.Click, AddressOf OnExtractAll
		Me.Controls.Add(btnExtractAll)

		btnVerify = New Button()
		btnVerify.Text = "校验 VPK"
		btnVerify.Location = New Point(228, 444)
		btnVerify.Size = New Size(100, 26)
		btnVerify.Anchor = AnchorStyles.Bottom Or AnchorStyles.Left
		btnVerify.UseVisualStyleBackColor = True
		btnVerify.Enabled = False
		AddHandler btnVerify.Click, AddressOf OnVerifyVpk
		Me.Controls.Add(btnVerify)

		btnPreview = New Button()
		btnPreview.Text = "内置预览"
		btnPreview.Location = New Point(336, 444)
		btnPreview.Size = New Size(100, 26)
		btnPreview.Anchor = AnchorStyles.Bottom Or AnchorStyles.Left
		btnPreview.UseVisualStyleBackColor = True
		btnPreview.Enabled = False
		AddHandler btnPreview.Click, AddressOf OnPreviewSelected
		Me.Controls.Add(btnPreview)

		btnSaveAs = New Button()
		btnSaveAs.Text = "另存为..."
		btnSaveAs.Location = New Point(444, 444)
		btnSaveAs.Size = New Size(100, 26)
		btnSaveAs.Anchor = AnchorStyles.Bottom Or AnchorStyles.Left
		btnSaveAs.UseVisualStyleBackColor = True
		btnSaveAs.Enabled = False
		AddHandler btnSaveAs.Click, AddressOf OnSaveSelectedAs
		Me.Controls.Add(btnSaveAs)

		btnAdvanced = New Button()
		btnAdvanced.Text = "用系统程序打开"
		btnAdvanced.Location = New Point(552, 444)
		btnAdvanced.Size = New Size(120, 26)
		btnAdvanced.Anchor = AnchorStyles.Bottom Or AnchorStyles.Left
		btnAdvanced.UseVisualStyleBackColor = True
		btnAdvanced.Enabled = False
		AddHandler btnAdvanced.Click, AddressOf OnOpenAdvancedViewer
		Me.Controls.Add(btnAdvanced)

		btnDecompile = New Button()
		btnDecompile.Text = "反编译..."
		btnDecompile.Location = New Point(684, 444)
		btnDecompile.Size = New Size(108, 26)
		btnDecompile.Anchor = AnchorStyles.Bottom Or AnchorStyles.Left
		btnDecompile.UseVisualStyleBackColor = True
		btnDecompile.Enabled = False
		AddHandler btnDecompile.Click, AddressOf OnDecompileSelected
		Me.Controls.Add(btnDecompile)

		AddLogGroup(482, 80)

		' Responsive layout: only the file list stretches vertically.  The action
		' buttons and the log are separate rows, so they never overlap at any size.
		Dim logGroup As GroupBox = Nothing
		For Each child As Control In Me.Controls
			Dim candidate As GroupBox = TryCast(child, GroupBox)
			If candidate IsNot Nothing AndAlso candidate.Text = "操作日志" Then logGroup = candidate
		Next

		Dim layoutRoot As New TableLayoutPanel()
		layoutRoot.Dock = DockStyle.Fill
		layoutRoot.ColumnCount = 1
		layoutRoot.RowCount = 6
		layoutRoot.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
		layoutRoot.RowStyles.Add(New RowStyle(SizeType.Absolute, 60.0F))
		layoutRoot.RowStyles.Add(New RowStyle(SizeType.Absolute, 24.0F))
		layoutRoot.RowStyles.Add(New RowStyle(SizeType.Absolute, 32.0F))
		layoutRoot.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
		layoutRoot.RowStyles.Add(New RowStyle(SizeType.Absolute, 38.0F))
		layoutRoot.RowStyles.Add(New RowStyle(SizeType.Absolute, 116.0F))
		layoutRoot.Padding = New Padding(10, 8, 10, 8)
		layoutRoot.BackColor = SystemColors.Control
		Me.Controls.Add(layoutRoot)

		Me.Controls.Remove(gFile)
		gFile.Location = New Point(0, 0)
		gFile.Anchor = AnchorStyles.None
		gFile.Dock = DockStyle.Fill
		gFile.Margin = New Padding(0, 0, 0, 2)
		layoutRoot.Controls.Add(gFile, 0, 0)

		Me.Controls.Remove(lblInfo)
		lblInfo.Location = New Point(0, 0)
		lblInfo.Anchor = AnchorStyles.None
		lblInfo.Dock = DockStyle.Fill
		lblInfo.Margin = New Padding(4, 0, 4, 0)
		lblInfo.Padding = New Padding(2, 0, 0, 0)
		lblInfo.TextAlign = ContentAlignment.MiddleLeft
		layoutRoot.Controls.Add(lblInfo, 0, 1)

		Dim navBar As New TableLayoutPanel()
		navBar.Dock = DockStyle.Fill
		navBar.ColumnCount = 6
		navBar.RowCount = 1
		navBar.Margin = New Padding(0, 1, 0, 1)
		navBar.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 52.0F))
		navBar.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 52.0F))
		navBar.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 52.0F))
		navBar.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 64.0F))
		navBar.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F))
		navBar.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 68.0F))
		navBar.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F))
		layoutRoot.Controls.Add(navBar, 0, 2)

		Dim navButtons As Button() = {btnBack, btnForward, btnUp}
		For i As Integer = 0 To navButtons.Length - 1
			Dim navButton As Button = navButtons(i)
			Me.Controls.Remove(navButton)
			navButton.Location = New Point(0, 0)
			navButton.Anchor = AnchorStyles.None
			navButton.Dock = DockStyle.Fill
			navButton.Margin = New Padding(0, 1, 6, 1)
			navBar.Controls.Add(navButton, i, 0)
		Next

		Me.Controls.Remove(lblSearch)
		lblSearch.Location = New Point(0, 0)
		lblSearch.Anchor = AnchorStyles.None
		lblSearch.Dock = DockStyle.Fill
		lblSearch.Margin = New Padding(6, 0, 0, 0)
		lblSearch.TextAlign = ContentAlignment.MiddleLeft
		navBar.Controls.Add(lblSearch, 3, 0)

		Me.Controls.Remove(txtSearch)
		txtSearch.Location = New Point(0, 0)
		txtSearch.Anchor = AnchorStyles.None
		txtSearch.Dock = DockStyle.Fill
		txtSearch.Margin = New Padding(0, 3, 4, 3)
		navBar.Controls.Add(txtSearch, 4, 0)

		Me.Controls.Remove(btnClearSearch)
		btnClearSearch.Location = New Point(0, 0)
		btnClearSearch.Anchor = AnchorStyles.None
		btnClearSearch.Dock = DockStyle.Fill
		btnClearSearch.Margin = New Padding(0, 1, 0, 1)
		navBar.Controls.Add(btnClearSearch, 5, 0)

		Me.Controls.Remove(splitMain)
		splitMain.Anchor = AnchorStyles.None
		splitMain.Dock = DockStyle.Fill
		splitMain.Margin = New Padding(0, 2, 0, 2)
		layoutRoot.Controls.Add(splitMain, 0, 3)

		Dim actionBar As New FlowLayoutPanel()
		actionBar.Dock = DockStyle.Fill
		actionBar.FlowDirection = FlowDirection.LeftToRight
		actionBar.WrapContents = False
		actionBar.AutoScroll = False
		actionBar.Margin = New Padding(0, 2, 0, 0)
		actionBar.Padding = New Padding(0, 3, 0, 0)
		layoutRoot.Controls.Add(actionBar, 0, 4)

		Dim actionButtons As Button() = {btnExtractSel, btnExtractAll, btnVerify, btnPreview, btnSaveAs, btnAdvanced, btnDecompile}
		For Each actionButton As Button In actionButtons
			Me.Controls.Remove(actionButton)
			actionButton.Location = New Point(0, 0)
			actionButton.Anchor = AnchorStyles.None
			actionButton.Margin = New Padding(0, 0, 6, 0)
			actionBar.Controls.Add(actionButton)
			' Preserve the original button widths; re-apply after the move.
			actionButton.Dock = DockStyle.None
		Next
		btnExtractSel.Size = New Size(100, 28)
		btnExtractAll.Size = New Size(100, 28)
		btnVerify.Size = New Size(100, 28)
		btnPreview.Size = New Size(100, 28)
		btnSaveAs.Size = New Size(100, 28)
		btnAdvanced.Size = New Size(120, 28)
		btnDecompile.Size = New Size(108, 28)

		If logGroup IsNot Nothing Then
			Me.Controls.Remove(logGroup)
			logGroup.Location = New Point(0, 0)
			logGroup.Anchor = AnchorStyles.None
			logGroup.Dock = DockStyle.Fill
			logGroup.Margin = New Padding(0, 4, 0, 0)
			layoutRoot.Controls.Add(logGroup, 0, 5)
		End If

		Me.AllowDrop = True
		AddHandler Me.DragEnter, AddressOf OnViewerDragEnter
		AddHandler Me.DragDrop, AddressOf OnViewerDragDrop

		Me.ResumeLayout(False)
	End Sub

	Protected Overrides Sub Dispose(ByVal disposing As Boolean)
		If disposing AndAlso icons IsNot Nothing Then icons.Dispose()
		MyBase.Dispose(disposing)
	End Sub

	Private Shared Function JsonText(ByVal data As Dictionary(Of String, Object), ByVal key As String) As String
		Dim value As Object = Nothing
		If data Is Nothing OrElse Not data.TryGetValue(key, value) OrElse value Is Nothing Then Return ""
		Return Convert.ToString(value, CultureInfo.InvariantCulture)
	End Function

	Private Shared Function JsonLong(ByVal data As Dictionary(Of String, Object), ByVal key As String) As Long
		Dim value As Object = Nothing
		If data Is Nothing OrElse Not data.TryGetValue(key, value) OrElse value Is Nothing Then Return 0
		Try
			Return Convert.ToInt64(value, CultureInfo.InvariantCulture)
		Catch
			Return 0
		End Try
	End Function

	Private Shared Function JsonBool(ByVal data As Dictionary(Of String, Object), ByVal key As String) As Boolean
		Dim value As Object = Nothing
		If data Is Nothing OrElse Not data.TryGetValue(key, value) OrElse value Is Nothing Then Return False
		Try
			Return Convert.ToBoolean(value, CultureInfo.InvariantCulture)
		Catch
			Return False
		End Try
	End Function

	Private Shared Function FormatSize(ByVal bytes As Long) As String
		If bytes >= 1073741824L Then Return (bytes / 1073741824.0).ToString("0.##", CultureInfo.InvariantCulture) & " GB"
		If bytes >= 1048576L Then Return (bytes / 1048576.0).ToString("0.##", CultureInfo.InvariantCulture) & " MB"
		If bytes >= 1024L Then Return (bytes / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) & " KB"
		Return bytes.ToString(CultureInfo.InvariantCulture) & " B"
	End Function

	Private Shared Function QuoteArg(ByVal arg As String) As String
		Dim sb As New StringBuilder()
		sb.Append(""""c)
		Dim backslashes As Integer = 0
		For Each ch As Char In arg
			If ch = "\"c Then
				backslashes += 1
			ElseIf ch = """"c Then
				sb.Append("\"c, backslashes * 2 + 1)
				sb.Append(""""c)
				backslashes = 0
			Else
				If backslashes > 0 Then sb.Append("\"c, backslashes)
				sb.Append(ch)
				backslashes = 0
			End If
		Next
		If backslashes > 0 Then sb.Append("\"c, backslashes * 2)
		sb.Append(""""c)
		Return sb.ToString()
	End Function

	Private Shared Function EnsureHelper() As String
		Dim dir As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMDTools", "VpkHelper", "1.0.0")
		Dim exePath As String = Path.Combine(dir, "smd_vpk.exe")
		Dim asm As Assembly = Assembly.GetExecutingAssembly()
		Using stream As Stream = asm.GetManifestResourceStream("smd_vpk.exe")
			If stream Is Nothing Then Throw New InvalidOperationException("程序内缺少 VPK 辅助程序资源 (smd_vpk.exe)。")
			If File.Exists(exePath) Then
				Dim existing As New FileInfo(exePath)
				If existing.Length = stream.Length Then Return exePath
			End If
			Directory.CreateDirectory(dir)
			Dim tmp As String = exePath & "." & Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) & ".tmp"
			Using fs As FileStream = File.Create(tmp)
				stream.CopyTo(fs)
			End Using
			If File.Exists(exePath) Then File.Delete(exePath)
			File.Move(tmp, exePath)
		End Using
		Return exePath
	End Function

	Private Function RunHelper(ByVal arguments As String, ByVal onMessage As Action(Of Dictionary(Of String, Object)), ByRef stdErr As String) As Integer
		Dim helper As String = EnsureHelper()
		Dim psi As New ProcessStartInfo()
		psi.FileName = helper
		psi.Arguments = arguments
		psi.UseShellExecute = False
		psi.CreateNoWindow = True
		psi.RedirectStandardOutput = True
		psi.RedirectStandardError = True
		psi.StandardOutputEncoding = Encoding.UTF8
		psi.StandardErrorEncoding = Encoding.UTF8
		psi.WorkingDirectory = Path.GetDirectoryName(helper)
		psi.Environment("SMD_VPKMOD_CACHE") = Path.Combine(GetWritableToolsRoot(), "VpkModCache")
		Using p As Process = Process.Start(psi)
			Dim errTask As System.Threading.Tasks.Task(Of String) = p.StandardError.ReadToEndAsync()
			Dim line As String = p.StandardOutput.ReadLine()
			While line IsNot Nothing
				line = line.Trim()
				If line.Length > 0 Then
					Dim msg As Dictionary(Of String, Object) = TryCast(_js.DeserializeObject(line), Dictionary(Of String, Object))
					If msg IsNot Nothing Then onMessage(msg)
				End If
				line = p.StandardOutput.ReadLine()
			End While
			p.WaitForExit()
			stdErr = errTask.Result
			Return p.ExitCode
		End Using
	End Function

	Private Shared Function EnsureVrfBackend() As String
		Dim dir As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMDTools", "VrfBackend", "21.2.0")
		Dim exePath As String = Path.Combine(dir, "smd_vrf.exe")
		If File.Exists(exePath) Then
			Dim existing As New FileInfo(exePath)
			If existing.Length = 50739028L Then Return exePath
		End If
		Dim asm As Assembly = Assembly.GetExecutingAssembly()
		Using stream As Stream = asm.GetManifestResourceStream("smd_vrf.exe.gz")
			If stream Is Nothing Then Throw New InvalidOperationException("程序内缺少 Source 2 反编译后端资源 (smd_vrf.exe.gz)。")
			Directory.CreateDirectory(dir)
			Dim tmp As String = exePath & "." & Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) & ".tmp"
			Using gz As New System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress)
				Using fs As New FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)
					gz.CopyTo(fs)
				End Using
			End Using
			If File.Exists(exePath) Then File.Delete(exePath)
			File.Move(tmp, exePath)
		End Using
		Return exePath
	End Function

	Private Shared Function GetWritableToolsRoot() As String
		' LocalLow is writable by both normal and low-integrity processes.
		Return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "SMDTools")
	End Function

	Private Function RunVrfBackend(ByVal arguments As String, ByRef stdOut As String, ByRef stdErr As String) As Integer
		Dim backend As String = EnsureVrfBackend()
		Dim bundleDir As String = Path.Combine(GetWritableToolsRoot(), "VrfBackend", "21.2.0", "bundle")
		Directory.CreateDirectory(bundleDir)
		Dim psi As New ProcessStartInfo()
		psi.FileName = backend
		psi.Arguments = arguments
		psi.UseShellExecute = False
		psi.CreateNoWindow = True
		psi.RedirectStandardOutput = True
		psi.RedirectStandardError = True
		psi.StandardOutputEncoding = Encoding.UTF8
		psi.StandardErrorEncoding = Encoding.UTF8
		psi.WorkingDirectory = Path.GetDirectoryName(backend)
		psi.Environment("DOTNET_BUNDLE_EXTRACT_BASE_DIR") = bundleDir
		Using p As Process = Process.Start(psi)
			Dim outTask As System.Threading.Tasks.Task(Of String) = p.StandardOutput.ReadToEndAsync()
			Dim errTask As System.Threading.Tasks.Task(Of String) = p.StandardError.ReadToEndAsync()
			p.WaitForExit()
			stdOut = outTask.Result
			stdErr = errTask.Result
			Return p.ExitCode
		End Using
	End Function

	Private Shared Function EnsureViewer3D() As String
		Dim dir As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMDTools", "Viewer3D", "21.2.0")
		Dim exePath As String = Path.Combine(dir, "smd_viewer3d.exe")
		If File.Exists(exePath) Then
			Dim existing As New FileInfo(exePath)
			If existing.Length = 187667186L Then Return exePath
		End If
		Dim asm As Assembly = Assembly.GetExecutingAssembly()
		Using stream As Stream = asm.GetManifestResourceStream("smd_viewer3d.exe.gz")
			If stream Is Nothing Then Throw New InvalidOperationException("程序内缺少 Source 2 3D 渲染器资源 (smd_viewer3d.exe.gz)。")
			Directory.CreateDirectory(dir)
			Dim tmp As String = exePath & "." & Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) & ".tmp"
			Using gz As New System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress)
				Using fs As New FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)
					gz.CopyTo(fs)
				End Using
			End Using
			If File.Exists(exePath) Then File.Delete(exePath)
			File.Move(tmp, exePath)
		End Using
		Return exePath
	End Function

	Private Function RunViewport3D(ByVal entryPath As String, ByRef stdOut As String, ByRef stdErr As String) As Integer
		Dim viewer As String = EnsureViewer3D()
		Dim root As String = Path.GetDirectoryName(viewer)
		' The viewer may be launched by a low-integrity token. LocalLow carries a
		' low-integrity label, so its scratch directories accept temp-file writes
		' that an ordinary %TEMP% folder or the application directory may reject.
		Dim workRoot As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "SMDTools", "Viewer3D", "21.2.0")
		Dim bundleDir As String = Path.Combine(workRoot, "bundle")
		Dim tempDir As String = Path.Combine(workRoot, "tmp")
		Directory.CreateDirectory(bundleDir)
		Directory.CreateDirectory(tempDir)
		Dim psi As New ProcessStartInfo()
		psi.FileName = viewer
		psi.Arguments = "--smd-viewport " & QuoteArg(_vpkPath) & " " & QuoteArg(entryPath)
		psi.UseShellExecute = False
		psi.CreateNoWindow = True
		psi.RedirectStandardOutput = True
		psi.RedirectStandardError = True
		psi.StandardOutputEncoding = Encoding.UTF8
		psi.StandardErrorEncoding = Encoding.UTF8
		psi.WorkingDirectory = root
		psi.Environment("DOTNET_BUNDLE_EXTRACT_BASE_DIR") = bundleDir
		psi.Environment("TMP") = tempDir
		psi.Environment("TEMP") = tempDir
		psi.Environment("SMD_VPK_VIEWPORT") = "1"
		Using p As Process = Process.Start(psi)
			Dim outTask As System.Threading.Tasks.Task(Of String) = p.StandardOutput.ReadToEndAsync()
			Dim errTask As System.Threading.Tasks.Task(Of String) = p.StandardError.ReadToEndAsync()
			p.WaitForExit()
			stdOut = outTask.Result
			stdErr = errTask.Result
			Return p.ExitCode
		End Using
	End Function

	Private Shared Function IsCompiledResource(ByVal name As String) As Boolean
		Dim ext As String = Path.GetExtension(Path.GetFileName(name)).ToLowerInvariant()
		Return ext.StartsWith(".v", StringComparison.Ordinal) AndAlso ext.EndsWith("_c", StringComparison.Ordinal) AndAlso ext.Length > 4
	End Function

	Private Shared Function IsCompiledModel(ByVal name As String) As Boolean
		Return Path.GetExtension(Path.GetFileName(name)).Equals(".vmdl_c", StringComparison.OrdinalIgnoreCase)
	End Function

	Private Shared Function IsAnimationResource(ByVal name As String) As Boolean
		Dim ext As String = Path.GetExtension(Path.GetFileName(name))
		Return ext.Equals(".vnmclip_c", StringComparison.OrdinalIgnoreCase) OrElse ext.Equals(".vnmskel_c", StringComparison.OrdinalIgnoreCase)
	End Function

	Private Shared Function IsAnimationClipResource(ByVal name As String) As Boolean
		Return Path.GetExtension(Path.GetFileName(name)).Equals(".vnmclip_c", StringComparison.OrdinalIgnoreCase)
	End Function

	Private Shared Function FolderHasAnimationClip(ByVal folder As VpkFolderData) As Boolean
		If folder Is Nothing Then Return False
		For Each en As VpkEntryData In folder.Files
			If IsAnimationClipResource(en.Name) Then Return True
		Next
		For Each child As VpkFolderData In folder.ChildFolders.Values
			If FolderHasAnimationClip(child) Then Return True
		Next
		Return False
	End Function

	Private Shared Function CopyDirectoryTree(ByVal sourceDir As String, ByVal targetDir As String) As Integer
		Directory.CreateDirectory(targetDir)
		Dim copied As Integer = 0
		For Each file As String In Directory.GetFiles(sourceDir)
			Dim targetFile As String = Path.Combine(targetDir, Path.GetFileName(file))
			System.IO.File.Copy(file, targetFile, True)
			copied += 1
		Next
		For Each child As String In Directory.GetDirectories(sourceDir)
			copied += CopyDirectoryTree(child, Path.Combine(targetDir, Path.GetFileName(child)))
		Next
		Return copied
	End Function

	Private Shared Function CreateVrfTempDir(ByVal prefix As String) As String
		' Try locations in order of reliability.  The executable folder works for
		' portable copies; Temp and LocalAppData cover read-only install folders.
		Dim roots As New List(Of String)()
		roots.Add(Path.Combine(GetWritableToolsRoot(), "VrfPreview"))
		Try
			Dim exeDir As String = Path.GetDirectoryName(Application.ExecutablePath)
			If Not String.IsNullOrEmpty(exeDir) Then roots.Add(Path.Combine(exeDir, "SMDTools_cache", "VrfPreview"))
		Catch
		End Try
		roots.Add(Path.Combine(Path.GetTempPath(), "SMDTools", "VrfPreview"))
		roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMDTools", "VrfPreview"))

		Dim failures As New List(Of String)()
		For Each root As String In roots
			Try
				Directory.CreateDirectory(root)
				Dim dir As String = Path.Combine(root, prefix & Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) & "_" & Guid.NewGuid().ToString("N"))
				Directory.CreateDirectory(dir)
				Return dir
			Catch ex As Exception
				failures.Add(root & " (" & ex.GetType().Name & ": " & ex.Message & ")")
			End Try
		Next
		Throw New IOException("无法创建临时预览目录。已尝试：" & String.Join(" | ", failures.ToArray()))
	End Function

	Private Shared Function FindDecompilePreview(ByVal folder As String, ByVal sourceExt As String) As String
		Dim files As String() = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
		If files.Length = 0 Then Return ""
		Dim preferred As String = ""
		If sourceExt.Equals(".vtex_c", StringComparison.OrdinalIgnoreCase) Then
			preferred = ".png"
		ElseIf IsCompiledModel("x" & sourceExt) Then
			preferred = ".vmdl"
		ElseIf sourceExt.Equals(".vmat_c", StringComparison.OrdinalIgnoreCase) Then
			preferred = ".vmat"
		End If
		If preferred.Length > 0 Then
			For Each file As String In files
				If Path.GetExtension(file).Equals(preferred, StringComparison.OrdinalIgnoreCase) Then Return file
			Next
		End If
		Dim imageExts As String() = {".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tga"}
		For Each ext As String In imageExts
			For Each file As String In files
				If Path.GetExtension(file).Equals(ext, StringComparison.OrdinalIgnoreCase) Then Return file
			Next
		Next
		For Each file As String In files
			If Not Path.GetExtension(file).Equals(".dmx", StringComparison.OrdinalIgnoreCase) Then Return file
		Next
		Return files(0)
	End Function

	Private Shared Function CloneEntryForPreview(ByVal en As VpkEntryData, ByVal previewFile As String) As VpkEntryData
		Dim copy As New VpkEntryData()
		copy.Path = en.Path
		copy.Name = Path.GetFileName(previewFile)
		copy.Kind = en.Kind
		copy.Size = en.Size
		copy.Stored = en.Stored
		copy.Crc32 = en.Crc32
		copy.Archive = en.Archive
		copy.Offset = en.Offset
		Return copy
	End Function

	Private Sub LogVrfOutput(ByVal prefix As String, ByVal text As String)
		If String.IsNullOrEmpty(text) Then Return
		For Each line As String In text.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(New Char() {ChrW(10)}, StringSplitOptions.RemoveEmptyEntries)
			Dim s As String = line.Trim()
			If s.Length > 0 Then AppendLog(prefix & s)
		Next
	End Sub

	Private Sub SetBusy(ByVal busy As Boolean)
		_loading = busy
		Me.UseWaitCursor = busy
		txtVpk.Enabled = Not busy
		txtSearch.Enabled = (Not busy) AndAlso _loaded
		For Each c As Control In Me.Controls
			Dim b As Button = TryCast(c, Button)
			If b IsNot Nothing Then b.Enabled = (Not busy)
		Next
		chkAnimationAudio.Enabled = Not busy
		If Not busy Then RefreshButtons()
	End Sub

	Private Sub RefreshButtons()
		Dim busy As Boolean = _loading
		Dim loaded As Boolean = _loaded AndAlso Not busy
		Dim hasSel As Boolean = loaded AndAlso listFiles.SelectedItems.Count > 0
		Dim hasFile As Boolean = loaded AndAlso SelectedEntry() IsNot Nothing
		Dim compiledSelected As Integer = 0
		Dim folderSelected As Boolean = False
		Dim animationSelected As Boolean = False
		For Each it As ListViewItem In listFiles.SelectedItems
			Dim en As VpkEntryData = TryCast(it.Tag, VpkEntryData)
			If en IsNot Nothing Then
				If IsCompiledResource(en.Name) Then compiledSelected += 1
				If IsAnimationClipResource(en.Name) Then animationSelected = True
			Else
				Dim folder As VpkFolderData = TryCast(it.Tag, VpkFolderData)
				If folder IsNot Nothing Then
					folderSelected = True
					If FolderHasAnimationClip(folder) Then animationSelected = True
				End If
			End If
		Next
		btnExtractSel.Enabled = loaded AndAlso hasSel
		btnExtractAll.Enabled = loaded AndAlso _entries.Count > 0
		btnVerify.Enabled = loaded
		btnPreview.Enabled = hasFile
		If hasFile AndAlso (IsCompiledModel(SelectedEntry().Name) OrElse IsAnimationResource(SelectedEntry().Name)) Then
			btnPreview.Text = "3D 预览"
		Else
			btnPreview.Text = "内置预览"
		End If
		btnSaveAs.Enabled = hasFile
		btnAdvanced.Enabled = hasFile
		btnDecompile.Enabled = loaded AndAlso (compiledSelected > 0 OrElse folderSelected)
		btnDecompile.Text = If(compiledSelected > 1, "批量反编译...", "反编译...")
		chkAnimationAudio.Enabled = loaded AndAlso animationSelected
		btnClearSearch.Enabled = loaded AndAlso txtSearch.TextLength > 0
		btnBack.Enabled = loaded AndAlso _backStack.Count > 0
		btnForward.Enabled = loaded AndAlso _forwardStack.Count > 0
		btnUp.Enabled = loaded AndAlso _currentDir.Length > 0
	End Sub

	Private Sub OnBrowseVpk(ByVal sender As Object, ByVal e As EventArgs)
		If _loading Then Return
		Using d As New OpenFileDialog()
			d.Title = "打开 VPK 或 SourceBox VPKMOD 包"
			d.Filter = "VPK / SourceBox VPKMOD (*.vpk;*.vpkmod)|*.vpk;*.vpkmod|Valve VPK (*.vpk)|*.vpk|SourceBox VPKMOD (*.vpkmod)|*.vpkmod|所有文件 (*.*)|*.*"
			d.CheckFileExists = True
			d.Multiselect = False
			Try
				Dim cur As String = txtVpk.Text.Trim()
				If cur.Length > 0 AndAlso File.Exists(cur) Then
					Dim dir As String = Path.GetDirectoryName(cur)
					If dir IsNot Nothing AndAlso Directory.Exists(dir) Then d.InitialDirectory = dir
				End If
			Catch
			End Try
			If d.ShowDialog(Me.FindForm()) = DialogResult.OK Then
				txtVpk.Text = d.FileName
				LoadVpk(d.FileName)
			End If
		End Using
	End Sub

	Private Sub OnOpenVpk(ByVal sender As Object, ByVal e As EventArgs)
		If _loading Then Return
		LoadVpk(txtVpk.Text.Trim())
	End Sub

	Private Sub OnVpkKeyDown(ByVal sender As Object, ByVal e As KeyEventArgs)
		If e.KeyCode = Keys.Enter Then
			e.Handled = True
			e.SuppressKeyPress = True
			LoadVpk(txtVpk.Text.Trim())
		End If
	End Sub

	Private Sub OnViewerDragEnter(ByVal sender As Object, ByVal e As DragEventArgs)
		If e.Data IsNot Nothing AndAlso e.Data.GetDataPresent(DataFormats.FileDrop) Then
			Dim files As String() = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
			If files IsNot Nothing AndAlso files.Length > 0 Then e.Effect = DragDropEffects.Copy
		End If
	End Sub

	Private Sub OnViewerDragDrop(ByVal sender As Object, ByVal e As DragEventArgs)
		If _loading OrElse e.Data Is Nothing Then Return
		Dim files As String() = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
		If files IsNot Nothing AndAlso files.Length > 0 Then
			txtVpk.Text = files(0)
			LoadVpk(files(0))
		End If
	End Sub

	Private Sub LoadVpk(ByVal vpkFile As String)
		If _loading Then Return
		If vpkFile.Length = 0 Then
			ShowWarn("请先选择或输入一个 .vpk 或 .vpkmod 文件路径。")
			Return
		End If
		If Not File.Exists(vpkFile) Then
			ShowWarn("找不到 VPK / VPKMOD 文件：" & vpkFile)
			Return
		End If

		SetBusy(True)
		Try
			Dim fullPath As String = Path.GetFullPath(vpkFile)
			txtVpk.Text = fullPath
			_sourceVpkPath = fullPath
			Dim newEntries As New List(Of VpkEntryData)()
			Dim newMeta As Dictionary(Of String, Object) = Nothing
			Dim helperError As String = ""
			Dim exitCode As Integer = RunHelper("--list " & QuoteArg(fullPath), Sub(msg As Dictionary(Of String, Object))
				Dim kind As String = JsonText(msg, "type")
				If kind = "meta" Then
					newMeta = msg
				ElseIf kind = "entry" Then
					Dim en As New VpkEntryData()
					en.Path = JsonText(msg, "path").Replace("\"c, "/"c)
					en.Name = JsonText(msg, "name")
					en.Kind = JsonText(msg, "kind")
					en.Size = JsonLong(msg, "size")
					en.Stored = JsonLong(msg, "stored")
					en.Crc32 = JsonText(msg, "crc32")
					en.Archive = CInt(JsonLong(msg, "archive"))
					en.Offset = JsonLong(msg, "offset")
					newEntries.Add(en)
				ElseIf kind = "error" Then
					helperError = JsonText(msg, "message")
				End If
			End Sub, helperError)
			If exitCode <> 0 OrElse newMeta Is Nothing Then
				Dim detail As String = helperError
				If detail.Length = 0 Then detail = "helper exit code " & exitCode.ToString(CultureInfo.InvariantCulture)
				Throw New InvalidDataException(detail)
			End If

			Dim isMod As Boolean = JsonBool(newMeta, "isVpkMod")
			Dim openedPath As String = fullPath
			If isMod Then
				openedPath = JsonText(newMeta, "innerVpkPath")
				If openedPath.Length = 0 OrElse Not File.Exists(openedPath) Then Throw New InvalidDataException("SourceBox VPKMOD 内嵌 VPK 解包失败。")
			End If
			_vpkPath = openedPath
			_isVpkMod = isMod
			_meta = newMeta
			_entries.Clear()
			_entries.AddRange(newEntries)
			_loaded = True
			_currentDir = ""
			_backStack.Clear()
			_forwardStack.Clear()
			_showingSearch = False
			sortCol = 0
			sortAsc = True
			_suppressSearch = True
			txtSearch.Text = ""
			_suppressSearch = False
			BuildTree()
			ShowFolder("")
			Dim version As Long = JsonLong(_meta, "version")
			Dim fileCount As Long = _entries.Count
			Dim totalBytes As Long = JsonLong(_meta, "totalSize")
			Dim chunks As Long = JsonLong(_meta, "chunkFiles")
			If isMod Then
				Dim modName As String = JsonText(_meta, "modName")
				Dim modAuthor As String = JsonText(_meta, "modAuthor")
				AppendLog("已打开 SourceBox VPKMOD：" & Path.GetFileName(fullPath))
				If modName.Length > 0 Then AppendLog("  模组名称：" & modName)
				If modAuthor.Length > 0 Then AppendLog("  作者 / 说明：" & modAuthor)
				AppendLog("  内嵌 VPK v" & version.ToString(CultureInfo.InvariantCulture) & "，文件 " & fileCount.ToString("N0", CultureInfo.InvariantCulture) & " 个，解压后共 " & FormatSize(totalBytes))
			Else
				AppendLog("已打开 VPK v" & version.ToString(CultureInfo.InvariantCulture) & "：" & Path.GetFileName(fullPath))
				AppendLog("  文件 " & fileCount.ToString("N0", CultureInfo.InvariantCulture) & " 个，解压后共 " & FormatSize(totalBytes) & "；分块文件 " & chunks.ToString(CultureInfo.InvariantCulture) & " 个；" & If(JsonBool(_meta, "isSigned"), "带数字签名", "未签名"))
			End If
		Catch ex As Exception
			_loaded = False
			AppendLog("打开失败：" & ex.Message)
			lblInfo.Text = "打开失败：" & ex.Message
			ShowWarn("打开 VPK 失败：" & ex.Message)
		Finally
			SetBusy(False)
			If _loaded Then UpdateFolderSummary()
		End Try
	End Sub

	Private Sub BuildTree()
		_buildingTree = True
		Try
			treeDirs.BeginUpdate()
			treeDirs.Nodes.Clear()
			_folderNodes.Clear()
			_foldersByPath.Clear()

			_rootFolder = New VpkFolderData()
			_rootFolder.Name = "<root>"
			_rootFolder.FullPath = ""
			_foldersByPath("") = _rootFolder

			For Each en As VpkEntryData In _entries
				Dim slash As Integer = en.Path.LastIndexOf("/"c)
				Dim dirKey As String = If(slash >= 0, en.Path.Substring(0, slash), "")
				Dim folder As VpkFolderData = _rootFolder
				If dirKey.Length > 0 Then
					Dim cur As New StringBuilder()
					For Each seg As String In dirKey.Split("/"c)
						If seg.Length = 0 Then Continue For
						If cur.Length > 0 Then cur.Append("/")
						cur.Append(seg)
						Dim fullKey As String = cur.ToString()
						Dim child As VpkFolderData = Nothing
						If Not folder.ChildFolders.TryGetValue(seg, child) Then
							child = New VpkFolderData()
							child.Name = seg
							child.FullPath = fullKey
							folder.ChildFolders(seg) = child
							_foldersByPath(fullKey) = child
						End If
						folder = child
					Next
				End If
				folder.Files.Add(en)
			Next

			ComputeFolderStats(_rootFolder)
			AddFolderNode(_rootFolder, Nothing)
			treeDirs.Nodes(0).Expand()
			treeDirs.SelectedNode = treeDirs.Nodes(0)
		Finally
			treeDirs.EndUpdate()
			_buildingTree = False
		End Try
	End Sub

	Private Function ComputeFolderStats(ByVal folder As VpkFolderData) As Long
		Dim total As Long = 0
		Dim count As Integer = 0
		For Each en As VpkEntryData In folder.Files
			total += en.Size
			count += 1
		Next
		For Each child As VpkFolderData In folder.ChildFolders.Values
			total += ComputeFolderStats(child)
			count += child.TotalCount
		Next
		folder.TotalSize = total
		folder.TotalCount = count
		Return total
	End Function

	Private Sub AddFolderNode(ByVal folder As VpkFolderData, ByVal parent As TreeNode)
		Dim node As New TreeNode(folder.Name)
		node.Tag = folder.FullPath
		Dim isRoot As Boolean = folder.FullPath.Length = 0
		node.ImageIndex = If(isRoot, ImgRoot, ImgFolder)
		node.SelectedImageIndex = node.ImageIndex
		node.ToolTipText = If(isRoot, _vpkPath, "/" & folder.FullPath & vbCrLf & folder.TotalCount.ToString("N0", CultureInfo.InvariantCulture) & " 个文件，" & folder.TotalSize.ToString("N0", CultureInfo.InvariantCulture) & " 字节")
		If parent Is Nothing Then treeDirs.Nodes.Add(node) Else parent.Nodes.Add(node)
		_folderNodes(folder.FullPath) = node
		Dim keys As New List(Of String)(folder.ChildFolders.Keys)
		keys.Sort(StringComparer.OrdinalIgnoreCase)
		For Each key As String In keys
			AddFolderNode(folder.ChildFolders(key), node)
		Next
	End Sub

	Private Sub ClearSearchSilently()
		If txtSearch.TextLength > 0 Then
			_suppressSearch = True
			txtSearch.Text = ""
			_suppressSearch = False
		End If
		btnClearSearch.Enabled = False
	End Sub

	Private Sub OnTreeAfterSelect(ByVal sender As Object, ByVal e As TreeViewEventArgs)
		If _buildingTree OrElse _syncingTree OrElse _loading OrElse Not _loaded Then Return
		ClearSearchSilently()
		Dim key As String = TryCast(e.Node.Tag, String)
		If key Is Nothing Then key = ""
		If Not String.Equals(key, _currentDir, StringComparison.OrdinalIgnoreCase) Then
			_backStack.Add(_currentDir)
			_forwardStack.Clear()
		End If
		ShowFolder(key)
		RefreshButtons()
	End Sub

	Private Sub SelectTreeNode(ByVal dirKey As String)
		Dim node As TreeNode = Nothing
		_syncingTree = True
		Try
			If _folderNodes.TryGetValue(dirKey, node) Then
				node.EnsureVisible()
				treeDirs.SelectedNode = node
			End If
		Finally
			_syncingTree = False
		End Try
	End Sub

	Private Sub NavigateToFolder(ByVal dirKey As String, ByVal addHistory As Boolean)
		If _loading OrElse Not _loaded Then Return
		If Not _foldersByPath.ContainsKey(dirKey) Then Return
		ClearSearchSilently()
		If addHistory AndAlso Not String.Equals(dirKey, _currentDir, StringComparison.OrdinalIgnoreCase) Then
			_backStack.Add(_currentDir)
			_forwardStack.Clear()
		End If
		SelectTreeNode(dirKey)
		ShowFolder(dirKey)
		RefreshButtons()
	End Sub

	Private Sub OnBack(ByVal sender As Object, ByVal e As EventArgs)
		If _backStack.Count = 0 Then Return
		Dim target As String = _backStack(_backStack.Count - 1)
		_backStack.RemoveAt(_backStack.Count - 1)
		_forwardStack.Add(_currentDir)
		NavigateToFolder(target, False)
	End Sub

	Private Sub OnForward(ByVal sender As Object, ByVal e As EventArgs)
		If _forwardStack.Count = 0 Then Return
		Dim target As String = _forwardStack(_forwardStack.Count - 1)
		_forwardStack.RemoveAt(_forwardStack.Count - 1)
		_backStack.Add(_currentDir)
		NavigateToFolder(target, False)
	End Sub

	Private Sub OnGoUp(ByVal sender As Object, ByVal e As EventArgs)
		If _currentDir.Length = 0 Then Return
		Dim slash As Integer = _currentDir.LastIndexOf("/"c)
		Dim parent As String = If(slash >= 0, _currentDir.Substring(0, slash), "")
		NavigateToFolder(parent, True)
	End Sub

	Private Function GetFolder(ByVal dirKey As String) As VpkFolderData
		Dim folder As VpkFolderData = Nothing
		If dirKey IsNot Nothing AndAlso _foldersByPath.TryGetValue(dirKey, folder) Then Return folder
		Return _rootFolder
	End Function

	Private Sub ShowFolder(ByVal dirKey As String)
		Dim folder As VpkFolderData = GetFolder(dirKey)
		If folder Is Nothing Then Return
		_currentDir = folder.FullPath
		_showingSearch = False
		listFiles.BeginUpdate()
		Try
			listFiles.Items.Clear()
			Dim childFolders As New List(Of VpkFolderData)(folder.ChildFolders.Values)
			childFolders.Sort(Function(a, b) String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase))
			For Each child As VpkFolderData In childFolders
				listFiles.Items.Add(MakeFolderRow(child))
			Next
			For Each en As VpkEntryData In folder.Files
				listFiles.Items.Add(MakeFileRow(en))
			Next
		Finally
			listFiles.EndUpdate()
		End Try
		SortList()
		RefreshButtons()
	End Sub

	Private Function GetFileIcon(ByVal en As VpkEntryData) As Integer
		Dim ext As String = Path.GetExtension(en.Name).ToLowerInvariant()
		If ext = ".png" OrElse ext = ".jpg" OrElse ext = ".jpeg" OrElse ext = ".bmp" OrElse ext = ".gif" OrElse ext = ".tga" OrElse ext = ".ico" OrElse ext = ".tif" OrElse ext = ".tiff" OrElse ext = ".webp" Then Return ImgImage
		If ext = ".txt" OrElse ext = ".cfg" OrElse ext = ".vcfg" OrElse ext = ".vdf" OrElse ext = ".kv3" OrElse ext = ".json" OrElse ext = ".xml" OrElse ext = ".csv" OrElse ext = ".ini" OrElse ext = ".md" OrElse ext = ".lst" OrElse ext = ".res" Then Return ImgText
		If ext = ".lua" OrElse ext = ".py" OrElse ext = ".js" OrElse ext = ".vjs" OrElse ext = ".vsndstck" OrElse ext = ".vscript" OrElse ext = ".vpki" Then Return ImgScript
		If ext = ".vpk" OrElse ext = ".zip" OrElse ext = ".gz" OrElse ext = ".7z" OrElse ext = ".rar" OrElse ext = ".tar" OrElse ext = ".bsp" OrElse ext = ".vpk_dir" Then Return ImgArchive
		Return ImgGeneric
	End Function

	Private Function MakeFolderRow(ByVal folder As VpkFolderData) As ListViewItem
		Dim it As New ListViewItem(folder.Name, ImgFolder)
		it.SubItems.Add(folder.TotalSize.ToString("N0", CultureInfo.InvariantCulture))
		it.SubItems.Add(folder.TotalCount.ToString("N0", CultureInfo.InvariantCulture))
		it.SubItems.Add("Folder")
		it.SubItems.Add("<Folder>")
		it.SubItems.Add("")
		it.Tag = folder
		it.ToolTipText = "/" & folder.FullPath & vbCrLf & folder.TotalCount.ToString("N0", CultureInfo.InvariantCulture) & " 个文件（含子目录），" & FormatSize(folder.TotalSize)
		Return it
	End Function

	Private Function MakeFileRow(ByVal en As VpkEntryData) As ListViewItem
		Dim ext As String = Path.GetExtension(en.Name).ToLowerInvariant()
		Dim kind As String = en.Kind
		If kind.Length = 0 Then kind = ext.TrimStart("."c)
		Dim it As New ListViewItem(en.Name, GetFileIcon(en))
		it.SubItems.Add(en.Size.ToString("N0", CultureInfo.InvariantCulture))
		it.SubItems.Add("")
		it.SubItems.Add(kind)
		it.SubItems.Add(ext)
		it.SubItems.Add(en.Archive.ToString(CultureInfo.InvariantCulture))
		it.Tag = en
		it.ToolTipText = en.Path & vbCrLf & "大小 " & en.Size.ToString("N0", CultureInfo.InvariantCulture) & " 字节；存储 " & en.Stored.ToString("N0", CultureInfo.InvariantCulture) & " 字节" & vbCrLf & "CRC32 " & en.Crc32 & "；Archive " & en.Archive.ToString(CultureInfo.InvariantCulture) & "；Offset " & en.Offset.ToString(CultureInfo.InvariantCulture)
		Return it
	End Function

	Private Class VpkItemComparer
		Implements IComparer
		Private ReadOnly _col As Integer
		Private ReadOnly _asc As Boolean
		Public Sub New(ByVal col As Integer, ByVal asc As Boolean)
			_col = col
			_asc = asc
		End Sub
		Private Shared Function NameOfItem(ByVal item As ListViewItem) As String
			Dim f As VpkFolderData = TryCast(item.Tag, VpkFolderData)
			If f IsNot Nothing Then Return f.Name
			Dim en As VpkEntryData = TryCast(item.Tag, VpkEntryData)
			If en IsNot Nothing Then Return en.Name
			Return item.Text
		End Function
		Public Function Compare(ByVal x As Object, ByVal y As Object) As Integer Implements IComparer.Compare
			Dim a As ListViewItem = CType(x, ListViewItem)
			Dim b As ListViewItem = CType(y, ListViewItem)
			Dim fa As VpkFolderData = TryCast(a.Tag, VpkFolderData)
			Dim fb As VpkFolderData = TryCast(b.Tag, VpkFolderData)
			Dim ea As VpkEntryData = TryCast(a.Tag, VpkEntryData)
			Dim eb As VpkEntryData = TryCast(b.Tag, VpkEntryData)
			Dim r As Integer = 0
			If fa IsNot Nothing AndAlso fb IsNot Nothing Then
				If _col = 1 Then
					r = fa.TotalSize.CompareTo(fb.TotalSize)
				ElseIf _col = 2 Then
					r = fa.TotalCount.CompareTo(fb.TotalCount)
				ElseIf _col = 0 Then
					r = String.Compare(fa.Name, fb.Name, StringComparison.OrdinalIgnoreCase)
				Else
					r = String.Compare(a.SubItems(_col).Text, b.SubItems(_col).Text, StringComparison.OrdinalIgnoreCase)
				End If
			ElseIf fa IsNot Nothing Then
				r = -1
			ElseIf fb IsNot Nothing Then
				r = 1
			ElseIf ea IsNot Nothing AndAlso eb IsNot Nothing Then
				If _col = 0 Then
					r = String.Compare(ea.Name, eb.Name, StringComparison.OrdinalIgnoreCase)
				ElseIf _col = 1 Then
					r = ea.Size.CompareTo(eb.Size)
				ElseIf _col = 5 Then
					r = ea.Archive.CompareTo(eb.Archive)
				Else
					r = String.Compare(a.SubItems(_col).Text, b.SubItems(_col).Text, StringComparison.OrdinalIgnoreCase)
				End If
			Else
				r = String.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase)
			End If
			If Not _asc Then r = -r
			Return r
		End Function
	End Class

	Private Sub SortList()
		listFiles.ListViewItemSorter = New VpkItemComparer(sortCol, sortAsc)
		listFiles.Sort()
	End Sub

	Private Sub OnColumnClick(ByVal sender As Object, ByVal e As ColumnClickEventArgs)
		If sortCol = e.Column Then
			sortAsc = Not sortAsc
		Else
			sortCol = e.Column
			sortAsc = True
		End If
		SortList()
	End Sub

	Private Sub OnListResize(ByVal sender As Object, ByVal e As EventArgs)
		AdjustColumnWidths()
	End Sub

	Private Sub OnSplitterMoved(ByVal sender As Object, ByVal e As SplitterEventArgs)
		AdjustColumnWidths()
	End Sub

	Private Sub AdjustColumnWidths()
		If listFiles Is Nothing OrElse listFiles.Columns.Count < 6 Then Return
		Dim avail As Integer = Math.Max(420, listFiles.ClientSize.Width - 4)
		Dim baseW As Integer() = {170, 96, 58, 96, 96, 58}
		Dim total As Integer = 0
		For Each w As Integer In baseW
			total += w
		Next
		Dim widths As Integer() = New Integer() {170, 96, 58, 96, 96, 58}
		If avail >= total Then
			widths(0) += (avail - total)
		Else
			Dim used As Integer = 0
			For i As Integer = 0 To 4
				Dim w As Integer = Math.Max(24, CInt(Math.Floor(baseW(i) * avail / total)))
				widths(i) = w
				used += w
			Next
			widths(5) = Math.Max(24, avail - used)
		End If
		For i As Integer = 0 To 5
			listFiles.Columns(i).Width = widths(i)
		Next
	End Sub

	Private Sub OnSelectionChanged(ByVal sender As Object, ByVal e As EventArgs)
		If _loading Then Return
		RefreshButtons()
	End Sub

	Private Sub UpdateFolderSummary()
		If Not _loaded OrElse _meta Is Nothing Then Return
		Dim version As Long = JsonLong(_meta, "version")
		Dim total As Long = _entries.Count
		Dim bytes As Long = JsonLong(_meta, "totalSize")
		Dim chunks As Long = JsonLong(_meta, "chunkFiles")
		Dim folder As VpkFolderData = GetFolder(_currentDir)
		Dim folderText As String = If(folder Is Nothing OrElse folder.FullPath.Length = 0, "<root>", "/" & folder.FullPath)
		If JsonBool(_meta, "isVpkMod") Then
			Dim modName As String = JsonText(_meta, "modName")
			lblInfo.Text = "SourceBox VPKMOD" & If(modName.Length > 0, "  |  " & modName, "") & "  |  内嵌 VPK v" & version.ToString(CultureInfo.InvariantCulture) & "  |  " & total.ToString("N0", CultureInfo.InvariantCulture) & " 个文件  |  解压后 " & FormatSize(bytes) & "  |  " & folderText & "：" & folder.TotalCount.ToString("N0", CultureInfo.InvariantCulture) & " 个文件"
		Else
			lblInfo.Text = "VPK v" & version.ToString(CultureInfo.InvariantCulture) & "  |  " & total.ToString("N0", CultureInfo.InvariantCulture) & " 个文件  |  解压后 " & FormatSize(bytes) & "  |  分块 " & chunks.ToString(CultureInfo.InvariantCulture) & " 个  |  " & If(JsonBool(_meta, "isSigned"), "已签名", "未签名") & "  |  " & folderText & "：" & folder.TotalCount.ToString("N0", CultureInfo.InvariantCulture) & " 个文件"
		End If
	End Sub

	Private Shared Function QueryMatches(ByVal path As String, ByVal q As String) As Boolean
		If q.IndexOfAny(New Char() {"*"c, "?"c}) >= 0 Then
			Dim pattern As String = "^" & Regex.Escape(q).Replace("\*", ".*").Replace("\?", ".") & "$"
			Return Regex.IsMatch(path, pattern, RegexOptions.IgnoreCase)
		End If
		Return path.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
	End Function

	Private Sub OnSearchChanged(ByVal sender As Object, ByVal e As EventArgs)
		If _suppressSearch Then Return
		btnClearSearch.Enabled = _loaded AndAlso txtSearch.TextLength > 0
		If _loading OrElse Not _loaded Then Return
		Dim q As String = txtSearch.Text.Trim()
		If q.Length = 0 Then
			_showingSearch = False
			ShowFolder(_currentDir)
			UpdateFolderSummary()
			Return
		End If
		_showingSearch = True
		Dim matched As New List(Of VpkEntryData)()
		Dim totalMatch As Integer = 0
		Const MaxDisplay As Integer = 10000
		For Each en As VpkEntryData In _entries
			If QueryMatches(en.Path, q) OrElse QueryMatches(en.Name, q) Then
				totalMatch += 1
				If matched.Count < MaxDisplay Then matched.Add(en)
			End If
		Next
		listFiles.BeginUpdate()
		Try
			listFiles.Items.Clear()
			For Each en As VpkEntryData In matched
				listFiles.Items.Add(MakeFileRow(en))
			Next
		Finally
			listFiles.EndUpdate()
		End Try
		SortList()
		RefreshButtons()
		If totalMatch > MaxDisplay Then
			lblInfo.Text = "搜索 """ & q & """：匹配 " & totalMatch.ToString("N0", CultureInfo.InvariantCulture) & " 个，仅显示前 " & MaxDisplay.ToString("N0", CultureInfo.InvariantCulture) & " 个（可输入更精确的关键词）"
		Else
			lblInfo.Text = "搜索 """ & q & """：匹配 " & totalMatch.ToString("N0", CultureInfo.InvariantCulture) & " 个文件"
		End If
	End Sub

	Private Sub OnClearSearch(ByVal sender As Object, ByVal e As EventArgs)
		txtSearch.Text = ""
		OnSearchChanged(txtSearch, EventArgs.Empty)
	End Sub

	Private Sub OnListMouseDown(ByVal sender As Object, ByVal e As MouseEventArgs)
		If e.Button <> MouseButtons.Right Then Return
		Dim hit As ListViewHitTestInfo = listFiles.HitTest(e.Location)
		If hit IsNot Nothing AndAlso hit.Item IsNot Nothing Then
			If Not hit.Item.Selected Then hit.Item.Selected = True
			hit.Item.Focused = True
		End If
	End Sub

	Private Sub OnTreeNodeMouseClick(ByVal sender As Object, ByVal e As TreeNodeMouseClickEventArgs)
		If e.Node IsNot Nothing AndAlso e.Button = MouseButtons.Right Then treeDirs.SelectedNode = e.Node
	End Sub

	Private Sub OnTreeNodeDoubleClick(ByVal sender As Object, ByVal e As TreeNodeMouseClickEventArgs)
		If e.Node Is Nothing Then Return
		If e.Node.IsExpanded Then e.Node.Collapse() Else e.Node.Expand()
	End Sub

	Private Sub OnFileActivate(ByVal sender As Object, ByVal e As EventArgs)
		If listFiles.SelectedItems.Count = 0 Then Return
		Dim folder As VpkFolderData = TryCast(listFiles.SelectedItems(0).Tag, VpkFolderData)
		If folder IsNot Nothing Then
			NavigateToFolder(folder.FullPath, True)
			Return
		End If
		OnPreviewSelected(sender, e)
	End Sub

	Private Function SelectedEntry() As VpkEntryData
		If listFiles.SelectedItems.Count = 0 Then Return Nothing
		Return TryCast(listFiles.SelectedItems(0).Tag, VpkEntryData)
	End Function

	Private Sub OnCopyPath(ByVal sender As Object, ByVal e As EventArgs)
		Dim en As VpkEntryData = SelectedEntry()
		If en Is Nothing Then Return
		Clipboard.SetText(en.Path)
		AppendLog("已复制路径：" & en.Path)
	End Sub

	Private Sub OnCopyCrc(ByVal sender As Object, ByVal e As EventArgs)
		Dim en As VpkEntryData = SelectedEntry()
		If en Is Nothing Then Return
		Clipboard.SetText(en.Crc32)
		AppendLog("已复制 CRC32：" & en.Crc32)
	End Sub

	Private Sub OnFileProperties(ByVal sender As Object, ByVal e As EventArgs)
		If listFiles.SelectedItems.Count = 0 Then Return
		Dim tag As Object = listFiles.SelectedItems(0).Tag
		Dim en As VpkEntryData = TryCast(tag, VpkEntryData)
		Dim sb As New StringBuilder()
		If en IsNot Nothing Then
			sb.AppendLine("文件：" & en.Path)
			sb.AppendLine("类型：" & en.Kind)
			sb.AppendLine("大小：" & en.Size.ToString("N0", CultureInfo.InvariantCulture) & " 字节（" & FormatSize(en.Size) & "）")
			sb.AppendLine("存储大小：" & en.Stored.ToString("N0", CultureInfo.InvariantCulture) & " 字节")
			sb.AppendLine("CRC32：" & en.Crc32)
			sb.AppendLine("Archive：" & en.Archive.ToString(CultureInfo.InvariantCulture))
			sb.AppendLine("Offset：" & en.Offset.ToString(CultureInfo.InvariantCulture))
		Else
			Dim folder As VpkFolderData = TryCast(tag, VpkFolderData)
			If folder Is Nothing Then Return
			sb.AppendLine("文件夹：/" & folder.FullPath)
			sb.AppendLine("文件数（含子目录）：" & folder.TotalCount.ToString("N0", CultureInfo.InvariantCulture))
			sb.AppendLine("总大小：" & folder.TotalSize.ToString("N0", CultureInfo.InvariantCulture) & " 字节（" & FormatSize(folder.TotalSize) & "）")
		End If
		MessageBox.Show(Me.FindForm(), sb.ToString(), "属性", MessageBoxButtons.OK, MessageBoxIcon.Information)
	End Sub

	Private Function ExtractOneToTemp(ByVal en As VpkEntryData, ByRef errorText As String) As String
		Dim tempRoot As String = Path.Combine(GetWritableToolsRoot(), "VpkPreview")
		Dim tempDir As String = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"))
		Directory.CreateDirectory(tempDir)
		Dim listFile As String = Path.Combine(tempDir, "_entry.txt")
		File.WriteAllLines(listFile, New String() {en.Path}, New UTF8Encoding(False))
		Dim ok As Boolean = False
		Dim helperErr As String = ""
		Dim exitCode As Integer = RunHelper("--extract-list " & QuoteArg(_vpkPath) & " " & QuoteArg(tempDir) & " " & QuoteArg(listFile), Sub(msg As Dictionary(Of String, Object))
			Dim kind As String = JsonText(msg, "type")
			If kind = "done" Then
				ok = JsonLong(msg, "succeeded") > 0
			ElseIf kind = "error" Then
				helperErr = JsonText(msg, "message")
			End If
		End Sub, helperErr)
		Dim extracted As String = Path.Combine(tempDir, en.Path.Replace("/"c, Path.DirectorySeparatorChar))
		If ok AndAlso File.Exists(extracted) Then Return extracted
		If errorText.Length = 0 Then
			If helperErr.Length > 0 Then
				errorText = helperErr
			Else
				errorText = "helper exit code " & exitCode.ToString(CultureInfo.InvariantCulture)
			End If
		End If
		Return ""
	End Function

	Private Sub OnPreviewSelected(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded Then Return
		Dim en As VpkEntryData = SelectedEntry()
		If en Is Nothing Then
			ShowWarn("请先在列表里选中要预览的文件。")
			Return
		End If
		SetBusy(True)
		Try
			If IsCompiledModel(en.Name) OrElse IsAnimationResource(en.Name) Then
				AppendLog("正在打开 Source 2 官方渲染器 3D 预览：" & en.Path)
				Dim viewerOut As String = ""
				Dim viewerErr As String = ""
				Dim viewerCode As Integer = RunViewport3D(en.Path, viewerOut, viewerErr)
				LogVrfOutput("  3D: ", viewerOut)
				LogVrfOutput("  3D 错误: ", viewerErr)
				If viewerCode = 0 Then
					AppendLog("3D 预览窗口已关闭。")
				Else
					AppendLog("3D 渲染器退出码：" & viewerCode.ToString(CultureInfo.InvariantCulture) & "（详情见上方日志）")
				End If
				Return
			End If
			If IsCompiledResource(en.Name) Then
				Dim vrfTemp As String = CreateVrfTempDir("smd_vrf_preview_")
				Try
					AppendLog("正在用 ValveResourceFormat 反编译：" & en.Path)
					Dim stdOut As String = ""
					Dim stdErr As String = ""
					Dim args As String = "-i " & QuoteArg(_vpkPath) & " -f " & QuoteArg(en.Path) & " -d -o " & QuoteArg(vrfTemp) & " -q"
					Dim code As Integer = RunVrfBackend(args, stdOut, stdErr)
					LogVrfOutput("  VRF: ", stdOut)
					LogVrfOutput("  VRF 错误: ", stdErr)
					If code = 0 Then
						Dim preview As String = FindDecompilePreview(vrfTemp, Path.GetExtension(en.Name).ToLowerInvariant())
						If preview.Length > 0 Then
							ShowBuiltInPreview(CloneEntryForPreview(en, preview), preview)
							AppendLog("Source 2 反编译预览完成：" & Path.GetFileName(preview))
							Return
						End If
					End If
					AppendLog("VRF 未生成可预览文件（退出码 " & code.ToString(CultureInfo.InvariantCulture) & "），改用原始预览。")
				Catch ex As Exception
					AppendLog("VRF 反编译预览失败：" & ex.Message & "；改用原始预览。")
				Finally
					Try
						Directory.Delete(vrfTemp, True)
					Catch
					End Try
				End Try
			End If
			AppendLog("正在解出预览文件：" & en.Path)
			Dim errText As String = ""
			Dim file As String = ExtractOneToTemp(en, errText)
			If file.Length = 0 Then
				AppendLog("预览失败：" & errText)
				ShowWarn("无法解出文件：" & errText)
				Return
			End If
			ShowBuiltInPreview(en, file)
			AppendLog("已在内置预览窗口打开：" & en.Path)
		Catch ex As Exception
			AppendLog("预览失败：" & ex.Message)
			ShowWarn("无法打开预览：" & ex.Message & vbCrLf & "该类型可能没有关联的查看器，可改用 [提取选中] 或 [另存为]。")
		Finally
			SetBusy(False)
		End Try
	End Sub

	Private Shared Sub AddUniqueValue(ByVal list As List(Of String), ByVal value As String)
		For Each existing As String In list
			If existing.Equals(value, StringComparison.OrdinalIgnoreCase) Then Return
		Next
		list.Add(value)
	End Sub

	Private Shared Function ReadBraceBlock(ByVal text As String, ByVal openIndex As Integer) As String
		Dim depth As Integer = 0
		Dim inString As Boolean = False
		Dim escaped As Boolean = False
		For i As Integer = openIndex To text.Length - 1
			Dim ch As Char = text(i)
			If inString Then
				If escaped Then
					escaped = False
				ElseIf ch = "\"c Then
					escaped = True
				ElseIf ch = ControlChars.Quote Then
					inString = False
				End If
			ElseIf ch = ControlChars.Quote Then
				inString = True
			ElseIf ch = "{"c Then
				depth += 1
			ElseIf ch = "}"c Then
				depth -= 1
				If depth = 0 Then Return text.Substring(openIndex, i - openIndex + 1)
			End If
		Next
		Return ""
	End Function

	Private Shared Function GetSoundEventDefinition(ByVal text As String, ByVal eventName As String) As String
		Dim escapedName As String = Regex.Escape(eventName)
		Dim pattern As String = "(?m)^[ \t]*" & escapedName & "[ \t]*=[ \t]*\r?\n?[ \t]*\{"
		Dim m As Match = Regex.Match(text, pattern)
		If Not m.Success Then
			pattern = "(?m)^[ \t]*""" & escapedName & """[ \t]*=[ \t]*\r?\n?[ \t]*\{"
			m = Regex.Match(text, pattern)
		End If
		If Not m.Success Then Return ""
		Dim openIndex As Integer = text.IndexOf("{"c, m.Index)
		If openIndex < 0 Then Return ""
		Return ReadBraceBlock(text, openIndex)
	End Function

	Private Shared Function ParseAnimationSoundEvents(ByVal clipText As String) As List(Of AnimationSoundEventData)
		Dim result As New List(Of AnimationSoundEventData)()
		Dim current As AnimationSoundEventData = Nothing
		For Each rawLine As String In clipText.Replace(vbCrLf, vbLf).Split(ControlChars.Lf)
			Dim line As String = rawLine.Trim()
			If current Is Nothing Then
				If line.StartsWith("_class = """, StringComparison.Ordinal) AndAlso line.IndexOf("Sound", StringComparison.OrdinalIgnoreCase) >= 0 Then
					current = New AnimationSoundEventData()
				End If
			Else
				Dim m As Match = Regex.Match(line, "^m_flStartTime\s*=\s*([-+0-9.Ee]+)")
				If m.Success Then
					Dim parsed As Double
					If Double.TryParse(m.Groups(1).Value, NumberStyles.Float, CultureInfo.InvariantCulture, parsed) Then current.StartFrame = parsed
				End If
				m = Regex.Match(line, "^m_flDuration\s*=\s*([-+0-9.Ee]+)")
				If m.Success Then
					Dim parsed As Double
					If Double.TryParse(m.Groups(1).Value, NumberStyles.Float, CultureInfo.InvariantCulture, parsed) Then current.DurationFrames = parsed
				End If
				m = Regex.Match(line, "^m_relevance\s*=\s*""([^""]*)""")
				If m.Success Then current.Relevance = m.Groups(1).Value
				m = Regex.Match(line, "^m_name\s*=\s*""([^""]*)""")
				If m.Success Then current.Name = m.Groups(1).Value
				If line = "}" OrElse line = "}," Then
					If current.Name.Length > 0 Then result.Add(current)
					current = Nothing
				End If
			End If
		Next
		Return result
	End Function

	Private Shared Function ExtractVsndReferences(ByVal definitionBlock As String) As List(Of String)
		Dim result As New List(Of String)()
		For Each m As Match In Regex.Matches(definitionBlock, """([^""\r\n]+\.vsnd)""", RegexOptions.IgnoreCase)
			Dim p As String = m.Groups(1).Value.Replace("\", "/")
			If Not p.EndsWith(".vsnd", StringComparison.OrdinalIgnoreCase) Then Continue For
			AddUniqueValue(result, p & "_c")
		Next
		Return result
	End Function

	Private Function FindSoundEventFiles(ByVal eventName As String, ByVal tableTexts As Dictionary(Of String, String), ByVal resolved As Dictionary(Of String, List(Of String)), ByVal depth As Integer) As List(Of String)
		If resolved.ContainsKey(eventName) Then Return resolved(eventName)
		Dim result As New List(Of String)()
		If depth > 8 Then
			resolved(eventName) = result
			Return result
		End If

		Dim searchOut As String = ""
		Dim searchErr As String = ""
		Dim searchCode As Integer = RunVrfBackend("-i " & QuoteArg(_vpkPath) & " --vpk_search " & QuoteArg(eventName) & " -e vsndevts_c", searchOut, searchErr)
		Dim candidates As New List(Of String)()
		If searchCode = 0 Then
			For Each rawLine As String In searchOut.Replace(vbCrLf, vbLf).Split(ControlChars.Lf)
				Dim line As String = rawLine.Trim()
				If line.EndsWith(".vsndevts_c", StringComparison.OrdinalIgnoreCase) Then AddUniqueValue(candidates, line)
			Next
		End If

		For Each tablePath As String In candidates
			If Not tableTexts.ContainsKey(tablePath) Then
				Dim tableOut As String = ""
				Dim tableErr As String = ""
				Dim tableCode As Integer = RunVrfBackend("-i " & QuoteArg(_vpkPath) & " -f " & QuoteArg(tablePath) & " -o -", tableOut, tableErr)
				If tableCode = 0 Then
					tableTexts(tablePath) = tableOut
				Else
					AppendLog("  无法读取声音事件定义表 " & tablePath & "（退出码 " & tableCode.ToString(CultureInfo.InvariantCulture) & "）")
				End If
			End If
			If Not tableTexts.ContainsKey(tablePath) Then Continue For
			Dim definition As String = GetSoundEventDefinition(tableTexts(tablePath), eventName)
			If definition.Length = 0 Then Continue For

			For Each vsndPath As String In ExtractVsndReferences(definition)
				AddUniqueValue(result, vsndPath)
			Next
			Dim baseMatch As Match = Regex.Match(definition, "(?m)^[ \t]*base[ \t]*=[ \t]*""([^""]+)""")
			If baseMatch.Success Then
				Dim baseName As String = baseMatch.Groups(1).Value
				If Not baseName.Equals(eventName, StringComparison.OrdinalIgnoreCase) Then
					For Each vsndPath As String In FindSoundEventFiles(baseName, tableTexts, resolved, depth + 1)
						AddUniqueValue(result, vsndPath)
					Next
				End If
			End If
			resolved(eventName) = result
			Return result
		Next

		AppendLog("  未找到声音事件定义：" & eventName)
		resolved(eventName) = result
		Return result
	End Function

	Private Function ExportAnimationAudioToStaging(ByVal en As VpkEntryData, ByVal staging As String) As Integer
		Dim clipOut As String = ""
		Dim clipErr As String = ""
		Dim clipCode As Integer = RunVrfBackend("-i " & QuoteArg(_vpkPath) & " -f " & QuoteArg(en.Path) & " -o -", clipOut, clipErr)
		If clipCode <> 0 Then
			AppendLog("  读取动作事件失败（退出码 " & clipCode.ToString(CultureInfo.InvariantCulture) & "）：" & clipErr.Trim())
			Return 0
		End If
		Dim soundEvents As List(Of AnimationSoundEventData) = ParseAnimationSoundEvents(clipOut)
		If soundEvents.Count = 0 Then
			AppendLog("  该动作没有绑定音频事件（CNmClipDocEvent_Sound）。")
			Return 0
		End If

		Dim tableTexts As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
		Dim resolved As New Dictionary(Of String, List(Of String))(StringComparer.OrdinalIgnoreCase)
		Dim uniqueSources As New List(Of String)()
		For Each soundEvent As AnimationSoundEventData In soundEvents
			Dim files As List(Of String) = FindSoundEventFiles(soundEvent.Name, tableTexts, resolved, 0)
			For Each vsndPath As String In files
				AddUniqueValue(soundEvent.Files, vsndPath)
				AddUniqueValue(uniqueSources, vsndPath)
			Next
			If soundEvent.Files.Count = 0 Then
				AppendLog("  声音事件 " & soundEvent.Name & "：未解析到 VSND 音频文件")
			Else
				AppendLog("  声音事件 " & soundEvent.Name & "（第 " & soundEvent.StartFrame.ToString("0.###", CultureInfo.InvariantCulture) & " 帧）：" & soundEvent.Files.Count.ToString(CultureInfo.InvariantCulture) & " 个音频")
			End If
		Next
		If uniqueSources.Count = 0 Then
			AppendLog("  没有可导出的动作音频。")
			Return 0
		End If

		Dim rawDir As String = Path.Combine(staging, "_audio_raw_" & Guid.NewGuid().ToString("N"))
		Directory.CreateDirectory(rawDir)
		Try
			Dim index As Integer = 0
			While index < uniqueSources.Count
				Dim batch As New List(Of String)()
				Dim joinedLength As Integer = 0
				While index < uniqueSources.Count AndAlso batch.Count < 40 AndAlso (batch.Count = 0 OrElse joinedLength + uniqueSources(index).Length < 6000)
					batch.Add(uniqueSources(index))
					joinedLength += uniqueSources(index).Length + 1
					index += 1
				End While
				Dim audioOut As String = ""
				Dim audioErr As String = ""
				Dim args As String = "-i " & QuoteArg(_vpkPath) & " -f " & QuoteArg(String.Join(",", batch.ToArray())) & " -d -o " & QuoteArg(rawDir) & " -q"
				Dim audioCode As Integer = RunVrfBackend(args, audioOut, audioErr)
				LogVrfOutput("  VRF 音频: ", audioOut)
				If audioErr.Trim().Length > 0 Then LogVrfOutput("  VRF 音频错误: ", audioErr)
				If audioCode <> 0 Then AppendLog("  音频解出退出码：" & audioCode.ToString(CultureInfo.InvariantCulture))
			End While

			Dim glbs As String() = Directory.GetFiles(staging, "*.glb", SearchOption.AllDirectories)
			Dim glbDir As String = If(glbs.Length > 0, Path.GetDirectoryName(glbs(0)), staging)
			Dim audioDir As String = Path.Combine(glbDir, Path.GetFileNameWithoutExtension(en.Name) & "_audio")
			Directory.CreateDirectory(audioDir)
			Dim copied As Integer = 0
			Dim usedNames As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
			Dim fileMap As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
			For Each sourcePath As String In uniqueSources
				Dim relative As String = sourcePath.Replace("/", "\")
				If relative.EndsWith("_c", StringComparison.OrdinalIgnoreCase) Then relative = relative.Substring(0, relative.Length - 2)
				Dim rawWav As String = Path.Combine(rawDir, Path.ChangeExtension(relative, ".wav"))
				If Not File.Exists(rawWav) Then
					AppendLog("  未找到解出的 WAV：" & sourcePath)
					Continue For
				End If
				Dim stem As String = Path.GetFileNameWithoutExtension(rawWav)
				Dim fileName As String = stem & ".wav"
				Dim suffix As Integer = 2
				While usedNames.Contains(fileName)
					fileName = stem & "_" & suffix.ToString(CultureInfo.InvariantCulture) & ".wav"
					suffix += 1
				End While
				usedNames.Add(fileName)
				File.Copy(rawWav, Path.Combine(audioDir, fileName), True)
				fileMap(sourcePath) = fileName
				copied += 1
			Next

			Dim manifest As New Dictionary(Of String, Object)()
			manifest("clip") = en.Path
			manifest("audio_dir") = Path.GetFileName(audioDir)
			manifest("time_unit") = "CNmClipDocument frame units (m_flStartTime / m_flDuration)"
			Dim eventList As New List(Of Object)()
			For Each soundEvent As AnimationSoundEventData In soundEvents
				Dim item As New Dictionary(Of String, Object)()
				item("event") = soundEvent.Name
				item("start_frame") = soundEvent.StartFrame
				item("duration_frames") = soundEvent.DurationFrames
				item("relevance") = soundEvent.Relevance
				Dim sources As New List(Of Object)()
				Dim files As New List(Of Object)()
				For Each sourcePath As String In soundEvent.Files
					sources.Add(sourcePath)
					If fileMap.ContainsKey(sourcePath) Then files.Add(fileMap(sourcePath))
				Next
				item("sources") = sources
				item("files") = files
				eventList.Add(item)
			Next
			manifest("events") = eventList
			File.WriteAllText(Path.Combine(audioDir, "audio_events.json"), _js.Serialize(manifest), New UTF8Encoding(False))
			Dim fps As Double = 30.0
			If glbs.Length > 0 Then fps = ReadGlbAnimationFps(glbs(0))
			Dim qcPath As String = WriteSource1QcFragment(en, soundEvents, audioDir, fps)
			AppendLog("  已导出动作音频 " & copied.ToString(CultureInfo.InvariantCulture) & " 个 WAV（事件 " & soundEvents.Count.ToString(CultureInfo.InvariantCulture) & " 个），输出子目录：" & audioDir)
			AppendLog("  已生成起源1 模型 QC 片段（" & fps.ToString("0.###", CultureInfo.InvariantCulture) & " fps）：" & qcPath)
			Return copied
		Finally
			Try
				Directory.Delete(rawDir, True)
			Catch
			End Try
		End Try
	End Function

	Private Function ReadGlbAnimationFps(ByVal glbPath As String) As Double
		Dim fallback As Double = 30.0
		Try
			Dim bytes As Byte() = File.ReadAllBytes(glbPath)
			If bytes.Length < 20 Then Return fallback
			Dim jsonLength As Integer = BitConverter.ToInt32(bytes, 12)
			If jsonLength <= 0 OrElse 20 + jsonLength > bytes.Length Then Return fallback
			Dim root As Dictionary(Of String, Object) = TryCast(_js.DeserializeObject(Encoding.UTF8.GetString(bytes, 20, jsonLength)), Dictionary(Of String, Object))
			If root Is Nothing OrElse Not root.ContainsKey("animations") OrElse Not root.ContainsKey("accessors") Then Return fallback
			Dim animations As Object() = TryCast(root("animations"), Object())
			Dim accessors As Object() = TryCast(root("accessors"), Object())
			If animations Is Nothing OrElse accessors Is Nothing OrElse animations.Length = 0 Then Return fallback
			Dim animation As Dictionary(Of String, Object) = TryCast(animations(0), Dictionary(Of String, Object))
			If animation Is Nothing OrElse Not animation.ContainsKey("samplers") Then Return fallback
			Dim samplers As Object() = TryCast(animation("samplers"), Object())
			If samplers Is Nothing Then Return fallback
			Dim maxCount As Integer = 0
			Dim duration As Double = 0.0
			For Each samplerObject As Object In samplers
				Dim sampler As Dictionary(Of String, Object) = TryCast(samplerObject, Dictionary(Of String, Object))
				If sampler Is Nothing OrElse Not sampler.ContainsKey("input") Then Continue For
				Dim inputIndex As Integer = Convert.ToInt32(sampler("input"), CultureInfo.InvariantCulture)
				If inputIndex < 0 OrElse inputIndex >= accessors.Length Then Continue For
				Dim accessor As Dictionary(Of String, Object) = TryCast(accessors(inputIndex), Dictionary(Of String, Object))
				If accessor Is Nothing OrElse Not accessor.ContainsKey("count") Then Continue For
				Dim count As Integer = Convert.ToInt32(accessor("count"), CultureInfo.InvariantCulture)
				If count > maxCount Then maxCount = count
				If accessor.ContainsKey("max") Then
					Dim maximum As Object() = TryCast(accessor("max"), Object())
					If maximum IsNot Nothing AndAlso maximum.Length > 0 Then
						Dim t As Double = Convert.ToDouble(maximum(0), CultureInfo.InvariantCulture)
						If t > duration Then duration = t
					End If
				End If
			Next
			If maxCount > 1 AndAlso duration > 0.0 Then
				Dim fps As Double = (maxCount - 1) / duration
				If fps > 0.1 AndAlso fps < 1000.0 Then Return fps
			End If
		Catch
		End Try
		Return fallback
	End Function

	Private Shared Function WriteSource1QcFragment(ByVal en As VpkEntryData, ByVal soundEvents As List(Of AnimationSoundEventData), ByVal audioDir As String, ByVal fps As Double) As String
		Dim clipStem As String = Path.GetFileNameWithoutExtension(en.Name)
		Dim sequenceName As String = Regex.Replace(clipStem, "[^A-Za-z0-9_]+", "_")
		Dim inv As CultureInfo = CultureInfo.InvariantCulture
		Dim sb As New StringBuilder()
		sb.AppendLine("// Auto-generated by SMD Merge Tool")
		sb.AppendLine("// Clip: " & en.Path)
		sb.AppendLine("// Frame numbers are zero-based clip frames; timing follows the exported GLB (" & fps.ToString("0.###", inv) & " fps).")
		sb.AppendLine("// Copy this sequence block into your Source 1 model QC and change the SMD path if needed.")
		sb.AppendLine("// AE_CL_PLAYSOUND is event 5004 in Source 1; use { event 5004 <frame> ""<event>"" } if your compiler does not know the name.")
		sb.AppendLine("// The referenced sound events must already be loaded by a precached game_sounds script.")
		sb.AppendLine("$sequence """ & sequenceName & """ {")
		sb.AppendLine("    ""anims\" & clipStem & ".smd""")
		sb.AppendLine("    fps " & fps.ToString("0.###", inv))
		For Each soundEvent As AnimationSoundEventData In soundEvents
			Dim frame As Integer = CInt(Math.Round(soundEvent.StartFrame, MidpointRounding.AwayFromZero))
			sb.AppendLine("    { event AE_CL_PLAYSOUND " & frame.ToString(inv) & " """ & soundEvent.Name.Replace("""", "") & """ }")
		Next
		sb.AppendLine("}")
		Dim qcPath As String = Path.Combine(audioDir, clipStem & "_events.qc")
		File.WriteAllText(qcPath, sb.ToString(), New UTF8Encoding(False))
		Return qcPath
	End Function

	Private Sub CollectCompiledTargets(ByVal folder As VpkFolderData, ByVal targets As List(Of VpkEntryData), ByVal seen As HashSet(Of String), ByRef skipped As Integer)
		If folder Is Nothing Then Return
		For Each en As VpkEntryData In folder.Files
			If IsCompiledResource(en.Name) Then
				If seen.Add(en.Path) Then targets.Add(en)
			Else
				skipped += 1
			End If
		Next
		For Each child As VpkFolderData In folder.ChildFolders.Values
			CollectCompiledTargets(child, targets, seen, skipped)
		Next
	End Sub

	Private Function GetSelectedDecompileTargets(ByRef skipped As Integer) As List(Of VpkEntryData)
		Dim targets As New List(Of VpkEntryData)()
		Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
		For Each it As ListViewItem In listFiles.SelectedItems
			Dim en As VpkEntryData = TryCast(it.Tag, VpkEntryData)
			If en IsNot Nothing Then
				If IsCompiledResource(en.Name) Then
					If seen.Add(en.Path) Then targets.Add(en)
				Else
					skipped += 1
				End If
			Else
				Dim folder As VpkFolderData = TryCast(it.Tag, VpkFolderData)
				If folder IsNot Nothing Then CollectCompiledTargets(folder, targets, seen, skipped)
			End If
		Next
		targets.Sort(Function(a, b) String.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase))
		Return targets
	End Function

	Private Shared Function FindBatchFallbackDir() As String
		Dim fallback As String = Path.Combine(GetWritableToolsRoot(), "VrfOutput", DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) & "_batch")
		Directory.CreateDirectory(fallback)
		Return fallback
	End Function

	Private Function DecompileBatchCore(ByVal targets As List(Of VpkEntryData), ByVal requestedOutDir As String, ByVal exportAudio As Boolean, ByRef finalDir As String, ByRef copiedFiles As Integer, ByRef failures As List(Of String)) As Integer
		finalDir = requestedOutDir
		copiedFiles = 0
		failures = New List(Of String)()
		Dim succeeded As Integer = 0
		Dim fallbackUsed As Boolean = False
		Try
			Directory.CreateDirectory(finalDir)
		Catch ex As Exception
			finalDir = FindBatchFallbackDir()
			fallbackUsed = True
			AppendLog("所选目录不可写：" & ex.Message)
			AppendLog("已自动改存至可写目录：" & finalDir)
		End Try
		AppendLog("开始批量反编译 " & targets.Count.ToString("N0", CultureInfo.InvariantCulture) & " 个 Source 2 编译资源 → " & finalDir)
		For idx As Integer = 0 To targets.Count - 1
			Dim en As VpkEntryData = targets(idx)
			Dim progressPrefix As String = "[" & (idx + 1).ToString(CultureInfo.InvariantCulture) & "/" & targets.Count.ToString(CultureInfo.InvariantCulture) & "] "
			lblInfo.Text = "正在批量反编译 (" & (idx + 1).ToString(CultureInfo.InvariantCulture) & "/" & targets.Count.ToString(CultureInfo.InvariantCulture) & ")：" & en.Path
			lblInfo.Refresh()
			Application.DoEvents()
			Dim staging As String = ""
			Try
				staging = CreateVrfTempDir("smd_vrf_batch_")
				AppendLog(progressPrefix & en.Path)
				Dim isModel As Boolean = IsCompiledModel(en.Name)
				Dim isAnimation As Boolean = IsAnimationResource(en.Name)
				Dim isClip As Boolean = IsAnimationClipResource(en.Name)
				Dim args As String = "-i " & QuoteArg(_vpkPath) & " -f " & QuoteArg(en.Path)
				If isModel OrElse isAnimation Then
					args &= " -o " & QuoteArg(staging) & " --gltf_export_format glb --gltf_export_materials --gltf_export_animations -q"
					If isAnimation Then
						AppendLog("  模式：Source 2 动作导出 glTF/GLB")
						If isClip AndAlso exportAudio Then AppendLog("  选项：同时导出动作音频（WAV + audio_events.json + 起源1 QC 片段）")
					Else
						AppendLog("  模式：Source 2 模型导出 glTF/GLB（含材质、动画）")
					End If
				Else
					args &= " -d -o " & QuoteArg(staging) & " -q"
					AppendLog("  模式：Source 2 资源反编译")
				End If
				Dim stdOut As String = ""
				Dim stdErr As String = ""
				Dim code As Integer = RunVrfBackend(args, stdOut, stdErr)
				If code <> 0 Then
					failures.Add(en.Path & "（退出码 " & code.ToString(CultureInfo.InvariantCulture) & "）")
					AppendLog(progressPrefix & "失败，退出码：" & code.ToString(CultureInfo.InvariantCulture))
					LogVrfOutput("  VRF: ", stdOut)
					LogVrfOutput("  VRF 错误: ", stdErr)
					Continue For
				End If
				If isAnimation AndAlso isClip AndAlso exportAudio Then
					Try
						ExportAnimationAudioToStaging(en, staging)
					Catch audioEx As Exception
						AppendLog("  动作音频导出失败（GLB 已导出）：" & audioEx.Message)
					End Try
				End If
				Try
					copiedFiles += CopyDirectoryTree(staging, finalDir)
				Catch copyEx As Exception
					If Not fallbackUsed AndAlso finalDir.Equals(requestedOutDir, StringComparison.OrdinalIgnoreCase) Then
						finalDir = FindBatchFallbackDir()
						fallbackUsed = True
						AppendLog("所选目录不可写：" & copyEx.Message)
						AppendLog("已自动改存至可写目录：" & finalDir)
						copiedFiles += CopyDirectoryTree(staging, finalDir)
					Else
						Throw
					End If
				End Try
				succeeded += 1
				AppendLog(progressPrefix & "完成")
			Catch ex As Exception
				failures.Add(en.Path & "（" & ex.Message & "）")
				AppendLog(progressPrefix & "失败：" & ex.Message)
			Finally
				If staging.Length > 0 Then
					Try
						Directory.Delete(staging, True)
					Catch
					End Try
				End If
			End Try
		Next
		Return succeeded
	End Function

	Private Sub OnDecompileSelected(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded Then Return
		Dim skipped As Integer = 0
		Dim targets As List(Of VpkEntryData) = GetSelectedDecompileTargets(skipped)
		If targets.Count = 0 Then
			If listFiles.SelectedItems.Count = 0 Then
				ShowWarn("请先在列表里选中要反编译的文件。")
			Else
				ShowWarn("选中的项目里没有可反编译的 Source 2 编译资源（.v*_c）。" & vbCrLf & "普通文件可改用 [提取选中] 或 [另存为]。")
			End If
			Return
		End If
		If targets.Count > 1 Then
			DecompileBatch(targets, skipped)
			Return
		End If
		DecompileSingleEntry(targets(0))
	End Sub

	Private Sub DecompileSingleEntry(ByVal en As VpkEntryData)
		If Not IsCompiledResource(en.Name) Then
			ShowWarn("所选文件不是 Source 2 编译资源。" & vbCrLf & "支持 .vmdl_c、.vmat_c、.vtex_c 等 VRF 可反编译资源；普通文件可另存后用系统程序打开。")
			Return
		End If
		Dim isModel As Boolean = IsCompiledModel(en.Name)
		Dim isAnimation As Boolean = IsAnimationResource(en.Name)
		SetBusy(True)
		Try
			Using dlg As New FolderBrowserDialog()
				dlg.Description = If(isAnimation, "选择 glTF 动作反编译输出文件夹", If(isModel, "选择 glTF 模型反编译输出文件夹", "选择 Source 2 反编译输出文件夹"))
				dlg.ShowNewFolderButton = True
				Try
					Dim initial As String = Path.GetDirectoryName(_sourceVpkPath)
					If initial IsNot Nothing AndAlso Directory.Exists(initial) Then dlg.SelectedPath = initial
				Catch
				End Try
				If dlg.ShowDialog(Me.FindForm()) <> DialogResult.OK Then Return
				Dim outDir As String = dlg.SelectedPath
				Dim staging As String = CreateVrfTempDir("smd_vrf_output_")
				Try
					AppendLog("开始 VRF 反编译：" & en.Path)
					Dim args As String = "-i " & QuoteArg(_vpkPath) & " -f " & QuoteArg(en.Path)
					If isModel OrElse isAnimation Then
						args &= " -o " & QuoteArg(staging) & " --gltf_export_format glb --gltf_export_materials --gltf_export_animations -q"
						If isAnimation Then
							AppendLog("  模式：Source 2 动作导出 glTF/GLB")
							If IsAnimationClipResource(en.Name) AndAlso chkAnimationAudio.Checked Then
								AppendLog("  选项：同时导出动作对应的音频（WAV + audio_events.json + 起源1 QC 片段）")
							End If
						Else
							AppendLog("  模式：Source 2 模型导出 glTF/GLB（含材质、动画）")
						End If
					Else
						args &= " -d -o " & QuoteArg(staging) & " -q"
						AppendLog("  模式：Source 2 资源反编译")
					End If
					Dim stdOut As String = ""
					Dim stdErr As String = ""
					Dim code As Integer = RunVrfBackend(args, stdOut, stdErr)
					LogVrfOutput("  VRF: ", stdOut)
					LogVrfOutput("  VRF 错误: ", stdErr)
					If code = 0 Then
						If isAnimation AndAlso IsAnimationClipResource(en.Name) AndAlso chkAnimationAudio.Checked Then
							Try
								ExportAnimationAudioToStaging(en, staging)
							Catch audioEx As Exception
								AppendLog("动作音频导出失败（GLB 已导出）：" & audioEx.Message)
							End Try
						End If
						Dim finalDir As String = outDir
						Dim copied As Integer = 0
						Dim fallbackReason As String = ""
						Try
							copied = CopyDirectoryTree(staging, outDir)
						Catch copyEx As Exception
							fallbackReason = copyEx.Message
							finalDir = Path.Combine(GetWritableToolsRoot(), "VrfOutput", DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) & "_" & Path.GetFileName(en.Path))
							copied = CopyDirectoryTree(staging, finalDir)
							AppendLog("所选目录不可写：" & fallbackReason)
							AppendLog("已自动改存至可写目录：" & finalDir)
						End Try
						AppendLog("VRF 反编译完成，共输出 " & copied.ToString(CultureInfo.InvariantCulture) & " 个文件，输出目录：" & finalDir)
						If fallbackReason.Length = 0 Then
							MessageBox.Show(Me.FindForm(), "反编译完成，共输出 " & copied.ToString(CultureInfo.InvariantCulture) & " 个文件。" & vbCrLf & "输出目录：" & finalDir, "Source 2 反编译", MessageBoxButtons.OK, MessageBoxIcon.Information)
						Else
							MessageBox.Show(Me.FindForm(), "反编译已完成，但所选目录不可写，已自动保存到：" & vbCrLf & finalDir & vbCrLf & "共 " & copied.ToString(CultureInfo.InvariantCulture) & " 个文件。" & vbCrLf & "原因：" & fallbackReason, "Source 2 反编译", MessageBoxButtons.OK, MessageBoxIcon.Information)
						End If
					Else
						AppendLog("VRF 反编译失败，退出码：" & code.ToString(CultureInfo.InvariantCulture))
						ShowWarn("VRF 反编译失败（退出码 " & code.ToString(CultureInfo.InvariantCulture) & "）。" & vbCrLf & "详情见操作日志。")
					End If
				Finally
					Try
						Directory.Delete(staging, True)
					Catch
					End Try
				End Try
			End Using
		Catch ex As Exception
			AppendLog("VRF 反编译失败：" & ex.Message)
			ShowWarn("VRF 反编译失败：" & ex.Message)
		Finally
			SetBusy(False)
		End Try
	End Sub

	Private Sub DecompileBatch(ByVal targets As List(Of VpkEntryData), ByVal skipped As Integer)
		SetBusy(True)
		Try
			Using dlg As New FolderBrowserDialog()
				dlg.Description = "选择批量反编译输出根文件夹（保留 VPK 内部目录结构）"
				dlg.ShowNewFolderButton = True
				Try
					Dim initial As String = Path.GetDirectoryName(_sourceVpkPath)
					If initial IsNot Nothing AndAlso Directory.Exists(initial) Then dlg.SelectedPath = initial
				Catch
				End Try
				If dlg.ShowDialog(Me.FindForm()) <> DialogResult.OK Then Return
				Dim outDir As String = dlg.SelectedPath
				Dim confirm As String = "将批量反编译 " & targets.Count.ToString("N0", CultureInfo.InvariantCulture) & " 个 Source 2 编译资源。"
				If skipped > 0 Then confirm &= vbCrLf & "忽略 " & skipped.ToString("N0", CultureInfo.InvariantCulture) & " 个非编译条目。"
				confirm &= vbCrLf & "保留 VPK 内部目录结构，同名文件会被覆盖。" & vbCrLf & vbCrLf & "输出目录：" & outDir & vbCrLf & vbCrLf & "是否继续？"
				If MessageBox.Show(Me.FindForm(), confirm, "批量反编译", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
				AppendLog("=== 批量反编译：" & targets.Count.ToString("N0", CultureInfo.InvariantCulture) & " 个编译资源 ===")
				If chkAnimationAudio.Checked Then AppendLog("  已启用：动作片段同时导出对应音频与起源1 QC 片段")
				Dim finalDir As String = ""
				Dim copiedFiles As Integer = 0
				Dim failures As List(Of String) = Nothing
				Dim succeeded As Integer = DecompileBatchCore(targets, outDir, chkAnimationAudio.Checked, finalDir, copiedFiles, failures)
				Dim failed As Integer = targets.Count - succeeded
				Dim summary As String = "批量反编译结束：成功 " & succeeded.ToString("N0", CultureInfo.InvariantCulture) & " 个，失败 " & failed.ToString("N0", CultureInfo.InvariantCulture) & " 个"
				If skipped > 0 Then summary &= "，忽略 " & skipped.ToString("N0", CultureInfo.InvariantCulture) & " 个非编译条目"
				summary &= "；共输出 " & copiedFiles.ToString("N0", CultureInfo.InvariantCulture) & " 个文件。" & vbCrLf & "输出目录：" & finalDir
				AppendLog(summary.Replace(vbCrLf, " "))
				For Each failure As String In failures
					AppendLog("  失败：" & failure)
				Next
				If failed > 0 Then
					summary &= vbCrLf & vbCrLf & "失败明细：" & vbCrLf & String.Join(vbCrLf, failures.GetRange(0, Math.Min(10, failures.Count)).ToArray())
					If failures.Count > 10 Then summary &= vbCrLf & "……其余失败项见操作日志。"
				End If
				MessageBox.Show(Me.FindForm(), summary, "批量反编译", MessageBoxButtons.OK, If(failed = 0, MessageBoxIcon.Information, MessageBoxIcon.Warning))
			End Using
		Catch ex As Exception
			AppendLog("批量反编译失败：" & ex.Message)
			ShowWarn("批量反编译失败：" & ex.Message)
		Finally
			SetBusy(False)
			If Not _showingSearch Then UpdateFolderSummary()
		End Try
	End Sub

	Private Sub OnSaveSelectedAs(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded Then Return
		Dim en As VpkEntryData = SelectedEntry()
		If en Is Nothing Then
			ShowWarn("请先在列表里选中要另存的文件。")
			Return
		End If
		Using dlg As New SaveFileDialog()
			dlg.Title = "将 VPK 条目另存为"
			dlg.FileName = en.Name
			dlg.Filter = "所有文件 (*.*)|*.*"
			If dlg.ShowDialog(Me.FindForm()) <> DialogResult.OK Then Return
			SetBusy(True)
			Try
				Dim errText As String = ""
				Dim tempFile As String = ExtractOneToTemp(en, errText)
				If tempFile.Length = 0 Then
					AppendLog("另存为失败：" & errText)
					ShowWarn("另存为失败：" & errText)
					Return
				End If
				System.IO.File.Copy(tempFile, dlg.FileName, True)
				AppendLog("已另存为：" & dlg.FileName)
			Catch ex As Exception
				AppendLog("另存为失败：" & ex.Message)
				ShowWarn("另存为失败：" & ex.Message)
			Finally
				SetBusy(False)
			End Try
		End Using
	End Sub

	Private Sub OnOpenAdvancedViewer(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded Then Return
		Dim en As VpkEntryData = SelectedEntry()
		If en Is Nothing Then
			ShowWarn("请先在列表里选中要打开的文件。")
			Return
		End If
		SetBusy(True)
		Try
			Dim errText As String = ""
			Dim viewer As String = ExtractOneToTemp(en, errText)
			If viewer.Length = 0 Then
				AppendLog("打开失败：" & errText)
				ShowWarn("无法解出文件：" & errText)
				Return
			End If
			Dim psi As New ProcessStartInfo()
			psi.FileName = viewer
			psi.UseShellExecute = True
			psi.WorkingDirectory = Path.GetDirectoryName(viewer)
			Process.Start(psi)
			AppendLog("已用系统关联程序打开：" & en.Path)
		Catch ex As Exception
			AppendLog("打开失败：" & ex.Message)
			ShowWarn("无法打开：" & ex.Message & vbCrLf & "可改用 [内置预览]、[提取选中] 或 [另存为]。")
		Finally
			SetBusy(False)
		End Try
	End Sub

	Private Sub ShowBuiltInPreview(ByVal en As VpkEntryData, ByVal tempFile As String)
		Dim f As New Form()
		f.Text = "VPK 内置预览 - " & en.Path
		f.StartPosition = FormStartPosition.CenterParent
		f.ShowIcon = False
		f.ShowInTaskbar = False
		f.Size = New Size(920, 680)
		f.MinimumSize = New Size(640, 420)
		f.BackColor = SystemColors.Control

		Dim top As New Panel()
		top.Dock = DockStyle.Top
		top.Height = 42
		top.Padding = New Padding(8, 7, 8, 7)
		Dim info As New Label()
		info.AutoSize = False
		info.Dock = DockStyle.Fill
		info.TextAlign = ContentAlignment.MiddleLeft
		info.Text = en.Path & "    " & FormatSize(en.Size) & "    CRC32 " & en.Crc32
		Dim closeBtn As New Button()
		closeBtn.Text = "关闭"
		closeBtn.Dock = DockStyle.Right
		closeBtn.Width = 88
		AddHandler closeBtn.Click, Sub(s, ev) f.Close()
		top.Controls.Add(info)
		top.Controls.Add(closeBtn)

		Dim body As New Panel()
		body.Dock = DockStyle.Fill
		body.Padding = New Padding(8)
		f.Controls.Add(body)
		f.Controls.Add(top)

		Dim ext As String = Path.GetExtension(en.Name).ToLowerInvariant()
		Dim shown As Boolean = False
		Dim imageExts As String() = {".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico", ".tif", ".tiff", ".wmf", ".emf"}
		If Array.IndexOf(imageExts, ext) >= 0 Then
			Try
				Using fs As New FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
					Using img As Image = Image.FromStream(fs)
						Dim pic As New PictureBox()
						pic.Dock = DockStyle.Fill
						pic.BackColor = Color.FromArgb(40, 40, 40)
						pic.SizeMode = PictureBoxSizeMode.Zoom
						pic.Image = New Bitmap(img)
						body.Controls.Add(pic)
						shown = True
					End Using
				End Using
			Catch
				shown = False
			End Try
		End If

		If Not shown Then
			Dim isText As Boolean = False
			Dim bytes As Byte() = System.IO.File.ReadAllBytes(tempFile)
			Dim checkLen As Integer = Math.Min(bytes.Length, 4096)
			If checkLen > 0 Then
				isText = True
				For i As Integer = 0 To checkLen - 1
					If bytes(i) = 0 Then
						isText = False
						Exit For
					End If
				Next
			End If
			Dim rtb As New RichTextBox()
			rtb.Dock = DockStyle.Fill
			rtb.ReadOnly = True
			rtb.BackColor = Color.White
			rtb.Font = New Font("Consolas", 10.0F)
			rtb.WordWrap = False
			rtb.ScrollBars = RichTextBoxScrollBars.Both
			If isText Then
				Dim take As Integer = Math.Min(bytes.Length, 2097152)
				rtb.Text = Encoding.UTF8.GetString(bytes, 0, take)
				If bytes.Length > take Then rtb.AppendText(vbCrLf & vbCrLf & "… 文件较大，仅显示前 2 MB。请提取/另存后查看完整内容。")
			Else
				Dim take As Integer = Math.Min(bytes.Length, 65536)
				Dim sb As New StringBuilder()
				sb.AppendLine("二进制内容（显示前 " & FormatSize(take) & "，共 " & FormatSize(bytes.Length) & "）")
				sb.AppendLine()
				For off As Integer = 0 To take - 1 Step 16
					Dim slice As Integer = Math.Min(16, take - off)
					sb.Append(off.ToString("X8")).Append("  ")
					Dim hex As New StringBuilder()
					Dim asc As New StringBuilder()
					For j As Integer = 0 To slice - 1
						Dim b As Byte = bytes(off + j)
						hex.Append(b.ToString("X2")).Append(" "c)
						If b >= 32 AndAlso b < 127 Then asc.Append(ChrW(b)) Else asc.Append("."c)
					Next
					sb.Append(hex.ToString().PadRight(48)).Append(asc.ToString()).AppendLine()
				Next
				rtb.Text = sb.ToString()
			End If
			body.Controls.Add(rtb)
		End If
		f.ShowDialog(Me.FindForm())
		f.Dispose()
	End Sub

	Private Function ChooseFolder() As String
		Using d As New FolderBrowserDialog()
			d.Description = "选择解压到的文件夹（会按 VPK 内部目录结构写文件）"
			d.ShowNewFolderButton = True
			If d.ShowDialog(Me.FindForm()) = DialogResult.OK Then Return d.SelectedPath
		End Using
		Return ""
	End Function

	Private Sub CollectFolderEntries(ByVal folder As VpkFolderData, ByVal names As HashSet(Of String))
		If folder Is Nothing Then Return
		For Each en As VpkEntryData In folder.Files
			names.Add(en.Path)
		Next
		For Each child As VpkFolderData In folder.ChildFolders.Values
			CollectFolderEntries(child, names)
		Next
	End Sub

	Private Sub OnExtractSelected(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded Then Return
		If listFiles.SelectedItems.Count = 0 Then
			ShowWarn("请先在列表里选中要提取的文件或文件夹。")
			Return
		End If
		Dim paths As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
		For Each it As ListViewItem In listFiles.SelectedItems
			Dim en As VpkEntryData = TryCast(it.Tag, VpkEntryData)
			If en IsNot Nothing Then paths.Add(en.Path)
			Dim folder As VpkFolderData = TryCast(it.Tag, VpkFolderData)
			If folder IsNot Nothing Then CollectFolderEntries(folder, paths)
		Next
		If paths.Count = 0 Then Return
		Dim outDir As String = ChooseFolder()
		If outDir.Length = 0 Then Return
		Dim list As New List(Of String)(paths)
		list.Sort(StringComparer.OrdinalIgnoreCase)
		ExtractPaths(list, outDir)
	End Sub

	Private Sub OnExtractAll(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded Then Return
		If _entries.Count = 0 Then
			ShowWarn("这个 VPK 中没有文件。")
			Return
		End If
		Dim outDir As String = ChooseFolder()
		If outDir.Length = 0 Then Return
		If MessageBox.Show(Me.FindForm(), "将提取全部 " & _entries.Count.ToString("N0", CultureInfo.InvariantCulture) & " 个文件到：" & vbCrLf & outDir & vbCrLf & vbCrLf & "同名文件会被覆盖，是否继续？", "全部提取", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
		Dim paths As New List(Of String)(_entries.Count)
		For Each en As VpkEntryData In _entries
			paths.Add(en.Path)
		Next
		ExtractPaths(paths, outDir)
	End Sub

	Private Sub ExtractPaths(ByVal paths As List(Of String), ByVal outDir As String)
		Dim tempListRoot As String = Path.Combine(GetWritableToolsRoot(), "VpkLists")
		Directory.CreateDirectory(tempListRoot)
		Dim tempList As String = Path.Combine(tempListRoot, "smd_vpk_" & Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) & "_" & Guid.NewGuid().ToString("N") & ".txt")
		SetBusy(True)
		Try
			If Directory.Exists(outDir) AndAlso Directory.GetFileSystemEntries(outDir).Length > 0 Then
				If MessageBox.Show(Me.FindForm(), "目标文件夹不是空的，同名文件会被覆盖。继续？", "提取", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
			End If
			File.WriteAllLines(tempList, paths.ToArray(), New UTF8Encoding(False))
			Dim doneMsg As Dictionary(Of String, Object) = Nothing
			Dim helperError As String = ""
			Dim firstErrors As New List(Of String)()
			AppendLog("开始提取 " & paths.Count.ToString("N0", CultureInfo.InvariantCulture) & " 个文件 → " & outDir)
			lblInfo.Text = "正在提取 0 / " & paths.Count.ToString("N0", CultureInfo.InvariantCulture) & "..."
			Dim args As String = "--extract-list " & QuoteArg(_vpkPath) & " " & QuoteArg(outDir) & " " & QuoteArg(tempList)
			Dim exitCode As Integer = RunHelper(args, Sub(msg As Dictionary(Of String, Object))
				Dim kind As String = JsonText(msg, "type")
				If kind = "progress" Then
					Dim done As Long = JsonLong(msg, "done")
					Dim total As Long = JsonLong(msg, "total")
					If done = 1 OrElse done Mod 25 = 0 OrElse done = total Then
						lblInfo.Text = "正在提取 " & done.ToString("N0", CultureInfo.InvariantCulture) & " / " & total.ToString("N0", CultureInfo.InvariantCulture) & "：" & JsonText(msg, "path")
						lblInfo.Refresh()
						Application.DoEvents()
					End If
					If Not JsonBool(msg, "ok") AndAlso firstErrors.Count < 5 Then firstErrors.Add(JsonText(msg, "path") & "：" & JsonText(msg, "error"))
				ElseIf kind = "done" Then
					doneMsg = msg
				ElseIf kind = "error" Then
					helperError = JsonText(msg, "message")
				End If
			End Sub, helperError)
			If doneMsg IsNot Nothing Then
				Dim succeeded As Long = JsonLong(doneMsg, "succeeded")
				Dim failed As Long = JsonLong(doneMsg, "failed")
				AppendLog("提取结束：成功 " & succeeded.ToString("N0", CultureInfo.InvariantCulture) & " 个，失败 " & failed.ToString("N0", CultureInfo.InvariantCulture) & " 个。")
				For Each line As String In firstErrors
					AppendLog("  失败：" & line)
				Next
				MessageBox.Show(Me.FindForm(), "提取完成：成功 " & succeeded.ToString("N0", CultureInfo.InvariantCulture) & " 个，失败 " & failed.ToString("N0", CultureInfo.InvariantCulture) & " 个。", "VPK 查看器", MessageBoxButtons.OK, If(failed = 0, MessageBoxIcon.Information, MessageBoxIcon.Warning))
			Else
				If helperError.Length = 0 Then helperError = "helper exit code " & exitCode.ToString(CultureInfo.InvariantCulture)
				AppendLog("提取失败：" & helperError)
				ShowWarn("提取失败：" & helperError)
			End If
		Catch ex As Exception
			AppendLog("提取失败：" & ex.Message)
			ShowWarn("提取失败：" & ex.Message)
		Finally
			Try
				If File.Exists(tempList) Then File.Delete(tempList)
			Catch
			End Try
			SetBusy(False)
			If Not _showingSearch Then UpdateFolderSummary()
		End Try
	End Sub

	Private Sub OnVerifyVpk(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded Then Return
		SetBusy(True)
		Try
			AppendLog("开始校验 VPK（签名 / 哈希 / CRC）...")
			lblInfo.Text = "正在校验 VPK..."
			Dim helperError As String = ""
			Dim finished As Boolean = False
			Dim exitCode As Integer = RunHelper("--verify " & QuoteArg(_vpkPath), Sub(msg As Dictionary(Of String, Object))
				Dim kind As String = JsonText(msg, "type")
				If kind = "progress" Then
					Dim message As String = JsonText(msg, "message")
					If message.Length > 0 Then
						lblInfo.Text = "校验：" & message
						lblInfo.Refresh()
						Application.DoEvents()
						If message.Length <= 200 Then AppendLog("  " & message)
					End If
				ElseIf kind = "done" Then
					finished = JsonBool(msg, "verified")
				ElseIf kind = "error" Then
					helperError = JsonText(msg, "message")
				End If
			End Sub, helperError)
			If finished Then
				AppendLog("校验完成：通过。")
				MessageBox.Show(Me.FindForm(), "VPK 校验通过。", "VPK 查看器", MessageBoxButtons.OK, MessageBoxIcon.Information)
			Else
				If helperError.Length = 0 Then helperError = "helper exit code " & exitCode.ToString(CultureInfo.InvariantCulture)
				AppendLog("校验失败：" & helperError)
				ShowWarn("VPK 校验失败：" & helperError)
			End If
		Catch ex As Exception
			AppendLog("校验失败：" & ex.Message)
			ShowWarn("VPK 校验失败：" & ex.Message)
		Finally
			SetBusy(False)
			If Not _showingSearch Then UpdateFolderSummary()
		End Try
	End Sub

	Private Sub OnTreeExtractFolder(ByVal sender As Object, ByVal e As EventArgs)
		If _loading OrElse Not _loaded OrElse treeDirs.SelectedNode Is Nothing Then Return
		Dim key As String = TryCast(treeDirs.SelectedNode.Tag, String)
		Dim folder As VpkFolderData = GetFolder(key)
		If folder Is Nothing Then Return
		Dim paths As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
		CollectFolderEntries(folder, paths)
		If paths.Count = 0 Then
			ShowWarn("该文件夹中没有文件。")
			Return
		End If
		Dim outDir As String = ChooseFolder()
		If outDir.Length = 0 Then Return
		Dim list As New List(Of String)(paths)
		list.Sort(StringComparer.OrdinalIgnoreCase)
		ExtractPaths(list, outDir)
	End Sub

	Private Sub OnTreeCopyPath(ByVal sender As Object, ByVal e As EventArgs)
		If treeDirs.SelectedNode Is Nothing Then Return
		Dim key As String = TryCast(treeDirs.SelectedNode.Tag, String)
		If key Is Nothing Then key = ""
		Clipboard.SetText(If(key.Length = 0, "<root>", "/" & key))
		AppendLog("已复制文件夹路径：" & If(key.Length = 0, "<root>", "/" & key))
	End Sub

	Private Sub OnTreeExpandAll(ByVal sender As Object, ByVal e As EventArgs)
		If treeDirs.Nodes.Count > 0 Then treeDirs.Nodes(0).ExpandAll()
	End Sub

	Private Sub OnTreeCollapseAll(ByVal sender As Object, ByVal e As EventArgs)
		If treeDirs.Nodes.Count > 0 Then treeDirs.Nodes(0).Collapse(True)
	End Sub

	Private Sub OnTreeRefresh(ByVal sender As Object, ByVal e As EventArgs)
		If Not _loading AndAlso _loaded Then LoadVpk(_sourceVpkPath)
	End Sub
End Class
