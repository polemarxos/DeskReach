Imports System.Collections.Generic
Imports System.Threading
Imports DeskReach

''' <summary>Stands in for the Windows codecs: keeps the picture as it is, and can lag one picture behind.</summary>
Public Class RawCodec
    Implements IVideoEncoder, IVideoDecoder
    Private ReadOnly _w, _h, _lag As Integer
    Private ReadOnly _held As New Queue(Of (FrameId As Integer, Picture As Nv12Picture))
    Public Shared Encoded As Integer
    Public Broken As Boolean
    Public Sub New(w As Integer, h As Integer, Optional lag As Integer = 0)
        _w = w : _h = h : _lag = lag
    End Sub
    Public ReadOnly Property Width As Integer Implements IVideoEncoder.Width
        Get
            Return _w
        End Get
    End Property
    Public ReadOnly Property Height As Integer Implements IVideoEncoder.Height
        Get
            Return _h
        End Get
    End Property
    Public ReadOnly Property Hardware As Boolean = False Implements IVideoEncoder.Hardware
    Public ReadOnly Property Name As String = "raw" Implements IVideoEncoder.Name
    Public Function Encode(p As Nv12Picture, id As Integer, rate As Integer) As List(Of (FrameId As Integer, Data As Byte())) Implements IVideoEncoder.Encode
        If Broken Then Throw New Exception("broken")
        Interlocked.Increment(Encoded)
        Return New List(Of (FrameId As Integer, Data As Byte())) From {(id, CType(p.Data.Clone(), Byte()))}
    End Function
    Public Function Decode(d As Byte(), id As Integer) As List(Of (FrameId As Integer, Picture As Nv12Picture)) Implements IVideoDecoder.Decode
        If Broken Then Throw New Exception("broken")
        _held.Enqueue((id, New Nv12Picture(_w, _h, data:=d)))
        Dim r As New List(Of (FrameId As Integer, Picture As Nv12Picture))
        If _held.Count > _lag Then r.Add(_held.Dequeue())
        Return r
    End Function
    Public Sub Dispose() Implements IDisposable.Dispose
    End Sub
End Class
