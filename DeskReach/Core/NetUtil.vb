Option Strict On
Imports System.Buffers.Binary
Imports System.Collections.Generic
Imports System.Linq
Imports System.Net
Imports System.Net.NetworkInformation
Imports System.Net.Sockets
Imports System.Security.Cryptography
Imports System.Threading
Imports System.Threading.Tasks

Namespace DeskReach

    ''' <summary>Addresses, STUN and the ways two apps find each other without anyone changing router settings.</summary>
    Public Module NetUtil

        ' ---------- candidate strings: "1.2.3.4:5000" or "[2a02::1]:5000" ----------

        Public Function FormatEndpoint(ep As IPEndPoint) As String
            If ep.AddressFamily = AddressFamily.InterNetworkV6 Then Return "[" & ep.Address.ToString() & "]:" & ep.Port
            Return ep.Address.ToString() & ":" & ep.Port
        End Function

        Public Function TryParseEndpoint(s As String, ByRef ep As IPEndPoint) As Boolean
            ep = Nothing
            If String.IsNullOrWhiteSpace(s) Then Return False
            Return IPEndPoint.TryParse(s.Trim(), ep) AndAlso ep.Port > 0
        End Function

        ''' <summary>Private, CGNAT (100.64/10), link-local or loopback IPv4.</summary>
        Public Function IsPrivateV4(a As IPAddress) As Boolean
            If a.AddressFamily <> AddressFamily.InterNetwork Then Return False
            Dim b As Byte() = a.GetAddressBytes()
            Return b(0) = 10 OrElse b(0) = 127 OrElse (b(0) = 172 AndAlso b(1) >= 16 AndAlso b(1) <= 31) _
                OrElse (b(0) = 192 AndAlso b(1) = 168) OrElse (b(0) = 169 AndAlso b(1) = 254) _
                OrElse (b(0) = 100 AndAlso b(1) >= 64 AndAlso b(1) <= 127) OrElse b(0) = 0
        End Function

        ''' <summary>Global unicast IPv6 (2000::/3), not temporary-looking link-local/ULA.</summary>
        Public Function IsGlobalV6(a As IPAddress) As Boolean
            If a.AddressFamily <> AddressFamily.InterNetworkV6 Then Return False
            If a.IsIPv6LinkLocal OrElse a.IsIPv6SiteLocal OrElse a.IsIPv6Multicast OrElse IPAddress.IPv6Loopback.Equals(a) Then Return False
            Dim b As Byte() = a.GetAddressBytes()
            Return (b(0) And &HE0) = &H20
        End Function

        ''' <summary>IPv4 LAN addresses and global IPv6 addresses of this PC (adapters that are up, no virtual/loopback).</summary>
        Public Function LocalAddresses() As List(Of IPAddress)
            Dim list As New List(Of IPAddress)
            Try
                For Each nic As NetworkInterface In NetworkInterface.GetAllNetworkInterfaces()
                    If nic.OperationalStatus <> OperationalStatus.Up Then Continue For
                    If nic.NetworkInterfaceType = NetworkInterfaceType.Loopback OrElse nic.NetworkInterfaceType = NetworkInterfaceType.Tunnel Then Continue For
                    Dim d As String = (nic.Description & " " & nic.Name).ToLowerInvariant()
                    If d.Contains("virtual") OrElse d.Contains("vmware") OrElse d.Contains("hyper-v") OrElse d.Contains("vethernet") OrElse d.Contains("wsl") Then Continue For
                    Dim props As IPInterfaceProperties = nic.GetIPProperties()
                    If props.GatewayAddresses.Count = 0 Then Continue For
                    For Each ua As UnicastIPAddressInformation In props.UnicastAddresses
                        Dim a As IPAddress = ua.Address
                        If a.AddressFamily = AddressFamily.InterNetwork AndAlso Not IPAddress.IsLoopback(a) Then
                            list.Add(a)
                        ElseIf IsGlobalV6(a) Then
                            list.Add(a)
                        End If
                    Next
                Next
            Catch ex As Exception
                Log.Write("Listing network addresses failed", ex)
            End Try
            Return list.Distinct().ToList()
        End Function

        ''' <summary>The LAN IPv4 address used to reach the internet (for UPnP's "internal client").</summary>
        Public Function PrimaryLanAddress() As IPAddress
            Try
                Using s As New Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
                    s.Connect("8.8.8.8", 53)          ' UDP connect sends nothing, it only picks the route
                    Return CType(s.LocalEndPoint, IPEndPoint).Address
                End Using
            Catch
                Return LocalAddresses().FirstOrDefault(Function(a) a.AddressFamily = AddressFamily.InterNetwork)
            End Try
        End Function

        ' ---------- STUN (RFC 5389 binding request over UDP) ----------

        Public ReadOnly StunServers As String() = {"stun.l.google.com:19302", "stun.cloudflare.com:3478", "stun1.l.google.com:19302"}

        Public Function BuildStunRequest(txId As Byte()) As Byte()
            Dim req(19) As Byte
            BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(0, 2), &H1)            ' binding request
            BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(2, 2), 0)
            BinaryPrimitives.WriteUInt32BigEndian(req.AsSpan(4, 4), &H2112A442UI)   ' magic cookie
            Buffer.BlockCopy(txId, 0, req, 8, 12)
            Return req
        End Function

        ''' <summary>Reads (XOR-)MAPPED-ADDRESS from a binding success response, or Nothing.</summary>
        Public Function ParseStunResponse(resp As Byte(), txId As Byte()) As IPEndPoint
            If resp Is Nothing OrElse resp.Length < 20 Then Return Nothing
            If BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(0, 2)) <> &H101 Then Return Nothing
            If BinaryPrimitives.ReadUInt32BigEndian(resp.AsSpan(4, 4)) <> &H2112A442UI Then Return Nothing
            For i As Integer = 0 To 11
                If resp(8 + i) <> txId(i) Then Return Nothing
            Next
            Dim len As Integer = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(2, 2))
            Dim pos As Integer = 20
            Dim fallback As IPEndPoint = Nothing
            While pos + 4 <= Math.Min(resp.Length, 20 + len)
                Dim type As Integer = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(pos, 2))
                Dim alen As Integer = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(pos + 2, 2))
                Dim v As Integer = pos + 4
                If v + alen > resp.Length Then Exit While
                If (type = &H20 OrElse type = &H1) AndAlso alen >= 8 Then
                    Dim family As Byte = resp(v + 1)
                    Dim port As Integer = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(v + 2, 2))
                    Dim addr As Byte()
                    If family = 1 Then
                        addr = resp.AsSpan(v + 4, 4).ToArray()
                    ElseIf family = 2 AndAlso alen >= 20 Then
                        addr = resp.AsSpan(v + 4, 16).ToArray()
                    Else
                        addr = Nothing
                    End If
                    If addr IsNot Nothing Then
                        If type = &H20 Then
                            port = port Xor &H2112
                            Dim key(15) As Byte
                            key(0) = &H21 : key(1) = &H12 : key(2) = &HA4 : key(3) = &H42
                            Buffer.BlockCopy(txId, 0, key, 4, 12)
                            For i As Integer = 0 To addr.Length - 1
                                addr(i) = addr(i) Xor key(i)
                            Next
                            Return New IPEndPoint(New IPAddress(addr), port)
                        End If
                        fallback = New IPEndPoint(New IPAddress(addr), port)
                    End If
                End If
                pos = v + ((alen + 3) And Not 3)
            End While
            Return fallback
        End Function

        ''' <summary>This network's public IPv4 address as seen by a STUN server (Nothing when none answered).</summary>
        Public Async Function StunPublicAddressAsync(ct As CancellationToken) As Task(Of IPEndPoint)
            Using udp As New UdpClient(AddressFamily.InterNetwork)
                Return Await StunAsync(udp, ct)
            End Using
        End Function

        ''' <summary>
        ''' The public address and port of this UDP socket (what the router turned it into). For UDP hole punching the
        ''' exact port matters, so the socket that asks is the socket that is used afterwards.
        ''' </summary>
        Public Async Function StunAsync(udp As UdpClient, ct As CancellationToken) As Task(Of IPEndPoint)
            For Each server As String In StunServers
                Try
                    Dim parts As String() = server.Split(":"c)
                    Dim addrs As IPAddress() = Await Dns.GetHostAddressesAsync(parts(0), AddressFamily.InterNetwork, ct)
                    If addrs.Length = 0 Then Continue For
                    Dim tx As Byte() = RandomNumberGenerator.GetBytes(12)
                    Dim req As Byte() = BuildStunRequest(tx)
                    Dim target As New IPEndPoint(addrs(0), Integer.Parse(parts(1)))
                    For attempt As Integer = 1 To 3
                        Await udp.SendAsync(req, target, ct)
                        Using t As New CancellationTokenSource(800)
                            Using linked = CancellationTokenSource.CreateLinkedTokenSource(ct, t.Token)
                                Try
                                    While True
                                        Dim r As UdpReceiveResult = Await udp.ReceiveAsync(linked.Token)
                                        Dim ep As IPEndPoint = ParseStunResponse(r.Buffer, tx)
                                        If ep IsNot Nothing Then Return ep       ' other packets (a peer's punches) are skipped
                                    End While
                                Catch ex As OperationCanceledException When Not ct.IsCancellationRequested
                                End Try
                            End Using
                        End Using
                    Next
                Catch ex As OperationCanceledException When ct.IsCancellationRequested
                    Throw
                Catch ex As SocketException When ex.SocketErrorCode = SocketError.ConnectionReset
                    ' Windows reports an ICMP "port unreachable" from an earlier packet this way: try the next server
                Catch ex As Exception
                    Log.Write("STUN " & server & " failed", ex)
                End Try
            Next
            Return Nothing
        End Function

        ''' <summary>A UDP socket on a free port that doesn't stop working when a peer's port is closed (Windows ICMP reset).</summary>
        Public Function NewUdp() As UdpClient
            Dim u As New UdpClient(New IPEndPoint(IPAddress.Any, 0))
            Try
                Const SIO_UDP_CONNRESET As Integer = -1744830452
                u.Client.IOControl(SIO_UDP_CONNRESET, {0, 0, 0, 0}, Nothing)
            Catch
                ' not on Windows
            End Try
            Return u
        End Function

        Public ReadOnly PunchPayload As Byte() = System.Text.Encoding.ASCII.GetBytes("DESKREACH-PUNCH")

        ''' <summary>Sends a few small packets to each target, so this side's router expects packets from them.</summary>
        Public Async Function SendPunchesAsync(udp As UdpClient, targets As IEnumerable(Of IPEndPoint), count As Integer, gapMs As Integer, ct As CancellationToken) As Task
            Dim list As List(Of IPEndPoint) = targets.Where(Function(e) e.AddressFamily = AddressFamily.InterNetwork).Distinct().ToList()
            For i As Integer = 1 To count
                For Each ep As IPEndPoint In list
                    Try
                        Await udp.SendAsync(PunchPayload, ep, ct)
                    Catch ex As SocketException
                    End Try
                Next
                Await Task.Delay(gapMs, ct)
            Next
        End Function

        ' ---------- connecting ----------

        ''' <summary>A TCP socket that may share its local port with a listener (needed for hole punching).</summary>
        Public Function NewSharedSocket(family As AddressFamily, localPort As Integer) As Socket
            Dim s As New Socket(family, SocketType.Stream, ProtocolType.Tcp)
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, True)
            s.NoDelay = True
            If family = AddressFamily.InterNetworkV6 Then
                s.Bind(New IPEndPoint(IPAddress.IPv6Any, localPort))
            Else
                s.Bind(New IPEndPoint(IPAddress.Any, localPort))
            End If
            Return s
        End Function

        ''' <summary>Tries one address; Nothing when it doesn't answer within the time.</summary>
        Public Async Function TryConnectAsync(ep As IPEndPoint, timeoutMs As Integer, ct As CancellationToken, Optional localPort As Integer = 0) As Task(Of Socket)
            Dim s As Socket = If(localPort > 0, NewSharedSocket(ep.AddressFamily, localPort), New Socket(ep.AddressFamily, SocketType.Stream, ProtocolType.Tcp) With {.NoDelay = True})
            Using t As New CancellationTokenSource(timeoutMs)
                Using linked = CancellationTokenSource.CreateLinkedTokenSource(ct, t.Token)
                    Try
                        Await s.ConnectAsync(ep, linked.Token)
                        Return s
                    Catch
                        s.Dispose()
                        Return Nothing
                    End Try
                End Using
            End Using
        End Function

        ''' <summary>Tries all addresses at once and keeps the first that connects (the others are closed).</summary>
        Public Async Function ConnectFirstAsync(candidates As IEnumerable(Of IPEndPoint), timeoutMs As Integer, ct As CancellationToken, Optional localPort As Integer = 0) As Task(Of Socket)
            Dim list As List(Of IPEndPoint) = candidates.Distinct().ToList()
            If list.Count = 0 Then Return Nothing
            Using cts As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(ct)
                Dim tasks As List(Of Task(Of Socket)) = list.Select(Function(ep) TryConnectAsync(ep, timeoutMs, cts.Token, localPort)).ToList()
                Dim winner As Socket = Nothing
                While tasks.Count > 0
                    Dim done As Task(Of Socket) = Await Task.WhenAny(tasks)
                    tasks.Remove(done)
                    Dim s As Socket = Await done
                    If s IsNot Nothing Then
                        If winner Is Nothing Then
                            winner = s
                            cts.Cancel()
                        Else
                            s.Dispose()
                        End If
                    End If
                End While
                Return winner
            End Using
        End Function

        ''' <summary>
        ''' TCP hole punching: both sides keep connecting to each other from the port the other side expects, at the same
        ''' time, so each router sees outgoing traffic and lets the other side's packets in (TCP "simultaneous open").
        ''' Works on most home routers that keep the port number; routers that change it (some mobile networks) can't be
        ''' punched this way.
        ''' </summary>
        Public Async Function PunchAsync(targets As IEnumerable(Of IPEndPoint), localPort As Integer, durationMs As Integer, ct As CancellationToken) As Task(Of Socket)
            Dim list As List(Of IPEndPoint) = targets.Distinct().ToList()
            If list.Count = 0 Then Return Nothing
            Dim until As DateTime = DateTime.UtcNow.AddMilliseconds(durationMs)
            While DateTime.UtcNow < until AndAlso Not ct.IsCancellationRequested
                Dim s As Socket = Nothing
                Try
                    s = Await ConnectFirstAsync(list, 1500, ct, localPort)
                Catch ex As SocketException
                    ' the port can be briefly busy (TIME_WAIT) between attempts
                End Try
                If s IsNot Nothing Then Return s
                Try
                    Await Task.Delay(250, ct)
                Catch ex As OperationCanceledException
                    Exit While
                End Try
            End While
            Return Nothing
        End Function
    End Module

End Namespace
