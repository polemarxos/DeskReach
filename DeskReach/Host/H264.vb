Option Strict On
Imports System.Collections.Generic
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Threading
Imports SharpGen.Runtime
Imports Vortice.MediaFoundation

Namespace DeskReach

    ''' <summary>Settings of a Windows codec (ICodecAPI). Only the methods up to SetValue are needed, in their fixed order.</summary>
    <ComImport, Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)>
    Friend Interface ICodecApi
        <PreserveSig> Function IsSupported(ByRef api As Guid) As Integer
        <PreserveSig> Function IsModifiable(ByRef api As Guid) As Integer
        <PreserveSig> Function GetParameterRange(ByRef api As Guid, min As IntPtr, max As IntPtr, delta As IntPtr) As Integer
        <PreserveSig> Function GetParameterValues(ByRef api As Guid, values As IntPtr, count As IntPtr) As Integer
        <PreserveSig> Function GetDefaultValue(ByRef api As Guid, value As IntPtr) As Integer
        <PreserveSig> Function GetValue(ByRef api As Guid, value As IntPtr) As Integer
        <PreserveSig> Function SetValue(ByRef api As Guid, <MarshalAs(UnmanagedType.Struct)> ByRef value As Object) As Integer
    End Interface

    ''' <summary>What the encoder and the decoder share: the H.264 codecs that come with Windows and the graphics driver.</summary>
    Public MustInherit Class WindowsCodec
        Implements IDisposable

        Protected Shared ReadOnly Video As New Guid("73646976-0000-0010-8000-00AA00389B71")
        Protected Shared ReadOnly H264 As New Guid("34363248-0000-0010-8000-00AA00389B71")
        Protected Shared ReadOnly NV12 As New Guid("3231564E-0000-0010-8000-00AA00389B71")
        Protected Shared ReadOnly Encoders As New Guid("f79eac7d-e545-4387-bdee-d647d7bde42a")
        Protected Shared ReadOnly Decoders As New Guid("d6c02d4b-6833-45b4-971a-05a4b04bab91")
        Protected Shared ReadOnly LowLatency As New Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee")
        Protected Shared ReadOnly IsAsync As New Guid("f81a699a-649a-497d-8c73-29f8fed6ad7a")
        Protected Shared ReadOnly UnlockAsync As New Guid("e5666d6b-3422-4eb6-a421-da7db1f8e207")
        Protected Const NeedMoreInput As Integer = &HC00D6D72
        Protected Const StreamChange As Integer = &HC00D6D61
        Protected Const Second As Long = 10000000        ' Media Foundation counts in 100 ns

        Private Shared ReadOnly StartGate As New Object()
        Private Shared _started As Boolean
        Protected _codec As IMFTransform
        Protected _makesSamples As Boolean
        Protected _outSize As Integer

        Protected Shared Sub StartUp()
            SyncLock StartGate
                If _started Then Return
                MediaFactory.MFStartup(True).CheckError()
                _started = True
            End SyncLock
        End Sub

        ''' <summary>All codecs of a kind, best first.</summary>
        Protected Shared Function Find(category As Guid, flags As UInteger, input As Guid, output As Guid) As List(Of IMFActivate)
            StartUp()
            Dim i As New RegisterTypeInfo With {.GuidMajorType = Video, .GuidSubtype = input}
            Dim o As New RegisterTypeInfo With {.GuidMajorType = Video, .GuidSubtype = output}
            Return MediaFactory.MFTEnumEx(category, flags Or &H40UI, i, o).ToList()
        End Function

        Protected Sub ReadOutputInfo()
            Dim info As OutputStreamInfo = _codec.GetOutputStreamInfo(0)
            _makesSamples = (info.Flags And &H300) <> 0
            _outSize = info.Size
        End Sub

        Protected Shared Function MakeSample(data As Byte(), time As Long, duration As Long) As IMFSample
            Dim s As IMFSample = MediaFactory.MFCreateSample()
            Using b As IMFMediaBuffer = MediaFactory.MFCreateMemoryBuffer(data.Length)
                Dim p As IntPtr, max, cur As Integer
                b.Lock(p, max, cur)
                Marshal.Copy(data, 0, p, data.Length)
                b.Unlock()
                b.CurrentLength = data.Length
                s.AddBuffer(b)
            End Using
            s.SampleTime = time
            s.SampleDuration = duration
            Return s
        End Function

        ''' <summary>One finished sample, or Nothing with the reason in code.</summary>
        Protected Function TakeOutput(ByRef code As Integer, ByRef time As Long) As Byte()
            Dim o As New OutputDataBuffer With {.StreamID = 0}
            Dim own As IMFSample = Nothing
            If Not _makesSamples Then
                own = MediaFactory.MFCreateSample()
                Using b As IMFMediaBuffer = MediaFactory.MFCreateMemoryBuffer(Math.Max(_outSize, 65536))
                    own.AddBuffer(b)
                End Using
                o.Sample = own
            End If
            Dim status As ProcessOutputStatus
            Dim r As Result = _codec.ProcessOutput(ProcessOutputFlags.None, 1, o, status)
            code = r.Code
            Try
                o.Events?.Dispose()
                If r.Failure Then Return Nothing
                time = o.Sample.SampleTime
                Using b As IMFMediaBuffer = o.Sample.ConvertToContiguousBuffer()
                    Dim p As IntPtr, max, cur As Integer
                    b.Lock(p, max, cur)
                    Dim d(cur - 1) As Byte
                    Marshal.Copy(p, d, 0, cur)
                    b.Unlock()
                    Return d
                End Using
            Finally
                If own IsNot Nothing Then
                    own.Dispose()
                ElseIf o.Sample IsNot Nothing Then
                    o.Sample.Dispose()
                End If
            End Try
        End Function

        Public Overridable Sub Dispose() Implements IDisposable.Dispose
            _codec?.Dispose()
            _codec = Nothing
        End Sub
    End Class

    Public Class WindowsH264Encoder
        Inherits WindowsCodec
        Implements IVideoEncoder

        Private Shared ReadOnly RateMode As New Guid("1c0608e9-370c-4710-8a58-cb6181c42423")
        Private Shared ReadOnly MeanRate As New Guid("f7222374-2144-4815-b550-a37f8e12ee52")
        Private Shared ReadOnly BFrames As New Guid("8d390aac-dc5c-4200-b57f-814d04babab2")
        Private Shared ReadOnly GopSize As New Guid("95f31b26-95a4-41aa-9303-246a7fc6eef1")

        Private _activate As IMFActivate
        Private _events As IMFMediaEventGenerator
        Private _api As ICodecApi
        Private _rate As Integer
        Private ReadOnly _clock As System.Diagnostics.Stopwatch = System.Diagnostics.Stopwatch.StartNew()
        Private _lastTime As Long = -1
        Private ReadOnly _ids As New Dictionary(Of Long, Integer)
        Private _canFeed As Integer
        Private _ready As Integer

        Public ReadOnly Property Width As Integer Implements IVideoEncoder.Width
        Public ReadOnly Property Height As Integer Implements IVideoEncoder.Height
        Public ReadOnly Property Hardware As Boolean Implements IVideoEncoder.Hardware
        Public ReadOnly Property Name As String = "Windows" Implements IVideoEncoder.Name

        ''' <summary>
        ''' The first encoder that really works at this size: the graphics card's, then Windows' own. "Works" means that a
        ''' test picture comes back right from the decoder. Nothing if there is none.
        ''' </summary>
        Public Shared Function Create(w As Integer, h As Integer) As IVideoEncoder
            If w < 128 OrElse h < 128 OrElse w > 4096 OrElse h > 2304 Then Return Nothing
            For Each hw As Boolean In {True, False}
                Dim list As List(Of IMFActivate)
                Try
                    list = Find(Encoders, If(hw, 4UI, 1UI), NV12, H264)
                Catch ex As Exception
                    Log.Write("Looking for H.264 encoders failed", ex)
                    Continue For
                End Try
                Dim chosen As WindowsH264Encoder = Nothing
                For Each a As IMFActivate In list
                    If chosen IsNot Nothing Then
                        a.Dispose()
                        Continue For
                    End If
                    Dim name As String = "?"
                    Try
                        name = a.GetString(New Guid("314ffbae-5b41-4c95-9c19-4e7d586face3"))
                    Catch
                    End Try
                    Try
                        ' tried on a separate one, so the one in use starts fresh
                        Using t As New WindowsH264Encoder(a, name, hw, w, h)
                            t.Check()
                        End Using
                        chosen = New WindowsH264Encoder(a, name, hw, w, h)
                    Catch ex As Exception
                        Log.Write("H.264 encoder """ & name & """ can't be used", ex)
                    End Try
                Next
                If chosen IsNot Nothing Then Return chosen
            Next
            Return Nothing
        End Function

        Private Sub New(a As IMFActivate, name As String, hw As Boolean, w As Integer, h As Integer)
            _activate = a
            Me.Name = name : Hardware = hw : Width = w : Height = h
            Try
                _codec = a.ActivateObject(Of IMFTransform)()
                Dim cw As UInteger = CUInt((w + 1) And Not 1), ch As UInteger = CUInt((h + 1) And Not 1)
                Dim async As Boolean = False
                Using at As IMFAttributes = _codec.Attributes
                    If at IsNot Nothing Then
                        Dim v As UInteger = 0
                        async = at.GetUInt32(IsAsync, v).Success AndAlso v <> 0
                        If async Then at.Set(UnlockAsync, 1UI)
                        at.Set(LowLatency, 1UI)
                    End If
                End Using
                _api = TryCast(Marshal.GetObjectForIUnknown(_codec.NativePointer), ICodecApi)
                SetApi(LowLatency, True)
                SetApi(RateMode, 0UI)            ' constant bit rate: no bursts on the line
                SetApi(BFrames, 0UI)
                SetApi(GopSize, 900UI)           ' nothing gets lost on the way, so whole pictures are rarely needed
                _rate = 8000000
                SetApi(MeanRate, CUInt(_rate))

                Using o As IMFMediaType = MediaFactory.MFCreateMediaType()
                    o.Set(MediaTypeAttributeKeys.MajorType, Video)
                    o.Set(MediaTypeAttributeKeys.Subtype, H264)
                    o.Set(MediaTypeAttributeKeys.AvgBitrate, CUInt(_rate))
                    o.Set(MediaTypeAttributeKeys.InterlaceMode, 2UI)
                    o.Set(MediaTypeAttributeKeys.Mpeg2Profile, 77UI)
                    MediaFactory.MFSetAttributeSize(o, MediaTypeAttributeKeys.FrameSize, cw, ch).CheckError()
                    MediaFactory.MFSetAttributeRatio(o, MediaTypeAttributeKeys.FrameRate, 30UI, 1UI).CheckError()
                    MediaFactory.MFSetAttributeRatio(o, MediaTypeAttributeKeys.PixelAspectRatio, 1UI, 1UI).CheckError()
                    _codec.SetOutputType(0, o, 0)
                End Using
                Using i As IMFMediaType = MediaFactory.MFCreateMediaType()
                    i.Set(MediaTypeAttributeKeys.MajorType, Video)
                    i.Set(MediaTypeAttributeKeys.Subtype, NV12)
                    i.Set(MediaTypeAttributeKeys.InterlaceMode, 2UI)
                    i.Set(MediaTypeAttributeKeys.DefaultStride, cw)
                    MediaFactory.MFSetAttributeSize(i, MediaTypeAttributeKeys.FrameSize, cw, ch).CheckError()
                    MediaFactory.MFSetAttributeRatio(i, MediaTypeAttributeKeys.FrameRate, 30UI, 1UI).CheckError()
                    MediaFactory.MFSetAttributeRatio(i, MediaTypeAttributeKeys.PixelAspectRatio, 1UI, 1UI).CheckError()
                    _codec.SetInputType(0, i, 0)
                End Using
                ReadOutputInfo()
                If async Then _events = _codec.QueryInterface(Of IMFMediaEventGenerator)()
                _codec.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero)
                _codec.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero)
            Catch
                Close()
                Throw
            End Try
        End Sub

        Private Sub SetApi(what As Guid, value As Object)
            If _api Is Nothing Then Return
            Dim g As Guid = what
            Dim v As Object = value
            _api.SetValue(g, v)          ' not every encoder knows every setting
        End Sub

        ''' <summary>Encodes a moving test picture and compares what a decoder makes of it.</summary>
        Private Sub Check()
            Dim f As New RawFrame()
            f.Resize(Width, Height)
            Dim p As New Nv12Picture(Width, Height)
            Dim back As Nv12Picture = Nothing
            Dim backId As Integer = -1
            Dim sent As New List(Of Byte())
            Using d As New WindowsH264Decoder()
                For n As Integer = 0 To 5
                    For y As Integer = 0 To Height - 1
                        For x As Integer = 0 To Width - 1
                            Dim o As Integer = (y * Width + x) * 4
                            f.Data(o) = CByte((x \ 4 + n * 4) And 255)
                            f.Data(o + 1) = CByte((y \ 4) And 255)
                            f.Data(o + 2) = CByte(If(((x + n * 8) \ 64 + y \ 64) Mod 2 = 0, 200, 60))
                        Next
                    Next
                    p.FromBgra(f, 0, 0, Width, Height)
                    sent.Add(CType(p.Data.Clone(), Byte()))
                    For Each e In Encode(p, n, 8000000)
                        For Each g In d.Decode(e.Data, e.FrameId)
                            back = g.Picture : backId = g.FrameId
                        Next
                    Next
                Next
            End Using
            If backId < 3 Then Throw New InvalidOperationException("It holds back pictures (last one back: " & backId & " of 5)")
            Dim want As Byte() = sent(backId)
            Dim sum As Long = 0, count As Long = 0
            For plane As Integer = 0 To 1
                For y As Integer = 0 To If(plane = 0, p.Height, p.Height \ 2) - 1 Step 4
                    For x As Integer = 0 To p.Width - 1 Step 3
                        Dim a As Integer = (If(plane = 0, 0, p.Rows) + y) * p.Stride + x, b As Integer = (If(plane = 0, 0, back.Rows) + y) * back.Stride + x
                        sum += Math.Abs(CInt(want(a)) - back.Data(b))
                        count += 1
                    Next
                Next
            Next
            If sum / CDbl(count) > 14 Then Throw New InvalidOperationException("The test picture came back wrong (difference " & (sum / CDbl(count)).ToString("0.0") & ")")
        End Sub

        Public Function Encode(picture As Nv12Picture, frameId As Integer, bitrate As Integer) As List(Of (FrameId As Integer, Data As Byte())) Implements IVideoEncoder.Encode
            Dim result As New List(Of (FrameId As Integer, Data As Byte()))
            If Math.Abs(bitrate - _rate) > _rate \ 10 Then
                _rate = bitrate
                SetApi(MeanRate, CUInt(bitrate))
            End If
            Dim time As Long = Math.Max(_lastTime + Second \ 1000, _clock.ElapsedTicks * Second \ System.Diagnostics.Stopwatch.Frequency)
            _lastTime = time
            If _ids.Count > 60 Then _ids.Clear()
            _ids(time) = frameId
            Using s As IMFSample = MakeSample(picture.Data, time, Second \ 30)
                If _events Is Nothing Then
                    _codec.ProcessInput(0, s, 0)
                    While Take(result)
                    End While
                Else
                    WaitFor(Function() _canFeed > 0, 500, result)
                    If _canFeed = 0 Then Throw New TimeoutException("The graphics card's encoder doesn't answer.")
                    _canFeed -= 1
                    _codec.ProcessInput(0, s, 0)
                    Dim before As Integer = result.Count
                    ' most give the picture back at once; one that needs the next picture first is not waited for long
                    WaitFor(Function() result.Count > before, 60, result)
                End If
            End Using
            Return result
        End Function

        ''' <summary>Reads the events of a graphics card encoder until the condition holds or the time is over.</summary>
        Private Sub WaitFor(what As Func(Of Boolean), ms As Integer, result As List(Of (FrameId As Integer, Data As Byte())))
            Dim until As Long = Environment.TickCount64 + ms
            Dim spins As Integer = 0
            While True
                Dim e As IMFMediaEvent = Nothing
                Try
                    e = _events.GetEvent(1)                  ' 1 = don't wait
                Catch ex As SharpGenException When ex.HResult = &HC00D3E80         ' no event yet
                End Try
                If e IsNot Nothing Then
                    Dim type As Integer = CInt(e.EventType)
                    e.Dispose()
                    If type = 601 Then _canFeed += 1         ' wants a picture
                    If type = 602 Then Take(result)          ' has one
                    Continue While
                End If
                If what() OrElse Environment.TickCount64 > until Then Return
                spins += 1
                If spins < 20 Then Thread.Yield() Else Thread.Sleep(1)
            End While
        End Sub

        Private Function Take(result As List(Of (FrameId As Integer, Data As Byte()))) As Boolean
            Dim code As Integer, time As Long
            Dim d As Byte() = TakeOutput(code, time)
            If d IsNot Nothing Then
                Dim id As Integer
                If d.Length > 0 AndAlso _ids.Remove(time, id) Then result.Add((id, d))
                Return True
            End If
            If code = NeedMoreInput Then Return False
            If code = StreamChange Then
                Using t As IMFMediaType = _codec.GetOutputAvailableType(0, 0)
                    _codec.SetOutputType(0, t, 0)
                End Using
                ReadOutputInfo()
                Return True
            End If
            Throw New InvalidOperationException("The H.264 encoder stopped (0x" & code.ToString("X8") & ")")
        End Function

        Private Sub Close()
            _events?.Dispose() : _events = Nothing
            If _api IsNot Nothing Then Marshal.ReleaseComObject(_api)
            _api = Nothing
            MyBase.Dispose()
        End Sub

        Public Overrides Sub Dispose()
            Try
                If _codec IsNot Nothing Then MediaFactory.MFShutdownObject(_codec)
                _activate?.DetachObject()
            Catch
            End Try
            Close()
        End Sub
    End Class

    ''' <summary>The H.264 decoder of Windows, on the processor (it needs little even for a large screen).</summary>
    Public Class WindowsH264Decoder
        Inherits WindowsCodec
        Implements IVideoDecoder

        Private _w As Integer, _h As Integer, _stride As Integer
        Private ReadOnly _ids As New Dictionary(Of Long, Integer)
        Private _time As Long

        Public Sub New()
            Dim list As List(Of IMFActivate) = Find(Decoders, 1UI, H264, NV12)
            If list.Count = 0 Then Throw New NotSupportedException("Windows has no H.264 decoder here (N editions need the Media Feature Pack).")
            Try
                _codec = list(0).ActivateObject(Of IMFTransform)()
            Finally
                For Each a As IMFActivate In list
                    a.Dispose()
                Next
            End Try
            Using at As IMFAttributes = _codec.Attributes
                at?.Set(LowLatency, 1UI)
            End Using
            Using i As IMFMediaType = MediaFactory.MFCreateMediaType()
                i.Set(MediaTypeAttributeKeys.MajorType, Video)
                i.Set(MediaTypeAttributeKeys.Subtype, H264)
                _codec.SetInputType(0, i, 0)
            End Using
            PickOutput()
            _codec.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero)
            _codec.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero)
        End Sub

        Private Sub PickOutput()
            Dim n As Integer = 0
            While True
                Using t As IMFMediaType = _codec.GetOutputAvailableType(0, n)      ' throws after the last one
                    n += 1
                    If t.GetGUID(MediaTypeAttributeKeys.Subtype) <> NV12 Then Continue While
                    _codec.SetOutputType(0, t, 0)
                    Dim size As ULong = 0
                    If t.GetUInt64(MediaTypeAttributeKeys.FrameSize, size).Success Then
                        _w = CInt(size >> 32) : _h = CInt(size And &HFFFFFFFFUL)
                    End If
                    Dim st As UInteger = 0
                    _stride = If(t.GetUInt32(MediaTypeAttributeKeys.DefaultStride, st).Success AndAlso st >= _w AndAlso st < 32768UI, CInt(st), _w)
                    ReadOutputInfo()
                    Return
                End Using
            End While
        End Sub

        Public Function Decode(data As Byte(), frameId As Integer) As List(Of (FrameId As Integer, Picture As Nv12Picture)) Implements IVideoDecoder.Decode
            Dim result As New List(Of (FrameId As Integer, Picture As Nv12Picture))
            _time += Second \ 30
            If _ids.Count > 60 Then _ids.Clear()
            _ids(_time) = frameId
            Using s As IMFSample = MakeSample(data, _time, Second \ 30)
                _codec.ProcessInput(0, s, 0)
            End Using
            While True
                Dim code As Integer, time As Long
                Dim d As Byte() = TakeOutput(code, time)
                If d IsNot Nothing Then
                    Dim id As Integer
                    ' the buffer is packed: rows from its length, in case they are rounded up
                    Dim rows As Integer = d.Length * 2 \ 3 \ _stride
                    If _ids.Remove(time, id) AndAlso rows >= _h Then result.Add((id, New Nv12Picture(_w, _h, _stride, rows, d)))
                ElseIf code = NeedMoreInput Then
                    Return result
                ElseIf code = StreamChange Then
                    PickOutput()
                Else
                    Throw New InvalidOperationException("The H.264 decoder stopped (0x" & code.ToString("X8") & ")")
                End If
            End While
            Return result
        End Function
    End Class

End Namespace
