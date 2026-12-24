Option Strict On
Imports System.Collections.Generic
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks

Namespace DeskReach

    ''' <summary>How the viewer asks to be let in.</summary>
    Public Class Credential
        ''' <summary>"ask", "password" or "ticket".</summary>
        Public Property How As String = "ask"
        Public Property Password As String = ""
        Public Property Ticket As Byte()
    End Class

    ''' <summary>The helper's side of a connection.</summary>
    Public Class ViewerSession
        Implements IDisposable

        Public ReadOnly Property Peer As PeerConnection
        Public ReadOnly Property Permissions As Permission
        ''' <summary>The other PC has admin support (administrator windows, Ctrl+Alt+Del, restart).</summary>
        Public ReadOnly Property Admin As Boolean
        ''' <summary>The other device is a phone or tablet.</summary>
        Public ReadOnly Property IsPhone As Boolean
        Public Property CompanionPresent As Boolean
        ''' <summary>Lets this PC back in once, after a dropped line.</summary>
        Public ReadOnly Property Ticket As Byte()
        Public ReadOnly Property Decoder As New ScreenDecoder()
        Public ReadOnly Property Screens As New List(Of JsonObject)
        Public Property CurrentScreen As Integer
        Public Property PingMs As Long
        ''' <summary>This PC can show H.264.</summary>
        Public Property CanVideo As Boolean
        ''' <summary>"H.264 GPU", "H.264" or "JPEG": what the other PC sends moving parts with.</summary>
        Public Property Codec As String = "JPEG"
        ''' <summary>Set when the other side said goodbye ("stopped", "restart").</summary>
        Public Property Goodbye As String = ""

        Public Event ScreenUpdated(u As ScreenDecoder.Update)
        ''' <summary>"screens", "cur", "blocked", "comp", "bye".</summary>
        Public Event Notice(m As JsonObject)
        ''' <summary>Files, clipboard, chat, voice and sound.</summary>
        Public Event CompanionMessage(kind As Byte, data As Byte())
        Public Event Closed(reason As String)

        Private Sub New(peer As PeerConnection, granted As JsonObject)
            Me.Peer = peer
            Permissions = CType(CInt(Json.Int(granted, "perm")), Permission)
            Admin = Json.Bool(granted, "admin")
            CompanionPresent = Json.Bool(granted, "comp")
            IsPhone = Json.Str(granted, "platform") = "android"
            Ticket = Convert.FromBase64String(Json.Str(granted, "ticket"))
        End Sub

        ''' <summary>
        ''' Signs in on a fresh connection. credential gets (password possible, reason of the last refusal, seconds to
        ''' wait) and returns what to try, or Nothing to give up.
        ''' </summary>
        Public Shared Async Function SignInAsync(peer As PeerConnection, credential As Func(Of Boolean, String, Integer, Task(Of Credential)), progress As Action(Of String), ct As CancellationToken, Optional useVideo As Boolean = True) As Task(Of ViewerSession)
            Dim last As String = ""
            Try
                While True
                    Dim a As JsonObject = Await peer.ReadJsonAsync(ct)
                    If Json.Str(a, "t") <> "auth" Then Throw New IO.InvalidDataException("Unexpected message")
                    Dim c As Credential = Await credential(Json.Bool(a, "pw"), last, CInt(Json.Int(a, "wait")))
                    If c Is Nothing Then Throw New OperationCanceledException()
                    Dim q As JsonObject = Json.Msg("access")
                    q("how") = c.How
                    If c.How = "password" Then
                        Dim salt As Byte() = Convert.FromBase64String(Json.Str(a, "salt"))
                        Dim pw As String = c.Password
                        q("key") = Convert.ToBase64String(Await Task.Run(Function() AccessStore.PasswordKey(pw, salt)))
                    ElseIf c.How = "ticket" Then
                        q("key") = Convert.ToBase64String(c.Ticket)
                    End If
                    Await peer.WriteJsonAsync(q, ct)
                    Dim r As JsonObject
                    Do
                        r = Await peer.ReadJsonAsync(ct)
                        If Json.Str(r, "t") = "asking" Then progress?.Invoke("asking")
                    Loop While Json.Str(r, "t") = "asking"
                    If Json.Str(r, "t") = "granted" Then
                        Dim v As New ViewerSession(peer, r)
                        v.Decoder.Video = Await Task.Run(Function() VideoCodecs.TryDecoder())
                        v.CanVideo = v.Decoder.Video IsNot Nothing
                        Dim ready As JsonObject = Json.Msg("ready")
                        ready("h264") = v.CanVideo AndAlso useVideo
                        Await peer.WriteJsonAsync(ready, ct)
                        Return v
                    End If
                    last = Json.Str(r, "why")
                    If Not Json.Bool(r, "again") Then Throw New ConnectException(last, "The other PC didn't let you in (" & last & ").")
                End While
                Return Nothing
            Catch ex As ConnectException
                peer.Close("not let in")
                Throw
            Catch ex As OperationCanceledException
                peer.Close("cancelled")
                Throw
            Catch ex As Exception
                peer.Close("sign-in failed")
                Throw New ConnectException("lost", "The connection was lost: " & ex.Message, ex)
            End Try
        End Function

        ''' <summary>Call after the events are connected.</summary>
        Public Sub Start()
            AddHandler Peer.Received, AddressOf OnReceived
            AddHandler Peer.Closed, Sub(p, r)
                                        Decoder.CloseVideo()
                                        RaiseEvent Closed(r)
                                    End Sub
            Peer.Start()
            Task.Run(Async Function()
                         Try
                             While True
                                 Dim o As JsonObject = Json.Msg("ping")
                                 o("c") = Environment.TickCount64
                                 Peer.SendJson(o)
                                 Await Task.Delay(2000, Peer.Token)
                             End While
                         Catch
                         End Try
                     End Function)
        End Sub

        Private Sub OnReceived(p As PeerConnection, kind As Byte, data As Byte())
            Select Case kind
                Case DeskReach.Kind.Video
                    Dim u As ScreenDecoder.Update
                    Try
                        u = Decoder.Apply(data)
                    Catch ex As VideoFailedException
                        Log.Write("Asking for JPEG", ex.InnerException)
                        CanVideo = False
                        SetVideo(False)
                        u = New ScreenDecoder.Update With {.FrameId = BitConverter.ToInt32(data, 0), .IsLast = data(4) = 1}
                    End Try
                    If u.IsLast Then
                        Dim o As JsonObject = Json.Msg("ack")
                        o("f") = u.FrameId
                        Peer.SendJson(o)
                    End If
                    RaiseEvent ScreenUpdated(u)
                Case DeskReach.Kind.File, DeskReach.Kind.Voice, DeskReach.Kind.Sound
                    RaiseEvent CompanionMessage(kind, data)
                Case DeskReach.Kind.Json
                    Dim m As JsonObject = TryCast(JsonNode.Parse(Encoding.UTF8.GetString(data)), JsonObject)
                    If HostEngine.Needs(kind, data).HasValue Then
                        RaiseEvent CompanionMessage(kind, data)
                        Return
                    End If
                    Select Case Json.Str(m, "t")
                        Case "pong"
                            PingMs = Environment.TickCount64 - Json.Int(m, "c")
                        Case "screens"
                            Dim arr As JsonArray = TryCast(m("list"), JsonArray)
                            SyncLock Screens
                                Screens.Clear()
                                If arr IsNot Nothing Then
                                    For Each n As JsonNode In arr
                                        If TypeOf n Is JsonObject Then Screens.Add(CType(n, JsonObject))
                                    Next
                                End If
                                CurrentScreen = CInt(Json.Int(m, "n"))
                            End SyncLock
                            RaiseEvent Notice(m)
                        Case "codec"
                            Codec = If(Json.Bool(m, "h264"), If(Json.Bool(m, "gpu"), "H.264 GPU", "H.264"), "JPEG")
                        Case "comp"
                            CompanionPresent = Json.Bool(m, "v")
                            RaiseEvent Notice(m)
                        Case "bye"
                            Goodbye = Json.Str(m, "why")
                            RaiseEvent Notice(m)
                            Peer.Close("the other side said goodbye")
                        Case "cur", "blocked"
                            RaiseEvent Notice(m)
                    End Select
            End Select
        End Sub

        Public Sub SendInput(data As Byte())
            If (Permissions And Permission.Control) <> 0 Then Peer.Send(Kind.Input, data)
        End Sub

        Public Sub Command(name As String, Optional number As Integer = 0, Optional field As String = "v")
            Dim o As JsonObject = Json.Msg(name)
            o(field) = number
            Peer.SendJson(o)
        End Sub

        Public Sub SetVideo(v As Boolean)
            Dim o As JsonObject = Json.Msg("h264")
            o("v") = v
            Peer.SendJson(o)
        End Sub

        Public Sub SetPaused(v As Boolean)
            Dim o As JsonObject = Json.Msg("pause")
            o("v") = v
            Peer.SendJson(o)
        End Sub

        ''' <summary>Leaves for good: the ticket to come back ends too.</summary>
        Public Sub Leave()
            Peer.SendJson(Json.Msg("bye"))
            Dim unused As Task = Peer.CloseSoonAsync("you disconnected", 3000)
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            Peer.Close("closed")
        End Sub
    End Class

End Namespace
