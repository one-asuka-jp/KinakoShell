# 0.35.3 のポート設定と移行

[配信と閲覧の通信経路・仮想閲覧者の仕組み](ARCHITECTURE.md)


**既存の HTTPS ポートに新しい転送を設定すると、別サービスの転送先が置き換わることがあります。** 特に旧版の 8443 を Gitea などが使っている場合、転送を変更せず、AI 用 VM からそのポートへの許可を先に取り消してください。広い許可も含めて ACL と grants を見直します。

| 用途 | 旧版 | 新しい標準 HTTPS ポート | Receiver 内部 |
|---|---:|---:|---|
| 閲覧・チャット | 8443 | 18743 | 127.0.0.1:18741 |
| 配信・管理（Ubuntu のみ） | 8444 | 18744 | 127.0.0.1:18742 |

## 既存の環境を使う場合

1. Receiver の端末で `tailscale serve status` を確認します。旧経路が現在も KinakoShell 専用で正しい場合は新規設定不要です。Windows のライブ共有画面に実際の番号を入力し、閲覧側は `python viewer.py tail --host host.example.ts.net --port 8443` のように指定します。旧 viewer.py は 8443 固定です。
2. 旧履歴には番号がありません。新しい標準値が表示されるので、必ず転送先を照合してから書き込みキーを入力します。ホストや配信者ポートを変更するとキー欄が空になります。接続成功後は履歴保存がオンなら方式とホストごとにポートも保存します。
3. 移行する場合は配信を停止し、新しい番号で以下の設定を行います。Receiver 内部の番号・書き込みキーは変更不要です。旧経路の削除は自動では行いません。他のサービスの転送や許可を消さないでください。

## 新規設定の手順

- まず [安全な運用](SECURITY.md) を確認します。閲覧側に許可するのは選んだ閲覧者ポートだけです。配信者ポートは Windows 配信端末に限定し、内部ポートを外部開放しません。Funnel は使いません。
- Receiver の端末で、信頼できる配布物を展開した場所から実行します。Python 3.9 以上と Tailscale CLI が必要です。Windows では管理者 PowerShell、Ubuntu では Serve を管理できるアカウントを使用します。設定中は他の端末やプロセスから Serve を変更しないでください。

Windows 内蔵で外部閲覧を使う場合

```powershell
tailscale serve status
python setup_serve.py windows
python setup_serve.py windows --apply
```

Ubuntu 常駐の場合

```bash
tailscale serve status
python3 setup_serve.py ubuntu
python3 setup_serve.py ubuntu --apply
```

- 最初のスクリプト実行は確認のみです。競合する場合は両コマンドの末尾に例として `--viewer 19743 --publisher 19744` を指定します。Windows 内蔵では `--viewer 19743` だけを使います。別番号を使うときは ACL、Windows の入力欄、閲覧側の --port も合わせます。
- --apply と YES の両方で追加します。使用中なら同一の転送先でも中止します。変更前の Serve 設定を実行ユーザーのホームに kinako-serve-*.json として保存します。内部情報を含むので共有しないでください。これは比較用の控えで、ACL や grants のバックアップは含みません。
- 検査対象は Serve 設定です。他のアプリによるポート使用や同時変更を完全には防げません。個別の追加直前にも再確認しますが、一括処理ではないため途中失敗時は先の経路が残り得ます。再実行の前に `tailscale serve status` と控えを比較します。全設定のリセットは避けてください。
- 完了後も `tailscale serve status` で元の転送と追加先を照合します。廃止時は対象ポート全体が今回の KinakoShell 専用と確認できた場合だけ、例として `tailscale serve --https=18743 off` を実行します。配信者側も同様です。
