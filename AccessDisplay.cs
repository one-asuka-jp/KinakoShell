namespace KinakoShell;

// Presentation only. The receiver remains the authority for access control.
internal sealed record AccessDisplay(string Label, string Tone, string Hint)
{
    public static AccessDisplay For(string mode, int approved) => mode switch
    {
        "オフ" => new("AI 閲覧オフ", "Idle", "ライブ共有は停止しています。"),
        "閲覧禁止" => new($"AI 閲覧禁止 · 承認 {approved}名", "Held",
            "端末画面は非公開です。承認済みの参加者とはチャットできます。"),
        "入力保護中" => new($"AI 入力保護中 · 承認 {approved}名", "Pending",
            "前の公開画面は閲覧可能です。チャットは継続します。"),
        "フルライブ" => new($"AI フルライブ · 承認 {approved}名", "Live",
            "承認済みの閲覧者が端末の更新を取得できます。人数は現在の接続数ではありません。"),
        "確定文のみ" => new($"AI 確定文のみ · 承認 {approved}名", "Fixed",
            "承認済みの閲覧者は確定して公開した内容だけを取得できます。"),
        "停止未確認" => new("AI 停止未確認", "Live", "停止応答がありません。共有先の状態を確認してください。"),
        _ => new($"AI {mode}", "Pending", "状態が確定するまで機密情報の操作をお待ちください。")
    };
}
