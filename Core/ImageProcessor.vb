Imports System.IO
Imports SkiaSharp

''' <summary>
''' 画像処理の中核。読み込み(EXIFの向きを画素へ適用)、リサイズ、形式変換、
''' EXIF保持/削除、出力先分離(元画像は上書きしない)を担う。
''' 透かしなどの上描きは overlay コールバックで受け取る(有料版が渡す)。
''' </summary>
Public Module ImageProcessor

    ''' <summary>画像の寸法とサイズだけを読む(プレビュー一覧用)。失敗時は LoadError に理由。</summary>
    Public Function Probe(fullPath As String, relativePath As String) As ImageItem
        Dim item As New ImageItem With {.FullPath = fullPath, .RelativePath = relativePath}
        Try
            Dim info As New FileInfo(fullPath)
            item.FileSize = info.Length
            Using codec = SKCodec.Create(fullPath)
                If codec Is Nothing Then
                    item.LoadError = "画像として読み込めません"
                    Return item
                End If
                Dim w = codec.Info.Width
                Dim h = codec.Info.Height
                If IsSideways(codec.EncodedOrigin) Then
                    item.Width = h : item.Height = w
                Else
                    item.Width = w : item.Height = h
                End If
            End Using
        Catch ex As Exception
            item.LoadError = ex.Message
        End Try
        Return item
    End Function

    ''' <summary>ファイル/フォルダの混在リストから対象画像を集める。フォルダは再帰し相対パスを保つ。</summary>
    Public Function CollectImages(paths As IEnumerable(Of String)) As List(Of ImageItem)
        Dim result As New List(Of ImageItem)()
        Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        For Each p In paths
            If Directory.Exists(p) Then
                Dim root = Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar)
                Dim parent = Path.GetDirectoryName(root)
                For Each file In Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    If Not ImageFormats.IsSupportedImage(file) Then Continue For
                    Dim full = Path.GetFullPath(file)
                    If Not seen.Add(full) Then Continue For
                    ' 出力先でフォルダ構造を保てるよう、親からの相対パスにする
                    Dim rel = If(String.IsNullOrEmpty(parent), Path.GetFileName(full),
                                 full.Substring(parent.Length).TrimStart(Path.DirectorySeparatorChar))
                    result.Add(Probe(full, rel))
                Next
            ElseIf File.Exists(p) AndAlso ImageFormats.IsSupportedImage(p) Then
                Dim full = Path.GetFullPath(p)
                If seen.Add(full) Then result.Add(Probe(full, Path.GetFileName(full)))
            End If
        Next
        result.Sort(Function(a, b) String.Compare(a.RelativePath, b.RelativePath,
                                                  StringComparison.OrdinalIgnoreCase))
        Return result
    End Function

    ''' <summary>リサイズ後の寸法を計算する(プレビュー表示と実処理で共通)。</summary>
    Public Function CalcOutputSize(srcWidth As Integer, srcHeight As Integer,
                                   options As ImageProcessOptions) As (Width As Integer, Height As Integer)
        If srcWidth <= 0 OrElse srcHeight <= 0 Then Return (srcWidth, srcHeight)
        Dim scale As Double = 1.0
        Select Case options.Resize
            Case ResizeMode.LongEdge
                scale = options.ResizeValue / Math.Max(srcWidth, srcHeight)
            Case ResizeMode.Width
                scale = options.ResizeValue / srcWidth
            Case ResizeMode.Height
                scale = options.ResizeValue / srcHeight
            Case ResizeMode.Percent
                scale = options.ResizeValue / 100.0
            Case Else
                scale = 1.0
        End Select
        If options.NoUpscale AndAlso scale > 1.0 Then scale = 1.0
        If scale <= 0 Then scale = 1.0
        Dim w = Math.Max(1, CInt(Math.Round(srcWidth * scale, MidpointRounding.AwayFromZero)))
        Dim h = Math.Max(1, CInt(Math.Round(srcHeight * scale, MidpointRounding.AwayFromZero)))
        Return (w, h)
    End Function

    ''' <summary>
    ''' 出力先パスを決める。元画像と同じパスには決してせず、既存ファイルがあれば
    ''' 「名前 (1).png」のように連番を付ける。
    ''' </summary>
    Public Function ResolveOutputPath(item As ImageItem, outputRoot As String,
                                      options As ImageProcessOptions) As String
        Dim rel = If(String.IsNullOrEmpty(item.RelativePath), item.FileName, item.RelativePath)
        Dim relDir = Path.GetDirectoryName(rel)
        Dim baseName = Path.GetFileNameWithoutExtension(rel)
        Dim ext = ImageFormats.ExtensionFor(options.Format, item.FullPath)
        Dim dir = If(String.IsNullOrEmpty(relDir), outputRoot, Path.Combine(outputRoot, relDir))
        Dim candidate = Path.Combine(dir, baseName & ext)
        Dim inputFull = Path.GetFullPath(item.FullPath)
        Dim n = 0
        While String.Equals(Path.GetFullPath(candidate), inputFull, StringComparison.OrdinalIgnoreCase) OrElse
              File.Exists(candidate)
            n += 1
            candidate = Path.Combine(dir, $"{baseName} ({n}){ext}")
        End While
        Return candidate
    End Function

    ''' <summary>
    ''' 1ファイルを変換して outputRoot 配下へ書き出す。例外は投げず結果に理由を入れる。
    ''' overlay はリサイズ後のビットマップへ上描きする処理(透かし等、有料版)。
    ''' </summary>
    Public Function ProcessFile(item As ImageItem, outputRoot As String,
                                options As ImageProcessOptions,
                                Optional overlay As Action(Of SKBitmap) = Nothing) As ProcessResult
        Dim result As New ProcessResult With {.InputPath = item.FullPath}
        Try
            If item.LoadError <> "" Then
                result.Message = item.LoadError
                Return result
            End If
            Dim sourceBytes = File.ReadAllBytes(item.FullPath)
            Dim outputBytes = ProcessBytes(sourceBytes, item.FullPath, options, overlay)
            Dim outPath = ResolveOutputPath(item, outputRoot, options)
            Directory.CreateDirectory(Path.GetDirectoryName(outPath))
            File.WriteAllBytes(outPath, outputBytes)
            result.OutputPath = outPath
            result.OutputSize = outputBytes.Length
            Using codec = SKCodec.Create(outPath)
                If codec IsNot Nothing Then
                    result.OutputWidth = codec.Info.Width
                    result.OutputHeight = codec.Info.Height
                End If
            End Using
            result.Success = True
            result.Message = "完了"
        Catch ex As Exception
            result.Success = False
            result.Message = ex.Message
        End Try
        Return result
    End Function

    ''' <summary>バイト列を変換する中核処理(selftestからも使う)。</summary>
    Public Function ProcessBytes(sourceBytes As Byte(), inputPathForFormat As String,
                                 options As ImageProcessOptions,
                                 Optional overlay As Action(Of SKBitmap) = Nothing) As Byte()
        Dim origin = SKEncodedOrigin.TopLeft
        Using ms As New MemoryStream(sourceBytes)
            Using codec = SKCodec.Create(ms)
                If codec IsNot Nothing Then origin = codec.EncodedOrigin
            End Using
        End Using

        Using decoded = SKBitmap.Decode(sourceBytes)
            If decoded Is Nothing Then Throw New InvalidDataException("画像として読み込めません")

            Using oriented = ApplyOrientation(decoded, origin)
                Dim size = CalcOutputSize(oriented.Width, oriented.Height, options)
                Using resized = ResizeBitmap(oriented, size.Width, size.Height)
                    If overlay IsNot Nothing Then overlay(resized)

                    Dim ext = ImageFormats.ExtensionFor(options.Format, inputPathForFormat)
                    Dim encodedFormat As SKEncodedImageFormat
                    Select Case ext
                        Case ".png" : encodedFormat = SKEncodedImageFormat.Png
                        Case ".webp" : encodedFormat = SKEncodedImageFormat.Webp
                        Case Else : encodedFormat = SKEncodedImageFormat.Jpeg
                    End Select

                    Dim quality = Math.Max(1, Math.Min(100, options.Quality))
                    Dim output As Byte()
                    If encodedFormat = SKEncodedImageFormat.Jpeg Then
                        ' JPEGは透過を持てないため白背景に合成する
                        Using flat = FlattenOnWhite(resized)
                            output = Encode(flat, encodedFormat, quality)
                        End Using
                    Else
                        output = Encode(resized, encodedFormat, quality)
                    End If

                    If Not options.StripExif Then
                        Dim tiff = ExifMetadata.ExtractTiff(sourceBytes)
                        If tiff IsNot Nothing Then
                            Dim patched = ExifMetadata.PatchForOutput(tiff, resized.Width, resized.Height)
                            output = ExifMetadata.InjectTiff(output, patched)
                        End If
                    End If
                    Return output
                End Using
            End Using
        End Using
    End Function

    Private Function Encode(bitmap As SKBitmap, format As SKEncodedImageFormat, quality As Integer) As Byte()
        Using data = bitmap.Encode(format, quality)
            If data Is Nothing Then Throw New InvalidOperationException("画像の書き出しに失敗しました")
            Return data.ToArray()
        End Using
    End Function

    Private Function ResizeBitmap(source As SKBitmap, width As Integer, height As Integer) As SKBitmap
        If source.Width = width AndAlso source.Height = height Then
            Return source.Copy()
        End If
        Dim info As New SKImageInfo(width, height, source.ColorType, source.AlphaType)
        Dim resized = source.Resize(info, New SKSamplingOptions(SKCubicResampler.Mitchell))
        If resized Is Nothing Then Throw New InvalidOperationException("リサイズに失敗しました")
        Return resized
    End Function

    Private Function FlattenOnWhite(source As SKBitmap) As SKBitmap
        Dim flat As New SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque)
        Using canvas As New SKCanvas(flat)
            canvas.Clear(SKColors.White)
            canvas.DrawBitmap(source, 0, 0, New SKSamplingOptions(SKFilterMode.Linear))
        End Using
        Return flat
    End Function

    Private Function IsSideways(origin As SKEncodedOrigin) As Boolean
        Return origin = SKEncodedOrigin.LeftTop OrElse origin = SKEncodedOrigin.RightTop OrElse
               origin = SKEncodedOrigin.RightBottom OrElse origin = SKEncodedOrigin.LeftBottom
    End Function

    ''' <summary>EXIFの向きを画素へ適用した新しいビットマップを返す。</summary>
    Private Function ApplyOrientation(source As SKBitmap, origin As SKEncodedOrigin) As SKBitmap
        If origin = SKEncodedOrigin.TopLeft OrElse origin = SKEncodedOrigin.Default Then
            Return source.Copy()
        End If
        Dim w = source.Width
        Dim h = source.Height
        Dim outW = If(IsSideways(origin), h, w)
        Dim outH = If(IsSideways(origin), w, h)
        Dim result As New SKBitmap(outW, outH, source.ColorType, source.AlphaType)
        Using canvas As New SKCanvas(result)
            Dim matrix As SKMatrix
            Select Case origin
                Case SKEncodedOrigin.TopRight ' 左右反転
                    matrix = New SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1)
                Case SKEncodedOrigin.BottomRight ' 180度
                    matrix = New SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1)
                Case SKEncodedOrigin.BottomLeft ' 上下反転
                    matrix = New SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1)
                Case SKEncodedOrigin.LeftTop ' 転置
                    matrix = New SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1)
                Case SKEncodedOrigin.RightTop ' 時計回り90度
                    matrix = New SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1)
                Case SKEncodedOrigin.RightBottom ' 反転+90度
                    matrix = New SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1)
                Case SKEncodedOrigin.LeftBottom ' 時計回り270度
                    matrix = New SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1)
                Case Else
                    matrix = SKMatrix.Identity
            End Select
            canvas.SetMatrix(matrix)
            canvas.DrawBitmap(source, 0, 0, New SKSamplingOptions(SKFilterMode.Linear))
        End Using
        Return result
    End Function

End Module
