Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Threading
Imports System.Threading.Tasks
Imports DeskReach
Imports Xunit

<Assembly: CollectionBehavior(DisableTestParallelization:=True)>

Public Class Setup
    Shared Sub New()
        AppPaths.OverrideFolder = Path.Combine(Path.GetTempPath(), "deskreach-tests-" & Guid.NewGuid().ToString("N"))
        Endpoints.LocalOnly = True
    End Sub
End Class

Public Class IdentityTests
    Inherits Setup
    <Fact>
    Public Sub AddressComesFromTheKeyAndSurvivesSaving()
        Dim a = Identity.Create()
        Assert.True(DeskId.IsValid(a.Id))
        Assert.Matches("^...-...-...$", a.Id)
        Assert.Equal(a.Id, Identity.Import(a.Export()).Id)
        Assert.NotEqual(a.Id, Identity.Create().Id)
        Assert.Equal(a.Id, DeskId.Normalize(" " & a.Id.ToLowerInvariant().Replace("-", " ")))
        Assert.False(DeskId.IsValid("ABC-DEF-GH"))
        Assert.False(DeskId.IsValid("ABC-DEF-GH1"))
    End Sub

    <Fact>
    Public Async Function AnotherPcCannotPoseAsTheAddress() As Task
        Using r As New Rig()
            Dim victim = Identity.Create().Id
            Await Assert.ThrowsAnyAsync(Of Exception)(Function() r.OpenPeer(expect:=victim))
            Assert.Null(r.Engine.Session)
        End Using
    End Function

    <Fact>
    Public Sub NamesAreCleaned()
        Assert.Equal("Bank", SecureChannel.CleanName("Ba" & vbLf & "nk" & ChrW(&H202E)))
        Assert.Equal(40, SecureChannel.CleanName(New String("x"c, 500)).Length)
    End Sub
End Class

