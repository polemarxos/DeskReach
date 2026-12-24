Option Strict On
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Threading
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>
    ''' The real screens, mouse and keyboard. In the admin-support helper (which runs as the system) it follows Windows to
    ''' the separate desktop of administrator questions and of the lock screen; in the normal app those can't be reached.
    ''' </summary>
    Public Class WindowsScreenSource
        Implements IScreenSource, IDisposable

        Private ReadOnly _follow As Boolean
        Private ReadOnly _queue As New BlockingCollection(Of (Screen As ScreenInfo, Data As Byte()))
        Private _dib As DibSurface
        Private _shown As IntPtr
        Private _busy As Boolean
        <ThreadStatic> Private Shared _desk As String
        <ThreadStatic> Private Shared _deskHandle As IntPtr

        Public Sub New(followDesktops As Boolean)
            _follow = followDesktops
            Dim t As New Thread(AddressOf InputLoop) With {.IsBackground = True, .Name = "input"}
            t.Start()
        End Sub

        ''' <summary>Puts this thread on the desktop that is on screen now. False when it isn't allowed there.</summary>
        Private Function OnInputDesktop() As Boolean
            Const GENERIC_ALL As Integer = &H10000000, DESKTOP_READOBJECTS As Integer = 1
            Dim h As IntPtr = Win32.OpenInputDesktop(0, False, If(_follow, GENERIC_ALL, DESKTOP_READOBJECTS))
            If h = IntPtr.Zero Then Return False
            Dim name As String = NameOf_(h)
            If Not _follow Then
                Win32.CloseDesktop(h)
                Return name.Equals("Default", StringComparison.OrdinalIgnoreCase)
            End If
            If name = _desk Then
                Win32.CloseDesktop(h)
                Return True
            End If
            If Not Win32.SetThreadDesktop(h) Then
                Log.Write("Can't switch to desktop " & name & " (error " & Marshal.GetLastWin32Error() & ")")
                Win32.CloseDesktop(h)
                Return False
            End If
            If _deskHandle <> IntPtr.Zero Then Win32.CloseDesktop(_deskHandle)
            _deskHandle = h
            _desk = name
            Return True
        End Function

        Private Shared Function NameOf_(h As IntPtr) As String
            Dim sb As New StringBuilder(256)
            Dim need As Integer
            Win32.GetUserObjectInformation(h, 2, sb, 512, need)
            Return sb.ToString()
        End Function

        ''' <summary>The normal desktop is on screen (not the lock screen or an administrator question).</summary>
        Public Shared Function NormalDesktopShown() As Boolean
            Dim h As IntPtr = Win32.OpenInputDesktop(0, False, 1)
            If h = IntPtr.Zero Then Return False
            Dim n As String = NameOf_(h)
            Win32.CloseDesktop(h)
            Return n.Equals("Default", StringComparison.OrdinalIgnoreCase)
        End Function

        Public Function Screens() As List(Of ScreenInfo) Implements IScreenSource.Screens
            Dim list As New List(Of ScreenInfo)
            Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                Function(hMon As IntPtr, dc As IntPtr, ByRef r As Win32.RECT, d As IntPtr) As Boolean
                    Dim mi As New Win32.MONITORINFOEX With {.Size = Marshal.SizeOf(Of Win32.MONITORINFOEX)()}
                    If Win32.GetMonitorInfo(hMon, mi) Then
                        list.Add(New ScreenInfo With {.X = mi.Monitor.Left, .Y = mi.Monitor.Top, .W = mi.Monitor.Right - mi.Monitor.Left, .H = mi.Monitor.Bottom - mi.Monitor.Top,
                                                      .Primary = (mi.Flags And 1) <> 0})
                    End If
                    Return True
                End Function, IntPtr.Zero)
            list.Sort(Function(a, b) If(a.X <> b.X, a.X.CompareTo(b.X), a.Y.CompareTo(b.Y)))
            For i As Integer = 0 To list.Count - 1
                list(i).Name = CStr(i + 1)
            Next
            Return list
        End Function

        Public Function Capture(screen As ScreenInfo, f As RawFrame) As Boolean Implements IScreenSource.Capture
            If Not OnInputDesktop() Then Return False
            If Not _busy Then
                _busy = True
                Win32.timeBeginPeriod(1)          ' short waits, for an even picture rate
                Win32.SetThreadExecutionState(&H80000003UI)       ' this PC and its screen stay on while someone is connected
            End If
            If TryFast(screen, f) Then Return True
            _filled = Nothing
            If _dib Is Nothing OrElse _dib.Width <> screen.W OrElse _dib.Height <> screen.H Then
                _dib?.Dispose()
                _dib = New DibSurface(screen.W, screen.H)
            End If
            Dim dc As IntPtr = Win32.GetDC(IntPtr.Zero)
            If dc = IntPtr.Zero Then Return False
            Dim ok As Boolean = Win32.BitBlt(_dib.Dc, 0, 0, screen.W, screen.H, dc, screen.X, screen.Y, &HCC0020)
            Win32.ReleaseDC(IntPtr.Zero, dc)
            If Not ok Then Return False
            Win32.GdiFlush()
            f.Resize(screen.W, screen.H)
            Marshal.Copy(_dib.Bits, f.Data, 0, f.Data.Length)
            Return True
        End Function

        ' ---------- the quick way, through the graphics card ----------

        Private ReadOnly _fastGate As New Object()
        Private _fast As FastCapture
        Private _fastFor As String = ""
        Private _fastAgain As Long
        Private _fastFails As Integer
        ''' <summary>The frame object that already holds the newest picture of the quick way.</summary>
        Private _filled As RawFrame
        ''' <summary>The build's check compares both ways.</summary>
        Public Property AllowFast As Boolean = True
        Public ReadOnly Property IsFast As Boolean
            Get
                Return _filled IsNot Nothing
            End Get
        End Property

        Private Function TryFast(screen As ScreenInfo, f As RawFrame) As Boolean
            If Not AllowFast Then Return False
            SyncLock _fastGate
                Try
                    If _fastFor <> screen.Key() Then
                        DropFast()
                        _fastFor = screen.Key()
                        _fastFails = 0
                        _fastAgain = 0
                    End If
                    If _fast Is Nothing Then
                        If _fastFails >= 5 OrElse Environment.TickCount64 < _fastAgain Then Return False
                        _fastAgain = Environment.TickCount64 + 500
                        _fast = New FastCapture(screen)
                    End If
                    Select Case _fast.Take(f)
                        Case FastCapture.Outcome.NewPicture
                            If _filled Is Nothing Then
                                If IsBlack(f) AndAlso Not ClassicIsBlack(screen) Then
                                    _fastFails = 5
                                    Throw New NotSupportedException("It gives a black picture")
                                End If
                                If Not _told Then Log.Write("Reading the screen through the graphics card")
                                _told = True
                            End If
                            _filled = f
                            _fastFails = 0
                            Return True
                        Case FastCapture.Outcome.Unchanged
                            If _filled Is f Then Return True
                            DropFast()                ' the picture is in another frame object: start over
                            _fastAgain = 0
                        Case FastCapture.Outcome.Lost
                            DropFast()
                    End Select
                Catch ex As Exception
                    DropFast()
                    _fastFails += 1
                    If _fastFails = 1 OrElse _fastFails = 5 Then Log.Write("The graphics card's screen capture isn't available, using the classic one", ex)
                End Try
                Return False
            End SyncLock
        End Function

        Private _told As Boolean

        Private Shared Function IsBlack(f As RawFrame) As Boolean
            For i As Integer = 0 To f.Data.Length - 4 Step 4 * 37
                If f.Data(i) > 8 OrElse f.Data(i + 1) > 8 OrElse f.Data(i + 2) > 8 Then Return False
            Next
            Return True
        End Function

        Private Shared Function ClassicIsBlack(s As ScreenInfo) As Boolean
            Dim dc As IntPtr = Win32.GetDC(IntPtr.Zero)
            Try
                Using d As New DibSurface(s.W, s.H)
                    If Not Win32.BitBlt(d.Dc, 0, 0, s.W, s.H, dc, s.X, s.Y, &HCC0020) Then Return True
                    Win32.GdiFlush()
                    Dim t As New RawFrame()
                    t.Resize(s.W, s.H)
                    Marshal.Copy(d.Bits, t.Data, 0, t.Data.Length)
                    Return IsBlack(t)
                End Using
            Finally
                Win32.ReleaseDC(IntPtr.Zero, dc)
            End Try
        End Function

        Private Sub DropFast()
            _fast?.Dispose()
            _fast = Nothing
            _filled = Nothing
        End Sub

        Public Function Cursor() As CursorState Implements IScreenSource.Cursor
            If _follow AndAlso Not OnInputDesktop() Then Return Nothing
            Dim ci As New Win32.CURSORINFO With {.Size = Marshal.SizeOf(Of Win32.CURSORINFO)()}
            If Not Win32.GetCursorInfo(ci) Then Return Nothing
            _shown = ci.Handle
            Return New CursorState With {.Visible = (ci.Flags And 1) <> 0 AndAlso ci.Handle <> IntPtr.Zero, .X = ci.Pos.X, .Y = ci.Pos.Y, .ShapeId = ci.Handle.ToInt64()}
        End Function

        ''' <summary>
        ''' Draws the pointer on black and on white: the difference gives the transparency, also for the old kind that
        ''' inverts what is below it (the text cursor), which becomes black with a white edge.
        ''' </summary>
        Public Function CursorImage(ByRef hotX As Integer, ByRef hotY As Integer) As Byte() Implements IScreenSource.CursorImage
            Dim ii As New Win32.ICONINFO()
            If _shown = IntPtr.Zero OrElse Not Win32.GetIconInfo(_shown, ii) Then Return Nothing
            Try
                hotX = ii.HotX : hotY = ii.HotY
                Dim w As Integer = 32, h As Integer = 32
                Using src As Bitmap = Image.FromHbitmap(If(ii.Color <> IntPtr.Zero, ii.Color, ii.Mask))
                    w = src.Width : h = If(ii.Color <> IntPtr.Zero, src.Height, src.Height \ 2)
                End Using
                If w < 1 OrElse h < 1 OrElse w > 256 OrElse h > 256 Then Return Nothing
                Dim onBlack As Byte() = DrawOn(w, h, 0), onWhite As Byte() = DrawOn(w, h, 255)
                Dim o(w * h * 4 - 1) As Byte
                Dim inverted(w * h - 1) As Boolean
                For i As Integer = 0 To w * h - 1
                    Dim p As Integer = i * 4
                    Dim diff As Integer = CInt(onWhite(p + 1)) - onBlack(p + 1)
                    If diff < -60 Then
                        inverted(i) = True
                        o(p + 3) = 255
                    Else
                        Dim a As Integer = 255 - Math.Max(0, diff)
                        o(p + 3) = CByte(a)
                        If a > 0 Then
                            For k As Integer = 0 To 2
                                o(p + k) = CByte(Math.Min(255, onBlack(p + k) * 255 \ a))
                            Next
                        End If
                    End If
                Next
                For y As Integer = 0 To h - 1
                    For x As Integer = 0 To w - 1
                        If o((y * w + x) * 4 + 3) <> 0 Then Continue For
                        For Each d In {(1, 0), (-1, 0), (0, 1), (0, -1)}
                            Dim nx As Integer = x + d.Item1, ny As Integer = y + d.Item2
                            If nx >= 0 AndAlso ny >= 0 AndAlso nx < w AndAlso ny < h AndAlso inverted(ny * w + nx) Then
                                For k As Integer = 0 To 3
                                    o((y * w + x) * 4 + k) = 255
                                Next
                                Exit For
                            End If
                        Next
                    Next
                Next
                Using bmp As New Bitmap(w, h, PixelFormat.Format32bppArgb)
                    Dim bd As BitmapData = bmp.LockBits(New Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb)
                    Marshal.Copy(o, 0, bd.Scan0, o.Length)
                    bmp.UnlockBits(bd)
                    Using ms As New MemoryStream()
                        bmp.Save(ms, ImageFormat.Png)
                        Return ms.ToArray()
                    End Using
                End Using
            Catch ex As Exception
                Log.Write("Reading the mouse pointer failed", ex)
                Return Nothing
            Finally
                If ii.Mask <> IntPtr.Zero Then Win32.DeleteObject(ii.Mask)
                If ii.Color <> IntPtr.Zero Then Win32.DeleteObject(ii.Color)
            End Try
        End Function

        Private Function DrawOn(w As Integer, h As Integer, back As Byte) As Byte()
            Using d As New DibSurface(w, h)
                Dim b(w * h * 4 - 1) As Byte
                Array.Fill(b, back)
                Marshal.Copy(b, 0, d.Bits, b.Length)
                Win32.DrawIconEx(d.Dc, 0, 0, _shown, w, h, 0, IntPtr.Zero, 3)
                Win32.GdiFlush()
                Marshal.Copy(d.Bits, b, 0, b.Length)
                Return b
            End Using
        End Function

        ' ---------- input ----------

        Public Sub Input(screen As ScreenInfo, data As Byte()) Implements IScreenSource.Input
            _queue.Add((screen, data))
        End Sub

        Public Sub ReleaseAll() Implements IScreenSource.ReleaseAll
            _queue.Add((Nothing, Nothing))
        End Sub

        Private ReadOnly _keysDown As New Dictionary(Of Integer, Byte())
        Private ReadOnly _buttonsDown As New HashSet(Of Integer)

        Private Sub InputLoop()
            For Each item In _queue.GetConsumingEnumerable()
                Try
                    OnInputDesktop()
                    If item.Data Is Nothing Then
                        For Each k As Byte() In New List(Of Byte())(_keysDown.Values)
                            Dim op As Byte, a, b, c As Integer
                            InputCodec.Read(k, op, a, b, c)
                            Inject(Nothing, InputCodec.Key(a, b, False, (c And 2) <> 0))
                        Next
                        For Each n As Integer In New List(Of Integer)(_buttonsDown)
                            Inject(Nothing, InputCodec.Button(n, False))
                        Next
                        SyncLock _fastGate
                            DropFast()
                            _fastFor = ""
                        End SyncLock
                        If _busy Then Win32.timeEndPeriod(1)
                        _busy = False
                    Else
                        Inject(item.Screen, item.Data)
                    End If
                Catch ex As Exception
                    Log.Write("Input failed", ex)
                End Try
            Next
        End Sub

        Private Sub Inject(s As ScreenInfo, m As Byte())
            Dim op As Byte, a, b, c As Integer
            If Not InputCodec.Read(m, op, a, b, c) Then Return
            Dim i As New Win32.INPUT()
            Select Case op
                Case InputCodec.OpMove
                    Dim px As Integer = s.X + CInt(Math.Round(a * (s.W - 1) / 65535.0)), py As Integer = s.Y + CInt(Math.Round(b * (s.H - 1) / 65535.0))
                    Dim vx As Integer = Win32.GetSystemMetrics(76), vy As Integer = Win32.GetSystemMetrics(77)
                    Dim vw As Integer = Math.Max(2, Win32.GetSystemMetrics(78)), vh As Integer = Math.Max(2, Win32.GetSystemMetrics(79))
                    i.Mouse.dx = CInt(Math.Ceiling((px - vx) * 65536.0 / vw))
                    i.Mouse.dy = CInt(Math.Ceiling((py - vy) * 65536.0 / vh))
                    i.Mouse.Flags = &H1 Or &H8000 Or &H4000       ' move, absolute, all screens
                Case InputCodec.OpButton
                    If b = 1 Then _buttonsDown.Add(a) Else _buttonsDown.Remove(a)
                    ' SendInput means the physical button: undo the "swap buttons" setting of this PC
                    Dim n As Integer = a
                    If n <= 1 AndAlso Win32.GetSystemMetrics(23) <> 0 Then n = 1 - n
                    Select Case n
                        Case 0 : i.Mouse.Flags = If(b = 1, &H2, &H4)
                        Case 1 : i.Mouse.Flags = If(b = 1, &H8, &H10)
                        Case 2 : i.Mouse.Flags = If(b = 1, &H20, &H40)
                        Case 3, 4
                            i.Mouse.Flags = If(b = 1, &H80, &H100)
                            i.Mouse.Data = n - 2
                        Case Else : Return
                    End Select
                Case InputCodec.OpWheel
                    i.Mouse.Data = If(a >= 32768, a - 65536, a)
                    i.Mouse.Flags = If(b = 1, &H1000, &H800)
                Case InputCodec.OpKey
                    Dim down As Boolean = (c And 1) <> 0
                    If down Then _keysDown(a) = m Else _keysDown.Remove(a)
                    i.Type = 1
                    i.Key.Vk = CUShort(a)
                    i.Key.Scan = CUShort(b)
                    i.Key.Flags = If((c And 2) <> 0, 1, 0) Or If(down, 0, 2)
                    ' by position on the keyboard: this PC's own layout and language decide the letter
                    If b <> 0 Then i.Key.Flags = i.Key.Flags Or 8
                Case InputCodec.OpChar
                    ' text from a phone keyboard: the letter itself, in any language
                    If a = 10 OrElse a = 13 Then
                        Inject(s, InputCodec.Key(Keys.Return, &H1C, True, False))
                        Inject(s, InputCodec.Key(Keys.Return, &H1C, False, False))
                        Return
                    End If
                    If a < 32 Then Return
                    i.Type = 1
                    i.Key.Scan = CUShort(a)
                    i.Key.Flags = 4
                    Win32.SendInput(1, {i}, Marshal.SizeOf(Of Win32.INPUT)())
                    i.Key.Flags = 4 Or 2
                Case Else
                    Return
            End Select
            If Win32.SendInput(1, {i}, Marshal.SizeOf(Of Win32.INPUT)()) <> 1 Then Log.Write("Windows refused an input (" & Marshal.GetLastWin32Error() & ")")
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            _queue.CompleteAdding()
        End Sub
    End Class

End Namespace
