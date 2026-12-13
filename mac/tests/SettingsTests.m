// Run inside an isolated test bundle (see check.sh). Never modifies the installed app's defaults.
#define main KoeTypeApplicationMain
#import "../main.m"
#undef main

@interface Probe : Controller
@property NSUInteger toggles, finishes;
@property(strong) NSMutableArray<NSString *> *delivered;
@property BOOL moved;
@end
@implementation Probe
- (void)toggle:(id)sender { self.toggles++; }
- (void)finish { self.finishes++; }
- (AXError)selectionTarget:(NSRect *)anchor {
    if (anchor) *anchor=NSMakeRect(200,200,1,22);
    return self.moved ? kAXErrorInvalidUIElement : kAXErrorSuccess;
}
- (void)deliver:(NSString *)text to:(id)target pid:(pid_t)pid {
    [self.delivered addObject:text];
    [self.history insertObject:text atIndex:0];
}
@end

// Exercise real delivery without changing the Mac's permissions or typing into the active app.
@interface DeliveryProbe : Controller
@property BOOL trusted, revokeDuringInsert;
@property AXError result;
@property NSUInteger attempts, requests, settingsOpened, notices;
@end
@implementation DeliveryProbe
- (BOOL)hasTextInputPermission { return self.trusted; }
- (void)requestTextInputPermission { self.requests++; }
- (void)openTextInputSettings:(id)sender { self.settingsOpened++; }
- (void)showUnavailableTargetNotice { self.notices++; }
- (AXError)insertText:(NSString *)text into:(id)target pid:(pid_t)pid {
    if (!target) return [super insertText:text into:nil pid:pid];
    self.attempts++;
    if (self.revokeDuringInsert) self.trusted=NO;
    return self.result;
}
@end

static void checkDelivery(void) {
    DeliveryProbe *d=[DeliveryProbe new];
    d.history=[NSMutableArray array];
    [NSUserDefaults.standardUserDefaults setBool:YES forKey:@"InitialPermissionsOffered"];
    [d present:@"権限が必要です。"];
    NSCAssert(d.requests==1 && d.settingsOpened==1 && !d.notices && !d.attempts &&
              [d.history isEqual:@[@"権限が必要です。"]],@"denied after setup: keep text and open settings");

    [d applyPlan:rankedSegments(ruleSegments(@"使用書",@[@[@"使用書",@"仕様書"]]),@[@[@1]]) original:@"使用書"];
    NSCAssert(d.requests==2 && d.settingsOpened==2 && !d.notices && !d.attempts &&
              d.history.count==2 && [d.history.firstObject isEqual:@"仕様書"],@"preserve automatic spelling on denial");

    d.trusted=YES;
    [d present:@"入力先なし"];
    d.target=[NSObject new];
    d.result=kAXErrorAttributeUnsupported;
    [d present:@"非対応"];
    NSCAssert(d.notices==2 && d.requests==2 && d.settingsOpened==2 && d.attempts==1,@"target failures are not permission errors");
    d.result=kAXErrorAPIDisabled;
    [d present:@"入力時に無効"];
    d.result=kAXErrorCannotComplete;
    d.revokeDuringInsert=YES;
    [d present:@"入力中に取り消し"];
    NSCAssert(d.requests==4 && d.settingsOpened==4 && d.notices==2 && d.attempts==3,@"AX disabled or trust lost during insert");
    d.revokeDuringInsert=NO;
    d.trusted=YES;
    d.result=kAXErrorSuccess;
    [d present:@"次の録音"];
    NSCAssert(d.attempts==4 && d.notices==2 && d.requests==4 && d.settingsOpened==4 &&
              d.history.count==7 && [d.history.firstObject isEqual:@"次の録音"],@"grant: only insert the next result");
}