Public Class SignInTests
    Inherits Setup
    Private Shared ReadOnly Ask As New Credential()

    <Fact>
    Public Async Function AllowShowsTheScreenAndCarriesInput() As Task
        Using r As New Rig()
            Dim v = Await r.Connect(Ask)
            Dim got As Integer
            AddHandler v.ScreenUpdated, Sub(u) Interlocked.Increment(got)
            v.Start()
            Await Rig.Until(Function() got > 0 AndAlso v.Decoder.Frame.Width = 640)
            Assert.Equal("Maria", r.Prompt.LastName)
            Assert.Equal(r.ViewerId.Id, r.Prompt.LastId)
            Assert.Equal(2, v.Screens.Count)
            v.SendInput(InputCodec.Move(100, 200))
            Await Rig.Until(Function() r.Screen.Inputs.Count = 1)
            ' a change arrives and ends up nearly exact once it is still
            r.Screen.Fill(200, 40, 10)
            Await Rig.Until(Function()
                                SyncLock v.Decoder.Gate
                                    Dim d = v.Decoder.Frame.Data
                                    Return Math.Abs(CInt(d(0)) - 200) < 4 AndAlso Math.Abs(CInt(d(1)) - 40) < 4 AndAlso Math.Abs(CInt(d(2)) - 10) < 4
                                End SyncLock
                            End Function)
            v.Leave()
            Await Rig.Until(Function() r.Engine.Session Is Nothing)
            Assert.True(r.Screen.Released > 0)
        End Using
    End Function

    <Fact>
    Public Async Function RefusedAndQuietAfterThree() As Task
        Using r As New Rig()
            r.Prompt.Answer = Function(ct) Task.FromResult(Of Permission?)(Nothing)
            For i = 1 To 3
                Dim ex = Await Assert.ThrowsAsync(Of ConnectException)(Function() r.Connect(Ask))
                Assert.Equal("refused", ex.Code)
            Next
            Dim last = Await Assert.ThrowsAsync(Of ConnectException)(Function() r.ConnectAs(Identity.Create(), Ask))
            Assert.Equal("quiet", last.Code)
            Assert.Equal(3, r.Prompt.Asked)
        End Using
    End Function

    <Fact>
    Public Async Function ViewOnlyCannotControlOrTouchFiles() As Task
        Using r As New Rig()
            r.Prompt.Answer = Function(ct) Task.FromResult(Of Permission?)(Permission.None)
            Dim v = Await r.Connect(Ask)
            v.Start()
            ' straight on the line, as a changed app would do
            v.Peer.Send(Kind.Input, InputCodec.Move(1, 1))
            Dim files As New FileAgent(False, Sub(m) v.Peer.SendJson(m), Function(d) v.Peer.SendFileAsync(d))
            Await Assert.ThrowsAnyAsync(Of Exception)(Function() files.ListAsync("", New CancellationTokenSource(1500).Token))
            v.Command("restart")
            Dim c = Json.Msg("chat")
            c("text") = "hello"
            v.Peer.SendJson(c)
            Await Rig.Until(Function() r.Chats.Count = 1)
            Assert.Empty(r.Screen.Inputs)
            Assert.Equal(0, r.Actions.Restarted)
        End Using
    End Function

    <Fact>
    Public Async Function PasswordWorksAndWrongOnesLock() As Task
        Using r As New Rig()
            Dim now As Long = 1000
            r.Access.Clock = Function() now
            Dim ver = AccessStore.MakeVerifier("correct horse")
            r.Access.SetVerifier(ver.Salt, ver.Hash)
            Dim good As New Credential With {.How = "password", .Password = "correct horse"}
            Dim bad As New Credential With {.How = "password", .Password = "wrong"}
            Dim v = Await r.Connect(bad, good)
            Assert.Equal(0, r.Prompt.Asked)
            v.Start()
            v.Leave()
            Await Rig.Until(Function() r.Engine.Session Is Nothing)
            Dim ex = Await Assert.ThrowsAsync(Of ConnectException)(Function() r.Connect(bad, bad, bad, bad, bad))
            Assert.Equal("locked", ex.Code)
            ' even the right one has to wait
            ex = Await Assert.ThrowsAsync(Of ConnectException)(Function() r.Connect(good))
            Assert.Equal("locked", ex.Code)
            now += 61
            Assert.NotNull(Await r.Connect(good))
        End Using
    End Function

    <Fact>
    Public Async Function NoPasswordSetMeansNoPasswordAccess() As Task
        Using r As New Rig()
            Assert.False(r.Access.CheckPassword(New Byte(31) {}))
            Assert.Throws(Of ArgumentException)(Function() AccessStore.MakeVerifier("short"))
            Dim p = Await r.OpenPeer()
            Dim a = Await p.ReadJsonAsync(CancellationToken.None)
            Assert.False(Json.Bool(a, "pw"))
        End Using
    End Function

    <Fact>
    Public Async Function TicketBringsTheSamePersonBackOnce() As Task
        Using r As New Rig()
            Dim v = Await r.Connect(Ask)
            v.Start()
            Dim t As New Credential With {.How = "ticket", .Ticket = v.Ticket}
            ' someone else with the ticket gets nothing
            Await Assert.ThrowsAnyAsync(Of Exception)(Function() r.ConnectAs(Identity.Create(), t))
            Dim v2 = Await r.Connect(t)           ' replaces the old line without a question
            v2.Start()
            Assert.Equal(1, r.Prompt.Asked)
            Await Rig.Until(Function() v.Peer.IsClosed)
            Await Assert.ThrowsAnyAsync(Of Exception)(Function() r.Connect(t))     ' used up
            Dim t2 As New Credential With {.How = "ticket", .Ticket = v2.Ticket}
            r.Engine.StopSession()
            Await Rig.Until(Function() v2.Peer.IsClosed)
            Assert.Equal("stopped", v2.Goodbye)
            Await Assert.ThrowsAnyAsync(Of Exception)(Function() r.Connect(t2))    ' Stop means stop
        End Using
    End Function

    <Fact>
    Public Async Function OnlyOnePersonAtATime() As Task
        Using r As New Rig()
            Dim v = Await r.Connect(Ask)
            v.Start()
            Dim ex = Await Assert.ThrowsAsync(Of ConnectException)(Function() r.ConnectAs(Identity.Create(), Ask))
            Assert.Equal("busy", ex.Code)
            Assert.False(v.Peer.IsClosed)
        End Using
    End Function

    <Fact>
    Public Async Function QuestionClosesWhenTheOtherSideGivesUp() As Task
        Using r As New Rig()
            Dim closed As New TaskCompletionSource(Of Boolean)
            r.Prompt.Answer = Async Function(ct)
                                  Try
                                      Await Task.Delay(30000, ct)
                                  Catch
                                      closed.TrySetResult(True)
                                  End Try
                                  Return Nothing
                              End Function
            Dim p = Await r.OpenPeer()
            Await p.ReadJsonAsync(CancellationToken.None)
            Dim q = Json.Msg("access")
            q("how") = "ask"
            Await p.WriteJsonAsync(q, CancellationToken.None)
            Await Rig.Until(Function() r.Prompt.Asked = 1)
            p.Close("bye")
            Assert.True(Await closed.Task.WaitAsync(TimeSpan.FromSeconds(5)))
        End Using
    End Function
