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
                item.Orientation = OriginToOrientation(codec.EncodedOrigin)
                If IsSideways(codec.EncodedOrigin) Then
                    item.Width = h : item.Height = w
                Else
                    item.Width = w : item.Height = h
                End If
            End Using
        Catch ex As Exception
            item.LoadError = ex.Message
        End Try
        If item.LoadError = "" Then
            Try
                ' EXIF/GPSの有無は先頭部分だけ読んで判定する(JPEGのAPP1は先頭付近)
                Dim head = ReadHeadBytes(fullPath, 4 * 1024 * 1024)
                item.HasExif = ExifMetadata.ContainsExif(head)
                item.HasGps = ExifMetadata.HasGps(head)
                If item.HasExif Then
                    Dim tiff = ExifMetadata.ExtractTiff(head)
                    If tiff IsNot Nothing Then
                        item.Orientation = ExifMetadata.ReadOrientation(tiff)
                    End If
                End If
            Catch
                ' メタデータ判定の失敗で一覧表示を止めない
            End Try
        End If
        Return item
    End Function

    Private Function ReadHeadBytes(path As String, maxBytes As Integer) As Byte()
        Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
            Dim length = CInt(Math.Min(stream.Length, CLng(maxBytes)))
            Dim buffer(length - 1) As Byte
            Dim read = 0
            While read < length
                Dim n = stream.Read(buffer, read, length - read)
                If n <= 0 Then Exit While
                read += n
            End While
            If read < length Then Array.Resize(buffer, read)
            Return buffer
        End Using
    End Function

    Private Function OriginToOrientation(origin As SKEncodedOrigin) As Integer
        Select Case origin
            Case SKEncodedOrigin.TopRight : Return 2
            Case SKEncodedOrigin.BottomRight : Return 3
            Case SKEncodedOrigin.BottomLeft : Return 4
            Case SKEncodedOrigin.LeftTop : Return 5
            Case SKEncodedOrigin.RightTop : Return 6
            Case SKEncodedOrigin.RightBottom : Return 7
            Case SKEncodedOrigin.LeftBottom : Return 8
            Case Else : Return 1
        End Select
    End Function

    ''' <summary>ファイル/フォルダの混在リストから対象画像を集める。フォルダは再帰し相対パスを保つ。</summary>
    Public Function CollectImages(paths As IEnumerable(Of String)) As List(Of ImageItem)
        Return CollectImagesDetailed(paths).Items
    End Function

    ''' <summary>
    ''' 詳細版の収集。アクセス拒否フォルダやジャンクション/シンボリックリンクで
    ''' 全体を止めず、飛ばした理由を Skipped に残す。同名フォルダを複数落とした
    ''' ときは出力先で混ざらないよう相対パスの先頭に連番を付ける。
    ''' 画像の無い空フォルダも EmptyRelativeDirs に記録し、構造を保てるようにする。
    ''' </summary>
    Public Function CollectImagesDetailed(paths As IEnumerable(Of String)) As CollectResult
        Dim collected As New CollectResult()
        Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim usedRootNames As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        For Each p In paths
            Try
                If Directory.Exists(p) Then
                    CollectFolder(p, collected, seen, usedRootNames)
                ElseIf File.Exists(p) Then
                    If Not ImageFormats.IsSupportedImage(p) Then
                        collected.Skipped.Add($"{Path.GetFileName(p)}: 対応していない形式")
                        Continue For
                    End If
                    Dim full = Path.GetFullPath(p)
                    If seen.Add(full) Then
                        collected.Items.Add(Probe(full, Path.GetFileName(full)))
                    End If
                Else
                    collected.Skipped.Add($"{p}: 見つかりません")
                End If
            Catch ex As Exception
                collected.Skipped.Add($"{p}: {ex.Message}")
            End Try
        Next
        collected.Items.Sort(Function(a, b) String.Compare(a.RelativePath, b.RelativePath,
                                                           StringComparison.OrdinalIgnoreCase))
        collected.EmptyRelativeDirs.Sort(StringComparer.OrdinalIgnoreCase)
        Return collected
    End Function

    Private Sub CollectFolder(rootPath As String, collected As CollectResult,
                              seen As HashSet(Of String),
                              usedRootNames As HashSet(Of String))
        Dim root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar,
                                                     Path.AltDirectorySeparatorChar)
        Dim rootName = Path.GetFileName(root)
        If rootName = "" Then rootName = "folder"
        Dim relRoot = rootName
        Dim suffix = 1
        While Not usedRootNames.Add(relRoot)
            suffix += 1
            relRoot = $"{rootName} ({suffix})"
        End While

        ' 深さ優先の手作業走査。読めないフォルダは理由を残して次へ進む。
        Dim stack As New Stack(Of String)()
        stack.Push(root)
        Dim dirsWithImages As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim allRelDirs As New List(Of String)()
        While stack.Count > 0
            Dim dir = stack.Pop()
            Dim relDir = RelativeFromRoot(root, relRoot, dir)
            allRelDirs.Add(relDir)
            Dim entries As String()
            Try
                entries = Directory.GetFileSystemEntries(dir)
            Catch ex As Exception
                collected.Skipped.Add($"{relDir}: {ex.Message}")
                Continue While
            End Try
            Array.Sort(entries, StringComparer.OrdinalIgnoreCase)
            For Each entry In entries
                Try
                    Dim attrs = File.GetAttributes(entry)
                    If (attrs And FileAttributes.Directory) = FileAttributes.Directory Then
                        If (attrs And FileAttributes.ReparsePoint) = FileAttributes.ReparsePoint Then
                            collected.Skipped.Add(
                                $"{RelativeFromRoot(root, relRoot, entry)}: ジャンクション/リンクのため飛ばしました")
                        Else
                            stack.Push(entry)
                        End If
                    ElseIf ImageFormats.IsSupportedImage(entry) Then
                        Dim full = Path.GetFullPath(entry)
                        If seen.Add(full) Then
                            Dim rel = Path.Combine(relDir, Path.GetFileName(full))
                            collected.Items.Add(Probe(full, rel))
                            dirsWithImages.Add(relDir)
                        End If
                    End If
                Catch ex As Exception
                    collected.Skipped.Add($"{Path.GetFileName(entry)}: {ex.Message}")
                End Try
            Next
        End While
        For Each relDir In allRelDirs
            If Not dirsWithImages.Contains(relDir) Then
                collected.EmptyRelativeDirs.Add(relDir)
            End If
        Next
    End Sub

    Private Function RelativeFromRoot(root As String, relRoot As String, targetPath As String) As String
        Dim full = Path.GetFullPath(targetPath)
        If String.Equals(full.TrimEnd(Path.DirectorySeparatorChar), root,
                         StringComparison.OrdinalIgnoreCase) Then Return relRoot
        Dim rest = full.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar,
                                                        Path.AltDirectorySeparatorChar)
        Return Path.Combine(relRoot, rest)
    End Function

    ''' <summary>相対パスから「..」や絶対パス要素を取り除く(出力先の外へ出さない)。</summary>
    Public Function SanitizeRelativeDir(relativeDir As String) As String
        If String.IsNullOrWhiteSpace(relativeDir) Then Return ""
        Dim parts = relativeDir.Split({Path.DirectorySeparatorChar,
                                       Path.AltDirectorySeparatorChar},
                                      StringSplitOptions.RemoveEmptyEntries)
        Dim safe = parts.Where(Function(part) part <> "." AndAlso part <> ".." AndAlso
                                              Not part.Contains(":"c)).ToList()
        If safe.Count = 0 Then Return ""
        Return Path.Combine(safe.ToArray())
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
        Dim relDir = SanitizeRelativeDir(Path.GetDirectoryName(rel))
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
            Dim verify = ExifMetadata.VerifyMetadata(outputBytes, options.Metadata)
            result.ExifPresentAfter = verify.ExifPresent
            result.GpsPresentAfter = verify.GpsPresent
            result.MetadataVerified = verify.Verified
            If Not verify.Verified Then
                result.Success = False
                result.Message = "メタデータ検証に失敗しました(GPS/EXIFが残っています)"
                Return result
            End If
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

                    If options.Metadata <> MetadataMode.StripAll Then
                        Dim tiff = ExifMetadata.ExtractTiff(sourceBytes)
                        If tiff IsNot Nothing Then
                            Dim patched = ExifMetadata.PatchForOutput(tiff, resized.Width, resized.Height)
                            If options.Metadata = MetadataMode.StripGpsOnly Then
                                patched = ExifMetadata.RemoveGps(patched)
                            End If
                            output = ExifMetadata.InjectTiff(output, patched)
                        End If
                    End If
                    ' GPS残留の検証。消したはずのGPS/EXIFが残っていたら失敗にする。
                    Dim verify = ExifMetadata.VerifyMetadata(output, options.Metadata)
                    If Not verify.Verified Then
                        Throw New InvalidOperationException(
                            "メタデータ検証に失敗しました(GPS/EXIFが残っています)")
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

