Option Strict On
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks
Imports DeskReach
Imports Xunit

Public Class ClipFilesTests
    Inherits Setup

    ''' <summary>A host and a viewer with copy and paste of files on both sides, over a real encrypted line.</summary>
    Private Class Both
        Implements IDisposable
        Public ReadOnly Rig As New Rig()
        Public ReadOnly Host As ClipFiles
        Public Viewer As ClipFiles
        Public Session As ViewerSession
        Public AtHost As ClipOffer, AtViewer As ClipOffer, Trouble As String
        Public HostBytes As Long

        Public Shared Function Parse(d As Byte()) As JsonObject
            Return CType(JsonNode.Parse(Encoding.UTF8.GetString(d)), JsonObject)
        End Function

        Public Sub New()
            Host = New ClipFiles(
                Sub(m)
                    Dim u = Rig.Engine.FromCompanionAsync(Kind.Json, Encoding.UTF8.GetBytes(m.ToJsonString()))
                End Sub, Function(d) Rig.Engine.FromCompanionAsync(Kind.File, d))
            AddHandler Rig.Engine.CompanionMessage,
                Sub(k, d)
                    If k = Kind.File Then
                        Interlocked.Add(HostBytes, d.Length)
                        Host.OnData(d)
                    ElseIf k = Kind.Json Then
                        Host.OnJson(Parse(d))
                    End If
                End Sub
            AddHandler Host.Offered, Sub(o) AtHost = o
        End Sub

        Public Async Function Open() As Task
            Session = Await Rig.Connect(New Credential())
            Viewer = New ClipFiles(Sub(m) Session.Peer.SendJson(m), Function(d) Session.Peer.SendFileAsync(d))
            AddHandler Session.CompanionMessage,
                Sub(k, d)
                    If k = Kind.File Then Viewer.OnData(d) Else Viewer.OnJson(Parse(d))
                End Sub
            AddHandler Viewer.Offered, Sub(o) AtViewer = o
            AddHandler Viewer.Problem, Sub(t) Trouble = t
            Session.Start()
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            Viewer?.Dispose()
            Host.Dispose()
            Rig.Dispose()
        End Sub
    End Class

    Private Shared Function ReadAll(r As ClipReader, Optional block As Integer = 100000) As Task(Of Byte())
        Return Task.Run(Function()
                            Dim ms As New MemoryStream(), b(block - 1) As Byte
                            While True
                                Dim n = r.Read(b, 0, b.Length)
                                If n = 0 Then Exit While
                                ms.Write(b, 0, n)
                            End While
                            Return ms.ToArray()
                        End Function).WaitAsync(TimeSpan.FromSeconds(30))
    End Function

    <Fact>
    Public Async Function FilesAndFoldersPasteBothWays() As Task
        Dim root = Directory.CreateTempSubdirectory("dr").FullName
        Dim big = RandomNumberGenerator.GetBytes(9 * 1024 * 1024 + 17), small = Encoding.UTF8.GetBytes("καλημέρα")
        Directory.CreateDirectory(Path.Combine(root, "φάκελος", "μέσα", "άδειος"))
        File.WriteAllBytes(Path.Combine(root, "big.bin"), big)
        File.WriteAllBytes(Path.Combine(root, "φάκελος", "μέσα", "α.txt"), small)
        File.WriteAllText(Path.Combine(root, "φάκελος", "empty"), "")
        Using b As New Both()
            Await b.Open()
            Dim paths = {Path.Combine(root, "big.bin"), Path.Combine(root, "φάκελος")}
            For Each fromViewer In {True, False}
                b.AtHost = Nothing : b.AtViewer = Nothing
                Await If(fromViewer, b.Viewer, b.Host).OfferAsync(paths)
                Await Rig.Until(Function() If(fromViewer, b.AtHost, b.AtViewer) IsNot Nothing)
                Dim o = If(fromViewer, b.AtHost, b.AtViewer), here = If(fromViewer, b.Host, b.Viewer)
                Assert.All(o.Items, Sub(i) Assert.Equal("", i.LocalPath))
                Assert.Equal({"big.bin", "φάκελος", "φάκελος\empty", "φάκελος\μέσα", "φάκελος\μέσα\α.txt", "φάκελος\μέσα\άδειος"}.OrderBy(Function(x) x, StringComparer.Ordinal),
                             o.Items.Select(Function(i) i.Name).OrderBy(Function(x) x, StringComparer.Ordinal))
                Assert.Equal(3, o.Items.Where(Function(i) i.IsFolder).Count())
                Dim at = Function(name As String) here.OpenRead(o, o.Items.FindIndex(Function(i) i.Name = name))
                Assert.True(big.SequenceEqual(Await ReadAll(at("big.bin"))))
                Assert.Equal(small, Await ReadAll(at("φάκελος\μέσα\α.txt"), 3))
                Assert.Empty(Await ReadAll(at("φάκελος\empty")))
                ' two at once
                Dim one = ReadAll(at("big.bin")), two = ReadAll(at("big.bin"), 7777)
                Assert.True(big.SequenceEqual(Await one) AndAlso big.SequenceEqual(Await two))
                ' jumping about, as some programs do
                Dim r = at("big.bin"), buf(999) As Byte
                Await Task.Run(Function() r.Read(buf, 0, 1000))
                r.Position = 5000000
                Assert.Equal(1000, Await Task.Run(Function() r.Read(buf, 0, 1000)))
                Assert.True(big.Skip(5000000).Take(1000).SequenceEqual(buf))
                r.Position = big.Length - 10
                Assert.Equal(10, Await Task.Run(Function() r.Read(buf, 0, 1000)))
                Await Assert.ThrowsAnyAsync(Of IOException)(Function() ReadAll(at("φάκελος")))
            Next
        End Using
        Directory.Delete(root, True)
    End Function

    <Fact>
    Public Async Function NothingTravelsBeforeThePasteAndAPausedOneWaits() As Task
        Dim root = Directory.CreateTempSubdirectory("dr").FullName
        File.WriteAllBytes(Path.Combine(root, "big.bin"), New Byte(20 * 1024 * 1024) {})
        Using b As New Both()
            Await b.Open()
            Await b.Viewer.OfferAsync({Path.Combine(root, "big.bin")})
            Await Rig.Until(Function() b.AtHost IsNot Nothing)
            Await Task.Delay(300)
            Assert.Equal(0, b.HostBytes)
            Dim r = b.Host.OpenRead(b.AtHost, 0), buf(9) As Byte
            Assert.Equal(10, Await Task.Run(Function() r.Read(buf, 0, 10)))
            Await Task.Delay(500)
            Assert.InRange(b.HostBytes, 1, 2200000)          ' only what fits on the way
            ' the line drops in the middle
            b.Session.Peer.Close("cut")
            b.Host.Dispose()
            Await Assert.ThrowsAnyAsync(Of IOException)(Function() ReadAll(r))
        End Using
        Directory.Delete(root, True)
    End Function

    <Fact>
    Public Async Function OnlyOfferedFilesCanBeRead() As Task
        Dim root = Directory.CreateTempSubdirectory("dr").FullName
        For i = 0 To 4
            File.WriteAllText(Path.Combine(root, i & ".txt"), "file " & i)
        Next
        Using b As New Both()
            Await b.Open()
            Dim first As ClipOffer = Nothing
            For i = 0 To 4
                b.AtViewer = Nothing
                Await b.Host.OfferAsync({Path.Combine(root, i & ".txt")})
                Await Rig.Until(Function() b.AtViewer IsNot Nothing)
                If i = 0 Then first = b.AtViewer
            Next
            Assert.Equal("file 4", Encoding.UTF8.GetString(Await ReadAll(b.Viewer.OpenRead(b.AtViewer, 0))))
            Await Assert.ThrowsAnyAsync(Of IOException)(Function() ReadAll(b.Viewer.OpenRead(first, 0)))           ' an old copy
            Await Assert.ThrowsAnyAsync(Of IOException)(Function() ReadAll(b.Viewer.OpenRead(b.AtViewer, 1)))
            Await Assert.ThrowsAnyAsync(Of IOException)(Function() ReadAll(b.Viewer.OpenRead(b.AtViewer, -1)))
            Await Assert.ThrowsAnyAsync(Of IOException)(Function() ReadAll(b.Viewer.OpenRead(New ClipOffer With {.Id = 99}, 0)))
            File.Delete(Path.Combine(root, "4.txt"))
            Await Assert.ThrowsAnyAsync(Of IOException)(Function() ReadAll(b.Viewer.OpenRead(b.AtViewer, 0)))
        End Using
        Directory.Delete(root, True)
    End Function

    <Theory>
    <InlineData(Permission.All And Not Permission.Files)>
    <InlineData(Permission.All And Not Permission.Clipboard)>
    Public Async Function NeedsBothFilesAndClipboard(allowed As Permission) As Task
        Dim some = Path.GetTempFileName()
        Using b As New Both()
            b.Rig.Prompt.Answer = Function(ct) Task.FromResult(Of Permission?)(allowed)
            Await b.Open()
            Await b.Viewer.OfferAsync({some})
            Await b.Host.OfferAsync({some})
            Await Task.Delay(500)
            Assert.Null(b.AtHost)
            Assert.Null(b.AtViewer)
        End Using
        File.Delete(some)
    End Function

    <Fact>
    Public Sub BadNamesAreRefused()
        For Each bad In {"..\x", "a\..\x", "C:\x", "\x", "", ".", "a:b", "a/b", "x.", "x ", "a\\b", New String("a"c, 260), "a" & vbLf}
            Assert.False(ClipFiles.GoodName(bad), bad)
        Next
        Assert.True(ClipFiles.GoodName("φάκελος\.config\a (2).txt"))
        ' one bad name and the whole list is dropped
        Dim got = 0
        Using c As New ClipFiles(Sub(m)
                                 End Sub, Function(d) Task.CompletedTask)
            AddHandler c.Offered, Sub(o) got += 1
            c.OnJson(CType(JsonNode.Parse("{""t"":""cfiles"",""o"":1,""items"":[{""n"":""ok""},{""n"":""..\\evil""}]}"), JsonObject))
            Assert.Equal(0, got)
            c.OnJson(CType(JsonNode.Parse("{""t"":""cfiles"",""o"":1,""items"":[{""n"":""ok""}]}"), JsonObject))
            Assert.Equal(1, got)
        End Using
    End Sub

    <Fact>
    Public Async Function TooManyFilesAreExplained() As Task
        Dim root = Directory.CreateTempSubdirectory("dr").FullName
        For i = 0 To ClipFiles.MaxItems
            File.Create(Path.Combine(root, i & ".x")).Dispose()
        Next
        Using b As New Both()
            Await b.Open()
            Await b.Viewer.OfferAsync({root})
            Assert.Contains("zip", b.Trouble)
            Assert.Null(b.AtHost)
        End Using
        Directory.Delete(root, True)
    End Function
End Class
