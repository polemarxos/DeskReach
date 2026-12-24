Imports System.Collections.Generic
Imports System.IO
Imports System.Net
Imports System.Net.Sockets
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks
Imports DeskReach

''' <summary>A tiny stand-in for ntfy.sh on 127.0.0.1: publish, poll and listen.</summary>
Public Class FakeNtfy
    Implements IDisposable

    Private ReadOnly _listener As New TcpListener(IPAddress.Loopback, 0)
    Private ReadOnly _messages As New List(Of (Topic As String, Line As String))
    Private ReadOnly _cts As New CancellationTokenSource()
    Private _id As Integer

    Public ReadOnly Property Url As String

    Public Sub New()
        _listener.Start()
        Url = "http://127.0.0.1:" & CType(_listener.LocalEndpoint, IPEndPoint).Port
        Task.Run(AddressOf AcceptLoop)
    End Sub

    Private Async Function AcceptLoop() As Task
        While Not _cts.IsCancellationRequested
            Try
                Dim c As TcpClient = Await _listener.AcceptTcpClientAsync(_cts.Token)
                Dim unused As Task = Task.Run(Function() Serve(c))
            Catch
                Exit While
            End Try
        End While
    End Function

    Private Async Function Serve(c As TcpClient) As Task
        Using c
            Dim s As NetworkStream = c.GetStream()
            Dim rd As New StreamReader(s, Encoding.UTF8)
            Dim first As String = Await rd.ReadLineAsync()
            If first Is Nothing Then Return
            Dim len As Integer = 0
            While True
                Dim h As String = Await rd.ReadLineAsync()
                If String.IsNullOrEmpty(h) Then Exit While
                If h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) Then len = Integer.Parse(h.Substring(15).Trim())
            End While
            Dim parts As String() = first.Split(" "c)
            Dim path As String = parts(1)
            Dim topic As String = path.TrimStart("/"c).Split("/"c, "?"c)(0)
            If parts(0) = "POST" Then
                Dim buf(len - 1) As Char
                Dim got As Integer = 0
                While got < len
                    Dim n As Integer = Await rd.ReadAsync(buf, got, len - got)
                    If n = 0 Then Exit While
                    got += n
                End While
                Dim ev As New System.Text.Json.Nodes.JsonObject()
                SyncLock _messages
                    _id += 1
                    ev("id") = "m" & _id : ev("event") = "message" : ev("message") = New String(buf, 0, got)
                    _messages.Add((topic, ev.ToJsonString()))
                End SyncLock
                Await Write(s, "HTTP/1.1 200 OK" & vbCrLf & "Content-Length: 2" & vbCrLf & "Connection: close" & vbCrLf & vbCrLf & "{}")
                Return
            End If
            If path = "/v1/health" Then
                Await Write(s, "HTTP/1.1 200 OK" & vbCrLf & "Content-Length: 16" & vbCrLf & "Connection: close" & vbCrLf & vbCrLf & "{""healthy"":true}")
                Return
            End If
            If path.Contains("poll=1") Then
                Dim body As String
                SyncLock _messages
                    body = String.Join(vbLf, _messages.FindAll(Function(m) m.Topic = topic).ConvertAll(Function(m) m.Line)) & vbLf
                End SyncLock
                Dim b As Byte() = Encoding.UTF8.GetBytes(body)
                Await Write(s, "HTTP/1.1 200 OK" & vbCrLf & "Content-Length: " & b.Length & vbCrLf & "Connection: close" & vbCrLf & vbCrLf)
                Await s.WriteAsync(b)
                Return
            End If
            ' streaming: new messages from now on
            Await Write(s, "HTTP/1.1 200 OK" & vbCrLf & "Content-Type: application/x-ndjson" & vbCrLf & "Connection: close" & vbCrLf & vbCrLf)
            Dim seen As Integer
            SyncLock _messages
                seen = _messages.Count
            End SyncLock
            While Not _cts.IsCancellationRequested
                Dim fresh As New List(Of String)
                SyncLock _messages
                    For i As Integer = seen To _messages.Count - 1
                        If _messages(i).Topic = topic Then fresh.Add(_messages(i).Line)
                    Next
                    seen = _messages.Count
                End SyncLock
                Try
                    For Each l As String In fresh
                        Await Write(s, l & vbLf)
                    Next
                    Await Task.Delay(50, _cts.Token)
                Catch
                    Exit While
                End Try
            End While
        End Using
    End Function

    Private Shared Function Write(s As NetworkStream, text As String) As Task
        Return s.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask()
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        _cts.Cancel()
        _listener.Stop()
    End Sub
End Class
