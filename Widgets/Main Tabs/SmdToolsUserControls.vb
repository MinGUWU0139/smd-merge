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
			' 多选 GLB 时文本框里是用 | 分隔的列表，转到按钮定位到第一个输入。
			Dim first As String = p.Split(New Char() {"|"c}, 2)(0).Trim()
			FileManager.OpenWindowsExplorer(first)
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


' GLB 动作 -> SMD 转换（内嵌 glb2smd.dll，离线转换）
Public Class SmdGlbUserControl
	Inherits SmdToolBase

	Private glbBox As TextBox
	Private outDirBox As TextBox
	Private fpsBox As NumericUpDown
	Private runBtn As Button
	Private addFolderBtn As Button
	Private includeSubdirsBox As CheckBox
	Private lastAutoOut As String = String.Empty

	Public Sub New()
		MyBase.New()
		Dim gIn As GroupBox = AddGroup(Me, "输入文件", 12, 12, 760, 94)
		glbBox = AddFileBox(gIn, 24, "GLB 文件列表:", New EventHandler(AddressOf OnBrowseGlb))
		' 浏览按钮支持多选 GLB；也可以追加整个文件夹，包含子文件夹时递归收集所有 .glb。
		addFolderBtn = New Button()
		addFolderBtn.Text = "添加文件夹..."
		addFolderBtn.Location = New Point(132, 50)
		addFolderBtn.Size = New Size(108, 23)
		addFolderBtn.Anchor = AnchorStyles.Top Or AnchorStyles.Left
		addFolderBtn.UseVisualStyleBackColor = True
		AddHandler addFolderBtn.Click, AddressOf OnAddFolder
		gIn.Controls.Add(addFolderBtn)
		includeSubdirsBox = New CheckBox()
		includeSubdirsBox.Text = "包含子文件夹"
		includeSubdirsBox.Location = New Point(250, 53)
		includeSubdirsBox.AutoSize = True
		includeSubdirsBox.Checked = True
		gIn.Controls.Add(includeSubdirsBox)
		AddLabel(gIn, "可多选 GLB；批量输入用 | 分隔", 382, 54)

		Dim gOut As GroupBox = AddGroup(Me, "输出", 12, 116, 760, 92)
		outDirBox = AddFileBox(gOut, 24, "输出文件夹:", New EventHandler(AddressOf OnBrowseOutDir))
		AddLabel(gOut, "帧率 (FPS):", 14, 59)
		fpsBox = New NumericUpDown()
		fpsBox.Location = New Point(132, 55)
		fpsBox.Size = New Size(80, 22)
		fpsBox.Minimum = 1
		fpsBox.Maximum = 240
		fpsBox.DecimalPlaces = 0
		fpsBox.Value = 24
		gOut.Controls.Add(fpsBox)
		AddLabel(gOut, "（按此帧率对 GLB 动画采样并生成 SMD）", 222, 59)
		AddLabel(gOut, "批量：每文件单独子目录", 536, 59)

		runBtn = AddRunButton("开始转换", New EventHandler(AddressOf OnRun))
		runBtn.Location = New Point(12, 216)

		AddLogGroup(250, 298)
	End Sub

	Private Function DefaultOutputDir(ByVal glbPath As String) As String
		Try
			Dim dir As String = Path.GetDirectoryName(glbPath)
			Dim stem As String = Path.GetFileNameWithoutExtension(glbPath)
			If Not String.IsNullOrEmpty(dir) AndAlso Not String.IsNullOrEmpty(stem) Then
				Return Path.Combine(dir, stem & "_smd")
			End If
		Catch
		End Try
		Return String.Empty
	End Function

	Private Function FirstInputPart(ByVal text As String) As String
		For Each part As String In text.Split(New Char() {"|"c}, StringSplitOptions.RemoveEmptyEntries)
			Dim p As String = part.Trim()
			If p.Length >= 2 AndAlso p.Chars(0) = """"c AndAlso p.Chars(p.Length - 1) = """"c Then
				p = p.Substring(1, p.Length - 2).Trim()
			End If
			If p.Length > 0 Then Return p
		Next
		Return String.Empty
	End Function

	Private Sub SetSuggestedOutput(ByVal suggested As String)
		If String.IsNullOrEmpty(suggested) Then Return
		Dim cur As String = outDirBox.Text.Trim()
		If cur.Length = 0 OrElse String.Equals(cur, lastAutoOut, StringComparison.OrdinalIgnoreCase) Then
			outDirBox.Text = suggested
			lastAutoOut = suggested
		End If
	End Sub

	Private Sub OnBrowseGlb(ByVal sender As Object, ByVal e As EventArgs)
		Using d As New OpenFileDialog()
			d.Title = "选择 GLB 动作文件（可按住 Ctrl 或 Shift 多选）"
			d.Filter = "GLB 模型 (*.glb)|*.glb|所有文件 (*.*)|*.*"
			d.Multiselect = True
			Try
				Dim cur As String = FirstInputPart(glbBox.Text)
				If cur.Length > 0 Then
					Dim dir As String = Path.GetDirectoryName(cur)
					If dir IsNot Nothing AndAlso Directory.Exists(dir) Then d.InitialDirectory = dir
					If Directory.Exists(cur) Then d.InitialDirectory = cur
				End If
			Catch
			End Try
			If d.ShowDialog(Me.FindForm()) = DialogResult.OK Then
				glbBox.Text = String.Join(" | ", d.FileNames)
				If d.FileNames.Length = 1 Then
					SetSuggestedOutput(DefaultOutputDir(d.FileNames(0)))
				Else
					Dim dir As String = Path.GetDirectoryName(d.FileNames(0))
					If Not String.IsNullOrEmpty(dir) Then SetSuggestedOutput(Path.Combine(dir, "SMD_Output"))
				End If
			End If
		End Using
	End Sub

	Private Sub OnAddFolder(ByVal sender As Object, ByVal e As EventArgs)
		Using d As New FolderBrowserDialog()
			d.Description = "选择包含 GLB 文件的文件夹"
			d.ShowNewFolderButton = False
			Try
				Dim cur As String = FirstInputPart(glbBox.Text)
				If cur.Length > 0 AndAlso Directory.Exists(cur) Then d.SelectedPath = cur
			Catch
			End Try
			If d.ShowDialog(Me.FindForm()) = DialogResult.OK Then
				Dim folder As String = d.SelectedPath.Trim()
				If folder.Length = 0 Then Return
				Dim existing As String = glbBox.Text.Trim()
				If existing.Length = 0 Then
					glbBox.Text = folder
				Else
					glbBox.Text = existing & " | " & folder
				End If
				SetSuggestedOutput(Path.Combine(folder, "SMD_Output"))
			End If
		End Using
	End Sub

	Private Sub OnBrowseOutDir(ByVal sender As Object, ByVal e As EventArgs)
		Using d As New FolderBrowserDialog()
			d.Description = "选择 SMD 输出文件夹"
			d.ShowNewFolderButton = True
			Try
				Dim cur As String = outDirBox.Text.Trim()
				If cur.Length > 0 AndAlso Directory.Exists(cur) Then d.SelectedPath = cur
			Catch
			End Try
			If d.ShowDialog(Me.FindForm()) = DialogResult.OK Then
				outDirBox.Text = d.SelectedPath
				lastAutoOut = String.Empty
			End If
		End Using
	End Sub

	Private Function ResolveGlbFiles(ByVal inputText As String, ByVal notes As List(Of String)) As List(Of String)
		Dim result As New List(Of String)
		Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
		For Each raw As String In inputText.Split(New Char() {"|"c}, StringSplitOptions.RemoveEmptyEntries)
			Dim part As String = raw.Trim()
			If part.Length >= 2 AndAlso part.Chars(0) = """"c AndAlso part.Chars(part.Length - 1) = """"c Then
				part = part.Substring(1, part.Length - 2).Trim()
			End If
			If part.Length = 0 Then Continue For
			Try
				If File.Exists(part) Then
					Dim full As String = Path.GetFullPath(part)
					If Not String.Equals(Path.GetExtension(full), ".glb", StringComparison.OrdinalIgnoreCase) Then
						notes.Add("跳过非 GLB 文件：" & full)
					ElseIf seen.Add(full) Then
						result.Add(full)
					End If
				ElseIf Directory.Exists(part) Then
					Dim folder As String = Path.GetFullPath(part)
					Dim searchOpt As SearchOption = If(includeSubdirsBox.Checked, SearchOption.AllDirectories, SearchOption.TopDirectoryOnly)
					Dim found As New List(Of String)(Directory.GetFiles(folder, "*.glb", searchOpt))
					found.Sort(StringComparer.OrdinalIgnoreCase)
					If found.Count = 0 Then notes.Add("文件夹中没有 GLB：" & folder)
					For Each f As String In found
						Dim full As String = Path.GetFullPath(f)
						If seen.Add(full) Then result.Add(full)
					Next
				Else
					notes.Add("找不到输入：" & part)
				End If
			Catch ex As Exception
				notes.Add("读取输入失败：" & part & "（" & ex.Message & "）")
			End Try
		Next
		Return result
	End Function

	Private Function NextBatchOutputDir(ByVal outRoot As String, ByVal glbPath As String, ByVal used As HashSet(Of String)) As String
		Dim baseName As String = Path.GetFileNameWithoutExtension(glbPath)
		If String.IsNullOrEmpty(baseName) Then baseName = "glb"
		Dim name As String = baseName
		Dim suffix As Integer = 2
		While used.Contains(name)
			name = baseName & "_" & suffix.ToString(CultureInfo.InvariantCulture)
			suffix += 1
		End While
		used.Add(name)
		Return Path.Combine(outRoot, name)
	End Function

	Private Sub OnRun(ByVal sender As Object, ByVal e As EventArgs)
		Dim inputText As String = glbBox.Text.Trim()
		If inputText.Length = 0 Then
			ShowWarn("请选择 GLB 动作文件或包含 GLB 的文件夹。")
			Return
		End If

		Dim notes As New List(Of String)
		Dim files As List(Of String) = ResolveGlbFiles(inputText, notes)
		For Each note As String In notes
			AppendLog("提示: " & note)
		Next
		If files.Count = 0 Then
			Dim msg As String = "没有找到可转换的 GLB 文件。"
			If notes.Count > 0 Then msg &= vbCrLf & String.Join(vbCrLf, notes.ToArray())
			ShowWarn(msg)
			Return
		End If

		' 显式选择多个文件，或输入了文件夹时进入批量模式；批量输出根目录下每个 GLB 一个子目录。
		Dim batchMode As Boolean = files.Count > 1
		If Not batchMode Then
			For Each raw As String In inputText.Split(New Char() {"|"c}, StringSplitOptions.RemoveEmptyEntries)
				Dim p As String = raw.Trim().Trim(""""c)
				If Directory.Exists(p) Then
					batchMode = True
					Exit For
				End If
			Next
		End If

		Dim outRoot As String = outDirBox.Text.Trim()
		If Not batchMode Then
			If outRoot.Length = 0 Then
				outRoot = DefaultOutputDir(files(0))
				outDirBox.Text = outRoot
				lastAutoOut = outRoot
			End If
			If outRoot.Length = 0 Then
				ShowWarn("请选择输出文件夹。")
				Return
			End If
		End If

		Dim fps As Double = Convert.ToDouble(fpsBox.Value, CultureInfo.InvariantCulture)
		Dim oldCursor As Cursor = Me.Cursor
		runBtn.Enabled = False
		Me.Cursor = Cursors.WaitCursor
		Dim okCount As Integer = 0
		Dim failedCount As Integer = 0
		Dim failures As New List(Of String)
		Dim warnMessage As String = String.Empty
		Try
			AppendLog("开始 GLB 转 SMD: " & DateTime.Now.ToString("HH:mm:ss"))
			If batchMode Then
				AppendLog("批量模式：共 " & files.Count.ToString(CultureInfo.InvariantCulture) & " 个 GLB 文件。")
				If outRoot.Length = 0 Then AppendLog("未指定输出根目录：每个 GLB 输出到其旁边的 <文件名>_smd 文件夹。")
			End If
			Dim usedDirs As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
			For i As Integer = 0 To files.Count - 1
				Dim glbPath As String = files(i)
				Dim targetDir As String
				If Not batchMode Then
					targetDir = outRoot
				ElseIf outRoot.Length > 0 Then
					targetDir = NextBatchOutputDir(outRoot, glbPath, usedDirs)
				Else
					targetDir = DefaultOutputDir(glbPath)
				End If

				If batchMode Then AppendLog(("[" & (i + 1).ToString(CultureInfo.InvariantCulture) & "/" & files.Count.ToString(CultureInfo.InvariantCulture) & "] " & glbPath))
				Try
					SmdGlbConverter.ConvertFile(glbPath, targetDir, fps, Sub(msg As String) AppendLog(msg))
					okCount += 1
				Catch ex As Exception
					failedCount += 1
					Dim detail As String = glbPath & "：" & ex.Message
					failures.Add(ex.Message)
					AppendLog("错误: " & detail)
				End Try
			Next
			If batchMode Then
				AppendLog("批量完成：成功 " & okCount.ToString(CultureInfo.InvariantCulture) & "，失败 " & failedCount.ToString(CultureInfo.InvariantCulture) & "，共 " & files.Count.ToString(CultureInfo.InvariantCulture) & " 个文件。")
				If failedCount > 0 Then warnMessage = "批量转换完成，成功 " & okCount.ToString(CultureInfo.InvariantCulture) & " 个，失败 " & failedCount.ToString(CultureInfo.InvariantCulture) & " 个。详见操作日志。"
			ElseIf failedCount = 0 Then
				AppendLog("完成。")
			Else
				warnMessage = "GLB 转换失败：" & failures(0)
			End If
		Finally
			Me.Cursor = oldCursor
			runBtn.Enabled = True
		End Try
		If warnMessage.Length > 0 Then ShowWarn(warnMessage)
	End Sub
End Class
