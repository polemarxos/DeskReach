Option Strict On
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.Sockets
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks
Imports KcpSharp

Namespace DeskReach

    ''' <summary>
    ''' The path through both routers over UDP, on any Windows: both apps send small packets to each other's exact public
    ''' UDP address (from STUN) until each hears the other, then a reliable stream (KCP) runs over that same socket, so
    ''' the hole the routers opened is the one that is used. The encryption (SecureChannel) runs inside, as on TCP.
    ''' </summary>
    Public Module UdpLink

        Private Const Magic As String = "DRP1"
        Public Const SendQueueSegments As Integer = 2048
        ''' <summary>Stream data waits while more than this many packets are queued but not yet sent (keeps the delay for input and chat short).</summary>
        Public Const BulkQueueLimit As Integer = 32
        ''' <summary>Packets in flight at most (~150 KB): fast enough for the screen on a slow line, small enough not to flood it.</summary>
        Public Const SendWindowSegments As Integer = 128

        Public Function PunchPacket(joinId As String, role As Char) As Byte()
            Return Encoding.ASCII.GetBytes(Magic & "|" & joinId & "|" & role)
        End Function

        ''' <summary>The other side's punch packet for this join? (role H = host, G = guest)</summary>
        Public Function IsPeerPunch(data As Byte(), length As Integer, joinId As String, peerRole As Char) As Boolean
            If length < 8 OrElse length > 100 Then Return False
            Dim s As String = Encoding.ASCII.GetString(data, 0, length)
            Return s = Magic & "|" & joinId & "|" & peerRole
        End Function

        ''' <summary>Same id on both sides, made from the join id.</summary>
        Public Function ConversationId(joinId As String) As Integer
            Dim h As Integer = 17
            For Each c As Char In joinId
                h = CInt((CLng(h) * 31 + AscW(c)) And &H7FFFFFFFL)
            Next
            Return Math.Max(1, h)
        End Function

        ''' <summary>
        ''' Sends punches to every target until a punch from the other side arrives (or the time is up). Targets can be
        ''' added while it runs (the host's answer may come later than the host's first packets). Returns the address the
        ''' other side's packets came from, or Nothing.
        ''' </summary>
        Public Async Function PunchAsync(udp As UdpClient, targets As Func(Of List(Of IPEndPoint)), joinId As String, myRole As Char,
                                         timeoutMs As Integer, ct As CancellationToken) As Task(Of IPEndPoint)
            Dim peerRole As Char = If(myRole = "H"c, "G"c, "H"c)
            Dim mine As Byte() = PunchPacket(joinId, myRole)
            Dim found As IPEndPoint = Nothing
            Using cts As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(ct)
                cts.CancelAfter(timeoutMs)
                Dim sender As Task = Task.Run(Async Function()
                                                  While Not cts.IsCancellationRequested
                                                      For Each ep As IPEndPoint In targets().Distinct()
                                                          If ep.AddressFamily <> AddressFamily.InterNetwork Then Continue For
                                                          Try
                                                              Await udp.SendAsync(mine, ep, cts.Token)
                                                          Catch ex As OperationCanceledException
                                                              Exit While
                                                          Catch
                                                          End Try
                                                      Next
                                                      Try
                                                          Await Task.Delay(100, cts.Token)
                                                      Catch
                                                          Exit While
                                                      End Try
                                                  End While
                                              End Function)
                Try
                    While found Is Nothing
                        Dim r As UdpReceiveResult = Await udp.ReceiveAsync(cts.Token)
                        If IsPeerPunch(r.Buffer, r.Buffer.Length, joinId, peerRole) Then found = r.RemoteEndPoint
                    End While
                Catch ex As OperationCanceledException
                Catch ex As SocketException
                End Try
                ' a few more packets straight to where the other side is, so it surely hears us too
                If found IsNot Nothing Then
                    For i As Integer = 1 To 6
                        Try
                            Await udp.SendAsync(mine, found, ct)
                            Await Task.Delay(50, ct)
                        Catch
                        End Try
                    Next
                End If
                cts.Cancel()
                Try
                    Await sender
                Catch
                End Try
            End Using
            Return found
        End Function

        ''' <summary>A reliable stream to remote over the already punched socket (the socket now belongs to the stream).</summary>
        Public Function OpenStream(udp As UdpClient, remote As IPEndPoint, joinId As String) As Stream
            Dim opt As New KcpConversationOptions With {
                .Mtu = 1200,                    ' small enough for every internet path
                .SendWindow = SendWindowSegments, .ReceiveWindow = 512, .RemoteReceiveWindow = 512,
                .UpdateInterval = 10, .NoDelay = True, .FastResend = 2,
                .DisableCongestionControl = True,       ' KCP's own control slows to a crawl on every lost packet (mobile lines)
                .StreamMode = True,
                .SendQueueSize = SendQueueSegments,
                .KeepAliveOptions = New KcpKeepAliveOptions(3000, 30000)}
            Dim transport As IKcpTransport(Of KcpConversation) = KcpSocketTransport.CreateConversation(udp.Client, remote, ConversationId(joinId), opt)
            transport.Start()
            Return New UdpLinkStream(transport, udp, remote)
        End Function
    End Module

    ''' <summary>KCP conversation as a Stream; closing it closes the socket too.</summary>
    Public Class UdpLinkStream
        Inherits Stream

        Private ReadOnly _transport As IKcpTransport(Of KcpConversation)
        Private ReadOnly _conv As KcpConversation
        Private ReadOnly _udp As UdpClient
        Private _disposed As Integer
        Public ReadOnly Property RemoteEndPoint As IPEndPoint

        Public Sub New(transport As IKcpTransport(Of KcpConversation), udp As UdpClient, remote As IPEndPoint)
            _transport = transport
            _conv = transport.Connection
            _udp = udp
            RemoteEndPoint = remote
        End Sub

        ''' <summary>True when few enough packets wait in the send queue for more stream data to be added.</summary>
        Public ReadOnly Property HasRoomForBulk As Boolean
            Get
                Dim bytes As Integer, segments As Integer
                If Not _conv.TryGetSendQueueAvailableSpace(bytes, segments) Then Return True
                Return UdpLink.SendQueueSegments - segments <= UdpLink.BulkQueueLimit
            End Get
        End Property

        Public Overrides ReadOnly Property CanRead As Boolean = True
        Public Overrides ReadOnly Property CanSeek As Boolean = False
        Public Overrides ReadOnly Property CanWrite As Boolean = True
        Public Overrides ReadOnly Property Length As Long
            Get
                Throw New NotSupportedException()
            End Get
        End Property
        Public Overrides Property Position As Long
            Get
                Throw New NotSupportedException()
            End Get
            Set(value As Long)
                Throw New NotSupportedException()
            End Set
        End Property

        Public Overrides Function ReadAsync(buffer As Memory(Of Byte), Optional ct As CancellationToken = Nothing) As ValueTask(Of Integer)
            Return New ValueTask(Of Integer)(ReadCoreAsync(buffer, ct))
        End Function

        Private Async Function ReadCoreAsync(buffer As Memory(Of Byte), ct As CancellationToken) As Task(Of Integer)
            If buffer.Length = 0 Then Return 0
            Dim r As KcpConversationReceiveResult = Await _conv.ReceiveAsync(buffer, ct)
            If r.TransportClosed Then Return 0
            Return r.BytesReceived
        End Function

        Public Overrides Function ReadAsync(buffer() As Byte, offset As Integer, count As Integer, ct As CancellationToken) As Task(Of Integer)
            Return ReadAsync(buffer.AsMemory(offset, count), ct).AsTask()
        End Function

        Public Overrides Function Read(buffer() As Byte, offset As Integer, count As Integer) As Integer
            Return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult()
        End Function

        Public Overrides Function WriteAsync(buffer As ReadOnlyMemory(Of Byte), Optional ct As CancellationToken = Nothing) As ValueTask
            Return New ValueTask(WriteCoreAsync(buffer, ct))
        End Function

        Private Async Function WriteCoreAsync(buffer As ReadOnlyMemory(Of Byte), ct As CancellationToken) As Task
            ' large writes go in pieces so the send queue never refuses them
            Dim offset As Integer = 0
            While offset < buffer.Length
                Dim n As Integer = Math.Min(256 * 1024, buffer.Length - offset)
                If Not Await _conv.SendAsync(buffer.Slice(offset, n), ct) Then Throw New IOException("The UDP connection was closed.")
                offset += n
            End While
        End Function

        Public Overrides Function WriteAsync(buffer() As Byte, offset As Integer, count As Integer, ct As CancellationToken) As Task
            Return WriteAsync(buffer.AsMemory(offset, count), ct).AsTask()
        End Function

        Public Overrides Sub Write(buffer() As Byte, offset As Integer, count As Integer)
            WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult()
        End Sub

        Public Overrides Sub Flush()
        End Sub

        Public Overrides Function FlushAsync(ct As CancellationToken) As Task
            Return Task.CompletedTask           ' KCP sends on its own timer
        End Function

        Public Overrides Function Seek(offset As Long, origin As SeekOrigin) As Long
            Throw New NotSupportedException()
        End Function
        Public Overrides Sub SetLength(value As Long)
            Throw New NotSupportedException()
        End Sub

        Protected Overrides Sub Dispose(disposing As Boolean)
            If disposing AndAlso Interlocked.Exchange(_disposed, 1) = 0 Then
                Try
                    _conv.SetTransportClosed()
                    _conv.Dispose()
                Catch
                End Try
                Try
                    TryCast(_transport, IDisposable)?.Dispose()
                Catch
                End Try
                Try
                    _udp.Dispose()
                Catch
                End Try
            End If
            MyBase.Dispose(disposing)
        End Sub
    End Class

End Namespace
