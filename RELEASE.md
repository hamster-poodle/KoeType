# KoeType 1.0.1 Beta 7（Windows x64）

**[音声入力をダウンロード](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.7/KoeType-1.0.1-beta.7-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.7/KoeType-1.0.1-beta.7-Windows-x64.zip.sha256) · [キーボード入力のHamTypeとセットで使う](https://github.com/hamster-poodle/HamType/releases/tag/v0.1.0-preview.10)

カーソルを置いた場所に、声で文字を入力できます。日本語・英語など14言語に対応。音声認識も表記の選択もPC内で動き、アカウントやAPIキーは不要です。

1. ZIPをすべて展開し、`KoeType.exe` を開きます。
2. 入力欄にカーソルを置き、Copilotキーを押して話します。キーがない場合は「設定 → 録音キー」で変更できます。
3. もう一度押すと録音が止まります。候補が出たらSpaceで表記を選び、Enterで確定します。

## 今回の変更

- 起動時にCPU優先度を「通常以上」に設定し、ほかの作業でCPUが混み合ったときの認識待ちを短くします。
- 日本語の同音語を文脈で選びます。録音をSpaceで止めると、表記を選び直せます。

短い発話で別の言語になる場合は「話す言語」を指定してください。入力できなかった文章は「履歴」からコピーできます。

未署名のベータ版のため、Windowsが警告を表示することがあります。更新時は必要な履歴をコピーしてKoeTypeを終了し、新版を空のフォルダに展開します。設定と登録語は引き継がれます。

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.7/GUIDE.md) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.7/THIRD_PARTY.md)
