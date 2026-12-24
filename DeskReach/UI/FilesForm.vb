Option Strict On
Imports System.Collections.Generic
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>One side of the files window: a folder of this or the other PC.</summary>
    Public Class FolderPane
        Inherits UserControl

        Private ReadOnly _list As Func(Of String, Task(Of RemoteFolder))
        Private ReadOnly _path As New TextBox() With {.Dock = DockStyle.Fill}
        Public ReadOnly Property View As New ListView() With {.Dock = DockStyle.Fill, .View = System.Windows.Forms.View.Details, .FullRowSelect = True, .BorderStyle = BorderStyle.None, .BackColor = Theme.Surface, .ForeColor = Theme.Text, .HideSelection = False}
        Public Property Folder As RemoteFolder
        Public Event Failed(text As String)
        Public Event SelectionChanged()

        Public Sub New(title As String, list As Func(Of String, Task(Of RemoteFolder)))
            _list = list
            Dock = DockStyle.Fill
            BackColor = Theme.Surface
            Dim head As New Label() With {.Text = title, .Dock = DockStyle.Top, .Height = 30, .Font = Theme.UiBold, .ForeColor = Theme.Text, .Padding = New Padding(8, 6, 0, 0)}
            Dim row As New TableLayoutPanel() With {.Dock = DockStyle.Top, .Height = 36, .ColumnCount = 2, .Padding = New Padding(6, 2, 6, 2)}
            row.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 40))
            row.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
            Theme.StyleInput(_path)
            Dim up As New FlatButton() With {.Glyph = Theme.IcoUp, .Dock = DockStyle.Fill, .Margin = New Padding(0, 0, 4, 2), .AccessibleName = L("Up", "Πάνω")}
            row.Controls.Add(up, 0, 0) : row.Controls.Add(_path, 1, 0)
            View.Columns.Add(L("Name", "Όνομα"), 210)
            View.Columns.Add(L("Size", "Μέγεθος"), 80, HorizontalAlignment.Right)
            View.Columns.Add(L("Changed", "Αλλαγή"), 118)
            View.OwnerDraw = True
            AddHandler View.DrawItem, Sub(s, e) e.DrawDefault = True
            AddHandler View.DrawSubItem, Sub(s, e) e.DrawDefault = True
            AddHandler View.DrawColumnHeader,
                Sub(s, e)
                    Using b As New SolidBrush(Theme.Surface2)
                        e.Graphics.FillRectangle(b, e.Bounds)
                    End Using
                    TextRenderer.DrawText(e.Graphics, e.Header.Text, Theme.SmallFont, Rectangle.Inflate(e.Bounds, -4, 0), Theme.Muted,
                                          TextFormatFlags.VerticalCenter Or If(e.Header.TextAlign = HorizontalAlignment.Right, TextFormatFlags.Right, TextFormatFlags.Left))
                End Sub
            ' the last column takes the rest, so no white piece of the header is left
            AddHandler View.Resize, Sub() View.Columns(2).Width = Math.Max(Theme.Px(View, 90), View.ClientSize.Width - View.Columns(0).Width - View.Columns(1).Width)
            Controls.Add(View) : Controls.Add(row) : Controls.Add(head)
            AddHandler up.Click, Sub() If Folder IsNot Nothing AndAlso Folder.Parent IsNot Nothing Then Open(Folder.Parent)
            AddHandler _path.KeyDown, Sub(s, e)
                                          If e.KeyCode <> Keys.Enter Then Return
                                          e.SuppressKeyPress = True
                                          Open(_path.Text.Trim())
                                      End Sub
            AddHandler View.DoubleClick, Sub()
                                             Dim i As RemoteItem = Selected().FirstOrDefault()
                                             If i IsNot Nothing AndAlso i.IsFolder Then Open(i.Path)
                                         End Sub
            AddHandler View.SelectedIndexChanged, Sub() RaiseEvent SelectionChanged()
        End Sub

        Public Function Selected() As List(Of RemoteItem)
            Return View.SelectedItems.Cast(Of ListViewItem)().Select(Function(i) CType(i.Tag, RemoteItem)).ToList()
        End Function

        Public Async Sub Open(path As String)
            Try
                Dim f As RemoteFolder = Await _list(path)
                If IsDisposed Then Return
                Folder = f
                _path.Text = f.Path
                View.BeginUpdate()
                View.Items.Clear()
                For Each i As RemoteItem In f.Items
                    Dim row As New ListViewItem(If(i.IsFolder, ChrW(&HD83D) & ChrW(&HDCC1) & " ", "") & i.Name) With {.Tag = i}
                    row.SubItems.Add(If(i.IsFolder, "", SizeText(i.Size)))
                    row.SubItems.Add(If(i.Modified.Year < 1980, "", i.Modified.ToString("dd/MM/yy HH:mm")))
                    View.Items.Add(row)
                Next
                View.EndUpdate()
                RaiseEvent SelectionChanged()
            Catch ex As Exception
                RaiseEvent Failed(ex.Message)
            End Try
        End Sub

        Public Shared Function SizeText(n As Long) As String
            If n < 1024 Then Return n & " B"
            If n < 1048576 Then Return (n / 1024.0).ToString("0") & " KB"
            If n < 1073741824L Then Return (n / 1048576.0).ToString("0.0") & " MB"
            Return (n / 1073741824.0).ToString("0.00") & " GB"
        End Function
    End Class

    ''' <summary>Progress line, 0 to 1000.</summary>
    Public Class ThinProgress
        Inherits Control
        Private _value As Integer
        Public Sub New()
            SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.UserPaint Or ControlStyles.OptimizedDoubleBuffer Or ControlStyles.ResizeRedraw, True)
            BackColor = Theme.Surface
        End Sub
        Public Property Value As Integer
            Get
                Return _value
            End Get
            Set(v As Integer)
                _value = v
                Invalidate()
            End Set
        End Property
        Protected Overrides Sub OnPaint(e As PaintEventArgs)
            Dim h As Integer = Theme.Px(Me, 6), y As Integer = (Height - h) \ 2
            Using back As New SolidBrush(Theme.Surface3), bar As New SolidBrush(Theme.AccentHover)
                e.Graphics.FillRectangle(back, 0, y, Width, h)
                e.Graphics.FillRectangle(bar, 0, y, CInt(Width * _value / 1000.0), h)
            End Using
        End Sub
    End Class

    ''' <summary>Copies files and folders between the two PCs.</summary>
    Public Class FilesForm
        Inherits Form

        Private ReadOnly _agent As FileAgent
        Private ReadOnly _local As FolderPane
        Private ReadOnly _remote As FolderPane
        Private ReadOnly _send As New FlatButton() With {.Kind = ButtonStyle.Primary, .Size = New Size(150, 36)}
        Private ReadOnly _fetch As New FlatButton() With {.Kind = ButtonStyle.Primary, .Size = New Size(150, 36)}
        Private ReadOnly _cancel As New FlatButton() With {.Size = New Size(100, 36), .Enabled = False}
        Private ReadOnly _bar As New ThinProgress() With {.Dock = DockStyle.Fill, .Margin = New Padding(12, 0, 12, 0)}
        Private ReadOnly _note As New Label() With {.Dock = DockStyle.Bottom, .Height = 28, .ForeColor = Theme.Muted, .Padding = New Padding(12, 4, 0, 0), .AutoEllipsis = True}
        Private _cts As CancellationTokenSource
        Private ReadOnly _queue As New Queue(Of Func(Of CancellationToken, Task))
        Private _busy As Boolean

        Public Sub New(agent As FileAgent, name As String)
            _agent = agent
            SuspendLayout()
            Theme.ApplyForm(Me)
            Text = L("Files - ", "Αρχεία - ") & name
            AutoScaleMode = AutoScaleMode.Dpi
            AutoScaleDimensions = New SizeF(96.0F, 96.0F)
            StartPosition = FormStartPosition.CenterParent
            ClientSize = New Size(920, 540)
            MinimumSize = New Size(720, 400)
            _local = New FolderPane(L("This PC", "Αυτό το PC"), Function(p) LocalList.ListAsync(p))
            _remote = New FolderPane(name, Function(p) agent.ListAsync(p, CancellationToken.None))
            Dim t As New TableLayoutPanel() With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.Bg, .Padding = New Padding(8)}
            t.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50)) : t.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
            t.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
            t.Controls.Add(_local, 0, 0) : t.Controls.Add(_remote, 1, 0)
            Dim foot As New TableLayoutPanel() With {.Dock = DockStyle.Bottom, .Height = 52, .ColumnCount = 5, .BackColor = Theme.Surface, .Padding = New Padding(8, 5, 8, 5)}
            foot.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize)) : foot.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
            For i As Integer = 1 To 3
                foot.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
            Next
            _send.Text = L("Send " & ChrW(&H2192), "Αποστολή " & ChrW(&H2192)) : _fetch.Text = L(ChrW(&H2190) & " Get", ChrW(&H2190) & " Λήψη") : _cancel.Text = L("Cancel", "Ακύρωση")
            Dim mk As New FlatButton() With {.Text = L("New folder there", "Νέος φάκελος εκεί"), .Size = New Size(160, 36)}
            foot.Controls.Add(_send, 0, 0) : foot.Controls.Add(_bar, 1, 0) : foot.Controls.Add(_cancel, 2, 0) : foot.Controls.Add(mk, 3, 0) : foot.Controls.Add(_fetch, 4, 0)
            Controls.Add(t) : Controls.Add(_note) : Controls.Add(foot)
            ResumeLayout(True)
            AddHandler _local.Failed, Sub(x) Say(x, True)
            AddHandler _remote.Failed, Sub(x) Say(x, True)
            AddHandler _local.SelectionChanged, Sub() Buttons()
            AddHandler _remote.SelectionChanged, Sub() Buttons()
            AddHandler _send.Click, Sub() Upload(_local.Selected().Select(Function(i) i.Path).ToArray(), _remote.Folder.Path)
            AddHandler _fetch.Click, Sub() Download(_remote.Selected(), _local.Folder.Path)
            AddHandler _cancel.Click, Sub()
                                          _queue.Clear()
                                          _cts?.Cancel()
                                      End Sub
            AddHandler mk.Click, Async Sub()
                                     If _remote.Folder Is Nothing OrElse _remote.Folder.Path = "" Then
                                         Say(L("Open a folder of the other device first.", "Άνοιξε πρώτα έναν φάκελο στην άλλη συσκευή."), True)
                                         Return
                                     End If
                                     Dim n As String = TextDialog.Ask(Me, L("New folder", "Νέος φάκελος"), "")
                                     If String.IsNullOrEmpty(n) Then Return
                                     Try
                                         Await _agent.MakeFolderAsync(_remote.Folder.Path, n, CancellationToken.None)
                                         _remote.Open(_remote.Folder.Path)
                                     Catch ex As Exception
                                         Say(ex.Message, True)
                                     End Try
                                 End Sub
            Buttons()
        End Sub

        Protected Overrides Sub OnLoad(e As EventArgs)
            MyBase.OnLoad(e)
            _local.Open(FileAgent.DownloadsFolder())
            _remote.Open("")
        End Sub

        Private Sub Buttons()
            _send.Enabled = _local.Selected().Count > 0 AndAlso _remote.Folder IsNot Nothing AndAlso _remote.Folder.Path <> ""
            _fetch.Enabled = _remote.Selected().Count > 0 AndAlso _local.Folder IsNot Nothing AndAlso _local.Folder.Path <> ""
            _send.Invalidate() : _fetch.Invalidate()
        End Sub

        Private Sub Say(text As String, Optional bad As Boolean = False)
            If IsDisposed Then Return
            _note.ForeColor = If(bad, Theme.Amber, Theme.Muted)
            _note.Text = text
        End Sub

        ''' <summary>Files dropped on the picture: into the other PC's Downloads.</summary>
        Public Sub SendToDownloads(paths As String())
            Upload(paths, "")
        End Sub

        Private Sub Upload(paths As String(), folder As String)
            Enqueue(Async Function(ct)
                        Dim jobs As New List(Of (File As String, Name As String, Size As Long))
                        For Each p As String In paths
                            If Directory.Exists(p) Then
                                Dim base As String = New DirectoryInfo(p).Name
                                Dim opt As New EnumerationOptions With {.RecurseSubdirectories = True, .IgnoreInaccessible = True, .AttributesToSkip = FileAttributes.System Or FileAttributes.Hidden Or FileAttributes.ReparsePoint}
                                For Each f As FileInfo In New DirectoryInfo(p).EnumerateFiles("*", opt)
                                    jobs.Add((f.FullName, base & "/" & Path.GetRelativePath(p, f.FullName).Replace("\"c, "/"c), f.Length))
                                Next
                            ElseIf File.Exists(p) Then
                                jobs.Add((p, Path.GetFileName(p), New FileInfo(p).Length))
                            End If
                        Next
                        Await RunAll(jobs.Count, jobs.Sum(Function(j) j.Size), Function(i) (jobs(i).Name, jobs(i).Size),
                                     Function(i, pr) _agent.UploadAsync(jobs(i).File, folder, jobs(i).Name, pr, ct), ct)
                        If _remote.Folder IsNot Nothing Then _remote.Open(_remote.Folder.Path)
                    End Function)
        End Sub

        Private Sub Download(items As List(Of RemoteItem), folder As String)
            Enqueue(Async Function(ct)
                        Dim jobs As New List(Of RemoteItem)
                        For Each it As RemoteItem In items
                            If it.IsFolder Then
                                Dim name As String = it.Name.TrimEnd("\"c, "/"c).Replace(":", "")
                                For Each f As RemoteItem In (Await _agent.ListTreeAsync(it.Path, ct)).Items
                                    jobs.Add(New RemoteItem With {.Path = f.Path, .Name = name & "/" & f.Name, .Size = f.Size})
                                Next
                            Else
                                jobs.Add(it)
                            End If
                        Next
                        Await RunAll(jobs.Count, jobs.Sum(Function(j) j.Size), Function(i) (jobs(i).Name, jobs(i).Size),
                                     Function(i, pr) _agent.DownloadAsync(jobs(i).Path, folder, jobs(i).Name, pr, ct), ct)
                        If _local.Folder IsNot Nothing Then _local.Open(_local.Folder.Path)
                    End Function)
        End Sub

        Private Async Function RunAll(count As Integer, total As Long, info As Func(Of Integer, (Name As String, Size As Long)), copy As Func(Of Integer, Action(Of Long), Task(Of String)), ct As CancellationToken) As Task
            Dim done As Long = 0, failed As Integer = 0
            Dim lastError As String = ""
            Dim began As Long = Environment.TickCount64, shown As Long = 0
            For i As Integer = 0 To count - 1
                ct.ThrowIfCancellationRequested()
                Dim n As Integer = i
                Dim before As Long = done
                Dim it = info(i)
                Dim report As Action(Of Long) =
                    Sub(b)
                        Dim now As Long = Environment.TickCount64
                        If now - Interlocked.Read(shown) < 100 Then Return
                        Interlocked.Exchange(shown, now)
                        SafeBeginInvoke(Me, Sub()
                                                _bar.Value = If(total <= 0, 0, CInt(Math.Min(1000, (before + b) * 1000 \ total)))
                                                Say((n + 1) & "/" & count & "  " & it.Name & "   " & FolderPane.SizeText(CLng((before + b) * 1000.0 / Math.Max(1, now - began))) & L("/s", "/δ"))
                                            End Sub)
                    End Sub
                Try
                    Await copy(i, report)
                Catch ex As IOException
                    failed += 1
                    lastError = it.Name & ": " & ex.Message
                End Try
                done += it.Size
            Next
            _bar.Value = If(count = 0, 0, 1000)
            If failed > 0 Then
                Say(L(count - failed & " of " & count & " copied. " & lastError, "Αντιγράφηκαν " & (count - failed) & " από " & count & ". " & lastError), True)
            Else
                Say(L(count & " files copied (" & FolderPane.SizeText(total) & ").", "Αντιγράφηκαν " & count & " αρχεία (" & FolderPane.SizeText(total) & ")."))
            End If
        End Function

        ''' <summary>One job after the other.</summary>
        Private Async Sub Enqueue(job As Func(Of CancellationToken, Task))
            _queue.Enqueue(job)
            If _busy Then Return
            _busy = True
            _cancel.Enabled = True : _cancel.Invalidate()
            While _queue.Count > 0
                _cts = New CancellationTokenSource()
                Try
                    Await _queue.Dequeue()(_cts.Token)
                Catch ex As OperationCanceledException
                    _bar.Value = 0
                    Say(L("Cancelled.", "Ακυρώθηκε."))
                Catch ex As Exception
                    Say(ex.Message, True)
                End Try
            End While
            _busy = False
            If Not IsDisposed Then _cancel.Enabled = False : _cancel.Invalidate()
        End Sub

        Protected Overrides Sub OnFormClosed(e As FormClosedEventArgs)
            _queue.Clear()
            _cts?.Cancel()
            MyBase.OnFormClosed(e)
        End Sub
    End Class

    ''' <summary>Lists folders of this PC with the same code that serves the other side.</summary>
    Friend Module LocalList
        Public Async Function ListAsync(path As String) As Task(Of RemoteFolder)
            Dim client As FileAgent = Nothing
            Dim server As New FileAgent(True, Sub(m) client.OnJson(m), Function(d) Task.CompletedTask)
            client = New FileAgent(False, Sub(m) server.OnJson(m), Function(d) Task.CompletedTask)
            Return Await client.ListAsync(path, CancellationToken.None)
        End Function
    End Module

End Namespace
