Imports System
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Globalization
Imports System.IO
Imports System.Windows.Forms

' SMD 工具页签（拼接 / 手臂重定向 / 手臂合并）
' 界面控件按 Crowbar 现有 UserControl 的风格手工创建：
' 标准 GroupBox + Label + TextBox + Button，系统默认字体与配色。

Public MustInherit Class SmdToolBase
	Inherits UserControl

	Protected logBox As TextBox

	Protected Sub New()
		' 先设为 Crowbar 主窗体的原始客户区大小，再创建带 Anchor 的子控件。
		' 否则 UserControl 默认 150x150 会让右侧/底部锚点的基准全部算错，导致控件超出窗体边界。
		Me.Size = New Size(792, 572)
		Me.Dock = DockStyle.Fill
		Me.BackColor = SystemColors.Control
		Me.Font = New Font("Microsoft Sans Serif", 8.25F, FontStyle.Regular, GraphicsUnit.Point, CByte(0))
	End Sub

	Protected Function AddGroup(ByVal parent As Control, ByVal text As String, ByVal x As Integer, ByVal y As Integer, ByVal w As Integer, ByVal h As Integer) As GroupBox
		Dim g As New GroupBox()
		g.Text = text
		g.Location = New Point(x, y)
		g.Size = New Size(w, h)
		g.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
		parent.Controls.Add(g)
		Return g
	End Function

	Protected Sub AddLabel(ByVal parent As Control, ByVal text As String, ByVal x As Integer, ByVal y As Integer)
		Dim l As New Label()
		l.AutoSize = True
		l.Location = New Point(x, y)
		l.Text = text
		parent.Controls.Add(l)
	End Sub

	Protected Function AddFileBox(ByVal parent As Control, ByVal y As Integer, ByVal title As String, ByVal browseHandler As EventHandler) As TextBox
		AddLabel(parent, title, 14, y + 3)
		Dim tb As New TextBox()
		tb.Location = New Point(132, y)
		tb.Size = New Size(496, 22)
		tb.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
		parent.Controls.Add(tb)
		' Crowbar 原版路径行的两个按钮：Browse...（64x23）与 Goto（43x23），汉化为“浏览...”和“转到”。
		Dim bBrowse As New Button()
		bBrowse.Text = "浏览..."
		bBrowse.Location = New Point(636, y - 1)
		bBrowse.Size = New Size(64, 23)
		bBrowse.Anchor = AnchorStyles.Top Or AnchorStyles.Right
		bBrowse.UseVisualStyleBackColor = True
		AddHandler bBrowse.Click, browseHandler
		parent.Controls.Add(bBrowse)
		Dim bGoto As New Button()
		bGoto.Text = "转到"
		bGoto.Location = New Point(706, y - 1)
		bGoto.Size = New Size(43, 23)
		bGoto.Anchor = AnchorStyles.Top Or AnchorStyles.Right
		bGoto.UseVisualStyleBackColor = True
		bGoto.Tag = tb
		AddHandler bGoto.Click, AddressOf OnGotoClick
		parent.Controls.Add(bGoto)
		Return tb
	End Function

	Protected Function AddRunButton(ByVal text As String, ByVal clickHandler As EventHandler) As Button
		Dim b As New Button()
		b.Text = text
		b.Location = New Point(12, 0)
		b.Size = New Size(100, 26)
		b.UseVisualStyleBackColor = True
		AddHandler b.Click, clickHandler
		Me.Controls.Add(b)
		Return b
	End Function

	Protected Sub AddLogGroup(ByVal y As Integer, ByVal h As Integer)
		Dim g As GroupBox = AddGroup(Me, "操作日志", 12, y, 760, h)
		g.Anchor = AnchorStyles.Top Or AnchorStyles.Bottom Or AnchorStyles.Left Or AnchorStyles.Right
		logBox = New TextBox()
		logBox.Multiline = True
		logBox.ReadOnly = True
		logBox.ScrollBars = ScrollBars.Vertical
		logBox.BackColor = SystemColors.Control
		logBox.Font = New Font("Courier New", 8.25F, FontStyle.Regular, GraphicsUnit.Point, CByte(0))
		logBox.Location = New Point(10, 20)
		logBox.Size = New Size(740, h - 32)
		logBox.Anchor = AnchorStyles.Top Or AnchorStyles.Bottom Or AnchorStyles.Left Or AnchorStyles.Right
		g.Controls.Add(logBox)
	End Sub

	Protected Sub AppendLog(ByVal msg As String)
		If logBox Is Nothing Then Return
		logBox.AppendText(msg & vbCrLf)
		logBox.SelectionStart = logBox.TextLength
		logBox.ScrollToCaret()
		Application.DoEvents()
	End Sub

	Protected Function BrowseOpen(ByVal tb As TextBox, ByVal title As String) As Boolean
		Using d As New OpenFileDialog()
			d.Title = title
			d.Filter = "SMD 文件 (*.smd)|*.smd|所有文件 (*.*)|*.*"
			Try
				Dim cur As String = tb.Text.Trim()
				If cur.Length > 0 Then
					Dim dir As String = Path.GetDirectoryName(cur)
					If dir IsNot Nothing AndAlso Directory.Exists(dir) Then d.InitialDirectory = dir
				End If
			Catch
			End Try
			If d.ShowDialog(Me.FindForm()) = DialogResult.OK Then
				tb.Text = d.FileName
				Return True
			End If
		End Using
		Return False
	End Function

	Protected Function BrowseSave(ByVal tb As TextBox, ByVal title As String) As Boolean
		Using d As New SaveFileDialog()
			d.Title = title
			d.Filter = "SMD 文件 (*.smd)|*.smd|所有文件 (*.*)|*.*"
			d.DefaultExt = "smd"
			d.AddExtension = True
			d.OverwritePrompt = True
			Try
				Dim cur As String = tb.Text.Trim()
				If cur.Length > 0 Then
					Dim dir As String = Path.GetDirectoryName(cur)
					If dir IsNot Nothing AndAlso Directory.Exists(dir) Then d.InitialDirectory = dir
					d.FileName = Path.GetFileName(cur)
				End If
			Catch
			End Try
			If d.ShowDialog(Me.FindForm()) = DialogResult.OK Then
				tb.Text = d.FileName
				Return True
			End If
		End Using
		Return False
	End Function

	Protected Sub ShowWarn(ByVal text As String)
		MessageBox.Show(Me.FindForm(), text, "SMD 工具", MessageBoxButtons.OK, MessageBoxIcon.Warning)
	End Sub

	' “转到”：与 Crowbar 的 Goto 按钮一致，用资源管理器定位/打开对应文件所在位置。
	Protected Sub OnGotoClick(ByVal sender As Object, ByVal e As EventArgs)
		Dim btn As Button = TryCast(sender, Button)
		If btn Is Nothing Then Return
		Dim tb As TextBox = TryCast(btn.Tag, TextBox)
		If tb Is Nothing Then Return
		Dim p As String = tb.Text.Trim()
		If p.Length = 0 Then Return
		Try
			FileManager.OpenWindowsExplorer(p)
		Catch ex As Exception
			ShowWarn("打开位置失败：" & ex.Message)
		End Try
	End Sub
