# KoeType 使い方ガイド

[Windows](#windows版を使うx64) · [Mac](#mac版apple-siliconmacos-14以降) · [録音キーと表示言語](#キーと表示言語を変える) · [誤変換の修正](#履歴から誤変換を直す) · [ビルド](#ソースと再ビルド) · [English](#english-quick-start)

KoeTypeは、話した言葉を翻訳せず、その言語のまま入力します。音声認識にはログインもAPIキーもネット接続も必要ありません。

対応言語：日本語、英語、中国語、韓国語、アラビア語、ドイツ語、ギリシャ語、スペイン語、フランス語、イタリア語、オランダ語、ポーランド語、ポルトガル語、ベトナム語。

本体と表記選択モデルはMIT、音声認識モデルはApache-2.0です。[ライセンスと配布元](THIRD_PARTY.md)

## Windows版を使う（x64）

1. [ダウンロード](README.md)でWindows版を選び、ZIPを「すべて展開」でフォルダごと展開します。
2. 展開した `KoeType` フォルダの `KoeType.exe` を起動します。モデルと.NET 10は同梱済みです。`VCRUNTIME140` や `MSVCP140` が見つからない場合は、Microsoftの [Visual C++ x64 ランタイム](https://aka.ms/vs/17/release/vc_redist.x64.exe) をインストールしてください。
3. メモ帳の入力欄で **Copilotキー** を押し、話したあとでもう一度押します。キーがない場合は **設定 → 録音キー** で別のキーを選べます。取り消しは **Esc** です。

マイクの利用が拒否されたときは、Windowsの「設定 → プライバシーとセキュリティ → マイク」で、デスクトップアプリのマイクアクセスをオンにしてください。Windows版1.0.1 Beta 1以降はこの画面が自動で開きます。許可したらもう一度録音キーを押してください。

管理者として実行中のアプリなどに権限の違いで入力できなかった場合、1.0.1 Beta 1以降は画面右下に理由と「最後の結果をコピー」が表示されます。コピーしてから入力欄で **Ctrl＋V** を押してください。表示が消えた後も「履歴」からコピーできます。

終了は通知領域のKoeTypeアイコンから行います。ウィンドウを閉じるだけでは常駐します。

配布版は未署名です。ファイルの照合には、PowerShellで `Get-FileHash .\KoeType-1.0.1-beta.6-Windows-x64.zip -Algorithm SHA256` を実行し、同じリリースの `.sha256` と比較してください。

**更新する場合：** 残したい履歴は先にコピーし、KoeTypeを終了します。新版は空のフォルダに展開してください。自動起動を設定していて保存場所を変えた場合は、新版から自動起動を設定し直してください。

## Mac版（Apple Silicon・macOS 14以降）

1. [ダウンロード](README.md)でMac版を選び、ZIPを展開して `KoeType.app` を「アプリケーション」に移して起動します。
2. 初回起動時の案内に従って、マイクと文字入力を許可します。後から変更するには、「システム設定 → プライバシーとセキュリティ」の「マイク」と「アクセシビリティ」でKoeTypeをオンにします。
3. テキストエディットなどの入力欄で **Control＋Option＋Space** を押して話し、もう一度押して確定します。「取り消す」はメニューにあります。入力欄が変わった場合や挿入に対応しないアプリでは「履歴からコピー」を使えます。

Mac版1.0.1以降は、文字入力の許可がないまま確定すると、文章を履歴に残してシステム設定の該当画面を自動で開きます。KoeTypeをオンにすると、次の録音から自動入力できます。今回の文章は「履歴からコピー」で取り出せます。

**開発版について：** アドホック署名でAppleの公証は未取得のため、macOSが起動を制限することがあります。M1 Macで日本語音声ファイルの認識、表記の自動選択、設定画面を検証しました。実マイクから他アプリへの入力までの通し動作は未確認です。

**設定：** メニューバーの「KoeType」→「設定…」で録音キーを押して指定できます。録音モード（短押しで切替／長押しで離して確定）、話す言語（自動判別＋Cohere Transcribe 2.0 Nanoの14言語）、表示言語、録音中のミュート、ログイン時の自動起動もここで変更します。ミュートは既定の出力機器が対応するときに有効です。システムがログイン項目の承認を要求した場合は、macOSの設定を開きます。0.3からWhisperを同梱していません。

「履歴…」は直近20件を表示します。結果をコピーするほか、間違った部分を選んで今回だけ修正したり、「変換候補に登録」で要注意語として残したりできます。「要注意語…」から登録語句を管理できます。履歴は終了時に消え、設定と要注意語はMacに残ります。

Mac版は録音と認識結果を一時ディレクトリに書き、通常の処理終了・キャンセル時に削除します。強制終了時には残ることがあります。

## 多言語認識

「録音中は他の音をミュート」は初期値オンです。録音中だけ再生音をミュートし、終了・キャンセル時に戻します。マイクの音量は変更しません。設定をオフにした場合はその選択を保存します。アプリの強制終了や、解除時に出力機器が切断されている場合はミュートが残ることがあります。

**Cohere Transcribe 2 Nanoだけで、言語の自動判別と文字起こしを行います。** 自動判別では最大30秒の区間ごとに音声から判断します。表示言語やキーボードの言語は使いません。

短い発話や長い録音で言語がぶれる場合は「話す言語」を指定すると、録音全体に適用されます。対応外の言語も、別の言語として文字起こしされることがあります。

## Windows版の使い方

1. メモ帳やチャットなど、文章を書きたい入力欄にカーソルを置きます。
2. **録音キー（標準は Copilot キー）** を押して話し、話し終わったらもう一度押します。標準の録音モードでは、押したまま話して離しても確定できます。入力前に取り消すには **Esc** を押します。
3. 認識した文章がカーソル位置に入ります。送信や確定は自分で行います。

録音中は赤いランプがゆっくり明滅し、白いマイクが台座の上で左右に揺れます。静かなときは小さく、声が入ると揺れが大きくなり、横の音波も明るくなります。録音を確定してから入力まで約 0.3 秒以上かかるときだけ、同じ位置にリングが回ります。Windows のアニメーションをオフにすると、録音中は静止したマイクとランプ、入力待ちは 3 点で表示します。

印は入力欄のすぐ上、余白がなければ下に出ます。長い文書ではカーソル行のそば、位置を取得できないときは画面下中央に出ます。印がクリックを遮ることはありません。

## キーと表示言語を変える

通知領域の KoeType アイコンから「設定」と「履歴」を開けます。「使い方」は設定内の3手順です。

- **録音キー：**「設定」→「録音キー」の一覧から選ぶか、「キーを押して指定…」を選び、使いたいキーを押します。既定に戻すには同じ一覧で「Copilot キー（既定）」を選びます。**F1〜F24** は単独でも使えます。文字・数字・Space には Ctrl・Alt・Win のどれかを組み合わせます。Esc で取り消せます。他のアプリと競合した場合は元のキーを保持します。
- **表示言語：** 地球儀の横で「システム設定に従う」（既定）または音声入力に対応する14言語から選べます。中国語の簡体字・繁体字はシステムの表示言語に合わせます。表示言語を変えても、話す言語は変わりません。
- **話す言語：** 設定の「話す言語」は「自動判別」が既定です。対応言語を指定することもできます。1回の録音で選択を固定し、設定変更は次の録音から使います。
- **自動起動：**「設定」→「サインイン時に自動起動」をオンにすると、次回からは通知領域で待機します。ウィンドウを閉じても、選んだ録音キーは使えます。

入力先が変わるなどして文章が入らなかったときは、「履歴」で見直してコピーできます。履歴は最大 20 件で、KoeType を終了すると消えます。マイクは Windows の「設定 → システム → サウンド」で選択した既定の入力を使います。

### 履歴から誤変換を直す

「要注意語」には、間違えやすい表記を1組として登録します。たとえば **橋・箸・端** を登録して「川の上のはしを渡り、店ではしを使ってそばを食べた」と話すと、同じ「はし」でも場所ごとに「橋」と「箸」を使い分けます。登録順に優先度はありません。

製品名は、カタカナの読みと使いたい英字表記を同じ組に登録します。たとえば **コーデックス・Codex** なら「Codexすごい。」「コーデックスというカタカナ語です。」のように文脈で使い分けます。小文字で入力したい場合は、英字の欄に `codex` と登録します。

長い日本語の文がひらがなだけで認識された場合は、端末内の辞書で単語の区切りを探し、漢字かな交じりの文に戻します。短い挨拶はそのまま入力します。

Windows・Macとも、端末内のAI（mmBERT-small）が文脈に合わせて表記を選びます。判断が僅差の語だけ、下線の下に候補が一列で並びます。第一候補なら **Enter**、変更するなら **← →** で選んで **Enter** を押します。候補を直接クリックしても決まります。

複数あるときは順番に選び、最後に文章全体が一度だけ入ります。**Esc** で入力を取り消すと、認識した文章が履歴に残ります。モデルの準備中や時間切れなどで結果が得られないときは、音声認識どおりに入力します。

**履歴を探す：** Windows版の設定または履歴で **Ctrl + F** を押し、探したい言葉を入力します。**↑ / ↓** で検索結果を選び、**Enter** で本文へ移動します。**Esc** で検索を閉じます。検索対象は起動中の直近20件です。

Windowsでは「履歴」→「要注意語」で行を選ぶと、表記ごとの入力欄が開きます。「＋ 表記を追加」で欄を増やし、「保存」でその組に反映します。別の組を作るには「＋ 新しい組」を選びます。

すでに別のアプリへ入力した文章を直したいときは、修正後の履歴をコピーしてください。履歴を消しても要注意語は残ります。不要になった登録は「要注意語」から削除できます。

認識結果は1文字ずつキーで打たず、確定した文章として一度に挿入します。Windowsの標準入力欄では選択範囲に直接挿入し、ブラウザなどでは一時的にクリップボードを使って貼り付けます。一時テキストはWindowsのクリップボード履歴・クラウド同期から除外し、貼り付け後は元の内容に戻します。途中で新たにコピーされた内容を上書きしません。元の内容を保全できない形式のときや入力先を確認できないときは自動入力を見送り、結果をKoeTypeに残します。

## Windows版の録音と認識

- マイクを使うのは録音中だけです。録音中の音声はユーザーの一時フォルダに置き、処理の終了・キャンセル時に削除します。認識結果はメモリ上にだけ保持します。
- 長い録音は最大30秒ずつ読み出し、CPUで認識します。確定したときに全体を順番どおりに入力します。月間の文字数や録音分数による制限はありません。利用可能なディスク容量など、PCの制約は受けます。
- 短い一言・固有名詞・強い訛りは判別を誤ることがあります。

### Windowsで保存されるもの

| 内容 | 保存先 |
| --- | --- |
| 設定 | `%APPDATA%\KoeType\desktop-settings.json` |
| 自分で登録した要注意語 | `%LOCALAPPDATA%\KoeType\dictionary.json` |
| 動作・エラーの記録 | `%LOCALAPPDATA%\KoeType\logs` |

入力先のアプリや、手動でコピーした内容の保存・同期には、それぞれのアプリやOSの設定が適用されます。アンインストールは自動起動をオフにしてから終了し、展開したフォルダを削除してください。設定や要注意語も消す場合のみ、上記の保存先にある該当ファイルを削除します。

## English quick start

[Download KoeType](README.md) and unzip the archive. Speech recognition runs locally without an account or API key.

- **Windows x64 (beta):** Run `KoeType.exe`. The default recording key is **Copilot**. If your keyboard lacks this key, open KoeType in the notification area and choose **Settings → Recording key**. Press **Esc** to cancel a recording.
- **Mac (Apple Silicon, macOS 14+, development build):** Move `KoeType.app` to Applications, open it, and allow Microphone and Accessibility access. The default shortcut is **Control + Option + Space**. This build is not notarized.

Place the cursor in a text field. Press the recording shortcut, speak, then press it again to insert the text. KoeType does not send your message. If the text does not reach its field, open **History** to copy it.

**Speech language** defaults to **Auto-detect**. Choose a language to use it for the entire recording. The display language is independent of the speech language.

Group frequently confused spellings in **Words to review**. The on-device model picks a spelling for each occurrence. Only close calls show a row of choices. Press **Enter** to accept the first suggestion, use the arrow keys then **Enter**, or click a spelling. KoeType inserts the whole sentence once, after the last choice. **Esc** cancels insertion and keeps the transcription in **History**. If the model is unavailable or times out, KoeType uses the original transcription.

The Windows beta is unsigned. On an M1 Mac we tested audio files, settings and spelling selection, but not live microphone input through to insertion in another app.

## ソースと再ビルド

表記モデルの初回作成には Python 3.12 と `python -m pip install onnx==1.21.0 numpy==2.5.5` が必要です。アプリの利用時には不要です。

### Windows

Windows x64、[.NET 10 SDK（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)、[Visual C++ x64 ランタイム](https://aka.ms/vs/17/release/vc_redist.x64.exe)を用意してください。リポジトリ直下のPowerShellで次を実行します。

```powershell
.\build.ps1
.\app\KoeType.exe
```

通常のビルド先は `app` です。モデルと推論ライブラリは不足時に固定版の配布元から取得し、SHA-256 を照合します。通常ビルドの実行には.NET 10 Desktop Runtimeが必要です。配布用には `.\build.ps1 -Package` を実行します。別の空の作業フォルダで.NETを同梱し、リポジトリ直下に `KoeType-Windows-x64.zip` と `.zip.sha256` を生成します。ファイル名に版番号を付けるには `.\build.ps1 -Package -Versioned` を使います。

| 用途 | 使用しているもの |
| --- | --- |
| 音声認識モデル | [Cohere Transcribe 2.0 Nano](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano)（Cohere / Cohere Labs、Apache-2.0）。[handy-computer の Q8_0 GGUF 変換版](https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf)を使用 |
| 表記の選択 | [mmBERT-small](https://huggingface.co/jhu-clsp/mmBERT-small)（JHU-CLSP、MIT）のINT8版 |
| ひらがなからの復元 | [Mozcのオープンソース辞書](https://github.com/google/mozc/tree/2b9916deb8204f121a91e6ddad7bf88f0567d706/src/data/dictionary_oss)を加工して使用 |
| ローカル推論 | [transcribe.cpp v0.6.0](https://github.com/handy-computer/transcribe.cpp/releases/tag/v0.6.0)・[ONNX Runtime](https://github.com/microsoft/onnxruntime) |
| マイク入力 | [NAudio](https://github.com/naudio/NAudio)（Mark Heath ほか、MIT）、Windows WASAPI 共有モード |

モデルの発表日・変換元・再配布条件は [THIRD_PARTY.md](THIRD_PARTY.md) を参照してください。Windows版の第三者ライセンスは `KoeType.exe` と同じ階層の `licenses` および `native\licenses` にあります。

通常ビルド後、`dotnet run -c Release --project tests/spelling -- app/models` で表記の自動選択を試験できます。Windowsでは `dotnet run -c Release --project tests/direct-input -- app/models` で専用のテストウィンドウを前面に出し、実際に入力します。ほかのテストは `dotnet run -c Release --project tests/recording-mute` で実行できます。`history-model`、`history-wheel`、`words-review` も同じ形式です。実音声の試験にはPowerShell 7.6以降で `.\tests\multilingual-dictation.ps1 -SamplesDirectory <transcribe.cpp v0.6.0のsamplesディレクトリ>` を使用します。

### Mac

Apple SiliconのMacにXcode Command Line Tools、.NET 10 SDK、Python 3を用意し、リポジトリ直下から `bash mac/build.sh --adhoc` を実行します。同名のZIPがあるとビルドは止まります。

設定画面とネイティブ処理の結合試験は `bash mac/tests/check.sh`、配布版の表記選択を含める場合は `KOETYPE_TEST_APP="/Applications/KoeType.app" bash mac/tests/check.sh` を実行します。

Mac配布版のビルドでは、`KOETYPE_SIGN_IDENTITY` にキーチェーン内の既存の Developer ID Application 署名IDを指定します。更新ごとに同じ開発チーム・バンドルIDを使い、`/Applications/KoeType.app` を更新してください。開発用の `bash mac/build.sh --adhoc` は別名のZIPになり、更新前のアクセシビリティ許可の引き継ぎには使えません。既存のアドホック版から署名版へ初めて移るときは、再許可が必要になる場合があります。
