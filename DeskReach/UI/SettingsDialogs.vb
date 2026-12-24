Option Strict On
Imports System.Diagnostics
Imports System.Drawing
Imports System.Threading
Imports System.Windows.Forms
Imports Microsoft.Win32

Namespace DeskReach

    ''' <summary>One line of text.</summary>
    Public Class TextDialog
        Inherits DialogBase
        Private ReadOnly _box As New TextBox()
        Private _ok As Boolean
        Private Sub New(title As String, value As String)
            MyBase.New(title, 420, 180)
            Theme.StyleInput(_box)
            _box.Text = value
            Place(_box, 0, 4, ContentWidth)
            Dim ok As FlatButton = AddButton("OK", ButtonStyle.Primary)
            Dim done As Action = Sub()
                                     _ok = True
                                     Close()
                                 End Sub
            AddHandler ok.Click, Sub() done()
            AddHandler _box.KeyDown, Sub(s, e) If e.KeyCode = Keys.Enter Then done()
            ActiveControl = _box
        End Sub
        Public Shared Function Ask(owner As IWin32Window, title As String, value As String) As String
            Using f As New TextDialog(title, value)
                f.ShowDialog(owner)
                Return If(f._ok, f._box.Text.Trim(), Nothing)
            End Using
        End Function
    End Class

    Public Class SetPasswordDialog
        Inherits DialogBase
        Public Property Changed As Boolean
        Public Property Password As String = ""

        Public Sub New(has As Boolean)
            MyBase.New(L("Permanent password", "Μόνιμος κωδικός"), 500, 350)
            Place(New Label() With {.AutoSize = False, .Size = New Size(ContentWidth, 66), .ForeColor = Theme.Muted, .BackColor = Color.Transparent,
                .Text = L("Whoever knows it can connect and control this PC at any time, without anyone pressing Allow. Use it for your own PCs, and choose one you use nowhere else.",
                          "Όποιος τον ξέρει συνδέεται και χειρίζεται αυτό το PC όποτε θέλει, χωρίς να πατήσει κανείς Αποδοχή. Βάλ' τον στα δικά σου PC και διάλεξε κωδικό που δεν έχεις αλλού.")}, 0, 0)
            Place(Theme.MakeLabel(L("Password", "Κωδικός")), 0, 74)
            Dim a As New TextBox() With {.UseSystemPasswordChar = True}, b As New TextBox() With {.UseSystemPasswordChar = True}
            Theme.StyleInput(a) : Theme.StyleInput(b)
            Place(a, 0, 96, ContentWidth)
            Place(Theme.MakeLabel(L("Once more", "Ξανά")), 0, 130)
            Place(b, 0, 152, ContentWidth)
            Dim note As Label = Place(Theme.MakeLabel(""), 0, 186)
            note.ForeColor = Theme.Amber
            Dim ok As FlatButton = AddButton(L("Save", "Αποθήκευση"), ButtonStyle.Primary, 130)
            AddHandler ok.Click, Sub()
                                     If a.Text.Length < AccessStore.MinPasswordLength Then
                                         note.Text = L("At least 8 characters.", "Τουλάχιστον 8 χαρακτήρες.")
                                     ElseIf a.Text <> b.Text Then
                                         note.Text = L("The two are not the same.", "Οι δύο κωδικοί διαφέρουν.")
                                     Else
                                         Password = a.Text
                                         Changed = True
                                         Close()
                                     End If
                                 End Sub
            If has Then
                Dim off As FlatButton = AddButton(L("Turn off", "Απενεργοποίηση"), ButtonStyle.Danger, 150)
                AddHandler off.Click, Sub()
                                          Password = ""
                                          Changed = True
                                          Close()
                                      End Sub
            End If
            ActiveControl = a
        End Sub
    End Class

    Public Class SettingsDialog
        Inherits DialogBase
        Private Const RunKey As String = "Software\Microsoft\Windows\CurrentVersion\Run"
        Public Property Saved As Boolean
        Public Property ServerChanged As Boolean
        Public Property LanguageChanged As Boolean
        ''' <summary>A newer version found with "Check now"; the main window offers it.</summary>
        Public Property Found As UpdateInfo

        Public Sub New(usesService As Boolean)
            MyBase.New(L("Settings", "Ρυθμίσεις"), 520, 510)
            Dim s As AppSettings = AppSettings.Current
            Place(Theme.MakeLabel(L("Your name (the other person sees it)", "Το όνομά σου (το βλέπει ο άλλος)")), 0, 0)
            Dim name As New TextBox() With {.Text = s.Name, .MaxLength = 40}
            Theme.StyleInput(name)
            Place(name, 0, 22, 280)
            Place(Theme.MakeLabel(L("Language", "Γλώσσα")), 300, 0)
            Dim lang_ As New ComboBox() With {.DropDownStyle = ComboBoxStyle.DropDownList, .FlatStyle = FlatStyle.Flat, .BackColor = Theme.Surface2, .ForeColor = Theme.Text}
            lang_.Items.AddRange(New Object() {L("Like Windows", "Όπως τα Windows"), "English", "Ελληνικά"})
            lang_.SelectedIndex = If(s.Language = "en", 1, If(s.Language = "el", 2, 0))
            Place(lang_, 300, 22, 170)

            Dim y As Integer = 64
            Dim box As Func(Of String, Boolean, CheckBox) = Function(t, v)
                                                                Dim c As New CheckBox() With {.Text = t, .Checked = v}
                                                                Theme.StyleCheck(c)
                                                                Place(c, 0, y)
                                                                y += 30
                                                                Return c
                                                            End Function
            Dim incoming As CheckBox = box(L("Others can connect to this PC (when I allow it)", "Άλλοι μπορούν να συνδεθούν εδώ (με την άδειά μου)"), s.AllowIncoming OrElse usesService)
            incoming.Enabled = Not usesService
            Dim tray As CheckBox = box(L("Closing the window keeps DeskReach next to the clock", "Το κλείσιμο το αφήνει δίπλα στο ρολόι"), s.KeepNextToClock)
            Dim auto As CheckBox = box(L("Start with Windows", "Εκκίνηση μαζί με τα Windows"), StartsWithWindows())
            Dim clip As CheckBox = box(L("Same clipboard on both sides while I help", "Κοινό πρόχειρο όσο βοηθάω"), s.SyncClipboard)
            Dim upd As CheckBox = box(L("Look for new versions", "Έλεγχος για νέες εκδόσεις"), s.CheckUpdates)
            Dim now As FlatButton = Place(New FlatButton() With {.Text = L("Check now", "Έλεγχος τώρα"), .Size = New Size(170, 28)}, 300, y - 32)
            AddHandler now.Click, Async Sub()
                                      now.Enabled = False
                                      Try
                                          Dim u As UpdateInfo = Await Updater.GetLatestAsync()
                                          If u IsNot Nothing AndAlso u.ZipUrl <> "" AndAlso u.Version > Updater.CurrentVersion() Then
                                              Found = u
                                              now.Text = u.Version.ToString(3) & L(" is ready", ": έτοιμη")
                                          Else
                                              now.Text = L("Newest version", "Τελευταία έκδοση")
                                          End If
                                      Catch ex As Exception
                                          Log.Write("Update check failed", ex)
                                          now.Text = L("Check failed", "Ο έλεγχος απέτυχε")
                                          now.Enabled = True
                                      End Try
                                  End Sub

            y += 10
            Place(Theme.MakeLabel(L("Meeting point (the same on both devices)", "Σημείο συνάντησης (ίδιο και στις δύο συσκευές)")), 0, y)
            Dim server As New TextBox() With {.Text = s.SignalServer}
            Theme.StyleInput(server)
            Place(server, 0, y + 22, 350)
            Dim test As FlatButton = Place(New FlatButton() With {.Text = L("Test", "Δοκιμή"), .Size = New Size(110, 28)}, 362, y + 21)
            Dim note As New Label() With {.AutoSize = False, .Size = New Size(ContentWidth, 62), .ForeColor = Theme.Muted, .BackColor = Color.Transparent, .Font = Theme.SmallFont,
                .Text = L("An ntfy server where the two devices find each other. It only passes a few encrypted messages; the screen and files never go through it.",
                          "Διακομιστής ntfy όπου βρίσκονται τα δύο PC. Περνούν μόνο λίγα κρυπτογραφημένα μηνύματα· η οθόνη και τα αρχεία δεν περνούν ποτέ από εκεί.")}
            Place(note, 0, y + 56)
            AddHandler test.Click, Async Sub()
                                       test.Enabled = False
                                       Dim why As String = Await Signaling.TestServerAsync(server.Text, CancellationToken.None)
                                       If IsDisposed Then Return
                                       test.Enabled = True
                                       note.ForeColor = If(why Is Nothing, Theme.Green, Theme.Amber)
                                       note.Text = If(why, L("It works.", "Λειτουργεί."))
                                   End Sub

            Dim ok As FlatButton = AddButton(L("Save", "Αποθήκευση"), ButtonStyle.Primary, 130)
            Dim about As FlatButton = AddButton(L("Version ", "Έκδοση ") & Updater.CurrentVersion().ToString(3), ButtonStyle.Ghost, 140)
            AddHandler about.Click, Sub() Process.Start(New ProcessStartInfo("https://github.com/" & Updater.Repo) With {.UseShellExecute = True})
            Dim logs As FlatButton = AddButton(L("Log", "Καταγραφή"), ButtonStyle.Ghost, 110)
            AddHandler logs.Click, Sub() Process.Start(New ProcessStartInfo(AppPaths.DataFolder()) With {.UseShellExecute = True})
            AddHandler ok.Click, Sub()
                                     Dim url As String = Signaling.NormalizeServer(server.Text)
                                     If url Is Nothing Then
                                         note.ForeColor = Theme.Amber
                                         note.Text = L("The meeting point is not a valid address.", "Το σημείο συνάντησης δεν είναι σωστή διεύθυνση.")
                                         Return
                                     End If
                                     ServerChanged = url <> s.SignalServer
                                     s.SignalServer = url
                                     s.Name = SecureChannel.CleanName(name.Text)
                                     Dim chosen As String = {"", "en", "el"}(lang_.SelectedIndex)
                                     LanguageChanged = chosen <> s.Language
                                     s.Language = chosen
                                     If incoming.Enabled Then s.AllowIncoming = incoming.Checked
                                     s.KeepNextToClock = tray.Checked
                                     s.SyncClipboard = clip.Checked
                                     s.CheckUpdates = upd.Checked
                                     SetStartsWithWindows(auto.Checked)
                                     s.Save()
                                     Saved = True
                                     Close()
                                 End Sub
        End Sub

        Private Shared Function StartsWithWindows() As Boolean
            Using k As RegistryKey = Registry.CurrentUser.OpenSubKey(RunKey)
                Return k?.GetValue("DeskReach") IsNot Nothing
            End Using
        End Function

        Private Shared Sub SetStartsWithWindows(v As Boolean)
            Using k As RegistryKey = Registry.CurrentUser.CreateSubKey(RunKey)
                If v Then k.SetValue("DeskReach", """" & Environment.ProcessPath & """ --tray") Else k.DeleteValue("DeskReach", False)
            End Using
        End Sub
    End Class

End Namespace
