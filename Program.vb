Imports System.Windows.Forms

Public Module Program

    ''' <summary>
    ''' 通常起動: GUIを表示(無料版)。
    ''' --selftest [出力フォルダ]: 自動検証を実行し、合否で終了コードを返す(0=全合格)。
    ''' </summary>
    <STAThread>
    Public Function Main(args As String()) As Integer
        Dim selfTestDir As String = Nothing
        Dim i As Integer = 0
        While i < args.Length
            If args(i).ToLowerInvariant() = "--selftest" Then
                selfTestDir = If(i + 1 < args.Length AndAlso Not args(i + 1).StartsWith("--"),
                                 args(i + 1), "selftest-output")
                i += 1
            End If
            i += 1
        End While

        If selfTestDir IsNot Nothing Then
            Return SelfTestRunner.Run(selfTestDir)
        End If

        Application.SetHighDpiMode(HighDpiMode.SystemAware)
        Application.EnableVisualStyles()
        Application.SetCompatibleTextRenderingDefault(False)
        AddHandler Application.ThreadException,
            Sub(sender, e) HandleCrash(e.Exception)
        AddHandler AppDomain.CurrentDomain.UnhandledException,
            Sub(sender, e) HandleCrash(TryCast(e.ExceptionObject, Exception))
        Application.Run(New MainForm())
        Return 0
    End Function

    Private Sub HandleCrash(ex As Exception)
        If ex Is Nothing Then Return
        Dim logPath = Diagnostics.SaveCrashLog(ex)
        MessageBox.Show(
            $"予期しないエラーが発生しました。{vbLf}{ex.Message}{vbLf}{vbLf}" &
            $"クラッシュログ: {If(String.IsNullOrEmpty(logPath), "(保存できませんでした)", logPath)}",
            "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error)
    End Sub
End Module
