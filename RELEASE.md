# KoeType 1.0.1 Beta 15（Windows x64）

**[音声入力をダウンロード](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.15/KoeType-1.0.1-beta.15-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.15/KoeType-1.0.1-beta.15-Windows-x64.zip.sha256)

**[HamType Preview 21とのセット版](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.15/HamType-KoeType-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.15/HamType-KoeType-Windows-x64.zip.sha256)

## 入力欄の確認が遅れたときなどの未入力を軽減

Windowsの入力欄の確認が一時的に遅くなったり、識別情報が一時的に欠けたりする条件へ対応しました。録音を始めた入力欄を確認できた場合のみ一度だけ入力し、実際に別の入力欄へ移った場合は自動入力を中止します。入力欄を確認できずに未入力となった場合も、画面右下に「最後の結果をコピー」を表示します。すべての未入力が解消するわけではありません。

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

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.15/GUIDE.md) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.15/THIRD_PARTY.md)
