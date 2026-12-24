Option Strict On
Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Runtime.InteropServices.ComTypes
Imports System.Text
Imports System.Threading
Imports System.Windows.Forms
Imports ComData = System.Runtime.InteropServices.ComTypes.IDataObject
Imports ComStream = System.Runtime.InteropServices.ComTypes.IStream

Namespace DeskReach

    ''' <summary>
    ''' Puts the files of the other PC on this clipboard as names only. Explorer and other programs ask for the contents
    ''' when they paste, and show their own progress. Reading waits for the line, so all of it lives on its own thread.
    ''' </summary>
    Public Class ClipFilesOle
        Implements IDisposable

        Private ReadOnly _files As ClipFiles
        Private _thread As Thread
        Private _window As Control
        Private _shown As ClipData

        Public Sub New(files As ClipFiles)
            _files = files
        End Sub

        Public Sub Show(offer As ClipOffer)
            If _thread Is Nothing Then
                Dim ready As New ManualResetEventSlim()
                _thread = New Thread(
                    Sub()
                        OleInitialize(IntPtr.Zero)
                        _window = New Control()
                        Dim h As IntPtr = _window.Handle            ' makes it
                        ready.Set()
                        Application.Run()
                        _window.Dispose()
                        OleUninitialize()
                    End Sub) With {.IsBackground = True, .Name = "Pasting files"}
                _thread.SetApartmentState(ApartmentState.STA)
                _thread.Start()
                ready.Wait()
            End If
            _window.BeginInvoke(
                Sub()
                    Dim d As New ClipData(_files, offer)
                    For attempt As Integer = 1 To 10                ' another program may have the clipboard open
                        Dim hr As Integer = OleSetClipboard(d)
                        If hr = 0 Then
                            _shown = d
                            Return
                        End If
                        If attempt = 10 Then Log.Write("Files could not be put on the clipboard: 0x" & hr.ToString("X8"))
                        Thread.Sleep(50)
                    Next
                End Sub)
        End Sub

        ''' <summary>The files can't be fetched any more, so they leave the clipboard, unless something else is there by now.</summary>
        Public Sub Dispose() Implements IDisposable.Dispose
            If _thread Is Nothing Then Return
            Try
                _window.BeginInvoke(
                    Sub()
                        If _shown IsNot Nothing AndAlso OleIsCurrentClipboard(_shown) = 0 Then OleSetClipboard(Nothing)
                        Application.ExitThread()
                    End Sub)
            Catch ex As InvalidOperationException
            End Try
            _thread = Nothing
        End Sub

        <DllImport("ole32.dll")> Private Shared Function OleInitialize(reserved As IntPtr) As Integer
        End Function
        <DllImport("ole32.dll")> Private Shared Sub OleUninitialize()
        End Sub
        <DllImport("ole32.dll")> Private Shared Function OleSetClipboard(<MarshalAs(UnmanagedType.Interface)> d As ComData) As Integer
        End Function
        <DllImport("ole32.dll")> Private Shared Function OleIsCurrentClipboard(<MarshalAs(UnmanagedType.Interface)> d As ComData) As Integer
        End Function
    End Class

    ''' <summary>Lets the program that pastes copy in the background.</summary>
    <ComImport, Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)>
    Public Interface IDataObjectAsyncCapability
        Sub SetAsyncMode(<MarshalAs(UnmanagedType.Bool)> async As Boolean)
        Sub GetAsyncMode(<Out, MarshalAs(UnmanagedType.Bool)> ByRef async As Boolean)
        Sub StartOperation(reserved As IntPtr)
        Sub InOperation(<Out, MarshalAs(UnmanagedType.Bool)> ByRef busy As Boolean)
        Sub EndOperation(result As Integer, reserved As IntPtr, effects As UInteger)
    End Interface

    ''' <summary>A list of files with contents on demand, as Windows wants it (FileGroupDescriptorW and FileContents).</summary>
    <ComVisible(True)>
    Public Class ClipData
        Implements ComData, IDataObjectAsyncCapability

        Private Const DV_E_FORMATETC As Integer = &H80040064
        Private Const DV_E_LINDEX As Integer = &H80040068
        Private Const OLE_E_ADVISENOTSUPPORTED As Integer = &H80040003
        Private Const DescriptorSize As Integer = 592

        Private Shared ReadOnly CfList As Short = Register("FileGroupDescriptorW")
        Private Shared ReadOnly CfContents As Short = Register("FileContents")
        Private Shared ReadOnly CfEffect As Short = Register("Preferred DropEffect")

        Private ReadOnly _files As ClipFiles
        Private ReadOnly _offer As ClipOffer
        Private _busy As Boolean

        Public Sub New(files As ClipFiles, offer As ClipOffer)
            _files = files : _offer = offer
        End Sub

        Private Shared Function Register(name As String) As Short
            Return BitConverter.ToInt16(BitConverter.GetBytes(RegisterClipboardFormatW(name)), 0)
        End Function

        Private Shared Function Format(cf As Short, t As TYMED) As FORMATETC
            Return New FORMATETC With {.cfFormat = cf, .dwAspect = DVASPECT.DVASPECT_CONTENT, .lindex = -1, .tymed = t}
        End Function

        ''' <summary>FILEGROUPDESCRIPTORW: how many, then one block of 592 bytes for each.</summary>
        Public Shared Function Describe(offer As ClipOffer) As Byte()
            Dim b(4 + offer.Items.Count * DescriptorSize - 1) As Byte
            BitConverter.GetBytes(offer.Items.Count).CopyTo(b, 0)
            Dim at As Integer = 4
            For Each i As ClipItem In offer.Items
                ' attributes, time, progress window, Unicode; the size only for files
                BitConverter.GetBytes(&H80004024 Or If(i.IsFolder, 0, &H40)).CopyTo(b, at)
                BitConverter.GetBytes(If(i.IsFolder, &H10, &H80)).CopyTo(b, at + 36)
                BitConverter.GetBytes(Max(i.Modified, New DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc)).ToFileTimeUtc()).CopyTo(b, at + 56)
                BitConverter.GetBytes(CUInt(i.Size >> 32)).CopyTo(b, at + 64)
                BitConverter.GetBytes(CUInt(i.Size And &HFFFFFFFFL)).CopyTo(b, at + 68)
                Encoding.Unicode.GetBytes(i.Name).CopyTo(b, at + 72)
                at += DescriptorSize
            Next
            Return b
        End Function

        Private Shared Function Max(a As DateTime, b As DateTime) As DateTime
            Return If(a > b, a, b)
        End Function

        Private Shared Function Memory(b As Byte()) As STGMEDIUM
            Dim h As IntPtr = GlobalAlloc(&H2, New UIntPtr(CUInt(b.Length)))
            If h = IntPtr.Zero Then Throw New OutOfMemoryException()
            Dim p As IntPtr = GlobalLock(h)
            Marshal.Copy(b, 0, p, b.Length)
            GlobalUnlock(h)
            Return New STGMEDIUM With {.tymed = TYMED.TYMED_HGLOBAL, .unionmember = h}
        End Function

        Public Sub GetData(ByRef f As FORMATETC, ByRef medium As STGMEDIUM) Implements ComData.GetData
            Log.Write("DIAG GetData " & f.cfFormat & " " & f.lindex & " " & f.tymed.ToString())
            If f.cfFormat = CfList AndAlso (f.tymed And TYMED.TYMED_HGLOBAL) <> 0 Then
                medium = Memory(Describe(_offer))
            ElseIf f.cfFormat = CfEffect AndAlso (f.tymed And TYMED.TYMED_HGLOBAL) <> 0 Then
                medium = Memory(BitConverter.GetBytes(1))           ' copy
            ElseIf f.cfFormat = CfContents AndAlso (f.tymed And TYMED.TYMED_ISTREAM) <> 0 Then
                Dim n As Integer = If(f.lindex = -1 AndAlso _offer.Items.Count = 1, 0, f.lindex)
                If n < 0 OrElse n >= _offer.Items.Count OrElse _offer.Items(n).IsFolder Then Throw New COMException("No such file", DV_E_LINDEX)
                Dim s As New ClipStream(_files.OpenRead(_offer, n), _offer.Items(n))
                medium = New STGMEDIUM With {.tymed = TYMED.TYMED_ISTREAM, .unionmember = Marshal.GetComInterfaceForObject(s, GetType(ComStream))}
            Else
                Throw New COMException("Format", DV_E_FORMATETC)
            End If
        End Sub

        Public Sub GetDataHere(ByRef f As FORMATETC, ByRef medium As STGMEDIUM) Implements ComData.GetDataHere
            Throw New COMException("Format", DV_E_FORMATETC)
        End Sub

        Public Function QueryGetData(ByRef f As FORMATETC) As Integer Implements ComData.QueryGetData
            If (f.cfFormat = CfList OrElse f.cfFormat = CfEffect) AndAlso (f.tymed And TYMED.TYMED_HGLOBAL) <> 0 Then Return 0
            If f.cfFormat = CfContents AndAlso (f.tymed And TYMED.TYMED_ISTREAM) <> 0 Then Return 0
            Return DV_E_FORMATETC
        End Function

        Public Function GetCanonicalFormatEtc(ByRef f As FORMATETC, ByRef result As FORMATETC) As Integer Implements ComData.GetCanonicalFormatEtc
            result = f
            result.ptd = IntPtr.Zero
            Return &H40130                                          ' DATA_S_SAMEFORMATETC
        End Function

        ''' <summary>Programs report here what they did with the paste; nothing to keep.</summary>
        Public Sub SetData(ByRef f As FORMATETC, ByRef medium As STGMEDIUM, release As Boolean) Implements ComData.SetData
            If release Then ReleaseStgMedium(medium)
        End Sub

        Public Function EnumFormatEtc(direction As DATADIR) As IEnumFORMATETC Implements ComData.EnumFormatEtc
            If direction <> DATADIR.DATADIR_GET Then Throw New NotImplementedException()
            Dim all As FORMATETC() = {Format(CfList, TYMED.TYMED_HGLOBAL), Format(CfContents, TYMED.TYMED_ISTREAM), Format(CfEffect, TYMED.TYMED_HGLOBAL)}
            Dim e As IEnumFORMATETC = Nothing
            Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(all.Length, all, e))
            Return e
        End Function

        Public Function DAdvise(ByRef f As FORMATETC, flags As ADVF, sink As IAdviseSink, ByRef connection As Integer) As Integer Implements ComData.DAdvise
            connection = 0
            Return OLE_E_ADVISENOTSUPPORTED
        End Function
        Public Sub DUnadvise(connection As Integer) Implements ComData.DUnadvise
            Throw New COMException("Advise", OLE_E_ADVISENOTSUPPORTED)
        End Sub
        Public Function EnumDAdvise(ByRef e As IEnumSTATDATA) As Integer Implements ComData.EnumDAdvise
            e = Nothing
            Return OLE_E_ADVISENOTSUPPORTED
        End Function

        Public Sub SetAsyncMode(async As Boolean) Implements IDataObjectAsyncCapability.SetAsyncMode
        End Sub
        Public Sub GetAsyncMode(ByRef async As Boolean) Implements IDataObjectAsyncCapability.GetAsyncMode
            async = True
        End Sub
        Public Sub StartOperation(reserved As IntPtr) Implements IDataObjectAsyncCapability.StartOperation
            Log.Write("DIAG start")
            _busy = True
        End Sub
        Public Sub InOperation(ByRef busy As Boolean) Implements IDataObjectAsyncCapability.InOperation
            busy = _busy
        End Sub
        Public Sub EndOperation(result As Integer, reserved As IntPtr, effects As UInteger) Implements IDataObjectAsyncCapability.EndOperation
            _busy = False
        End Sub

        <DllImport("user32.dll", CharSet:=CharSet.Unicode)> Private Shared Function RegisterClipboardFormatW(name As String) As UInteger
        End Function
        <DllImport("kernel32.dll")> Private Shared Function GlobalAlloc(flags As UInteger, size As UIntPtr) As IntPtr
        End Function
        <DllImport("kernel32.dll")> Private Shared Function GlobalLock(h As IntPtr) As IntPtr
        End Function
        <DllImport("kernel32.dll")> Private Shared Function GlobalUnlock(h As IntPtr) As Boolean
        End Function
        <DllImport("ole32.dll")> Private Shared Sub ReleaseStgMedium(ByRef m As STGMEDIUM)
        End Sub
        <DllImport("shell32.dll")> Private Shared Function SHCreateStdEnumFmtEtc(count As Integer, <[In], MarshalAs(UnmanagedType.LPArray)> formats As FORMATETC(), ByRef e As IEnumFORMATETC) As Integer
        End Function
    End Class

    ''' <summary>One file of the other PC as Windows reads it.</summary>
    <ComVisible(True)>
    Public Class ClipStream
        Implements ComStream

        Private Const STG_E_READFAULT As Integer = &H8003001E
        Private Const STG_E_ACCESSDENIED As Integer = &H80030005
        Private ReadOnly _reader As ClipReader
        Private ReadOnly _item As ClipItem

        Public Sub New(reader As ClipReader, item As ClipItem)
            _reader = reader : _item = item
        End Sub

        Public Sub Read(pv As Byte(), cb As Integer, pcbRead As IntPtr) Implements ComStream.Read
            Dim n As Integer
            Try
                n = _reader.Read(pv, 0, cb)
            Catch ex As Exception
                Log.Write("Pasting " & _item.Name & " stopped: " & ex.Message)
                Throw New COMException(ex.Message, STG_E_READFAULT)
            End Try
            If pcbRead <> IntPtr.Zero Then Marshal.WriteInt32(pcbRead, n)
        End Sub

        Public Sub Seek(move As Long, origin As Integer, newPosition As IntPtr) Implements ComStream.Seek
            Dim p As Long = move + If(origin = 1, _reader.Position, If(origin = 2, _item.Size, 0L))
            If p < 0 Then Throw New COMException("Seek", &H80030001)
            _reader.Position = p
            If newPosition <> IntPtr.Zero Then Marshal.WriteInt64(newPosition, p)
        End Sub

        Public Sub Stat(ByRef s As ComTypes.STATSTG, flags As Integer) Implements ComStream.Stat
            Dim t As Long = _item.Modified.ToFileTimeUtc()
            s = New ComTypes.STATSTG With {.type = 2, .cbSize = _item.Size,
                                           .mtime = New ComTypes.FILETIME With {.dwLowDateTime = BitConverter.ToInt32(BitConverter.GetBytes(t), 0), .dwHighDateTime = CInt(t >> 32)}}
            If (flags And 1) = 0 Then s.pwcsName = Path.GetFileName(_item.Name)
        End Sub

        Public Sub CopyTo(target As ComStream, cb As Long, pcbRead As IntPtr, pcbWritten As IntPtr) Implements ComStream.CopyTo
            Dim buf(256 * 1024 - 1) As Byte, done As Long = 0
            Dim got As IntPtr = Marshal.AllocCoTaskMem(4)
            Try
                While done < cb
                    Read(buf, CInt(Math.Min(buf.Length, cb - done)), got)
                    Dim n As Integer = Marshal.ReadInt32(got)
                    If n = 0 Then Exit While
                    target.Write(buf, n, IntPtr.Zero)
                    done += n
                End While
            Finally
                Marshal.FreeCoTaskMem(got)
            End Try
            If pcbRead <> IntPtr.Zero Then Marshal.WriteInt64(pcbRead, done)
            If pcbWritten <> IntPtr.Zero Then Marshal.WriteInt64(pcbWritten, done)
        End Sub

        Public Sub Write(pv As Byte(), cb As Integer, pcbWritten As IntPtr) Implements ComStream.Write
            Throw New COMException("Read only", STG_E_ACCESSDENIED)
        End Sub
        Public Sub SetSize(size As Long) Implements ComStream.SetSize
            Throw New COMException("Read only", STG_E_ACCESSDENIED)
        End Sub
        Public Sub Commit(flags As Integer) Implements ComStream.Commit
        End Sub
        Public Sub Revert() Implements ComStream.Revert
        End Sub
        Public Sub LockRegion(offset As Long, cb As Long, type As Integer) Implements ComStream.LockRegion
            Throw New COMException("Lock", &H80030001)
        End Sub
        Public Sub UnlockRegion(offset As Long, cb As Long, type As Integer) Implements ComStream.UnlockRegion
            Throw New COMException("Lock", &H80030001)
        End Sub
        Public Sub Clone(ByRef copy As ComStream) Implements ComStream.Clone
            Throw New NotImplementedException()
        End Sub
    End Class

End Namespace
