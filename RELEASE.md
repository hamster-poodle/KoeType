# KoeType 1.0.1 Beta 2

カーソルを置いて録音キーを押し、話してもう一度押すと、その場所に文字が入ります。日本語・英語など14言語に対応。音声認識も表記の選択も端末内で動き、アカウントやAPIキーは不要です。

## ダウンロード

| 環境 | Assets から選ぶファイル | 初期キー |
| --- | --- | --- |
| Windows x64・ベータ版 | `KoeType-1.0.1-beta.2-Windows-x64.zip` | Copilot |
| Apple Silicon・macOS 14以降・開発版 | `KoeType-1.0.1-build9-development-Apple-Silicon.zip` | Control＋Option＋Space |

**Windows**：ZIPをすべて展開し、`KoeType.exe` を起動します。Copilotキーがない場合は「設定 → 録音キー」で変更できます。未署名のため、Windowsが警告を表示することがあります。

**Mac**：展開した `KoeType.app` を「アプリケーション」に移し、マイクとアクセシビリティを許可します。アドホック署名・未公証のため、macOSが起動を制限することがあります。M1 Macで音声ファイルの認識、設定画面、表記選択を検証済みです。実マイクから他アプリへの入力までの通し動作は未確認です。

## 今回の変更

- **文脈で表記を選択**：「要注意語」に「橋・箸・端」を同じ組で登録してみてください。「川の上のはしを渡り、店ではしを使ってそばを食べた」のような文で、場所ごとに候補を選びます。短文や判断に迷う文では手動で選べます。
- **権限の設定を案内**：マイクや文字入力の許可が必要なときに、設定画面や対処方法を表示します。入力できなかった文章は「履歴」からコピーできます。

更新前に必要な履歴をコピーし、KoeTypeを終了してください。Windowsでは新版を空のフォルダに展開します。設定と登録語は引き継がれます。

音声認識や自動選択で誤ることがあります。短い発話で言語が変わる場合は「話す言語」を指定してください。各ZIPの照合用に同名の `.sha256` を用意しています。

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.2/GUIDE.md) · [不具合の報告](https://github.com/hamster-poodle/KoeType/issues) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.2/THIRD_PARTY.md)
