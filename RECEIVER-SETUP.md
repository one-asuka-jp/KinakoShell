# Ubuntu に Receiver を置く

Windows 内蔵方式だけを使う場合は不要です。以下は SSH と Tailscale が使える Ubuntu 専用ユーザーを想定します。導入前に [接続範囲](SECURITY.md) を確認してください。

## 1　Windows から転送

配布 ZIP を展開し、KinakoShell.exe のあるフォルダーで PowerShell を開きます。user と host を実際の SSH ユーザー名と接続先に置き換えます。初回は SSH のホスト鍵指紋を管理者と照合してください。

```powershell
scp .\Ubuntu\KinakoReceiver.zip user@host:~/
ssh user@host
```

末尾のコロンは必須です。100% 表示後に見つからない場合は Ubuntu で hostname、whoami、ls -lh ~/KinakoReceiver.zip を確認します。転送とログインに同じアカウントを使います。

## 2　Ubuntu で準備

```bash
dotnet --list-runtimes
```

Microsoft.AspNetCore.App と Microsoft.NETCore.App の 8.0.x が必要です。dotnet がない場合も含め、Ubuntu のリポジトリで提供されていれば次で導入できます。

```bash
sudo apt update
sudo apt install aspnetcore-runtime-8.0 openssl unzip
dotnet --list-runtimes
```

SDK は不要です。見つからない場合は /etc/os-release で版を確認し、Microsoft の Ubuntu 用 .NET 8 導入手順を参照してください。

## 3　一般ユーザーで起動

更新時は旧 Receiver を終了します。既存の書き込みキーは引き継ぎます。

```bash
umask 077
unzip ~/KinakoReceiver.zip -d ~/KinakoReceiver
cd ~/KinakoReceiver
test -f ~/.kinako-key || openssl rand -hex 32 > ~/.kinako-key
chmod 600 ~/.kinako-key
export KINAKO_WRITE_KEY="$(cat ~/.kinako-key)"
dotnet Receiver.dll
```

Receiver 0.33.1 では ready とポートが出たら待ち受け中です。旧版は無表示です。この SSH は開いたままにします。Ctrl+C で停止します。自動起動は設定されません。再接続時は cd、export、dotnet を再実行します。

## 4　別の SSH で経路を確認

```bash
ss -ltnp | grep -E '18741|18742'
sudo tailscale serve status
```

両ポートの LISTEN を確認します。既存設定と競合せず、[LIVE.md](LIVE.md) のアクセス制限を適用済みの場合だけ次を実行します。

```bash
sudo tailscale serve --bg --https=8443 http://127.0.0.1:18741
sudo tailscale serve --bg --https=8444 http://127.0.0.1:18742
sudo tailscale serve status
```

Windows で Test-NetConnection host.example.ts.net -Port 8444 を実行し、実際の完全修飾名で True を確認します。TCP 成功後も TLS とキーの確認が必要です。

## 5　配信開始

ライブ共有、録画、ログのない信頼できる端末でのみ cat ~/.kinako-key を使い、64桁の16進文字列を Windows の「Ubuntu常駐」の書き込みキー欄に入力します。接続先は Serve に表示された完全修飾名です。キーは AI に渡しません。画面履歴やクリップボードにも注意してください。

随時確認で開始し、テスト文字列を公開して承認済み閲覧者で確認します。次にチャット、閲覧禁止、配信停止を確認します。仮想閲覧者を Windows から使う場合は Windows から 8443 への許可も必要です。

Serve の設定は終了後も残ります。今回追加した経路を廃止するときは sudo tailscale serve --https=8443 off と sudo tailscale serve --https=8444 off を実行します。
