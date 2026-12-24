Option Strict On
Imports System.Collections.Generic
Imports System.Drawing
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>Shows the other PC's screen and turns mouse and keys on it into input messages.</summary>
    Public Class ScreenCanvas
        Inherits Control

        Public Event InputMade(data As Byte())
        Private ReadOnly _timer As New Timer() With {.Interval = 15}
        Private ReadOnly _dirty As New List(Of Rectangle)
        Private _decoder As ScreenDecoder
        Private _dib As DibSurface
        Private _hook As IntPtr
        Private ReadOnly _hookProc As Win32.HookProc = AddressOf OnHook
        Private ReadOnly _down As New Dictionary(Of Integer, (Scan As Integer, Ext As Boolean))
        Private ReadOnly _buttons As New HashSet(Of Integer)
        Private _pointer As Cursor
        Private _pointerImage As Bitmap
        Private _hot As Point
        Private _remote As Point = New Point(-1, -1)
        Private _remoteShown As Boolean
        ''' <summary>False = view only: the other PC's pointer is drawn instead.</summary>
        Public Property CanControl As Boolean
        ''' <summary>Fit the window, or real pixels (then the parent scrolls).</summary>
        Public Property Fit As Boolean = True
        ''' <summary>Windows key, Alt+Tab and the like go to the other PC too (full screen).</summary>
        Public Property TakeAllKeys As Boolean
        ''' <summary>The other side is a phone: letters go as text, special keys one by one, no keyboard hook.</summary>
        Public Property Phone As Boolean
        ''' <summary>Ctrl+Alt+Home.</summary>
        Public Event LeaveFullScreen()

        Public Sub New()
            SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.UserPaint Or ControlStyles.Opaque Or ControlStyles.Selectable Or ControlStyles.ResizeRedraw, True)
            BackColor = Color.Black
            TabStop = True
            AddHandler _timer.Tick, Sub() Pull()
            _timer.Start()
        End Sub

        Public Property Decoder As ScreenDecoder
            Get
                Return _decoder
            End Get
            Set(v As ScreenDecoder)
                _decoder = v
            End Set
        End Property

        Public ReadOnly Property RemoteSize As Size
            Get
                Return If(_dib Is Nothing, Size.Empty, New Size(_dib.Width, _dib.Height))
            End Get
        End Property

        ''' <summary>From any thread: a part of the picture is new.</summary>
        Public Sub Mark(u As ScreenDecoder.Update)
            SyncLock _dirty
                If _dirty.Count > 400 Then
                    _dirty.Clear()
                    _dirty.Add(New Rectangle(0, 0, 20000, 20000))
                End If
                _dirty.Add(New Rectangle(u.X, u.Y, u.W, u.H))
            End SyncLock
        End Sub

        Public Sub Pull()
            Dim parts As Rectangle()
            SyncLock _dirty
                If _dirty.Count = 0 OrElse _decoder Is Nothing Then Return
                parts = _dirty.ToArray()
                _dirty.Clear()
            End SyncLock
            SyncLock _decoder.Gate
                Dim f As RawFrame = _decoder.Frame
                If f.Width = 0 Then Return
                If _dib Is Nothing OrElse _dib.Width <> f.Width OrElse _dib.Height <> f.Height Then
                    _dib?.Dispose()
                    _dib = New DibSurface(f.Width, f.Height)
                    parts = {New Rectangle(0, 0, f.Width, f.Height)}
                    OnRemoteSizeChanged()
                End If
                For i As Integer = 0 To parts.Length - 1
                    parts(i).Intersect(New Rectangle(0, 0, f.Width, f.Height))
                    For y As Integer = parts(i).Top To parts(i).Bottom - 1
                        Dim o As Integer = (y * f.Width + parts(i).Left) * 4
                        Marshal.Copy(f.Data, o, _dib.Bits + o, parts(i).Width * 4)
                    Next
                Next
            End SyncLock
            Dim v As Rectangle = ViewRect()
            For Each p As Rectangle In parts
                If p.Width <= 0 OrElse p.Height <= 0 Then Continue For
                Dim x0 As Integer = v.X + CInt(Math.Floor(p.X * CDbl(v.Width) / _dib.Width)) - 2, y0 As Integer = v.Y + CInt(Math.Floor(p.Y * CDbl(v.Height) / _dib.Height)) - 2
                Dim x1 As Integer = v.X + CInt(Math.Ceiling(p.Right * CDbl(v.Width) / _dib.Width)) + 2, y1 As Integer = v.Y + CInt(Math.Ceiling(p.Bottom * CDbl(v.Height) / _dib.Height)) + 2
                Invalidate(Rectangle.FromLTRB(x0, y0, x1, y1))
            Next
        End Sub

        Public Event RemoteSizeChanged()
        Private Sub OnRemoteSizeChanged()
            RaiseEvent RemoteSizeChanged()
            Invalidate()
        End Sub

        ''' <summary>Where the picture is drawn.</summary>
        Private Function ViewRect() As Rectangle
            If _dib Is Nothing OrElse Width < 2 OrElse Height < 2 Then Return Rectangle.Empty
            If Not Fit Then Return New Rectangle(Math.Max(0, (Width - _dib.Width) \ 2), Math.Max(0, (Height - _dib.Height) \ 2), _dib.Width, _dib.Height)
            Dim k As Double = Math.Min(Width / CDbl(_dib.Width), Height / CDbl(_dib.Height))
            Dim w As Integer = Math.Max(1, CInt(_dib.Width * k)), h As Integer = Math.Max(1, CInt(_dib.Height * k))
            Return New Rectangle((Width - w) \ 2, (Height - h) \ 2, w, h)
        End Function

        Protected Overrides Sub OnPaint(e As PaintEventArgs)
            Dim v As Rectangle = ViewRect()
            Using b As New SolidBrush(BackColor)
                If v.IsEmpty Then
                    e.Graphics.FillRectangle(b, e.ClipRectangle)
                    Return
                End If
                Using r As New Region(e.ClipRectangle)
                    r.Exclude(v)
                    e.Graphics.FillRegion(b, r)
                End Using
            End Using
            Dim dc As IntPtr = e.Graphics.GetHdc()
            Try
                If v.Width = _dib.Width AndAlso v.Height = _dib.Height Then
                    Win32.BitBlt(dc, v.X, v.Y, v.Width, v.Height, _dib.Dc, 0, 0, &HCC0020)
                Else
                    Win32.SetStretchBltMode(dc, 4)         ' HALFTONE: smooth when smaller
                    Win32.SetBrushOrgEx(dc, 0, 0, IntPtr.Zero)
                    Win32.StretchBlt(dc, v.X, v.Y, v.Width, v.Height, _dib.Dc, 0, 0, _dib.Width, _dib.Height, &HCC0020)
                End If
            Finally
                e.Graphics.ReleaseHdc(dc)
            End Try
            If Not CanControl AndAlso _remoteShown AndAlso _pointerImage IsNot Nothing AndAlso _remote.X >= 0 Then
                Dim p As Rectangle = PointerRect(v)
                e.Graphics.DrawImage(_pointerImage, p)
            End If
        End Sub

        Private Function PointerRect(v As Rectangle) As Rectangle
            Return New Rectangle(v.X + _remote.X * v.Width \ _dib.Width - _hot.X, v.Y + _remote.Y * v.Height \ _dib.Height - _hot.Y, _pointerImage.Width, _pointerImage.Height)
        End Function

        ''' <summary>The other PC's pointer: shape (PNG, may be Nothing = same as before) and place.</summary>
        Public Sub SetPointer(png As Byte(), hx As Integer, hy As Integer, x As Integer, y As Integer, visible As Boolean)
            Dim v As Rectangle = ViewRect()
            If Not CanControl AndAlso _pointerImage IsNot Nothing AndAlso _dib IsNot Nothing Then Invalidate(PointerRect(v))
            If png IsNot Nothing Then
                Try
                    Dim bmp As Bitmap
                    Using ms As New MemoryStream(png), t As New Bitmap(ms)
                        If t.Width > 256 OrElse t.Height > 256 Then Return
                        bmp = New Bitmap(t)
                    End Using
                    Dim h As IntPtr = bmp.GetHicon()
                    Dim ii As New Win32.ICONINFO()
                    Win32.GetIconInfo(h, ii)
                    ii.IsIcon = False : ii.HotX = hx : ii.HotY = hy
                    Dim cur As IntPtr = CreateIconIndirect(ii)
                    Win32.DeleteObject(ii.Mask) : Win32.DeleteObject(ii.Color)
                    Win32.DestroyIcon(h)
                    Dim old As Cursor = _pointer, oldHandle As IntPtr = _pointerHandle
                    _pointer = New Cursor(cur) : _pointerHandle = cur
                    _pointerImage?.Dispose()
                    _pointerImage = bmp
                    _hot = New Point(hx, hy)
                    If CanControl Then Cursor = _pointer
                    old?.Dispose()
                    If oldHandle <> IntPtr.Zero Then Win32.DestroyIcon(oldHandle)
                Catch ex As Exception
                    Log.Write("Showing the pointer failed", ex)
                End Try
            End If
            _remote = New Point(x, y)
            _remoteShown = visible
            If Not CanControl AndAlso _pointerImage IsNot Nothing AndAlso _dib IsNot Nothing Then Invalidate(PointerRect(v))
        End Sub
        Private _pointerHandle As IntPtr
        <DllImport("user32.dll")> Private Shared Function CreateIconIndirect(ByRef ii As Win32.ICONINFO) As IntPtr
        End Function

        ' ---------- mouse ----------

        Private Sub Send(d As Byte())
            If CanControl Then RaiseEvent InputMade(d)
        End Sub

        Private _lastMove As Point = New Point(-1, -1)
        Private Sub MoveTo(p As Point)
            Dim v As Rectangle = ViewRect()
            If v.Width < 2 OrElse v.Height < 2 Then Return
            Dim x As Integer = CInt(Math.Max(0, Math.Min(65535, (p.X - v.X) * 65535.0 / (v.Width - 1))))
            Dim y As Integer = CInt(Math.Max(0, Math.Min(65535, (p.Y - v.Y) * 65535.0 / (v.Height - 1))))
            If _lastMove.X = x AndAlso _lastMove.Y = y Then Return
            _lastMove = New Point(x, y)
            Send(InputCodec.Move(x, y))
        End Sub

        Private Shared Function Number(b As MouseButtons) As Integer
            Select Case b
                Case MouseButtons.Left : Return 0
                Case MouseButtons.Right : Return 1
                Case MouseButtons.Middle : Return 2
                Case MouseButtons.XButton1 : Return 3
                Case MouseButtons.XButton2 : Return 4
                Case Else : Return -1
            End Select
        End Function

        Protected Overrides Sub OnMouseMove(e As MouseEventArgs)
            MoveTo(e.Location)
            MyBase.OnMouseMove(e)
        End Sub
        Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
            Focus()
            If ViewRect().Contains(e.Location) AndAlso Number(e.Button) >= 0 Then
                MoveTo(e.Location)
                _buttons.Add(Number(e.Button))
                Send(InputCodec.Button(Number(e.Button), True))
            End If
            MyBase.OnMouseDown(e)
        End Sub
        Protected Overrides Sub OnMouseUp(e As MouseEventArgs)
            If _buttons.Remove(Number(e.Button)) Then
                MoveTo(e.Location)
                Send(InputCodec.Button(Number(e.Button), False))
            End If
            MyBase.OnMouseUp(e)
        End Sub
        Protected Overrides Sub OnMouseWheel(e As MouseEventArgs)
            If Phone Then MoveTo(e.Location)
            Send(InputCodec.Wheel(e.Delta, False))
            Dim h As HandledMouseEventArgs = TryCast(e, HandledMouseEventArgs)
            If h IsNot Nothing Then h.Handled = CanControl
        End Sub
        Protected Overrides Sub WndProc(ByRef m As Message)
            ' Alt and F10 belong to the other PC: they must not open this window's own menu
            If CanControl AndAlso m.Msg >= &H104 AndAlso m.Msg <= &H107 Then Return
            If m.Msg = &H20E Then        ' sideways wheel
                Send(InputCodec.Wheel(CShort((m.WParam.ToInt64() >> 16) And &HFFFF) , True))
                m.Result = IntPtr.Zero
                Return
            End If
            MyBase.WndProc(m)
        End Sub

        ' ---------- keyboard ----------

        Protected Overrides Sub OnGotFocus(e As EventArgs)
            If _hook = IntPtr.Zero AndAlso Not Phone Then _hook = Win32.SetWindowsHookEx(13, _hookProc, Win32.GetModuleHandle(Nothing), 0)
            MyBase.OnGotFocus(e)
        End Sub

        Protected Overrides Sub OnLostFocus(e As EventArgs)
            DropKeys()
            MyBase.OnLostFocus(e)
        End Sub

        ''' <summary>Stops taking keys and lets go of everything that is still down on the other PC.</summary>
        Public Sub DropKeys()
            If _hook <> IntPtr.Zero Then Win32.UnhookWindowsHookEx(_hook)
            _hook = IntPtr.Zero
            For Each k In New Dictionary(Of Integer, (Scan As Integer, Ext As Boolean))(_down)
                Send(InputCodec.Key(k.Key, k.Value.Scan, False, k.Value.Ext))
            Next
            _down.Clear()
            For Each b As Integer In New List(Of Integer)(_buttons)
                Send(InputCodec.Button(b, False))
            Next
            _buttons.Clear()
        End Sub

        Private Shared Function Held(vk As Integer) As Boolean
            Return (Win32.GetAsyncKeyState(vk) And &H8000) <> 0
        End Function

        Private Function OnHook(code As Integer, w As IntPtr, l As IntPtr) As IntPtr
            If code = 0 AndAlso Focused AndAlso CanControl Then
                Dim k As Win32.KBDLLHOOKSTRUCT = Marshal.PtrToStructure(Of Win32.KBDLLHOOKSTRUCT)(l)
                Dim down As Boolean = (k.Flags And &H80) = 0
                If TakeKey(k.Vk, k.Scan, (k.Flags And 1) <> 0, down) Then Return New IntPtr(1)
            End If
            Return Win32.CallNextHookEx(_hook, code, w, l)
        End Function

        ''' <summary>True when the key went to the other PC and this one must not see it.</summary>
        Private Function TakeKey(vk As Integer, scan As Integer, ext As Boolean, down As Boolean) As Boolean
            If scan = &H21D Then Return True              ' the made-up Ctrl of AltGr: the other PC makes its own
            If scan > 255 Then scan = scan And 255
            If down AndAlso vk = Keys.Home AndAlso Held(Keys.ControlKey) AndAlso Held(Keys.Menu) Then
                BeginInvoke(Sub() RaiseEvent LeaveFullScreen())
                Return True
            End If
            Dim mine As Boolean = vk = Keys.LWin OrElse vk = Keys.RWin OrElse (Held(Keys.Menu) AndAlso (vk = Keys.Tab OrElse vk = Keys.Escape)) OrElse
                                  (Held(Keys.ControlKey) AndAlso vk = Keys.Escape) OrElse Held(Keys.LWin) OrElse Held(Keys.RWin)
            If mine AndAlso Not TakeAllKeys AndAlso Not _down.ContainsKey(vk) Then Return False
            If down Then
                _down(vk) = (scan, ext)
            ElseIf Not _down.Remove(vk) Then
                Return False                               ' it went down before this window had the focus
            End If
            Send(InputCodec.Key(vk, scan, down, ext))
            ' Windows here must still know which of these are held, for the checks above
            Return Not (vk = Keys.LControlKey OrElse vk = Keys.RControlKey OrElse vk = Keys.LShiftKey OrElse vk = Keys.RShiftKey OrElse vk = Keys.LMenu OrElse vk = Keys.RMenu)
        End Function

        Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
            If Phone AndAlso CanControl Then
                If e.KeyCode = Keys.Home AndAlso e.Control AndAlso e.Alt Then
                    RaiseEvent LeaveFullScreen()
                ElseIf e.KeyCode = Keys.V AndAlso e.Control AndAlso Not e.Alt Then
                    Paste()
                    e.SuppressKeyPress = True
                Else
                    Select Case e.KeyCode
                        Case Keys.Back, Keys.Delete, Keys.Enter, Keys.Tab, Keys.Escape, Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown
                            Send(InputCodec.Key(e.KeyValue, 0, True, False))
                            Send(InputCodec.Key(e.KeyValue, 0, False, False))
                    End Select
                End If
            End If
            MyBase.OnKeyDown(e)
        End Sub

        Protected Overrides Sub OnKeyPress(e As KeyPressEventArgs)
            If Phone AndAlso AscW(e.KeyChar) >= 32 AndAlso AscW(e.KeyChar) <> 127 Then Send(InputCodec.Character(e.KeyChar))
            MyBase.OnKeyPress(e)
        End Sub

        ''' <summary>Ctrl+V types this PC's clipboard text on the phone.</summary>
        Private Sub Paste()
            Dim t As String = ""
            Try
                t = Clipboard.GetText()
            Catch ex As Exception
                Log.Write("Reading the clipboard failed", ex)
            End Try
            For Each ch As Char In If(t.Length > 2000, t.Substring(0, 2000), t).Replace(vbCrLf, vbLf)
                If ch = vbLf(0) Then
                    Send(InputCodec.Key(13, 0, True, False)) : Send(InputCodec.Key(13, 0, False, False))
                ElseIf AscW(ch) >= 32 Then
                    Send(InputCodec.Character(ch))
                End If
            Next
        End Sub

        ''' <summary>For the self check: as if these were typed.</summary>
        Public Sub TestKeys(text As String, key As Keys)
            For Each ch As Char In text
                OnKeyPress(New KeyPressEventArgs(ch))
            Next
            OnKeyDown(New KeyEventArgs(key))
        End Sub

        Protected Overrides Function IsInputChar(c As Char) As Boolean
            Return True
        End Function

        Protected Overrides Function ProcessDialogKey(keyData As Keys) As Boolean
            Return CanControl
        End Function
        Protected Overrides Function IsInputKey(keyData As Keys) As Boolean
            Return True
        End Function

        Protected Overrides Sub Dispose(disposing As Boolean)
            If disposing Then
                _timer.Dispose()
                DropKeys()
                _dib?.Dispose() : _dib = Nothing
                _pointerImage?.Dispose()
            End If
            MyBase.Dispose(disposing)
        End Sub
    End Class

End Namespace
