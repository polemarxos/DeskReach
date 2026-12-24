Option Strict On
Imports System.Text.Json.Nodes

Namespace DeskReach

    ''' <summary>Kinds of messages on a connection (and on the pipe between the helper and the app).</summary>
    Public NotInheritable Class Kind
        Public Const Json As Byte = 1
        Public Const File As Byte = 2
        Public Const Voice As Byte = 3
        Public Const Video As Byte = 4
        Public Const Input As Byte = 5
        Public Const Sound As Byte = 6
        ''' <summary>Pipe only: status and commands between the helper and the app.</summary>
        Public Const Local As Byte = 100
    End Class

    Public Module Json
        ' Values made in memory (o("x") = 5) and values read from text behave differently in System.Text.Json
        ' (GetValue(Of Long) fails on an in-memory Integer), so numbers and booleans are read through their JSON text.

        Private Function Node(o As JsonObject, name As String) As JsonNode
            Dim n As JsonNode = Nothing
            If o Is Nothing OrElse Not o.TryGetPropertyValue(name, n) Then Return Nothing
            Return n
        End Function

        Public Function Str(o As JsonObject, name As String, Optional def As String = "") As String
            Dim n As JsonNode = Node(o, name)
            If n Is Nothing Then Return def
            If n.GetValueKind() = System.Text.Json.JsonValueKind.String Then Return n.GetValue(Of String)()
            Return n.ToJsonString()
        End Function

        Public Function Num(o As JsonObject, name As String, Optional def As Double = 0) As Double
            Dim n As JsonNode = Node(o, name)
            If n Is Nothing Then Return def
            Dim text As String = If(n.GetValueKind() = System.Text.Json.JsonValueKind.String, n.GetValue(Of String)(), n.ToJsonString())
            Dim d As Double
            If Double.TryParse(text, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, d) Then Return d
            Return def
        End Function

        Public Function Int(o As JsonObject, name As String, Optional def As Long = 0) As Long
            Dim n As JsonNode = Node(o, name)
            If n Is Nothing Then Return def
            Dim text As String = If(n.GetValueKind() = System.Text.Json.JsonValueKind.String, n.GetValue(Of String)(), n.ToJsonString())
            Dim l As Long
            If Long.TryParse(text, Globalization.NumberStyles.Integer, Globalization.CultureInfo.InvariantCulture, l) Then Return l
            Dim d As Double
            If Double.TryParse(text, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, d) AndAlso Not Double.IsNaN(d) AndAlso Math.Abs(d) < 9.0E+18 Then Return CLng(Math.Round(d))
            Return def
        End Function

        Public Function Bool(o As JsonObject, name As String, Optional def As Boolean = False) As Boolean
            Dim n As JsonNode = Node(o, name)
            If n Is Nothing Then Return def
            Select Case n.GetValueKind()
                Case System.Text.Json.JsonValueKind.True : Return True
                Case System.Text.Json.JsonValueKind.False : Return False
                Case Else : Return def
            End Select
        End Function

        Public Function Msg(type As String) As JsonObject
            Dim o As New JsonObject()
            o("t") = type
            Return o
        End Function
    End Module

End Namespace
