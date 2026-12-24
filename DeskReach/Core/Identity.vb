Option Strict On
Imports System.Collections.Concurrent
Imports System.Numerics
Imports System.Security.Cryptography
Imports System.Text

Namespace DeskReach

    ''' <summary>
    ''' PC addresses such as "1234 5678". An address is made from the PC's own public key (slow hash, 8 digits), so
    ''' whoever connects can check that the answer really comes from that PC: nobody else has a key that gives the address.
    ''' </summary>
    Public Module DeskId

        Private Const Iterations As Integer = 100000
        Private ReadOnly KeyCache As New ConcurrentDictionary(Of String, (Topic As String, Key As Byte()))

        Public Function FromPublicKey(spki As Byte()) As String
            Dim h As Byte() = Rfc2898DeriveBytes.Pbkdf2(spki, Encoding.UTF8.GetBytes("deskreach-id-v2"), Iterations, HashAlgorithmName.SHA256, 32)
            Dim n As New BigInteger(h, isUnsigned:=True, isBigEndian:=True)
            Return Normalize((10000000 + CInt(n Mod 90000000)).ToString(Globalization.CultureInfo.InvariantCulture))
        End Function

        ''' <summary>Only the digits, then "1234 5678" when there are 8.</summary>
        Public Function Normalize(text As String) As String
            If text Is Nothing Then Return ""
            Dim sb As New StringBuilder()
            For Each ch As Char In text
                If ch >= "0"c AndAlso ch <= "9"c Then sb.Append(ch)
            Next
            Dim s As String = sb.ToString()
            Return If(s.Length = 8, s.Substring(0, 4) & " " & s.Substring(4), s)
        End Function

        Public Function IsValid(text As String) As Boolean
            Dim n As String = Normalize(text)
            Return n.Length = 9 AndAlso n(4) = " "c
        End Function

        ''' <summary>
        ''' Short form of a key, remembered after the first connection: 8 digits are few enough that someone could look for
        ''' another key with the same address.
        ''' </summary>
        Public Function KeyPrint(spki As Byte()) As String
            Return Convert.ToHexString(SHA256.HashData(spki))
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
