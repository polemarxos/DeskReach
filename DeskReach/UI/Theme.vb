Option Strict On
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>The dark palette and fonts used by every window.</summary>
    Public Module Theme

        Public ReadOnly Bg As Color = Color.FromArgb(13, 15, 21)
        Public ReadOnly Surface As Color = Color.FromArgb(22, 25, 34)
        Public ReadOnly Surface2 As Color = Color.FromArgb(31, 35, 47)
        Public ReadOnly Surface3 As Color = Color.FromArgb(42, 47, 62)
        Public ReadOnly Border As Color = Color.FromArgb(48, 54, 70)
        Public ReadOnly Text As Color = Color.FromArgb(232, 235, 242)
        Public ReadOnly Muted As Color = Color.FromArgb(150, 158, 176)
        Public ReadOnly Accent As Color = Color.FromArgb(37, 99, 235)
        Public ReadOnly AccentHover As Color = Color.FromArgb(59, 122, 246)
        Public ReadOnly Red As Color = Color.FromArgb(239, 68, 68)
        Public ReadOnly RedHover As Color = Color.FromArgb(248, 96, 96)
        Public ReadOnly Green As Color = Color.FromArgb(34, 197, 94)
        Public ReadOnly Amber As Color = Color.FromArgb(245, 184, 61)
        Public ReadOnly VideoBg As Color = Color.Black

        Private _ui As Font, _uiBold As Font, _small As Font, _title As Font, _big As Font, _icons As Font, _iconsBig As Font, _mono As Font

        Public ReadOnly Property UiFont As Font
            Get
                If _ui Is Nothing Then _ui = New Font("Segoe UI", 10.0F)
                Return _ui
            End Get
        End Property
        Public ReadOnly Property UiBold As Font
            Get
                If _uiBold Is Nothing Then _uiBold = New Font("Segoe UI Semibold", 10.0F)
                Return _uiBold
            End Get
        End Property
        Public ReadOnly Property SmallFont As Font
            Get
                If _small Is Nothing Then _small = New Font("Segoe UI", 8.75F)
                Return _small
            End Get
        End Property
        Public ReadOnly Property TitleFont As Font
            Get
                If _title Is Nothing Then _title = New Font("Segoe UI Semibold", 15.0F)
                Return _title
            End Get
        End Property
        Public ReadOnly Property BigFont As Font
            Get
                If _big Is Nothing Then _big = New Font("Segoe UI Semibold", 24.0F)
                Return _big
            End Get
        End Property
        Public ReadOnly Property CodeFont As Font
            Get
                If _mono Is Nothing Then _mono = New Font("Consolas", 15.0F, FontStyle.Bold)
                Return _mono
            End Get
        End Property

        ''' <summary>Windows 11's icon font, or Windows 10's.</summary>
        Public ReadOnly Property IconFont As Font
            Get
                If _icons Is Nothing Then _icons = New Font(IconFamily(), 11.0F)
                Return _icons
            End Get
        End Property
        Public ReadOnly Property IconFontBig As Font
            Get
                If _iconsBig Is Nothing Then _iconsBig = New Font(IconFamily(), 15.0F)
                Return _iconsBig
            End Get
        End Property

        Private Function IconFamily() As String
            Using f As New Font("Segoe Fluent Icons", 10.0F)
                If f.Name = "Segoe Fluent Icons" Then Return "Segoe Fluent Icons"
            End Using
            Return "Segoe MDL2 Assets"
        End Function

        ' icon glyphs (Segoe Fluent Icons / MDL2 Assets)
        Public Const IcoMore As String = ChrW(&HE712)
        Public Const IcoBack As String = ChrW(&HE72B)
        Public Const IcoHome As String = ChrW(&HE80F)
        Public Const IcoRecent As String = ChrW(&HE7C4)
        Public Const IcoPhone As String = ChrW(&HE8EA)
        Public Const IcoShield As String = ChrW(&HEA18)
        Public Const IcoVolume As String = ChrW(&HE767)
        Public Const IcoMute As String = ChrW(&HE74F)
        Public Const IcoFullScreen As String = ChrW(&HE740)
        Public Const IcoExitFull As String = ChrW(&HE73F)
        Public Const IcoMic As String = ChrW(&HE720)
        Public Const IcoMonitor As String = ChrW(&HE7F4)
        Public Const IcoSettings As String = ChrW(&HE713)
        Public Const IcoPeople As String = ChrW(&HE716)
        Public Const IcoChat As String = ChrW(&HE8BD)
        Public Const IcoList As String = ChrW(&HE8FD)
        Public Const IcoAdd As String = ChrW(&HE710)
        Public Const IcoDelete As String = ChrW(&HE74D)
        Public Const IcoUp As String = ChrW(&HE70E)
        Public Const IcoDown As String = ChrW(&HE70D)
        Public Const IcoCopy As String = ChrW(&HE8C8)
        Public Const IcoSend As String = ChrW(&HE724)
        Public Const IcoCheck As String = ChrW(&HE73E)
        Public Const IcoLink As String = ChrW(&HE71B)
        Public Const IcoPanel As String = ChrW(&HE8A0)
        Public Const IcoFolder As String = ChrW(&HE838)

        ''' <summary>Pixels for this control's screen: v at 96 DPI, scaled (custom drawing uses it).</summary>
        Public Function Px(c As Control, v As Integer) As Integer
            Return CInt(Math.Round(v * c.DeviceDpi / 96.0))
        End Function

        Public Function PxF(c As Control, v As Single) As Single
            Return CSng(v * c.DeviceDpi / 96.0)
        End Function

        Public Function RoundRect(r As RectangleF, radius As Single) As GraphicsPath
            Dim p As New GraphicsPath()
            Dim d As Single = Math.Min(radius * 2, Math.Min(r.Width, r.Height))
            If d <= 1 Then
                p.AddRectangle(r)
                Return p
            End If
            p.AddArc(r.X, r.Y, d, d, 180, 90)
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90)
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90)
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90)
            p.CloseFigure()
            Return p
        End Function

        Public Function Blend(a As Color, b As Color, t As Double) As Color
            Return Color.FromArgb(CInt(a.R + (CInt(b.R) - a.R) * t), CInt(a.G + (CInt(b.G) - a.G) * t), CInt(a.B + (CInt(b.B) - a.B) * t))
        End Function

        <DllImport("dwmapi.dll")>
        Private Function DwmSetWindowAttribute(hwnd As IntPtr, attr As Integer, ByRef value As Integer, size As Integer) As Integer
        End Function

        ''' <summary>Dark title bar (Windows 10 2004+ / 11) and the app's colours for a form.</summary>
        Public Sub ApplyForm(f As Form)
            f.BackColor = Bg
            f.ForeColor = Text
            f.Font = UiFont
            f.Icon = AppIcon()
            If f.IsHandleCreated Then
                DarkTitleBar(f)
            Else
                AddHandler f.HandleCreated, Sub(s, e) DarkTitleBar(f)
            End If
        End Sub

        Private Sub DarkTitleBar(f As Form)
            Try
                Dim one As Integer = 1
                If DwmSetWindowAttribute(f.Handle, 20, one, 4) <> 0 Then DwmSetWindowAttribute(f.Handle, 19, one, 4)
                Dim caption As Integer = ColorTranslator.ToWin32(Surface)
                DwmSetWindowAttribute(f.Handle, 35, caption, 4)      ' Windows 11 caption colour
            Catch
            End Try
        End Sub

        Private _appIcon As Icon
        Public Function AppIcon() As Icon
            If _appIcon Is Nothing Then
                Try
                    Using s As IO.Stream = GetType(Theme).Assembly.GetManifestResourceStream("app.ico")
                        If s IsNot Nothing Then _appIcon = New Icon(s)
                    End Using
                Catch
                End Try
                If _appIcon Is Nothing Then _appIcon = SystemIcons.Application
            End If
            Return _appIcon
        End Function

        Public Function AppImage(size As Integer) As Bitmap
            Using s As IO.Stream = GetType(Theme).Assembly.GetManifestResourceStream("app.ico")
                If s Is Nothing Then Return Nothing
                Using ico As New Icon(s, size, size)
                    Return ico.ToBitmap()
                End Using
            End Using
        End Function

        ''' <summary>Text box with the dark look (single line).</summary>
        Public Sub StyleInput(t As TextBox)
            t.BackColor = Surface2
            t.ForeColor = Text
            t.BorderStyle = BorderStyle.FixedSingle
            t.Font = UiFont
        End Sub

        Public Sub StyleCheck(c As CheckBox)
            c.ForeColor = Text
            c.Font = UiFont
            c.AutoSize = True
        End Sub

        Public Function MakeLabel(text As String, Optional muted As Boolean = False, Optional font As Font = Nothing) As Label
            Return New Label With {.Text = text, .AutoSize = True, .ForeColor = If(muted, Theme.Muted, Theme.Text), .BackColor = Color.Transparent, .Font = If(font, UiFont)}
        End Function
    End Module

End Namespace