End Class

Public Class FullTests
    Inherits Setup
    <Theory>
    <InlineData(True)>
    <InlineData(False)>
    Public Async Function FindsThePcAndConnectsDirectly(tcp As Boolean) As Task
        Endpoints.UseTcp = tcp
        Try
            Using ntfy As New FakeNtfy(), r As New Rig()
                r.Engine.Start(ntfy.Url)
                Await Rig.Until(Function() r.Engine.Online)
                Dim peer = Await Connector.ConnectAsync(r.Engine.Id, r.ViewerId, "Maria", ntfy.Url, Nothing, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(40))
                Dim v = Await ViewerSession.SignInAsync(peer, Function(a, b, c) Task.FromResult(New Credential()), Nothing, CancellationToken.None)
                Assert.Equal(Not tcp, peer.Via.Contains("UDP"))
                Dim got As Integer
                AddHandler v.ScreenUpdated, Sub(u) Interlocked.Increment(got)
                v.Start()
                Await Rig.Until(Function() got > 0)
                v.Leave()
            End Using
        Finally
            Endpoints.UseTcp = True
        End Try
    End Function

    <Fact>
    Public Async Function SaysWhenThePcIsOffline() As Task
        Using ntfy As New FakeNtfy()
            Dim ex = Await Assert.ThrowsAsync(Of ConnectException)(Function() Connector.ConnectAsync(Identity.Create().Id, Identity.Create(), "x", ntfy.Url, Nothing, CancellationToken.None))
            Assert.Equal("offline", ex.Code)
        End Using
    End Function
End Class

