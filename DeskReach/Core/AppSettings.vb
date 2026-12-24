Option Strict On
Imports System.Collections.Generic
Imports System.IO
Imports System.Text.Json

Namespace DeskReach

    Public Class SavedPc
        Public Property Id As String = ""
        ''' <summary>The user's own name for it.</summary>
        Public Property Label As String = ""
        Public Property LastUsed As DateTime
        ''' <summary>The device's key from the first connection (see DeskId.KeyPrint).</summary>
        Public Property Key As String = ""
    End Class

    ''' <summary>Settings of the app (never passwords or keys; those are in access.json).</summary>
    Public Class AppSettings
        Public Const DefaultServer As String = "https://ntfy.sh"

        Public Property Name As String = Environment.UserName
        ''' <summary>"en", "el" or "" = like Windows.</summary>
        Public Property Language As String = ""
        Public Property SignalServer As String = DefaultServer
        ''' <summary>Others can reach this PC while the app is open.</summary>
        Public Property AllowIncoming As Boolean = True
        ''' <summary>Off unless chosen. (The older "CloseToTray" in saved settings was on for everyone, so it is not read.)</summary>
        Public Property KeepNextToClock As Boolean = False
        Public Property CheckUpdates As Boolean = True
        Public Property SyncClipboard As Boolean = True
        ''' <summary>Moving parts of the other PC's screen come as H.264.</summary>
        Public Property UseH264 As Boolean = True
        Public Property Recent As New List(Of SavedPc)

        Private Shared _current As AppSettings
        Public Shared ReadOnly Property Current As AppSettings
            Get
                If _current Is Nothing Then _current = Load()
                Return _current
            End Get
        End Property

        Private Shared Function FilePath() As String
            Return Path.Combine(AppPaths.DataFolder(), "settings.json")
        End Function

        Private Shared Function Load() As AppSettings
            Try
                If File.Exists(FilePath()) Then
                    Dim s As AppSettings = JsonSerializer.Deserialize(Of AppSettings)(File.ReadAllText(FilePath()))
                    If s.Recent Is Nothing Then s.Recent = New List(Of SavedPc)
                    s.Recent.RemoveAll(Function(x) x Is Nothing OrElse Not DeskId.IsValid(x.Id))       ' addresses of the first test versions
                    s.SignalServer = If(Signaling.NormalizeServer(s.SignalServer), DefaultServer)
                    Return s
                End If
            Catch ex As Exception
                Log.Write("Settings could not be read, using defaults", ex)
            End Try
            Return New AppSettings()
        End Function

        Public Sub Save()
            Try
                File.WriteAllText(FilePath(), JsonSerializer.Serialize(Me, New JsonSerializerOptions With {.WriteIndented = True}))
            Catch ex As Exception
                Log.Write("Settings could not be saved", ex)
            End Try
        End Sub

        Public Sub Remember(id As String, name As String, Optional key As String = "")
            Dim p As SavedPc = Recent.Find(Function(x) x.Id = id)
            If p Is Nothing Then
                p = New SavedPc With {.Id = id, .Label = name}
                Recent.Add(p)
            ElseIf p.Label = "" Then
                p.Label = name
            End If
            p.LastUsed = DateTime.Now
            If p.Key = "" Then p.Key = key
            Recent.Sort(Function(a, b) b.LastUsed.CompareTo(a.LastUsed))
            If Recent.Count > 30 Then Recent.RemoveRange(30, Recent.Count - 30)
            Save()
        End Sub
    End Class

    ''' <summary>English or Greek text.</summary>
    Public Module Lang
        Public Property Greek As Boolean

        Public Sub Use(language As String)
            Greek = If(language = "", Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName = "el", language = "el")
        End Sub

        Public Function L(en As String, el As String) As String
            Return If(Greek, el, en)
        End Function

        ''' <summary>A connection error in words for the user.</summary>
        Public Function Explain(code As String, fallback As String, Optional wait As Integer = 0) As String
            Select Case code
                Case "offline" : Return L("The other device didn't answer. Check the address, and that DeskReach is open there and shows ""Ready"".", "Η άλλη συσκευή δεν απάντησε. Έλεγξε τη διεύθυνση και ότι εκεί το DeskReach είναι ανοιχτό και γράφει «Έτοιμο».")
                Case "blocked" : Return L("The other device was found, but the two networks don't allow a direct connection. Try from another network (not mobile data), or turn on UPnP in one of the routers.", "Η άλλη συσκευή βρέθηκε, αλλά τα δύο δίκτυα δεν επιτρέπουν απευθείας σύνδεση. Δοκίμασε από άλλο δίκτυο (όχι δεδομένα κινητού) ή άνοιξε το UPnP σε ένα από τα δύο router.")
                Case "server" : Return L("The meeting point can't be reached. Check the internet connection.", "Δεν υπάρχει επικοινωνία με το σημείο συνάντησης. Έλεγξε τη σύνδεση στο ίντερνετ.")
                Case "identity" : Return L("A different device answered for this address, so the connection was stopped for your safety.", "Για αυτή τη διεύθυνση απάντησε άλλη συσκευή, οπότε η σύνδεση σταμάτησε για την ασφάλειά σου.")
                Case "refused" : Return L("The other person refused the connection, or didn't answer.", "Ο άλλος αρνήθηκε τη σύνδεση ή δεν απάντησε.")
                Case "busy" : Return L("Someone else is connected to that device now.", "Κάποιος άλλος είναι συνδεδεμένος τώρα σε εκείνη τη συσκευή.")
                Case "quiet" : Return L("That device doesn't accept requests for a few minutes, because several were refused.", "Εκείνη η συσκευή δεν δέχεται αιτήματα για λίγα λεπτά, γιατί απορρίφθηκαν αρκετά.")
                Case "locked" : Return L("Too many wrong passwords. Try again later.", "Πολλοί λάθος κωδικοί. Δοκίμασε ξανά αργότερα.")
                Case "password" : Return L("Wrong password.", "Λάθος κωδικός.")
                Case Else : Return fallback
            End Select
        End Function
    End Module

End Namespace
