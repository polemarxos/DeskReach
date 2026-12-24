Option Strict On
Imports System.Drawing
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>
    ''' "Someone wants to connect": the only way in without the owner's password. No answer in a minute means no, and
    ''' Refuse is the button that Enter and Esc press.
    ''' </summary>
    Public Class ConsentForm
        Inherits DialogBase

        Public Property Answer As Permission?
        Private ReadOnly _control As New CheckBox() With {.Checked = True}
        Private ReadOnly _files As New CheckBox() With {.Checked = True}
        Private ReadOnly _clip As New CheckBox() With {.Checked = True}
        Private ReadOnly _sound As New CheckBox() With {.Checked = True}
        Private ReadOnly _count As Label
        Private ReadOnly _timer As New System.Windows.Forms.Timer() With {.Interval = 1000}
        Private _left As Integer = 60

        Public Sub New(name As String, id As String, admin As Boolean)
            MyBase.New(L("Let this person connect?", "Να συνδεθεί αυτό το άτομο;"), 500, 436)
            TopMost = True
            ShowInTaskbar = True
            StartPosition = FormStartPosition.CenterScreen
            Place(Theme.MakeLabel(name, font:=Theme.TitleFont), 0, 2)
            Place(Theme.MakeLabel(L("Address ", "Διεύθυνση ") & id, muted:=True), 0, 34)
            Dim warn As New Label() With {.AutoSize = False, .Size = New Size(ContentWidth, 74), .ForeColor = Theme.Amber, .BackColor = Theme.Surface, .Padding = New Padding(12, 8, 12, 8),
                .Text = L("Allow only someone you know and asked for help. Banks, Microsoft and shops never ask for this. If a stranger called you, refuse.",
                          "Δέξου μόνο κάποιον που ξέρεις και του ζήτησες βοήθεια. Τράπεζες, Microsoft και καταστήματα δεν το ζητούν ποτέ. Αν σε κάλεσε άγνωστος, αρνήσου.")}
            Place(warn, 0, 64)
            Dim y As Integer = 152
            For Each p In {(_control, If(admin, L("Control this PC, also in administrator windows", "Χειρισμός του PC, και σε παράθυρα διαχειριστή"),
                                         L("Control mouse and keyboard", "Χειρισμός ποντικιού και πληκτρολογίου"))),
                           (_files, L("See and copy files", "Προβολή και αντιγραφή αρχείων")),
                           (_clip, L("Share the clipboard", "Κοινό πρόχειρο")),
                           (_sound, L("Hear this PC's sound", "Να ακούει τον ήχο αυτού του PC"))}
                p.Item1.Text = p.Item2
                Theme.StyleCheck(p.Item1)
                Place(p.Item1, 0, y)
                y += 30
            Next
            _count = Place(Theme.MakeLabel("", muted:=True, font:=Theme.SmallFont), 0, y + 6)
            Dim yes As FlatButton = AddButton(L("Allow", "Αποδοχή"), ButtonStyle.Primary, 130)
            Dim no As FlatButton = AddButton(L("Refuse", "Άρνηση"), ButtonStyle.Neutral, 130)
            AddHandler yes.Click, Sub()
                                      Dim a As Permission = Permission.None
                                      If _control.Checked Then a = a Or Permission.Control
                                      If _files.Checked Then a = a Or Permission.Files
                                      If _clip.Checked Then a = a Or Permission.Clipboard
                                      If _sound.Checked Then a = a Or Permission.Sound
                                      Answer = a
                                      Close()
                                  End Sub
            AddHandler no.Click, Sub() Close()
            ActiveControl = no
            Tick()
            AddHandler _timer.Tick, Sub()
                                        _left -= 1
                                        If _left <= 0 Then Close() Else Tick()
                                    End Sub
            _timer.Start()
        End Sub

        Private Sub Tick()
            _count.Text = L("Refused by itself in " & _left & " s", "Απορρίπτεται μόνο του σε " & _left & " δευτ.")
        End Sub

        Protected Overrides Function ProcessDialogKey(k As Keys) As Boolean
            If k = Keys.Escape Then
                Close()
                Return True
            End If
            Return MyBase.ProcessDialogKey(k)
        End Function

        Protected Overrides Sub OnFormClosed(e As FormClosedEventArgs)
            _timer.Dispose()
            MyBase.OnFormClosed(e)
        End Sub
    End Class

    ''' <summary>Shows the question on the window thread.</summary>
    Public Class ConsentPrompt
        Implements IHostPrompt
        Private ReadOnly _ui As Control
        Private ReadOnly _admin As Boolean

        Public Sub New(ui As Control, admin As Boolean)
            _ui = ui : _admin = admin
        End Sub

        Public Function AskAsync(name As String, id As String, ct As CancellationToken) As Task(Of Permission?) Implements IHostPrompt.AskAsync
            Dim r As New TaskCompletionSource(Of Permission?)(TaskCreationOptions.RunContinuationsAsynchronously)
            ' nobody can answer on the lock screen
            If Not WindowsScreenSource.NormalDesktopShown() Then Return Task.FromResult(Of Permission?)(Nothing)
            _ui.BeginInvoke(Sub()
                                If ct.IsCancellationRequested Then
                                    r.TrySetResult(Nothing)
                                    Return
                                End If
                                Dim f As New ConsentForm(name, id, _admin)
                                Dim reg = ct.Register(Sub() SafeBeginInvoke(f, Sub() f.Close()))
                                AddHandler f.FormClosed, Sub()
                                                             reg.Dispose()
                                                             r.TrySetResult(f.Answer)
                                                             f.Dispose()
                                                         End Sub
                                f.Show()
                                f.Activate()
                                Media.SystemSounds.Exclamation.Play()
                            End Sub)
            Return r.Task
        End Function
    End Class

    ''' <summary>Always on top while someone is connected: who it is, and a button that ends it at once.</summary>
    Public Class BannerForm
        Inherits Form

        Public Event StopPressed()
        Private ReadOnly _label As New Label() With {.AutoSize = True, .ForeColor = Theme.Text, .Font = Theme.UiBold, .BackColor = Color.Transparent, .Margin = New Padding(10, 9, 6, 0)}
        Private _grab As Point

        Public Sub New(name As String, control As Boolean)
            Me.New(True, If(control, name & L(" can see and control this PC", ": βλέπει και χειρίζεται αυτό το PC"), name & L(" can see this PC", ": βλέπει αυτό το PC")))
        End Sub

        ''' <summary>"X disconnected": the same bar for a few seconds, without red. Nothing when the user pressed Stop here.</summary>
        Public Shared Function Ended(kind As String, name As String) As BannerForm
            Dim text As String
            If kind = "left" Then
                text = name & L(" disconnected. Nobody can see this PC now.", ": αποσυνδέθηκε. Κανείς δεν βλέπει πια αυτό το PC.")
            ElseIf kind = "lost" Then
                text = L("The connection with " & name & " was lost.", "Χάθηκε η σύνδεση με: " & name & ".")
            Else
                Return Nothing
            End If
            Dim f As New BannerForm(False, text)
            Dim t As New System.Windows.Forms.Timer() With {.Interval = 10000}
            AddHandler t.Tick, Sub() f.Dispose()
            AddHandler f.Disposed, Sub() t.Dispose()
            AddHandler f.StopPressed, Sub() f.Dispose()
            t.Start()
            f.Show()
            Media.SystemSounds.Asterisk.Play()
            Return f
        End Function

        Private Sub New(live As Boolean, text As String)
            Theme.ApplyForm(Me)
            FormBorderStyle = FormBorderStyle.None
            ShowInTaskbar = False
            TopMost = True
            StartPosition = FormStartPosition.Manual
            BackColor = If(live, Theme.Red, Theme.Accent)
            Padding = New Padding(2)
            AutoScaleMode = AutoScaleMode.Dpi
            AutoScaleDimensions = New SizeF(96.0F, 96.0F)
            Dim row As New FlowLayoutPanel() With {.AutoSize = True, .AutoSizeMode = AutoSizeMode.GrowAndShrink, .WrapContents = False, .BackColor = Theme.Surface, .Padding = New Padding(2), .Location = New Point(2, 2)}
            _label.Text = text
            Dim b As New FlatButton() With {.Text = If(live, L("Stop", "Διακοπή"), "OK"), .Kind = If(live, ButtonStyle.Danger, ButtonStyle.Neutral), .Size = New Size(96, 32), .Margin = New Padding(6, 2, 2, 2)}
            AddHandler b.Click, Sub() RaiseEvent StopPressed()
            row.Controls.Add(_label) : row.Controls.Add(b)
            Controls.Add(row)
            AutoSize = True
            AutoSizeMode = AutoSizeMode.GrowAndShrink
            For Each c As Control In {CType(row, Control), _label}
                AddHandler c.MouseDown, Sub(s, e) _grab = e.Location
                AddHandler c.MouseMove, Sub(s, e) If e.Button = MouseButtons.Left Then Location = New Point(Left + e.X - _grab.X, Top + e.Y - _grab.Y)
            Next
        End Sub

        Protected Overrides ReadOnly Property ShowWithoutActivation As Boolean = True

        Protected Overrides ReadOnly Property CreateParams As CreateParams
            Get
                Dim p As CreateParams = MyBase.CreateParams
                p.ExStyle = p.ExStyle Or &H8000000 Or &H80 Or 8      ' no focus, not in Alt+Tab, on top
                Return p
            End Get
        End Property

        Protected Overrides Sub OnShown(e As EventArgs)
            MyBase.OnShown(e)
            Dim a As Rectangle = Screen.PrimaryScreen.WorkingArea
            Location = New Point(a.X + (a.Width - Width) \ 2, a.Y)
        End Sub
    End Class

    ''' <summary>Asks for the other PC's password, or lets its user decide.</summary>
    Public Class PasswordDialog
        Inherits DialogBase
        Public Property Result As Credential
        Private ReadOnly _box As New TextBox() With {.UseSystemPasswordChar = True}

        Public Sub New(why As String, wait As Integer)
            MyBase.New(L("How do you want to connect?", "Πώς θέλεις να συνδεθείς;"), 480, 290)
            Place(New Label() With {.AutoSize = False, .Size = New Size(ContentWidth, 44), .ForeColor = Theme.Muted, .BackColor = Color.Transparent,
                                    .Text = L("That PC has a permanent password. Type it, or ask the person sitting there.", "Εκείνο το PC έχει μόνιμο κωδικό. Γράψε τον ή ζήτησε έγκριση από όποιον κάθεται εκεί.")}, 0, 0)
            Theme.StyleInput(_box)
            Place(_box, 0, 54, ContentWidth)
            Dim note As Label = Place(Theme.MakeLabel(""), 0, 90)
            note.ForeColor = Theme.Red
            If wait > 0 Then
                note.Text = L("Locked for " & wait & " s after wrong passwords", "Κλειδωμένο για " & wait & " δευτ. μετά από λάθος κωδικούς")
                _box.Enabled = False
            ElseIf why = "password" Then
                note.Text = Explain("password", "")
            End If
            Dim go As FlatButton = AddButton(L("Connect", "Σύνδεση"), ButtonStyle.Primary, 120)
            Dim ask As FlatButton = AddButton(L("Ask for approval", "Ζήτησε έγκριση"), ButtonStyle.Neutral, 160)
            go.Enabled = wait = 0
            Dim send As Action = Sub()
                                     If _box.Text = "" Then Return
                                     Result = New Credential With {.How = "password", .Password = _box.Text}
                                     Close()
                                 End Sub
            AddHandler go.Click, Sub() send()
            AddHandler ask.Click, Sub()
                                      Result = New Credential()
                                      Close()
                                  End Sub
            AddHandler _box.KeyDown, Sub(s, e)
                                         If e.KeyCode <> Keys.Enter Then Return
                                         e.SuppressKeyPress = True
                                         send()
                                     End Sub
            ActiveControl = _box
        End Sub
    End Class

    ''' <summary>Messages and a box to write in.</summary>
    Public Class ChatView
        Inherits UserControl
        Public Event SendText(text As String)
        Private ReadOnly _log As New RichTextBox() With {.Dock = DockStyle.Fill, .ReadOnly = True, .BorderStyle = BorderStyle.None, .BackColor = Theme.Surface, .ForeColor = Theme.Text, .Font = Theme.UiFont, .DetectUrls = False}
        Private ReadOnly _box As New TextBox() With {.Dock = DockStyle.Fill, .MaxLength = 4000}

        Public Sub New()
            BackColor = Theme.Surface
            Padding = New Padding(10)
            Dim row As New TableLayoutPanel() With {.Dock = DockStyle.Bottom, .Height = 38, .ColumnCount = 2, .Padding = New Padding(0, 6, 0, 0)}
            row.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
            row.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 40))
            Theme.StyleInput(_box)
            Dim b As New FlatButton() With {.Glyph = Theme.IcoSend, .Kind = ButtonStyle.Primary, .Dock = DockStyle.Fill, .Margin = New Padding(4, 0, 0, 4)}
            row.Controls.Add(_box, 0, 0) : row.Controls.Add(b, 1, 0)
            Controls.Add(_log) : Controls.Add(row)
            AddHandler b.Click, Sub() Submit()
            AddHandler _box.KeyDown, Sub(s, e)
                                         If e.KeyCode <> Keys.Enter Then Return
                                         e.SuppressKeyPress = True
                                         Submit()
                                     End Sub
        End Sub

        Private Sub Submit()
            Dim t As String = _box.Text.Trim()
            If t = "" Then Return
            _box.Clear()
            Add(L("You", "Εσύ"), t, True)
            RaiseEvent SendText(t)
        End Sub

        Public Sub Add(who As String, text As String, mine As Boolean)
            _log.SelectionStart = _log.TextLength
            _log.SelectionFont = Theme.UiBold
            _log.SelectionColor = If(mine, Theme.AccentHover, Theme.Green)
            _log.AppendText(who & vbLf)
            _log.SelectionFont = Theme.UiFont
            _log.SelectionColor = Theme.Text
            _log.AppendText(text & vbLf & vbLf)
            _log.ScrollToCaret()
        End Sub

        Public Sub FocusBox()
            _box.Focus()
        End Sub
    End Class

    ''' <summary>Where to get DeskReach for Android.</summary>
    Public Class AndroidDialog
        Inherits DialogBase

        Public Sub New()
            MyBase.New(L("DeskReach for Android", "DeskReach για Android"), 470, 480)
            Place(New Label() With {.AutoSize = False, .Size = New Size(ContentWidth, 66), .ForeColor = Theme.Muted,
                                    .Text = L("Help a PC from your phone, or let someone help you on your phone. Point the phone's camera at the picture to open the download page.",
                                              "Βοηθάς ένα PC από το κινητό σου ή σε βοηθούν στο κινητό. Στόχευσε την εικόνα με την κάμερα του κινητού για να ανοίξει η σελίδα λήψης.")}, 0, 0)
            Using s As IO.Stream = GetType(AndroidDialog).Assembly.GetManifestResourceStream("android-qr.png")
                Using b As New Bitmap(s)
                    Place(New PictureBox() With {.Image = New Bitmap(b), .SizeMode = PictureBoxSizeMode.Zoom, .Size = New Size(250, 250), .AccessibleName = "QR"}, (ContentWidth - 250) \ 2, 78)
                End Using
            End Using
            Dim close_ As FlatButton = AddButton(L("Close", "Κλείσιμο"), ButtonStyle.Primary)
            AddHandler close_.Click, Sub() Close()
            Dim open As FlatButton = AddButton(L("Open the page here", "Άνοιγμα σελίδας εδώ"), ButtonStyle.Ghost, 180)
            AddHandler open.Click, Sub() Process.Start(New ProcessStartInfo(L("https://polemarxos.github.io/en/app/deskreach-android/", "https://polemarxos.github.io/app/deskreach-android/")) With {.UseShellExecute = True})
            KeyPreview = True
            AddHandler KeyDown, Sub(o, e) If e.KeyCode = Keys.Escape Then Close()
        End Sub
    End Class

End Namespace
