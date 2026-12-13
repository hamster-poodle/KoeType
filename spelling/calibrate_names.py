"""Regenerate NameContext.g.cs from the shipped mmBERT model, never user data.

Run `python spelling/calibrate_names.py app/models` after changing the model or
these examples (numpy, onnxruntime 1.31.0, tokenizers 0.23.3). Not a build step.
"""
import hashlib
from pathlib import Path
import sys

import numpy as np
import onnxruntime as ort
from tokenizers import Tokenizer, pre_tokenizers
from prepare import tokenizer_json


# * is always masked. Teach contexts, not product names or a substitution table.
# The positive class is a registered Latin name, the negative a Japanese word
# or a reference to the pronunciation itself.
latin = """
*を起動する。 *を開いてみます。 *にログインします。 *で作業をする。 *の設定を変更した。
*を終了する。 *がフリーズした。 *を再起動しました。 *が動かない。 *に接続してください。
*のアプリを開きます。 *にアプリを入れる。 *のデスクトップ版を使います。 *で動くソフトを作りました。
*で開発してみよう。 このアプリは*に対応しています。 *の最新版をインストールします。
*をアップデートしました。 *を無料で使える。 *の利用料金を教えて。 *の機能が追加された。
*の新機能を紹介する。 *をダウンロードします。 *で動画を編集する。 *に動画を投稿します。
*で生配信します。 *で配信を見た。 *で検索してください。 *を検索してみた。
*でメッセージを送る。 *で友だちと話す。 *にログインできない。 *のアカウントを作る。
*の通知が来た。 *に写真をアップする。 *で投稿を確認した。 *の記事を読んだ。
*の公式ページにアクセスする。 *のリンクを貼っておくね。 *で通話する。 *でオンライン会議を開きます。
*で画面を共有する。 *で資料を作ります。 *でグラフを作りました。 *でファイルを開く。
*でメールを送る。 *で音声入力ができる。 *を使って文章を作成します。 *は日本語に対応しています。
*を英語に切り替えた。 *でゲームを遊ぶ。 *で音楽を再生する。 *でネット通販を利用した。
*で注文しました。 *で商品を探す。 *の新製品が発売された。 *が新しいスマホを発表した。
*が開発した。 次は*の製品です。 *の株を購入した。 *の決算発表です。 *の売上高が伸びた。
*の本社に行った。 *のロゴが変わった。 *のユーザーが増えている。 *のサポートに問い合わせた。
*のAIを使っています。 *に聞いてみよう。 *に生成してもらった。 *でプログラミングしています。
*にバグを直してもらう。 *でソースコードを管理する。 *を使ってテストを書いた。 *で実装してください。
*で書いたプログラムです。 *にコードを公開する。 *のリポジトリにあります。 *のエラーが出た。
*で実行します。 *にデプロイする。 *のAPIを使う。 *に指示を出す。 *で画像を作る。
*の使い方を説明します。 *についてお話しします。 *を紹介します。 *を使っています。 *を試してみる。
*が便利だった。 *はとても便利です。 *は速い。 *は本当に優秀です。 *かっこいい。 *最高！
*すばらしいですね。 *が面白い。 *いいね。 *便利。 *、すばらしい。 *強い。 やっぱり*だね。
この*が気に入っている。 今話題の*を試しました。 今回使うのは*です。 新しい*が登場しました。
今日は*を使ってみます。 初めて*を使った。 明日から*に切り替えます。 パソコンに*をインストールします。
このサイトは*で開いてください。 データを*に保存します。 開発環境は*です。 この機能は*で使えます。
プログラミング言語の*を勉強中です。 アプリの名前は*です。 サービス名は*です。
英語表記は*です。 英字で*と書いてください。 アルファベットで*と入力する。
英語では*と表記します。 英語のスペルは*です。 *という英字表記です。 *とアルファベットで書く。
*でサイトを表示した。 *で連絡が取れます。 *のコードを修正する。 *で文章を書いてもらう。
*で記事を書く。 *で日記を書いた。 *に投稿したよ。 *を使ってみて。 *から通知が届いた。
*は素晴らしい。 *は最高だった。 *ってすばらしいな。 *便利ですね。 *、最高だね。 *に感動した。
*おすすめです。 *が賢い。 *めっちゃいい。 *は便利だなあ。 *が大活躍です。
*を使ってね。 *を使いましょう。 *を使って下さい。 これから*を使います。 今日は*の日です。
*を利用してください。 *を試してください。 *を使ってみた。 *を使えますか。 *で開発する。
*はすばらしい。 *は凄いね。 *が最高だ。 *は本当に良い。 *凄く便利。 *はすばらしいですね。
*を使うと便利です。 *って賢い。 *すばらしい！ *って凄いよね。 *を使ったことはありますか。
*で作文を書いた。 *で連絡を取った。 *で記事を作成した。 *のソースを実行する。
英語で*と書く。 英字で*と書きます。 英語では*と書く。 ローマ字で*と表記する。
*で買い物する。 *の通販で買った。 *にアクセスする。 *の公式アプリです。
英語では*と書いてあります。 英語で*と書きます。 *という英語表記に直す。 *という英語の名前です。
*と英字で書きます。 *と英語で表記してください。 英語表記では*です。 *を英字で入力した。
*は凄いです。 *凄いね。 *って凄いな。 *が凄かった。 *は素晴らしいですね。 *は最高！
*を使ってみて下さい。 *を使ってみてくださいね。 *を活用してください。 *で文章を作った。
この*すごいね。 *はすごいですね。 *すごいなあ。 やっぱり*ってすごい！ *凄い！ *はすごかった。
*凄いですね。 *凄く良い。 *、すごいです。 *とても便利。 *は本当にすごい。 *すばらしい！
""".split()

