Option Strict On
Imports System.IO

Namespace DeskReach

    ''' <summary>Where settings and logs live. The admin-support service uses its own folder that only administrators can change.</summary>
    Public Module AppPaths

        ''' <summary>Set at start by the service and its helper.</summary>
        Public Property ServiceMode As Boolean
        ''' <summary>Tests and the self-test use a folder of their own.</summary>
        Public Property OverrideFolder As String

        ''' <summary>In Program Files: only an administrator can create or change it (unlike ProgramData).</summary>
        Public Function ServiceProgramFolder() As String
            Return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeskReach Service")
        End Function

        Public Function ServiceFolder() As String
            Return Path.Combine(ServiceProgramFolder(), "data")
        End Function

        Public Function DataFolder() As String
            Dim d As String
            If OverrideFolder IsNot Nothing Then
                d = OverrideFolder
            ElseIf ServiceMode Then
                d = ServiceFolder()
            Else
                d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskReach")
            End If
            Directory.CreateDirectory(d)
            Return d
        End Function
    End Module

    ''' <summary>Small log file (cut to the last 256 KB at start).</summary>
    Public Module Log
        Private ReadOnly Gate As New Object()
        Private _file As String
        Public Property FileName As String = "log.txt"

        Private Function FilePath() As String
            If _file Is Nothing Then
                _file = Path.Combine(DataFolder(), FileName)
                Dim fi As New FileInfo(_file)
                If fi.Exists AndAlso fi.Length > 512 * 1024 Then
                    Dim all As Byte() = File.ReadAllBytes(_file)
                    File.WriteAllBytes(_file, all.AsSpan(all.Length - 256 * 1024).ToArray())
                End If
            End If
            Return _file
        End Function

        Public Sub Write(message As String, Optional ex As Exception = Nothing)
            Try
                Dim line As String = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") & "  " & message
                If ex IsNot Nothing Then line &= " | " & ex.GetType().Name & ": " & ex.Message
                SyncLock Gate
                    File.AppendAllText(FilePath(), line & Environment.NewLine)
                End SyncLock
            Catch
            End Try
        End Sub
    End Module

End Namespace
