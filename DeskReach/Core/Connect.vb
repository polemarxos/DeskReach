Option Strict On
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.Sockets
Imports System.Security.Cryptography
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks

Namespace DeskReach

    ''' <summary>Shown to the user as it is (Code lets the window translate it).</summary>
    Public Class ConnectException
        Inherits Exception
        Public ReadOnly Property Code As String
        Public Sub New(code As String, message As String, Optional inner As Exception = Nothing)
            MyBase.New(message, inner)
            Me.Code = code
        End Sub
    End Class

    ''' <summary>
    ''' One side's sockets for one connection attempt: a TCP listener, a UDP socket with its public address, and a port on
    ''' the router if it gives one. They exist only during the attempt, so an idle PC has no open port.
    ''' </summary>
    Public Class Endpoints
        Implements IDisposable

        Public ReadOnly Property Tcp As New List(Of String)
        Public ReadOnly Property Udp As New List(Of String)
        Public ReadOnly Property Listeners As New List(Of TcpListener)
        Public ReadOnly Property Port As Integer
        Public Property UdpSocket As UdpClient
        Public Property Upnp As UpnpPortMapper

        ''' <summary>Tests: this PC only, and which paths to use.</summary>
        Public Shared Property LocalOnly As Boolean
        Public Shared Property UseTcp As Boolean = True
        ''' <summary>Tests: the name this PC has for the other side (an emulator sees it as 10.0.2.2).</summary>
        Public Shared Property LocalName As IPAddress = IPAddress.Loopback

        Public Shared Async Function OpenAsync(ct As CancellationToken) As Task(Of Endpoints)
            Dim e As New Endpoints()
            Dim bind As IPAddress = If(LocalOnly, IPAddress.Loopback, IPAddress.Any)
            If UseTcp Then
                Dim l As New TcpListener(bind, 0)
                l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, True)
                l.Start()
                e._Port = CType(l.LocalEndpoint, IPEndPoint).Port
                e.Listeners.Add(l)
                If Not LocalOnly Then
                    Try
                        Dim l6 As New TcpListener(IPAddress.IPv6Any, e.Port)
                        l6.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, True)
                        l6.Server.DualMode = False
                        l6.Start()
                        e.Listeners.Add(l6)
                    Catch ex As Exception
                        Log.Write("No IPv6 listener", ex)
                    End Try
                End If
            End If
            e.UdpSocket = NetUtil.NewUdp()
            Dim udpPort As Integer = CType(e.UdpSocket.Client.LocalEndPoint, IPEndPoint).Port
            Dim addrs As List(Of IPAddress) = If(LocalOnly, New List(Of IPAddress) From {LocalName}, NetUtil.LocalAddresses())
            For Each a As IPAddress In addrs
                If UseTcp Then e.Tcp.Add(NetUtil.FormatEndpoint(New IPEndPoint(a, e.Port)))
                If a.AddressFamily = AddressFamily.InterNetwork Then e.Udp.Add(NetUtil.FormatEndpoint(New IPEndPoint(a, udpPort)))
            Next
            If Not LocalOnly Then
                Dim pub As IPEndPoint = Await NetUtil.StunAsync(e.UdpSocket, ct)
                If pub IsNot Nothing Then
                    e.Udp.Insert(0, NetUtil.FormatEndpoint(pub))
                    If UseTcp Then e.Tcp.Add(NetUtil.FormatEndpoint(New IPEndPoint(pub.Address, e.Port)))
                End If
            End If
            Return e
        End Function

        ''' <summary>Asks the router for a port; the extra address, or Nothing.</summary>
        Public Async Function OpenRouterPortAsync(ct As CancellationToken) As Task(Of String)
            If LocalOnly OrElse Not UseTcp Then Return Nothing
            Dim u As New UpnpPortMapper()
            Dim why As String = Await u.MapAsync(Port, ct)
            If u.MappedPort > 0 Then Upnp = u
            If why = "" Then Return NetUtil.FormatEndpoint(New IPEndPoint(u.ExternalAddress, u.MappedPort))
            Log.Write("Router port: " & why)
            Return Nothing
        End Function

        Public Shared Function Parse(node As JsonNode) As List(Of IPEndPoint)
            Dim list As New List(Of IPEndPoint)
            Dim arr As JsonArray = TryCast(node, JsonArray)
            If arr Is Nothing Then Return list
            For Each n As JsonNode In arr
                Dim ep As IPEndPoint = Nothing
                If n IsNot Nothing AndAlso n.GetValueKind() = System.Text.Json.JsonValueKind.String AndAlso NetUtil.TryParseEndpoint(n.GetValue(Of String)(), ep) Then list.Add(ep)
                If list.Count >= 16 Then Exit For
            Next
            Return list
        End Function

        Public Shared Function ToArray(items As IEnumerable(Of String)) As JsonArray
            Dim a As New JsonArray()
            For Each s As String In items.Distinct()
                a.Add(s)
            Next
            Return a
        End Function

        ''' <summary>Everything except the UDP socket when a stream has taken it over, and the router port (still in use by a connection).</summary>
        Public Sub StopListening()
            For Each l As TcpListener In Listeners
                l.Stop()
            Next
        End Sub

        Public Sub ReleaseRouter()
            Dim u As UpnpPortMapper = Upnp
            Upnp = Nothing
            If u IsNot Nothing Then Task.Run(Function() u.UnmapAsync())
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            StopListening()
            UdpSocket?.Dispose()
            ReleaseRouter()
        End Sub
    End Class

    ''' <summary>
    ''' All direct paths at once, the same on both sides: accept TCP, connect TCP (also from our listening port, so both
    ''' routers let it through), and UDP through both routers. No server in the middle: if every path is blocked, there is
    ''' no connection.
    ''' </summary>
    Public Class PathRace
        Private ReadOnly _mine As Endpoints
        Private ReadOnly _joinId As String
        Private ReadOnly _role As Char
        Private ReadOnly _onStream As Action(Of Stream, String)
        Private ReadOnly _ct As CancellationToken
        Private ReadOnly _tcp As New HashSet(Of String)
        Private ReadOnly _udp As New List(Of IPEndPoint)

        Public Sub New(mine As Endpoints, joinId As String, role As Char, onStream As Action(Of Stream, String), ct As CancellationToken)
            _mine = mine : _joinId = joinId : _role = role : _onStream = onStream : _ct = ct
        End Sub

        Public Sub Start()
            For Each l As TcpListener In _mine.Listeners
                Dim lst As TcpListener = l
                Task.Run(Async Function()
                             Try
                                 While Not _ct.IsCancellationRequested
                                     Offer(Await lst.AcceptSocketAsync(_ct))
                                 End While
                             Catch
                             End Try
                         End Function)
            Next
            Task.Run(Async Function()
                         Try
                             Dim found As IPEndPoint = Await UdpLink.PunchAsync(_mine.UdpSocket, AddressOf UdpTargets, _joinId, _role, 35000, _ct)
                             If found Is Nothing Then Return
                             Dim s As Stream = UdpLink.OpenStream(_mine.UdpSocket, found, _joinId)
                             _mine.UdpSocket = Nothing           ' the stream owns it now
                             _onStream(s, found.ToString() & " (UDP)")
                         Catch ex As Exception
                             If Not _ct.IsCancellationRequested Then Log.Write("UDP path failed", ex)
                         End Try
                     End Function)
        End Sub

        Private Function UdpTargets() As List(Of IPEndPoint)
            SyncLock _udp
                Return _udp.ToList()
            End SyncLock
        End Function

        ''' <summary>Addresses of the other side; can be called again when it finds more.</summary>
        Public Sub AddTargets(tcp As List(Of IPEndPoint), udp As List(Of IPEndPoint))
            SyncLock _udp
                For Each ep As IPEndPoint In udp
                    If Not _udp.Contains(ep) Then _udp.Add(ep)
                Next
            End SyncLock
            If Not Endpoints.UseTcp Then Return
            Dim fresh As New List(Of IPEndPoint)
            SyncLock _tcp
                For Each ep As IPEndPoint In tcp
                    If _tcp.Add(ep.ToString()) Then fresh.Add(ep)
                Next
            End SyncLock
            If fresh.Count = 0 Then Return
            If _role = "G"c Then
                Task.Run(Async Function()
                             Dim s As Socket = Await NetUtil.ConnectFirstAsync(fresh, 6000, _ct)
                             If s IsNot Nothing Then Offer(s)
                         End Function)
            End If
            If Not Endpoints.LocalOnly Then
                Task.Run(Async Function()
                             ' the normal connection goes first; this is for PCs behind two routers
                             Await Task.Delay(1500)
                             Dim s As Socket = Await NetUtil.PunchAsync(fresh, _mine.Port, 30000, _ct)
                             If s IsNot Nothing Then Offer(s)
                         End Function)
            End If
        End Sub

        Private Sub Offer(s As Socket)
            s.NoDelay = True
            _onStream(New NetworkStream(s, ownsSocket:=True), If(s.RemoteEndPoint?.ToString(), "?"))
        End Sub
    End Class

    ''' <summary>The viewer's side: find the PC through the meeting point, then connect straight to it.</summary>
    Public Module Connector

        Public Async Function ConnectAsync(targetId As String, me_ As Identity, myName As String, server As String, progress As Action(Of String), outerCt As CancellationToken) As Task(Of PeerConnection)
            Dim joinId As String = Convert.ToHexString(RandomNumberGenerator.GetBytes(8))
            Dim winner As New TaskCompletionSource(Of (Link As Stream, Via As String))(TaskCreationOptions.RunContinuationsAsynchronously)
            Dim answered As New TaskCompletionSource(Of Boolean)(TaskCreationOptions.RunContinuationsAsynchronously)
            Dim link As (Link As Stream, Via As String) = Nothing
            Dim mine As Endpoints = Nothing
            Using cts As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(outerCt)
                cts.CancelAfter(TimeSpan.FromSeconds(50))
                Dim ct As CancellationToken = cts.Token
                Using signal As New Signaling(server, targetId)
                    Try
                        progress?.Invoke("prepare")
                        mine = Await Endpoints.OpenAsync(ct)
                        Dim ends As Endpoints = mine
                        Dim race As New PathRace(mine, joinId, "G"c,
                                                 Sub(s, via)
                                                     If Not winner.TrySetResult((s, via)) Then s.Dispose()
                                                 End Sub, ct)
                        AddHandler signal.MessageReceived,
                            Sub(m)
                                If Json.Str(m, "k") <> "here" OrElse Json.Str(m, "j") <> joinId Then Return
                                answered.TrySetResult(True)
                                race.AddTargets(Endpoints.Parse(m("c")), Endpoints.Parse(m("u")))
                            End Sub
                        signal.StartListening()
                        Await signal.ListeningAsync(ct)
                        progress?.Invoke("search")
                        Dim ask As Func(Of IEnumerable(Of String), Task) =
                            Function(extra)
                                Dim j As New JsonObject()
                                j("k") = "join" : j("j") = joinId
                                j("c") = Endpoints.ToArray(extra.Concat(ends.Tcp)) : j("u") = Endpoints.ToArray(ends.Udp)
                                Return signal.PublishAsync(j, ct)
                            End Function
                        Try
                            Await ask({})
                        Catch ex As Exception When Not ct.IsCancellationRequested
                            Throw New ConnectException("server", "Can't reach the meeting point (" & ex.Message & "). Check the internet connection.", ex)
                        End Try
                        race.Start()
                        Dim unused As Task = Task.Run(Async Function()
                                                          Try
                                                              Dim extra As String = Await ends.OpenRouterPortAsync(ct)
                                                              If extra IsNot Nothing Then Await ask({extra})
                                                          Catch
                                                          End Try
                                                      End Function)
                        ' ask once more if there is no answer (a message can get lost)
                        If Await Task.WhenAny(answered.Task, winner.Task, Task.Delay(7000, ct)) IsNot answered.Task AndAlso Not winner.Task.IsCompleted Then
                            Await ask({})
                            Await Task.WhenAny(answered.Task, winner.Task, Task.Delay(9000, ct))
                            If Not answered.Task.IsCompleted AndAlso Not winner.Task.IsCompleted Then
                                Throw New ConnectException("offline", "The other PC didn't answer. Check the address, and that DeskReach is open there and connected to the internet.")
                            End If
                        End If
                        progress?.Invoke("connect")
                        If Await Task.WhenAny(winner.Task, Task.Delay(32000, ct)) IsNot winner.Task Then
                            Throw New ConnectException("blocked", "The other PC was found, but the two networks don't allow a direct connection. Try from another network, or turn on UPnP in one of the routers.")
                        End If
                        link = Await winner.Task
                    Catch ex As OperationCanceledException When Not outerCt.IsCancellationRequested
                        Throw New ConnectException("blocked", "No direct connection could be made in time.", ex)
                    Finally
                        cts.Cancel()
                        If link.Link Is Nothing Then
                            If Not winner.TrySetCanceled() AndAlso winner.Task.IsCompletedSuccessfully Then winner.Task.Result.Link.Dispose()
                            mine?.Dispose()
                        End If
                    End Try
                End Using
            End Using
            mine.StopListening()
            Log.Write("Connected to " & targetId & " via " & link.Via)
            progress?.Invoke("secure")
            Dim peer As PeerConnection
            Try
                Using t As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(outerCt)
                    t.CancelAfter(15000)
                    peer = Await SecureChannel.HandshakeAsync(link.Link, PeerRole.Viewer, me_, myName, targetId, t.Token)
                End Using
            Catch ex As Exception
                link.Link.Dispose()
                mine.Dispose()
                If TypeOf ex Is System.Security.Authentication.AuthenticationException Then Throw New ConnectException("identity", ex.Message, ex)
                Throw New ConnectException("lost", "The connection failed: " & ex.Message, ex)
            End Try
            peer.Via = link.Via
            Dim used As Endpoints = mine
            AddHandler peer.Closed, Sub(s, r) used.Dispose()
            Return peer
        End Function
    End Module

End Namespace