Public Class FileTests
    Inherits Setup
    <Fact>
    Public Sub NamesCannotLeaveTheFolder()
        Dim d = Path.GetTempPath()
        For Each bad In {"../x", "a/../../x", "/etc/x", "a\..\..\x", "C:\x", "", ".", "a:stream"}
            Assert.ThrowsAny(Of IOException)(Function() FileAgent.SafeTarget(d, bad))
        Next
        Assert.EndsWith("x.txt", FileAgent.SafeTarget(d, "a/b/x.txt"))
    End Sub

    <Fact>
    Public Async Function CopiesBothWaysWithoutOverwriting() As Task
        Dim root = Directory.CreateTempSubdirectory("dr").FullName
        Using r As New Rig()
            Dim v = Await r.Connect(New Credential())
            Dim files As New FileAgent(False, Sub(m) v.Peer.SendJson(m), Function(b) v.Peer.SendFileAsync(b))
            AddHandler v.CompanionMessage,
                Sub(k, b)
                    If k = Kind.File Then files.OnData(b) Else files.OnJson(CType(Text.Json.Nodes.JsonNode.Parse(Text.Encoding.UTF8.GetString(b)), Text.Json.Nodes.JsonObject))
                End Sub
            v.Start()
            Dim src = Path.Combine(root, "φωτό.bin"), far = Directory.CreateDirectory(Path.Combine(root, "far")).FullName, near = Directory.CreateDirectory(Path.Combine(root, "near")).FullName
            Dim data = RandomNumberGenerator.GetBytes(9 * 1024 * 1024 + 17)
            File.WriteAllBytes(src, data)
            Assert.Equal("φωτό.bin", Await files.UploadAsync(src, far, "sub/φωτό.bin", Nothing, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)))
            Assert.Equal("φωτό (2).bin", Await files.UploadAsync(src, far, "sub/φωτό.bin", Nothing, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)))
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(far, "sub", "φωτό.bin")))
            Dim tree = Await files.ListTreeAsync(far, CancellationToken.None)
            Assert.Equal(2, tree.Items.Count)
            Dim it = tree.Items.First(Function(x) x.Name = "sub/φωτό.bin")
            Dim back = Await files.DownloadAsync(it.Path, near, it.Name, Nothing, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30))
            Assert.Equal(data, File.ReadAllBytes(back))
            ' empty file, missing file, cancel in the middle
            File.WriteAllText(src, "")
            Await files.UploadAsync(src, far, "empty", Nothing, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10))
            Await Assert.ThrowsAnyAsync(Of IOException)(Function() files.DownloadAsync(Path.Combine(far, "nope"), near, "nope", Nothing, CancellationToken.None))
            Dim cts As New CancellationTokenSource()
            Await Assert.ThrowsAnyAsync(Of OperationCanceledException)(Function() files.DownloadAsync(it.Path, near, "half", Sub(n) cts.Cancel(), cts.Token))
            Await Task.Delay(200)
            Assert.Empty(Directory.GetFiles(root, "*" & FileAgent.PartSuffix & "*", SearchOption.AllDirectories))
            Assert.False(File.Exists(Path.Combine(near, "half")))
        End Using
        Directory.Delete(root, True)
    End Function
End Class

Public Class CodecTests
    Inherits Setup
    <Fact>
    Public Sub OnlyChangesAreSentAndBecomeSharp()
        Dim f As New RawFrame()
        f.Resize(1000, 700)
        Dim rnd As New Random(5)
        For i = 0 To f.Data.Length - 1 Step 4
            Dim ink As Byte = CByte(If((i \ 4 Mod 1000) Mod 9 < 2 AndAlso (i \ 4000) Mod 14 < 10, 20, 245))
            f.Data(i) = ink : f.Data(i + 1) = ink : f.Data(i + 2) = ink : f.Data(i + 3) = 255
        Next
        Dim enc As New ScreenEncoder(), dec As New ScreenDecoder()
        Dim first = enc.Encode(f, 1, 40, 0)
        For Each m In first
            dec.Apply(m)
        Next
        Assert.Empty(enc.Encode(f, 2, 40, 10))
        Dim t As Long = 400
        While enc.HasRoughTiles
            For Each m In enc.Encode(f, 3, 40, t)
                dec.Apply(m)
            Next
            t += 33
        End While
        Dim worst = 0
        For i = 0 To f.Data.Length - 1
            worst = Math.Max(worst, Math.Abs(CInt(f.Data(i)) - dec.Frame.Data(i)))
        Next
        Assert.InRange(worst, 0, 30)
        ' one pixel: one tile
        f.Data((300 * 1000 + 500) * 4) = 0
        Dim one = enc.Encode(f, 4, 40, t + 1)
        Assert.Single(one)
        Dim u = dec.Apply(one(0))
        Assert.Equal((448, 256, 64, 64, True), (u.X, u.Y, u.W, u.H, u.IsLast))
    End Sub

    <Fact>
    Public Sub QualityFollowsTheLine()
        Dim q As New QualityControl()
        For i = 1 To 30 : q.Confirmed(900) : Next
        Assert.Equal(28, q.Quality)
        For i = 1 To 60 : q.Confirmed(40) : Next
        Assert.Equal(82, q.Quality)
        q.Mode = 2
        Assert.True(q.Quality <= 42)
    End Sub
