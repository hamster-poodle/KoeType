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
        p.history=[NSMutableArray arrayWithObject:@"😀 使用書"];
        // Equal spelling groups: blanks, duplicates and single spellings drop; a shared spelling merges groups.
        NSArray *wave=@[@"吸収",@"給仕様",@"旧仕様"];
        NSCAssert([normalizeGroups(@[@[@"吸収",@"給仕様"],@[@"旧仕様",@"給仕様",@"吸収"],@[@"x"],@[@" ",@"y"],@"bad"]) isEqual:@[wave]],@"normalize");
        NSArray *segments=ruleSegments(@"吸収と旧仕様、給仕様",@[wave]);
        NSCAssert(suggestionCount(segments)==3 && [segments[2][@"options"] isEqual:wave],@"any member matches its whole group");
        NSCAssert([chosenText(segments,@[]) isEqual:@"吸収と旧仕様、給仕様"],@"recognized spelling is the default");
        NSCAssert([chosenText(segments,@[@2,@0,@1]) isEqual:@"旧仕様と吸収、給仕様"],@"any member can be chosen per occurrence");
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
        puts("PASS: tap/hold, repeat suppression, WK renderer, settings bridge, Cohere speech list, history correction, "
             "equal spelling groups (merge, edit, legacy pairs both ways), no-match fast path, Space cycling per occurrence, "
             "invalid commits, close-to-history");
    }
    return 0;
}
