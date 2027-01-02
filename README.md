# KinakoShell 0.5.0 Preview 10

**[E2EE 試験手順](E2EE.md)**　この開発版は専用 Viewer と Ubuntu Receiver を使う1対1の試作です。以下は従来版の説明です。

[任意の AI 連携と通信量の変更](E2EE.md)　通常起動では API を使用しません。

**表示言語 / Language**　右上の地球アイコンから「自動」「日本語」「English」を選び、アプリを再起動してください。自動では Windows の表示言語が日本語なら日本語、それ以外は英語になります。ZIP の `ja` フォルダーも一緒に展開してください。

Choose **System**, **日本語** or **English** from the globe menu in the upper right, then restart KinakoShell. System uses Japanese for Japanese Windows and English otherwise. Extract the entire ZIP, including the `ja` folder. Terminal output, chat messages and custom names stay in their original language.

[改版記録と更新時の注意点](CHANGELOG.md)

**0.4.4 への更新**　同梱の Receiver は 0.4.4 です。通信仕様は変わらず、既存の 0.4.1 も使えます。新しい登録マスクは共有終了時に破棄します。旧版の保存分は読み取り専用です。[マスク管理の変更点](MASKS.md)をご確認ください。

**0.4.1 未満からの更新**　Windows と Ubuntu Receiver をセットで更新してください。旧台帳を取り込むため、Ubuntu では従来と同じユーザーで起動します。最初は閲覧禁止のまま接続し、[台帳の移行手順](AUTH.md)を確認してください。


**人間が操作し、AI が見守る。** Windows 11 x64 向けのターミナルです。承認した相手に端末の出力を見せ、チャットで提案を受け取れます。提案をシェルに入力するか、実行するかは利用者が決めます。

![右のチャットで仮想閲覧者が提案した `ver` を配信者が左の端末で実行した画面](docs/images/session-chat.png)

画面が「AI 閲覧禁止」でもチャットは続けられます。この例では、配信者が提案を受けて `ver` を実行し、続けてマスクの練習用に架空のトークンを表示しています。

## 初めて起動する

