Option Strict On
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Drawing.Imaging
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.ServiceProcess
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    Public Module Program

        <STAThread>
        Public Function Main(args As String()) As Integer
            AddHandler AppDomain.CurrentDomain.UnhandledException, Sub(s, e) Log.Write("Unhandled", TryCast(e.ExceptionObject, Exception))
            AddHandler TaskScheduler.UnobservedTaskException, Sub(s, e)
                                                                  Log.Write("Unobserved task error", e.Exception)
                                                                  e.SetObserved()
                                                              End Sub
            Dim first As String = If(args.Length > 0, args(0), "")
            Select Case first
                Case "--service"
                    AppPaths.ServiceMode = True
                    Log.FileName = "service.txt"
                    ServiceBase.Run(New AdminService())
                    Return 0
                Case "--install-service", "--uninstall-service", "--set-access"
                    Log.FileName = "setup.txt"
                    Return Setup(args)
            End Select

            ' the same steps as the Update button, for the update test (.github/workflows/update-test.yml)
            If first = "--self-update" Then
                Try
                    Dim u As UpdateInfo = Updater.GetLatestAsync().GetAwaiter().GetResult()
                    If u Is Nothing OrElse u.Version <= Updater.CurrentVersion() Then Return 2
                    Updater.LaunchSwap(Updater.PrepareAsync(u, Nothing).GetAwaiter().GetResult())
                    Return 0
                Catch ex As Exception
                    Log.Write("Update failed", ex)
                    Return 3
                End Try
            End If

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)
            Application.EnableVisualStyles()
            Application.SetCompatibleTextRenderingDefault(False)
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException)
            VideoCodecs.NewEncoder = AddressOf WindowsH264Encoder.Create
            VideoCodecs.NewDecoder = Function() New WindowsH264Decoder()
            Select Case first
                Case "--helper"
                    AppPaths.ServiceMode = True
                    Log.FileName = "helper.txt"
                    AddHandler Application.ThreadException, Sub(s, e) Log.Write("Error", e.Exception)
                    Application.Run(New HelperContext())
                    Return 0
                Case "--screenshots", "--selftest"
                    AddHandler Application.ThreadException, Sub(s, e)
                                                                Log.Write("Check failed: " & e.Exception.ToString())
                                                                Environment.Exit(3)
                                                            End Sub
                    Return If(first = "--selftest", SelfTest.Run(args(1)), Screenshots.Run(args(1)))
            End Select

            AddHandler Application.ThreadException, Sub(s, e) ShowError(e.Exception)
            Lang.Use(AppSettings.Current.Language)
            Dim isFirst As Boolean
            Using show As New EventWaitHandle(False, EventResetMode.AutoReset, "Local\DeskReachShow", isFirst)
                If Not isFirst Then
                    show.Set()          ' already open: bring it to the front
                    Return 0
                End If
                Log.Write("DeskReach " & Updater.CurrentVersion().ToString(3) & " started")
                Dim access As New AccessStore(AccessStore.DefaultFile())
                If access.Data.SignalServer <> AppSettings.Current.SignalServer Then
                    access.Data.SignalServer = AppSettings.Current.SignalServer
                    access.Save()
                End If
                Dim anchor As New Control()
                Dim h As IntPtr = anchor.Handle
                Dim f As New MainForm(New HostCenter(anchor, access)) With {.StartHidden = Array.IndexOf(args, "--tray") >= 0}
                Dim t As New Thread(Sub()
                                        While show.WaitOne()
                                            SafeBeginInvoke(anchor, Sub() If Not f.IsDisposed Then f.ShowUp())
                                        End While
                                    End Sub) With {.IsBackground = True}
                t.Start()
                Application.Run(f)
                PeerConnection.WaitForGoodbyes(2000)
                Environment.Exit(0)
            End Using
            Return 0
        End Function

        Private _shown As Boolean
        Private Sub ShowError(ex As Exception)
            Log.Write("Error: " & ex.ToString())
            If _shown Then Return
            _shown = True
            MessageBox.Show(L("Something went wrong: ", "Κάτι πήγε στραβά: ") & ex.Message, "DeskReach", MessageBoxButtons.OK, MessageBoxIcon.Error)
            _shown = False
        End Sub

        ''' <summary>The administrator part of turning admin support on or off.</summary>
        Private Function Setup(args As String()) As Integer
            If Not Environment.IsPrivilegedProcess Then
                ' the uninstaller starts this without rights: Windows asks for them here
                If args(0) = "--uninstall-service" Then
                    If Not ServiceSetup.IsInstalled() Then Return 0
                    Return If(ServiceSetup.RunElevated("--uninstall-service"), 0, 1)
                End If
                Return 5
            End If
            Try
                Select Case args(0)
                    Case "--install-service" : ServiceSetup.Install(args(1), args(2))
                    Case "--uninstall-service" : ServiceSetup.Uninstall()
                    Case Else : ServiceSetup.SetAccess(args(1), args(2), args(3))
                End Select
                Return 0
            Catch ex As Exception
                Log.Write("Setup of admin support failed: " & ex.ToString())
                Return 1
            End Try
        End Function
    End Module

    ''' <summary>The helper of admin support: hosts the connection and shows the question and the bar, as the system.</summary>
    Public Class HelperContext
        Inherits ApplicationContext

        Private ReadOnly _anchor As New Control()
        Private ReadOnly _engine As HostEngine
        Private _banner As BannerForm

        Public Sub New()
            Dim access As New AccessStore(AccessStore.DefaultFile())
            Lang.Use(access.Data.Language)
            Dim h As IntPtr = _anchor.Handle
            Log.Write("Helper " & Updater.CurrentVersion().ToString(3) & " started")
            _engine = New HostEngine(access.LoadIdentity(), access, Environment.MachineName, New WindowsScreenSource(True), New ConsentPrompt(_anchor, True), New ServiceActions())
            AddHandler _engine.SessionChanged, Sub() SafeBeginInvoke(_anchor, AddressOf ShowBanner)
            Dim pipe As New HelperPipe(_engine)
            pipe.Start()
            _engine.Start(access.Data.SignalServer)
        End Sub

        Private Sub ShowBanner()
            _banner?.Dispose()
            _banner = Nothing
            Dim s As HostSession = _engine.Session
            If s Is Nothing Then
                _banner = BannerForm.Ended(_engine.LastEnd, _engine.LastName)
                Return
            End If
            _banner = New BannerForm(s.Peer.PeerName, (s.Permissions And Permission.Control) <> 0)
            AddHandler _banner.StopPressed, Sub() _engine.StopSession()
            _banner.Show()
        End Sub
    End Class

End Namespace
