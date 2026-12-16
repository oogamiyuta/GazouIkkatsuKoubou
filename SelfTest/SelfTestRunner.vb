Imports System.IO
Imports System.Security.Cryptography
Imports System.Text
Imports System.Threading
Imports SkiaSharp

''' <summary>
''' 自動検証(無料版)。生成した架空画像で、リサイズ寸法、形式変換(PNG/JPEG/WebP)、
''' EXIF保持と向き適用、元画像を上書きしないこと、フォルダ収集、異常入力、
''' 設定の保存往復を機械検証し、サンプル画像も生成する。
''' </summary>
Public Module SelfTestRunner

    Private _passed As Integer
    Private _failed As Integer
    Private ReadOnly _log As New StringBuilder()

    Public Function Run(outputDir As String) As Integer
        _passed = 0
        _failed = 0
        _log.Clear()
        Directory.CreateDirectory(outputDir)

        TestCalcSize()
        TestResizeAndConvert(outputDir)
        TestExifPreserve(outputDir)
        TestGpsModes(outputDir)
        TestOrientation(outputDir)
        TestOrientationVariants(outputDir)
        TestBatchAndStructure(outputDir)
        TestNoOverwrite(outputDir)
        TestCollect(outputDir)
        TestInvalidInput(outputDir)
        TestAlphaToJpeg(outputDir)
        TestEditionGates()
        TestSettingsRoundTrip(outputDir)
        WriteSamples(outputDir)

        Dim summary = $"selftest: {_passed} passed, {_failed} failed"
        _log.AppendLine(summary)
        Console.WriteLine(_log.ToString())
        File.WriteAllText(Path.Combine(outputDir, "selftest-report.txt"),
                          _log.ToString(), New UTF8Encoding(False))
        Return If(_failed = 0, 0, 1)
    End Function

    Private Sub Check(name As String, condition As Boolean, Optional detail As String = "")
        If condition Then
            _passed += 1
            _log.AppendLine($"PASS {name}")
        Else
            _failed += 1
            _log.AppendLine($"FAIL {name} {detail}")
        End If
    End Sub

    ' ---------- テスト用画像の生成(架空) ----------

    ''' <summary>グラデーション+図形の架空画像をPNGバイト列で作る。</summary>
    Public Function MakeSamplePng(width As Integer, height As Integer) As Byte()
        Using bitmap As New SKBitmap(width, height)
            Using canvas As New SKCanvas(bitmap)
                Using paint As New SKPaint With {.IsAntialias = True}
                    paint.Shader = SKShader.CreateLinearGradient(
                        New SKPoint(0, 0), New SKPoint(width, height),
                        {New SKColor(80, 140, 220), New SKColor(240, 180, 90)},
                        SKShaderTileMode.Clamp)
                    canvas.DrawRect(New SKRect(0, 0, width, height), paint)
                    paint.Shader = Nothing
                    paint.Color = New SKColor(255, 255, 255, 200)
                    canvas.DrawCircle(width * 0.3F, height * 0.35F, Math.Min(width, height) * 0.18F, paint)
                    paint.Color = New SKColor(40, 60, 120, 220)
                    canvas.DrawRect(New SKRect(width * 0.55F, height * 0.55F,
                                               width * 0.9F, height * 0.85F), paint)
                End Using
            End Using
            Using data = bitmap.Encode(SKEncodedImageFormat.Png, 100)
                Return data.ToArray()
            End Using
        End Using
    End Function

    ''' <summary>最小構成のEXIF(TIFF)を作る。MakeとOrientation入り。実在情報は含まない。</summary>
    Public Function MakeSampleTiff(orientation As Integer) As Byte()
        ' リトルエンディアン、IFD0に Make(0x010F) と Orientation(0x0112)
        Dim makeText = Encoding.ASCII.GetBytes("SampleCam" & ChrW(0))
        Using ms As New MemoryStream()
            Dim w As New BinaryWriter(ms)
            w.Write(Encoding.ASCII.GetBytes("II"))
            w.Write(CUShort(42))
            w.Write(CUInt(8)) ' IFD0オフセット
            w.Write(CUShort(2)) ' エントリ数
            ' Make: ASCII, 値データはIFDの後ろ(8+2+24+4=38)
            w.Write(CUShort(&H10F)) : w.Write(CUShort(2)) : w.Write(CUInt(makeText.Length))
            w.Write(CUInt(38))
            ' Orientation: SHORT 1個
            w.Write(CUShort(&H112)) : w.Write(CUShort(3)) : w.Write(CUInt(1))
            w.Write(CUShort(orientation)) : w.Write(CUShort(0))
            w.Write(CUInt(0)) ' 次のIFDなし
            w.Write(makeText)
            w.Flush()
            Return ms.ToArray()
        End Using
    End Function

    Public Function DecodeSize(data As Byte()) As (Width As Integer, Height As Integer)
        Using ms As New MemoryStream(data)
            Using codec = SKCodec.Create(ms)
                If codec Is Nothing Then Return (0, 0)
                Return (codec.Info.Width, codec.Info.Height)
            End Using
        End Using
    End Function

    ' ---------- 個別テスト ----------

    Private Sub TestCalcSize()
        Dim opt As New ImageProcessOptions With {.Resize = ResizeMode.LongEdge, .ResizeValue = 800}
        Dim s = ImageProcessor.CalcOutputSize(1600, 1200, opt)
        Check("寸法 長辺800", s.Width = 800 AndAlso s.Height = 600, $"({s.Width}x{s.Height})")

        opt = New ImageProcessOptions With {.Resize = ResizeMode.Width, .ResizeValue = 400}
        s = ImageProcessor.CalcOutputSize(1600, 1200, opt)
        Check("寸法 幅400", s.Width = 400 AndAlso s.Height = 300, $"({s.Width}x{s.Height})")

        opt = New ImageProcessOptions With {.Resize = ResizeMode.Percent, .ResizeValue = 50}
        s = ImageProcessor.CalcOutputSize(1000, 333, opt)
        Check("寸法 50%", s.Width = 500 AndAlso s.Height = 167, $"({s.Width}x{s.Height})")

        opt = New ImageProcessOptions With {.Resize = ResizeMode.LongEdge, .ResizeValue = 4000,
                                            .NoUpscale = True}
        s = ImageProcessor.CalcOutputSize(800, 600, opt)
        Check("寸法 拡大しない", s.Width = 800 AndAlso s.Height = 600, $"({s.Width}x{s.Height})")

        opt.NoUpscale = False
        s = ImageProcessor.CalcOutputSize(800, 600, opt)
        Check("寸法 拡大許可", s.Width = 4000 AndAlso s.Height = 3000, $"({s.Width}x{s.Height})")

        opt = New ImageProcessOptions With {.Resize = ResizeMode.None}
        s = ImageProcessor.CalcOutputSize(123, 45, opt)
        Check("寸法 そのまま", s.Width = 123 AndAlso s.Height = 45, $"({s.Width}x{s.Height})")
    End Sub

    Private Sub TestResizeAndConvert(outputDir As String)
        Dim png = MakeSamplePng(800, 600)

        Dim opt As New ImageProcessOptions With {
            .Resize = ResizeMode.LongEdge, .ResizeValue = 400, .Format = OutputFormat.Jpeg}
        Dim jpg = ImageProcessor.ProcessBytes(png, "sample.png", opt)
        Check("変換 PNG->JPEGマジック", jpg.Length > 2 AndAlso jpg(0) = &HFF AndAlso jpg(1) = &HD8)
        Dim size = DecodeSize(jpg)
        Check("変換 JPEG寸法400x300", size.Width = 400 AndAlso size.Height = 300,
              $"({size.Width}x{size.Height})")

        opt = New ImageProcessOptions With {
            .Resize = ResizeMode.Width, .ResizeValue = 200, .Format = OutputFormat.WebP, .Quality = 85}
        Dim webp = ImageProcessor.ProcessBytes(png, "sample.png", opt)
        Check("変換 PNG->WebPマジック",
              webp.Length > 12 AndAlso Encoding.ASCII.GetString(webp, 0, 4) = "RIFF" AndAlso
              Encoding.ASCII.GetString(webp, 8, 4) = "WEBP")
        size = DecodeSize(webp)
        Check("変換 WebP寸法200x150", size.Width = 200 AndAlso size.Height = 150,
              $"({size.Width}x{size.Height})")

        opt = New ImageProcessOptions With {.Resize = ResizeMode.None, .Format = OutputFormat.Png}
        Dim back = ImageProcessor.ProcessBytes(jpg, "sample.jpg", opt)
        Check("変換 JPEG->PNGマジック",
              back.Length > 4 AndAlso back(0) = 137 AndAlso back(1) = 80 AndAlso
              back(2) = 78 AndAlso back(3) = 71)
        size = DecodeSize(back)
        Check("変換 PNG寸法維持", size.Width = 400 AndAlso size.Height = 300,
              $"({size.Width}x{size.Height})")

        ' 画質を下げるとJPEGが小さくなる(写真風グラデーションで確認)
        Dim hi = ImageProcessor.ProcessBytes(png, "s.png", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg, .Quality = 95})
        Dim lo = ImageProcessor.ProcessBytes(png, "s.png", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg, .Quality = 30})
        Check("変換 画質でサイズ変化", lo.Length < hi.Length, $"(hi={hi.Length} lo={lo.Length})")
    End Sub

    Private Sub TestExifPreserve(outputDir As String)
        Dim png = MakeSamplePng(320, 240)
        Dim jpegOpt As New ImageProcessOptions With {.Resize = ResizeMode.None,
                                                     .Format = OutputFormat.Jpeg}
        Dim jpegPlain = ImageProcessor.ProcessBytes(png, "s.png", jpegOpt)
        Dim jpegExif = ExifMetadata.InjectTiff(jpegPlain, MakeSampleTiff(1))
        Check("EXIF 埋め込み検出", ExifMetadata.ContainsExif(jpegExif))
        Check("EXIF 無しは検出しない", Not ExifMetadata.ContainsExif(jpegPlain))

        ' 無料版(StripExif=False)はJPEG->JPEGでEXIFを保持する
        Dim kept = ImageProcessor.ProcessBytes(jpegExif, "s.jpg", New ImageProcessOptions With {
            .Resize = ResizeMode.LongEdge, .ResizeValue = 160, .Format = OutputFormat.Jpeg,
            .StripExif = False})
        Check("EXIF 無料版は保持", ExifMetadata.ContainsExif(kept))
        Dim keptText = Encoding.ASCII.GetString(kept)
        Check("EXIF Makeタグ保持", keptText.Contains("SampleCam"))

        ' JPEG->PNGでもeXIfとして保持する
        Dim keptPng = ImageProcessor.ProcessBytes(jpegExif, "s.jpg", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Png, .StripExif = False})
        Check("EXIF JPEG->PNG保持", ExifMetadata.ContainsExif(keptPng))

        ' 削除指定(有料版の経路)では残らない
        Dim stripped = ImageProcessor.ProcessBytes(jpegExif, "s.jpg", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg, .StripExif = True})
        Check("EXIF 削除指定で消える", Not ExifMetadata.ContainsExif(stripped))
        Check("EXIF 削除後も画像は有効", DecodeSize(stripped).Width = 320)
    End Sub

    Private Sub TestOrientation(outputDir As String)
        ' 横長画像に Orientation=6(時計回り90度)を付けると、出力は縦長になる
        Dim png = MakeSamplePng(320, 240)
        Dim jpegPlain = ImageProcessor.ProcessBytes(png, "s.png", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg})
        Dim rotated = ExifMetadata.InjectTiff(jpegPlain, MakeSampleTiff(6))
        Dim output = ImageProcessor.ProcessBytes(rotated, "s.jpg", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg, .StripExif = False})
        Dim size = DecodeSize(output)
        Check("向き Orientation6で縦長化", size.Width = 240 AndAlso size.Height = 320,
              $"({size.Width}x{size.Height})")
        ' 保持したEXIFのOrientationは1に書き換わっている(二重回転防止)
        Dim tiff = ExifMetadata.ExtractTiff(output)
        Check("向き 保持EXIFのタグは1", tiff IsNot Nothing AndAlso ReadOrientation(tiff) = 1,
              $"(orientation={If(tiff Is Nothing, -1, ReadOrientation(tiff))})")
    End Sub

    Private Function ReadOrientation(tiff As Byte()) As Integer
        ' MakeSampleTiff由来の構造(IFD0の2番目がOrientation)を直接読む
        If tiff.Length < 38 Then Return -1
        Dim ifd0 = BitConverter.ToUInt32(tiff, 4)
        Dim count = BitConverter.ToUInt16(tiff, CInt(ifd0))
        For i = 0 To count - 1
            Dim entry = CInt(ifd0) + 2 + i * 12
            If BitConverter.ToUInt16(tiff, entry) = &H112 Then
                Return BitConverter.ToUInt16(tiff, entry + 8)
            End If
        Next
        Return -1
    End Function

    Private Sub TestNoOverwrite(outputDir As String)
        Dim dir = Path.Combine(outputDir, "no-overwrite")
        If Directory.Exists(dir) Then Directory.Delete(dir, True)
        Directory.CreateDirectory(dir)
        Dim inputPath = Path.Combine(dir, "photo.png")
        File.WriteAllBytes(inputPath, MakeSamplePng(200, 150))
        Dim beforeHash = HashOf(inputPath)

        ' 出力先が入力と同じフォルダでも、元ファイルは上書きされない
        Dim item = ImageProcessor.Probe(inputPath, "photo.png")
        Dim opt As New ImageProcessOptions With {.Resize = ResizeMode.LongEdge,
                                                 .ResizeValue = 100,
                                                 .Format = OutputFormat.Png}
        Dim result = ImageProcessor.ProcessFile(item, dir, opt)
        Check("上書き防止 成功", result.Success, result.Message)
        Check("上書き防止 別名になる",
              Not String.Equals(result.OutputPath, inputPath, StringComparison.OrdinalIgnoreCase),
              $"({result.OutputPath})")
        Check("上書き防止 元ファイル不変", HashOf(inputPath) = beforeHash)
        Check("上書き防止 連番名", Path.GetFileName(result.OutputPath) = "photo (1).png",
              $"({Path.GetFileName(result.OutputPath)})")

        ' もう一度実行すると (2) になる
        Dim result2 = ImageProcessor.ProcessFile(item, dir, opt)
        Check("上書き防止 連番が進む", Path.GetFileName(result2.OutputPath) = "photo (2).png",
              $"({Path.GetFileName(result2.OutputPath)})")
    End Sub

    Private Function HashOf(path As String) As String
        Using sha = SHA256.Create()
            Return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(path)))
        End Using
    End Function

    Private Sub TestCollect(outputDir As String)
        Dim collectRoot = Path.Combine(outputDir, "collect")
        If Directory.Exists(collectRoot) Then Directory.Delete(collectRoot, True)
        Dim root = Path.Combine(collectRoot, "album")
        Directory.CreateDirectory(Path.Combine(root, "sub"))
        File.WriteAllBytes(Path.Combine(root, "a.png"), MakeSamplePng(64, 48))
        File.WriteAllBytes(Path.Combine(root, "sub", "b.png"), MakeSamplePng(64, 48))
        File.WriteAllText(Path.Combine(root, "memo.txt"), "not an image")
        Dim items = ImageProcessor.CollectImages({root})
        Check("収集 フォルダ再帰で2件", items.Count = 2, $"(count={items.Count})")
        Check("収集 相対パス保持",
              items.Any(Function(i) i.RelativePath.Replace("\"c, "/"c) = "album/sub/b.png"),
              $"({String.Join(",", items.Select(Function(i) i.RelativePath))})")
        Check("収集 寸法が読める", items.All(Function(i) i.Width = 64 AndAlso i.Height = 48))
    End Sub

    Private Sub TestInvalidInput(outputDir As String)
        Dim dir = Path.Combine(outputDir, "invalid")
        If Directory.Exists(dir) Then Directory.Delete(dir, True)
        Directory.CreateDirectory(dir)
        Dim brokenPath = Path.Combine(dir, "broken.png")
        File.WriteAllText(brokenPath, "this is not a png")
        Dim item = ImageProcessor.Probe(brokenPath, "broken.png")
        Check("異常 壊れた画像を検出", item.LoadError <> "")
        Dim result = ImageProcessor.ProcessFile(item, Path.Combine(dir, "out"),
                                                New ImageProcessOptions())
        Check("異常 失敗として返る(例外なし)", Not result.Success AndAlso result.Message <> "")
    End Sub

    Private Sub TestAlphaToJpeg(outputDir As String)
        ' 透明PNGをJPEGにすると白背景になる
        Dim transparent As Byte()
        Using bitmap As New SKBitmap(40, 40, SKColorType.Bgra8888, SKAlphaType.Premul)
            Using canvas As New SKCanvas(bitmap)
                canvas.Clear(SKColors.Transparent)
            End Using
            Using data = bitmap.Encode(SKEncodedImageFormat.Png, 100)
                transparent = data.ToArray()
            End Using
        End Using
        Dim jpg = ImageProcessor.ProcessBytes(transparent, "t.png", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg, .Quality = 100})
        Using decoded = SKBitmap.Decode(jpg)
            Dim pixel = decoded.GetPixel(20, 20)
            Check("透過 JPEGは白背景", pixel.Red > 240 AndAlso pixel.Green > 240 AndAlso pixel.Blue > 240,
                  $"({pixel.Red},{pixel.Green},{pixel.Blue})")
        End Using
    End Sub

    Private Sub TestEditionGates()
        Check("版 無料版である", EditionGate.Current = Edition.Free AndAlso Not EditionGate.IsPro)
        Check("版 リサイズ可", EditionGate.CanResize)
        Check("版 形式変換可", EditionGate.CanConvertFormat)
        Check("版 透かしは有料版", Not EditionGate.CanWatermark)
        Check("版 EXIF削除は無料版でも可", EditionGate.CanStripExif)
        Check("版 フォルダ監視は有料版", Not EditionGate.CanWatchFolder)
        Check("版 プリセットは有料版", Not EditionGate.CanUsePresets)
    End Sub

    Private Sub TestSettingsRoundTrip(outputDir As String)
        Dim filePath = Path.Combine(outputDir, "test-settings.json")
        Dim settings As New AppSettings With {
            .OutputFolder = "C:\sample\output", .Resize = CInt(ResizeMode.Width),
            .ResizeValue = 1024, .NoUpscale = False,
            .Format = CInt(OutputFormat.WebP), .Quality = 80,
            .Metadata = CInt(MetadataMode.StripGpsOnly)}
        Check("設定 保存できる", SettingsStore.SaveTo(filePath, settings))
        Dim loaded = SettingsStore.LoadFrom(filePath)
        Check("設定 往復一致",
              loaded IsNot Nothing AndAlso loaded.OutputFolder = settings.OutputFolder AndAlso
              loaded.ResizeValue = 1024 AndAlso loaded.Quality = 80 AndAlso
              loaded.Format = CInt(OutputFormat.WebP) AndAlso
              loaded.Metadata = CInt(MetadataMode.StripGpsOnly) AndAlso
              loaded.ToOptions().Metadata = MetadataMode.StripGpsOnly)
    End Sub

    ''' <summary>GPS付きEXIF(TIFF)を作る。座標は架空の値。</summary>
    Public Function MakeSampleTiffWithGps(orientation As Integer) As Byte()
        Dim makeText = Encoding.ASCII.GetBytes("SampleCam" & ChrW(0))
        ' 配置: header8 + IFD0(2+3*12+4=42) =50, Make10 ->60,
        ' GPS IFD(2+4*12+4=54) ->114, 緯度rational24 ->138, 経度24 ->162
        Using ms As New MemoryStream()
            Dim w As New BinaryWriter(ms)
            w.Write(Encoding.ASCII.GetBytes("II"))
            w.Write(CUShort(42))
            w.Write(CUInt(8))
            w.Write(CUShort(3))
            w.Write(CUShort(&H10F)) : w.Write(CUShort(2)) : w.Write(CUInt(makeText.Length))
            w.Write(CUInt(50))
            w.Write(CUShort(&H112)) : w.Write(CUShort(3)) : w.Write(CUInt(1))
            w.Write(CUShort(orientation)) : w.Write(CUShort(0))
            w.Write(CUShort(&H8825)) : w.Write(CUShort(4)) : w.Write(CUInt(1))
            w.Write(CUInt(60))
            w.Write(CUInt(0))
            w.Write(makeText)
            ' GPS IFD
            w.Write(CUShort(4))
            w.Write(CUShort(1)) : w.Write(CUShort(2)) : w.Write(CUInt(2))
            w.Write(Encoding.ASCII.GetBytes("N" & ChrW(0))) : w.Write(CUShort(0))
            w.Write(CUShort(2)) : w.Write(CUShort(5)) : w.Write(CUInt(3))
            w.Write(CUInt(114))
            w.Write(CUShort(3)) : w.Write(CUShort(2)) : w.Write(CUInt(2))
            w.Write(Encoding.ASCII.GetBytes("E" & ChrW(0))) : w.Write(CUShort(0))
            w.Write(CUShort(4)) : w.Write(CUShort(5)) : w.Write(CUInt(3))
            w.Write(CUInt(138))
            w.Write(CUInt(0))
            ' 緯度 35度41分123.45秒(架空)、経度 139度46分54.321秒(架空)
            For Each pair In {(35UI, 1UI), (41UI, 1UI), (12345UI, 100UI),
                              (139UI, 1UI), (46UI, 1UI), (54321UI, 1000UI)}
                w.Write(pair.Item1) : w.Write(pair.Item2)
            Next
            w.Flush()
            Return ms.ToArray()
        End Using
    End Function

    Private Sub TestGpsModes(outputDir As String)
        Dim png = MakeSamplePng(320, 240)
        Dim jpegPlain = ImageProcessor.ProcessBytes(png, "s.png", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg})
        Dim jpegGps = ExifMetadata.InjectTiff(jpegPlain, MakeSampleTiffWithGps(6))
        Check("GPS 入力にGPSがある", ExifMetadata.HasGps(jpegGps))
        Check("GPS 入力の向きは6",
              ExifMetadata.ReadOrientation(ExifMetadata.ExtractTiff(jpegGps)) = 6)

        ' 保持: GPSも残り、向きは画素適用で縦長、タグは1
        Dim kept = ImageProcessor.ProcessBytes(jpegGps, "s.jpg", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg,
            .Metadata = MetadataMode.Keep})
        Dim keptSize = DecodeSize(kept)
        Check("GPS 保持ではGPSが残る", ExifMetadata.HasGps(kept))
        Check("GPS 保持でも向き適用で縦長", keptSize.Width = 240 AndAlso keptSize.Height = 320,
              $"({keptSize.Width}x{keptSize.Height})")
        Check("GPS 保持EXIFの向きタグは1",
              ExifMetadata.ReadOrientation(ExifMetadata.ExtractTiff(kept)) = 1)

        ' GPSのみ削除: EXIF(Make)は残り、GPSと座標バイト列は残らない
        Dim gpsStripped = ImageProcessor.ProcessBytes(jpegGps, "s.jpg", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg,
            .Metadata = MetadataMode.StripGpsOnly})
        Check("GPS GPSのみ削除でGPSが消える", Not ExifMetadata.HasGps(gpsStripped))
        Check("GPS GPSのみ削除でもEXIFは残る", ExifMetadata.ContainsExif(gpsStripped))
        Check("GPS GPSのみ削除でもMakeは残る",
              Encoding.ASCII.GetString(gpsStripped).Contains("SampleCam"))
        Dim coordPattern = BitConverter.GetBytes(12345UI)
        Check("GPS 座標バイト列も残らない", Not ContainsBytes(gpsStripped, coordPattern))
        Dim verify = ExifMetadata.VerifyMetadata(gpsStripped, MetadataMode.StripGpsOnly)
        Check("GPS 検証が合格する", verify.Verified AndAlso Not verify.GpsPresent)

        ' すべて削除: EXIFもGPSも残らない(PNG出力でも)
        Dim strippedPng = ImageProcessor.ProcessBytes(jpegGps, "s.jpg", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Png,
            .Metadata = MetadataMode.StripAll})
        Check("GPS すべて削除(PNG)でEXIFなし", Not ExifMetadata.ContainsExif(strippedPng))
        Check("GPS すべて削除(PNG)でGPSなし", Not ExifMetadata.HasGps(strippedPng))

        ' ProbeでもGPS/向きが分かる
        Dim dir = Path.Combine(outputDir, "gps-probe")
        If Directory.Exists(dir) Then Directory.Delete(dir, True)
        Directory.CreateDirectory(dir)
        Dim gpsPath = Path.Combine(dir, "gps.jpg")
        File.WriteAllBytes(gpsPath, jpegGps)
        Dim item = ImageProcessor.Probe(gpsPath, "gps.jpg")
        Check("GPS Probeで検出", item.HasExif AndAlso item.HasGps AndAlso item.Orientation = 6,
              $"(exif={item.HasExif} gps={item.HasGps} orientation={item.Orientation})")
        Check("GPS Probe寸法は向き適用後", item.Width = 240 AndAlso item.Height = 320,
              $"({item.Width}x{item.Height})")
    End Sub

    Private Function ContainsBytes(data As Byte(), pattern As Byte()) As Boolean
        For i = 0 To data.Length - pattern.Length
            Dim match = True
            For j = 0 To pattern.Length - 1
                If data(i + j) <> pattern(j) Then match = False : Exit For
            Next
            If match Then Return True
        Next
        Return False
    End Function

    Private Sub TestOrientationVariants(outputDir As String)
        Dim png = MakeSamplePng(320, 240)
        Dim jpegPlain = ImageProcessor.ProcessBytes(png, "s.png", New ImageProcessOptions With {
            .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg})
        For Each orientation In {3, 8}
            Dim rotated = ExifMetadata.InjectTiff(jpegPlain, MakeSampleTiff(orientation))
            Dim output = ImageProcessor.ProcessBytes(rotated, "s.jpg", New ImageProcessOptions With {
                .Resize = ResizeMode.None, .Format = OutputFormat.Jpeg,
                .Metadata = MetadataMode.StripAll})
            Dim size = DecodeSize(output)
            Dim expectedW = If(orientation = 8, 240, 320)
            Dim expectedH = If(orientation = 8, 320, 240)
            Check($"向き Orientation{orientation}の寸法",
                  size.Width = expectedW AndAlso size.Height = expectedH,
                  $"({size.Width}x{size.Height})")
        Next
    End Sub

    Private Sub TestBatchAndStructure(outputDir As String)
        Dim baseDir = Path.Combine(outputDir, "batch")
        If Directory.Exists(baseDir) Then Directory.Delete(baseDir, True)
        Dim root = Path.Combine(baseDir, "album")
        Directory.CreateDirectory(Path.Combine(root, "sub"))
        Directory.CreateDirectory(Path.Combine(root, "sub2"))
        Directory.CreateDirectory(Path.Combine(root, "empty"))
        File.WriteAllBytes(Path.Combine(root, "a.png"), MakeSamplePng(200, 100))
        File.WriteAllBytes(Path.Combine(root, "sub", "b.png"), MakeSamplePng(120, 90))
        File.WriteAllBytes(Path.Combine(root, "sub2", "b.png"), MakeSamplePng(80, 80))
        File.WriteAllText(Path.Combine(root, "sub", "broken.png"), "not an image")
        Dim hashBefore = HashOf(Path.Combine(root, "a.png"))

        Dim collected = ImageProcessor.CollectImagesDetailed({root})
        Check("構造 収集4件(壊れた画像含む)", collected.Items.Count = 4,
              $"(count={collected.Items.Count})")
        Check("構造 空フォルダを記録",
              collected.EmptyRelativeDirs.Any(
                  Function(d) d.Replace("\"c, "/"c) = "album/empty"))

        Dim outRoot = Path.Combine(baseDir, "out")
        Dim progressSeen As New List(Of BatchProgress)()
        Dim batch = BatchRunner.RunBatch(
            collected.Items, outRoot,
            New ImageProcessOptions With {.Resize = ResizeMode.LongEdge, .ResizeValue = 100,
                                          .Format = OutputFormat.Jpeg,
                                          .Metadata = MetadataMode.StripAll},
            Nothing, Threading.CancellationToken.None,
            Sub(progress) progressSeen.Add(progress),
            collected.EmptyRelativeDirs)
        Check("構造 サブフォルダを保って出力",
              File.Exists(Path.Combine(outRoot, "album", "a.jpg")) AndAlso
              File.Exists(Path.Combine(outRoot, "album", "sub", "b.jpg")) AndAlso
              File.Exists(Path.Combine(outRoot, "album", "sub2", "b.jpg")))
        Check("構造 空フォルダも作る",
              Directory.Exists(Path.Combine(outRoot, "album", "empty")))
        Check("構造 同名でも別フォルダなら衝突しない", batch.Succeeded = 3,
              $"(succeeded={batch.Succeeded})")
        Check("失敗一覧 壊れた画像が1件", batch.Failures.Count = 1 AndAlso
              batch.Failures(0).Item.FileName = "broken.png")
        Check("失敗一覧 テキスト化",
              BatchRunner.FormatFailureList(batch).Contains("broken.png"))
        Check("進捗 最後は100%",
              progressSeen.Count > 0 AndAlso progressSeen.Last().Percent = 100 AndAlso
              progressSeen.Last().Completed = 4)
        Check("進捗 単調に増える",
              progressSeen.Zip(progressSeen.Skip(1),
                               Function(a, b) b.Completed >= a.Completed).All(Function(x) x))
        Check("構造 元画像は不変", HashOf(Path.Combine(root, "a.png")) = hashBefore)
        Dim outSize = DecodeSize(File.ReadAllBytes(Path.Combine(outRoot, "album", "a.jpg")))
        Check("構造 出力寸法100x50", outSize.Width = 100 AndAlso outSize.Height = 50,
              $"({outSize.Width}x{outSize.Height})")

        ' キャンセル: 1件終わった時点で止めると残りは未処理
        Dim cancelItems = collected.Items.Where(Function(i) i.LoadError = "").ToList()
        Using cts As New Threading.CancellationTokenSource()
            Dim cancelledBatch = BatchRunner.RunBatch(
                cancelItems, Path.Combine(baseDir, "out-cancel"),
                New ImageProcessOptions With {.Resize = ResizeMode.None,
                                              .Format = OutputFormat.Png},
                Nothing, cts.Token,
                Sub(progress)
                    If progress.Completed >= 1 Then cts.Cancel()
                End Sub)
            Check("キャンセル 途中で止まる", cancelledBatch.Cancelled AndAlso
                  cancelledBatch.Results.Count = 1 AndAlso cancelledBatch.NotStarted >= 1,
                  $"(results={cancelledBatch.Results.Count} notStarted={cancelledBatch.NotStarted})")
        End Using

        ' 同名フォルダを2つ落としても相対パスが混ざらない
        Dim rootX = Path.Combine(baseDir, "x", "album")
        Dim rootY = Path.Combine(baseDir, "y", "album")
        Directory.CreateDirectory(rootX)
        Directory.CreateDirectory(rootY)
        File.WriteAllBytes(Path.Combine(rootX, "one.png"), MakeSamplePng(40, 30))
        File.WriteAllBytes(Path.Combine(rootY, "two.png"), MakeSamplePng(40, 30))
        Dim both = ImageProcessor.CollectImagesDetailed({rootX, rootY})
        Check("構造 同名フォルダは連番で区別",
              both.Items.Count = 2 AndAlso
              both.Items.Any(Function(i) i.RelativePath.Replace("\"c, "/"c) = "album/one.png") AndAlso
              both.Items.Any(Function(i) i.RelativePath.Replace("\"c, "/"c) = "album (2)/two.png"),
              $"({String.Join(",", both.Items.Select(Function(i) i.RelativePath))})")

        ' 相対パスの「..」で出力先の外へ出ない
        Dim evil As New ImageItem With {
            .FullPath = Path.Combine(root, "a.png"),
            .RelativePath = Path.Combine("..", "..", "evil.png")}
        Dim resolved = ImageProcessor.ResolveOutputPath(
            evil, outRoot, New ImageProcessOptions With {.Format = OutputFormat.Png})
        Check("構造 出力先の外へ出ない",
              Path.GetFullPath(resolved).StartsWith(
                  Path.GetFullPath(outRoot) & Path.DirectorySeparatorChar,
                  StringComparison.OrdinalIgnoreCase),
              $"({resolved})")
    End Sub

    Private Sub WriteSamples(outputDir As String)
        Dim sampleDir = Path.Combine(outputDir, "samples")
        Directory.CreateDirectory(sampleDir)
        Dim png = MakeSamplePng(800, 600)
        File.WriteAllBytes(Path.Combine(sampleDir, "sample_input.png"), png)
        File.WriteAllBytes(Path.Combine(sampleDir, "sample_resized_400.jpg"),
            ImageProcessor.ProcessBytes(png, "sample_input.png", New ImageProcessOptions With {
                .Resize = ResizeMode.LongEdge, .ResizeValue = 400,
                .Format = OutputFormat.Jpeg, .Quality = 90}))
        File.WriteAllBytes(Path.Combine(sampleDir, "sample_resized_400.webp"),
            ImageProcessor.ProcessBytes(png, "sample_input.png", New ImageProcessOptions With {
                .Resize = ResizeMode.LongEdge, .ResizeValue = 400,
                .Format = OutputFormat.WebP, .Quality = 90}))
        Check("サンプル 生成できた",
              File.Exists(Path.Combine(sampleDir, "sample_input.png")) AndAlso
              File.Exists(Path.Combine(sampleDir, "sample_resized_400.jpg")) AndAlso
              File.Exists(Path.Combine(sampleDir, "sample_resized_400.webp")))
    End Sub

End Module
