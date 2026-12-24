Option Strict On
Imports System.Collections.Concurrent
Imports System.Numerics
Imports System.Security.Cryptography
Imports System.Text

Namespace DeskReach

    ''' <summary>
    ''' PC addresses such as "K7P-Q2X-MDA". An address is made from the PC's own public key (slow hash, 9 letters), so
    ''' whoever connects can check that the answer really comes from that PC: nobody else has a key that gives the address.
    ''' </summary>
    Public Module DeskId

        ' no 0/O, 1/I/L, 5/S, 8/B: easy to read out loud and type
        Public Const Alphabet As String = "2346789ACDEFGHJKMNPQRTUVWXYZ"
        Private Const Iterations As Integer = 100000
        Private ReadOnly KeyCache As New ConcurrentDictionary(Of String, (Topic As String, Key As Byte()))

        Public Function FromPublicKey(spki As Byte()) As String
            Dim h As Byte() = Rfc2898DeriveBytes.Pbkdf2(spki, Encoding.UTF8.GetBytes("deskreach-id-v1"), Iterations, HashAlgorithmName.SHA256, 32)
            Dim n As New BigInteger(h, isUnsigned:=True, isBigEndian:=True)
            Dim sb As New StringBuilder()
            For i As Integer = 0 To 8
                Dim r As BigInteger = Nothing
                n = BigInteger.DivRem(n, Alphabet.Length, r)
                sb.Append(Alphabet(CInt(r)))
            Next
            Return Normalize(sb.ToString())
        End Function

        ''' <summary>Upper-case, spaces and dashes removed, then "XXX-XXX-XXX" when it has 9 letters.</summary>
        Public Function Normalize(text As String) As String
            If text Is Nothing Then Return ""
            Dim sb As New StringBuilder()
            For Each ch As Char In text.ToUpperInvariant()
                If Char.IsWhiteSpace(ch) OrElse ch = "-"c Then Continue For
                sb.Append(ch)
            Next
            Dim s As String = sb.ToString()
            If s.Length = 9 Then s = s.Substring(0, 3) & "-" & s.Substring(3, 3) & "-" & s.Substring(6)
            Return s
        End Function

        Public Function IsValid(text As String) As Boolean
            Dim n As String = Normalize(text).Replace("-", "")
            If n.Length <> 9 Then Return False
            For Each ch As Char In n
                If Alphabet.IndexOf(ch) < 0 Then Return False
            Next
            Return True
        End Function

        ''' <summary>Topic and encryption key for the meeting-point messages of a PC. Slow on purpose: the service can't guess the address.</summary>
        Public Function SignalKeys(id As String) As (Topic As String, Key As Byte())
            Return KeyCache.GetOrAdd(Normalize(id),
                Function(n)
                    Dim h As Byte() = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(n), Encoding.UTF8.GetBytes("deskreach-signal-v1"), Iterations, HashAlgorithmName.SHA256, 48)
                    Return ("dr-" & Convert.ToHexString(h.AsSpan(0, 16)).ToLowerInvariant(), h.AsSpan(16, 32).ToArray())
                End Function)
        End Function

        ''' <summary>nonce(12) | ciphertext | tag(16), base64.</summary>
        Public Function Seal(key As Byte(), plain As String) As String
            Dim pt As Byte() = Encoding.UTF8.GetBytes(plain)
            Dim nonce As Byte() = RandomNumberGenerator.GetBytes(12)
            Dim all(12 + pt.Length + 16 - 1) As Byte
            Buffer.BlockCopy(nonce, 0, all, 0, 12)
            Using g As New AesGcm(key, 16)
                g.Encrypt(nonce, pt, all.AsSpan(12, pt.Length), all.AsSpan(12 + pt.Length, 16))
            End Using
            Return Convert.ToBase64String(all)
        End Function

        ''' <summary>Nothing when it isn't valid for this key.</summary>
        Public Function Open(key As Byte(), sealedText As String) As String
            Try
                Dim all As Byte() = Convert.FromBase64String(sealedText.Trim())
                If all.Length < 29 Then Return Nothing
                Dim pt(all.Length - 28 - 1) As Byte
                Using g As New AesGcm(key, 16)
                    g.Decrypt(all.AsSpan(0, 12), all.AsSpan(12, pt.Length), all.AsSpan(12 + pt.Length, 16), pt)
                End Using
                Return Encoding.UTF8.GetString(pt)
            Catch
                Return Nothing
            End Try
        End Function
    End Module

    ''' <summary>This PC's key pair and the address made from it.</summary>
    Public Class Identity
        Private ReadOnly _ec As ECDsa
        Public ReadOnly Property PublicKey As Byte()
        Public ReadOnly Property Id As String

        Private Sub New(ec As ECDsa)
            _ec = ec
            PublicKey = ec.ExportSubjectPublicKeyInfo()
            Id = DeskId.FromPublicKey(PublicKey)
        End Sub

        Public Shared Function Create() As Identity
            Return New Identity(ECDsa.Create(ECCurve.NamedCurves.nistP256))
        End Function

        Public Shared Function Import(base64 As String) As Identity
            Dim ec As ECDsa = ECDsa.Create()
            ec.ImportPkcs8PrivateKey(Convert.FromBase64String(base64), Nothing)
            Return New Identity(ec)
        End Function

        Public Function Export() As String
            Return Convert.ToBase64String(_ec.ExportPkcs8PrivateKey())
        End Function

        Public Function Sign(data As Byte()) As Byte()
            Return _ec.SignData(data, HashAlgorithmName.SHA256)
        End Function

        Public Shared Function Verify(publicKey As Byte(), data As Byte(), signature As Byte()) As Boolean
            Try
                Using ec As ECDsa = ECDsa.Create()
                    ec.ImportSubjectPublicKeyInfo(publicKey, Nothing)
                    Return ec.KeySize = 256 AndAlso ec.VerifyData(data, signature, HashAlgorithmName.SHA256)
                End Using
            Catch
                Return False
            End Try
        End Function
    End Class

End Namespace