''' <summary>
''' 一括変換の実行部(UIから分離)。進捗通知、キャンセル、失敗一覧を担う。
''' キャンセルはファイル単位で効く(処理中の1件は最後まで書き切る)。
''' 元画像は上書きしない(ProcessFile の出力先分離による)。
''' </summary>
Public Module BatchRunner

    Public Function RunBatch(items As IList(Of ImageItem), outputRoot As String,
                             options As ImageProcessOptions,
                             Optional overlay As Action(Of SKBitmap) = Nothing,
                             Optional token As Threading.CancellationToken = Nothing,
                             Optional onProgress As Action(Of BatchProgress) = Nothing,
                             Optional emptyRelativeDirs As IEnumerable(Of String) = Nothing) As BatchResult
        Dim batch As New BatchResult()
        If emptyRelativeDirs IsNot Nothing Then
            For Each rel In emptyRelativeDirs
                Dim safe = ImageProcessor.SanitizeRelativeDir(rel)
                If safe <> "" Then
                    Try
                        Directory.CreateDirectory(Path.Combine(outputRoot, safe))
                    Catch
                        ' 空フォルダ作成失敗で変換全体を止めない
                    End Try
                End If
            Next
        End If

        Dim completed = 0
        For Each item In items
            If token.IsCancellationRequested Then
                batch.Cancelled = True
                Exit For
            End If
            If onProgress IsNot Nothing Then
                onProgress(New BatchProgress With {
                    .Completed = completed, .Total = items.Count,
                    .CurrentFile = item.FileName,
                    .Succeeded = batch.Succeeded, .Failed = batch.Failures.Count})
            End If
            Dim result = ImageProcessor.ProcessFile(item, outputRoot, options, overlay)
            batch.Results.Add(result)
            If Not result.Success Then
                batch.Failures.Add(New BatchFailure With {
                    .Item = item, .Message = result.Message})
            End If
            completed += 1
            If onProgress IsNot Nothing Then
                onProgress(New BatchProgress With {
                    .Completed = completed, .Total = items.Count,
                    .CurrentFile = item.FileName,
                    .Succeeded = batch.Succeeded, .Failed = batch.Failures.Count})
            End If
        Next
        batch.NotStarted = items.Count - completed
        If token.IsCancellationRequested AndAlso batch.NotStarted > 0 Then
            batch.Cancelled = True
        End If
        Return batch
    End Function

    ''' <summary>失敗一覧をコピー・保存しやすいテキストにする。</summary>
    Public Function FormatFailureList(batch As BatchResult) As String
        If batch Is Nothing OrElse batch.Failures.Count = 0 Then
            Return "失敗はありません。"
        End If
        Dim sb As New Text.StringBuilder()
        sb.AppendLine($"失敗 {batch.Failures.Count} 件")
        For Each failure In batch.Failures
            sb.AppendLine($"- {failure.Item.RelativePath}: {failure.Message}")
        Next
        Return sb.ToString()
    End Function

End Module