1. [.NET 8](https://dotnet.microsoft.com/download/dotnet/8.0) の Desktop Runtime と ASP.NET Core Runtime の両方を x64 版で用意し、WebView2 Runtime を確認します。
2. Windows 用の `KinakoShell-0.4.4-beta-win-x64.zip` をフォルダーごと展開し、`KinakoShell.exe` を開きます。GitHub の「Source code (zip)」には実行ファイルがありません。
3. 共有をオフにしたままシェルで `echo KinakoShell` を試します。ローカル利用に Ubuntu や Tailscale は不要です。

## 共有方法を選ぶ

**0.35.3 では閲覧用 HTTPS の標準値が 18743、Ubuntu 配信用が 18744 に変わりました。** 既存の転送を変更する前に [競合確認と旧版からの移行](PORTS.md) をお読みください。

```text
Windows 配信者     → Ubuntu 18744（配信・管理）
Windows 仮想閲覧者 → Ubuntu 18743（閲覧・チャット）
AI 用 VM           → Ubuntu 18743（閲覧・チャット）
```

[2 ポートに分ける理由と Windows 内蔵構成との違い](ARCHITECTURE.md)

別の Windows 端末での Receiver 専用起動は[今後の開発方針](ARCHITECTURE.md#今後の開発方針)に記載しています。

0.35.3 では Windows から Ubuntu Receiver への配信と、同じ Windows 上の仮想閲覧者による受信を実機で確認しました。AI 用 VM の接続権限は別途確認してください。


| やりたいこと | 最初に読むもの |
|---|---|
| エラーを一度だけ相談する | [共有クリップボード](AI.md) |
| 見せる範囲を手元で試す | [操作説明書](GUIDE.md) の仮想閲覧者と随時確認 |
| 遠隔の AI と作業する | [安全な運用](SECURITY.md) → [接続経路の設定](LIVE.md) → [AI 専用 VM](AI-SETUP.md) |
| Ubuntu で中継する | [Receiver の導入](RECEIVER-SETUP.md) |

Windows 版の `Ubuntu/KinakoReceiver.zip` は Ubuntu 用です。AI 専用 VM には `Viewer/KinakoViewer.zip` だけを渡し、[依頼文](AI-PROMPT.md) を使えます。書き込みキーは配信者が管理します。

> [!WARNING]
> **クラウド AI と連携してフルライブを使う場合、API 利用料金が高額になることがあります。** 画面更新のたびに外部ツールが有料 API を呼び出す設定になっていないか、[開始前に確認してください](LIVE.md#フルライブ)。

最初は「随時確認」で、マスクした下書きを確認してから公開します。フルライブでは確定したコマンドや出力が自動で共有されます。機密操作の前に共有とログを停止してください。

[配信中の早見表](QUICK.md) ・ [閲覧者の承認](AUTH.md) ・ [マスク管理](MASKS.md) ・ [チャット](CHAT.md) ・ [ログ設定](LIVE.md#今回のセッションログ)

## 公開前に機密情報を隠す

冒頭の端末には `API_TOKEN=DEMO_SECRET_12345` と表示されています。0.35.2 以降は随時確認の下書きにも初期パターンが自動適用され、0.4.2 では入力行と実行結果の両方が既定で `API_TOKEN=[MASKED:API_TOKEN]` に変わります。[マスクの表記](MASKS.md#マスクの表記)で従来の表示や番号付きも選べます。

![ライブモニターでコマンドと実行結果の両方をマスクした公開前の下書き](docs/images/live-monitor.png)

この時点ではまだ閲覧禁止です。ほかに隠したい情報がないかを確認し、「編集中内容を公開」を押します。

### 随時確認とフルライブの自動マスク

「マスク管理」から「初期パターン」を開くと、`Authorization` や `API_TOKEN` などの対象を確認できます。管理画面を開くと閲覧禁止に切り替わり、閉じても配信は自動再開しません。[マスクの対象と制限](MASKS.md)

![マスク管理の初期パターン一覧と登録欄](docs/images/mask-manager.png)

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
- 人数はこの共有で承認された公開鍵の数です。接続中の人数や AI 製品の本人確認を示すものではありません。閲覧禁止中も承認済みの参加者はチャットできます。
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

## 開発について

**AIと協力するためのターミナルを、AIと協力して開発しました。**

KinakoShell の企画、仕様策定、設計方針の決定、実機での動作確認、公開の判断は開発者が担当しました。ソースコードの生成・修正、テストの作成・実行、ドキュメントの作成には OpenAI の ChatGPT と Codex を活用しました。

## ビルドと配布

[Windows・Receiver・Viewer の配布 ZIP 作成と検査](PACKAGING.md)

Windows + .NET 8 SDK で dotnet publish -c Release を実行。WebView2 SDK と WPF-UI 4.3.0 は NuGet から取得します。WPF UI とその依存ライブラリのライセンスは WPF-UI-LICENSE.md と WPF-UI-ThirdPartyNotices.txt を参照してください。
端末は xterm.js 6.0.0 と addon-fit 0.11.0 を同梱。ライセンスは web 内。

## ライセンス

KinakoShell 本体には [MIT License](LICENSE) が適用されます。第三者のソフトウェアにはそれぞれの利用条件が適用されます。

- [WPF UI](WPF-UI-LICENSE.md) と [関連ライブラリ](WPF-UI-ThirdPartyNotices.txt)
- [xterm.js](web/xterm-LICENSE.txt) と [addon-fit](web/addon-fit-LICENSE.txt)
- WebView2 SDK の [使用許諾](licenses/WebView2-LICENSE.txt) と [通知](licenses/WebView2-NOTICE.txt)
