import assert from 'node:assert/strict';
import {createRequire} from 'node:module';
import {execSync} from 'node:child_process';
import path from 'node:path';
const require=createRequire(import.meta.url);
let pw;try{pw=require('playwright')}catch{pw=require(path.join(execSync('npm root -g').toString().trim(),'playwright'))}
const browser=await pw[process.env.BROWSER||'chromium'].launch(),url=process.env.UI_URL||new URL('index.html',import.meta.url).href;
try{
 const errors=[],external=[];
 const ctx=await browser.newContext({viewport:{width:320,height:720},hasTouch:true,isMobile:true,locale:'en-US',offline:!process.env.UI_URL});
 ctx.on('page',p=>{p.on('pageerror',e=>errors.push(String(e)));p.on('request',r=>{if(/^https?:/.test(r.url())&&r.url()!==url)external.push(r.url())})});
 const p=await ctx.newPage();await p.goto(url);
 const tap=(p,q)=>p.locator(q).tap(),nav=(p,id)=>tap(p,`[data-section="${id}"]`);
 const fit=async p=>assert.ok(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth&&[...document.querySelectorAll('nav button,main select,main input')].every(e=>e.getBoundingClientRect().right<=innerWidth+.1)));
 assert.deepEqual(await p.locator('#speech option').evaluateAll(ns=>ns.map(n=>n.value).sort()),['ar','auto','de','el','en','es','fr','it','ja','ko','nl','pl','pt','vi','zh']);
 const codes=await p.locator('#display option').evaluateAll(ns=>ns.slice(1).map(n=>n.value));
 assert.deepEqual(codes.sort(),['ar','de','el','en','es','fr','it','ja','ko','nl','pl','pt-BR','vi','zh-Hans']);
 for(const code of codes){await p.selectOption('#display',code);await fit(p);assert.equal(await p.locator('html').getAttribute('lang'),code)}
 await p.selectOption('#display','en');await tap(p,'#chooseKey');await p.selectOption('#keyChoice','F9');await tap(p,'dialog .primary');
 assert.equal(await p.locator('#chooseKey').innerText(),'⌃⌥F9');
 await p.selectOption('#speech','ko');await p.selectOption('#mode','toggle');await tap(p,'#mute');await tap(p,'#startup');await p.reload();
 assert.equal(await p.inputValue('#mode'),'toggle');assert.equal(await p.inputValue('#speech'),'ko');assert.ok(await p.isChecked('#mute'));assert.ok(await p.isChecked('#startup'));
 await nav(p,'history');await fit(p);assert.equal(await p.locator('article').count(),2);
 await p.locator('article').last().getByText('Correct selection').tap();
 const src=p.locator('dialog textarea');
 await src.evaluate(e=>{const a=e.value.indexOf('Voice Type');e.setSelectionRange(a,a+10)});
 await p.locator('dialog input').fill('KoeType');await tap(p,'dialog .primary');assert.match(await p.locator('.sentence').last().textContent(),/🎙️ Share the KoeType/);
 // Spelling groups: equal members, no direction; any shared spelling merges groups; edit in a dialog.
 const groups=()=>p.locator('.rule .pair').allInnerTexts();
 const editor=p.locator('#view .group-editor');
 await nav(p,'dictionary');assert.deepEqual(await groups(),['Voice Type / KoeType']);
 await editor.locator('input').nth(0).fill('吸収');await editor.locator('input').nth(1).fill('給仕様');
 assert.ok(await editor.locator('.spelling button').first().isDisabled());
 await editor.locator('.add').tap();await editor.locator('input').nth(2).fill('給仕様');assert.ok(await editor.locator('.primary').isDisabled());
 await editor.locator('input').nth(2).fill('旧仕様');await editor.locator('.primary').tap();await fit(p);
 assert.deepEqual(await groups(),['Voice Type / KoeType','吸収 / 給仕様 / 旧仕様']);
 await editor.locator('input').nth(0).fill('旧仕様');await editor.locator('input').nth(1).fill('休止用');await editor.locator('.primary').tap();
 assert.deepEqual(await groups(),['Voice Type / KoeType','吸収 / 給仕様 / 旧仕様 / 休止用']);
 await p.locator('.rule').last().getByText('Edit',{exact:true}).tap();assert.equal(await p.locator('dialog input').count(),4);
 await p.locator('dialog .spelling').last().locator('button').tap();await tap(p,'dialog .primary');
 assert.deepEqual(await groups(),['Voice Type / KoeType','吸収 / 給仕様 / 旧仕様']);
 await p.locator('.rule').first().getByText('Remove',{exact:true}).tap();assert.deepEqual(await groups(),['吸収 / 給仕様 / 旧仕様']);await fit(p);
 await p.reload();await nav(p,'dictionary');assert.deepEqual(await groups(),['吸収 / 給仕様 / 旧仕様']);
 await nav(p,'history');await tap(p,'.clear');assert.match(await p.locator('#view').innerText(),/No history/);
 // WK contract: host owns state; include astral text and CRLF before the correction.
 const w=await ctx.newPage();await w.addInitScript(()=>{window.messages=[];window.webkit={messageHandlers:{koe:{postMessage:m=>messages.push(m)}}}});await w.goto(url);
 const text='🙂\r\n猫さん',base={section:'settings',keyLabel:'⌘K',display:'en',history:[text],groups:[['foo','bar']]};
 const render=async section=>w.evaluate(s=>window.renderState(s),{...base,section});
 const msg=async expected=>assert.deepEqual(await w.evaluate(()=>messages.shift()),expected);
 await render('settings');await tap(w,'#chooseKey');await msg({action:'chooseKey'});
 for(const [key,value] of Object.entries({speech:'ko',display:'ja',mode:'toggle',mute:true,startup:true})){
 if(value===true)await tap(w,'#'+key);else await w.selectOption('#'+key,value);await msg({action:'set',key,value})}
 await nav(w,'history');await msg({action:'section',value:'history'});await render('history');
 await w.getByText('Copy',{exact:true}).tap();await msg({action:'copy',index:0,text});
 await w.getByText('Correct selection').tap();await w.locator('dialog textarea').evaluate(e=>e.setSelectionRange(3,4));await w.locator('dialog input').fill('犬');
 await tap(w,'dialog .primary');await msg({action:'correct',index:0,text,start:4,end:5,replacement:'犬',remember:true});
 await tap(w,'.clear');await msg({action:'clearHistory'});await render('dictionary');
 assert.equal(await w.locator('h1').innerText(),'Words to review');assert.equal(await w.locator('#view .group-editor .primary').innerText(),'Save as a suggestion');
 assert.equal(await w.locator('.rule .pair').innerText(),'foo / bar');
 const we=w.locator('#view .group-editor');await we.locator('input').nth(0).fill('x');await we.locator('input').nth(1).fill('y');await we.locator('.add').tap();
 await we.locator('.primary').tap();await msg({action:'saveGroup',original:null,spellings:['x','y']});
 await w.getByText('Edit',{exact:true}).tap();await w.locator('dialog .add').tap();await w.locator('dialog input').last().fill('baz');await tap(w,'dialog .primary');
 await msg({action:'saveGroup',original:['foo','bar'],spellings:['foo','bar','baz']});
 await w.getByText('Remove',{exact:true}).tap();await msg({action:'deleteGroup',original:['foo','bar']});
 // Even stale host state cannot open a fourth page or capture dictation keys.
 await w.evaluate(s=>window.renderState(s),{...base,section:'review',review:[{text:'橋',options:['橋','箸']}]});
 assert.equal(await w.locator('h1').innerText(),'Settings');
 assert.deepEqual(await w.locator('nav button').evaluateAll(ns=>ns.map(n=>n.dataset.section)),['settings','history','dictionary']);
 assert.ok(await w.evaluate(()=>[' ','Enter','ArrowUp'].every(key=>document.dispatchEvent(new KeyboardEvent('keydown',{key,bubbles:true,cancelable:true})))));
 assert.deepEqual(await w.evaluate(()=>messages),[]);
 assert.deepEqual(errors,[]);assert.deepEqual(external,[]);
 console.log('PASS: 320px touch UI, 14 display and speech languages, offline edits, WK messages, three pages only, no dictation keys or external requests');
}finally{await browser.close()}
