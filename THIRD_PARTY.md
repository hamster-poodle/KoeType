# KoeType — モデルと第三者ライセンス

2026-12-12 確認。日付は公式記事の表記、Git履歴はUTC。ファイルの登録日と一般向けの発表日は区別しています。

## 音声認識

[Cohere Transcribe 2 Nano（モデルID: cohere-transcribe-2.0-nano）](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano) は、Cohereが **2026年12月7日** に [Transcribe 2と同時に発表](https://cohere.com/blog/transcribe-2)した4.5億パラメータのモデルです。KoeTypeでは14言語の文字起こしに使用します。

原版・変換版ともに Apache-2.0。handy-computer が原版をGGUFに変換し、Q8_0に量子化したものを使用します。[採用版](https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf/tree/e964315c3683c5c767418452ccce0819f455ac11)の[重みの登録](https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf/commit/a0625fb453c724eef61906caf865bf8e298988b9)は11月29日で、公式発表より前です。一般公開日の根拠には使っていません。

言語の自動判別も同じモデルの[自動モード](https://github.com/handy-computer/transcribe.cpp/blob/v0.6.0/docs/models/cohere-v2.md)を使用します。

## 利用と再配布

モデルは [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0) の下で商用利用・再配布が可能です。モデルを含む配布物にはライセンス全文、関係する帰属表示とNOTICEを保持し、ファイルを変更した場合には変更を明記してください。KoeTypeは変換版の重みをそのまま使用します。取得元とSHA-256はソースの `models.csv` に固定しています。

- [transcribe.cpp v0.6.0](https://github.com/handy-computer/transcribe.cpp/releases/tag/v0.6.0) とggmlはMIT。付属部品を含む表示は `native/licenses/` を参照してください。
- Windows: [NAudio](https://github.com/naudio/NAudio)（MIT）。配布ZIPには [.NET 10](https://github.com/dotnet/runtime) と [Windows Desktop Runtime](https://github.com/dotnet/winforms) を同梱しています。Windows・Macともに同梱するランタイムのライセンスと第三者表示を保持してください。
- ソースの韓国語テスト音声は HappyMidnight 作、CC BY-SA 4.0。出典・変換内容は `tests/fixtures/README.md` にあります。アプリには同梱しません。

これらは第三者の成果物に対する条件です。KoeType本体のソースコードに対するライセンスではありません。