katakana = """
カタカナで*と書く。 片仮名で*と書きます。 カタカナで「*」と入力した。 *とカタカナで表記する。
*というカタカナの言葉です。 *はカタカナです。 *と片仮名で書いてある。 カタカナ表記は*です。
カタカナの*を修正する。 カタカナで書くと*になります。 日本語では*と書きます。 *という外来語です。
*と発音します。 *と読みます。 *という読み方です。 *の長音を省く。 *は何文字ですか。
*の意味を辞書で調べる。 *と日本語で入力します。 *は昔の言葉です。 *の語源について調べた。
古代の*が発見された。 古い*が展示されている。 *は古代の文書です。 中世の*を調べる。
*の歴史を学ぶ。 *は川の名前です。 *川を渡る。 *の流域に住む。 南米の*を旅する。
*の熱帯雨林を守る。 *で野生動物を見る。 *は世界最大の川です。 *の森へ行った。
*島を旅行する。 *山に登った。 *の動物を観察する。 動物園には*がいます。 ペットの*に餌をやった。
*が泳いでいる。 大きな*を捕まえました。 *にかまれた。 *は爬虫類です。 *の皮で作った財布です。
*柄が流行っている。 *はおいしい。 *を食べます。 *を飲む。 *でランチにした。 *でお昼ご飯を食べる。
*でハンバーガーを注文した。 帰りに*で食事をした。 *でコーヒーを飲んだ。 *のポテトが好き。
*の新しいメニューです。 *を焼きました。 *は甘い果物だ。 *を切ってお皿にのせる。 *を料理に入れる。
*の味がする。 *の香りがする。 冷たい*を飲みたい。 赤い*を買った。 新鮮な*が売られている。
*を紙に書いてください。 *に手書きする。 授業中に*を取ります。 明日学校で*があります。
英語の*を受けました。 *を鉛筆で引く。 赤い*を引いた。 *を消しゴムで消す。 道路に*が描かれている。
*を押すと明かりがつく。 *を入れると電源が入ります。 *を切ってから寝た。 照明の*を探す。
部屋の*が壊れた。 *をコンセントに差し込む。 *のボタンを押します。 *を動かしてクリックする。
*で撮影する。 カメラの*を使う。 *で拡大して撮る。 *を手で調整する。 *にメッキを施す。
*を研いでください。 *を削る。 *を磨いてください。 *の角を丸くする。 *で掃除をする。
*を身につける。 *を着て出かける。 *をかぶる。 *を履いた。 *を塗る。 *を持って行ってください。
*を机に置く。 *を家に忘れた。 *が流れてきた。 静かな*を聴く。 映画の*が印象的だ。
*を迎えました。 これで*です。 *まであと少しです。 *がきいています。
*に線を引く。 *を引く。 *を入れた。 *を押した。 *を消してください。 *が曲がっている。
*で字を書く。 *のページをめくる。 *で文字を選択する。 *をクリックする。 好きな*を聴いていた。
*で食べよう。 *でパンを買った。 お昼は*です。 *は動物です。 *で動物を観察した。
*のジャングルにいる。 *に生息している。 *を散歩させた。 *を飼いたい。 *は蛇の仲間です。
*とカタカナで入力してください。 読みは*です。 「*」をカタカナで書いた。 *とカナで書きます。
カタカナなら*と書きます。 *とカタカナで書く。 カタカナで*と入力してください。
「*」というカタカナの単語です。 *をカタカナで表した。 *はカタカナ表記です。 *というカタカナを直す。
*でポテトを頼みます。 *で夕食を食べる。 近くの*でハンバーガーを食べます。 *で注文したポテトだ。
家で*を飼っています。 *を動物園で見た。 *に餌をあげる。 *が生息する地域です。
*は鳥の名前です。 *は食べ物です。 甘い*が好きです。 *は野菜です。 *を調理した。
*のスイッチを押した。 *をつける。 *を引きました。 *の車輪を回す。 *で右クリックする。
*を握った。 *で紙を切る。 *は明日の試験です。 *を受ける。 *が鳴った。
「*」というカタカナを英字に変換する。 *というカタカナ表記を変えたい。 *を英語に直したい。
*というカタカナの読みを登録する。 「*」の読み方を英語に直す。 カタカナでは*と書きます。
""".split()


