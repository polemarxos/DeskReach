Option Strict On
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.IO
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>Rounded panel.</summary>
    Public Class Card
        Inherits Panel
        Public Sub New()
            SetStyle(ControlStyles.OptimizedDoubleBuffer Or ControlStyles.AllPaintingInWmPaint Or ControlStyles.UserPaint Or ControlStyles.ResizeRedraw, True)
            BackColor = Theme.Bg
        End Sub
        Protected Overrides Sub OnPaintBackground(e As PaintEventArgs)
            e.Graphics.Clear(If(TypeOf Parent Is Card, Theme.Surface, Theme.Bg))
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
            Using p As GraphicsPath = Theme.RoundRect(New RectangleF(0.5F, 0.5F, Width - 1.0F, Height - 1.0F), Theme.PxF(Me, 14)), b As New SolidBrush(Theme.Surface), pen As New Pen(Theme.Border)
                e.Graphics.FillPath(b, p)
                e.Graphics.DrawPath(pen, p)
            End Using
        End Sub
    End Class

    ''' <summary>The saved PCs: name, address, last connection.</summary>
    Public Class PcList
        Inherits ListBox
        Public Sub New()
            DrawMode = DrawMode.OwnerDrawFixed
            BorderStyle = BorderStyle.None
            BackColor = Theme.Surface
            IntegralHeight = False
            ItemHeight = 50
        End Sub
        Protected Overrides Sub OnHandleCreated(e As EventArgs)
            MyBase.OnHandleCreated(e)
            ItemHeight = Theme.Px(Me, 50)
        End Sub
        Protected Overrides Sub OnDrawItem(e As DrawItemEventArgs)
            If e.Index < 0 OrElse e.Index >= Items.Count Then Return
            Dim pc As SavedPc = CType(Items(e.Index), SavedPc)
            Dim g As Graphics = e.Graphics
            Dim sel As Boolean = (e.State And DrawItemState.Selected) <> 0
            Using b As New SolidBrush(If(sel, Theme.Surface3, Theme.Surface))
                g.FillRectangle(b, e.Bounds)
            End Using
            Dim k As Func(Of Integer, Integer) = Function(v) Theme.Px(Me, v)
            Dim f As TextFormatFlags = TextFormatFlags.NoPadding Or TextFormatFlags.EndEllipsis Or TextFormatFlags.SingleLine
            TextRenderer.DrawText(g, Theme.IcoMonitor, Theme.IconFontBig, New Rectangle(e.Bounds.X + k(8), e.Bounds.Y + k(14), k(30), k(26)), Theme.AccentHover, f)
            TextRenderer.DrawText(g, If(pc.Label = "", pc.Id, pc.Label), Theme.UiBold, New Rectangle(e.Bounds.X + k(46), e.Bounds.Y + k(6), e.Bounds.Width - k(54), k(20)), Theme.Text, f)
            TextRenderer.DrawText(g, pc.Id & "   " & pc.LastUsed.ToString("d MMM, HH:mm"), Theme.SmallFont, New Rectangle(e.Bounds.X + k(46), e.Bounds.Y + k(27), e.Bounds.Width - k(54), k(18)), Theme.Muted, f)
        End Sub
    End Class

    Public Class MainForm
        Inherits Form

        Private ReadOnly _host As HostCenter
        Private ReadOnly _demo As Boolean
        Private ReadOnly _id As New TextBox() With {.ReadOnly = True, .BorderStyle = BorderStyle.None, .BackColor = Theme.Surface, .ForeColor = Theme.Text, .Font = New Font("Consolas", 26.0F, FontStyle.Bold), .TabStop = False}
        Private ReadOnly _state As Label = Theme.MakeLabel("")
        Private ReadOnly _password As Label = Theme.MakeLabel("", muted:=True)
        Private ReadOnly _admin As Label = Theme.MakeLabel("", muted:=True)
        Private ReadOnly _setPassword As New FlatButton() With {.Size = New Size(120, 32)}
        Private ReadOnly _setAdmin As New FlatButton() With {.Size = New Size(120, 32)}
        Private ReadOnly _live As New Card() With {.Visible = False}
        Private ReadOnly _liveText As Label = Theme.MakeLabel("", font:=Theme.UiBold)
        Private ReadOnly _target As New TextBox() With {.Font = New Font("Consolas", 18.0F, FontStyle.Bold), .BorderStyle = BorderStyle.FixedSingle, .BackColor = Theme.Surface2, .ForeColor = Theme.Text, .CharacterCasing = CharacterCasing.Upper, .MaxLength = 14}
        Private ReadOnly _connect As New FlatButton() With {.Kind = ButtonStyle.Primary, .Size = New Size(120, 38)}
        Private ReadOnly _note As New Label() With {.AutoSize = False, .ForeColor = Theme.Muted, .BackColor = Color.Transparent, .Font = Theme.SmallFont}
        Private ReadOnly _list As New PcList()
        Private ReadOnly _update As New FlatButton() With {.Kind = ButtonStyle.Primary, .Size = New Size(170, 32), .Visible = False}
        Private ReadOnly _tray As New NotifyIcon()
        Private _banner, _ended As BannerForm
        Private _chat As ChatWindow
        Private _quitting As Boolean
        Private _updateInfo As UpdateInfo
        Private ReadOnly _updateTimer As New System.Windows.Forms.Timer() With {.Interval = 6 * 60 * 60 * 1000}
        Public ReadOnly Property Viewers As New List(Of ViewerForm)
        Public Property StartHidden As Boolean

        Public Sub New(host As HostCenter, Optional demo As Boolean = False)
            _host = host : _demo = demo
            SuspendLayout()
            Theme.ApplyForm(Me)
            Text = "DeskReach"
            FormBorderStyle = FormBorderStyle.FixedSingle
            MaximizeBox = False
            StartPosition = FormStartPosition.CenterScreen
            AutoScaleMode = AutoScaleMode.Dpi
            AutoScaleDimensions = New SizeF(96.0F, 96.0F)
            ClientSize = New Size(860, 520)

            Dim logo As New PictureBox() With {.Image = Theme.AppImage(48), .SizeMode = PictureBoxSizeMode.Zoom, .Bounds = New Rectangle(22, 14, 40, 40)}
            Dim title As Label = Theme.MakeLabel("DeskReach", font:=Theme.TitleFont)
            title.Location = New Point(72, 20)
            Dim settings As New FlatButton() With {.Glyph = Theme.IcoSettings, .Text = L("Settings", "Ρυθμίσεις"), .Kind = ButtonStyle.Ghost, .Bounds = New Rectangle(716, 16, 124, 36)}
            AddHandler settings.Click, Sub() OpenSettings()
            _update.Location = New Point(536, 18)
            AddHandler _update.Click, Sub() InstallUpdate()

            ' this PC
            Dim mine As New Card() With {.Bounds = New Rectangle(20, 68, 400, 432)}
            Put(mine, Theme.MakeLabel(L("Get help on this PC", "Βοήθεια σε αυτό το PC"), font:=Theme.TitleFont), 22, 18)
            Put(mine, Theme.MakeLabel(L("Give this address to the person who helps you", "Δώσε αυτή τη διεύθυνση σε όποιον σε βοηθά"), muted:=True), 22, 52)
            _id.Bounds = New Rectangle(22, 84, 280, 44) : mine.Controls.Add(_id)
            Dim copy As New FlatButton() With {.Glyph = Theme.IcoCopy, .Bounds = New Rectangle(320, 86, 58, 38), .AccessibleName = L("Copy address", "Αντιγραφή διεύθυνσης")}
            AddHandler copy.Click, Async Sub()
                                       Try
                                           Clipboard.SetText(_id.Text)
                                       Catch
                                           Return
                                       End Try
                                       copy.Glyph = Theme.IcoCheck : copy.Invalidate()
                                       Await Task.Delay(1200)
                                       If Not copy.IsDisposed Then copy.Glyph = Theme.IcoCopy : copy.Invalidate()
                                   End Sub
            mine.Controls.Add(copy)
            Put(mine, _state, 22, 138)
            Put(mine, Theme.MakeLabel(L("Permanent password", "Μόνιμος κωδικός"), font:=Theme.UiBold), 22, 186)
            Put(mine, _password, 22, 210)
            _setPassword.Location = New Point(258, 190) : mine.Controls.Add(_setPassword)
            Put(mine, Theme.MakeLabel(L("Administrator windows", "Παράθυρα διαχειριστή"), font:=Theme.UiBold), 22, 252)
            Put(mine, _admin, 22, 276)
            _setAdmin.Location = New Point(258, 256) : mine.Controls.Add(_setAdmin)
            AddHandler _setPassword.Click, Sub() ChangePassword()
            AddHandler _setAdmin.Click, Sub() ChangeAdmin()

            _live.Bounds = New Rectangle(14, 322, 372, 96)
            Put(_live, _liveText, 14, 12)
            _liveText.MaximumSize = New Size(344, 22)
            _liveText.AutoEllipsis = True
            Dim stopIt As New FlatButton() With {.Text = L("Stop", "Διακοπή"), .Kind = ButtonStyle.Danger, .Bounds = New Rectangle(14, 48, 110, 36)}
            Dim talk As New FlatButton() With {.Text = "Chat", .Glyph = Theme.IcoChat, .Bounds = New Rectangle(132, 48, 110, 36)}
            Dim mic As New FlatButton() With {.Text = L("Voice", "Φωνή"), .Glyph = Theme.IcoMic, .Bounds = New Rectangle(250, 48, 108, 36)}
            AddHandler stopIt.Click, Sub() _host.StopSession()
            AddHandler talk.Click, Sub() ShowChat(True)
            AddHandler mic.Click, Sub()
                                      If _host.Audio Is Nothing Then Return
                                      If Not _host.Audio.SetMic(Not _host.Audio.MicOn) Then Say(L("No microphone was found.", "Δεν βρέθηκε μικρόφωνο."))
                                      mic.Active = _host.Audio.MicOn
                                      mic.Invalidate()
                                  End Sub
            AddHandler _host.Changed, Sub()
                                          mic.Active = _host.Audio IsNot Nothing AndAlso _host.Audio.MicOn
                                          mic.Invalidate()
                                      End Sub
            _live.Controls.AddRange({stopIt, talk, mic})
            mine.Controls.Add(_live)

            ' another PC
            Dim other As New Card() With {.Bounds = New Rectangle(440, 68, 400, 432)}
            Put(other, Theme.MakeLabel(L("Help another device", "Βοήθησε άλλη συσκευή"), font:=Theme.TitleFont), 22, 18)
            Put(other, Theme.MakeLabel(L("Address of the PC or phone", "Διεύθυνση του PC ή του κινητού"), muted:=True), 22, 52)
            _target.Bounds = New Rectangle(22, 84, 226, 38) : other.Controls.Add(_target)
            _connect.Text = L("Connect", "Σύνδεση")
            _connect.Location = New Point(258, 84) : other.Controls.Add(_connect)
            _note.Bounds = New Rectangle(22, 128, 356, 34) : other.Controls.Add(_note)
            Put(other, Theme.MakeLabel(L("Recent", "Πρόσφατα"), font:=Theme.UiBold), 22, 168)
            _list.Bounds = New Rectangle(14, 194, 372, 178) : other.Controls.Add(_list)
            Dim android As New FlatButton() With {.Glyph = Theme.IcoPhone, .Text = L("Also available for Android", "Υπάρχει και για Android"), .Kind = ButtonStyle.Ghost, .Bounds = New Rectangle(14, 382, 372, 36)}
            AddHandler android.Click, Sub()
                                          Using d As New AndroidDialog()
                                              d.ShowDialog(Me)
                                          End Using
                                      End Sub
            other.Controls.Add(android)
            AddHandler _connect.Click, Sub() ConnectTo(_target.Text)
            AddHandler _target.KeyDown, Sub(s, e)
                                            If e.KeyCode <> Keys.Enter Then Return
                                            e.SuppressKeyPress = True
                                            ConnectTo(_target.Text)
                                        End Sub
            AddHandler _target.TextChanged, Sub() _note.Text = ""
            AddHandler _list.DoubleClick, Sub() If _list.SelectedItem IsNot Nothing Then ConnectTo(CType(_list.SelectedItem, SavedPc).Id)
            AddHandler _list.SelectedIndexChanged, Sub() If _list.SelectedItem IsNot Nothing Then _target.Text = CType(_list.SelectedItem, SavedPc).Id
            Dim menu As New ContextMenuStrip()
            menu.Items.Add(L("Connect", "Σύνδεση"), Nothing, Sub() If _list.SelectedItem IsNot Nothing Then ConnectTo(CType(_list.SelectedItem, SavedPc).Id))
            menu.Items.Add(L("Rename...", "Μετονομασία..."), Nothing, Sub() RenamePc())
            menu.Items.Add(L("Remove", "Αφαίρεση"), Nothing, Sub()
                                                                 If _list.SelectedItem Is Nothing Then Return
                                                                 AppSettings.Current.Recent.Remove(CType(_list.SelectedItem, SavedPc))
                                                                 AppSettings.Current.Save()
                                                                 FillRecent()
                                                             End Sub)
            AddHandler _list.MouseDown, Sub(s, e) If e.Button = MouseButtons.Right Then _list.SelectedIndex = _list.IndexFromPoint(e.Location)
            _list.ContextMenuStrip = menu

            Controls.AddRange({logo, title, settings, _update, mine, other})
            ResumeLayout(True)

            If Not demo Then
                _tray.Icon = Theme.AppIcon()
                _tray.Text = "DeskReach"
                Dim tm As New ContextMenuStrip()
                tm.Items.Add(L("Open", "Άνοιγμα"), Nothing, Sub() ShowUp())
                tm.Items.Add(L("Exit", "Έξοδος"), Nothing, Sub() Quit())
                _tray.ContextMenuStrip = tm
                AddHandler _tray.MouseClick, Sub(s, e) If e.Button = MouseButtons.Left Then ShowUp()
                _tray.Visible = True
            End If
            AddHandler _host.Changed, AddressOf Refresh_
            AddHandler _host.ChatReceived, Sub(t)
                                               ShowChat(False)
                                               _chat.View.Add(_host.State.PeerName, t, False)
                                           End Sub
            AddHandler _host.FileDone, Sub(p, arrived) If arrived AndAlso _tray.Visible Then _tray.ShowBalloonTip(4000, L("File received", "Ήρθε αρχείο"), p, ToolTipIcon.Info)
            FillRecent()
            Refresh_()
        End Sub

        Private Shared Sub Put(parent As Control, c As Control, x As Integer, y As Integer)
            c.Location = New Point(x, y)
            parent.Controls.Add(c)
        End Sub

        ' ---------- showing the state ----------

        Private Sub Refresh_()
            Dim s As HostState = _host.State
            _id.Text = s.Id
            If Not _host.UsesService AndAlso Not AppSettings.Current.AllowIncoming Then
                _state.Text = L("Off: nobody can connect to this PC", "Κλειστό: κανείς δεν μπορεί να συνδεθεί εδώ")
                _state.ForeColor = Theme.Muted
            ElseIf s.Online Then
                _state.Text = ChrW(&H25CF) & " " & L("Ready", "Έτοιμο")
                _state.ForeColor = Theme.Green
            Else
                _state.Text = ChrW(&H25CF) & " " & L("Connecting to the meeting point...", "Σύνδεση με το σημείο συνάντησης...")
                _state.ForeColor = Theme.Amber
            End If
            _password.Text = If(_host.Access.HasPassword, L("On: you connect with it any time", "Ενεργός: μπαίνεις όποτε θέλεις"), L("Off: someone presses Allow here", "Ανενεργός: πατούν Αποδοχή"))
            _setPassword.Text = If(_host.Access.HasPassword, L("Change", "Αλλαγή"), L("Set", "Ορισμός"))
            Dim v As Version = If(_host.UsesService, ServiceSetup.InstalledVersion(), Nothing)
            If _host.UsesService AndAlso v IsNot Nothing AndAlso v < Updater.CurrentVersion() Then
                _admin.Text = L("Needs an update", "Θέλει ενημέρωση") : _setAdmin.Text = L("Update", "Ενημέρωση") : _setAdmin.Kind = ButtonStyle.Primary
            ElseIf _host.UsesService Then
                _admin.Text = L("The helper can control them", "Ο βοηθός τα χειρίζεται") : _setAdmin.Text = L("Remove", "Αφαίρεση") : _setAdmin.Kind = ButtonStyle.Neutral
            Else
                _admin.Text = L("The helper can't see them", "Ο βοηθός δεν τα βλέπει") : _setAdmin.Text = L("Turn on", "Ενεργοποίηση") : _setAdmin.Kind = ButtonStyle.Neutral
            End If
            _live.Visible = s.Connected
            _liveText.Text = s.PeerName & L(" is connected", ": σε σύνδεση")

            ' in service mode the helper shows the bar itself
            Dim want As Boolean = s.Connected AndAlso Not _host.UsesService AndAlso Not _demo
            If want AndAlso _banner Is Nothing Then
                _ended?.Dispose() : _ended = Nothing
                _banner = New BannerForm(s.PeerName, (s.Permissions And Permission.Control) <> 0)
                AddHandler _banner.StopPressed, Sub() _host.StopSession()
                _banner.Show()
            ElseIf Not want AndAlso _banner IsNot Nothing Then
                _banner.Dispose()
                _banner = Nothing
                _ended = BannerForm.Ended(s.LastEnd, s.LastName)
            End If
            If Not s.Connected Then
                _chat?.Dispose()
                _chat = Nothing
            End If
        End Sub

        Private Sub FillRecent()
            _list.Items.Clear()
            For Each p As SavedPc In AppSettings.Current.Recent
                _list.Items.Add(p)
            Next
        End Sub

        Private Sub ShowChat(focusIt As Boolean)
            If _chat Is Nothing OrElse _chat.IsDisposed Then
                _chat = New ChatWindow(_host.State.PeerName)
                AddHandler _chat.View.SendText, Sub(t) _host.SendChat(t)
            End If
            If Not _chat.Visible Then _chat.Show()
            If focusIt Then
                _chat.Activate()
                _chat.View.FocusBox()
            End If
        End Sub

        Private Sub Say(text As String, Optional icon As MessageBoxIcon = MessageBoxIcon.Information)
            MessageBox.Show(Me, text, "DeskReach", MessageBoxButtons.OK, icon)
        End Sub

        ' ---------- actions ----------

        Private Sub ConnectTo(text As String)
            Dim id As String = DeskId.Normalize(text)
            If Not DeskId.IsValid(id) Then
                _note.ForeColor = Theme.Amber
                _note.Text = L("An address has 8 digits, like 1234 5678.", "Η διεύθυνση έχει 8 ψηφία, όπως 1234 5678.")
                Return
            End If
            If id = _host.State.Id Then
                _note.ForeColor = Theme.Amber
                _note.Text = L("This is the address of this PC.", "Αυτή είναι η διεύθυνση αυτού του PC.")
                Return
            End If
            Dim open As ViewerForm = Viewers.Find(Function(x) x.TargetId = id)
            If open IsNot Nothing Then
                open.Activate()
                Return
            End If
            Dim v As New ViewerForm(id, _host.Me_)
            Viewers.Add(v)
            AddHandler v.FormClosed, Sub()
                                         Viewers.Remove(v)
                                         FillRecent()
                                         If v.EndedText <> "" Then
                                             _note.ForeColor = Theme.Amber
                                             _note.Text = v.EndedText
                                         End If
                                     End Sub
            v.Show()
        End Sub

        Private Sub RenamePc()
            Dim p As SavedPc = TryCast(_list.SelectedItem, SavedPc)
            If p Is Nothing Then Return
            Dim n As String = TextDialog.Ask(Me, L("Name of this device", "Όνομα της συσκευής"), p.Label)
            If n Is Nothing Then Return
            p.Label = n
            AppSettings.Current.Save()
            FillRecent()
        End Sub

        Private Sub ChangePassword()
            Using f As New SetPasswordDialog(_host.Access.HasPassword)
                f.ShowDialog(Me)
                If Not f.Changed Then Return
                Dim v As (Salt As String, Hash As String) = ("", "")
                If f.Password <> "" Then v = AccessStore.MakeVerifier(f.Password)
                If _host.UsesService Then
                    If Not ServiceSetup.RunElevated("--set-access """ & v.Salt & """ """ & v.Hash & """ """ & AppSettings.Current.SignalServer & """") Then Return
                End If
                _host.Access.SetVerifier(v.Salt, v.Hash)
                Refresh_()
            End Using
        End Sub

        Private Async Sub ChangeAdmin()
            Dim outdated As Boolean = _setAdmin.Kind = ButtonStyle.Primary
            Dim off As Boolean = _host.UsesService AndAlso Not outdated
            If Not off AndAlso Not outdated Then
                If MessageBox.Show(Me, L("This installs a small Windows service, so people you allow can also see and control administrator questions, the lock screen and this PC after a restart." & vbCrLf & vbCrLf &
                                         "It also lets the service press Ctrl+Alt+Del and adds a firewall rule for home and work networks. Remove takes all of it away again. Windows will ask for permission.",
                                         "Εγκαθιστά μια μικρή υπηρεσία των Windows, ώστε όποιος έχει την άδειά σου να βλέπει και να χειρίζεται και τις ερωτήσεις διαχειριστή, την οθόνη κλειδώματος και το PC μετά από επανεκκίνηση." & vbCrLf & vbCrLf &
                                         "Επιτρέπει επίσης στην υπηρεσία το Ctrl+Alt+Del και προσθέτει κανόνα στο τείχος προστασίας για δίκτυα σπιτιού και εργασίας. Με την Αφαίρεση φεύγουν όλα. Τα Windows θα ζητήσουν άδεια."),
                                   L("Administrator windows", "Παράθυρα διαχειριστή"), MessageBoxButtons.OKCancel, MessageBoxIcon.Information) <> DialogResult.OK Then Return
            End If
            _setAdmin.Enabled = False
            Dim args As String = If(off, "--uninstall-service", "--install-service """ & AppPaths.DataFolder() & """ " & If(Greek, "el", "en"))
            Dim ok As Boolean = Await Task.Run(Function() ServiceSetup.RunElevated(args))
            _setAdmin.Enabled = True
            If Not ok Then Say(L("Nothing was changed, or it did not finish. Details are in the log.", "Δεν άλλαξε τίποτα ή δεν ολοκληρώθηκε. Λεπτομέρειες υπάρχουν στο αρχείο καταγραφής."), MessageBoxIcon.Warning)
            Restart_()
        End Sub

        Private Sub Restart_()
            _host.Start(New ConsentPrompt(Me, False))
        End Sub

        Private Sub OpenSettings()
            Using f As New SettingsDialog(_host.UsesService)
                f.ShowDialog(Me)
                If Not f.Saved Then Return
                If f.ServerChanged AndAlso _host.UsesService Then
                    ServiceSetup.RunElevated("--set-access """ & _host.Access.Data.PasswordSalt & """ """ & _host.Access.Data.PasswordHash & """ """ & AppSettings.Current.SignalServer & """")
                End If
                _host.Access.Data.SignalServer = AppSettings.Current.SignalServer
                _host.Access.Save()
                If f.Found IsNot Nothing Then ShowUpdate(f.Found)
                If f.LanguageChanged Then Say(L("The language changes the next time DeskReach opens.", "Η γλώσσα αλλάζει όταν ανοίξει ξανά το DeskReach."))
                If Not _host.State.Connected Then Restart_()
            End Using
        End Sub

        ' ---------- updates ----------

        ''' <summary>At the start and every six hours, because DeskReach can stay open for days.</summary>
        Private Async Sub CheckUpdate()
            If _updateInfo IsNot Nothing Then Return
            Try
                Dim u As UpdateInfo = Await Updater.GetLatestAsync()
                If u Is Nothing OrElse u.ZipUrl = "" OrElse u.Version <= Updater.CurrentVersion() Then Return
                ShowUpdate(u)
                If Not Visible AndAlso _tray.Visible Then _tray.ShowBalloonTip(6000, "DeskReach", L("A new version is ready: ", "Υπάρχει νέα έκδοση: ") & u.Version.ToString(3), ToolTipIcon.Info)
            Catch ex As Exception
                Log.Write("Update check failed", ex)
            End Try
        End Sub

        Private Sub ShowUpdate(u As UpdateInfo)
            _updateInfo = u
            _update.Text = L("Update to ", "Ενημέρωση σε ") & u.Version.ToString(3)
            _update.Visible = True
        End Sub

        Private Async Sub InstallUpdate()
            If Viewers.Count > 0 OrElse _host.State.Connected Then
                Say(L("End the connection first.", "Τερμάτισε πρώτα τη σύνδεση."))
                Return
            End If
            _update.Enabled = False
            Try
                Dim exe As String = Await Updater.PrepareAsync(_updateInfo, Sub(p) SafeBeginInvoke(_update, Sub() _update.Text = p & "%"))
                Updater.LaunchSwap(exe)
                Quit()
            Catch ex As Exception
                Log.Write("Update failed", ex)
                Say(L("The update failed: ", "Η ενημέρωση απέτυχε: ") & ex.Message, MessageBoxIcon.Warning)
                _update.Enabled = True
                _update.Text = L("Try again", "Δοκίμασε ξανά")
            End Try
        End Sub

        ' ---------- window ----------

        Protected Overrides Sub SetVisibleCore(value As Boolean)
            If StartHidden AndAlso Not IsHandleCreated Then
                CreateHandle()
                value = False
                Begin()
            End If
            MyBase.SetVisibleCore(value)
        End Sub

        Protected Overrides Sub OnLoad(e As EventArgs)
            MyBase.OnLoad(e)
            Begin()
        End Sub

        Private _begun As Boolean
        Private Sub Begin()
            If _begun OrElse _demo Then Return
            _begun = True
            Restart_()
            Dim check As Action = Sub() If AppSettings.Current.CheckUpdates AndAlso Not Updater.IsDevBuild() Then CheckUpdate()
            check()
            AddHandler _updateTimer.Tick, Sub() check()
            _updateTimer.Start()
        End Sub

        Public Sub ShowUp()
            StartHidden = False
            Show()
            WindowState = FormWindowState.Normal
            Activate()
        End Sub

        Private Sub Quit()
            _quitting = True
            Close()
        End Sub

        Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
            If Not _demo AndAlso Not _quitting AndAlso e.CloseReason = CloseReason.UserClosing AndAlso AppSettings.Current.KeepNextToClock Then
                e.Cancel = True
                Hide()
                If Not _toldTray Then
                    _toldTray = True
                    _tray.ShowBalloonTip(4000, "DeskReach", L("Still open next to the clock, so people can reach this PC.", "Μένει ανοιχτό δίπλα στο ρολόι, για να σε βρίσκουν."), ToolTipIcon.None)
                End If
                Return
            End If
            If Not _demo AndAlso Not _quitting AndAlso e.CloseReason = CloseReason.UserClosing AndAlso (Viewers.Exists(Function(x) x.IsConnected) OrElse _host.State.Connected) Then
                If MessageBox.Show(Me, L("Closing DeskReach also ends the connection. Close it?", "Αν κλείσεις το DeskReach τελειώνει και η σύνδεση. Να κλείσει;"), "DeskReach", MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
                    e.Cancel = True
                    Return
                End If
            End If
            MyBase.OnFormClosing(e)
        End Sub
        Private _toldTray As Boolean

        Protected Overrides Sub OnFormClosed(e As FormClosedEventArgs)
            _tray.Visible = False
            _tray.Dispose()
            For Each v As ViewerForm In Viewers.ToArray()
                v.Close()
            Next
            _banner?.Dispose()
            _host.Dispose()
            MyBase.OnFormClosed(e)
        End Sub
    End Class

    Public Class ChatWindow
        Inherits Form
        Public ReadOnly Property View As New ChatView() With {.Dock = DockStyle.Fill}
        Public Sub New(name As String)
            Theme.ApplyForm(Me)
            Text = "Chat: " & name
            StartPosition = FormStartPosition.Manual
            TopMost = True
            AutoScaleMode = AutoScaleMode.Dpi
            AutoScaleDimensions = New SizeF(96.0F, 96.0F)
            ClientSize = New Size(340, 420)
            Controls.Add(View)
        End Sub
        Protected Overrides ReadOnly Property ShowWithoutActivation As Boolean = True
        Protected Overrides Sub OnLoad(e As EventArgs)
            MyBase.OnLoad(e)
            Dim a As Rectangle = Screen.PrimaryScreen.WorkingArea
            Location = New Point(a.Right - Width - 16, a.Bottom - Height - 16)
        End Sub
        Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
            If e.CloseReason = CloseReason.UserClosing Then
                e.Cancel = True
                Hide()
            End If
            MyBase.OnFormClosing(e)
        End Sub
    End Class

End Namespace
