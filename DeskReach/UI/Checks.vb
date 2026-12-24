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

        ''' <summary>H.264 between Windows and Android: writes a stream for the Android test, and reads the one Android made (tests\samples).</summary>
        Private Sub CheckSamples(folder As String)
            Dim make As Func(Of Integer, RawFrame) =
                Function(n)
                    Dim f As New RawFrame()
                    f.Resize(640, 480)
                    For y As Integer = 0 To 479
                        For x As Integer = 0 To 639
                            Dim o As Integer = (y * 640 + x) * 4
                            Dim square As Boolean = y >= 200 AndAlso y < 264 AndAlso x >= n * 32 AndAlso x < n * 32 + 64
                            f.Data(o) = CByte(If(square, 40, 200 - n * 10))
                            f.Data(o + 1) = CByte(If(square, 60, 100))
                            f.Data(o + 2) = CByte(If(square, 230, 40 + n * 10))
                            f.Data(o + 3) = 255
                        Next
                    Next
                    Return f
                End Function
            Using e As IVideoEncoder = WindowsH264Encoder.Create(640, 480)
                If e Is Nothing Then
                    Log.Write("No H.264 encoder here")
                Else
                    Using w As New BinaryWriter(File.Create(Path.Combine(folder, "windows-h264.bin")))
                        For i As Integer = 0 To 13
                            Dim p As New Nv12Picture(640, 480)
                            p.FromBgra(make(i), 0, 0, 640, 480)
                            For Each r In e.Encode(p, i, 4000000)
                                w.Write(r.FrameId) : w.Write(r.Data.Length) : w.Write(r.Data)
                            Next
                            Thread.Sleep(30)
                        Next
                    End Using
                End If
            End Using
            Dim sample As String = Environment.GetEnvironmentVariable("DR_ANDROID_SAMPLE")
            If String.IsNullOrEmpty(sample) OrElse Not File.Exists(sample) Then Return
            Dim last As Integer = -1
            Using d As New WindowsH264Decoder(), r As New BinaryReader(File.OpenRead(sample))
                While r.BaseStream.Position < r.BaseStream.Length
                    Dim id As Integer = r.ReadInt32()
                    For Each g In d.Decode(r.ReadBytes(r.ReadInt32()), id)
                        Dim got As New RawFrame(), want As RawFrame = make(g.FrameId)
                        got.Resize(640, 480)
                        g.Picture.ToBgra(got, 0, 0, 640, 480)
                        For Each at As Point In {New Point(600, 400), New Point(g.FrameId * 32 + 32, 232)}
                            For c As Integer = 0 To 2
                                Dim o As Integer = (at.Y * 640 + at.X) * 4 + c
                                If Math.Abs(CInt(got.Data(o)) - want.Data(o)) > 30 Then Throw New Exception("Android's H.264 has wrong colours in picture " & g.FrameId & ": " & got.Data(o) & " instead of " & want.Data(o))
                            Next
                        Next
                        last = g.FrameId
                    Next
                End While
            End Using
            If last < 9 Then Throw New Exception("Android's H.264 stops at picture " & last)
            Log.Write("OK: H.264 from Android, up to picture " & last)
        End Sub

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
            CheckSamples(folder)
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
                PumpUntil(Function() pointer, "the pointer arrives")
                go(box.PointToScreen(New Point(20, 10)))
                v.SendInput(InputCodec.Button(0, True)) : v.SendInput(InputCodec.Button(0, False))
                Pump(300)
                v.SendInput(InputCodec.Key(Keys.LShiftKey, &H2A, True, False))
                v.SendInput(InputCodec.Key(Keys.A, &H1E, True, False)) : v.SendInput(InputCodec.Key(Keys.A, &H1E, False, False))
                v.SendInput(InputCodec.Key(Keys.LShiftKey, &H2A, False, False))
                v.SendInput(InputCodec.Key(Keys.B, &H30, True, False)) : v.SendInput(InputCodec.Key(Keys.B, &H30, False, False))
                PumpUntil(Function() box.Text = "Ab", "typing with Shift")
                v.SendInput(InputCodec.Character("Ω"c))
                PumpUntil(Function() box.Text = "AbΩ", "a letter as text, as phones send it")
                ' H.264: a large moving picture, then still again
                CheckVideo(f, v, folder, scr)
                CheckPaste(engine, v, folder)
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

        <DllImport("user32.dll", CharSet:=CharSet.Unicode)> Private Function FindWindowW(cls As String, title As String) As IntPtr
        End Function
        <DllImport("user32.dll")> Private Function PostMessageW(h As IntPtr, msg As Integer, w As IntPtr, l As IntPtr) As Boolean
        End Function

        ''' <summary>Files copied here arrive as an offer over the line, go on the clipboard, and another program (the Windows shell) pastes them.</summary>
        Private Sub CheckPaste(engine As HostEngine, v As ViewerSession, folder As String)
            Dim from As String = Path.Combine(folder, "copied"), into As String = Path.Combine(folder, "pasted")
            Directory.CreateDirectory(Path.Combine(from, "Φάκελος", "άδειος")) : Directory.CreateDirectory(into)
            Dim big(40 * 1024 * 1024 + 4) As Byte
            Random.Shared.NextBytes(big)
            File.WriteAllBytes(Path.Combine(from, "big.bin"), big)
            File.WriteAllText(Path.Combine(from, "Φάκελος", "α.txt"), "καλημέρα")
            File.WriteAllText(Path.Combine(from, "Φάκελος", "empty.txt"), "")
            Dim old As New DateTime(2020, 5, 17, 10, 20, 30, DateTimeKind.Utc)
            File.SetLastWriteTimeUtc(Path.Combine(from, "big.bin"), old)
            Dim read As Func(Of Byte(), JsonObject) = Function(d) CType(JsonNode.Parse(System.Text.Encoding.UTF8.GetString(d)), JsonObject)
            Dim offers As Integer = 0, bytes As Long = 0
            Dim there As New ClipFiles(Sub(m)
                                           Dim unused As Task = engine.FromCompanionAsync(Kind.Json, System.Text.Encoding.UTF8.GetBytes(m.ToJsonString()))
                                       End Sub, Function(d) engine.FromCompanionAsync(Kind.File, d))
            Dim shelf As New ClipFilesOle(there)
            AddHandler there.Offered, Sub(o)
                                          Interlocked.Increment(offers)
                                          shelf.Show(o)
                                      End Sub
            AddHandler engine.CompanionMessage, Sub(k, d)
                                                    If k = Kind.File Then
                                                        Interlocked.Add(bytes, d.Length)
                                                        there.OnData(d)
                                                    ElseIf k = Kind.Json Then
                                                        there.OnJson(read(d))
                                                    End If
                                                End Sub
            Dim here As New ClipFiles(Sub(m) v.Peer.SendJson(m), Function(d) v.Peer.SendFileAsync(d))
            AddHandler v.CompanionMessage, Sub(k, d) If k = Kind.Json Then here.OnJson(read(d))
            Using sync As New ClipboardSync(Sub(m) v.Peer.SendJson(m), here)
                Clipboard.SetFileDropList(New System.Collections.Specialized.StringCollection() From {Path.Combine(from, "big.bin"), Path.Combine(from, "Φάκελος")})
                PumpUntil(Function() Clipboard.ContainsData("FileGroupDescriptorW"), "copied files are offered on the other PC's clipboard")
                Pump(1000)
                If offers <> 1 Then Throw New Exception("The copy went round: " & offers & " offers")
                If bytes <> 0 Then Throw New Exception("Contents were sent before a paste")
                Dim t0 As Long = Environment.TickCount64
                Dim same As Func(Of String, Boolean) = Function(name)
                                                          Try
                                                              Return File.Exists(Path.Combine(into, name)) AndAlso File.ReadAllBytes(Path.Combine(from, name)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(into, name)))
                                                          Catch ex As IOException
                                                              Return False
                                                          End Try
                                                      End Function
                Dim shell As Process = Process.Start(New ProcessStartInfo("explorer.exe", """" & into & """") With {.UseShellExecute = False})
                Try
                    Dim w As IntPtr = IntPtr.Zero
                    PumpUntil(Function()
                                  w = FindWindowW("CabinetWClass", Nothing)
                                  Return w <> IntPtr.Zero
                              End Function, "an Explorer window opens", 40)
                    Pump(3000)
                    Win32.SetForegroundWindow(w)
                    Pump(1000)
                    Dim key As Action(Of Keys, Integer, Boolean) = Sub(k, scan, down) v.SendInput(InputCodec.Key(k, scan, down, False))
                    t0 = Environment.TickCount64
                    key(Keys.LControlKey, &H1D, True) : key(Keys.V, &H2F, True) : key(Keys.V, &H2F, False) : key(Keys.LControlKey, &H1D, False)
                    PumpUntil(Function() same("big.bin"), "Ctrl+V in Explorer pastes a big file", 40)
                    Log.Write("Pasted after " & (Environment.TickCount64 - t0) & " ms")
                    PumpUntil(Function() same("Φάκελος\α.txt") AndAlso same("Φάκελος\empty.txt") AndAlso Directory.Exists(Path.Combine(into, "Φάκελος", "άδειος")), "a folder is pasted with everything in it")
                Finally
                    Save(v.Decoder, Path.Combine(folder, "pasted.png"))
                    For Each e As String In Directory.GetFileSystemEntries(into, "*", SearchOption.AllDirectories)
                        Log.Write("  pasted: " & Path.GetRelativePath(into, e))
                    Next
                    PostMessageW(FindWindowW("CabinetWClass", Nothing), &H10, IntPtr.Zero, IntPtr.Zero)
                End Try
                If Math.Abs((File.GetLastWriteTimeUtc(Path.Combine(into, "big.bin")) - old).TotalSeconds) > 2 Then Log.Write("NOTE: the date of the pasted file is " & File.GetLastWriteTimeUtc(Path.Combine(into, "big.bin")))
            End Using
            there.Dispose() : shelf.Dispose()
            PumpUntil(Function() Not Clipboard.ContainsData("FileGroupDescriptorW"), "the files leave the clipboard at the end")
            Directory.Delete(from, True) : Directory.Delete(into, True)
        End Sub

        ''' <summary>The whole window moves for a few seconds; what arrives must be H.264, quick, and exact again at the end.</summary>
        Private Sub CheckVideo(f As Form, v As ViewerSession, folder As String, scr As Rectangle)
            If VideoCodecs.TryDecoder() Is Nothing Then Throw New Exception("No H.264 decoder")
            Dim old As Rectangle = f.Bounds
            Dim w As Integer = scr.Width - 60, h As Integer = scr.Height - 160
            Dim t0 As Long = Environment.TickCount64
            Dim pic As New Bitmap(w, h, PixelFormat.Format32bppRgb)
            Dim film As New PictureBox() With {.Dock = DockStyle.Fill, .Image = pic}
            f.Bounds = New Rectangle(20, 20, w, h)
            f.Controls.Add(film)
            film.BringToFront()
            Dim draw As Action = Sub()
                                     Dim t As Single = (Environment.TickCount64 - t0) / 10.0F
                                     Using g As Graphics = Graphics.FromImage(pic)
                                         Using b As New Drawing2D.LinearGradientBrush(New RectangleF(-1, -1, w + 2, h + 2), Color.FromArgb(20, 90, 160), Color.FromArgb(200, 90, 40), t Mod 360)
                                             g.FillRectangle(b, 0, 0, w, h)
                                         End Using
                                         For i As Integer = 0 To 11
                                             g.FillEllipse(If(i Mod 2 = 0, Brushes.Gold, Brushes.White), CSng(w / 2 + Math.Cos(t / 30 + i) * w / 3), CSng(h / 2 + Math.Sin(t / 22 + i * 2) * h / 3), 60, 60)
                                         Next
                                     End Using
                                     film.Refresh()
                                 End Sub
            Dim run As Func(Of Integer, (Fps As Double, Kbit As Double, Video As Integer, Drawn As Double)) =
                Function(ms)
                    Dim pictures As Integer = 0, bytes As Long = 0, video As Integer = 0
                    Dim count As PeerCounter = Sub(p, k, d)
                                                   If k <> Kind.Video Then Return
                                                   Interlocked.Add(bytes, d.Length)
                                                   If d(4) = 1 Then Interlocked.Increment(pictures)
                                                   If d(5) = 2 Then Interlocked.Increment(video)
                                               End Sub
                    Dim h1 As New PeerConnection.ReceivedEventHandler(Sub(p, k, d) count(p, k, d))
                    AddHandler v.Peer.Received, h1
                    Dim start As Long = Environment.TickCount64
                    Dim drawn As Integer = 0
                    While Environment.TickCount64 - start < ms
                        draw()
                        drawn += 1
                        Pump(5)
                    End While
                    RemoveHandler v.Peer.Received, h1
                    Dim s As Double = (Environment.TickCount64 - start) / 1000.0
                    Return (pictures / s, bytes * 8 / 1000 / s, video, drawn / s)
                End Function
            Speed()
            v.SetVideo(False)
            Pump(500)
            Dim jpeg = run(4000)
            v.SetVideo(True)
            PumpUntil(Function()
                          draw()
                          Return v.Codec <> "JPEG"
                      End Function, "an H.264 encoder is ready")
            Dim h264 = run(5000)
            Save(v.Decoder, Path.Combine(folder, "moving.png"))
            Log.Write("Moving picture " & w & "x" & h & ": JPEG " & jpeg.Fps.ToString("0.0") & " per second, " & (jpeg.Kbit / 1000).ToString("0.0") & " Mbit/s; " & v.Codec & " " & h264.Fps.ToString("0.0") & " per second, " & (h264.Kbit / 1000).ToString("0.0") & " Mbit/s (drawn " & h264.Drawn.ToString("0.0") & " per second)")
            If h264.Video = 0 Then Throw New Exception("No H.264 pictures arrived")
            Pump(2500)
            Dim worst As Integer = 0
            Dim at As Point = film.PointToScreen(New Point(0, 0))
            SyncLock v.Decoder.Gate
                For y As Integer = 40 To h - 80 Step 7
                    For x As Integer = 20 To w - 60 Step 7
                        Dim c As Color = pic.GetPixel(x, y)
                        Dim o As Integer = ((at.Y + y - scr.Y) * v.Decoder.Frame.Width + at.X + x - scr.X) * 4
                        Dim d As Byte() = v.Decoder.Frame.Data
                        worst = Math.Max(worst, Math.Max(Math.Abs(CInt(c.B) - d(o)), Math.Max(Math.Abs(CInt(c.G) - d(o + 1)), Math.Abs(CInt(c.R) - d(o + 2)))))
                    Next
                Next
            End SyncLock
            Log.Write("Largest difference once it is still: " & worst & " of 255")
            If worst > 40 Then Throw New Exception("The picture did not become sharp again")
            f.Controls.Remove(film)
            film.Dispose()
            pic.Dispose()
            f.Bounds = old
            Pump(300)
        End Sub
        ''' <summary>How long each step takes for a full 1920x1080 picture.</summary>
        Private Sub Speed()
            Dim r As New RawFrame()
            r.Resize(1920, 1080)
            Dim n12 As New Nv12Picture(1920, 1080)
            Dim src As New WindowsScreenSource(False)
            Dim screen As ScreenInfo = src.Screens()(0)
            Dim shot As New RawFrame(), classic As New RawFrame()
            For i As Integer = 1 To 10
                src.Capture(screen, shot)
                Pump(60)
            Next
            Dim quick As Boolean = src.IsFast
            Using e As IVideoEncoder = WindowsH264Encoder.Create(1920, 1080), d As New WindowsH264Decoder()
                Dim w(4) As System.Diagnostics.Stopwatch
                For i As Integer = 0 To 4
                    w(i) = New System.Diagnostics.Stopwatch()
                Next
                For n As Integer = 1 To 40
                    For i As Integer = 0 To r.Data.Length - 1 Step 4
                        r.Data(i) = CByte((i \ 64 + n * 3) And 255) : r.Data(i + 1) = CByte((i \ 30720 + n) And 255) : r.Data(i + 2) = 90
                    Next
                    w(0).Start() : src.Capture(screen, shot) : w(0).Stop()
                    Pump(20)
                    w(1).Start() : Parallel.For(0, 17, Sub(k) n12.FromBgra(r, 0, k * 64, 1920, 64)) : w(1).Stop()
                    w(2).Start() : Dim got = e.Encode(n12, n, 10000000) : w(2).Stop()
                    For Each g In got
                        w(3).Start() : Dim back = d.Decode(g.Data, g.FrameId) : w(3).Stop()
                        For Each b In back
                            w(4).Start() : Parallel.For(0, 17, Sub(k) b.Picture.ToBgra(r, 0, k * 64, 1920, 64)) : w(4).Stop()
                        Next
                    Next
                Next
                Log.Write("Milliseconds per picture: capture " & screen.W & "x" & screen.H & " " & (w(0).ElapsedMilliseconds / 40).ToString("0.0") & "; 1920x1080: convert " & (w(1).ElapsedMilliseconds / 40).ToString("0.0") & ", encode " &
                          (w(2).ElapsedMilliseconds / 40).ToString("0.0") & " (" & e.Name & "), decode " & (w(3).ElapsedMilliseconds / 40).ToString("0.0") & ", convert back " & (w(4).ElapsedMilliseconds / 40).ToString("0.0") & " on " & Environment.ProcessorCount & " cores")
                src.Capture(screen, shot)
                src.AllowFast = False
                src.Capture(screen, classic)
                Dim off As Integer = 0
                For i As Integer = 0 To shot.Data.Length - 1 Step 4
                    If Math.Abs(CInt(shot.Data(i + 1)) - classic.Data(i + 1)) > 8 Then off += 1
                Next
                Log.Write("Quick capture through the graphics card: " & quick & "; pixels that differ from the classic way: " & (off * 400.0 / shot.Data.Length).ToString("0.00") & " %")
                If quick AndAlso off * 400.0 / shot.Data.Length > 3 Then Throw New Exception("The quick capture gives a different picture")
            End Using
            src.ReleaseAll()
            src.Dispose()
        End Sub
        Private Delegate Sub PeerCounter(p As PeerConnection, k As Byte, d As Byte())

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
            s.Recent.Add(New SavedPc With {.Id = "4820 7316", .Label = "Maria (laptop)", .LastUsed = New DateTime(2026, 12, 23, 18, 40, 0)})
            s.Recent.Add(New SavedPc With {.Id = "5167 2094", .Label = "Office PC", .LastUsed = New DateTime(2026, 12, 21, 9, 5, 0)})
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
                Using f As New ConsentForm("Maria Papadopoulou", "4820 7316", True)
                    Save(f, d, "03-allow")
                End Using
                Using f As New BannerForm("Maria", True)
                    Save(f, d, "04-bar")
                End Using
                Using f As BannerForm = BannerForm.Ended("left", "Maria")
                    Save(f, d, "13-ended")
                End Using
                Using f As New PasswordDialog("password", 0)
                    Save(f, d, "05-password")
                End Using
                Using f As New SetPasswordDialog(True)
                    Save(f, d, "06-set-password")
                End Using
                Using f As New AndroidDialog()
                    Save(f, d, "12-android")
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
                    Using f As New ViewerForm("4820 7316", host.Me_) With {.Demo = True}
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

                ' the same with a phone on the other side
                Dim phone As New DrawnScreen(True)
                Using engine As New HostEngine(store.LoadIdentity(), store, "Galaxy S25", phone, New YesPrompt(), New NoActions()) With {.CompanionPresent = True, .Platform = "android"}
                    Dim v As ViewerSession = Pair(engine, host.Me_, New Credential())
                    Using f As New ViewerForm("7391 0452", host.Me_) With {.Demo = True}
                        f.StartPosition = FormStartPosition.Manual
                        f.Location = New Point(0, 0)
                        f.Show()
                        f.Connected(v)
                        v.Start()
                        PumpUntil(Function() f.Canvas.RemoteSize.Width > 0, "the viewer shows the phone")
                        Pump(1500)
                        Save(f, d, "11-viewer-phone")
                        phone.Inputs.Clear()
                        f.Canvas.TestKeys("Ωa", Keys.Back)
                        PumpUntil(Function() phone.Inputs.Count >= 4, "typing reaches the phone")
                        Dim got As String = String.Join(" ", phone.Inputs.Select(Function(b) Convert.ToHexString(b)))
                        If Not got.StartsWith("05A9030000", StringComparison.Ordinal) OrElse Not got.Contains(" 0561000000") OrElse Not got.Contains(" 0408000000") Then Throw New Exception("Wrong keys for the phone: " & got)
                    End Using
                End Using
            Next
            Return 0
        End Function

        ''' <summary>An invented desktop for the pictures.</summary>
        Private Class DrawnScreen
            Implements IScreenSource
            Private ReadOnly _f As New RawFrame()
            Public ReadOnly Inputs As New List(Of Byte())

            Public Sub New(Optional phone As Boolean = False)
                If phone Then
                    DrawPhone()
                    Return
                End If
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
            Private Sub DrawPhone()
                Using b As New Bitmap(540, 1200, PixelFormat.Format32bppRgb)
                    Using g As Graphics = Graphics.FromImage(b), t As New Font("Segoe UI", 15), big As New Font("Segoe UI Semibold", 26)
                        g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias
                        g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAlias
                        g.Clear(Color.FromArgb(241, 245, 249))
                        g.DrawString("18:42", t, Brushes.Black, 24, 12)
                        g.DrawString("Settings", big, Brushes.Black, 24, 90)
                        Dim y As Integer = 190
                        For Each line As String In {"Wi-Fi", "Bluetooth", "Notifications", "Display", "Sound", "Battery", "Privacy"}
                            g.FillRectangle(Brushes.White, 20, y, 500, 96)
                            g.FillEllipse(New SolidBrush(Color.FromArgb(37, 99, 235)), 40, y + 26, 44, 44)
                            g.DrawString(line, t, Brushes.Black, 106, y + 32)
                            y += 108
                        Next
                    End Using
                    _f.Resize(540, 1200)
                    Dim d As BitmapData = b.LockBits(New Rectangle(0, 0, 540, 1200), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb)
                    Marshal.Copy(d.Scan0, _f.Data, 0, _f.Data.Length)
                    b.UnlockBits(d)
                End Using
            End Sub
            Public Function Screens() As List(Of ScreenInfo) Implements IScreenSource.Screens
                Return New List(Of ScreenInfo) From {New ScreenInfo With {.Name = "1", .W = _f.Width, .H = _f.Height, .Primary = True}}
            End Function
            Public Function Capture(screen As ScreenInfo, f As RawFrame) As Boolean Implements IScreenSource.Capture
                f.Resize(_f.Width, _f.Height)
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
                Inputs.Add(data)
            End Sub
            Public Sub ReleaseAll() Implements IScreenSource.ReleaseAll
            End Sub
        End Class
    End Module

End Namespace
