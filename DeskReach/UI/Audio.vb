Option Strict On
Imports System.Collections.Generic
Imports Concentus
Imports Concentus.Enums
Imports NAudio.Codecs
Imports NAudio.CoreAudioApi
Imports NAudio.Wave
Imports NAudio.Wave.SampleProviders

Namespace DeskReach

    ''' <summary>
    ''' Voice (16 kHz μ-law, only while the user has the microphone on) and the sound of a PC (Opus, 48 kHz stereo).
    ''' </summary>
    Public Class AudioHub
        Implements IDisposable

        Private Shared ReadOnly VoiceFormat As New WaveFormat(16000, 16, 1)
        Private Shared ReadOnly SoundFormat As New WaveFormat(48000, 16, 2)
        Private Const FrameSamples As Integer = 960         ' 20 ms

        Private ReadOnly _sendVoice As Action(Of Byte())
        Private ReadOnly _sendSound As Action(Of Byte())
        Private ReadOnly _gate As New Object()
        Private _mic As WaveInEvent
        Private _loop As WasapiLoopbackCapture
        Private _loopBuffer As BufferedWaveProvider
        Private _loopSamples As ISampleProvider
        Private _encoder As IOpusEncoder
        Private _decoder As IOpusDecoder
        Private _voiceOut As WaveOutEvent, _voiceBuf As BufferedWaveProvider
        Private _soundOut As WaveOutEvent, _soundBuf As BufferedWaveProvider
        Private _voicePlayedAt As Long = Long.MinValue \ 2
        Private _failed As Boolean

        Shared Sub New()
            OpusCodecFactory.AttemptToUseNativeLibrary = False
        End Sub

        Public Sub New(sendVoice As Action(Of Byte()), sendSound As Action(Of Byte()))
            _sendVoice = sendVoice : _sendSound = sendSound
        End Sub

        Public ReadOnly Property MicOn As Boolean
            Get
                Return _mic IsNot Nothing
            End Get
        End Property

        ''' <summary>False when there is no microphone.</summary>
        Public Function SetMic(v As Boolean) As Boolean
            If v = MicOn Then Return True
            If Not v Then
                Dim m As WaveInEvent = _mic
                _mic = Nothing
                RemoveHandler m.DataAvailable, AddressOf OnMic
                m.Dispose()
                Return True
            End If
            Try
                If WaveInEvent.DeviceCount = 0 Then Return False
                Dim w As New WaveInEvent() With {.WaveFormat = VoiceFormat, .BufferMilliseconds = 40, .NumberOfBuffers = 3}
                AddHandler w.DataAvailable, AddressOf OnMic
                w.StartRecording()
                _mic = w
                Return True
            Catch ex As Exception
                Log.Write("Microphone failed", ex)
                Return False
            End Try
        End Function

        Private Sub OnMic(sender As Object, e As WaveInEventArgs)
            Dim n As Integer = e.BytesRecorded \ 2
            If n = 0 Then Return
            Dim enc(n - 1) As Byte
            For i As Integer = 0 To n - 1
                enc(i) = MuLawEncoder.LinearToMuLawSample(BitConverter.ToInt16(e.Buffer, i * 2))
            Next
            _sendVoice(enc)
        End Sub

        Public Sub PlayVoice(data As Byte())
            If data.Length > 8000 Then Return
            If Not Open(_voiceOut, _voiceBuf, VoiceFormat) Then Return
            _voicePlayedAt = Environment.TickCount64
            Dim pcm(data.Length * 2 - 1) As Byte
            For i As Integer = 0 To data.Length - 1
                BitConverter.TryWriteBytes(pcm.AsSpan(i * 2, 2), MuLawDecoder.MuLawToLinearSample(data(i)))
            Next
            If _voiceBuf.BufferedDuration.TotalMilliseconds > 600 Then _voiceBuf.ClearBuffer()
            _voiceBuf.AddSamples(pcm, 0, pcm.Length)
        End Sub

        Public Sub PlaySound(data As Byte())
            If Not Open(_soundOut, _soundBuf, SoundFormat) Then Return
            If _decoder Is Nothing Then _decoder = OpusCodecFactory.CreateDecoder(48000, 2)
            Dim pcm(FrameSamples * 2 - 1) As Short
            Dim n As Integer
            Try
                n = _decoder.Decode(data.AsSpan(), pcm.AsSpan(), FrameSamples, False)
            Catch ex As Exception
                Return          ' one bad packet
            End Try
            Dim b(n * 4 - 1) As Byte
            Buffer.BlockCopy(pcm, 0, b, 0, b.Length)
            If _soundBuf.BufferedDuration.TotalMilliseconds > 500 Then _soundBuf.ClearBuffer()
            _soundBuf.AddSamples(b, 0, b.Length)
        End Sub

        Private Function Open(ByRef dev As WaveOutEvent, ByRef buf As BufferedWaveProvider, f As WaveFormat) As Boolean
            If dev IsNot Nothing Then Return True
            If _failed Then Return False
            Try
                buf = New BufferedWaveProvider(f) With {.DiscardOnBufferOverflow = True, .BufferDuration = TimeSpan.FromSeconds(1.5)}
                Dim o As New WaveOutEvent() With {.DesiredLatency = 120}
                o.Init(buf)
                o.Play()
                dev = o
                Return True
            Catch ex As Exception
                Log.Write("No sound output", ex)
                _failed = True
                Return False
            End Try
        End Function

        ''' <summary>Starts or stops sending what this PC plays.</summary>
        Public Sub SetSendSound(v As Boolean)
            SyncLock _gate
                If v = (_loop IsNot Nothing) Then Return
                If Not v Then
                    Dim l As WasapiLoopbackCapture = _loop
                    _loop = Nothing
                    RemoveHandler l.DataAvailable, AddressOf OnLoop
                    l.Dispose()
                    Return
                End If
                Try
                    Dim c As New WasapiLoopbackCapture()
                    _loopBuffer = New BufferedWaveProvider(c.WaveFormat) With {.DiscardOnBufferOverflow = True, .ReadFully = False}
                    Dim s As ISampleProvider = _loopBuffer.ToSampleProvider()
                    If s.WaveFormat.Channels = 1 Then
                        s = New MonoToStereoSampleProvider(s)
                    ElseIf s.WaveFormat.Channels > 2 Then
                        s = New MultiplexingSampleProvider({s}, 2)       ' front left and right
                    End If
                    If s.WaveFormat.SampleRate <> 48000 Then s = New WdlResamplingSampleProvider(s, 48000)
                    _loopSamples = s
                    _encoder = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_AUDIO)
                    _encoder.Bitrate = 96000
                    _pendingCount = 0
                    AddHandler c.DataAvailable, AddressOf OnLoop
                    c.StartRecording()
                    _loop = c
                Catch ex As Exception
                    Log.Write("This PC's sound can't be sent", ex)
                End Try
            End SyncLock
        End Sub

        Private ReadOnly _pending(FrameSamples * 2 - 1) As Single
        Private _pendingCount As Integer

        Private Sub OnLoop(sender As Object, e As WaveInEventArgs)
            SyncLock _gate
                If _loop Is Nothing OrElse e.BytesRecorded = 0 Then Return
                _loopBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded)
                Dim packet(1499) As Byte
                Dim pcm(_pending.Length - 1) As Short
                While True
                    Dim n As Integer = _loopSamples.Read(_pending, _pendingCount, _pending.Length - _pendingCount)
                    If n = 0 Then Exit While
                    _pendingCount += n
                    If _pendingCount < _pending.Length Then Continue While
                    _pendingCount = 0
                    ' the other person's voice comes out of these speakers: don't send it back as an echo
                    If Environment.TickCount64 - _voicePlayedAt < 500 Then Continue While
                    For i As Integer = 0 To pcm.Length - 1
                        pcm(i) = CShort(Math.Max(-1.0F, Math.Min(1.0F, _pending(i))) * 32767)
                    Next
                    Dim len As Integer = _encoder.Encode(pcm.AsSpan(), FrameSamples, packet.AsSpan(), packet.Length)
                    _sendSound(packet.AsSpan(0, len).ToArray())
                End While
            End SyncLock
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            SetMic(False)
            SetSendSound(False)
            _voiceOut?.Dispose()
            _soundOut?.Dispose()
        End Sub
    End Class

End Namespace
