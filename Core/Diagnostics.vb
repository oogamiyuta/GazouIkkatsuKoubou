Imports System.IO
Imports System.Text

''' <summary>クラッシュログの保存先など、診断まわり。</summary>
Public Module Diagnostics

    Public Function AppDataDir() As String
        Dim dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GazouIkkatsuKoubou")
        Directory.CreateDirectory(dir)
        Return dir
    End Function

    Public Function SaveCrashLog(ex As Exception) As String
        Try
            Dim filePath = Path.Combine(AppDataDir(),
                $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log")
            File.WriteAllText(filePath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}{vbLf}{ex}{vbLf}",
                New UTF8Encoding(False))
            Return filePath
        Catch
            Return ""
        End Try
    End Function

End Module
