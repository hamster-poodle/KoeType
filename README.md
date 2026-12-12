# KoeType — PC内で動く多言語音声入力

KoeTypeは、話した言語をPC上で判別し、翻訳せずにその言語の文字で入力します。初回ビルドにはネット接続が必要です。音声認識にはログインもAPIキーもネット接続も必要ありません。

**Windows x64：** [ビルド手順](#ソースと再ビルド)に従って `app\KoeType.exe` を作成し、起動してください。モデルや実行ファイルはGitリポジトリには含まれません。

## Mac版（Apple Silicon・macOS 14以降）

1. **開発版・実機入力未検証。** Xcode Command Line Tools、.NET 8 SDK、Python 3を用意し、リポジトリ直下から `bash mac/build.sh --adhoc` を実行します。生成した開発用ZIPを展開し、`KoeType.app` を「アプリケーション」に移して起動します。アドホック署名で、Appleの公証は未取得です。
2. 0.2.1以降は初回起動時に、未選択のマイク権限を要求し、続いて文字入力用のアクセシビリティ許可を案内します。許可済みなら表示されません。後から変更する場合は「システム設定 → プライバシーとセキュリティ」の「マイク」「アクセシビリティ」でKoeTypeを選びます。
3. テキストエディットなどの入力欄で **Control＋Option＋Space** を押して話し、もう一度押して確定します。「取り消す」はメニューにあります。入力欄が変わった場合や挿入に対応しないアプリでは「履歴からコピー」を使えます。

**設定：** メニューバーの「KoeType」→「設定…」で録音キーを押して指定できます。録音モード（短押しで切替／長押しで離して確定）、話す言語（自動判別＋Cohere Transcribe 2.0 Nanoの14言語）、表示言語、録音中のミュート、ログイン時の自動起動もここで変更します。ミュートは既定の出力機器が対応するときに有効です。システムがログイン項目の承認を要求した場合は、macOSの設定を開きます。0.3からWhisperを同梱していません。

「履歴…」は直近20件を表示します。結果をコピーするほか、間違った部分を選んで今回だけ修正したり、「変換候補に登録」で要注意語として残したりできます。認識結果に要注意語が含まれるときだけ、入力前に「確定前の入力」が開きます。各箇所は認識したままの表記が選ばれています。**Space** で選択中の箇所を候補に切り替え、**←/→** で箇所を移り、**Enter** で入力します。Escまたはウィンドウを閉じると入力せず、認識したままの文を履歴に残します。要注意語が含まれない結果は、そのまま入力します。「要注意語…」から登録語句を管理できます。履歴は終了時に消え、設定と要注意語はMacに残ります。

Mac版は録音と認識結果を一時ディレクトリに書き、通常の処理終了・キャンセル時に削除します。強制終了時には残ることがあります。設定画面とネイティブ処理の結合試験は `bash mac/tests/check.sh`、画面単体は `node preview/mac/ui.test.mjs`（PlaywrightとChromiumが必要）。同名のZIPがあるとビルドは止まります。

## 多言語認識

「録音中は他の音をミュート」は初期値オンです。録音中だけ再生音をミュートし、終了・キャンセル時に戻します。マイクの音量は変更しません。設定をオフにした場合はその選択を保存します。アプリの強制終了や、解除時に出力機器が切断されている場合はミュートが残ることがあります。

**1回の録音を1言語**として扱います。自動判別では最初の有声窓（最大30秒）から言語を判定し、残りの窓にも維持します。次の録音では再判定します。表示言語やWindowsの入力言語は判定に使いません。録音途中の異なる言語への切り替えは保証しません。

音声認識にはCohere Transcribe 2.0 Nanoを使います。「自動判別」にはVoxLingua107を使用します。短い発話で言語を取り違えるときは「話す言語」を指定してください。

## 使い方

1. メモ帳やチャットなど、文章を書きたい入力欄にカーソルを置きます。
2. **録音キー（標準は Copilot キー）** を押して話し、話し終わったらもう一度押します。標準の録音モードでは、押したまま話して離しても確定できます。入力前に取り消すには **Esc** を押します。
3. 認識した文章がカーソル位置に入ります。送信や確定は自分で行います。

録音中は赤いランプがゆっくり明滅し、白いマイクが台座の上で左右に揺れます。静かなときは小さく、声が入ると揺れが大きくなり、横の音波も明るくなります。録音を確定してから入力まで約 0.3 秒以上かかるときだけ、同じ位置にリングが回ります。Windows のアニメーションをオフにすると、録音中は静止したマイクとランプ、入力待ちは 3 点で表示します。

印は入力欄のすぐ上、余白がなければ下に出ます。長い文書ではカーソル行のそば、位置を取得できないときは画面下中央に出ます。印がクリックを遮ることはありません。

## キーと表示言語を変える

通知領域の KoeType アイコンから「設定」と「履歴」を開けます。「使い方」は設定内の3手順です。

- **録音キー：**「設定」→「録音キー」の一覧から選ぶか、「キーを押して指定…」を選び、使いたいキーを押します。既定に戻すには同じ一覧で「Copilot キー（既定）」を選びます。**F1〜F24** は単独でも使えます。文字・数字・Space には Ctrl・Alt・Win のどれかを組み合わせます。Esc で取り消せます。他のアプリと競合した場合は元のキーを保持します。
- **表示言語：** 画面上部の地球儀横の一覧で32種類の表示言語を選べます。初回の既定値は「システム設定に従う」（Windowsの表示言語）です。明示した選択は保存します。変わるのは画面とメニューの表示だけで、認識する言語には影響しません。
- **話す言語：** 設定の「話す言語」は「自動判別」が既定です。対応言語を指定することもできます。1回の録音で選択を固定し、設定変更は次の録音から使います。
- **自動起動：**「設定」→「サインイン時に自動起動」をオンにすると、次回からは通知領域で待機します。ウィンドウを閉じても、選んだ録音キーは使えます。

入力先が変わるなどして文章が入らなかったときは、「履歴」で見直してコピーできます。履歴は最大 20 件で、KoeType を終了すると消えます。マイクは Windows の「設定 → システム → サウンド」で選択した既定の入力を使います。

### 履歴から誤変換を直す

「要注意語」には、似た表記を1組として登録します。たとえば **吸収・給仕様・旧仕様** を同じ行に登録すると、どの表記を認識しても3つすべてから選べます。登録順に優先度はありません。以前の2語の登録も両方から候補が出ます。登録語を含まない文章はそのまま入力します。

要注意語が出たら、**Enter** で元の表記をそのまま採用できます。変える場合は **Space** で候補を切り替え、**Enter** で決定します。同じ言葉が2回あれば別々に選べます。最後の箇所を決めるまで入力先に文章は入りません。**Esc** で入力を取り消せます。

Windowsでは「履歴」→「要注意語」で行を選ぶと、表記ごとの入力欄が開きます。「＋ 表記を追加」で欄を増やし、「保存」でその組に反映します。別の組を作るには「＋ 新しい組」を選びます。

すでに別のアプリへ入力した文章を直したいときは、修正後の履歴をコピーしてください。履歴を消しても要注意語は残ります。不要になった登録は「要注意語」から削除できます。

認識結果は1文字ずつキーで打たず、確定した文章として一度に挿入します。Windowsの標準入力欄では選択範囲に直接挿入し、ブラウザなどでは一時的にクリップボードを使って貼り付けます。一時テキストはWindowsのクリップボード履歴・クラウド同期から除外し、貼り付け後は元の内容に戻します。途中で新たにコピーされた内容を上書きしません。元の内容を保全できない形式のときや入力先を確認できないときは自動入力を見送り、結果をKoeTypeに残します。

## 録音と認識

- マイクを使うのは録音中だけです。録音中の音声はユーザーの一時フォルダに置き、処理の終了・キャンセル時に削除します。認識結果はメモリ上にだけ保持します。
- 長い録音は最大30秒ずつ読み出し、同じ録音の言語を維持してCPUで認識します。確定したときに全体を順番どおりに入力します。月間の文字数や録音分数による制限はありません。利用可能なディスク容量など、PCの制約は受けます。
- 短い一言・固有名詞・強い訛りは判別を誤ることがあります。

## English quick start

Place the cursor in a text field. Tap **Copilot**, speak, then tap it again to insert the text. KoeType recognizes one spoken language per recording on your PC. Choose **Speech language** for a specific language, or keep **Auto-detect** to detect it anew for each recording. In the default mode, you can also hold the key while speaking and release it to finish. **Esc** cancels before insertion. KoeType does not send your message.

Click KoeType in the Windows notification area. In **Settings → Recording key**, choose a shortcut or select **Press a key to set…** and press your own. Select **Copilot key (default)** in the same list to switch back. If the text does not reach its field, open **History** to copy it. The globe offers 32 display locales; **System language** is the initial default and follows Windows. Display and speech language are independent.

## ソースと再ビルド

Windows x64、[.NET 8 SDK（x64）](https://dotnet.microsoft.com/download/dotnet/8.0)、[Visual C++ x64 ランタイム](https://aka.ms/vs/17/release/vc_redist.x64.exe)を用意してください。実行だけならSDKの代わりに.NET 8 Desktop Runtimeを使えます。リポジトリ直下のPowerShellで次を実行します。

```powershell
.\build.ps1
.\app\KoeType.exe
```

ビルド先は `app` です。モデルと推論ライブラリはこのフォルダ内に同梱し、不足時はビルドスクリプトが固定版の配布元から取得して SHA-256 を照合します。`app` を移動するときはフォルダごと移動してください。

| 用途 | 使用しているもの |
| --- | --- |
| 音声認識モデル | [Cohere Transcribe 2.0 Nano](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano)（Cohere / Cohere Labs、Apache-2.0）。[handy-computer の Q8_0 GGUF 変換版](https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf)を使用 |
| 音声からの言語判定 | [VoxLingua107 ECAPA](https://huggingface.co/speechbrain/lang-id-voxlingua107-ecapa)（Apache-2.0）、handy-computer Q8_0 GGUF |
| ローカル推論 | [transcribe.cpp v0.6.0](https://github.com/handy-computer/transcribe.cpp/releases/tag/v0.6.0) |
| マイク入力 | [NAudio](https://github.com/naudio/NAudio)（Mark Heath ほか、MIT）、Windows WASAPI 共有モード |

モデルの発表日・変換元・再配布条件は [THIRD_PARTY.md](THIRD_PARTY.md) を参照してください。Windows版の第三者ライセンスは `app\licenses` および `app\native\licenses` にあります。

Windowsのテストは `dotnet run -c Release --project tests/recording-mute` で実行できます。`history-model`、`history-wheel`、`words-review`、`candidate-picker` も同じ形式です。最後のテストは前面に出したテストウィンドウに実際に入力します。実音声の試験にはPowerShell 7.4以降で `.\tests\multilingual-dictation.ps1 -SamplesDirectory <transcribe.cpp v0.6.0のsamplesディレクトリ>` を使用します。

<!-- Mac signing and update continuity -->
Mac配布版のビルドでは、`KOETYPE_SIGN_IDENTITY` にキーチェーン内の既存の Developer ID Application 署名IDを指定します。更新ごとに同じ開発チーム・バンドルIDを使い、`/Applications/KoeType.app` を更新してください。開発用の `bash mac/build.sh --adhoc` は別名のZIPになり、更新前のアクセシビリティ許可の引き継ぎには使えません。既存のアドホック版から署名版へ初めて移るときは、再許可が必要になる場合があります。
