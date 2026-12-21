# KoeType 1.0.1 Beta 11（Windows x64）

**[音声入力をダウンロード](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.11/KoeType-1.0.1-beta.11-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/KoeType/releases/download/v1.0.1-beta.11/KoeType-1.0.1-beta.11-Windows-x64.zip.sha256)

**[HamType Preview 16とのセット版](https://github.com/hamster-poodle/HamType/releases/download/v0.1.0-preview.16/HamType-KoeType-Windows-x64.zip)** · [SHA-256](https://github.com/hamster-poodle/HamType/releases/download/v0.1.0-preview.16/HamType-KoeType-Windows-x64.zip.sha256)

上のセット版では、HamTypeの日本語入力中に **Shift** を押しながら `AI` と打つと、大文字の「AI」が残ります。Shiftを離して `wo` と続けると「AIを」になります。下のAssetsにあるセット版はPreview 14です。

カーソルを置いた場所に、声で文字を入力できます。日本語・英語など14言語に対応。音声認識も表記の選択もPC内で動き、アカウントやAPIキーは不要です。

1. ZIPをすべて展開し、`KoeType.exe` を開きます。
2. 入力欄にカーソルを置き、Copilotキーを押して話します。キーがない場合は「設定 → 録音キー」で変更できます。
3. もう一度Copilotキーを押すと、話した文が入力欄に表示されます。Enterを押さずに、そのまま続きを打てます。

## 今回の変更

- HamTypeと同じ縦並びの変換候補になりました。選択中の行に、何件中の何番目かを表示します。行をクリックしても選べます。
- **← →** で語を移動し、**↑ ↓** で表記を変更します。1語だけのときも左右で表記は変わりません。たとえば「橋」を **←** で開き、**↑** で「ハシ」、もう一度 **↑** で「はし」を選べます。
- **↑** は **Shift + Space**、**↓** は **Space** と同じ操作です。複数の語があるときは最初の一押しで先頭の語を選びます。1語ならすぐに候補が変わります。

再変換は、入力した文とカーソル位置を確認できる欄で使えます。複数の語を直してから、続けて文字を打つか **Enter** を押すと、確定した修正をHamTypeと共有します。

短い発話で別の言語になる場合は「話す言語」を指定してください。入力できなかった文章は「履歴」からコピーできます。

未署名のベータ版のため、Windowsが警告を表示することがあります。更新時は必要な履歴をコピーしてKoeTypeを終了し、新版を空のフォルダに展開します。設定と登録語は引き継がれます。

[使い方](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.11/GUIDE.md) · [モデルとライセンス](https://github.com/hamster-poodle/KoeType/blob/v1.0.1-beta.11/THIRD_PARTY.md)
