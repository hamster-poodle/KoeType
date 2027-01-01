# KoeType 使い方ガイド

[Windows](#windows版を使うx64) · [Mac](#mac版apple-siliconmacos-14以降) · [録音キーと表示言語](#キーと表示言語を変える) · [誤変換の修正](#履歴から誤変換を直す) · [ビルド](#ソースと再ビルド) · [English](#english-quick-start)

KoeTypeは、話した言葉を翻訳せず、その言語のまま入力します。音声認識にはログインもAPIキーもネット接続も必要ありません。

対応言語：日本語、英語、中国語、韓国語、アラビア語、ドイツ語、ギリシャ語、スペイン語、フランス語、イタリア語、オランダ語、ポーランド語、ポルトガル語、ベトナム語。

本体と表記選択モデルはMIT、音声認識モデルはApache-2.0です。[ライセンスと配布元](THIRD_PARTY.md)

## Windows版を使う（x64）

1. [ダウンロード](README.md)でWindows版を選び、ZIPを「すべて展開」でフォルダごと展開します。
2. 展開した `KoeType`（同梱版は `HamType-KoeType`）フォルダの `KoeType.exe` を起動します。モデルと.NET 10は同梱済みです。`VCRUNTIME140` や `MSVCP140` が見つからない場合は、Microsoftの [Visual C++ x64 ランタイム](https://aka.ms/vs/17/release/vc_redist.x64.exe) をインストールしてください。
3. メモ帳の入力欄で **Copilotキー** を押し、話したあとでもう一度押すと、文が入力されます。Copilotキーがない場合は **設定 → 録音キー** で別のキーを選べます。

マイクの利用が拒否されたときは、Windowsの「設定 → プライバシーとセキュリティ → マイク」で、デスクトップアプリのマイクアクセスをオンにしてください。Windows版1.0.1 Beta 1以降はこの画面が自動で開きます。許可したらもう一度録音キーを押してください。

管理者として実行中のアプリなどに権限の違いで入力できなかった場合、1.0.1 Beta 1以降は画面右下に理由と「最後の結果をコピー」が表示されます。コピーしてから入力欄で **Ctrl＋V** を押してください。表示が消えた後も「履歴」からコピーできます。

終了は通知領域のKoeTypeアイコンから行います。ウィンドウを閉じるだけでは常駐します。

配布版は未署名です。PowerShellで `Get-FileHash .\KoeType-1.0.1-beta.21-Windows-x64.zip -Algorithm SHA256` を実行し、[配布ページ](https://github.com/hamster-poodle/KoeType/releases/tag/v1.0.1-beta.21)の同名の `.sha256` と比較してください。セット版のファイル名は `HamType-KoeType-Windows-x64.zip` です。

### 更新通知

Windows版は新版が出ると、Windowsの通知からGitHubの配布ページを開けます。通知を見逃したときは、通知領域のKoeTypeを右クリックし、**更新 → 配布ページを開く** を選びます。セット版では、どちらかのアプリが新しくなるとセット版のあるページを案内します。

**更新 → 更新を確認** で今すぐ確認できます。**更新を自動で確認** は初期設定でオンです。利用中は1日1回、GitHubから[公開版の情報](https://raw.githubusercontent.com/hamster-poodle/KoeType/main/windows-updates.json)を取得します。接続できないときは1時間以上空けて再確認します。音声・認識結果・辞書は送りません。自動でダウンロードやインストールをしたり、KoeTypeを終了したりすることはありません。

**更新する場合：** 残したい履歴は先にコピーし、KoeTypeを終了します。新版は空のフォルダに展開してください。自動起動を設定していて保存場所を変えた場合は、新版から自動起動を設定し直してください。

## Mac版（Apple Silicon・macOS 14以降）

1. Mac開発版をお持ちの方は、ZIPを展開して `KoeType.app` を「アプリケーション」に移して起動します。今回の配布はWindows版のみです。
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
2. **録音キー（標準は Copilot キー）** を押して話します。
3. 話し終わったら **録音キー** をもう一度押します。文が入力欄に表示されたら、そのまま続きを打つか、次の録音を始められます。Enterは不要です。

**途中で別の場所をクリックしたとき：** 対応する入力欄では、録音を始めたときのカーソル位置や選択範囲を記憶します。録音中や音声認識中に別のアプリや入力欄に移っても、元の欄に戻ってその位置に入力します。文字を選択していた場合は、その部分を話した文で置き換えます。

元の入力位置を確認できない場合や、入力時に元の欄の文章が録音開始時と異なる場合は、自動入力せずに認識結果を「履歴」に残します。画面右下の「最後の結果をコピー」か「履歴」からコピーし、入力したい場所に **Ctrl＋V** で貼り付けてください。履歴は最大20件で、KoeTypeを終了すると消えます。

文章の変更を確認するため、KoeTypeは対応する入力欄のテキストを端末内で読み取り、照合用の値を一時的に作ります。欄にあった文章は保存せず、外部にも送りません。

録音や認識の途中で取り消すには **Esc** を押します。入力後に表記を直すには、続けて入力する前に **← →** または **Space** を押します。

録音中は赤いランプがゆっくり明滅し、白いマイクが台座の上で左右に揺れます。静かなときは小さく、声が入ると揺れが大きくなり、横の音波も明るくなります。録音を確定してから入力まで約 0.3 秒以上かかるときだけ、同じ位置にリングが回ります。Windows のアニメーションをオフにすると、録音中は静止したマイクとランプ、入力待ちは 3 点で表示します。

印は入力欄のすぐ上、余白がなければ下に出ます。長い文書ではカーソル行のそば、位置を取得できないときは画面下中央に出ます。印がクリックを遮ることはありません。

**数字・日付の括弧や区切り（Windows）：** 自動判別・日本語指定で使えます。単に「よんてんご」と話した場合は括弧を付けません。

- **括弧を付ける**
  - 「かっこ よんてんご」／「まるかっこ よんてんご」→ `（4.5）`
  - 「かぎかっこ よんてんご」→ `「4.5」`
  - 「にじゅうかぎかっこ よんてんご」→ `『4.5』`
  - 「すみつきかっこ よんてんご」→ `【4.5】`
  - 「評価は かっこ よんてんご です」のような文中では数字だけに括弧が付きます
- **区切りを入れる**
  - 「いち コンマ にさんよん」→ `1,234`
  - 「にせんにじゅうろく スラッシュ じゅうに スラッシュ にじゅうなな」→ `2026/12/27`

単独の数字・日付を発話した直後（再変換が使える欄で次の入力前）に **Space** を押しても切り替えられます。**Esc** で元に戻せ、**Enter** で確定できます。

- `4.5` → `（4.5）` → `「4.5」` → `『4.5』` → `【4.5】`
- `1234` → `1,234`
- `2026年12月27日` → `2026/12/27`
- 半角1桁の数字だけ（例：`3`・`3。`）→ ひらがな → カタカナ → 従来の括弧の順（かなにしたときは句点を残します）

「かっこ よんてんご」は自動判別・日本語指定とも4種類の合成音声で確認済みです（実マイクは未検証）。別の数字などでは誤認識で括弧が付かないことがあるため、そのときは「まるかっこ」と言い直してみてください。

## キーと表示言語を変える

通知領域の KoeType アイコンから「設定」と「履歴」を開けます。「使い方」は設定内の3手順です。

- **録音キー：**「設定」→「録音キー」の一覧から選ぶか、「キーを押して指定…」を選び、使いたいキーを押します。既定に戻すには同じ一覧で「Copilot キー（既定）」を選びます。**F1〜F24** は単独でも使えます。文字・数字・Space には Ctrl・Alt・Win のどれかを組み合わせます。Esc で取り消せます。他のアプリと競合した場合は元のキーを保持します。
- **表示言語：** 地球儀の横で「システム設定に従う」（既定）または表示したい言語を選べます。表示言語を変えても、話す言語は変わりません。
- **話す言語：** 設定の「話す言語」は「自動判別」が既定です。対応言語を指定することもできます。1回の録音で選択を固定し、設定変更は次の録音から使います。
- **自動起動：**「設定」→「サインイン時に自動起動」をオンにすると、次回からは通知領域で待機します。ウィンドウを閉じても、選んだ録音キーは使えます。

マイクは Windows の「設定 → システム → サウンド」で選択した既定の入力を使います。

### 日本語の同音語を自動で選ぶ

Windows版で「話す言語」が **自動判別** または **日本語** のときは、要注意語に登録していない言葉も、入力前にHamTypeと同じAIがWindowsの変換候補から選びます。たとえば「しんどモデルとじしんのしんどです」と話すと、同じ「しんど」でも「**深度**モデルと地震の**震度**です」と使い分けます。

候補を比べるのは、認識した読みが同じときです。「しんど」が「進路（しんろ）」と聞き取られた場合などは、履歴から修正できます。自動変換の結果は要注意語に追加されません。

要注意語は単語の区切りに合わせて使います。たとえば「際」と「才」を登録していても、「実際には」の「実際」や「才能」は一語として扱います。「天賦の才」では「天賦」と「才」をそれぞれ選べます。

「天武の才」と認識された場合は、「天武」の候補から「天賦」を選べます。この変更で「天武」と「天賦」が同じ読みとして登録されることはありません。

### 声で入力した文の変換を選ぶ（Windows）

入力直後に **←** で最後の語、**→** で最初の語の候補が開きます。HamTypeと同じ操作で、選んだ表記がその場で入力欄に反映されます。カーソルを移すか次の入力を始めると、再変換は終了します。

候補は縦に並び、選択中の行に現在の位置と候補数が表示されます。読みのある語は1行目が**ひらがな**、2行目が**カタカナ**です。「橋」を **←** で開くと、上から「はし」「ハシ」「橋」…と並びます。**↑** 1回で「ハシ」、もう1回で「はし」を選べます。

| キー | 操作 |
| --- | --- |
| **← / →** | 候補を開き、前の語／次の語へ移る |
| **Shift + ← / Shift + →** | 選択範囲を左／右へ広げる（逆方向で縮小） |
| **Space / ↓** | 次の候補に変える |
| **Shift + Space / ↑** | 前の候補に戻す |
| **続きの文字を打つ** | 表記を確定し、続きを入力する |
| **Enter** | 再変換を確定して終える |
| **Esc** | 再変換を取り消し、最初に入力した表記に戻す |

たとえば「橋と橋。」なら、**←** で後ろの「橋」を選び、**↓** で「箸」に変えます。候補の行をクリックしても選べます。ほかの語に移っても、選んだ表記は残ります。

**分かれた語をまとめて再変換する：** 再変換できる欄で音声入力直後に、**← / →** で語を選び、**Shift + →** で次の助詞や単独数字も範囲の端に含められます（左側へ広げるなら **Shift + ←**、逆方向で縮小）。**Shift + →** は先頭からも開始できます。たとえば「角2」「角に」「核に」と入力されたときは、「角」や「核」を選んで **Shift + →** でまとめ、**Space** で「角煮」、**Enter** で確定できます。範囲を広げる操作だけでは表記は変わりません。

**独立した1桁の数字をかなに直す：** 日本語の文頭や文中で独立した1桁の半角・全角数字も、**← / →** で単独選択できます。文頭なら **→** を1回、**Space** を1回、**Enter** で確定できます（例：「3から始まる」→「さんから始まる」）。選んだ状態で **↑** を1回押すとカタカナ、もう1回押すとひらがなになります。文字数が変わっても他の部分は変わりません。自動置換や、単独数字の修正の自動学習は行いません。複数桁・小数・日付・URLは個々の桁に分かれません。

最初に **↑ / ↓** または **Shift + Space / Space** を押すと、変換できる語が複数なら先頭の語の一覧を開きます。1語だけなら、そのまま前／次の候補に変わります。**← / →** は語の移動専用で、1語のときも表記は変わりません。

続きを打つか **Enter** で確定すると、手で変えた語の読みと変更前後の表記がHamTypeと共通の「要注意語」に登録されます。途中で見た候補や元に戻した変更、まとめて変換した部分、単独の1桁数字の修正は自動登録されません。

再変換は、入力した文とカーソル位置をWindowsから確認できる欄で使えます。確認できない欄では、入力した文をそのまま残します。候補がないときや再変換が終了したあと、EnterやSpaceは入力先のアプリで通常どおり動作します。

### 履歴から誤変換を直す

方言や専門用語、固有名詞などは、**履歴** で直したい部分を選び、**選択した語句を修正** → 正しい表記を入力 → **変換候補に登録** と進みます。元の表記と新しい表記が「要注意語」の1組になり、次から文脈で選びます。登録順に優先度はありません。

製品名は、カタカナの読みと使いたい英字表記を同じ組に登録します。Windows版には **コーデックス・codex** が初めから入っています。「codexすごい。」「コーデックスというカタカナ語です。」のように文脈で使い分けます。大文字で始める場合は、英字の欄を `Codex` に変更します。

同じWindowsユーザーで使うHamTypeと要注意語を共有します。HamTypeで「青井」を「葵」に選び直して確定すると、読み「あおい」と両方の表記が自動登録され、次の音声入力からも候補になります。読みを決まった表記に固定するには、HamTypeの **要注意語** で読みと表記を1つずつ登録します。**今回だけ** の修正や履歴は共有しません。

長い日本語の文がひらがなだけで認識された場合は、端末内の辞書で単語の区切りを探し、漢字かな交じりの文に戻します。短い挨拶はそのまま入力します。

Windowsでは候補をクリックしても表記を変更できます。Macでは **← →** で候補を選び、**Enter** で順に決めます。Windowsの候補の判定が間に合わないときも、先に選べた要注意語は反映します。

**履歴を探す：** Windows版の設定または履歴で **Ctrl + F** を押し、探したい言葉を入力します。**↑ / ↓** で検索結果を選び、**Enter** で本文へ移動します。**Esc** で検索を閉じます。検索対象は起動中の直近20件です。

Windowsでは「履歴」→「要注意語」で行を選ぶと、表記ごとの入力欄が開きます。「＋ 表記を追加」で欄を増やし、「保存」でその組に反映します。別の組を作るには「＋ 新しい組」を選びます。

すでに別のアプリへ入力した文章を直したいときは、修正後の履歴をコピーしてください。履歴を消しても要注意語は残ります。不要になった登録は「要注意語」から削除できます。

確定した文章は、入力先に合わせてまとめて挿入します。Windowsの標準入力欄では選択範囲に直接挿入します。OpenCodeの文章入力欄を識別できたときは、クリップボードを使わずに音声入力・再変換の文章をまとめて渡します（入力側では複数の文字入力として受け取ることがあります）。ブラウザなどでは一時的にクリップボードを使って一括で貼り付けます。一時テキストはWindowsのクリップボード履歴・クラウド同期から除外し、貼り付け後は元の内容に戻します。途中で新たにコピーされた内容を上書きしません。元のクリップボードを復元できないときや入力先を確認できないときは貼り付けず、自動で再送もしません。結果はKoeTypeに残ります。

## Windows版の録音と認識

- 起動時にバックグラウンドで音声認識モデルを読み込み、約500 MiBのメモリに保持します。準備中も録音できます。読み込みが終わる前に録音を止めた場合は、準備が済んでから文字にします。
- マイクを使うのは録音中だけです。録音中の音声はユーザーの一時フォルダに置き、処理の終了・キャンセル時に削除します。認識結果はメモリ上にだけ保持します。
- 長い録音は最大30秒ずつ読み出し、CPUで認識します。確定したときに全体を順番どおりに入力します。月間の文字数や録音分数による制限はありません。利用可能なディスク容量など、PCの制約は受けます。
- 短い一言・固有名詞・強い訛りは判別を誤ることがあります。

### Windowsで保存されるもの

| 内容 | 保存先 |
| --- | --- |
| 設定 | `%APPDATA%\KoeType\desktop-settings.json` |
| HamTypeと共通の要注意語 | `%LOCALAPPDATA%\Hamster\Spelling.json` |
| 更新確認の設定・公開版の情報・通知済みの版 | `%LOCALAPPDATA%\Hamster\Updates` |
| 動作・エラーの記録 | `%LOCALAPPDATA%\KoeType\logs` |

初回保存時に旧版の `KoeType\dictionary.json` と `HamType\words.json` の登録もまとめます。共通辞書から削除した組はHamTypeでも使えなくなります。アンインストールは自動起動をオフにしてから終了し、展開したフォルダを削除してください。

## English quick start

[Download KoeType](README.md) and unzip the archive. Speech recognition runs locally without an account or API key.

- **Windows x64 (beta):** Run `KoeType.exe`. The default recording key is **Copilot**. If your keyboard lacks this key, open KoeType in the notification area and choose **Settings → Recording key**. Press **Esc** to cancel a recording.
- **Mac (Apple Silicon, macOS 14+, development build):** Move `KoeType.app` to Applications, open it, and allow Microphone and Accessibility access. The default shortcut is **Control + Option + Space**. This build is not notarized.

On Windows, right-click the tray icon and choose **Updates** to check now, reopen an available release or turn off daily checks. Only public version information is fetched from GitHub. No audio, text or dictionary is sent. Installation is manual.

Place the cursor in a text field. Press the recording shortcut, speak, then press it again. On Windows, you can keep typing or start another recording without pressing Enter. KoeType does not send your message.

In supported Windows text fields, KoeType remembers the cursor position or selection when recording starts. If you switch apps or fields during recording or transcription, KoeType returns to the original field and inserts the text there, replacing any text you had selected. If KoeType cannot verify the original position or the text in the field has changed since recording started, it skips insertion and keeps the transcript in **History** for you to copy.

To check for changes, KoeType reads the text in supported fields on your device and generates a temporary value for comparison. It does not save the original text or send it off your device.

**Speech language** defaults to **Auto-detect**. Choose a language to use it for the entire recording. The display language is independent of the speech language.

On Windows, **Auto-detect** and **Japanese** use the same local model and Japanese dictionary as HamType to resolve common homophones before insertion. No registration is needed. The apps share **Words to review** for names, dialect and technical terms.

On Windows (Auto-detect and Japanese modes), saying just `よんてんご` leaves it without brackets. Spoken markers add brackets or separators:

- `かっこ よんてんご` / `まるかっこ よんてんご` → `（4.5）` (in `評価は かっこ よんてんご です`, only the number is bracketed)
- `かぎかっこ よんてんご` → `「4.5」`
- `にじゅうかぎかっこ よんてんご` → `『4.5』`
- `すみつきかっこ よんてんご` → `【4.5】`
- `いち コンマ にさんよん` → `1,234`
- `にせんにじゅうろく スラッシュ じゅうに スラッシュ にじゅうなな` → `2026/12/27`

For standalone numbers or dates in fields that support re-conversion, press **Space** right after dictation (before typing again) to cycle `4.5` → `（4.5）` → `「4.5」` → `『4.5』` → `【4.5】`, or convert `1234` → `1,234` and `2026年12月27日` → `2026/12/27`. For a single half-width digit alone (such as `3` or `3。`), **Space** cycles hiragana → katakana → the existing brackets in order, keeping the trailing `。` when converted to kana. Press **Esc** to restore or **Enter** to confirm.

`かっこ よんてんご` was verified with four synthesized voices in both Auto-detect and Japanese modes; live microphone input is untested. Misrecognition with other numbers may omit brackets, in which case rephrasing with `まるかっこ` can help.

On Windows, press **←** to start with the last word or **→** to start with the first. These keys only move between words. Click a row in the vertical list, or use **Space / ↓** for the next spelling and **Shift + Space / ↑** for the previous one. If the list is closed, these candidate keys open it at the first word. With only one word they change its spelling immediately.

Right after dictation in fields that support re-conversion, use **Shift + →** (including from the beginning with nothing selected) to expand the range right and include a following particle or standalone digit at the edge, or **Shift + ←** to expand left; press the opposite direction to shrink it. Expanding alone does not change the spelling. For example, for `角2`, `角に`, or `核に`, select `角` or `核`, press **Shift + →** to include the next part, press **Space** for `角煮`, and press **Enter** to confirm.

Standalone single half-width or full-width digits at the start or middle of a Japanese sentence can also be selected individually with **← / →**. At the start of a sentence, press **→** once, **Space** once, and **Enter** to confirm (for example, `3から始まる` → `さんから始まる`). Once selected, press **↑** once for katakana, or **↑** again for hiragana. The rest of the text stays unchanged even when the character count changes. KoeType does not replace these digits automatically or learn standalone single-digit edits in **Words to review**. Multi-digit numbers, decimals, dates, and URLs are not split into individual digits.

Keep typing or press **Enter** to accept changes and save them in the shared **Words to review**. Press **Esc** to restore the initial spelling. Manually combined ranges and standalone single-digit edits are not automatically added to **Words to review**. Corrections are available only while KoeType can verify the inserted text and caret position. On Mac, use **← / →** and **Enter** to resolve each close call in turn.

The Windows beta is unsigned. On an M1 Mac we tested audio files, settings and spelling selection, but not live microphone input through to insertion in another app.

## ソースと再ビルド

表記モデルの初回作成には Python 3.12 と `python -m pip install onnx==1.21.0 numpy==2.5.5` が必要です。アプリの利用時には不要です。HamTypeと共通のモデル、辞書、表記判定のソースは [spelling](spelling/README.md) にあります。

### Windows

Windows x64、[.NET 10 SDK（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)、[Visual C++ x64 ランタイム](https://aka.ms/vs/17/release/vc_redist.x64.exe)を用意してください。リポジトリ直下のPowerShellで次を実行します。

```powershell
.\build.ps1
.\app\KoeType.exe
```

通常のビルド先は `app` です。モデルと推論ライブラリは不足時に固定版の配布元から取得し、SHA-256 を照合します。通常ビルドの実行には.NET 10 Desktop Runtimeが必要です。配布用には `.\build.ps1 -Package` を実行します。別の空の作業フォルダで.NETを同梱し、リポジトリ直下に `KoeType-Windows-x64.zip` と `.zip.sha256` を生成します。ファイル名に版番号を付けるには `.\build.ps1 -Package -Versioned` を使います。

Windows版の公開時は `windows-updates.json` に両アプリの版と、セット版を置くリポジトリ名（`Bundle`）を指定します。`dotnet run --project tests/updates` で更新判定を確認できます。単体版とセット版のZIP・SHA-256をリリースに公開し、リンクを確認してから `main` に版情報を反映します。

| 用途 | 使用しているもの |
| --- | --- |
| 音声認識モデル | [Cohere Transcribe 2.0 Nano](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano)（Cohere / Cohere Labs、Apache-2.0）。[handy-computer の Q8_0 GGUF 変換版](https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf)を使用 |
| 表記の選択 | [mmBERT-small](https://huggingface.co/jhu-clsp/mmBERT-small)（JHU-CLSP、MIT）のINT8版 |
| ひらがなからの復元 | [Mozcのオープンソース辞書](https://github.com/google/mozc/tree/2b9916deb8204f121a91e6ddad7bf88f0567d706/src/data/dictionary_oss)を加工して使用 |
| ローカル推論 | [transcribe.cpp v0.6.0](https://github.com/handy-computer/transcribe.cpp/releases/tag/v0.6.0)・[ONNX Runtime](https://github.com/microsoft/onnxruntime) |
| マイク入力 | [NAudio](https://github.com/naudio/NAudio)（Mark Heath ほか、MIT）、Windows WASAPI 共有モード |

モデルの発表日・変換元・再配布条件は [THIRD_PARTY.md](THIRD_PARTY.md) を参照してください。Windows版の第三者ライセンスは `KoeType.exe` と同じ階層の `licenses` および `native\licenses` にあります。

通常ビルド後、`dotnet run -c Release --project tests/spelling -- app/models` で表記の自動選択を試験できます。Windowsでは `dotnet run -c Release --project tests/direct-input -- app/models` で標準の入力欄を、`dotnet run -c Release --project tests/web-input` でWebView2の入力欄を試験できます。専用のウィンドウを前面に出して入力するので、1つずつ実行してください。ほかのテストは `dotnet run -c Release --project tests/recording-mute` で実行できます。`history-model`、`history-wheel`、`words-review` も同じ形式です。実音声の試験にはPowerShell 7.6以降で `.\tests\multilingual-dictation.ps1 -SamplesDirectory <transcribe.cpp v0.6.0のsamplesディレクトリ>` を使用します。

### Mac

Apple SiliconのMacにXcode Command Line Tools、.NET 10 SDK、Python 3を用意し、リポジトリ直下から `bash mac/build.sh --adhoc` を実行します。同名のZIPがあるとビルドは止まります。

設定画面とネイティブ処理の結合試験は `bash mac/tests/check.sh`、配布版の表記選択を含める場合は `KOETYPE_TEST_APP="/Applications/KoeType.app" bash mac/tests/check.sh` を実行します。

Mac配布版のビルドでは、`KOETYPE_SIGN_IDENTITY` にキーチェーン内の既存の Developer ID Application 署名IDを指定します。更新ごとに同じ開発チーム・バンドルIDを使い、`/Applications/KoeType.app` を更新してください。開発用の `bash mac/build.sh --adhoc` は別名のZIPになり、更新前のアクセシビリティ許可の引き継ぎには使えません。既存のアドホック版から署名版へ初めて移るときは、再許可が必要になる場合があります。
