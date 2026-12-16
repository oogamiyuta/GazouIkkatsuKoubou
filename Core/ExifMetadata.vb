Imports System.IO
Imports System.Text

''' <summary>
''' EXIF(TIFFデータ)の抽出と埋め込み。JPEG(APP1)とPNG(eXIfチャンク)に対応する。
''' 無料版/有料版とも、保持・GPSのみ削除・すべて削除を選べる。
''' 向き(Orientation)は画素へ適用済みのため、保持時はタグを1に書き換え、
''' 画素数タグ(PixelXDimension/PixelYDimension)も出力寸法に合わせる。
''' 壊れたEXIFや未知の構造では例外を投げず、保持をあきらめて Nothing を返す。
''' </summary>
Public Module ExifMetadata

    Private ReadOnly PngSignature As Byte() = {137, 80, 78, 71, 13, 10, 26, 10}

    ''' <summary>画像バイト列からEXIFのTIFFデータを取り出す。無ければ Nothing。</summary>
    Public Function ExtractTiff(data As Byte()) As Byte()
        Try
            If data Is Nothing OrElse data.Length < 8 Then Return Nothing
            If data(0) = &HFF AndAlso data(1) = &HD8 Then Return ExtractFromJpeg(data)
            If StartsWith(data, PngSignature) Then Return ExtractFromPng(data)
            Return Nothing
        Catch
            Return Nothing
        End Try
    End Function

    ''' <summary>TIFFデータを出力画像(JPEG/PNG)へ埋め込む。埋め込めない形式はそのまま返す。</summary>
    Public Function InjectTiff(data As Byte(), tiff As Byte()) As Byte()
        Try
            If data Is Nothing OrElse tiff Is Nothing OrElse tiff.Length = 0 Then Return data
            If data.Length >= 2 AndAlso data(0) = &HFF AndAlso data(1) = &HD8 Then
                Return InjectIntoJpeg(data, tiff)
            End If
            If StartsWith(data, PngSignature) Then Return InjectIntoPng(data, tiff)
            Return data
        Catch
            Return data
        End Try
    End Function

    ''' <summary>バイト列にEXIFが含まれるか(selftestと表示用)。</summary>
    Public Function ContainsExif(data As Byte()) As Boolean
        Return ExtractTiff(data) IsNot Nothing
    End Function

    ''' <summary>画像バイト列のEXIFにGPS情報があるか。</summary>
    Public Function HasGps(data As Byte()) As Boolean
        Dim tiff = ExtractTiff(data)
        Return tiff IsNot Nothing AndAlso HasGpsInTiff(tiff)
    End Function

    ''' <summary>TIFF内にGPS IFD(緯度・経度など)があるか。</summary>
    Public Function HasGpsInTiff(tiff As Byte()) As Boolean
        Try
            Dim little As Boolean
            Dim ifd0 As Integer
            If Not TryParseHeader(tiff, little, ifd0) Then Return False
            Dim gpsOffset = FindPointerValue(tiff, ifd0, little, &H8825)
            If gpsOffset <= 0 OrElse gpsOffset + 2 > tiff.Length Then Return False
            Dim count = ReadU16(tiff, gpsOffset, little)
            For i = 0 To count - 1
                Dim entry = gpsOffset + 2 + i * 12
                If entry + 12 > tiff.Length Then Exit For
                Dim tag = ReadU16(tiff, entry, little)
                If tag >= 0 AndAlso tag <= 31 Then Return True
            Next
            Return False
        Catch
            Return False
        End Try
    End Function

    ''' <summary>EXIF Orientation(1-8)を読む。無ければ1。</summary>
    Public Function ReadOrientation(tiff As Byte()) As Integer
        Try
            Dim little As Boolean
            Dim ifd0 As Integer
            If Not TryParseHeader(tiff, little, ifd0) Then Return 1
            If ifd0 <= 0 OrElse ifd0 + 2 > tiff.Length Then Return 1
            Dim count = ReadU16(tiff, ifd0, little)
            For i = 0 To count - 1
                Dim entry = ifd0 + 2 + i * 12
                If entry + 12 > tiff.Length Then Exit For
                If ReadU16(tiff, entry, little) = &H112 AndAlso
                   ReadU16(tiff, entry + 2, little) = 3 Then
                    Dim value = ReadU16(tiff, entry + 8, little)
                    If value >= 1 AndAlso value <= 8 Then Return value
                End If
            Next
        Catch
        End Try
        Return 1
    End Function

    ''' <summary>
    ''' GPS IFDとその外部値データ、GPSポインタをゼロで潰した複製を返す。
    ''' ポインタだけ消すと座標バイト列が残るため、実データも消す。
    ''' 他のEXIF(撮影日時・機種名など)は保持する。
    ''' </summary>
    Public Function RemoveGps(tiff As Byte()) As Byte()
        Dim copy = CType(tiff.Clone(), Byte())
        Try
            Dim little As Boolean
            Dim ifd0 As Integer
            If Not TryParseHeader(copy, little, ifd0) Then Return copy
            If ifd0 <= 0 OrElse ifd0 + 2 > copy.Length Then Return copy
            Dim count = ReadU16(copy, ifd0, little)
            For i = 0 To count - 1
                Dim entry = ifd0 + 2 + i * 12
                If entry + 12 > copy.Length Then Exit For
                If ReadU16(copy, entry, little) <> &H8825 Then Continue For
                Dim gpsOffset = CInt(ReadU32(copy, entry + 8, little))
                If gpsOffset > 0 AndAlso gpsOffset + 2 <= copy.Length Then
                    Dim gpsCount = ReadU16(copy, gpsOffset, little)
                    For j = 0 To gpsCount - 1
                        Dim gpsEntry = gpsOffset + 2 + j * 12
                        If gpsEntry + 12 > copy.Length Then Exit For
                        Dim typeId = ReadU16(copy, gpsEntry + 2, little)
                        Dim valueCount = ReadU32(copy, gpsEntry + 4, little)
                        Dim byteCount = CLng(TypeSize(typeId)) * CLng(valueCount)
                        If byteCount > 4 Then
                            Dim valueOffset = CLng(ReadU32(copy, gpsEntry + 8, little))
                            ZeroRange(copy, valueOffset, byteCount)
                        End If
                    Next
                    ZeroRange(copy, gpsOffset, 2 + CLng(gpsCount) * 12 + 4)
                End If
                ZeroRange(copy, entry, 12)
                Exit For
            Next
        Catch
            ' 解析できないEXIFはそのまま返す(呼び出し側の検証で失敗になる)
        End Try
        Return copy
    End Function

    ''' <summary>
    ''' 出力バイト列がメタデータ方針どおりか検証する。
    ''' StripGpsOnly/StripAll でGPSが残れば不合格、StripAll でEXIFが残れば不合格。
    ''' </summary>
    Public Function VerifyMetadata(data As Byte(), mode As MetadataMode) As _
        (Verified As Boolean, ExifPresent As Boolean, GpsPresent As Boolean)
        Dim exifPresent = ContainsExif(data)
        Dim gpsPresent = HasGps(data)
        Dim verified As Boolean
        Select Case mode
            Case MetadataMode.StripAll
                verified = Not exifPresent AndAlso Not gpsPresent
            Case MetadataMode.StripGpsOnly
                verified = Not gpsPresent
            Case Else
                verified = True
        End Select
        Return (verified, exifPresent, gpsPresent)
    End Function

    Public Function ModeName(mode As MetadataMode) As String
        Select Case mode
            Case MetadataMode.StripGpsOnly : Return "GPSのみ削除"
            Case MetadataMode.StripAll : Return "すべて削除"
            Case Else : Return "保持する"
        End Select
    End Function

    Private Function TryParseHeader(tiff As Byte(), ByRef little As Boolean,
                                    ByRef ifd0 As Integer) As Boolean
        little = True
        ifd0 = 0
        If tiff Is Nothing OrElse tiff.Length < 8 Then Return False
        If tiff(0) = AscW("I"c) AndAlso tiff(1) = AscW("I"c) Then
            little = True
        ElseIf tiff(0) = AscW("M"c) AndAlso tiff(1) = AscW("M"c) Then
            little = False
        Else
            Return False
        End If
        If ReadU16(tiff, 2, little) <> 42 Then Return False
        ifd0 = CInt(ReadU32(tiff, 4, little))
        Return True
    End Function

    Private Function FindPointerValue(tiff As Byte(), ifdOffset As Integer,
                                      little As Boolean, wantedTag As Integer) As Integer
        If ifdOffset <= 0 OrElse ifdOffset + 2 > tiff.Length Then Return 0
        Dim count = ReadU16(tiff, ifdOffset, little)
        For i = 0 To count - 1
            Dim entry = ifdOffset + 2 + i * 12
            If entry + 12 > tiff.Length Then Exit For
            If ReadU16(tiff, entry, little) = wantedTag Then
                Return CInt(ReadU32(tiff, entry + 8, little))
            End If
        Next
        Return 0
    End Function

    Private Function TypeSize(typeId As Integer) As Integer
        Select Case typeId
            Case 1, 2, 6, 7 : Return 1
            Case 3, 8 : Return 2
            Case 4, 9, 11 : Return 4
            Case 5, 10, 12 : Return 8
            Case Else : Return 1
        End Select
    End Function

    Private Sub ZeroRange(data As Byte(), offset As Long, length As Long)
        If offset < 0 OrElse length <= 0 Then Return
        Dim start = CInt(Math.Min(offset, data.Length))
        Dim finish = CInt(Math.Min(offset + length, data.Length))
        For i = start To finish - 1
            data(i) = 0
        Next
    End Sub

    ''' <summary>
    ''' 保持するTIFFの向きタグを1にし、画素数タグを出力寸法に合わせた複製を返す。
    ''' 解析できない場合は元の複製をそのまま返す。
    ''' </summary>
    Public Function PatchForOutput(tiff As Byte(), outWidth As Integer, outHeight As Integer) As Byte()
        Dim copy = CType(tiff.Clone(), Byte())
        Try
            If copy.Length < 8 Then Return copy
            Dim little As Boolean
            If copy(0) = AscW("I"c) AndAlso copy(1) = AscW("I"c) Then
                little = True
            ElseIf copy(0) = AscW("M"c) AndAlso copy(1) = AscW("M"c) Then
                little = False
            Else
                Return copy
            End If
            If ReadU16(copy, 2, little) <> 42 Then Return copy
            Dim ifd0 = CInt(ReadU32(copy, 4, little))
            PatchIfd(copy, ifd0, little, outWidth, outHeight, True)
        Catch
            ' 解析失敗時はそのまま保持する
        End Try
        Return copy
    End Function

    Private Sub PatchIfd(data As Byte(), offset As Integer, little As Boolean,
                         outWidth As Integer, outHeight As Integer, followExifPointer As Boolean)
        If offset <= 0 OrElse offset + 2 > data.Length Then Return
        Dim count = ReadU16(data, offset, little)
        Dim exifIfd As Integer = 0
        For i = 0 To count - 1
            Dim entry = offset + 2 + i * 12
            If entry + 12 > data.Length Then Exit For
            Dim tag = ReadU16(data, entry, little)
            Dim typeId = ReadU16(data, entry + 2, little)
            Select Case tag
                Case &H112 ' Orientation: SHORT 1個を1にする
                    If typeId = 3 Then WriteU16(data, entry + 8, 1, little)
                Case &HA002 ' PixelXDimension
                    WriteDimension(data, entry, typeId, outWidth, little)
                Case &HA003 ' PixelYDimension
                    WriteDimension(data, entry, typeId, outHeight, little)
                Case &H8769 ' ExifIFDへのポインタ
                    exifIfd = CInt(ReadU32(data, entry + 8, little))
            End Select
        Next
        If followExifPointer AndAlso exifIfd > 0 Then
            PatchIfd(data, exifIfd, little, outWidth, outHeight, False)
        End If
        If followExifPointer Then
            Dim nextOffsetPos = offset + 2 + count * 12
            If nextOffsetPos + 4 <= data.Length Then
                Dim nextIfd = CInt(ReadU32(data, nextOffsetPos, little))
                If nextIfd > 0 AndAlso nextIfd <> offset Then
                    PatchIfd(data, nextIfd, little, outWidth, outHeight, False)
                End If
            End If
        End If
    End Sub

    Private Sub WriteDimension(data As Byte(), entry As Integer, typeId As Integer,
                               value As Integer, little As Boolean)
        If typeId = 3 Then
            WriteU16(data, entry + 8, Math.Min(value, 65535), little)
        ElseIf typeId = 4 Then
            WriteU32(data, entry + 8, CUInt(value), little)
        End If
    End Sub

    ' ---------- JPEG ----------

    Private Function ExtractFromJpeg(data As Byte()) As Byte()
        Dim pos = 2
        While pos + 4 <= data.Length
            If data(pos) <> &HFF Then Exit While
            Dim marker = data(pos + 1)
            If marker = &HDA OrElse marker = &HD9 Then Exit While ' SOS / EOI
            Dim segLen = (CInt(data(pos + 2)) << 8) Or data(pos + 3)
            If segLen < 2 OrElse pos + 2 + segLen > data.Length Then Exit While
            If marker = &HE1 AndAlso segLen >= 8 AndAlso
               Encoding.ASCII.GetString(data, pos + 4, 6) = "Exif" & ChrW(0) & ChrW(0) Then
                Dim tiffLen = segLen - 8
                Dim tiff(tiffLen - 1) As Byte
                Array.Copy(data, pos + 10, tiff, 0, tiffLen)
                Return tiff
            End If
            pos += 2 + segLen
        End While
        Return Nothing
    End Function

    Private Function InjectIntoJpeg(data As Byte(), tiff As Byte()) As Byte()
        ' APP0(JFIF)があればその後ろ、無ければSOI直後に入れる
        Dim insertAt = 2
        If data.Length >= 6 AndAlso data(2) = &HFF AndAlso data(3) = &HE0 Then
            Dim app0Len = (CInt(data(4)) << 8) Or data(5)
            If app0Len >= 2 AndAlso 2 + 2 + app0Len <= data.Length Then
                insertAt = 2 + 2 + app0Len
            End If
        End If
        Dim payloadLen = 6 + tiff.Length
        Dim segLen = payloadLen + 2
        If segLen > 65535 Then Return data ' APP1に収まらないEXIFは保持しない
        Using ms As New MemoryStream()
            ms.Write(data, 0, insertAt)
            ms.WriteByte(&HFF) : ms.WriteByte(&HE1)
            ms.WriteByte(CByte((segLen >> 8) And &HFF)) : ms.WriteByte(CByte(segLen And &HFF))
            Dim header = Encoding.ASCII.GetBytes("Exif" & ChrW(0) & ChrW(0))
            ms.Write(header, 0, header.Length)
            ms.Write(tiff, 0, tiff.Length)
            ms.Write(data, insertAt, data.Length - insertAt)
            Return ms.ToArray()
        End Using
    End Function

    ' ---------- PNG ----------

    Private Function ExtractFromPng(data As Byte()) As Byte()
        Dim pos = 8
        While pos + 12 <= data.Length
            Dim chunkLen = CInt(ReadU32BE(data, pos))
            Dim chunkType = Encoding.ASCII.GetString(data, pos + 4, 4)
            If chunkLen < 0 OrElse pos + 12 + chunkLen > data.Length Then Exit While
            If chunkType = "eXIf" Then
                Dim tiff(chunkLen - 1) As Byte
                Array.Copy(data, pos + 8, tiff, 0, chunkLen)
                Return tiff
            End If
            If chunkType = "IDAT" OrElse chunkType = "IEND" Then Exit While
            pos += 12 + chunkLen
        End While
        Return Nothing
    End Function

    Private Function InjectIntoPng(data As Byte(), tiff As Byte()) As Byte()
        ' IHDRの後ろ、最初のIDATより前に入れる
        Dim insertAt = -1
        Dim pos = 8
        While pos + 12 <= data.Length
            Dim chunkLen = CInt(ReadU32BE(data, pos))
            Dim chunkType = Encoding.ASCII.GetString(data, pos + 4, 4)
            If chunkLen < 0 OrElse pos + 12 + chunkLen > data.Length Then Exit While
            If chunkType = "IDAT" Then
                insertAt = pos
                Exit While
            End If
            pos += 12 + chunkLen
        End While
        If insertAt < 0 Then Return data
        Using ms As New MemoryStream()
            ms.Write(data, 0, insertAt)
            WriteU32BE(ms, CUInt(tiff.Length))
            Dim typeBytes = Encoding.ASCII.GetBytes("eXIf")
            ms.Write(typeBytes, 0, 4)
            ms.Write(tiff, 0, tiff.Length)
            Dim crcData(4 + tiff.Length - 1) As Byte
            Array.Copy(typeBytes, crcData, 4)
            Array.Copy(tiff, 0, crcData, 4, tiff.Length)
            WriteU32BE(ms, Crc32(crcData))
            ms.Write(data, insertAt, data.Length - insertAt)
            Return ms.ToArray()
        End Using
    End Function

    ' ---------- 低レベル ----------

    Private Function StartsWith(data As Byte(), prefix As Byte()) As Boolean
        If data.Length < prefix.Length Then Return False
        For i = 0 To prefix.Length - 1
            If data(i) <> prefix(i) Then Return False
        Next
        Return True
    End Function

    Private Function ReadU16(data As Byte(), offset As Integer, little As Boolean) As Integer
        If little Then Return data(offset) Or (CInt(data(offset + 1)) << 8)
        Return (CInt(data(offset)) << 8) Or data(offset + 1)
    End Function

    Private Function ReadU32(data As Byte(), offset As Integer, little As Boolean) As UInteger
        If little Then
            Return CUInt(data(offset)) Or (CUInt(data(offset + 1)) << 8) Or
                   (CUInt(data(offset + 2)) << 16) Or (CUInt(data(offset + 3)) << 24)
        End If
        Return (CUInt(data(offset)) << 24) Or (CUInt(data(offset + 1)) << 16) Or
               (CUInt(data(offset + 2)) << 8) Or CUInt(data(offset + 3))
    End Function

    Private Sub WriteU16(data As Byte(), offset As Integer, value As Integer, little As Boolean)
        If little Then
            data(offset) = CByte(value And &HFF)
            data(offset + 1) = CByte((value >> 8) And &HFF)
        Else
            data(offset) = CByte((value >> 8) And &HFF)
            data(offset + 1) = CByte(value And &HFF)
        End If
    End Sub

    Private Sub WriteU32(data As Byte(), offset As Integer, value As UInteger, little As Boolean)
        For i = 0 To 3
            Dim shift = If(little, i * 8, (3 - i) * 8)
            data(offset + i) = CByte((value >> shift) And &HFFUI)
        Next
    End Sub

    Private Function ReadU32BE(data As Byte(), offset As Integer) As UInteger
        Return (CUInt(data(offset)) << 24) Or (CUInt(data(offset + 1)) << 16) Or
               (CUInt(data(offset + 2)) << 8) Or CUInt(data(offset + 3))
    End Function

    Private Sub WriteU32BE(ms As MemoryStream, value As UInteger)
        ms.WriteByte(CByte((value >> 24) And &HFFUI))
        ms.WriteByte(CByte((value >> 16) And &HFFUI))
        ms.WriteByte(CByte((value >> 8) And &HFFUI))
        ms.WriteByte(CByte(value And &HFFUI))
    End Sub

    Private Function Crc32(data As Byte()) As UInteger
        Dim crc As UInteger = &HFFFFFFFFUI
        For Each b In data
            crc = crc Xor b
            For i = 0 To 7
                If (crc And 1UI) <> 0 Then
                    crc = (crc >> 1) Xor &HEDB88320UI
                Else
                    crc >>= 1
                End If
            Next
        Next
        Return crc Xor &HFFFFFFFFUI
    End Function

End Module
