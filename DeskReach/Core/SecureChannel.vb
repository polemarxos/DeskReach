Option Strict On
Imports System.Buffers.Binary
Imports System.IO
Imports System.Security.Authentication
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Channels
Imports System.Threading.Tasks

Namespace DeskReach

    Public Enum PeerRole As Byte
        Host = 1        ' the PC that is shown and controlled
        Viewer = 2
    End Enum

    ''' <summary>
    ''' Handshake: a fresh ECDH P-256 key on each side gives AES-256-GCM keys, one per direction. Then each side signs
    ''' the whole exchange with its PC key. The viewer checks that the host's key really gives the address it asked for
    ''' (before it says who it is), so nobody in the middle can pose as the other PC. Nothing is allowed yet after this:
    ''' the host still asks its user or checks a password.
    ''' </summary>
    Public Module SecureChannel

        Private ReadOnly Magic As Byte() = Encoding.ASCII.GetBytes("DRK1")
        Public Const MaxFrame As Integer = 4 * 1024 * 1024

        ''' <param name="expectedId">Viewer: the address that was asked for. Host: Nothing.</param>
        Public Async Function HandshakeAsync(stream As Stream, role As PeerRole, me_ As Identity, myName As String, expectedId As String, ct As CancellationToken) As Task(Of PeerConnection)
            Using ecdh As ECDiffieHellman = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256)
                Dim myPub As Byte() = ecdh.PublicKey.ExportSubjectPublicKeyInfo()
                Dim hello(4 + 1 + 16 + 2 + myPub.Length - 1) As Byte
                Buffer.BlockCopy(Magic, 0, hello, 0, 4)
                hello(4) = role
                Buffer.BlockCopy(RandomNumberGenerator.GetBytes(16), 0, hello, 5, 16)
                BinaryPrimitives.WriteUInt16BigEndian(hello.AsSpan(21, 2), CUShort(myPub.Length))
                Buffer.BlockCopy(myPub, 0, hello, 23, myPub.Length)
                Await stream.WriteAsync(hello, ct)
                Await stream.FlushAsync(ct)

                Dim head(22) As Byte
                Await ReadExactAsync(stream, head, ct)
                For i As Integer = 0 To 3
                    If head(i) <> Magic(i) Then Throw New InvalidDataException("This is not a DeskReach connection.")
                Next
                If head(4) <> If(role = PeerRole.Host, PeerRole.Viewer, PeerRole.Host) Then Throw New InvalidDataException("Both ends of the connection have the same role.")
                Dim pubLen As Integer = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(21, 2))
                If pubLen < 32 OrElse pubLen > 512 Then Throw New InvalidDataException("Bad key from the other side.")
                Dim theirPub(pubLen - 1) As Byte
                Await ReadExactAsync(stream, theirPub, ct)

                Dim agreed As Byte()
                Using other As ECDiffieHellman = ECDiffieHellman.Create()
                    other.ImportSubjectPublicKeyInfo(theirPub, Nothing)
                    agreed = ecdh.DeriveRawSecretAgreement(other.PublicKey)
                End Using

                ' everything both sides sent so far, host first
                Dim t As New MemoryStream()
                t.Write(Encoding.ASCII.GetBytes("deskreach-session-v1"))
                If role = PeerRole.Host Then
                    t.Write(hello) : t.Write(head) : t.Write(theirPub)
                Else
                    t.Write(head) : t.Write(theirPub) : t.Write(hello)
                End If
                Dim transcript As Byte() = SHA256.HashData(t.ToArray())
                Dim okm As Byte() = HKDF.DeriveKey(HashAlgorithmName.SHA256, agreed, 64, transcript, Encoding.ASCII.GetBytes("deskreach-keys-v1"))
                CryptographicOperations.ZeroMemory(agreed)
                Dim h2v As Byte() = okm.AsSpan(0, 32).ToArray()
                Dim v2h As Byte() = okm.AsSpan(32, 32).ToArray()
                Dim peer As New PeerConnection(stream, If(role = PeerRole.Host, h2v, v2h), If(role = PeerRole.Host, v2h, h2v))

                If role = PeerRole.Host Then
                    Await SendIdentityAsync(peer, role, me_, myName, transcript, ct)
                    Await ReadIdentityAsync(peer, PeerRole.Viewer, Nothing, transcript, ct)
                Else
                    Await ReadIdentityAsync(peer, PeerRole.Host, expectedId, transcript, ct)
                    Await SendIdentityAsync(peer, role, me_, myName, transcript, ct)
                End If
                Return peer
            End Using
        End Function

        Private Function SignedText(role As PeerRole, transcript As Byte()) As Byte()
            Return Encoding.ASCII.GetBytes("deskreach-identity|" & role.ToString() & "|" & Convert.ToHexString(transcript))
        End Function

        Private Async Function SendIdentityAsync(peer As PeerConnection, role As PeerRole, me_ As Identity, name As String, transcript As Byte(), ct As CancellationToken) As Task
            Dim o As JsonObject = Json.Msg("id")
            o("pub") = Convert.ToBase64String(me_.PublicKey)
            o("sig") = Convert.ToBase64String(me_.Sign(SignedText(role, transcript)))
            o("name") = name
            o("proto") = 1
            Await peer.WriteFrameAsync(Kind.Json, Encoding.UTF8.GetBytes(o.ToJsonString()), ct)
        End Function

        Private Async Function ReadIdentityAsync(peer As PeerConnection, role As PeerRole, expectedId As String, transcript As Byte(), ct As CancellationToken) As Task
            Dim f = Await peer.ReadFrameAsync(ct)
            Dim o As JsonObject = If(f.Kind = Kind.Json, TryCast(JsonNode.Parse(Encoding.UTF8.GetString(f.Data)), JsonObject), Nothing)
            If Json.Str(o, "t") <> "id" Then Throw New AuthenticationException("The other PC did not say who it is.")
            Dim pub As Byte() = Convert.FromBase64String(Json.Str(o, "pub"))
            If Not Identity.Verify(pub, SignedText(role, transcript), Convert.FromBase64String(Json.Str(o, "sig"))) Then
                Throw New AuthenticationException("The other PC could not prove who it is.")
            End If
            peer.PeerId = DeskId.FromPublicKey(pub)
            peer.PeerKey = DeskId.KeyPrint(pub)
            If expectedId IsNot Nothing AndAlso peer.PeerId <> DeskId.Normalize(expectedId) Then
                Throw New AuthenticationException("A different PC answered for this address, so the connection was stopped.")
            End If
            peer.PeerName = CleanName(Json.Str(o, "name"))
        End Function

        ''' <summary>A name safe to show in a prompt: one line, no control or direction-changing characters, at most 40 letters.</summary>
        Public Function CleanName(name As String) As String
            Dim sb As New StringBuilder()
            For Each ch As Char In If(name, "")
                Select Case Char.GetUnicodeCategory(ch)
                    Case Globalization.UnicodeCategory.Control, Globalization.UnicodeCategory.Format, Globalization.UnicodeCategory.LineSeparator, Globalization.UnicodeCategory.ParagraphSeparator
                    Case Else : sb.Append(ch)
                End Select
                If sb.Length >= 40 Then Exit For
            Next
            Dim s As String = sb.ToString().Trim()
            Return If(s = "", "?", s)
        End Function

        Public Async Function ReadExactAsync(stream As Stream, buffer As Byte(), ct As CancellationToken) As Task
            Dim got As Integer = 0
            While got < buffer.Length
                Dim n As Integer = Await stream.ReadAsync(buffer.AsMemory(got, buffer.Length - got), ct)
                If n = 0 Then Throw New EndOfStreamException("The connection was closed.")
                got += n
            End While
        End Function
    End Module

    ''' <summary>
    ''' An encrypted connection to one other PC. Three queues share it: control (input, chat, voice, sound) always goes
    ''' first, then the screen, then files, so a file copy never makes the mouse slow.
    ''' </summary>
    Public Class PeerConnection
        Implements IDisposable

        Private ReadOnly _stream As Stream
        Private ReadOnly _send As AesGcm
        Private ReadOnly _recv As AesGcm
        Private _sendCounter As ULong
        Private _recvCounter As ULong
        Private ReadOnly _control As Channel(Of (Kind As Byte, Data As Byte())) = Channel.CreateUnbounded(Of (Kind As Byte, Data As Byte()))()
        Private ReadOnly _screen As Channel(Of (Kind As Byte, Data As Byte())) = Channel.CreateBounded(Of (Kind As Byte, Data As Byte()))(New BoundedChannelOptions(16) With {.FullMode = BoundedChannelFullMode.Wait})
        Private ReadOnly _files As Channel(Of (Kind As Byte, Data As Byte())) = Channel.CreateBounded(Of (Kind As Byte, Data As Byte()))(New BoundedChannelOptions(8) With {.FullMode = BoundedChannelFullMode.Wait})
        Private ReadOnly _wake As New SemaphoreSlim(0)
        Private ReadOnly _cts As New CancellationTokenSource()
        Private _closed As Integer
        Private _backlog As Integer

        Public Event Received(sender As PeerConnection, kind As Byte, data As Byte())
        Public Event Closed(sender As PeerConnection, reason As String)

        ''' <summary>The other PC's address, proven in the handshake.</summary>
        Public Property PeerId As String = ""
        Public Property PeerKey As String = ""
        ''' <summary>The name the other side gave itself (not proven).</summary>
        Public Property PeerName As String = ""
        Public Property Via As String = ""
        Private _lastReceived As Long = Environment.TickCount64

        Friend Sub New(stream As Stream, sendKey As Byte(), recvKey As Byte())
            _stream = stream
            _send = New AesGcm(sendKey, 16)
            _recv = New AesGcm(recvKey, 16)
        End Sub

        Public ReadOnly Property IsClosed As Boolean
            Get
                Return Volatile.Read(_closed) <> 0
            End Get
        End Property

        Public ReadOnly Property SilentMs As Long
            Get
                Return Environment.TickCount64 - Interlocked.Read(_lastReceived)
            End Get
        End Property

        Public ReadOnly Property Token As CancellationToken
            Get
                Return _cts.Token
            End Get
        End Property

        ''' <summary>Starts the queues. Before this, frames are read and written directly (handshake and sign-in).</summary>
        Public Sub Start()
            Task.Run(AddressOf ReadLoopAsync)
            Task.Run(AddressOf WriteLoopAsync)
            Task.Run(AddressOf KeepAliveAsync)
        End Sub

        Private Shared Function MakeNonce(counter As ULong) As Byte()
            Dim n(11) As Byte
            BinaryPrimitives.WriteUInt64BigEndian(n.AsSpan(4), counter)
            Return n
        End Function

        ' frame = length(4, of the encrypted body) | AES-GCM(kind(1) | data) | tag(16); the length is authenticated too
        Friend Async Function WriteFrameAsync(kind As Byte, data As Byte(), ct As CancellationToken) As Task
            Dim plain(data.Length) As Byte
            plain(0) = kind
            Buffer.BlockCopy(data, 0, plain, 1, data.Length)
            Dim frame(4 + plain.Length + 16 - 1) As Byte
            BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), plain.Length + 16)
            Dim nonce As Byte() = MakeNonce(_sendCounter)
            _sendCounter += 1UL
            _send.Encrypt(nonce, plain, frame.AsSpan(4, plain.Length), frame.AsSpan(4 + plain.Length, 16), frame.AsSpan(0, 4))
            Await _stream.WriteAsync(frame, ct)
        End Function

        Friend Async Function ReadFrameAsync(ct As CancellationToken) As Task(Of (Kind As Byte, Data As Byte()))
            Dim lenBuf(3) As Byte
            Await SecureChannel.ReadExactAsync(_stream, lenBuf, ct)
            Dim len As Integer = BinaryPrimitives.ReadInt32BigEndian(lenBuf)
            If len < 17 OrElse len > SecureChannel.MaxFrame + 17 Then Throw New InvalidDataException("Bad frame size " & len)
            Dim body(len - 1) As Byte
            Await SecureChannel.ReadExactAsync(_stream, body, ct)
            Dim plain(len - 16 - 1) As Byte
            Dim nonce As Byte() = MakeNonce(_recvCounter)
            _recvCounter += 1UL
            _recv.Decrypt(nonce, body.AsSpan(0, len - 16), body.AsSpan(len - 16, 16), plain, lenBuf)
            Interlocked.Exchange(_lastReceived, Environment.TickCount64)
            Return (plain(0), plain.AsSpan(1).ToArray())
        End Function

        ''' <summary>One JSON message, before Start.</summary>
        Friend Async Function ReadJsonAsync(ct As CancellationToken) As Task(Of JsonObject)
            Dim f = Await ReadFrameAsync(ct)
            If f.Kind <> Kind.Json Then Throw New InvalidDataException("Unexpected message.")
            Return CType(JsonNode.Parse(Encoding.UTF8.GetString(f.Data)), JsonObject)
        End Function

        Friend Function WriteJsonAsync(o As JsonObject, ct As CancellationToken) As Task
            Return WriteFrameAsync(Kind.Json, Encoding.UTF8.GetBytes(o.ToJsonString()), ct)
        End Function

        ' ---------- sending ----------

        Private Sub QueueControl(kind As Byte, data As Byte())
            Interlocked.Increment(_backlog)
            If _control.Writer.TryWrite((kind, data)) Then _wake.Release()
        End Sub

        Public Sub SendJson(msg As JsonObject)
            If Not IsClosed Then QueueControl(Kind.Json, Encoding.UTF8.GetBytes(msg.ToJsonString()))
        End Sub

        ''' <summary>Everything except the screen and files. Voice and sound are dropped when the line is behind (late audio is useless).</summary>
        Public Sub Send(kind As Byte, data As Byte())
            If IsClosed Then Return
            If (kind = DeskReach.Kind.Voice OrElse kind = DeskReach.Kind.Sound) AndAlso Volatile.Read(_backlog) > 40 Then Return
            QueueControl(kind, data)
        End Sub

        Public Async Function SendScreenAsync(data As Byte()) As Task
            Await _screen.Writer.WriteAsync((Kind.Video, data), _cts.Token)
            _wake.Release()
        End Function

        Public Async Function SendFileAsync(data As Byte()) As Task
            Await _files.Writer.WriteAsync((Kind.File, data), _cts.Token)
            _wake.Release()
        End Function

        ''' <summary>False while the UDP link still has more than a few packets of earlier data waiting to go out.</summary>
        Private Function LinkHasRoom() As Boolean
            Dim u As UdpLinkStream = TryCast(_stream, UdpLinkStream)
            Return u Is Nothing OrElse u.HasRoomForBulk
        End Function

        Private Async Function WriteLoopAsync() As Task
            Try
                Dim ct As CancellationToken = _cts.Token
                While True
                    Dim item As (Kind As Byte, Data As Byte()) = Nothing
                    If _control.Reader.TryRead(item) Then
                        Interlocked.Decrement(_backlog)
                    ElseIf Not LinkHasRoom() Then
                        ' the UDP link has its own queue: big data waits here, so input never sits behind it
                        Await _wake.WaitAsync(4, ct)
                        Continue While
                    ElseIf _screen.Reader.TryRead(item) OrElse _files.Reader.TryRead(item) Then
                    Else
                        Await _stream.FlushAsync(ct)
                        Await _wake.WaitAsync(ct)
                        Continue While
                    End If
                    Await WriteFrameAsync(item.Kind, item.Data, ct)
                End While
            Catch ex As Exception
                Close("send failed: " & ex.Message)
            End Try
        End Function

        Private Async Function ReadLoopAsync() As Task
            Try
                While True
                    Dim f = Await ReadFrameAsync(_cts.Token)
                    RaiseEvent Received(Me, f.Kind, f.Data)
                End While
            Catch ex As EndOfStreamException
                Close("the other side left")
            Catch ex As Exception
                Close(ex.Message)
            End Try
        End Function

        ''' <summary>A small message every 3 s; a line that has been silent for 20 s is closed (so the other side can come back).</summary>
        Private Async Function KeepAliveAsync() As Task
            Try
                While True
                    Await Task.Delay(3000, _cts.Token)
                    SendJson(Json.Msg("alive"))
                    If SilentMs > 20000 Then Close("the connection was lost")
                End While
            Catch
            End Try
        End Function

        ''' <summary>
        ''' Closes after what is already queued had a moment to leave. After a goodbye the other side closes the line as soon as
        ''' it has read it, so this waits for that (at most ms), however slow the line is.
        ''' </summary>
        Public Async Function CloseSoonAsync(reason As String, Optional ms As Integer = 300) As Task
            Interlocked.Increment(_goodbyes)
            Try
                Dim until As Long = Environment.TickCount64 + ms
                While Not IsClosed AndAlso Environment.TickCount64 < until
                    Await Task.Delay(20).ConfigureAwait(False)
                End While
                Close(reason)
            Finally
                Interlocked.Decrement(_goodbyes)
            End Try
        End Function
        Private Shared _goodbyes As Integer

        ''' <summary>Before the program ends: lets goodbyes that are on their way leave.</summary>
        Public Shared Sub WaitForGoodbyes(ms As Integer)
            Dim until As Long = Environment.TickCount64 + ms
            While Volatile.Read(_goodbyes) > 0 AndAlso Environment.TickCount64 < until
                Thread.Sleep(20)
            End While
        End Sub

        Public Sub Close(reason As String)
            If Interlocked.Exchange(_closed, 1) <> 0 Then Return
            _cts.Cancel()
            Try
                _stream.Dispose()
            Catch
            End Try
            _control.Writer.TryComplete()
            _screen.Writer.TryComplete()
            _files.Writer.TryComplete()
            RaiseEvent Closed(Me, reason)
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            Close("closed")
        End Sub
    End Class

End Namespace
