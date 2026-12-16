Imports System.IO
Imports System.Text
Imports System.Text.Json

''' <summary>前回の設定(出力先と変換設定)の保存/読み込み。無料版/有料版で共通の場所を使う。</summary>
Public Class AppSettings
    Public Property OutputFolder As String = ""
    Public Property Resize As Integer = CInt(ResizeMode.LongEdge)
    Public Property ResizeValue As Integer = 1600
    Public Property NoUpscale As Boolean = True
    Public Property Format As Integer = CInt(OutputFormat.KeepOriginal)
    Public Property Quality As Integer = 90
    ''' <summary>EXIFの扱い(MetadataMode)。旧設定ファイルには無いため既定は保持。</summary>
    Public Property Metadata As Integer = CInt(MetadataMode.Keep)

    Public Function ToOptions() As ImageProcessOptions
        Return New ImageProcessOptions With {
            .Resize = CType(Resize, ResizeMode), .ResizeValue = ResizeValue,
            .NoUpscale = NoUpscale, .Format = CType(Format, OutputFormat),
            .Quality = Quality,
            .Metadata = CType(Math.Max(0, Math.Min(2, Metadata)), MetadataMode)}
    End Function

    Public Shared Function FromOptions(options As ImageProcessOptions, outputFolder As String) As AppSettings
        Return New AppSettings With {
            .OutputFolder = outputFolder, .Resize = CInt(options.Resize),
            .ResizeValue = options.ResizeValue, .NoUpscale = options.NoUpscale,
            .Format = CInt(options.Format), .Quality = options.Quality,
            .Metadata = CInt(options.Metadata)}
    End Function
End Class

Public Module SettingsStore

    Private Function SettingsPath() As String
        Return Path.Combine(Diagnostics.AppDataDir(), "settings.json")
    End Function

    Public Function Load() As AppSettings
        Try
            Dim path = SettingsPath()
            If File.Exists(path) Then
                Dim json = File.ReadAllText(path, Encoding.UTF8)
                Dim loaded = JsonSerializer.Deserialize(Of AppSettings)(json)
                If loaded IsNot Nothing Then Return loaded
            End If
        Catch
            ' 壊れた設定は既定値で起動する
        End Try
        Return New AppSettings()
    End Function

    Public Sub Save(settings As AppSettings)
        Try
            Dim json = JsonSerializer.Serialize(settings,
                New JsonSerializerOptions With {.WriteIndented = True})
            File.WriteAllText(SettingsPath(), json, New UTF8Encoding(False))
        Catch
            ' 保存失敗で本体を止めない
        End Try
    End Sub

    ''' <summary>selftest用の往復確認(任意パス)。</summary>
    Public Function SaveTo(path As String, settings As AppSettings) As Boolean
        Try
            Dim json = JsonSerializer.Serialize(settings,
                New JsonSerializerOptions With {.WriteIndented = True})
            File.WriteAllText(path, json, New UTF8Encoding(False))
            Return True
        Catch
            Return False
        End Try
    End Function

    Public Function LoadFrom(path As String) As AppSettings
        Try
            Dim json = File.ReadAllText(path, Encoding.UTF8)
            Return JsonSerializer.Deserialize(Of AppSettings)(json)
        Catch
            Return Nothing
        End Try
    End Function

End Module
