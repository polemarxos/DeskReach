Option Strict On
Imports System.Buffers.Binary
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SkiaSharp

Namespace DeskReach

    ''' <summary>One picture of a screen: 32-bit BGRA, no gaps between the rows.</summary>
    Public Class RawFrame
        Public Width As Integer
        Public Height As Integer
        Public Data As Byte() = Array.Empty(Of Byte)()

        Public Sub Resize(w As Integer, h As Integer)
            If w = Width AndAlso h = Height Then Return
            Width = w : Height = h
            ReDim Data(w * h * 4 - 1)
        End Sub
    End Class

    ''' <summary>
    ''' Sends only what changed on the screen. The picture is split in 64-pixel tiles; changed tiles go out at once as
    ''' JPEG with the current quality, and when they have been still for a moment they are sent again almost without
    ''' loss, so text ends up sharp.
    '''
    ''' When a good part of the screen moves (video, scrolling) and both PCs can, the changes go as one H.264 stream
    ''' instead. Each of its pictures comes with a map of the tiles it is for, so tiles that are already sharp stay sharp.
    ''' </summary>
    Public Class ScreenEncoder
        Public Const Tile As Integer = 64
        Private Const MaxTilesX As Integer = 8
        Private Const MaxTilesY As Integer = 4
        Private Const SharpQuality As Integer = 94
        Private Const SettleMs As Integer = 350
        Private Const RefineTilesPerFrame As Integer = 96

        Private _prev As Byte() = Array.Empty(Of Byte)()
        Private _w As Integer, _h As Integer, _cols As Integer, _rows As Integer
        Private _state As Byte()            ' 0 same, 1 send now, 2 make sharp
        Private _rough As Boolean()
        Private _changedAt As Long()
        Private _all As Boolean = True
        Private _nv12 As Nv12Picture
        Private _nv12Old As Boolean()       ' tiles where _nv12 is behind the screen
        Private _lastVideo As Long = Long.MinValue \ 2
        Private ReadOnly _maps As New Dictionary(Of Integer, Byte())
        Private Const VideoChunk As Integer = 48 * 1024

        ''' <summary>H.264 for moving parts; Nothing = JPEG only. The owner disposes it.</summary>
        Public Property Video As IVideoEncoder
        Public Property VideoBitrate As Integer = 8000000

        ''' <summary>H.264 was used in the last second.</summary>
        Public Function VideoActive(nowMs As Long) As Boolean
            Return Video IsNot Nothing AndAlso nowMs - _lastVideo < 1000
        End Function

        ''' <summary>The next picture is sent whole.</summary>
        Public Sub Reset()
            _all = True
        End Sub

        ''' <summary>Messages for the changes since the last call; empty when nothing changed.</summary>
        Public Function Encode(f As RawFrame, frameId As Integer, quality As Integer, nowMs As Long) As List(Of Byte())
            If f.Width <> _w OrElse f.Height <> _h Then
                _w = f.Width : _h = f.Height
                _cols = (_w + Tile - 1) \ Tile : _rows = (_h + Tile - 1) \ Tile
                ReDim _prev(f.Data.Length - 1)
                ReDim _state(_cols * _rows - 1) : ReDim _rough(_cols * _rows - 1) : ReDim _changedAt(_cols * _rows - 1)
                ReDim _nv12Old(_cols * _rows - 1)
                Array.Fill(_nv12Old, True)
                _nv12 = Nothing
                _all = True
            End If
            Dim everything As Boolean = _all
            _all = False
            Parallel.For(0, _rows, Sub(ty) CompareRow(f.Data, ty, everything, quality, nowMs))

            Dim moving As Integer = 0
            For i As Integer = 0 To _state.Length - 1
                If _state(i) = 1 Then
                    moving += 1
                    _nv12Old(i) = True
                End If
            Next
            Dim result As New List(Of Byte())
            ' small changes (typing, a blinking cursor) are quicker and sharper as JPEG
            Dim enough As Integer = Math.Max(3, _state.Length \ If(nowMs - _lastVideo < 500, 50, 14))
            If Video IsNot Nothing AndAlso moving >= enough AndAlso Video.Width = _w AndAlso Video.Height = _h Then EncodeVideo(f, frameId, nowMs, result)

            Dim budget As Integer = RefineTilesPerFrame
            For i As Integer = 0 To _state.Length - 1
                If _state(i) = 2 Then
                    If budget > 0 Then
                        budget -= 1
                        _rough(i) = False
                    Else
                        _state(i) = 0
                    End If
                End If
            Next

            Dim rects As New List(Of (X As Integer, Y As Integer, W As Integer, H As Integer, Sharp As Boolean))
            For ty As Integer = 0 To _rows - 1
                For tx As Integer = 0 To _cols - 1
                    Dim s As Byte = _state(ty * _cols + tx)
                    If s = 0 Then Continue For
                    Dim nx As Integer = 1
                    While nx < MaxTilesX AndAlso tx + nx < _cols AndAlso _state(ty * _cols + tx + nx) = s
                        nx += 1
                    End While
                    Dim ny As Integer = 1
                    While ny < MaxTilesY AndAlso ty + ny < _rows AndAlso RowIs(ty + ny, tx, nx, s)
                        ny += 1
                    End While
                    For yy As Integer = ty To ty + ny - 1
                        For xx As Integer = tx To tx + nx - 1
                            _state(yy * _cols + xx) = 0
                        Next
                    Next
                    Dim px As Integer = tx * Tile, py As Integer = ty * Tile
                    rects.Add((px, py, Math.Min(nx * Tile, _w - px), Math.Min(ny * Tile, _h - py), s = 2))
                Next
            Next
            If rects.Count = 0 Then
                If result.Count > 0 Then result(result.Count - 1)(4) = 1
                Return result
            End If

            Dim out(rects.Count - 1)() As Byte
            Dim pin As GCHandle = GCHandle.Alloc(_prev, GCHandleType.Pinned)
            Try
                Dim basePtr As IntPtr = pin.AddrOfPinnedObject()
                Parallel.For(0, rects.Count,
                    Sub(i)
                        Dim r = rects(i)
                        Dim info As New SKImageInfo(r.W, r.H, SKColorType.Bgra8888, SKAlphaType.Opaque)
                        Using pm As New SKPixmap(info, basePtr + (r.Y * _w + r.X) * 4, _w * 4)
                            Dim sharp As Boolean = r.Sharp OrElse quality >= SharpQuality
                            Dim opt As New SKJpegEncoderOptions(If(r.Sharp, SharpQuality, quality),
                                                                If(sharp, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderDownsample.Downsample420), SKJpegEncoderAlphaOption.Ignore)
                            Using d As SKData = pm.Encode(opt)
                                Dim jpg As Byte() = d.ToArray()
                                Dim m(16 + jpg.Length - 1) As Byte
                                BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(0, 4), frameId)
                                m(4) = CByte(If(i = rects.Count - 1, 1, 0))
                                m(5) = CByte(If(r.Sharp, 1, 0))
                                Dim v As Integer() = {_w, _h, r.X, r.Y}
                                For k As Integer = 0 To 3
                                    BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(6 + k * 2, 2), CUShort(v(k)))
                                Next
                                Buffer.BlockCopy(jpg, 0, m, 16, jpg.Length)
                                out(i) = m
                            End Using
                        End Using
                    End Sub)
            Finally
                pin.Free()
            End Try
            result.AddRange(out)
            Return result
        End Function

        ''' <summary>One H.264 picture of everything that changed; its tiles count as rough until they are sent sharp.</summary>
        Private Sub EncodeVideo(f As RawFrame, frameId As Integer, nowMs As Long, result As List(Of Byte()))
            If _nv12 Is Nothing Then _nv12 = New Nv12Picture(_w, _h)
            Parallel.For(0, _rows, Sub(ty)
                                       For tx As Integer = 0 To _cols - 1
                                           Dim i As Integer = ty * _cols + tx
                                           If Not _nv12Old(i) Then Continue For
                                           _nv12.FromBgra(f, tx * Tile, ty * Tile, Tile, Tile)
                                           _nv12Old(i) = False
                                       Next
                                   End Sub)
            Dim map((_state.Length + 7) \ 8 - 1) As Byte
            For i As Integer = 0 To _state.Length - 1
                If _state(i) = 1 Then map(i >> 3) = CByte(map(i >> 3) Or (1 << (i And 7)))
            Next
            Dim done As List(Of (FrameId As Integer, Data As Byte()))
            Try
                done = Video.Encode(_nv12, frameId, VideoBitrate)
            Catch ex As Exception
                Log.Write("H.264 encoding failed, going on with JPEG", ex)
                Video = Nothing
                Return              ' the tiles are still marked: they go out as JPEG now
            End Try
            _lastVideo = nowMs
            _maps(frameId) = map
            For i As Integer = 0 To _state.Length - 1
                If _state(i) <> 1 Then Continue For
                _state(i) = 0
                _rough(i) = True
            Next
            For Each p In done
                Dim m As Byte() = Nothing
                If Not _maps.Remove(p.FrameId, m) Then Continue For
                Dim body(4 + m.Length + p.Data.Length - 1) As Byte
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), p.FrameId)
                m.CopyTo(body, 4)
                p.Data.CopyTo(body, 4 + m.Length)
                Dim count As Integer = (body.Length + VideoChunk - 1) \ VideoChunk
                For c As Integer = 0 To count - 1
                    Dim n As Integer = Math.Min(VideoChunk, body.Length - c * VideoChunk)
                    Dim msg(16 + n - 1) As Byte
                    BinaryPrimitives.WriteInt32LittleEndian(msg.AsSpan(0, 4), frameId)
                    msg(5) = 2
                    Dim v As Integer() = {_w, _h, c, count}
                    For k As Integer = 0 To 3
                        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(6 + k * 2, 2), CUShort(v(k)))
                    Next
                    Buffer.BlockCopy(body, c * VideoChunk, msg, 16, n)
                    result.Add(msg)
                Next
            Next
            ' frames an encoder never gave back
            If _maps.Count > 30 Then _maps.Clear()
        End Sub

        ''' <summary>True while some part of the screen still waits to be sent sharp.</summary>
        Public ReadOnly Property HasRoughTiles As Boolean
            Get
                Return _rough IsNot Nothing AndAlso Array.IndexOf(_rough, True) >= 0
            End Get
        End Property

        Private Function RowIs(ty As Integer, tx As Integer, nx As Integer, s As Byte) As Boolean
            For i As Integer = 0 To nx - 1
                If _state(ty * _cols + tx + i) <> s Then Return False
            Next
            Return True
        End Function

        Private Sub CompareRow(cur As Byte(), ty As Integer, everything As Boolean, quality As Integer, nowMs As Long)
            Dim y0 As Integer = ty * Tile, y1 As Integer = Math.Min(_h, y0 + Tile)
            For tx As Integer = 0 To _cols - 1
                Dim i As Integer = ty * _cols + tx
                Dim x0 As Integer = tx * Tile
                Dim bytes As Integer = Math.Min(Tile, _w - x0) * 4
                Dim changed As Boolean = everything
                Dim y As Integer = y0
                While Not changed AndAlso y < y1
                    Dim o As Integer = (y * _w + x0) * 4
                    changed = Not cur.AsSpan(o, bytes).SequenceEqual(_prev.AsSpan(o, bytes))
                    y += 1
                End While
                If changed Then
                    For yy As Integer = y0 To y1 - 1
                        Dim o As Integer = (yy * _w + x0) * 4
                        Buffer.BlockCopy(cur, o, _prev, o, bytes)
                    Next
                    _state(i) = 1
                    _rough(i) = quality < SharpQuality
                    _changedAt(i) = nowMs
                ElseIf _rough(i) AndAlso nowMs - _changedAt(i) >= SettleMs Then
                    _state(i) = 2
                Else
                    _state(i) = 0
                End If
            Next
        End Sub
    End Class

    ''' <summary>Rebuilds the other PC's screen from the messages.</summary>
    Public Class ScreenDecoder
        Public ReadOnly Property Frame As New RawFrame()
        ''' <summary>Lock while reading Frame.</summary>
        Public ReadOnly Property Gate As New Object()
        ''' <summary>Nothing = this PC can't show H.264.</summary>
        Public Property Video As IVideoDecoder
        Private _tileFrame As Integer() = Array.Empty(Of Integer)()       ' newest picture each tile came from
        Private ReadOnly _chunks As New IO.MemoryStream()
        Private _nextChunk As Integer
        Private Const MaxVideoPicture As Integer = 16 * 1024 * 1024

        Private ReadOnly _videoGate As New Object()

        ''' <summary>Any thread, when the connection has ended.</summary>
        Public Sub CloseVideo()
            SyncLock _videoGate
                Video?.Dispose()
                Video = Nothing
            End SyncLock
        End Sub

        Private Sub SizeTo(w As Integer, h As Integer, ByRef u As Update)
            If w = Frame.Width AndAlso h = Frame.Height Then Return
            Frame.Resize(w, h)
            ReDim _tileFrame(((w + ScreenEncoder.Tile - 1) \ ScreenEncoder.Tile) * ((h + ScreenEncoder.Tile - 1) \ ScreenEncoder.Tile) - 1)
            u.SizeChanged = True
        End Sub

        ''' <summary>A piece of an H.264 picture; the last piece decodes it.</summary>
        Private Sub ApplyVideo(m As Byte(), w As Integer, h As Integer, ByRef u As Update)
            Dim index As Integer = u.X, count As Integer = u.Y
            u.X = 0 : u.Y = 0
            If index = 0 Then
                _chunks.SetLength(0)
                _nextChunk = 0
            End If
            If index <> _nextChunk OrElse _chunks.Length + m.Length > MaxVideoPicture Then Throw New IO.InvalidDataException("Bad video message")
            _nextChunk += 1
            _chunks.Write(m, 16, m.Length - 16)
            If index < count - 1 OrElse Video Is Nothing Then Return
            Dim all As Byte() = _chunks.ToArray()
            Dim cols As Integer = (w + ScreenEncoder.Tile - 1) \ ScreenEncoder.Tile, rows As Integer = (h + ScreenEncoder.Tile - 1) \ ScreenEncoder.Tile
            Dim mapLen As Integer = (cols * rows + 7) \ 8
            If all.Length <= 4 + mapLen Then Throw New IO.InvalidDataException("Bad video message")
            Dim id As Integer = BinaryPrimitives.ReadInt32LittleEndian(all.AsSpan(0, 4))
            _maps(id) = all.AsSpan(4, mapLen).ToArray()
            Dim got As List(Of (FrameId As Integer, Picture As Nv12Picture))
            Try
                SyncLock _videoGate
                    If Video Is Nothing Then Return
                    got = Video.Decode(all.AsSpan(4 + mapLen).ToArray(), id)
                End SyncLock
            Catch ex As Exception
                CloseVideo()
                Throw New VideoFailedException(ex)
            End Try
            Dim left As Integer = Integer.MaxValue, top As Integer = Integer.MaxValue, right As Integer = 0, bottom As Integer = 0
            SyncLock Gate
                SizeTo(w, h, u)
                For Each g In got
                    Dim map As Byte() = Nothing
                    If Not _maps.Remove(g.FrameId, map) OrElse map.Length <> mapLen OrElse g.Picture.Width < w OrElse g.Picture.Height < h Then Continue For
                    Dim todo As New List(Of Integer)
                    For i As Integer = 0 To cols * rows - 1
                        ' a decoder that lags must not put an old picture over a newer sharp tile
                        If (map(i >> 3) And (1 << (i And 7))) = 0 OrElse _tileFrame(i) > g.FrameId Then Continue For
                        _tileFrame(i) = g.FrameId
                        todo.Add(i)
                        left = Math.Min(left, i Mod cols) : right = Math.Max(right, i Mod cols + 1)
                        top = Math.Min(top, i \ cols) : bottom = Math.Max(bottom, i \ cols + 1)
                    Next
                    Parallel.For(0, todo.Count, Sub(n) g.Picture.ToBgra(Frame, (todo(n) Mod cols) * ScreenEncoder.Tile, (todo(n) \ cols) * ScreenEncoder.Tile, ScreenEncoder.Tile, ScreenEncoder.Tile))
                Next
            End SyncLock
            If _maps.Count > 30 Then _maps.Clear()
            If right = 0 Then Return
            u.X = left * ScreenEncoder.Tile : u.Y = top * ScreenEncoder.Tile
            u.W = Math.Min(w, right * ScreenEncoder.Tile) - u.X : u.H = Math.Min(h, bottom * ScreenEncoder.Tile) - u.Y
        End Sub
        Private ReadOnly _maps As New Dictionary(Of Integer, Byte())

        Public Structure Update
            Public FrameId As Integer
            Public IsLast As Boolean
            Public SizeChanged As Boolean
            Public X As Integer, Y As Integer, W As Integer, H As Integer
        End Structure

        Public Function Apply(m As Byte()) As Update
            If m.Length < 20 Then Throw New IO.InvalidDataException("Bad screen message")
            Dim u As New Update With {.FrameId = BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(0, 4)), .IsLast = m(4) = 1}
            Dim sw As Integer = BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(6, 2)), sh As Integer = BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(8, 2))
            u.X = BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(10, 2)) : u.Y = BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(12, 2))
            If sw < 1 OrElse sh < 1 OrElse sw > 16384 OrElse sh > 16384 Then Throw New IO.InvalidDataException("Bad screen size")
            If m(5) = 2 Then
                ApplyVideo(m, sw, sh, u)
                Return u
            End If
            Using d As SKData = SKData.CreateCopy(m.AsSpan(16).ToArray()), codec As SKCodec = SKCodec.Create(d)
                If codec Is Nothing Then Throw New IO.InvalidDataException("Bad screen picture")
                u.W = codec.Info.Width : u.H = codec.Info.Height
                If u.X + u.W > sw OrElse u.Y + u.H > sh Then Throw New IO.InvalidDataException("Screen picture outside the screen")
                SyncLock Gate
                    SizeTo(sw, sh, u)
                    Dim cols As Integer = (sw + ScreenEncoder.Tile - 1) \ ScreenEncoder.Tile
                    For ty As Integer = u.Y \ ScreenEncoder.Tile To (u.Y + u.H - 1) \ ScreenEncoder.Tile
                        For tx As Integer = u.X \ ScreenEncoder.Tile To (u.X + u.W - 1) \ ScreenEncoder.Tile
                            _tileFrame(ty * cols + tx) = u.FrameId
                        Next
                    Next
                    Dim pin As GCHandle = GCHandle.Alloc(Frame.Data, GCHandleType.Pinned)
                    Try
                        Dim info As New SKImageInfo(u.W, u.H, SKColorType.Bgra8888, SKAlphaType.Opaque)
                        If codec.GetPixels(info, pin.AddrOfPinnedObject() + (u.Y * sw + u.X) * 4, sw * 4, SKCodecOptions.Default) <> SKCodecResult.Success Then
                            Throw New IO.InvalidDataException("Screen picture could not be read")
                        End If
                    Finally
                        pin.Free()
                    End Try
                End SyncLock
            End Using
            Return u
        End Function
    End Class

    ''' <summary>Picks the picture quality from how long the other side takes to confirm each picture.</summary>
    Public Class QualityControl
        Private _q As Double = 62
        Private _delay As Double
        ''' <summary>0 automatic, 1 sharper, 2 faster.</summary>
        Public Property Mode As Integer

        Public ReadOnly Property Quality As Integer
            Get
                Select Case Mode
                    Case 1 : Return CInt(Math.Max(75, _q))
                    Case 2 : Return CInt(Math.Min(42, _q))
                    Case Else : Return CInt(_q)
                End Select
            End Get
        End Property

        Private _rate As Double = 8000000

        ''' <summary>H.264 bits per second for a screen of this many pixels.</summary>
        Public Function Bitrate(pixels As Long) As Integer
            Dim top As Double = Math.Max(6000000, Math.Min(40000000, 20000000.0 * pixels / 2073600))
            Dim r As Double = Math.Min(top, _rate)
            If Mode = 1 Then r = Math.Max(r, top / 2)
            If Mode = 2 Then r = Math.Min(r, 3000000)
            Return CInt(r)
        End Function

        Public ReadOnly Property DelayMs As Integer
            Get
                Return CInt(_delay)
            End Get
        End Property

        Public Sub Confirmed(ms As Long)
            _delay = If(_delay = 0, ms, _delay * 0.8 + ms * 0.2)
            If ms > 260 Then
                _q = Math.Max(28, _q - 5)
                _rate = Math.Max(700000, _rate * 0.85)
            ElseIf ms < 130 Then
                _q = Math.Min(82, _q + 1.5)
                _rate = Math.Min(40000000, _rate * 1.05)
            End If
        End Sub
    End Class

End Namespace
