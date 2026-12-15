Imports System.IO
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports SkiaSharp

''' <summary>
''' 画像一括工房のメイン画面(無料版)。有料版はこの画面を継承し、
''' ProPanel へ透かし/EXIF削除/フォルダ監視/プリセットの操作部を追加する。
''' </summary>
Public Class MainForm
    Inherits Form

    Protected ReadOnly Items As New List(Of ImageItem)()

    Private ReadOnly _list As New ListView()
    Private ReadOnly _preview As New PictureBox()
    Private ReadOnly _previewInfo As New Label()
    Private ReadOnly _resizeMode As New ComboBox()
    Private ReadOnly _resizeValue As New NumericUpDown()
    Private ReadOnly _noUpscale As New CheckBox()
    Private ReadOnly _format As New ComboBox()
    Private ReadOnly _quality As New NumericUpDown()
    Private ReadOnly _outputFolder As New TextBox()
    Private ReadOnly _log As New TextBox()
    Private ReadOnly _progress As New ProgressBar()
    Private ReadOnly _runButton As New Button()
    Private ReadOnly _cancelButton As New Button()
    Private ReadOnly _countLabel As New Label()
    Private _previewStream As MemoryStream
    Private _cancelSource As CancellationTokenSource
    Private _running As Boolean

    ''' <summary>有料版の操作部を置く場所。無料版では案内を表示する。</summary>
    Protected ReadOnly ProPanel As New GroupBox()

    Public Sub New()
        Text = $"画像一括工房 ({EditionGate.DisplayName})"
        Width = 1080
        Height = 720
        MinimumSize = New Drawing.Size(880, 560)
        StartPosition = FormStartPosition.CenterScreen
        AllowDrop = True
        BuildLayout()
        LoadSettings()
        UpdateCount()
        LogMessage("画像ファイルやフォルダをドラッグ&ドロップしてください。元画像は上書きしません。")
        If Not EditionGate.IsPro Then
            LogMessage("無料版はEXIF(位置情報を含む)を保持します。EXIF削除・透かし入れ・フォルダ監視・プリセット保存は有料版の機能です。")
        End If
    End Sub

    ' ---------- 有料版向けフック ----------

    ''' <summary>有料版が操作部を追加した後に呼ばれる想定の初期化口。</summary>
    Protected Overridable Sub BuildProControls()
        ProPanel.Text = "有料版の機能"
        Dim label As New Label With {
            .Text = "透かし入れ / EXIF削除 / フォルダ監視の自動処理 / プリセット保存は" &
                    "有料版(BOOTHで販売予定)で使えます。",
            .AutoSize = False, .Dock = DockStyle.Fill,
            .TextAlign = Drawing.ContentAlignment.MiddleLeft}
        ProPanel.Controls.Add(label)
    End Sub

    ''' <summary>実行前に有料版設定を options へ反映する。</summary>
    Protected Overridable Sub ApplyProOptions(options As ImageProcessOptions)
    End Sub

    ''' <summary>透かしなどの上描き処理を返す(無料版は Nothing)。</summary>
    Protected Overridable Function CreateOverlay() As Action(Of SKBitmap)
        Return Nothing
    End Function

    ''' <summary>実行前の追加チェック。問題があれば理由を返す。</summary>
    Protected Overridable Function ValidateBeforeRun() As String
        Return ""
    End Function

    ' ---------- 画面構築 ----------

    Private Sub BuildLayout()
        Dim root As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3}
        root.RowStyles.Add(New RowStyle(SizeType.Absolute, 44))
        root.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        root.RowStyles.Add(New RowStyle(SizeType.Absolute, 150))
        Controls.Add(root)

        ' 上部ボタン列
        Dim top As New FlowLayoutPanel With {.Dock = DockStyle.Fill, .Padding = New Padding(6)}
        Dim addFiles As New Button With {.Text = "画像を追加", .AutoSize = True}
        AddHandler addFiles.Click, AddressOf OnAddFiles
        Dim addFolder As New Button With {.Text = "フォルダを追加", .AutoSize = True}
        AddHandler addFolder.Click, AddressOf OnAddFolder
        Dim remove As New Button With {.Text = "選択を外す", .AutoSize = True}
        AddHandler remove.Click, AddressOf OnRemoveSelected
        Dim clear As New Button With {.Text = "すべて外す", .AutoSize = True}
        AddHandler clear.Click, Sub()
                                    Items.Clear()
                                    RefreshList()
                                    UpdateCount()
                                End Sub
        _countLabel.AutoSize = True
        _countLabel.Padding = New Padding(12, 6, 0, 0)
        top.Controls.AddRange({addFiles, addFolder, remove, clear, _countLabel})
        root.Controls.Add(top, 0, 0)

        ' 中央: 左=一覧 右=設定+プレビュー
        Dim split As New SplitContainer With {.Dock = DockStyle.Fill, .SplitterDistance = 520}
        root.Controls.Add(split, 0, 1)

        _list.Dock = DockStyle.Fill
        _list.View = View.Details
        _list.FullRowSelect = True
        _list.AllowDrop = True
        _list.Columns.Add("ファイル", 260)
        _list.Columns.Add("寸法", 110)
        _list.Columns.Add("サイズ", 90)
        _list.Columns.Add("相対パス", 220)
        AddHandler _list.SelectedIndexChanged, AddressOf OnSelectionChanged
        AddHandler _list.DragEnter, AddressOf HandleDragEnter
        AddHandler _list.DragDrop, AddressOf HandleDragDrop
        split.Panel1.Controls.Add(_list)

        Dim right As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3,
            .Padding = New Padding(8)}
        right.RowStyles.Add(New RowStyle(SizeType.Percent, 45))
        right.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        right.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        split.Panel2.Controls.Add(right)

        Dim previewBox As New GroupBox With {.Text = "プレビュー", .Dock = DockStyle.Fill}
        Dim previewLayout As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 2}
        previewLayout.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        previewLayout.RowStyles.Add(New RowStyle(SizeType.Absolute, 36))
        _preview.Dock = DockStyle.Fill
        _preview.SizeMode = PictureBoxSizeMode.Zoom
        _preview.BackColor = Drawing.Color.FromArgb(240, 240, 240)
        _previewInfo.Dock = DockStyle.Fill
        _previewInfo.Text = "画像を選ぶとプレビューと変換後の見込みを表示します。"
        previewLayout.Controls.Add(_preview, 0, 0)
        previewLayout.Controls.Add(_previewInfo, 0, 1)
        previewBox.Controls.Add(previewLayout)
        right.Controls.Add(previewBox, 0, 0)

        right.Controls.Add(BuildSettingsPanel(), 0, 1)

        ProPanel.Dock = DockStyle.Fill
        ProPanel.MinimumSize = New Drawing.Size(0, 64)
        BuildProControls()
        right.Controls.Add(ProPanel, 0, 2)

        ' 下部: 実行ボタン+進捗+ログ
        Dim bottom As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 2, .Padding = New Padding(6)}
        bottom.RowStyles.Add(New RowStyle(SizeType.Absolute, 40))
        bottom.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        Dim runRow As New FlowLayoutPanel With {.Dock = DockStyle.Fill}
        _runButton.Text = "変換を実行"
        _runButton.AutoSize = True
        _runButton.Font = New Drawing.Font(Font, Drawing.FontStyle.Bold)
        AddHandler _runButton.Click, AddressOf OnRun
        _cancelButton.Text = "中止"
        _cancelButton.AutoSize = True
        _cancelButton.Enabled = False
        AddHandler _cancelButton.Click, Sub() _cancelSource?.Cancel()
        _progress.Width = 320
        _progress.Height = 22
        runRow.Controls.AddRange({_runButton, _cancelButton, _progress})
        bottom.Controls.Add(runRow, 0, 0)
        _log.Dock = DockStyle.Fill
        _log.Multiline = True
        _log.ReadOnly = True
        _log.ScrollBars = ScrollBars.Vertical
        bottom.Controls.Add(_log, 0, 1)
        root.Controls.Add(bottom, 0, 2)

        AddHandler DragEnter, AddressOf HandleDragEnter
        AddHandler DragDrop, AddressOf HandleDragDrop
        AddHandler FormClosing, AddressOf OnFormClosingSave
    End Sub

    Private Function BuildSettingsPanel() As Control
        Dim box As New GroupBox With {.Text = "変換設定", .Dock = DockStyle.Fill}
        Dim table As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 4, .RowCount = 4, .Padding = New Padding(6)}
        table.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 92))
        table.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 45))
        table.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 92))
        table.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 55))

        _resizeMode.DropDownStyle = ComboBoxStyle.DropDownList
        _resizeMode.Items.AddRange({"そのまま", "長辺(px)", "幅(px)", "高さ(px)", "倍率(%)"})
        _resizeMode.SelectedIndex = 1
        _resizeMode.Dock = DockStyle.Fill
        _resizeValue.Minimum = 1
        _resizeValue.Maximum = 100000
        _resizeValue.Value = 1600
        _resizeValue.Dock = DockStyle.Fill
        _noUpscale.Text = "拡大しない"
        _noUpscale.Checked = True
        _noUpscale.AutoSize = True

        _format.DropDownStyle = ComboBoxStyle.DropDownList
        _format.Items.AddRange({"元のまま", "PNG", "JPEG", "WebP"})
        _format.SelectedIndex = 0
        _format.Dock = DockStyle.Fill
        _quality.Minimum = 1
        _quality.Maximum = 100
        _quality.Value = 90
        _quality.Dock = DockStyle.Fill

        _outputFolder.Dock = DockStyle.Fill
        Dim browse As New Button With {.Text = "参照...", .AutoSize = True}
        AddHandler browse.Click, AddressOf OnBrowseOutput

        AddRow(table, 0, "リサイズ", _resizeMode, "値", _resizeValue)
        table.Controls.Add(_noUpscale, 1, 1)
        AddRow(table, 2, "出力形式", _format, "画質(1-100)", _quality)
        Dim outLabel As New Label With {.Text = "出力先", .AutoSize = True,
                                        .Anchor = AnchorStyles.Left}
        table.Controls.Add(outLabel, 0, 3)
        table.Controls.Add(_outputFolder, 1, 3)
        table.SetColumnSpan(_outputFolder, 2)
        table.Controls.Add(browse, 3, 3)

        AddHandler _resizeMode.SelectedIndexChanged, Sub() UpdatePreviewInfo()
        AddHandler _resizeValue.ValueChanged, Sub() UpdatePreviewInfo()
        AddHandler _format.SelectedIndexChanged, Sub() UpdatePreviewInfo()
        AddHandler _noUpscale.CheckedChanged, Sub() UpdatePreviewInfo()

        box.Controls.Add(table)
        Return box
    End Function

    Private Sub AddRow(table As TableLayoutPanel, row As Integer,
                       label1 As String, control1 As Control,
                       label2 As String, control2 As Control)
        table.Controls.Add(New Label With {.Text = label1, .AutoSize = True,
                                           .Anchor = AnchorStyles.Left}, 0, row)
        table.Controls.Add(control1, 1, row)
        table.Controls.Add(New Label With {.Text = label2, .AutoSize = True,
                                           .Anchor = AnchorStyles.Left}, 2, row)
        table.Controls.Add(control2, 3, row)
    End Sub

    ' ---------- 設定の読み書き ----------

    Protected Function SnapshotOptions() As ImageProcessOptions
        Dim options As New ImageProcessOptions With {
            .Resize = CType(Math.Max(0, _resizeMode.SelectedIndex), ResizeMode),
            .ResizeValue = CInt(_resizeValue.Value),
            .NoUpscale = _noUpscale.Checked,
            .Format = CType(Math.Max(0, _format.SelectedIndex), OutputFormat),
            .Quality = CInt(_quality.Value)}
        ApplyProOptions(options)
        Return options
    End Function

    Protected Sub ApplyOptionsToUi(options As ImageProcessOptions)
        _resizeMode.SelectedIndex = CInt(options.Resize)
        _resizeValue.Value = Math.Max(_resizeValue.Minimum,
                                      Math.Min(_resizeValue.Maximum, options.ResizeValue))
        _noUpscale.Checked = options.NoUpscale
        _format.SelectedIndex = CInt(options.Format)
        _quality.Value = Math.Max(1, Math.Min(100, options.Quality))
        UpdatePreviewInfo()
    End Sub

    Protected ReadOnly Property OutputFolderText As String
        Get
            Return _outputFolder.Text.Trim()
        End Get
    End Property

    Protected Sub SetOutputFolderText(value As String)
        _outputFolder.Text = value
    End Sub

    Private Sub LoadSettings()
        Dim settings = SettingsStore.Load()
        Dim options = settings.ToOptions()
        _resizeMode.SelectedIndex = Math.Max(0, Math.Min(4, CInt(options.Resize)))
        _resizeValue.Value = Math.Max(1, Math.Min(100000, options.ResizeValue))
        _noUpscale.Checked = options.NoUpscale
        _format.SelectedIndex = Math.Max(0, Math.Min(3, CInt(options.Format)))
        _quality.Value = Math.Max(1, Math.Min(100, options.Quality))
        If settings.OutputFolder <> "" Then
            _outputFolder.Text = settings.OutputFolder
        Else
            _outputFolder.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                "GazouIkkatsuKoubou-output")
        End If
    End Sub

    Private Sub OnFormClosingSave(sender As Object, e As FormClosingEventArgs)
        SettingsStore.Save(AppSettings.FromOptions(SnapshotOptions(), OutputFolderText))
    End Sub

    ' ---------- 一覧とプレビュー ----------

    Protected Sub LogMessage(message As String)
        If InvokeRequired Then
            BeginInvoke(Sub() LogMessage(message))
            Return
        End If
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{vbCrLf}")
    End Sub

    Private Sub UpdateCount()
        _countLabel.Text = $"{Items.Count} 件"
    End Sub

    Private Sub RefreshList()
        _list.BeginUpdate()
        _list.Items.Clear()
        For Each item In Items
            Dim row As New ListViewItem(item.FileName)
            row.SubItems.Add(item.SizeText)
            row.SubItems.Add(FormatBytes(item.FileSize))
            row.SubItems.Add(item.RelativePath)
            row.Tag = item
            _list.Items.Add(row)
        Next
        _list.EndUpdate()
    End Sub

    Private Shared Function FormatBytes(bytes As Long) As String
        If bytes >= 1024 * 1024 Then Return $"{bytes / 1024 / 1024:0.0} MB"
        If bytes >= 1024 Then Return $"{bytes / 1024:0.0} KB"
        Return $"{bytes} B"
    End Function

    Private Sub AddPaths(paths As IEnumerable(Of String))
        Dim collected = ImageProcessor.CollectImages(paths)
        Dim existing As New HashSet(Of String)(
            Items.Select(Function(i) i.FullPath), StringComparer.OrdinalIgnoreCase)
        Dim added = 0
        For Each item In collected
            If existing.Add(item.FullPath) Then
                Items.Add(item)
                added += 1
            End If
        Next
        RefreshList()
        UpdateCount()
        LogMessage($"{added} 件追加しました(合計 {Items.Count} 件)。")
    End Sub

    Private Sub OnAddFiles(sender As Object, e As EventArgs)
        Using dialog As New OpenFileDialog With {
            .Multiselect = True, .Title = "画像を選ぶ",
            .Filter = "画像|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif|すべてのファイル|*.*"}
            If dialog.ShowDialog(Me) = DialogResult.OK Then AddPaths(dialog.FileNames)
        End Using
    End Sub

    Private Sub OnAddFolder(sender As Object, e As EventArgs)
        Using dialog As New FolderBrowserDialog With {
            .Description = "画像フォルダを選ぶ(サブフォルダも含みます)"}
            If dialog.ShowDialog(Me) = DialogResult.OK Then AddPaths({dialog.SelectedPath})
        End Using
    End Sub

    Private Sub OnRemoveSelected(sender As Object, e As EventArgs)
        For Each row As ListViewItem In _list.SelectedItems
            Items.Remove(CType(row.Tag, ImageItem))
        Next
        RefreshList()
        UpdateCount()
    End Sub

    Private Sub HandleDragEnter(sender As Object, e As DragEventArgs)
        e.Effect = If(e.Data.GetDataPresent(DataFormats.FileDrop),
                      DragDropEffects.Copy, DragDropEffects.None)
    End Sub

    Private Sub HandleDragDrop(sender As Object, e As DragEventArgs)
        Dim paths = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
        If paths IsNot Nothing Then AddPaths(paths)
    End Sub

    Private Function SelectedItem() As ImageItem
        If _list.SelectedItems.Count = 0 Then Return Nothing
        Return CType(_list.SelectedItems(0).Tag, ImageItem)
    End Function

    Private Sub OnSelectionChanged(sender As Object, e As EventArgs)
        Dim item = SelectedItem()
        If _preview.Image IsNot Nothing Then
            Dim old = _preview.Image
            _preview.Image = Nothing
            old.Dispose()
        End If
        If _previewStream IsNot Nothing Then
            _previewStream.Dispose()
            _previewStream = Nothing
        End If
        If item IsNot Nothing AndAlso item.LoadError = "" Then
            Try
                ' WebP/BMP等も表示できるよう、SkiaSharpでPNG化してから渡す
                Dim bytes = File.ReadAllBytes(item.FullPath)
                Using bitmap = SKBitmap.Decode(bytes)
                    If bitmap IsNot Nothing Then
                        Using data = bitmap.Encode(SKEncodedImageFormat.Png, 100)
                            _previewStream = New MemoryStream(data.ToArray())
                            _preview.Image = Drawing.Image.FromStream(_previewStream)
                        End Using
                    End If
                End Using
            Catch
                _preview.Image = Nothing
            End Try
        End If
        UpdatePreviewInfo()
    End Sub

    Private Sub UpdatePreviewInfo()
        Dim item = SelectedItem()
        If item Is Nothing Then
            _previewInfo.Text = "画像を選ぶとプレビューと変換後の見込みを表示します。"
            Return
        End If
        If item.LoadError <> "" Then
            _previewInfo.Text = $"{item.FileName}: {item.LoadError}"
            Return
        End If
        Dim options = SnapshotOptions()
        Dim size = ImageProcessor.CalcOutputSize(item.Width, item.Height, options)
        Dim ext = ImageFormats.ExtensionFor(options.Format, item.FullPath)
        _previewInfo.Text =
            $"{item.FileName}  {item.Width} x {item.Height} -> {size.Width} x {size.Height} ({ext})"
    End Sub

    Private Sub OnBrowseOutput(sender As Object, e As EventArgs)
        Using dialog As New FolderBrowserDialog With {.Description = "出力先フォルダを選ぶ"}
            If OutputFolderText <> "" AndAlso Directory.Exists(OutputFolderText) Then
                dialog.SelectedPath = OutputFolderText
            End If
            If dialog.ShowDialog(Me) = DialogResult.OK Then
                _outputFolder.Text = dialog.SelectedPath
            End If
        End Using
    End Sub

    ' ---------- 実行 ----------

    Private Async Sub OnRun(sender As Object, e As EventArgs)
        If _running Then Return
        If Items.Count = 0 Then
            MessageBox.Show(Me, "先に画像を追加してください。", "画像一括工房",
                            MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim outputRoot = OutputFolderText
        If outputRoot = "" Then
            MessageBox.Show(Me, "出力先フォルダを指定してください。元画像は上書きしません。",
                            "画像一括工房", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim problem = ValidateBeforeRun()
        If problem <> "" Then
            MessageBox.Show(Me, problem, "画像一括工房",
                            MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If

        Dim options = SnapshotOptions()
        Dim overlay = CreateOverlay()
        Dim targets = Items.ToList()
        _running = True
        _runButton.Enabled = False
        _cancelButton.Enabled = True
        _cancelSource = New CancellationTokenSource()
        Dim token = _cancelSource.Token
        _progress.Minimum = 0
        _progress.Maximum = targets.Count
        _progress.Value = 0
        LogMessage($"変換を開始します({targets.Count} 件 -> {outputRoot})。")

        Dim doneCount = 0
        Dim failCount = 0
        Try
            Await Task.Run(
                Sub()
                    For Each item In targets
                        If token.IsCancellationRequested Then Exit For
                        Dim result = ImageProcessor.ProcessFile(item, outputRoot, options, overlay)
                        If result.Success Then
                            doneCount += 1
                            LogMessage($"完了: {item.FileName} -> {result.OutputPath} " &
                                       $"({result.OutputWidth} x {result.OutputHeight}, {FormatBytes(result.OutputSize)})")
                        Else
                            failCount += 1
                            LogMessage($"失敗: {item.FileName} - {result.Message}")
                        End If
                        Dim finished = doneCount + failCount
                        BeginInvoke(Sub() _progress.Value = Math.Min(finished, _progress.Maximum))
                    Next
                End Sub)
        Finally
            _running = False
            _runButton.Enabled = True
            _cancelButton.Enabled = False
        End Try

        If token.IsCancellationRequested Then
            LogMessage($"中止しました(完了 {doneCount} 件、失敗 {failCount} 件)。")
        Else
            LogMessage($"すべて終わりました(完了 {doneCount} 件、失敗 {failCount} 件)。")
        End If
        SettingsStore.Save(AppSettings.FromOptions(options, outputRoot))
    End Sub

    ''' <summary>フォルダ監視(有料版)から1ファイルを現在の設定で処理する。</summary>
    Protected Function ProcessWatchedFile(fullPath As String) As ProcessResult
        Dim options As ImageProcessOptions = Nothing
        Dim overlay As Action(Of SKBitmap) = Nothing
        Dim outputRoot = ""
        Dim readUi As Action =
            Sub()
                options = SnapshotOptions()
                overlay = CreateOverlay()
                outputRoot = OutputFolderText
            End Sub
        If InvokeRequired Then Invoke(readUi) Else readUi()
        Dim item = ImageProcessor.Probe(fullPath, Path.GetFileName(fullPath))
        Dim result = ImageProcessor.ProcessFile(item, outputRoot, options, overlay)
        If result.Success Then
            LogMessage($"監視: {item.FileName} -> {result.OutputPath}")
        Else
            LogMessage($"監視で失敗: {item.FileName} - {result.Message}")
        End If
        Return result
    End Function

End Class
