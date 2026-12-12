// Regenerate the inline data after updating the shared project catalogs.
import {readFileSync, writeFileSync} from 'node:fs';
const read = p => readFileSync(new URL(p, import.meta.url), 'utf8');
const locales = JSON.parse(read('../press-key/locales.json'));
const review = JSON.parse(read('review-locales.json'));
const keys = ['dictionary.correct','dictionary.replacement','dictionary.once','dictionary.remove','dictionary.empty','history.selected','history.copy','history.copied','history.copyFailed','history.clear','tray.cancel'];
const base = {
  en: ['Correct selection','Correct spelling','Just this time','Remove','No words saved.','Selected text','Copy','Copied','Copy failed','Clear history','Cancel'],
  ja: ['選択した語句を修正','正しい表記','今回だけ','削除','登録された単語はありません。','選んだ文章','コピー','コピーしました','コピーできませんでした','履歴を消す','キャンセル']
};
// Desktop wording wins once it exists; review-locales.json covers the Mac-only and not yet shared strings.
const reviewKeys = ['review.title','review.keys','review.commit','review.choices','dictionary.watchWords','dictionary.saveCandidate','dictionary.spelling','dictionary.addSpelling','dictionary.edit','dictionary.save'];
const needed = 'nav.label nav.settings nav.history lang.label lang.system settings.key mode.legend mode.tapOrHold mode.toggle speech.label speech.auto mute.label startup.check history.empty'.split(' ');
for (const [code, data] of Object.entries(locales)) {
  const strings = Object.fromEntries(needed.map(k=>[k,data.strings[k]]));
  const desktop = base[code] ? null : JSON.parse(read(`../../src/Desktop/Locales/${code}.json`)).strings;
  keys.forEach((k,i)=>strings[k]=desktop ? desktop['desktop.'+k] : base[code][i]);
  for (const k of reviewKeys) strings[k]=desktop?.['desktop.'+k] ?? review[code]?.[k];
  if (Object.values(strings).some(s=>!s)) throw Error(`Missing translation in ${code}`);
  data.strings = strings;
}
// Speech languages: the Cohere Transcribe 2.0 Nano header (general.languages), each by its own name.
const cohere = ['ar','de','el','en','es','fr','it','ja','ko','nl','pl','pt','vi','zh'];
const source = read('../../src/Desktop/SpeechLanguageChoice.cs').split('string> Endonyms =')[1].split('};')[0];
const endonyms = Object.fromEntries([...source.matchAll(/\["(\w+)"\]\s*=\s*"([^"]+)"/g)].map(m=>m.slice(1)));
const speech = Object.fromEntries(cohere.map(c=>[c,endonyms[c]]));
if (Object.values(speech).some(n=>!n)) throw Error('Review speech catalog');
const file = new URL('index.html',import.meta.url);
const html = read('index.html').replace(/(<script id="catalog" type="application\/json">)[\s\S]*?(<\/script>)/, (_,a,b)=>a+JSON.stringify({locales,speech}).replace(/</g,'\\u003c')+b);
writeFileSync(file,html);
