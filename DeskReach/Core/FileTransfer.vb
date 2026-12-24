Option Strict On
Imports System.Buffers.Binary
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks

Namespace DeskReach

    Public Class RemoteItem
        Public Property Name As String = ""
        Public Property Path As String = ""
        Public Property IsFolder As Boolean
        Public Property Size As Long
        Public Property Modified As DateTime
    End Class

    Public Class RemoteFolder
        Public Property Path As String = ""
        Public Property Parent As String
        Public Property Items As New List(Of RemoteItem)
    End Class

    ''' <summary>
    ''' File copies between the two PCs. The same class runs on both sides: the viewer lists, sends and fetches; the
    ''' other PC serves (Serve = True). Every file is written under a temporary name and renamed when it is complete, and
    ''' an existing file is never overwritten ("name (2).ext"). At most 2 MB per file is on the way unconfirmed.
    ''' </summary>
    Public Class FileAgent
        Implements IDisposable

        Private Const Chunk As Integer = 60 * 1024
        Private Const Window As Long = 2 * 1024 * 1024
        Public Const PartSuffix As String = ".deskreach-part"

        Private Class Outgoing
            Public Confirmed As Long
            Public ReadOnly Changed As New SemaphoreSlim(0)
            Public ReadOnly Done As New TaskCompletionSource(Of String)(TaskCreationOptions.RunContinuationsAsynchronously)
            Public ReadOnly Cts As New CancellationTokenSource()
        End Class

        Private Class Incoming
            Public Stream As FileStream
            Public PartPath As String
            Public Folder As String
            Public Name As String
            Public Size As Long
            Public Modified As Long
            Public Received As Long
            Public Reported As Long
            Public Progress As Action(Of Long)
            Public ReadOnly Done As New TaskCompletionSource(Of String)(TaskCreationOptions.RunContinuationsAsynchronously)
        End Class

        Private ReadOnly _json As Action(Of JsonObject)
        Private ReadOnly _data As Func(Of Byte(), Task)
        Private ReadOnly _serve As Boolean
        Private ReadOnly _out As New ConcurrentDictionary(Of Integer, Outgoing)
        Private ReadOnly _in As New ConcurrentDictionary(Of Integer, Incoming)
        Private ReadOnly _asks As New ConcurrentDictionary(Of Integer, TaskCompletionSource(Of JsonObject))
        Private _next As Integer

        ''' <summary>The other person sent or took a file: (file path, True = arrived here).</summary>
        Public Event FileDone(path As String, arrived As Boolean)

        Public Sub New(serve As Boolean, sendJson As Action(Of JsonObject), sendData As Func(Of Byte(), Task))
            _serve = serve : _json = sendJson : _data = sendData
        End Sub

        ' ---------- names ----------

        ''' <summary>Folder + relative name, refusing anything that would leave the folder.</summary>
        Public Shared Function SafeTarget(folder As String, relative As String) As String
            If String.IsNullOrWhiteSpace(relative) Then Throw New IOException("Empty file name")
            Dim parts As String() = relative.Replace("\"c, "/"c).Split("/"c)
            For Each p As String In parts
                If p = "" OrElse p = "." OrElse p = ".." OrElse p.IndexOfAny({":"c, "*"c, "?"c, """"c, "<"c, ">"c, "|"c}) >= 0 OrElse
                   p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 Then Throw New IOException("Bad file name: " & relative)
            Next
            Dim root As String = Path.GetFullPath(folder)
            Dim full As String = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)))
            If Not full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) & Path.DirectorySeparatorChar, StringComparison.Ordinal) Then Throw New IOException("Bad file name: " & relative)
            Return full
        End Function

        ''' <summary>The path itself, or "name (2).ext", "name (3).ext"... when it exists.</summary>
        Public Shared Function FreeName(target As String) As String
            If Not File.Exists(target) AndAlso Not Directory.Exists(target) Then Return target
            Dim dir As String = Path.GetDirectoryName(target), n As String = Path.GetFileNameWithoutExtension(target), ext As String = Path.GetExtension(target)
            Dim i As Integer = 2
            While True
                Dim t As String = Path.Combine(dir, n & " (" & i & ")" & ext)
                If Not File.Exists(t) AndAlso Not Directory.Exists(t) Then Return t
                i += 1
            End While
            Return target
        End Function

        Public Shared Function DownloadsFolder() As String
            Dim d As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            Return If(Directory.Exists(d), d, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))
        End Function

        ' ---------- viewer: questions ----------

        Private Async Function AskAsync(m As JsonObject, ct As CancellationToken) As Task(Of JsonObject)
            Dim r As Integer = Interlocked.Increment(_next)
            m("r") = r
            Dim tcs As New TaskCompletionSource(Of JsonObject)(TaskCreationOptions.RunContinuationsAsynchronously)
            _asks(r) = tcs
            Try
                _json(m)
                Dim a As JsonObject = Await tcs.Task.WaitAsync(TimeSpan.FromSeconds(60), ct)
                Dim err As String = Json.Str(a, "err")
                If err <> "" Then Throw New IOException(err)
                Return a
            Finally
                _asks.TryRemove(r, Nothing)
            End Try
        End Function

        ''' <summary>"" lists the drives and the usual folders.</summary>
        Public Async Function ListAsync(path As String, ct As CancellationToken) As Task(Of RemoteFolder)
            Dim m As JsonObject = Json.Msg("ls")
            m("path") = path
            Return ReadFolder(Await AskAsync(m, ct))
        End Function

        ''' <summary>Every file below a folder (Name is relative to it).</summary>
        Public Async Function ListTreeAsync(path As String, ct As CancellationToken) As Task(Of RemoteFolder)
            Dim m As JsonObject = Json.Msg("ls")
            m("path") = path : m("tree") = True
            Return ReadFolder(Await AskAsync(m, ct))
        End Function

        Public Function MakeFolderAsync(parent As String, name As String, ct As CancellationToken) As Task
            Dim m As JsonObject = Json.Msg("mk")
            m("path") = parent : m("n") = name
            Return AskAsync(m, ct)
        End Function

        Private Shared Function ReadFolder(a As JsonObject) As RemoteFolder
            Dim f As New RemoteFolder With {.Path = Json.Str(a, "path"), .Parent = If(a.ContainsKey("up"), Json.Str(a, "up"), Nothing)}
            Dim arr As JsonArray = TryCast(a("items"), JsonArray)
            If arr IsNot Nothing Then
                For Each n As JsonNode In arr
                    Dim o As JsonObject = TryCast(n, JsonObject)
                    If o Is Nothing Then Continue For
                    f.Items.Add(New RemoteItem With {.Name = Json.Str(o, "n"), .Path = Json.Str(o, "p"), .IsFolder = Json.Bool(o, "d"), .Size = Json.Int(o, "s"),
                                                     .Modified = DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, Math.Min(253402300799L, Json.Int(o, "m")))).LocalDateTime})
                Next
            End If
            Return f
        End Function

        ''' <summary>Sends a local file into a folder of the other PC ("" = its Downloads). Returns the name it got there.</summary>
        Public Async Function UploadAsync(localFile As String, remoteFolder As String, relativeName As String, progress As Action(Of Long), ct As CancellationToken) As Task(Of String)
            Using fs As New FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete, 65536, True)
                Dim x As Integer = Interlocked.Increment(_next)
                Dim o As New Outgoing()
                _out(x) = o
                Try
                    Dim m As JsonObject = Json.Msg("put")
                    m("x") = x : m("path") = remoteFolder : m("n") = relativeName
                    m("s") = fs.Length : m("m") = New DateTimeOffset(File.GetLastWriteTimeUtc(localFile)).ToUnixTimeSeconds()
                    _json(m)
                    Return Await SendBodyAsync(x, o, fs, progress, ct)
                Finally
                    _out.TryRemove(x, Nothing)
                End Try
            End Using
        End Function

        ''' <summary>Fetches a file of the other PC. Returns the path it got here.</summary>
        Public Async Function DownloadAsync(remoteFile As String, localFolder As String, relativeName As String, progress As Action(Of Long), ct As CancellationToken) As Task(Of String)
            Dim x As Integer = Interlocked.Increment(_next)
            Dim i As New Incoming With {.Folder = localFolder, .Name = relativeName, .Progress = progress}
            _in(x) = i
            Dim m As JsonObject = Json.Msg("get")
            m("x") = x : m("path") = remoteFile
            _json(m)
            Using ct.Register(Sub() CancelIncoming(x, "cancelled", True))
                Return Await i.Done.Task
            End Using
        End Function

        ' ---------- sending a file ----------

        Private Async Function SendBodyAsync(x As Integer, o As Outgoing, fs As FileStream, progress As Action(Of Long), ct As CancellationToken) As Task(Of String)
            Using linked As CancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(ct, o.Cts.Token)
                Dim failed As Exception = Nothing
                Try
                    Dim sent As Long = 0
                    Dim buf(Chunk - 1) As Byte
                    While sent < fs.Length
                        While sent - Interlocked.Read(o.Confirmed) >= Window
                            Await o.Changed.WaitAsync(linked.Token)
                        End While
                        Dim n As Integer = Await fs.ReadAsync(buf.AsMemory(0, CInt(Math.Min(buf.Length, fs.Length - sent))), linked.Token)
                        If n = 0 Then Throw New IOException("The file got shorter while it was being sent.")
                        Dim m(4 + n - 1) As Byte
                        BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(0, 4), x)
                        Buffer.BlockCopy(buf, 0, m, 4, n)
                        linked.Token.ThrowIfCancellationRequested()
                        Await _data(m)
                        sent += n
                        progress?.Invoke(Interlocked.Read(o.Confirmed))
                    End While
                    Return Await o.Done.Task.WaitAsync(linked.Token)
                Catch ex As Exception
                    failed = ex
                End Try
                If o.Done.Task.IsFaulted Then Throw o.Done.Task.Exception.InnerException
                Tell("fcancel", x)
                Throw failed
            End Using
        End Function

        Private Sub Tell(type As String, x As Integer, Optional err As String = Nothing, Optional name As String = Nothing)
            Dim m As JsonObject = Json.Msg(type)
            m("x") = x
            If err IsNot Nothing Then m("err") = err
            If name IsNot Nothing Then m("n") = name
            _json(m)
        End Sub

        ' ---------- receiving a file ----------

        Private Sub OpenIncoming(i As Incoming)
            Dim target As String = SafeTarget(i.Folder, i.Name)
            Directory.CreateDirectory(Path.GetDirectoryName(target))
            Dim free As Long = Long.MaxValue
            Try
                free = New DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))).AvailableFreeSpace
            Catch
                ' network folders have no drive letter
            End Try
            If i.Size < 0 OrElse i.Size > free Then Throw New IOException("Not enough free space.")
            i.PartPath = FreeName(target & PartSuffix)
            i.Stream = New FileStream(i.PartPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536)
        End Sub

        Public Sub OnData(m As Byte())
            If m.Length < 5 Then Return
            Dim x As Integer = BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(0, 4))
            Dim i As Incoming = Nothing
            If Not _in.TryGetValue(x, i) OrElse i.Stream Is Nothing Then Return
            Try
                Dim n As Integer = m.Length - 4
                If i.Received + n > i.Size Then Throw New IOException("More data than announced.")
                i.Stream.Write(m, 4, n)
                i.Received += n
                If i.Received - i.Reported >= 256 * 1024 Then
                    i.Reported = i.Received
                    Dim a As JsonObject = Json.Msg("fack")
                    a("x") = x : a("b") = i.Received
                    _json(a)
                End If
                i.Progress?.Invoke(i.Received)
                If i.Received = i.Size Then FinishIncoming(x, i)
            Catch ex As Exception
                CancelIncoming(x, ex.Message, True)
            End Try
        End Sub

        Private Sub FinishIncoming(x As Integer, i As Incoming)
            i.Stream.Dispose()
            Dim final As String = FreeName(SafeTarget(i.Folder, i.Name))
            File.Move(i.PartPath, final)
            Try
                File.SetLastWriteTimeUtc(final, DateTimeOffset.FromUnixTimeSeconds(i.Modified).UtcDateTime)
            Catch
            End Try
            _in.TryRemove(x, Nothing)
            Tell("fdone", x, name:=Path.GetFileName(final))
            i.Done.TrySetResult(final)
            If _serve Then RaiseEvent FileDone(final, True)
        End Sub

        Private Sub CancelIncoming(x As Integer, reason As String, tellOther As Boolean)
            Dim i As Incoming = Nothing
            If Not _in.TryRemove(x, i) Then Return
            Try
                i.Stream?.Dispose()
                If i.PartPath IsNot Nothing Then File.Delete(i.PartPath)
            Catch
            End Try
            If tellOther Then Tell("ferr", x, reason)
            If reason = "cancelled" Then i.Done.TrySetCanceled() Else i.Done.TrySetException(New IOException(reason))
        End Sub

        ' ---------- messages ----------

        Public Sub OnJson(m As JsonObject)
            Dim x As Integer = CInt(Json.Int(m, "x"))
            Dim o As Outgoing = Nothing
            Dim i As Incoming = Nothing
            Select Case Json.Str(m, "t")
                Case "ls", "mk"
                    If _serve Then Task.Run(Sub() Answer(m))
                Case "lsr"
                    Dim q As TaskCompletionSource(Of JsonObject) = Nothing
                    If _asks.TryGetValue(CInt(Json.Int(m, "r")), q) Then q.TrySetResult(m)
                Case "put"
                    If Not _serve OrElse _in.ContainsKey(x) Then Return
                    Dim folder As String = Json.Str(m, "path")
                    i = New Incoming With {.Folder = If(folder = "", DownloadsFolder(), folder), .Name = Json.Str(m, "n"), .Size = Json.Int(m, "s"), .Modified = Json.Int(m, "m")}
                    Try
                        OpenIncoming(i)
                        _in(x) = i
                        If i.Size = 0 Then FinishIncoming(x, i)
                    Catch ex As Exception
                        Tell("ferr", x, ex.Message)
                    End Try
                Case "get"
                    If _serve Then Task.Run(Function() ServeFileAsync(x, Json.Str(m, "path")))
                Case "gok"
                    If Not _in.TryGetValue(x, i) OrElse i.Stream IsNot Nothing Then Return
                    i.Size = Json.Int(m, "s") : i.Modified = Json.Int(m, "m")
                    Try
                        OpenIncoming(i)
                        If i.Size = 0 Then FinishIncoming(x, i)
                    Catch ex As Exception
                        CancelIncoming(x, ex.Message, True)
                    End Try
                Case "fack"
                    If _out.TryGetValue(x, o) Then
                        Interlocked.Exchange(o.Confirmed, Json.Int(m, "b"))
                        o.Changed.Release()
                    End If
                Case "fdone"
                    If _out.TryGetValue(x, o) Then o.Done.TrySetResult(Json.Str(m, "n"))
                Case "ferr"
                    If _out.TryGetValue(x, o) Then
                        o.Done.TrySetException(New IOException(Json.Str(m, "err")))
                        o.Cts.Cancel()
                    Else
                        CancelIncoming(x, Json.Str(m, "err"), False)
                    End If
                Case "fcancel"
                    CancelIncoming(x, "The copy was cancelled.", False)
            End Select
        End Sub

        Private Async Function ServeFileAsync(x As Integer, file As String) As Task
            Dim o As New Outgoing()
            If Not _out.TryAdd(x, o) Then Return
            Dim err As String = Nothing
            Try
                Using fs As New FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete, 65536, True)
                    Dim m As JsonObject = Json.Msg("gok")
                    m("x") = x : m("s") = fs.Length : m("m") = New DateTimeOffset(IO.File.GetLastWriteTimeUtc(file)).ToUnixTimeSeconds()
                    _json(m)
                    Await SendBodyAsync(x, o, fs, Nothing, CancellationToken.None)
                End Using
                RaiseEvent FileDone(file, False)
            Catch ex As Exception
                err = ex.Message
            End Try
            _out.TryRemove(x, Nothing)
            If err IsNot Nothing Then Tell("ferr", x, err)
        End Function

        Private Shared Function ItemOf(info As FileSystemInfo, name As String) As JsonObject
            Dim f As FileInfo = TryCast(info, FileInfo)
            Return New JsonObject From {{"n", name}, {"p", info.FullName}, {"d", f Is Nothing}, {"s", If(f Is Nothing, 0L, f.Length)},
                                        {"m", New DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds()}}
        End Function

        Private Sub Answer(m As JsonObject)
            Dim a As JsonObject = Json.Msg("lsr")
            a("r") = Json.Int(m, "r")
            Try
                Dim p As String = Json.Str(m, "path")
                If Json.Str(m, "t") = "mk" Then
                    Directory.CreateDirectory(SafeTarget(p, Json.Str(m, "n")))
                    _json(a)
                    Return
                End If
                Dim items As New JsonArray()
                Dim opt As New EnumerationOptions With {.IgnoreInaccessible = True, .AttributesToSkip = FileAttributes.System Or FileAttributes.Hidden}
                If p = "" Then
                    For Each sf In {Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                                    Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic}
                        Dim d As String = Environment.GetFolderPath(sf)
                        If d <> "" AndAlso Directory.Exists(d) Then items.Add(ItemOf(New DirectoryInfo(d), New DirectoryInfo(d).Name))
                    Next
                    Dim dl As New DirectoryInfo(DownloadsFolder())
                    If dl.Exists AndAlso dl.Name = "Downloads" Then items.Add(ItemOf(dl, dl.Name))
                    For Each dr As DriveInfo In DriveInfo.GetDrives()
                        If dr.IsReady Then items.Add(New JsonObject From {{"n", dr.Name}, {"p", dr.RootDirectory.FullName}, {"d", True}, {"s", 0L}, {"m", 0L}})
                    Next
                ElseIf Json.Bool(m, "tree") Then
                    opt.RecurseSubdirectories = True
                    opt.AttributesToSkip = opt.AttributesToSkip Or FileAttributes.ReparsePoint
                    For Each f As FileInfo In New DirectoryInfo(p).EnumerateFiles("*", opt)
                        items.Add(ItemOf(f, Path.GetRelativePath(p, f.FullName).Replace("\"c, "/"c)))
                        If items.Count > 10000 Then Throw New IOException("This folder has more than 10,000 files. Copy its subfolders one by one.")
                    Next
                Else
                    Dim dir As New DirectoryInfo(p)
                    For Each e As FileSystemInfo In dir.EnumerateFileSystemInfos("*", opt).OrderBy(Function(q) If(TypeOf q Is DirectoryInfo, 0, 1)).ThenBy(Function(q) q.Name, StringComparer.CurrentCultureIgnoreCase).Take(10000)
                        items.Add(ItemOf(e, e.Name))
                    Next
                    p = dir.FullName
                    a("up") = If(dir.Parent Is Nothing, "", dir.Parent.FullName)
                End If
                a("path") = p
                a("items") = items
            Catch ex As Exception
                a("err") = ex.Message
            End Try
            _json(a)
        End Sub

        ''' <summary>The line is gone: every copy stops and half-written files are removed.</summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            For Each x As Integer In _in.Keys.ToList()
                CancelIncoming(x, "The connection ended.", False)
            Next
            For Each o As Outgoing In _out.Values
                o.Done.TrySetException(New IOException("The connection ended."))
                o.Cts.Cancel()
            Next
            For Each q In _asks.Values
                q.TrySetException(New IOException("The connection ended."))
            Next
        End Sub
    End Class

End Namespace
