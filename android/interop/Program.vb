Option Strict On
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks
Imports DeskReach

Namespace Interop
    Module Program
        Sub Say(s As String)
            Console.WriteLine(s)
            Console.Out.Flush()
        End Sub

        Function Main(args As String()) As Integer
            AppPaths.OverrideFolder = Directory.CreateTempSubdirectory("dr-interop").FullName
            Endpoints.LocalOnly = True
            Endpoints.UseTcp = Environment.GetEnvironmentVariable("DR_UDP") <> "1"
            ' the partner of an emulator: it sees this machine as 10.0.2.2
            Dim emulator As Boolean = Environment.GetEnvironmentVariable("DR_EMULATOR") = "1"
            If emulator Then Endpoints.LocalName = Net.IPAddress.Parse("10.0.2.2")
            VideoCodecs.NewEncoder = Function(w, h) New RawCodec(w, h)
            Try
                Select Case args(0)
                    Case "ntfy"
                        Dim n As New FakeNtfy()
                        Say("NTFY " & n.Url)
                        Console.In.ReadToEnd()
                    Case "host" : RunHost(args(1))
                    Case "view" : RunView(args(1), args(2)).GetAwaiter().GetResult()
                End Select
                Return 0
            Catch ex As Exception
                Say("ERROR " & ex.ToString().Replace(vbLf, " "))
                Return 1
            End Try
        End Function

        ' host <ntfy>: a PC to connect to. Commands on stdin: move, still, text, quit
        Sub RunHost(url As String)
            Dim r As New Rig()
            Dim v = AccessStore.MakeVerifier("correct horse")
            r.Access.SetVerifier(v.Salt, v.Hash)
            AddHandler r.Engine.SessionChanged, Sub() Say("SESSION " & If(r.Engine.Session Is Nothing, "none", r.Engine.Session.Peer.PeerName & " " & r.Engine.Session.How & " " & r.Engine.Session.Peer.Via))
            AddHandler r.Engine.CompanionMessage,
                Sub(k, d)
                    If k <> Kind.Json Then Return
                    Dim m = CType(JsonNode.Parse(Text.Encoding.UTF8.GetString(d)), JsonObject)
                    If Json.Str(m, "t") <> "chat" Then Return
                    Dim a = Json.Msg("chat")
                    a("text") = "pong:" & Json.Str(m, "text")
                    Dim t = r.Engine.FromCompanionAsync(Kind.Json, Text.Encoding.UTF8.GetBytes(a.ToJsonString()))
                End Sub
            r.Engine.Start(url)
            Rig.Until(Function() r.Engine.Online).GetAwaiter().GetResult()
            Say("ID " & r.Engine.Id)
            While True
                Dim c As String = Console.ReadLine()
                Select Case If(c, "quit")
                    Case "move"
                        For i As Integer = 1 To 25
                            r.Screen.Fill(CByte(i * 8), CByte(255 - i * 8), 60)
                            Thread.Sleep(40)
                        Next
                        Say("MOVED " & RawCodec.Encoded)
                    Case "inputs"
                        SyncLock r.Screen.Inputs
                            Say("INPUTS " & String.Join(" ", r.Screen.Inputs.Select(Function(b) Convert.ToHexString(b))))
                        End SyncLock
                    Case "stop" : r.Engine.StopSession()
                    Case "quit" : Return
                End Select
            End While
        End Sub

        ' view <ntfy> <address>: a PC that connects to the phone
        Async Function RunView(url As String, id As String) As Task
            Dim identity_ As Identity = Identity.Create()
            VideoCodecs.NewDecoder = Function() New RawCodec(480, 800)
            Dim peer = Await Connector.ConnectAsync(id, identity_, "Windows", url, Nothing, CancellationToken.None)
            Dim v = Await ViewerSession.SignInAsync(peer, Function(pw, last, wait) Task.FromResult(New Credential()), Nothing, CancellationToken.None)
            Say("IN " & identity_.Id.Replace(" ", "") & " phone=" & v.IsPhone & " perm=" & CInt(v.Permissions) & " via " & peer.Via)
            Dim files As New FileAgent(False, Sub(m) v.Peer.SendJson(m), Function(d) v.Peer.SendFileAsync(d))
            Dim pictures As Integer = 0
            AddHandler v.ScreenUpdated, Sub(u) Interlocked.Increment(pictures)
            AddHandler v.Closed, Sub(why) Say("CLOSED " & v.Goodbye & " " & why)
            AddHandler v.CompanionMessage,
                Sub(k, d)
                    If k = Kind.File Then files.OnData(d) : Return
                    If k <> Kind.Json Then Return
                    Dim m = CType(JsonNode.Parse(Text.Encoding.UTF8.GetString(d)), JsonObject)
                    If Json.Str(m, "t") = "chat" Then Say("CHAT " & Json.Str(m, "text")) Else files.OnJson(m)
                End Sub
            v.Start()
            Await Rig.Until(Function() pictures > 0)
            Dim emulator As Boolean = Environment.GetEnvironmentVariable("DR_EMULATOR") = "1"
            If emulator Then v.SetVideo(False)
            If Not emulator Then v.SendInput(InputCodec.Move(32768, 16384))
            If Not emulator Then v.SendInput(InputCodec.Button(0, True)) : v.SendInput(InputCodec.Button(0, False)) : v.SendInput(InputCodec.Character("Ω"c)) : v.SendInput(InputCodec.Phone(1))
            While True
                Dim c As String() = If(Await Task.Run(Function() Console.ReadLine()), "quit").Split("|"c)
                Select Case c(0)
                    Case "pixel"
                        SyncLock v.Decoder.Gate
                            Dim f = v.Decoder.Frame
                            Dim o = (Integer.Parse(c(2)) * f.Width + Integer.Parse(c(1))) * 4
                            Say("PIXEL " & f.Width & " " & f.Height & " " & f.Data(o + 2) & " " & f.Data(o + 1) & " " & f.Data(o) & " " & v.Codec)
                        End SyncLock
                    Case "tap"
                        v.SendInput(InputCodec.Move(Integer.Parse(c(1)), Integer.Parse(c(2)))) : v.SendInput(InputCodec.Button(0, True)) : v.SendInput(InputCodec.Button(0, False))
                    Case "drag"         ' x0 y0 x1 y1
                        Dim p = c.Skip(1).Select(Function(t) Integer.Parse(t)).ToArray()
                        v.SendInput(InputCodec.Move(p(0), p(1))) : v.SendInput(InputCodec.Button(0, True))
                        For i As Integer = 1 To 20
                            Thread.Sleep(20)
                            v.SendInput(InputCodec.Move(p(0) + (p(2) - p(0)) * i \ 20, p(1) + (p(3) - p(1)) * i \ 20))
                        Next
                        Thread.Sleep(120)
                        v.SendInput(InputCodec.Button(0, False))
                    Case "type"
                        For Each ch In c(1)
                            v.SendInput(InputCodec.Character(ch))
                        Next
                    Case "key"
                        v.SendInput(InputCodec.Key(Integer.Parse(c(1)), 0, True, False)) : v.SendInput(InputCodec.Key(Integer.Parse(c(1)), 0, False, False))
                    Case "phone"
                        v.SendInput(InputCodec.Phone(Integer.Parse(c(1))))
                    Case "chat"
                        Dim m = Json.Msg("chat")
                        m("text") = c(1)
                        v.Peer.SendJson(m)
                    Case "roots"
                        Say("ROOTS " & String.Join(",", (Await files.ListAsync("", CancellationToken.None)).Items.Select(Function(i) i.Name & "=" & i.Path)))
                    Case "list"
                        Try
                            Say("LIST " & String.Join(",", (Await files.ListAsync(c(1), CancellationToken.None)).Items.Select(Function(i) i.Name)))
                        Catch ex As IOException
                            Say("LIST failed: " & ex.Message)
                        End Try
                    Case "copy"         ' to the phone and back
                        Dim a As String = Path.Combine(AppPaths.DataFolder(), "Αρχείο.bin")
                        Dim data As Byte() = RandomNumberGenerator.GetBytes(5000001)
                        File.WriteAllBytes(a, data)
                        Dim name As String = Await files.UploadAsync(a, "", "in/Αρχείο.bin", Nothing, CancellationToken.None)
                        Dim back As String = Await files.DownloadAsync(c(1) & "/in/" & name, AppPaths.DataFolder(), "back.bin", Nothing, CancellationToken.None)
                        Say("COPY " & name & " " & File.ReadAllBytes(back).AsSpan().SequenceEqual(data))
                    Case "leave"
                        v.Leave()
                    Case "quit" : Return
                End Select
            End While
        End Function
    End Module
End Namespace