# Matched pairs keep the verb (writing/typing) from deciding the script.
for examples, scripts in [(latin, ('英字', '英語', 'アルファベット')), (katakana, ('カタカナ', '片仮名'))]:
    for script in scripts:
        for verb in ('書く', '書きます', '書いてください', '入力する', '表記します'):
            examples.extend((f'{script}で*と{verb}。', f'{script}では*と{verb}。', f'*と{script}で{verb}。'))
        examples.extend((f'「*」という{script}の表記です。', f'「*」という{script}を変更する。'))


def train(folder):
    # Project the first masked position onto the existing background vocabulary.
    # No encoder changes, extra inference or new output tokens at dictation time.
    for name, digest in [
        ('mmbert.onnx', '4b1a314180b1077de39b0823b5557a1ea0f284c8eaa5d762d53036ade17f08fe'),
        ('mmbert.bpe', '5d1c4cd3e6af9e25397c394db2d8349f7bd80fd3bc0b5d76faca1f375f7b0d99'),
    ]:
        with (folder / name).open('rb') as f:
            if hashlib.file_digest(f, 'sha256').hexdigest() != digest:
                raise ValueError('Unexpected model: ' + name)
    tokenizer = Tokenizer.from_str(tokenizer_json().decode())
    tokenizer.pre_tokenizer = pre_tokenizers.Metaspace(replacement='▁', prepend_scheme='never')
    background = np.fromfile(folder / 'mmbert.bpe', '<i4', count=256, offset=4).astype(np.int64)
    options = ort.SessionOptions()
    options.intra_op_num_threads = 1
    session = ort.InferenceSession(str(folder / 'mmbert.onnx'), options, providers=['CPUExecutionProvider'])
    outputs, targets = [], []
    for examples, target in ((latin, 1), (katakana, -1)):
        for phrase in examples:
            left, right = phrase.split('*')
            before = [2] + tokenizer.encode(' ' + left if left else '', add_special_tokens=False).ids
            after = tokenizer.encode(right, add_special_tokens=False).ids + [1]
            # INT8 activation ranges depend on the other rows. Batch alternative
            # mask lengths for one sentence together, as in SpellingModel.Evaluate.
            for size in (2, 3):
                width = len(before) + size + len(after)
                ids = np.zeros((size, width), np.int64)
                for i in range(size):
                    row = before + [4] * (i + 1) + after
                    ids[i, :len(row)] = row
                locs = np.arange(size, dtype=np.int64) * width + len(before)
                outputs.append(session.run(None, dict(input_ids=ids, attention_mask=(ids != 0).astype(np.int64),
                                                      positions=locs, vocab_ids=background))[0])
                targets.extend([target] * size)
    # Ridge regression on row-centred logits; the projection is invariant to
    # the normalizer used when alternatives have different subword counts.
    x = np.vstack(outputs).astype(np.float64)
    x -= x.mean(axis=1, keepdims=True)
    center = x.mean(axis=0)
    x -= center
    gram = x.T @ x
    reg = 0.06 * np.trace(gram) / len(x)
    w = np.linalg.solve(gram + reg * np.eye(len(background)), x.T @ targets)
    return w, np.mean(targets) - center @ w


if __name__ == '__main__':
    weights, bias = train(Path(sys.argv[1]))
    with Path(__file__).with_name('NameContext.g.cs').open('w', encoding='utf-8', newline='\n') as f:
        f.write('// Generated by calibrate_names.py for the pinned mmBERT-small model.\n')
        f.write('namespace KoeType.Spelling;\n\ninternal static class NameContext\n{\n')
        f.write(f'    internal const double Bias = {bias:.9f};\n')
        f.write('    internal static ReadOnlySpan<double> Weights => [\n')
        for i in range(0, len(weights), 8):
            f.write('        ' + ', '.join(f'{v:.9f}' for v in weights[i:i+8]) + ',\n')
        f.write('    ];\n}\n')
