Option Strict On
Imports System.Drawing
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json.Nodes
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>
    ''' Keeps the clipboard of both PCs the same (text and pictures) while they are connected. Only new copies are sent,
    ''' never what was there before, and nothing that a password manager marks as private.
    ''' </summary>
    Public Class ClipboardSync
        Inherits NativeWindow
        Implements IDisposable

        Private Const MaxPicture As Integer = 2 * 1024 * 1024
        Private Const MaxText As Integer = 1000000
        Private ReadOnly _send As Action(Of JsonObject)
        Private _last As String = ""
        Public Property Enabled As Boolean = True

        ''' <summary>On the window thread.</summary>
        Public Sub New(send As Action(Of JsonObject))
            _send = send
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

        Public Sub Dispose() Implements IDisposable.Dispose
            Win32.RemoveClipboardFormatListener(Handle)
            DestroyHandle()
        End Sub
    End Class

End Namespace
