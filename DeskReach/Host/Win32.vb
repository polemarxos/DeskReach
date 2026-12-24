Option Strict On
Imports System.Runtime.InteropServices
Imports System.Text

Namespace DeskReach

    ''' <summary>Windows functions used by the host and viewer.</summary>
    Friend NotInheritable Class Win32
        <StructLayout(LayoutKind.Sequential)> Public Structure POINT
            Public X As Integer, Y As Integer
        End Structure
        <StructLayout(LayoutKind.Sequential)> Public Structure RECT
            Public Left As Integer, Top As Integer, Right As Integer, Bottom As Integer
        End Structure
        <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)> Public Structure MONITORINFOEX
            Public Size As Integer
            Public Monitor As RECT
            Public Work As RECT
            Public Flags As Integer
            <MarshalAs(UnmanagedType.ByValTStr, SizeConst:=32)> Public Device As String
        End Structure
        <StructLayout(LayoutKind.Sequential)> Public Structure CURSORINFO
            Public Size As Integer
            Public Flags As Integer
            Public Handle As IntPtr
            Public Pos As POINT
        End Structure
        <StructLayout(LayoutKind.Sequential)> Public Structure ICONINFO
            Public IsIcon As Boolean
            Public HotX As Integer
            Public HotY As Integer
            Public Mask As IntPtr
            Public Color As IntPtr
        End Structure
        <StructLayout(LayoutKind.Sequential)> Public Structure BITMAPINFOHEADER
            Public Size As Integer
            Public Width As Integer
            Public Height As Integer
            Public Planes As Short
            Public BitCount As Short
            Public Compression As Integer
            Public SizeImage As Integer
            Public XPels As Integer
            Public YPels As Integer
            Public ClrUsed As Integer
            Public ClrImportant As Integer
        End Structure
        <StructLayout(LayoutKind.Sequential)> Public Structure MOUSEINPUT
            Public dx As Integer
            Public dy As Integer
            Public Data As Integer
            Public Flags As Integer
            Public Time As Integer
            Public Extra As IntPtr
        End Structure
        <StructLayout(LayoutKind.Sequential)> Public Structure KEYBDINPUT
            Public Vk As UShort
            Public Scan As UShort
            Public Flags As Integer
            Public Time As Integer
            Public Extra As IntPtr
        End Structure
        <StructLayout(LayoutKind.Explicit, Size:=40)> Public Structure INPUT          ' 64-bit layout (the app is win-x64)
            <FieldOffset(0)> Public Type As Integer
            <FieldOffset(8)> Public Mouse As MOUSEINPUT
            <FieldOffset(8)> Public Key As KEYBDINPUT
        End Structure
        <StructLayout(LayoutKind.Sequential)> Public Structure KBDLLHOOKSTRUCT
            Public Vk As Integer
            Public Scan As Integer
            Public Flags As Integer
            Public Time As Integer
            Public Extra As IntPtr
        End Structure

        Public Delegate Function MonitorEnumProc(hMon As IntPtr, hdc As IntPtr, ByRef r As RECT, data As IntPtr) As Boolean
        Public Delegate Function HookProc(code As Integer, wParam As IntPtr, lParam As IntPtr) As IntPtr

        <DllImport("user32.dll")> Public Shared Function EnumDisplayMonitors(hdc As IntPtr, clip As IntPtr, proc As MonitorEnumProc, data As IntPtr) As Boolean
        End Function
        <DllImport("user32.dll", CharSet:=CharSet.Unicode, EntryPoint:="GetMonitorInfoW")> Public Shared Function GetMonitorInfo(hMon As IntPtr, ByRef mi As MONITORINFOEX) As Boolean
        End Function
        <DllImport("user32.dll", SetLastError:=True)> Public Shared Function GetCursorInfo(ByRef ci As CURSORINFO) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function GetIconInfo(h As IntPtr, ByRef ii As ICONINFO) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function DrawIconEx(hdc As IntPtr, x As Integer, y As Integer, h As IntPtr, w As Integer, hgt As Integer, stepNo As Integer, brush As IntPtr, flags As Integer) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function GetSystemMetrics(i As Integer) As Integer
        End Function
        <DllImport("user32.dll", SetLastError:=True)> Public Shared Function SendInput(n As Integer, inputs As INPUT(), size As Integer) As Integer
        End Function
        <DllImport("user32.dll", SetLastError:=True)> Public Shared Function OpenInputDesktop(flags As Integer, inherit As Boolean, access As Integer) As IntPtr
        End Function
        <DllImport("user32.dll", SetLastError:=True)> Public Shared Function SetThreadDesktop(h As IntPtr) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function CloseDesktop(h As IntPtr) As Boolean
        End Function
        <DllImport("user32.dll", CharSet:=CharSet.Unicode, EntryPoint:="GetUserObjectInformationW")> Public Shared Function GetUserObjectInformation(h As IntPtr, index As Integer, sb As StringBuilder, len As Integer, ByRef needed As Integer) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function GetDC(h As IntPtr) As IntPtr
        End Function
        <DllImport("user32.dll")> Public Shared Function ReleaseDC(h As IntPtr, dc As IntPtr) As Integer
        End Function
        <DllImport("gdi32.dll")> Public Shared Function CreateCompatibleDC(dc As IntPtr) As IntPtr
        End Function
        <DllImport("gdi32.dll")> Public Shared Function DeleteDC(dc As IntPtr) As Boolean
        End Function
        <DllImport("gdi32.dll")> Public Shared Function SelectObject(dc As IntPtr, o As IntPtr) As IntPtr
        End Function
        <DllImport("gdi32.dll")> Public Shared Function DeleteObject(o As IntPtr) As Boolean
        End Function
        <DllImport("gdi32.dll")> Public Shared Function CreateDIBSection(dc As IntPtr, ByRef bi As BITMAPINFOHEADER, usage As Integer, ByRef bits As IntPtr, section As IntPtr, offset As Integer) As IntPtr
        End Function
        <DllImport("gdi32.dll", SetLastError:=True)> Public Shared Function BitBlt(dst As IntPtr, x As Integer, y As Integer, w As Integer, h As Integer, src As IntPtr, sx As Integer, sy As Integer, rop As Integer) As Boolean
        End Function
        <DllImport("gdi32.dll")> Public Shared Function StretchBlt(dst As IntPtr, x As Integer, y As Integer, w As Integer, h As Integer, src As IntPtr, sx As Integer, sy As Integer, sw As Integer, sh As Integer, rop As Integer) As Boolean
        End Function
        <DllImport("gdi32.dll")> Public Shared Function SetStretchBltMode(dc As IntPtr, mode As Integer) As Integer
        End Function
        <DllImport("gdi32.dll")> Public Shared Function SetBrushOrgEx(dc As IntPtr, x As Integer, y As Integer, old As IntPtr) As Boolean
        End Function
        <DllImport("gdi32.dll")> Public Shared Function GdiFlush() As Boolean
        End Function
        <DllImport("user32.dll", SetLastError:=True)> Public Shared Function SetWindowsHookEx(id As Integer, proc As HookProc, hMod As IntPtr, thread As Integer) As IntPtr
        End Function
        <DllImport("user32.dll")> Public Shared Function UnhookWindowsHookEx(h As IntPtr) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function CallNextHookEx(h As IntPtr, code As Integer, w As IntPtr, l As IntPtr) As IntPtr
        End Function
        <DllImport("kernel32.dll", CharSet:=CharSet.Unicode)> Public Shared Function GetModuleHandle(name As String) As IntPtr
        End Function
        <DllImport("user32.dll")> Public Shared Function AddClipboardFormatListener(h As IntPtr) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function RemoveClipboardFormatListener(h As IntPtr) As Boolean
        End Function
        <DllImport("kernel32.dll")> Public Shared Function SetThreadExecutionState(f As UInteger) As UInteger
        End Function
        <DllImport("winmm.dll")> Public Shared Function timeBeginPeriod(ms As Integer) As Integer
        End Function
        <DllImport("winmm.dll")> Public Shared Function timeEndPeriod(ms As Integer) As Integer
        End Function
        <DllImport("user32.dll")> Public Shared Function DestroyIcon(h As IntPtr) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function SetForegroundWindow(h As IntPtr) As Boolean
        End Function
        <DllImport("user32.dll")> Public Shared Function GetAsyncKeyState(vk As Integer) As Short
        End Function

        Public Shared Function Header(w As Integer, h As Integer) As BITMAPINFOHEADER
            Return New BITMAPINFOHEADER With {.Size = 40, .Width = w, .Height = -h, .Planes = 1, .BitCount = 32}      ' minus: first row on top
        End Function
    End Class

    ''' <summary>A 32-bit picture in memory that Windows can draw to and from.</summary>
    Friend NotInheritable Class DibSurface
        Implements IDisposable
        Public ReadOnly Property Dc As IntPtr
        Public ReadOnly Property Bits As IntPtr
        Public ReadOnly Property Width As Integer
        Public ReadOnly Property Height As Integer
        Private ReadOnly _bmp As IntPtr
        Private ReadOnly _old As IntPtr

        Public Sub New(w As Integer, h As Integer)
            Width = w : Height = h
            Dc = Win32.CreateCompatibleDC(IntPtr.Zero)
            Dim bi = Win32.Header(w, h)
            Dim p As IntPtr
            _bmp = Win32.CreateDIBSection(IntPtr.Zero, bi, 0, p, IntPtr.Zero, 0)
            If Dc = IntPtr.Zero OrElse _bmp = IntPtr.Zero Then Throw New InvalidOperationException("No memory for a " & w & "x" & h & " picture")
            Bits = p
            _old = Win32.SelectObject(Dc, _bmp)
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            Win32.SelectObject(Dc, _old)
            Win32.DeleteObject(_bmp)
            Win32.DeleteDC(Dc)
        End Sub
    End Class

End Namespace
