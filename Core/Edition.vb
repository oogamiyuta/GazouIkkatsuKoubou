' 無料版/有料版の出し分け(無料版ビルド)。
' 無料版: 一括リサイズ、形式変換(PNG/JPEG/WebP)、フォルダごとドラッグ&ドロップ、
'         プレビュー、出力先分離(元画像は上書きしない)。
'         EXIFは保持/GPSのみ削除/すべて削除を選べ、出力後のGPS残留を検証する。
' 有料版(BOOTHで販売予定): 透かし入れ、フォルダ監視の自動処理、
'         プリセット保存。有料版の実装はこのリポジトリには含まれず、
'         無料版では案内表示のみ行う。版はビルドで固定され、実行時の切替はない。

Public Enum Edition
    Free = 0
    Pro = 1
End Enum

Public Module EditionGate

    Public ReadOnly Property Current As Edition
        Get
            Return Edition.Free
        End Get
    End Property

    Public ReadOnly Property IsPro As Boolean
        Get
            Return False
        End Get
    End Property

    Public ReadOnly Property DisplayName As String
        Get
            Return "無料版"
        End Get
    End Property

    ' --- 無料版でも使えるもの ---
    Public ReadOnly Property CanResize As Boolean
        Get
            Return True
        End Get
    End Property

    Public ReadOnly Property CanConvertFormat As Boolean
        Get
            Return True
        End Get
    End Property

    Public ReadOnly Property CanStripExif As Boolean
        Get
            Return True
        End Get
    End Property

    ' --- 有料版のみ(無料版では案内表示だけ) ---
    Public ReadOnly Property CanWatermark As Boolean
        Get
            Return False
        End Get
    End Property

    Public ReadOnly Property CanWatchFolder As Boolean
        Get
            Return False
        End Get
    End Property

    Public ReadOnly Property CanUsePresets As Boolean
        Get
            Return False
        End Get
    End Property

End Module