End Class


Public Class SmdMergeUserControl
	Inherits SmdToolBase

	Private baseBox As TextBox
	Private mechBox As TextBox
	Private bodyBox As TextBox
	Private outBox As TextBox
	Private scaleBox As TextBox
	Private runBtn As Button

	Public Sub New()
		MyBase.New()
		Dim gIn As GroupBox = AddGroup(Me, "输入文件", 12, 12, 760, 142)
		baseBox = AddFileBox(gIn, 24, "主骨骼（基底）:", New EventHandler(AddressOf OnBrowseBase))
		mechBox = AddFileBox(gIn, 56, "机件动画:", New EventHandler(AddressOf OnBrowseMech))
		bodyBox = AddFileBox(gIn, 88, "身体动画:", New EventHandler(AddressOf OnBrowseBody))

		Dim gOut As GroupBox = AddGroup(Me, "输出", 12, 162, 760, 84)
		outBox = AddFileBox(gOut, 24, "输出 SMD:", New EventHandler(AddressOf OnBrowseOut))
		AddLabel(gOut, "位置放大:", 14, 55)
		scaleBox = New TextBox()
		scaleBox.Location = New Point(132, 52)
		scaleBox.Size = New Size(80, 22)
		scaleBox.Text = "1"
		gOut.Controls.Add(scaleBox)
		AddLabel(gOut, "倍（只缩放骨骼位置，旋转不变）", 222, 55)

		runBtn = AddRunButton("开始拼接", New EventHandler(AddressOf OnRun))
		runBtn.Location = New Point(12, 254)

		AddLogGroup(288, 246)
	End Sub

	Private Sub OnBrowseBase(ByVal sender As Object, ByVal e As EventArgs)
		If BrowseOpen(baseBox, "选择主骨骼 / 基底 SMD") Then
			If outBox.Text.Trim().Length = 0 Then outBox.Text = SmdMergeApp.DefaultOutput(baseBox.Text.Trim())
		End If
	End Sub

	Private Sub OnBrowseMech(ByVal sender As Object, ByVal e As EventArgs)
		BrowseOpen(mechBox, "选择机件动画 SMD")
	End Sub

	Private Sub OnBrowseBody(ByVal sender As Object, ByVal e As EventArgs)
		BrowseOpen(bodyBox, "选择身体动画 SMD")
	End Sub

	Private Sub OnBrowseOut(ByVal sender As Object, ByVal e As EventArgs)
		BrowseSave(outBox, "选择输出 SMD")
	End Sub

	Private Sub OnRun(ByVal sender As Object, ByVal e As EventArgs)
		Dim basePath As String = baseBox.Text.Trim()
		Dim mechPath As String = mechBox.Text.Trim()
		Dim bodyPath As String = bodyBox.Text.Trim()
		If basePath.Length = 0 OrElse mechPath.Length = 0 OrElse bodyPath.Length = 0 Then
			ShowWarn("请选择三个输入文件：主骨骼、机件动画、身体动画。")
			Return
		End If
		Dim scale As Double
		If Not Double.TryParse(scaleBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, scale) OrElse scale <= 0.0 Then
			ShowWarn("位置放大倍数必须是大于 0 的数字。")
			Return
		End If
		Dim outp As String = outBox.Text.Trim()
		If outp.Length = 0 Then
			outp = SmdMergeApp.DefaultOutput(basePath)
			outBox.Text = outp
		End If
		outp = SmdMergeApp.EnsureSmdExt(outp)
		outBox.Text = outp
		Dim files As New List(Of String)()
		files.Add(basePath)
		files.Add(mechPath)
		files.Add(bodyPath)
		files.Add(outp)
		runBtn.Enabled = False
		Try
			AppendLog("开始拼接: " & DateTime.Now.ToString("HH:mm:ss"))
			Dim code As Integer = SmdMergeApp.MergeFiles(files, scale, Sub(msg As String) AppendLog(msg))
			If code = 0 Then AppendLog("完成。") Else AppendLog("拼接失败（返回码 " & code.ToString() & "）。")
		Catch ex As Exception
			AppendLog("错误: " & ex.Message)
		Finally
			runBtn.Enabled = True
		End Try
	End Sub
