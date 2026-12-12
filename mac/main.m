#import <Cocoa/Cocoa.h>
#import <AVFoundation/AVFoundation.h>
#import <Carbon/Carbon.h>
#import <ServiceManagement/ServiceManagement.h>
#import <WebKit/WebKit.h>
#import "OutputMute.h"
#import "CorrectionRules.h"
#include <fcntl.h>

static AXError focusedInput(id *target) {
    AXUIElementRef system = AXUIElementCreateSystemWide();
    CFTypeRef value = NULL;
    AXError error = AXUIElementCopyAttributeValue(system, kAXFocusedUIElementAttribute, &value);
    CFRelease(system);
    if (error != kAXErrorSuccess) return error;
    if (!value) return kAXErrorNoValue;
    id field = CFBridgingRelease(value);
    CFTypeRef subrole = NULL;
    error = AXUIElementCopyAttributeValue((__bridge AXUIElementRef)field, kAXSubroleAttribute, &subrole);
    // An ordinary input may not have a subrole. Don't discard an actual AX failure.
    if (error != kAXErrorSuccess && error != kAXErrorAttributeUnsupported && error != kAXErrorNoValue) return error;
    if ([CFBridgingRelease(subrole) isEqual:(__bridge NSString *)kAXSecureTextFieldSubrole]) return kAXErrorInvalidUIElement;
    *target = field;
    return kAXErrorSuccess;
}
static void notice(NSString *message) {
    NSAlert *alert = [NSAlert new];
    alert.messageText = @"KoeType";
    alert.informativeText = message;
    [alert runModal];
}

static NSArray<NSString *> *speechLanguages(void) {
    // Cohere Transcribe 2.0 Nano (general.languages); other values fall back to automatic detection.
    return @[@"ar",@"de",@"el",@"en",@"es",@"fr",@"it",@"ja",@"ko",@"nl",@"pl",@"pt",@"vi",@"zh"];
}

@interface Controller : NSObject <NSApplicationDelegate, AVAudioRecorderDelegate, WKNavigationDelegate, WKScriptMessageHandler, NSWindowDelegate>
@property(strong) NSStatusItem *status;
@property(strong) NSMenuItem *toggleItem, *cancelItem, *historyItem;
@property(strong) NSMutableArray<NSString *> *history;
@property(strong) AVAudioRecorder *recorder;
@property(strong) NSURL *dir;
@property(strong) NSTask *worker;
@property(strong) NSTask *speller;
@property BOOL spellingReady;
@property(strong) id target;
@property pid_t pid;
@property BOOL requesting;
@property NSUInteger generation;
@property EventHotKeyRef hotkey;
@property(strong) NSMenuItem *keyItem;
@property(strong) NSDictionary *menuCatalog;
@property(copy) NSString *keyLabel;
@property UInt32 keyCode, keyMods;
@property BOOL choosingKey;
@property BOOL permissionSheet;
@property(strong) NSWindow *panel;
@property(strong) WKWebView *web;
@property(copy) NSString *section, *recordLanguage;
@property BOOL ready, keyDown, holdStarted, finishOnOpen;
@property double pressTime;
@property OutputLease lease;
@property EventHotKeyRef escape;
@property(strong) NSArray<NSDictionary *> *review;
@property(copy) NSString *reviewOriginal;
@property(copy) NSString *reviewReturn;
- (void)keyEvent:(BOOL)pressed;
- (void)cancel:(id)sender;
- (void)toggle:(id)sender;
@end

