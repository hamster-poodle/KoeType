# KoeType 1.0.1 Beta 12（Windows x64）

**[音声入力をダウンロード](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.12/KoeType-1.0.1-beta.12-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.12/KoeType-1.0.1-beta.12-Windows-x64.zip.sha256)

**[HamType Preview 16とのセット版](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.12/HamType-KoeType-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.12/HamType-KoeType-Windows-x64.zip.sha256)

カーソルを置いた場所に、声で文字を入力できます。日本語・英語など14言語に対応。音声認識も表記の選択もPC内で動き、アカウントやAPIキーは不要です。

1. ZIPをすべて展開し、`KoeType.exe` を開きます。
2. 入力欄にカーソルを置き、Copilotキーを押して話します。キーがない場合は「設定 → 録音キー」で変更できます。
3. もう一度Copilotキーを押すと、話した文が入力欄に表示されます。Enterを押さずに、そのまま続きを打てます。

## 今回の変更

- 初回の待ち時間を減らすため、起動時に音声認識モデルをバックグラウンドで読み込みます。準備中でも録音できます。準備が終わるまでは文字の表示に時間がかかることがあります。
- しばらく使わなかった後も認識中にモデルファイルを読み直さずに済むよう、モデル用に約500 MiBのメモリを確保します。待機中に下がった処理優先度も録音開始時に戻します。
- 録音や認識の途中で入力先が変わると、別の欄への書き込みを防ぎ、画面右下に理由と **「最後の結果をコピー」** を表示します。
- Windowsの辞書が応答しないとき、特定の登録語で始まる文章の入力が止まる不具合を修正しました。

再変換は、入力した文とカーソル位置を確認できる欄で使えます。複数の語を直してから、続けて文字を打つか **Enter** を押すと、確定した修正をHamTypeと共有します。

短い発話で別の言語になる場合は「話す言語」を指定してください。入力できなかった文章は「履歴」からコピーできます。

未署名のベータ版のため、Windowsが警告を表示することがあります。更新時は必要な履歴をコピーしてKoeTypeを終了し、新版を空のフォルダに展開します。設定と登録語は引き継がれます。

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.12/GUIDE.md) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.12/THIRD_PARTY.md)
