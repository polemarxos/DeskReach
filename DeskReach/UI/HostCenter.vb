Option Strict On
Imports System.Diagnostics
Imports System.IO.Pipes
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>
    ''' This PC as the one that is helped. Without admin support the app hosts by itself; with it, the helper hosts and
    ''' this class talks to it over the pipe. Either way files, clipboard, chat and sound are handled here, as the user.
    ''' All events arrive on the window thread.
    ''' </summary>
    Public Class HostCenter
        Implements IDisposable

        Private ReadOnly _ui As Control
        Public ReadOnly Property Access As AccessStore
        Public ReadOnly Property Me_ As Identity
        Public Property State As New HostState()
        Public Property UsesService As Boolean
        Private _engine As HostEngine
        Private _screen As WindowsScreenSource
        Private _link As LocalLink
        Private _cts As CancellationTokenSource
        Private _files As FileAgent
        Private _clip As ClipboardSync
        Private _clipFiles As ClipFiles
        Private _audio As AudioHub
        Private _was As Boolean

        Public Event Changed()
        Public Event ChatReceived(text As String)
        Public Event FileDone(path As String, arrived As Boolean)

        Public Sub New(ui As Control, access As AccessStore)
            _ui = ui
            Me.Access = access
            Me_ = access.LoadIdentity()
            State.Id = Me_.Id
        End Sub

        Private Sub Ui(a As Action)
            If _ui.IsDisposed OrElse Not _ui.IsHandleCreated Then Return
            Try
                _ui.BeginInvoke(a)
            Catch ex As InvalidOperationException
            End Try
        End Sub

        ''' <summary>Starts (or restarts after a change of settings).</summary>
        Public Sub Start(prompt As IHostPrompt)
            StopHosting()
            UsesService = ServiceSetup.IsInstalled()
            If UsesService Then
                _cts = New CancellationTokenSource()
                Dim ct As CancellationToken = _cts.Token
                Task.Run(Function() PipeLoop(ct))
            ElseIf AppSettings.Current.AllowIncoming Then
                _screen = New WindowsScreenSource(False)
                _engine = New HostEngine(Me_, Access, AppSettings.Current.Name, _screen, prompt, New NoActions()) With {.CompanionPresent = True}
                Dim e As HostEngine = _engine
                Dim tell As Action = Sub()
                                         Dim s As HostState = HostState.From(e)
                                         Ui(Sub() If e Is _engine Then Apply(s))
                                     End Sub
                AddHandler _engine.OnlineChanged, Sub(v) tell()
                AddHandler _engine.SessionChanged, Sub() tell()
                AddHandler _engine.CompanionMessage, AddressOf OnMessage
                _engine.Start(AppSettings.Current.SignalServer)
            End If
            Apply(New HostState With {.Id = Me_.Id})
        End Sub

        Private Async Function PipeLoop(ct As CancellationToken) As Task
            While Not ct.IsCancellationRequested
                Try
                    Dim p As New NamedPipeClientStream(".", LocalLink.PipeName(), PipeDirection.InOut, PipeOptions.Asynchronous)
                    Await p.ConnectAsync(5000, ct)
                    Dim l As New LocalLink(p)
                    Dim done As New TaskCompletionSource(Of Boolean)(TaskCreationOptions.RunContinuationsAsynchronously)
                    AddHandler l.Received, AddressOf OnMessage
                    AddHandler l.Closed, Sub() done.TrySetResult(True)
                    _link = l
                    l.Start()
                    Using ct.Register(Sub() l.Close())
                        Await done.Task
                    End Using
                    _link = Nothing
                    Ui(Sub() Apply(New HostState With {.Id = Me_.Id}))
                Catch ex As TimeoutException
                Catch ex As OperationCanceledException
                    Return
                Catch ex As Exception
                    Log.Write("The helper can't be reached", ex)
                End Try
                Try
                    Await Task.Delay(1000, ct)
                Catch
                End Try
            End While
        End Function

        Private Sub Apply(s As HostState)
            State = s
            If s.Connected <> _was Then
                _was = s.Connected
                EndSession()
                If s.Connected Then BeginSession(s)
            End If
            RaiseEvent Changed()
        End Sub

        Private Sub BeginSession(s As HostState)
            _files = New FileAgent(True, AddressOf SendJson, AddressOf SendData)
            AddHandler _files.FileDone, Sub(p, a) Ui(Sub() RaiseEvent FileDone(p, a))
            _audio = New AudioHub(Sub(d) Send(Kind.Voice, d), Sub(d) Send(Kind.Sound, d))
            If (s.Permissions And Permission.Clipboard) <> 0 Then
                Const both As Permission = Permission.Clipboard Or Permission.Files
                If (s.Permissions And both) = both Then _clipFiles = New ClipFiles(AddressOf SendJson, AddressOf SendData)
                Dim clip As New ClipboardSync(AddressOf SendJson, _clipFiles)
                _clip = clip
                If _clipFiles IsNot Nothing Then
                    AddHandler _clipFiles.Offered, Sub(o) Ui(Sub() clip.Receive(o))
                    AddHandler _clipFiles.Problem, Sub(t) Log.Write("Copied files not offered: " & t)
                End If
            End If
        End Sub

        Private Sub EndSession()
            _files?.Dispose() : _files = Nothing
            _clip?.Dispose() : _clip = Nothing
            _clipFiles = Nothing
            _audio?.Dispose() : _audio = Nothing
        End Sub

        Public ReadOnly Property Audio As AudioHub
            Get
                Return _audio
            End Get
        End Property

        Private Sub Send(kind As Byte, data As Byte())
            Dim unused As Task = SendAsync(kind, data)
        End Sub

        Private Function SendAsync(kind As Byte, data As Byte()) As Task
            Dim e As HostEngine = _engine
            If e IsNot Nothing Then Return e.FromCompanionAsync(kind, data)
            _link?.Send(kind, data)
            Return Task.CompletedTask
        End Function

        Private Sub SendJson(m As JsonObject)
            Send(Kind.Json, Encoding.UTF8.GetBytes(m.ToJsonString()))
        End Sub

        Private Function SendData(d As Byte()) As Task
            Return SendAsync(Kind.File, d)
        End Function

        Public Sub SendChat(text As String)
            Dim m As JsonObject = Json.Msg("chat")
            m("text") = text
            SendJson(m)
        End Sub

        Public Sub StopSession()
            _engine?.StopSession()
            _link?.SendLocal(Json.Msg("stop"))
        End Sub

        Private Sub OnMessage(kind As Byte, data As Byte())
            Select Case kind
                Case DeskReach.Kind.File
                    If _clipFiles Is Nothing OrElse Not _clipFiles.OnData(data) Then _files?.OnData(data)
                Case DeskReach.Kind.Voice
                    _audio?.PlayVoice(data)
                Case DeskReach.Kind.Local
                    Dim s As HostState = HostState.FromJson(CType(JsonNode.Parse(Encoding.UTF8.GetString(data)), JsonObject))
                    Ui(Sub() Apply(s))
                Case DeskReach.Kind.Json
                    Dim m As JsonObject = CType(JsonNode.Parse(Encoding.UTF8.GetString(data)), JsonObject)
                    Select Case Json.Str(m, "t")
                        Case "chat"
                            Dim t As String = Json.Str(m, "text")
                            If t.Length > 4000 Then t = t.Substring(0, 4000)
                            Ui(Sub() RaiseEvent ChatReceived(t))
                        Case "clip"
                            Ui(Sub() _clip?.Receive(m))
                        Case "snd"
                            Dim v As Boolean = Json.Bool(m, "v")
                            Ui(Sub() _audio?.SetSendSound(v))
                        Case "mic"
                        Case Else
                            If _clipFiles Is Nothing OrElse Not _clipFiles.OnJson(m) Then _files?.OnJson(m)
                    End Select
            End Select
        End Sub

        Private Sub StopHosting()
            _engine?.Dispose() : _engine = Nothing
            _screen?.Dispose() : _screen = Nothing
            _cts?.Cancel() : _cts = Nothing
            _link = Nothing
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            StopHosting()
            EndSession()
        End Sub
    End Class

End Namespace