static OSStatus shortcut(EventHandlerCallRef next, EventRef event, void *data) {
    EventHotKeyID key;
    if (GetEventParameter(event, kEventParamDirectObject, typeEventHotKeyID, NULL, sizeof(key), NULL, &key) != noErr ||
        key.signature != 'KoeT') return eventNotHandledErr;
    Controller *app = (__bridge Controller *)data;
    BOOL down = GetEventKind(event) == kEventHotKeyPressed;
    if (key.id == 2) { if (down) [app cancel:nil]; }
    else [app keyEvent:down];
    return noErr;
}
@implementation Controller
- (NSMenuItem *)item:(NSString *)title action:(SEL)action menu:(NSMenu *)menu {
    NSMenuItem *item = [menu addItemWithTitle:title action:action keyEquivalent:@""];
    item.target = self;
    return item;
}
- (void)applicationDidFinishLaunching:(NSNotification *)note {
    [self startSpeller];
    self.history = [NSMutableArray array];
    [NSUserDefaults.standardUserDefaults registerDefaults:@{@"mode":@"tapOrHold",@"display":@"system",@"speech":@"auto",@"mute":@YES}];
    self.status = [NSStatusBar.systemStatusBar statusItemWithLength:NSVariableStatusItemLength];
    NSMenu *menu = [NSMenu new];
    menu.autoenablesItems = NO;
    [self item:@"設定…" action:@selector(settings:) menu:menu];
    [self item:@"履歴…" action:@selector(historyPanel:) menu:menu];
    [self item:@"要注意語…" action:@selector(dictionaryPanel:) menu:menu];
    [menu addItem:NSMenuItem.separatorItem];
    self.toggleItem = [self item:@"録音開始" action:@selector(toggle:) menu:menu];
    self.cancelItem = [self item:@"取り消す" action:@selector(cancel:) menu:menu];
    self.historyItem = [self item:@"履歴からコピー" action:nil menu:menu];
    self.keyItem = [self item:@"録音キー…" action:@selector(chooseKey:) menu:menu];
    [self item:@"文字入力を許可…" action:@selector(openTextInputSettings:) menu:menu];
    [menu addItem:NSMenuItem.separatorItem];
    [self item:@"終了" action:@selector(quit:) menu:menu];
    self.status.menu = menu;
    NSData *labels=[NSData dataWithContentsOfURL:[NSBundle.mainBundle.resourceURL URLByAppendingPathComponent:@"menu.json"]];
    if (labels) self.menuCatalog=[NSJSONSerialization JSONObjectWithData:labels options:0 error:nil];
    EventTypeSpec types[] = { { kEventClassKeyboard, kEventHotKeyPressed }, { kEventClassKeyboard, kEventHotKeyReleased } };
    NSDictionary *saved = [NSUserDefaults.standardUserDefaults dictionaryForKey:@"RecordingShortcut"];
    self.keyCode = saved ? [saved[@"code"] unsignedIntValue] : kVK_Space;
    self.keyMods = saved ? [saved[@"mods"] unsignedIntValue] : controlKey | optionKey;
    self.keyLabel = saved[@"label"] ?: @"⌃⌥Space";
    if (InstallApplicationEventHandler(shortcut, 2, types, (__bridge void *)self, NULL) == noErr)
        [self bindCode:self.keyCode mods:self.keyMods label:self.keyLabel];
    [self refresh];
    if (!self.hotkey) notice(@"録音キーを登録できませんでした。メニューの「録音キー…」から変更できます。");
    dispatch_async(dispatch_get_main_queue(), ^{ [self requestInitialPermissions]; });
}
- (void)requestInitialPermissions {
    // Keep AX pending until the microphone sheet has closed. If the app quits
    // during that sheet, the next launch resumes from the actual TCC status.
    NSUserDefaults *prefs=NSUserDefaults.standardUserDefaults;
    if ([prefs boolForKey:@"InitialPermissionsOffered"]) return;
    void (^offerTextInput)(void)=^{
        if (![prefs boolForKey:@"InitialPermissionsOffered"]) {
            if (![self hasTextInputPermission]) [self requestTextInputPermission];
            [prefs setBool:YES forKey:@"InitialPermissionsOffered"];
        }
    };
    if ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio] == AVAuthorizationStatusNotDetermined) {
        self.permissionSheet=YES;
        [self refresh];
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL allowed) {
            dispatch_async(dispatch_get_main_queue(), ^{
                self.permissionSheet=NO; [self refresh]; offerTextInput();
            });
        }];
    } else offerTextInput();
}
- (BOOL)bindCode:(UInt32)code mods:(UInt32)mods label:(NSString *)label {
    if (self.hotkey && self.keyCode == code && self.keyMods == mods) return YES;
    EventHotKeyID key = { 'KoeT', 1 };
    EventHotKeyRef ref = NULL;
    if (RegisterEventHotKey(code, mods, key, GetApplicationEventTarget(), 0, &ref) != noErr) return NO;
    if (self.hotkey) UnregisterEventHotKey(self.hotkey);
    self.hotkey = ref;
    self.keyCode = code; self.keyMods = mods; self.keyLabel = label;
    return YES;
}
- (void)chooseKey:(id)sender {
    if (self.choosingKey || self.recorder || self.worker || self.requesting || self.review) return;
    self.choosingKey = YES;
    NSAlert *alert = [NSAlert new];
    alert.messageText = @"録音キー";
    alert.informativeText = [NSString stringWithFormat:@"現在：%@\n新しいキーを押してください。文字・数字・Spaceには⌘・⌃・⌥のいずれかを組み合わせます。", self.keyLabel];
    [alert addButtonWithTitle:@"キャンセル"];
    [alert addButtonWithTitle:@"標準に戻す"];
    __block UInt32 code = kVK_Space, mods = controlKey | optionKey;
    __block NSString *label = @"⌃⌥Space";
    id monitor = [NSEvent addLocalMonitorForEventsMatchingMask:NSEventMaskKeyDown handler:^NSEvent *(NSEvent *e) {
        if (e.window != alert.window) return e;
        if (e.keyCode == kVK_Escape) { [NSApp stopModalWithCode:NSAlertFirstButtonReturn]; return nil; }
        NSEventModifierFlags f = e.modifierFlags;
        NSString *raw=[e charactersByApplyingModifiers:0];
        unichar ch=raw.length==1?[raw characterAtIndex:0]:0;
        BOOL functionKey=ch>=NSF1FunctionKey && ch<=NSF24FunctionKey;
        if (!(f & (NSEventModifierFlagCommand | NSEventModifierFlagControl | NSEventModifierFlagOption)) && !functionKey) return e;
        if (e.isARepeat) return nil;
        mods = (f & NSEventModifierFlagControl ? controlKey : 0) | (f & NSEventModifierFlagOption ? optionKey : 0)
            | (f & NSEventModifierFlagShift ? shiftKey : 0) | (f & NSEventModifierFlagCommand ? cmdKey : 0);
        code = e.keyCode;
        NSString *name = [e charactersByApplyingModifiers:0].uppercaseString;
        if (functionKey) name=[NSString stringWithFormat:@"F%d",(int)(ch-NSF1FunctionKey+1)];
        if (code == kVK_Space) name = @"Space";
        if (!name.length || [name rangeOfCharacterFromSet:NSCharacterSet.controlCharacterSet].location != NSNotFound)
            name = [NSString stringWithFormat:@"Key %u",code];
        label = [NSString stringWithFormat:@"%@%@%@%@%@",mods & controlKey ? @"⌃":@"",mods & optionKey ? @"⌥":@"",
                 mods & shiftKey ? @"⇧":@"",mods & cmdKey ? @"⌘":@"",name];
        [NSApp stopModalWithCode:NSAlertThirdButtonReturn];
        return nil;
    }];
    [NSApp activateIgnoringOtherApps:YES];
    NSModalResponse answer = [alert runModal];
    [NSEvent removeMonitor:monitor];
    self.choosingKey = NO;
    if (answer != NSAlertSecondButtonReturn && answer != NSAlertThirdButtonReturn) return;
    if ([self bindCode:code mods:mods label:label])
        [NSUserDefaults.standardUserDefaults setObject:@{@"code":@(code), @"mods":@(mods), @"label":label} forKey:@"RecordingShortcut"];
    else notice(@"その組み合わせは登録できません。別の録音キーを選んでください。");
    [self refresh];
}
- (void)refresh {
    BOOL busy = self.worker != nil;
    self.status.button.title = self.recorder ? @"● 録音中" : busy ? @"… 認識中" : @"KoeType";
    self.toggleItem.title = [NSString stringWithFormat:@"%@　%@", self.recorder ? @"録音を確定" : @"録音開始", self.hotkey ? self.keyLabel : @""];
    self.keyItem.enabled = !self.recorder && !busy && !self.requesting && !self.review;
    self.toggleItem.enabled = !busy && !self.requesting && !self.permissionSheet && !self.review;
    self.cancelItem.enabled = busy || self.recorder || self.requesting || self.review;
    NSMenu *entries = [NSMenu new];
    for (NSString *text in self.history) {
        NSString *label = [text componentsSeparatedByCharactersInSet:NSCharacterSet.newlineCharacterSet].firstObject;
        if (label.length > 45) label = [[label substringWithRange:[label rangeOfComposedCharacterSequencesForRange:NSMakeRange(0,45)]] stringByAppendingString:@"…"];
        [self item:label action:@selector(copyResult:) menu:entries].representedObject = text;
    }
    self.historyItem.submenu = entries;
    self.historyItem.enabled = self.history.count != 0;
    [self translateMenu];
    BOOL captureEsc = busy || self.requesting || self.recorder || self.review;
    if (captureEsc && !self.escape) {
        EventHotKeyRef esc=NULL;
        if (RegisterEventHotKey(kVK_Escape,0,(EventHotKeyID){'KoeT',2},GetApplicationEventTarget(),0,&esc)==noErr) self.escape=esc;
    } else if (!captureEsc && self.escape) {UnregisterEventHotKey(self.escape);self.escape=NULL;}
    [self sendState];
}
- (void)keyEvent:(BOOL)down {
    if (down) {
        if (self.keyDown) return;
        self.keyDown=YES; self.pressTime=NSProcessInfo.processInfo.systemUptime;
        self.holdStarted=!self.recorder && !self.worker && !self.requesting && !self.choosingKey && !self.review &&
            [[NSUserDefaults.standardUserDefaults stringForKey:@"mode"] isEqual:@"tapOrHold"];
        [self toggle:nil];
    } else {
        self.keyDown=NO;
        BOOL finish=self.holdStarted && NSProcessInfo.processInfo.systemUptime-self.pressTime>=0.35;
        self.holdStarted=NO;
        if (finish && self.recorder) [self finish];
        else if (finish && self.requesting) self.finishOnOpen=YES;
    }
}
- (void)copyResult:(NSMenuItem *)sender {
    [NSPasteboard.generalPasteboard clearContents];
    [NSPasteboard.generalPasteboard setString:sender.representedObject forType:NSPasteboardTypeString];
}
- (BOOL)hasTextInputPermission {
    return AXIsProcessTrusted();
}
- (void)requestTextInputPermission {
    AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)@{(__bridge NSString *)kAXTrustedCheckOptionPrompt:@YES});
}
- (void)openTextInputSettings:(id)sender {
    NSURL *pane = [NSURL URLWithString:@"x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"];
    if (![NSWorkspace.sharedWorkspace openURL:pane])
        notice(@"システム設定の「プライバシーとセキュリティ」→「アクセシビリティ」でKoeTypeを許可してください。");
}
- (void)showUnavailableTargetNotice {
    notice(@"入力先を確認できなかったため、メニューの「履歴からコピー」に残しました。");
}
- (void)toggle:(id)sender {
    if (self.worker || self.requesting || self.choosingKey || self.permissionSheet || self.review) return;
    if (self.recorder) { [self finish]; return; }
    id target = nil;
    if ([self hasTextInputPermission]) focusedInput(&target);
    self.target = target;
    self.pid = NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier;
    NSUInteger generation = ++self.generation;
    self.finishOnOpen=NO;
    NSString *speech=[NSUserDefaults.standardUserDefaults stringForKey:@"speech"];
    self.recordLanguage=[speechLanguages() containsObject:speech] ? speech : nil;
    self.requesting = YES;
    [self refresh];
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL ok) {
        dispatch_async(dispatch_get_main_queue(), ^{
            if (generation != self.generation) return;
            self.requesting = NO;
            if (ok) [self start]; else notice(@"システム設定の「プライバシーとセキュリティ」→「マイク」でKoeTypeを許可してください。");
            [self refresh];
        });
    }];
}
- (void)start {
    self.dir = [NSURL fileURLWithPath:[NSTemporaryDirectory() stringByAppendingPathComponent:NSUUID.UUID.UUIDString] isDirectory:YES];
    NSError *error = nil;
    if ([NSFileManager.defaultManager createDirectoryAtURL:self.dir withIntermediateDirectories:NO attributes:@{NSFilePosixPermissions:@0700} error:&error]) {
        self.recorder = [[AVAudioRecorder alloc] initWithURL:[self.dir URLByAppendingPathComponent:@"speech.wav"]
            settings:@{AVFormatIDKey:@(kAudioFormatLinearPCM), AVSampleRateKey:@16000, AVNumberOfChannelsKey:@1,
            AVLinearPCMBitDepthKey:@16, AVLinearPCMIsFloatKey:@NO, AVLinearPCMIsBigEndianKey:@NO} error:&error];
        self.recorder.delegate = self;
        if ([self.recorder record]) {
            if ([NSUserDefaults.standardUserDefaults boolForKey:@"mute"]) self.lease=muteDefaultOutput();
            if (self.finishOnOpen) [self finish];
            return;
        }
    }
    [self cancel:nil];
    notice(error.localizedDescription ?: @"マイクを開けませんでした。");
}
- (void)audioRecorderEncodeErrorDidOccur:(AVAudioRecorder *)recorder error:(NSError *)error {
    if (recorder == self.recorder) { [self cancel:nil]; notice(error.localizedDescription ?: @"録音に失敗しました。"); }
}
- (void)finish {
    NSURL *audio = self.recorder.url;
    [self.recorder stop];
    restoreOutput(&_lease);
    self.recorder = nil;
    NSURL *dir = self.dir;
    NSURL *resources = NSBundle.mainBundle.resourceURL;
    NSURL *result = [dir URLByAppendingPathComponent:@"result"];
    NSURL *errors = [dir URLByAppendingPathComponent:@"errors"];
    for (NSURL *file in @[result, errors]) {
        if (![NSFileManager.defaultManager createFileAtPath:file.path contents:nil attributes:nil]) {
            [self cancel:nil]; notice(@"認識用の一時ファイルを作成できませんでした。"); return;
        }
    }
    NSTask *task = [NSTask new];
    task.executableURL = [NSBundle.mainBundle.executableURL.URLByDeletingLastPathComponent URLByAppendingPathComponent:@"Engine"];
    NSString *lang=self.recordLanguage;
    task.arguments = lang ? @[audio.path,resources.path,lang] : @[audio.path,resources.path];
    task.standardOutput = [NSFileHandle fileHandleForWritingAtPath:result.path];
    task.standardError = [NSFileHandle fileHandleForWritingAtPath:errors.path];
    if (!task.standardOutput || !task.standardError) {
        [self cancel:nil]; notice(@"認識用の一時ファイルを開けませんでした。"); return;
    }
    self.worker = task;
    NSUInteger generation = self.generation;
    task.terminationHandler = ^(NSTask *ended) {
        dispatch_async(dispatch_get_main_queue(), ^{
            if (generation != self.generation) return;
            NSString *text = [NSString stringWithContentsOfURL:result encoding:NSUTF8StringEncoding error:nil];
            NSString *message = [NSString stringWithContentsOfURL:errors encoding:NSUTF8StringEncoding error:nil];
            self.worker = nil;
            [self cleanFiles];
            if (ended.terminationStatus != 0) notice(message.length ? message : @"音声認識に失敗しました。");
            else if (text.length) [self present:text];
            [self refresh];
        });
    };
    NSError *error = nil;
    if (![task launchAndReturnError:&error]) { self.worker = nil; [self cleanFiles]; notice(error.localizedDescription); }
    [self refresh];
}
- (void)startSpeller {
    NSTask *task = [NSTask new];
    task.executableURL = [NSBundle.mainBundle.executableURL.URLByDeletingLastPathComponent URLByAppendingPathComponent:@"Engine"];
    task.arguments = @[@"--spelling", NSBundle.mainBundle.resourcePath];
    NSPipe *input = [NSPipe pipe], *output = [NSPipe pipe];
    fcntl(input.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1);
    task.standardInput = input;
    task.standardOutput = output;
    self.spellingReady = NO;
    if (![task launchAndReturnError:nil]) return;
    self.speller = task;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSData *data = [output.fileHandleForReading readDataOfLength:6];
        BOOL ready = [data isEqual:[@"ready\n" dataUsingEncoding:NSUTF8StringEncoding]];
        dispatch_async(dispatch_get_main_queue(), ^{
            if (self.speller == task) self.spellingReady = ready;
        });
    });
}
- (void)present:(NSString *)text {
    NSArray *segments = ruleSegments(text, storedGroups(NSUserDefaults.standardUserDefaults));
    if (!suggestionCount(segments)) { [self deliver:text to:self.target pid:self.pid]; return; }
    NSTask *task = self.speller;
    if (!self.spellingReady || !task.running) { [self reviewSegments:segments original:text]; return; }
    NSMutableData *request = [[NSJSONSerialization dataWithJSONObject:segments options:0 error:nil] mutableCopy];
    if (!request || request.length > 32768) { [self reviewSegments:segments original:text]; return; }
    [request appendBytes:"\n" length:1];
    self.worker = task;
    NSUInteger generation = self.generation;
    __block BOOL completed = NO;
    void (^finish)(NSArray *) = ^(NSArray *choices) {
        if (completed || self.worker != task || self.generation != generation) return;
        completed = YES;
        self.worker = nil;
        if (!choices) {
            if (task.running) [task terminate];
            [self startSpeller];
        }
        NSArray *resolved = applyDecisions(segments, choices);
        if (suggestionCount(resolved)) [self reviewSegments:resolved original:text];
        else [self deliver:chosenText(resolved, @[]) to:self.target pid:self.pid];
        [self refresh];
    };
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 250*NSEC_PER_MSEC), dispatch_get_main_queue(), ^{ finish(nil); });
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSPipe *input = task.standardInput, *output = task.standardOutput;
        NSMutableData *response = [NSMutableData data];
        if ([input.fileHandleForWriting writeData:request error:nil]) {
            while (response.length < 256) {
                // The persistent engine does not close stdout between short JSON replies.
                NSData *chunk = output.fileHandleForReading.availableData;
                if (!chunk.length) break;
                [response appendData:chunk];
                if (((const char *)chunk.bytes)[chunk.length-1] == '\n') break;
            }
        }
        id choices = response.length ? [NSJSONSerialization JSONObjectWithData:response options:0 error:nil] : nil;
        dispatch_async(dispatch_get_main_queue(), ^{ finish([choices isKindOfClass:NSArray.class] ? choices : nil); });
    });
}
- (void)reviewSegments:(NSArray *)segments original:(NSString *)text {
    self.reviewReturn = self.panel.visible ? self.section : nil;
    self.reviewOriginal = text;
    self.review = segments;
    [self showPage:@"review"];
    [self refresh];
}
- (void)endReview {
    self.review = nil;
    self.reviewOriginal = nil;
    self.section = self.reviewReturn ?: @"settings";
    self.reviewReturn = nil;
    [self.panel orderOut:nil];
}
- (void)commitReview:(NSArray *)choices {
    NSString *text = chosenText(self.review, choices);
    id target = self.target;
    NSRunningApplication *app = [NSRunningApplication runningApplicationWithProcessIdentifier:self.pid];
    pid_t pid = self.pid;
    [self endReview];
    if (!target || !app || app.terminated || app.active) { [self deliver:text to:target pid:pid]; return; }
    // The review window took focus: give it back, then insert into the field that was focused when recording began.
    NSNotificationCenter *center = NSWorkspace.sharedWorkspace.notificationCenter;
    __block id observer = nil;
    __block BOOL done = NO;
    NSUInteger generation = self.generation;
    void (^insert)(void) = ^{
        if (done) return;
        done = YES;
        [center removeObserver:observer];
        if (generation != self.generation) {
            [self remember:text];
            [self refresh];
            return;
        }
        [self deliver:text to:target pid:pid];
        [self refresh];
    };
    observer = [center addObserverForName:NSWorkspaceDidActivateApplicationNotification object:nil queue:NSOperationQueue.mainQueue
        usingBlock:^(NSNotification *note) {
            if ([note.userInfo[NSWorkspaceApplicationKey] processIdentifier] == pid)
                dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.15 * NSEC_PER_SEC)), dispatch_get_main_queue(), insert);
        }];
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(1.5 * NSEC_PER_SEC)), dispatch_get_main_queue(), insert);
    [NSApp yieldActivationToApplication:app];
    [app activateFromApplication:NSRunningApplication.currentApplication options:0];
}
- (void)windowWillClose:(NSNotification *)note {
    if (note.object == self.panel && self.review) [self cancel:nil];
}
- (void)remember:(NSString *)text {
    [self.history insertObject:text atIndex:0];
    if (self.history.count > 20) [self.history removeLastObject];
}
- (AXError)insertText:(NSString *)text into:(id)target pid:(pid_t)pid {
    if (!target) return kAXErrorInvalidUIElement;
    id now = nil;
    AXError error = focusedInput(&now);
    if (error != kAXErrorSuccess) return error;
    AXUIElementRef field = (__bridge AXUIElementRef)now;
    if (!CFEqual((__bridge CFTypeRef)target, field)) return kAXErrorInvalidUIElement;
    pid_t owner = 0;
    error = AXUIElementGetPid(field, &owner);
    if (error != kAXErrorSuccess) return error;
    if (owner != pid || owner != NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier)
        return kAXErrorInvalidUIElement;
    return AXUIElementSetAttributeValue(field, kAXSelectedTextAttribute, (__bridge CFStringRef)text);
}
- (void)deliver:(NSString *)text to:(id)target pid:(pid_t)pid {
    [self remember:text];
    AXError error = [self hasTextInputPermission] ? [self insertText:text into:target pid:pid] : kAXErrorAPIDisabled;
    if (error == kAXErrorSuccess) return;
    // Trust can change during recognition or the AX call, even after the first-run prompt.
    if (error == kAXErrorAPIDisabled || ![self hasTextInputPermission]) {
        [self requestTextInputPermission];
        [self openTextInputSettings:nil];
        return;
    }
    [self showUnavailableTargetNotice];
}
- (void)cleanFiles {
    if (self.dir) [NSFileManager.defaultManager removeItemAtURL:self.dir error:nil];
    self.dir = nil;
}
- (void)cancel:(id)sender {
    if (self.review) {
        // Nothing is inserted; the recognized text stays in the history.
        [self remember:self.reviewOriginal ?: chosenText(self.review, @[])];
        [self endReview];
    }
    self.generation++;
    self.requesting = NO;
    [self.recorder stop];
    restoreOutput(&_lease);
    self.holdStarted=NO; self.finishOnOpen=NO;
    self.recorder = nil;
    if (self.worker.running && self.worker != self.speller) [self.worker terminate];
    if (self.worker && self.worker == self.speller) {
        if (self.speller.running) [self.speller terminate];
        self.speller = nil;
        [self startSpeller];
    }
    self.worker = nil;
    self.target = nil;
    [self cleanFiles];
    [self refresh];
}
- (void)quit:(id)sender { [NSApp terminate:nil]; }
#include "Settings.inc"
- (void)applicationWillTerminate:(NSNotification *)note {
    if (self.worker == self.speller) self.worker = nil;
    if (self.speller.running) [self.speller terminate];
    [self cancel:nil];
    if (self.hotkey) UnregisterEventHotKey(self.hotkey);
}
@end
int main(void) {
    @autoreleasepool {
        NSApplication *app = NSApplication.sharedApplication;
        Controller *controller = [Controller new];
        app.delegate = controller;
        [app run];
        (void)[controller self];
    }
    return 0;
}
