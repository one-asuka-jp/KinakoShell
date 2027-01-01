# AI 専用 Linux VM から閲覧を申請する

以下のポートは標準値です。変更時は実際の設定に読み替えてください。閲覧用 viewer.py の tail・events・chat には `--port 閲覧者ポート番号` を指定できます。

検証環境は Linux、Python 3.12.14、cryptography 50.0.0 です。動作確認時の組み合わせで、必須の固定バージョンではありません。使用中の版は `python -m pip show cryptography` で確認できます。

管理者が Tailscale 参加と [接続制限](SECURITY.md) を設定した専用 VM を使います。VM を操作できない AI はここで停止します。Python 3.9 以上と venv が必要です。Ubuntu で venv がない場合は管理者に python3-venv の導入を依頼します。

Viewer ZIP を展開し、viewer.py のあるディレクトリで一般ユーザーとして実行します。

```bash
python3 -m venv .venv
. .venv/bin/activate
python -m pip install cryptography
test -f ~/.kinako-viewer.pem || python viewer.py init
python viewer.py id
```

管理者には公開鍵指紋だけを信頼できる別経路で伝えます。秘密鍵は VM に残します。配信開始後、指定された完全修飾名に置き換えて一度申請します。

```bash
python viewer.py tail --port 18743 --host host.example.ts.net --label vm-a
```

202 なら承認を待ちます。承認後に同じコマンドで確認します。423 は閲覧禁止です。403 なら再申請を繰り返さず管理者へ連絡します。継続閲覧は許可を得て tail を events に変更します。Ctrl+C で終了します。[承認手順](AUTH.md) と [チャット](CHAT.md) も参照してください。
