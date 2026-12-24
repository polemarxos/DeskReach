Option Strict On
Imports System.Collections.Generic
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>The window with the other PC's screen.</summary>
    Public Class ViewerForm
        Inherits Form

        Public ReadOnly Property TargetId As String
        Public ReadOnly Property IsConnected As Boolean
            Get
                Return _session IsNot Nothing
            End Get
        End Property
        Private ReadOnly _me As Identity
        Private ReadOnly _bar As New FlowLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .AutoSizeMode = AutoSizeMode.GrowAndShrink, .WrapContents = True, .BackColor = Theme.Surface, .Padding = New Padding(8, 6, 8, 6)}
        Private ReadOnly _scroll As New Panel() With {.Dock = DockStyle.Fill, .BackColor = Color.Black}
        Public ReadOnly Property Canvas As New ScreenCanvas() With {.Dock = DockStyle.Fill}
        Private ReadOnly _message As New Label() With {.AutoSize = False, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleCenter, .Font = Theme.TitleFont, .ForeColor = Theme.Text, .BackColor = Theme.Bg, .Padding = New Padding(60)}
        Private ReadOnly _retry As New FlatButton() With {.Kind = ButtonStyle.Primary, .Size = New Size(170, 40), .Visible = False}
        Private ReadOnly _hint As New Label() With {.AutoSize = False, .Dock = DockStyle.Bottom, .Height = 36, .TextAlign = ContentAlignment.MiddleCenter, .Visible = False, .ForeColor = Color.Black, .BackColor = Theme.Amber}
        Private ReadOnly _chat As New ChatView() With {.Dock = DockStyle.Right, .Width = 300, .Visible = False}
        Private ReadOnly _status As New Label() With {.AutoSize = True, .ForeColor = Theme.Muted, .Font = Theme.SmallFont, .Margin = New Padding(10, 10, 4, 0)}
        Private ReadOnly _timer As New System.Windows.Forms.Timer() With {.Interval = 1000}
        Private ReadOnly _edge As New System.Windows.Forms.Timer() With {.Interval = 150}
        Private ReadOnly _bScreen, _bView, _bFull, _bFiles, _bChat, _bSound, _bMic, _bMore, _bEnd, _bBack, _bHome, _bRecent As FlatButton
        Private _session As ViewerSession
        Private _cts As New CancellationTokenSource()
        Private _files As FileAgent
        Private _filesForm As FilesForm
        Private _clip As ClipboardSync
        Private _audio As AudioHub
        Private _password As String
        Private _ticket As Byte()
        Private _soundOn As Boolean
        Private _full As Boolean
        Private _before As FormWindowState
        Private _quality As Integer
        Private _closing As Boolean
        Private _menuOpen As Boolean
        Private _name As String = ""

        Public Sub New(targetId As String, me_ As Identity)
            Me.TargetId = targetId
            _me = me_
            SuspendLayout()
            Theme.ApplyForm(Me)
            Text = targetId & " - DeskReach"
            AutoScaleMode = AutoScaleMode.Dpi
            AutoScaleDimensions = New SizeF(96.0F, 96.0F)
            StartPosition = FormStartPosition.CenterScreen
            ClientSize = New Size(1250, 750)
            MinimumSize = New Size(640, 420)
            KeyPreview = False

            _bBack = Button(Theme.IcoBack, L("Back", "Πίσω"), 84)
            _bHome = Button(Theme.IcoHome, L("Home", "Αρχική"), 92)
            _bRecent = Button(Theme.IcoRecent, L("Recent", "Πρόσφατα"), 112)
            _bScreen = Button(Theme.IcoMonitor, L("Screen 1", "Οθόνη 1"), 112)
            _bView = Button(Theme.IcoSettings, L("View", "Προβολή"), 104)
            _bFull = Button(Theme.IcoFullScreen, L("Full screen", "Πλήρης οθόνη"), 134)
            _bFiles = Button(Theme.IcoFolder, L("Files", "Αρχεία"), 96)
            _bChat = Button(Theme.IcoChat, "Chat", 84)
            _bSound = Button(Theme.IcoVolume, L("Sound", "Ήχος"), 90)
            _bMic = Button(Theme.IcoMic, L("Voice", "Φωνή"), 90)
            _bMore = Button(Theme.IcoMore, L("More", "Άλλα"), 86)
            _bEnd = Button("", L("Disconnect", "Αποσύνδεση"), 116)
            _bEnd.Kind = ButtonStyle.Danger
            _bar.Controls.Add(_status)
            _scroll.Controls.Add(Canvas)
            _message.Controls.Add(_retry)
            _scroll.Controls.Add(_message)
            _message.BringToFront()
            Controls.Add(_scroll)
            Controls.Add(_chat)
            Controls.Add(_hint)
            Controls.Add(_bar)
            ResumeLayout(True)

            AddHandler _message.Resize, Sub() _retry.Location = New Point((_message.Width - _retry.Width) \ 2, _message.Height \ 2 + Theme.Px(Me, 90))
            AddHandler _retry.Click, Sub() Begin(False)
            AddHandler _bBack.Click, Sub() PhoneButton(1)
            AddHandler _bHome.Click, Sub() PhoneButton(2)
            AddHandler _bRecent.Click, Sub() PhoneButton(3)
            ShowPhone(False)
            AddHandler _bScreen.Click, Sub() PickScreen()
            AddHandler _bView.Click, Sub() ViewMenu()
            AddHandler _bFull.Click, Sub() SetFull(Not _full)
            AddHandler _bFiles.Click, Sub() OpenFiles()
            AddHandler _bChat.Click, Sub()
                                         _chat.Visible = Not _chat.Visible
                                         _bChat.Active = _chat.Visible
                                         _bChat.Invalidate()
                                         If _chat.Visible Then _chat.FocusBox() Else Canvas.Focus()
                                     End Sub
            AddHandler _bSound.Click, Sub() SetSound(Not _soundOn)
            AddHandler _bMic.Click, Sub()
                                        If _audio Is Nothing Then Return
                                        If Not _audio.SetMic(Not _audio.MicOn) Then Hint(L("No microphone was found.", "Δεν βρέθηκε μικρόφωνο."), 4)
                                        _bMic.Active = _audio.MicOn
                                        _bMic.Invalidate()
                                    End Sub
            AddHandler _bMore.Click, Sub() MoreMenu()
            AddHandler _bEnd.Click, Sub() Close()
            AddHandler _chat.SendText, Sub(t)
                                           Dim m As JsonObject = Json.Msg("chat")
                                           m("text") = t
                                           _session?.Peer.SendJson(m)
                                       End Sub
            AddHandler Canvas.InputMade, Sub(d) _session?.SendInput(d)
            AddHandler Canvas.LeaveFullScreen, Sub() SetFull(False)
            AddHandler Canvas.RemoteSizeChanged, Sub() LayoutCanvas()
            AddHandler _timer.Tick, Sub() Tick()
            AddHandler _closeTimer.Tick, Sub() CloseTick()
            AddHandler _edge.Tick, Sub() ShowBarAtEdge()
            Canvas.AllowDrop = True
            AddHandler Canvas.DragEnter, Sub(s, e) e.Effect = If(e.Data.GetDataPresent(DataFormats.FileDrop) AndAlso MayFiles(), DragDropEffects.Copy, DragDropEffects.None)
            AddHandler Canvas.DragDrop, Sub(s, e)
                                            Dim list As String() = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
                                            If list Is Nothing OrElse Not MayFiles() Then Return
                                            OpenFiles()
                                            _filesForm.SendToDownloads(list)
                                        End Sub
            Enable(False)
        End Sub

        ''' <summary>A phone has Back, Home and Recent apps instead of screens and sound.</summary>
        Private Sub ShowPhone(v As Boolean)
            _bBack.Visible = v : _bHome.Visible = v : _bRecent.Visible = v
            _bScreen.Visible = Not v : _bSound.Visible = Not v
            Canvas.Phone = v
        End Sub

        Private Sub PhoneButton(n As Integer)
            _session?.SendInput(InputCodec.Phone(n))
            Canvas.Focus()
        End Sub

        Private Function Button(glyph As String, text As String, w As Integer) As FlatButton
            Dim b As New FlatButton() With {.Glyph = glyph, .Text = text, .Size = New Size(w, 34), .Margin = New Padding(2), .Kind = ButtonStyle.Ghost}
            _bar.Controls.Add(b)
            Return b
        End Function

        Protected Overrides Sub OnShown(e As EventArgs)
            MyBase.OnShown(e)
            If Not Demo Then Begin(False)
        End Sub
        Public Property Demo As Boolean

        Private Sub Enable(v As Boolean)
            Dim p As Permission = If(_session Is Nothing, Permission.None, _session.Permissions)
            Dim comp As Boolean = v AndAlso _session IsNot Nothing AndAlso _session.CompanionPresent
            _bScreen.Enabled = v : _bView.Enabled = v : _bFull.Enabled = v : _bMore.Enabled = v
            _bBack.Enabled = v AndAlso Canvas.CanControl : _bHome.Enabled = _bBack.Enabled : _bRecent.Enabled = _bBack.Enabled
            _bFiles.Enabled = comp AndAlso (p And Permission.Files) <> 0
            _bSound.Enabled = comp AndAlso (p And Permission.Sound) <> 0
            _bChat.Enabled = comp : _bMic.Enabled = comp
        End Sub

        Private Sub Message(text As String, Optional retry As String = Nothing)
            _message.Text = text
            _message.Visible = True
            _retry.Visible = retry IsNot Nothing
            If retry IsNot Nothing Then _retry.Text = retry
        End Sub

        Private _hintUntil As Long
        Private Sub Hint(text As String, seconds As Integer)
            _hint.Text = text
            _hint.Visible = text <> ""
            _hintUntil = If(seconds > 0, Environment.TickCount64 + seconds * 1000, Long.MaxValue)
        End Sub

        ' ---------- connecting ----------

        Private Async Sub Begin(coming As Boolean, Optional seconds As Integer = 0)
            _closeTimer.Stop()
            EndedText = ""
            _cts = New CancellationTokenSource()
            Dim ct As CancellationToken = _cts.Token
            Dim until As Long = Environment.TickCount64 + seconds * 1000L
            Enable(False)
            While True
                Dim failed As ConnectException = Nothing
                Try
                    Dim s As AppSettings = AppSettings.Current
                    Dim show As Action(Of String) = Sub(p) SafeBeginInvoke(Me, Sub() If Not coming AndAlso Not ct.IsCancellationRequested Then Message(StepText(p)))
                    Dim peer As PeerConnection = Await Task.Run(Function() Connector.ConnectAsync(TargetId, _me, s.Name, s.SignalServer, show, ct))
                    Dim known As SavedPc = s.Recent.Find(Function(x) x.Id = TargetId)
                    If known IsNot Nothing AndAlso known.Key <> "" AndAlso known.Key <> peer.PeerKey Then
                        peer.Close("another key")
                        Throw New ConnectException("identity", "The key of this address has changed.")
                    End If
                    Dim v As ViewerSession = Await ViewerSession.SignInAsync(peer, Function(pw, last, wait) Choose(coming, pw, last, wait), show, ct, AppSettings.Current.UseH264)
                    If ct.IsCancellationRequested Then
                        v.Leave()
                        Return
                    End If
                    Connected(v)
                    Return
                Catch ex As OperationCanceledException
                    If Not _closing Then Close()
                    Return
                Catch ex As ConnectException
                    failed = ex
                Catch ex As Exception
                    Log.Write("Connecting failed", ex)
                    failed = New ConnectException("lost", ex.Message, ex)
                End Try
                If coming AndAlso Environment.TickCount64 < until AndAlso (failed.Code = "offline" OrElse failed.Code = "lost" OrElse failed.Code = "server" OrElse failed.Code = "blocked" OrElse failed.Code = "busy") Then
                    Try
                        Await Task.Delay(3000, ct)
                    Catch
                        Return
                    End Try
                    Continue While
                End If
                Message(Explain(failed.Code, failed.Message), L("Try again", "Δοκίμασε ξανά"))
                Return
            End While
        End Sub

        Private Shared Function StepText(p As String) As String
            Select Case p
                Case "prepare", "search" : Return L("Looking for the other device...", "Αναζήτηση της άλλης συσκευής...")
                Case "connect" : Return L("Found it. Opening a direct connection...", "Βρέθηκε. Άνοιγμα απευθείας σύνδεσης...")
                Case "secure" : Return L("Checking that it is the right device...", "Έλεγχος ότι είναι η σωστή συσκευή...")
                Case Else : Return L("Waiting for someone to press Allow there...", "Αναμονή να πατήσει κάποιος Αποδοχή εκεί...")
            End Select
        End Function

        ''' <summary>Which key to use: the ticket when coming back, the password typed before, or ask.</summary>
        Private Function Choose(coming As Boolean, canPassword As Boolean, last As String, wait As Integer) As Task(Of Credential)
            If coming AndAlso _ticket IsNot Nothing Then
                Dim t As New Credential With {.How = "ticket", .Ticket = _ticket}
                _ticket = Nothing
                Return Task.FromResult(t)
            End If
            If canPassword AndAlso _password IsNot Nothing AndAlso last <> "password" AndAlso wait = 0 Then Return Task.FromResult(New Credential With {.How = "password", .Password = _password})
            If Not canPassword Then Return Task.FromResult(New Credential())
            Dim r As New TaskCompletionSource(Of Credential)()
            BeginInvoke(Sub()
                            Using d As New PasswordDialog(last, wait)
                                d.ShowDialog(Me)
                                _password = If(d.Result IsNot Nothing AndAlso d.Result.How = "password", d.Result.Password, Nothing)
                                r.TrySetResult(d.Result)
                            End Using
                        End Sub)
            Return r.Task
        End Function

        Public Sub Connected(v As ViewerSession)
            _session = v
            _ticket = v.Ticket
            _name = v.Peer.PeerName
            If Not Demo Then AppSettings.Current.Remember(TargetId, _name, v.Peer.PeerKey)
            Dim saved As SavedPc = AppSettings.Current.Recent.Find(Function(x) x.Id = TargetId)
            Text = If(saved Is Nothing OrElse saved.Label = "", _name, saved.Label) & " - DeskReach"
            Canvas.CanControl = (v.Permissions And Permission.Control) <> 0
            Canvas.Decoder = v.Decoder
            ShowPhone(v.IsPhone)
            _files = New FileAgent(False, Sub(m) v.Peer.SendJson(m), Function(d) v.Peer.SendFileAsync(d))
            _audio = New AudioHub(Sub(d) v.Peer.Send(Kind.Voice, d), Sub(d)
                                                                     End Sub)
            Dim clipFiles As ClipFiles = Nothing
            If (v.Permissions And Permission.Clipboard) <> 0 Then
                Const both As Permission = Permission.Clipboard Or Permission.Files
                If (v.Permissions And both) = both AndAlso Not v.IsPhone Then clipFiles = New ClipFiles(Sub(m) v.Peer.SendJson(m), Function(d) v.Peer.SendFileAsync(d))
                Dim clip As New ClipboardSync(Sub(m) v.Peer.SendJson(m), clipFiles) With {.Enabled = AppSettings.Current.SyncClipboard}
                _clip = clip
                If clipFiles IsNot Nothing Then
                    AddHandler clipFiles.Offered, Sub(o) SafeBeginInvoke(Me, Sub() If _clip Is clip Then clip.Receive(o))
                    AddHandler clipFiles.Problem, Sub(t) SafeBeginInvoke(Me, Sub() If _clip Is clip Then Hint(t, 8))
                End If
            End If
            Dim files As FileAgent = _files, audio As AudioHub = _audio
            AddHandler v.ScreenUpdated, Sub(u)
                                            Canvas.Mark(u)
                                            If u.SizeChanged OrElse _message.Visible Then SafeBeginInvoke(Me, Sub() If _session Is v Then _message.Visible = False)
                                        End Sub
            AddHandler v.Notice, Sub(m) SafeBeginInvoke(Me, Sub() If _session Is v Then OnNotice(m))
            AddHandler v.CompanionMessage,
                Sub(k, d)
                    If k = Kind.File Then
                        If clipFiles Is Nothing OrElse Not clipFiles.OnData(d) Then files.OnData(d)
                    ElseIf k = Kind.Voice Then
                        audio.PlayVoice(d)
                    ElseIf k = Kind.Sound Then
                        If _soundOn Then audio.PlaySound(d)
                    Else
                        Dim m As JsonObject = CType(JsonNode.Parse(Encoding.UTF8.GetString(d)), JsonObject)
                        Select Case Json.Str(m, "t")
                            Case "chat" : SafeBeginInvoke(Me, Sub() GotChat(Json.Str(m, "text")))
                            Case "clip" : SafeBeginInvoke(Me, Sub() _clip?.Receive(m))
                            Case Else : If clipFiles Is Nothing OrElse Not clipFiles.OnJson(m) Then files.OnJson(m)
                        End Select
                    End If
                End Sub
            AddHandler v.Closed, Sub(r) SafeBeginInvoke(Me, Sub() Lost(v, r))
            If Not Demo Then v.Start()
            If _quality <> 0 Then v.Command("quality", _quality)
            Dim want As Boolean = _soundOn
            _soundOn = False
            If want Then SetSound(True)
            Enable(True)
            _timer.Start()
            Hint(If(Canvas.CanControl, "", L("View only: you can see it but not control it.", "Μόνο προβολή: βλέπεις αλλά δεν χειρίζεσαι.")), 8)
            Canvas.Focus()
        End Sub

        Private Sub Lost(v As ViewerSession, reason As String)
            If _session IsNot v Then Return
            Log.Write("Session ended: " & reason & " " & v.Goodbye)
            EndSession()
            If _closing Then Return
            If v.Goodbye = "stopped" Then
                SetFull(False)
                EndedText = _name & L(" ended the connection.", ": τερμάτισε τη σύνδεση.")
                Media.SystemSounds.Asterisk.Play()
                _closeIn = 8
                CloseTick()
                _closeTimer.Start()
            ElseIf v.Goodbye = "restart" Then
                Message(L("The other PC is restarting. It will be back here by itself...", "Το άλλο PC κάνει επανεκκίνηση. Θα ξανασυνδεθεί μόνο του..."))
                Begin(True, 840)
            Else
                Message(L("The connection was lost. Coming back...", "Η σύνδεση χάθηκε. Επανασύνδεση..."))
                Begin(True, If(v.IsPhone, 50, 270))
            End If
        End Sub

        ''' <summary>Set when the other person ended the connection; the main window shows it too.</summary>
        Public Property EndedText As String = ""
        Private ReadOnly _closeTimer As New System.Windows.Forms.Timer() With {.Interval = 1000}
        Private _closeIn As Integer

        ''' <summary>The connection is over, so the window goes too, unless the user wants to connect again.</summary>
        Private Sub CloseTick()
            If _closeIn <= 0 Then
                _closeTimer.Stop()
                Close()
                Return
            End If
            Message(EndedText & vbCrLf & vbCrLf & L("This window closes in " & _closeIn & " s", "Το παράθυρο κλείνει σε " & _closeIn & " δευτ."), L("Connect again", "Νέα σύνδεση"))
            _closeIn -= 1
        End Sub

        Private Sub EndSession()
            _timer.Stop()
            Canvas.DropKeys()
            _session = Nothing
            _files?.Dispose() : _files = Nothing
            _clip?.Dispose() : _clip = Nothing
            _audio?.Dispose() : _audio = Nothing
            _bMic.Active = False : _bMic.Invalidate()
            _filesForm?.Close()
            Hint("", 0)
            Enable(False)
        End Sub

        Private Sub OnNotice(m As JsonObject)
            Select Case Json.Str(m, "t")
                Case "screens"
                    _bScreen.Text = L("Screen ", "Οθόνη ") & (_session.CurrentScreen + 1)
                Case "cur"
                    Dim png As String = Json.Str(m, "png")
                    Canvas.SetPointer(If(png = "", Nothing, Convert.FromBase64String(png)), CInt(Json.Int(m, "hx")), CInt(Json.Int(m, "hy")), CInt(Json.Int(m, "x")), CInt(Json.Int(m, "y")), Json.Bool(m, "v"))
                Case "blocked"
                    If Json.Bool(m, "v") AndAlso _session.IsPhone Then
                        Hint(L("That phone's screen can't be shown right now.", "Η οθόνη εκείνου του κινητού δεν φαίνεται τώρα."), 0)
                    ElseIf Json.Bool(m, "v") Then
                        Hint(L("That PC shows an administrator question or is locked. Someone there must answer it, or turn on Administrator windows.",
                               "Εκείνο το PC δείχνει ερώτηση διαχειριστή ή είναι κλειδωμένο. Πρέπει να απαντήσει κάποιος εκεί ή να ανοίξει τα Παράθυρα διαχειριστή."), 0)
                    Else
                        Hint("", 0)
                    End If
                Case "comp"
                    Enable(True)
                    If Json.Bool(m, "v") AndAlso _soundOn Then
                        _soundOn = False
                        SetSound(True)
                    End If
            End Select
        End Sub

        Public Sub GotChat(text As String)
            _chat.Add(_name, If(text.Length > 4000, text.Substring(0, 4000), text), False)
            If Not _chat.Visible Then
                _chat.Visible = True
                _bChat.Active = True
                _bChat.Invalidate()
            End If
        End Sub

        Private Sub Tick()
            If _session Is Nothing Then Return
            _status.Text = _session.PingMs & " ms" & If(_session.Peer.Via.Contains("UDP"), "  UDP", "  TCP") & "  " & _session.Codec
            If Environment.TickCount64 > _hintUntil Then Hint("", 0)
        End Sub

        ' ---------- toolbar ----------

        Private Sub ShowMenu(b As FlatButton, ParamArray items As (Text As String, Checked As Boolean, Run As Action)())
            Dim m As New ContextMenuStrip()
            For Each i In items
                If i.Run Is Nothing Then
                    m.Items.Add(New ToolStripSeparator())
                Else
                    Dim run As Action = i.Run
                    Dim t As New ToolStripMenuItem(i.Text, Nothing, Sub() run()) With {.Checked = i.Checked}
                    m.Items.Add(t)
                End If
            Next
            _menuOpen = True
            AddHandler m.Closed, Sub()
                                     _menuOpen = False
                                     SafeBeginInvoke(Me, Sub() m.Dispose())
                                 End Sub
            m.Show(b, New Point(0, b.Height + 2))
        End Sub

        Private Sub PickScreen()
            If _session Is Nothing Then Return
            Dim list As JsonObject()
            SyncLock _session.Screens
                list = _session.Screens.ToArray()
            End SyncLock
            ShowMenu(_bScreen, list.Select(Function(s, i) (L("Screen ", "Οθόνη ") & (i + 1) & "   " & Json.Int(s, "w") & " x " & Json.Int(s, "h") & If(Json.Bool(s, "p"), L("   main", "   κύρια"), ""),
                                                           i = _session.CurrentScreen, CType(Sub() _session?.Command("screen", i, "n"), Action))).ToArray())
        End Sub

        Private Sub ViewMenu()
            Dim q As Func(Of Integer, Action) = Function(n) Sub()
                                                                _quality = n
                                                                _session?.Command("quality", n)
                                                            End Sub
            Dim video As Boolean = AppSettings.Current.UseH264
            Dim can As Boolean = _session IsNot Nothing AndAlso _session.CanVideo
            ShowMenu(_bView, (L("Fit the window", "Προσαρμογή στο παράθυρο"), Canvas.Fit, Sub() SetFit(True)), (L("Real size", "Πραγματικό μέγεθος"), Not Canvas.Fit, Sub() SetFit(False)), ("", False, Nothing),
                     (L("Automatic quality", "Αυτόματη ποιότητα"), _quality = 0, q(0)), (L("Sharper", "Πιο καθαρά"), _quality = 1, q(1)), (L("Faster", "Πιο γρήγορα"), _quality = 2, q(2)), ("", False, Nothing),
                     (If(can, L("Smooth video (H.264)", "Ομαλό βίντεο (H.264)"), L("Smooth video (H.264): not on this PC", "Ομαλό βίντεο (H.264): δεν γίνεται σε αυτό το PC")), video AndAlso can,
                      Sub()
                          If Not can Then Return
                          AppSettings.Current.UseH264 = Not video
                          AppSettings.Current.Save()
                          _session?.SetVideo(Not video)
                      End Sub))
        End Sub

        Private Sub SetFit(v As Boolean)
            Canvas.Fit = v
            LayoutCanvas()
        End Sub

        Private Sub LayoutCanvas()
            If Canvas.Fit Then
                _scroll.AutoScroll = False
                Canvas.Dock = DockStyle.Fill
            Else
                Canvas.Dock = DockStyle.None
                _scroll.AutoScroll = True
                Canvas.Location = _scroll.AutoScrollPosition
                Canvas.Size = New Size(Math.Max(Canvas.RemoteSize.Width, _scroll.Width - 20), Math.Max(Canvas.RemoteSize.Height, _scroll.Height - 20))
            End If
            Canvas.Invalidate()
        End Sub

        Private Sub MoreMenu()
            If _session Is Nothing Then Return
            Dim admin As Boolean = _session.Admin AndAlso Canvas.CanControl
            Dim items As New List(Of (Text As String, Checked As Boolean, Run As Action))
            If _clip IsNot Nothing Then items.Add((L("Same clipboard on both", "Κοινό πρόχειρο"), _clip.Enabled, Sub() _clip.Enabled = Not _clip.Enabled))
            If _session.IsPhone Then
                If Canvas.CanControl Then items.Add((L("Show its notifications", "Εμφάνιση ειδοποιήσεων"), False, Sub() PhoneButton(4)))
            ElseIf admin Then
                items.Add((L("Press Ctrl+Alt+Del", "Πάτησε Ctrl+Alt+Del"), False, Sub() _session?.Command("cad")))
                items.Add((L("Restart that PC...", "Επανεκκίνηση εκείνου του PC..."), False, Sub() AskRestart()))
            Else
                items.Add((L("Ctrl+Alt+Del and restart need Administrator windows on that PC", "Για Ctrl+Alt+Del και επανεκκίνηση θέλει Παράθυρα διαχειριστή εκεί"), False, Sub()
                                                                                                                                                                        End Sub))
            End If
            If items.Count > 0 Then ShowMenu(_bMore, items.ToArray())
        End Sub

        Private Sub AskRestart()
            If MessageBox.Show(Me, L("Restart the other PC? Programs there close, and unsaved work is lost. This window connects again by itself.",
                                     "Να γίνει επανεκκίνηση στο άλλο PC; Τα προγράμματα εκεί κλείνουν και ό,τι δεν αποθηκεύτηκε χάνεται. Αυτό το παράθυρο ξανασυνδέεται μόνο του."),
                               "DeskReach", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) = DialogResult.OK Then _session?.Command("restart")
        End Sub

        Private Sub SetSound(v As Boolean)
            If _session Is Nothing Then Return
            _soundOn = v
            Dim m As JsonObject = Json.Msg("snd")
            m("v") = v
            _session.Peer.SendJson(m)
            _bSound.Active = v
            _bSound.Invalidate()
        End Sub

        Private Function MayFiles() As Boolean
            Return _bFiles.Enabled AndAlso _files IsNot Nothing
        End Function

        Private Sub OpenFiles()
            If Not MayFiles() Then Return
            If _filesForm Is Nothing OrElse _filesForm.IsDisposed Then
                _filesForm = New FilesForm(_files, _name)
                _filesForm.Show(Me)
            Else
                _filesForm.Activate()
            End If
        End Sub

        ' ---------- full screen ----------

        Private Sub SetFull(v As Boolean)
            If v = _full Then Return
            _full = v
            Canvas.TakeAllKeys = v
            If v Then
                _before = WindowState
                WindowState = FormWindowState.Normal
                FormBorderStyle = FormBorderStyle.None
                WindowState = FormWindowState.Maximized
                _bar.Visible = False
                Hint(L("Move the mouse to the top edge for the buttons. Ctrl+Alt+Home leaves full screen.", "Για τα κουμπιά πήγαινε το ποντίκι στην πάνω άκρη. Ctrl+Alt+Home για έξοδο."), 5)
                _edge.Start()
            Else
                _edge.Stop()
                WindowState = FormWindowState.Normal
                FormBorderStyle = FormBorderStyle.Sizable
                WindowState = _before
                _bar.Visible = True
            End If
            _bFull.Glyph = If(v, Theme.IcoExitFull, Theme.IcoFullScreen)
            _bFull.Active = v
            Canvas.Focus()
        End Sub

        Private Sub ShowBarAtEdge()
            Dim p As Point = PointToClient(MousePosition)
            Dim want As Boolean = If(_bar.Visible, p.Y < _bar.Height + 12 OrElse _menuOpen, p.Y <= 1 AndAlso p.X >= 0 AndAlso p.X < Width)
            If want <> _bar.Visible Then _bar.Visible = want
        End Sub

        Protected Overrides Sub OnResize(e As EventArgs)
            MyBase.OnResize(e)
            _session?.SetPaused(WindowState = FormWindowState.Minimized)
            If Canvas IsNot Nothing AndAlso Not Canvas.Fit Then LayoutCanvas()
        End Sub

        Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
            _closing = True
            _cts.Cancel()
            Dim s As ViewerSession = _session
            If s IsNot Nothing Then
                EndSession()
                s.Leave()
            End If
            _edge.Dispose()
            _closeTimer.Dispose()
            MyBase.OnFormClosing(e)
        End Sub
    End Class

End Namespace
