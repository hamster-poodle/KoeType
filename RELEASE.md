# KoeType 1.0.1 Beta 16（Windows x64）

**[音声入力をダウンロード](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.16/KoeType-1.0.1-beta.16-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.16/KoeType-1.0.1-beta.16-Windows-x64.zip.sha256)

**[HamType Preview 22とのセット版](https://github.com/hamster-poodle/HamType/releases/download/v0.1.0-preview.22/HamType-KoeType-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/HamType/releases/download/v0.1.0-preview.22/HamType-KoeType-Windows-x64.zip.sha256)

## OpenCodeでの入力とクリップボード判定を修正

OpenCodeデスクトップの文章入力欄を識別できたときは、クリップボードを使わずに音声入力と再変換の文章をまとめて渡します（入力側では複数の文字入力として受け取ることがあります）。あわせて、メモ帳からコピーした通常のテキストに付く空の管理情報を、復元できないと誤判定していた問題も修正しました。

ブラウザなどでは安全のため、引き続き一時的にクリップボードを使って一括で貼り付けます。元のクリップボードを復元できないときや入力先を確認できないときは貼り付けず、自動で再送もしません。結果はKoeTypeに残ります。実機ではクリップボードをロックした状態で、日本語の録音サンプルがOpenCodeに1回入力されることを確認しています。通常時の再変換とクリップボード内容が変わらないことも確認済みで、実マイクからは未確認です。

## 新版をWindowsの通知でお知らせ

次の更新が出ると通知から配布ページを開けます。見逃したときは通知領域のKoeTypeを右クリックして **更新** を選んでください。セット版では、HamTypeとKoeTypeのどちらかが新しくなったときにセット版を案内します。

利用中は1日1回、GitHubで公開版を確認します。**更新 → 更新を自動で確認** でオフにできます。音声・入力文・辞書は送りません。自動インストールやアプリの自動終了はありません。

## 使い方

カーソルを置いた場所に、声で文字を入力できます。日本語・英語など14言語に対応。音声認識も表記の選択もPC内で動き、アカウントやAPIキーは不要です。

1. ZIPをすべて展開し、`KoeType.exe` を開きます。
2. 入力欄にカーソルを置き、Copilotキーを押して話します。キーがない場合は「設定 → 録音キー」で変更できます。
3. もう一度Copilotキーを押すと、話した文が入力欄に表示されます。Enterを押さずに、そのまま続きを打てます。

再変換は、入力した文とカーソル位置を確認できる欄で使えます。複数の語を直してから、続けて文字を打つか **Enter** を押すと、確定した修正をHamTypeと共有します。

短い発話で別の言語になる場合は「話す言語」を指定してください。入力できなかった文章は「履歴」からコピーできます。

未署名のベータ版のため、Windowsが警告を表示することがあります。更新時は必要な履歴をコピーしてKoeTypeを終了し、新版を空のフォルダに展開します。設定と登録語は引き継がれます。

セット版のHamTypeをIMEとして使う場合は、新しいフォルダの `Install.cmd` も実行してください。

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.16/GUIDE.md) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.16/THIRD_PARTY.md)
