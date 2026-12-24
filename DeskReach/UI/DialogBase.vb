Option Strict On
Imports System.Collections.Generic
Imports System.Linq
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms

Namespace DeskReach

    ''' <summary>Common look of every dialog: title, content area, buttons at the bottom right.</summary>
    Public Class DialogBase
        Inherits Form

        Protected ReadOnly Body As New Panel() With {.Dock = DockStyle.Fill, .Padding = New Padding(24, 8, 24, 8), .BackColor = Theme.Bg}
        Protected ReadOnly Footer As New FlowLayoutPanel() With {.Dock = DockStyle.Bottom, .Height = 64, .FlowDirection = FlowDirection.RightToLeft,
                                                                 .Padding = New Padding(16, 14, 16, 14), .BackColor = Theme.Surface}
        Private ReadOnly _title As New Label() With {.Dock = DockStyle.Top, .Height = 58, .Padding = New Padding(22, 16, 22, 0), .Font = Theme.TitleFont,
                                                       .ForeColor = Theme.Text, .BackColor = Theme.Bg}

        Public Sub New(title As String, clientW As Integer, clientH As Integer)
            SuspendLayout()          ' resumed in OnLoad, after the subclass placed its controls (lets Windows scale them for the screen)
            _designWidth = clientW
            Theme.ApplyForm(Me)
            Text = title
            _title.Text = title
            FormBorderStyle = FormBorderStyle.FixedDialog
            MaximizeBox = False
            MinimizeBox = False
            ShowInTaskbar = False
            StartPosition = FormStartPosition.CenterParent
            AutoScaleMode = AutoScaleMode.Dpi
            AutoScaleDimensions = New SizeF(96.0F, 96.0F)
            ClientSize = New Size(clientW, clientH)
            Controls.Add(Body)
            Controls.Add(Footer)
            Controls.Add(_title)
        End Sub

        Protected Function AddButton(text As String, kind As ButtonStyle, Optional width As Integer = 120) As FlatButton
            Dim b As New FlatButton() With {.Text = text, .Kind = kind, .Size = New Size(width, 36), .Margin = New Padding(8, 0, 0, 0)}
            Footer.Controls.Add(b)
            Return b
        End Function

        ''' <summary>Places a control in the body at (x, y) relative to the padding.</summary>
        Protected Function Place(Of T As Control)(c As T, x As Integer, y As Integer, Optional width As Integer = -1) As T
            c.Location = New Point(Body.Padding.Left + x, Body.Padding.Top + y)
            If width > 0 Then c.Width = width
            Body.Controls.Add(c)
            Return c
        End Function

        ''' <summary>Usable width of the body at 96 DPI (controls are placed at 96 DPI; Windows scales them).</summary>
        Protected ReadOnly Property ContentWidth As Integer
            Get
                Return _designWidth - Body.Padding.Horizontal
            End Get
        End Property
        Private ReadOnly _designWidth As Integer

        Protected Overrides Sub OnLoad(e As EventArgs)
            ResumeLayout(True)
            MyBase.OnLoad(e)
        End Sub
    End Class

    Public Module UiHelpers
        ''' <summary>BeginInvoke that does nothing once the window is gone (late progress reports).</summary>
        Public Sub SafeBeginInvoke(c As Control, a As Action)
            Try
                If c IsNot Nothing AndAlso c.IsHandleCreated AndAlso Not c.IsDisposed Then c.BeginInvoke(a)
            Catch ex As ObjectDisposedException
            Catch ex As InvalidOperationException
            End Try
        End Sub
    End Module

End Namespace
