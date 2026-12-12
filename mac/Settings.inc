// Included inside Controller. The exact same local UI runs in the preview and WKWebView.
- (NSString *)displayLanguage {
    NSString *value = [NSUserDefaults.standardUserDefaults stringForKey:@"display"];
    if ([value isEqual:@"zh-Hans"] || [value isEqual:@"zh-Hant"])
        return [NSBundle preferredLocalizationsFromArray:@[@"zh-Hans",@"zh-Hant"]].firstObject;
    if ([value isEqual:@"pt-BR"] || ([speechLanguages() containsObject:value] &&
        ![value isEqual:@"zh"] && ![value isEqual:@"pt"])) return value;
    return @"system";
}
- (NSURL *)pageURL {
    return [NSBundle.mainBundle.resourceURL URLByAppendingPathComponent:@"ui/index.html"];
}
- (void)translateMenu {
    NSString *choice=[self displayLanguage];
    NSString *locale=[choice isEqual:@"system"] ? [NSBundle preferredLocalizationsFromArray:self.menuCatalog.allKeys?:@[@"ja"]].firstObject : choice;
    NSDictionary *l=self.menuCatalog[locale?:@"ja"];
    if (!l) return;
    for (NSMenuItem *item in self.status.menu.itemArray) {
        NSDictionary *keys=@{@"settings:":@"settings",@"dictionaryPanel:":@"dictionary",@"historyPanel:":@"history",
                             @"chooseKey:":@"key",@"cancel:":@"cancel",@"quit:":@"exit"};
        NSString *k=item.action ? keys[NSStringFromSelector(item.action)] : nil;
        if (k && l[k]) item.title=l[k];
    }
    self.historyItem.title=l[@"copy"];
    self.toggleItem.title=[NSString stringWithFormat:@"%@　%@",self.recorder?l[@"stop"]:l[@"record"],self.hotkey?self.keyLabel:@""];
    self.status.button.title=self.recorder?[NSString stringWithFormat:@"● %@",l[@"record"]]:self.worker?[NSString stringWithFormat:@"… %@",l[@"processing"]]:@"KoeType";
}
- (void)settings:(id)sender { [self showPage:@"settings"]; }
- (void)historyPanel:(id)sender { [self showPage:@"history"]; }
- (void)dictionaryPanel:(id)sender { [self showPage:@"dictionary"]; }
- (BOOL)applicationShouldHandleReopen:(NSApplication *)app hasVisibleWindows:(BOOL)visible {
    [self settings:nil]; return YES;
}
- (void)showPage:(NSString *)section {
    self.section=section;
    if (!self.panel) {
        WKWebViewConfiguration *config=[WKWebViewConfiguration new];
        config.websiteDataStore=WKWebsiteDataStore.nonPersistentDataStore;
        [config.userContentController addScriptMessageHandler:self name:@"koe"];
        self.web=[[WKWebView alloc] initWithFrame:NSMakeRect(0,0,820,570) configuration:config];
        self.web.navigationDelegate=self;
        self.panel=[[NSWindow alloc] initWithContentRect:self.web.frame
            styleMask:NSWindowStyleMaskTitled|NSWindowStyleMaskClosable|NSWindowStyleMaskResizable|NSWindowStyleMaskMiniaturizable
            backing:NSBackingStoreBuffered defer:NO];
        self.panel.releasedWhenClosed=NO;
        self.panel.title=@"KoeType";
        self.panel.contentMinSize=NSMakeSize(360,360);
        self.panel.contentView=self.web;
        self.panel.delegate=self;
        [self.panel center];
        [self.web loadFileURL:self.pageURL allowingReadAccessToURL:self.pageURL.URLByDeletingLastPathComponent];
    }
    [NSApp activateIgnoringOtherApps:YES];
    [self.panel makeKeyAndOrderFront:nil];
    [self.panel makeFirstResponder:self.web];
    [self sendState];
}
- (void)webView:(WKWebView *)web decidePolicyForNavigationAction:(WKNavigationAction *)action decisionHandler:(void (^)(WKNavigationActionPolicy))decision {
    NSURL *url=action.request.URL;
    decision(action.targetFrame.mainFrame && url.isFileURL && [url.path isEqual:self.pageURL.path] ?
             WKNavigationActionPolicyAllow : WKNavigationActionPolicyCancel);
}
- (void)webView:(WKWebView *)web didFinishNavigation:(WKNavigation *)navigation {
    self.ready=YES; [self sendState];
}
- (void)applicationDidBecomeActive:(NSNotification *)notification { [self sendState]; }
- (NSDictionary *)state {
    NSUserDefaults *p=NSUserDefaults.standardUserDefaults;
    SMAppServiceStatus status=SMAppService.mainAppService.status;
    NSString *speech=[speechLanguages() containsObject:[p stringForKey:@"speech"]] ? [p stringForKey:@"speech"] : @"auto";
    return @{@"section":self.section?:@"settings",@"keyLabel":self.keyLabel?:@"⌃⌥Space",
             @"mode":[p stringForKey:@"mode"],@"speech":speech,@"display":[self displayLanguage],
             @"mute":@([p boolForKey:@"mute"]),@"startup":@(status==SMAppServiceStatusEnabled),
             @"history":[self.history copy],@"groups":storedGroups(p),@"review":self.review?:NSNull.null};
}
- (void)sendState {
    if (!self.ready || !self.panel.visible) return;
    [self.web callAsyncJavaScript:@"window.renderState(state)" arguments:@{@"state":[self state]}
        inFrame:nil inContentWorld:WKContentWorld.pageWorld completionHandler:nil];
}
- (void)userContentController:(WKUserContentController *)controller didReceiveScriptMessage:(WKScriptMessage *)message {
    if (message.webView!=self.web || !message.frameInfo.mainFrame || ![message.frameInfo.request.URL.path isEqual:self.pageURL.path] ||
        ![message.body isKindOfClass:NSDictionary.class]) return;
    NSDictionary *b=message.body;
    NSString *action=b[@"action"];
    NSUserDefaults *p=NSUserDefaults.standardUserDefaults;
    NSMutableArray *groups=[storedGroups(p) mutableCopy];
    if ([action isEqual:@"chooseKey"]) { dispatch_async(dispatch_get_main_queue(),^{[self chooseKey:nil]; [self sendState];});return; }
    if ([action isEqual:@"commitReview"]) {
        NSArray *choices=b[@"choices"];
        if (!self.review || ![choices isKindOfClass:NSArray.class] || choices.count!=suggestionCount(self.review)) { [self sendState];return; }
        NSUInteger n=0;
        for (NSDictionary *s in self.review) {
            if (!s[@"options"]) continue;
            id c=choices[n++];
            if (![c isKindOfClass:NSNumber.class] || CFGetTypeID((__bridge CFTypeRef)c)==CFBooleanGetTypeID() ||
                [c doubleValue]!=[c integerValue] || [c integerValue]<0 ||
                [c integerValue]>=(NSInteger)[s[@"options"] count]) { [self sendState];return; }
        }
        [self commitReview:choices];
    } else if ([action isEqual:@"cancelReview"]) {
        if (self.review) [self cancel:nil];
    } else if ([action isEqual:@"section"]) {
        if (!self.review && [@[@"settings",@"history",@"dictionary"] containsObject:b[@"value"]]) self.section=b[@"value"];
    } else if ([action isEqual:@"set"]) {
        NSString *key=b[@"key"]; id val=b[@"value"];
        if ([key isEqual:@"mode"] && [@[@"tapOrHold",@"toggle"] containsObject:val]) [p setObject:val forKey:key];
        if ([key isEqual:@"speech"] && ([val isEqual:@"auto"] || [speechLanguages() containsObject:val])) [p setObject:val forKey:key];
        if ([key isEqual:@"display"] && [val isKindOfClass:NSString.class] &&
            [val rangeOfString:@"^[A-Za-z]{2,8}(-[A-Za-z0-9]{2,8})*$" options:NSRegularExpressionSearch].location!=NSNotFound)
            [p setObject:val forKey:key];
        if ([key isEqual:@"mute"] && [val isKindOfClass:NSNumber.class]) [p setBool:[val boolValue] forKey:key];
        if ([key isEqual:@"startup"] && [val isKindOfClass:NSNumber.class]) {
            NSError *error=nil; SMAppService *service=SMAppService.mainAppService;
            if ([val boolValue]) {
                if (service.status!=SMAppServiceStatusRequiresApproval && service.status!=SMAppServiceStatusEnabled) [service registerAndReturnError:&error];
                if (service.status==SMAppServiceStatusRequiresApproval) [SMAppService openSystemSettingsLoginItems];
            } else [service unregisterAndReturnError:&error];
            if (error) notice(error.localizedDescription);
        }
    } else if ([action isEqual:@"clearHistory"]) [self.history removeAllObjects];
    else if ([action isEqual:@"copy"] || [action isEqual:@"correct"]) {
        if (![b[@"index"] isKindOfClass:NSNumber.class]) return;
        NSUInteger i=[b[@"index"] unsignedIntegerValue];
        if (i>=self.history.count || ![self.history[i] isEqual:b[@"text"]]) { [self sendState];return; }
        NSString *text=self.history[i];
        if ([action isEqual:@"copy"]) {
            [NSPasteboard.generalPasteboard clearContents]; [NSPasteboard.generalPasteboard setString:text forType:NSPasteboardTypeString];
        } else {
            NSUInteger start=[b[@"start"] unsignedIntegerValue], end=[b[@"end"] unsignedIntegerValue];
            NSString *replace=b[@"replacement"];
            if (end<=start || end>text.length || ![replace isKindOfClass:NSString.class] || !replace.length) return;
            NSRange range=NSMakeRange(start,end-start);
            if (!NSEqualRanges(range,[text rangeOfComposedCharacterSequencesForRange:range])) return;
            self.history[i]=[text stringByReplacingCharactersInRange:range withString:replace];
            if ([b[@"remember"] boolValue]) { [groups addObject:@[[text substringWithRange:range],replace]]; saveGroups(p,groups); }
        }
    } else if ([action isEqual:@"saveGroup"] || [action isEqual:@"deleteGroup"]) {
        // original names the group being edited or removed exactly as shown; a new group has none.
        id original=b[@"original"], spellings=b[@"spellings"];
        NSUInteger at=[original isKindOfClass:NSArray.class] ? [groups indexOfObject:original] : NSNotFound;
        if (original && original!=NSNull.null && at==NSNotFound) { [self sendState];return; }
        if ([action isEqual:@"deleteGroup"]) { if (at==NSNotFound) return; [groups removeObjectAtIndex:at]; }
        else {
            if (normalizeGroups(@[spellings?:@[]]).count!=1) { [self sendState];return; }
            if (at!=NSNotFound) [groups replaceObjectAtIndex:at withObject:spellings]; else [groups addObject:spellings];
        }
        saveGroups(p,groups);
    }
    [self refresh];
}
