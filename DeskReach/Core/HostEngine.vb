Option Strict On
Imports System.Buffers.Binary
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks

Namespace DeskReach

    Public Class ScreenInfo
        Public Property Name As String = ""
        Public Property X As Integer
        Public Property Y As Integer
        Public Property W As Integer
        Public Property H As Integer
        Public Property Primary As Boolean

        Public Function Key() As String
            Return X & "," & Y & "," & W & "," & H
        End Function
    End Class

    Public Class CursorState
        ''' <summary>Changes when the shape does.</summary>
        Public Property ShapeId As Long
        Public Property Visible As Boolean
        ''' <summary>Position on the virtual desktop.</summary>
        Public Property X As Integer
        Public Property Y As Integer
    End Class

    ''' <summary>The screens, mouse and keyboard of this PC.</summary>
    Public Interface IScreenSource
        Function Screens() As List(Of ScreenInfo)
        ''' <summary>False when the screen can't be read now (an administrator window or the lock screen, without admin support).</summary>
        Function Capture(screen As ScreenInfo, frame As RawFrame) As Boolean
        Function Cursor() As CursorState
        ''' <summary>PNG and hot spot of the current shape; Nothing if it can't be read.</summary>
        Function CursorImage(ByRef hotX As Integer, ByRef hotY As Integer) As Byte()
        Sub Input(screen As ScreenInfo, data As Byte())
        ''' <summary>Lets go of every key and button that is still down (the line may drop in the middle of a key press).</summary>
        Sub ReleaseAll()
    End Interface

    ''' <summary>Asks the person at this PC. Nothing = refused or no answer.</summary>
    Public Interface IHostPrompt
        Function AskAsync(name As String, id As String, ct As CancellationToken) As Task(Of Permission?)
    End Interface

    ''' <summary>What only the admin-support service can do.</summary>
    Public Interface IHostActions
        ReadOnly Property Available As Boolean
        Sub CtrlAltDel()
        Sub Restart()
    End Interface

    ''' <summary>One step of mouse or keyboard input, as sent on the line.</summary>
    Public Module InputCodec
        Public Const OpMove As Byte = 1, OpButton As Byte = 2, OpWheel As Byte = 3, OpKey As Byte = 4
        ''' <summary>A letter as text, whatever keyboard language the other side has.</summary>
        Public Const OpChar As Byte = 5
        ''' <summary>Phone buttons: 1 back, 2 home, 3 recent apps, 4 notifications.</summary>
        Public Const OpPhone As Byte = 6

        ''' <summary>x and y from 0 to 65535 across the shown screen.</summary>
        Public Function Move(x As Integer, y As Integer) As Byte()
            Return Make(OpMove, x, y, 0)
        End Function
        ''' <summary>0 left, 1 right, 2 middle, 3 back, 4 forward.</summary>
        Public Function Button(n As Integer, down As Boolean) As Byte()
            Return Make(OpButton, n, If(down, 1, 0), 0)
        End Function
        Public Function Wheel(delta As Integer, horizontal As Boolean) As Byte()
            Return Make(OpWheel, delta And &HFFFF, If(horizontal, 1, 0), 0)
        End Function
        Public Function Key(vk As Integer, scan As Integer, down As Boolean, extended As Boolean) As Byte()
            Return Make(OpKey, vk, scan, If(down, 1, 0) Or If(extended, 2, 0))
        End Function

        Public Function Character(ch As Char) As Byte()
            Return Make(OpChar, AscW(ch), 0, 0)
        End Function
        Public Function Phone(action As Integer) As Byte()
            Return Make(OpPhone, action, 0, 0)
        End Function

        Private Function Make(op As Byte, a As Integer, b As Integer, c As Integer) As Byte()
            Dim m(6) As Byte
            m(0) = op
            BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(1, 2), CUShort(a And &HFFFF))
            BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(3, 2), CUShort(b And &HFFFF))
            BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(5, 2), CUShort(c And &HFFFF))
            Return m
        End Function

        Public Function Read(m As Byte(), ByRef op As Byte, ByRef a As Integer, ByRef b As Integer, ByRef c As Integer) As Boolean
            If m Is Nothing OrElse m.Length <> 7 Then Return False
            op = m(0)
            a = BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(1, 2))
            b = BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(3, 2))
            c = BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(5, 2))
            Return op >= OpMove AndAlso op <= OpPhone
        End Function
    End Module

    ''' <summary>
    ''' The side that is helped: waits at the meeting point, lets people in (Allow button, password or ticket), sends the
    ''' screen and carries out input. One person at a time. Files, clipboard, chat and sound are handled by the app of the
    ''' signed-in user (the "companion"), never by the service; this class only checks that they are allowed.
    ''' </summary>
    Public Class HostEngine
        Implements IDisposable

        Private ReadOnly _identity As Identity
        Private ReadOnly _access As AccessStore
        Private ReadOnly _screen As IScreenSource
        Private ReadOnly _prompt As IHostPrompt
        Private ReadOnly _actions As IHostActions
        Private ReadOnly _name As String
        Private ReadOnly _cts As New CancellationTokenSource()
        Private ReadOnly _joins As New ConcurrentDictionary(Of String, PathRace)
        Private ReadOnly _gate As New Object()
        Private _signal As Signaling
        Private _session As HostSession
        Private _asking As Integer
        Private _pending As Integer
        Private ReadOnly _refusals As New Queue(Of Long)
        Private _quietUntil As Long
        Private _companion As Boolean

        Public Event OnlineChanged(online As Boolean)
        Public Event SessionChanged()
        ''' <summary>A message for the companion (already checked against the permissions).</summary>
        Public Event CompanionMessage(kind As Byte, data As Byte())

        Public Property Online As Boolean

        Public Sub New(identity As Identity, access As AccessStore, name As String, screen As IScreenSource, prompt As IHostPrompt, actions As IHostActions)
            _identity = identity : _access = access : _name = name : _screen = screen : _prompt = prompt : _actions = actions
        End Sub

        ''' <summary>Only the screenshots change this.</summary>
        Public Property Platform As String = "windows"
        Public ReadOnly Property Id As String
            Get
                Return _identity.Id
            End Get
        End Property

        Public ReadOnly Property Session As HostSession
            Get
                SyncLock _gate
                    Return _session
                End SyncLock
            End Get
        End Property

        ''' <summary>Someone is signed in and the app is there for files, clipboard, chat and sound.</summary>
        Public Property CompanionPresent As Boolean
            Get
                Return _companion
            End Get
            Set(v As Boolean)
                If v = _companion Then Return
                _companion = v
                Session?.SendCompanionState(v)
            End Set
        End Property

        Public Sub Start(server As String)
            Dim old As Signaling = _signal
            If old IsNot Nothing Then
                RemoveHandler old.MessageReceived, AddressOf OnSignal
                RemoveHandler old.OnlineChanged, AddressOf OnOnline
                old.Dispose()
                OnOnline(False)
            End If
            _signal = New Signaling(server, _identity.Id)
            AddHandler _signal.MessageReceived, AddressOf OnSignal
            AddHandler _signal.OnlineChanged, AddressOf OnOnline
            _signal.StartListening()
        End Sub

        Private Sub OnOnline(v As Boolean)
            Online = v
            RaiseEvent OnlineChanged(v)
        End Sub

        ' ---------- someone wants to connect ----------

        Private Sub OnSignal(m As JsonObject)
            If Json.Str(m, "k") <> "join" Then Return
            Dim joinId As String = Json.Str(m, "j")
            If joinId.Length < 8 OrElse joinId.Length > 40 Then Return
            Dim known As PathRace = Nothing
            If _joins.TryGetValue(joinId, known) Then
                known?.AddTargets(Endpoints.Parse(m("c")), Endpoints.Parse(m("u")))
                Return
            End If
            If _joins.Count >= 6 OrElse Not _joins.TryAdd(joinId, Nothing) Then Return
            Dim signal As Signaling = _signal
            Task.Run(Function() AnswerAsync(signal, joinId, m))
        End Sub

        Private Async Function AnswerAsync(signal As Signaling, joinId As String, m As JsonObject) As Task
            Dim mine As Endpoints = Nothing
            Dim used As Integer = 0
            Using cts As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token)
                Try
                    cts.CancelAfter(TimeSpan.FromSeconds(45))
                    Dim ct As CancellationToken = cts.Token
                    mine = Await Endpoints.OpenAsync(ct)
                    Dim race As New PathRace(mine, joinId, "H"c, Sub(s, via)
                                                                     Interlocked.Increment(used)
                                                                     Task.Run(Function() AcceptAsync(s, via))
                                                                 End Sub, ct)
                    _joins(joinId) = race
                    Dim tell As Func(Of IEnumerable(Of String), Task) =
                        Function(tcp)
                            Dim r As New JsonObject()
                            r("k") = "here" : r("j") = joinId
                            r("c") = Endpoints.ToArray(tcp) : r("u") = Endpoints.ToArray(mine.Udp)
                            Return signal.PublishAsync(r, ct)
                        End Function
                    Await tell(mine.Tcp)
                    race.Start()
                    race.AddTargets(Endpoints.Parse(m("c")), Endpoints.Parse(m("u")))
                    Dim extra As String = Await mine.OpenRouterPortAsync(ct)
                    If extra IsNot Nothing Then Await tell({extra})
                    Await Task.Delay(Timeout.Infinite, ct)
                Catch ex As OperationCanceledException
                Catch ex As Exception
                    Log.Write("Answering a connection request failed", ex)
                End Try
            End Using
            mine?.StopListening()
            mine?.UdpSocket?.Dispose()
            Dim gone As PathRace = Nothing
            ' keep the router port while a connection that may use it is open
            Try
                While used > 0 AndAlso Session IsNot Nothing
                    Await Task.Delay(5000, _cts.Token)
                End While
            Catch
            End Try
            mine?.ReleaseRouter()
            _joins.TryRemove(joinId, gone)
        End Function

        ''' <summary>A stream from one of the paths (tests call it directly).</summary>
        Public Async Function AcceptAsync(stream As Stream, via As String) As Task
            If Interlocked.Increment(_pending) > 8 Then
                Interlocked.Decrement(_pending)
                stream.Dispose()
                Return
            End If
            Dim peer As PeerConnection = Nothing
            Try
                Using t As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token)
                    t.CancelAfter(15000)
                    peer = Await SecureChannel.HandshakeAsync(stream, PeerRole.Host, _identity, _name, Nothing, t.Token)
                End Using
                peer.Via = via
                Await SignInAsync(peer)
            Catch ex As Exception
                If peer IsNot Nothing Then Log.Write("Connection from " & peer.PeerId & " ended before it started", ex)
                If peer IsNot Nothing Then peer.Close("not started") Else stream.Dispose()
            Finally
                Interlocked.Decrement(_pending)
            End Try
        End Function

        Private Async Function SignInAsync(peer As PeerConnection) As Task
            Using t As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token)
                t.CancelAfter(TimeSpan.FromMinutes(3))
                Dim ct As CancellationToken = t.Token
                For attempt As Integer = 1 To 5
                    Dim a As JsonObject = Json.Msg("auth")
                    a("pw") = _access.HasPassword
                    If _access.HasPassword Then a("salt") = _access.Data.PasswordSalt
                    a("wait") = _access.LockedSeconds()
                    Await peer.WriteJsonAsync(a, ct)
                    Dim q As JsonObject = Await peer.ReadJsonAsync(ct)
                    If Json.Str(q, "t") <> "access" Then Throw New InvalidDataException("Unexpected answer")

                    Dim perms As Permission = Permission.None
                    Dim letIn As Boolean = False         ' view only is a yes with no permissions
                    Dim why As String = "refused"
                    Dim how As String = Json.Str(q, "how")
                    Dim pendingRead As Task(Of JsonObject) = Nothing
                    Select Case how
                        Case "password"
                            If _access.CheckPassword(FromBase64(Json.Str(q, "key"))) Then
                                perms = Permission.All
                                letIn = True
                            Else
                                why = If(_access.LockedSeconds() > 0, "locked", "password")
                            End If
                        Case "ticket"
                            letIn = _access.RedeemTicket(peer.PeerId, FromBase64(Json.Str(q, "key")), perms)
                            If Not letIn Then why = "ticket"
                        Case "ask"
                            If Session IsNot Nothing Then
                                why = "busy"
                            ElseIf Not MayAsk() Then
                                why = "quiet"
                            ElseIf Interlocked.CompareExchange(_asking, 1, 0) <> 0 Then
                                why = "busy"
                            Else
                                Try
                                    Await peer.WriteJsonAsync(Json.Msg("asking"), ct)
                                    Using askCts As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(ct)
                                        askCts.CancelAfter(TimeSpan.FromSeconds(60))
                                        ' the viewer says nothing until it is let in; a dropped line closes the question
                                        pendingRead = peer.ReadJsonAsync(ct)
                                        Dim question As Task(Of Permission?) = _prompt.AskAsync(peer.PeerName, peer.PeerId, askCts.Token)
                                        If Await Task.WhenAny(question, pendingRead) Is pendingRead Then
                                            askCts.Cancel()
                                            Throw New IOException("The other side cancelled.")
                                        End If
                                        Dim answer As Permission? = Await question
                                        letIn = answer.HasValue
                                        If letIn Then perms = answer.Value And Permission.All Else Refused()
                                    End Using
                                Finally
                                    Interlocked.Exchange(_asking, 0)
                                End Try
                            End If
                    End Select

                    If Not letIn Then
                        Dim d As JsonObject = Json.Msg("denied")
                        d("why") = why : d("wait") = _access.LockedSeconds()
                        d("again") = (why = "password" OrElse why = "ticket") AndAlso attempt < 5
                        Await peer.WriteJsonAsync(d, ct)
                        If Json.Bool(d, "again") Then Continue For
                        Await peer.CloseSoonAsync("denied")
                        Return
                    End If

                    ' one person at a time; the same person coming back replaces the old, dead line
                    Dim old As HostSession = Session
                    If old IsNot Nothing Then
                        If old.Peer.PeerId <> peer.PeerId Then
                            Dim d As JsonObject = Json.Msg("denied")
                            d("why") = "busy"
                            Await peer.WriteJsonAsync(d, ct)
                            Await peer.CloseSoonAsync("busy")
                            Return
                        End If
                        old.Peer.Close("replaced by a new connection")
                    End If

                    Dim s As New HostSession(Me, peer, perms, how, _screen, _actions, _access)
                    Dim g As JsonObject = Json.Msg("granted")
                    g("perm") = CInt(perms)
                    g("admin") = _actions.Available
                    g("comp") = CompanionPresent
                    g("platform") = Platform
                    g("ticket") = Convert.ToBase64String(_access.NewTicket(peer.PeerId, perms, 300))
                    Await peer.WriteJsonAsync(g, ct)
                    If pendingRead Is Nothing Then pendingRead = peer.ReadJsonAsync(ct)
                    Dim ready As JsonObject = Await pendingRead
                    If Json.Str(ready, "t") <> "ready" Then Throw New InvalidDataException("Unexpected answer")
                    s.WantsVideo = Json.Bool(ready, "h264")
                    SyncLock _gate
                        If _session IsNot Nothing Then
                            peer.Close("busy")
                            Return
                        End If
                        _session = s
                    End SyncLock
                    Log.Write("Connected: " & peer.PeerName & " (" & peer.PeerId & ") by " & how & ", allowed: " & perms.ToString() & ", via " & peer.Via)
                    AddHandler peer.Closed, Sub(p, reason) SessionClosed(s, reason)
                    s.Start()
                    If peer.IsClosed Then SessionClosed(s, "lost")
                    RaiseEvent SessionChanged()
                    Return
                Next
            End Using
        End Function

        Private Shared Function FromBase64(s As String) As Byte()
            Try
                Return Convert.FromBase64String(s)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Three refusals in five minutes: nobody can pop up more questions for a while.</summary>
        Private Sub Refused()
            Dim now As Long = Environment.TickCount64
            SyncLock _refusals
                _refusals.Enqueue(now)
                While _refusals.Count > 0 AndAlso now - _refusals.Peek() > 300000
                    _refusals.Dequeue()
                End While
                If _refusals.Count >= 3 Then
                    _quietUntil = now + 300000
                    _refusals.Clear()
                End If
            End SyncLock
        End Sub

        Private Function MayAsk() As Boolean
            SyncLock _refusals
                Return Environment.TickCount64 >= _quietUntil
            End SyncLock
        End Function

        ''' <summary>How the last connection ended: "left" (the other person ended it), "lost", "stopped" (Stop here) or "restart".</summary>
        Public ReadOnly Property LastEnd As String = ""
        Public ReadOnly Property LastName As String = ""

        Friend Sub SessionClosed(s As HostSession, reason As String)
            SyncLock _gate
                If _session IsNot s Then Return
                _session = Nothing
                _LastEnd = s.EndKind
                _LastName = s.Peer.PeerName
            End SyncLock
            _screen.ReleaseAll()
            Log.Write("Disconnected: " & s.Peer.PeerId & " (" & reason & ")")
            RaiseEvent SessionChanged()
        End Sub

        ''' <summary>The Stop button: ends the connection at once, and the ticket to come back is gone.</summary>
        Public Sub StopSession()
            _access.ClearTicket()
            Dim s As HostSession = Session
            If s Is Nothing Then Return
            s.StopByUser()
        End Sub

        ' ---------- companion ----------

        Private Shared ReadOnly FileMessages As New HashSet(Of String) From {"ls", "lsr", "mk", "put", "pok", "get", "gok", "fack", "fend", "fdone", "ferr", "fcancel"}
        Private Shared ReadOnly ClipFileMessages As New HashSet(Of String) From {"cfiles", "cread", "cok", "cack", "cerr", "cstop"}

        ''' <summary>Which permission a companion message needs; Nothing = not a companion message.</summary>
        Friend Shared Function Needs(kind As Byte, data As Byte()) As Permission?
            Select Case kind
                Case DeskReach.Kind.File : Return Permission.Files
                Case DeskReach.Kind.Voice : Return Permission.None
                Case DeskReach.Kind.Sound : Return Permission.Sound
                Case DeskReach.Kind.Json
                    Dim t As String = ""
                    Try
                        t = Json.Str(TryCast(JsonNode.Parse(Encoding.UTF8.GetString(data)), JsonObject), "t")
                    Catch
                    End Try
                    If t = "chat" OrElse t = "mic" Then Return Permission.None
                    If t = "clip" Then Return Permission.Clipboard
                    If t = "snd" Then Return Permission.Sound
                    If FileMessages.Contains(t) Then Return Permission.Files
                    If ClipFileMessages.Contains(t) Then Return Permission.Files Or Permission.Clipboard
            End Select
            Return Nothing
        End Function

        Friend Sub ToCompanion(kind As Byte, data As Byte())
            RaiseEvent CompanionMessage(kind, data)
        End Sub

        ''' <summary>A message from the companion to the other PC.</summary>
        Public Async Function FromCompanionAsync(kind As Byte, data As Byte()) As Task
            Dim s As HostSession = Session
            If s Is Nothing Then Return
            Dim need As Permission? = Needs(kind, data)
            If Not need.HasValue OrElse (s.Permissions And need.Value) <> need.Value Then Return
            If kind = DeskReach.Kind.File Then
                Try
                    Await s.Peer.SendFileAsync(data)
                Catch
                End Try
            Else
                s.Peer.Send(kind, data)
            End If
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            _cts.Cancel()
            _signal?.Dispose()
            Session?.StopByUser()
        End Sub
    End Class

    ''' <summary>One connected person.</summary>
    Public Class HostSession
        Private ReadOnly _engine As HostEngine
        Private ReadOnly _screen As IScreenSource
        Private ReadOnly _actions As IHostActions
        Private ReadOnly _access As AccessStore
        Private ReadOnly _encoder As New ScreenEncoder()
        Private ReadOnly _quality As New QualityControl()
        Private ReadOnly _acks As New ConcurrentDictionary(Of Integer, Long)
        Private ReadOnly _ackEvent As New AutoResetEvent(False)
        Private _screens As New List(Of ScreenInfo)
        Private _current As ScreenInfo
        Private _wanted As Integer = -1
        Private _paused As Boolean
        Private _reset As Integer
        Private _lastInput As Long

        Public ReadOnly Property Peer As PeerConnection
        Public ReadOnly Property Permissions As Permission
        Public ReadOnly Property How As String
        Public ReadOnly Property Since As DateTime = DateTime.Now

        Friend Sub New(engine As HostEngine, peer As PeerConnection, perms As Permission, how As String, screen As IScreenSource, actions As IHostActions, access As AccessStore)
            _engine = engine : Me.Peer = peer : Permissions = perms : Me.How = how : _screen = screen : _actions = actions : _access = access
        End Sub

        Friend Sub Start()
            AddHandler Peer.Received, AddressOf OnReceived
            Peer.Start()
            Dim t As New Thread(AddressOf ScreenLoop) With {.IsBackground = True, .Name = "screen"}
            t.Start()
        End Sub

        Friend Sub SendCompanionState(v As Boolean)
            Dim o As JsonObject = Json.Msg("comp")
            o("v") = v
            Peer.SendJson(o)
        End Sub

        Friend Property EndKind As String = "lost"
        Private _over As Boolean

        ''' <summary>Nothing is sent or accepted from this moment; only the goodbye still goes out.</summary>
        Friend Sub StopByUser()
            Dim o As JsonObject = Json.Msg("bye")
            o("why") = "stopped"
            _over = True
            EndKind = "stopped"
            Peer.SendJson(o)
            Dim unused As Task = Peer.CloseSoonAsync("stopped by the user", 3000)
            _engine.SessionClosed(Me, "stopped by the user")
        End Sub

        Private Sub OnReceived(p As PeerConnection, kind As Byte, data As Byte())
            If _over Then Return
            If kind = DeskReach.Kind.Input Then
                Dim cur As ScreenInfo = _current
                If (Permissions And Permission.Control) = 0 OrElse cur Is Nothing Then Return
                _lastInput = Environment.TickCount64
                _screen.Input(cur, data)
                Return
            End If
            Dim need As Permission? = HostEngine.Needs(kind, data)
            If need.HasValue Then
                If (Permissions And need.Value) = need.Value Then _engine.ToCompanion(kind, data)
                Return
            End If
            If kind <> DeskReach.Kind.Json Then Return
            Dim m As JsonObject
            Try
                m = TryCast(JsonNode.Parse(Encoding.UTF8.GetString(data)), JsonObject)
            Catch
                Return
            End Try
            Select Case Json.Str(m, "t")
                Case "ack"
                    Dim sent As Long = 0
                    If _acks.TryRemove(CInt(Json.Int(m, "f")), sent) Then _quality.Confirmed(Environment.TickCount64 - sent)
                    _ackEvent.Set()
                Case "screen"
                    _wanted = CInt(Json.Int(m, "n"))
                Case "quality"
                    _quality.Mode = CInt(Json.Int(m, "v"))
                Case "h264"
                    WantsVideo = Json.Bool(m, "v")
                Case "pause"
                    _paused = Json.Bool(m, "v")
                    If Not _paused Then Interlocked.Exchange(_reset, 1)
                Case "ping"
                    Dim r As JsonObject = Json.Msg("pong")
                    r("c") = Json.Int(m, "c")
                    Peer.SendJson(r)
                Case "cad"
                    If (Permissions And Permission.Control) <> 0 AndAlso _actions.Available Then _actions.CtrlAltDel()
                Case "restart"
                    If (Permissions And Permission.Control) = 0 OrElse Not _actions.Available Then Return
                    _access.ExtendTicket(900)
                    _restarting = True
                    EndKind = "restart"
                    Dim o As JsonObject = Json.Msg("bye")
                    o("why") = "restart"
                    Peer.SendJson(o)
                    Log.Write("Restart asked by " & Peer.PeerId)
                    _actions.Restart()
                Case "bye"
                    EndKind = "left"
                    _access.ClearTicket()
                    Peer.Close("the other side disconnected")
            End Select
        End Sub

        Private _restarting As Boolean

        ' ---------- H.264 ----------

        ''' <summary>The viewer can show H.264 and has it on.</summary>
        Friend Property WantsVideo As Boolean
        Private _makingVideo As Task(Of IVideoEncoder)
        Private _videoFor As String = ""
        Private _video As IVideoEncoder

        ''' <summary>Prepares an encoder for this screen size in the background; JPEG is used until it is there.</summary>
        Private Sub CareForVideo(w As Integer, h As Integer)
            If _makingVideo IsNot Nothing Then
                If Not _makingVideo.IsCompleted Then Return
                If _makingVideo.IsCompletedSuccessfully Then _video = _makingVideo.Result Else Log.Write("No H.264 encoder", _makingVideo.Exception?.InnerException)
                _makingVideo = Nothing
                _encoder.Video = _video
                If _video IsNot Nothing Then Log.Write("H.264 with " & _video.Name & If(_video.Hardware, " (graphics card)", " (processor)") & " at " & _video.Width & "x" & _video.Height)
                TellCodec()
            End If
            Dim key As String = If(WantsVideo AndAlso VideoCodecs.NewEncoder IsNot Nothing, w & "x" & h, "")
            If _video IsNot Nothing AndAlso _encoder.Video Is Nothing Then       ' it failed while encoding: not again in this session
                DropVideo()
                WantsVideo = False
                TellCodec()
                Return
            End If
            If key = _videoFor Then Return
            Dim had As Boolean = _video IsNot Nothing
            DropVideo()
            _videoFor = key
            If key <> "" Then
                _makingVideo = Task.Run(Function() VideoCodecs.NewEncoder(w, h))
            ElseIf had Then
                _encoder.Reset()
                TellCodec()
            End If
        End Sub

        Private Sub DropVideo()
            _encoder.Video = Nothing
            _video?.Dispose()
            _video = Nothing
        End Sub

        Private Sub TellCodec()
            Dim o As JsonObject = Json.Msg("codec")
            o("h264") = _video IsNot Nothing
            o("gpu") = _video IsNot Nothing AndAlso _video.Hardware
            Peer.SendJson(o)
        End Sub

        Private Sub SendScreens(list As List(Of ScreenInfo), current As Integer)
            Dim o As JsonObject = Json.Msg("screens")
            Dim a As New JsonArray()
            For Each s As ScreenInfo In list
                a.Add(New JsonObject From {{"name", s.Name}, {"w", s.W}, {"h", s.H}, {"p", s.Primary}})
            Next
            o("list") = a
            o("n") = current
            Peer.SendJson(o)
        End Sub

        Private Sub ScreenLoop()
            Dim frame As New RawFrame()
            Dim frameId As Integer = 0
            Dim nextScreens As Long = 0, nextTicket As Long = Environment.TickCount64 + 60000
            Dim lastCapture As Long = 0, lastChange As Long = Environment.TickCount64
            Dim blocked As Boolean = False
            Dim cost As Double = 16, interval As Double = 33
            Dim shape As Long = Long.MinValue
            Dim curX As Integer = -1, curY As Integer = -1, curVis As Boolean = False
            Try
                While Not Peer.IsClosed AndAlso Not _over
                    Dim now As Long = Environment.TickCount64
                    If now >= nextTicket Then
                        nextTicket = now + 60000
                        If Not _restarting Then _access.ExtendTicket(300)
                    End If

                    ' screens plugged in, removed or resized; or the viewer picked another one
                    If now >= nextScreens OrElse _wanted >= 0 Then
                        nextScreens = now + 1000
                        Dim list As List(Of ScreenInfo) = _screen.Screens()
                        If list.Count > 0 Then
                            Dim pick As ScreenInfo = Nothing
                            Dim want As Integer = _wanted
                            If want >= 0 AndAlso want < list.Count Then
                                pick = list(want)
                            ElseIf _current IsNot Nothing Then
                                pick = list.Find(Function(s) s.Key() = _current.Key())
                            End If
                            If pick Is Nothing Then pick = If(list.Find(Function(s) s.Primary), list(0))
                            Dim changed As Boolean = _current Is Nothing OrElse pick.Key() <> _current.Key() OrElse
                                                     Not list.Select(Function(s) s.Key()).SequenceEqual(_screens.Select(Function(s) s.Key())) OrElse want >= 0
                            _wanted = -1
                            _screens = list
                            If changed Then
                                _current = pick
                                _encoder.Reset()
                                SendScreens(list, list.IndexOf(pick))
                            End If
                        End If
                    End If

                    SendCursor(shape, curX, curY, curVis)

                    ' an answer that never comes must not stop the picture for good
                    For Each kv In _acks
                        If now - kv.Value > 15000 Then _acks.TryRemove(kv.Key, 0)
                    Next
                    Dim gap As Integer = If(now - lastChange > 2000 AndAlso now - _lastInput > 1000, 80, 32)
                    ' a fast PC sends video with up to 60 pictures per second, using at most half of one core's time
                    If _encoder.VideoActive(now) Then gap = Math.Max(16, Math.Min(32, CInt(cost * 2)))
                    If _current Is Nothing OrElse _paused OrElse _acks.Count >= If(_encoder.VideoActive(now), 6, 2) OrElse now - lastCapture < gap Then
                        _ackEvent.WaitOne(4)
                        Continue While
                    End If
                    interval = interval * 0.9 + Math.Min(100, now - lastCapture) * 0.1
                    lastCapture = now
                    Dim ok As Boolean = _screen.Capture(_current, frame)
                    If ok = blocked Then
                        blocked = Not ok
                        Dim o As JsonObject = Json.Msg("blocked")
                        o("v") = blocked
                        Peer.SendJson(o)
                    End If
                    If Not ok Then
                        Thread.Sleep(150)
                        Continue While
                    End If
                    If Interlocked.Exchange(_reset, 0) = 1 Then _encoder.Reset()
                    CareForVideo(frame.Width, frame.Height)
                    ' encoders count on 30 pictures per second
                    _encoder.VideoBitrate = CInt(_quality.Bitrate(CLng(frame.Width) * frame.Height) * Math.Max(0.5, Math.Min(1, interval / 33)))
                    Dim parts As List(Of Byte()) = _encoder.Encode(frame, frameId + 1, _quality.Quality, now)
                    cost = cost * 0.9 + (Environment.TickCount64 - now) * 0.1
                    If parts.Count = 0 Then Continue While
                    frameId += 1
                    lastChange = now
                    _acks(frameId) = Environment.TickCount64
                    For Each part As Byte() In parts
                        Peer.SendScreenAsync(part).GetAwaiter().GetResult()
                    Next
                End While
            Catch ex As Exception
                If Not Peer.IsClosed Then
                    Log.Write("Sending the screen failed", ex)
                    Peer.Close("sending the screen failed")
                End If
            End Try
            DropVideo()
            If _makingVideo IsNot Nothing Then
                Dim unused As Task = _makingVideo.ContinueWith(Sub(t) If t.IsCompletedSuccessfully Then t.Result?.Dispose())
            End If
        End Sub

        Private Sub SendCursor(ByRef shape As Long, ByRef x As Integer, ByRef y As Integer, ByRef vis As Boolean)
            Dim c As CursorState = _screen.Cursor()
            Dim cur As ScreenInfo = _current
            If c Is Nothing OrElse cur Is Nothing Then Return
            Dim o As JsonObject = Nothing
            If c.ShapeId <> shape AndAlso c.Visible Then
                shape = c.ShapeId
                Dim hx As Integer = 0, hy As Integer = 0
                Dim png As Byte() = _screen.CursorImage(hx, hy)
                If png IsNot Nothing Then
                    o = Json.Msg("cur")
                    o("png") = Convert.ToBase64String(png) : o("hx") = hx : o("hy") = hy
                End If
            End If
            If c.X <> x OrElse c.Y <> y OrElse c.Visible <> vis Then
                x = c.X : y = c.Y : vis = c.Visible
                If o Is Nothing Then o = Json.Msg("cur")
            End If
            If o Is Nothing Then Return
            o("x") = x - cur.X : o("y") = y - cur.Y : o("v") = vis
            Peer.SendJson(o)
        End Sub
    End Class

End Namespace