End Class


Public Class SmdAttachUserControl
	Inherits SmdToolBase

	Private gloveBox As TextBox
	Private testBox As TextBox
	Private outBox As TextBox
	Private alignChk As CheckBox
	Private runBtn As Button

	Public Sub New()
		MyBase.New()
		Dim gIn As GroupBox = AddGroup(Me, "输入文件", 12, 12, 760, 92)
		gloveBox = AddFileBox(gIn, 24, "手套 / 袖子模型:", New EventHandler(AddressOf OnBrowseGlove))
		testBox = AddFileBox(gIn, 56, "目标骨架:", New EventHandler(AddressOf OnBrowseTest))

		Dim gOut As GroupBox = AddGroup(Me, "输出", 12, 112, 760, 92)
		outBox = AddFileBox(gOut, 24, "输出 SMD:", New EventHandler(AddressOf OnBrowseOut))
		alignChk = New CheckBox()
		alignChk.Text = "将手套/袖子对齐到目标骨架姿势（逐骨骼世界矩阵）"
		alignChk.AutoSize = True
		alignChk.Checked = True
		alignChk.Location = New Point(132, 56)
		gOut.Controls.Add(alignChk)

		runBtn = AddRunButton("开始合并", New EventHandler(AddressOf OnRun))
		runBtn.Location = New Point(12, 212)

		AddLogGroup(246, 288)
	End Sub

	Private Sub OnBrowseGlove(ByVal sender As Object, ByVal e As EventArgs)
		If BrowseOpen(gloveBox, "选择手套 / 袖子模型 SMD") Then
			If outBox.Text.Trim().Length = 0 Then outBox.Text = SmdMergeApp.DefaultAttachOutput(gloveBox.Text.Trim())
		End If
	End Sub

	Private Sub OnBrowseTest(ByVal sender As Object, ByVal e As EventArgs)
		BrowseOpen(testBox, "选择目标骨架 SMD")
	End Sub

	Private Sub OnBrowseOut(ByVal sender As Object, ByVal e As EventArgs)
		BrowseSave(outBox, "选择输出 SMD")
	End Sub

	Private Sub OnRun(ByVal sender As Object, ByVal e As EventArgs)
		Dim glovePath As String = gloveBox.Text.Trim()
		Dim testPath As String = testBox.Text.Trim()
		If glovePath.Length = 0 OrElse testPath.Length = 0 Then
			ShowWarn("请选择手套/袖子模型和目标骨架两个文件。")
			Return
		End If
		Dim outp As String = outBox.Text.Trim()
		If outp.Length = 0 Then
			outp = SmdMergeApp.DefaultAttachOutput(glovePath)
			outBox.Text = outp
		End If
		outp = SmdMergeApp.EnsureSmdExt(outp)
		outBox.Text = outp
		runBtn.Enabled = False
		Try
			AppendLog("开始手臂合并: " & DateTime.Now.ToString("HH:mm:ss"))
			GloveAttach.Run(glovePath, testPath, outp, alignChk.Checked, Sub(msg As String) AppendLog(msg))
			AppendLog("完成。")
		Catch ex As Exception
			AppendLog("错误: " & ex.Message)
		Finally
			runBtn.Enabled = True
		End Try
	End Sub
End Class
