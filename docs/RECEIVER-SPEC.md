# Receiver仕様

## 目的
端末出力を短時間だけ受け取り、後から差分を読めるようにする。コマンド実行はしない。

## 送信
- `POST /ingest`
- HTTPS必須
- `Authorization: Bearer <token>`
- JSON: `session`, `seq`, `text`, `expiresAt`
- `session`: 16文字の英数字
- `seq`: 1から増える整数
- `text`: 秘匿化済み文字列、最大64KB
- `expiresAt`: Unix時刻。期限切れは拒否

## 読み取り
- `GET /tail?session=<session>`
- token必須
- 保存済みチャンクを順に返す

## 保存
- セッションごとにJSONL
- 保持は最大24時間
- サーバー側でも秘匿化する

## 禁止
- 受信内容の実行
- コマンド返却
- 期限なしセッション
- 平文HTTP
