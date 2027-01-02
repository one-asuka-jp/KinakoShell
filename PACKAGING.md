# 0.5.0 Preview 14 の配布 ZIP を作る

配布担当者向けです。通常の利用者は Windows 版の ZIP を展開して KinakoShell.exe を開いてください。

## ビルドと梱包

.NET 8 SDK と Python 3.10 以上を用意し、ソース一式のルートで実行します。下記は Windows PowerShell の例です。Linux では python を python3 に読み替えます。各コマンドが失敗したら次に進まず、原因を確認します。

```powershell
dotnet publish KinakoShell.csproj -c Release -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -o publish/win
dotnet publish receiver/Receiver.csproj -c Release --no-self-contained -p:UseAppHost=false -o publish/receiver
dotnet publish prototype/E2EE.csproj -c Release -o publish/viewer
python tools/package.py publish/win publish/receiver publish/viewer publish/packages
```

毎回クリーンなソースと新しい出力先を使います。梱包先が既にある場合は別名を指定します。publish の出力だけでは権利表示や説明書が揃いません。スクリプトは指定したファイルのみを収録し、欠落・空ファイル・ZIP の内容不一致で停止します。途中で停止した出力は配布しません。

## 配布前の確認

1. 3 件の OK と SHA256SUMS.txt を確認します。Windows では下記の各ハッシュを同名ファイルの記載値と照合します。Linux では出力先で sha256sum -c SHA256SUMS.txt を実行できます。
2. Windows 版には本体の LICENSE、WPF UI の使用許諾と通知、web 内の xterm.js と addon-fit のライセンス、licenses 内の WebView2 の使用許諾と通知が必要です。Receiver と Viewer の ZIP にも本体の LICENSE が入ります。Python と cryptography は別途導入します。
3. Windows 版内の Ubuntu と Viewer の ZIP は単体配布用と同じです。Windows で展開後の起動・貼り付け、Ubuntu で ready 表示、専用 VM で申請と承認後の閲覧を確認します。試験用の鍵やログは配布しません。
4. 依存関係やバージョンを変更した場合は tools/package.py の対象と各ライセンスを再確認します。梱包処理は GitHub に送信しません。

```powershell
Get-FileHash -Algorithm SHA256 publish/packages/*.zip
Get-Content publish/packages/SHA256SUMS.txt
```

## 日英 UI の確認

英語は `Resources/Strings.resx`、日本語は `Resources/Strings.ja.resx` を編集します。XAML では `{loc:Text StopSharing}`、C# では `Ui.Get("StopSharing")` の形で参照します。書式引数の番号と型を各言語で揃え、`python3 tests/localization.py` を実行してください。

配布時は `ja/KinakoShell.resources.dll` を含めます。Windows では地球アイコンで言語を変更し、再起動して反映されることを確認します。各言語で閲覧禁止、承認、入力保護、フルライブ、停止の表示を確認し、125%・150% の表示倍率でも警告と操作ボタンが読めるか確認してください。

## 継続負荷試験（Linux、.NET 8）

次の例では1時間、約24,000文字の画面を連続でマスクします。フレームごとに結果を検査し、500回ごとに経過時間と常駐メモリを記録します。通常の CI は短時間の回帰試験のみ実行します。

```bash
dotnet build receiver/Receiver.csproj -c Release -p:MaskTest=true -o /tmp/kinako-mask-test
KINAKO_SOAK_SECONDS=3600 dotnet /tmp/kinako-mask-test/Receiver.dll
```

Windows 実機では別途、共有中に大量出力と共有停止を繰り返し、操作の応答性と仮想閲覧者の表示を確認します。
