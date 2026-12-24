Imports System.Collections.Generic
Imports System.IO
Imports System.Net
Imports System.Net.Sockets
Imports System.Threading
Imports System.Threading.Tasks
Imports DeskReach

Public Class FakeScreen
    Implements IScreenSource
    Public ReadOnly Picture As New RawFrame()
    Public ReadOnly Inputs As New List(Of Byte())
    Public Released As Integer
    Public Blocked As Boolean

    Public Sub New()
        Picture.Resize(640, 400)
        Fill(20, 90, 200)
    End Sub
    Public Sub Fill(b As Byte, g As Byte, r As Byte)
        SyncLock Picture
            For i As Integer = 0 To Picture.Data.Length - 1 Step 4
                Picture.Data(i) = b : Picture.Data(i + 1) = g : Picture.Data(i + 2) = r : Picture.Data(i + 3) = 255
            Next
        End SyncLock
    End Sub
    Public Function Screens() As List(Of ScreenInfo) Implements IScreenSource.Screens
        Return New List(Of ScreenInfo) From {New ScreenInfo With {.Name = "1", .W = 640, .H = 400, .Primary = True}, New ScreenInfo With {.Name = "2", .X = 640, .W = 640, .H = 400}}
    End Function
    Public Function Capture(screen As ScreenInfo, f As RawFrame) As Boolean Implements IScreenSource.Capture
        If Blocked Then Return False
        SyncLock Picture
            f.Resize(640, 400)
            Buffer.BlockCopy(Picture.Data, 0, f.Data, 0, f.Data.Length)
        End SyncLock
        Return True
    End Function
    Public Function Cursor() As CursorState Implements IScreenSource.Cursor
        Return New CursorState With {.Visible = True, .X = 5, .Y = 6, .ShapeId = 1}
    End Function
    Public Function CursorImage(ByRef hx As Integer, ByRef hy As Integer) As Byte() Implements IScreenSource.CursorImage
        Return New Byte() {1, 2, 3}
    End Function
    Public Sub Input(screen As ScreenInfo, data As Byte()) Implements IScreenSource.Input
        SyncLock Inputs
            Inputs.Add(data)
        End SyncLock
    End Sub
    Public Sub ReleaseAll() Implements IScreenSource.ReleaseAll
        Interlocked.Increment(Released)
    End Sub
End Class

Public Class FakePrompt
    Implements IHostPrompt
    Public Answer As Func(Of CancellationToken, Task(Of Permission?)) = Function(ct) Task.FromResult(Of Permission?)(Permission.All)
    Public Asked As Integer
    Public LastName As String, LastId As String
    Public Function AskAsync(name As String, id As String, ct As CancellationToken) As Task(Of Permission?) Implements IHostPrompt.AskAsync
        Interlocked.Increment(Asked)
        LastName = name : LastId = id
        Return Answer(ct)
    End Function
End Class

Public Class FakeActions
    Implements IHostActions
    Public Restarted As Integer
    Public ReadOnly Property Available As Boolean = True Implements IHostActions.Available
    Public Sub CtrlAltDel() Implements IHostActions.CtrlAltDel
    End Sub
    Public Sub Restart() Implements IHostActions.Restart
        Interlocked.Increment(Restarted)
    End Sub
End Class

''' <summary>A host and the means to connect to it over a real socket on this PC.</summary>
Public Class Rig
    Implements IDisposable
    Public ReadOnly Screen As New FakeScreen()
    Public ReadOnly Prompt As New FakePrompt()
    Public ReadOnly Actions As New FakeActions()
    Public ReadOnly Access As New AccessStore()
    Public ReadOnly Engine As HostEngine
    Public ReadOnly ViewerId As Identity = Identity.Create()
    Private ReadOnly _files As FileAgent
    Public ReadOnly Chats As New List(Of String)

    Public Sub New()
        Engine = New HostEngine(Access.LoadIdentity(), Access, "Host PC", Screen, Prompt, Actions) With {.CompanionPresent = True}
        _files = New FileAgent(True,
            Sub(m)
                Dim t = Engine.FromCompanionAsync(Kind.Json, Text.Encoding.UTF8.GetBytes(m.ToJsonString()))
            End Sub, Function(d) Engine.FromCompanionAsync(Kind.File, d))
        AddHandler Engine.CompanionMessage,
            Sub(k, d)
                If k = Kind.File Then _files.OnData(d) : Return
                If k <> Kind.Json Then Return
                Dim m = CType(Text.Json.Nodes.JsonNode.Parse(Text.Encoding.UTF8.GetString(d)), Text.Json.Nodes.JsonObject)
                If Json.Str(m, "t") = "chat" Then
                    SyncLock Chats
                        Chats.Add(Json.Str(m, "text"))
                    End SyncLock
                Else
                    _files.OnJson(m)
                End If
            End Sub
    End Sub

    Public Shared Async Function Pipe() As Task(Of (A As Stream, B As Stream))
        Dim l As New TcpListener(IPAddress.Loopback, 0)
        l.Start()
        Dim c As New TcpClient()
        Dim ct = c.ConnectAsync(IPAddress.Loopback, CType(l.LocalEndpoint, IPEndPoint).Port)
        Dim s = Await l.AcceptTcpClientAsync()
        Await ct
        l.Stop()
        Return (s.GetStream(), c.GetStream())
    End Function

    Public Async Function OpenPeer(Optional who As Identity = Nothing, Optional expect As String = Nothing) As Task(Of PeerConnection)
        Dim p = Await Pipe()
        Dim unused = Engine.AcceptAsync(p.A, "test")
        Return Await SecureChannel.HandshakeAsync(p.B, PeerRole.Viewer, If(who, ViewerId), "Maria", If(expect, Engine.Id), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10))
    End Function

    Public Async Function Connect(ParamArray creds As Credential()) As Task(Of ViewerSession)
        Return Await ConnectAs(ViewerId, creds)
    End Function

    Public Async Function ConnectAs(who As Identity, ParamArray creds As Credential()) As Task(Of ViewerSession)
        Dim i As Integer = 0
        Dim s = Await ViewerSession.SignInAsync(Await OpenPeer(who),
            Function(pw, last, wait)
                If i >= creds.Length Then Return Task.FromResult(Of Credential)(Nothing)
                i += 1
                Return Task.FromResult(creds(i - 1))
            End Function, Nothing, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20))
        Return s
    End Function

    Public Shared Async Function Until(what As Func(Of Boolean), Optional seconds As Integer = 10) As Task
        Dim t = DateTime.UtcNow.AddSeconds(seconds)
        While Not what()
            If DateTime.UtcNow > t Then Throw New TimeoutException()
            Await Task.Delay(20)
        End While
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        Engine.Dispose()
        _files.Dispose()
    End Sub
End Class
