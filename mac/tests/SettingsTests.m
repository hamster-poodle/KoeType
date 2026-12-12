// Run inside an isolated test bundle (see check.sh). Never modifies the installed app's defaults.
#define main KoeTypeApplicationMain
#import "../main.m"
#undef main

@interface Probe : Controller
@property NSUInteger toggles, finishes;
@property(strong) NSMutableArray<NSString *> *delivered;
@end
@implementation Probe
- (void)toggle:(id)sender { self.toggles++; }
- (void)finish { self.finishes++; }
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

    d.review=ruleSegments(@"使用書",@[@[@"使用書",@"仕様書"]]);
    [d commitReview:@[@1]];
    NSCAssert(d.requests==2 && d.settingsOpened==2 && !d.notices && !d.attempts &&
              d.history.count==2 && [d.history.firstObject isEqual:@"仕様書"],@"preserve reviewed text on denial");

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
        NSCAssert([chosenText(segments,@[]) isEqual:@"吸収と旧仕様、給仕様"],@"recognized spelling is the default");
        NSCAssert([chosenText(segments,@[@2,@0,@1]) isEqual:@"旧仕様と吸収、給仕様"],@"any member can be chosen per occurrence");
        NSArray *partial=applyDecisions(segments,@[@2,NSNull.null,@0]);
        NSCAssert(suggestionCount(partial)==1 && [chosenText(partial,@[@1]) isEqual:@"旧仕様と給仕様、吸収"],@"review between different-length replacements");
        NSCAssert(applyDecisions(segments,@[@2,@YES,@0])==segments && applyDecisions(segments,@[@2])==segments,
                  @"invalid engine responses keep all original candidates");
        segments=ruleSegments(@"使用書と使用",@[@[@"使用書",@"仕様書"],@[@"使用",@"利用"]]);
        NSCAssert(suggestionCount(segments)==2 && [segments[1][@"text"] isEqual:@"と"],@"longest literal matches");
        NSCAssert([chosenText(segments,@[@1,@1]) isEqual:@"仕様書と利用"],@"no re-matching");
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

        // No saved spelling in the result: inserted at once, no review window.
        [p present:@"会議は午後からです。"];
        NSCAssert(!p.review && [p.delivered.lastObject isEqual:@"会議は午後からです。"],@"no-match fast path");

        // Two matches of a three-spelling group: each starts as recognized; Space cycles the group, → moves, Enter inserts.
        [p present:@"明日までに給仕様を確認、吸収も"];
        NSCAssert(p.review && [p.section isEqual:@"review"] && p.panel.visible,@"review shown");
        NSCAssert(!p.toggleItem.enabled && p.escape,@"recording blocked and Esc captured during review");
        spin(^{return (BOOL)0;},[NSDate dateWithTimeIntervalSinceNow:0.5]);
        run(p,@"const occ=[...document.querySelectorAll('.sentence .occ')];"
          "if(occ.length!==2||occ[0].textContent!=='給仕様'||occ[1].textContent!=='吸収') throw Error('occurrences '+occ.length);"
          "if(document.querySelectorAll('.choices button').length!==3) throw Error('group options');"
          "const key=k=>document.dispatchEvent(new KeyboardEvent('keydown',{key:k,bubbles:true,cancelable:true}));"
          "key(' ');if(occ[0].textContent!=='旧仕様') throw Error('space did not cycle');"
          "key('ArrowRight');key(' ');key('Enter');",deadline);
        spin(^{return (BOOL)(p.delivered.count==2);},deadline);
        NSCAssert([p.delivered.lastObject isEqual:@"明日までに旧仕様を確認、給仕様も"],@"per-occurrence commit: %@",p.delivered.lastObject);
        NSCAssert(!p.review && !p.panel.visible && [p.section isEqual:@"dictionary"],@"review closed, previous section kept");

        // Bad commits are ignored; Esc/close keeps the recognized text in the history only.
        [p present:@"吸収"];
        run(p,@"const post=x=>window.webkit.messageHandlers.koe.postMessage(x);"
          "post({action:'commitReview',choices:[3]});post({action:'commitReview',choices:[1.5]});"
          "post({action:'commitReview',choices:[true]});post({action:'commitReview',choices:[0,1]});"
          "post({action:'section',value:'settings'});",deadline);
        spin(^{return (BOOL)0;},[NSDate dateWithTimeIntervalSinceNow:0.5]);
        NSCAssert(p.review && [p.section isEqual:@"review"] && p.delivered.count==2,@"invalid choices rejected");
        [p.panel performClose:nil];
        NSCAssert(!p.review && p.delivered.count==2 && [p.history.firstObject isEqual:@"吸収"],@"close cancels into history");
        if (getenv("KOETYPE_TEST_APP")) {
            saveGroups(defaults, @[@[@"橋",@"箸",@"端"]]);
            [p startSpeller];
            spin(^{return p.spellingReady;},[NSDate dateWithTimeIntervalSinceNow:20]);
            NSCAssert(p.spellingReady,@"packaged spelling engine did not start");
            [p present:@"川の上の橋を渡り、店で橋を使ってそばを食べた。"];
            spin(^{return (BOOL)(!p.worker);},[NSDate dateWithTimeIntervalSinceNow:2]);
            NSCAssert(!p.review && [p.delivered.lastObject isEqual:@"川の上の橋を渡り、店で箸を使ってそばを食べた。"],@"contextual selection (review=%d, ready=%d, delivered=%lu)",p.review!=nil,p.spellingReady,(unsigned long)p.delivered.count);
            [p present:@"その橋を見てください。"];
            spin(^{return (BOOL)(p.review!=nil);},[NSDate dateWithTimeIntervalSinceNow:2]);
            NSCAssert(p.review && p.delivered.count==3,@"short input must go to review");
            [p cancel:nil];
            [p present:@"川の上の橋を渡り、店で橋を使ってそばを食べた。"];
            [p cancel:nil];
            spin(^{return p.spellingReady;},[NSDate dateWithTimeIntervalSinceNow:20]);
            NSCAssert(p.spellingReady && !p.review && p.delivered.count==3,@"cancellation leaked a late result");
            saveGroups(defaults,@[@[@"使用",@"仕様"],@[@"橋",@"箸"]]);
            NSString *mixed=@"新製品の使用書をよく読んでから使用してください。あとは橋と箸です。";
            deadline=[NSDate dateWithTimeIntervalSinceNow:5];
            [p present:mixed];
            spin(^{return (BOOL)(!p.worker);},deadline);
            NSCAssert(suggestionCount(p.review)==2 && p.delivered.count==3,@"only uncertain occurrences require review: %@",p.review);
            run(p,@"const occ=[...document.querySelectorAll('.sentence .occ')];"
                  "if(occ.length!==2||occ[0].textContent!=='橋'||occ[1].textContent!=='箸'||"
                  "document.querySelector('.sentence').textContent!=='新製品の仕様書をよく読んでから使用してください。あとは橋と箸です。')"
                  "throw Error('wrong partial review');occ[1].focus();occ[1].click()",deadline);
            [p cancel:nil];
            NSCAssert(!p.review && p.delivered.count==3 && [p.history.firstObject isEqual:mixed],@"cancel preserves unmodified recognition");
            [p present:mixed];
            spin(^{return (BOOL)(!p.worker);},deadline);
            run(p,@"const occ=[...document.querySelectorAll('.sentence .occ')];"
                  "if(document.activeElement!==occ[0]||occ[1].textContent!=='箸')throw Error('stale review');"
                  "const key=k=>document.dispatchEvent(new KeyboardEvent('keydown',{key:k,bubbles:true,cancelable:true}));"
                  "key(' ');key('ArrowRight');key(' ');key('Enter')",deadline);
            spin(^{return (BOOL)(p.delivered.count==4);},deadline);
            NSCAssert(!p.review && p.delivered.count==4 && [p.delivered.lastObject isEqual:@"新製品の仕様書をよく読んでから使用してください。あとは箸と橋です。"],
                      @"automatic plus manual decisions delivered together once");
            [p.speller terminate];
            puts("PASS: packaged mmBERT, contextual choice, partial review, manual fallback, cancellation, restart and repeat");
        }
        puts("PASS: input permission recovery, target failures, tap/hold, repeat suppression, WK renderer, settings bridge, Cohere speech list, history correction, "
             "equal spelling groups (merge, edit, legacy pairs both ways), no-match fast path, Space cycling per occurrence, "
             "invalid commits, close-to-history");
    }
    return 0;
}
