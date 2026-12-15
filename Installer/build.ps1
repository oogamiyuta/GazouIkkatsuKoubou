# 画像一括工房 (無料版) publish手順
# 実行後、Inno Setupで GazouIkkatsuKoubou.iss をコンパイルするとインストーラーができる。
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Push-Location $root
try {
    dotnet publish GazouIkkatsuKoubou.vbproj -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=false -o publish
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

    # 自動検証も一緒に回す(全合格で終了コード0)
    # WinExeはそのまま実行すると待たずに進むため、Start-Process -Waitで待つ
    $proc = Start-Process -FilePath ".\publish\GazouIkkatsuKoubou.exe" `
        -ArgumentList "--selftest", "selftest-output" -Wait -PassThru
    if ($proc.ExitCode -ne 0) { throw "selftest failed" }

    Write-Host "publish完了: $root\publish"
    Write-Host "次に Inno Setup で Installer\GazouIkkatsuKoubou.iss をコンパイルしてください。"
}
finally {
    Pop-Location
}