End Class

''' <summary>Stands in for the Windows codecs: keeps the picture as it is, and can lag one picture behind.</summary>
Public Class RawCodec
    Implements IVideoEncoder, IVideoDecoder
    Private ReadOnly _w, _h, _lag As Integer
    Private ReadOnly _held As New Queue(Of (FrameId As Integer, Picture As Nv12Picture))
    Public Shared Encoded As Integer
    Public Broken As Boolean
    Public Sub New(w As Integer, h As Integer, Optional lag As Integer = 0)
        _w = w : _h = h : _lag = lag
    End Sub
    Public ReadOnly Property Width As Integer Implements IVideoEncoder.Width
        Get
            Return _w
        End Get
    End Property
    Public ReadOnly Property Height As Integer Implements IVideoEncoder.Height
        Get
            Return _h
        End Get
    End Property
    Public ReadOnly Property Hardware As Boolean = False Implements IVideoEncoder.Hardware
    Public ReadOnly Property Name As String = "raw" Implements IVideoEncoder.Name
    Public Function Encode(p As Nv12Picture, id As Integer, rate As Integer) As List(Of (FrameId As Integer, Data As Byte())) Implements IVideoEncoder.Encode
        If Broken Then Throw New Exception("broken")
        Interlocked.Increment(Encoded)
        Return New List(Of (FrameId As Integer, Data As Byte())) From {(id, CType(p.Data.Clone(), Byte()))}
    End Function
    Public Function Decode(d As Byte(), id As Integer) As List(Of (FrameId As Integer, Picture As Nv12Picture)) Implements IVideoDecoder.Decode
        If Broken Then Throw New Exception("broken")
        _held.Enqueue((id, New Nv12Picture(_w, _h, data:=d)))
        Dim r As New List(Of (FrameId As Integer, Picture As Nv12Picture))
        If _held.Count > _lag Then r.Add(_held.Dequeue())
        Return r
    End Function
    Public Sub Dispose() Implements IDisposable.Dispose
    End Sub
End Class

Public Class VideoTests
    Inherits Setup

    Private Shared Function Worst(a As RawFrame, b As RawFrame) As Integer
        Dim w = 0
        For i = 0 To a.Data.Length - 1
            If (i And 3) <> 3 Then w = Math.Max(w, Math.Abs(CInt(a.Data(i)) - b.Data(i)))
        Next
        Return w
    End Function

    Private Shared Sub Paint(f As RawFrame, n As Integer)
        For y = 0 To f.Height - 1
            For x = 0 To f.Width - 1
                Dim o = (y * f.Width + x) * 4
                f.Data(o) = CByte((x \ 8 + n * 9) And 255) : f.Data(o + 1) = CByte((y \ 8 + n * 5) And 255) : f.Data(o + 2) = CByte((x \ 16 + y \ 16) And 255) : f.Data(o + 3) = 255
            Next
        Next
    End Sub

    <Fact>
    Public Sub ColoursSurviveTheConversion()
        Dim f As New RawFrame(), g As New RawFrame()
        f.Resize(131, 67) : g.Resize(131, 67)            ' odd sizes too
        For Each c In {(0, 0, 0), (255, 255, 255), (255, 0, 0), (0, 255, 0), (0, 0, 255), (30, 160, 220)}
            For i = 0 To f.Data.Length - 1 Step 4
                f.Data(i) = CByte(c.Item1) : f.Data(i + 1) = CByte(c.Item2) : f.Data(i + 2) = CByte(c.Item3) : f.Data(i + 3) = 255
            Next
            Dim p As New Nv12Picture(131, 67)
            p.FromBgra(f, 0, 0, 131, 67)
            p.ToBgra(g, 0, 0, 131, 67)
            Assert.InRange(Worst(f, g), 0, 3)
        Next
    End Sub

    <Theory>
    <InlineData(0)>
    <InlineData(1)>
    Public Sub MovingPartsUseVideoAndStillPartsBecomeSharp(lag As Integer)
        Dim f As New RawFrame()
        f.Resize(1001, 701)
        Dim enc As New ScreenEncoder() With {.Video = New RawCodec(1001, 701)}
        Dim dec As New ScreenDecoder() With {.Video = New RawCodec(1001, 701, lag)}
        Dim t As Long = 1000, id = 0
        For n = 1 To 10
            Paint(f, n)
            id += 1
            Dim parts = enc.Encode(f, id, 60, t)
            Assert.All(parts, Sub(m) Assert.Equal(2, CInt(m(5))))
            Assert.Equal(1, CInt(parts.Last()(4)))
            For Each m In parts
                dec.Apply(m)
            Next
            t += 33
        Next
        t += 400
        While enc.HasRoughTiles
            id += 1
            For Each m In enc.Encode(f, id, 60, t)
                Assert.NotEqual(2, CInt(m(5)))
                dec.Apply(m)
            Next
            t += 33
        End While
        Assert.InRange(Worst(f, dec.Frame), 0, 12)
        ' half of the screen moves on: the late picture of a lagging decoder must not cover the sharp half
        For y = 0 To 319
            For x = 0 To 1000
                f.Data((y * 1001 + x) * 4) = 200
            Next
        Next
        id += 1
        For Each m In enc.Encode(f, id, 60, t)
            dec.Apply(m)
        Next
        For y = 330 To 700 Step 5
            For x = 0 To 1000 Step 5
                Dim o = (y * 1001 + x) * 4
                Assert.InRange(Math.Abs(CInt(f.Data(o)) - dec.Frame.Data(o)), 0, 12)
            Next
        Next
    End Sub

    <Fact>
    Public Sub BrokenEncoderFallsBackInTheSamePicture()
        Dim f As New RawFrame()
        f.Resize(640, 400)
        Paint(f, 1)
        Dim enc As New ScreenEncoder() With {.Video = New RawCodec(640, 400) With {.Broken = True}}
        Dim dec As New ScreenDecoder()
        For Each m In enc.Encode(f, 1, 80, 1000)
            dec.Apply(m)
        Next
        Assert.Null(enc.Video)
        Assert.InRange(Worst(f, dec.Frame), 0, 25)
    End Sub

    <Theory>
    <InlineData(False)>
    <InlineData(True)>
    Public Async Function WholeConnection(brokenDecoder As Boolean) As Task
        VideoCodecs.NewEncoder = Function(w, h) New RawCodec(w, h)
        VideoCodecs.NewDecoder = Function() New RawCodec(640, 400) With {.Broken = brokenDecoder}
        Try
            Using r As New Rig()
                Dim v = Await r.Connect(New Credential())
                v.Start()
                Await Rig.Until(Function() v.Codec = "H.264")
                RawCodec.Encoded = 0
                For n = 1 To 30
                    r.Screen.Fill(CByte(n * 5), 90, CByte(200 - n))
                    Await Task.Delay(40)
                Next
                Assert.True(RawCodec.Encoded > 0)
                If brokenDecoder Then Await Rig.Until(Function() v.Codec = "JPEG")
                Await Rig.Until(Function()
                                    SyncLock v.Decoder.Gate
                                        Dim d = v.Decoder.Frame.Data
                                        Return Math.Abs(CInt(d(0)) - 150) < 4 AndAlso Math.Abs(CInt(d(2)) - 170) < 4
                                    End SyncLock
                                End Function)
                Assert.False(v.Peer.IsClosed)
            End Using
        Finally
            VideoCodecs.NewEncoder = Nothing
            VideoCodecs.NewDecoder = Nothing
        End Try
    End Function
End Class
