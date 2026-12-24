Option Strict On
Imports System.Runtime.InteropServices
Imports System.Threading.Tasks
Imports SharpGen.Runtime
Imports Vortice.Direct3D
Imports Vortice.Direct3D11
Imports Vortice.DXGI

Namespace DeskReach

    ''' <summary>
    ''' Reads one screen through the graphics card (Desktop Duplication): much quicker than the classic way, and it says
    ''' when nothing changed. Not available everywhere (turned screens, some remote sessions and two-card laptops).
    ''' </summary>
    Friend NotInheritable Class FastCapture
        Implements IDisposable

        Public Enum Outcome
            NewPicture
            Unchanged
            ''' <summary>No picture yet: use the classic way this time.</summary>
            NotYet
            ''' <summary>Windows ended it (other desktop, new resolution): make a new one.</summary>
            Lost
        End Enum

        Private Const TimedOut As Integer = &H887A0027
        Private _device As ID3D11Device
        Private _context As ID3D11DeviceContext
        Private _dup As IDXGIOutputDuplication
        Private _copy As ID3D11Texture2D
        Private _had As Boolean
        Private ReadOnly _w As Integer, _h As Integer

        ''' <summary>Throws when this screen can't be read this way.</summary>
        Public Sub New(s As ScreenInfo)
            _w = s.W : _h = s.H
            Dim doing As String = ""
            Try
                Using factory As IDXGIFactory1 = DXGI.CreateDXGIFactory1(Of IDXGIFactory1)()
                    Dim a As UInteger = 0
                    While _dup Is Nothing
                        Dim adapter As IDXGIAdapter1 = Nothing
                        If factory.EnumAdapters1(a, adapter).Failure Then Exit While
                        a += 1UI
                        Using adapter
                            Dim n As UInteger = 0
                            While _dup Is Nothing
                                Dim o As IDXGIOutput = Nothing
                                If adapter.EnumOutputs(n, o).Failure Then Exit While
                                n += 1UI
                                Using o
                                    Dim d As OutputDescription = o.Description
                                    Dim r = d.DesktopCoordinates
                                    If r.Left <> s.X OrElse r.Top <> s.Y OrElse r.Right - r.Left <> s.W OrElse r.Bottom - r.Top <> s.H Then Continue While
                                    If CInt(d.Rotation) > 1 Then Throw New NotSupportedException("The screen is turned")
                                    doing = "device on " & adapter.Description1.Description
                                    D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, {FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0}, _device, _context).CheckError()
                                    doing = "duplication on " & adapter.Description1.Description
                                    Using o1 As IDXGIOutput1 = o.QueryInterface(Of IDXGIOutput1)()
                                        _dup = o1.DuplicateOutput(_device)
                                    End Using
                                End Using
                            End While
                        End Using
                    End While
                End Using
                If _dup Is Nothing Then Throw New NotSupportedException("The screen was not found on a graphics card")
            Catch ex As SharpGenException
                Dispose()
                Throw New NotSupportedException("No " & doing & " (0x" & ex.HResult.ToString("X8") & ")", ex)
            Catch
                Dispose()
                Throw
            End Try
        End Sub

        Public Function Take(f As RawFrame) As Outcome
            Dim info As OutduplFrameInfo
            Dim res As IDXGIResource = Nothing
            Dim r As Result = _dup.AcquireNextFrame(0, info, res)
            If r.Code = TimedOut Then Return If(_had, Outcome.Unchanged, Outcome.NotYet)
            If r.Failure Then Return Outcome.Lost
            Try
                ' only the mouse moved: the picture is the same
                If info.LastPresentTime = 0 Then Return If(_had, Outcome.Unchanged, Outcome.NotYet)
                Using tex As ID3D11Texture2D = res.QueryInterface(Of ID3D11Texture2D)()
                    If _copy Is Nothing Then
                        Dim d As Texture2DDescription = tex.Description
                        If d.Width <> _w OrElse d.Height <> _h OrElse d.Format <> Format.B8G8R8A8_UNorm Then Throw New NotSupportedException("Unexpected picture " & d.Width & "x" & d.Height & " " & d.Format.ToString())
                        _copy = _device.CreateTexture2D(New Texture2DDescription(Format.B8G8R8A8_UNorm, d.Width, d.Height, 1UI, 1UI, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, 1UI, 0UI, ResourceOptionFlags.None))
                    End If
                    _context.CopyResource(_copy, tex)
                End Using
            Finally
                res?.Dispose()
                _dup.ReleaseFrame()
            End Try
            Dim m As MappedSubresource = _context.Map(_copy, 0UI, MapMode.Read, Vortice.Direct3D11.MapFlags.None)
            Try
                f.Resize(_w, _h)
                Dim src As IntPtr = m.DataPointer, pitch As Integer = CInt(m.RowPitch)
                Parallel.For(0, 4, Sub(k)
                                       For y As Integer = _h * k \ 4 To _h * (k + 1) \ 4 - 1
                                           Marshal.Copy(src + y * pitch, f.Data, y * _w * 4, _w * 4)
                                       Next
                                   End Sub)
            Finally
                _context.Unmap(_copy, 0UI)
            End Try
            _had = True
            Return Outcome.NewPicture
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            _dup?.Dispose() : _dup = Nothing
            _copy?.Dispose() : _copy = Nothing
            _context?.Dispose() : _context = Nothing
            _device?.Dispose() : _device = Nothing
        End Sub
    End Class

End Namespace
