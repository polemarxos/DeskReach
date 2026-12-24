Option Strict On
Imports System.Buffers.Binary
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks

Namespace DeskReach

    Public Class ClipItem
        ''' <summary>Relative, with "\" between folders.</summary>
        Public Property Name As String = ""
        Public Property IsFolder As Boolean
        Public Property Size As Long
        Public Property Modified As DateTime
        ''' <summary>Only on the PC where it was copied; never sent.</summary>
        Public Property LocalPath As String = ""
    End Class

    ''' <summary>Files that were copied on one PC and can be pasted on the other.</summary>
    Public Class ClipOffer
        Public Property Id As Integer
        Public Property Items As New List(Of ClipItem)
    End Class

    ''' <summary>
    ''' Copy and paste of files between two PCs, the same on both sides. A copy sends only the list of names ("cfiles").
    ''' The contents are asked for ("cread") one file at a time, when somebody pastes. Only files of the last copies can be
    ''' asked for, by number, never by path. Contents use the file lane, with negative numbers so FileAgent leaves them alone.
    ''' </summary>
    Public Class ClipFiles
        Implements IDisposable

        Public Const MaxItems As Integer = 10000
        Private Const MaxList As Integer = 3 * 1024 * 1024
        Private Const MaxName As Integer = 259              ' what Windows has room for in a copied list
        Private Const Chunk As Integer = 60 * 1024
        Private Const Window As Long = 2 * 1024 * 1024
        Private Const KeptOffers As Integer = 3
        Private Const MaxTransfers As Integer = 16

        Private Class Outgoing
            Public Confirmed As Long
            Public ReadOnly Changed As New SemaphoreSlim(0)
            Public ReadOnly Cts As New CancellationTokenSource()
        End Class

        Private ReadOnly _json As Action(Of JsonObject)
        Private ReadOnly _data As Func(Of Byte(), Task)
        Private ReadOnly _offers As New List(Of ClipOffer)
        Private ReadOnly _out As New ConcurrentDictionary(Of Integer, Outgoing)
        Private ReadOnly _in As New ConcurrentDictionary(Of Integer, ClipReader)
        Private ReadOnly _idle As Timer
        Private _nextOffer As Integer
        Private _nextRead As Integer
        Private _copies As Integer
        Private _closed As Boolean

        ''' <summary>The other person copied files (on a network thread).</summary>
        Public Event Offered(offer As ClipOffer)
        ''' <summary>A copy that can't be offered, in words for the person.</summary>
        Public Event Problem(text As String)

        Public Sub New(sendJson As Action(Of JsonObject), sendData As Func(Of Byte(), Task))
            _json = sendJson : _data = sendData
            _idle = New Timer(Sub() StopIdle(), Nothing, 15000, 15000)
        End Sub

        ' ---------- the PC where something was copied ----------

        ''' <summary>Tells the other PC what was copied here. Looks through folders in the background.</summary>
        Public Function OfferAsync(paths As IReadOnlyList(Of String)) As Task
            Dim turn As Integer = Interlocked.Increment(_copies)
            Return Task.Run(
                Sub()
                    Try
                        Dim o As ClipOffer = Collect(paths, Function() _closed OrElse Volatile.Read(_copies) <> turn)
                        If o Is Nothing OrElse o.Items.Count = 0 Then Return
                        Dim items As New JsonArray()
                        For Each i As ClipItem In o.Items
                            items.Add(New JsonObject From {{"n", i.Name}, {"d", i.IsFolder}, {"s", i.Size}, {"m", New DateTimeOffset(i.Modified).ToUnixTimeSeconds()}})
                        Next
                        Dim m As JsonObject = Json.Msg("cfiles")
                        o.Id = Interlocked.Increment(_nextOffer)
                        m("o") = o.Id
                        m("items") = items
                        If Encoding.UTF8.GetByteCount(m.ToJsonString()) > MaxList Then Throw New IOException(TooMany())
                        SyncLock _offers
                            If _closed OrElse Volatile.Read(_copies) <> turn Then Return
                            _offers.Add(o)
                            If _offers.Count > KeptOffers Then _offers.RemoveAt(0)
                        End SyncLock
                        _json(m)
                    Catch ex As Exception
                        If Not _closed Then RaiseEvent Problem(ex.Message)
                    End Try
                End Sub)
        End Function

        Private Shared Function TooMany() As String
            Return L("Too many files to copy and paste at once. Use Files, or zip them first.", "Πάρα πολλά αρχεία για αντιγραφή και επικόλληση μαζί. Χρησιμοποίησε τα Αρχεία ή κάνε τα zip.")
        End Function

        Private Shared Function Collect(paths As IReadOnlyList(Of String), old As Func(Of Boolean)) As ClipOffer
            Dim o As New ClipOffer()
            Dim opt As New EnumerationOptions With {.IgnoreInaccessible = True, .RecurseSubdirectories = True, .AttributesToSkip = FileAttributes.System Or FileAttributes.ReparsePoint}
            Dim add As Action(Of FileSystemInfo, String) =
                Sub(e, name)
                    If name.Length > MaxName Then Throw New IOException(L("A name in this folder is too long to copy and paste: ", "Ένα όνομα στον φάκελο είναι πολύ μεγάλο για αντιγραφή και επικόλληση: ") & e.Name)
                    If o.Items.Count >= MaxItems Then Throw New IOException(TooMany())
                    Dim f As FileInfo = TryCast(e, FileInfo)
                    o.Items.Add(New ClipItem With {.Name = name, .IsFolder = f Is Nothing, .Size = If(f Is Nothing, 0, f.Length), .Modified = e.LastWriteTimeUtc, .LocalPath = e.FullName})
                End Sub
            For Each p As String In paths
                Dim full As String = Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))
                Dim name As String = Path.GetFileName(full)
                If name = "" Then Throw New IOException(L("A whole drive can't be copied and pasted.", "Ένας ολόκληρος δίσκος δεν αντιγράφεται με επικόλληση."))
                If File.Exists(full) Then
                    add(New FileInfo(full), name)
                ElseIf Directory.Exists(full) Then
                    Dim d As New DirectoryInfo(full)
                    add(d, name)
                    For Each e As FileSystemInfo In d.EnumerateFileSystemInfos("*", opt)      ' a folder comes before what is in it
                        If old() Then Return Nothing
                        add(e, name & "\" & Path.GetRelativePath(full, e.FullName).Replace("/"c, "\"c))
                    Next
                End If
            Next
            Return o
        End Function

        Private Async Function ServeAsync(x As Integer, offer As Integer, index As Long, start As Long) As Task
            Dim o As New Outgoing()
            If x >= 0 OrElse _closed OrElse _out.Count >= MaxTransfers OrElse Not _out.TryAdd(x, o) Then Return
            Try
                Dim item As ClipItem = Nothing
                SyncLock _offers
                    Dim f As ClipOffer = _offers.Find(Function(q) q.Id = offer)
                    If f IsNot Nothing AndAlso index >= 0 AndAlso index < f.Items.Count Then item = f.Items(CInt(index))
                End SyncLock
                If item Is Nothing OrElse item.IsFolder Then Throw New IOException("These files are not offered any more.")
                Using fs As New FileStream(item.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete, 65536, True)
                    Dim size As Long = fs.Length
                    If start < 0 OrElse start > size Then Throw New IOException("Bad position.")
                    fs.Position = start
                    Dim m As JsonObject = Json.Msg("cok")
                    m("x") = x : m("s") = size
                    _json(m)
                    Dim sent As Long = 0, buf(Chunk - 1) As Byte
                    While start + sent < size
                        While sent - Interlocked.Read(o.Confirmed) >= Window
                            Await o.Changed.WaitAsync(o.Cts.Token)
                        End While
                        Dim n As Integer = Await fs.ReadAsync(buf.AsMemory(0, CInt(Math.Min(buf.Length, size - start - sent))), o.Cts.Token)
                        If n = 0 Then Throw New IOException("The file got shorter while it was being sent.")
                        Dim d(4 + n - 1) As Byte
                        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(0, 4), x)
                        Buffer.BlockCopy(buf, 0, d, 4, n)
                        o.Cts.Token.ThrowIfCancellationRequested()
                        Await _data(d)
                        sent += n
                    End While
                End Using
            Catch ex As OperationCanceledException
            Catch ex As Exception
                Dim m As JsonObject = Json.Msg("cerr")
                m("x") = x : m("err") = ex.Message
                If Not _closed Then _json(m)
            Finally
                _out.TryRemove(x, Nothing)
            End Try
        End Function

        ' ---------- the PC where it is pasted ----------

        ''' <summary>The contents of one file of an offer. Nothing is asked for before the first Read.</summary>
        Public Function OpenRead(offer As ClipOffer, index As Integer) As ClipReader
            Return New ClipReader(Me, offer.Id, index)
        End Function

        Friend Function Begin(r As ClipReader, offer As Integer, index As Integer, start As Long) As Integer
            Dim x As Integer = Interlocked.Decrement(_nextRead)
            _in(x) = r
            If _closed Then
                _in.TryRemove(x, Nothing)
                Throw New IOException("The connection ended.")
            End If
            Dim m As JsonObject = Json.Msg("cread")
            m("x") = x : m("o") = offer : m("i") = index : m("b") = start
            _json(m)
            Return x
        End Function

        Friend Sub Confirm(x As Integer, bytes As Long)
            Dim m As JsonObject = Json.Msg("cack")
            m("x") = x : m("b") = bytes
            _json(m)
        End Sub

        ''' <summary>This side needs no more of it.</summary>
        Friend Sub Finish(x As Integer, tell As Boolean)
            If Not _in.TryRemove(x, Nothing) OrElse Not tell OrElse _closed Then Return
            Dim m As JsonObject = Json.Msg("cstop")
            m("x") = x
            _json(m)
        End Sub

        ''' <summary>A cancelled paste just stops reading, so what nobody reads for a minute is stopped. Reading on starts it again.</summary>
        Private Sub StopIdle()
            For Each r As ClipReader In _in.Values
                r.StopIfIdle()
            Next
        End Sub

        Private Shared Function ReadOffer(m As JsonObject) As ClipOffer
            Dim arr As JsonArray = TryCast(m("items"), JsonArray)
            If arr Is Nothing OrElse arr.Count = 0 OrElse arr.Count > MaxItems Then Return Nothing
            Dim o As New ClipOffer With {.Id = CInt(Math.Max(0, Math.Min(Integer.MaxValue, Json.Int(m, "o"))))}
            For Each n As JsonNode In arr
                Dim e As JsonObject = TryCast(n, JsonObject)
                If e Is Nothing Then Return Nothing
                Dim name As String = Json.Str(e, "n")
                If Not GoodName(name) Then Return Nothing
                o.Items.Add(New ClipItem With {.Name = name, .IsFolder = Json.Bool(e, "d"), .Size = Math.Max(0, Json.Int(e, "s")),
                                               .Modified = DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, Math.Min(253402300799L, Json.Int(e, "m")))).UtcDateTime})
            Next
            Return o
        End Function

        ''' <summary>A relative name that stays inside the folder where it is pasted.</summary>
        Public Shared Function GoodName(name As String) As Boolean
            If name = "" OrElse name.Length > MaxName Then Return False
            For Each p As String In name.Split("\"c)
                If p.Trim() = "" OrElse p.EndsWith("."c) OrElse p.EndsWith(" "c) Then Return False       ' also "." and ".."
                For Each c As Char In p
                    If c < " "c OrElse "/:*?""<>|".Contains(c) Then Return False
                Next
            Next
            Return True
        End Function

        ' ---------- messages ----------

        ''' <summary>True when the message belongs to copy and paste of files.</summary>
        Public Function OnJson(m As JsonObject) As Boolean
            Dim x As Integer = CInt(Math.Max(Integer.MinValue, Math.Min(Integer.MaxValue, Json.Int(m, "x"))))
            Dim o As Outgoing = Nothing
            Dim r As ClipReader = Nothing
            Select Case Json.Str(m, "t")
                Case "cfiles"
                    Dim offer As ClipOffer = ReadOffer(m)
                    If offer IsNot Nothing AndAlso Not _closed Then RaiseEvent Offered(offer)
                Case "cread"
                    Dim id As Integer = CInt(Math.Max(0, Math.Min(Integer.MaxValue, Json.Int(m, "o"))))
                    Task.Run(Function() ServeAsync(x, id, Json.Int(m, "i"), Json.Int(m, "b")))
                Case "cack"
                    If _out.TryGetValue(x, o) Then
                        Interlocked.Exchange(o.Confirmed, Json.Int(m, "b"))
                        o.Changed.Release()
                    End If
                Case "cstop"
                    If _out.TryGetValue(x, o) Then o.Cts.Cancel()
                Case "cok"
                    If _in.TryGetValue(x, r) Then r.Started(x, Json.Int(m, "s"))
                Case "cerr"
                    If _in.TryGetValue(x, r) Then r.Failed(x, Json.Str(m, "err"))
                Case Else
                    Return False
            End Select
            Return True
        End Function

        ''' <summary>True when the data belongs to copy and paste of files.</summary>
        Public Function OnData(d As Byte()) As Boolean
            If d.Length < 4 Then Return False
            Dim x As Integer = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0, 4))
            If x >= 0 Then Return False
            Dim r As ClipReader = Nothing
            If _in.TryGetValue(x, r) Then r.Arrived(x, d)
            Return True
        End Function

        ''' <summary>The line is gone: a paste that is under way fails at once.</summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            _closed = True
            _idle.Dispose()
            SyncLock _offers
                _offers.Clear()
            End SyncLock
            For Each o As Outgoing In _out.Values
                o.Cts.Cancel()
            Next
            For Each p In _in
                p.Value.Failed(p.Key, "The connection ended.")
            Next
        End Sub

        Friend ReadOnly Property Limit As Long
            Get
                Return Window * 2
            End Get
        End Property
    End Class

    ''' <summary>Reads one file of the other PC. Read waits for the line; it can jump and it can go on after a long pause.</summary>
    Public Class ClipReader
        Private ReadOnly _owner As ClipFiles
        Private ReadOnly _offer As Integer
        Private ReadOnly _index As Integer
        Private ReadOnly _gate As New Object()
        Private ReadOnly _queue As New Queue(Of Byte())
        Private _x As Integer                       ' 0 = nothing under way
        Private _taken As Integer                   ' of the first block in the queue
        Private _waiting As Long                    ' bytes in the queue
        Private _next As Long                       ' position of the next byte in the queue
        Private _used As Long, _told As Long        ' of this transfer
        Private _size As Long = -1
        Private _error As String
        Private _reading As Boolean
        Private _lastRead As Long
        Public Property Position As Long

        Friend Sub New(owner As ClipFiles, offer As Integer, index As Integer)
            _owner = owner : _offer = offer : _index = index
        End Sub

        ''' <summary>Fills the buffer; less only at the end of the file.</summary>
        Public Function Read(buffer As Byte(), offset As Integer, count As Integer) As Integer
            SyncLock _gate
                Dim got As Integer = 0
                _reading = True
                Try
                    While got < count
                        If _x <> 0 AndAlso _next <> Position Then Halt(True)
                        If _size >= 0 AndAlso Position >= _size Then Exit While
                        If _x = 0 Then
                            _error = Nothing
                            _used = 0 : _told = 0 : _next = Position
                            _x = _owner.Begin(Me, _offer, _index, Position)
                        End If
                        If _queue.Count > 0 Then
                            Dim b As Byte() = _queue.Peek()
                            Dim n As Integer = Math.Min(count - got, b.Length - 4 - _taken)
                            System.Buffer.BlockCopy(b, 4 + _taken, buffer, offset + got, n)
                            got += n : _taken += n : _waiting -= n : _used += n
                            Position += n : _next += n
                            If _taken = b.Length - 4 Then _queue.Dequeue() : _taken = 0
                            If _size >= 0 AndAlso Position >= _size Then
                                Halt(False)
                            ElseIf _used - _told >= 256 * 1024 Then
                                _told = _used
                                _owner.Confirm(_x, _used)
                            End If
                        ElseIf _error IsNot Nothing Then
                            Dim e As String = _error
                            Halt(False)
                            Throw New IOException(e)
                        ElseIf Not Monitor.Wait(_gate, 60000) AndAlso _queue.Count = 0 Then
                            Halt(True)
                            Throw New IOException("The other PC does not answer.")
                        End If
                    End While
                    If _x <> 0 AndAlso _size >= 0 AndAlso Position >= _size Then Halt(False)
                Finally
                    _reading = False
                    _lastRead = Environment.TickCount64
                End Try
                Return got
            End SyncLock
        End Function

        Private Sub Halt(tell As Boolean)
            If _x <> 0 Then _owner.Finish(_x, tell)
            _x = 0 : _queue.Clear() : _taken = 0 : _waiting = 0
        End Sub

        Friend Sub StopIfIdle()
            SyncLock _gate
                If _x <> 0 AndAlso Not _reading AndAlso Environment.TickCount64 - _lastRead > 60000 Then Halt(True)
            End SyncLock
        End Sub

        Friend Sub Started(x As Integer, size As Long)
            SyncLock _gate
                If x <> _x Then Return
                _size = Math.Max(0, size)
                Monitor.PulseAll(_gate)
            End SyncLock
        End Sub

        Friend Sub Arrived(x As Integer, d As Byte())
            SyncLock _gate
                If x <> _x OrElse d.Length = 4 OrElse _error IsNot Nothing Then Return
                If _waiting + d.Length > _owner.Limit OrElse _size < 0 OrElse _next + _waiting + d.Length - 4 > _size Then
                    _error = "More data than announced."
                Else
                    _queue.Enqueue(d)
                    _waiting += d.Length - 4
                End If
                Monitor.PulseAll(_gate)
            End SyncLock
        End Sub

        Friend Sub Failed(x As Integer, reason As String)
            SyncLock _gate
                If x <> _x Then Return
                _error = If(reason = "", "Error", reason)
                Monitor.PulseAll(_gate)
            End SyncLock
        End Sub
    End Class

End Namespace
