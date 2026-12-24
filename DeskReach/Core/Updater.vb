Option Strict On
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.IO.Compression
Imports System.Net.Http
Imports System.Reflection
Imports System.Security.Cryptography
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading.Tasks

Namespace DeskReach

    Public Class UpdateInfo
        Public Version As Version
        Public Tag As String = ""
        Public Notes As String = ""
        Public PageUrl As String = ""
        Public ZipUrl As String = ""
        Public ZipName As String = ""
        Public ZipSha256 As String = ""
        Public SumsUrl As String = ""
        Public SigUrl As String = ""
    End Class

    ''' <summary>
    ''' Checks the GitHub releases of DeskReach and replaces the exe with a newer one. Only github.com downloads are
    ''' used, and the zip must match the SHA-256 in the release's SHA256SUMS.txt (signed, once a signing key is set up).
    ''' </summary>
    Public Module Updater

        Public Const Repo As String = "polemarxos/DeskReach"
        Public Const ZipAssetName As String = "DeskReach-win-x64.zip"

        ''' <summary>Public key (base64 SubjectPublicKeyInfo, ECDSA P-256) that signs SHA256SUMS.txt. Empty = not set up yet.</summary>
        Public Const UpdateSigningKey As String = ""

        Public ReadOnly ReleasesPage As String = "https://github.com/" & Repo & "/releases"
        Private ReadOnly Http As HttpClient = CreateClient()

        Private Function CreateClient() As HttpClient
            Dim c As New HttpClient() With {.Timeout = TimeSpan.FromMinutes(10)}
            c.DefaultRequestHeaders.UserAgent.ParseAdd("DeskReach-Updater/" & CurrentVersion().ToString(3))
            Return c
        End Function

        Public Function CurrentVersion() As Version
            Try
                Dim v As Version = Assembly.GetEntryAssembly().GetName().Version
                Return New Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build))
            Catch
                Return New Version(0, 0, 0)
            End Try
        End Function

        Public Function IsDevBuild() As Boolean
            Dim p As String = If(Environment.ProcessPath, "")
            Return Path.GetFileNameWithoutExtension(p).Equals("dotnet", StringComparison.OrdinalIgnoreCase) _
                OrElse p.IndexOf("\bin\Debug\", StringComparison.OrdinalIgnoreCase) >= 0 _
                OrElse p.IndexOf("\bin\Release\", StringComparison.OrdinalIgnoreCase) >= 0
        End Function

        Private Function Str(el As JsonElement, name As String) As String
            Dim v As JsonElement
            If el.TryGetProperty(name, v) AndAlso v.ValueKind = JsonValueKind.String Then Return v.GetString()
            Return ""
        End Function

        Public Function IsGithubUrl(url As String) As Boolean
            Dim u As Uri = Nothing
            Return Uri.TryCreate(url, UriKind.Absolute, u) AndAlso u.Scheme = Uri.UriSchemeHttps AndAlso u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Reads one release from the GitHub API (Friend: tests).</summary>
        Friend Function ParseRelease(rel As JsonElement) As UpdateInfo
            Dim tag As String = Str(rel, "tag_name")
            Dim v As Version = Nothing
            If Not Version.TryParse(tag.TrimStart("v"c, "V"c).Split("-"c)(0), v) Then Return Nothing
            Dim info As New UpdateInfo With {.Version = New Version(v.Major, v.Minor, Math.Max(0, v.Build)), .Tag = tag,
                                             .Notes = Str(rel, "body"), .PageUrl = Str(rel, "html_url")}
            Dim assets As JsonElement
            If rel.TryGetProperty("assets", assets) AndAlso assets.ValueKind = JsonValueKind.Array Then
                For Each a As JsonElement In assets.EnumerateArray()
                    Dim name As String = Str(a, "name"), url As String = Str(a, "browser_download_url")
                    If Not IsGithubUrl(url) Then Continue For
                    Dim digest As String = Str(a, "digest")
                    If name.Equals(ZipAssetName, StringComparison.OrdinalIgnoreCase) Then
                        info.ZipUrl = url : info.ZipName = name
                        If digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) Then info.ZipSha256 = digest.Substring(7).ToLowerInvariant()
                    ElseIf name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) Then
                        info.SumsUrl = url
                    ElseIf name.Equals("SHA256SUMS.txt.sig", StringComparison.OrdinalIgnoreCase) Then
                        info.SigUrl = url
                    End If
                Next
            End If
            Return info
        End Function

        ''' <summary>Newest release, or Nothing. Throws on network errors.</summary>
        Public Async Function GetLatestAsync() As Task(Of UpdateInfo)
            Using req As New HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" & Repo & "/releases?per_page=10")
                req.Headers.Accept.ParseAdd("application/vnd.github+json")
                Using resp As HttpResponseMessage = Await Http.SendAsync(req)
                    resp.EnsureSuccessStatusCode()
                    Using doc = JsonDocument.Parse(Await resp.Content.ReadAsStringAsync())
                        Dim best As UpdateInfo = Nothing
                        For Each rel As JsonElement In doc.RootElement.EnumerateArray()
                            Dim d As JsonElement
                            If rel.TryGetProperty("draft", d) AndAlso d.ValueKind = JsonValueKind.True Then Continue For
                            If rel.TryGetProperty("prerelease", d) AndAlso d.ValueKind = JsonValueKind.True Then Continue For
                            Dim info As UpdateInfo = ParseRelease(rel)
                            If info IsNot Nothing AndAlso (best Is Nothing OrElse info.Version > best.Version) Then best = info
                        Next
                        Return best
                    End Using
                End Using
            End Using
        End Function

        Public Function HashFromSums(sumsText As String, fileName As String) As String
            If String.IsNullOrEmpty(sumsText) Then Return ""
            For Each line As String In sumsText.Split({ChrW(10), ChrW(13)}, StringSplitOptions.RemoveEmptyEntries)
                Dim m As Match = Regex.Match(line.Trim(), "^([0-9a-fA-F]{64})\s+\*?(.+)$")
                If m.Success AndAlso m.Groups(2).Value.Trim().Equals(fileName, StringComparison.OrdinalIgnoreCase) Then Return m.Groups(1).Value.ToLowerInvariant()
            Next
            Return ""
        End Function

        Public Function VerifySumsSignature(sums As Byte(), signature As Byte(), publicKeyBase64 As String) As Boolean
            If String.IsNullOrEmpty(publicKeyBase64) OrElse sums Is Nothing OrElse signature Is Nothing OrElse signature.Length = 0 Then Return False
            Try
                Using ec As ECDsa = ECDsa.Create()
                    ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), Nothing)
                    Return ec.VerifyData(sums, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)
                End Using
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Turns release notes into a short plain list for the update window.</summary>
        Public Function SimpleNotes(body As String, Optional maxLines As Integer = 12) As String
            If String.IsNullOrWhiteSpace(body) Then Return ""
            Dim result As New List(Of String)
            For Each raw As String In body.Replace(vbCr, "").Split(ChrW(10))
                Dim t As String = raw.Trim()
                If t = "---" Then Exit For
                If t = "" OrElse t.StartsWith("#") OrElse t.StartsWith("**Download", StringComparison.OrdinalIgnoreCase) Then Continue For
                t = Regex.Replace(t, "\[([^\]]*)\]\([^)]*\)", "$1").Replace("**", "").Replace("`", "")
                If t.StartsWith("- ") OrElse t.StartsWith("* ") Then t = ChrW(&H2022) & " " & t.Substring(2).Trim()
                result.Add(t)
            Next
            If result.Count > maxLines Then
                result = result.GetRange(0, maxLines)
                result.Add("...")
            End If
            Return String.Join(Environment.NewLine, result)
        End Function

        ''' <summary>Downloads the zip, checks it and unpacks DeskReach.exe next to it. Returns the path of the new exe.</summary>
        Public Async Function PrepareAsync(info As UpdateInfo, onProgress As Action(Of Integer)) As Task(Of String)
            If info.ZipUrl = "" Then Throw New InvalidOperationException("This release has no " & ZipAssetName & ".")
            Dim expected As String = info.ZipSha256
            If info.SumsUrl <> "" Then
                Dim sums As Byte() = Await Http.GetByteArrayAsync(info.SumsUrl)
                If UpdateSigningKey <> "" Then
                    If info.SigUrl = "" Then Throw New InvalidDataException("This release is not signed, so it is not trusted.")
                    If Not VerifySumsSignature(sums, Await Http.GetByteArrayAsync(info.SigUrl), UpdateSigningKey) Then
                        Throw New InvalidDataException("The signature of this release is not valid, so it is not trusted.")
                    End If
                    expected = HashFromSums(System.Text.Encoding.UTF8.GetString(sums), info.ZipName)
                ElseIf expected = "" Then
                    expected = HashFromSums(System.Text.Encoding.UTF8.GetString(sums), info.ZipName)
                End If
            ElseIf UpdateSigningKey <> "" Then
                Throw New InvalidDataException("This release has no signed checksums, so it is not trusted.")
            End If
            If expected = "" Then Throw New InvalidDataException("The release has no checksum for " & info.ZipName & ", so it is not installed.")

            Dim folder As String = Path.Combine(AppPaths.DataFolder(), "update")
            If Directory.Exists(folder) Then Directory.Delete(folder, True)
            Directory.CreateDirectory(folder)
            Dim zip As String = Path.Combine(folder, info.ZipName)
            If Not IsGithubUrl(info.ZipUrl) Then Throw New InvalidOperationException("Refusing to download from " & info.ZipUrl)
            Using resp As HttpResponseMessage = Await Http.GetAsync(info.ZipUrl, HttpCompletionOption.ResponseHeadersRead)
                resp.EnsureSuccessStatusCode()
                Dim total As Long = If(resp.Content.Headers.ContentLength, 0L)
                Using src As Stream = Await resp.Content.ReadAsStreamAsync()
                    Using fs As New FileStream(zip, FileMode.Create)
                        Dim buf(81919) As Byte
                        Dim done As Long = 0
                        While True
                            Dim n As Integer = Await src.ReadAsync(buf)
                            If n <= 0 Then Exit While
                            Await fs.WriteAsync(buf.AsMemory(0, n))
                            done += n
                            If total > 0 Then onProgress?.Invoke(CInt(done * 100 \ total))
                        End While
                    End Using
                End Using
            End Using
            Dim actual As String
            Using fs As New FileStream(zip, FileMode.Open, FileAccess.Read)
                actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant()
            End Using
            If actual <> expected Then
                File.Delete(zip)
                Throw New InvalidDataException("The download does not match the checksum published with the release. It was deleted.")
            End If
            Using za = ZipFile.OpenRead(zip)
                For Each e As ZipArchiveEntry In za.Entries
                    If e.Name.Equals("DeskReach.exe", StringComparison.OrdinalIgnoreCase) Then
                        Dim dest As String = Path.Combine(folder, "DeskReach.new.exe")
                        e.ExtractToFile(dest, True)
                        Return dest
                    End If
                Next
            End Using
            Throw New InvalidDataException("DeskReach.exe is not in the downloaded zip.")
        End Function

        ''' <summary>After this program exits: replace the exe (retrying while it is still locked) and start it again.</summary>
        Public Sub LaunchSwap(newExe As String)
            Dim sys As String = Environment.SystemDirectory
            Dim lines As String() = {
                "@echo off",
                "set /a n=0",
                ":retry",
                """%DR_PING%"" -n 2 127.0.0.1 >nul",
                "move /y ""%DR_NEW%"" ""%DR_CUR%"" >nul 2>&1 && goto ok",
                "set /a n+=1",
                "if %n% lss 30 goto retry",
                ":ok",
                "start """" ""%DR_CUR%"""}
            Dim script As String = Path.Combine(Path.GetDirectoryName(newExe), "swap.cmd")
            File.WriteAllLines(script, lines, System.Text.Encoding.ASCII)
            Dim psi As New ProcessStartInfo(Path.Combine(sys, "cmd.exe"), "/d /c """ & script & """") With {
                .CreateNoWindow = True, .UseShellExecute = False, .WorkingDirectory = sys}
            psi.Environment("DR_PING") = Path.Combine(sys, "ping.exe")
            psi.Environment("DR_NEW") = newExe
            psi.Environment("DR_CUR") = Environment.ProcessPath
            Process.Start(psi)
        End Sub
    End Module

End Namespace
