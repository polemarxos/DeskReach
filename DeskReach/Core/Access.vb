Option Strict On
Imports System.Collections.Generic
Imports System.IO
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json

Namespace DeskReach

    ''' <summary>What the connected person may do.</summary>
    <Flags>
    Public Enum Permission
        None = 0
        Control = 1
        Files = 2
        Clipboard = 4
        Sound = 8
        All = 15
    End Enum

    Public Class AccessData
        Public Property IdentityKey As String = ""
        Public Property PasswordSalt As String = ""
        Public Property PasswordHash As String = ""
        Public Property TicketHash As String = ""
        Public Property TicketExpires As Long
        Public Property TicketPermission As Integer
        Public Property TicketPeer As String = ""
        Public Property SignalServer As String = "https://ntfy.sh"
        Public Property Language As String = ""
        ''' <summary>Only when the service turned it on: put back when the service is removed.</summary>
        Public Property SetSasPolicy As Boolean
    End Class

    ''' <summary>
    ''' Who may connect without someone pressing Allow: the permanent password (off until the owner sets one, only a slow
    ''' hash is kept) and one-time tickets that let the same person come back after a dropped line or a restart.
    ''' Wrong passwords lock password access for longer and longer.
    ''' </summary>
    Public Class AccessStore
        Public Const PasswordIterations As Integer = 200000
        Public Const MinPasswordLength As Integer = 8

        Private ReadOnly _file As String
        Private ReadOnly _gate As New Object()
        Private _fails As Integer
        Private _lockedUntil As Long
        Public Property Data As New AccessData()
        ''' <summary>Tests replace the clock (seconds).</summary>
        Public Property Clock As Func(Of Long) = Function() DateTimeOffset.UtcNow.ToUnixTimeSeconds()

        Public Sub New(Optional file As String = Nothing)
            _file = file
            If file IsNot Nothing AndAlso IO.File.Exists(file) Then
                Data = JsonSerializer.Deserialize(Of AccessData)(IO.File.ReadAllText(file))
            End If
        End Sub

        Public Shared Function DefaultFile() As String
            Return Path.Combine(AppPaths.DataFolder(), "access.json")
        End Function

        Public Sub Save()
            If _file Is Nothing Then Return
            SyncLock _gate
                Dim tmp As String = _file & ".tmp"
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data))
                File.Move(tmp, _file, True)
            End SyncLock
        End Sub

        Public Function LoadIdentity() As Identity
            If Data.IdentityKey <> "" Then Return Identity.Import(Data.IdentityKey)
            Dim id As Identity = Identity.Create()
            Data.IdentityKey = id.Export()
            Save()
            Return id
        End Function

        ' ---------- permanent password ----------

        Public ReadOnly Property HasPassword As Boolean
            Get
                Return Data.PasswordHash <> ""
            End Get
        End Property

        ''' <summary>What the other side sends instead of the password itself.</summary>
        Public Shared Function PasswordKey(password As String, salt As Byte()) As Byte()
            Return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize()), salt, PasswordIterations, HashAlgorithmName.SHA256, 32)
        End Function

        Public Shared Function MakeVerifier(password As String) As (Salt As String, Hash As String)
            If password Is Nothing OrElse password.Length < MinPasswordLength Then Throw New ArgumentException("The password is too short.")
            Dim salt As Byte() = RandomNumberGenerator.GetBytes(16)
            Return (Convert.ToBase64String(salt), Convert.ToBase64String(SHA256.HashData(PasswordKey(password, salt))))
        End Function

        ''' <summary>Empty values turn password access off. Tickets given before stop working too.</summary>
        Public Sub SetVerifier(salt As String, hash As String)
            SyncLock _gate
                Data.PasswordSalt = salt
                Data.PasswordHash = hash
                Data.TicketHash = ""
                _fails = 0
                _lockedUntil = 0
            End SyncLock
            Save()
        End Sub

        ''' <summary>Seconds until a password is accepted again (0 = now).</summary>
        Public Function LockedSeconds() As Integer
            SyncLock _gate
                Return CInt(Math.Max(0, _lockedUntil - Clock.Invoke()))
            End SyncLock
        End Function

        Public Function CheckPassword(key As Byte()) As Boolean
            SyncLock _gate
                If Not HasPassword OrElse key Is Nothing OrElse Clock.Invoke() < _lockedUntil Then Return False
                If CryptographicOperations.FixedTimeEquals(SHA256.HashData(key), Convert.FromBase64String(Data.PasswordHash)) Then
                    _fails = 0
                    Return True
                End If
                _fails += 1
                If _fails >= 5 Then _lockedUntil = Clock.Invoke() + CLng(Math.Min(3600, 60 * Math.Pow(2, Math.Min(10, _fails - 5))))
                Log.Write("Wrong password (" & _fails & ")")
                Return False
            End SyncLock
        End Function

        ' ---------- tickets ----------

        ''' <summary>A new one-time ticket for this person; it replaces the previous one.</summary>
        Public Function NewTicket(peerId As String, perms As Permission, seconds As Integer) As Byte()
            Dim t As Byte() = RandomNumberGenerator.GetBytes(32)
            SyncLock _gate
                Data.TicketHash = Convert.ToBase64String(SHA256.HashData(t))
                Data.TicketExpires = Clock.Invoke() + seconds
                Data.TicketPermission = perms
                Data.TicketPeer = peerId
            End SyncLock
            Save()
            Return t
        End Function

        Public Sub ExtendTicket(seconds As Integer)
            SyncLock _gate
                If Data.TicketHash = "" Then Return
                Data.TicketExpires = Clock.Invoke() + seconds
            End SyncLock
            Save()
        End Sub

        Public Sub ClearTicket()
            SyncLock _gate
                If Data.TicketHash = "" Then Return
                Data.TicketHash = ""
            End SyncLock
            Save()
        End Sub

        ''' <summary>Uses up a ticket. None when it isn't valid for this person any more.</summary>
        Public Function RedeemTicket(peerId As String, ticket As Byte(), ByRef perms As Permission) As Boolean
            SyncLock _gate
                If ticket Is Nothing OrElse Data.TicketHash = "" OrElse Clock.Invoke() > Data.TicketExpires OrElse Data.TicketPeer <> peerId Then Return False
                If Not CryptographicOperations.FixedTimeEquals(SHA256.HashData(ticket), Convert.FromBase64String(Data.TicketHash)) Then Return False
                Data.TicketHash = ""
                perms = CType(Data.TicketPermission, Permission) And Permission.All
            End SyncLock
            Save()
            Return True
        End Function
    End Class

End Namespace
