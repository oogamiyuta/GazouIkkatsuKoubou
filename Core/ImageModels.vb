Imports System.IO

''' <summary>出力形式。KeepOriginal は入力と同じ形式で書き出す。</summary>
Public Enum OutputFormat
    KeepOriginal = 0
    Png = 1
    Jpeg = 2
    WebP = 3
End Enum

''' <summary>リサイズの指定方法。</summary>
Public Enum ResizeMode
    None = 0        ' そのまま
    LongEdge = 1    ' 長辺を指定ピクセルに
    Width = 2       ' 幅を指定ピクセルに(高さは比率維持)
    Height = 3      ' 高さを指定ピクセルに(幅は比率維持)
    Percent = 4     ' 倍率(%)
End Enum

''' <summary>1回の変換に使う設定。無料版/有料版で共通。</summary>
Public Class ImageProcessOptions
    Public Property Resize As ResizeMode = ResizeMode.LongEdge
    ''' <summary>長辺/幅/高さのピクセル数、または倍率(%)。</summary>
    Public Property ResizeValue As Integer = 1600
    ''' <summary>True のとき、元より大きくなるリサイズはしない。</summary>
    Public Property NoUpscale As Boolean = True
    Public Property Format As OutputFormat = OutputFormat.KeepOriginal
    ''' <summary>JPEG/WebP の画質(1-100)。PNGでは使わない。</summary>
    Public Property Quality As Integer = 90
    ''' <summary>
    ''' EXIFを削除する(有料版)。False のとき JPEG/PNG 間ではEXIFを保持する
    ''' (向きは画素に適用済みのため、Orientationタグは1に書き換える)。
    ''' WebPへの変換ではEXIFは引き継がれない。
    ''' </summary>
    Public Property StripExif As Boolean = False

    Public Function Clone() As ImageProcessOptions
        Return New ImageProcessOptions With {
            .Resize = Resize, .ResizeValue = ResizeValue, .NoUpscale = NoUpscale,
            .Format = Format, .Quality = Quality, .StripExif = StripExif}
    End Function
End Class

''' <summary>入力ファイル1件分の情報。</summary>
Public Class ImageItem
    Public Property FullPath As String = ""
    ''' <summary>フォルダごと追加したときの相対パス(出力先で構造を保つ)。単体追加はファイル名のみ。</summary>
    Public Property RelativePath As String = ""
    Public Property Width As Integer
    Public Property Height As Integer
    Public Property FileSize As Long
    Public Property LoadError As String = ""

    Public ReadOnly Property FileName As String
        Get
            Return Path.GetFileName(FullPath)
        End Get
    End Property

    Public ReadOnly Property SizeText As String
        Get
            If LoadError <> "" Then Return "読み込み不可"
            Return $"{Width} x {Height}"
        End Get
    End Property
End Class

''' <summary>1ファイルの処理結果。</summary>
Public Class ProcessResult
    Public Property InputPath As String = ""
    Public Property OutputPath As String = ""
    Public Property Success As Boolean
    Public Property Message As String = ""
    Public Property OutputWidth As Integer
    Public Property OutputHeight As Integer
    Public Property OutputSize As Long
End Class

Public Module ImageFormats

    Public ReadOnly SupportedExtensions As String() = {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"}

    Public Function IsSupportedImage(path As String) As Boolean
        Dim ext = System.IO.Path.GetExtension(path).ToLowerInvariant()
        Return SupportedExtensions.Contains(ext)
    End Function

    ''' <summary>出力形式から拡張子(ドット付き)を返す。KeepOriginal は入力拡張子を正規化する。</summary>
    Public Function ExtensionFor(format As OutputFormat, inputPath As String) As String
        Select Case format
            Case OutputFormat.Png : Return ".png"
            Case OutputFormat.Jpeg : Return ".jpg"
            Case OutputFormat.WebP : Return ".webp"
            Case Else
                Dim ext = System.IO.Path.GetExtension(inputPath).ToLowerInvariant()
                ' BMP/GIF はそのまま書き出せないため PNG にする
                If ext = ".bmp" OrElse ext = ".gif" Then Return ".png"
                If ext = ".jpeg" Then Return ".jpg"
                Return ext
        End Select
    End Function

    Public Function FormatName(format As OutputFormat) As String
        Select Case format
            Case OutputFormat.Png : Return "PNG"
            Case OutputFormat.Jpeg : Return "JPEG"
            Case OutputFormat.WebP : Return "WebP"
            Case Else : Return "元のまま"
        End Select
    End Function

End Module