static void spin(BOOL (^until)(void), NSDate *deadline) {
    while (!until() && deadline.timeIntervalSinceNow>0)
        [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
}
static void run(Probe *p, NSString *js, NSDate *deadline) {
    __block BOOL done=NO;
    [p.web callAsyncJavaScript:js arguments:@{} inFrame:nil inContentWorld:WKContentWorld.pageWorld completionHandler:^(id v,NSError *err){
        NSCAssert(!err,@"%@",err); done=YES;
    }];
    spin(^{return done;},deadline);
    NSCAssert(done,@"script timed out");
}

static void checkDirect(Probe *p, NSString *raw, NSString *expected) {
    NSUInteger count=p.delivered.count;
    [p present:raw];
    spin(^{return (BOOL)!p.worker;},[NSDate dateWithTimeIntervalSinceNow:2]);
    NSCAssert(!p.worker && !p.strip && !p.panel.visible && !p.escape && [p.section isEqual:@"dictionary"],@"unexpected UI or pending input");
    NSCAssert(p.delivered.count==count+1 && [p.delivered.lastObject isEqual:expected] &&
              [p.history.firstObject isEqual:expected],@"expected one delivery of %@, got %@",expected,p.delivered.lastObject);
}

static void checkStrip(Probe *p) {
    NSString *raw=@"使用書の構成と図版の制作";
    NSArray *segments=ruleSegments(raw,@[@[@"使用",@"仕様"],@[@"構成",@"校正"],@[@"制作",@"製作"]]);
    NSArray *plan=rankedSegments(segments,@[@[@1],@[@1,@0],@[@0,@1]]);
    NSUInteger n=p.delivered.count;
    [p applyPlan:plan original:raw];
    [p refresh];
    SpellingStrip *strip=p.strip;
    NSCAssert(strip.popup.visible && !strip.popup.keyWindow && !p.panel.visible && p.escape &&
              [strip.words isEqual:(@[@"校正",@"構成"])] && [strip.before isEqual:@"仕様書の"],@"only close words, best first");
    [strip key:kVK_RightArrow down:YES];
    [strip key:kVK_Return down:YES];
    [strip key:kVK_Return down:YES];
    [strip key:kVK_Return down:NO];
    NSCAssert(p.delivered.count==n && [strip.words isEqual:(@[@"制作",@"製作"])] && strip.index==0 &&
              [strip.before isEqual:@"仕様書の構成と図版の"],@"no early delivery or repeated return");
    NSRect r=[strip cellAt:1];
    NSPoint pt=[strip convertPoint:NSMakePoint(NSMidX(r),NSMidY(r)) toView:nil];
    for (NSNumber *type in @[@(NSEventTypeLeftMouseDown),@(NSEventTypeLeftMouseUp)]) {
        NSEvent *e=[NSEvent mouseEventWithType:type.integerValue location:pt modifierFlags:0 timestamp:0
            windowNumber:strip.window.windowNumber context:nil eventNumber:0 clickCount:1 pressure:1];
        if (e.type==NSEventTypeLeftMouseDown) [strip mouseDown:e]; else [strip mouseUp:e];
    }
    [strip key:kVK_Return down:NO];
    NSCAssert(!p.strip && !p.escape && p.delivered.count==n+1 && [p.delivered.lastObject isEqual:@"仕様書の構成と図版の製作"],@"click delivers once");
    [p applyPlan:plan original:raw];
    [p cancel:nil];
    NSCAssert(!p.strip && [p.history.firstObject isEqual:raw] && p.delivered.count==n+1,@"Esc saves recognition only");
    [p applyPlan:plan original:raw];
    p.moved=YES;
    spin(^{return (BOOL)!p.strip;},[NSDate dateWithTimeIntervalSinceNow:1]);
    p.moved=NO;
    NSCAssert(!p.strip && p.delivered.count==n+1,@"lost focus discards the pending insertion");
    puts("PASS: nonactivating strip, automatic and two close words, held Return, click, cancellation, focus loss");
}

// Real pipes: cat gives an invalid response; sleep never replies.
static NSTask *stub(NSString *path, NSArray *args) {
    NSTask *task=[NSTask new];
    task.executableURL=[NSURL fileURLWithPath:path];
    task.arguments=args;
    task.standardInput=[NSPipe pipe];
    task.standardOutput=[NSPipe pipe];
    NSCAssert([task launchAndReturnError:nil],@"could not launch stub");
    return task;
}

int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        Probe *p=[Probe new];
        p.delivered=[NSMutableArray array];
        NSUserDefaults *defaults=NSUserDefaults.standardUserDefaults;
        [defaults registerDefaults:@{@"mode":@"tapOrHold",@"speech":@"auto",@"display":@"system",@"mute":@YES}];
        checkDelivery();
        p.history=[NSMutableArray arrayWithObject:@"😀 使用書"];
        // Equal spelling groups: blanks, duplicates and single spellings drop; a shared spelling merges groups.
        NSArray *wave=@[@"吸収",@"給仕様",@"旧仕様"];
        NSCAssert([normalizeGroups(@[@[@"吸収",@"給仕様"],@[@"旧仕様",@"給仕様",@"吸収"],@[@"x"],@[@" ",@"y"],@"bad"]) isEqual:@[wave]],@"normalize");
        NSArray *segments=ruleSegments(@"吸収と旧仕様、給仕様",@[wave]);
        NSCAssert(suggestionCount(segments)==3 && [segments[2][@"options"] isEqual:wave],@"any member matches its whole group");
        NSCAssert([[[rankedSegments(segments,@[@[@2],@[@0],@[@1]]) valueForKey:@"text"] componentsJoinedByString:@""] isEqual:@"旧仕様と吸収、給仕様"],@"any member can be chosen per occurrence");
        for (id bad in @[@[],NSNull.null,@2,@[@YES],@[@1.5],@[@-1],@[@3],@[@"x"],@[@0,@1],@[@0,@1,@1],@[@0,@1,@3]]) {
            NSCAssert(!rankedSegments(segments,@[@[@2],bad,@[@0]]),@"reject invalid engine reply %@",bad);
        }
        segments=ruleSegments(@"使用書と使用",@[@[@"使用書",@"仕様書"],@[@"使用",@"利用"]]);
        NSCAssert(suggestionCount(segments)==2 && [segments[1][@"text"] isEqual:@"と"],@"longest literal matches");
        NSCAssert([[[rankedSegments(segments,@[@[@1],@[@1]]) valueForKey:@"text"] componentsJoinedByString:@""] isEqual:@"仕様書と利用"],@"no re-matching");
        NSCAssert(suggestionCount(ruleSegments(@"会議は午後",@[wave]))==0,@"no match");
        // A pair saved before groups existed matches from either side. (Isolated test defaults; see check.sh.)
        [defaults setObject:@{@"使用書":@"仕様書"} forKey:@"dictionary"];
        NSCAssert([storedGroups(defaults) isEqual:(@[@[@"使用書",@"仕様書"]])] &&
                  suggestionCount(ruleSegments(@"仕様書",storedGroups(defaults)))==1,@"existing pair is bidirectional");
        [p keyEvent:YES]; [p keyEvent:YES]; [p keyEvent:NO];
        NSCAssert(p.toggles==1 && !p.finishes,@"key repeat or tap");
        [p keyEvent:YES]; p.pressTime-=1; p.requesting=YES; [p keyEvent:NO];
        NSCAssert(p.finishOnOpen,@"release during async open");
        p.requesting=NO; p.finishOnOpen=NO; [defaults setObject:@"toggle" forKey:@"mode"];
        [p keyEvent:YES]; p.pressTime-=1; p.requesting=YES; [p keyEvent:NO];
        NSCAssert(!p.finishOnOpen,@"toggle mode must not finish on release");
        p.requesting=NO;
        // Exercise WK navigation and the actual WK → native → WK channel.
        [p showPage:@"settings"];
        NSDate *deadline=[NSDate dateWithTimeIntervalSinceNow:20];
        spin(^{return p.ready;},deadline);
        NSCAssert(p.ready,@"local settings failed to load");
        run(p,@"if(typeof window.renderState!=='function') throw Error('no renderer');"
          "const post = x=>window.webkit.messageHandlers.koe.postMessage(x);"
          "post({action:'set',key:'speech',value:'yue'});post({action:'set',key:'speech',value:'ko'});"
          "post({action:'set',key:'speech',value:'jw'});post({action:'set',key:'display',value:'fr'});"
          "post({action:'set',key:'mute',value:false});"
          "post({action:'correct',index:0,text:'😀 使用書',start:3,end:6,replacement:'仕様書',remember:true});"
          "post({action:'saveGroup',original:null,spellings:['吸収','給仕様','旧仕様']});"
          "post({action:'saveGroup',original:null,spellings:['a',' ']});"
          "post({action:'saveGroup',original:['使用書','仕様書'],spellings:['使用書','仕様書','試用書']});"
          "post({action:'deleteGroup',original:['none','here']});"
          "post({action:'section',value:'dictionary'});",deadline);
        spin(^{return [p.section isEqual:@"dictionary"];},deadline);
        NSDictionary *state=[p state];
        NSCAssert([state[@"speech"] isEqual:@"ko"] && [state[@"display"] isEqual:@"fr"] && ![state[@"mute"] boolValue],@"setting bridge");
        NSCAssert([p.history.firstObject isEqual:@"😀 仕様書"],@"UTF16 correction");
        NSCAssert([state[@"groups"] isEqual:(@[@[@"使用書",@"仕様書",@"試用書"],wave])],@"groups saved, edited in place: %@",state[@"groups"]);
        NSCAssert(![defaults objectForKey:@"dictionary"] && [[defaults objectForKey:@"groups"] count]==2,@"pairs folded into groups on save");

        // Exercise the actual History controls. The selection can be gone by click time on macOS.
        [p.history insertObject:@"😀 使用\r\n使用を確認" atIndex:0];
        [p showPage:@"history"];
        run(p,@"const row=document.querySelector('article'),node=row.querySelector('.sentence').firstChild,"
              "button=row.querySelector('button:last-child'),s=getSelection();"
              "s.setBaseAndExtent(node,9,node,7);"
              "button.dispatchEvent(new MouseEvent('mousedown',{bubbles:true,cancelable:true}));"
              "s.removeAllRanges();button.click();"
              "const src=document.querySelector('dialog textarea'),field=document.querySelector('dialog input');"
              "if(src.value!=='使用'||document.activeElement!==field)throw Error('expected only selected words: '+src.value);"
              "field.focus();field.value='仕様';field.dispatchEvent(new Event('input'));"
              "document.querySelector('dialog .actions button').click()",deadline);
        spin(^{return [p.history.firstObject isEqual:@"😀 使用\r\n仕様を確認"];},deadline);
        NSCAssert([p.history.firstObject isEqual:@"😀 使用\r\n仕様を確認"] && [storedGroups(defaults) count]==2,@"partial correction only");
        run(p,@"getSelection().removeAllRanges();document.querySelector('article button:last-child').click();"
              "const src=document.querySelector('dialog textarea'),field=document.querySelector('dialog input'),save=document.querySelector('dialog .primary');"
              "field.focus();field.value='利用';field.dispatchEvent(new Event('input'));"
              "if(!save.disabled)throw Error('unexpected full replacement');"
              "src.focus();src.setSelectionRange(3,5);src.dispatchEvent(new Event('select'));field.focus();"
              "if(src.value!=='使用')throw Error('wrong manual selection: '+src.value);save.click()",deadline);
        spin(^{return [p.history.firstObject isEqual:@"😀 利用\r\n仕様を確認"];},deadline);
        NSCAssert([p.history.firstObject isEqual:@"😀 利用\r\n仕様を確認"] &&
                  [storedGroups(defaults).lastObject isEqual:(@[@"使用",@"利用"])],@"remember selected substring only");
        saveGroups(defaults,state[@"groups"]);
        [p showPage:@"dictionary"];
        puts("PASS: reversed selection, second occurrence, emoji, CRLF, manual selection and dictionary");

        [p.panel performClose:nil];
        checkStrip(p);
        NSString *kana=@"このさきのはしのぶぶんにははしがかかってそのさきにはしやさんがうってます。";
        checkDirect(p,kana,kana);
        for (id invalid in @[@[],@{@"text":@"別の文。",@"ranks":@[@[@0]]},
                             @{@"text":@"漢字\n追加。",@"ranks":@[]},@{@"text":@"漢字",@"ranks":@[]},
                             @{@"text":@"not kana。",@"ranks":@[]},@{@"text":@"漢字。",@"ranks":@YES}])
            NSCAssert(!kanaPlan(kana,@[],invalid),@"invalid kana response");
        checkDirect(p,@"明日までに給仕様を確認、吸収も",@"明日までに給仕様を確認、吸収も");
        p.speller=stub(@"/bin/cat",@[]);
        p.spellingReady=YES;
        checkDirect(p,@"吸収",@"吸収");
        [p.speller terminate];
        p.speller=stub(@"/bin/sleep",@[@"5"]);
        checkDirect(p,@"給仕様",@"給仕様");
        NSUInteger afterTimeout=p.delivered.count;
        spin(^{return (BOOL)0;},[NSDate dateWithTimeIntervalSinceNow:0.35]);
        NSCAssert(p.delivered.count==afterTimeout,@"timeout caused duplicate insertion");
        puts("PASS: unavailable model, invalid response, timeout, no new window or duplicate delivery");
        if (getenv("KOETYPE_TEST_APP")) {
            // The timeout restarted the real packaged engine.
            saveGroups(defaults, @[@[@"橋",@"箸",@"端"]]);
            spin(^{return p.spellingReady;},[NSDate dateWithTimeIntervalSinceNow:20]);
            NSCAssert(p.spellingReady,@"packaged spelling engine did not start");
            checkDirect(p,kana,@"この先の端の部分には橋がかかってその先に箸屋さんが売ってます。");
            saveGroups(defaults, @[@[@"はし",@"橋",@"箸"]]);
            checkDirect(p,@"わたしはしごとをしています。",@"私は仕事をしています。");
            saveGroups(defaults, @[@[@"橋",@"箸",@"端"]]);
            checkDirect(p,@"あしたのかいぎのしりょうをじゅんびしてください。",@"明日の会議の資料を準備してください。");
            checkDirect(p,@"おはようございます。",@"おはようございます。");
            puts("PASS: kana-only utterance, three homophones, unmatched words, short greeting");
            checkDirect(p,@"会議は午後からです。",@"会議は午後からです。");
            checkDirect(p,@"川の上の橋を渡り、店で橋を使ってそばを食べた。",@"川の上の橋を渡り、店で箸を使ってそばを食べた。");
            checkDirect(p,@"その橋を見てください。",@"その橋を見てください。");
            checkDirect(p,@"コーデックスすごい。",@"コーデックスすごい。");
            saveGroups(defaults,@[@[@"コーデックス",@"Codex"],@[@"マック",@"Mac"],@[@"Apple",@"アップル"]]);
            checkDirect(p,@"コーデックスすごい。",@"Codexすごい。");
            checkDirect(p,@"コーデックスでコードを書いています。",@"Codexでコードを書いています。");
            checkDirect(p,@"コーデックスというカタカナ語です。",@"コーデックスというカタカナ語です。");
            checkDirect(p,@"マックでアプリを起動する。",@"Macでアプリを起動する。");
            checkDirect(p,@"マックでポテトとハンバーガーを食べた。",@"マックでポテトとハンバーガーを食べた。");
            checkDirect(p,@"アップルパイを食べた。",@"アップルパイを食べた。");
            saveGroups(defaults,@[@[@"codex",@"コーデックス"]]);
            checkDirect(p,@"コーデックスすごい。",@"codexすごい。");
            puts("PASS: registered Latin names, original case, literal katakana and compounds");
            saveGroups(defaults, @[@[@"橋",@"箸",@"端"]]);
            NSUInteger beforeCancel=p.delivered.count;
            [p present:@"川の上の橋を渡り、店で橋を使ってそばを食べた。"];
            [p cancel:nil];
            spin(^{return p.spellingReady;},[NSDate dateWithTimeIntervalSinceNow:20]);
            NSCAssert(p.spellingReady && p.delivered.count==beforeCancel,@"cancellation leaked a late result");
            saveGroups(defaults,@[@[@"使用",@"仕様"],@[@"橋",@"箸"]]);
            NSString *mixed=@"製品の使用書を読んでから使用してください。橋を渡った先のお店で橋を使ってうどんを食べた。";
            NSString *expected=@"製品の仕様書を読んでから使用してください。橋を渡った先のお店で箸を使ってうどんを食べた。";
            checkDirect(p,mixed,expected);
            checkDirect(p,@"じゃあこの使用書を読んで使用した結果のあなたの箸の使い方を橋を渡ったところをね示して。",
                @"じゃあこの仕様書を読んで使用した結果のあなたの箸の使い方を橋を渡ったところをね示して。");
            checkDirect(p,@"使用書",@"仕様書");
            NSString *longText=[@"使用書" stringByPaddingToLength:2200 withString:@"あ" startingAtIndex:0];
            checkDirect(p,longText,longText);
            NSString *large=[@"使用書" stringByPaddingToLength:12000 withString:@"あ" startingAtIndex:0];
            checkDirect(p,large,large);
            checkDirect(p,mixed,expected);
            saveGroups(defaults,@[@[@"仕様",@"使用",@"試用"]]);
            NSUInteger n=p.delivered.count;
            [p present:@"新しい仕様についてお話しします。"];
            spin(^{return (BOOL)!p.worker;},[NSDate dateWithTimeIntervalSinceNow:2]);
            NSCAssert(p.strip.words.count==3 && !p.panel.visible && !p.strip.popup.keyWindow,@"real close call");
            spin(^{return (BOOL)0;},[NSDate dateWithTimeIntervalSinceNow:.32]);
            NSCAssert(p.strip && p.delivered.count==n,@"inference deadline must not decide for the user");
            if (getenv("KOETYPE_STRIP_SHOT")) {
                NSBitmapImageRep *bitmap=[p.strip bitmapImageRepForCachingDisplayInRect:p.strip.bounds];
                [p.strip cacheDisplayInRect:p.strip.bounds toBitmapImageRep:bitmap];
                [[bitmap representationUsingType:NSBitmapImageFileTypePNG properties:@{}] writeToFile:
                    [NSString stringWithUTF8String:getenv("KOETYPE_STRIP_SHOT")] atomically:YES];
            }
            NSString *best=p.strip.words.firstObject;
            [p.strip key:kVK_Return down:YES]; [p.strip key:kVK_Return down:NO];
            NSString *result=[NSString stringWithFormat:@"新しい%@についてお話しします。",best];
            NSCAssert(!p.strip && p.delivered.count==n+1 && [p.delivered.lastObject isEqual:result],@"accept top choice from Engine");
            [p.speller terminate];
            puts("PASS: packaged mmBERT, direct insertion of short, mixed and repeated text, size limits, cancellation and restart");
        }
        puts("PASS: input permission recovery, target failures, tap/hold, repeat suppression, WK renderer, settings bridge, Cohere speech list, history correction, "
             "equal spelling groups (merge, edit, legacy pairs both ways)");
    }
    return 0;
}
