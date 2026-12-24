Option Strict On
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Drawing.Text
Imports System.Windows.Forms

Namespace DeskReach

    Public Enum ButtonStyle
        Primary
        Danger
        Neutral
        Ghost
    End Enum

    ''' <summary>Flat rounded button; Glyph (icon font) and/or text.</summary>
    Public Class FlatButton
        Inherits Control

        Private _hover As Boolean, _down As Boolean
        Public Property Kind As ButtonStyle = ButtonStyle.Neutral
        Public Property Glyph As String = ""
        Public Property Radius As Integer = 8
        ''' <summary>Shown highlighted (toggle buttons such as the mic while talking).</summary>
        Public Property Active As Boolean
        Public Property ActiveColor As Color = Theme.Accent
        Public Property BigGlyph As Boolean

        Public Event Pressed As EventHandler
        Public Event Released As EventHandler

        Public Sub New()
            SetStyle(ControlStyles.AllPaintingInWmPaint Or ControlStyles.UserPaint Or ControlStyles.OptimizedDoubleBuffer Or
                     ControlStyles.ResizeRedraw Or ControlStyles.SupportsTransparentBackColor, True)
            SetStyle(ControlStyles.Selectable, True)
            Cursor = Cursors.Hand
            BackColor = Color.Transparent
            ForeColor = Theme.Text
            Font = Theme.UiFont
            Size = New Size(110, 36)
        End Sub

        Protected Overrides Sub OnMouseEnter(e As EventArgs)
            _hover = True : Invalidate() : MyBase.OnMouseEnter(e)
        End Sub
        Protected Overrides Sub OnMouseLeave(e As EventArgs)
            _hover = False : Invalidate() : MyBase.OnMouseLeave(e)
        End Sub
        Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
            If e.Button = MouseButtons.Left Then
                _down = True : Invalidate()
                RaiseEvent Pressed(Me, EventArgs.Empty)
            End If
            MyBase.OnMouseDown(e)
        End Sub
        Protected Overrides Sub OnMouseUp(e As MouseEventArgs)
            If _down Then
                _down = False : Invalidate()
                RaiseEvent Released(Me, EventArgs.Empty)
            End If
            MyBase.OnMouseUp(e)
        End Sub
        Protected Overrides Sub OnEnabledChanged(e As EventArgs)
            Invalidate() : MyBase.OnEnabledChanged(e)
        End Sub
        Protected Overrides Sub OnTextChanged(e As EventArgs)
            Invalidate() : MyBase.OnTextChanged(e)
        End Sub
        Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
            If e.KeyCode = Keys.Enter OrElse e.KeyCode = Keys.Space Then OnClick(EventArgs.Empty)
            MyBase.OnKeyDown(e)
        End Sub

        Public Sub PerformClick()
            If Enabled AndAlso Visible Then OnClick(EventArgs.Empty)
        End Sub
        Protected Overrides Sub OnGotFocus(e As EventArgs)
            Invalidate() : MyBase.OnGotFocus(e)
        End Sub
        Protected Overrides Sub OnLostFocus(e As EventArgs)
            Invalidate() : MyBase.OnLostFocus(e)
        End Sub

        Private Function FillColor() As Color
            Dim baseC As Color
            Select Case Kind
                Case ButtonStyle.Primary : baseC = If(_hover, Theme.AccentHover, Theme.Accent)
                Case ButtonStyle.Danger : baseC = If(_hover, Theme.RedHover, Theme.Red)
                Case ButtonStyle.Neutral : baseC = If(_hover, Theme.Surface3, Theme.Surface2)
                Case Else : baseC = If(_hover, Color.FromArgb(40, 255, 255, 255), Color.Transparent)
            End Select
            If Active Then baseC = ActiveColor
            If _down AndAlso baseC.A = 255 Then baseC = Theme.Blend(baseC, Color.Black, 0.15)
            If Not Enabled AndAlso baseC.A = 255 Then baseC = Theme.Blend(baseC, Theme.Surface, 0.55)
            Return baseC
        End Function

        Protected Overrides Sub OnPaint(e As PaintEventArgs)
            Dim g As Graphics = e.Graphics
            g.SmoothingMode = SmoothingMode.AntiAlias
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit
            Dim r As New RectangleF(0.5F, 0.5F, Width - 1.0F, Height - 1.0F)
            Dim fill As Color = FillColor()
            Dim rad As Single = Theme.PxF(Me, Radius)
            If fill.A > 0 Then
                Using p As GraphicsPath = Theme.RoundRect(r, rad), b As New SolidBrush(fill)
                    g.FillPath(b, p)
                End Using
            End If
            If Focused AndAlso ShowFocusCues Then
                Using p As GraphicsPath = Theme.RoundRect(New RectangleF(1.5F, 1.5F, Width - 3.0F, Height - 3.0F), rad), pen As New Pen(Color.FromArgb(160, 255, 255, 255), 1.5F)
                    g.DrawPath(pen, p)
                End Using
            End If
            Dim fg As Color = If(Enabled, ForeColor, Theme.Muted)
            Dim gf As Font = If(BigGlyph, Theme.IconFontBig, Theme.IconFont)
            Dim flags As TextFormatFlags = TextFormatFlags.VerticalCenter Or TextFormatFlags.NoPadding Or TextFormatFlags.SingleLine Or TextFormatFlags.EndEllipsis
            If Glyph <> "" AndAlso Text <> "" Then
                Dim measure As TextFormatFlags = TextFormatFlags.NoPadding Or TextFormatFlags.SingleLine     ' no ellipsis: it would measure against an empty box
                Dim gs As Size = TextRenderer.MeasureText(g, Glyph, gf, Size.Empty, measure)
                Dim ts As Size = TextRenderer.MeasureText(g, Text, Font, Size.Empty, measure)
                Dim gap As Integer = Theme.Px(Me, 8)
                Dim total As Integer = gs.Width + gap + ts.Width
                Dim x As Integer = Math.Max(Theme.Px(Me, 6), (Width - total) \ 2)
                TextRenderer.DrawText(g, Glyph, gf, New Rectangle(x, 0, gs.Width, Height), fg, flags)
                TextRenderer.DrawText(g, Text, Font, New Rectangle(x + gs.Width + gap, 0, Width - x - gs.Width - gap - 2, Height), fg, flags)
            ElseIf Glyph <> "" Then
                TextRenderer.DrawText(g, Glyph, gf, ClientRectangle, fg, flags Or TextFormatFlags.HorizontalCenter)
            Else
                TextRenderer.DrawText(g, Text, Font, New Rectangle(Theme.Px(Me, 6), 0, Width - Theme.Px(Me, 12), Height), fg, flags Or TextFormatFlags.HorizontalCenter)
            End If
        End Sub
    End Class

End Namespace
