Option Strict On
Imports System.Buffers.Binary
Imports System.Collections.Generic
Imports System.Threading.Tasks

Namespace DeskReach

    ''' <summary>A picture in the form H.264 works with: brightness for every pixel, colour for every 2x2 block.</summary>
    Public Class Nv12Picture
        Public ReadOnly Width As Integer            ' even
        Public ReadOnly Height As Integer
        ''' <summary>Bytes per row, and rows before the colour part starts (decoders round both up).</summary>
        Public ReadOnly Stride As Integer
        Public ReadOnly Rows As Integer
        Public ReadOnly Data As Byte()

        Public Sub New(w As Integer, h As Integer, Optional stride As Integer = 0, Optional rows As Integer = 0, Optional data As Byte() = Nothing)
            Width = (w + 1) And Not 1
            Height = (h + 1) And Not 1
            Me.Stride = If(stride = 0, Width, stride)
            Me.Rows = If(rows = 0, Height, rows)
            Me.Data = If(data, New Byte(Me.Stride * Me.Rows * 3 \ 2 - 1) {})
        End Sub

        Private Shared Function Clip(v As Integer) As Byte
            Return CByte(If(v < 0, 0, If(v > 255, 255, v)))
        End Function

        ''' <summary>Takes over one part of a BGRA picture (x and y even).</summary>
        Public Sub FromBgra(f As RawFrame, x0 As Integer, y0 As Integer, w As Integer, h As Integer)
            Dim src As Byte() = f.Data, d As Byte() = Data
            Dim x1 As Integer = Math.Min(x0 + w, f.Width), y1 As Integer = Math.Min(y0 + h, f.Height)
            For y As Integer = y0 To y1 - 1
                Dim s As Integer = (y * f.Width + x0) * 4, o As Integer = y * Stride + x0
                For x As Integer = x0 To x1 - 1
                    ' BT.709, 0-255, 16-bit fixed point
                    d(o) = CByte((src(s) * 4732 + src(s + 1) * 46871 + src(s + 2) * 13933 + 32768) >> 16)
                    s += 4 : o += 1
                Next
                If (x1 And 1) = 1 Then d(o) = d(o - 1)
            Next
            If (y1 And 1) = 1 Then Buffer.BlockCopy(d, (y1 - 1) * Stride + x0, d, y1 * Stride + x0, ((x1 + 1) And Not 1) - x0)
            For y As Integer = y0 To y1 - 1 Step 2
                Dim a As Integer = (y * f.Width + x0) * 4
                Dim down As Integer = If(y + 1 < f.Height, f.Width * 4, 0)
                Dim o As Integer = (Rows + (y >> 1)) * Stride + x0
                For x As Integer = x0 To x1 - 1 Step 2
                    Dim r As Integer = If(x + 1 < f.Width, 4, 0)
                    Dim b As Integer = CInt(src(a)) + src(a + r) + src(a + down) + src(a + down + r)
                    Dim g As Integer = CInt(src(a + 1)) + src(a + r + 1) + src(a + down + 1) + src(a + down + r + 1)
                    Dim q As Integer = CInt(src(a + 2)) + src(a + r + 2) + src(a + down + 2) + src(a + down + r + 2)
                    d(o) = Clip(((-7509 * q - 25259 * g + 32768 * b + 131072) >> 18) + 128)
                    d(o + 1) = Clip(((32768 * q - 29763 * g - 3005 * b + 131072) >> 18) + 128)
                    a += 8 : o += 2
                Next
            Next
        End Sub

        ''' <summary>Puts one part back into a BGRA picture.</summary>
        Public Sub ToBgra(f As RawFrame, x0 As Integer, y0 As Integer, w As Integer, h As Integer)
            Dim dst As Byte() = f.Data, d As Byte() = Data
            Dim x1 As Integer = Math.Min(x0 + w, f.Width), y1 As Integer = Math.Min(y0 + h, f.Height)
            For y As Integer = y0 To y1 - 1
                Dim o As Integer = (y * f.Width + x0) * 4, s As Integer = y * Stride + x0, c As Integer = (Rows + (y >> 1)) * Stride + x0
                For x As Integer = x0 To x1 - 1
                    Dim l As Integer = (CInt(d(s)) << 16) + 32768
                    Dim k As Integer = c + ((x - x0) And Not 1)
                    Dim u As Integer = CInt(d(k)) - 128, v As Integer = CInt(d(k + 1)) - 128
                    dst(o) = Clip((l + 121609 * u) >> 16)
                    dst(o + 1) = Clip((l - 12276 * u - 30679 * v) >> 16)
                    dst(o + 2) = Clip((l + 103206 * v) >> 16)
                    dst(o + 3) = 255
                    o += 4 : s += 1
                Next
            Next
        End Sub
    End Class

    Public Interface IVideoEncoder
        Inherits IDisposable
        ReadOnly Property Width As Integer
        ReadOnly Property Height As Integer
        ''' <summary>Runs on the graphics card.</summary>
        ReadOnly Property Hardware As Boolean
        ReadOnly Property Name As String
        ''' <summary>Usually gives this same frame back; an encoder may also hold it until the next one.</summary>
        Function Encode(picture As Nv12Picture, frameId As Integer, bitrate As Integer) As List(Of (FrameId As Integer, Data As Byte()))
    End Interface

    Public Interface IVideoDecoder
        Inherits IDisposable
        Function Decode(data As Byte(), frameId As Integer) As List(Of (FrameId As Integer, Picture As Nv12Picture))
    End Interface

    ''' <summary>The app puts the Windows codecs here; without them everything still works with JPEG.</summary>
    Public NotInheritable Class VideoCodecs
        ''' <summary>Width, height; Nothing when this PC has no working H.264 encoder.</summary>
        Public Shared Property NewEncoder As Func(Of Integer, Integer, IVideoEncoder)
        Public Shared Property NewDecoder As Func(Of IVideoDecoder)

        Public Shared Function TryDecoder() As IVideoDecoder
            Try
                Return NewDecoder?.Invoke()
            Catch ex As Exception
                Log.Write("No H.264 decoder on this PC", ex)
                Return Nothing
            End Try
        End Function
    End Class

    ''' <summary>The viewer's decoder stopped working: the host has to go back to JPEG.</summary>
    Public Class VideoFailedException
        Inherits Exception
        Public Sub New(inner As Exception)
            MyBase.New("H.264 decoding failed: " & inner.Message, inner)
        End Sub
    End Class

End Namespace
