Option Strict On
Imports System.Collections.Generic
Imports System.IO
Imports System.Net.Http
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks

Namespace DeskReach

    ''' <summary>
    ''' Lets two PCs swap their addresses once at the start, through a free public message service (ntfy.sh).
    ''' The topic name comes from the PC address and every message is encrypted with a key from the PC address, so the
    ''' service only ever sees random-looking text. No screen, files, chat or voice goes through it.
    ''' </summary>
    Public Class Signaling
        Implements IDisposable

        Private Shared ReadOnly Http As New HttpClient() With {.Timeout = Timeout.InfiniteTimeSpan}
        Private ReadOnly _server As String
        Private ReadOnly _topic As String
        Private ReadOnly _key As Byte()
        Private ReadOnly _cts As New CancellationTokenSource()

        ''' <summary>A decrypted message for this PC (fields "k" = kind, ...).</summary>
        Public Event MessageReceived(msg As JsonObject)

        Public Sub New(server As String, id As String)
            _server = If(NormalizeServer(server), "https://ntfy.sh")
            Dim k = DeskId.SignalKeys(id)
            _topic = k.Topic
            _key = k.Key
        End Sub

        ''' <summary>
        ''' Cleans a server address the user typed ("http://1.2.3.4:8085/", "ntfy.sh", ...). An address without http(s)://
        ''' gets http:// when it is an IP address and https:// otherwise. Nothing if it isn't a usable address.
        ''' </summary>
        Public Shared Function NormalizeServer(url As String) As String
            If String.IsNullOrWhiteSpace(url) Then Return Nothing
            Dim t As String = url.Trim()
            If Not t.Contains("://") Then
                Dim hostPart As String = t.Split("/"c)(0)
                Dim hostOnly As String = If(hostPart.StartsWith("["), hostPart, hostPart.Split(":"c)(0))
                Dim ip As System.Net.IPAddress = Nothing
                t = If(System.Net.IPAddress.TryParse(hostOnly.Trim("["c, "]"c), ip) OrElse hostOnly.Equals("localhost", StringComparison.OrdinalIgnoreCase), "http://", "https://") & t
            End If
            Dim u As Uri = Nothing
            If Not Uri.TryCreate(t, UriKind.Absolute, u) Then Return Nothing
            If u.Scheme <> Uri.UriSchemeHttp AndAlso u.Scheme <> Uri.UriSchemeHttps Then Return Nothing
            If u.Host = "" OrElse u.Query <> "" OrElse u.Fragment <> "" OrElse u.UserInfo <> "" Then Return Nothing
            Return u.GetLeftPart(UriPartial.Path).TrimEnd("/"c)
        End Function

        Public Shared Function SameServer(a As String, b As String) As Boolean
            Dim x As String = NormalizeServer(a)
            Return x IsNot Nothing AndAlso String.Equals(x, NormalizeServer(b), StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Checks that an ntfy server answers. Nothing when it works, otherwise a short reason.</summary>
        Public Shared Async Function TestServerAsync(url As String, ct As CancellationToken) As Task(Of String)
            Dim server As String = NormalizeServer(url)
            If server Is Nothing Then Return "This is not a valid address."
            Try
                Using cts As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(ct)
                    cts.CancelAfter(TimeSpan.FromSeconds(8))
                    Using resp As HttpResponseMessage = Await Http.GetAsync(server & "/v1/health", cts.Token)
                        Dim body As String = Await resp.Content.ReadAsStringAsync(cts.Token)
                        If resp.IsSuccessStatusCode AndAlso body.Contains("""healthy"":true") Then Return Nothing
                        If resp.IsSuccessStatusCode Then Return "It answered, but it doesn't look like an ntfy server."
                        Return "It answered with error " & CInt(resp.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture) & "; is it an ntfy server?"
                    End Using
                End Using
            Catch ex As OperationCanceledException When Not ct.IsCancellationRequested
                Return "No answer (timed out). Check the address, that the server is on and that the port is open."
            Catch ex As HttpRequestException
                If ex.InnerException IsNot Nothing AndAlso ex.InnerException.GetType().Name.Contains("Authentication") Then
                    Return "Secure connection failed; if the server has no certificate, use http:// instead of https://."
                End If
                Return "Could not connect: " & ex.Message
            End Try
        End Function

        Public Shared Function NowSeconds() As Long
            Return DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        End Function

        Public Async Function PublishAsync(msg As JsonObject, ct As CancellationToken) As Task
            msg("ts") = NowSeconds()
            Dim body As String = DeskId.Seal(_key, msg.ToJsonString())
            Using cts As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(ct)
                cts.CancelAfter(TimeSpan.FromSeconds(15))
                Using req As New HttpRequestMessage(HttpMethod.Post, _server & "/" & _topic)
                    req.Content = New StringContent(body, Encoding.UTF8, "text/plain")
                    Using resp As HttpResponseMessage = Await Http.SendAsync(req, cts.Token)
                        resp.EnsureSuccessStatusCode()
                    End Using
                End Using
            End Using
        End Function

        ''' <summary>Decrypts one line of ntfy's JSON stream; Nothing for other events, other PCs or old messages.</summary>
        Public Function ParseLine(line As String, Optional maxAgeSeconds As Integer = 900) As JsonObject
            Try
                Dim o As JsonObject = TryCast(JsonNode.Parse(line), JsonObject)
                If o Is Nothing OrElse CStr(o("event")) <> "message" Then Return Nothing
                Dim text As String = CStr(o("message"))
                If String.IsNullOrEmpty(text) Then Return Nothing
                Dim plain As String = DeskId.Open(_key, text)
                If plain Is Nothing Then Return Nothing
                Dim m As JsonObject = TryCast(JsonNode.Parse(plain), JsonObject)
                If m Is Nothing Then Return Nothing
                Dim ts As Long = Json.Int(m, "ts")
                If Math.Abs(NowSeconds() - ts) > maxAgeSeconds Then Return Nothing
                Return m
            Catch
                Return Nothing
            End Try
        End Function


        ''' <summary>Listens for new messages until Dispose (reconnects by itself).</summary>
        Private ReadOnly _open As New TaskCompletionSource(Of Boolean)(TaskCreationOptions.RunContinuationsAsynchronously)
        Private _online As Boolean

        ''' <summary>The connection to the meeting point opened or dropped.</summary>
        Public Event OnlineChanged(online As Boolean)

        Private Sub SetOnline(v As Boolean)
            If v Then _open.TrySetResult(True)
            If v = _online Then Return
            _online = v
            RaiseEvent OnlineChanged(v)
        End Sub

        ''' <summary>Waits (a few seconds at most) until answers can be received.</summary>
        Public Async Function ListeningAsync(ct As CancellationToken) As Task
            Await Task.WhenAny(_open.Task, Task.Delay(5000, ct))
        End Function

        Public Sub StartListening()
            Task.Run(AddressOf ListenLoopAsync)
        End Sub

        Private Async Function ListenLoopAsync() As Task
            Dim ct As CancellationToken = _cts.Token
            Dim since As String = "10s"
            While Not ct.IsCancellationRequested
                Try
                    Using req As New HttpRequestMessage(HttpMethod.Get, _server & "/" & _topic & "/json?since=" & since)
                        Using resp As HttpResponseMessage = Await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                            resp.EnsureSuccessStatusCode()
                            SetOnline(True)
                            Using s As Stream = Await resp.Content.ReadAsStreamAsync(ct)
                                Using rd As New StreamReader(s, Encoding.UTF8)
                                    While Not ct.IsCancellationRequested
                                        Dim line As String = Await rd.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(130), ct)     ' the service says something every 45 s
                                        If line Is Nothing Then Exit While
                                        Dim raw As JsonObject = Nothing
                                        Try
                                            raw = TryCast(JsonNode.Parse(line), JsonObject)
                                        Catch
                                        End Try
                                        If raw IsNot Nothing AndAlso raw("id") IsNot Nothing Then since = CStr(raw("id"))
                                        Dim m As JsonObject = ParseLine(line)
                                        If m IsNot Nothing Then RaiseEvent MessageReceived(m)
                                    End While
                                End Using
                            End Using
                        End Using
                    End Using
                Catch ex As OperationCanceledException When ct.IsCancellationRequested
                    Exit While
                Catch ex As Exception
                    Log.Write("Signalling connection dropped", ex)
                End Try
                SetOnline(False)
                Try
                    Await Task.Delay(3000, ct)
                Catch
                    Exit While
                End Try
            End While
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            _cts.Cancel()
        End Sub
    End Class

End Namespace
