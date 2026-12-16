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

''' <summary>EXIFメタデータの扱い。無料版/有料版の両方で選べる。</summary>
Public Enum MetadataMode
    Keep = 0        ' 保持する(向きは画素へ適用し、タグは1へ書き換える)
    StripGpsOnly = 1 ' GPSだけ削除し、撮影情報などは保持する
    StripAll = 2    ' EXIFをすべて削除する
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
    ''' EXIFの扱い。Keep のとき JPEG/PNG 間ではEXIFを保持する
    ''' (向きは画素に適用済みのため、Orientationタグは1に書き換える)。
    ''' StripGpsOnly はGPSだけを消して他を保持し、StripAll はすべて消す。
    ''' WebPへの変換ではEXIFは引き継がれない。
    ''' </summary>
    Public Property Metadata As MetadataMode = MetadataMode.Keep

    ''' <summary>旧コード互換。True は StripAll、False は Keep に対応する。</summary>
    Public Property StripExif As Boolean
        Get
            Return Metadata = MetadataMode.StripAll
        End Get
        Set(value As Boolean)
            Metadata = If(value, MetadataMode.StripAll, MetadataMode.Keep)
        End Set
    End Property

    Public Function Clone() As ImageProcessOptions
        Return New ImageProcessOptions With {
            .Resize = Resize, .ResizeValue = ResizeValue, .NoUpscale = NoUpscale,
            .Format = Format, .Quality = Quality, .Metadata = Metadata}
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
    ''' <summary>入力にEXIFがあるか(先頭部分の解析による)。</summary>
    Public Property HasExif As Boolean
    ''' <summary>入力のEXIFにGPS情報があるか。</summary>
    Public Property HasGps As Boolean
    ''' <summary>EXIF Orientation(1-8)。不明・無しは1。</summary>
    Public Property Orientation As Integer = 1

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
    ''' <summary>出力にEXIFが残っているか(書き出し後の検証結果)。</summary>
    Public Property ExifPresentAfter As Boolean
    ''' <summary>出力にGPSが残っているか(書き出し後の検証結果)。</summary>
    Public Property GpsPresentAfter As Boolean
    ''' <summary>選択したメタデータ方針どおりか検証できたか。</summary>
    Public Property MetadataVerified As Boolean
End Class

''' <summary>ファイル/フォルダ収集の結果。読めなかったものは理由付きで残す。</summary>
Public Class CollectResult
    Public Property Items As New List(Of ImageItem)()
    ''' <summary>アクセス拒否・ジャンクション等で飛ばしたパスと理由。</summary>
    Public Property Skipped As New List(Of String)()
    ''' <summary>画像が無くても出力先へ作る空フォルダ(相対パス)。</summary>
    Public Property EmptyRelativeDirs As New List(Of String)()
End Class

''' <summary>一括変換の進捗通知。</summary>
Public Class BatchProgress
    Public Property Completed As Integer
    Public Property Total As Integer
    Public Property CurrentFile As String = ""
    Public Property Succeeded As Integer
    Public Property Failed As Integer
    Public ReadOnly Property Percent As Integer
        Get
            If Total <= 0 Then Return 100
            Return CInt(Math.Round(Completed * 100.0 / Total))
        End Get
    End Property
End Class

''' <summary>失敗した1件(失敗一覧・再実行用)。</summary>
Public Class BatchFailure
    Public Property Item As ImageItem
    Public Property Message As String = ""
End Class

''' <summary>一括変換全体の結果。</summary>
Public Class BatchResult
    Public Property Results As New List(Of ProcessResult)()
    Public Property Failures As New List(Of BatchFailure)()
    Public Property Cancelled As Boolean
    ''' <summary>キャンセル等で未処理のまま残った件数。</summary>
    Public Property NotStarted As Integer
    Public ReadOnly Property Succeeded As Integer
        Get
            Return Results.Where(Function(r) r.Success).Count()
        End Get
    End Property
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
