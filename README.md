# KinakoShell 0.35.1 Beta

**人間が操作し、AI が見守る。** Windows 11 x64 向けのターミナルです。承認した相手に端末の出力を見せ、チャットで提案を受け取れます。提案をシェルに入力するか、実行するかは利用者が決めます。

## 初めて起動する

1. [.NET 8](https://dotnet.microsoft.com/download/dotnet/8.0) の Desktop Runtime と ASP.NET Core Runtime の両方を x64 版で用意し、WebView2 Runtime を確認します。
2. Windows 用の `KinakoShell-0.35.1-beta-win-x64.zip` をフォルダーごと展開し、`KinakoShell.exe` を開きます。GitHub の「Source code (zip)」には実行ファイルがありません。
3. 共有をオフにしたままシェルで `echo KinakoShell` を試します。ローカル利用に Ubuntu や Tailscale は不要です。

## 共有方法を選ぶ

| やりたいこと | 最初に読むもの |
|---|---|
| エラーを一度だけ相談する | [共有クリップボード](AI.md) |
| 見せる範囲を手元で試す | [操作説明書](GUIDE.md) の仮想閲覧者と随時確認 |
| 遠隔の AI と作業する | [安全な運用](SECURITY.md) → [接続経路の設定](LIVE.md) → [AI 専用 VM](AI-SETUP.md) |
| Ubuntu で中継する | [Receiver の導入](RECEIVER-SETUP.md) |

Windows 版の `Ubuntu/KinakoReceiver.zip` は Ubuntu 用です。AI 専用 VM には `Viewer/KinakoViewer.zip` だけを渡し、[依頼文](AI-PROMPT.md) を使えます。書き込みキーは配信者が管理します。

最初は「随時確認」で、マスクした下書きを確認してから公開します。フルライブでは確定したコマンドや出力が自動で共有されます。機密操作の前に共有とログを停止してください。

[配信中の早見表](QUICK.md) ・ [閲覧者の承認](AUTH.md) ・ [マスク管理](MASKS.md) ・ [チャット](CHAT.md) ・ [ログ設定](LIVE.md#今回のセッションログ)

## ローカルシェル

初回はコマンドプロンプトで起動します。上部の候補を変更しただけでは実行中のシェルは変わりません。「切り替え」で現在の端末を終了して選択したシェルを起動します。「既定に設定」は次回のアプリ起動に反映されます。設定は %LOCALAPPDATA%\KinakoShell\shell.txt に識別子のみを記録します。既定の候補がなくなった場合は cmd に戻ります。

起動時に Windows 標準の cmd と Windows PowerShell、Program Files の PowerShell\7\pwsh.exe、Program Files またはユーザーの LocalAppData\Programs 内の Git\bin\bash.exe を検出します。WSL は wsl.exe とユーザーの Lxss 登録名から候補を作成します。登録されていても実行環境が未設定の場合があります。PowerShell 7 は標準の MSI 版、Store 版の実行エイリアス、PATH の順で最初の候補を表示します。権限の自動昇格は行いません。

## シェル管理（手動登録）

1. メイン画面上部の「シェル管理…」を開き、「新規入力」から「参照…」で信頼できるコンソール用 .exe を選択します。Nushell の nu.exe や、独自の場所に配置した pwsh.exe などが対象です。
2. 表示名を指定し、必要なら起動引数（例：-NoLogo）を入力して「追加」を押します。実行ファイルのパスは引数に含めません。空白を含む引数は対象のプログラムに合わせて引用符で囲みます。実行時に引数が見えることがあるため、パスワードやトークンは入力しないでください。
3. 閉じると「手動 • 表示名」が選択されます。「切り替え」または「ローカル起動」で開始します。「既定に設定」を押すと次回から自動起動します。既定にした登録を更新すると次回起動にも反映されます。
4. 編集・削除は左の一覧で登録を選択します。登録は Windows のユーザーごとに DPAPI で保護し、%LOCALAPPDATA%\KinakoShell\shells.dpapi に保存します。移動した実行ファイルは起動候補から外れます。管理画面で指定し直せます。

ConPTY に対応する対話型コンソール用です。GUI 端末、.bat や .ps1 の直接指定には対応しません。実行中の端末は登録の変更だけでは終了しません。

### 実行ファイル名と作業ディレクトリ

「シェル管理…」で絶対パスのほか、PATH 上の `pwsh.exe` や `%LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe` を入力できます。Store 版は Windows のアプリ実行エイリアスを有効にしてください。手動で名前だけを入力した場合は PATH の順序に従います。空欄・相対指定の PATH 項目は無視し、カレントディレクトリを暗黙には検索しません。

作業ディレクトリは例として `%USERPROFILE%` を指定できます。空欄ならアプリから継承します。パスの環境変数を展開し、起動引数はそのまま渡します。「検出テスト」はファイルと作業先の存在を確認してパスを表示します。実際の起動や署名の確認は行いません。PATH などの変更後はアプリを再起動してください。

手動登録時と実行先が変わった場合は起動前に確認します。新しいパスを継続利用する場合は登録を更新してください。自動検出した Store 版・PATH 版の PowerShell 7 は「既定に設定」でパスを記憶できます。確認はパスの比較であり、同じパスにあるファイルの更新は検知しません。

## ダークテーマと閲覧表示（0.25）

上部の保存アイコンが「既定に設定」です。端末の終了ボタンは常に上部右端です。下部の状態にマウスを合わせると説明を表示します。

- 灰色はライブ共有オフ、緑は画面閲覧禁止、青は確定文だけを公開、赤はフルライブまたは停止未確認です。切り替え中は完了を待ってください。
- 人数は今回承認された公開鍵の数です。接続中の人数や AI 製品の本人確認を示すものではありません。閲覧禁止中も承認済みの参加者はチャットできます。
- 実機では表示倍率 100%・150% でウィンドウ幅を変え、シェルの切り替え、端末の再描画、仮想閲覧者の承認と切断、随時確認・フルライブ・停止時の表示、マスク管理とチャットの入力色を確認してください。

## Windows 実機での確認

1. シェルを選び「切り替え」を押します。確認で「いいえ」を選んだ場合は元の端末が続くこと、「はい」で実行中の表示が更新されることを確認します。
2. PowerShell は `$PSVersionTable.PSVersion`、Git Bash は `echo "$BASH_VERSION"`、WSL は `echo "$WSL_DISTRO_NAME"` で確認します。日本語入力、履歴、ウィンドウのサイズ変更も確認してください。
3. 「既定に設定」を押し、アプリを再起動して選択したシェルが起動することを確認します。
4. 共有中の切り替えでは共有とログが終了します。セッション記録を有効にした場合は session.jsonl の共有開始行に起動時のシェル名が入ります。端末内で別のシェルや ssh を手動起動した場合、表示とログの起動名は変わりません。

## コンソールでの SSH 利用

v0.25 で内蔵の SSH 接続機能を廃止しました。必要な場合はシェル内で外部クライアントを使います（例：`ssh user@host`）。接続先、ポート、鍵、ホスト鍵の確認と切断はそのクライアントで管理してください。通常はリモート側で `exit` を実行すると元のシェルに戻ります。上部の「終了」はローカル端末全体を終了します。

コンソール内での接続・切断時も共有や記録は継続します。フルライブでは実行したコマンドや、端末に残った文字が公開され得ます。機密操作の前に共有を停止してください。随時確認で公開する場合は固定した下書きから不要な履歴を除去してください。

Ctrl+Shift+C で選択範囲をコピー、Ctrl+V、Ctrl+Shift+V、Shift+Insert で貼り付け。Ctrl+C は端末に送信します。

WebView2 はローカルの web フォルダーを仮想ホスト terminal.invalid に割り当てます。プロファイルは %LOCALAPPDATA% 以下の KinakoShell に作成されます。

## 開発

[Windows・Receiver・Viewer の配布 ZIP 作成と検査](PACKAGING.md)

Windows + .NET 8 SDK で dotnet publish -c Release を実行。WebView2 SDK と WPF-UI 4.3.0 は NuGet から取得します。WPF UI とその依存ライブラリのライセンスは WPF-UI-LICENSE.md と WPF-UI-ThirdPartyNotices.txt を参照してください。
端末は xterm.js 6.0.0 と addon-fit 0.11.0 を同梱。ライセンスは web 内。

## ライセンス

KinakoShell 本体には [MIT License](LICENSE) が適用されます。第三者のソフトウェアにはそれぞれの利用条件が適用されます。

- [WPF UI](WPF-UI-LICENSE.md) と [関連ライブラリ](WPF-UI-ThirdPartyNotices.txt)
- [xterm.js](web/xterm-LICENSE.txt) と [addon-fit](web/addon-fit-LICENSE.txt)
- WebView2 SDK の [使用許諾](licenses/WebView2-LICENSE.txt) と [通知](licenses/WebView2-NOTICE.txt)
