# KoeType 1.0.0 Beta 1

マイクに向かって話すと、カーソルの位置に文章が入ります。日本語・英語など14言語に対応し、認識はPC内で完結します。モデルと.NET 10が入っているので、音声認識にネット接続・アカウント・APIキーは必要ありません。

## ダウンロード

| 環境 | Assets から選ぶファイル |
| --- | --- |
| Windows x64（ベータ版） | `KoeType-Windows-x64.zip` |
| Apple Silicon・macOS 14以降（開発版） | `KoeType-1.0.0-development-Apple-Silicon.zip` |

`Source code` は開発用です。各ZIPのSHA-256は同名の `.sha256` にあります。

**Windows**：ZIPをすべて展開し、`KoeType.exe` を起動します。メモ帳でCopilotキーを押して話し、もう一度押すと入力されます。キーがない場合は通知領域の「設定」で変更できます。未署名のためWindowsが警告を表示することがあります。

**Mac**：ZIPを展開し、`KoeType.app` を「アプリケーション」に移します。初期キーはControl＋Option＋Spaceです。マイクとアクセシビリティの許可が必要です。アドホック署名・未公証のため、macOSが起動を制限することがあります。M1 Macで音声ファイルの認識、設定画面、候補選択を検証しました。実マイクから他アプリへの入力までの通し動作は未確認です。

## 試してほしい機能

- 「要注意語」に間違えやすい表記を登録すると、入力前に矢印キーで候補を選べます。
- Windows版では **Shift＋Enter** で同じ語をまとめて修正、**Ctrl＋Enter** で全文を確定できます。履歴の検索は **Ctrl＋F** です。
- 入力できなかった文章は「履歴」からコピーできます。直近20件を保持し、終了時に消えます。

短い発話では言語を誤る場合があります。例えば短い韓国語の挨拶で別言語が混じる例がありました。話す言語が決まっている場合は設定で指定できます。入力した文章は送信前にご確認ください。

[使い方・動作環境](https://github.com/hamster-poodle/KoeType#readme) · [不具合の報告](https://github.com/hamster-poodle/KoeType/issues) · [本体はMIT、モデルはApache-2.0](https://github.com/hamster-poodle/KoeType/blob/main/THIRD_PARTY.md)
