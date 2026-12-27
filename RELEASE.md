# KoeType 1.0.1 Beta 18（Windows x64）

**[音声入力をダウンロード](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.18/KoeType-1.0.1-beta.18-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.18/KoeType-1.0.1-beta.18-Windows-x64.zip.sha256)

**[HamType Preview 24とのセット版](https://github.com/hamster-poodle/HamType/releases/download/v0.1.0-preview.24/HamType-KoeType-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/HamType/releases/download/v0.1.0-preview.24/HamType-KoeType-Windows-x64.zip.sha256)

## 数字・日付の括弧や区切りを声とSpaceで切り替え

Windows版の自動判別・日本語指定で使えます。単に「よんてんご」と話した場合は括弧を付けません。

**声でそのまま入力する**

- 「かっこ よんてんご」／「まるかっこ よんてんご」→ `（4.5）`
- 「かぎかっこ よんてんご」→ `「4.5」`
- 「にじゅうかぎかっこ よんてんご」→ `『4.5』`
- 「すみつきかっこ よんてんご」→ `【4.5】`
- 「評価は かっこ よんてんご です」のような文中では数字だけに括弧が付きます
- 「いち コンマ にさんよん」→ `1,234`
- 「にせんにじゅうろく スラッシュ じゅうに スラッシュ にじゅうなな」→ `2026/12/27`

**あとからSpaceで切り替える（単独の数字・日付）**

再変換が使える欄で入力直後（次の入力前）に **Space** を押すと切り替えられ、**Esc** で元に戻し、**Enter** で確定できます。

- `4.5` → `（4.5）` → `「4.5」` → `『4.5』` → `【4.5】`
- `1234` → `1,234`
- `2026年12月27日` → `2026/12/27`

「かっこ よんてんご」は自動判別・日本語指定とも4種類の合成音声で確認済みです（実マイクは未検証）。別の数字などでは誤認識で括弧が付かないことがあるため、そのときは「まるかっこ」と言い直してみてください。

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

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.18/GUIDE.md) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.18/THIRD_PARTY.md)
