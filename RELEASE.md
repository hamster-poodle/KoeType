# KoeType 1.0.1 Beta 10（Windows x64）

**[音声入力をダウンロード](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.10/KoeType-1.0.1-beta.10-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.10/KoeType-1.0.1-beta.10-Windows-x64.zip.sha256)

**[HamType Preview 13とのセット版](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.10/HamType-KoeType-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.10/HamType-KoeType-Windows-x64.zip.sha256)

カーソルを置いた場所に、声で文字を入力できます。日本語・英語など14言語に対応。音声認識も表記の選択もPC内で動き、アカウントやAPIキーは不要です。

1. ZIPをすべて展開し、`KoeType.exe` を開きます。
2. 入力欄にカーソルを置き、Copilotキーを押して話します。キーがない場合は「設定 → 録音キー」で変更できます。
3. もう一度Copilotキーを押すと、話した文が入力欄に表示されます。Enterを押さずに、そのまま続きを打てます。

## 今回の変更

- 「際／才」を学習したあと、正しく認識した「実際」が「実才」に変わる問題を修正しました。「実際」「国際」「才能」などは一語として扱います。登録語を消す必要はありません。
- 音声入力直後の再変換でも同じ区切りを使います。「天賦の才」なら **→** で「天賦」、もう一度 **→** で「才」を選べます。入力範囲とカーソル位置を確認できる欄で使えます。
- 「てんぶのさい」「てんぷのさい」とひらがなだけで認識した場合も「天賦の才」に変換します。「天武の才」と認識した場合は「天武」の候補から「天賦」を選べます。
- セット版のHamType Preview 13では、`tenpunosai` と `tenbunosai` のどちらでも「天賦の才」と入力できます。

短い発話で別の言語になる場合は「話す言語」を指定してください。入力できなかった文章は「履歴」からコピーできます。

未署名のベータ版のため、Windowsが警告を表示することがあります。更新時は必要な履歴をコピーしてKoeTypeを終了し、新版を空のフォルダに展開します。設定と登録語は引き継がれます。

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.10/GUIDE.md) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.10/THIRD_PARTY.md)
