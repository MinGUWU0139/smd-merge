Imports System.IO

Module Main

	' Entry point of application.
	Public Function Main() As Integer
		Try
		'' Create a job with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE flag, so that all processes 
		''	(e.g. HLMV called by Crowbar) associated with the job 
		''	terminate when the last handle to the job is closed.
		'' From MSDN: By default, processes created using CreateProcess by a process associated with a job 
		''	are associated with the job.
		'TheJob = New WindowsJob()
		'TheJob.AddProcess(Process.GetCurrentProcess().Handle())

		Dim anExceptionHandler As New AppExceptionHandler()
		AddHandler Application.ThreadException, AddressOf anExceptionHandler.Application_ThreadException
		' Set the unhandled exception mode to call Application.ThreadException event for all Windows Forms exceptions.
		Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException)

		'Dim appUniqueIdentifier As String
		'Dim appMutex As System.Threading.Mutex
		'appUniqueIdentifier = Application.ExecutablePath.Replace("\", "_")
		'appMutex = New System.Threading.Mutex(False, appUniqueIdentifier)
		'If appMutex.WaitOne(0, False) = False Then
		'	appMutex.Close()
		'	appMutex = Nothing
		'	'MessageBox.Show("Another instance is already running!")
		'	Win32Api.PostMessage(CType(Win32Api.WindowsMessages.HWND_BROADCAST, IntPtr), appUniqueWindowsMessageIdentifier, IntPtr.Zero, IntPtr.Zero)
		'Else
		'NOTE: Use the Windows Vista and later visual styles (such as rounded buttons).
		Application.EnableVisualStyles()
		'NOTE: Needed for keeping Label and Button text rendering correctly.
		Application.SetCompatibleTextRenderingDefault(False)

		AddHandler AppDomain.CurrentDomain.AssemblyResolve, AddressOf ResolveAssemblies

		' AI 指令接口：--ai 模式下不初始化图形界面，直接把命令行交给内嵌 smd_core.dll 的 SmdAiInterface.Run。
		Dim commandLineArgs As String() = Environment.GetCommandLineArgs()
		For Each commandLineArg As String In commandLineArgs
			If String.Equals(commandLineArg, "--ai", StringComparison.OrdinalIgnoreCase) Then
				Return RunAiInterface(commandLineArgs)
			End If
		Next

		TheApp = New App()
		'Try
		TheApp.Init()
		If TheApp.Settings.AppIsSingleInstance Then
			SingleInstanceApplication.Run(New MainForm(), AddressOf StartupNextInstanceEventHandler)
		Else
			System.Windows.Forms.Application.Run(MainForm)
		End If
		'Catch e As Exception
		'	MsgBox(e.Message)
		'Finally
		'End Try
		TheApp.Dispose()
		'End If

		Return 0
		Catch ex As Exception
			Try
				File.WriteAllText(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "startup-error.log"), ex.ToString())
			Catch
			End Try
			Return 1
		End Try
	End Function

	Private Function RunAiInterface(ByVal commandLineArgs As String()) As Integer
		Try
			Dim coreAssembly As System.Reflection.Assembly = System.Reflection.Assembly.Load("smd_core")
			Dim aiType As System.Type = coreAssembly.GetType("SmdAiInterface", True)
			Dim runMethod As System.Reflection.MethodInfo = aiType.GetMethod("Run", System.Reflection.BindingFlags.Public Or System.Reflection.BindingFlags.Static)
			Dim result As Object = runMethod.Invoke(Nothing, New Object() { commandLineArgs })
			Return System.Convert.ToInt32(result)
		Catch ex As Exception
			Dim actual As Exception = ex
			If TypeOf ex Is System.Reflection.TargetInvocationException AndAlso ex.InnerException IsNot Nothing Then
				actual = ex.InnerException
			End If
			Try
				Console.Error.WriteLine(actual.ToString())
			Catch
			End Try
			Return 4
		End Try
	End Function

	Private Sub StartupNextInstanceEventHandler(ByVal sender As Object, ByVal e As SingleInstanceEventArgs)
		If e.MainForm.WindowState = FormWindowState.Minimized Then
			e.MainForm.WindowState = FormWindowState.Normal
		End If
		e.MainForm.Activate()
		CType(e.MainForm, MainForm).Startup(e.CommandLine)
	End Sub

	Private Function ResolveAssemblies(sender As Object, e As System.ResolveEventArgs) As Reflection.Assembly
		Dim desiredAssembly As Reflection.AssemblyName = New Reflection.AssemblyName(e.Name)
		'If desiredAssembly.Name = "SevenZipSharp" Then
		'	Return Reflection.Assembly.Load(My.Resources.SevenZipSharp)
		'ElseIf desiredAssembly.Name = "Steamworks.NET" Then
		'	Return Reflection.Assembly.Load(My.Resources.Steamworks_NET)
		'Else
		'	Return Nothing
		'End If
		If desiredAssembly.Name = "Steamworks.NET" Then
			Return Reflection.Assembly.Load(My.Resources.Steamworks_NET)
		ElseIf desiredAssembly.Name = "smd_core" Then
			Using embedded As Stream = Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("smd_core.dll")
				If embedded IsNot Nothing Then
					Dim bytes(CInt(embedded.Length) - 1) As Byte
					embedded.Read(bytes, 0, bytes.Length)
					Return Reflection.Assembly.Load(bytes)
				End If
			End Using
			Return Nothing
		ElseIf desiredAssembly.Name = "glb2smd" Then
			Using embedded As Stream = Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("glb2smd.dll")
				If embedded IsNot Nothing Then
					Dim bytes(CInt(embedded.Length) - 1) As Byte
					embedded.Read(bytes, 0, bytes.Length)
					Return Reflection.Assembly.Load(bytes)
				End If
			End Using
			Return Nothing
		ElseIf desiredAssembly.Name = "glb2vtf" Then
			Using embedded As Stream = Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("glb2vtf.dll")
				If embedded IsNot Nothing Then
					Dim bytes(CInt(embedded.Length) - 1) As Byte
					embedded.Read(bytes, 0, bytes.Length)
					Return Reflection.Assembly.Load(bytes)
				End If
			End Using
			Return Nothing
		Else
			Return Nothing
		End If
	End Function

	'Public TheJob As WindowsJob
	Public TheApp As App

End Module
