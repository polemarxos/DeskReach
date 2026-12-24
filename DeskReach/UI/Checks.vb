Option Strict On
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Linq
Imports System.Net
Imports System.Net.Sockets
Imports System.Runtime.InteropServices
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>Used by the build: pictures of every window, and a check of the real screen, mouse and keyboard.</summary>
    Public Module CheckTools
        Public Sub Pump(ms As Integer)
            Dim until As Long = Environment.TickCount64 + ms
            While Environment.TickCount64 < until
                Application.DoEvents()
                Thread.Sleep(10)
            End While
        End Sub

        Public Sub PumpUntil(what As Func(Of Boolean), name As String, Optional seconds As Integer = 20)
            Dim until As Long = Environment.TickCount64 + seconds * 1000
            While Not what()
                If Environment.TickCount64 > until Then Throw New TimeoutException("Check failed: " & name)
                Pump(20)
            End While
            Log.Write("OK: " & name)
        End Sub

        ''' <summary>A host engine on this PC and a viewer signed in to it over a real socket.</summary>
        Public Function Pair(engine As HostEngine, viewer As Identity, credential As Credential) As ViewerSession
            Return Task.Run(Async Function()
                                Dim l As New TcpListener(IPAddress.Loopback, 0)
                                l.Start()
                                Dim c As New TcpClient()
                                Dim going As Task = c.ConnectAsync(IPAddress.Loopback, CType(l.LocalEndpoint, IPEndPoint).Port)
                                Dim s As TcpClient = Await l.AcceptTcpClientAsync()
                                Await going
                                l.Stop()
                                Dim unused As Task = engine.AcceptAsync(s.GetStream(), "check")
                                Dim p As PeerConnection = Await SecureChannel.HandshakeAsync(c.GetStream(), PeerRole.Viewer, viewer, "Maria", engine.Id, CancellationToken.None)
                                Return Await ViewerSession.SignInAsync(p, Function(a, b, w) Task.FromResult(credential), Nothing, CancellationToken.None)
                            End Function).GetAwaiter().GetResult()
        End Function

        Public Class YesPrompt
            Implements IHostPrompt
            Public Function AskAsync(name As String, id As String, ct As CancellationToken) As Task(Of Permission?) Implements IHostPrompt.AskAsync
                Return Task.FromResult(Of Permission?)(Permission.All)
            End Function
        End Class
    End Module

    Public Module SelfTest
        Public Function Run(folder As String) As Integer
            Directory.CreateDirectory(folder)
            AppPaths.OverrideFolder = folder
            Try
                If ServiceSetup.IsInstalled() Then CheckService(folder) Else CheckApp(folder)
                Log.Write("All checks passed")
                Return 0
            Catch ex As Exception
                Log.Write("CHECK FAILED: " & ex.ToString())
                Return 3
            End Try
        End Function

        Private Sub Save(d As ScreenDecoder, file As String)
            SyncLock d.Gate
                Using bmp As New Bitmap(d.Frame.Width, d.Frame.Height, PixelFormat.Format32bppRgb)
                    Dim b As BitmapData = bmp.LockBits(New Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb)
                    Marshal.Copy(d.Frame.Data, 0, b.Scan0, d.Frame.Data.Length)
                    bmp.UnlockBits(b)
                    bmp.Save(file, ImageFormat.Png)
                End Using
            End SyncLock
        End Sub

        ''' <summary>Real screen, pointer, mouse and keyboard through a real connection.</summary>
        Private Sub CheckApp(folder As String)
            Dim store As New AccessStore()
            Using src As New WindowsScreenSource(False), engine As New HostEngine(store.LoadIdentity(), store, "Host", src, New YesPrompt(), New NoActions()) With {.CompanionPresent = True},
                  f As New Form() With {.Text = "Check", .StartPosition = FormStartPosition.Manual, .Bounds = New Rectangle(100, 100, 500, 300), .TopMost = True, .BackColor = Color.Lime}
                Dim box As New TextBox() With {.Bounds = New Rectangle(20, 20, 300, 30), .Font = New Font("Segoe UI", 14)}
                Dim btn As New Button() With {.Bounds = New Rectangle(20, 100, 160, 60), .Text = "Click"}
                Dim clicks As Integer = 0
                AddHandler btn.Click, Sub() clicks += 1
                f.Controls.Add(box) : f.Controls.Add(btn)
                f.Show()
                Pump(500)
                Dim v As ViewerSession = Pair(engine, Identity.Create(), New Credential())
                Dim frames As Integer = 0, pointer As Boolean = False, blocked As Boolean = False
                AddHandler v.ScreenUpdated, Sub(u) If u.IsLast Then Interlocked.Increment(frames)
                AddHandler v.Notice, Sub(m)
                                         If Json.Str(m, "png") <> "" Then pointer = True
                                         If Json.Str(m, "t") = "blocked" Then blocked = Json.Bool(m, "v")
                                     End Sub
                v.Start()
                PumpUntil(Function() frames > 0, "the screen arrives")
                PumpUntil(Function() pointer, "the pointer arrives")
                Dim scr As Rectangle = Screen.PrimaryScreen.Bounds
                Dim pix As Point = f.PointToScreen(New Point(350, 200))
                PumpUntil(Function()
                              SyncLock v.Decoder.Gate
                                  Dim o As Integer = ((pix.Y - scr.Y) * v.Decoder.Frame.Width + pix.X - scr.X) * 4
                                  Return v.Decoder.Frame.Data(o + 1) > 240 AndAlso v.Decoder.Frame.Data(o) < 15 AndAlso v.Decoder.Frame.Data(o + 2) < 15
                              End SyncLock
                          End Function, "the window's colour is right on the other side")
                Dim go As Action(Of Point) = Sub(p) v.SendInput(InputCodec.Move(CInt((p.X - scr.X) * 65535.0 / (scr.Width - 1)), CInt((p.Y - scr.Y) * 65535.0 / (scr.Height - 1))))
                Dim target As Point = btn.PointToScreen(New Point(80, 30))
                go(target)
                PumpUntil(Function() Math.Abs(Cursor.Position.X - target.X) <= 1 AndAlso Math.Abs(Cursor.Position.Y - target.Y) <= 1, "the mouse moves to the right place")
                v.SendInput(InputCodec.Button(0, True)) : v.SendInput(InputCodec.Button(0, False))
                PumpUntil(Function() clicks = 1, "a click")
                go(box.PointToScreen(New Point(20, 10)))
                v.SendInput(InputCodec.Button(0, True)) : v.SendInput(InputCodec.Button(0, False))
                Pump(300)
                v.SendInput(InputCodec.Key(Keys.LShiftKey, &H2A, True, False))
                v.SendInput(InputCodec.Key(Keys.A, &H1E, True, False)) : v.SendInput(InputCodec.Key(Keys.A, &H1E, False, False))
                v.SendInput(InputCodec.Key(Keys.LShiftKey, &H2A, False, False))
                v.SendInput(InputCodec.Key(Keys.B, &H30, True, False)) : v.SendInput(InputCodec.Key(Keys.B, &H30, False, False))
                PumpUntil(Function() box.Text = "Ab", "typing with Shift")
                ' speed: something that moves all the time
                Dim start As Integer = frames, t0 As Long = Environment.TickCount64
                For i As Integer = 0 To 60
                    f.BackColor = Color.FromArgb((i * 40) Mod 256, 80, 200)
                    Pump(33)
                Next
                Log.Write("Pictures per second while moving: " & ((frames - start) * 1000.0 / (Environment.TickCount64 - t0)).ToString("0.0") & " at " & scr.Width & "x" & scr.Height)
                Save(v.Decoder, Path.Combine(folder, "received.png"))
                ' a key held when the line drops is let go
                v.SendInput(InputCodec.Key(Keys.LShiftKey, &H2A, True, False))
                PumpUntil(Function() (Win32.GetAsyncKeyState(Keys.ShiftKey) And &H8000) <> 0, "Shift is down")
                v.Peer.Close("cut")
                PumpUntil(Function() (Win32.GetAsyncKeyState(Keys.ShiftKey) And &H8000) = 0, "Shift is let go after the line drops")
                If blocked Then Throw New Exception("The screen was reported as blocked")
                ' settings of a pretend user, for the admin support check that follows
                Dim pw As String = Environment.GetEnvironmentVariable("DR_TEST_PASSWORD")
                If pw <> "" Then
                    Directory.CreateDirectory(Path.Combine(folder, "user"))
                    Dim u As New AccessStore(Path.Combine(folder, "user", "access.json"))
                    Dim ver = AccessStore.MakeVerifier(pw)
                    u.SetVerifier(ver.Salt, ver.Hash)
                    u.LoadIdentity()
                End If
            End Using
        End Sub

        ''' <summary>With admin support installed: the helper answers over the meeting point, and shows the lock screen too.</summary>
        Private Sub CheckService(folder As String)
            Dim access As New AccessStore(Path.Combine(AppPaths.ServiceFolder(), "access.json"))      ' the check runs as administrator
            Dim id As String = access.LoadIdentity().Id
            Dim peer As PeerConnection = Task.Run(Function() Connector.ConnectAsync(id, Identity.Create(), "Maria", access.Data.SignalServer, Nothing, CancellationToken.None)).GetAwaiter().GetResult()
            Dim v As ViewerSession = Task.Run(Function() ViewerSession.SignInAsync(peer, Function(a, b, w) Task.FromResult(New Credential With {.How = "password", .Password = Environment.GetEnvironmentVariable("DR_TEST_PASSWORD")}), Nothing, CancellationToken.None)).GetAwaiter().GetResult()
            Dim frames As Integer = 0, last As String = ""
            AddHandler v.ScreenUpdated, Sub(u) If u.IsLast Then Interlocked.Increment(frames)
            AddHandler v.Notice, Sub(m) If Json.Str(m, "t") = "blocked" Then last = m.ToJsonString()
            v.Start()
            Log.Write("Connected through the helper via " & peer.Via & ", admin " & v.Admin)
            PumpUntil(Function() frames > 0, "the helper's screen arrives")
            Pump(1500)
            Save(v.Decoder, Path.Combine(folder, "helper-desktop.png"))
            Dim before As Integer = frames
            v.Command("cad")
            Pump(6000)
            Save(v.Decoder, Path.Combine(folder, "helper-after-ctrl-alt-del.png"))
            Log.Write("Ctrl+Alt+Del: " & (frames - before) & " new pictures, normal desktop on screen: " & WindowsScreenSource.NormalDesktopShown() & " " & last)
            v.SendInput(InputCodec.Key(Keys.Escape, 1, True, False)) : v.SendInput(InputCodec.Key(Keys.Escape, 1, False, False))
            Pump(2500)
            Log.Write("After Esc, normal desktop on screen: " & WindowsScreenSource.NormalDesktopShown())
            v.Leave()
            Pump(600)
        End Sub
    End Module

    Public Module Screenshots
        <DllImport("user32.dll")>
        Private Function PrintWindow(hwnd As IntPtr, hdc As IntPtr, flags As UInteger) As Boolean
        End Function

        Private Sub Save(f As Form, folder As String, name As String)
            If Not f.Visible Then
                f.StartPosition = FormStartPosition.Manual
                f.Location = New Point(0, 0)
                f.Show()
            End If
            Pump(700)
            Using bmp As New Bitmap(f.Width, f.Height, PixelFormat.Format32bppArgb)
                Using g As Graphics = Graphics.FromImage(bmp)
                    Dim dc As IntPtr = g.GetHdc()
                    PrintWindow(f.Handle, dc, 2)
                    g.ReleaseHdc(dc)
                End Using
                bmp.Save(Path.Combine(folder, name & ".png"), ImageFormat.Png)
            End Using
            Log.Write("Saved " & name)
        End Sub

        Public Function Run(folder As String) As Integer
            Directory.CreateDirectory(folder)
            AppPaths.OverrideFolder = Path.Combine(folder, "data")
            Dim s As AppSettings = AppSettings.Current
            s.Name = "Nikos"
            s.Recent.Add(New SavedPc With {.Id = "K7P-Q2X-MDA", .Label = "Maria (laptop)", .LastUsed = New DateTime(2026, 12, 23, 18, 40, 0)})
            s.Recent.Add(New SavedPc With {.Id = "R4T-9WC-3HN", .Label = "Office PC", .LastUsed = New DateTime(2026, 12, 21, 9, 5, 0)})
            For Each lang_ As String In {"en", "el"}
                Lang.Use(lang_)
                Dim d As String = Path.Combine(folder, lang_)
                Directory.CreateDirectory(d)
                Dim anchor As New Control()
                Dim h As IntPtr = anchor.Handle
                Dim store As New AccessStore()
                Dim host As New HostCenter(anchor, store)
                host.State = New HostState With {.Id = host.Me_.Id, .Online = True}
                Using f As New MainForm(host, demo:=True)
                    Save(f, d, "01-main")
                End Using
                host.State = New HostState With {.Id = host.Me_.Id, .Online = True, .Connected = True, .PeerName = "Maria", .Permissions = Permission.All}
                Using f As New MainForm(host, demo:=True)
                    Save(f, d, "02-main-connected")
                End Using
                Using f As New ConsentForm("Maria Papadopoulou", "K7P-Q2X-MDA", True)
                    Save(f, d, "03-allow")
                End Using
                Using f As New BannerForm("Maria", True)
                    Save(f, d, "04-bar")
                End Using
                Using f As New PasswordDialog("password", 0)
                    Save(f, d, "05-password")
                End Using
                Using f As New SetPasswordDialog(True)
                    Save(f, d, "06-set-password")
                End Using
                Using f As New SettingsDialog(False)
                    Save(f, d, "07-settings")
                End Using

                ' a real connection to this PC, showing a drawn desktop
                Using engine As New HostEngine(store.LoadIdentity(), store, "Maria (laptop)", New DrawnScreen(), New YesPrompt(), New NoActions()) With {.CompanionPresent = True}
                    Dim serve As FileAgent = Nothing
                    serve = New FileAgent(True, Sub(m)
                                                    Dim t As Task = engine.FromCompanionAsync(Kind.Json, System.Text.Encoding.UTF8.GetBytes(m.ToJsonString()))
                                                End Sub, Function(b) engine.FromCompanionAsync(Kind.File, b))
                    AddHandler engine.CompanionMessage, Sub(k, b) If k = Kind.Json Then serve.OnJson(CType(JsonNode.Parse(System.Text.Encoding.UTF8.GetString(b)), JsonObject))
                    Dim v As ViewerSession = Pair(engine, host.Me_, New Credential())
                    Using f As New ViewerForm("K7P-Q2X-MDA", host.Me_) With {.Demo = True}
                        f.StartPosition = FormStartPosition.Manual
                        f.Location = New Point(0, 0)
                        f.Show()
                        f.Connected(v)
                        v.Start()
                        PumpUntil(Function() f.Canvas.RemoteSize.Width > 0, "the viewer shows the picture")
                        Pump(1500)
                        Save(f, d, "08-viewer")
                        f.GotChat(L("Can you open the printer settings?", "Μπορείς να ανοίξεις τις ρυθμίσεις του εκτυπωτή;"))
                        Save(f, d, "09-viewer-chat")
                        Dim data As String = Path.Combine(AppPaths.DataFolder(), "sample")
                        Directory.CreateDirectory(data)
                        File.WriteAllBytes(Path.Combine(data, "Photo.jpg"), New Byte(2400000) {})
                        File.WriteAllBytes(Path.Combine(data, "Invoice.pdf"), New Byte(184000) {})
                        Dim agent As New FileAgent(False, Sub(m) v.Peer.SendJson(m), Function(b) v.Peer.SendFileAsync(b))
                        AddHandler v.CompanionMessage, Sub(k, b) If k = Kind.Json Then agent.OnJson(CType(JsonNode.Parse(System.Text.Encoding.UTF8.GetString(b)), JsonObject))
                        Using ff As New FilesForm(agent, "Maria (laptop)")
                            Save(ff, d, "10-files")
                        End Using
                    End Using
                End Using
            Next
            Return 0
        End Function

        ''' <summary>An invented desktop for the pictures.</summary>
        Private Class DrawnScreen
            Implements IScreenSource
            Private ReadOnly _f As New RawFrame()

            Public Sub New()
                Using b As New Bitmap(1600, 900, PixelFormat.Format32bppRgb)
                    Using g As Graphics = Graphics.FromImage(b)
                        g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias
                        g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAlias
                        Using br As New Drawing2D.LinearGradientBrush(New Rectangle(0, 0, 1600, 900), Color.FromArgb(14, 116, 144), Color.FromArgb(76, 29, 149), 35.0F)
                            g.FillRectangle(br, 0, 0, 1600, 900)
                        End Using
                        g.FillRectangle(Brushes.White, 380, 130, 860, 560)
                        g.FillRectangle(New SolidBrush(Color.FromArgb(229, 231, 235)), 380, 130, 860, 44)
                        Using t As New Font("Segoe UI", 16), big As New Font("Segoe UI Semibold", 26)
                            g.DrawString("Notes", t, Brushes.Black, 396, 137)
                            g.DrawString("Shopping list", big, Brushes.Black, 420, 200)
                            Dim y As Integer = 270
                            For Each line As String In {"Milk and bread", "Printer paper, A4", "Two light bulbs", "Call the electrician on Monday"}
                                g.DrawEllipse(New Pen(Color.FromArgb(37, 99, 235), 3), 426, y + 8, 18, 18)
                                g.DrawString(line, t, Brushes.Black, 460, y)
                                y += 48
                            Next
                            g.FillRectangle(New SolidBrush(Color.FromArgb(235, 17, 24, 39)), 0, 852, 1600, 48)
                            g.DrawString("18:42", t, Brushes.White, 1520, 859)
                        End Using
                    End Using
                    _f.Resize(1600, 900)
                    Dim d As BitmapData = b.LockBits(New Rectangle(0, 0, 1600, 900), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb)
                    Marshal.Copy(d.Scan0, _f.Data, 0, _f.Data.Length)
                    b.UnlockBits(d)
                End Using
            End Sub
            Public Function Screens() As List(Of ScreenInfo) Implements IScreenSource.Screens
                Return New List(Of ScreenInfo) From {New ScreenInfo With {.Name = "1", .W = 1600, .H = 900, .Primary = True}}
            End Function
            Public Function Capture(screen As ScreenInfo, f As RawFrame) As Boolean Implements IScreenSource.Capture
                f.Resize(1600, 900)
                Buffer.BlockCopy(_f.Data, 0, f.Data, 0, f.Data.Length)
                Return True
            End Function
            Public Function Cursor() As CursorState Implements IScreenSource.Cursor
                Return Nothing
            End Function
            Public Function CursorImage(ByRef hx As Integer, ByRef hy As Integer) As Byte() Implements IScreenSource.CursorImage
                Return Nothing
            End Function
            Public Sub Input(screen As ScreenInfo, data As Byte()) Implements IScreenSource.Input
            End Sub
            Public Sub ReleaseAll() Implements IScreenSource.ReleaseAll
            End Sub
        End Class
    End Module

End Namespace
