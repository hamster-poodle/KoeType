# KoeType — モデルと第三者ライセンス

2026-12-12 確認。日付は公式記事の表記、Git履歴はUTC。ファイルの登録日と一般向けの発表日は区別しています。

## 音声認識

[Cohere Transcribe 2 Nano（モデルID: cohere-transcribe-2.0-nano）](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano) は、Cohereが **2026年12月7日** に [Transcribe 2と同時に発表](https://cohere.com/blog/transcribe-2)した4.5億パラメータのモデルです。KoeTypeでは14言語の文字起こしに使用します。

原版・変換版ともに Apache-2.0。handy-computer が原版をGGUFに変換し、Q8_0に量子化したものを使用します。[採用版](https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf/tree/e964315c3683c5c767418452ccce0819f455ac11)の[重みの登録](https://huggingface.co/handy-computer/cohere-transcribe-2.0-nano-gguf/commit/a0625fb453c724eef61906caf865bf8e298988b9)は11月29日で、公式発表より前です。一般公開日の根拠には使っていません。

## 話す言語の自動判別

[SpeechBrain lang-id-voxlingua107-ecapa](https://huggingface.co/speechbrain/lang-id-voxlingua107-ecapa) は、VoxLingua107で学習した言語識別モデルです。**2021年10月11日** に[重みが登録された記録](https://huggingface.co/speechbrain/lang-id-voxlingua107-ecapa/tree/52418a0ed9931f5922c6e682e60aa7c3eccbbfb4)があります。モデル単独の公式発表日は未確認です。データセットの論文発表日ではありません。

原版・変換版ともに Apache-2.0。handy-computer が原版 `0253049` をGGUFに変換し、Q8_0に量子化しています。[重みの登録は2026年10月8日](https://huggingface.co/handy-computer/lang-id-voxlingua107-ecapa-gguf/commit/76155ee6070b4a34039d00d294d392aea0c7c7b4)。[採用版のNOTICE](https://huggingface.co/handy-computer/lang-id-voxlingua107-ecapa-gguf/blob/e59f0f3847e77723b7d58447ef9456fa0c7e9436/NOTICE)には再学習・微調整をしていない旨も記載されています。

## 利用と再配布

両モデルは [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0) の下で商用利用・再配布が可能です。YouTubeで動作を紹介することと、モデルファイルを配ることは別です。モデルを含む配布物にはライセンス全文、関係する帰属表示とNOTICEを保持し、ファイルを変更した場合には変更を明記してください。KoeTypeは両変換版の重みをそのまま使用します。取得元とSHA-256はソースの `models.csv` に固定しています。

- [transcribe.cpp v0.6.0](https://github.com/handy-computer/transcribe.cpp/releases/tag/v0.6.0) とggmlはMIT。付属部品を含む表示は `native/licenses/` を参照してください。
- Windows: [NAudio](https://github.com/naudio/NAudio)（MIT）。Mac: 同梱する.NETランタイムのLICENSEとTHIRD-PARTY-NOTICESを保持してください。
- ソースの韓国語テスト音声は HappyMidnight 作、CC BY-SA 4.0。出典・変換内容は `tests/fixtures/README.md` にあります。アプリには同梱しません。

これらは第三者の成果物に対する条件です。KoeType本体のソースコードに対するライセンスではありません。
