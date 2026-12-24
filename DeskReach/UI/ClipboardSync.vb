Option Strict On
Imports System.Drawing
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>
    ''' Keeps the clipboard of both PCs the same (text, pictures and, between Windows PCs, files) while they are connected. Only new copies are sent,
    ''' never what was there before, and nothing that a password manager marks as private.
    ''' </summary>
    Public Class ClipboardSync
        Inherits NativeWindow
        Implements IDisposable

        Private Const MaxPicture As Integer = 2 * 1024 * 1024
        Private Const MaxText As Integer = 1000000
        Private ReadOnly _send As Action(Of JsonObject)
        Private _last As String = ""
        Private ReadOnly _files As ClipFiles
        Private _shelf As ClipFilesOle
        Public Property Enabled As Boolean = True

        ''' <summary>On the window thread. Without files (Nothing) only text and pictures are shared.</summary>
        Public Sub New(send As Action(Of JsonObject), Optional files As ClipFiles = Nothing)
            _send = send
            _files = files
            If files IsNot Nothing Then _shelf = New ClipFilesOle(files)
            CreateHandle(New CreateParams() With {.Parent = New IntPtr(-3)})
            Win32.AddClipboardFormatListener(Handle)
        End Sub

        Protected Overrides Sub WndProc(ByRef m As Message)
            If m.Msg = &H31D Then OnCopied()
            MyBase.WndProc(m)
        End Sub

        Private Shared Function HashOf(b As Byte()) As String
            Return Convert.ToHexString(SHA256.HashData(b))
        End Function

        Private Sub OnCopied()
            If Not Enabled Then Return
            Try
                Dim d As IDataObject = Clipboard.GetDataObject()
                If d Is Nothing OrElse d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") OrElse d.GetDataPresent("Clipboard Viewer Ignore") Then Return
                Dim o As JsonObject = Json.Msg("clip")
                Dim h As String
                If Clipboard.ContainsText() Then
                    Dim t As String = Clipboard.GetText()
                    If t = "" OrElse t.Length > MaxText Then Return
                    h = HashOf(Encoding.UTF8.GetBytes(t.Replace(vbCrLf, vbLf)))
                    o("text") = t
                ElseIf Clipboard.ContainsImage() Then
                    Using img As Image = Clipboard.GetImage(), ms As New MemoryStream()
                        If img Is Nothing Then Return
                        img.Save(ms, ImageFormat.Png)
                        If ms.Length > MaxPicture Then Return
                        h = HashOf(ms.ToArray())
                        o("png") = Convert.ToBase64String(ms.ToArray())
                    End Using
                ElseIf _files IsNot Nothing AndAlso d.GetDataPresent(DataFormats.FileDrop) Then
                    Dim list As String() = TryCast(d.GetData(DataFormats.FileDrop), String())
                    If list Is Nothing OrElse list.Length = 0 Then Return
                    _last = ""
                    Dim unused As Task = _files.OfferAsync(list)
                    Return
                Else
                    Return
                End If
                If h = _last Then Return
                _last = h
                _send(o)
            Catch ex As Exception
                Log.Write("Reading the clipboard failed", ex)       ' another program has it open: skip this copy
            End Try
        End Sub

        ''' <summary>A copy from the other PC (window thread).</summary>
        Public Sub Receive(m As JsonObject)
            If Not Enabled Then Return
            Try
                Dim t As String = Json.Str(m, "text")
                If t <> "" Then
                    _last = HashOf(Encoding.UTF8.GetBytes(t.Replace(vbCrLf, vbLf)))
                    Clipboard.SetText(t)
                ElseIf Json.Str(m, "png") <> "" Then
                    Using ms As New MemoryStream(Convert.FromBase64String(Json.Str(m, "png"))), img As Image = Image.FromStream(ms)
                        Clipboard.SetImage(img)
                    End Using
                    ' what Windows gives back is not byte for byte the same picture: remember that one
                    Using back As Image = Clipboard.GetImage(), ms As New MemoryStream()
                        back.Save(ms, ImageFormat.Png)
                        _last = HashOf(ms.ToArray())
                    End Using
                End If
            Catch ex As Exception
                Log.Write("Writing the clipboard failed", ex)
            End Try
        End Sub

        ''' <summary>Files copied on the other PC (any thread): a paste here fetches them.</summary>
        Public Sub Receive(offer As ClipOffer)
            If Not Enabled Then Return
            _last = ""
            _shelf?.Show(offer)
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            _files?.Dispose()                                       ' first, so a paste under way lets go
            _shelf?.Dispose()
            Win32.RemoveClipboardFormatListener(Handle)
            DestroyHandle()
        End Sub
    End Class

End Namespace
