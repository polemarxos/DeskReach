Option Strict On
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.Diagnostics
Imports System.IO
Imports System.IO.Pipes
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Security.AccessControl
Imports System.Security.Principal
Imports System.ServiceProcess
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Channels
Imports System.Threading.Tasks
Imports Microsoft.Win32
Imports Microsoft.Win32.SafeHandles

Namespace DeskReach

    ''' <summary>
    ''' "Admin support" (optional): a small Windows service that starts a helper on the screen of this PC, as the system.
    ''' The helper hosts the connection, so it can also show and control administrator questions, the lock screen and the
    ''' sign-in screen after a restart. The service runs its own copy of the app from Program Files, where only an
    ''' administrator can change it.
    ''' </summary>
    Public Class AdminService
        Inherits ServiceBase

        Public Const Name As String = "DeskReach"
        Friend Const SasEvent As String = "Global\DeskReachCtrlAltDel"
        Private ReadOnly _stop As New ManualResetEvent(False)
        Private _helper As Process
        Private _helperSession As UInteger = UInteger.MaxValue

        Public Sub New()
            ServiceName = Name
            CanShutdown = True
        End Sub

        Protected Overrides Sub OnStart(args() As String)
            Log.Write("Service " & Updater.CurrentVersion().ToString(3) & " started")
            Dim t As New Thread(AddressOf Loop_) With {.IsBackground = True}
            t.Start()
        End Sub

        Protected Overrides Sub OnStop()
            _stop.Set()
            KillHelper()
        End Sub

        Protected Overrides Sub OnShutdown()
            OnStop()
        End Sub

        Private Sub Loop_()
            Dim sec As New EventWaitHandleSecurity()
            sec.AddAccessRule(New EventWaitHandleAccessRule(New SecurityIdentifier(WellKnownSidType.LocalSystemSid, Nothing), EventWaitHandleRights.FullControl, AccessControlType.Allow))
            Dim created As Boolean
            Using sas As EventWaitHandle = EventWaitHandleAcl.Create(False, EventResetMode.AutoReset, SasEvent, created, sec)
                While True
                    Try
                        Dim s As UInteger = WTSGetActiveConsoleSessionId()
                        If s <> UInteger.MaxValue AndAlso (_helper Is Nothing OrElse _helper.HasExited OrElse s <> _helperSession) Then
                            KillHelper()
                            _helper = StartInSession(s)
                            _helperSession = s
                            Log.Write("Helper started in session " & s)
                        End If
                    Catch ex As Exception
                        Log.Write("Starting the helper failed", ex)
                        If _stop.WaitOne(5000) Then Return
                    End Try
                    Select Case WaitHandle.WaitAny({_stop, sas}, 1000)
                        Case 0 : Return
                        Case 1
                            Try
                                SendSAS(False)
                            Catch ex As Exception
                                Log.Write("Ctrl+Alt+Del failed", ex)
                            End Try
                    End Select
                End While
            End Using
        End Sub

        Private Sub KillHelper()
            Try
                If _helper IsNot Nothing AndAlso Not _helper.HasExited Then
                    _helper.Kill()
                    _helper.WaitForExit(3000)
                End If
            Catch
            End Try
            _helper = Nothing
        End Sub

        ' ---------- starting a process of the system on the user's screen ----------

        <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)> Private Structure STARTUPINFO
            Public cb As Integer
            Public Reserved As String
            Public Desktop As String
            Public Title As String
            Public X As Integer, Y As Integer, XSize As Integer, YSize As Integer, XChars As Integer, YChars As Integer, Fill As Integer, Flags As Integer
            Public ShowWindow As Short, Reserved2 As Short
            Public PReserved2 As IntPtr, StdIn As IntPtr, StdOut As IntPtr, StdErr As IntPtr
        End Structure
        <StructLayout(LayoutKind.Sequential)> Private Structure PROCESS_INFORMATION
            Public Process As IntPtr, Thread As IntPtr
            Public Pid As Integer, Tid As Integer
        End Structure
        <DllImport("kernel32.dll")> Private Shared Function WTSGetActiveConsoleSessionId() As UInteger
        End Function
        <DllImport("advapi32.dll", SetLastError:=True)> Private Shared Function OpenProcessToken(p As IntPtr, access As UInteger, ByRef token As IntPtr) As Boolean
        End Function
        <DllImport("advapi32.dll", SetLastError:=True)> Private Shared Function DuplicateTokenEx(t As IntPtr, access As UInteger, attr As IntPtr, level As Integer, type As Integer, ByRef dup As IntPtr) As Boolean
        End Function
        <DllImport("advapi32.dll", SetLastError:=True)> Private Shared Function SetTokenInformation(t As IntPtr, cls As Integer, ByRef v As UInteger, len As Integer) As Boolean
        End Function
        <DllImport("advapi32.dll", SetLastError:=True, CharSet:=CharSet.Unicode, EntryPoint:="CreateProcessAsUserW")>
        Private Shared Function CreateProcessAsUser(t As IntPtr, app As String, cmd As StringBuilder, pa As IntPtr, ta As IntPtr, inherit As Boolean, flags As Integer, env As IntPtr, dir As String, ByRef si As STARTUPINFO, ByRef pi As PROCESS_INFORMATION) As Boolean
        End Function
        <DllImport("kernel32.dll")> Private Shared Function CloseHandle(h As IntPtr) As Boolean
        End Function
        <DllImport("sas.dll")> Private Shared Sub SendSAS(asUser As Boolean)
        End Sub

        Private Shared Function StartInSession(session As UInteger) As Process
            Const MAXIMUM_ALLOWED As UInteger = &H2000000UI
            Dim own As IntPtr, dup As IntPtr
            If Not OpenProcessToken(Process.GetCurrentProcess().Handle, MAXIMUM_ALLOWED, own) Then Throw New Win32Exception()
            Try
                If Not DuplicateTokenEx(own, MAXIMUM_ALLOWED, IntPtr.Zero, 2, 1, dup) Then Throw New Win32Exception()
                If Not SetTokenInformation(dup, 12, session, 4) Then Throw New Win32Exception()
                Dim si As New STARTUPINFO With {.cb = Marshal.SizeOf(Of STARTUPINFO)(), .Desktop = "winsta0\default"}
                Dim pi As New PROCESS_INFORMATION()
                Dim exe As String = Environment.ProcessPath
                If Not CreateProcessAsUser(dup, exe, New StringBuilder("""" & exe & """ --helper"), IntPtr.Zero, IntPtr.Zero, False, 0, IntPtr.Zero, Path.GetDirectoryName(exe), si, pi) Then Throw New Win32Exception()
                Dim p As Process = Process.GetProcessById(pi.Pid)
                Dim keep As IntPtr = p.Handle
                CloseHandle(pi.Process)
                CloseHandle(pi.Thread)
                Return p
            Finally
                If dup <> IntPtr.Zero Then CloseHandle(dup)
                CloseHandle(own)
            End Try
        End Function
    End Class

    ''' <summary>Ctrl+Alt+Del and restart, asked by the helper.</summary>
    Public Class ServiceActions
        Implements IHostActions
        Public ReadOnly Property Available As Boolean = True Implements IHostActions.Available
        Public Sub CtrlAltDel() Implements IHostActions.CtrlAltDel
            Try
                Using e As EventWaitHandle = EventWaitHandle.OpenExisting(AdminService.SasEvent)
                    e.Set()
                End Using
            Catch ex As Exception
                Log.Write("Ctrl+Alt+Del failed", ex)
            End Try
        End Sub
        Public Sub Restart() Implements IHostActions.Restart
            ServiceSetup.Run(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 3")
        End Sub
    End Class

    Public Class NoActions
        Implements IHostActions
        Public ReadOnly Property Available As Boolean = False Implements IHostActions.Available
        Public Sub CtrlAltDel() Implements IHostActions.CtrlAltDel
        End Sub
        Public Sub Restart() Implements IHostActions.Restart
        End Sub
    End Class

    ''' <summary>Installing and removing admin support. Everything here runs in a copy of the app started as administrator.</summary>
    Public Module ServiceSetup

        Private Const PolicyKey As String = "SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"
        Private Const PolicyValue As String = "SoftwareSASGeneration"
        Private Const FirewallRule As String = "DeskReach admin support"

        Public Function InstalledExe() As String
            Return Path.Combine(AppPaths.ServiceProgramFolder(), "DeskReach.exe")
        End Function

        Public Function IsInstalled() As Boolean
            Try
                Return ServiceController.GetServices().Any(Function(s) s.ServiceName.Equals(AdminService.Name, StringComparison.OrdinalIgnoreCase))
            Catch
                Return False
            End Try
        End Function

        Public Function InstalledVersion() As Version
            Try
                Dim v As FileVersionInfo = FileVersionInfo.GetVersionInfo(InstalledExe())
                Return New Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Starts this app as administrator (Windows asks). True when it did its job.</summary>
        Public Function RunElevated(args As String) As Boolean
            Try
                Using p As Process = Process.Start(New ProcessStartInfo(Environment.ProcessPath, args) With {.UseShellExecute = True, .Verb = "runas"})
                    p.WaitForExit()
                    Return p.ExitCode = 0
                End Using
            Catch ex As Win32Exception When ex.NativeErrorCode = 1223       ' the user said no
                Return False
            End Try
        End Function

        Friend Function Run(exe As String, args As String) As Integer
            Using p As Process = Process.Start(New ProcessStartInfo(exe, args) With {.UseShellExecute = False, .CreateNoWindow = True})
                p.WaitForExit(60000)
                Return If(p.HasExited, p.ExitCode, -1)
            End Using
        End Function

        Private Function Tool(name As String) As String
            Return Path.Combine(Environment.SystemDirectory, name)
        End Function

        ''' <param name="userData">The user's settings folder: address, password check and meeting point are taken over.</param>
        Public Sub Install(userData As String, language As String)
            StopAndDelete()
            Dim folder As String = AppPaths.ServiceProgramFolder()
            Directory.CreateDirectory(folder)
            File.Copy(Environment.ProcessPath, InstalledExe(), True)

            ' only the system and administrators may even read the data (it holds this PC's key)
            Dim data As New DirectoryInfo(AppPaths.ServiceFolder())
            Dim sec As New DirectorySecurity()
            sec.SetAccessRuleProtection(True, False)
            For Each sid In {WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid}
                sec.AddAccessRule(New FileSystemAccessRule(New SecurityIdentifier(sid, Nothing), FileSystemRights.FullControl,
                                                           InheritanceFlags.ContainerInherit Or InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow))
            Next
            If data.Exists Then data.SetAccessControl(sec) Else data.Create(sec)

            Dim target As New AccessStore(Path.Combine(data.FullName, "access.json"))
            Dim source As New AccessStore(Path.Combine(userData, "access.json"))
            target.Data.IdentityKey = source.LoadIdentity().Export()
            target.Data.PasswordSalt = source.Data.PasswordSalt
            target.Data.PasswordHash = source.Data.PasswordHash
            target.Data.SignalServer = source.Data.SignalServer
            target.Data.Language = language

            ' lets a service press Ctrl+Alt+Del; only if nobody has decided about it on this PC
            Using k As RegistryKey = Registry.LocalMachine.CreateSubKey(PolicyKey)
                If k.GetValue(PolicyValue) Is Nothing Then
                    k.SetValue(PolicyValue, 1, RegistryValueKind.DWord)
                    target.Data.SetSasPolicy = True
                End If
            End Using
            target.Save()

            If Run(Tool("sc.exe"), "create " & AdminService.Name & " binPath= ""\""" & InstalledExe() & "\"" --service"" start= auto DisplayName= ""DeskReach admin support""") <> 0 Then
                Throw New InvalidOperationException("Windows did not accept the service.")
            End If
            Run(Tool("sc.exe"), "description " & AdminService.Name & " ""Lets people you allow with DeskReach see administrator windows and the lock screen.""")
            Run(Tool("sc.exe"), "failure " & AdminService.Name & " reset= 86400 actions= restart/5000/restart/5000/restart/30000")
            ' the app unpacks its libraries here, not in a temp folder that other programs can write to
            Using k As RegistryKey = Registry.LocalMachine.OpenSubKey("SYSTEM\CurrentControlSet\Services\" & AdminService.Name, True)
                k.SetValue("Environment", New String() {"DOTNET_BUNDLE_EXTRACT_BASE_DIR=" & Path.Combine(folder, "runtime")}, RegistryValueKind.MultiString)
            End Using
            Run(Tool("netsh.exe"), "advfirewall firewall add rule name=""" & FirewallRule & """ dir=in action=allow profile=private,domain program=""" & InstalledExe() & """")
            Start()
        End Sub

        Private Sub Start()
            Using s As New ServiceController(AdminService.Name)
                s.Start()
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30))
            End Using
        End Sub

        Private Sub StopAndDelete()
            If IsInstalled() Then
                Using s As New ServiceController(AdminService.Name)
                    If s.Status <> ServiceControllerStatus.Stopped Then
                        s.Stop()
                        s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30))
                    End If
                End Using
                Run(Tool("sc.exe"), "delete " & AdminService.Name)
                Dim tries As Integer = 0
                While IsInstalled() AndAlso tries < 50
                    Thread.Sleep(200)
                    tries += 1
                End While
            End If
            Run(Tool("netsh.exe"), "advfirewall firewall delete rule name=""" & FirewallRule & """")
            For Each p As Process In Process.GetProcessesByName("DeskReach")
                Try
                    If p.MainModule.FileName.Equals(InstalledExe(), StringComparison.OrdinalIgnoreCase) Then
                        p.Kill()
                        p.WaitForExit(5000)
                    End If
                Catch
                End Try
            Next
        End Sub

        Public Sub Uninstall()
            StopAndDelete()
            Dim store As New AccessStore(Path.Combine(AppPaths.ServiceFolder(), "access.json"))
            If store.Data.SetSasPolicy Then
                Using k As RegistryKey = Registry.LocalMachine.OpenSubKey(PolicyKey, True)
                    k?.DeleteValue(PolicyValue, False)
                End Using
            End If
            Dim folder As String = AppPaths.ServiceProgramFolder()
            If Directory.Exists(folder) Then Directory.Delete(folder, True)
        End Sub

        ''' <summary>New password check (or none) and meeting point for the service. The password itself never leaves the app.</summary>
        Public Sub SetAccess(salt As String, hash As String, server As String)
            Dim store As New AccessStore(Path.Combine(AppPaths.ServiceFolder(), "access.json"))
            store.Data.SignalServer = If(Signaling.NormalizeServer(server), store.Data.SignalServer)
            store.SetVerifier(salt, hash)
            Using s As New ServiceController(AdminService.Name)
                If s.Status = ServiceControllerStatus.Running Then
                    s.Stop()
                    s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30))
                End If
            End Using
            Start()
        End Sub
    End Module

    ''' <summary>Messages over the pipe between the helper and the signed-in user's app: length(4) | kind(1) | data.</summary>
    Public Class LocalLink
        Implements IDisposable
        Private ReadOnly _pipe As PipeStream
        Private ReadOnly _out As Channel(Of (Kind As Byte, Data As Byte())) = Channel.CreateUnbounded(Of (Kind As Byte, Data As Byte()))()
        Private ReadOnly _cts As New CancellationTokenSource()
        Private _closed As Integer
        Public Event Received(kind As Byte, data As Byte())
        Public Event Closed()

        Public Sub New(pipe As PipeStream)
            _pipe = pipe
        End Sub

        Public Shared Function PipeName() As String
            Return "DeskReach-" & Process.GetCurrentProcess().SessionId
        End Function

        Public Sub Start()
            Task.Run(AddressOf WriteLoop)
            Task.Run(AddressOf ReadLoop)
        End Sub

        Public Sub Send(kind As Byte, data As Byte())
            _out.Writer.TryWrite((kind, data))
        End Sub

        Public Sub SendLocal(m As JsonObject)
            Send(Kind.Local, Encoding.UTF8.GetBytes(m.ToJsonString()))
        End Sub

        Private Async Function WriteLoop() As Task
            Try
                While True
                    Dim x = Await _out.Reader.ReadAsync(_cts.Token)
                    Dim b(5 + x.Data.Length - 1) As Byte
                    BitConverter.GetBytes(x.Data.Length).CopyTo(b, 0)
                    b(4) = x.Kind
                    x.Data.CopyTo(b, 5)
                    Await _pipe.WriteAsync(b, _cts.Token)
                End While
            Catch
                Close()
            End Try
        End Function

        Private Async Function ReadLoop() As Task
            Try
                Dim head(4) As Byte
                While True
                    Await SecureChannel.ReadExactAsync(_pipe, head, _cts.Token)
                    Dim len As Integer = BitConverter.ToInt32(head, 0)
                    If len < 0 OrElse len > SecureChannel.MaxFrame Then Exit While
                    Dim data(len - 1) As Byte
                    Await SecureChannel.ReadExactAsync(_pipe, data, _cts.Token)
                    RaiseEvent Received(head(4), data)
                End While
            Catch
            End Try
            Close()
        End Function

        Public Sub Close() Implements IDisposable.Dispose
            If Interlocked.Exchange(_closed, 1) <> 0 Then Return
            _cts.Cancel()
            _pipe.Dispose()
            RaiseEvent Closed()
        End Sub
    End Class

    ''' <summary>The helper's end of the pipe. Only the app in this same session can use it, and only for status, Stop, and the companion's messages.</summary>
    Public Class HelperPipe
        <DllImport("kernel32.dll", SetLastError:=True)> Private Shared Function GetNamedPipeClientSessionId(h As SafePipeHandle, ByRef session As UInteger) As Boolean
        End Function

        Private ReadOnly _engine As HostEngine
        Private _link As LocalLink

        Public Sub New(engine As HostEngine)
            _engine = engine
            AddHandler engine.CompanionMessage, Sub(k, d) _link?.Send(k, d)
            AddHandler engine.SessionChanged, AddressOf SendState
            AddHandler engine.OnlineChanged, Sub(v) SendState()
        End Sub

        Public Sub Start()
            Task.Run(AddressOf ListenAsync)
        End Sub

        Private Async Function ListenAsync() As Task
            Dim sec As New PipeSecurity()
            sec.AddAccessRule(New PipeAccessRule(New SecurityIdentifier(WellKnownSidType.NetworkSid, Nothing), PipeAccessRights.FullControl, AccessControlType.Deny))
            sec.AddAccessRule(New PipeAccessRule(New SecurityIdentifier(WellKnownSidType.LocalSystemSid, Nothing), PipeAccessRights.FullControl, AccessControlType.Allow))
            sec.AddAccessRule(New PipeAccessRule(New SecurityIdentifier(WellKnownSidType.InteractiveSid, Nothing), PipeAccessRights.ReadWrite, AccessControlType.Allow))
            Dim mySession As Integer = Process.GetCurrentProcess().SessionId
            While True
                Dim wait As Integer = 0
                Try
                    Dim p As NamedPipeServerStream = NamedPipeServerStreamAcl.Create(LocalLink.PipeName(), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                                                                                     PipeOptions.Asynchronous Or PipeOptions.FirstPipeInstance, 65536, 65536, sec)
                    Await p.WaitForConnectionAsync()
                    Dim s As UInteger
                    If Not GetNamedPipeClientSessionId(p.SafePipeHandle, s) OrElse s <> mySession Then
                        p.Dispose()
                        Continue While
                    End If
                    Dim l As New LocalLink(p)
                    Dim done As New TaskCompletionSource(Of Boolean)(TaskCreationOptions.RunContinuationsAsynchronously)
                    AddHandler l.Received, AddressOf OnMessage
                    AddHandler l.Closed, Sub() done.TrySetResult(True)
                    _link = l
                    l.Start()
                    _engine.CompanionPresent = True
                    SendState()
                    Await done.Task
                    _link = Nothing
                    _engine.CompanionPresent = False
                Catch ex As Exception
                    Log.Write("Pipe failed", ex)
                    wait = 2000
                End Try
                If wait > 0 Then Await Task.Delay(wait)
            End While
        End Function

        Private Sub OnMessage(kind As Byte, data As Byte())
            If kind = DeskReach.Kind.Local Then
                Dim m As JsonObject = TryCast(JsonNode.Parse(Encoding.UTF8.GetString(data)), JsonObject)
                If Json.Str(m, "t") = "stop" Then _engine.StopSession()
            Else
                Dim unused As Task = _engine.FromCompanionAsync(kind, data)
            End If
        End Sub

        Private Sub SendState()
            _link?.SendLocal(HostState.From(_engine).ToJson())
        End Sub
    End Class

    ''' <summary>What the app shows about this PC, from its own engine or from the helper.</summary>
    Public Class HostState
        Public Property Id As String = ""
        Public Property Online As Boolean
        Public Property Connected As Boolean
        Public Property PeerName As String = ""
        Public Property PeerId As String = ""
        Public Property Permissions As Permission
        ''' <summary>How the last connection ended and who it was (see HostEngine.LastEnd); not sent over the pipe, the helper tells it itself.</summary>
        Public Property LastEnd As String = ""
        Public Property LastName As String = ""

        Public Shared Function From(e As HostEngine) As HostState
            Dim s As HostSession = e.Session
            Dim r As New HostState With {.Id = e.Id, .Online = e.Online, .LastEnd = e.LastEnd, .LastName = e.LastName}
            If s IsNot Nothing Then
                r.Connected = True : r.PeerName = s.Peer.PeerName : r.PeerId = s.Peer.PeerId : r.Permissions = s.Permissions
            End If
            Return r
        End Function

        Public Function ToJson() As JsonObject
            Dim o As JsonObject = Json.Msg("state")
            o("id") = Id : o("on") = Online : o("con") = Connected : o("name") = PeerName : o("peer") = PeerId : o("perm") = CInt(Permissions)
            Return o
        End Function

        Public Shared Function FromJson(o As JsonObject) As HostState
            Return New HostState With {.Id = Json.Str(o, "id"), .Online = Json.Bool(o, "on"), .Connected = Json.Bool(o, "con"), .PeerName = Json.Str(o, "name"),
                                       .PeerId = Json.Str(o, "peer"), .Permissions = CType(CInt(Json.Int(o, "perm")), Permission)}
        End Function
    End Class

End Namespace
